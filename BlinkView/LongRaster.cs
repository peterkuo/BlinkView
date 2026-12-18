using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace BlinkView {
    // Identity belongs to this decoded overview, not to a filename. A re-open,
    // F5 replacement or case-distinct archive member gets a fresh revision.
    sealed class LongRasterSource {
        static long next;
        public readonly DisplayKey Page;
        public readonly FileStamp Stamp;
        public readonly ColorContext Profile;
        public bool Failed;
        public LongRasterSource(string path,FileStamp stamp,Picture picture) {
            Stamp=stamp;Profile=picture.SourceProfile;
            Page=new DisplayKey(new DisplaySource(path,0,Interlocked.Increment(ref next)),
                new DisplayStyle(),picture.Width,picture.Height);
        }
        public static bool Supports(string path) {
            string ext=Path.GetExtension(path).ToLowerInvariant();
            return (ext==".png" || ext==".jpg" || ext==".jpeg" || ext==".bmp") && !PdfSource.IsEntry(path);
        }
        public static bool Active(Picture p) {return p!=null && p.Rows!=null && !p.Rows.Failed;}

        // Separate from strip/vertical rows. The overview owns the identity,
        // but none of the cached native rectangles or the decoder.
        public static LongRasterSource Region(Picture p) {return p==null?null:p.Region;}
        public bool Progressive {get;private set;}
        // A standard 24-bit BMP over the full-raster limit is already
        // >732 MiB. Never allocate its encoded length via FileBytes.
        public static Picture StreamBmp(string path,PhotoFit fit) {
            if(fit==null || !path.EndsWith(".bmp",StringComparison.OrdinalIgnoreCase) ||
               path.StartsWith(@"\\",StringComparison.Ordinal) || ArchiveSource.IsEntry(path))return null;
            try {
                using(var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete))
                using(var r=new BinaryReader(file)) {
                    if(file.Length<=3*TallImagePolicy.MaxFullPixels || file.Length>uint.MaxValue ||
                       r.ReadUInt16()!=0x4d42 || r.ReadUInt32()!=file.Length || r.ReadUInt32()!=0 ||
                       r.ReadInt32()!=54 || r.ReadInt32()!=40)return null;
                    int w=r.ReadInt32(),h=r.ReadInt32();
                    if(w<=0 || h<=0 || (long)w*h<=TallImagePolicy.MaxFullPixels ||
                       Math.Max(w,h)>=Math.Min(w,h)*TallImagePolicy.LongImageAspectRatioThreshold ||
                       r.ReadUInt16()!=1 || r.ReadUInt16()!=24 || r.ReadInt32()!=0 ||
                       w>int.MaxValue/3-1 || 54L+((3L*w+3)&~3L)*h!=file.Length)return null;
                    int dw,dh;fit.Target(w,h,out dw,out dh);
                    file.Position=0;
                    var frame=BitmapDecoder.Create(file,BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.None).Frames[0];
                    if(frame.PixelWidth!=w || frame.PixelHeight!=h)return null;
                    var small=new TransformedBitmap(frame,new ScaleTransform((double)dw/w,(double)dh/h));
                    var b=new FormatConvertedBitmap(small,PixelFormats.Pbgra32,null,0);
                    int stride=checked(b.PixelWidth*4);
                    byte[] data=new byte[checked(stride*b.PixelHeight)];
                    b.CopyPixels(data,stride,0);
                    var bmp=BitmapSource.Create(b.PixelWidth,b.PixelHeight,96,96,PixelFormats.Pbgra32,null,data,stride);
                    bmp.Freeze();
                    return new Picture {Bitmap=bmp,Width=w,Height=h,Engine="WIC / BMP"};
                }
            } catch(IOException) {return null;} catch(UnauthorizedAccessException) {return null;}
        }
        static int Pair(Stream s) {
            int a=s.ReadByte(),b=s.ReadByte();
            if(a<0 || b<0)throw new EndOfStreamException();
            return (a<<8)|b;
        }
        static bool JpegFrame(Stream s,int w,int h,out bool progressive) {
            progressive=false;
            if(Pair(s)!=0xffd8)return false;
            bool sawFrame=false;
            // Only inspect a small metadata prefix. Larger metadata retains
            // the regular bounded fallback. Not an input file size limit.
            while(s.Position<Math.Min(s.Length,1048576L)) {
                int id=Pair(s),size=Pair(s)-2;
                if(size<0 || size>s.Length-s.Position)return false;
                long next=s.Position+size;
                if(id==0xffc0 || (id==0xffc2 && (long)w*h<=TallImagePolicy.MaxFullPixels)) {
                    if(sawFrame || size!=15 || s.ReadByte()!=8 || Pair(s)!=h || Pair(s)!=w || s.ReadByte()!=3)return false;
                    sawFrame=true;progressive=id==0xffc2;
                } else if(id==0xffda) {
                    int n=s.ReadByte();
                    return sawFrame && n>=1 && n<=3 && size==4+2*n && (progressive || n==3);
                } else if(id==0xffe2 && size>=4) {
                    if(Pair(s)==0x4d50 && Pair(s)==0x4600)return false; // MPF
                } else if(id!=0xffc4 && id!=0xffdb && id!=0xffdd && id!=0xfffe && (id<0xffe0 || id>0xffef))return false;
                s.Position=next;
            }
            return false;
        }
        static bool SupportsRegion(Stream s,string ext,int w,int h) {
            bool progressive;
            return CheckRegion(s,ext,w,h,out progressive);
        }
        static bool CheckRegion(Stream s,string ext,int w,int h,out bool progressive) {
            progressive=false;
            if(ext==".jpeg" || ext==".jpg")return JpegFrame(s,w,h,out progressive);
            using(var r=new BinaryReader(s)) {
                if(ext==".bmp") {
                    if(r.ReadUInt16()!=0x4d42)return false;
                    s.Position=14;
                    return r.ReadUInt32()==40 && r.ReadInt32()==w && r.ReadInt32()==h &&
                        r.ReadUInt16()==1 && r.ReadUInt16()==24 && r.ReadUInt32()==0;
                }
                if(ext!=".png" || r.ReadUInt64()!=0x0a1a0a0d474e5089UL || r.ReadUInt32()!=0x0d000000 ||
                   r.ReadUInt32()!=0x52444849)return false;
                if((Pair(s)<<16|Pair(s))!=w || (Pair(s)<<16|Pair(s))!=h || r.ReadByte()!=8)return false;
                int type=r.ReadByte();
                if((type!=2 && type!=3 && type!=6) || r.ReadByte()!=0 || r.ReadByte()!=0 || r.ReadByte()!=0)return false;
                s.Position+=4;
                while(s.Position<Math.Min(s.Length,1048576L)) {
                    long length=(long)Pair(s)*65536+Pair(s);
                    uint kind=r.ReadUInt32();
                    if(length+4>s.Length-s.Position)return false;
                    if(kind==0x4c546361 || kind==0x534e5274)return false; // acTL, tRNS
                    if(kind==0x54414449)return true;
                    s.Position+=length+4;
                }
                return false;
            }
        }
        // Probe the actual file on the decoder worker, never on mouse move.
        public static void PrepareRegion(string path,Picture p) {
            if(p==null || p.Width<=0 || p.Height<=0 || p.Region!=null ||
               Math.Max(p.Width,p.Height)>=Math.Min(p.Width,p.Height)*TallImagePolicy.LongImageAspectRatioThreshold ||
               p.SourceStamp==null || p.IsPdf || p.Rows!=null || p.Orientation!=1 ||
               p.Direct==null && p.Bitmap==null && p.Slices==null || p.PixelWidth>=p.Width && p.PixelHeight>=p.Height ||
               p.Metrics!=null && p.Metrics.UsedEmbeddedThumbnail || path.StartsWith(@"\\",StringComparison.Ordinal) ||
               !Supports(path) || ArchiveSource.IsEntry(path))return;
            try {
                bool progressive;
                using(var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)) {
                    if(!FileStamp.Same(p.SourceStamp,FileStamp.FromHandle(file.SafeFileHandle)) ||
                       !CheckRegion(file,Path.GetExtension(path).ToLowerInvariant(),p.Width,p.Height,out progressive))return;
                }
                p.Region=new LongRasterSource(path,p.SourceStamp,p) {Progressive=progressive};
            } catch(IOException) {} catch(UnauthorizedAccessException) {}
        }
    }

    // Keep a sequential WIC frame on one worker. Never share a mutable decoder
    // with WPF. One frozen, detached band is the unit of delivery.
    sealed class LongRasterReader : IDisposable {
        // WIC can bypass FileStream.Read via its native handle. Expose a
        // seekable Stream so counters include reads after a decoder rewind.
        sealed class MeteredStream : Stream {
            readonly FileStream file;
            public long Bytes;
            public MeteredStream(string path) {
                file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            }
            public override bool CanRead {get{return true;}}
            public override bool CanWrite {get{return false;}}
            public override bool CanSeek {get{return true;}}
            public override long Length {get{return file.Length;}}
            public override long Position {get{return file.Position;} set{file.Position=value;}}
            public override long Seek(long delta,SeekOrigin origin) {return file.Seek(delta,origin);}
            public override void SetLength(long length) {throw new NotSupportedException();}
            public override void Write(byte[] buffer,int offset,int count) {throw new NotSupportedException();}
            public override void Flush() {}
            protected override void Dispose(bool disposing) {if(disposing)file.Dispose();base.Dispose(disposing);}
            public override int Read(byte[] buffer,int offset,int count) {
                int n=file.Read(buffer,offset,count);Bytes+=n;return n;
            }
        }
        ArchiveSource.Lease lease;
        MeteredStream stream;
        BitmapSource frame;
        byte[] tail;
        int endRow,lastX;
        public long Bytes {get {return stream==null?0:stream.Bytes;}}
        public BitmapSource Read(LongRasterSource source,Int32Rect region,PhotoDisplay colors) {
            string path=source.Page.Source.Path;
            if(!FileStamp.Same(source.Stamp,FileStamp.ForPicture(path)))throw new IOException();
            if(frame==null) {
                // WIC may need full coefficient planes even for one rectangle.
                long total,available,commit;
                if(source.Progressive && (!MemoryInfo.ReadAvailable(out total,out available,out commit) ||
                   ResourcePolicy.Headroom(total,available,commit)<8L*source.Page.GridWidth*source.Page.GridHeight))
                    throw new InsufficientMemoryException();
                lease=ArchiveSource.Materialize(path);
                stream=new MeteredStream(lease.Path);
                var decoder=BitmapDecoder.Create(stream,BitmapCreateOptions.IgnoreColorProfile|BitmapCreateOptions.PreservePixelFormat,
                    BitmapCacheOption.None);
                var first=decoder.Frames[0];
                if(first.PixelWidth!=source.Page.GridWidth || first.PixelHeight!=source.Page.GridHeight)
                    throw new InvalidDataException();
                frame=new FormatConvertedBitmap(first,PixelFormats.Pbgra32,null,0);
            }
            int stride=checked(region.Width*4);
            var pixels=new byte[checked(stride*region.Height)];
            // A forward PNG read must not rewind just to fetch the border.
            int shared=2*LongRasterWindow.Border;
            if(tail!=null && region.X==lastX && tail.Length==stride*shared && region.Y+shared==endRow && region.Height>shared) {
                Buffer.BlockCopy(tail,0,pixels,0,tail.Length);
                frame.CopyPixels(new Int32Rect(region.X,endRow,region.Width,region.Height-shared),pixels,stride,tail.Length);
            } else frame.CopyPixels(region,pixels,stride,0);
            lastX=region.X;
            endRow=region.Y+region.Height;
            if(region.Height>=shared) {
                if(tail==null || tail.Length!=stride*shared)tail=new byte[stride*shared];
                Buffer.BlockCopy(pixels,pixels.Length-tail.Length,tail,0,tail.Length);
            } else tail=null;
            if(!FileStamp.Same(source.Stamp,FileStamp.ForPicture(path)))throw new IOException();
            var detached=BitmapSource.Create(region.Width,region.Height,96,96,PixelFormats.Pbgra32,null,pixels,stride);
            detached.Freeze();
            return colors==null?detached:colors.View(detached,source.Profile);
        }
        public void Dispose() {
            frame=null;
            if(stream!=null)stream.Dispose();
            if(lease!=null)lease.Dispose();
        }
    }

    // UI owns the plan, budget and images. Only the reader thread touches WIC
    // frames/streams. A borrowed band stays charged until completion or discard.
    sealed class LongRasterWindow : IDisposable {
        const int Rows=1024;
        internal const int Border=4;
        readonly Loader loader;
        readonly Dispatcher ui;
        readonly Action redraw;
        readonly DisplayScheduler queue=new DisplayScheduler(0,0);
        readonly Dictionary<DisplayBudget.Block,BitmapSource> pixels=new Dictionary<DisplayBudget.Block,BitmapSource>();
        readonly Dictionary<DisplaySource,LongRasterSource> sources=new Dictionary<DisplaySource,LongRasterSource>();
        readonly List<DisplayDemand> demands=new List<DisplayDemand>();
        readonly BlockingCollection<Action> commands=new BlockingCollection<Action>();
        readonly Dictionary<DisplaySource,LongRasterReader> readers=new Dictionary<DisplaySource,LongRasterReader>();
        Thread worker;
        PhotoDisplay colors;
        long sequence,windowBytes,baseBytes;
        readonly ReadingPace pace=new ReadingPace();
        double previous,screenHeight;
        int horizon;
        object track;
        static double Now {get{return System.Diagnostics.Stopwatch.GetTimestamp()/(double)System.Diagnostics.Stopwatch.Frequency;}}
        public int Ahead(object page,double position,double screen,int limit) {
            double distance=Math.Abs(position-previous)/screen;
            if(page!=track || screenHeight!=screen || distance>horizon+1)pace.Reset();
            else if(distance>0)pace.Move(Now,distance);
            previous=position;screenHeight=screen;track=page;
            horizon=pace.Screens(Now,limit);
            return horizon;
        }
        bool planned,regionPlan;
        LongRasterSource paused;
        bool closed,busy,background;
        public long ReadBytes,ReadRows,Reads,Opens;
        public int Visible,Missing,Failures,VisiblePages;
        public long Bytes {get{return queue.Held+queue.Pending;}}
        public LongRasterWindow(Loader loader,Dispatcher ui,Action redraw) {
            this.loader=loader;this.ui=ui;this.redraw=redraw;
        }
        public void Begin(PhotoDisplay display,bool preload) {
            regionPlan=false;
            sequence++;Visible=Missing=VisiblePages=0;windowBytes=baseBytes=0;
            sources.Clear();demands.Clear();
            if(colors!=display) {
                // A different display transform cannot use the old cache.
                if(colors!=null)ClearPlan();
                colors=display;
            }
            background=preload && !loader.MemoryPressure && loader.PreloadLimit>1;
        }
        static DisplayKey Band(DisplayKey page,int y) {
            int top=Math.Max(0,y-Border),bottom=Math.Min(page.GridHeight,y+Rows+Border);
            return page.Crop(new Int32Rect(0,top,page.GridWidth,bottom-top));
        }
        // Coordinates are normalized to one source page. A screen may span
        // several pages. Read native samples once across all zoom levels.
        public void Include(Picture pic,double top,double bottom,double screen,int direction,int ahead,int behind) {
            if(!LongRasterSource.Active(pic) || screen<=0)return;
            var source=pic.Rows;
            var page=source.Page;
            double height=page.GridHeight;
            double start=top*height,end=bottom*height,step=screen*height;
            if(!background)ahead=behind=0;
            double low=Math.Max(0,start-(direction<0?ahead:behind)*step);
            double high=Math.Min(height,end+(direction<0?behind:ahead)*step);
            if(low>=high)return;
            sources[page.Source]=source;
            baseBytes+=pic.Bytes;
            for(int y=(int)low/Rows*Rows;y<high;y+=Rows) {
                bool visible=y<end && y+Rows>start;
                double distance=y>=end?y-end:start-y-Rows;
                bool forward=direction>0?y>=end:y+Rows<=start;
                var priority=visible?DisplayPriority.VisibleDetail:
                    forward && distance<step?DisplayPriority.UpcomingBase:DisplayPriority.Ahead;
                var band=Band(page,y);
                // Keep the previously seen screen, but never rewind a
                // sequential decoder for unseen rows behind a jump.
                if(!visible && !forward && queue.Cached(band)==null)continue;
                windowBytes+=DisplayBudget.BgraBytes(band);
                // Within the same urgency read top to bottom, also on reversal.
                demands.Add(new DisplayDemand(sequence,band,priority,y));
            }
        }
        public void Commit(int missingPages=0) {
            if(closed)return;
            if(demands.Count==0) {Reset();return;}
            // Reserve adjacent overviews before borrowing for off-screen rows.
            // Replace this estimate with their actual bytes at the next paint.
            if(missingPages>0)baseBytes+=missingPages*(baseBytes/sources.Count);
            queue.Advance(new DisplayPlan(0,sequence,demands.ToArray()));
            planned=true;
            queue.SetGrant(Math.Min(windowBytes,loader.RowGrant(baseBytes)));
            if(worker!=null) {
                var keep=sources.Keys.ToArray();
                commands.Add(()=>ReleaseExcept(keep));
            }
            Pump();
        }
        // Native, disjoint 1:1 source rectangles. Center the horizontal
        // division to fit a centered UHD viewport in one sequential pass.
        internal static IEnumerable<DisplayKey> RegionKeys(DisplayKey page,Rect visible) {
            const int columns=4096;
            var clipped=Rect.Intersect(new Rect(0,0,page.GridWidth,page.GridHeight),visible);
            if(clipped.IsEmpty || clipped.Width<=0 || clipped.Height<=0)yield break;
            int middle=Math.Max(0,(page.GridWidth-columns)/2);
            int start=middle+(int)Math.Floor((clipped.X-middle)/columns)*columns;
            for(long x=start;x<clipped.Right;x+=columns) {
                int left=(int)Math.Max(0,x),right=(int)Math.Min(page.GridWidth,x+columns);
                for(long y=(int)clipped.Y/Rows*Rows;y<clipped.Bottom;y+=Rows)
                    yield return page.Crop(new Int32Rect(left,(int)y,right-left,(int)Math.Min(Rows,page.GridHeight-y)));
            }
        }
        public bool DrawRegion(DrawingContext dc,Picture pic,LongRasterSource source,Rect page,Rect visible,UIElement owner) {
            regionPlan=true;
            sources[source.Page.Source]=source;baseBytes=pic.Bytes;
            foreach(var key in RegionKeys(source.Page,visible)) {
                windowBytes+=DisplayBudget.BgraBytes(key);
                demands.Add(new DisplayDemand(sequence,key,DisplayPriority.VisibleDetail,demands.Count));
            }
            if(demands.Count==0){Reset();return false;}
            Commit();
            foreach(var d in demands) {
                var rect=d.Key.Region;
                var dst=new Rect(page.X+rect.X,page.Y+rect.Y,rect.Width,rect.Height);
                var result=queue.Cached(d.Key);
                BitmapSource b;
                Visible++;
                if(result!=null && pixels.TryGetValue(result.Block,out b)) {
                    dc.DrawImage(b,dst);
                    queue.Painted(result);
                } else {
                    Missing++;
                    dc.PushClip(new RectangleGeometry(dst));
                    if(pic.Direct!=null)((ImageSurface)owner).DrawSingleGpu(dc,page);
                    else Preview(dc,pic,page,colors,owner,dst);
                    dc.Pop();
                }
            }
            return true;
        }
        public bool Waiting {get{return busy;}}
        void Sweep() {
            foreach(var key in pixels.Keys.Where(k=>!k.Resident).ToArray())pixels.Remove(key);
            loader.ReportRows(Bytes);
        }
        public void Refresh() {
            if(closed || demands.Count==0)return;
            paused=null;
            queue.SetGrant(Math.Min(windowBytes,loader.RowGrant(baseBytes)));
            Pump();
        }
        void ClearPlan() {
            planned=false;paused=null;demands.Clear();sources.Clear();
            queue.Advance(new DisplayPlan(0,++sequence));
            queue.SetGrant(0);Sweep();
            if(worker!=null)commands.Add(()=>ReleaseExcept(null));
        }
        public void Reset() {
            if(!closed && planned) {track=null;ClearPlan();}
        }
        void ReleaseExcept(DisplaySource[] keep) {
            foreach(var key in readers.Keys.ToArray())if(keep==null || !keep.Contains(key)) {
                readers[key].Dispose();readers.Remove(key);
            }
        }
        void Run() {
            try {
                while(!commands.IsCompleted) {
                    Action action;
                    if(commands.TryTake(out action,readers.Count==0?Timeout.Infinite:2000))action();
                    else ReleaseExcept(null);
                }
            } finally {ReleaseExcept(null);}
        }
        void Pump() {
            if(busy || closed || (paused!=null && sources.ContainsKey(paused.Page.Source))) {Sweep();return;}
            var task=queue.Take(background && !loader.MemoryPressure);
            Sweep();
            if(task==null)return;
            busy=true;queue.BeginDecode(task);
            if(worker==null) {
                worker=new Thread(Run) {IsBackground=true,Name="BlinkView long photo"};
                worker.SetApartmentState(ApartmentState.STA);
                worker.Start();
            }
            var source=sources[task.Key.Source];var display=colors;
            commands.Add(delegate {
                BitmapSource output=null;
                bool waitForMemory=false;
                double started=Now;
                if(!task.Cancelled) {
                    LongRasterReader reader;
                    if(!readers.TryGetValue(task.Key.Source,out reader)) {
                        readers.Add(task.Key.Source,reader=new LongRasterReader());Opens++;
                    }
                    long before=reader.Bytes;
                    try {
                        output=reader.Read(source,task.Key.Region,display);
                        ReadRows+=task.Key.Region.Height;Reads++;
                    } catch(Exception ex) {
                        waitForMemory=ex is OutOfMemoryException;
                        readers.Remove(task.Key.Source);reader.Dispose();
                    }
                    ReadBytes+=Math.Max(0,reader.Bytes-before);
                }
                double elapsed=Now-started;
                if(!ui.HasShutdownStarted)ui.BeginInvoke(DispatcherPriority.Render,new Action(delegate {
                    busy=false;
                    var result=output!=null?queue.Finish(task,task.Key,DisplayBudget.BgraBytes(task.Key)):queue.Finish(task);
                    if(closed)return;
                    if(result!=null) {
                        pixels[result.Block]=output;
                        pace.Rendered(elapsed*Math.Max(1,demands.Count(d=>d.Visible)));
                    }
                    if(waitForMemory && regionPlan && !task.Cancelled) {
                        // Keep the overview and completed pieces. Retry only
                        // after the next resource sample, never via a larger decode.
                        paused=source;queue.Retry(task);Sweep();redraw();return;
                    }
                    bool failed=output==null && !task.Cancelled;
                    if(failed) {
                        source.Failed=true;Failures++;
                        if(regionPlan)Reset();
                    }
                    if(failed || (!task.Cancelled && task.Priority==DisplayPriority.VisibleDetail))redraw();
                    Pump();
                }));
            });
        }
        public static double Origin(Visual surface) {
            var host=PresentationSource.FromVisual(surface);
            if(host==null || host.RootVisual==null || host.CompositionTarget==null)return 0;
            var origin=surface.TransformToAncestor(host.RootVisual).Transform(new Point());
            return host.CompositionTarget.TransformToDevice.Transform(origin).Y;
        }
        public static void Preview(DrawingContext dc,Picture pic,Rect page,PhotoDisplay display,UIElement owner,Rect clip) {
            if(pic.Slices==null) {dc.DrawImage(display.View(pic.Bitmap,pic.SourceProfile),page);return;}
            double step=page.Height/pic.PixelHeight;
            for(int i=0;i<pic.Slices.Length;i++) {
                var slice=pic.Slices[i];
                var bounds=new Rect(page.X,page.Y+i*pic.SliceHeight*step,page.Width,slice.PixelHeight*step);
                if(bounds.IntersectsWith(clip))dc.DrawImage(display.ViewSlice(slice,pic.SourceProfile,owner),bounds);
            }
        }
        // Clip the padded rasters to disjoint cores. Both edges use the same
        // page origin; the preview is drawn only where a core is missing.
        public bool Draw(DrawingContext dc,Picture pic,Rect page,double top,double bottom,double scale,double origin,Action<Rect> preview) {
            if(!LongRasterSource.Active(pic))return false;
            var source=pic.Rows.Page;
            if(top<1 && bottom>0)VisiblePages++;
            int height=source.GridHeight;
            double dy=page.Height/height;
            for(int y=(int)Math.Max(0,top*height)/Rows*Rows;y<Math.Min(height,bottom*height);y+=Rows) {
                var key=Band(source,y);
                var result=queue.Cached(key);
                BitmapSource bitmap=null;
                Visible++;
                // Snap only the shared clip edges. Fractional clips otherwise
                // blend the background through two partly transparent edges.
                double a=page.Y+y*dy,b=page.Y+Math.Min(height,y+Rows)*dy;
                if(y>0)a=(Math.Round(a*scale+origin)-origin)/scale;
                if(y+Rows<height)b=(Math.Round(b*scale+origin)-origin)/scale;
                var clip=new Rect(page.X,a,page.Width,Math.Max(0,b-a));
                dc.PushClip(new RectangleGeometry(clip));
                if(result!=null && pixels.TryGetValue(result.Block,out bitmap)) {
                    dc.DrawImage(bitmap,new Rect(page.X,page.Y+key.Region.Y*dy,page.Width,key.Region.Height*dy));
                    queue.Painted(result);
                } else {Missing++;preview(clip);}
                dc.Pop();
            }
            return true;
        }
        public void Dispose() {
            closed=true;queue.Close();pixels.Clear();commands.CompleteAdding();loader.ReportRows(0);
        }
    }
    sealed partial class Viewer {
        LongRasterWindow longRows;
        double lastRowTop;
        LongRasterSource lastRows;
        int rowDirection=1;
        void InitializeLongRows() {
            longRows=new LongRasterWindow(loader,Dispatcher,delegate {
                if(stripMode) {
                    if(longRows.Failures>0)SyncStripVisibleAspects(true);
                    stripSurface.InvalidateVisual();
                } else {
                    if(surface.Picture!=null && surface.Picture.Rows!=null && surface.Picture.Rows.Failed)Detail();
                    if(RegionEnabled() && surface.Picture.Region.Failed) {
                        if((long)surface.Picture.Width*surface.Picture.Height<=TallImagePolicy.MaxFullPixels)Detail();
                        else {pageLoadErrorPath=current;UpdateRetryActions();}
                    }
                    surface.InvalidateVisual();
                }
            });
            surface.DrawRows=DrawSingleRows;
            Closed+=delegate {longRows.Dispose();};
        }
        int RowsBehind {get {return Math.Min(1,settings.BehindLimit);}}
        bool RegionEnabled() {
            var p=surface.Picture;
            return p!=null && p.Region!=null && SinglePhotoView && HasPresentedView && !surface.FitMode && !loadingDetail &&
                !cropActive && pendingCrop==null && !singleLoupeActive && !leftLoupeActive &&
                surface.Rotation%360==0 && !surface.FlipHorizontal && surface.AnimationFrame==null &&
                Math.Abs(surface.Zoom*surface.DeviceScale-1)<=0.000001 &&
                ((long)p.Width*p.Height>TallImagePolicy.MaxFullPixels?settings.HugePhotoRegions:settings.PhotoRegionFirst);
        }
        LongRasterSource regionDrawn;
        Vector regionPan;
        Size regionSize;
        PhotoDisplay regionDisplay;
        string regionQuality;
        bool regionReady;
        bool VisibleRegionReady() {
            return regionReady && regionDrawn!=null && regionDrawn==LongRasterSource.Region(surface.Picture) &&
                regionPan==surface.Pan && regionSize==surface.RenderSize && regionDisplay==photoDisplay;
        }
        string RegionQualityText() {
            if(regionDrawn==null || regionDrawn!=LongRasterSource.Region(surface.Picture) || regionPan!=surface.Pan ||
               regionSize!=surface.RenderSize || regionDisplay!=photoDisplay)return I18n.T("正在載入原圖");
            return regionQuality;
        }
        bool DrawPhotoRegion(DrawingContext dc,Picture pic,Rect page,double center) {
            var source=LongRasterSource.Region(pic);
            double w=surface.ActualWidth/surface.Zoom,h=surface.ActualHeight/surface.Zoom;
            var visible=new Rect(Math.Round((pic.Width-w)*0.5-surface.Pan.X/surface.Zoom),
                Math.Round(pic.Height*0.5-center/surface.Zoom),Math.Ceiling(w),Math.Ceiling(h));
            longRows.Begin(photoDisplay,false);
            bool drawn=!source.Failed && longRows.DrawRegion(dc,pic,source,page,visible,surface);
            regionReady=drawn && longRows.Missing==0;
            if(!drawn)longRows.Reset();
            string quality=source.Failed?I18n.T("預覽（原圖載入失敗）"):
                (drawn && longRows.Missing==0?I18n.T("可見區域原圖"):longRows.Waiting?I18n.T("正在載入原圖"):I18n.T("預覽"));
            bool notify=RegionQualityText()!=quality || regionQuality!=quality;
            regionDrawn=source;regionPan=surface.Pan;regionSize=surface.RenderSize;
            regionDisplay=photoDisplay;regionQuality=quality;
            if(notify)Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(delegate {
                if(IsLoaded && RegionEnabled())UpdateInfo();
            }));
            return drawn;
        }
        bool DrawSingleRows(DrawingContext dc,Rect page,double center) {
            var pic=surface.Picture;
            if(RegionEnabled())return DrawPhotoRegion(dc,pic,page,center);
            if(stripMode || gridSide!=1 || !LongRasterSource.Active(pic) || surface.Zoom<=0 || surface.Rotation%360!=0 ||
               surface.Zoom*surface.DeviceScale*pic.Width<=pic.PixelWidth)return false;
            double screen=surface.ActualHeight/(surface.Zoom*pic.Height);
            double top=0.5-center/(surface.Zoom*pic.Height);
            if(lastRows==pic.Rows && lastRowTop!=top)rowDirection=top>lastRowTop?1:-1;
            lastRows=pic.Rows;lastRowTop=top;
            longRows.Begin(photoDisplay,settings.ResourceMode!=1 && IsActive);
            int ahead=longRows.Ahead(pic.Rows,top,screen,settings.AheadLimit);
            longRows.Include(pic,top,top+screen,screen,rowDirection,ahead,RowsBehind);
            longRows.Commit();
            return longRows.Draw(dc,pic,page,top,top+screen,surface.DeviceScale*surface.Zoom,center*surface.DeviceScale+LongRasterWindow.Origin(surface),
                clip=>LongRasterWindow.Preview(dc,pic,page,photoDisplay,surface,clip));
        }
        void PlanStripRows(double scroll,double height,double dpi) {
            if(loader==null) {longRows.Reset();return;}
            int first,last;
            int ahead=longRows.Ahead(stripPlan,scroll,height,settings.AheadLimit);
            if(!stripPlan.VisibleRange(scroll,height,height*Math.Max(ahead,RowsBehind),out first,out last))return;
            longRows.Begin(photoDisplay,settings.ResourceMode!=1 && IsActive);
            int missing=0;
            for(int i=first;i<=last;i++) {
                var pic=loader.PeekRows(files[i]);
                if(pic==null && files[i]==stripEntryPath && stripEntryBase!=null)pic=stripEntryBase.Target as Picture;
                if(pic==null) {missing++;continue;}
                if(!LongRasterSource.Active(pic) || stripPlan.WidthOf(i)*dpi<=pic.PixelWidth)continue;
                double y=stripPlan.TopOf(i),h=stripPlan.TopOf(i+1)-y;
                if(h>0)longRows.Include(pic,(scroll-y)/h,(scroll+height-y)/h,height/h,stripDirection,ahead,RowsBehind);
            }
            longRows.Commit(missing);
        }
    }
}
