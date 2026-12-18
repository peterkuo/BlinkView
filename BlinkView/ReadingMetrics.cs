using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Windows;

namespace BlinkView {
    // Dispatcher-only. Render observations are coalesced per navigation, not per tile.
    sealed class ReadingMetrics {
        sealed class Sample {
            public long Input,FirstPaint,Clear,End;
            public bool FirstSharp;
        }
        readonly Queue<Sample> samples=new Queue<Sample>();
        public readonly PdfPaintMonitor Monitor=new PdfPaintMonitor();
        long paintedTotal,softTotal,leftSoft;
        // Aggregate long sessions by elapsed millisecond, without keeping every screen.
        readonly SortedDictionary<long,long> recoverMs=new SortedDictionary<long,long>();
        long recovered;
        double longest;
        Sample current;
        double late;
        long lastFeedback;
        readonly Queue<long> unused=new Queue<long>(),rebuilt=new Queue<long>();
        static void Count(Queue<long> events) {
            events.Enqueue(Stopwatch.GetTimestamp());
            while(events.Count>256||Stopwatch.GetTimestamp()-events.Peek()>30*Stopwatch.Frequency)events.Dequeue();
        }
        public void Unused() {Count(unused);}
        public void Rebuilt() {Count(rebuilt);}
        void End(long now) {
            if(current!=null) {
                current.End=now;
                if(current.FirstPaint!=0&&current.Clear==0)leftSoft++;
                current=null;
            }
        }
        public void Leave() {End(Stopwatch.GetTimestamp());late=0;Monitor.Reset();}
        public void NewSource() {
            Leave();
            samples.Clear();unused.Clear();rebuilt.Clear();recoverMs.Clear();
            recovered=paintedTotal=softTotal=leftSoft=0;longest=0;
            Monitor.ClearCounts();
        }
        public double DelayAllowance {
            get {return late*Math.Exp(-(Stopwatch.GetTimestamp()-lastFeedback)/(8.0*Stopwatch.Frequency));}
        }
        static double Ms(long ticks) {return ticks*1000.0/Stopwatch.Frequency;}
        public void Input() {
            long now=Stopwatch.GetTimestamp();
            End(now);
            Monitor.LastInput=now;
            current=new Sample {Input=now};
            samples.Enqueue(current);
            while(now-samples.Peek().Input>30*Stopwatch.Frequency)samples.Dequeue();
        }
        public void Paint(bool clear) {
            if(current==null)return;
            long now=Stopwatch.GetTimestamp();
            if(current.FirstPaint==0) {
                current.FirstPaint=now;current.FirstSharp=clear;
                paintedTotal++;
                if(!clear)softTotal++;
                late=DelayAllowance*0.75+(clear?0:0.08);lastFeedback=now;
            }
            if(clear&&current.Clear==0) {
                current.Clear=now;
                if(!current.FirstSharp) {
                    double elapsed=Ms(now-current.FirstPaint);
                    long bucket=(long)Math.Ceiling(elapsed),count;
                    recoverMs.TryGetValue(bucket,out count);
                    recoverMs[bucket]=count+1;recovered++;
                    longest=Math.Max(longest,elapsed);
                }
            }
        }
        static string SoftSummary(long soft,long total,long left,long count,double p95,double max) {
            return String.Format(CultureInfo.InvariantCulture,
                "firstSoft={0}/{1} leftSoft={2} recovered={3} recoverP95Ms={4:F1} recoverMaxMs={5:F1}",
                soft,total,left,count,p95,max);
        }
        public string Summary() {
            long now=Stopwatch.GetTimestamp();
            var recent=samples.Where(s=>now-s.Input<=30*Stopwatch.Frequency).ToArray();
            var painted=recent.Where(s=>s.FirstPaint!=0).ToArray();
            var delays=painted.Select(s=>Ms(s.FirstPaint-s.Input)).OrderBy(x=>x).ToArray();
            var waits=painted.Where(s=>!s.FirstSharp&&s.Clear!=0).Select(s=>Ms(s.Clear-s.FirstPaint)).OrderBy(t=>t).ToArray();
            long target=(long)Math.Ceiling(.95*recovered),p95=0;
            foreach(var pair in recoverMs)if((target-=pair.Value)<=0) {p95=pair.Key;break;}
            double blur=painted.Where(s=>!s.FirstSharp).Sum(s=>Ms((s.Clear!=0?s.Clear:s.End!=0?s.End:now)-s.FirstPaint));
            return String.Format(CultureInfo.InvariantCulture,
                "PDF 30s: inputs={0} painted={1} firstSharp={2} inputToPaintP95Ms={3:F1} maxMs={4:F1} visibleBlurMs={5:F1} unusedEvictions={6} rerenderAfterEviction={7}",
                recent.Length,painted.Length,painted.Count(s=>s.FirstSharp),
                delays.Length==0?0:delays[(int)Math.Ceiling(0.95*delays.Length)-1],delays.LastOrDefault(),blur,
                unused.Count(t=>now-t<=30*Stopwatch.Frequency),rebuilt.Count(t=>now-t<=30*Stopwatch.Frequency))+" "+
                SoftSummary(painted.Count(s=>!s.FirstSharp),painted.Length,painted.Count(s=>s.End!=0&&s.Clear==0),
                    waits.Length,waits.Length==0?0:waits[(int)Math.Ceiling(.95*waits.Length)-1],waits.LastOrDefault())+
                "\nPDF session: "+SoftSummary(softTotal,paintedTotal,leftSoft,recovered,Math.Min(p95,longest),longest)+" "+Monitor.Summary();
        }
    }

    // UI thread only. A page is remembered for one paint, with normalized rectangles
    // rather than image references. Missing detail survives until covered or scrolled away.
    sealed class PdfPaintMonitor {
        sealed class Page {
            public string Key,Work;
            public long Serial,WorkAt,DropAt,BlankAt,SamplingAt;
            public double Width,Dpi,Zoom;
            public int Base;
            public bool Strip,Linear;
            public Rect View;
            public readonly List<Rect> Sharp=new List<Rect>(),Missing=new List<Rect>();
        }
        readonly Dictionary<string,Page> pages=new Dictionary<string,Page>(StringComparer.Ordinal);
        readonly List<string> gone=new List<string>();
        readonly List<Rect> drawn=new List<Rect>();
        readonly Queue<KeyValuePair<long,string>> recent=new Queue<KeyValuePair<long,string>>();
        public Action<string,string> Report;
        public long LastInput,Paints,StillDrops,MovingDrops,Blanks,SamplingChanges,Completions,Evictions;
        public bool Sharp;
        long now;
        static readonly CultureInfo Inv=CultureInfo.InvariantCulture;
        public void Work(string key,string action) {
            if(action=="evicted")Evictions++;else Completions++;
            Page page;
            if(pages.TryGetValue(key,out page)) {page.Work=action;page.WorkAt=Stopwatch.GetTimestamp();}
        }
        public void Begin() {
            now=Stopwatch.GetTimestamp();Paints++;Sharp=true;drawn.Clear();
        }
        public void Band(Rect bounds) {if(Positive(bounds))drawn.Add(bounds);}
        static bool Positive(Rect r) {return !r.IsEmpty&&r.Width>1e-10&&r.Height>1e-10;}
        static void Add(List<Rect> target,Rect r) {if(Positive(r))target.Add(r);}
        // Subtract the actual union of drawn bands. A bounding box would hide gaps.
        internal static void Subtract(List<Rect> pieces,Rect cover) {
            for(int i=pieces.Count-1;i>=0;i--) {
                Rect r=pieces[i],cut=Rect.Intersect(r,cover);
                if(!Positive(cut))continue;
                pieces.RemoveAt(i);
                if(cut.Top>r.Top)Add(pieces,new Rect(r.X,r.Y,r.Width,cut.Top-r.Top));
                if(cut.Bottom<r.Bottom)Add(pieces,new Rect(r.X,cut.Bottom,r.Width,r.Bottom-cut.Bottom));
                if(cut.Left>r.Left)Add(pieces,new Rect(r.X,cut.Y,cut.Left-r.Left,cut.Height));
                if(cut.Right<r.Right)Add(pieces,new Rect(cut.Right,cut.Y,r.Right-cut.Right,cut.Height));
            }
        }
        static double Ms(long ticks) {return ticks*1000.0/Stopwatch.Frequency;}
        void Expire() {
            long cutoff=Stopwatch.GetTimestamp()-30*Stopwatch.Frequency;
            while(recent.Count>0&&recent.Peek().Key<cutoff)recent.Dequeue();
        }
        void Start(Page p,string kind,Rect view,int pixels,bool linear) {
            Expire();recent.Enqueue(new KeyValuePair<long,string>(now,kind));
            if(Report==null)return;
            Report(p.Key,String.Format(Inv,
                "event={0} mode={1} widthPx={2:F1} dpi={3:F2} zoom={4:F1}% inputAgeMs={5:F1} oldView={6} view={7} oldBasePx={8} basePx={9} oldBands={10} bands={11} lost={12} motionSampling={13}->{14} recentWork={15} workAgeMs={16:F1} cause=unknown",
                kind,p.Strip?"strip":"single",p.Width,p.Dpi,p.Zoom*100,LastInput==0?-1:Ms(now-LastInput),
                p.View,view,p.Base,pixels,Rects(p.Sharp),Rects(drawn),kind=="blank"?view.ToString(Inv):Rects(p.Missing),
                p.Linear,linear,p.Work??"none",p.WorkAt==0?-1:Ms(now-p.WorkAt)));
        }
        static string Rects(List<Rect> list) {return String.Join("|",list.Select(r=>r.ToString(Inv)));}
        void Finish(Page p,ref long since,string kind,string reason) {
            if(since==0)return;
            if(Report!=null)Report(p.Key,String.Format(Inv,"event={0}-{1} elapsedMs={2:F1}",kind,reason,Ms(now-since)));
            since=0;
        }
        void Close(Page p) {
            Finish(p,ref p.SamplingAt,"sampling","left");
            Finish(p,ref p.DropAt,"drop","left");Finish(p,ref p.BlankAt,"blank","left");
        }
        readonly List<Rect> soft=new List<Rect>();
        public void Observe(string key,bool strip,double width,double dpi,double zoom,Rect view,int pixels,bool baseSharp,bool linear) {
            if(!Positive(view)) {drawn.Clear();return;}
            Page p;
            if(!pages.TryGetValue(key,out p)||p.Strip!=strip||Math.Abs(p.Width-width)>.01||
                p.Dpi!=dpi||Math.Abs(p.Zoom-zoom)>1e-7||!Positive(Rect.Intersect(p.View,view))) {
                if(p!=null)Close(p);
                pages[key]=p=new Page {Key=key,Strip=strip,Width=width,Dpi=dpi,Zoom=zoom,View=Rect.Empty};
            }
            p.Serial=Paints;
            if(pixels==0)drawn.Clear();
            else if(baseSharp) {drawn.Clear();drawn.Add(view);}
            soft.Clear();soft.Add(view);
            foreach(Rect band in drawn)Subtract(soft,band);
            if(soft.Count!=0)Sharp=false;
            // Linear sampling alone doesn't prove a resolution loss (e.g. an aligned
            // 1:1 band). Record the transition without discarding its pixel coverage.
            if(linear&&!p.Linear&&p.Sharp.Count!=0) {
                SamplingChanges++;p.SamplingAt=now;Start(p,"sampling",view,pixels,linear);
            }
            if(!linear)Finish(p,ref p.SamplingAt,"sampling","recovered");
            if(pixels==0&&p.BlankAt==0) {Blanks++;p.BlankAt=now;Start(p,"blank",view,pixels,linear);}
            if(pixels!=0)Finish(p,ref p.BlankAt,"blank","recovered");
            bool overlap=false;
            for(int i=p.Missing.Count-1;i>=0;i--) {
                var part=Rect.Intersect(p.Missing[i],view);
                if(!Positive(part))p.Missing.RemoveAt(i);
                else {p.Missing[i]=part;overlap=true;}
            }
            foreach(Rect band in drawn)Subtract(p.Missing,band);
            if(p.Missing.Count==0)Finish(p,ref p.DropAt,"drop",overlap?"recovered":"left");
            foreach(Rect prior in p.Sharp)
                foreach(Rect gap in soft)Add(p.Missing,Rect.Intersect(prior,gap));
            if(p.Missing.Count>0&&p.DropAt==0) {
                p.DropAt=now;
                if(p.View==view) {StillDrops++;Start(p,"drop-still",view,pixels,linear);}
                else {MovingDrops++;Start(p,"drop-overlap",view,pixels,linear);}
            }
            p.View=view;p.Base=pixels;p.Linear=linear;
            p.Sharp.Clear();
            if(soft.Count==0)p.Sharp.Add(view);
            else foreach(Rect band in drawn)Add(p.Sharp,Rect.Intersect(band,view));
            drawn.Clear();
        }
        public void End() {
            gone.Clear();
            foreach(var pair in pages)if(pair.Value.Serial!=Paints) {Close(pair.Value);gone.Add(pair.Key);}
            foreach(string key in gone)pages.Remove(key);
        }
        public void Reset() {
            now=Stopwatch.GetTimestamp();
            foreach(var p in pages.Values)Close(p);
            pages.Clear();drawn.Clear();LastInput=0;
        }
        public void ClearCounts() {
            Paints=StillDrops=MovingDrops=Blanks=SamplingChanges=Completions=Evictions=0;
            recent.Clear();
        }
        public string Summary() {
            Expire();
            return String.Format(Inv,"frames={0} dropStill={1} dropOverlap={2} blank={3} last30s(still/overlap/blank)={4}/{5}/{6} sampling={7}",
                Paints,StillDrops,MovingDrops,Blanks,recent.Count(e=>e.Value=="drop-still"),
                recent.Count(e=>e.Value=="drop-overlap"),recent.Count(e=>e.Value=="blank"),SamplingChanges);
        }
    }
}
