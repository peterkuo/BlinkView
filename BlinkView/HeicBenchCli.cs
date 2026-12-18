using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Globalization;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BlinkView {
    // Headless HEIC benchmark / quality check for development.
    //   BlinkView.exe --heic-bench <folder> [--edge N] [--out report.txt]
    //   BlinkView.exe --heic-compare <folder> [--edge N] [--count N] [--out report.txt]
    // Writes a UTF-8 report (no window). Exit code 0 on success.
    static class HeicBenchCli {
        public static int Run(string[] args) {
            string mode=args[0];
            string folder=args.Length>1?args[1]:Environment.CurrentDirectory;
            int edge=4096,count=10;
            string outPath=null;
            for(int i=2;i<args.Length-1;i++) {
                if(args[i]=="--edge")edge=Int32.Parse(args[i+1],CultureInfo.InvariantCulture);
                else if(args[i]=="--count")count=Int32.Parse(args[i+1],CultureInfo.InvariantCulture);
                else if(args[i]=="--out")outPath=args[i+1];
            }
            if(outPath==null)outPath=Path.Combine(Environment.CurrentDirectory,mode=="--heic-compare"?"heic-compare-report.txt":mode=="--format-bench"?"format-bench-report.txt":"heic-bench-report.txt");
            string report;
            try {
                if(mode=="--format-bench") {
                    report=FormatBench(folder,edge);
                } else {
                    var files=Directory.GetFiles(folder,"*.heic",SearchOption.AllDirectories).OrderBy(p=>p,new NaturalOrder()).ToArray();
                    report=mode=="--heic-compare"?Compare(files,edge,count):Bench(files,edge);
                }
            } catch(Exception ex) {
                report="FAILED: "+ex;
                File.WriteAllText(outPath,report,new UTF8Encoding(false));
                return 1;
            }
            File.WriteAllText(outPath,report,new UTF8Encoding(false));
            return 0;
        }

        static string Bench(string[] files,int edge) {
            HeicFastDecoder.ProfileReset();
            string report=HeicBatchBenchmark.Run(files,edge,null,CancellationToken.None);
            return report+"\n"+HeicFastDecoder.ProfileReport();
        }

        // Compares the in-process fast decoder against Windows WIC output (same edge).
        static string Compare(string[] files,int edge,int count) {
            var sb=new StringBuilder();
            sb.AppendLine("HEIC 快速解碼 vs WIC 像素比對（edge="+edge+"）");
            foreach(string path in files.Take(count)) {
                string name=Path.GetFileName(path);
                try {
                    HeicProbeCache.Clear();
                    var fast=Decoder.Read(path,edge);
                    var wic=CpuDecoder.Read(path,edge);
                    byte[] a=Pixels(fast.Bitmap),b=Pixels(wic.Bitmap);
                    int aw=fast.Bitmap.PixelWidth,ah=fast.Bitmap.PixelHeight,bw=wic.Bitmap.PixelWidth,bh=wic.Bitmap.PixelHeight;
                    sb.Append(name+"｜fast "+aw+"x"+ah+" ["+fast.Engine+"]｜wic "+bw+"x"+bh+"｜");
                    if(aw!=bw||ah!=bh) {
                        // Resample WIC to fast size for comparison.
                        var scaled=new TransformedBitmap(wic.Bitmap,new ScaleTransform((double)aw/bw,(double)ah/bh));
                        b=Pixels(scaled);
                        sb.Append("（WIC 已縮放對齊）");
                    }
                    long n=Math.Min(a.Length,b.Length)/4;
                    double[] sum=new double[3],abs=new double[3];
                    int[] max=new int[3];
                    long bigDiff=0;
                    for(long i=0;i<n;i++) {
                        int worst=0;
                        for(int c=0;c<3;c++) {
                            int d=a[i*4+c]-b[i*4+c];
                            sum[c]+=d; abs[c]+=Math.Abs(d);
                            if(Math.Abs(d)>max[c])max[c]=Math.Abs(d);
                            if(Math.Abs(d)>worst)worst=Math.Abs(d);
                        }
                        if(worst>12)bigDiff++;
                    }
                    sb.AppendLine(String.Format(CultureInfo.InvariantCulture,
                        "平均差(B,G,R) {0:0.00},{1:0.00},{2:0.00}｜平均絕對差 {3:0.00},{4:0.00},{5:0.00}｜最大 {6},{7},{8}｜差>12 的像素 {9:0.000}%",
                        sum[0]/n,sum[1]/n,sum[2]/n,abs[0]/n,abs[1]/n,abs[2]/n,max[0],max[1],max[2],100.0*bigDiff/n));
                } catch(Exception ex) {
                    sb.AppendLine(name+"｜失敗："+ex.GetBaseException().Message);
                }
            }
            return sb.ToString();
        }

        static string FormatBench(string folder,int edge) {
            var sb=new StringBuilder();
            sb.AppendLine("多格式解碼測速（edge="+edge+"）");
            string[] exts=new[] { ".avif",".webp",".png",".bmp",".jpg" };
            foreach(string ext in exts) {
                var files=Directory.GetFiles(folder,"*"+ext,SearchOption.AllDirectories).OrderBy(p=>p,new NaturalOrder()).ToArray();
                if(files.Length==0)continue;
                // Warm up 1st file
                try { Decoder.Read(files[0],edge); } catch { }
                int rounds=ext==".bmp"?6:4;
                var times=new System.Collections.Generic.List<long>();
                string lastEng="";
                int fails=0;
                var totalSw=System.Diagnostics.Stopwatch.StartNew();
                for(int r=0;r<rounds;r++) {
                    foreach(string f in files) {
                        var sw=System.Diagnostics.Stopwatch.StartNew();
                        try {
                            var pic=Decoder.Read(f,edge);
                            times.Add(sw.ElapsedMilliseconds);
                            lastEng=pic.Engine??"";
                        } catch { fails++; }
                    }
                }
                totalSw.Stop();
                times.Sort();
                long med=times.Count>0?times[times.Count/2]:0;
                long avg=times.Count>0?(long)times.Average():0;
                double fps=times.Count/Math.Max(0.001,totalSw.Elapsed.TotalSeconds);
                sb.AppendLine(String.Format(CultureInfo.InvariantCulture,
                    "{0,-5}｜{1} 檔 × {2} 輪（失敗 {3}）｜單張中位 {4} ms｜平均 {5} ms｜速度 {6:0.00} 張/秒｜引擎 {7}",
                    ext.ToUpperInvariant(),files.Length,rounds,fails,med,avg,fps,lastEng));
            }
            sb.AppendLine();
            sb.AppendLine("【與 WIC 像素比對（edge="+edge+"）】");
            foreach(string ext in new[] { ".avif",".webp",".png",".bmp" }) {
                var files=Directory.GetFiles(folder,"*"+ext,SearchOption.AllDirectories).OrderBy(p=>p,new NaturalOrder()).ToArray();
                foreach(string f in files.Take(3)) {
                    string name=Path.GetFileName(f);
                    try {
                        var fast=Decoder.Read(f,edge);
                        var wic=CpuDecoder.ReadWicDirect(f,edge);
                        byte[] a=Pixels(fast.Bitmap),b=Pixels(wic.Bitmap);
                        int aw=fast.Bitmap.PixelWidth,ah=fast.Bitmap.PixelHeight,bw=wic.Bitmap.PixelWidth,bh=wic.Bitmap.PixelHeight;
                        if(aw!=bw||ah!=bh) {
                            sb.AppendLine(name+"｜尺寸不同 fast="+aw+"x"+ah+" wic="+bw+"x"+bh);
                            continue;
                        }
                        long n=Math.Min(a.Length,b.Length)/4;
                        double abs=0; int max=0;
                        for(long i=0;i<n;i++) {
                            for(int c=0;c<4;c++) {
                                int d=Math.Abs(a[i*4+c]-b[i*4+c]);
                                abs+=d; if(d>max)max=d;
                            }
                        }
                        sb.AppendLine(String.Format(CultureInfo.InvariantCulture,
                            "{0}｜{1}x{2} [{3}]｜平均絕對差 {4:0.00}｜最大差 {5}",
                            name,aw,ah,fast.Engine,abs/(n*4),max));
                    } catch(Exception ex) {
                        sb.AppendLine(name+"｜比對跳過："+ex.GetBaseException().Message);
                    }
                }
            }
            return sb.ToString();
        }

        static byte[] Pixels(BitmapSource src) {
            BitmapSource s=src.Format==PixelFormats.Pbgra32||src.Format==PixelFormats.Bgra32?src:new FormatConvertedBitmap(src,PixelFormats.Pbgra32,null,0);
            int stride=s.PixelWidth*4;
            byte[] px=new byte[stride*s.PixelHeight];
            s.CopyPixels(px,stride,0);
            return px;
        }
    }
}
