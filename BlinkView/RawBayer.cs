using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace BlinkView {
    // Optional only inside the isolated RAW process. This ABI is specific to
    // LibRaw 0.22.3's official x64 MSVC build. Its C++ methods are exported,
    // but they are not a stable C API. All AHD interpolation stays in the DLL.
    sealed class RawBayer {
        internal const int Interrupted = Int32.MinValue;
        const string Dll = "libraw.dll";
        const string Digest = "2C4DF36D9011267FD3FFD5C23E80D69D5F42C3D503F03AC02448F5C8A7FE0FA2";
        const string Fuji = "?is_fuji_rotated@LibRaw@@QEAAHXZ";
        const string InitLab = "?cielab@LibRaw@@IEAAXQEAGQEAF@Z";
        const string Border = "?border_interpolate@LibRaw@@IEAAXH@Z";
        const string InternalData = "?get_internal_data_pointer@LibRaw@@QEAAPEAUlibraw_internal_data_t@@XZ";
        const string Green = "?ahd_interpolate_green_h_and_v@LibRaw@@IEAAXHHPEAY2CAA@CAA@2G@Z";
        const string Colors = "?ahd_interpolate_r_and_b_and_convert_to_cielab@LibRaw@@IEAAXHHPEAY2CAA@CAA@2GPEAY2CAA@CAA@2F@Z";
        const string Homogeneity = "?ahd_interpolate_build_homogeneity_map@LibRaw@@IEAAXHHPEAY2CAA@CAA@2FPEAY1CAA@1D@Z";
        const string Merge = "?ahd_interpolate_combine_homogeneous_pixels@LibRaw@@IEAAXHHPEAY2CAA@CAA@2GPEAY1CAA@1D@Z";
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode)] static extern int GetModuleFileName(IntPtr module, StringBuilder path, int size);
        [DllImport("kernel32.dll", ExactSpelling=true)] static extern IntPtr GetProcAddress(IntPtr module, string name);
        [DllImport("kernel32.dll")] static extern IntPtr VirtualAlloc(IntPtr address, UIntPtr size, uint flags, uint protection);
        [DllImport("kernel32.dll")] static extern bool VirtualFree(IntPtr address, UIntPtr size, uint flags);
        [DllImport(Dll)] static extern IntPtr libraw_get_iparams(IntPtr raw);
        [DllImport(Dll)] static extern int libraw_get_iwidth(IntPtr raw);
        [DllImport(Dll)] static extern int libraw_get_iheight(IntPtr raw);
        [DllImport(Dll)] static extern float libraw_get_rgb_cam(IntPtr raw,int row,int col);
        [DllImport(Dll)] static extern void libraw_set_output_color(IntPtr raw,int color);
        [DllImport(Dll, EntryPoint=InternalData, ExactSpelling=true)] static extern IntPtr GetInternalData(IntPtr owner);
        [DllImport(Dll)] static extern void libraw_set_progress_handler(IntPtr raw, IntPtr callback, IntPtr data);
        [DllImport(Dll, EntryPoint=Fuji, ExactSpelling=true)] static extern int IsFujiRotated(IntPtr owner);
        [DllImport(Dll, EntryPoint=InitLab, ExactSpelling=true)] static extern void InitializeLab(IntPtr owner, IntPtr rgb, IntPtr lab);
        [DllImport(Dll, EntryPoint=Border, ExactSpelling=true)] static extern void FillBorder(IntPtr owner, int border);
        [DllImport(Dll, EntryPoint=Green, ExactSpelling=true)] static extern void InterpolateGreen(IntPtr owner, int y, int x, IntPtr rgb);
        [DllImport(Dll, EntryPoint=Colors, ExactSpelling=true)] static extern void InterpolateColors(IntPtr owner, int y, int x, IntPtr rgb, IntPtr lab);
        [DllImport(Dll, EntryPoint=Homogeneity, ExactSpelling=true)] static extern void MakeMap(IntPtr owner, int y, int x, IntPtr lab, IntPtr map);
        [DllImport(Dll, EntryPoint=Merge, ExactSpelling=true)] static extern void Combine(IntPtr owner, int y, int x, IntPtr rgb, IntPtr map);

        // libraw_types.h: libraw_data_t.parent_class, LibRaw::callbacks,
        // libraw_callbacks_t.{progress_cb,progresscb_data,pre_interpolate_cb,interpolate_bayer_cb}.
        const int Parent = 0x5d280, Callbacks = 0xbb8f8;
        const int Progress = Callbacks + 2*8, Context = Progress + 8;
        const int Before = Callbacks + 13*8, Bayer = Callbacks + 14*8;
        const int Side = 512, Step = Side - 6;
        internal const int ScratchBytes = 26 * Side * Side;
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void ProcessStep(IntPtr owner);
        readonly IntPtr raw, owner;
        const int BeforeColor = Callbacks + 17*8;
        readonly ProcessStep prepare, interpolate, color;
        readonly int limit;
        IntPtr[] buffers;
        int rows, cols;
        bool failed;

        static readonly Lazy<bool> supported = new Lazy<bool>(CheckLibrary);
        static bool CheckLibrary() {
            try {
                if(IntPtr.Size != 8) return false;
                var mod = GetModuleHandle(Dll);
                var path = new StringBuilder(32768);
                int size = mod == IntPtr.Zero ? 0 : GetModuleFileName(mod, path, path.Capacity);
                if(size <= 0 || size >= path.Capacity) return false;
                using(var stream = File.OpenRead(path.ToString()))
                using(var sha = SHA256.Create())
                    if(BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "") != Digest) return false;
                foreach(string name in new[]{ Fuji, InitLab, Border, Green, Colors, Homogeneity, Merge })
                    if(GetProcAddress(mod, name) == IntPtr.Zero) return false;
                return true;
            } catch(Exception) { return false; }
        }

        RawBayer(IntPtr raw, int limit) {
            this.raw = raw;
            this.limit = limit;
            owner = Marshal.ReadIntPtr(raw, Parent);
            prepare = Prepare;
            interpolate = Interpolate;
            color = BeforeConvert;
        }
        bool Layout() {
            if(owner != IntPtr.Subtract(raw, 8) || libraw_get_iparams(raw) != IntPtr.Add(raw, 192) ||
               Marshal.ReadIntPtr(owner, Before) != IntPtr.Zero || Marshal.ReadIntPtr(owner, Bayer) != IntPtr.Zero) return false;
            // Recheck the callback block through a public setter, restoring any
            // existing progress observer before the first processing instruction.
            var cb = Marshal.ReadIntPtr(owner, Progress);
            var data = Marshal.ReadIntPtr(owner, Context);
            libraw_set_progress_handler(raw, IntPtr.Zero, raw);
            bool ok = Marshal.ReadIntPtr(owner, Progress) == IntPtr.Zero && Marshal.ReadIntPtr(owner, Context) == raw;
            libraw_set_progress_handler(raw, cb, data);
            return ok && Marshal.ReadIntPtr(owner, Progress) == cb && Marshal.ReadIntPtr(owner, Context) == data;
        }
        void Prepare(IntPtr instance) {
            try {
                // dcraw_process.cpp selects AHD for default quality (-1)
                // only if fuji_width is zero. Preserve explicit quality choices.
                if(instance != owner || IsFujiRotated(owner) != 0 ||
                   Marshal.ReadInt32(raw, 5232 + 216) != -1) return;
                // pre_interpolate() has merged the two greens. Allow only
                // RGGB, BGGR, GRBG and GBRG. X-Trans and odd mosaics stay native.
                IntPtr info = libraw_get_iparams(raw);
                uint pattern = unchecked((uint)Marshal.ReadInt32(info, 344));
                if(Marshal.ReadInt32(info, 340) != 3 ||
                   (pattern != 0x94949494u && pattern != 0x16161616u &&
                    pattern != 0x61616161u && pattern != 0x49494949u)) return;
                int width = libraw_get_iwidth(raw), height = libraw_get_iheight(raw);
                if(width <= 10 || height <= 10 || width != (ushort)Marshal.ReadInt16(raw, 14) ||
                   height != (ushort)Marshal.ReadInt16(raw, 12) || Marshal.ReadIntPtr(raw) == IntPtr.Zero) return;
                rows = (height - 7 + Step - 1)/Step;
                cols = (width - 7 + Step - 1)/Step;
                int count = Math.Min(limit, ((rows+1)/2) * ((cols+1)/2));
                if(count < 2) return;
                buffers = new IntPtr[count];
                for(int i=0; i<count; ++i) {
                    buffers[i] = VirtualAlloc(IntPtr.Zero, (UIntPtr)ScratchBytes, 0x3000, 0x04);
                    if(buffers[i] == IntPtr.Zero) { Release(); return; }
                }
                Marshal.WriteIntPtr(owner, Bayer, Marshal.GetFunctionPointerForDelegate(interpolate));
            } catch(Exception) { Release(); } // not installed, keep native AHD
        }
        void Interpolate(IntPtr instance) {
            failed = true; // never publish partially processed pixels
            if(instance != owner || buffers == null) return;
            try {
                // The LibRaw instance owns the AHD lab table. Initialize it
                // and the five-pixel border once before any parallel reads.
                InitializeLab(owner, IntPtr.Zero, IntPtr.Zero);
                FillBorder(owner, 5);
                // Tiles have a six-pixel halo. Split into four parity groups so
                // read halos never overlap a concurrent tile's output region.
                for(int phase=0; phase<4; phase++) {
                    int row = phase >> 1, col = phase & 1;
                    int nx = (cols+1-col)/2, ny = (rows+1-row)/2;
                    int jobs = nx*ny, lanes = Math.Min(jobs, buffers.Length);
                    int pending = -1;
                    Parallel.For(0, lanes, delegate(int lane) {
                        IntPtr rgb = buffers[lane];
                        IntPtr lab = IntPtr.Add(rgb, 12*Side*Side);
                        IntPtr map = IntPtr.Add(lab, 12*Side*Side);
                        int i;
                        while((i=System.Threading.Interlocked.Increment(ref pending))<jobs) {
                            int y = 2 + (row + 2*(i/nx))*Step;
                            int x = 2 + (col + 2*(i%nx))*Step;
                            InterpolateGreen(owner, y, x, rgb);
                            InterpolateColors(owner, y, x, rgb, lab);
                            MakeMap(owner, y, x, lab, map);
                            Combine(owner, y, x, rgb, map);
                        }
                    });
                }
                failed = false;
            } catch(Exception) { } // do not unwind through native frames
        }
        // sRGB in this build uses the camera's 3x3 matrix unchanged. Apply
        // it on independent strips after AHD. LibRaw still computes the
        // global histogram, auto-brightness, gamma curve and orientation.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        static int Channel(float a,float b,float c,int r,int g,int blue) {
            int v=(int)(a*r+b*g+c*blue);
            return v<0?0:v>65535?65535:v;
        }
        unsafe void BeforeConvert(IntPtr instance) {
#if RAW_PHASES
            if(ObserveColor!=null)ObserveColor();
#endif
            if(failed || buffers==null || instance!=owner)return;
            try {
                IntPtr data=GetInternalData(owner);
                // internal_data_t (64 bytes), mix_green, raw_color. Only
                // convert ordinary three-colour Bayer with sRGB requested.
                int w=libraw_get_iwidth(raw),h=libraw_get_iheight(raw);
                IntPtr pixels=Marshal.ReadIntPtr(raw);
                if(data==IntPtr.Zero || Marshal.ReadInt32(data,68)!=0 ||
                   Marshal.ReadInt32(raw,5232+160)!=1 || Marshal.ReadInt32(libraw_get_iparams(raw),340)!=3 ||
                   w!=(ushort)Marshal.ReadInt16(raw,14) || h!=(ushort)Marshal.ReadInt16(raw,12) ||
                   pixels==IntPtr.Zero || w<=10 || h<=10 || (long)w*h>Int32.MaxValue/4)return;
                float a=libraw_get_rgb_cam(raw,0,0),b=libraw_get_rgb_cam(raw,0,1),c=libraw_get_rgb_cam(raw,0,2);
                float d=libraw_get_rgb_cam(raw,1,0),e=libraw_get_rgb_cam(raw,1,1),f=libraw_get_rgb_cam(raw,1,2);
                float g=libraw_get_rgb_cam(raw,2,0),k=libraw_get_rgb_cam(raw,2,1),m=libraw_get_rgb_cam(raw,2,2);
                int lanes=Math.Min(h,buffers.Length);
                Parallel.For(0,lanes,delegate(int i) {
                    ushort* p=(ushort*)pixels+(int)((long)h*i/lanes)*w*4;
                    ushort* end=(ushort*)pixels+(int)((long)h*(i+1)/lanes)*w*4;
                    for(;p<end;p+=4) {
                        int red=p[0],green=p[1],blue=p[2];
                        p[0]=(ushort)Channel(a,b,c,red,green,blue);
                        p[1]=(ushort)Channel(d,e,f,red,green,blue);
                        p[2]=(ushort)Channel(g,k,m,red,green,blue);
                    }
                });
                libraw_set_output_color(raw,0);
                if(Marshal.ReadInt32(raw,5232+160)!=0)failed=true;
            } catch(Exception) { failed=true; }
        }
#if RAW_PHASES
        internal static Action ObserveColor;
#endif
        void Release() {
            if(buffers == null) return;
            foreach(var p in buffers) if(p != IntPtr.Zero) VirtualFree(p, UIntPtr.Zero, 0x8000);
            buffers = null;
        }
        internal static int Process(IntPtr raw, Func<IntPtr,int> process, int maxWorkers, long scratchRoomBytes, out int workers) {
            workers = 0;
            int limit = (int)Math.Min(maxWorkers, Math.Max(0L, scratchRoomBytes)/ScratchBytes);
            if(limit < 2 || !supported.Value) return process(raw);
            var state = new RawBayer(raw, limit);
            if(!state.Layout()) return process(raw);
            bool useColor=Marshal.ReadIntPtr(state.owner,BeforeColor)==IntPtr.Zero &&
                GetProcAddress(GetModuleHandle(Dll),InternalData)!=IntPtr.Zero;
            try {
                if(useColor)Marshal.WriteIntPtr(state.owner,BeforeColor,Marshal.GetFunctionPointerForDelegate(state.color));
                Marshal.WriteIntPtr(state.owner, Before, Marshal.GetFunctionPointerForDelegate(state.prepare));
                int result = process(raw);
                if(state.failed) return Interrupted;
                if(state.buffers != null) workers = state.buffers.Length;
                return result;
            } finally {
                if(useColor)Marshal.WriteIntPtr(state.owner,BeforeColor,IntPtr.Zero);
                Marshal.WriteIntPtr(state.owner, Bayer, IntPtr.Zero);
                Marshal.WriteIntPtr(state.owner, Before, IntPtr.Zero);
                state.Release();
                GC.KeepAlive(state);
            }
        }
    }
}
