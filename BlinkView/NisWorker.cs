using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows.Media.Imaging;
namespace BlinkView {
    sealed class NisJob {
        public BitmapSource Bitmap; public int Width,Height,Strength,Ticket;
        public int CropX,CropY,CropWidth,CropHeight;public Func<BitmapSource> Input;
    }
    // All surfaces in one viewer share one GPU device and a fair, bounded queue.
    // Each surface has at most one queued request; replacing a request invalidates its old result.
    sealed class NisWorker : IDisposable {
        static readonly object registryGate=new object();
        static readonly Dictionary<IntPtr,Pool> pools=new Dictionary<IntPtr,Pool>();
        readonly Pool pool;
        readonly Action<NisJob,NisFrame,string> deliver;
        int generation;
        bool stopped;
        sealed class Work { public NisWorker Owner; public NisJob Job; }
        sealed class Pool {
            public readonly object Gate=new object();
            public readonly LinkedList<Work> Queue=new LinkedList<Work>();
            public readonly IntPtr Window;
            public int Users;
            public bool Stopped;
            public Pool(IntPtr window) {
                Window=window;
                var thread=new Thread(Loop) { IsBackground=true,Name="BlinkView shared NIS GPU",Priority=ThreadPriority.BelowNormal };
                if(Environment.OSVersion.Platform==PlatformID.Win32NT) thread.SetApartmentState(ApartmentState.STA);thread.Start();
            }
            public void Remove(NisWorker owner) {
                var node=Queue.First;while(node!=null) { var next=node.Next;if(node.Value.Owner==owner) Queue.Remove(node);node=next; }
            }
            void Loop() {
                NisGpu gpu=null;
                try {
                    for(;;) {
                        Work work;
                        lock(Gate) { while(!Stopped && Queue.Count==0) Monitor.Wait(Gate);if(Stopped) return;work=Queue.First.Value;Queue.RemoveFirst(); }
                        var owner=work.Owner;var job=work.Job;NisFrame frame=null;string error=null;
                        try {
                            if(owner.Stale(job)) continue;
                            if(gpu==null) gpu=new NisGpu(Window);
                            frame=gpu.Render(job.Input==null?job.Bitmap:job.Input(),job.Width,job.Height,job.Strength,()=>owner.Stale(job));
                        } catch(Exception ex) { error=ex.GetBaseException().Message;if(gpu!=null) {try {gpu.Dispose();} catch {}gpu=null;} }
                        if(owner.Stale(job)) { if(frame!=null) frame.Dispose();continue; }
                        try { owner.deliver(job,frame,error); } catch { if(frame!=null) frame.Dispose(); }
                    }
                } finally { if(gpu!=null) gpu.Dispose(); }
            }
        }
        public NisWorker(IntPtr window,Action<NisJob,NisFrame,string> deliver) {
            this.deliver=deliver;
            lock(registryGate) {
                Pool found;if(!pools.TryGetValue(window,out found)) { found=new Pool(window);pools.Add(window,found); }
                pool=found;lock(pool.Gate) pool.Users++;
            }
        }
        public void Request(NisJob job) { lock(pool.Gate) { if(stopped) return;job.Ticket=++generation;pool.Remove(this);pool.Queue.AddLast(new Work { Owner=this,Job=job });Monitor.PulseAll(pool.Gate); } }
        public void Cancel() { lock(pool.Gate) { ++generation;pool.Remove(this); } }
        bool Stale(NisJob job) { lock(pool.Gate) return stopped || pool.Stopped || job.Ticket!=generation; }
        public void Dispose() {
            lock(registryGate) lock(pool.Gate) {
                if(stopped) return;stopped=true;++generation;pool.Remove(this);
                if(--pool.Users==0) { pool.Stopped=true;pools.Remove(pool.Window);Monitor.PulseAll(pool.Gate); }
            }
        }
    }
}
