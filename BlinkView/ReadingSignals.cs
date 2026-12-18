using System;
namespace BlinkView {
    // Eval-only observer. Outcome arrives before the next guess is generated.
    sealed class ReadingShadow {
        readonly ReadingPredictor predictor=new ReadingPredictor();
        int predicted,continuation;
        bool pending;
        long steps;
        public int Hits,Naive,Scored,Abstained;
        public void Step(long now,ReadingView view,int index,int delta) {
            if(pending) {
                Scored++;if(index==predicted)Hits++;if(index==continuation)Naive++;
            } else if(steps>0)Abstained++;
            var action=steps==0?ReadingAction.Open:Math.Abs(delta)==1?ReadingAction.Turn:ReadingAction.Jump;
            var f=predictor.Observe(new ReadingInput(1,steps++,now,view,action,index,delta));
            pending=f.Active&&f.Direction!=0;
            predicted=index+(f.Reverse>f.Forward?-1:1)*f.Direction;
            continuation=index+f.Direction;
        }
    }
    struct ReadingForecast {
        public readonly int Direction;
        public readonly double Forward, Reverse, Inspect, Burst, Speed;
        public readonly bool Comparing, Active;
        public ReadingForecast(int dir,double forward,double reverse,double inspect,double burst,double speed,bool comparing,bool active) {
            Direction=dir;Forward=forward;Reverse=reverse;Inspect=inspect;Burst=burst;Speed=speed;Comparing=comparing;Active=active;
        }
    }
    // One owner on the navigation thread. A source or view change forgets
    // transitions. No paths, pixels, wall-clock time or tasks in this object.
    sealed class ReadingPredictor {
        ReadingInput last;
        bool started,examined;
        int direction,alternations,prior=-1,position;
        long moved,entered;
        double same,reverse,inspected,skipped,velocity,run,burst,weight;
        public void Reset() {
            started=examined=false;direction=alternations=0;prior=-1;
            same=reverse=inspected=skipped=velocity=run=burst=weight=0;
        }
        public ReadingForecast Observe(ReadingInput e) {
            if(e.Action==ReadingAction.Close||e.Action==ReadingAction.Background) {Reset();return new ReadingForecast();}
            if(started&&last.Session==e.Session&&!e.After(last))return new ReadingForecast();
            if(!started||last.Session!=e.Session||last.View!=e.View||e.Action==ReadingAction.Open||
                e.Action==ReadingAction.Jump||e.Action==ReadingAction.Search||e.Action==ReadingAction.Drag) {
                Reset();started=true;last=e;position=e.Index;moved=entered=e.Ms;
                return Forecast(e.Ms);
            }
            double elapsed=(e.Ms-last.Ms)*0.001,medium=Math.Exp(-elapsed/10),slow=Math.Exp(-elapsed/60);
            same*=medium;reverse*=medium;inspected*=slow;skipped*=slow;weight*=slow;
            if(e.Action==ReadingAction.Zoom||e.Action==ReadingAction.Inspect)examined=true;
            if(e.Action==ReadingAction.Turn||e.Action==ReadingAction.Scroll||e.Action==ReadingAction.Focus) {
                int dir=Math.Sign(e.Distance);
                double dt=(e.Ms-moved)*0.001;
                bool gap=dt>1.25;
                if(dir!=0) {
                    if(gap||dir!=direction) {
                        if(gap&&run>=2) {
                            burst=(burst*weight+run)/(weight+1);weight+=1;
                        }
                        run=velocity=0;
                    }
                    if(direction!=0) {
                        if(dir==direction)same++;else reverse++;
                    }
                    if(e.Index!=position) {
                        if(examined)inspected++;else skipped++;
                        examined=false;entered=e.Ms;
                        alternations=!gap&&e.Index==prior&&dir!=direction?alternations+1:0;
                        prior=position;position=e.Index;
                    }
                    direction=dir;moved=e.Ms;
                    double distance=Math.Abs(e.Distance);
                    run+=distance;velocity=velocity*Math.Exp(-dt)+distance;
                }
            }
            last=e;
            return Forecast(e.Ms);
        }
        public ReadingForecast Forecast(long now) {
            if(!started||now<last.Ms)return new ReadingForecast();
            double idle=(now-moved)*0.001;
            double recency=Math.Exp(-(now-last.Ms)/10000.0);
            double confidence=Math.Exp(-idle/10);
            bool compare=alternations>=2&&idle<3;
            double p=(1+reverse*recency)/(2+(same+reverse)*recency);
            if(compare)p=Math.Max(p,0.85);
            double inspection=(1+inspected)/(3+inspected+skipped)*Math.Exp(-(now-entered)/60000.0);
            // Only completed bursts predict the next one. A lone flick cannot
            // bootstrap itself into indefinite deep prefetch during idle.
            double history=weight*Math.Exp(-(now-last.Ms)/60000.0);
            double lead=history<0.25?0:burst*history/(1+history)*confidence;
            return new ReadingForecast(direction,(1-p)*confidence,p*confidence,inspection,lead,velocity*Math.Exp(-idle),compare,true);
        }
    }
    enum ReadingView { Photo, Book, Grid, LongImage, PdfPage, PdfStrip }
    enum ReadingAction { Open, Turn, Scroll, Jump, Zoom, Fit, Focus, Inspect, Search, Drag, Pause, Background, Close }
    enum Readiness { Unknown, Ready, InFlight, Miss }
    struct ReadingInput {
        public readonly long Session, Sequence, Ms;
        public readonly ReadingView View;
        public readonly ReadingAction Action;
        public readonly int Index;
        public readonly double Distance, Scale;
        public ReadingInput(long session,long sequence,long ms,ReadingView view,ReadingAction action,int index,double distance=0,double scale=1) {
            if(ms<0||!(scale>0)||Double.IsInfinity(scale)||Double.IsNaN(distance)||Double.IsInfinity(distance))
                throw new ArgumentOutOfRangeException("sample");
            Session=session; Sequence=sequence; Ms=ms; View=view; Action=action; Index=index; Distance=distance; Scale=scale;
        }
        public bool After(ReadingInput previous) {
            return Session==previous.Session && Sequence>previous.Sequence && Ms>=previous.Ms;
        }
    }

}
