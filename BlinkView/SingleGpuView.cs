using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using BlinkView.SingleView;
using X = SharpDX.DXGI;

namespace BlinkView {
    // A cache ticket owns one reference. The dispatcher holds a second one only
    // through the copy fence. Neither cache eviction nor UI input waits for DX.
    sealed class SingleTexture {
        internal readonly SingleGpuPool Owner;
        internal readonly Frame Frame;
        internal readonly long Bytes;
        internal bool Cached;
        int pins;
        bool retired;
        internal SingleTexture(SingleGpuPool owner,Frame frame) {
            Frame=frame; Owner=owner; Bytes=frame.Bytes;
        }
        internal bool Pin() {
            lock(this) {if(retired)return false; ++pins;return true;}
        }
        internal void Unpin() {
            lock(this) {if(--pins==0&&retired)Owner.Return(Frame);}
        }
        internal void Retire() {
            lock(this) {
                if(retired)return;
                retired=true;
                if(pins==0)Owner.Return(Frame);
            }
        }
    }

    // No independent preview queue or texture history. The Loader owns the
    // admission, fit key, priority and byte budget of each retained image.
    sealed class SingleGpuPool {
        [ThreadStatic] internal static SingleGpuPool Current;
        internal readonly PhotoDisplay Colors;
        internal readonly IntPtr MonitorHandle;
        readonly object gate=new object();
        readonly Bridge bridge;
        readonly Loader loader;
        X.Adapter3 adapter;
        int started,live;
        long localBytes;
        internal long LocalBytes {get {return Interlocked.Read(ref localBytes);}}
        long charged;
        volatile bool ready,closed,failed;
        bool detached,disposed;
        internal SingleGpuPool(Loader loader,PhotoDisplay colors,IntPtr hwnd,IntPtr monitor) {
            this.loader=loader; Colors=colors; MonitorHandle=monitor; bridge=new Bridge(hwnd);
        }
        internal static bool Supports(string path) {
            if(String.IsNullOrEmpty(path)||ArchiveSource.IsEntry(path)||PdfSource.IsEntry(path))return false;
            switch(Path.GetExtension(path).ToLowerInvariant()) {
                case ".jpg":case ".jpeg":case ".jpe":case ".jfif":return true;
                default:return false;
            }
        }
        internal void Warm() {
            if(closed || Interlocked.CompareExchange(ref started,1,0)!=0)return;
            try {
                long luid=Bridge.CurrentLuid();
                ThreadPool.QueueUserWorkItem(delegate {
                    lock(gate) {
                        if(closed)return;
                        try {
                            using(var factory=new X.Factory1()) {
                                var adapters=factory.Adapters1;
                                try {
                                    foreach(var a in adapters) {
                                        if(a.Description1.Luid!=luid)continue;
                                        var outputs=a.Outputs;
                                        try {
                                            foreach(var output in outputs)
                                                if(output.Description.MonitorHandle==MonitorHandle) {
                                                    adapter=a.QueryInterface<X.Adapter3>();break;
                                                }
                                        } finally {foreach(var output in outputs)output.Dispose();}
                                        break;
                                    }
                                } finally {foreach(var a in adapters)a.Dispose();}
                            }
                            if(adapter==null) {failed=true;return;}
                            bridge.Initialize(luid);
                            ready=true;
                        } catch(Exception ex) {Fail(ex);}
                    }
                });
            } catch(Exception ex) {Fail(ex);}
        }
        void Fail(Exception ex) {
            failed=true;
            AppLog.Write("SingleGPU","Using standard image delivery",ex);
        }
        // Scratch and at most one recycled surface are separate from the
        // cached frames. No loader or LRU lock waits for this gate.
        bool Reserve(long next) {
            if(next==charged)return true;
            if(!loader.ChargeAuxiliaryPixels(next-charged))return false;
            charged=next;return true;
        }
        long QueryAvailable() {
            var info=adapter.QueryVideoMemoryInfo(0,X.MemorySegmentGroup.Local);
            Interlocked.Exchange(ref localBytes,info.CurrentUsage);
            return info.Budget>0 ? info.Budget-info.CurrentUsage : long.MinValue;
        }
        internal long AvailableBytes() {
            if(!ready||closed||failed)return long.MinValue;
            lock(gate) {
                try {return closed||failed ? long.MinValue : QueryAvailable();}
                catch(Exception ex){Fail(ex);return long.MinValue;}
            }
        }
        internal SingleTexture Capture(ulong ptr,IntPtr stream,int width,int height) {
            if(!ready||closed||failed)return null;
            lock(gate) {
                if(closed||failed)return null;
                try {
                    long bytes=4L*width*height;
                    if(QueryAvailable()<bytes*2 || !Reserve(Math.Max(bridge.ReservedBytes,bytes))) {
                        DropScratch();return null;
                    }
                    var frame=bridge.Upload(ptr,stream,width,height);
                    ++live;
                    Reserve(bridge.ReservedBytes);
                    return new SingleTexture(this,frame);
                } catch(Exception ex) {Fail(ex);return null;}
            }
        }
        void DropScratch() {
            bridge.ReleaseTextures();
            Reserve(0);
        }
        internal void Trim() {
            if(Interlocked.Read(ref charged)==0 || closed || Interlocked.Exchange(ref trimming,1)!=0)return;
            ThreadPool.QueueUserWorkItem(delegate {
                lock(gate) {
                    try {if(!closed)DropScratch();}
                    catch(Exception ex){Fail(ex);}
                    finally {Interlocked.Exchange(ref trimming,0);}
                }
            });
        }
        int trimming;
        internal void Return(Frame frame) {
            ThreadPool.QueueUserWorkItem(delegate {
                lock(gate) {
                    try {
                        if(closed||failed||!loader.SingleCanRetain)frame.Discard();
                        else {
                            frame.Dispose();
                            if(!Reserve(bridge.ReservedBytes))DropScratch();
                        }
                    } catch(Exception ex) {Fail(ex);}
                    finally {--live;Finish();}
                }
            });
        }
        internal void Stop() {closed=true;}
        internal void Detached() {
            ThreadPool.QueueUserWorkItem(delegate {lock(gate){detached=true;Finish();}});
        }
        void Finish() {
            if(!detached||live!=0||disposed)return;
            disposed=true;
            try {bridge.Dispose();}
            catch(Exception ex){Fail(ex);}
            finally {if(adapter!=null)adapter.Dispose();Reserve(0);}
        }
    }
    sealed partial class ImageSurface {
        internal D3DImage SingleImage;
        internal void DrawSingleGpu(DrawingContext dc,Rect page) {
            var image=SingleImage;
            if(image==null)return;
            double x=page.Width/Picture.PixelWidth,y=page.Height/Picture.PixelHeight;
            int left=(image.PixelWidth-Picture.PixelWidth)/2,top=(image.PixelHeight-Picture.PixelHeight)/2;
            dc.PushClip(new RectangleGeometry(page));
            dc.DrawImage(image,new Rect(page.X-left*x,page.Y-top*y,image.PixelWidth*x,image.PixelHeight*y));
            dc.Pop();
        }
    }

    sealed partial class Viewer {
        [DllImport("user32.dll",EntryPoint="MonitorFromWindow")]
        static extern IntPtr SingleMonitor(IntPtr hwnd,uint flags);

        sealed class SinglePresenter {
            internal SingleGpuPool Pool;
            internal int SourceVersion;
            // Only Back may have a pending copy. Previous is read-only and
            // can trade places with Shown even while that copy is in flight.
            internal DisplayTarget Shown,Back,Previous;
            internal WeakReference ShownPicture,BackPicture,PreviousPicture;
            internal int Reused,Prepared,PreparedHits,PreviousHits,Painted=-1;
            internal bool BackPrepared,Conserve;
            internal Task Draining;
            internal Picture Wanted;
            internal bool Busy,Stopped;
            internal int Allocations;
            internal Action Latest;
        }
        SinglePresenter singlePresenter,retainedPresenter;
        readonly bool singleTrace=Environment.GetEnvironmentVariable("BLINKVIEW_SINGLE_GPU_TRACE")=="1";
        readonly System.Text.StringBuilder singleEvents=new System.Text.StringBuilder();
        void TraceSinglePicture(Picture pic,bool hit) {
            if(singleTrace)singleEvents.Append(index).Append(',').Append(pic.Direct!=null?"D3D":pic.Engine)
                .Append(',').Append(hit?1:0).Append(',').Append(pic.PixelWidth).Append(',').AppendLine(pic.PixelHeight.ToString());
            if(retainedPresenter!=null)ReleaseRetained();
        }
        void FlushSingleTrace() {
            if(!singleTrace)return;
            try {File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"single-gpu-test.csv"),singleEvents.ToString());}
            catch(IOException) {} catch(UnauthorizedAccessException) {}
        }
        string singleBypass;
        readonly string singleOverride=Environment.GetEnvironmentVariable("BLINKVIEW_SINGLE_GPU");
        bool SingleEnabled {
            get {return singleOverride=="1" || (singleOverride!="0"&&settings.SingleGpuDisplay);}
        }
        void ConfigureSingleGpu() {
            if(singleBypass!=current)singleBypass=null;
            if(!SingleEnabled || !Decoder.UseGpu || !SinglePhotoView || singleBypass!=null ||
               (RenderCapability.Tier>>16)==0) {
                if(singlePresenter!=null)StopSingleGpu(gridSide==1&&!stripMode);
                return;
            }
            var hwnd=new WindowInteropHelper(this).Handle;
            if(hwnd==IntPtr.Zero)return;
            var monitor=SingleMonitor(hwnd,2);
            if(singlePresenter!=null && (singlePresenter.Pool.MonitorHandle!=monitor ||
               singlePresenter.Pool.Colors!=photoDisplay))StopSingleGpu(true);
            // A GIF/PNG in the same folder uses normal presentation. Don't
            // retire all adjacent JPEG textures just to draw that one file.
            if(!SingleGpuPool.Supports(current)) {
                if(singlePresenter!=null && (singlePresenter.SourceVersion!=openVersion ||
                   ArchiveSource.IsEntry(current) || !loader.SingleCanRetain))StopSingleGpu(true);
                return;
            }
            if(singlePresenter!=null) {singlePresenter.SourceVersion=openVersion;return;}
            var pool=new SingleGpuPool(loader,photoDisplay,hwnd,monitor);
            singlePresenter=new SinglePresenter {Pool=pool,SourceVersion=openVersion};
            loader.SetSingleGpu(pool);
        }
        static long TargetCost(int width,int height) {
            // D3D9 back buffer and WPF front buffer, both 32 bits per pixel.
            return 8L*width*height;
        }
        static long UploadRoom(int width,int height) {
            // Capture checks for the output and scratch textures. Use the
            // fitted bounds so rotating between portrait and landscape cannot
            // cause repeated growth and trimming at the same budget.
            return 2*4L*width*height;
        }
        async Task ReleaseTarget(DisplayTarget slot) {
            if(slot==null)return;
            try {await slot.ReleaseAsync();}
            catch(Exception ex) {AppLog.Write("SingleGPU","Detaching display",ex);}
            finally {loader.ChargeAuxiliaryPixels(-TargetCost(slot.Width,slot.Height));}
        }
        void RetireSingleTarget(SinglePresenter p, DisplayTarget slot) {
            // Keep the pool alive through a concurrent resize, trim or close.
            var prior=p.Draining;
            var next=ReleaseTarget(slot);
            p.Draining=prior==null||prior.IsCompleted ? next : Task.WhenAll(prior,next);
        }
        void DropSingleBack(SinglePresenter p) {
            var old=p.Back;
            p.Back=null;p.BackPicture=null;p.BackPrepared=false;
            RetireSingleTarget(p,old);
        }
        static DisplayTarget TakePrevious(SinglePresenter p) {
            var prior=p.Previous;p.Previous=null;p.PreviousPicture=null;
            return prior;
        }
        void StopSingleGpu(bool retain=false) {
            if(!retain)ReleaseRetained();
            var p=singlePresenter;
            if(p==null)return;
            singlePresenter=null;p.Stopped=true;p.Latest=null;
            p.Pool.Stop();
            loader.SetSingleGpu(null);
            if(retain && p.Shown!=null && surface.SingleImage==p.Shown.Image && surface.Picture!=null && surface.Picture.Direct!=null) {
                if(p.Previous!=null)RetireSingleTarget(p,TakePrevious(p));
                if(p.Back!=null)DropSingleBack(p);
                ReleaseRetained();retainedPresenter=p;return;
            }
            ReleasePresenter(p);
        }
        void ReleaseRetained() {
            var p=retainedPresenter;retainedPresenter=null;
            if(p!=null)ReleasePresenter(p);
        }
        async void ReleasePresenter(SinglePresenter p) {
            if(p.Shown!=null && surface.SingleImage==p.Shown.Image)surface.SingleImage=null;
            await Task.WhenAll(ReleaseTarget(p.Shown),ReleaseTarget(p.Back),ReleaseTarget(p.Previous));
            if(p.Draining!=null)await p.Draining;
            p.Pool.Detached();
        }
        void SingleGpuLost() {
            if(singlePresenter==null)return;
            singleBypass=current;
            StopSingleGpu(true);
            if(IsLoaded && !stripMode && gridSide==1 && current!=null)Request(detailPath==current);
        }
        async void CheckSingleGpuResources() {
            var p=singlePresenter;
            if(p==null||p.Stopped||(p.Shown==null&&p.Back==null))return;
            long available=await Task.Run(()=>p.Pool.AvailableBytes());
            if(singleTrace && p==singlePresenter)singleEvents.Append("# localBytes,").Append(p.Pool.LocalBytes)
                .Append(",targets,").AppendLine(p.Allocations.ToString());
            ApplySingleGpuResources(p,available);
        }
        void ApplySingleGpuResources(SinglePresenter p,long availableBytes) {
            if(p!=singlePresenter || p.Stopped || !IsLoaded)return;
            var slot=p.Shown??p.Back;
            if(slot==null)return;
            // Capture needs one output and one scratch texture. Shrink before
            // the next upload is crowded out. Growth also pays for the new slot.
            long upload=UploadRoom(slot.Width,slot.Height);
            bool lost=availableBytes==long.MinValue || loader.CriticalMemoryPressure;
            p.Conserve=lost || availableBytes<upload || loader.MemoryPressure || loader.AuxiliaryRoom<upload;
            if(!p.Conserve)return;
            if(!lost && p.Previous!=null && p.Back!=null) {
                if(!p.Busy && (p.BackPicture==null || p.BackPicture.Target==null))DropSingleBack(p);
                else RetireSingleTarget(p,TakePrevious(p));
                return;
            }
            if(!lost && (availableBytes>=0 || (p.Draining!=null&&!p.Draining.IsCompleted)))return;
            if(p.Shown==null && !p.Busy)StopSingleGpu();
            else SingleGpuLost();
        }
        void RefreshSingleMonitor() {
            if(!IsLoaded||WindowState==WindowState.Minimized)return;
            bool resized=SyncPhotoMonitor();
            var p=singlePresenter;
            if((resized && SinglePhotoView) || (p!=null && (p.Pool.Colors!=photoDisplay ||
               p.Pool.MonitorHandle!=SingleMonitor(new WindowInteropHelper(this).Handle,2))))
                RequestForDisplay();
        }
        // A cache hit may predate the paint, or the decoder may finish later.
        // Coalesce both notifications. Never start a copy inside OnRender, nor
        // hold a cache reference in a queued dispatcher operation.
        int singleNextQueued;
        void QueueSingleNext() {
            if(Interlocked.Exchange(ref singleNextQueued,1)!=0)return;
            Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(delegate {
                Interlocked.Exchange(ref singleNextQueued,0);
                var p=singlePresenter;
                if(p==null || p.Stopped || p.Busy || p.Painted!=version || !SinglePhotoView ||
                   !HasPresentedView || surface.DrawnPicture!=surface.Picture || !surface.FitMode ||
                   settings.DisableBackgroundPreload || readingDrag || loadingDetail ||
                   !loader.SingleCanRetain || p.SourceVersion!=openVersion)return;
                var pic=loader.PeekSingleNext(version);
                if(pic==null || pic.Direct==null || pic.Direct.Owner!=p.Pool ||
                   Matches(p.BackPicture,pic) || Matches(p.PreviousPicture,pic) || Matches(p.ShownPicture,pic))return;
                PrepareSingleBack(p,pic,null,0,false);
            }));
        }
        static bool Matches(WeakReference reference, Picture pic) {
            return reference!=null && reference.Target==pic;
        }
        static void PromoteBack(SinglePresenter p,Picture pic) {
            var spare=p.Previous;
            var identity=p.PreviousPicture;
            p.Previous=p.Shown;p.PreviousPicture=p.ShownPicture;
            p.Shown=p.Back;p.ShownPicture=new WeakReference(pic);
            p.Back=spare;p.BackPicture=identity;p.BackPrepared=false;
        }
        void ShowSingleTarget(SinglePresenter p,LoadRequest req,Picture pic,long ms,bool hit) {
            if(surface.Picture!=null&&surface.Picture.Direct==null)surface.ReleaseFastView();
            surface.SingleImage=p.Shown.Image;
            CommitLoadedPicture(req,pic,ms,hit,null);
        }
        void PresentSingleGpu(LoadRequest req,Picture pic,long ms,bool hit) {
            if(req.Version!=version||req.Path!=current||stripMode||gridSide!=1)return;
            var p=singlePresenter;
            if(p==null || pic.Direct.Owner!=p.Pool) {
                loader.Invalidate(current);Request(false);return;
            }
            if(current!=presentedPath) {awaitingPicture=true;surface.AcceptInput=false;}
            var ready=!hit ? null : Matches(p.PreviousPicture,pic) ? p.Previous :
                Matches(p.ShownPicture,pic) ? p.Shown : !p.Busy && Matches(p.BackPicture,pic) ? p.Back : null;
            if(ready!=null) {
                // A ready canvas needs no GPU command or loader pin. Back is
                // strictly off limits during a copy, even on rapid reversals.
                if(!ready.Image.IsFrontBufferAvailable) {SingleGpuLost();return;}
                if(ready==p.Previous) {
                    var shown=p.Shown;var identity=p.ShownPicture;
                    p.Shown=p.Previous;p.ShownPicture=p.PreviousPicture;
                    p.Previous=shown;p.PreviousPicture=identity;
                    ++p.PreviousHits;
                } else if(ready==p.Back) {
                    if(p.BackPrepared)++p.PreparedHits;
                    PromoteBack(p,pic);
                }
                p.Latest=null;p.Wanted=null;
                ++p.Reused;
                ShowSingleTarget(p,req,pic,ms,hit);
                return;
            }
            if(p.Busy) {
                // One outstanding copy, one replaceable intent, no FIFO of skipped frames.
                p.Wanted=pic;
                p.Latest=delegate {PresentSingleGpu(req,pic,ms,hit);};
                return;
            }
            PrepareSingleBack(p,pic,req,ms,hit);
        }
        // A null request prepares the predicted neighbor. Publishing still
        // requires a live foreground request for the exact cached Picture.
        async void PrepareSingleBack(SinglePresenter p,Picture pic,LoadRequest req,long ms,bool hit) {
            bool ahead=req==null;
            int ticket=version;
            if(!pic.Direct.Pin()) {if(!ahead)SingleGpuLost();return;}
            p.Busy=true;
            Func<bool> valid=()=>!p.Stopped && !stripMode && gridSide==1 &&
                (ahead ? (p.Wanted==pic || (ticket==version && loader.SingleCanRetain &&
                    p.SourceVersion==openVersion && loader.SingleNext!=null)) :
                    req.Version==version && req.Path==current);
            bool done=false,failed=false,optional=false;
            try {
                var frame=pic.Direct.Frame;
                // Even a canceled Prepare can overwrite the surface. Forget
                // identity before the first await, not just on a successful swap.
                p.BackPicture=null;
                p.BackPrepared=false;
                if(p.Back!=null && (p.Back.Width<frame.Width||p.Back.Height<frame.Height)) {
                    DropSingleBack(p);
                    await p.Draining;
                }
                if(!valid())return;
                if(p.Back==null) {
                    var fit=CurrentPhotoFit();
                    int w=fit==null?frame.Width:Math.Max(frame.Width,fit.Width);
                    int h=fit==null?frame.Height:Math.Max(frame.Height,fit.Height);
                    long cost=TargetCost(w,h);
                    // Never wait to grow a third canvas on a foreground miss.
                    // In the two-slot path Previous is the only spare.
                    bool spare=p.Previous!=null && p.Previous.Width>=frame.Width && p.Previous.Height>=frame.Height;
                    if(!spare && p.Previous!=null) {
                        RetireSingleTarget(p,TakePrevious(p));
                        await p.Draining;
                        if(!valid())return;
                    }
                    bool borrow=false;
                    if(!spare || (ahead && !p.Conserve && (p.Draining==null||p.Draining.IsCompleted))) {
                        long available=await Task.Run(()=>p.Pool.AvailableBytes());
                        if(!valid())return;
                        long needed=cost+(spare ? UploadRoom(w,h) : 0);
                        borrow=available>=needed && (!spare || (!p.Conserve && loader.SingleCanRetain && loader.AuxiliaryRoom>=needed)) &&
                            loader.ChargeAuxiliaryPixels(cost);
                    }
                    if(borrow) {
                        optional=spare;
                        try {p.Back=new DisplayTarget(frame.DisplayDevice,w,h);++p.Allocations;}
                        catch {loader.ChargeAuxiliaryPixels(-cost);throw;}
                    } else if(spare) p.Back=TakePrevious(p);
                    else {failed=!ahead;return;}
                }
                done=await p.Back.Prepare(frame,valid,delegate {
                    Dispatcher.BeginInvoke(new Action(delegate {if(singlePresenter==p)SingleGpuLost();}));
                });
                if(ahead && done && valid()) {
                    p.BackPicture=new WeakReference(pic);
                    p.BackPrepared=true;
                    ++p.Prepared;
                }
            } catch(Exception ex) {
                // D3D9 allocates lazily on the worker. Headroom may change
                // between the DXGI probe and the actual allocation.
                if(optional && !p.Stopped && (ex is OutOfMemoryException ||
                   ex.HResult==unchecked((int)0x8876017c) || ex.HResult==unchecked((int)0x8007000e))) {
                    p.Conserve=true;
                    if(p.Back!=null)DropSingleBack(p);
                } else {
                    AppLog.Write("SingleGPU","Using standard presentation",ex);
                    failed=true;
                }
            } finally {
                if(failed)p.Pool.Stop();
                pic.Direct.Unpin();
                p.Busy=false;
                var pending=p.Latest;p.Latest=null;p.Wanted=null;
                if(failed&&!p.Stopped)SingleGpuLost();
                else if(pending!=null)pending();
                else if(!p.Stopped && ticket!=version && p.Painted==version)QueueSingleNext();
            }
            if(ahead||!done||!valid())return;
            PromoteBack(p,pic);
            ShowSingleTarget(p,req,pic,ms,hit);
        }
    }
}
