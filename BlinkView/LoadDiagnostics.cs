using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace BlinkView {
    sealed class DecodeMetrics {
        public long ReadWaitMs;
        public long ProbeMs;
        public long DecodeMs;
        public bool ProbeCacheHit;
        public bool UsedEmbeddedThumbnail;
        public string Engine="";
        public string Format="";
    }

    sealed class NavigationRecord {
        public long FirstVisibleMs;
        public long DetailReadyMs;
        public long WaitActiveMs;
        public long ReadWaitMs;
        public long ProbeMs;
        public long DecodeMs;
        public bool CacheHit;
        public bool ProbeCacheHit;
        public bool EmbeddedPreview;
        public string Engine="";
        public string Format="";
    }

    // Tracks end-to-end navigation timing (keypress -> first visible & detail ready, including waiting on active preload),
    // preload skip reasons, and median / P90 summary statistics without exposing filenames or paths.
    sealed class LoadDiagnosticsTracker {
        readonly object gate=new object();
        readonly Queue<string> lines=new Queue<string>();
        readonly List<NavigationRecord> records=new List<NavigationRecord>();
        readonly Dictionary<string,int> skipCounts=new Dictionary<string,int>(StringComparer.Ordinal);
        int cloudPreloadStarted,cloudPreloadCompleted;

        public static Func<string,string> Translator;
        static string Tr(string key) { var f=Translator; return f==null?key:f(key); }
        static string TrF(string key,params object[] args) { return String.Format(CultureInfo.InvariantCulture,Tr(key),args); }

        public void RecordNavigation(NavigationRecord rec) {
            if(rec==null)return;
            lock(gate) {
                records.Add(rec);
                if(records.Count>200)records.RemoveAt(0);
                string line=TrF(
                    "[{0}/{1}] 首次可見 {2} ms{3} · {4} · 等既有工作 {5} ms · 等待讀檔 {6} ms · 探測 {7} ms{8} · 解碼 {9} ms",
                    String.IsNullOrEmpty(rec.Format)?"IMG":rec.Format,
                    String.IsNullOrEmpty(rec.Engine)?"CPU":rec.Engine,
                    rec.FirstVisibleMs,
                    rec.DetailReadyMs>0?" · "+TrF("細節就緒 {0} ms",rec.DetailReadyMs):"",
                    Tr(rec.CacheHit?"快取命中":(rec.EmbeddedPreview?"內嵌預覽":"冷載入")),
                    rec.WaitActiveMs,
                    rec.ReadWaitMs,
                    rec.ProbeMs,
                    rec.ProbeCacheHit?Tr("(快取)"):"",
                    rec.DecodeMs);
                EnqueueLocked(line);
            }
        }

        public void RecordDetailReady(string format,string engine,long detailReadyMs,long waitActiveMs,long readWaitMs,long probeMs,bool probeCacheHit,long decodeMs) {
            lock(gate) {
                if(records.Count>0) {
                    var last=records[records.Count-1];
                    if(last.DetailReadyMs==0)last.DetailReadyMs=detailReadyMs;
                }
                string line=TrF(
                    "[{0}/{1}] 細節就緒 {2} ms · 等既有工作 {3} ms · 等待讀檔 {4} ms · 探測 {5} ms{6} · 解碼 {7} ms",
                    String.IsNullOrEmpty(format)?"IMG":format,
                    String.IsNullOrEmpty(engine)?"CPU":engine,
                    detailReadyMs,waitActiveMs,readWaitMs,probeMs,probeCacheHit?Tr("(快取)"):"",decodeMs);
                EnqueueLocked(line);
            }
        }

        public void RecordPreloadSkip(string reason) {
            if(String.IsNullOrEmpty(reason))return;
            lock(gate) {
                int c;
                skipCounts.TryGetValue(reason,out c);
                skipCounts[reason]=c+1;
            }
        }

        public void RecordCloudPreloadStart() {
            lock(gate) {
                cloudPreloadStarted++;
                EnqueueLocked(TrF("雲端預載 · 開始背景下載（第 {0} 次）",cloudPreloadStarted));
            }
        }

        public void RecordCloudPreloadDone(long elapsedMs,long readWaitMs,bool ok) {
            lock(gate) {
                if(ok)cloudPreloadCompleted++;
                EnqueueLocked(TrF("雲端預載 · {0} · 總計 {1} ms · 等待讀檔 {2} ms",Tr(ok?"完成":"失敗"),elapsedMs,readWaitMs));
            }
        }

        public string BuildSummary() {
            lock(gate) {
                var sb=new StringBuilder();
                if(records.Count>0) {
                    var cold=records.Where(r=>!r.CacheHit).Select(r=>r.FirstVisibleMs).OrderBy(x=>x).ToArray();
                    var warm=records.Where(r=>r.CacheHit).Select(r=>r.FirstVisibleMs).OrderBy(x=>x).ToArray();
                    sb.Append(Tr("按鍵到首次可見統計（不含檔名）："));
                    if(cold.Length>0)
                        sb.Append(TrF(" 冷載入 {0} 次（中位數 {1} ms，最慢一成 P90 {2} ms）",cold.Length,Percentile(cold,0.5),Percentile(cold,0.9)));
                    if(warm.Length>0)
                        sb.Append(TrF("｜快取回看 {0} 次（中位數 {1} ms，P90 {2} ms）",warm.Length,Percentile(warm,0.5),Percentile(warm,0.9)));
                    sb.AppendLine();
                }
                sb.Append(TrF("雲端背景預載：啟動 {0} 次，完成 {1} 次",cloudPreloadStarted,cloudPreloadCompleted));
                if(skipCounts.Count>0) {
                    sb.Append(Tr("｜預載跳過："));
                    sb.Append(String.Join(Tr("、"),skipCounts.Select(kv=>TrF("{0} {1} 次",Tr(kv.Key),kv.Value))));
                }
                sb.AppendLine();
                if(lines.Count>0)sb.Append(String.Join("\n",lines));
                return sb.ToString().TrimEnd();
            }
        }

        public static long Percentile(long[] sorted,double p) {
            if(sorted==null||sorted.Length==0)return 0;
            if(sorted.Length==1)return sorted[0];
            int idx=(int)Math.Ceiling(p*sorted.Length)-1;
            if(idx<0)idx=0;
            if(idx>=sorted.Length)idx=sorted.Length-1;
            return sorted[idx];
        }

        void EnqueueLocked(string line) {
            lines.Enqueue(line);
            while(lines.Count>32)lines.Dequeue();
        }
    }
}
