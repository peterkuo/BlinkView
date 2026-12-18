using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Windows;

namespace BlinkView {
    // Owned by the UI thread. No paths, bitmaps, decoder jobs or timers.
    sealed class PhotoTimings {
        struct Entry {
            public long Start,First,Clear;
            public bool Hit,History,Direct,Gpu,Scaled,Softened,Inspect;
        }
        readonly Entry[] recent=new Entry[100];
        int at=-1,count,turn;
        bool active,seenLookup,sharp;
        Vector pan;
        double scale;
        Size size;
        int rotation;
        bool mirror;
        public bool Current(int page) {return active && page==turn;}
        public void End() {active=false;}
        public void Begin(int page,long now,bool inspect=false) {
            at=(at+1)%recent.Length;
            count=Math.Min(recent.Length,count+1);
            recent[at]=new Entry{Start=now,Inspect=inspect};
            turn=page;active=true;seenLookup=sharp=false;
        }
        public void Lookup(int page,bool hit) {
            if(!Current(page)||seenLookup)return;
            seenLookup=true;recent[at].Hit=hit;
        }
        public void Proxy(int page,long now) {
            if(!Current(page))return;
            recent[at].History=true;
            if(recent[at].First==0)recent[at].First=now;
        }
        public void Frame(int page,long now,bool enough,double z,Vector offset,Size viewport,int angle,bool flipped,
                          bool direct,bool gpu,bool scaled) {
            if(!Current(page))return;
            if(recent[at].First==0)recent[at].First=now;
            if(enough && recent[at].Clear==0)recent[at].Clear=now;
            if(!enough && sharp && scale==z && pan==offset && size==viewport &&
                rotation==angle && mirror==flipped)recent[at].Softened=true;
            sharp=enough;scale=z;pan=offset;size=viewport;rotation=angle;mirror=flipped;
            recent[at].Direct|=direct;recent[at].Gpu|=gpu;recent[at].Scaled|=scaled;
        }
        static double P95(double[] values) {
            return values.Length==0?0:values[(int)Math.Ceiling(values.Length*.95)-1];
        }
        // Summary is requested only by diagnostics or an explicit test.
        public string Description() {
            return I18n.F("最近 {0} 次單張看圖操作，首次顯示 {1} 次，畫質達標 {2} 次。",
                count,recent.Count(s=>s.First!=0),recent.Count(s=>s.Clear!=0));
        }
        public string Summary() {
            var list=recent.Take(count).ToArray();
            var first=list.Where(s=>s.First!=0).Select(s=>(s.First-s.Start)*1000.0/Stopwatch.Frequency).OrderBy(x=>x).ToArray();
            var clear=list.Where(s=>s.Clear!=0).Select(s=>(s.Clear-s.Start)*1000.0/Stopwatch.Frequency).OrderBy(x=>x).ToArray();
            return String.Format(CultureInfo.InvariantCulture,
                "Photo N={0} inspect={1} ready={2} first={3} clear={4} softToClear={5} clearToSoft={6} firstP95ms={7:F1} clearP95ms={8:F1} maxClearMs={9:F1} GPUjpeg={10} D3D={11} TurboJPEG={12} history={13} endedBeforeDraw={14}",
                count,list.Count(s=>s.Inspect),list.Count(s=>s.Hit),first.Length,clear.Length,
                list.Count(s=>s.First!=0&&s.Clear>s.First),list.Count(s=>s.Softened),
                P95(first),P95(clear),clear.LastOrDefault(),list.Count(s=>s.Gpu),
                list.Count(s=>s.Direct),list.Count(s=>s.Scaled),list.Count(s=>s.History),
                count-first.Length-(active&&recent[at].First==0?1:0));
        }
        internal static void Check(Action<bool,string> check) {
            var t=new PhotoTimings();
            Action<int,int,bool,double> frame=(v,n,ok,z)=>t.Frame(v,n,ok,z,new Vector(),new Size(400,300),0,false,false,false,false);
            t.Begin(1,1);t.Lookup(1,true);t.Lookup(1,false);
            t.Begin(2,10);frame(1,12,true,1);
            check(t.Summary().Contains("ready=1 first=0 clear=0"),"cache ready without drawing or stale delivery");
            check(t.Summary().Contains("endedBeforeDraw=1"),"exclude active wait from superseded requests");
            t.Proxy(2,13);frame(2,14,true,1);frame(2,15,false,2);
            check(t.Summary().Contains("first=1 clear=1 softToClear=1 clearToSoft=0"),"proxy and scale change");
            frame(2,16,true,2);frame(2,17,false,2);frame(2,18,false,2);
            check(t.Summary().Contains("clearToSoft=1"),"same view quality drop counted once");
            for(int i=0;i<100;i++)t.Begin(i,20+i);
            t.End();frame(99,121,true,2);
            check(t.Summary().Contains("N=100 inspect=0 ready=0 first=0 clear=0"),"bounded timings without stale activity");
        }
    }

    sealed partial class Viewer {
        readonly PhotoTimings photoTimings=new PhotoTimings();
        void ObservePhotoFrame() {
            if(!photoTimings.Current(playbackPageVersion)||!SinglePhotoView||awaitingPicture||current!=presentedPath||
               surface.ShowingHistory||surface.AnimationFrame!=null||surface.DrawnPicture!=surface.Picture)return;
            var p=surface.DrawnPicture;
            if(p==null||p.Rows!=null||p.IsPdf||surface.ActualWidth<=1||surface.ActualHeight<=1)return;
            double z=surface.Zoom*surface.DeviceScale;
            bool enough=PhotoPixelsCover(p,z);
            if(!enough && RegionEnabled())enough=VisibleRegionReady();
            photoTimings.Frame(playbackPageVersion,Stopwatch.GetTimestamp(),enough,z,surface.Pan,surface.RenderSize,
                surface.Rotation,surface.FlipHorizontal,p.Direct!=null,p.Engine=="GPU",
                p.Metrics!=null&&p.Metrics.Engine=="TurboJPEG");
        }
        static bool PhotoPixelsCover(Picture p,double z) {
            if(z<=0||p.Width<=0||p.Height<=0)return false;
            if(z>=1 && (p.RawPreview||(p.Metrics!=null&&p.Metrics.UsedEmbeddedThumbnail)))return false;
            double need=Math.Min(z,1);
            return p.PixelWidth+.01>=p.Width*need && p.PixelHeight+.01>=p.Height*need;
        }
    }
}
