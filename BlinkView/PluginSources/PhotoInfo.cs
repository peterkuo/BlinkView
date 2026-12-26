using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BlinkViewPlugins {
    public static class PhotoInfo {
        static readonly CultureInfo invariant=CultureInfo.InvariantCulture;

        static object Tag(BitmapMetadata meta,int tag) {
            string suffix="/exif/{ushort="+tag.ToString(invariant)+"}";
            foreach(string root in new[]{"/app1/ifd","/ifd"}) {
                object value=meta.GetQuery(root+suffix);
                if(value!=null)return value;
            }
            return null;
        }
        static int? Number(object value) {
            var array=value as Array;
            if(array!=null)value=array.Length==0?null:array.GetValue(0);
            int result;
            return Int32.TryParse(Convert.ToString(value,invariant),out result)?(int?)result:null;
        }
        // WIC packs numerator in the low word and denominator in the high word.
        static decimal? Rational(object value,bool signed) {
            if(!(value is long)&&!(value is ulong))return null;
            ulong bits=value is long?unchecked((ulong)(long)value):(ulong)value;
            decimal n=signed?(decimal)unchecked((int)bits):(uint)bits;
            decimal d=signed?(decimal)unchecked((int)(bits>>32)):(uint)(bits>>32);
            return d==0?null:(decimal?)(n/d);
        }
        static void Choice(Dictionary<string,string> fields,string key,int? code,params string[] names) {
            if(!code.HasValue)return;
            int i=code.Value;
            fields[key]=i>=0&&i<names.Length?names[i]:"EXIF #"+i.ToString(invariant);
        }
        public static Dictionary<string,string> Read(string path,CancellationToken token) {
            var fields=new Dictionary<string,string>();
            token.ThrowIfCancellationRequested();
            using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)) {
                var decoder=BitmapDecoder.Create(stream,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None);
                var meta=decoder.Frames[0].Metadata as BitmapMetadata;
                if(meta==null)return fields;
                Func<int,object> get=id=>{token.ThrowIfCancellationRequested();return Tag(meta,id);};
                decimal? bias=Rational(get(37380),true);
                if(bias.HasValue)fields["曝光補償"]=bias.Value.ToString("+0.###;-0.###;0",invariant)+" EV";
                Choice(fields,"曝光模式",Number(get(41986)),"自動","手動","包圍曝光");
                Choice(fields,"曝光程式",Number(get(34850)),"未指定","M","P","A / Av","S / Tv","創意模式","動作模式","人像","風景");
                int? meter=Number(get(37383));
                if(meter==255)fields["測光模式"]="其他";
                else Choice(fields,"測光模式",meter,"未知","平均測光","中央重點","點測光","多點測光","多區測光","局部測光");
                int? flash=Number(get(37385));
                if(flash.HasValue)fields["閃光燈"]=(flash.Value&1)!=0?"已觸發":(flash.Value&32)!=0?"無閃燈功能":"未觸發";
                Choice(fields,"白平衡",Number(get(41987)),"自動","手動");
                decimal? shutter=Rational(get(33434),false);
                if(shutter>0) {
                    decimal reciprocal=1/shutter.Value;
                    fields["快門"]=shutter<1&&Math.Abs(reciprocal-Math.Round(reciprocal))<0.0001m?
                        "1/"+Math.Round(reciprocal).ToString(invariant)+" s":shutter.Value.ToString("0.######",invariant)+" s";
                }
                decimal? aperture=Rational(get(33437),false),focal=Rational(get(37386),false);
                if(aperture>0)fields["光圈"]="f/"+aperture.Value.ToString("0.###",invariant);
                if(focal>0)fields["實際焦距"]=focal.Value.ToString("0.###",invariant)+" mm";
                int? equiv=Number(get(41989)),iso=Number(get(34855));
                if(!iso.HasValue||iso==0||iso==65535)iso=Number(get(34867));
                if(equiv>0)fields["35 mm 等效焦距"]=equiv.Value.ToString(invariant)+" mm";
                if(iso>0)fields["ISO"]=iso.Value.ToString(invariant);
            }
            return fields;
        }
    }

    // SDK v1 supplies the decoded display image. It may be an embedded preview,
    // even for RAW files. Neither effect infers sensor clipping or AF points.
    public static class FocusPeaking {
        public static BitmapSource RenderAdvanced(BitmapSource source,Int32Rect output,Int32Rect selection,
                int[] levels,double dx,double dy,CancellationToken token) {
            return DisplayInspection.Render(source,output,selection,levels,true,token);
        }
    }

    public static class ClippingWarning {
        public static BitmapSource RenderAdvanced(BitmapSource source,Int32Rect output,Int32Rect selection,
                int[] levels,double dx,double dy,CancellationToken token) {
            return DisplayInspection.Render(source,output,selection,levels,false,token);
        }
    }

    static class DisplayInspection {
        // Sobel on 8-bit luma. Require a matching step on a neighboring scan
        // line so a single bright or dark pixel cannot light up its neighbors.
        static bool Edge(short[] luma,int center,int stride,int threshold) {
            int top=center-stride,bottom=center+stride;
            int a=luma[top-1],b=luma[top],c=luma[top+1];
            int d=luma[center-1],f=luma[center+1];
            int g=luma[bottom-1],h=luma[bottom],i=luma[bottom+1];
            if((a|b|c|d|f|g|h|i)<0)return false;
            int x0=c-a,x1=f-d,x2=i-g,y0=g-a,y1=h-b,y2=i-c;
            int gx=x0+2*x1+x2,gy=y0+2*y1+y2;
            if(gx*gx+gy*gy<16*threshold*threshold)return false;
            int support=threshold/2;
            if(Math.Abs(gx)>=Math.Abs(gy))
                return x1>=support&&(x0>=support||x2>=support)||x1<=-support&&(x0<=-support||x2<=-support);
            return y1>=support&&(y0>=support||y2>=support)||y1<=-support&&(y0<=-support||y2<=-support);
        }

        static int Level(int[] levels,int index) {
            return levels==null||index>=levels.Length?0:Math.Max(0,Math.Min(100,levels[index]));
        }

        internal static BitmapSource Render(BitmapSource source,Int32Rect output,Int32Rect selection,
                int[] levels,bool peaking,CancellationToken token) {
            token.ThrowIfCancellationRequested();
            if(source.Format!=PixelFormats.Bgra32)source=new FormatConvertedBitmap(source,PixelFormats.Bgra32,null,0);
            int width=source.PixelWidth,height=source.PixelHeight;
            int threshold=64-56*Level(levels,0)/100;
            int white=255-Level(levels,0),black=Level(levels,1);
            var result=new WriteableBitmap(output.Width,output.Height,96,96,PixelFormats.Bgra32,null);

            // Read one extra pixel around each tile/band for the gradient.
            // Only the output is retained. Preview and export use the same coordinates.
            const int bandRows=32;
            int halo=peaking?1:0;
            int endX=output.X+output.Width,endY=output.Y+output.Height;
            int left=Math.Max(0,output.X-halo),columns=Math.Min(width,endX+halo)-left;
            int stride=checked(4*columns),capacity=Math.Min(bandRows,output.Height)+2*halo;
            var pixels=new byte[checked(capacity*stride)];
            var luma=peaking?new short[capacity*columns]:null;
            int x0=Math.Max(halo,Math.Max(output.X,selection.X));
            int x1=Math.Min(width-halo,Math.Min(endX,selection.X+selection.Width));
            for(int first=output.Y;first<endY;first+=bandRows) {
                token.ThrowIfCancellationRequested();
                int end=Math.Min(endY,first+bandRows);
                int top=Math.Max(0,first-halo),rows=Math.Min(height,end+halo)-top;
                source.CopyPixels(new Int32Rect(left,top,columns,rows),pixels,stride,0);
                int y0=Math.Max(halo,Math.Max(first,selection.Y));
                int y1=Math.Min(height-halo,Math.Min(end,selection.Y+selection.Height));
                if(peaking&&x1>x0&&y1>y0) {
                    for(int n=0;n<columns*rows;n++) {
                        int p=4*n;
                        luma[n]=(short)(pixels[p+3]==0?-1:(54*pixels[p+2]+183*pixels[p+1]+19*pixels[p]+128)>>8);
                    }
                }
                for(int y=y0;y<y1;y++) {
                    token.ThrowIfCancellationRequested();
                    int n=(y-top)*columns+x0-left;
                    for(int x=x0;x<x1;x++,n++) {
                        int p=4*n;
                        if(pixels[p+3]==0)continue;
                        if(peaking) {
                            if(!Edge(luma,n,columns,threshold))continue;
                            pixels[p]=72;pixels[p+1]=255;pixels[p+2]=0;
                        } else {
                            // Any channel near white, all channels near black.
                            int peak=Math.Max(pixels[p],Math.Max(pixels[p+1],pixels[p+2]));
                            if(peak>=white) {
                                pixels[p]=48;pixels[p+1]=32;pixels[p+2]=255;
                            } else if(peak<=black) {
                                pixels[p]=255;pixels[p+1]=96;pixels[p+2]=24;
                            }
                        }
                    }
                }
                result.WritePixels(new Int32Rect(0,first-output.Y,output.Width,end-first),pixels,stride,
                    (first-top)*stride+4*(output.X-left));
            }
            token.ThrowIfCancellationRequested();
            result.Freeze();return result;
        }
    }
}

namespace BlinkViewPlugins {
    // No Read method: older hosts must never unpack RAW in the normal EXIF loop.
    public static class SensorHistogram {
        static Dictionary<string,string> Unavailable() {
            return new Dictionary<string,string>{{"這個檔案無法取得可靠的 RAW 直方圖。",""}};
        }
        public static Dictionary<string,string> ManualRead(string path,CancellationToken token) {
            token.ThrowIfCancellationRequested();
            string directory=Path.GetDirectoryName(typeof(SensorHistogram).Assembly.Location);
            string tool=Path.Combine(directory,"BlinkViewSensor.exe");
            if(!File.Exists(tool)||String.IsNullOrWhiteSpace(path)||path.Contains("\"")||!File.Exists(path))return Unavailable();
            path=Path.GetFullPath(path);
            var file=new FileInfo(path);
            long length=file.Length;
            var stamp=file.LastWriteTimeUtc;
            var start=new System.Diagnostics.ProcessStartInfo(tool,"\""+path+"\"") {
                UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=directory,RedirectStandardOutput=true
            };
            using(var child=System.Diagnostics.Process.Start(start)) {
                if(child==null)return Unavailable();
                try {
                    // The helper emits at most four bounded ASCII lines, well below the pipe capacity.
                    var elapsed=System.Diagnostics.Stopwatch.StartNew();
                    while(!child.WaitForExit(50)) {
                        token.ThrowIfCancellationRequested();
                        if(elapsed.Elapsed.TotalSeconds>=90)return Unavailable();
                    }
                    token.ThrowIfCancellationRequested();
                    file.Refresh();
                    if(child.ExitCode!=0||!file.Exists||file.Length!=length||file.LastWriteTimeUtc!=stamp)return Unavailable();
                    return Parse(child.StandardOutput.ReadToEnd());
                } finally {
                    try {if(!child.HasExited)child.Kill();}catch(InvalidOperationException) {}catch(System.ComponentModel.Win32Exception) {}
                }
            }
        }
        static Dictionary<string,string> Parse(string csv) {
            var rows=csv.Split(new char[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries);
            if(rows.Length!=3&&rows.Length!=4)return Unavailable();
            var names=rows.Length==4?new[]{"R","G1","G2","B"}:new[]{"R","G","B"};
            var result=new Dictionary<string,string>{{"RAW 感光點分布（左暗右亮，對數刻度）",""},
                {"通道、黑白位、低於或等於黑位及達白位比例",""}};
            var values=new long[rows.Length,21];
            double max=0;
            for(int c=0;c<rows.Length;c++) {
                string[] parts=rows[c].Split(',');
                if(parts.Length!=22||parts[0]!=names[c])return Unavailable();
                long sum=0;
                for(int i=0;i<21;i++) {
                    long v;
                    if(!Int64.TryParse(parts[i+1],NumberStyles.None,CultureInfo.InvariantCulture,out v)||v>UInt32.MaxValue)return Unavailable();
                    values[c,i]=v;
                    if(i>=5)sum+=v;
                }
                if(values[c,0]>=values[c,1]||sum<=0||sum!=values[c,4]||values[c,2]>values[c,5]||values[c,3]>values[c,20])return Unavailable();
                for(int i=5;i<21;i++)max=Math.Max(max,Math.Log(1+values[c,i]));
            }
            for(int c=0;c<rows.Length;c++) {
                string bars="";
                for(int i=5;i<21;i++)bars+="　▁▂▃▄▅▆▇█"[Math.Min(8,(int)Math.Ceiling(8*Math.Log(1+values[c,i])/max))];
                result.Add(names[c],String.Format(CultureInfo.CurrentCulture,"{0}–{1}  {2:P2} / {3:P2}\n{4}",
                    values[c,0],values[c,1],values[c,2]/(double)values[c,4],values[c,3]/(double)values[c,4],bars));
            }
            return result;
        }
    }
}
