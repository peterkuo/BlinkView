using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using BlinkView;

static class DisplayWindowChecks {
    // Reference: build a fresh list in the new order. Use the same preindexed
    // input to avoid benchmarking linear search against a dictionary.
    sealed class ReferenceList : DisplayWindow {
        List<DisplayTicket> items=new List<DisplayTicket>();
        public ReferenceList() : base(1) {}
        protected override DisplayTicket TicketAt(int i) { return items[i]; }
        protected override DisplayDelta Apply(DisplayPlan next) {
            var updated=new List<DisplayTicket>(next.Count);
            var changes=new DisplayChange[next.Count];
            int removed=items.Count;
            for(int i=0;i<next.Count;i++) {
                var d=next[i];
                int at=Plan.IndexOf(d.Key);
                if(at<0) {
                    changes[i]=DisplayChange.Added;
                    updated.Add(new DisplayTicket(d.Key));
                } else {
                    changes[i]=Plan[at].Priority>d.Priority?DisplayChange.Promoted:DisplayChange.Kept;
                    updated.Add(items[at]);
                    removed--;
                }
            }
            var exited=new DisplayTicket[removed];
            int n=0;
            foreach(var item in items)if(next.IndexOf(item.Requested)<0)exited[n++]=item;
            items=updated;
            return new DisplayDelta(changes,exited);
        }
    }

    static void Require(bool ok,string message) {
        if(!ok)throw new InvalidOperationException("Window replay: "+message);
    }

    sealed class Pair {
        public readonly DisplayRing Ring=new DisplayRing(1);
        public readonly DisplayWindow List=new ReferenceList();
        public int Steps,Added,Promoted,Kept,Exited;
        public DisplayDelta Step(DisplayPlan next) {
            var before=Ring.Plan;
            var a=new DisplayTicket[next.Count];
            var b=new DisplayTicket[next.Count];
            for(int i=0;i<next.Count;i++) {
                a[i]=List.Acquire(next[i].Key);
                b[i]=Ring.Acquire(next[i].Key);
            }
            var expected=List.Advance(next);
            var actual=Ring.Advance(next);
            Steps++;
            string where="step "+Steps+" navigation "+next.Navigation;
            Require(Ring.Capacity==next.Count && expected.Exited.Length==actual.Exited.Length,where+" capacity/exits");
            int added=0;
            for(int i=0;i<next.Count;i++) {
                var key=next[i].Key;
                var x=List.Acquire(key);
                var y=Ring.Acquire(key);
                Require(actual.Changes[i]==expected.Changes[i] && x.Requested.Equals(key) && y.Requested.Equals(key),where+" key/change");
                Require(List.TryPublish(x,key) && Ring.TryPublish(y,key),where+" accept");
                if(actual.Changes[i]==DisplayChange.Added) {
                    Require(a[i]==null && b[i]==null,where+" unnecessary reissue");
                    added++; Added++;
                } else {
                    Require(a[i]==x && b[i]==y,where+" lost ticket");
                    if(actual.Changes[i]==DisplayChange.Promoted)Promoted++;else Kept++;
                }
            }
            Require(before.Count+added==next.Count+actual.Exited.Length,where+" count");
            for(int i=0;i<actual.Exited.Length;i++) {
                var x=expected.Exited[i];
                var y=actual.Exited[i];
                Require(x.Requested.Equals(y.Requested) && next.IndexOf(y.Requested)<0 &&
                    !List.TryPublish(x,x.Requested) && !Ring.TryPublish(y,y.Requested),where+" late exit");
                Exited++;
            }
            return actual;
        }
        public void Report(string name) {
            Console.WriteLine("{0} steps={1} added={2} kept={3} promoted={4} exited={5}",
                name,Steps,Added,Kept,Promoted,Exited);
        }
    }

    static readonly DisplayStyle photo=new DisplayStyle();
    static readonly DisplayStyle round=new DisplayStyle(font:3);
    static DisplayKey Photo(int id,long generation=1,long revision=1) {
        return new DisplayKey(new DisplaySource(id+".jpg",generation,revision),photo,6000,4000,3240,2160);
    }
    static DisplayKey Page(int number,int scale=4) {
        return new DisplayKey(new DisplaySource("handbook.pdf",1,1,number),round,1819*scale,2573*scale);
    }
    static DisplayPlan Sequence(int nav,int start,int count,int focus) {
        var d=new DisplayDemand[count];
        for(int i=0;i<count;i++)d[i]=new DisplayDemand(nav,Photo(start+i),
            start+i==focus?DisplayPriority.VisibleBase:DisplayPriority.Ahead);
        return new DisplayPlan(1,nav,d);
    }
    static DisplayPlan Order(int nav,params int[] ids) {
        var d=new DisplayDemand[ids.Length];
        for(int i=0;i<ids.Length;i++)d[i]=new DisplayDemand(nav,Photo(ids[i]),DisplayPriority.Ahead);
        return new DisplayPlan(1,nav,d);
    }

    public static void Run(Action<bool,string> check) {
        var pair=new Pair();
        pair.Step(Sequence(1,98,7,100));
        var old=pair.Ring.Acquire(Photo(98));
        var oldList=pair.List.Acquire(Photo(98));
        var d=pair.Step(Sequence(2,99,7,101));
        check(pair.Ring.Head==1 && pair.Ring.LastWrites==1 && d.Exited.Length==1 && d.Exited[0]==old &&
            d.Changes[2]==DisplayChange.Promoted && d.Changes[6]==DisplayChange.Added,"Slide forward and promote 101");
        d=pair.Step(Sequence(3,98,7,100));
        var current=pair.Ring.Acquire(Photo(98));
        check(pair.Ring.Head==0 && pair.Ring.LastWrites==1 && d.Changes[0]==DisplayChange.Added &&
            d.Changes[2]==DisplayChange.Promoted && current!=old,"Reverse one slot");
        check(pair.Ring.TryPublish(current,current.Requested) && pair.List.TryPublish(pair.List.Acquire(Photo(98)),Photo(98)) &&
            !pair.Ring.TryPublish(old,old.Requested) && !pair.List.TryPublish(oldList,oldList.Requested) &&
            pair.Ring.Acquire(Photo(98))==current,"First 98 cannot overwrite the second 98");
        for(int i=1;i<=25;i++) {
            pair.Step(Sequence(3+i,98+i,7,100+i));
            Require(pair.Ring.Head==i%7 && pair.Ring.LastWrites==1,"wrapped slide");
        }
        var retained=pair.Ring.Acquire(Photo(125));
        pair.Step(Sequence(29,124,3,125));
        pair.Step(Sequence(30,121,11,125));
        check(pair.Ring.Acquire(Photo(125))==retained,"Resize preserves live work");
        pair.Step(Order(31,125,129,122,128,131,126,124,127,123,130,121));
        check(pair.Ring.Acquire(Photo(125))==retained && pair.Ring.LastWrites==11,"Permutation retains tickets");
        d=pair.Step(Sequence(32,40000,11,40001));
        check(d.Exited.Length==11 && !pair.Ring.TryPublish(retained,retained.Requested),"Far jump");
        pair.Step(Order(33,8,9,10,1,2)); // caller chose to wrap at the catalog boundary
        pair.Step(Order(34,9,10,1,2,3));
        pair.Step(Order(35,1,2));
        pair.Step(Order(36,1));
        pair.Step(Order(37));
        check(pair.Ring.Capacity==0 && pair.Ring.Head==0,"Empty plan releases the ring");

        var cells=new DisplayDemand[36];
        for(int i=0;i<cells.Length;i++)
            cells[i]=new DisplayDemand(38,Photo(9),i==35?DisplayPriority.VisibleBase:DisplayPriority.Ahead);
        var plan=new DisplayPlan(1,38,cells);
        cells[0]=null;
        pair.Step(plan);
        check(plan.Count==1 && plan.Subscribers(Photo(9))==36 && plan[0].Visible,"36 cells share the strongest demand");
        current=pair.Ring.Acquire(Photo(9));
        pair.Step(Order(39,9));
        check(pair.Ring.Acquire(Photo(9))==current && !pair.Ring.Plan[0].Visible,"Last subscriber keeps work on demotion");
        pair.Step(new DisplayPlan(1,40,new DisplayDemand(40,Photo(9,1,2),DisplayPriority.VisibleBase)));
        check(!pair.Ring.TryPublish(current,current.Requested),"Revision change expires old ticket");
        current=pair.Ring.Acquire(Photo(9,1,2));
        var reset=pair.Ring.Reset(2);
        var resetList=pair.List.Reset(2);
        check(reset.Exited.Length==1 && resetList.Exited.Length==1 && reset.Exited[0]==current &&
            pair.Ring.Capacity==0,"Source reset returns all tickets");
        pair.Step(new DisplayPlan(2,0,new DisplayDemand(0,Photo(9,2,2),DisplayPriority.VisibleBase)));
        bool stale=false;
        try { pair.Ring.Advance(plan); } catch(InvalidOperationException) { stale=true; }
        check(stale && pair.Ring.Plan.Generation==2 && !pair.Ring.TryPublish(current,current.Requested),
            "Stale plans and results cannot revive a previous source");
        pair.Report("Navigation");
        Rotations(check);
        LateBand(check);
        RandomReplay();
    }

    static void Rotations(Action<bool,string> check) {
        // Exercise every direction, including non-zero physical heads and
        // multiple exits on both sides of the end of the array.
        var pair=new Pair();
        int nav=0;
        for(int n=2;n<=16;n++) {
            int start=100;
            pair.Step(Sequence(++nav,start,n,start));
            for(int distance=1;distance<n;distance++) {
                start+=distance;
                pair.Step(Sequence(++nav,start,n,start));
                Require(pair.Ring.LastWrites==distance,"multi-slot forward");
                start-=distance;
                pair.Step(Sequence(++nav,start,n,start));
                Require(pair.Ring.LastWrites==distance,"multi-slot backward");
                pair.Step(Sequence(++nav,++start,n,start));
            }
        }
        pair.Step(Order(++nav,1,2,3,4,5,6));
        var delta=pair.Step(Order(++nav,5,6,1,2,3,4));
        check(pair.Ring.LastWrites==0 && delta.Exited.Length==0,"Full rotation retains every slot");
        delta=pair.Step(Order(++nav,7,1,8,3,4,9));
        check(pair.Ring.LastWrites==3 && delta.Exited.Length==3 &&
            delta.Exited[0].Requested.Equals(Photo(5)) && delta.Exited[1].Requested.Equals(Photo(6)) &&
            delta.Exited[2].Requested.Equals(Photo(2)),"Non-contiguous exits keep old logical order");
        var previous=pair.Ring.Plan;
        bool rejected=false;
        try { pair.Ring.Advance(Order(nav-1,7)); } catch(InvalidOperationException) { rejected=true; }
        check(rejected && pair.Ring.Plan==previous,"Late same-source plan leaves live tickets unchanged");
        pair.Report("Rotations");
    }

    static void LateBand(Action<bool,string> check) {
        var pair=new Pair();
        var page=Page(48);
        var work=page.Crop(new Int32Rect(1920,4736,3392,2048));
        var next=DisplayDemand.ForStrip(9,page,new Int32Rect(1979,6666,3318,1984),0,true);
        pair.Step(new DisplayPlan(1,8,new DisplayDemand(8,work,DisplayPriority.VisibleDetail)));
        var a=pair.List.Acquire(work);
        var b=pair.Ring.Acquire(work);
        pair.Step(new DisplayPlan(1,9,next,new DisplayDemand(9,work,DisplayPriority.Ahead)));
        Int32Rect x,y;
        check(pair.List.ForDisplay(a,work,next.Key,null,out x)==DisplayCoverage.Partial &&
            pair.Ring.ForDisplay(b,work,next.Key,null,out y)==DisplayCoverage.Partial &&
            x==y && y==new Int32Rect(1979,6666,3318,118),"Late job 21 clips to 118 retained rows");
        pair.Step(new DisplayPlan(1,10,new DisplayDemand(10,next.Key,DisplayPriority.VisibleDetail)));
        check(pair.List.ForDisplay(a,work,next.Key,null,out x)==DisplayCoverage.None &&
            pair.Ring.ForDisplay(b,work,next.Key,null,out y)==DisplayCoverage.None,"Lost last subscription before UI delivery");
        pair.Step(new DisplayPlan(1,11,new DisplayDemand(11,work,DisplayPriority.VisibleDetail)));
        check(!pair.Ring.TryPublish(b,work) && !pair.List.TryPublish(a,work) &&
            !pair.Ring.TryPublish(pair.Ring.Acquire(work),null),"Reopened region rejects expired and failed results");
        pair.Report("LateBand");
    }

    static void RandomReplay() {
        var pair=new Pair();
        var rng=new Random(1371);
        for(int nav=1;nav<=1000;nav++) {
            int[] ids=new int[rng.Next(0,50)];
            for(int i=0;i<ids.Length;i++)ids[i]=rng.Next(1,64);
            pair.Step(Order(nav,ids));
        }
        pair.Report("Seed1371");
    }

    public static void ReplayHandbook(Action<DisplayPlan> replay=null) {
        // Fixed geometry from the stage 0 recording. Project each command
        // from its recorded pre-scroll position; do not accumulate rounding.
        string file=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,@"..\docs\measurements\handbook-400-input.txt");
        var screens=new List<Int32Rect>();
        long origin=0;
        double dpi=0;
        foreach(string line in File.ReadLines(file)) {
            if(line.StartsWith("TIMELINE ")) {
                dpi=Double.Parse(line.Substring(line.IndexOf("dpi=")+4),CultureInfo.InvariantCulture);
            } else if(line.StartsWith("TRACE ")) {
                var p=line.Split(' ');
                if(p[2]!="down")continue;
                Require(dpi==3.5 && Int32.Parse(p[4])==screens.Count+1,"Unexpected handbook trace");
                long y=Int64.Parse(p[7]);
                if(screens.Count==0)origin=y;
                double height=Int64.Parse(p[8])/1000.0;
                int top=(int)Math.Floor(((y-origin)/1000.0+StripPlan.PageScrollStep(height))*dpi);
                screens.Add(new Int32Rect(1979,top,3318,(int)Math.Ceiling(height*dpi)));
            }
        }
        Require(screens.Count==26,"Missing recorded inputs");
        var pair=new Pair();
        int crossings=0;
        for(int nav=1;nav<2*screens.Count;nav++) {
            int step=nav<=screens.Count?1:-1;
            int at=step==1?nav-1:2*screens.Count-nav-1;
            var demands=new List<DisplayDemand>();
            int visible=0;
            // Retain the last screen and plan the upcoming one. The caller
            // selects distances; the container must not impose another limit.
            for(int k=Math.Max(0,at-1);k<=Math.Min(screens.Count-1,at+1);k++) {
                var screen=screens[k];
                for(int p=screen.Y/10292;p<=(screen.Y+screen.Height-1)/10292;p++) {
                    var local=new Int32Rect(screen.X,screen.Y-p*10292,screen.Width,screen.Height);
                    int distance=(k-at)*step;
                    var detail=DisplayDemand.ForStrip(nav,Page(47+p),local,distance,true);
                    var priority=k==at?DisplayPriority.VisibleBase:
                        distance==1?DisplayPriority.UpcomingBase:DisplayPriority.Ahead;
                    demands.Add(new DisplayDemand(nav,Page(47+p,1),priority));
                    demands.Add(detail);
                    if(detail.Visible)visible++;
                }
            }
            var plan=new DisplayPlan(1,nav,demands.ToArray());
            pair.Step(plan);
            if(replay!=null)replay(plan);
            int rows=0,bases=0;
            for(int i=0;i<plan.Count;i++) {
                var item=plan[i];
                if(item.Priority==DisplayPriority.VisibleBase)bases++;
                if(item.Priority!=DisplayPriority.VisibleDetail)continue;
                var key=item.Key;
                rows+=key.Region.Height;
                Int32Rect x,y=Int32Rect.Empty;
                Require(pair.List.ForDisplay(pair.List.Acquire(key),key,key,null,out x)==DisplayCoverage.Complete &&
                    pair.Ring.ForDisplay(pair.Ring.Acquire(key),key,key,null,out y)==DisplayCoverage.Complete &&
                    x==y && x==key.Region,"Visible fragment unavailable");
                if((at==4 && key.Source.Page==48) || (at==15 && key.Source.Page==50))
                    Require(y.Y==0 && y.Height==(at==4?1113:1256),"Recorded visible page head");
            }
            if(visible==2)crossings++;
            Require(bases==visible && rows==screens[at].Height,"Visible bases and total coverage");
        }
        Require(crossings==8,"Four crossings each way");
        pair.Report("Handbook");
    }

    static void Benchmark(DisplayWindow window,DisplayPlan[] series,int round,Func<long> allocated) {
        var ticks=new long[series.Length-1];
        window.Advance(series[0]);
        long before=allocated==null?0:allocated();
        for(int i=1;i<series.Length;i++) {
            long start=Stopwatch.GetTimestamp();
            var delta=window.Advance(series[i]);
            ticks[i-1]=Stopwatch.GetTimestamp()-start;
            Require(delta.Exited.Length==1,"Benchmark slide");
        }
        long bytes=allocated==null?-1:allocated()-before;
        if(round==0)return;
        Array.Sort(ticks);
        double us=1000000.0/Stopwatch.Frequency;
        Console.WriteLine("{0} round={1} count={2} steps={3} B/step={4} medianUs={5:F3} P95us={6:F3} maxUs={7:F3}",
            window.GetType().Name,round,window.Plan.Count,ticks.Length,
            allocated==null?"n/a":(bytes/ticks.Length).ToString(),ticks[ticks.Length/2]*us,
            ticks[(int)Math.Ceiling(ticks.Length*.95)-1]*us,ticks[ticks.Length-1]*us);
    }

    public static void Measure() {
        var method=typeof(GC).GetMethod("GetAllocatedBytesForCurrentThread",Type.EmptyTypes);
        var allocated=method==null?null:(Func<long>)Delegate.CreateDelegate(typeof(Func<long>),method);
        foreach(int width in new[] {7,48}) {
            var series=new DisplayPlan[2001];
            for(int i=0;i<series.Length;i++) {
                int start=98+Math.Min(i,series.Length-1-i);
                series[i]=Sequence(i,start,width,start+2);
            }
            for(int round=0;round<=4;round++) {
                var list=new ReferenceList();
                if(round%2==0)Benchmark(list,series,round,allocated);
                Benchmark(new DisplayRing(1),series,round,allocated);
                if(round%2!=0)Benchmark(list,series,round,allocated);
            }
        }
    }
}
