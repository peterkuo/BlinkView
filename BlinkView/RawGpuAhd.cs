// For the isolated, serial Bayer worker only. bvraw.dll is loaded by the
// worker before entry. Its AHD hook and camera colour tables are process-wide.
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace BlinkView {
    internal sealed class RawGpuAhd {
        const string Raw = "bvraw.dll", Driver = "nvcuda.dll";
        const string PtxSha256 = "B0A6226399895F7C7939951F79029F03BF07F1356D0269243D4BA9F72F855597";
        const int CurveBytes = 65536*4, ProfileBytes = CurveBytes+3*4*4;
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate int Hook(int phase, IntPtr frame, int width, int height, uint mask, IntPtr curve, IntPtr matrix);
        [DllImport(Raw, CallingConvention=CallingConvention.Cdecl)] static extern void bv_hook(Hook hook);
        [DllImport(Raw, CallingConvention=CallingConvention.Cdecl)] static extern int libraw_dcraw_process(IntPtr raw);
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode)] static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);
        [DllImport("kernel32.dll")] static extern bool FreeLibrary(IntPtr handle);
        [DllImport(Driver)] static extern int cuInit(uint flags);
        [DllImport(Driver)] static extern int cuDeviceGet(out int device, int ordinal);
        [DllImport(Driver)] static extern int cuDevicePrimaryCtxRetain(out IntPtr context, int device);
        [DllImport(Driver)] static extern int cuDevicePrimaryCtxRelease_v2(int device);
        [DllImport(Driver)] static extern int cuCtxPushCurrent_v2(IntPtr context);
        [DllImport(Driver)] static extern int cuCtxPopCurrent_v2(out IntPtr context);
        [DllImport(Driver)] static extern int cuModuleLoadData(out IntPtr module, byte[] ptx);
        [DllImport(Driver)] static extern int cuModuleGetFunction(out IntPtr kernel, IntPtr module, string name);
        [DllImport(Driver)] static extern int cuModuleUnload(IntPtr module);
        [DllImport(Driver)] static extern int cuMemGetInfo_v2(out UIntPtr free, out UIntPtr total);
        [DllImport(Driver)] static extern int cuMemAlloc_v2(out ulong ptr, UIntPtr bytes);
        [DllImport(Driver)] static extern int cuMemFree_v2(ulong ptr);
        [DllImport(Driver)] static extern int cuMemcpyHtoD_v2(ulong dst, IntPtr src, UIntPtr bytes);
        [DllImport(Driver)] static extern int cuMemcpyDtoH_v2(IntPtr dst, ulong src, UIntPtr bytes);
        [DllImport(Driver)] static extern int cuStreamSynchronize(IntPtr stream);
        [DllImport(Driver)] static extern int cuLaunchKernel(IntPtr kernel, uint gx, uint gy, uint gz, uint bx, uint by, uint bz,
            uint shared, IntPtr stream, IntPtr parameters, IntPtr extra);

        static readonly object Gate = new object();
        static RawGpuAhd worker;
        static bool incompatible;
        readonly IntPtr[] passes = new IntPtr[4];
        IntPtr driver, context, module;
        int device;
        ulong buffer;
        long capacity;
        bool done;
        Exception failure;

        // Called after dimensions are known, before unpack. No LibRaw state
        // is touched, so the caller can still use this file on the CPU. The
        // hook checks capacity again against the actual post-unpack shape.
        internal static bool TryPrepare(int width, int height) {
            if (!ValidShape(width,height)) return false;
            lock (Gate) {
                if (incompatible) return false;
                try {
                    if (worker == null) worker = new RawGpuAhd();
                    Check(cuCtxPushCurrent_v2(worker.context), "cuCtxPushCurrent");
                    try { worker.Reserve(width, height, checked(width*height*8)); }
                    finally { Pop(); }
                    return true;
                } catch (Exception ex) {
                    // A replacement driver or module requires a fresh worker.
                    // A transient allocation failure is retried on the next image.
                    incompatible=ex is DllNotFoundException || ex is EntryPointNotFoundException ||
                        ex is BadImageFormatException || ex is InvalidDataException || ex is FileNotFoundException;
                    Release(); return false;
                }
            }
        }
        static bool ValidShape(int width, int height) {
            return width > 10 && height > 10 && width <= ushort.MaxValue && height <= ushort.MaxValue &&
                8L*width*height <= int.MaxValue;
        }

        // Any exception or non-zero status invalidates the entire LibRaw
        // instance, including pixels already overwritten by a failed transfer.
        internal static int Develop(IntPtr raw) {
            if (raw == IntPtr.Zero) throw new ArgumentNullException("raw");
            lock (Gate) {
                if (worker == null) worker = new RawGpuAhd();
                try {
                    int status = worker.Process(raw);
                    if (status != 0) Release();
                    return status;
                } catch { Release(); throw; }
            }
        }
        internal static void Release() {
            lock (Gate) {
                var old = worker;
                worker = null;
                if (old != null) old.Close();
            }
        }
        static void Check(int status, string stage) {
            if (status != 0) throw new InvalidOperationException(stage + " failed, CUDA status " + status);
        }
        static byte[] LoadPtx() {
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "native", "bayer", "ahd.ptx");
            byte[] ptx;
            using (var input = File.OpenRead(path))
            using (var reader = new BinaryReader(input)) {
                if (input.Length != 33840) throw new InvalidDataException("Invalid AHD module size");
                ptx = reader.ReadBytes((int)input.Length);
            }
            using (var sha = SHA256.Create())
                if (BitConverter.ToString(sha.ComputeHash(ptx)).Replace("-", "") != PtxSha256)
                    throw new InvalidDataException("Unexpected AHD module");
            return ptx;
        }
        RawGpuAhd() {
            if (IntPtr.Size != 8) throw new PlatformNotSupportedException();
            byte[] ptx = LoadPtx();
            driver = LoadLibraryEx(Path.Combine(Environment.SystemDirectory, Driver), IntPtr.Zero, 0x900);
            if (driver == IntPtr.Zero) throw new DllNotFoundException(Driver);
            try {
                Check(cuInit(0), "cuInit");
                Check(cuDeviceGet(out device, 0), "cuDeviceGet");
                Check(cuDevicePrimaryCtxRetain(out context, device), "cuDevicePrimaryCtxRetain");
                Check(cuCtxPushCurrent_v2(context), "cuCtxPushCurrent");
                try {
                    Check(cuModuleLoadData(out module, ptx), "cuModuleLoadData");
                    var names = new[] { "greens", "colours", "homogeneity", "merge" };
                    for (int i=0; i<passes.Length; i++)
                        Check(cuModuleGetFunction(out passes[i], module, names[i]), names[i]);
                } finally { Pop(); }
            } catch { Close(); throw; }
        }
        static void Pop() {
            IntPtr old;
            Check(cuCtxPopCurrent_v2(out old), "cuCtxPopCurrent");
        }
        void Close() {
            // A device fault can also invalidate a cleanup call. Never report
            // success from the interrupted frame, or reset another CUDA user.
            try {
                if (context != IntPtr.Zero) {
                    try {
                        if (cuCtxPushCurrent_v2(context) == 0) {
                            try {
                                if (buffer != 0) cuMemFree_v2(buffer);
                                if (module != IntPtr.Zero) cuModuleUnload(module);
                            } finally { Pop(); }
                        }
                    } finally { cuDevicePrimaryCtxRelease_v2(device); }
                }
            } catch (Exception) {
                // Worker teardown is the last resort for a failed driver.
            } finally { if (driver != IntPtr.Zero) FreeLibrary(driver); }
        }
        int Process(IntPtr raw) {
            done = false;
            failure = null;
            Hook callback = OnStage;
            bv_hook(callback);
            try {
                int status = libraw_dcraw_process(raw);
                if (failure != null) throw new InvalidOperationException("GPU AHD failed", failure);
                if (status == 0 && !done) throw new InvalidDataException("Missing AHD stage");
                return status;
            } finally {
                bv_hook(null);
                GC.KeepAlive(callback);
            }
        }
        int OnStage(int phase, IntPtr image, int w, int h, uint mask, IntPtr curve, IntPtr matrix) {
            try {
                if (phase == 0) return 0;
                if (phase != 1 || done || image == IntPtr.Zero || curve == IntPtr.Zero || matrix == IntPtr.Zero ||
                    !ValidShape(w,h) ||
                    (mask != 0x94949494 && mask != 0x16161616 && mask != 0x61616161 && mask != 0x49494949))
                    throw new InvalidDataException("Unsupported AHD input");
                Check(cuCtxPushCurrent_v2(context), "cuCtxPushCurrent");
                try { Interpolate(image, w, h, mask, curve, matrix); }
                finally { Pop(); }
                done = true;
                return 1;
            } catch (Exception ex) {
                // Never unwind through native code. The bridge aborts LibRaw.
                failure = ex;
                return -1;
            }
        }
        // Keep the original CFA values in a single frame, and only a strip
        // of intermediates. Six rows of halo cover all three neighbour passes.
        // Leave room for one BGRA result, charged only during this operation.
        // Under pressure reduce strip height before declining the allocation.
        // The caller has already reserved the output allowance. The remaining
        // GPU budget covers exactly one profile, ushort4 frame and scratch.
        internal static int BandRows(int w, int h, long available) {
            long room = available - ProfileBytes - 8L*w*h;
            if (room <= 0) return 0;
            int limit = Math.Min(1024, h-10);
            long rows = room/(26L*w) - 6;
            if (rows >= limit) return limit;
            return rows < 8 ? 0 : (int)(rows/8)*8;
        }
        static long FreeBytes() {
            UIntPtr free, total;
            Check(cuMemGetInfo_v2(out free, out total), "cuMemGetInfo");
            return checked((long)free.ToUInt64());
        }
        int Reserve(int w, int h, int bytes) {
            long free = FreeBytes() - bytes/2; // BGRA display headroom
            int band;
            if (buffer != 0) {
                band = BandRows(w, h, capacity);
                if (band > 0 && free >= 0 && band == BandRows(w, h, checked(free+capacity))) return band;
                Check(cuMemFree_v2(buffer), "cuMemFree");
                buffer = 0;
                capacity = 0;
                free = FreeBytes() - bytes/2;
            }
            band = BandRows(w, h, free);
            if (band == 0) throw new OutOfMemoryException("Insufficient GPU memory for AHD");
            long requested = ProfileBytes + bytes + 26L*w*(band+6);
            ulong allocation;
            Check(cuMemAlloc_v2(out allocation, new UIntPtr((ulong)requested)), "cuMemAlloc");
            buffer = allocation;
            capacity = requested;
            return band;
        }
        unsafe void Interpolate(IntPtr image, int w, int h, uint pattern, IntPtr curve, IntPtr matrix) {
            int bytes = checked(w*h*8);
            int band = Reserve(w,h,bytes);
            ulong profile = buffer, frame = buffer + ProfileBytes, work = frame + (uint)bytes;
            Check(cuMemcpyHtoD_v2(profile, curve, (UIntPtr)CurveBytes), "AHD curve");
            Check(cuMemcpyHtoD_v2(profile+CurveBytes, matrix, (UIntPtr)48), "AHD matrix");
            Check(cuMemcpyHtoD_v2(frame, image, (UIntPtr)bytes), "AHD upload");
            int rows=0, origin=0;
            IntPtr* args = stackalloc IntPtr[7];
            args[0]=(IntPtr)(&profile);args[1]=(IntPtr)(&frame);args[2]=(IntPtr)(&w);
            args[3]=(IntPtr)(&rows);args[4]=(IntPtr)(&origin);args[5]=(IntPtr)(&pattern);args[6]=(IntPtr)(&work);
            for (int y=5; y<h-5; y+=band) {
                origin = y-3;
                rows = Math.Min(band, h-5-y)+6;
                foreach (var kernel in passes)
                    Check(cuLaunchKernel(kernel, (uint)((w+31)/32), (uint)((rows+7)/8), 1, 32, 8, 1, 0,
                        IntPtr.Zero, (IntPtr)args, IntPtr.Zero), "AHD kernel");
            }
            Check(cuStreamSynchronize(IntPtr.Zero), "AHD completion");
            Check(cuMemcpyDtoH_v2(image, frame, (UIntPtr)bytes), "AHD download");
        }
    }
}
