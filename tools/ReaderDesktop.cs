using System;
using System.Collections.Generic;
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
    [DllImport("kernel32",SetLastError=true)]static extern uint WaitForSingleObject(IntPtr handle,uint milliseconds);
    [DllImport("kernel32",SetLastError=true)]static extern bool GetExitCodeProcess(IntPtr process,out int code);
    [DllImport("kernel32",SetLastError=true)]static extern uint ResumeThread(IntPtr thread);
    [DllImport("kernel32",SetLastError=true)]static extern bool TerminateProcess(IntPtr process,uint code);
    [DllImport("kernel32",SetLastError=true)]static extern IntPtr CreateJobObject(IntPtr security,string name);
    [DllImport("kernel32",SetLastError=true)]static extern bool AssignProcessToJobObject(IntPtr job,IntPtr process);
    [DllImport("kernel32",SetLastError=true)]static extern bool TerminateJobObject(IntPtr job,uint code);
    [DllImport("kernel32",SetLastError=true)]static extern bool SetInformationJobObject(IntPtr job,int kind,ref Limits limits,int size);
    [DllImport("kernel32",SetLastError=true)]static extern bool QueryInformationJobObject(IntPtr job,int kind,out Accounting info,int size,IntPtr returned);
    [DllImport("kernel32",SetLastError=true)]static extern bool QueryInformationJobObject(IntPtr job,int kind,IntPtr info,int size,IntPtr returned);
    [DllImport("kernel32",SetLastError=true)]static extern IntPtr OpenProcess(uint access,bool inherit,uint id);
    [DllImport("kernel32",SetLastError=true)]static extern bool IsProcessInJob(IntPtr process,IntPtr job,out bool member);
    [StructLayout(LayoutKind.Sequential)]
    struct Limits { // JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        public long ProcessTime,JobTime;
        public uint Flags;
        public UIntPtr MinWorkingSet,MaxWorkingSet;
        public uint ActiveProcesses;
        public UIntPtr Affinity;
        public uint Priority,Scheduling;
        public ulong ReadOps,WriteOps,OtherOps,ReadBytes,WriteBytes,OtherBytes;
        public UIntPtr ProcessLimit,JobLimit,ProcessPeak,JobPeak;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Accounting {
        public long User,Kernel,PeriodUser,PeriodKernel;
        public uint Faults,Total,Active,Terminated;
    }
    static bool Exited(IntPtr process,uint wait) {
        uint result=WaitForSingleObject(process,wait);
        if(result==258)return false;
        if(result!=0)throw new Win32Exception();
        return true;
    }
    // The job's active count can reach zero before a terminating child releases its files.
    // Pin only current job members for waiting. Never use a PID for termination.
    static void CollectMembers(IntPtr job,List<IntPtr> handles) {
        for(int bytes=256;;bytes=checked(bytes*2)) {
            IntPtr list=Marshal.AllocHGlobal(bytes);
            try {
                if(!QueryInformationJobObject(job,3,list,bytes,IntPtr.Zero)) {
                    if(Marshal.GetLastWin32Error()==234)continue; // ERROR_MORE_DATA
                    throw new Win32Exception();
                }
                int count=Marshal.ReadInt32(list,4);
                for(int i=0;i<count;i++) {
                    uint pid=(uint)Marshal.ReadIntPtr(list,8+i*IntPtr.Size).ToInt64();
                    IntPtr handle=OpenProcess(0x101000,false,pid); // SYNCHRONIZE | QUERY_LIMITED_INFORMATION
                    if(handle==IntPtr.Zero)continue; // Already gone or inaccessible. Job still owns termination.
                    bool member;
                    if(IsProcessInJob(handle,job,out member)&&member)handles.Add(handle);
                    else CloseHandle(handle);
                }
                return;
            } finally {Marshal.FreeHGlobal(list);}
        }
    }
    static void Finish(IntPtr job,IntPtr process,bool assigned) {
        if(!assigned) {
            if(!TerminateProcess(process,1))throw new Win32Exception();
        } else {
            var members=new List<IntPtr>();
            try {
                CollectMembers(job,members);
                if(!TerminateJobObject(job,1))throw new Win32Exception();
                var clock=System.Diagnostics.Stopwatch.StartNew();
                foreach(var handle in members)
                    if(!Exited(handle,(uint)Math.Max(0,10000-clock.ElapsedMilliseconds)))
                        throw new InvalidOperationException("Desktop child cleanup incomplete.");
                for(;;) {
                    Accounting info;
                    if(!QueryInformationJobObject(job,1,out info,Marshal.SizeOf(typeof(Accounting)),IntPtr.Zero))throw new Win32Exception();
                    if(info.Active==0)break;
                    if(clock.ElapsedMilliseconds>=10000)throw new InvalidOperationException("Desktop job cleanup incomplete.");
                    System.Threading.Thread.Sleep(10);
                }
            } finally {foreach(var handle in members)CloseHandle(handle);}
        }
        if(!Exited(process,10000))throw new InvalidOperationException("Desktop process cleanup incomplete.");
    }
    public static int Run(string app,string command) {
        return Run(app,command,null);
    }
    public static int Run(string app,string command,string samples) {
        return Run(app,command,samples,120000);
    }
    public static int Run(string app,string command,string samples,int timeoutMs) {
        if(timeoutMs<0)throw new ArgumentOutOfRangeException("timeoutMs");
        string name="BlinkReader"+Guid.NewGuid().ToString("N");
        IntPtr desktop=CreateDesktop(name,IntPtr.Zero,IntPtr.Zero,0,0x1ff,IntPtr.Zero);
        if(desktop==IntPtr.Zero)throw new Win32Exception();
        IntPtr job=IntPtr.Zero;
        try {
            job=CreateJobObject(IntPtr.Zero,null);
            if(job==IntPtr.Zero)throw new Win32Exception();
            var limits=new Limits {Flags=0x2000}; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
            if(!SetInformationJobObject(job,9,ref limits,Marshal.SizeOf(typeof(Limits))))throw new Win32Exception();
            var startup=new Startup {Size=Marshal.SizeOf(typeof(Startup)),Desktop=name};
            Child child;
            bool assigned=false;
            // CREATE_NO_WINDOW | CREATE_SUSPENDED. Even a fast cmd cannot fork before assignment.
            if(!CreateProcess(app,new StringBuilder(command),IntPtr.Zero,IntPtr.Zero,false,0x08000004,
                IntPtr.Zero,null,ref startup,out child))throw new Win32Exception();
            try {
                assigned=AssignProcessToJobObject(job,child.Process);
                if(!assigned)throw new Win32Exception();
                if(ResumeThread(child.Thread)==uint.MaxValue)throw new Win32Exception();
                if(string.IsNullOrEmpty(samples)) {
                    if(!Exited(child.Process,(uint)timeoutMs))throw new TimeoutException("Desktop test did not exit.");
                } else {
                    var clock=System.Diagnostics.Stopwatch.StartNew();
                    var rows=new StringBuilder("ms,private,ws,cpu\r\n");
                    using(var process=System.Diagnostics.Process.GetProcessById((int)child.ProcessId)) {
                        while(!Exited(child.Process,50)) {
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
            } finally {
                try {Finish(job,child.Process,assigned);}
                finally {CloseHandle(child.Thread);CloseHandle(child.Process);}
            }
        } finally {if(job!=IntPtr.Zero)CloseHandle(job);CloseDesktop(desktop);}
    }
}
