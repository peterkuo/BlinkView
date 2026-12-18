using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
namespace BlinkView {
 // Rapid navigation is measured in viewports per second, not source pages.
 // A single command never changes resolution. Reversal starts a fresh sample.
 sealed class PdfSkimPace {
  double previous=-1;
  int direction;
  public void Reset(){previous=-1;direction=0;}
  public double Move(double now,double screens,double baseSeconds,bool active) {
   double interval=previous<0?1:Math.Max(0.001,now-previous);
   int sign=Math.Sign(screens);
   bool same=direction==sign;
   direction=sign;previous=now;
   double speed=Math.Abs(screens)/interval;
   if(!same||interval>0.16||speed<(active?6:8))return 0;
   if(!active&&speed<12&&speed*baseSeconds<1)return 0;
   return Math.Max(0.075,Math.Min(0.18,interval*1.6+0.012));
  }
 }
 // A slow PDF page and its refinements share the serial renderer. Defer new
 // refinements only when a wheel burst would move much of the viewport away
 // during a base decode. A single notch does not change the normal policy.
 sealed class PdfWheelPace {
  double previous=-1,resume;
  public void Reset() {previous=-1;resume=0;}
  public void Move(double now,double screens,double baseSeconds) {
   double interval=previous<0?1:now-previous;
   previous=now;
   if(interval<0||interval>0.16) {resume=0;return;}
   // Coalesced inputs may share a timestamp. Avoid division by zero.
   double seconds=Math.Max(0.001,interval);
   if(Math.Abs(screens)*baseSeconds>=0.45*seconds) {
    // One expected wheel interval plus jitter. This is a wake-up deadline,
    // not an additional delay after the last render or base completion.
    resume=now+Math.Max(0.075,Math.Min(0.18,seconds*1.5+0.012));
   }
  }
  public double Remaining(double now) {return Math.Max(0,resume-now);}
  public double WakeDelay(double now) {
   if(resume<=0||now<resume)return Remaining(now);
   // A late dispatcher tick does not prove the user stopped. Allow queued
   // wheel input one turn before entering PDFium, never loop on a late wake.
   double late=now-resume;
   resume=0;
   return late>0.012&&late<0.25?0.016:0;
  }
 }

 // Distances are measured in visible screen heights. Time is monotonic seconds.
 sealed class ReadingPace {
  double last=-1,fast,slow,renderSeconds=0.18;
  public void Reset() {last=-1;fast=slow=0;renderSeconds=0.18;}
  public void Move(double now,double screens) {
   double dt=last<0?0:Math.Max(0,now-last);
   fast=Math.Min(16,fast*Math.Exp(-dt/0.85)+screens/0.85);
   slow=Math.Max(fast,slow*Math.Exp(-dt/16));
   last=now;
  }
  public void Rendered(double seconds) {
   renderSeconds=Math.Max(Math.Min(3,seconds),renderSeconds*0.85);
  }
  public int Screens(double now,int limit,double preparation=0) {
   if(limit==0)return 0;
   if(last<0||now-last>2)return 1;
   double current=fast*Math.Exp(-Math.Max(0,now-last)/0.85);
   double speed=Math.Max(current,Math.Min(current*1.5,slow));
   return Math.Min(limit,1+(int)Math.Ceiling(speed*((renderSeconds+preparation)*1.5+0.12)));
  }
 }
 // Written under the short pacing lock. Only overlap with speculative work is evidence
 // for throttling; a slow page decoded in isolation must not starve its successor.
 sealed class PreloadPacing {
  public volatile int Limit=4;
  // This brake reflects foreground overlap only. Learned capacity never enters
  // the forecast, original-image policy, strip lead or pressure state.
  public int PhotoLead(int requested) {int brake=Limit;return brake<4?Math.Min(requested,brake*4):requested;}
  public int PdfLead(int requested) {int brake=Limit;return brake<4?Math.Min(requested,Math.Max(2,brake)):requested;}
  public int Dispatch(int resourceAllowance,int target) {
   int brake=Limit;
   return Math.Min(resourceAllowance,brake<4?Math.Min(brake,target):target);
  }
  public int Reductions;
  int smooth;
  double lastSlow=-100,lastStep=-100;
  public void Blocked(double now,double seconds) {
   if(seconds<0.024)return;
   bool repeated=now-lastSlow<3;
   lastSlow=now;smooth=0;
   if((seconds>=0.080||repeated)&&Limit>1) {
    Limit=Limit>=3?2:1;Reductions++;lastStep=now;
   }
  }
  public void Prompt(double now) {
   if(Limit==4||now-lastSlow<2)return;
   if(++smooth>=3&&now-lastStep>=2) {Limit++;lastStep=now;smooth=0;}
  }
 }
 // Only the background memory sampler walks the weak references. Removing a
 // bitmap must not extend its lifetime or put its bytes back on the cache bill.
 sealed class RetiredBitmapPixels {
  sealed class Entry {
   public WeakReference Image;
   public long Bytes;
   public bool Requested;
  }
  readonly ConditionalWeakTable<object,Entry> known=new ConditionalWeakTable<object,Entry>();
  readonly List<Entry> incoming=new List<Entry>(),pending=new List<Entry>();
  long sampled,unrequested;
  double lastSample=-1,lastRequest=-100,lastRetirement=-100,rate;
  long lastActive;
  int requests;
  public long Bytes {get {return System.Threading.Interlocked.Read(ref sampled);}}
  public int Requests {get {return System.Threading.Volatile.Read(ref requests);}}
  public void Retire(object image,long bytes) {
   if(image==null||bytes<=0)return;
   lock(incoming) {
    Entry existing;
    if(known.TryGetValue(image,out existing))return;
    var entry=new Entry {Image=new WeakReference(image),Bytes=bytes};
    known.Add(image,entry);incoming.Add(entry);
   }
  }
  // Called under memorySampleGate, never Loader.gate. The queue has no file
  // names and may follow an old document until its last bitmap disappears.
  public void Sample(double now,long active) {
   int prior=pending.Count;
   lock(incoming) {
    if(incoming.Count!=0) {pending.AddRange(incoming);incoming.Clear();}
   }
   long live=0,fresh=0,added=0;
   int kept=0;
   for(int i=0;i<pending.Count;i++) {
    var e=pending[i];
    if(i>=prior)added+=e.Bytes;
    if(!e.Image.IsAlive)continue;
    live+=e.Bytes;
    if(!e.Requested)fresh+=e.Bytes;
    pending[kept++]=e;
   }
   pending.RemoveRange(kept,pending.Count-kept);
   if(added>0)lastRetirement=now;
   // Estimate new pixel production from the cache delta plus retirements.
   // A bulk reset returns old pixels without implying a burst of new work.
   double elapsed=now-lastSample;
   if(lastSample>=0&&elapsed>0)
    rate=Math.Max(0,active-lastActive+added)/elapsed*0.5+rate*0.5;
   lastSample=now;lastActive=active;unrequested=fresh;
   System.Threading.Interlocked.Exchange(ref sampled,live);
  }
  public bool ShouldCollect(double now,long headroom,bool foreground,bool shortage) {
   // Batch roughly two seconds of new pixels while reading. A quiet interval
   // or shrinking OS headroom warrants a smaller batch. These are trigger
   // costs, not cache limits. Never repeatedly collect a still-rooted image.
   if(!shortage) {
    if(unrequested==0||foreground||now-lastRequest<2)return false;
    double target=Math.Max(32L<<20,rate*2);
    if(now-lastRetirement>=2)target=32L<<20;
    if(headroom>=0&&unrequested<Math.Min(target,Math.Max(32L<<20,headroom)))return false;
   }
   foreach(var e in pending)e.Requested=true;
   unrequested=0;lastRequest=now;
   System.Threading.Interlocked.Increment(ref requests);
   return true;
  }
 }
 // WPF bitmap buffers may outlive the last reference removed from the PDF cache.
 // Watch a contraction rather than charging a multiplier for every bitmap.
 sealed class PdfReleaseTracker {
  long peak,privateAtPeak;
  bool requested,hadRoom;
  // Require two healthy samples with enough room for the caller's restart cost.
  public bool Recovered(bool eligible,long headroom,long restartBytes) {
   bool ready=eligible&&restartBytes>0&&headroom>=restartBytes;
   bool recovered=ready&&hadRoom;
   hadRoom=ready;
   return recovered;
  }
  public bool Observe(long headroom,long quality,long privateBytes) {
   if(headroom>=0)requested=false;
   if(headroom>=0||quality>=peak) {
    peak=quality;privateAtPeak=privateBytes;
    return false;
   }
   if(requested)return false;
   long returned=peak-quality;
   long outstanding=returned-Math.Max(0,privateAtPeak-privateBytes);
   // Wait until the detached pixels could cover the current shortfall.
   // Never spin on a native allocation that a collection cannot release.
   if(outstanding < -headroom)return false;
   requested=true;
   return true;
  }
 }
 static class ResourcePolicy {
  // Persisted IDs predate the presentation order. Keep both old profiles and
  // explicit screen limits when upgrading a settings file.
  public const int Balanced=0,Economy=1,Performance=2;
  public static int PageLead(int mode) {return mode==Economy?1:mode==Performance?3:2;}
  public static bool RetainGridHistory(int drawing,int mode,bool enabled) {
   return enabled&&drawing==1&&mode!=Economy;
  }
  // Zero in the INI means no user ceiling. Never assign this sentinel to the cache:
  // Budget() must first apply measured RAM and commit headroom.
  public static long PixelCeiling(int mib) {return mib==0?long.MaxValue:(long)Math.Max(256,mib)<<20;}
  public static bool TryCacheMiB(string text,out int mib) {
   mib=0;
   decimal size;
   const System.Globalization.NumberStyles style=System.Globalization.NumberStyles.AllowDecimalPoint;
   if(!decimal.TryParse(text.Trim(),style,System.Globalization.CultureInfo.CurrentCulture,out size)&&
      !decimal.TryParse(text.Trim(),style,System.Globalization.CultureInfo.InvariantCulture,out size))return false;
   if(size<0.25m||size>int.MaxValue/1024m)return false;
   mib=(int)(size*1024m);
   return true;
  }
  public static long RecoveryFootprint(long ceiling,long visible,long detail) {
   if(detail>0)return detail;
   return ceiling==long.MaxValue?Math.Max(64L<<20,visible):ceiling;
  }
  public static int ScreenTarget(int mode,int predicted,int limit) {
   if(limit<=0)return 0;
   if(mode==Economy)return 1;
   if(mode==Performance&&predicted>1&&predicted<limit)predicted++;
   return Math.Min(predicted,limit);
  }
  // Distances in viewport heights. A recent reversal is evidence that the
  // reader is comparing, so keep both sides warm. Not a pixel reservation.
  public static int HistoryScreens(int mode,int ahead,bool reviewing,bool idle,bool pressure) {
   if(pressure||mode==Economy)return 1;
   if(idle&&mode==Balanced)return 1;
   int trail=mode==Performance?Math.Max(4,ahead*2):Math.Max(2,ahead);
   return reviewing?trail*2:trail;
  }
  // Grace after leaving the active plan, in seconds. Pressure bypasses it.
  public static int HistorySeconds(int mode,bool active) {
   if(mode==Economy)return active?2:0;
   if(mode==Balanced)return active?12:2;
   return 60;
  }
  public static int NeighborLimit(int mode,int activity,int pressure,int requested) {
   if(activity==0||pressure>=2)return 0;
   if(pressure==1)return Math.Min(requested,4);
   if(activity==1)return Math.Min(requested,8);
   return mode==1?Math.Min(requested,12):requested;
  }
  public static int Workers(int mode,int activity,int pressure) {return activity==0||pressure>=2?0:mode!=1&&activity==2&&pressure==0?4:1;}
  public static int PdfPreloadCount(long cacheBudget,long frameBytes,int requested) {
   return (int)Math.Min(requested,cacheBudget/Math.Max(1,frameBytes));
  }
  public static long Headroom(long total,long available,long commit) {
   // Allow for another foreground workload without reserving tens of GiB on large hosts.
   long physicalReserve=Math.Min(2L<<30,Math.Max(768L<<20,total/10));
   long commitReserve=Math.Min(2L<<30,Math.Max(768L<<20,total/32));
   return Math.Min(available-physicalReserve,commit-commitReserve);
  }
  public static long Budget(long requested,long total,long available,long commit,long cached,int mode) {
   long cap=Math.Min(requested,cached+Headroom(total,available,commit));
   return Math.Max(64L<<20,cap);
  }
 }
}
