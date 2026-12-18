using System;
using System.Threading;
using System.Windows;

namespace BlinkView {
    // Construct from the catalog's already separated container and member.
    // Do not probe the filesystem (including NAS) from dictionary operations.
    sealed class DisplaySource : IEquatable<DisplaySource> {
        public readonly string Path, Member;
        public readonly long Generation, Revision;
        public readonly int Page; // one-based PDF page, zero for a raster source

        // For callers with a combined archive path. Split once, outside loader
        // locks, since PicturePath.Comparer may otherwise need Directory.Exists.
        public static DisplaySource FromPath(string path,long generation,long revision,int page=0) {
            string outer,member;
            return ArchiveSource.Split(path,out outer,out member)
                ? new DisplaySource(outer,generation,revision,page,member)
                : new DisplaySource(path,generation,revision,page);
        }
        public DisplaySource(string path,long generation,long revision,int page=0,string member=null) {
            if(String.IsNullOrEmpty(path))throw new ArgumentException("path");
            if(page<0)throw new ArgumentOutOfRangeException("page");
            Path=path; Member=member==null?null:member.Replace('\\','/'); Generation=generation; Revision=revision; Page=page;
        }
        public bool Equals(DisplaySource other) {
            return other!=null && Generation==other.Generation && Revision==other.Revision && Page==other.Page &&
                String.Equals(Path,other.Path,StringComparison.OrdinalIgnoreCase) && Member==other.Member;
        }
        public override bool Equals(object obj) { return Equals(obj as DisplaySource); }
        public override int GetHashCode() {
            unchecked {
                int hash=StringComparer.OrdinalIgnoreCase.GetHashCode(Path);
                hash=hash*31+(Member==null?0:Member.GetHashCode());
                return ((hash*31+Generation.GetHashCode())*31+Revision.GetHashCode())*31+Page;
            }
        }
    }

    // Versions represent the effective output, including plug-in settings.
    // A disabled transformation uses its identity version, independent of UI mode.
    sealed class DisplayStyle : IEquatable<DisplayStyle> {
        readonly int orientation;
        readonly long color,monitor,text,font,palette;
        public DisplayStyle(int orientation=1,long color=0,long monitor=0,long text=0,long font=0,long palette=0) {
            if(orientation<1 || orientation>8)throw new ArgumentOutOfRangeException("orientation");
            this.orientation=orientation; this.color=color; this.monitor=monitor;
            this.text=text; this.font=font; this.palette=palette;
        }
        public bool Equals(DisplayStyle other) {
            return other!=null && orientation==other.orientation && color==other.color && monitor==other.monitor &&
                text==other.text && font==other.font && palette==other.palette;
        }
        public override bool Equals(object obj) { return Equals(obj as DisplayStyle); }
        public override int GetHashCode() {
            unchecked {
                int hash=(orientation*31+color.GetHashCode())*31+monitor.GetHashCode();
                return ((hash*31+text.GetHashCode())*31+font.GetHashCode())*31+palette.GetHashCode();
            }
        }
    }

    // Exact dictionary identity is distinct from directional pixel reuse.
    // Grid = oriented original pixels for photos, target page pixels for PDF.
    // Region is the valid core only. Filter padding must never count as coverage.
    sealed class DisplayKey : IEquatable<DisplayKey> {
        public readonly DisplaySource Source;
        public readonly DisplayStyle Style;
        public readonly int GridWidth,GridHeight,RasterWidth,RasterHeight;
        public readonly Int32Rect Region,PixelRegion;
        public int PixelWidth { get { return PixelRegion.Width; } }
        public int PixelHeight { get { return PixelRegion.Height; } }

        // A catalog decode can be requested before either dimension is known.
        // Keep exact spelling (including case-sensitive CBZ members) without
        // asking the filesystem to split a virtual path under the loader lock.
        public readonly int DecodeEdge=-1;
        static readonly DisplayStyle catalogStyle=new DisplayStyle();
        public DisplayKey(string catalogPath,long generation,int edge) {
            if(edge<0)throw new ArgumentOutOfRangeException("edge");
            Source=new DisplaySource(catalogPath,generation,0);
            Style=catalogStyle;
            DecodeEdge=edge;
        }

        public DisplayKey(DisplaySource source,DisplayStyle style,int width,int height)
            : this(source,style,width,height,width,height) {}
        public DisplayKey(DisplaySource source,DisplayStyle style,int width,int height,int pixelsX,int pixelsY)
            : this(source,style,width,height,new Int32Rect(0,0,width,height),pixelsX,pixelsY) {}
        // Both grids describe the whole page, even when only one core exists.
        // A decoded result must use its actual grid and valid core.
        DisplayKey(DisplaySource source,DisplayStyle style,int width,int height,Int32Rect core,int pixelsX,int pixelsY) {
            if(source==null)throw new ArgumentNullException("source");
            if(style==null)throw new ArgumentNullException("style");
            ValidateCore(width,height,core);
            if(pixelsX<=0 || pixelsX>width || (source.Page!=0 && pixelsX!=width))
                throw new ArgumentOutOfRangeException("pixelsX");
            if(pixelsY<=0 || pixelsY>height || (source.Page!=0 && pixelsY!=height))
                throw new ArgumentOutOfRangeException("pixelsY");
            Source=source; Style=style; GridWidth=width; GridHeight=height;
            Region=core; RasterWidth=pixelsX; RasterHeight=pixelsY;
            int x=(int)((long)core.X*pixelsX/width);
            int y=(int)((long)core.Y*pixelsY/height);
            int right=(int)(((long)(core.X+core.Width)*pixelsX+width-1)/width);
            int bottom=(int)(((long)(core.Y+core.Height)*pixelsY+height-1)/height);
            PixelRegion=new Int32Rect(x,y,right-x,bottom-y);
        }

        static void ValidateCore(int width,int height,Int32Rect core) {
            if(width<=0 || height<=0 || core.X<0 || core.Y<0 || core.Width<=0 || core.Height<=0 ||
                core.Width>width-core.X || core.Height>height-core.Y)throw new ArgumentOutOfRangeException("core");
        }

        // Crop from the original sampling grid, not another rounded crop.
        public DisplayKey Crop(Int32Rect core) {
            if(Region.Width!=GridWidth || Region.Height!=GridHeight)throw new InvalidOperationException("Expected full grid");
            if(core==Region)return this;
            return new DisplayKey(Source,Style,GridWidth,GridHeight,core,RasterWidth,RasterHeight);
        }

        bool SameGrid(DisplayKey other) {
            return other!=null && DecodeEdge==other.DecodeEdge &&
                (DecodeEdge<0 || Source.Path==other.Source.Path) && GridWidth==other.GridWidth && GridHeight==other.GridHeight &&
                Source.Equals(other.Source) && Style.Equals(other.Style);
        }
        internal bool OverlapsGrid(DisplayKey other) {
            return SameGrid(other) && !Intersect(Region,other.Region).IsEmpty;
        }
        public bool Equals(DisplayKey other) {
            return SameGrid(other) && Region==other.Region && RasterWidth==other.RasterWidth && RasterHeight==other.RasterHeight;
        }
        public override bool Equals(object obj) { return Equals(obj as DisplayKey); }
        public override int GetHashCode() {
            unchecked {
                if(DecodeEdge>=0)return (Source.Path.GetHashCode()*31+Source.Generation.GetHashCode())*31+DecodeEdge;
                int hash=((Source.GetHashCode()*31+Style.GetHashCode())*31+GridWidth)*31+GridHeight;
                hash=(hash*31+Region.X)*31+Region.Y;
                hash=(hash*31+Region.Width)*31+Region.Height;
                return (hash*31+RasterWidth)*31+RasterHeight;
            }
        }
        // Half-open bounds. A viewport translated into page coordinates can
        // extend past either end of the Int32 range.
        internal static Int32Rect Intersect(Int32Rect a,Int32Rect b) {
            int x=Math.Max(a.X,b.X),y=Math.Max(a.Y,b.Y);
            long right=Math.Min((long)a.X+a.Width,(long)b.X+b.Width);
            long bottom=Math.Min((long)a.Y+a.Height,(long)b.Y+b.Height);
            return right<=x || bottom<=y ? Int32Rect.Empty : new Int32Rect(x,y,(int)(right-x),(int)(bottom-y));
        }
        bool EnoughPixels(DisplayKey other) {
            return RasterWidth>=other.RasterWidth && RasterHeight>=other.RasterHeight;
        }
        public bool Covers(DisplayKey required) {
            return DecodeEdge<0 && SameGrid(required) && EnoughPixels(required) && Intersect(Region,required.Region)==required.Region;
        }
        internal Int32Rect UsableCore(DisplayKey required,DisplayKey displayed) {
            if(!SameGrid(required) || !EnoughPixels(required))return Int32Rect.Empty;
            var use=Intersect(Region,required.Region);
            if(SameGrid(displayed) && !EnoughPixels(displayed) && !Intersect(use,displayed.Region).IsEmpty)
                return Int32Rect.Empty;
            return use;
        }
    }

    enum DisplayPriority { VisibleBase, VisibleDetail, UpcomingBase, Ahead }
    enum DisplayCoverage { None, Partial, Complete }

    sealed class DisplayDemand {
        public readonly long Navigation;
        public readonly DisplayKey Key;
        public readonly DisplayPriority Priority;
        // Predicted arrival minus remaining preparation, on the planner's
        // monotonic time line. Zero for equal urgency (reading order wins).
        public readonly long StartBy;
        public bool Visible { get { return Priority==DisplayPriority.VisibleBase || Priority==DisplayPriority.VisibleDetail; } }

        public DisplayDemand(long navigation,DisplayKey key,DisplayPriority priority,long startBy=0) {
            if(key==null)throw new ArgumentNullException("key");
            Navigation=navigation; Key=key; Priority=priority; StartBy=startBy;
        }
        public int CompareUrgency(DisplayDemand other) {
            return Priority==other.Priority ? StartBy.CompareTo(other.StartBy) : (int)Priority-(int)other.Priority;
        }
        // Call per page intersecting a planned screen. Distance is in screens,
        // not page indices. Focus, available bytes and dispatch order play no role.
        public static DisplayDemand ForStrip(long navigation,DisplayKey page,Int32Rect viewportInPage,int distance,bool detail) {
            if(page==null)throw new ArgumentNullException("page");
            if(page.Region.Width!=page.GridWidth || page.Region.Height!=page.GridHeight)
                throw new ArgumentException("Expected full grid","page");
            var core=DisplayKey.Intersect(page.Region,viewportInPage);
            if(core.IsEmpty)return null;
            var priority=distance==0 ? (detail?DisplayPriority.VisibleDetail:DisplayPriority.VisibleBase)
                : (!detail && (distance==1 || distance==-1)?DisplayPriority.UpcomingBase:DisplayPriority.Ahead);
            return new DisplayDemand(navigation,detail?page.Crop(core):page,priority);
        }
    }

    // Immutable dispatch identity. The owner supplies its current subscription
    // at both checks, null once cancelled. The numeric ID is for diagnostics.
    sealed class DisplayTicket {
        static long nextId;
        public readonly long Id;
        public readonly DisplayKey Requested;
        public DisplayTicket(DisplayKey requested) {
            if(requested==null)throw new ArgumentNullException("requested");
            Requested=requested; Id=Interlocked.Increment(ref nextId);
        }
        public bool CanComplete(DisplayTicket active,DisplayKey actual) {
            return this==active && actual!=null && actual.Covers(Requested);
        }
        public DisplayCoverage ForDisplay(DisplayTicket active,DisplayKey actual,long navigation,
            DisplayDemand current,DisplayKey displayed,out Int32Rect use) {
            use=Int32Rect.Empty;
            if(current==null || current.Navigation!=navigation || !current.Visible || !CanComplete(active,actual))
                return DisplayCoverage.None;
            use=actual.UsableCore(current.Key,displayed);
            if(use.IsEmpty)return DisplayCoverage.None;
            return use==current.Key.Region?DisplayCoverage.Complete:DisplayCoverage.Partial;
        }
    }
}
