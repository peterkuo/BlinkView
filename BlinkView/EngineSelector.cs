using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace BlinkView {
    // Only the codec adapter knows which alternatives can produce this image.
    // Never hold this lock across a decode, driver query, or file access.
    sealed class EngineSelector {
        internal enum Engine { Cpu, Cuvid, D3d11va, Deflate, Wic }
        internal enum Format { Avif, Heic, Png, PngDense }
        internal static readonly EngineSelector Local=new EngineSelector(true);
        internal static int Bit(Engine e) {return 1<<(int)e;}
        internal static int Group(Format format,long source,long output,bool grid) {
            int size=source<=4000000?0:source<=16000000?1:source<=40000000?2:3;
            int target=output==source?3:output<=1000000?0:output<=4000000?1:2;
            return (int)format*32+(grid?16:0)+size*4+target;
        }

        sealed class Sample {
            internal double Cost;
            internal int Count,RetryAt;
        }
        sealed class Bucket {
            internal readonly Sample[] Data={new Sample(),new Sample(),new Sample(),new Sample(),new Sample()};
            internal int Requests,NextProbe,Cursor;
            internal Engine Preferred;
            internal bool Probing;
        }
        internal sealed class Choice {
            internal int Key;
            internal Engine First;
            internal bool Probe;
        }
        readonly object sync=new object();
        readonly Dictionary<int,Bucket> groups=new Dictionary<int,Bucket>();
        readonly bool save;
        internal EngineSelector(bool persist=false) {save=persist;}

        static bool Available(Bucket b,int mask,Engine e) {
            return (mask&Bit(e))!=0 && b.Requests>=b.Data[(int)e].RetryAt;
        }
        static Engine Best(Bucket b,int mask,Engine seed) {
            Engine best=Available(b,mask,b.Preferred)?b.Preferred:seed;
            for(int i=0;i<b.Data.Length;i++) {
                var candidate=(Engine)i;
                if(!Available(b,mask,candidate))continue;
                var a=b.Data[i];
                var current=b.Data[(int)best];
                if(!Available(b,mask,best) ||
                   (a.Count>=3 && current.Count>=3 && a.Cost<current.Cost*0.85))best=candidate;
            }
            return best;
        }
        internal Choice Pick(int key,int mask,Engine seed,bool explore,int expensive=0) {
            if(save)EngineHistory.Start(Restore);
            lock(sync) {
                Bucket b;
                if(!groups.TryGetValue(key,out b))
                    groups.Add(key,b=new Bucket {Preferred=seed});
                b.Requests++;
                Engine best=Best(b,mask,seed);
                var choice=new Choice {Key=key,First=best};
                if(explore && !b.Probing && b.Requests>=b.NextProbe && b.Data[(int)best].Count>=4) {
                    for(int j=0;j<b.Data.Length;j++) {
                        int i=b.Cursor++%b.Data.Length;
                        if((Engine)i==best || !Available(b,mask,(Engine)i))continue;
                        if((expensive&Bit((Engine)i))!=0 && b.Requests<48)continue;
                        // Sample untested engines first. Once measured, revisit
                        // occasionally to react to sustained changes in load.
                        if(b.Data[i].Count>=3 && b.Requests<b.NextProbe+48)continue;
                        choice.First=(Engine)i;
                        choice.Probe=b.Probing=true;
                        b.NextProbe=b.Requests+6;
                        break;
                    }
                }
                return choice;
            }
        }
        // Only actual frames from the requested engine may train it.
        // An abandoned request frees the trial without penalizing the engine.
        internal void Finish(Choice choice,bool success,bool abandoned,double ms) {
            if(choice==null)return;
            bool changed=false;
            lock(sync) {
                Bucket b=groups[choice.Key];
                if(choice.Probe)b.Probing=false;
                if(abandoned)return;
                var s=b.Data[(int)choice.First];
                if(!success) {
                    s.RetryAt=b.Requests+64;
                    s.Count=0;
                    return;
                }
                if(ms<=0 || ms>60000 || double.IsNaN(ms))return;
                s.Cost=s.Count==0?ms:s.Cost*0.75+ms*0.25;
                s.Count++;
                if(s.Count>=3) {
                    var incumbent=b.Data[(int)b.Preferred];
                    if(choice.First!=b.Preferred && (incumbent.RetryAt>b.Requests ||
                       (incumbent.Count>=3 && s.Cost<incumbent.Cost*0.85))) {
                        b.Preferred=choice.First;
                        changed=true;
                    }
                    changed|=s.Count==3 || s.Count%32==0;
                }
            }
            if(changed && save)EngineHistory.Changed(Snapshot);
        }

        // Finite numeric groups only. Never serialize photo identities, error
        // messages, current load, in-flight probes or transient failures.
        internal string Snapshot() {
            var text=new StringBuilder();
            lock(sync)foreach(var pair in groups) {
                var b=pair.Value;
                for(int i=0;i<b.Data.Length;i++) {
                    var s=b.Data[i];
                    if(s.Count<3 || s.RetryAt>b.Requests)continue;
                    text.AppendFormat(CultureInfo.InvariantCulture,"{0},{1},{2},{3:R}\n",
                        pair.Key,i,(int)b.Preferred==i?1:0,s.Cost);
                }
            }
            return text.ToString();
        }
        internal void Restore(string text) {
            if(string.IsNullOrEmpty(text) || text.Length>65536)return;
            var saved=new Dictionary<int,Bucket>();
            foreach(string row in text.Split('\n')) {
                var f=row.Split(',');
                int key,i;double cost;
                if(f.Length!=4 || !int.TryParse(f[0],out key) || key<0 || key>=128 ||
                   !int.TryParse(f[1],out i) || i<0 || i>=5 || (f[2]!="0" && f[2]!="1") ||
                   !double.TryParse(f[3],NumberStyles.Float,CultureInfo.InvariantCulture,out cost) ||
                   !(cost>0 && cost<=60000))continue;
                Bucket b;
                if(!saved.TryGetValue(key,out b))saved.Add(key,b=new Bucket{Preferred=(Engine)i});
                b.Data[i].Count=3;
                b.Data[i].Cost=cost;
                if(f[2]=="1")b.Preferred=(Engine)i;
            }
            lock(sync)foreach(var pair in saved) {
                Bucket active;
                if(!groups.TryGetValue(pair.Key,out active))groups.Add(pair.Key,pair.Value);
                else {
                    for(int i=0;i<active.Data.Length;i++)
                        if(active.Data[i].Count==0 && active.Data[i].RetryAt==0)active.Data[i]=pair.Value.Data[i];
                    if(active.Requests<4 && !active.Probing)active.Preferred=pair.Value.Preferred;
                }
            }
        }
    }
}
