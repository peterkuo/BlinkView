using System;

namespace BlinkView {
    // One owner (Loader.gate), one source and one comparable class of work.
    // Only count completions in intervals with all admitted slots occupied.
    // No pixel ownership, I/O, waiting, queue access or thread creation here.
    sealed class DecodeConcurrency {
        readonly int initial;
        int stable, probe, uncertain, generation;
        double rate, cooldown, last, fullSince=-1, elapsed;
        int samples,slow;
        internal void Constrain(int ceiling) {
            if(ceiling<1||Target<=ceiling)return;
            stable=Math.Min(stable,ceiling);
            rate=0;slow=0;probe=uncertain=0;ClearSample();
        }
        internal int Target {get {return probe>0?probe:stable;}}
        internal double Rate {get {return rate;}}
        internal DecodeConcurrency(int start) {
            initial=stable=Math.Max(1,start);
        }
        void ClearSample() {
            generation++; samples=0;elapsed=0;fullSince=-1;
        }
        // Engine comparison is not evidence for or against a worker count.
        internal void DiscardInterval() {ClearSample();}
        // A canceled cohort cannot confirm a trial, nor can its late completions.
        internal void Interrupt(double now,bool pressure) {
            ClearSample();probe=uncertain=0;
            if(pressure) {
                stable=1;rate=0;slow=0;cooldown=now+2;
            }
        }
        internal int Admit(double now,int busy) {
            if(now-last>=60) {
                Interrupt(now,false);stable=initial;rate=0;cooldown=0;
            } else if(now-last>=10) {
                Interrupt(now,false);rate=0;
            } else if(now-last>=1) {
                // A pause ends this timing interval. Retain the learned target.
                Interrupt(now,false);
            }
            last=now;
            if(busy==Target)fullSince=now;
            return generation;
        }
        internal void Finish(double now,int ticket,int busy,bool good,bool backlog,int ceiling,int mode,
                             bool shortBatch=false,bool aggressive=false) {
            if(ticket!=generation) {
                // A previous cohort may have occupied some of the slots.
                fullSince=-1;elapsed=0;samples=0;return;
            }
            last=now;
            double start=fullSince;
            fullSince=-1;
            if(!good) {Interrupt(now,false);return;}
            if(start<0||busy!=Target||now<=start)return;
            elapsed+=now-start;samples++;
            // Fast thumbnails may drain the entire visible queue in under
            // 200 ms. Sample at least one wave of saturated completions.
            int minimum=shortBatch?Math.Max(3,Target):Math.Max(4,(mode==1?3:2)*Target);
            double interval=shortBatch?(aggressive?0.016:0.040):0.20;
            if(samples<minimum||elapsed<interval||uncertain!=0&&samples<2*minimum)return;
            Observe(now,samples,elapsed,backlog,ceiling,mode,aggressive);
        }
        // The replay harness supplies the same measurements for fixed workers.
        internal void Observe(double now,int accepted,double seconds,bool backlog,int ceiling,int mode,bool aggressive=false) {
            if(accepted<=0||seconds<=0)return;
            double throughput=accepted/seconds;
            bool improved=false;
            last=now;
            if(probe!=0) {
                double gain=throughput/rate-1;
                if(gain>0.08) {
                    stable=probe;rate=throughput;improved=true;
                } else if(gain>=0.03 && uncertain++==0) {
                    // Extend the same trial. Finish() keeps both intervals.
                    return;
                } else {
                    cooldown=now+10;
                }
                probe=uncertain=0;
            } else {
                // Require two saturated intervals before stepping down after
                // an external load change. Overlapping input still wins at once.
                slow=rate>0&&throughput<0.75*rate?slow+1:0;
                if(slow>=2&&stable>1) {
                    stable--;rate=0;slow=0;cooldown=now+2;
                } else if(slow==0)rate=rate==0?throughput:0.7*throughput+0.3*rate;
                else backlog=false;
            }
            if(backlog && now>=cooldown && stable<ceiling) {
                // Requiring 8% per single slot makes even ideal linear scaling
                // fail beyond 12 slots. After a successful probe under sustained
                // demand compare a wider interval. Each admission is still gated.
                int step=aggressive&&mode==2?(int)Math.Ceiling(stable*0.35):
                    improved&&mode!=1?(int)Math.Ceiling(stable*0.20):1;
                probe=Math.Min(ceiling,stable+step);
            }
            if(mode==1 && probe>0 && accepted<3*stable)probe=0;
            ClearSample();
        }
    }
    // Forecast the high-water mark for ONE similar in-flight decode. These
    // are transient CPU bytes, not retained pixels or device allocations.
    // Reuse the current headroom measurement; do not charge the cache again.
    sealed class DecodeFootprint {
        long recent;
        internal void SeedFromFileBytes(long fileBytes) {
            if(recent>0||fileBytes<=12L*1024*1024)return;
            // Large compressed images (e.g. 40-60 MB 100MP progressive JPEGs) allocate
            // ~1.0-1.6 GiB transiently on CPU WIC before the first decode finishes.
            recent=fileBytes>long.MaxValue/24?long.MaxValue:fileBytes*24L;
        }
        internal void Record(int width,int height,long input,bool gpu) {
            if(width<=0||height<=0)return;
            // CPU: allow for progressive coefficients, intermediate and output.
            // GPU workspace is checked separately by GpuJpeg on the device.
            long pixels=(long)width*height;
            long bytesPerPixel=gpu?4:(pixels>24000000L&&input>8L*1024*1024?16:12);
            long cost=pixels>(long.MaxValue-Math.Max(0,input))/bytesPerPixel?long.MaxValue:
                Math.Max(0,input)+pixels*bytesPerPixel;
            recent=Math.Max(cost,recent-recent/4);
        }
        internal int Capacity(long available,long reserved,long minimum,int processors) {
            long bytes=Math.Max(recent,minimum);
            if(bytes<=0||available<=reserved||processors<1)return 0;
            return (int)Math.Min(processors,(available-reserved)/bytes);
        }
    }
}
