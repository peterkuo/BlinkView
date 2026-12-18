using System;
using System.Collections.Generic;

namespace BlinkView {
    // One reader per source. Owner supplies one outcome per demand and one
    // exposure interval per screen. No per-request history is kept after release.
    // Pure policy: no decoding, filesystem access, reservation or cache ownership.
    static class ReadingDecision {
        public static bool CanSpeculate(int mode,double probability,bool active,bool pressured,int workers,long spare,long bytes) {
            if(!active||pressured||workers<2||bytes<0||bytes>spare)return false;
            return probability>=(mode==1?0.8:mode==2?0.15:0.45);
        }
        public static double Value(double probability,double remainingMs,long bytes,long spare,long untilMs) {
            if(remainingMs<=0||probability<=0)return 0;
            double delay=Math.Max(0,untilMs-remainingMs);
            // Expected waiting saved; prefer work due soon and inexpensive
            // to store. Only compare optional jobs within a priority class.
            return probability*remainingMs/(1+delay/remainingMs)/(1+bytes/(double)Math.Max(1,spare));
        }
        public static int Pick(ReadingInput snapshot,ReadingCandidate[] candidates,long now,long spare,int mode,int workers,bool pressure,bool active) {
            int best=-1;double high=-1;
            for(int i=0;i<candidates.Length;i++) {
                var item=candidates[i];
                if(item.Session!=snapshot.Session||item.Sequence!=snapshot.Sequence)continue;
                if(item.Demand.Priority==DisplayPriority.Ahead&&
                    !CanSpeculate(mode,item.Probability,active,pressure,workers,spare,item.Bytes))continue;
                double value=Value(item.Probability,item.RemainingMs,item.Bytes,spare,item.DueMs-now);
                if(best<0||item.Demand.Priority<candidates[best].Demand.Priority||
                   (item.Demand.Priority==candidates[best].Demand.Priority&&value>high)) {
                    best=i;high=value;
                }
            }
            return best;
        }
        public static int ReclaimOrder(bool obsolete,bool pinned,bool used,bool redundant,bool nearby) {
            if(pinned)return Int32.MaxValue;
            if(obsolete)return 0;
            if(!used&&!nearby)return 1;
            if(redundant)return 2;
            return nearby?4:3;
        }
        public static bool Comparing(ReadingForecast forecast) {
            return forecast.Active&&forecast.Comparing&&forecast.Reverse>forecast.Forward;
        }
    }
    // Single-page books use pages per second. The public preferences are
    // ceilings. This predictor never reserves slots or evicts a viewed page.
    sealed class BookPace {
        readonly ReadingPredictor reader=new ReadingPredictor();
        long serial;
        int position;
        object owner;
        double preparation;
        public static bool Matches(string source,string item) {
            if(String.IsNullOrEmpty(source)||item==null||item.Length<=source.Length||
               item[source.Length]!='\\'||!item.StartsWith(source,StringComparison.OrdinalIgnoreCase))return false;
            return BookFormats.IsImageBook(source)||TiffBook.IsTiff(source);
        }
        public void Reset() {reader.Reset();owner=null;preparation=0;}
        public void Window(object source,int index,long now,double costMs,int mode,ref int ahead,ref int behind) {
            bool opened=source!=owner||owner==null;
            int delta=opened?0:index-position;
            if(opened||Math.Abs(delta)>1)Reset();
            else if(delta!=0)preparation=Math.Max(preparation*0.85,costMs/1000);
            owner=source;position=index;
            var action=opened?ReadingAction.Open:delta==0?ReadingAction.Pause:
                Math.Abs(delta)==1?ReadingAction.Turn:ReadingAction.Jump;
            var f=reader.Observe(new ReadingInput(1,++serial,now,ReadingView.Book,action,index,delta));
            // Cover the imminent turn plus one second of motion and the time
            // to read/decode its successor. Retain a larger lead for slow books.
            double rate=f.Direction==0?3:Math.Max(1,f.Speed);
            double horizon=mode==1?0.5:mode==2?2:1;
            double demand=1+Math.Max(f.Burst,rate*(horizon+preparation));
            double back=f.Direction==0?1:ReadingDecision.Comparing(f)?demand:1+demand*f.Reverse;
            ahead=(int)Math.Min(ahead,Math.Ceiling(demand));
            behind=(int)Math.Min(behind,Math.Ceiling(back));
        }
    }
    sealed class ReadingLedger {
        sealed class Job {
            public long Began, Last, Bytes, Cost;
            public bool Delivered, Evicted, Ready, Cancelled;
        }
        readonly Dictionary<long,Job> jobs=new Dictionary<long,Job>();
        readonly long session;
        long blurEnd;
        public readonly long[] Counts=new long[4];
        public long Painted,Unpainted,FirstSoft,LeftSoft,BlurMs,RetiredBytes,UnusedBytes,UsedBytes,UnusedMs,CancelMs;
        public int Pending {get{return jobs.Count;}}
        public ReadingLedger(long session) {this.session=session;}
        public void Demand(DemandOutcome outcome) {
            if(outcome.Input.Session!=session)return;
            Counts[(int)outcome.Ready]++;
            if(outcome.Painted.HasValue)Painted++;else Unpainted++;
        }
        // Ordered by start. Overlapping visible bands only count once.
        public void Exposure(long start,long? clear,long end) {
            if(end<start||clear<start||clear>end)throw new ArgumentException("interval");
            if(clear==start)return;
            FirstSoft++;if(clear==null)LeftSoft++;
            long stop=clear??end;
            BlurMs+=Math.Max(0,stop-Math.Max(blurEnd,start));blurEnd=Math.Max(blurEnd,stop);
        }
        public bool Observe(WorkSample e) {
            if(e.Session!=session)return false;
            Job j;
            if(!jobs.TryGetValue(e.Ticket,out j)) {
                if(e.Stage!=ReadingStage.Queued)return false;
                jobs.Add(e.Ticket,new Job {Began=-1,Last=e.Ms});return true;
            }
            if(e.Ms<j.Last||e.Stage==ReadingStage.Queued)return false;
            if(e.Stage==ReadingStage.Released) {
                if(!j.Evicted&&!j.Cancelled)return false;
                if(j.Evicted)RetiredBytes-=j.Bytes;
                jobs.Remove(e.Ticket);return true;
            }
            if(j.Evicted||j.Cancelled)return false;
            switch(e.Stage) {
                case ReadingStage.Read:case ReadingStage.Decode:case ReadingStage.Transform:
                    if(j.Ready)return false;
                    if(j.Began<0)j.Began=e.Ms;
                    break;
                case ReadingStage.Ready:
                    if(j.Ready)return false;
                    j.Ready=true;j.Bytes=e.Bytes;j.Cost=j.Began<0?0:e.Ms-j.Began;
                    break;
                case ReadingStage.Delivered:
                    if(!j.Ready)return false;
                    j.Delivered=true;break;
                case ReadingStage.Cancelled:
                    if(j.Ready)return false;
                    j.Cancelled=true;if(j.Began>=0)CancelMs+=e.Ms-j.Began;break;
                case ReadingStage.Evicted:
                    if(!j.Ready)return false;
                    j.Evicted=true;RetiredBytes+=j.Bytes;
                    if(j.Delivered)UsedBytes+=j.Bytes;
                    else {UnusedBytes+=j.Bytes;UnusedMs+=j.Cost;}
                    break;
                default:return false;
            }
            j.Last=e.Ms;return true;
        }
    }
    // A recommendation is valid for one view snapshot. A decoder can be
    // reused across snapshots only by the existing scheduler/DisplayTicket.
    struct ReadingCandidate {
        public readonly DisplayDemand Demand;
        public readonly long Session, Sequence, DueMs, Bytes;
        public readonly double Probability, RemainingMs;
        public ReadingCandidate(ReadingInput input,DisplayDemand demand,long dueMs,long bytes,double probability,double remainingMs) {
            if(demand==null)throw new ArgumentNullException("demand");
            if(dueMs<0||bytes<0||!(probability>=0&&probability<=1)||!(remainingMs>=0)||Double.IsInfinity(remainingMs))
                throw new ArgumentOutOfRangeException("estimate");
            Demand=demand; Session=input.Session; Sequence=input.Sequence;
            DueMs=dueMs; Bytes=bytes; Probability=probability; RemainingMs=remainingMs;
        }
        public bool Current(ReadingInput input,DisplayDemand live) {
            return Session==input.Session && Sequence==input.Sequence && live!=null &&
                Demand.Navigation==live.Navigation && Demand.Priority==live.Priority && Demand.Key.Equals(live.Key);
        }
    }

    enum ReadingStage { Queued, Read, Decode, Transform, Ready, Delivered, Cancelled, Evicted, Released }
    struct WorkSample {
        public readonly long Session, Ticket, Ms, Bytes;
        public readonly ReadingStage Stage;
        public WorkSample(long session,long ticket,long ms,ReadingStage stage,long bytes=0) {
            if(ms<0||bytes<0)throw new ArgumentOutOfRangeException("sample");
            Session=session; Ticket=ticket; Ms=ms; Stage=stage; Bytes=bytes;
        }
    }
    struct DemandOutcome {
        public readonly ReadingInput Input;
        public readonly Readiness Ready;
        // A missing timestamp must survive aggregation as unknown.
        public readonly long? Painted, Clear, Left;
        public DemandOutcome(ReadingInput input,Readiness ready,long? painted,long? clear,long? left) {
            if(painted<input.Ms || (clear.HasValue&&!painted.HasValue) || clear<painted || left<(clear??painted??input.Ms))
                throw new ArgumentException("non-monotonic feedback");
            Input=input; Ready=ready; Painted=painted; Clear=clear; Left=left;
        }
    }
}
