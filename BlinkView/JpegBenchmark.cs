using System;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Text;

namespace BlinkView {
    static class JpegBenchmark {
        static double Timed(Func<Picture> operation,out Picture picture) {
            var timer=Stopwatch.StartNew(); picture=operation(); return timer.Elapsed.TotalMilliseconds;
        }
        static Picture HardwareRead(string path,int edge) {
            if(Path.GetExtension(path).Equals(".heic",StringComparison.OrdinalIgnoreCase)) {
                Picture picture; string reason;
                if(!HeicHardware.TryRead(path,edge,out picture,out reason)) throw new InvalidOperationException(reason);
                return picture;
            }
            return GpuJpeg.Read(path,edge);
        }
        public static string Run(string path,int edge) {
            var text=new StringBuilder();
            text.AppendLine(I18n.T("檔案：")+Path.GetFileName(path)); text.AppendLine(I18n.F("預覽長邊上限：{0} px",edge));
            text.AppendLine(I18n.T("時間含讀檔、處理與回傳像素，不含畫面呈現。"));
            try {
                Picture cpu,gpu;
                double firstCpu=Timed(()=>CpuDecoder.Read(path,edge),out cpu);
                double firstGpu=Timed(()=>HardwareRead(path,edge),out gpu);
                text.AppendLine(I18n.F("像素：{0} × {1}",gpu.Width,gpu.Height));
                text.AppendLine(I18n.F("首次 CPU {0} ms；GPU {1} ms（可能包含初始化）",firstCpu.ToString("0.0"),firstGpu.ToString("0.0")));
                if(cpu.Width!=gpu.Width || cpu.Height!=gpu.Height) throw new InvalidOperationException(I18n.T("CPU／GPU 的 EXIF 尺寸不一致，請保留原圖回報。"));
                var c=new double[3]; var g=new double[3];
                for(int i=0;i<3;i++) {
                    if(i%2==0) { g[i]=Timed(()=>HardwareRead(path,edge),out gpu); c[i]=Timed(()=>CpuDecoder.Read(path,edge),out cpu); }
                    else { c[i]=Timed(()=>CpuDecoder.Read(path,edge),out cpu); g[i]=Timed(()=>HardwareRead(path,edge),out gpu); }
                }
                Array.Sort(c); Array.Sort(g);
                text.AppendLine(I18n.T("重複三次，中位數："));
                text.AppendLine("CPU "+c[1].ToString("0.0")+" ms；GPU "+g[1].ToString("0.0")+" ms");
                text.AppendLine(I18n.T(g[1]<c[1]?"這張圖在此次測試中 GPU 較快。":"這張圖在此次測試中 CPU 較快或相同，可按 G 切換。"));
                text.AppendLine("\n"+gpu.Detail);
                text.AppendLine("\n"+cpu.Detail);
            } catch(Exception ex) { text.AppendLine(I18n.T("GPU 比較未完成：")+ex.Message); }
            finally { try { GpuJpeg.ReleaseThread(); } catch { } }
            text.AppendLine("\n"+I18n.T("這是同一檔案的重複載入，Windows 可能已快取檔案。不是冷 SSD 或螢幕延遲測試；不同路徑的縮圖濾鏡也可能不同。"));
            return text.ToString();
        }
    }
    static class JpegMetadataChecks {
        public static void Run() {
            for(int orientation=1;orientation<=8;orientation++) foreach(bool little in new [] {false,true}) {
                // APP1 length 34 = 2 length bytes + 6 Exif + 26 TIFF.
                var b=new byte[40]; b[0]=255;b[1]=216;b[2]=255;b[3]=225;b[4]=0;b[5]=34;
                b[6]=69;b[7]=120;b[8]=105;b[9]=102;
                int t=12;b[t]=b[t+1]=(byte)(little?73:77);
                Put16(b,t+2,42,little);Put32(b,t+4,8,little);Put16(b,t+8,1,little);
                Put16(b,t+10,274,little);Put16(b,t+12,3,little);Put32(b,t+14,1,little);Put16(b,t+18,orientation,little);
                b[38]=255;b[39]=217;
                if(JpegOrientation.Read(b)!=orientation) throw new Exception("EXIF orientation/endian test");
                for(int n=0;n<b.Length;n++) { int result=JpegOrientation.Read(b.Take(n).ToArray()); if(result<1 || result>8) throw new Exception("EXIF bounds test"); }
            }
            if(JpegOrientation.Read(new byte[] {255,216,255,225,255,255})!=1) throw new Exception("EXIF corrupt length test");
        }
        static void Put16(byte[] b,int p,int n,bool little) { b[p]=(byte)(little?n:n>>8); b[p+1]=(byte)(little?n>>8:n); }
        static void Put32(byte[] b,int p,int n,bool little) { for(int i=0;i<4;i++) b[p+i]=(byte)(n>>(little?i*8:(3-i)*8)); }
    }
}
