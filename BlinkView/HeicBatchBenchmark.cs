using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Diagnostics;
using System.Threading;
using System.Collections.Generic;
using System.Globalization;

namespace BlinkView {
    static class HeicBatchBenchmark {
        sealed class Sample {
            public long TotalMs;
            public long ReadWaitMs;
            public long ProbeMs;
            public long DecodeMs;
            public string Engine;
            public string FallbackReason;
            public bool Failed;
            public string Error;
        }

        public static string Run(string[] allFiles,int edge,Action<string> onProgress,CancellationToken cancel) {
            var heics=(allFiles??new string[0])
                .Where(p=>!String.IsNullOrEmpty(p)&&!ArchiveSource.IsEntry(p)&&Path.GetExtension(p).Equals(".heic",StringComparison.OrdinalIgnoreCase))
                .ToArray();
            var sb=new StringBuilder();
            sb.AppendLine("BlinkView v0.64 臨時 HEIC 批次解碼測試");
            sb.AppendLine("目前清單總張數："+(allFiles==null?0:allFiles.Length)+"｜其中 HEIC："+heics.Length+" 張｜目標長邊："+(edge==0?"原尺寸":edge+" px"));
            sb.AppendLine("目前解碼偏好："+(Decoder.UseGpu?"GPU 優先":"CPU / WIC"));
            if(heics.Length==0) {
                sb.AppendLine("目前清單中沒有本機／NAS／雲端 HEIC 檔案（封存檔內略過）。");
                return sb.ToString();
            }

            string[] batch=heics.Take(100).ToArray();
            int cloudCount=0,attrErrCount=0,p3Count=0,gridCount=0,thumbCount=0,fastReadyCount=0;
            for(int i=0;i<batch.Length;i++) {
                string err;
                var kind=PathAvailability.Inspect(batch[i],out err);
                if(kind==AvailabilityKind.CloudPlaceholder)cloudCount++;
                else if(kind==AvailabilityKind.AttributeError)attrErrCount++;
            }
            sb.AppendLine("本次抽測："+batch.Length+" 張（已本機就緒 "+(batch.Length-cloudCount-attrErrCount)+"｜雲端僅線上 "+cloudCount+"｜屬性錯誤 "+attrErrCount+"）");

            // Reset probe cache so Pass 1 measures cold HEIC analysis + decode.
            HeicProbeCache.Clear();

            // Pass 1: Current production Decoder.Read (sequential)
            var samples=new List<Sample>(batch.Length);
            var engines=new Dictionary<string,int>(StringComparer.Ordinal);
            var reasons=new Dictionary<string,int>(StringComparer.Ordinal);
            var pass1Clock=Stopwatch.StartNew();

            for(int i=0;i<batch.Length;i++) {
                if(cancel.IsCancellationRequested)break;
                if(onProgress!=null)onProgress("階段 1/3（新引擎單執行緒）：第 "+(i+1)+" / "+batch.Length+" 張…");
                string path=batch[i];
                var sw=Stopwatch.StartNew();
                try {
                    var pic=Decoder.Read(path,edge);
                    long total=sw.ElapsedMilliseconds;
                    var m=pic.Metrics;
                    string eng=pic.Engine??"未知";
                    int ec; engines.TryGetValue(eng,out ec); engines[eng]=ec+1;
                    string reason=ExtractFallbackReason(pic.Detail);
                    if(!String.IsNullOrEmpty(reason)) {
                        int rc; reasons.TryGetValue(reason,out rc); reasons[reason]=rc+1;
                    }
                    samples.Add(new Sample {
                        TotalMs=total,
                        ReadWaitMs=m!=null?m.ReadWaitMs:0,
                        ProbeMs=m!=null?m.ProbeMs:0,
                        DecodeMs=m!=null?m.DecodeMs:total,
                        Engine=eng,
                        FallbackReason=reason
                    });
                    var st=FileStamp.Read(path);
                    var cached=HeicProbeCache.TryGet(path,st);
                    if(cached!=null&&cached.Container!=null) {
                        if(cached.Container.HasWideGamutOrHdr)p3Count++;
                        if(cached.Container.IsTiledGrid)gridCount++;
                        if(cached.Container.HasThumbnail)thumbCount++;
                        if(cached.Container.CanFastDecode)fastReadyCount++;
                    }
                } catch(Exception ex) {
                    samples.Add(new Sample { TotalMs=sw.ElapsedMilliseconds,Failed=true,Error=ex.GetBaseException().Message });
                }
            }
            pass1Clock.Stop();

            var ok1=samples.Where(s=>!s.Failed).ToArray();
            double sec1=Math.Max(0.001,pass1Clock.Elapsed.TotalSeconds);
            sb.AppendLine();
            sb.AppendLine("【階段 1：現行路徑單執行緒（Decoder.Read）】");
            sb.AppendLine("完成："+ok1.Length+" / "+samples.Count+" 張（失敗 "+(samples.Count-ok1.Length)+"）｜總耗時 "+sec1.ToString("0.00",CultureInfo.InvariantCulture)+" 秒｜速度 "+(ok1.Length/sec1).ToString("0.00",CultureInfo.InvariantCulture)+" 張/秒");
            if(ok1.Length>0) {
                var totals=ok1.Select(s=>s.TotalMs).OrderBy(x=>x).ToArray();
                var reads=ok1.Select(s=>s.ReadWaitMs).OrderBy(x=>x).ToArray();
                var probes=ok1.Select(s=>s.ProbeMs).OrderBy(x=>x).ToArray();
                var decs=ok1.Select(s=>s.DecodeMs).OrderBy(x=>x).ToArray();
                sb.AppendLine("單張耗時：中位數 "+LoadDiagnosticsTracker.Percentile(totals,0.5)+" ms｜平均 "+(long)totals.Average()+" ms｜P90 "+LoadDiagnosticsTracker.Percentile(totals,0.9)+" ms｜最慢 "+totals[totals.Length-1]+" ms");
                sb.AppendLine("細分中位數：等待讀檔 "+LoadDiagnosticsTracker.Percentile(reads,0.5)+" ms｜探測 "+LoadDiagnosticsTracker.Percentile(probes,0.5)+" ms｜解碼 "+LoadDiagnosticsTracker.Percentile(decs,0.5)+" ms");
                sb.AppendLine("細分平均：等待讀檔 "+(long)reads.Average()+" ms｜探測 "+(long)probes.Average()+" ms｜解碼 "+(long)decs.Average()+" ms");
                sb.AppendLine("引擎分布："+String.Join("、",engines.OrderByDescending(kv=>kv.Value).Select(kv=>kv.Key+" "+kv.Value+" 張")));
                if(reasons.Count>0)
                    sb.AppendLine("未走 GPU 原因（前 5 項）："+String.Join("；",reasons.OrderByDescending(kv=>kv.Value).Take(5).Select(kv=>kv.Key+" ("+kv.Value+")")));
                sb.AppendLine("容器特徵：廣色域/HDR "+p3Count+"｜分塊 Grid "+gridCount+"｜可程序內快解 "+fastReadyCount+"｜含內嵌縮圖 "+thumbCount);
            }
            var firstFail=samples.FirstOrDefault(s=>s.Failed);
            if(firstFail!=null)sb.AppendLine("首筆失敗原因："+firstFail.Error);

            int workers=Math.Min(4,Math.Max(2,Environment.ProcessorCount/2));

            // Pass 2: 4-thread parallel Decoder.Read (new resident engine parallel throughput)
            if(!cancel.IsCancellationRequested&&ok1.Length>0) {
                int count2=Math.Min(batch.Length,ok1.Length);
                int done2=0,ok2=0,fail2=0,cursor2=-1;
                var clock2=Stopwatch.StartNew();
                var threads=new Thread[workers];
                for(int w=0;w<workers;w++) {
                    threads[w]=new Thread((ThreadStart)delegate {
                        while(!cancel.IsCancellationRequested) {
                            int idx=Interlocked.Increment(ref cursor2);
                            if(idx>=count2)break;
                            try { Decoder.Read(batch[idx],edge); Interlocked.Increment(ref ok2); }
                            catch { Interlocked.Increment(ref fail2); }
                            int d=Interlocked.Increment(ref done2);
                            if(onProgress!=null&&(d%4==0||d==count2))
                                onProgress("階段 2/3（"+workers+" 執行緒平行新引擎）：第 "+d+" / "+count2+" 張…");
                        }
                    }) { IsBackground=true,Name="BlinkView HEIC fast bench "+w };
                    if(Environment.OSVersion.Platform==PlatformID.Win32NT)threads[w].SetApartmentState(ApartmentState.STA);
                    threads[w].Start();
                }
                for(int w=0;w<workers;w++)threads[w].Join();
                clock2.Stop();
                double sec2=Math.Max(0.001,clock2.Elapsed.TotalSeconds);
                sb.AppendLine();
                sb.AppendLine("【階段 2："+workers+" 執行緒平行新引擎（Decoder.Read）】");
                sb.AppendLine("完成："+ok2+" / "+done2+" 張（失敗 "+fail2+"）｜總耗時 "+sec2.ToString("0.00",CultureInfo.InvariantCulture)+" 秒｜速度 "+(ok2/sec2).ToString("0.00",CultureInfo.InvariantCulture)+" 張/秒");
            }

            // Pass 3: 4-thread parallel pure WIC baseline
            if(!cancel.IsCancellationRequested&&ok1.Length>0) {
                int count3=Math.Min(batch.Length,ok1.Length);
                int done3=0,ok3=0,fail3=0,cursor3=-1;
                var clock3=Stopwatch.StartNew();
                var threads=new Thread[workers];
                for(int w=0;w<workers;w++) {
                    threads[w]=new Thread((ThreadStart)delegate {
                        while(!cancel.IsCancellationRequested) {
                            int idx=Interlocked.Increment(ref cursor3);
                            if(idx>=count3)break;
                            try { CpuDecoder.Read(batch[idx],edge); Interlocked.Increment(ref ok3); }
                            catch { Interlocked.Increment(ref fail3); }
                            int d=Interlocked.Increment(ref done3);
                            if(onProgress!=null&&(d%4==0||d==count3))
                                onProgress("階段 3/3（"+workers+" 執行緒純 WIC 對照）：第 "+d+" / "+count3+" 張…");
                        }
                    }) { IsBackground=true,Name="BlinkView HEIC wic bench "+w };
                    if(Environment.OSVersion.Platform==PlatformID.Win32NT)threads[w].SetApartmentState(ApartmentState.STA);
                    threads[w].Start();
                }
                for(int w=0;w<workers;w++)threads[w].Join();
                clock3.Stop();
                double sec3=Math.Max(0.001,clock3.Elapsed.TotalSeconds);
                sb.AppendLine();
                sb.AppendLine("【階段 3："+workers+" 執行緒平行純 WIC 對照（CpuDecoder）】");
                sb.AppendLine("完成："+ok3+" / "+done3+" 張（失敗 "+fail3+"）｜總耗時 "+sec3.ToString("0.00",CultureInfo.InvariantCulture)+" 秒｜速度 "+(ok3/sec3).ToString("0.00",CultureInfo.InvariantCulture)+" 張/秒");
            }

            if(cancel.IsCancellationRequested)sb.AppendLine("\n（測試已由使用者提前停止）");
            sb.AppendLine("\n註：本報告不含檔名與路徑，可直接複製貼回做瓶頸分析。");
            return sb.ToString();
        }

        static string ExtractFallbackReason(string detail) {
            if(String.IsNullOrEmpty(detail))return "";
            string firstLine=detail.Split('\n')[0].Trim();
            int idx=firstLine.IndexOf("）：");
            if(idx>=0&&idx+2<firstLine.Length)return firstLine.Substring(idx+2).Trim();
            idx=firstLine.IndexOf("未使用：");
            if(idx>=0&&idx+4<firstLine.Length)return firstLine.Substring(idx+4).Trim();
            return "";
        }
    }
}
