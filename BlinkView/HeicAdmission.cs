using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using X = SharpDX.DXGI;

namespace BlinkView {
    // Loader decides which photos to request. This gate owns only the hardware
    // phase, shared by both formats, grid and single view, CUVID and D3D11VA.
    // Never call a driver or acquire Loader.gate under this lock. A promotion
    // check only reads the volatile subscriber of the matching request.
    sealed class HeicAdmission {
        internal sealed class Request {
            internal int Priority, Ceiling, Mode, Cohort;
            internal Func<bool> Promoted;
            internal bool Waiting,Aggressive,Tight,Probe;
            internal int Rank {get {return Promoted!=null && Promoted()?2:Priority;}}
        }
        readonly object sync=new object();
        readonly List<Request> queue=new List<Request>();
        readonly int calibration;
        // Start between the small HEVC and larger AV1 cohorts seen in the
        // calibration sweep. The seed is neither a reservation nor a maximum.
        readonly DecodeConcurrency rate=new DecodeConcurrency(3);
        int active,probes;
        readonly Func<double> clock;
        internal HeicAdmission(int initial):this(initial,null) {}
        internal HeicAdmission(int initial,Func<double> clock) {calibration=initial;this.clock=clock;}
        double Now {get {return clock!=null?clock():Stopwatch.GetTimestamp()/(double)Stopwatch.Frequency;}}
        int Target {get {return calibration>0?calibration:rate.Target;}}
        internal int Limit {get {lock(sync)return Target;}}
        internal int Waiting {get {lock(sync)return queue.Count;}}
        internal int Active {get {lock(sync)return active;}}
        void Wake() {lock(sync)Monitor.PulseAll(sync);}
        bool Turn(Request work) {
            if(active>=Math.Min(Target,work.Ceiling))return false;
            int rank=work.Rank;
            bool earlier=true;
            foreach(var other in queue) {
                if(other==work){earlier=false;continue;}
                if(active>=other.Ceiling)continue;
                int value=other.Rank;
                if(value>rank || (value==rank && earlier))return false;
            }
            return true;
        }
        internal Request Enter(int priority,Func<bool> promoted,int mode,int cpus,bool pressure,
                              long available,long workspace,CancellationToken token,bool probe=false) {
            token.ThrowIfCancellationRequested();
            int ceiling=Math.Max(1,cpus);
            // Predict the cost of ADDING a decoder. Do not charge a resident
            // surface twice. No telemetry means learn from completed frames.
            bool tight=pressure || (available>=0 && available<workspace);
            var item=new Request {Priority=priority,Promoted=promoted,Mode=mode,Tight=tight};
            using(token.Register(Wake)) {
                lock(sync) {
                    if(tight || mode==ResourcePolicy.Economy) {
                        ceiling=1;
                        rate.Interrupt(Now,true);
                    } else if(available>=0 && workspace>0)
                        ceiling=(int)Math.Min(ceiling,active+Math.Max(1,available/workspace));
                    item.Ceiling=ceiling;
                    rate.Constrain(ceiling);
                    queue.Add(item);
                    try {
                        while(!Turn(item)) {
                            token.ThrowIfCancellationRequested();
                            item.Waiting=true;
                            HeicFastDecoder.PeakWaiting=Math.Max(HeicFastDecoder.PeakWaiting,queue.Count);
                            Monitor.Wait(sync);
                        }
                        token.ThrowIfCancellationRequested();
                        item.Cohort=rate.Admit(Now,++active);
                        item.Probe=probe;
                        if(probe)probes++;
                        // Admit can restore the initial seed after a long idle.
                        rate.Constrain(ceiling);
                        HeicFastDecoder.PeakHardware=Math.Max(HeicFastDecoder.PeakHardware,active);
                        return item;
                    } finally {
                        queue.Remove(item);
                        Monitor.PulseAll(sync);
                    }
                }
            }
        }
        internal void Leave(Request item,bool good,bool failed=false) {
            lock(sync) {
                int old=Target;
                if(good)HeicFastDecoder.HardwareCompleted++;
                if(probes>0)rate.DiscardInterval();
                else if(calibration==0) {
                    if(!good)rate.Interrupt(Now,failed);
                    else rate.Finish(Now,item.Cohort,active,true,queue.Count>0,
                        item.Ceiling,item.Mode,true,item.Aggressive);
                    if(Target>old)HeicFastDecoder.HardwareTrials++;
                }
                if(item.Probe)probes--;
                active--;
                Monitor.PulseAll(sync);
            }
        }
    }

    // NVML's free bytes include other applications. Only trust a unique
    // NVIDIA adapter. For the default D3D11 device use the DXGI local budget.
    static class HeicDeviceRoom {
        [StructLayout(LayoutKind.Sequential)]
        struct Usage {public uint version;public ulong total,reserved,free,used;}
        [DllImport("nvml.dll"),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int nvmlInit_v2();
        [DllImport("nvml.dll"),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int nvmlDeviceGetCount_v2(out uint count);
        [DllImport("nvml.dll"),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int nvmlDeviceGetHandleByIndex_v2(uint index,out IntPtr device);
        [DllImport("nvml.dll"),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int nvmlDeviceGetMemoryInfo_v2(IntPtr device,ref Usage usage);
        static readonly Lazy<IntPtr> nv=new Lazy<IntPtr>(delegate {
            uint count;IntPtr device;
            try {
                if(nvmlInit_v2()==0 && nvmlDeviceGetCount_v2(out count)==0 && count==1 &&
                   nvmlDeviceGetHandleByIndex_v2(0,out device)==0)return device;
            } catch(Exception) {}
            return IntPtr.Zero;
        });
        static readonly Lazy<X.Adapter3> dx=new Lazy<X.Adapter3>(delegate {
            try {
                using(var factory=new X.Factory1())
                using(var adapter=factory.GetAdapter1(0))return adapter.QueryInterface<X.Adapter3>();
            } catch(Exception) {return null;}
        });
        internal static long Free(bool cuvid) {
            try {
                if(cuvid) {
                    var u=new Usage {version=(uint)Marshal.SizeOf(typeof(Usage))|(2u<<24)};
                    if(nv.Value!=IntPtr.Zero && nvmlDeviceGetMemoryInfo_v2(nv.Value,ref u)==0 && u.total>0)
                        return (long)u.free;
                } else if(dx.Value!=null) {
                    var info=dx.Value.QueryVideoMemoryInfo(0,X.MemorySegmentGroup.Local);
                    if(info.Budget>0)return Math.Max(0,info.Budget-info.CurrentUsage);
                }
            } catch(Exception) {}
            return -1;
        }
    }
}
