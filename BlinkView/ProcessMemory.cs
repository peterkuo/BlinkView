using System;
using System.Runtime.InteropServices;

namespace BlinkView {
    // Query this process only. On .NET Framework Process.Refresh followed by
    // PrivateMemorySize64 can walk the system process list on the calling thread.
    static class ProcessMemory {
        [StructLayout(LayoutKind.Sequential)]
        struct Counters {
            public uint Size, PageFaultCount;
            public UIntPtr PeakWorkingSet, WorkingSet, PeakPagedPool, PagedPool;
            public UIntPtr PeakNonPagedPool, NonPagedPool, Pagefile, PeakPagefile, PrivateUsage;
        }
        [DllImport("kernel32.dll")]
        static extern IntPtr GetCurrentProcess();
        [DllImport("psapi.dll")]
        static extern bool GetProcessMemoryInfo(IntPtr process,out Counters counters,uint bytes);
        static readonly uint size=(uint)Marshal.SizeOf(typeof(Counters));

        public static bool TryRead(out long workingSet,out long privateBytes) {
            Counters data;
            if(GetProcessMemoryInfo(GetCurrentProcess(),out data,size)) {
                workingSet=(long)data.WorkingSet.ToUInt64();
                privateBytes=(long)data.PrivateUsage.ToUInt64();
                return true;
            }
            workingSet=privateBytes=0;
            return false;
        }
    }
}
