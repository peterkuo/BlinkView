using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using BlinkView;

static class AdaptiveChecks {
    static int passed;
    static void Check(bool ok,string name) {
        if(!ok)throw new Exception("Adaptive: "+name);
        passed++;
    }
    static ReadingInput Input(long step,int index,double distance=1,ReadingAction action=ReadingAction.Turn,long session=1) {
        return new ReadingInput(session,step,step*200,ReadingView.Photo,action,index,distance);
    }
    static void Contracts() {
        var first=Input(1,0);var next=Input(2,1);
        Check(next.After(first)&&!first.After(next)&&!Input(2,1,session:2).After(first),"order and isolation");
        var style=new DisplayStyle(font:3);
        var tail=new DisplayKey(new DisplaySource("fixture",1,0,49),style,7276,10292).Crop(new Int32Rect(1979,9564,3318,728));
        var head=new DisplayKey(new DisplaySource("fixture",1,0,50),style,7276,10292).Crop(new Int32Rect(1979,0,3318,1256));
        var a=new DisplayDemand(7,tail,DisplayPriority.VisibleDetail);
        var b=new DisplayDemand(7,head,DisplayPriority.VisibleDetail);
        var crossing=new ReadingInput(1,1,200,ReadingView.PdfStrip,ReadingAction.Scroll,48,1,4);
        var hint=new ReadingCandidate(crossing,a,220,1024,0.8,50);
        Check(hint.Current(crossing,a)&&!hint.Current(crossing,b),"one input two regions");
        Check(!hint.Current(next,a)&&!hint.Current(Input(1,0,session:2),a),"late prediction");
        Check(!hint.Current(crossing,new DisplayDemand(8,tail,a.Priority)),"navigation");
        Check(!hint.Current(crossing,new DisplayDemand(7,tail,DisplayPriority.Ahead)),"promotion");
        var ticket=new DisplayTicket(tail);
        Check(ticket.CanComplete(ticket,tail)&&!ticket.CanComplete(new DisplayTicket(tail),tail),"ticket ownership");
        var r=new DemandOutcome(first,Readiness.InFlight,230,null,300);
        Check(r.Clear==null&&r.Ready!=Readiness.Ready,"left before sharp");
        bool invalid=false;
        try {new DemandOutcome(next,Readiness.Miss,420,410,null);}catch(ArgumentException){invalid=true;}
        Check(invalid,"clock");
        foreach(ReadingView view in Enum.GetValues(typeof(ReadingView)))
            Check(new ReadingInput(3,5,500,view,ReadingAction.Open,0).View==view,"view");
    }
    static string[] Trace() {
        return File.ReadAllLines(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"..","docs","measurements","adaptive-1375-steps.csv")).Skip(1).ToArray();
    }
    static void Metrics() {
        var ledger=new ReadingLedger(1);
        int count=0,forward=0;
        foreach(string line in Trace()) {
            var a=line.Split(',');
            if(a[3]=="forward")forward++;
            // Baseline captured readiness only. Never infer a miss from a non-ready sample.
            var input=Input(count++,Int32.Parse(a[4]));
            long dt=(long)Math.Ceiling(Double.Parse(a[5],CultureInfo.InvariantCulture));
            ledger.Demand(new DemandOutcome(input,a[6]=="1"?Readiness.Ready:Readiness.Unknown,input.Ms+dt,null,null));
        }
        Check(ledger.Painted==395&&forward==250&&ledger.Counts[3]==0&&ledger.Counts[0]>=20,"baseline completeness");
        ledger.Demand(new DemandOutcome(Input(401,1),Readiness.Miss,null,null,null));
        ledger.Demand(new DemandOutcome(Input(402,2),Readiness.InFlight,80401,80404,null));
        Check(ledger.Unpainted==1&&ledger.Counts[2]==1&&ledger.Counts[3]==1,"miss vs late vs left");
        ledger.Exposure(100,180,200);ledger.Exposure(120,null,220);ledger.Exposure(300,300,400);
        Check(ledger.BlurMs==120&&ledger.FirstSoft==2&&ledger.LeftSoft==1,"overlap");
        for(int i=0;i<4;i++) {
            Check(ledger.Observe(new WorkSample(1,i,0,ReadingStage.Queued)),"queued");
            ledger.Observe(new WorkSample(1,i,10,ReadingStage.Decode));
            if(i==3){ledger.Observe(new WorkSample(1,i,50,ReadingStage.Cancelled));continue;}
            ledger.Observe(new WorkSample(1,i,20,ReadingStage.Ready,80));
            if(i==2)continue;
            if(i==0)for(int j=0;j<2;j++)ledger.Observe(new WorkSample(1,i,25,ReadingStage.Delivered));
            ledger.Observe(new WorkSample(1,i,30,ReadingStage.Evicted));
        }
        Check(ledger.RetiredBytes==160&&ledger.UnusedBytes==80&&ledger.UsedBytes==80&&ledger.UnusedMs==10&&ledger.CancelMs==40,"no double charge");
        Check(!ledger.Observe(new WorkSample(1,1,40,ReadingStage.Delivered))&&!ledger.Observe(new WorkSample(2,1,40,ReadingStage.Released)),"late and foreign");
        foreach(int i in new[]{0,1,3})ledger.Observe(new WorkSample(1,i,60,ReadingStage.Released));
        Check(ledger.RetiredBytes==0&&ledger.Pending==1,"pending not wasted");
    }
    static void Prediction() {
        var p=new ReadingPredictor();
        var f=p.Observe(Input(0,0,0,ReadingAction.Open));
        Check(f.Active&&f.Direction==0&&f.Burst==0,"cold");
        for(int i=1;i<=6;i++)f=p.Observe(Input(i,i));
        Check(f.Forward>0.8&&f.Speed>3&&f.Burst==0,"one burst");
        f=p.Observe(Input(20,7));
        Check(f.Burst>2&&f.Speed<=1.01,"pause separates runs");
        for(int i=21;i<=25;i++)p.Observe(Input(i,i-13));
        f=p.Observe(Input(40,13));
        Check(f.Burst>3&&p.Forecast(90000).Burst<0.1,"repeat and fade");
        f=p.Observe(Input(41,12,-1));
        Check(f.Direction==-1&&f.Speed<1.01&&!f.Comparing,"reverse");
        p.Observe(Input(42,13));f=p.Observe(Input(43,12,-1));
        Check(f.Comparing&&f.Reverse>=0.85&&f.Forward<0.2,"comparison");
        Check(!p.Forecast(13000).Comparing,"comparison idle");
        Check(!p.Observe(Input(39,5)).Active&&p.Forecast(8600).Comparing,"out of order");
        f=p.Observe(Input(44,99,87,ReadingAction.Jump));
        Check(f.Direction==0&&!f.Comparing&&f.Burst==0,"seek resets");
        for(int i=0;i<4;i++) {
            p.Observe(Input(45+3*i,99+i,0,ReadingAction.Zoom));
            p.Observe(Input(46+3*i,99+i,0,ReadingAction.Zoom));
            f=p.Observe(Input(47+3*i,100+i));
        }
        Check(Math.Abs(f.Inspect-0.71)<0.02,"zoom counted per item");
        f=p.Observe(Input(0,0,1,ReadingAction.Open,2));
        Check(f.Inspect<0.4&&f.Speed==0,"new source");
        Check(!p.Observe(Input(1,0,0,ReadingAction.Background,2)).Active,"background");
        var a=new ReadingPredictor();var b=new ReadingPredictor();
        for(int i=0;i<30;i++){
            var e=new ReadingInput(1,i,100*i,ReadingView.PdfStrip,ReadingAction.Scroll,0,0.25);
            var left=a.Observe(e);var right=b.Observe(e);
            Check(left.Speed==right.Speed&&left.Forward==right.Forward,"deterministic subpage");
        }
    }
    static void Shadow() {
        int n=0,correct=0,naive=0,abstain=0;
        foreach(var run in Trace().GroupBy(x=>String.Join("-",x.Split(',').Take(2)))) {
            var shadow=new ReadingShadow();
            long now=0;int prev=-1;
            foreach(string line in run) {
                string[] a=line.Split(',');
                int index=Int32.Parse(a[4]);
                shadow.Step(now,a[0]=="Photo"?ReadingView.Photo:ReadingView.Book,index,index-prev);
                now+=Math.Max(a[2]=="0"?400:a[2]=="9"?1250:245,(int)Math.Ceiling(Double.Parse(a[5],CultureInfo.InvariantCulture)));
                prev=index;
            }
            n+=shadow.Scored;correct+=shadow.Hits;naive+=shadow.Naive;abstain+=shadow.Abstained;
        }
        Console.WriteLine("Replay scored={0} hits={1} continuation={2} abstentions={3}",n,correct,naive,abstain);
        Check(n+abstain==385&&correct>naive,"predict before revealing next step");
        var observer=new ReadingShadow();
        var times=new long[100000];
        var method=typeof(GC).GetMethod("GetAllocatedBytesForCurrentThread",Type.EmptyTypes);
        var bytes=method==null?null:(Func<long>)Delegate.CreateDelegate(typeof(Func<long>),method);
        long before=bytes==null?0:bytes();
        for(int i=0;i<times.Length;i++) {
            long start=Stopwatch.GetTimestamp();
            observer.Step(i*25L,ReadingView.Photo,i,1);
            times[i]=Stopwatch.GetTimestamp()-start;
        }
        long allocated=bytes==null?-1:bytes()-before;
        double mean=times.Sum()*1000000.0/Stopwatch.Frequency/times.Length;
        Array.Sort(times);
        double p95=times[94999]*1000000.0/Stopwatch.Frequency;
        Console.WriteLine("Observer us mean={0:F3} p95={1:F3} bytes={2}",mean,p95,allocated);
        Check(p95<200&&allocated<8*1024*1024,"observer overhead");
    }
    static void Decisions() {
        var input=Input(10,12);
        Func<int,DisplayPriority,double,double,long,ReadingCandidate> make=(idx,priority,p,ms,cost)=>
            new ReadingCandidate(input,new DisplayDemand(7,new DisplayKey("p"+idx,1,640),priority),2100,cost,p,ms);
        var items=new[]{make(0,DisplayPriority.Ahead,0.48,10,20),make(1,DisplayPriority.Ahead,0.9,100,30)};
        Check(ReadingDecision.Pick(input,items,2000,40,0,4,false,true)==1,"utility");
        Check(ReadingDecision.Pick(input,items,2000,25,0,4,false,true)==0,"budget");
        Check(ReadingDecision.Pick(input,items,2000,25,1,4,false,true)==-1,"economy");
        Check(ReadingDecision.Pick(input,items,2000,40,0,4,true,true)==-1,"pressure");
        Check(ReadingDecision.Pick(input,items,2000,40,0,1,false,true)==-1,"pacing");
        Check(ReadingDecision.Pick(input,items,2000,40,0,4,false,true)==1,"recovery");
        foreach(DisplayPriority priority in new[]{DisplayPriority.UpcomingBase,DisplayPriority.VisibleDetail,DisplayPriority.VisibleBase}) {
            items=items.Concat(new[]{make(2,priority,0,0,1000)}).ToArray();
            Check(ReadingDecision.Pick(input,items,2000,0,2,1,true,true)==items.Length-1,"visible unaffected");
        }
        Check(ReadingDecision.Pick(Input(11,13),items,2000,100,2,4,false,true)==-1,"old snapshot");
        Check(ReadingDecision.ReclaimOrder(false,true,false,true,false)==Int32.MaxValue,"pin");
        Check(ReadingDecision.ReclaimOrder(false,false,false,false,false)<ReadingDecision.ReclaimOrder(false,false,true,false,true),"distant first");
        Check(ReadingDecision.ReclaimOrder(true,false,true,false,true)==0,"obsolete first");
        Check(ReadingDecision.Pick(input,new ReadingCandidate[0],0,100,2,4,false,true)==-1,"disabled");
    }
    static void Books() {
        var pace=new BookPace();object src=new object();
        foreach(string ext in new[]{".CBZ",".cbr",".epub",".MOBI",".AZW3"})
            Check(BookPace.Matches("book"+ext,"book"+ext+"\\p.jpg"),"book "+ext);
        Check(!BookPace.Matches("book.cbz","book.cbz2\\p.jpg")&&!BookPace.Matches(null,"book"),"other source");
        int a=0,b=0;
        pace.Window(src,0,0,0,0,ref a,ref b);
        Check(a==0&&b==0,"disabled");
        for(int i=1;i<9;i++) {
            a=48;b=16;pace.Window(src,i,i*125,350,0,ref a,ref b);
        }
        Check(a>5&&a<48&&b<a,"burst and cost");
        a=2;b=0;pace.Window(src,7,1200,350,0,ref a,ref b);
        Check(a==2&&b==0,"reversed limits");
        a=48;b=16;pace.Window(src,999,1300,350,0,ref a,ref b);
        Check(a==4&&b==1,"far seek forgets speed");
        a=48;b=16;pace.Window(new object(),1000,1400,350,1,ref a,ref b);
        Check(a==3&&b==1,"new owner");
    }
    // Synthetic hold-out separate from the timing routes. Score three
    // policies on the same turns; release code never runs the challenger.
    static void HoldOut() {
        var inputs=new[]{
            "++++++++++---++++++++++---++++++",  // skim and backtrack
            "++-+-+-+-+++++++++-+-+-+-----",    // compare then leave
            "++-++-++-++-++-++-++-++-",         // repetitive check
            "+++!-----!++!++!-----!++++",        // sparse jumps
            "+--+---+-+++--+-++-+--++++--"       // irregular
        };
        int n=0;
        foreach(string route in inputs) {
            var predictor=new ReadingPredictor();
            int[] counts=new int[8];
            int at=1000,history=0,last=0,correct=0,naive=0,challenger=0,scored=0,steps=0;
            long t=0;
            var f=predictor.Observe(Input(0,at,0,ReadingAction.Open));
            foreach(char c in route) {
                // Challenger predicts from two previous signs and a prior
                // in favour of continuing. Ties fall back to the current rule.
                int baseline=f.Reverse>f.Forward?-last:last;
                int balance=counts[2*history+1]-counts[2*history]+last;
                int guess=steps>=2&&Math.Abs(balance)>1?Math.Sign(balance):baseline;
                int actual=c=='!'?30:c=='+'?1:-1;
                if(last!=0) {
                    scored++;
                    if(actual==baseline)correct++;
                    if(actual==last)naive++;
                    if(actual==guess)challenger++;
                }
                t+=steps%7==6?1800:240;
                at+=actual;
                if(c=='!') {
                    Array.Clear(counts,0,counts.Length);
                    history=last=steps=0;
                } else {
                    int bit=actual>0?1:0;
                    if(steps>=2)counts[2*history+bit]++;
                    history=(2*history+bit)&3;
                    last=actual;steps++;
                }
                f=predictor.Observe(new ReadingInput(1,t,t,ReadingView.Photo,c=='!'?ReadingAction.Jump:ReadingAction.Turn,at,actual));
            }
            Check(scored==route.Length-1-route.Count(c=>c=='!'),"same opportunities");
            Console.WriteLine("Holdout {0} n={1} continue={2} current={3} challenger={4}",++n,scored,naive,correct,challenger);
        }
    }
    static void WheelDeadline() {
        var pace=new PdfWheelPace();
        var skim=new PdfSkimPace();
        Check(skim.Move(0,.95,.5,false)==0&&skim.Move(.333,.95,.5,false)==0&&
              skim.Move(.366,.95,.5,false)>0&&skim.Move(.399,-.95,.5,true)==0,
              "Only repeated fast moves in one direction skim");
        skim.Reset();
        Check(skim.Move(1,.22,.5,false)==0&&skim.Move(1.05,.22,.5,false)==0&&
              skim.Move(1.07,.22,.5,false)>0&&skim.Move(1.31,.22,.5,true)==0,
              "Wheel cadence and quiet recovery");
        pace.Move(1,.22,.35);
        Check(pace.Remaining(1)==0,"one notch stays immediate");
        pace.Move(1.05,.22,.35);
        Check(pace.Remaining(1.10)>0,"slow base gets priority");
        pace.Move(1.10,-.22,.35);
        Check(pace.Remaining(1.17)>0&&pace.Remaining(1.20)==0,"reverse burst and settle");
        Check(pace.WakeDelay(1.27)>0&&pace.WakeDelay(1.30)==0,"yield only once on a late timer");
        pace.Move(2,.22,.35);
        Check(pace.Remaining(2)==0,"long pause clears burst");
        pace.Move(2.04,.22,.01);
        Check(pace.Remaining(2.04)==0,"cheap pages keep refining");
        pace.Move(2.04,.22,.35);
        Check(pace.Remaining(2.04)>0,"coalesced wheel");
        Check(pace.WakeDelay(2.08)>0&&pace.WakeDelay(2.12)==0,"prompt stop with timely timer");
        pace.Reset();
        Check(pace.Remaining(2.04)==0,"document reset");
    }
    public static void Run() {
        const long gib=1L<<30;
        long auto=ResourcePolicy.PixelCeiling(0);
        Check(ResourcePolicy.RetainGridHistory(1,0,true)&&ResourcePolicy.RetainGridHistory(1,2,true)&&
            !ResourcePolicy.RetainGridHistory(1,1,true)&&!ResourcePolicy.RetainGridHistory(1,0,false)&&
            !ResourcePolicy.RetainGridHistory(0,0,true)&&!ResourcePolicy.RetainGridHistory(2,2,true),"optional grid texture retention");
        int size;
        Check(ResourcePolicy.TryCacheMiB("0.25",out size)&&size==256&&ResourcePolicy.TryCacheMiB("128",out size)&&size==131072,"GiB input");
        Check(ResourcePolicy.TryCacheMiB((257/1024m).ToString("0.##########"),out size)&&size==257,"legacy MiB round trip");
        Check(!ResourcePolicy.TryCacheMiB("0.249",out size)&&!ResourcePolicy.TryCacheMiB("NaN",out size)&&
            !ResourcePolicy.TryCacheMiB("3000000",out size),"invalid or overflowing GiB");
        Check(ResourcePolicy.Budget(auto,128*gib,60*gib,28*gib,2*gib,0)==28*gib,"auto limited by commit after reserve");
        Check(ResourcePolicy.Budget(auto,8*gib,128L<<20,gib,0,0)==64L<<20,"critical floor");
        Check(ResourcePolicy.Budget(ResourcePolicy.PixelCeiling(4096),64*gib,20*gib,40*gib,0,2)==4*gib&&
            ResourcePolicy.PixelCeiling(131072)==128*gib,"manual ceiling in performance");
        Check(ResourcePolicy.RecoveryFootprint(auto,gib,0)==gib&&
            ResourcePolicy.RecoveryFootprint(auto,gib,4096)==4096,"auto recovery uses measured working set");
        WheelDeadline();
        Contracts();
        HoldOut();
        Books();
        Decisions();
        Prediction();
        Shadow();
        Metrics();
        Console.WriteLine("Adaptive PASS "+passed);
    }
}
