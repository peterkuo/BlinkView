using System;
using System.Collections.Generic;
using System.Windows;

namespace BlinkView {
    // One immutable input per navigation. Keep the caller's reading order,
    // merging identical work across cells/screens before sizing the window.
    sealed class DisplayPlan {
        readonly Dictionary<DisplayKey,int> positions;
        readonly DisplayDemand[] demands;
        readonly int[] subscribers;
        public readonly long Generation,Navigation;
        public int Count { get { return positions.Count; } }
        public DisplayDemand this[int index] {
            get {
                if(index<0 || index>=Count)throw new ArgumentOutOfRangeException("index");
                return demands[index];
            }
        }
        public int Subscribers(DisplayKey key) {
            int i=IndexOf(key);
            return i<0?0:subscribers[i];
        }
        public int IndexOf(DisplayKey key) {
            int index;
            return positions.TryGetValue(key,out index)?index:-1;
        }

        public DisplayPlan(long generation,long navigation,params DisplayDemand[] input) {
            if(input==null)throw new ArgumentNullException("input");
            Generation=generation; Navigation=navigation;
            positions=new Dictionary<DisplayKey,int>(input.Length);
            demands=new DisplayDemand[input.Length];
            subscribers=new int[input.Length];
            foreach(var d in input) {
                if(d==null || d.Navigation!=navigation || d.Key.Source.Generation!=generation)
                    throw new ArgumentException("Mixed source or navigation versions","input");
                int i;
                if(!positions.TryGetValue(d.Key,out i)) {
                    i=positions.Count;
                    positions.Add(d.Key,i);
                    demands[i]=d;
                } else if(d.CompareUrgency(demands[i])<0)demands[i]=d;
                subscribers[i]++;
            }
        }
    }

    enum DisplayChange : byte { Added, Kept, Promoted }

    // Changes follow the new reading order, exits the previous reading order.
    // Neither array aliases mutable window storage.
    sealed class DisplayDelta {
        public readonly DisplayChange[] Changes;
        public readonly DisplayTicket[] Exited;
        public DisplayDelta(DisplayChange[] changes,DisplayTicket[] exited) {
            Changes=changes; Exited=exited;
        }
    }

    // Single owner. Workers can hold an immutable plan and a ticket, never
    // a physical index. Revalidate on the owner before cache/UI delivery.
    abstract class DisplayWindow {
        public DisplayPlan Plan { get; protected set; }
        protected DisplayWindow(long generation) {
            Plan=new DisplayPlan(generation,-1);
        }
        public DisplayDelta Reset(long generation) {
            if(generation<=Plan.Generation)throw new ArgumentOutOfRangeException("generation");
            return Advance(new DisplayPlan(generation,-1));
        }
        public DisplayDelta Advance(DisplayPlan next) {
            if(next==null)throw new ArgumentNullException("next");
            if(next.Generation<Plan.Generation ||
                (next.Generation==Plan.Generation && next.Navigation<=Plan.Navigation))
                throw new InvalidOperationException("Stale display plan");
            var delta=Apply(next);
            Plan=next;
            return delta;
        }
        protected abstract DisplayDelta Apply(DisplayPlan next);
        protected abstract DisplayTicket TicketAt(int logical);

        public DisplayTicket Acquire(DisplayKey key) {
            int i=Plan.IndexOf(key);
            return i<0?null:TicketAt(i);
        }
        // This stage only tests eligibility. Pixel ownership belongs to the cache.
        public bool TryPublish(DisplayTicket ticket,DisplayKey actual) {
            return ticket!=null && ticket.CanComplete(Acquire(ticket.Requested),actual);
        }
        public DisplayCoverage ForDisplay(DisplayTicket ticket,DisplayKey actual,DisplayKey target,
            DisplayKey displayed,out Int32Rect use) {
            use=Int32Rect.Empty;
            int i=Plan.IndexOf(target);
            if(ticket==null || i<0)return DisplayCoverage.None;
            return ticket.ForDisplay(Acquire(ticket.Requested),actual,Plan.Navigation,Plan[i],displayed,out use);
        }
    }

    sealed class DisplayRing : DisplayWindow {
        DisplayTicket[] slots=new DisplayTicket[0];
        int head;
        // Exposed to the isolated checks to distinguish sliding from rebuilding.
        internal int Head { get { return head; } }
        internal int Capacity { get { return slots.Length; } }
        internal int LastWrites { get; private set; }

        public DisplayRing(long generation) : base(generation) {}
        static int Rotate(int index,int shift,int length) {
            int remaining=length-shift;
            return index<remaining ? shift+index : index-remaining;
        }
        protected override DisplayTicket TicketAt(int logical) { return slots[Rotate(logical,head,slots.Length)]; }

        protected override DisplayDelta Apply(DisplayPlan next) {
            int n=next.Count;
            var changes=new DisplayChange[n];
            int retained=0,shift=-1;
            bool rebuild=n!=slots.Length;
            for(int i=0;i<n;i++) {
                // After the first match, verify the expected neighbour before
                // hashing a path. A mismatch can be a new edge or a reorder.
                int old=!rebuild && shift>=0 ? Rotate(i,shift,n) : -1;
                if(old<0 || !Plan[old].Key.Equals(next[i].Key))old=Plan.IndexOf(next[i].Key);
                if(old<0)continue; // default is Added
                retained++;
                changes[i]=next[i].Priority<Plan[old].Priority?DisplayChange.Promoted:DisplayChange.Kept;
                // Every retained key must land on its own physical slot. This
                // handles both directions, wrapping and jumps of several items.
                if(!rebuild) {
                    int offset=old-i;
                    if(offset<0)offset+=n;
                    if(shift<0)shift=offset;
                    else if(shift!=offset)rebuild=true;
                }
            }
            var exited=new DisplayTicket[Plan.Count-retained];
            if(exited.Length!=0) {
                // In a rotation, the new additions map exactly to old exits.
                int at=0,reverse=shift>0?n-shift:0;
                for(int i=0;i<Plan.Count;i++) {
                    bool gone=rebuild ? next.IndexOf(Plan[i].Key)<0 : changes[Rotate(i,reverse,n)]==DisplayChange.Added;
                    if(gone)exited[at++]=TicketAt(i);
                }
            }

            if(rebuild) {
                var replacement=new DisplayTicket[n];
                for(int i=0;i<n;i++) {
                    var key=next[i].Key;
                    replacement[i]=changes[i]==DisplayChange.Added?new DisplayTicket(key):Acquire(key);
                }
                slots=replacement;
                head=0;
                LastWrites=n;
            } else {
                head=shift<0?0:Rotate(shift,head,n);
                // The new ticket reference is also the slot incarnation.
                // A late callback for A cannot match a newly issued A.
                for(int i=0;i<n;i++)
                    if(changes[i]==DisplayChange.Added)slots[Rotate(i,head,n)]=new DisplayTicket(next[i].Key);
                LastWrites=n-retained;
            }
            return new DisplayDelta(changes,exited);
        }
    }
}
