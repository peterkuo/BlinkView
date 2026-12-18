using System;
using System.Collections.Generic;

namespace BlinkView {
    // One owner serializes plan changes, dispatch and completion. The grant
    // comes from ResourcePolicy, net of other consumers, never per queue.
    sealed class DisplayBudget {
        internal sealed class Loan {
            public readonly DisplayTicket Ticket;
            public readonly long Estimate;
            internal Loan(DisplayTicket ticket,long estimate) { Ticket=ticket; Estimate=estimate; }
        }

        // One receipt per backing allocation, independent of subscribers.
        // The cache owns the pixels. It can detach retired receipts after the
        // owner finishes updating the budget, outside any loader lock.
        internal sealed class Block {
            public readonly DisplayKey Key;
            public readonly long Bytes;
            public bool Resident { get; internal set; }
            internal long Seen;
            internal int Rank,Distance;
            internal Block(DisplayKey key,long bytes) { Key=key; Bytes=bytes; Resident=true; }
        }

        const int Visible=0,Upcoming=1,Recent=2,Speculative=3;
        DisplayRing window;
        readonly Dictionary<DisplayTicket,Loan> active=new Dictionary<DisplayTicket,Loan>();
        readonly List<Block> ready=new List<Block>();
        readonly List<Block> victims=new List<Block>();
        // A whole run of speculative requests may be denied for the same
        // missing foreground work. Reuse that sum until ownership changes.
        DisplayPriority measuredPriority;
        long missing=-1;
        long clock;
        bool closed;
        public long Grant { get; private set; }
        public long Held { get; private set; }
        public long Pending { get; private set; }
        public long Used { get { return Held+Pending; } }
        public DisplayPlan Plan { get { return closed?null:window.Plan; } }
        public DisplayBudget(long generation) { window=new DisplayRing(generation); }

        public static long BgraBytes(DisplayKey key) {
            long pixels=(long)key.PixelWidth*key.PixelHeight;
            return pixels>long.MaxValue/4?long.MaxValue:pixels*4;
        }
        public DisplayDelta Advance(DisplayPlan next) {
            if(closed)throw new ObjectDisposedException("DisplayBudget");
            long previous=Plan.Generation;
            var delta=window.Advance(next);
            missing=-1;
            if(previous!=next.Generation)Clear();
            Reclassify();
            Trim();
            return delta;
        }
        public void SetGrant(long bytes) {
            if(bytes<0)throw new ArgumentOutOfRangeException("bytes");
            if(closed)throw new ObjectDisposedException("DisplayBudget");
            Grant=bytes;
            Trim();
        }
        public DisplayTicket Acquire(DisplayKey key) { return closed?null:window.Acquire(key); }
        public Block Find(DisplayKey key) {
            foreach(var block in ready)if(block.Key.Covers(key))return block;
            return null;
        }
        // Return all usable pieces, including those after a gap. Draw in
        // this order (coarser before finer). No borrowed slot indices.
        public void Collect(DisplayKey target,List<Block> output) {
            output.Clear();
            foreach(var b in ready)
                if(!b.Key.UsableCore(target,null).IsEmpty)output.Add(b);
            output.Sort(ByResolution);
        }
        static int ByResolution(Block a,Block b) {
            return ((long)a.Key.RasterWidth*a.Key.RasterHeight).CompareTo((long)b.Key.RasterWidth*b.Key.RasterHeight);
        }
        // Only a real paint marks an item as read. A completion by itself
        // does not make prefetch history more valuable than a recent page.
        public void Painted(Block block) {
            if(block==null || !ready.Contains(block))throw new ArgumentException("Unowned block");
            block.Seen=++clock;
            block.Rank=Math.Min(block.Rank,Recent);
        }

        int Distance(int at) {
            int nearest=int.MaxValue;
            for(int i=0;i<Plan.Count;i++)if(Plan[i].Visible)nearest=Math.Min(nearest,Math.Abs(at-i));
            // An all-prefetch plan has no visible anchor. Keep its entries
            // ahead of unread content outside the plan (int.MaxValue).
            return nearest==int.MaxValue?Plan.Count:nearest;
        }
        void Reclassify(DisplayKey changed=null) {
            foreach(var block in ready) {
                if(changed!=null && !block.Key.OverlapsGrid(changed))continue;
                block.Rank=block.Seen==0?Speculative:Recent;
                block.Distance=int.MaxValue;
                for(int i=0;i<Plan.Count;i++) {
                    var d=Plan[i];
                    if(d.Visible) {
                        // Retain partial cores, including ones whose original
                        // ticket left the ring. A zoomed photo may still need
                        // its fitted version until the full raster is ready.
                        if(!block.Key.OverlapsGrid(d.Key))continue;
                        var replacement=Find(d.Key);
                        if(replacement!=null && replacement!=block &&
                            replacement.Key.RasterWidth>=block.Key.RasterWidth &&
                            replacement.Key.RasterHeight>=block.Key.RasterHeight)continue;
                        block.Rank=Visible;
                        break;
                    }
                    if(!block.Key.Covers(d.Key))continue;
                    if(d.Priority==DisplayPriority.UpcomingBase)block.Rank=Upcoming;
                    block.Distance=Math.Min(block.Distance,Distance(i));
                }
            }
        }

        static int WorstFirst(Block a,Block b) {
            int cmp=b.Rank.CompareTo(a.Rank);
            if(cmp==0)cmp=a.Seen.CompareTo(b.Seen);
            return cmp!=0?cmp:b.Distance.CompareTo(a.Distance);
        }
        void Retire(Block block) {
            missing=-1;
            block.Resident=false;
            Held-=block.Bytes;
            ready.Remove(block);
        }
        void Clear() {
            foreach(var b in ready)b.Resident=false;
            ready.Clear();
            Held=0;
        }
        // Do not evict a single useful page for a request that cannot fit.
        // On a falling grant retain visible cores and charge running work
        // until its acknowledgement, even when temporarily over the grant.
        bool MakeRoom(long limit,int rank,int distance,bool trim) {
            if(Used<=limit)return true;
            long available=0;
            foreach(var block in ready) {
                if(block.Rank==Visible)continue;
                if(!trim && (block.Rank<rank || (block.Rank==rank &&
                    (rank!=Speculative || block.Distance<=distance))))continue;
                victims.Add(block);
                available+=block.Bytes;
            }
            bool fits=Used-available<=limit;
            if(trim || fits) {
                victims.Sort(WorstFirst);
                foreach(var b in victims) {
                    if(Used<=limit)break;
                    Retire(b);
                }
            }
            victims.Clear();
            return fits;
        }
        void Trim() { MakeRoom(Grant,0,0,true); }

        // Protect higher priorities even before those jobs are dispatched.
        // Missing work leaves headroom, it is not charged as an allocation.
        long MissingBefore(DisplayPriority priority) {
            if(priority==DisplayPriority.VisibleBase)return 0;
            if(missing>=0 && priority==measuredPriority)return missing;
            measuredPriority=priority;
            missing=0;
            for(int i=0;i<Plan.Count;i++) {
                var d=Plan[i];
                if(d.Priority>=priority || Find(d.Key)!=null || active.ContainsKey(Acquire(d.Key)))continue;
                long cost=BgraBytes(d.Key);
                missing+=Math.Min(cost,long.MaxValue-missing);
            }
            return missing;
        }
        bool Admit(DisplayTicket ticket,long bytes) {
            int at=Plan.IndexOf(ticket.Requested);
            var priority=Plan[at].Priority;
            if(bytes>Grant)return false;
            long limit=Grant-bytes;
            long required=MissingBefore(priority);
            if(required>limit)return false;
            limit-=required;
            if(Used<=limit)return true;
            int rank=Plan[at].Visible?Visible:priority==DisplayPriority.UpcomingBase?Upcoming:Speculative;
            return MakeRoom(limit,rank,rank==Speculative?Distance(at):0,false);
        }

        // Call only at actual dispatch. An interrupted worker keeps its loan
        // until Finish, even after an A -> B -> A jump, source change or close.
        public Loan Begin(DisplayTicket ticket,long estimate) {
            if(estimate<=0)throw new ArgumentOutOfRangeException("estimate");
            if(ticket==null || Acquire(ticket.Requested)!=ticket || active.ContainsKey(ticket) ||
                Find(ticket.Requested)!=null || !Admit(ticket,estimate))return null;
            var loan=new Loan(ticket,estimate);
            active.Add(ticket,loan);
            missing=-1;
            Pending+=estimate;
            return loan;
        }
        public Block Finish(Loan loan,DisplayKey actual=null,long bytes=0) {
            Loan owner;
            if(loan==null || !active.TryGetValue(loan.Ticket,out owner) || owner!=loan)return null;
            active.Remove(loan.Ticket);
            missing=-1;
            Pending-=loan.Estimate;
            if(closed || bytes<=0 || !window.TryPublish(loan.Ticket,actual))return null;
            var existing=Find(loan.Ticket.Requested);
            if(existing!=null)return existing;
            if(!Admit(loan.Ticket,bytes))return null;
            var block=new Block(actual,bytes);
            ready.Insert(0,block);
            missing=-1;
            Held+=bytes;
            Reclassify(actual);
            return block;
        }

        public void Close() {
            if(closed)return;
            closed=true;
            window=null;
            Clear();
            Grant=0;
        }
    }
}
