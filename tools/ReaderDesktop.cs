using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

// Run the benchmark on a non-input desktop in the current Windows session.
public static class ReaderDesktop {
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
    struct Startup {
        public int Size;
        public string Reserved,Desktop,Title;
        public int X,Y,Width,Height,Columns,Rows,Fill,Flags;
        public short Show,ReservedSize;
        public IntPtr ReservedBytes,Input,Output,Error;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Child {public IntPtr Process,Thread;public uint ProcessId,ThreadId;}
    [DllImport("user32",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern IntPtr CreateDesktop(string name,IntPtr device,IntPtr mode,int flags,int access,IntPtr security);
    [DllImport("user32")]static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("kernel32",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool CreateProcess(string app,StringBuilder command,IntPtr processSecurity,IntPtr threadSecurity,
        bool inherit,int flags,IntPtr environment,string directory,ref Startup startup,out Child child);
    [DllImport("kernel32")]static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32")]static extern uint WaitForSingleObject(IntPtr handle,uint milliseconds);
    [DllImport("kernel32")]static extern bool GetExitCodeProcess(IntPtr process,out int code);
    public static int Run(string app,string command) {
        return Run(app,command,null);
    }
    public static int Run(string app,string command,string samples) {
        return Run(app,command,samples,120000);
    }
    public static int Run(string app,string command,string samples,int timeoutMs) {
        string name="BlinkReader"+Guid.NewGuid().ToString("N");
        IntPtr desktop=CreateDesktop(name,IntPtr.Zero,IntPtr.Zero,0,0x1ff,IntPtr.Zero);
        if(desktop==IntPtr.Zero)throw new Win32Exception();
        try {
            var startup=new Startup {Size=Marshal.SizeOf(typeof(Startup)),Desktop=name};
            Child child;
            if(!CreateProcess(app,new StringBuilder(command),IntPtr.Zero,IntPtr.Zero,false,0x08000000,
                IntPtr.Zero,null,ref startup,out child))throw new Win32Exception();
            try {
                if(string.IsNullOrEmpty(samples)) {
                    if(WaitForSingleObject(child.Process,(uint)timeoutMs)!=0)throw new TimeoutException("Desktop test did not exit.");
                } else {
                    var clock=System.Diagnostics.Stopwatch.StartNew();
                    var rows=new StringBuilder("ms,private,ws,cpu\r\n");
                    using(var process=System.Diagnostics.Process.GetProcessById((int)child.ProcessId)) {
                        while(WaitForSingleObject(child.Process,50)!=0) {
                            if(clock.ElapsedMilliseconds>timeoutMs)throw new TimeoutException("Benchmark child did not exit.");
                            process.Refresh();
                            try {
                                rows.AppendFormat(System.Globalization.CultureInfo.InvariantCulture,"{0},{1},{2},{3}\r\n",
                                    clock.ElapsedMilliseconds,process.PrivateMemorySize64,process.WorkingSet64,process.TotalProcessorTime.TotalMilliseconds);
                            } catch(InvalidOperationException) {if(!process.HasExited)throw;}
                        }
                    }
                    System.IO.File.WriteAllText(samples,rows.ToString());
                }
                int code;if(!GetExitCodeProcess(child.Process,out code))throw new Win32Exception();
                return code;
            } finally {CloseHandle(child.Thread);CloseHandle(child.Process);}
        } finally {CloseDesktop(desktop);}
    }
}
