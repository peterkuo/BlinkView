using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Windows;

namespace BlinkView {
    // Per viewer. The plan is the queue; no duplicate task or thread pool.
    // Workers claim a job, leave the gate for I/O and decode, and report
    // completion even if the last subscriber left while they were busy.
    sealed class DisplayScheduler {
        internal sealed class Work {
            internal readonly DisplayBudget.Loan Loan;
            internal readonly DisplayTicket Ticket;
            public DisplayKey Key { get { return Ticket.Requested; } }
            public volatile DisplayPriority Priority;
            public volatile bool Cancelled;
            internal bool Decoding;
            internal Work(DisplayTicket ticket,DisplayBudget.Loan loan,DisplayPriority priority) {
                Ticket=ticket; Loan=loan; Priority=priority;
            }
        }

        // A result notification is not permission to draw. On the UI owner,
        // check it against the current view immediately before composition.
        internal sealed class Result {
            internal readonly DisplayTicket Ticket;
            public readonly DisplayBudget.Block Block;
            internal Result(DisplayTicket ticket,DisplayBudget.Block block) {
                Ticket=ticket; Block=block;
            }
        }

        readonly object gate=new object();
        readonly DisplayBudget budget;
        // Whole-file decodes already use Loader.activeEstimate and LruCache.
        // Dispatch tickets only. No second pixel ledger or resident set.
        readonly DisplayRing catalog;
        DisplayTicket Acquire(DisplayKey key) {
            return catalog!=null?catalog.Acquire(key):budget.Acquire(key);
        }
        readonly Dictionary<DisplayTicket,Work> active=new Dictionary<DisplayTicket,Work>();
        readonly Dictionary<DisplayTicket,Work> failed=new Dictionary<DisplayTicket,Work>();
        int[] order;
        int cursor;
        bool closed;
        long waitTicks,maxWaitTicks;
        public long WaitTicks { get { return Interlocked.Read(ref waitTicks); } }
        public long MaxWaitTicks { get { return Interlocked.Read(ref maxWaitTicks); } }
        public long Pending { get { lock(gate)return budget==null?0:budget.Pending; } }
        public long Held { get { lock(gate)return budget==null?0:budget.Held; } }
        public int Running { get { lock(gate)return active.Count; } }

        // No call to worker code, the OS memory sampler or the UI in here.
        struct Guard : IDisposable {
            readonly object sync;
            public Guard(DisplayScheduler queue) {
                sync=queue.gate;
                if(Monitor.TryEnter(sync))return;
                long start=Stopwatch.GetTimestamp();
                Monitor.Enter(sync);
                long ticks=Stopwatch.GetTimestamp()-start;
                queue.waitTicks+=ticks;
                queue.maxWaitTicks=Math.Max(queue.maxWaitTicks,ticks);
            }
            public void Dispose() { Monitor.Exit(sync); }
        }

        public DisplayScheduler(long generation,long grant) {
            budget=new DisplayBudget(generation);
            budget.SetGrant(grant);
            order=new int[0];
        }
        public DisplayScheduler(DisplayRing catalog) {
            if(catalog==null)throw new ArgumentNullException("catalog");
            this.catalog=catalog;
            order=new int[0];
        }
        public void SetGrant(long bytes) {
            if(catalog!=null)throw new InvalidOperationException("Loader owns the catalog budget");
            using(new Guard(this)) {
                if(!closed) {
                    budget.SetGrant(bytes);
                    cursor=0;
                }
            }
        }

        public void Advance(DisplayPlan next) {
            if(next==null)throw new ArgumentNullException("next");
            // Preserve the plan's spatial order for the ring and eviction.
            var sorted=new int[next.Count];
            bool ordered=true;
            for(int i=0;i<sorted.Length;i++) {
                sorted[i]=i;
                if((next[i].Key.DecodeEdge>=0)!=(catalog!=null))throw new ArgumentException("Wrong dispatch key type","next");
                if(i>0 && next[i-1].CompareUrgency(next[i])>0)ordered=false;
            }
            if(!ordered)Array.Sort(sorted,delegate(int a,int b) {
                int c=next[a].CompareUrgency(next[b]);
                return c!=0?c:a.CompareTo(b);
            });
            using(new Guard(this)) {
                if(closed)throw new ObjectDisposedException("DisplayScheduler");
                if(catalog!=null)catalog.Advance(next);
                else budget.Advance(next);
                order=sorted;
                cursor=0;
                failed.Clear();
                foreach(var pair in active) {
                    if(pair.Value.Cancelled)continue;
                    int i=next.IndexOf(pair.Key.Requested);
                    if(i<0 || Acquire(pair.Key.Requested)!=pair.Key)pair.Value.Cancelled=true;
                    else pair.Value.Priority=next[i].Priority;
                }
            }
        }

        // PDF base and grid workers already select the page under Loader.gate.
        // Claim that exact ticket, never the next neighbour in priority order.
        public Work ClaimBase(DisplayKey key) {
            return ClaimExact(key,DisplayPriority.VisibleBase);
        }
        // A grid focus can revisit a skipped candidate after Take reached
        // the end. Keep the same ticket so Advance can promote it on Z.
        public Work ClaimAhead(DisplayKey key) {
            return ClaimExact(key,DisplayPriority.Ahead);
        }
        Work ClaimExact(DisplayKey key,DisplayPriority priority) {
            if(catalog==null)throw new InvalidOperationException("Catalog scheduler required");
            using(new Guard(this)) {
                if(closed)return null;
                int at=catalog.Plan==null?-1:catalog.Plan.IndexOf(key);
                if(at<0||catalog.Plan[at].Priority!=priority)return null;
                var ticket=Acquire(key);
                if(ticket==null || active.ContainsKey(ticket))return null;
                var work=new Work(ticket,null,priority);
                active.Add(ticket,work);
                return work;
            }
        }

        // Move a still queued detail to the head of its own priority only.
        // Leave the ring, running claims, cursor and the display plan intact.
        public bool PreferAhead(DisplayKey key) {
            if(catalog==null)return false;
            using(new Guard(this)) {
                if(closed||catalog.Plan==null)return false;
                int index=catalog.Plan.IndexOf(key);
                if(index<0||catalog.Plan[index].Priority!=DisplayPriority.Ahead)return false;
                int at=Array.IndexOf(order,index,cursor);
                if(at<0)return false;
                int first=at;
                while(first>cursor&&catalog.Plan[order[first-1]].Priority==DisplayPriority.Ahead)first--;
                if(first<at) {
                    Array.Copy(order,first,order,first+1,at-first);
                    order[first]=index;
                }
                return true;
            }
        }

        // Capacity and background pacing come from the caller. A foreground
        // worker never claims speculative work when background is disabled.
        public Work Take(bool allowBackground,bool skipVisible=false) {
            bool deferred;
            return TakeCore(allowBackground,skipVisible,null,out deferred);
        }
        // Caller holds the Loader gate. Leave ineligible jobs in their
        // original order: a busy JPEG decoder must not block a later PNG.
        public Work TakeAvailable(Predicate<DisplayKey> allowed,out bool deferred) {
            if(catalog==null)throw new InvalidOperationException("Catalog only");
            return TakeCore(true,true,allowed,out deferred);
        }
        Work TakeCore(bool allowBackground,bool skipVisible,Predicate<DisplayKey> allowed,out bool deferred) {
            deferred=false;
            using(new Guard(this)) {
                if(closed)return null;
                for(int at=cursor;at<order.Length;at++) {
                    var d=(catalog!=null?catalog.Plan:budget.Plan)[order[at]];
                    if(!allowBackground && !d.Visible)break;
                    // Visible cells are served through ClaimBase, even when
                    // the background cursor has already moved past them.
                    if(skipVisible&&d.Visible) {if(cursor==at)cursor++;continue;}
                    var ticket=Acquire(d.Key);
                    if(active.ContainsKey(ticket) || failed.ContainsKey(ticket)) {
                        if(cursor==at)cursor++;
                        continue;
                    }
                    if(allowed!=null&&!allowed(d.Key)) {deferred=true;continue;}
                    var loan=catalog!=null?null:budget.Begin(ticket,DisplayBudget.BgraBytes(d.Key));
                    if(catalog==null && loan==null) {
                        // Skip a resident prefix. Revisit a blocked job as
                        // soon as a worker frees space, before lower ranks.
                        if(cursor==at && budget.Find(d.Key)!=null)cursor++;
                        continue;
                    }
                    if(deferred) {
                        // Consume this one ticket. Finishing it must not make
                        // it available again while the earlier job is blocked.
                        int taken=order[at];
                        Array.Copy(order,cursor,order,cursor+1,at-cursor);
                        order[cursor++]=taken;
                    } else if(cursor==at)cursor++;
                    var work=new Work(ticket,loan,d.Priority);
                    active.Add(ticket,work);
                    return work;
                }
                return null;
            }
        }

        bool Owns(Work work) {
            Work current;
            return work!=null && active.TryGetValue(work.Ticket,out current) && current==work;
        }

        // Loader holds its gate across this acknowledgement and LRU publication.
        // A skipped or failed decode simply retires until the next navigation.
        public bool FinishDecode(Work work) {
            using(new Guard(this)) {
                if(catalog==null || !Owns(work))return false;
                active.Remove(work.Ticket);
                return work.Decoding && !work.Cancelled && Acquire(work.Key)==work.Ticket;
            }
        }

        // Checkpoint between read and decode. A false result still needs
        // Finish from the worker's finally path, to acknowledge release.
        public bool BeginDecode(Work work) {
            using(new Guard(this)) {
                if(!Owns(work) || work.Cancelled || work.Decoding)return false;
                work.Decoding=true;
                return true;
            }
        }

        public Result Finish(Work work,DisplayKey actual=null,long bytes=0) {
            using(new Guard(this)) {
                if(catalog!=null || !Owns(work))return null;
                var ticket=work.Ticket;
                active.Remove(ticket);
                if(work.Cancelled || !work.Decoding)actual=null;
                var block=budget.Finish(work.Loan,actual,bytes);
                if(block==null || block.Bytes!=work.Loan.Estimate)cursor=0;
                if(block==null) {
                    // Do not spin on corrupt input or underestimated output.
                    if(!work.Cancelled)failed.Add(ticket,work);
                    return null;
                }
                return new Result(ticket,block);
            }
        }
        public bool Retry(Work work) {
            using(new Guard(this)) {
                Work last;
                if(work==null || !failed.TryGetValue(work.Ticket,out last) || last!=work)return false;
                cursor=0;
                return failed.Remove(work.Ticket);
            }
        }

        // Also obtain a fresh notification for a cache hit. Do not allow a
        // previous notification to become valid again after A -> B -> A.
        public Result Cached(DisplayKey key) {
            using(new Guard(this)) {
                if(catalog!=null)return null;
                var ticket=budget.Acquire(key);
                if(ticket==null)return null;
                var block=budget.Find(key);
                return block==null?null:new Result(ticket,block);
            }
        }
        public DisplayCoverage ForDisplay(Result result,DisplayKey target,DisplayKey displayed,out Int32Rect use) {
            use=Int32Rect.Empty;
            using(new Guard(this)) {
                if(catalog!=null || closed || result==null || !result.Block.Resident)return DisplayCoverage.None;
                int i=budget.Plan.IndexOf(target);
                if(i<0)return DisplayCoverage.None;
                var ticket=result.Ticket;
                var coverage=ticket.ForDisplay(budget.Acquire(ticket.Requested),result.Block.Key,
                    budget.Plan.Navigation,budget.Plan[i],displayed,out use);
                if(coverage==DisplayCoverage.Partial && budget.Find(target)!=null) {
                    use=Int32Rect.Empty;
                    return DisplayCoverage.None;
                }
                return coverage;
            }
        }
        public void Painted(Result result) {
            using(new Guard(this)) {
                if(catalog==null && result!=null && result.Block.Resident && budget.Acquire(result.Ticket.Requested)==result.Ticket)
                    budget.Painted(result.Block);
            }
        }
        public void Close() {
            using(new Guard(this)) {
                if(closed)return;
                closed=true;
                foreach(var work in active.Values)work.Cancelled=true;
                order=null;
                failed.Clear();
                if(budget!=null)budget.Close();
            }
        }
    }
}
