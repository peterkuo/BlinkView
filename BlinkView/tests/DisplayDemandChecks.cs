using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using BlinkView;

static class DisplayDemandChecks {
    static readonly DisplayStyle Round = new DisplayStyle(font:3);
    static DisplayKey Page(int page) {
        return new DisplayKey(new DisplaySource("handbook.pdf",1,1,page),Round,7276,10292);
    }

    // Isolate the cost of the two visible requests on final2-trace turn 16.
    // Do not include fixture setup, file access or the WPF renderer.
    public static void MeasureCrossing() {
        var left=Page(49);
        var right=Page(50);
        var tail=new Int32Rect(1979,9564,3318,1984);
        var head=new Int32Rect(1979,-728,3318,1984);
        var method=typeof(GC).GetMethod("GetAllocatedBytesForCurrentThread",Type.EmptyTypes);
        var allocated=method==null?null:(Func<long>)Delegate.CreateDelegate(typeof(Func<long>),method);
        var times=new long[10000];
        long before=0;
        for(int i=-500;i<times.Length;i++) {
            if(i==0 && allocated!=null)before=allocated();
            long start=Stopwatch.GetTimestamp();
            var a=DisplayDemand.ForStrip(i,left,tail,0,true);
            var b=DisplayDemand.ForStrip(i,right,head,0,true);
            long elapsed=Stopwatch.GetTimestamp()-start;
            if(!a.Visible || !b.Visible || a.Key.PixelHeight+b.Key.PixelHeight!=1984)
                throw new InvalidOperationException("Incomplete cross-page requests");
            if(i>=0)times[i]=elapsed;
        }
        long bytes=allocated==null?-1:allocated()-before;
        Array.Sort(times);
        double us=1000000.0/Stopwatch.Frequency;
        Console.WriteLine("Crossing n={0} bytes/pair={1} P95us={2:F3} maxUs={3:F3}",times.Length,
            allocated==null?"n/a":(bytes/times.Length).ToString(),times[9499]*us,times[times.Length-1]*us);
    }

    // Stage 0, 400%, 350% DPI. The WAIT rectangles were projected back to
    // physical pixels, rounding outward once. Keep these cases independent
    // of the local PDF, timing, free memory, and any future slot container.
    static void Crossing(Action<bool,string> check,int turn,int page,int top,int nextHeight) {
        int height=10292-top+nextHeight;
        var tail=DisplayDemand.ForStrip(turn,Page(page),new Int32Rect(1979,top,3318,height),0,true);
        var head=DisplayDemand.ForStrip(turn,Page(page+1),new Int32Rect(1979,top-10292,3318,height),0,true);
        var next=DisplayDemand.ForStrip(turn,Page(page+2),new Int32Rect(1979,0,3318,height),6,false);
        var upcoming=DisplayDemand.ForStrip(turn-1,Page(page+1),new Int32Rect(1979,top-10292,3318,height),1,false);
        var visibleBase=DisplayDemand.ForStrip(turn,Page(page+1),new Int32Rect(1979,top-10292,3318,height),0,false);
        check(upcoming.Key.Equals(visibleBase.Key) && visibleBase.Visible && !upcoming.Visible &&
            visibleBase.Priority<head.Priority && head.Priority<upcoming.Priority && upcoming.Priority<next.Priority,
            "Advance an upcoming base to visible without changing pixel identity");
        check(tail.Visible && head.Visible && head.Priority==tail.Priority && !next.Visible &&
            head.Priority<next.Priority,"Both visible fragments outrank the speculative base");
        check(tail.Key.Region==new Int32Rect(1979,top,3318,10292-top) &&
            head.Key.Region==new Int32Rect(1979,0,3318,nextHeight),"No missing row at the page boundary");
        check(!tail.Key.Covers(head.Key) && !Page(page).Covers(head.Key),"Visible neighbour has its own identity");
        check(next.Key.Equals(Page(page+2)),"Preload the whole requested base");
        check(DisplayDemand.ForStrip(turn,Page(page+2),new Int32Rect(1979,-height,3318,height),0,true)==null,
            "Touching the viewport boundary is not visible");
    }

    public static void Run(Action<bool,string> check) {
        // final2-trace turn 16 (job 33), check2-trace turn 5 (job 18).
        Crossing(check,16,49,9564,1256);
        Crossing(check,5,47,9421,1113);

        // check2-trace, job 21 finished before turn 9, but its callback was late.
        var page=Page(48);
        var work=page.Crop(new Int32Rect(1920,4736,3392,2048));
        var ticket=new DisplayTicket(work);
        var old=DisplayDemand.ForStrip(8,page,new Int32Rect(1979,4782,3318,1984),0,true);
        var current=DisplayDemand.ForStrip(9,page,new Int32Rect(1979,6666,3318,1984),0,true);
        Int32Rect use;
        check(ticket.CanComplete(ticket,work) && ticket.ForDisplay(ticket,work,8,old,null,out use)==DisplayCoverage.Complete &&
            use==old.Key.Region,"Ready for turn 8");
        check(ticket.ForDisplay(ticket,work,9,old,null,out use)==DisplayCoverage.None && use.IsEmpty,
            "Stale turn 8 callback cannot select the old viewport");
        check(ticket.ForDisplay(ticket,work,9,current,null,out use)==DisplayCoverage.Partial &&
            use==new Int32Rect(1979,6666,3318,118) && !work.Covers(current.Key),
            "A retained job can contribute just the overlap on turn 9");
        check(ticket.ForDisplay(null,work,9,current,null,out use)==DisplayCoverage.None,
            "Cancelled work cannot be resurrected for the overlap");
        var again=new DisplayTicket(work);
        check(again.Id!=ticket.Id && !ticket.CanComplete(again,work) &&
            ticket.ForDisplay(again,work,9,current,null,out use)==DisplayCoverage.None,"A-B-A late completion");
        check(!ticket.CanComplete(ticket,null) && !ticket.CanComplete(ticket,current.Key),"Failed or wrong strip result");
        check(!ticket.CanComplete(ticket,Page(49)),"Different page");
        check(!ticket.CanComplete(ticket,new DisplayKey(page.Source,Round,14552,20584)),"Different PDF pixel grid");
        var nextBand=page.Crop(new Int32Rect(1920,6656,3392,2048));
        check(nextBand.Covers(current.Key) && !nextBand.Equals(work),"Job 22 covers the next viewport");
        var unrelated=page.Crop(new Int32Rect(1920,6784,3392,2048));
        check(ticket.ForDisplay(ticket,work,9,new DisplayDemand(9,unrelated,DisplayPriority.VisibleDetail),null,out use)
            ==DisplayCoverage.None && use.IsEmpty,"No reuse across a touching edge");
        var clipped=page.Crop(new Int32Rect(1920,4736,3392,2047));
        check(!ticket.CanComplete(ticket,clipped),"One missing row is not complete");
        var future=new DisplayDemand(9,current.Key,DisplayPriority.Ahead);
        check(ticket.ForDisplay(ticket,work,9,future,null,out use)==DisplayCoverage.None,"Preload cannot paint");

        var source=new DisplaySource(@"C:\Book.cbz",4,7,member:"chapter/A.jpg");
        var style=new DisplayStyle();
        var full=new DisplayKey(source,style,6000,4000);
        var fit=new DisplayKey(source,style,6000,4000,3240,2160);
        var thumb=new DisplayKey(source,style,6000,4000,300,200);
        var roi=full.Crop(new Int32Rect(400,200,1920,1080));
        check(full.Covers(fit) && fit.Covers(thumb) && !thumb.Covers(fit) && !fit.Covers(full),"Full, fit and thumbnail");
        check(full.Covers(roi) && !roi.Covers(full) && !fit.Covers(roi),"Native region needs native density");
        check(!new DisplayKey(source,style,6000,4000,4000,2159).Covers(fit),"Check both axes");
        check(!new DisplayKey(source,style,6000,4000,3000,2000).Covers(fit) &&
            new DisplayKey(source,style,6000,4000,3750,2500).Covers(fit),"4K fit decoder levels");
        var actual=new DisplayKey(source,style,6000,4000,3000,2000);
        var fitJob=new DisplayTicket(fit);
        check(!fitJob.CanComplete(fitJob,actual) && fitJob.CanComplete(fitJob,full),"Validate actual decoded resolution");
        var thumbnail=new DisplayDemand(5,thumb,DisplayPriority.VisibleBase);
        check(fitJob.ForDisplay(fitJob,fit,5,thumbnail,full,out use)==DisplayCoverage.None,
            "A late fit result cannot downgrade visible full resolution");
        check(fitJob.ForDisplay(fitJob,fit,5,thumbnail,null,out use)==DisplayCoverage.Complete,
            "Shared output can be used by a later visible grid cell");
        var keys=new HashSet<DisplayKey> {full,roi,fit,thumb};
        var same=new DisplaySource(@"c:\BOOK.cbz",4,7,member:"chapter/A.jpg");
        check(keys.Contains(new DisplayKey(same,new DisplayStyle(),6000,4000)) && keys.Count==4,"Case insensitive outer path and hashed keys");
        var other=new DisplaySource(@"c:\BOOK.cbz",4,7,member:"chapter/a.jpg");
        check(!full.Covers(new DisplayKey(other,style,6000,4000)),"Case sensitive archive member");
        string path=@"C:\Book.cbz\chapter\A.jpg";
        foreach(string variant in new[] {path,@"c:\BOOK.cbz\chapter\A.jpg",@"C:\Book.cbz\chapter\a.jpg"}) {
            var resolved=DisplaySource.FromPath(variant,4,7);
            check(source.Equals(resolved)==PicturePath.Comparer.Equals(path,variant),"Match existing archive path semantics");
        }
        foreach(var changed in new[] {
            new DisplaySource(source.Path,5,7,member:source.Member),
            new DisplaySource(source.Path,4,8,member:source.Member),
            new DisplaySource("else.cbz",4,7,member:source.Member)}) {
            var newer=new DisplayKey(changed,style,6000,4000);
            check(!full.Covers(newer) && !keys.Contains(newer) &&
                fitJob.ForDisplay(fitJob,full,5,new DisplayDemand(5,newer,DisplayPriority.VisibleBase),null,out use)
                    ==DisplayCoverage.None,"Reopen, F5 content replacement or source change");
        }
        foreach(var changed in new[] {new DisplayStyle(orientation:2,font:3),new DisplayStyle(color:1,font:3),
            new DisplayStyle(monitor:1,font:3),new DisplayStyle(text:1,font:3),new DisplayStyle(font:4),
            new DisplayStyle(palette:1,font:3)}) {
            var changedPage=new DisplayKey(page.Source,changed,7276,10292);
            var demand=new DisplayDemand(9,changedPage,DisplayPriority.VisibleDetail);
            check(!work.Equals(changedPage.Crop(work.Region)) &&
                ticket.ForDisplay(ticket,work,9,demand,null,out use)==DisplayCoverage.None,
                "Reject stale orientation, color, monitor, text, font or palette");
        }
        var tall=new DisplayKey(source,style,1600,60000);
        var band=DisplayDemand.ForStrip(1,tall,new Int32Rect(0,2160,1600,2160),0,true);
        check(band.Key.PixelWidth==1600 && band.Key.PixelHeight==2160 && tall.Covers(band.Key),
            "Tall photo demand is one screen");
        check(!band.Key.Covers(tall.Crop(new Int32Rect(0,4320,1600,2160))),"Adjacent screens cannot substitute");
        var scaled=DisplayDemand.ForStrip(2,fit,new Int32Rect(-3,100,304,201),-1,true);
        check(scaled.Key.Region==new Int32Rect(0,100,301,201) && scaled.Key.PixelWidth==163 &&
            scaled.Key.PixelHeight==109 && !scaled.Visible,"Clip before outward rounding on both axes");
        check(fit.Covers(scaled.Key) && !scaled.Key.Covers(full.Crop(scaled.Key.Region)),
            "Rounding a subregion must not change its sampling density");
        var shifted=fit.Crop(new Int32Rect(1,1,1,1));
        check(shifted.PixelWidth==2 && shifted.PixelHeight==2 && fit.Covers(shifted),
            "Outward bounds use the full image sampling origin");
        bool rejected=false;
        try { full.Crop(new Int32Rect(1,0,Int32.MaxValue,2)); } catch(ArgumentOutOfRangeException) { rejected=true; }
        check(rejected,"Reject overflowing crop");
        var huge=new DisplayKey(source,style,Int32.MaxValue,Int32.MaxValue);
        check(huge.Covers(huge.Crop(new Int32Rect(100,100,Int32.MaxValue-100,Int32.MaxValue-100))),
            "Use 64-bit scale comparisons");
    }
}
