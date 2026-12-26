using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace BlinkView {
    // These entries share the normal pixel budget, history order and source
    // invalidation. Taking an entry transfers its pixels to the visible charge.
    sealed partial class LruCache {
        const string FocusPrefix="rawFocus|";
        static bool IsRawEntry(string key) {
            return key.StartsWith("raw|",StringComparison.Ordinal) || key.StartsWith(FocusPrefix,StringComparison.Ordinal);
        }
        // Separate prefix, same path suffix for rename, invalidation and eviction.
        internal void StoreFocus(string path,RawFocus tile) {
            lock(gate) {
                string key=FocusPrefix+path;
                System.Collections.Generic.LinkedListNode<Entry> node;
                if(map.TryGetValue(key,out node))Remove(node);
                if(tile!=null)Put(key,new Picture {Bitmap=tile.Pixels,CachedFocus=tile},true,false);
            }
        }
        internal RawFocus TakeFocus(string path,FileStamp stamp,PhotoDisplay colors,RawViewport view,int generation) {
            lock(gate) {
                System.Collections.Generic.LinkedListNode<Entry> node;
                if(!map.TryGetValue(FocusPrefix+path,out node))return null;
                var tile=node.Value.Value.CachedFocus;
                System.Windows.Media.Matrix unused;
                bool hit=tile!=null && tile.Generation==generation && colors==tile.Colors &&
                    FileStamp.Same(stamp,tile.Stamp) && tile.Covers(view,out unused);
                Remove(node,!hit);
                if(!hit)return null;
                tile.Drawn=false;
                return tile;
            }
        }
        long rawBytes;
        internal long RawBytes {get {lock(gate)return rawBytes;}}
        internal Picture TakeRaw(string path) {
            lock(gate) {
                System.Collections.Generic.LinkedListNode<Entry> node;
                if(!map.TryGetValue("raw|"+path,out node))return null;
                Remove(node,false);
                return node.Value.Value;
            }
        }
        internal void DropRaw() {
            lock(gate) {
                var node=order.Last;
                while(node!=null && rawBytes>0) {
                    var prev=node.Previous;
                    if(IsRawEntry(node.Value.Key))Remove(node);
                    node=prev;
                }
            }
        }
    }

    sealed partial class Loader {
        internal int RawEpoch {get {lock(gate)return epoch;}}
        internal bool AllowBayer {get {lock(gate)return !stopped && resourceMode!=ResourcePolicy.Economy && pressureLevel==0;}}
        internal bool PreferParallelCr3 {get {lock(gate)return !stopped && resourceMode==ResourcePolicy.Performance && pressureLevel==0;}}
        internal long RawCacheBytes {get {return cache.RawBytes;}}
        internal void DropRaw() {cache.DropRaw();}
        internal bool IsRawReady(string path) {return cache.Contains("raw|"+path);}
        internal Picture TakeRaw(string path) {return cache.TakeRaw(path);}
        // Only the ordinary full frame may satisfy a full-frame hit.
        internal void RememberFocus(string path,RawFocus tile) {
            lock(gate) {
                if(!CanKeepRaw || tile.Generation!=epoch || !tile.Drawn || IsRawReady(path))return;
                cache.StoreFocus(path,tile);
            }
        }
        internal RawFocus TakeFocus(string path,FileStamp stamp,PhotoDisplay colors,RawViewport view) {
            lock(gate) {
                return CanKeepRaw && !IsRawReady(path)?cache.TakeFocus(path,stamp,colors,view,epoch):null;
            }
        }
        internal bool CanKeepRaw {
            get {lock(gate)return !stopped && maxNeighbors>0 && pressureLevel==0 && activity>0 &&
                resourceMode!=ResourcePolicy.Economy && AuxiliaryRoom>0;}
        }
        internal bool CanWarmRaw(long guess) {
            lock(gate)return CanKeepRaw && activity==2 && pacing.Limit>=2 &&
                guess<=cache.Budget-cache.Bytes && guess<=AuxiliaryRoom;
        }
        internal void RememberRaw(int generation,string path,Picture frame,bool viewed) {
            lock(gate) {
                if(generation!=epoch || !CanKeepRaw)return;
                // A speculative result may only take unused space.
                if(cache.Put("raw|"+path,frame,viewed,viewed))cache.StoreFocus(path,null);
            }
        }
    }

    sealed partial class Viewer {
        readonly RawDevelopment.Session rawSession=new RawDevelopment.Session();
        readonly RawDevelopment.Session rawPartner=new RawDevelopment.Session();
        CancellationTokenSource rawInspection;
        readonly System.Collections.Generic.List<CancellationTokenSource> rawTails=
            new System.Collections.Generic.List<CancellationTokenSource>();
        readonly RawWorkWindow rawWindow=new RawWorkWindow();
        bool rawInspectPending {get {return rawInspection!=null;}}
        Loader rawOwner;
        long rawCharge;
        int rawEpoch;
        string rawPath;
        PhotoDisplay rawColors;
        Picture rawVisible;
        bool ShowingDevelopedRaw {get {return surface.Picture!=null && surface.Picture.Engine=="LibRaw";}}

        sealed class RawWarm {
            internal string Path;
            internal string Via;
            internal int Epoch;
            internal Loader Source;
            internal PhotoDisplay Colors;
            internal CancellationTokenSource Cancel=new CancellationTokenSource();
            internal Task<Picture> Read;
            internal RawDevelopment.Session Worker;
            internal long Estimate,Pixels;
            internal RawDevelopment.Demand Demand=new RawDevelopment.Demand();
            internal bool Promoted,Serial;
        }
        RawWarm rawWarm,rawFurther;
        bool RawWarming {get {return rawWarm!=null || rawFurther!=null;}}
        long RawCacheBytes {get {return loader.RawCacheBytes;}}
        bool IsRawReady(string path) {return loader.IsRawReady(path);}
        bool CanSkipRawJpeg() {
            if(!surface.Picture.RawPreview || !SinglePhotoView || !HasPresentedView || cropActive ||
               ArchiveSource.IsEntry(current))return false;
            // A D850 full camera JPEG can occupy another 347 MiB just
            // before the sensor image arrives. Keep the fitted image until
            // the visible RAW region is ready. Failure still requests Detail.
            string ext=Path.GetExtension(current);
            if(loader.AllowBayer && String.Equals(ext,".nef",StringComparison.OrdinalIgnoreCase) &&
               (surface.Picture.Metrics==null || !surface.Picture.Metrics.UsedEmbeddedThumbnail))return true;
            if(!loader.CanKeepRaw)return false;
            if(IsRawReady(current))return true;
            var warm=rawWarm;
            return warm!=null && warm.Path==current && warm.Source==loader && warm.Epoch==loader.RawEpoch &&
                warm.Colors==photoDisplay && warm.Read!=null && !warm.Read.IsCanceled && !warm.Read.IsFaulted &&
                (RawDevelopment.BayerExtension(Path.GetExtension(current)) || RawDevelopment.CanFlashRaw(Path.GetExtension(current)));
        }
        // UI-owned. Both workers can have a reply in flight during rapid
        // sequential review. Withdraw them together on a change of target.
        void StopRawTails() {
            while(rawTails.Count>0) {
                var tail=rawTails[rawTails.Count-1];
                rawTails.RemoveAt(rawTails.Count-1);
                tail.Cancel();
            }
        }
        void CancelRawWarm() {
            StopRawTails();
            var work=rawWarm;
            rawWarm=null;
            if(work!=null){work.Demand.Drop();work.Cancel.Cancel();}
            work=rawFurther;
            rawFurther=null;
            if(work!=null){work.Demand.Drop();work.Cancel.Cancel();}
        }
        void TrimRawCache() {
            if(rawTails.Count!=0 && !loader.SingleCanRetain)StopRawTails();
            if(settings.DisableBackgroundPreload || !loader.CanKeepRaw) {
                CancelRawWarm();
                loader.DropRaw();
            } else if(RawWarming && (!loader.SingleCanRetain ||
                      (rawWarm!=null && rawWarm.Epoch!=loader.RawEpoch) ||
                      (rawFurther!=null && rawFurther.Epoch!=loader.RawEpoch)))
                CancelRawWarm();
            if(loader.MemoryPressure)rawSession.ReleaseIdle();
            if(!loader.CanKeepRaw || !loader.SingleCanRetain || settings.DisableBackgroundPreload)rawPartner.ReleaseIdle();
            bool keep=loader.SingleCanRetain && loader.AllowBayer && !String.IsNullOrEmpty(current) &&
                !ArchiveSource.IsEntry(current) && (RawDevelopment.BayerExtension(Path.GetExtension(current)) ||
                String.Equals(Path.GetExtension(current),".raf",StringComparison.OrdinalIgnoreCase));
            rawSession.TrimBayer(keep);
            rawPartner.TrimBayer(keep);
        }
        // At most two independent workers. Refill the second only after a real
        // miss in sequence, or when the nearest full frame is already cached.
        async void PrepareRawNeighbor(long estimate,long pixels,RawDevelopment.Session busy=null,RawWarm nearer=null) {
            int distance=nearer==null?1:2;
            if(rawWarm!=nearer || rawFurther!=null || settings.DisableBackgroundPreload)return;
            int next=rawWindow.Target(files,index,playbackPageVersion,direction,distance,settings.AheadLimit,
                loader.CanWarmRaw(busy==null?estimate:2*estimate),false);
            if(next<0)return;
            string path=files[next];
            if(path==current || ArchiveSource.IsEntry(path) || !RawPreviewDecoder.IsRawExtension(Path.GetExtension(path)))return;
            string via=nearer==null?null:nearer.Path;
            bool serial=IsRawReady(path);
            if(serial) {
                // The near slot is already resident. Slide over it only on a
                // confirmed locked sequence, without competing with foreground.
                if(distance!=1 || busy!=null || rawInspection!=null || !RawReviewLocked() || !ShowingDevelopedRaw)return;
                string ext=Path.GetExtension(path);
                if(!(RawDevelopment.BayerExtension(ext) || RawDevelopment.CanFlashRaw(ext)) || !String.Equals(ext,Path.GetExtension(current),StringComparison.OrdinalIgnoreCase))return;
                distance=2;
                next=rawWindow.Target(files,index,playbackPageVersion,direction,distance,settings.AheadLimit,loader.AllowBayer,true);
                if(next<0)return;
                via=path;
                path=files[next];
                if(path==current || path==via || ArchiveSource.IsEntry(path) || IsRawReady(path) ||
                   !String.Equals(ext,Path.GetExtension(path),StringComparison.OrdinalIgnoreCase))return;
            }
            bool mixedRaf=false;
            if(busy!=null) {
                string ext=Path.GetExtension(path).ToLowerInvariant();
                string activeExt=Path.GetExtension(current);
                // Each worker validates the file and selects its own decoder.
                // While inspecting a RAF, prepare Bayer neighbours in order
                // on the idle worker. Never run two large X-Trans tile sets here.
                mixedRaf=(distance==1 || (nearer.Read.IsCompleted && IsRawReady(nearer.Path))) &&
                    String.Equals(activeExt,".raf",StringComparison.OrdinalIgnoreCase);
                bool flashOverlap=RawDevelopment.CanFlashRaw(ext) && RawDevelopment.CanFlashRaw(activeExt);
                if(Environment.ProcessorCount<2 || !(RawDevelopment.BayerExtension(ext) || flashOverlap) ||
                   !(mixedRaf || RawDevelopment.BayerExtension(activeExt) || flashOverlap))return;
                if(!String.Equals(ext,activeExt,StringComparison.OrdinalIgnoreCase) && !loader.AllowBayer)return;
            }
            var inspection=rawInspection;
            var work=new RawWarm {Source=loader,Epoch=loader.RawEpoch,Path=path,Colors=photoDisplay,
                Worker=busy==rawSession?rawPartner:rawSession,Estimate=estimate,Pixels=pixels,Via=via};
            // An X-Trans foreground already occupies the CPU. Skip the optional
            // region while speculative. Promotion supplies the actual viewport.
            work.Demand.Spare=work.Worker==rawSession?rawPartner:rawSession;
            work.Serial=serial;
            if(serial || (distance==1 && !mixedRaf))work.Demand.Viewport=new RawViewport(surface,viewLock==null);
            if(via==null)rawWarm=work;
            else rawFurther=work;
            var workToken=work.Cancel.Token;
            try {
                work.Read=Task.Run(delegate {
                    if(PathAvailability.Remote(path) || PathAvailability.Placeholder(path))return null;
                    if(busy!=null && (!RawDevelopment.RoomForPair(estimate,pixels,mixedRaf) || !work.Source.CanWarmRaw(2*estimate)))return null;
                    return work.Worker.ReadAhead(path,work.Colors,workToken,work.Source,work.Demand);
                },workToken);
                var frame=await work.Read;
                if(frame!=null && (rawWarm==work || rawFurther==work) && work.Source==loader && work.Colors==photoDisplay &&
                   settings.AheadLimit>=distance && loader.CanWarmRaw(frame.Bytes))
                    loader.RememberRaw(work.Epoch,path,frame,false);
                // A speculative second slot may now be the first. Re-check
                // against today's index and list before spending its idle time.
                if(busy==null && frame!=null && rawWarm==work && work.Source==loader &&
                   work.Epoch==loader.RawEpoch && work.Colors==photoDisplay && RawReviewLocked() &&
                   next==index+(direction<0?-1:1) && next<files.Length && files[next]==path && IsRawReady(path)) {
                    rawWarm=null;
                    PrepareRawNeighbor(frame.Bytes,(long)frame.Width*frame.Height);
                }
                // A slow RAF can still be in front after its first prediction has
                // finished. Reuse that same idle worker for exactly one more file.
                // Both predictions remain tied to this explicit inspection.
                if(frame!=null && distance==1 && mixedRaf && rawWarm==work && inspection!=null && rawInspection==inspection &&
                   !inspection.IsCancellationRequested && work.Source==loader && work.Epoch==loader.RawEpoch &&
                   work.Colors==photoDisplay && next==index+(direction<0?-1:1) && IsRawReady(path))
                    PrepareRawNeighbor(Math.Max(estimate,frame.Bytes),Math.Max(pixels,(long)frame.Width*frame.Height),busy,work);
            } catch(Exception ex) {
                if(!workToken.IsCancellationRequested)AppLog.Write("RAW preload",ex.GetType().Name);
            } finally {
                if(rawWarm==work)rawWarm=null;
                if(rawFurther==work)rawFurther=null;
                if(!work.Promoted) {work.Demand.Drop();work.Cancel.Dispose();}
            }
        }
        RawDevelopment.Demand rawDemand;
        void UpdateRawViewport() {
            if(rawDemand==null)return;
            if(surface.RawAnchor!=null)surface.RawAnchor=viewLock;
            rawDemand.Viewport=new RawViewport(surface,false);
        }
        bool ChargeForegroundRaw(Loader source,long bytes) {
            if(source.ChargeAuxiliaryPixels(bytes))return true;
            if(!RawWarming)return false;
            // A prepared neighbour's focus must not crowd out this full image.
            CancelRawWarm();
            return source.ChargeAuxiliaryPixels(bytes);
        }
        void EndRawFocus() {
            if(rawDemand!=null)rawDemand.Drop();
            rawDemand=null;
            surface.RawAnchor=null;
            if(surface.EarlyRaw==null)return;
            surface.EarlyRaw=null;
            surface.FocusSource=null;
            surface.InvalidateVisual();
        }
        void CancelRawInspection(string next=null) {
            rawRuntimeFailurePage=null;
            var demand=rawDemand;
            bool seen=surface.EarlyRaw!=null && surface.EarlyRaw.Drawn;
            EndRawFocus();
            if(rawWarm!=null && (rawWarm.Path!=next || rawWarm.Source!=loader ||
                rawWarm.Epoch!=loader.RawEpoch || rawWarm.Colors!=photoDisplay))CancelRawWarm();
            if(rawFurther!=null && (rawFurther.Via!=next || rawFurther.Source!=loader ||
               rawFurther.Epoch!=loader.RawEpoch || rawFurther.Colors!=photoDisplay))CancelRawWarm();
            var work=rawInspection;
            rawInspection=null;
            // The other worker owns the predicted next frame. On a confirmed
            // step let the old one consume its tail rather than cold-start it
            // on every shot. No wait on UI. Bound a stuck pipe to one observed
            // restart interval. All other cancellations still stop immediately.
            if(work!=null && seen && demand!=null && demand.Reusable && rawWarm!=null && rawWarm.Path==next &&
               rawWarm.Read!=null && !rawWarm.Read.IsCompleted && loader.CanKeepRaw && loader.SingleCanRetain) {
                demand.Discard=true;
                rawTails.Add(work);
                work.CancelAfter(400);
            } else {
                StopRawTails();
                if(work!=null)work.Cancel();
            }
        }
        void ReleaseRawInspection(string next=null,bool returningToGrid=false) {
            // Only save a region the reader saw before leaving a pending
            // development. Drop the live charge before transferring to history.
            var tile=surface.EarlyRaw;
            CancelRawInspection(next);
            if(tile!=null && next!=null && current!=null && next!=current &&
               !settings.DisableBackgroundPreload && settings.BehindLimit>0 && tile.Colors==photoDisplay)
                loader.RememberFocus(current,tile);
            if(rawOwner!=null) {
                rawOwner.ChargeAuxiliaryPixels(-rawCharge);
                if((next!=null || returningToGrid) && settings.BehindLimit>0 && rawOwner==loader && rawColors==photoDisplay)
                    rawOwner.RememberRaw(rawEpoch,rawPath,rawVisible,true);
            }
            rawCharge=0;rawOwner=null;rawVisible=null;rawPath=null;rawColors=null;
        }
        bool RawSingleFile() {
            return SinglePhotoView && !ArchiveSource.IsEntry(current) &&
                RawPreviewDecoder.IsRawExtension(Path.GetExtension(current));
        }
        bool RawReviewLocked() {
            return viewLock!=null && !viewLock.Fit && Math.Abs(viewLock.PhysicalZoom-1)<0.000001 &&
                !slidePlaying && !cropActive && !singleLoupeActive && !leftLoupeActive && RawSingleFile();
        }
        // A cached preview can consume resetViewOnLoad before the regular
        // callback. Claim the demand at either endpoint, never twice.
        bool ResumeRawReview() {
            if(!rawWindow.Take(playbackPageVersion))return false;
            if(!RawReviewLocked() || !HasPresentedView || surface.FitMode ||
               pendingZoomPage==playbackPageVersion || !surface.Picture.RawPreview ||
               Math.Abs(surface.Zoom*surface.DeviceScale-1)>0.000001)return false;
            surface.RawAnchor=viewLock;
            InspectRaw();
            if(!rawInspectPending)surface.RawAnchor=null;
            return rawInspectPending || ShowingDevelopedRaw;
        }
        // A locked zoom alone is not an explicit request for sensor pixels.
        // Only the viewer or the comparison dialog may prompt, once between
        // them. Do not interrupt another app or open a modal inside a decode.
        sealed class RawRuntimePrompt {
            static int shown;
            Func<bool> pending;
            internal void Queue(Window owner,Func<bool> needed) {
                if(Volatile.Read(ref shown)!=0 || pending!=null)return;
                pending=needed;
                owner.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,
                    new Action(delegate {TryShow(owner,EventArgs.Empty);}));
            }
            void TryShow(object sender,EventArgs e) {
                var owner=(Window)sender;
                owner.Activated-=TryShow;
                if(owner.IsLoaded && owner.IsVisible && Volatile.Read(ref shown)==0 && pending()) {
                    if(!owner.IsActive) {owner.Activated+=TryShow;return;}
                    if(Interlocked.Exchange(ref shown,1)==0)
                        ShowPreferenceNote(owner,"BlinkView","RAW",new[]{
                            I18n.T("找不到 Microsoft Visual C++ x64 執行階段，無法完成這張照片的 RAW 顯影。安裝後請重新啟動閃視。")
                        },w=>RuntimeDownload(w,"RawRuntimeDownload"),true);
                }
                pending=null;
            }
        }
        readonly RawRuntimePrompt rawPrompt=new RawRuntimePrompt();
        int? rawRuntimeFailurePage;
        bool NeedsRawPrompt() {
            return rawRuntimeFailurePage==playbackPageVersion && HasPresentedView && RawSingleFile() && !ShowingDevelopedRaw &&
                !cropActive && !surface.FitMode && surface.Zoom*surface.DeviceScale>=0.999999;
        }
        async void InspectRaw() {
            if(!SinglePhotoView || !HasPresentedView || rawInspectPending || ShowingDevelopedRaw ||
               cropActive || ArchiveSource.IsEntry(current) ||
               !RawPreviewDecoder.IsRawExtension(Path.GetExtension(current)))return;
            rawRuntimeFailurePage=null;
            rawWindow.Observe(files,index,playbackPageVersion);
            var original=surface.Picture.SourceStamp;
            int page=playbackPageVersion;
            var source=loader;
            int generation=source.RawEpoch;
            string path=current;
            var colors=photoDisplay;
            var warm=rawWarm;
            if(warm!=null && (warm.Source!=source || warm.Epoch!=generation || warm.Path!=path || warm.Colors!=colors)) {
                CancelRawWarm();warm=null;
            }
            if(warm!=null) {warm.Promoted=true;rawWarm=null;warm.Demand.Promote();}
            if(rawFurther!=null) {
                int near=index+(direction<0?-1:1);
                if(rawFurther.Via==path && near>=0 && near<files.Length && rawFurther.Path==files[near] &&
                   rawFurther.Source==source && rawFurther.Epoch==generation && rawFurther.Colors==colors) {
                    rawWarm=rawFurther;rawFurther=null;
                } else CancelRawWarm();
            }
            bool missed=warm!=null && !warm.Read.IsCompleted;
            var worker=warm!=null?warm.Worker:rawWarm!=null && rawWarm.Worker==rawSession?rawPartner:rawSession;
            var job=warm==null?new CancellationTokenSource():warm.Cancel;
            rawInspection=job;
            var demand=warm==null?new RawDevelopment.Demand():warm.Demand;
            if(warm==null) {
                demand.Spare=worker==rawSession?rawPartner:rawSession;
                demand.Promote();
            }
            rawDemand=demand;
            UpdateRawViewport();
            if(warm==null && !settings.DisableBackgroundPreload && settings.BehindLimit>0) {
                var saved=source.TakeFocus(path,original,colors,demand.Viewport);
                // Subscribe below rechecks the file on disk before first paint.
                // Always continue the ordinary full development.
                if(saved!=null)demand.Publish(saved,source);
            }
            demand.Subscribe(delegate(RawFocus part) {
                Action publish=delegate {
                    if(rawInspection!=job || rawDemand!=demand || page!=playbackPageVersion ||
                       source!=loader || generation!=source.RawEpoch || colors!=photoDisplay ||
                       !SinglePhotoView || !HasPresentedView || cropActive || current!=path ||
                       !FileStamp.Same(part.Stamp,original) || !FileStamp.Same(part.Stamp,surface.Picture.SourceStamp))return;
                    part.Generation=generation;
                    surface.EarlyRaw=part;
                    surface.FocusSource=surface.Picture;
                    surface.InvalidateVisual();
                };
                if(Dispatcher.CheckAccess()) {
                    // Already in the warm slot before promotion. The original
                    // file may have changed since the worker checked its stamp.
                    QueuePreparedFocus(job.Token,path,part.Stamp,publish);
                } else Dispatcher.BeginInvoke(publish);
            });
            UpdateInfo();
            try {
                Picture frame=null;
                bool missingRuntime=false;
                try {
                    if(warm!=null) {
                        if(missed)PrepareRawNeighbor(warm.Estimate,warm.Pixels,warm.Worker);
                        try {frame=await warm.Read;}catch(Exception) {job.Token.ThrowIfCancellationRequested();}
                        // A drained frame deliberately returns no pixels. Do
                        // not retry it or take the prior page from the cache.
                        if(rawInspection!=job)return;
                    }
                    if(!source.CriticalMemoryPressure && source.AuxiliaryRoom>0) {
                        var prepared=frame??source.TakeRaw(path);
                        frame=null;
                        if(prepared==null)StopRawTails();
                        Action<long> start=null;
                        if(prepared==null && warm==null && rawWarm==null && settings.AheadLimit>0 && source.CanKeepRaw) {
                            start=delegate(long area) {
                                if(area<=0 || area>65535L*65535 || job.IsCancellationRequested)return;
                                Dispatcher.BeginInvoke(new Action(delegate {
                                    if(rawInspection==job && page==playbackPageVersion && source==loader &&
                                       generation==source.RawEpoch && current==path && colors==photoDisplay &&
                                       SinglePhotoView && !cropActive)PrepareRawNeighbor(area*8,area,worker);
                                }));
                            };
                        }
                        frame=await Task.Run(delegate {
                            // Recheck on a worker. A file may have been replaced
                            // between the warm read and this explicit request.
                            if(prepared!=null && FileStamp.Same(prepared.SourceStamp,FileStamp.ReadPhysical(path)))return prepared;
                            return worker.ReadAhead(path,colors,job.Token,source,demand,start);
                        },job.Token);
                    } else frame=null;
                } catch(RawDevelopment.MissingRuntimeException) {
                    missingRuntime=!job.IsCancellationRequested;
                } catch(Exception ex) {
                    if(!job.IsCancellationRequested)AppLog.Write("RAW",ex.GetType().Name);
                }
                if(rawInspection!=job)return;
                var anchor=surface.RawAnchor;
                EndRawFocus();
                rawInspection=null;
                if(page!=playbackPageVersion || source!=loader || generation!=source.RawEpoch || !SinglePhotoView || !HasPresentedView ||
                   path!=current || cropActive || surface.FitMode || surface.Zoom*surface.DeviceScale<0.999999)return;
                if(colors!=photoDisplay) {InspectRaw();return;}
                var previous=surface.Picture;
                if(frame==null || (original!=null && !FileStamp.Same(original,frame.SourceStamp)) ||
                   (previous.SourceStamp!=null && !FileStamp.Same(previous.SourceStamp,frame.SourceStamp)) ||
                   !ChargeForegroundRaw(source,frame.Bytes)) {
                    CancelRawWarm();
                    // Restore ordinary zoom detail if the promoted RAW failed.
                    if(previous.RawPreview && (original==null || FileStamp.Same(original,previous.SourceStamp)))Detail();
                    UpdateInfo();
                    Notice(I18n.T("無法完整解碼 RAW，保留目前影像。"));
                    if(missingRuntime) {
                        rawRuntimeFailurePage=page;
                        rawPrompt.Queue(this,NeedsRawPrompt);
                    }
                    return;
                }
                rawOwner=source;rawCharge=frame.Bytes;
                rawVisible=frame;rawEpoch=generation;rawPath=path;rawColors=colors;
                // The JPEG may be much smaller, cropped, or rotated in camera.
                // Keep the same point centred, at the user's physical magnification.
                double x=frame.Width/(double)previous.Width,y=frame.Height/(double)previous.Height;
                bool swap=surface.Rotation%180!=0;
                surface.Pan=new Vector(surface.Pan.X*(swap?y:x),surface.Pan.Y*(swap?x:y));
                loadingDetail=false;detailPath=current;
                surface.ReleaseFastView();
                surface.Picture=frame;
                if(anchor!=null && RawReviewLocked())ApplyViewport(surface,viewLock);
                else {surface.ClampPan();surface.Refresh();}
                UpdateStatus();
                UpdateInfo();
                RefreshInspectorIfOpen();
                if(rawWarm!=null) {
                    rawWarm.Estimate=frame.Bytes;
                    rawWarm.Pixels=(long)frame.Width*frame.Height;
                    if((missed || (rawWarm.Via!=null && !rawWarm.Serial)) && !rawWarm.Read.IsCompleted)
                        PrepareRawNeighbor(frame.Bytes,rawWarm.Pixels,rawWarm.Worker,rawWarm);
                } else PrepareRawNeighbor(frame.Bytes,(long)frame.Width*frame.Height);
            } finally {
                if(rawInspection==job){EndRawFocus();rawInspection=null;}
                rawTails.Remove(job);
                job.Dispose();
            }
        }
        async void QueuePreparedFocus(CancellationToken token,string path,FileStamp stamp,Action publish) {
            try {
                bool valid=await Task.Run(()=>!token.IsCancellationRequested && FileStamp.Same(stamp,FileStamp.ReadPhysical(path)));
                if(valid)publish();
            } catch(Exception ex) {
                if(!token.IsCancellationRequested)AppLog.Write("RAW focus",ex.GetType().Name);
            }
        }
    }
}
