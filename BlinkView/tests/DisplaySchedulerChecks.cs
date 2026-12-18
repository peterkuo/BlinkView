using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Windows;
using BlinkView;
using Work=BlinkView.DisplayScheduler.Work;
using Result=BlinkView.DisplayScheduler.Result;

static class DisplaySchedulerChecks {
    const long MiB=1L<<20;
    static readonly DisplayStyle style=new DisplayStyle();
    static DisplayKey Photo(int i,int width=2048) {
        return new DisplayKey(new DisplaySource(i+".jpg",1,1),style,4096,2048,width,width/2);
    }
    static DisplayDemand D(int n,DisplayKey key,DisplayPriority p=DisplayPriority.VisibleBase,long start=0) {
        return new DisplayDemand(n,key,p,start);
    }
    static void Require(bool ok,string name) {
        if(!ok)throw new InvalidOperationException("Scheduler: "+name);
    }
    static Result Done(DisplayScheduler q,Work work) {
        Require(work!=null && q.BeginDecode(work),"Missing read checkpoint");
        return q.Finish(work,work.Key,DisplayBudget.BgraBytes(work.Key));
    }

    static void Priorities(Action<bool,string> check) {
        var q=new DisplayScheduler(1,384*MiB);
        var a=Photo(1); var b=Photo(2); var c=Photo(3); var d=Photo(4); var e=Photo(5);
        q.Advance(new DisplayPlan(1,1,D(1,e,DisplayPriority.Ahead,-1),D(1,d,DisplayPriority.UpcomingBase),
            D(1,c,DisplayPriority.VisibleDetail),D(1,a),D(1,b,DisplayPriority.VisibleBase,20),
            D(1,b,DisplayPriority.VisibleBase,-10)));
        var first=q.Take(false); var second=q.Take(false); var third=q.Take(false);
        check(first.Key==b && second.Key==a && third.Key==c,"Priority then slack, including duplicate urgency");
        check(q.Take(false)==null && q.Pending==24*MiB,"Only foreground jobs when background disabled");
        var fourth=q.Take(true);
        var fifth=q.Take(true);
        check(fourth.Key==d && fifth.Key==e && q.Take(true)==null,"Upcoming before far");
        q.Advance(new DisplayPlan(1,2,D(2,d),D(2,d,DisplayPriority.Ahead),D(2,b)));
        check(fourth.Priority==DisplayPriority.VisibleBase && !fourth.Cancelled && q.Take(true)==null,
            "In-flight background promoted without second dispatch");
        check(second.Cancelled && third.Cancelled && !q.BeginDecode(second),"Read cancelled before decode");
        q.Finish(second); q.Finish(third); q.Finish(fifth);
        q.Advance(new DisplayPlan(1,3,D(3,d)));
        check(!fourth.Cancelled && first.Cancelled,"One remaining subscriber keeps job");
        var active=Done(q,fourth);
        Int32Rect use;
        check(q.ForDisplay(active,d,null,out use)==DisplayCoverage.Complete && use==d.Region,
            "Promoted completion targets current frame");
        q.Finish(first);
        q.Close();
    }

    static void Handoff(Action<bool,string> check,bool finishFirst) {
        var q=new DisplayScheduler(1,384*MiB);
        var page=new DisplayKey(new DisplaySource("handbook.pdf",1,1,48),new DisplayStyle(font:3),7276,10292);
        var old=page.Crop(new Int32Rect(1920,4736,3392,2048));
        var next=page.Crop(new Int32Rect(1979,6666,3318,1984));
        var raster=page.Crop(new Int32Rect(1920,6656,3392,2048));
        q.Advance(new DisplayPlan(1,8,D(8,old,DisplayPriority.VisibleDetail)));
        var w=q.Take(true);
        Require(q.BeginDecode(w),"start 21");
        Result result=finishFirst?q.Finish(w,old,DisplayBudget.BgraBytes(old)):null;
        q.Advance(new DisplayPlan(1,9,D(9,old,DisplayPriority.Ahead),D(9,next,DisplayPriority.VisibleDetail)));
        if(!finishFirst)result=q.Finish(w,old,DisplayBudget.BgraBytes(old));
        Int32Rect use;
        check(q.Cached(next)==null && q.ForDisplay(result,next,null,out use)==DisplayCoverage.Partial &&
            use==new Int32Rect(1979,6666,3318,118),"21 can supply exactly 118 rows around navigation");
        var replacement=q.Take(false);
        Require(replacement.Key==next && q.BeginDecode(replacement),"start 22");
        var clear=q.Finish(replacement,raster,DisplayBudget.BgraBytes(raster));
        check(q.ForDisplay(clear,next,null,out use)==DisplayCoverage.Complete && use==next.Region &&
            q.ForDisplay(result,next,null,out use)==DisplayCoverage.None && use.IsEmpty,
            "22 covers current target before a delayed notification from 21");
        q.Advance(new DisplayPlan(1,10,D(10,old)));
        q.Advance(new DisplayPlan(1,11,D(11,next)));
        check(q.ForDisplay(clear,next,null,out use)==DisplayCoverage.None &&
            q.ForDisplay(q.Cached(next),next,null,out use)==DisplayCoverage.Complete,
            "Fresh cache lookup, not old notification, after reentry");
        q.Close();
    }

    static void Crossing(Action<bool,string> check) {
        var q=new DisplayScheduler(1,64*MiB);
        var p49=new DisplaySource("handbook.pdf",1,1,49);
        var p50=new DisplaySource("handbook.pdf",1,1,50);
        var a=new DisplayKey(p49,style,1819,2573);
        var b=new DisplayKey(p50,style,1819,2573);
        var c=new DisplayKey(new DisplaySource("handbook.pdf",1,1,51),style,1819,2573);
        var tail=new DisplayKey(p49,style,7276,10292).Crop(new Int32Rect(1920,9536,3392,756));
        var head=new DisplayKey(p50,style,7276,10292).Crop(new Int32Rect(1920,0,3392,1280));
        q.Advance(new DisplayPlan(1,15,D(15,c,DisplayPriority.Ahead),D(15,b,DisplayPriority.UpcomingBase),D(15,a)));
        Require(Done(q,q.Take(true))!=null && Done(q,q.Take(true))!=null,"bases");
        var old=q.Take(true);
        Require(old.Key==c && q.BeginDecode(old),"page 51 started early");
        q.Advance(new DisplayPlan(1,16,D(16,c,DisplayPriority.UpcomingBase),D(16,a),D(16,b),
            D(16,tail,DisplayPriority.VisibleDetail),D(16,head,DisplayPriority.VisibleDetail)));
        var first=q.Take(true);
        check(first.Key==tail && Done(q,first)!=null && q.Take(true)==null && q.Pending>0,
            "Hold running page 51 estimate until real completion");
        check(q.Finish(old,c,DisplayBudget.BgraBytes(c))==null && q.Pending==0,
            "Do not store page 51 ahead of missing visible head");
        var second=q.Take(true);
        check(second.Key==head && Done(q,second)!=null && q.Held==65066744 &&
            q.Cached(a)!=null && q.Cached(b)!=null && q.Cached(c)==null,"Revisit page 50 after worker releases space");
        q.SetGrant(384*MiB);
        check(q.Retry(old) && Done(q,q.Take(true))!=null && q.Cached(c)!=null,"Restore page 51 on recovery");
        q.Close();
    }

    static void Lifetime(Action<bool,string> check) {
        var q=new DisplayScheduler(1,16*MiB);
        var a=Photo(1); var b=Photo(2);
        q.Advance(new DisplayPlan(1,1,D(1,a),D(1,a)));
        var old=q.Take(true);
        Require(q.BeginDecode(old),"first A decoding");
        q.Advance(new DisplayPlan(1,2,D(2,b)));
        q.Advance(new DisplayPlan(1,3,D(3,a)));
        var fresh=q.Take(true);
        check(old.Cancelled && !fresh.Cancelled && old!=fresh && q.Pending==16*MiB,
            "Cancelled A cannot reattach, queued B removed");
        var result=Done(q,fresh);
        check(result!=null && q.Pending==8*MiB && q.Finish(old,a,8*MiB)==null &&
            q.Pending==0 && q.Held==8*MiB && q.Cached(a).Block==result.Block,"Late A releases own loan");
        Int32Rect use;
        check(q.ForDisplay(result,a,Photo(1,4096),out use)==DisplayCoverage.None,"Reject downgrade");
        q.Advance(new DisplayPlan(1,4,D(4,b)));
        var bad=q.Take(false);
        Require(q.BeginDecode(bad),"decode failure");
        check(q.Finish(bad,a,8*MiB)==null && q.Take(true)==null && q.Pending==0 && q.Retry(bad),
            "Incompatible result and no busy retry");
        var retry=q.Take(true);
        check(q.Finish(bad,b,8*MiB)==null && q.Running==1 && q.Pending==8*MiB,"Delayed duplicate of failed attempt");
        q.Finish(retry);
        check(!q.Retry(bad) && q.Retry(retry),"Only the failed attempt releases its own retry");
        var last=q.Take(true);
        q.Advance(new DisplayPlan(2,0));
        check(last.Cancelled && q.Held==0 && q.Pending==8*MiB,"Reset keeps active charge");
        q.Close(); q.Close();
        check(q.Finish(last,b,8*MiB)==null && q.Pending==0 && q.Running==0 && q.Take(true)==null &&
            q.ForDisplay(result,a,null,out use)==DisplayCoverage.None,"Close rejects late callbacks");
    }

    // Four real workers race for a shared key, then hold a read across
    // navigation. Events establish the order, without relying on sleeps.
    static void Workers(Action<bool,string> check) {
        var q=new DisplayScheduler(1,384*MiB);
        var key=Photo(8);
        var cells=new DisplayDemand[36];
        for(int i=0;i<cells.Length;i++)cells[i]=D(1,key,DisplayPriority.Ahead);
        q.Advance(new DisplayPlan(1,1,cells));
        var threads=new Thread[4];
        int claims=0;
        Result result=null;
        Exception error=null;
        using(var start=new ManualResetEventSlim(false))
        using(var claimed=new CountdownEvent(threads.Length))
        using(var resume=new ManualResetEventSlim(false)) {
            for(int i=0;i<threads.Length;i++) {
                threads[i]=new Thread(delegate() {
                    try {
                        start.Wait();
                        Work work;
                        try { work=q.Take(true); } finally { claimed.Signal(); }
                        if(work==null)return;
                        Interlocked.Increment(ref claims);
                        resume.Wait();
                        Require(work.Priority==DisplayPriority.VisibleBase && !work.Cancelled,"worker sees promotion");
                        result=Done(q,work);
                    } catch(Exception ex) { Interlocked.CompareExchange(ref error,ex,null); }
                });
                threads[i].IsBackground=true;
                threads[i].Start();
            }
            start.Set();
            try {
                Require(claimed.Wait(10000),"workers failed to claim");
                q.Advance(new DisplayPlan(1,2,D(2,key)));
                check(q.Running==1 && q.Pending==8*MiB && q.Take(false)==null,"One read shared by 36 cells");
            } finally {
                resume.Set();
                foreach(var t in threads)Require(t.Join(10000),"worker hang");
            }
        }
        if(error!=null)throw new InvalidOperationException("Worker failed",error);
        check(claims==1 && result!=null && q.Running==0 && q.Pending==0 && q.Held==8*MiB,
            "Simultaneous workers share one claim and charge");
        Console.WriteLine("Workers threads=4 cells=36 claims={0} maxLockUs={1:F2}",claims,
            q.MaxWaitTicks*1000000.0/Stopwatch.Frequency);
        q.Close();
    }

    static void Wait(Barrier barrier) {
        Require(barrier.SignalAndWait(10000),"parallel handoff timeout");
    }

    // Repeat concurrent completions. Hold two jobs across the next plan,
    // drop the other two and let all four report success in arbitrary order.
    static void ParallelHandoff() {
        const int rounds=100;
        var q=new DisplayScheduler(1,64*MiB);
        var threads=new Thread[4];
        int accepted=0,discarded=0;
        Exception error=null;
        using(var barrier=new Barrier(threads.Length+1)) {
            for(int i=0;i<threads.Length;i++) {
                threads[i]=new Thread(delegate() {
                    try {
                        for(int r=0;r<rounds;r++) {
                            Wait(barrier);
                            var work=q.Take(true);
                            Require(work!=null && q.BeginDecode(work),"unique concurrent decode, round "+r);
                            Wait(barrier);
                            Wait(barrier);
                            var result=q.Finish(work,work.Key,8*MiB);
                            Require((result==null)==work.Cancelled,"cancelled work reached cache");
                            if(result==null)Interlocked.Increment(ref discarded);
                            else Interlocked.Increment(ref accepted);
                            Wait(barrier);
                        }
                    } catch(Exception ex) {
                        if(Interlocked.CompareExchange(ref error,ex,null)==null)
                            Console.Error.WriteLine("Worker failed: "+ex.GetType().Name+" "+ex.Message);
                    }
                });
                threads[i].IsBackground=true;
                threads[i].Start();
            }
            try {
                for(int r=0;r<rounds;r++) {
                    int n=r*2;
                    var jobs=new DisplayDemand[4];
                    for(int i=0;i<4;i++)jobs[i]=D(n,Photo(4*r+i),DisplayPriority.Ahead);
                    q.Advance(new DisplayPlan(1,n,jobs));
                    Wait(barrier);
                    Wait(barrier);
                    q.Advance(new DisplayPlan(1,n+1,D(n+1,jobs[1].Key),D(n+1,jobs[3].Key)));
                    Require(q.Running==4 && q.Pending==32*MiB,"charge each running job once");
                    Wait(barrier);
                    Wait(barrier);
                    Require(q.Running==0 && q.Pending==0 && q.Cached(jobs[1].Key)!=null &&
                        q.Cached(jobs[3].Key)!=null,"retain precisely the two subscribed jobs");
                }
            } finally {
                foreach(var t in threads)Require(t.Join(12000),"handoff worker hang");
                q.Close();
            }
        }
        if(error!=null)throw new InvalidOperationException("Parallel worker failed",error);
        Require(accepted==2*rounds && discarded==2*rounds && q.Held==0,"handoff totals");
        Console.WriteLine("Parallel rounds={0} accepted={1} cancelled={2} totalLockUs={3:F2} maxLockUs={4:F2}",
            rounds,accepted,discarded,q.WaitTicks*1000000.0/Stopwatch.Frequency,q.MaxWaitTicks*1000000.0/Stopwatch.Frequency);
    }

    static void Catalog(Action<bool,string> check) {
        var q=new DisplayScheduler(new DisplayRing(1));
        var left=new DisplayKey("47.png",1,4096);
        var right=new DisplayKey("48.png",1,4096);
        var far=new DisplayKey("51.png",1,4096);
        var mixed=new DisplayScheduler(new DisplayRing(1));
        mixed.Advance(new DisplayPlan(1,1,D(1,left,DisplayPriority.UpcomingBase),D(1,right,DisplayPriority.Ahead),D(1,far,DisplayPriority.Ahead)));
        bool deferred;
        var bypass=mixed.TakeAvailable(k=>k==far,out deferred);
        check(deferred&&bypass.Key==far&&mixed.BeginDecode(bypass)&&mixed.FinishDecode(bypass),"CPU can pass blocked GPU");
        check(mixed.TakeAvailable(k=>k==far,out deferred)==null&&deferred&&mixed.Take(true).Key==left&&
            mixed.Take(true).Key==right&&mixed.Take(true)==null,"deferred work preserved once in order");
        mixed.Close();
        var queue=new DisplayScheduler(new DisplayRing(1));
        queue.Advance(new DisplayPlan(1,1,D(1,left),D(1,right,DisplayPriority.Ahead),D(1,far,DisplayPriority.Ahead)));
        check(!queue.PreferAhead(left)&&!queue.PreferAhead(new DisplayKey("51.png",2,4096))&&
            queue.PreferAhead(far)&&queue.Take(false).Key==left,"focus cannot replace visible or cross generation");
        check(queue.Take(true).Key==far&&!queue.PreferAhead(far)&&queue.Take(true).Key==right&&
            queue.Take(true)==null,"latest queued focus before ordinary speculation, no duplicate");
        queue.Close();
        q.Advance(new DisplayPlan(1,1,D(1,left),D(1,right),D(1,far,DisplayPriority.Ahead)));
        var adjacent=q.ClaimBase(right);var old=q.ClaimBase(left);
        check(q.ClaimBase(far)==null&&adjacent.Key==right&&old.Key==left&&q.BeginDecode(adjacent)&&q.BeginDecode(old),
            "PDF workers claim only their exact visible bases");
        q.Advance(new DisplayPlan(1,2,D(2,right)));
        check(q.ClaimBase(right)==null&&q.FinishDecode(adjacent)&&!q.FinishDecode(old),
            "Crossing keeps in-flight base once and rejects departed page");
        q.Close();
        q=new DisplayScheduler(new DisplayRing(1));
        var a=new DisplayKey(@"album.cbz\A.jpg",1,2560);
        var b=new DisplayKey(@"album.cbz\a.jpg",1,2560);
        var full=new DisplayKey(@"album.cbz\a.jpg",1,0);
        check(!a.Equals(b)&&!b.Equals(full)&&!b.Covers(b),"Exact catalog identity without claiming pixel coverage");
        q.Advance(new DisplayPlan(1,1,D(1,a),D(1,b,DisplayPriority.Ahead),D(1,b,DisplayPriority.Ahead)));
        var first=q.Take(false);var next=q.Take(true);
        check(first.Key==a && next.Key==b && q.BeginDecode(first) && q.BeginDecode(next) && q.Take(true)==null,
            "One catalog dispatch per key");
        q.Advance(new DisplayPlan(1,2,D(2,b),D(2,full,DisplayPriority.Ahead)));
        check(q.Take(false)==null && next.Priority==DisplayPriority.VisibleBase && q.FinishDecode(next)
            && !q.FinishDecode(first) && !q.FinishDecode(next),"Promote once and retire exited work");
        var last=q.Take(true);
        check(last.Key==full && q.BeginDecode(last),"Full decode is distinct");
        q.Close();
        check(!q.FinishDecode(last)&&q.Running==0,"Late catalog result after close");
    }
    public static void Run(Action<bool,string> check) {
        Catalog(check);
        Priorities(check);
        Handoff(check,true);
        Handoff(check,false);
        Crossing(check);
        Lifetime(check);
        Workers(check);
    }
    static void Read(List<DisplayPlan> plans,int grant,bool cycle) {
        var q=new DisplayScheduler(1,grant*MiB);
        var batch=new Work[3];
        var times=new long[plans.Count];
        var method=typeof(GC).GetMethod("GetAllocatedBytesForCurrentThread",Type.EmptyTypes);
        var allocated=method==null?null:(Func<long>)Delegate.CreateDelegate(typeof(Func<long>),method);
        int steps=0,jobs=0,visible=0;
        long before=allocated==null?0:allocated();
        foreach(var plan in plans) {
            long start=Stopwatch.GetTimestamp();
            if(cycle && plan.Navigation==14)q.SetGrant(64*MiB);
            if(cycle && plan.Navigation==39)q.SetGrant(grant*MiB);
            q.Advance(plan);
            int dispatched=0;
            for(;;) {
                int n=0;
                for(;n<batch.Length;n++) {
                    var job=q.Take(true);
                    if(job==null)break;
                    batch[n]=job;
                    Require(q.BeginDecode(job),"start simulated decode");
                }
                if(n==0)break;
                jobs+=n;
                dispatched+=n;
                Require(dispatched<=plan.Count,"duplicate dispatch");
                while(n>0) {
                    var job=batch[--n];
                    var result=q.Finish(job,job.Key,DisplayBudget.BgraBytes(job.Key));
                    Require(result!=null || job.Priority>=DisplayPriority.UpcomingBase,"foreground delivery");
                }
            }
            Require(q.Running==0 && q.Pending==0,"leaked work");
            for(int i=0;i<plan.Count;i++)if(plan[i].Visible) {
                var key=plan[i].Key;
                var result=q.Cached(key);
                Int32Rect use;
                Require(q.ForDisplay(result,key,null,out use)==DisplayCoverage.Complete && use==key.Region,"coverage");
                q.Painted(result);
                visible++;
            }
            times[steps++]=Stopwatch.GetTimestamp()-start;
        }
        long bytes=allocated==null?-1:allocated()-before;
        q.Close();
        Require(q.Held==0 && q.Pending==0,"release");
        Array.Sort(times);
        double us=1000000.0/Stopwatch.Frequency;
        Console.WriteLine("Replay grantMiB={0} steps={1} dispatch={2} visible={3} B/step={4} P95us={5:F1} maxUs={6:F1} lockUs={7:F2}",
            cycle?"4096/64/4096":grant.ToString(),steps,jobs,visible,bytes<0?"n/a":(bytes/steps).ToString(),
            times[(int)Math.Ceiling(steps*.95)-1]*us,times[steps-1]*us,q.WaitTicks*us);
    }
    public static void Replay() {
        ParallelHandoff();
        var series=new List<DisplayPlan>();
        DisplayWindowChecks.ReplayHandbook(series.Add);
        var split=series.ConvertAll(DisplayBudgetChecks.Bands);
        for(int i=0;i<3;i++) {
            Read(series,4096,false);
            Read(series,384,false);
            Read(split,64,false);
            Read(split,4096,true);
        }
    }
}
