using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

// Experimental, opt-in only. The cache stores a JPEG of canonical source RGB.
// It has no public preview key and never crosses the Picture boundary on read.
namespace BlinkView {
    sealed class PhotoHistory {
        internal readonly string Path;
        internal readonly FileStamp Stamp;
        internal readonly int Width,Height,Columns,Rows;
        readonly ColorContext profile;
        readonly byte[] data;
        // Guarded by LruCache.gate. A decode without a drawing is still unused.
        internal bool WasDrawn;
        internal long Bytes {get{return data.LongLength;}}
        internal long Scratch {get{return (long)Columns*Rows*16;}}
        internal sealed class Candidate {
            internal Picture Source;
            internal string Path;
            internal int Generation;
        }
        PhotoHistory(string path,Picture p,byte[] jpeg) {
            Path=path;
            Stamp=p.SourceStamp;profile=p.SourceProfile;
            Width=p.Width;Height=p.Height;Columns=p.PixelWidth;Rows=p.PixelHeight;
            data=jpeg;
        }
        internal static bool Eligible(Picture p) {
            return p!=null && p.FitRaster && !p.FullPhotoPreview && p.Bitmap!=null && p.SourceStamp!=null &&
                p.Rows==null && p.Slices==null && p.Direct==null && !p.IsPdf && p.Bitmap.IsFrozen &&
                (p.Metrics==null||!p.Metrics.UsedEmbeddedThumbnail) &&
                p.Bitmap.PixelWidth==p.PixelWidth && p.Bitmap.PixelHeight==p.PixelHeight &&
                p.Width>p.PixelWidth && p.Height>p.PixelHeight;
        }
        static bool Opaque(BitmapSource b) {
            if(b.Format==PixelFormats.Bgr24||b.Format==PixelFormats.Bgr32)return true;
            if(b.Format!=PixelFormats.Bgra32&&b.Format!=PixelFormats.Pbgra32)return false;
            int stride=checked(4*b.PixelWidth);
            // An extension alone does not guarantee opacity. Bound the scan buffer
            // to 32 rows and fail closed for anything outside ordinary RGB JPEG.
            var block=new byte[checked(stride*Math.Min(32,b.PixelHeight))];
            for(int row=0;row<b.PixelHeight;row+=32) {
                int n=Math.Min(32,b.PixelHeight-row);
                b.CopyPixels(new Int32Rect(0,row,b.PixelWidth,n),block,stride,0);
                for(int i=3;i<stride*n;i+=4)if(block[i]!=255)return false;
            }
            return true;
        }
        internal static PhotoHistory Encode(string path,Picture p) {
            if(!SingleGpuPool.Supports(path)||!Eligible(p)||!Opaque(p.Bitmap))return null;
            using(var output=new MemoryStream()) {
                var encoder=new JpegBitmapEncoder{QualityLevel=90};
                // Strip EXIF and embedded metadata. Source pixels already have
                // their EXIF orientation. Never encode PreparedColors.
                var rgb=new FormatConvertedBitmap(p.Bitmap,PixelFormats.Bgr24,null,0);
                encoder.Frames.Add(BitmapFrame.Create(rgb));
                encoder.Save(output);
                return output.Length>=4L*p.PixelWidth*p.PixelHeight?null:new PhotoHistory(path,p,output.ToArray());
            }
        }
        // Check the actual file identity off the UI and cache locks. Do not
        // recall a cloud placeholder or use a network path for speculation.
        internal static bool MatchesLocal(string path,FileStamp stamp) {
            return !PathAvailability.Remote(path) && !PathAvailability.Placeholder(path) &&
                FileStamp.Same(stamp,FileStamp.ReadPhysical(path));
        }
        internal bool Covers(PhotoFit fit) {
            if(fit==null)return false;
            int w,h;fit.Target(Width,Height,out w,out h);
            return Columns>=w&&Rows>=h;
        }
        internal BitmapSource Read(PhotoDisplay colors) {
            using(var stream=new MemoryStream(data,false)) {
                var frame=new JpegBitmapDecoder(stream,BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.OnLoad).Frames[0];
                if(frame.PixelWidth!=Columns||frame.PixelHeight!=Rows)return null;
                var image=new FormatConvertedBitmap(frame,PixelFormats.Bgra32,null,0);
                image.Freeze();
                return colors.View(image,profile);
            }
        }
    }

    sealed partial class LruCache {
        // Account the JPEG arrays in bytes, but keep them entirely outside
        // map and variants. Only an explicit provisional read can return one.
        sealed class HistoryList {
            internal readonly LinkedList<PhotoHistory> Order=new LinkedList<PhotoHistory>();
            internal readonly Dictionary<string,LinkedListNode<PhotoHistory>> Index=
                new Dictionary<string,LinkedListNode<PhotoHistory>>(PicturePath.Comparer);
            // No queued Picture references. Discard keys whose rasters retired.
            internal readonly Queue<string> Pending=new Queue<string>();
            internal long Bytes;
            internal int Unused;
        }
        HistoryList history;
        int historyGeneration=1;
        int historyCandidates,historyUnusedEvicted;
        internal int HistoryCandidates {get {lock(gate)return historyCandidates;}}
        internal int HistoryUnusedEvicted {get {lock(gate)return historyUnusedEvicted;}}
        internal int HistoryUnusedCount {get {lock(gate)return history==null?0:history.Unused;}}
        internal long HistoryBytes {get {lock(gate)return history==null?0:history.Bytes;}}
        internal int HistoryCount {get {lock(gate)return history==null?0:history.Index.Count;}}
        internal PhotoHistory History(string path,bool touch=false) {
            lock(gate) {
                LinkedListNode<PhotoHistory> n;
                if(history==null || !history.Index.TryGetValue(path,out n))return null;
                if(touch) {history.Order.Remove(n);history.Order.AddFirst(n);}
                return n.Value;
            }
        }
        void RemoveHistory(string path) {
            LinkedListNode<PhotoHistory> n;
            if(history==null||!history.Index.TryGetValue(path,out n))return;
            if(!n.Value.WasDrawn) {--history.Unused;++historyUnusedEvicted;}
            history.Order.Remove(n);history.Index.Remove(path);
            bytes-=n.Value.Bytes;history.Bytes-=n.Value.Bytes;
        }
        internal void MarkHistoryDrawn(PhotoHistory data) {
            lock(gate) {
                if(data.WasDrawn)return;
                data.WasDrawn=true;
                if(History(data.Path)==data)--history.Unused;
                // Eviction can race the drawing after the last validity check.
                // Keep WPF outside the cache lock and correct that one removal.
                else --historyUnusedEvicted;
            }
        }
        void CancelHistoryQueue() {
            ++historyGeneration;
            if(history!=null)history.Pending.Clear();
        }
        internal void DropHistory() {
            lock(gate) {
                if(history==null)return;
                ++historyGeneration;
                historyUnusedEvicted+=history.Unused;
                bytes-=history.Bytes;history=null;
            }
        }
        // A foreground or immediate hot admission reclaims distant raster
        // bytes first. If those cannot cover it, sacrifice cold bytes BEFORE
        // displacing a visible image, the next turn or the recent turn set.
        long YieldHistory(long required,int incoming) {
            if(history==null||history.Bytes==0||incoming>2)return required;
            long need=required;
            for(var node=order.Last;node!=null;node=node.Previous) {
                if(ReadingRank(node.Value.Key)>2)need-=node.Value.Value.Bytes;
                if(need<=0)return required;
            }
            long before=history.Bytes;
            while(history.Order.Last!=null&&before-history.Bytes<need)
                RemoveHistory(history.Order.Last.Value.Path);
            return required-(before-history.Bytes);
        }
        internal bool QueueHistory(string path,int edge,Picture p,int files,long reserved) {
            lock(gate) {
                if(fit==null || readingRanks==null || gridBases!=null)return false;
                string key=PreviewKey(path,edge);
                LinkedListNode<Entry> node;
                if(!map.TryGetValue(key,out node) || node.Value.Value!=p || !node.Value.PresentedFit ||
                   node.Value.HistoryGeneration==historyGeneration || !PhotoHistory.Eligible(p))return false;
                var existing=History(path);
                if(existing!=null) {
                    if(FileStamp.Same(existing.Stamp,p.SourceStamp)&&existing.Covers(fit))return false;
                    RemoveHistory(path);
                }
                if(history==null)history=new HistoryList();
                node.Value.HistoryGeneration=historyGeneration;
                history.Pending.Enqueue(key);
                ++historyCandidates;
                // Hold only keys until the catalog at observed fit size might
                // overflow, or pending outputs can exhaust the remaining room.
                return files>budget/p.Bytes || bytes+reserved+p.Bytes>budget;
            }
        }
        internal PhotoHistory.Candidate TakeHistory() {
            lock(gate) {
                while(history!=null && history.Pending.Count>0) {
                    string key=history.Pending.Dequeue();
                    LinkedListNode<Entry> node;
                    if(!map.TryGetValue(key,out node)||node.Value.HistoryGeneration!=historyGeneration)continue;
                    string path=key.Substring(key.IndexOf('|')+1);
                    if(history.Index.ContainsKey(path))continue;
                    return new PhotoHistory.Candidate{Generation=historyGeneration,Path=path,Source=node.Value.Value};
                }
                return null;
            }
        }
        internal bool PutHistory(PhotoHistory.Candidate item,PhotoHistory result,long reserved) {
            lock(gate) {
                if(history==null || item.Generation!=historyGeneration || result==null || !result.Covers(fit) ||
                   readingRanks==null || gridBases!=null || history.Index.ContainsKey(item.Path))return false;
                // Reserve actual hot raster bytes and output forecasts. A
                // distant duplicate may be exchanged for its existing JPEG.
                // No unread raster is evicted merely to insert a new JPEG.
                long capacity=budget-reserved;
                LinkedListNode<Entry> duplicate=null;
                for(var n=order.Last;n!=null;n=n.Previous) {
                    var entry=n.Value;
                    if(ReadingRank(entry.Key)<=2)capacity-=entry.Value.Bytes;
                    else if(duplicate==null && entry.PresentedFit && entry.Value.Bytes>=result.Bytes) {
                        string path=entry.Key.Substring(entry.Key.IndexOf('|')+1);
                        var copy=History(path);
                        if(copy!=null&&FileStamp.Same(copy.Stamp,entry.Value.SourceStamp))duplicate=n;
                    }
                }
                if(capacity<result.Bytes)return false;
                if(bytes+result.Bytes>budget && duplicate!=null && history.Bytes+result.Bytes<=capacity)
                    Remove(duplicate);
                long excess=Math.Max(bytes+result.Bytes-budget,history.Bytes+result.Bytes-capacity);
                if(excess>history.Bytes)return false;
                // A transient rise in in-flight forecasts stops growth. Do
                // not purge multiple useful entries on a speculative forecast.
                if(excess>result.Bytes)return false;
                while(bytes+result.Bytes>budget || history.Bytes+result.Bytes>capacity)
                    RemoveHistory(history.Order.Last.Value.Path);
                history.Index.Add(item.Path,history.Order.AddFirst(result));
                ++history.Unused;
                bytes+=result.Bytes;history.Bytes+=result.Bytes;
                return true;
            }
        }
    }

    sealed partial class Loader {
        internal int HistoryAttempts,HistoryStored,HistoryRequests,HistoryDecoded,HistoryDrawn;
        internal int HistoryDrawVersion;
        internal long HistoryDrawTicks;
        internal string HistoryDrawPath;
        internal long HistoryBytes {get{return cache.HistoryBytes;}}
        internal int HistoryCount {get{return cache.HistoryCount;}}
        internal int HistoryCandidates {get{return cache.HistoryCandidates;}}
        internal int HistoryUnusedEvicted {get{return cache.HistoryUnusedEvicted;}}
        internal int HistoryUnusedCount {get{return cache.HistoryUnusedCount;}}
        bool writingHistory,readingHistory;
        // The 1411 CPU replays took roughly 40 ms for a 3.5 MP proxy.
        // Start near that cost, then follow this loader's recent WIC reads.
        // A marginal win is not worth concurrent decoding and a second draw.
        double historyMsPerMegapixel=11;
        internal static bool WorthHistory(Picture picture,double msPerMegapixel) {
            var m=picture.Metrics;
            return m!=null && m.DecodeMs+m.ReadWaitMs >
                1.25*msPerMegapixel*picture.PixelWidth*picture.PixelHeight/1000000.0;
        }
        bool HistoryAllowed {
            get {return allowHistory && !stopped && monitorMemory && systemSpare>0 && systemSpare!=Int64.MaxValue &&
                pressureLevel==0 && resourceMode!=ResourcePolicy.Economy && activity==2 &&
                maxNeighbors>0 && singleFit!=null;}
        }
        internal void HistoryFrame(string path,int edge,Picture p,int count,int ticket) {
            if(p==null || !p.FitRaster || p.Direct!=null || !SingleGpuPool.Supports(path))return;
            lock(gate) {
                if(!HistoryAllowed || ticket!=version || !WorthHistory(p,historyMsPerMegapixel))return;
                if(!cache.QueueHistory(path,edge,p,count,outputReserved+searchBytes) || writingHistory)return;
                writingHistory=true;
                try {if(ThreadPool.QueueUserWorkItem(WriteHistory))return;} catch(Exception) { }
                writingHistory=false;
            }
        }
        void WriteHistory(object unused) {
            var worker=Thread.CurrentThread;
            var priority=worker.Priority;
            bool stoppedWriting=false;
            try {
                worker.Priority=ThreadPriority.BelowNormal;
                // Sample OS memory off both UI and loader locks, using the
                // same throttled query as the normal background workers.
                SampleResources();
                for(;;) {
                    PhotoHistory.Candidate item;
                    long charge;
                    lock(gate) {
                        if(!HistoryAllowed || availableCpus<=1 || (item=cache.TakeHistory())==null) {
                            stoppedWriting=true;writingHistory=false;return;
                        }
                        // At most one source can outlive eviction. Forecast
                        // RGB conversion, WIC encode, and JPEG stream buffers.
                        charge=item.Source.Bytes+12L*item.Source.PixelWidth*item.Source.PixelHeight;
                        if(charge>systemSpare-Interlocked.Read(ref activeEstimate))return;
                        Interlocked.Add(ref activeEstimate,charge);
                        HistoryAttempts++;
                    }
                    try {
                        if(!PhotoHistory.MatchesLocal(item.Path,item.Source.SourceStamp))continue;
                        var result=PhotoHistory.Encode(item.Path,item.Source);
                        lock(gate) {
                            if(result!=null && HistoryAllowed &&
                               cache.PutHistory(item,result,outputReserved+searchBytes)) {
                                HistoryStored++;UpdateOverlayRoom(cache.Bytes);
                            }
                        }
                    } catch(Exception) {
                        // Codec failure leaves the authoritative cache unchanged.
                    } finally {
                        Interlocked.Add(ref activeEstimate,-charge);
                    }
                }
            } catch(Exception) {
                // Optional history is never required for a foreground read.
            } finally {
                lock(gate) {
                    if(!stoppedWriting)writingHistory=false;
                    Monitor.PulseAll(gate);
                }
                worker.Priority=priority;
            }
        }
        void ReleaseHistory(long charge,bool reading) {
            lock(gate) {
                Interlocked.Add(ref activeEstimate,-charge);
                if(reading)readingHistory=false;
                Monitor.PulseAll(gate);
            }
        }
        internal Action<BitmapSource> ProvisionalDrawn=null;
        internal sealed class Arrival : IDisposable {
            internal readonly PhotoHistory Data;
            readonly LoadRequest request;
            internal readonly PhotoDisplay Colors;
            internal BitmapSource Image;
            internal bool Drawn;
            Loader owner;
            internal Arrival(Loader loader,PhotoHistory copy,LoadRequest job) {
                owner=loader;Data=copy;request=job;Colors=loader.DisplayColors;
                Interlocked.Add(ref loader.activeEstimate,copy.Scratch);
            }
            internal void OnDraw() {
                if(Drawn)return;
                Drawn=true;
                // The draw now owns this scratch charge until it is actually
                // replaced. A later turn may start one new decode meanwhile.
                lock(owner.gate)owner.readingHistory=false;
                long now=Stopwatch.GetTimestamp();
                owner.cache.MarkHistoryDrawn(Data);
                if(owner.ProvisionalDrawn!=null)owner.ProvisionalDrawn(Image);
                owner.HistoryDrawPath=request.Path;
                owner.HistoryDrawVersion=request.Version;
                Interlocked.Exchange(ref owner.HistoryDrawTicks,now);
                Interlocked.Increment(ref owner.HistoryDrawn);
            }
            internal bool Current() {
                var loader=owner;
                lock(loader.gate)return loader.HistoryAllowed && loader.Current(request) &&
                    Colors==loader.DisplayColors && loader.cache.History(request.Path)==Data;
            }
            internal bool Decode() {
                if(!Current()||!PhotoHistory.MatchesLocal(request.Path,Data.Stamp))return false;
                long start=Stopwatch.GetTimestamp();
                Image=Data.Read(Colors);
                if(Image==null||!Image.IsFrozen||!Current()||
                   !PhotoHistory.MatchesLocal(request.Path,Data.Stamp))return false;
                double ms=(Stopwatch.GetTimestamp()-start)*1000.0/Stopwatch.Frequency;
                lock(owner.gate)owner.historyMsPerMegapixel=0.8*owner.historyMsPerMegapixel+
                    0.2*ms*1000000.0/Data.Columns/Data.Rows;
                Interlocked.Increment(ref owner.HistoryDecoded);
                return true;
            }
            public void Dispose() {
                var loader=Interlocked.Exchange(ref owner,null);
                if(loader!=null)loader.ReleaseHistory(Data.Scratch,!Drawn);
            }
        }
        // The temporary is part of in-flight scratch until the real image
        // replaces it. No second provisional decode while one is outstanding.
        internal Arrival TryHistory(LoadRequest job) {
            if(job.Fit==null || job.Edge<=0)return null;
            lock(gate) {
                if(readingHistory||!HistoryAllowed||!Current(job))return null;
                var backup=cache.History(job.Path,true);
                if(backup==null||!backup.Covers(job.Fit)||
                   backup.Scratch>systemSpare-Interlocked.Read(ref activeEstimate))return null;
                var temp=new Arrival(this,backup,job);
                readingHistory=true;HistoryRequests++;
                return temp;
            }
        }
    }

    sealed partial class Viewer {
        bool CanShowHistory(LoadRequest job) {
            return settings.JpegHistory && !settings.DisableBackgroundPreload && !slidePlaying && !readingDrag &&
                awaitingPicture && SinglePhotoView && current==job.Path && job.Version==version &&
                presentedPath!=null && !PicturePath.Comparer.Equals(current,presentedPath) &&
                !job.Startup && !job.Reduced && resetViewOnLoad && viewLock==null &&
                pendingView==null && pendingResume==null && stripReturnPath==null && readingSeekPath==null &&
                pendingCrop==null && !cropActive && !singleLoupeActive && !leftLoupeActive &&
                !stripMirrors.Contains(current) && ViewTurns(current)==0 && surface.AnimationFrame==null &&
                (surface.ShowingHistory || (surface.Picture!=null && surface.Picture.Direct==null));
        }
        async void ShowHistory(LoadRequest job) {
            Loader.Arrival temp=null;
            try {
                if(!CanShowHistory(job)||(temp=loader.TryHistory(job))==null)return;
                if(!await Task.Run(()=>temp.Decode()) || !CanShowHistory(job) || !temp.Current() ||
                   !temp.Data.Covers(CurrentPhotoFit()) || temp.Colors!=photoDisplay)return;
                // Keep the old raster and its binding intact for cancellation.
                // While covered, neither image can be used as an action target.
                // Leave the ordinary loading timer running until the real commit.
                surface.ShowHistory(temp,()=>CanShowHistory(job),delegate {
                    if(!awaitingPicture || !SinglePhotoView || current!=job.Path || version!=job.Version)return;
                    hint.Text=HoldingOldPicture?I18n.T("正在載入… · 暫留上一張圖片"):I18n.T("正在載入…");
                    UpdateStatus();
                });
                temp=null;
                hint.Text=I18n.T("正在載入…");
                UpdateStatus();
            } catch(Exception) {
                // A stale or unsupported preview leaves normal loading in charge.
            } finally {if(temp!=null)temp.Dispose();}
        }
    }

    sealed partial class ImageSurface {
        Loader.Arrival arriving;
        internal bool ShowingHistory {get{return arriving!=null;}}
        internal Action HistoryPainted;
        // If B is already on screen when the reader asks for C, don't
        // briefly uncover A. A held proxy is never a command target.
        internal void HoldHistory(string next,bool inspecting=false) {
            if(arriving==null)return;
            if(!arriving.Drawn || next==null || (!inspecting && PicturePath.Comparer.Equals(next,arriving.Data.Path)))ClearHistory();
            else canDrawHistory=null;
        }
        Func<bool> canDrawHistory;
        Action historyFallback;
        internal void ShowHistory(Loader.Arrival temp,Func<bool> eligible,Action fallback) {
            ClearHistory();
            DrawnPicture=null;
            arriving=temp;canDrawHistory=eligible;historyFallback=fallback;
            InvalidateVisual();
        }
        internal void ClearHistory() {
            if(arriving==null)return;
            arriving.Dispose();arriving=null;canDrawHistory=null;historyFallback=null;
            InvalidateVisual();
        }
        bool DrawHistory(DrawingContext dc) {
            if(arriving==null)return false;
            if(AcceptInput || picture==null || picture.Direct!=null || (canDrawHistory!=null && !canDrawHistory()) ||
               arriving.Colors!=DisplayColors || (!arriving.Drawn && !arriving.Current()) || ActualWidth<=0 || ActualHeight<=0) {
                var fallback=historyFallback;
                ClearHistory();
                // The normal OnRender path paints the old raster in this pass.
                // Refresh labels only after leaving OnRender, if still waiting.
                Dispatcher.BeginInvoke(fallback);
                return false;
            }
            var p=arriving.Data;
            double scale=ViewScale.Calculate(p.Width,p.Height,ActualWidth,ActualHeight,false);
            double w=p.Width*scale,h=p.Height*scale;
            double x=HorizontalAlign<0?0:HorizontalAlign>0?ActualWidth-w:(ActualWidth-w)/2;
            dc.DrawImage(arriving.Image,new Rect(x,(ActualHeight-h)/2,w,h));
            if(!arriving.Drawn&&HistoryPainted!=null)HistoryPainted();
            arriving.OnDraw();
            return true;
        }
    }
}
