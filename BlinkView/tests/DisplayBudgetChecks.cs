using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using BlinkView;

static class DisplayBudgetChecks {
    const long MiB=1L<<20;
    static readonly DisplayStyle style=new DisplayStyle();
    static DisplayKey Photo(int id,int width=2048) {
        return new DisplayKey(new DisplaySource(id+".jpg",1,1),style,4096,2048,width,width/2);
    }
    static DisplayKey Page(int page,int scale=1) {
        return new DisplayKey(new DisplaySource("handbook.pdf",1,1,page),style,1819*scale,2573*scale);
    }
    static DisplayDemand Demand(long n,DisplayKey key,DisplayPriority p=DisplayPriority.VisibleBase) {
        return new DisplayDemand(n,key,p);
    }
    static void Require(bool ok,string message) {
        if(!ok)throw new InvalidOperationException("Display budget: "+message);
    }
    static DisplayBudget.Block Load(DisplayBudget b,DisplayKey key) {
        var existing=b.Find(key);
        if(existing!=null)return existing;
        long bytes=DisplayBudget.BgraBytes(key);
        var loan=b.Begin(b.Acquire(key),bytes);
        return loan==null?null:b.Finish(loan,key,bytes);
    }
    static void Cycle(Action<bool,string> check) {
        var b=new DisplayBudget(1);
        var a=Photo(1); var focus=Photo(2); var next=Photo(3); var near=Photo(4); var far=Photo(5);
        long large=ResourcePolicy.Budget(4096*MiB,32L<<30,16L<<30,12L<<30,0,0);
        b.SetGrant(large);
        check(b.Used==0 && large==4096*MiB,"Granting space does not allocate pixels");
        b.Advance(new DisplayPlan(1,1,Demand(1,a)));
        var recent=Load(b,a);
        b.Painted(recent);
        b.Advance(new DisplayPlan(1,2,Demand(2,focus),Demand(2,next,DisplayPriority.UpcomingBase),
            Demand(2,near,DisplayPriority.Ahead),Demand(2,far,DisplayPriority.Ahead)));
        var current=Load(b,focus);
        var upcoming=Load(b,next);
        var distant=Load(b,far);
        var close=Load(b,near);
        check(b.Held==40*MiB,"Charge actual residents once");
        b.SetGrant(32*MiB);
        check(!distant.Resident && close.Resident && recent.Resident && Load(b,far)==null,
            "Far unread goes first, no eviction by farther speculation");
        b.SetGrant(24*MiB);
        check(!close.Resident && recent.Resident && upcoming.Resident,"History survives speculation");
        b.SetGrant(16*MiB);
        check(!recent.Resident && current.Resident && upcoming.Resident,"Keep upcoming base ahead of history");
        b.SetGrant(0);
        check(current.Resident && !upcoming.Resident && b.Held==8*MiB && Load(b,next)==null,
            "Pressure may leave pinned pixels over grant, no new borrowing");
        b.SetGrant(large);
        check(Load(b,next)!=null && b.Held==16*MiB,"Recovery permits new work");
        b.Advance(new DisplayPlan(1,3));
        b.SetGrant(0);
        check(b.Used==0 && !current.Resident,"Idle empty view releases everything");
        b.SetGrant(8*MiB);
        b.Advance(new DisplayPlan(1,4,Demand(4,far,DisplayPriority.Ahead)));
        var stale=Load(b,far);
        b.Advance(new DisplayPlan(1,5,Demand(5,near,DisplayPriority.Ahead)));
        check(stale!=null && Load(b,near)!=null && !stale.Resident && b.Held==8*MiB,
            "All-prefetch plan can displace stale unread content without a visible anchor");
        b.Close();
        Console.WriteLine("Trim MiB=40/32/24/16/0 order=far,near,recent,upcoming pinned=8 recovered=16 idle=0");
    }

    static void Loans(Action<bool,string> check) {
        var b=new DisplayBudget(1);
        var key=Photo(1);
        var next=Photo(2);
        b.SetGrant(40*MiB);
        b.Advance(new DisplayPlan(1,1,Demand(1,key),Demand(1,key,DisplayPriority.Ahead)));
        var t=b.Acquire(key);
        var job=b.Begin(t,12*MiB);
        check(job!=null && b.Pending==12*MiB && b.Begin(t,1)==null,"Shared work borrows once");
        b.Finish(job);
        var retry=b.Begin(t,8*MiB);
        check(retry!=null && b.Finish(job,key,8*MiB)==null && b.Pending==8*MiB,
            "Failed attempt returns only its own loan");
        var full=Photo(1,4096);
        var block=b.Finish(retry,full,32*MiB);
        check(b.Held==32*MiB && b.Pending==0 && b.Find(key)==block,"Actual bytes replace estimate");
        b.Advance(new DisplayPlan(1,2,Demand(2,key),Demand(2,full),Demand(2,next)));
        check(b.Begin(b.Acquire(full),32*MiB)==null && b.Find(full)==block && b.Held==32*MiB,
            "Shared full size satisfies both requests at one cost");
        var oversize=b.Begin(b.Acquire(next),8*MiB);
        check(oversize!=null && b.Finish(oversize,next,9*MiB)==null && b.Held==32*MiB &&
            b.Pending==0 && block.Resident,"Underestimate cannot evict visible pixels");
        var running=b.Begin(b.Acquire(next),8*MiB);
        b.Advance(new DisplayPlan(1,3));
        b.Advance(new DisplayPlan(1,4,Demand(4,next)));
        b.SetGrant(8*MiB);
        check(b.Held==0 && b.Pending==8*MiB && Load(b,next)==null,"Interrupted worker remains charged");
        check(b.Finish(running,next,8*MiB)==null && b.Used==0 && Load(b,next)!=null,"A/B/A late result discarded");
        b.SetGrant(40*MiB);
        b.Advance(new DisplayPlan(1,5,Demand(5,next),Demand(5,key)));
        var old=b.Begin(b.Acquire(key),8*MiB);
        b.Advance(new DisplayPlan(2,0));
        check(b.Held==0 && b.Pending==8*MiB && b.Finish(old,key,8*MiB)==null && b.Used==0,
            "Source change detaches cache and rejects old completion");
        var other=new DisplayKey(new DisplaySource("x",2,1),style,2048,1024);
        b.Advance(new DisplayPlan(2,1,Demand(1,other)));
        var last=b.Begin(b.Acquire(other),8*MiB);
        b.Close(); b.Close();
        check(b.Plan==null && b.Pending==8*MiB && b.Finish(last,other,8*MiB)==null &&
            b.Used==0 && b.Grant==0,"Close then final worker acknowledgement");
        check(DisplayBudget.BgraBytes(new DisplayKey(key.Source,style,int.MaxValue,int.MaxValue))==long.MaxValue,
            "Extreme dimensions do not wrap byte counts");
    }

    static void Crossing(Action<bool,string> check) {
        var b=new DisplayBudget(1);
        var left=Page(49); var right=Page(50); var later=Page(51);
        var tail=Page(49,4).Crop(new Int32Rect(1920,9536,3392,756));
        var head=Page(50,4).Crop(new Int32Rect(1920,0,3392,1280));
        var far=Page(52);
        b.SetGrant(ResourcePolicy.Budget(4096*MiB,32L<<30,20L<<30,256*MiB,0,0));
        b.Advance(new DisplayPlan(1,1,Demand(1,left),Demand(1,right,DisplayPriority.UpcomingBase),
            Demand(1,later,DisplayPriority.Ahead),Demand(1,far,DisplayPriority.Ahead)));
        var old=Load(b,later);
        check(b.Grant==64*MiB && old!=null && Load(b,far)==null && old.Resident,
            "Speculation leaves room for visible and upcoming bases");
        var l=Load(b,left); var r=Load(b,right);
        b.Advance(new DisplayPlan(1,2,Demand(2,left),Demand(2,tail,DisplayPriority.VisibleDetail),
            Demand(2,right),Demand(2,head,DisplayPriority.VisibleDetail),Demand(2,later,DisplayPriority.UpcomingBase)));
        check(Load(b,tail)!=null && Load(b,head)!=null && !old.Resident && l.Resident && r.Resident,
            "Screen 16 both visible bands displace page 51");
        check(Load(b,later)==null && b.Held<=b.Grant && b.Pending==0,"Page 51 cannot take page 50 head");
        Console.WriteLine("Screen16 grant=64MiB heldBytes={0} headBytes={1} visibleBases=2 visibleDetails=2 evicted=51",b.Held,DisplayBudget.BgraBytes(head));
        b.SetGrant(4096*MiB);
        b.Advance(new DisplayPlan(1,3,Demand(3,left),Demand(3,right),Demand(3,tail,DisplayPriority.VisibleDetail),
            Demand(3,head,DisplayPriority.VisibleDetail),Demand(3,later,DisplayPriority.Ahead)));
        check(Load(b,later)!=null,"Crossing restores lookahead on recovery");
        b.Close();
        check(!l.Resident && !r.Resident && b.Used==0,"Close returns pinned pixels");
    }

    static void Partial(Action<bool,string> check) {
        var b=new DisplayBudget(1);
        var page=Page(48,4);
        var a=page.Crop(new Int32Rect(1920,4736,3392,2048));
        var c=page.Crop(new Int32Rect(1979,7900,3318,750));
        var target=page.Crop(new Int32Rect(1979,6666,3318,1984));
        b.SetGrant(384*MiB);
        b.Advance(new DisplayPlan(1,1,Demand(1,a),Demand(1,c)));
        var first=Load(b,a); var last=Load(b,c);
        b.Advance(new DisplayPlan(1,2,Demand(2,target,DisplayPriority.VisibleDetail)));
        b.SetGrant(0);
        var parts=new List<DisplayBudget.Block>();
        b.Collect(target,parts);
        check(parts.Count==2 && first.Resident && last.Resident && Load(b,target)==null,
            "Surviving 118 rows and detail after gap remain usable");
        b.SetGrant(384*MiB);
        var loan=b.Begin(b.Acquire(target),DisplayBudget.BgraBytes(target));
        check(loan!=null && b.Finish(loan,null,1)==null && first.Resident && last.Resident,
            "Bad replacement leaves partial coverage intact");
        var replacement=Load(b,target);
        b.SetGrant(0);
        check(replacement.Resident && !first.Resident && !last.Resident,"Only ready replacement can release old cores");
    }

    static void Pressure(Action<bool,string> check) {
        var b=new DisplayBudget(1);
        var a=Photo(1); var full=Photo(1,4096); var next=Photo(2); var far=Photo(3);
        b.SetGrant(384*MiB);
        b.Advance(new DisplayPlan(1,1,Demand(1,a),Demand(1,next,DisplayPriority.UpcomingBase),
            Demand(1,far,DisplayPriority.Ahead)));
        var fitted=Load(b,a);
        b.Painted(fitted);
        var near=Load(b,next);
        var running=b.Begin(b.Acquire(far),8*MiB);
        b.SetGrant(16*MiB);
        check(b.Pending==8*MiB && !near.Resident && fitted.Resident,"Running work remains counted after pressure");
        check(b.Finish(running,far,8*MiB)==null && b.Pending==0 && Load(b,next)!=null,
            "Background completion yields to upcoming base after grant falls");
        b.Advance(new DisplayPlan(1,2,Demand(2,full)));
        check(Load(b,full)==null && fitted.Resident && b.Find(next)!=null,
            "Impossible zoom request does not flush the cache");
        b.SetGrant(0);
        check(fitted.Resident && b.Held==8*MiB,"Keep fitted view during zoom until replacement is ready");
        b.SetGrant(40*MiB);
        var sharp=Load(b,full);
        b.SetGrant(32*MiB);
        check(!fitted.Resident && sharp.Resident && b.Find(a)==sharp,"Sharper view takes over fitted version");
        b.Advance(new DisplayPlan(1,3,Demand(3,a),Demand(3,next,DisplayPriority.Ahead)));
        b.SetGrant(40*MiB);
        var preload=b.Begin(b.Acquire(next),8*MiB);
        b.Advance(new DisplayPlan(1,4,Demand(4,next)));
        check(preload!=null && b.Begin(b.Acquire(next),8*MiB)==null &&
            b.Finish(preload,next,8*MiB)!=null && b.Used==40*MiB,"Promoted loan is not charged twice");
        b.Close();
    }

    public static void Run(Action<bool,string> check) {
        Cycle(check);
        Loans(check);
        Crossing(check);
        Partial(check);
        Pressure(check);
    }
    // Keep the same page coordinates and split only the simulated detail work
    // on a row grid. This is a test input, not a production tile size.
    internal static DisplayPlan Bands(DisplayPlan plan) {
        var demands=new List<DisplayDemand>();
        for(int i=0;i<plan.Count;i++) {
            var d=plan[i];
            var key=d.Key;
            if(key.GridWidth!=7276) { demands.Add(d);continue; }
            var page=new DisplayKey(key.Source,key.Style,key.GridWidth,key.GridHeight);
            for(int y=key.Region.Y/64*64;y<key.Region.Y+key.Region.Height;y+=64) {
                var tile=page.Crop(new Int32Rect(1920,y,3392,Math.Min(64,key.GridHeight-y)));
                demands.Add(Demand(plan.Navigation,tile,d.Priority));
            }
        }
        return new DisplayPlan(plan.Generation,plan.Navigation,demands.ToArray());
    }
    static void Read(List<DisplayPlan> series,long grant,bool split,bool cycle=false) {
        var b=new DisplayBudget(1);
        b.SetGrant(grant);
        int bases=0,details=0,misses=0,steps=0;
        long max=0;
        var ticks=new long[series.Count];
        var method=typeof(GC).GetMethod("GetAllocatedBytesForCurrentThread",Type.EmptyTypes);
        var allocated=method==null?null:(Func<long>)Delegate.CreateDelegate(typeof(Func<long>),method);
        long before=allocated==null?0:allocated();
        foreach(var plan in series) {
            long start=Stopwatch.GetTimestamp();
            if(cycle && plan.Navigation==14)b.SetGrant(64*MiB);
            if(cycle && plan.Navigation==39)b.SetGrant(grant);
            b.Advance(plan);
            for(int p=0;p<=3;p++)for(int i=0;i<plan.Count;i++) {
                var d=plan[i];
                if((int)d.Priority!=p)continue;
                var block=Load(b,d.Key);
                if(block==null && !d.Visible) { misses++;continue; }
                Require(block!=null,"visible demand rejected on step "+plan.Navigation);
                if(d.Visible)b.Painted(block);
            }
            for(int i=0;i<plan.Count;i++)if(plan[i].Visible) {
                Require(b.Find(plan[i].Key)!=null,"visible pixels evicted");
                if(plan[i].Priority==DisplayPriority.VisibleBase)bases++;else details++;
            }
            max=Math.Max(max,b.Used);
            Require(b.Pending==0 && b.Held<=b.Grant,"outstanding loan or excess charge");
            ticks[steps++]=Stopwatch.GetTimestamp()-start;
        }
        long bytes=allocated==null?-1:allocated()-before;
        b.Close();
        Require(b.Used==0 && bases==59,"end of replay");
        Array.Sort(ticks);
        double us=1000000.0/Stopwatch.Frequency;
        Console.WriteLine("Replay split={0} grantMiB={1} steps={2} bases={3} details={4} refusedBackground={5} peakBytes={6} closed={7} B/step={8} P95us={9:F1} maxUs={10:F1}",
            split,cycle?"4096/64/4096":(grant/MiB).ToString(),steps,bases,details,misses,max,b.Used,bytes<0?"n/a":(bytes/steps).ToString(),
            ticks[(int)Math.Ceiling(steps*.95)-1]*us,ticks[steps-1]*us);
    }
    public static void Replay() {
        var series=new List<DisplayPlan>();
        DisplayWindowChecks.ReplayHandbook(series.Add);
        var split=series.ConvertAll(Bands);
        for(int i=0;i<3;i++) {
            Read(series,4096*MiB,false);
            Read(series,384*MiB,false);
            Read(split,64*MiB,true);
            Read(split,4096*MiB,true,true);
        }
    }
}
