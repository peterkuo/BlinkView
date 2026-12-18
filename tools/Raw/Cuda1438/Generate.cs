// Build-only NVRTC helper. BlinkView loads the resulting PTX via the driver.
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

internal static class Generate {
    const string Compiler = "nvrtc64_120_0.dll";
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode)]
    static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);
    [DllImport(Compiler)] static extern int nvrtcCreateProgram(out IntPtr program, string source, string name, int count, IntPtr headers, IntPtr names);
    [DllImport(Compiler)] static extern int nvrtcCompileProgram(IntPtr program, int count, string[] options);
    [DllImport(Compiler)] static extern int nvrtcGetProgramLogSize(IntPtr program, out UIntPtr size);
    [DllImport(Compiler)] static extern int nvrtcGetProgramLog(IntPtr program, [Out] byte[] log);
    [DllImport(Compiler)] static extern int nvrtcGetPTXSize(IntPtr program, out UIntPtr size);
    [DllImport(Compiler)] static extern int nvrtcGetPTX(IntPtr program, [Out] byte[] ptx);
    [DllImport(Compiler)] static extern int nvrtcDestroyProgram(ref IntPtr program);

    static void Check(int status) {
        if (status != 0) throw new InvalidOperationException("NVRTC status " + status);
    }
    static int Main(string[] args) {
        try {
            foreach (string dll in new[] { "nvrtc-builtins64_129.dll", Compiler })
                if (LoadLibraryEx(Path.Combine(args[0],dll), IntPtr.Zero, 0x900) == IntPtr.Zero)
                    throw new DllNotFoundException(dll);
            string source = (File.ReadAllText(args[1]) + "\n" + File.ReadAllText(args[2])).Replace("\r\n","\n");
            IntPtr program;
            Check(nvrtcCreateProgram(out program, source, "ahd.cu", 0, IntPtr.Zero, IntPtr.Zero));
            try {
                UIntPtr length;
                var options = new[] { "--gpu-architecture=compute_75", "--fmad=false" };
                int status = nvrtcCompileProgram(program, options.Length, options);
                if (status != 0) {
                    Check(nvrtcGetProgramLogSize(program, out length));
                    var log = new byte[checked((int)length.ToUInt64())];
                    Check(nvrtcGetProgramLog(program, log));
                    throw new InvalidOperationException("NVRTC " + status + " " + Encoding.UTF8.GetString(log).TrimEnd('\0'));
                }
                Check(nvrtcGetPTXSize(program, out length));
                var ptx = new byte[checked((int)length.ToUInt64())];
                Check(nvrtcGetPTX(program, ptx));
                File.WriteAllBytes(args[3], ptx);
                return 0;
            } finally { nvrtcDestroyProgram(ref program); }
        } catch (Exception e) { File.WriteAllText(args[3]+".log", e.ToString()); return 1; }
    }
}
