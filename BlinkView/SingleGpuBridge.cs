using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using SharpDX.Mathematics.Interop;
using D = SharpDX.Direct3D11;
using N = SharpDX.Direct3D9;
using X = SharpDX.DXGI;

namespace BlinkView.SingleView {
    // Immutable shared output. Keep the frame alive through the entire
    // asynchronous presentation, including the GPU completion fence.
    internal sealed class Frame : IDisposable {
        readonly Bridge owner;
        Bridge.Target target;
        internal N.Surface Input { get { return target.Surface; } }
        internal N.DeviceEx DisplayDevice { get { return owner.DisplayDevice; } }
        internal readonly int Width, Height;
        internal long Bytes { get { return 4L * Width * Height; } }

        internal Frame(Bridge owner, Bridge.Target target) {
            this.owner = owner;
            this.target = target;
            Width = target.Width;
            Height = target.Height;
        }

        // A failed copy may not have reached the fence. Never pool its source.
        internal void Discard() {
            var old = target;
            target = null;
            if (old != null) old.Dispose();
        }
        public void Dispose() {
            var old = target;
            target = null;
            if (old != null) owner.Return(old);
        }
    }

    // The loader serializes Upload, texture accounting, retirement and teardown
    // on one gate. Every decoder sets the same GpuJpeg primary CUDA context on
    // its own thread, and supplies its own stream. D3D11's immediate context
    // stays behind that gate. The separate D3D9Ex device is multithreaded.
    internal sealed class Bridge : IDisposable {
        const string Driver = "nvcuda.dll";
        [DllImport("user32.dll")] static extern IntPtr GetDesktopWindow();
        [DllImport(Driver)] static extern int cuCtxGetCurrent(out IntPtr current);
        [DllImport(Driver)] static extern int cuCtxPushCurrent_v2(IntPtr current);
        [DllImport(Driver)] static extern int cuCtxPopCurrent_v2(out IntPtr old);
        [DllImport(Driver)] static extern int cuCtxGetDevice(out int device);
        [DllImport(Driver)] static extern int cuDeviceGetLuid(out long luid, out uint nodes, int device);
        [DllImport(Driver)] static extern int cuGraphicsD3D11RegisterResource(out IntPtr resource, IntPtr texture, uint flags);
        [DllImport(Driver)] static extern int cuGraphicsUnregisterResource(IntPtr resource);
        [DllImport(Driver)] static extern int cuGraphicsMapResources(uint count, ref IntPtr resource, IntPtr stream);
        [DllImport(Driver)] static extern int cuGraphicsSubResourceGetMappedArray(out IntPtr array, IntPtr resource, uint index, uint mip);
        [DllImport(Driver)] static extern int cuMemcpy2DAsync_v2(ref Copy2D copy, IntPtr stream);
        [DllImport(Driver)] static extern int cuGraphicsUnmapResources(uint count, ref IntPtr resource, IntPtr stream);
        [DllImport(Driver)] static extern int cuGetErrorString(int code, out IntPtr text);

        // CUDA_MEMCPY2D, x64 ABI. The runtime aligns the pointers after the enums.
        [StructLayout(LayoutKind.Sequential)]
        struct Copy2D {
            public ulong SrcXBytes, SrcY;
            public int SrcType;
            public IntPtr SrcHost;
            public ulong SrcDevice;
            public IntPtr SrcArray;
            public ulong SrcPitch, DstXBytes, DstY;
            public int DstType;
            public IntPtr DstHost;
            public ulong DstDevice;
            public IntPtr DstArray;
            public ulong DstPitch, WidthBytes, Height;
        }
        static void Check(int code, string operation) {
            if (code == 0) return;
            IntPtr text;
            string reason = cuGetErrorString(code, out text) == 0 ? Marshal.PtrToStringAnsi(text) : "CUDA error";
            throw new InvalidOperationException(operation + " failed (" + code + ") " + reason);
        }

        readonly IntPtr hwnd;
        D.Device device;
        D.DeviceContext context;
        D.Query fence;
        N.Direct3DEx api;
        N.DeviceEx d9;
        internal N.DeviceEx DisplayDevice { get { return d9; } }
        long deviceLuid;
        IntPtr cudaContext, registration;
        D.Texture2D scratch;
        int scratchWidth, scratchHeight;
        Target spare;
        bool disposed;

        // BGRA pixel payloads. An output leased to a Frame is charged there,
        // not here. The shared D3D11 and D3D9 views alias one allocation.
        internal long ScratchBytes { get { return 4L * scratchWidth * scratchHeight; } }
        internal long SpareBytes { get { return spare == null ? 0 : 4L * spare.Width * spare.Height; } }
        internal long ReservedBytes { get { return ScratchBytes + SpareBytes; } }

        internal Bridge() : this(IntPtr.Zero) {}
        internal Bridge(IntPtr hwnd) {
            this.hwnd = hwnd != IntPtr.Zero ? hwnd : GetDesktopWindow();
        }

        internal static long CurrentLuid() {
            int cuda;
            long luid;
            uint nodes;
            Check(cuCtxGetDevice(out cuda), "cuCtxGetDevice");
            Check(cuDeviceGetLuid(out luid, out nodes, cuda), "cuDeviceGetLuid");
            return luid;
        }

        // Can run before handoff on a helper thread without any current CUDA context.
        internal void Initialize(long luid) {
            if (disposed) throw new ObjectDisposedException("Bridge");
            if (device != null) throw new InvalidOperationException("The D3D bridge is already initialized.");
            deviceLuid = luid;
            try {
                using (var factory = new X.Factory1()) {
                    var adapters = factory.Adapters1;
                    try {
                        foreach (var adapter in adapters) {
                            if (adapter.Description1.Luid != luid) continue;
                            device = new D.Device(adapter, D.DeviceCreationFlags.BgraSupport, SharpDX.Direct3D.FeatureLevel.Level_11_0);
                            break;
                        }
                    } finally { foreach (var adapter in adapters) adapter.Dispose(); }
                }
                if (device == null) throw new NotSupportedException("No DXGI adapter matches CUDA.");
                context = device.ImmediateContext;
                fence = new D.Query(device, new D.QueryDescription { Type = D.QueryType.Event });
                api = new N.Direct3DEx();
                int index = 0;
                while (index < api.AdapterCount && api.GetAdapterLuid(index) != luid) index++;
                if (index == api.AdapterCount) throw new NotSupportedException("No D3D9Ex adapter matches CUDA.");
                var pp = new N.PresentParameters {
                    Windowed = true, DeviceWindowHandle = hwnd, BackBufferWidth = 1, BackBufferHeight = 1,
                    BackBufferFormat = N.Format.Unknown, SwapEffect = N.SwapEffect.Discard,
                    PresentationInterval = N.PresentInterval.Immediate
                };
                d9 = new N.DeviceEx(api, index, N.DeviceType.Hardware, hwnd,
                    N.CreateFlags.HardwareVertexProcessing | N.CreateFlags.Multithreaded | N.CreateFlags.FpuPreserve, pp);
            } catch { Dispose(); throw; }
        }

        internal sealed class Target : IDisposable {
            internal readonly int Width, Height;
            internal readonly D.Texture2D Texture;
            readonly N.Texture shared;
            internal readonly N.Surface Surface;
            internal Target(D.Device device, N.DeviceEx d9, D.Texture2DDescription desc) {
                Width = desc.Width;
                Height = desc.Height;
                desc.OptionFlags = D.ResourceOptionFlags.Shared;
                desc.BindFlags |= D.BindFlags.RenderTarget;
                try {
                    Texture = new D.Texture2D(device, desc);
                    using (var resource = Texture.QueryInterface<X.Resource>()) {
                        IntPtr handle = resource.SharedHandle;
                        shared = new N.Texture(d9, Width, Height, 1, N.Usage.RenderTarget,
                            N.Format.A8R8G8B8, N.Pool.Default, ref handle);
                    }
                    Surface = shared.GetSurfaceLevel(0);
                } catch { Dispose(); throw; }
            }
            public void Dispose() {
                if (Surface != null) Surface.Dispose();
                if (shared != null) shared.Dispose();
                if (Texture != null) Texture.Dispose();
            }
        }

        // The registration belongs to a CUDA context, not a thread. Do not
        // accept a different context even if it targets the same adapter.
        void CheckContext() {
            IntPtr current;
            Check(cuCtxGetCurrent(out current), "cuCtxGetCurrent");
            if (current == IntPtr.Zero) throw new InvalidOperationException("No current CUDA context.");
            if (cudaContext == IntPtr.Zero) {
                long luid = CurrentLuid();
                if (device == null) Initialize(luid);
                if (deviceLuid != luid) throw new NotSupportedException("CUDA and D3D adapters differ.");
                cudaContext = current;
            } else if (current != cudaContext)
                throw new InvalidOperationException("CUDA context changed during image delivery.");
        }

        // Keep one registered texture and at most one detached presentation surface
        // of its size. Outstanding frames remain immutable across size changes.
        Target Prepare(int width, int height) {
            var desc = new D.Texture2DDescription {
                Width = width, Height = height, ArraySize = 1, MipLevels = 1, Format = X.Format.B8G8R8A8_UNorm,
                SampleDescription = new X.SampleDescription(1, 0), BindFlags = D.BindFlags.ShaderResource
            };
            if (scratch == null || scratchWidth != width || scratchHeight != height) {
                ReleaseTextures();
                var next = new D.Texture2D(device, desc);
                try {
                    IntPtr handle;
                    Check(cuGraphicsD3D11RegisterResource(out handle, next.NativePointer, 0), "cuGraphicsD3D11RegisterResource");
                    registration = handle;
                    scratch = next;
                    scratchWidth = width;
                    scratchHeight = height;
                } catch { next.Dispose(); throw; }
            }
            Target target = spare;
            spare = null;
            return target ?? new Target(device, d9, desc);
        }
        internal void Return(Target target) {
            if (!disposed && spare == null && scratch != null &&
                scratchWidth == target.Width && scratchHeight == target.Height)
                spare = target;
            else target.Dispose();
        }

        void Transfer(ulong pointer, IntPtr stream, int width, int height) {
            Check(cuGraphicsMapResources(1, ref registration, stream), "cuGraphicsMapResources");
            try {
                IntPtr array;
                Check(cuGraphicsSubResourceGetMappedArray(out array, registration, 0, 0), "cuGraphicsSubResourceGetMappedArray");
                ulong stride = (ulong)width * 4;
                var copy = new Copy2D {
                    SrcType = 2, SrcDevice = pointer, SrcPitch = stride, // CU_MEMORYTYPE_DEVICE
                    DstType = 3, DstArray = array,                     // CU_MEMORYTYPE_ARRAY
                    WidthBytes = stride, Height = (ulong)height
                };
                Check(cuMemcpy2DAsync_v2(ref copy, stream), "cuMemcpy2DAsync");
            } finally {
                // Unmap orders all preceding CUDA stream work before subsequent D3D work.
                Check(cuGraphicsUnmapResources(1, ref registration, stream), "cuGraphicsUnmapResources");
            }
        }

        internal Frame Upload(ulong cudaPointer, IntPtr stream, int width, int height) {
            if (disposed) throw new ObjectDisposedException("Bridge");
            if (cudaPointer == 0) throw new ArgumentException("Missing BGRA device pointer.");
            if (width <= 0 || height <= 0 || width > 16384 || height > 16384)
                throw new NotSupportedException("Image exceeds D3D11 feature level 11 texture dimensions.");
            CheckContext();
            Target target = Prepare(width, height);
            try {
                Transfer(cudaPointer, stream, width, height);
                context.CopyResource(scratch, target.Texture);
                context.End(fence);
                context.Flush();
                var clock = Stopwatch.StartNew();
                int done;
                while (!context.GetData(fence, D.AsynchronousFlags.DoNotFlush, out done) || done == 0)
                    WaitForGpu(clock);
                return new Frame(this, target);
            } catch { target.Dispose(); throw; }
        }

        // Worker-only watchdog for a stalled driver. A timed-out output is
        // discarded and the caller can fall back without polling on the UI.
        internal static void WaitForGpu(Stopwatch clock) {
            long elapsed = clock.ElapsedMilliseconds;
            if (elapsed >= 5000) throw new TimeoutException("GPU image delivery did not complete.");
            if (elapsed < 2) Thread.Yield(); else Thread.Sleep(1);
        }

        internal void ReleaseTextures() {
            if (spare != null) { spare.Dispose(); spare = null; }
            if (registration != IntPtr.Zero) {
                // Cleanup might run on a non-CUDA thread. Push/pop preserve
                // that thread's previous CUDA context, including no context.
                IntPtr current;
                Check(cuCtxGetCurrent(out current), "cuCtxGetCurrent");
                bool switchContext = current != cudaContext;
                if (switchContext) Check(cuCtxPushCurrent_v2(cudaContext), "cuCtxPushCurrent");
                try {
                    Check(cuGraphicsUnregisterResource(registration), "cuGraphicsUnregisterResource");
                    registration = IntPtr.Zero;
                } finally {
                    if (switchContext) {
                        IntPtr popped;
                        Check(cuCtxPopCurrent_v2(out popped), "cuCtxPopCurrent");
                    }
                }
            }
            if (scratch != null) {
                scratch.Dispose();
                scratch = null;
                scratchWidth = scratchHeight = 0;
            }
        }

        public void Dispose() {
            if (disposed) return;
            disposed = true;
            try { ReleaseTextures(); }
            finally {
                foreach (var item in new IDisposable[] { scratch, d9, api, fence, context, device })
                    if (item != null) item.Dispose();
                scratch = null;
                scratchWidth = scratchHeight = 0;
            }
        }
    }

    // Only the designated back canvas is written. The dispatcher owns the
    // WPF image, workers own GPU copies.
    internal sealed class DisplayTarget {
        internal readonly D3DImage Image = new D3DImage();
        internal readonly int Width, Height;
        readonly N.DeviceEx device;
        N.Surface surface;
        N.Query fence;
        Task<bool> preparing;
        Task releasing;
        Action lost;
        bool bound, retiring;

        internal DisplayTarget(N.DeviceEx device, int width, int height, bool lazy = true) {
            if (device == null) throw new ArgumentNullException("device");
            if (width <= 0) throw new ArgumentOutOfRangeException("width");
            if (height <= 0) throw new ArgumentOutOfRangeException("height");
            this.device = device;
            Width = width;
            Height = height;
            if (!lazy) Allocate();
        }

        void Allocate() {
            var next = N.Surface.CreateRenderTarget(device, Width, Height, N.Format.A8R8G8B8,
                N.MultisampleType.None, 0, false);
            try {
                fence = new N.Query(device, N.QueryType.Event);
                surface = next;
            } catch { next.Dispose(); throw; }
        }

        // Borrow the immutable frame through the D3D9 fence even if the
        // navigation is canceled in the meantime. No D3D11 or CUDA here.
        void Copy(Frame frame) {
            if (surface == null) Allocate();
            int x = (Width - frame.Width) / 2, y = (Height - frame.Height) / 2;
            device.ColorFill(surface, new RawColorBGRA(0, 0, 0, 255));
            var dest = new RawRectangle(x, y, x + frame.Width, y + frame.Height);
            device.StretchRectangle(frame.Input, null, surface, dest, N.TextureFilter.None);
            fence.Issue(N.Issue.End);
            var clock = Stopwatch.StartNew();
            bool done;
            while (!fence.GetData(out done, true) || !done) Bridge.WaitForGpu(clock);
        }

        void FrontChanged(object sender, DependencyPropertyChangedEventArgs e) {
            if (bound && !retiring && !Image.IsFrontBufferAvailable && lost != null) lost();
        }

        internal Task<bool> Prepare(Frame frame, Func<bool> current, Action lost) {
            Image.VerifyAccess();
            if (retiring) throw new ObjectDisposedException("DisplayTarget");
            if (preparing != null && !preparing.IsCompleted)
                throw new InvalidOperationException("A GPU copy is already pending.");
            if (frame.DisplayDevice != device || frame.Width > Width || frame.Height > Height)
                throw new InvalidOperationException("Incompatible presentation target.");
            this.lost = lost;
            return preparing = PrepareCore(frame, current);
        }

        async Task<bool> PrepareCore(Frame frame, Func<bool> current) {
            var clock = Stopwatch.StartNew();
            while (!retiring && current()) {
                // .NET Framework 4.8's D3DImage increments its lock count even
                // when TryLock times out. Pair each return with Unlock.
                bool acquired = Image.TryLock(new Duration(TimeSpan.Zero));
                try {
                    if (acquired) {
                        if (!Image.IsFrontBufferAvailable) throw new InvalidOperationException("No WPF front buffer.");
                        await Task.Run(delegate { Copy(frame); });
                        // Process pending input before publishing, so a late
                        // frame cannot overwrite the user's latest selection.
                        await Dispatcher.Yield(DispatcherPriority.Background);
                        if (retiring || !current()) return false;
                        if (!Image.IsFrontBufferAvailable) throw new InvalidOperationException("WPF front buffer lost.");
                        if (!bound) {
                            Image.SetBackBuffer(D3DResourceType.IDirect3DSurface9, surface.NativePointer);
                            bound = true;
                            Image.IsFrontBufferAvailableChanged += FrontChanged;
                        }
                        Image.AddDirtyRect(new Int32Rect(0, 0, Width, Height));
                        return true;
                    }
                } finally { Image.Unlock(); }
                if (clock.ElapsedMilliseconds >= 3000) throw new TimeoutException("WPF back buffer busy.");
                await Task.Delay(1);
            }
            return false;
        }

        // Enter on the dispatcher. The caller awaits all slots before
        // disposing the bridge. Repeated releases share one completion.
        internal Task ReleaseAsync() {
            Image.VerifyAccess();
            if (releasing != null) return releasing;
            retiring = true;
            lost = null;
            var detach = Detach();
            var cleanup = detach.ContinueWith(delegate(Task _) {
                if (fence != null) fence.Dispose();
                if (surface != null) surface.Dispose();
            }, TaskScheduler.Default);
            return releasing = Task.WhenAll(detach, cleanup);
        }

        async Task Detach() {
            if (preparing != null && !preparing.IsCompleted) {
                // Prepare's caller handles copy failures. Detach must run
                // after that work has ended even when the copy failed.
                await Task.WhenAny(preparing);
            }
            preparing = null;
            if (!bound) return;
            Image.IsFrontBufferAvailableChanged -= FrontChanged;
            var clock = Stopwatch.StartNew();
            while (true) {
                bool acquired = Image.TryLock(new Duration(TimeSpan.Zero));
                try {
                    if (acquired) {
                        Image.SetBackBuffer(D3DResourceType.IDirect3DSurface9, IntPtr.Zero);
                        bound = false;
                        return;
                    }
                } finally { Image.Unlock(); }
                if (clock.ElapsedMilliseconds >= 3000) throw new TimeoutException("WPF detach timed out.");
                await Task.Delay(1);
            }
        }
    }
}
