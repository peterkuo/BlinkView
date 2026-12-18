using System;
using System.IO;
using System.Linq;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
namespace BlinkView {
    sealed class HeicPlan {
        public int Width,Height,OutputWidth,OutputHeight,Tiles;
        public string Filter;
        public bool CudaResize;
        static Dictionary<string,object> Obj(object o) { return o as Dictionary<string,object>; }
        static object Get(Dictionary<string,object> o,string key) { object v; return o!=null && o.TryGetValue(key,out v)?v:null; }
        static IEnumerable<Dictionary<string,object>> Rows(object o) { var a=o as IEnumerable; if(a==null || o is string || o is IDictionary) yield break; foreach(var v in a) { var d=Obj(v); if(d!=null) yield return d; } }
        static int N(Dictionary<string,object> d,string key,int fallback=0) { object o=Get(d,key); int v; return o!=null && Int32.TryParse(Convert.ToString(o,CultureInfo.InvariantCulture),out v)?v:fallback; }
        static string S(Dictionary<string,object> d,string key) { return Convert.ToString(Get(d,key),CultureInfo.InvariantCulture)??""; }
        static void CheckStream(Dictionary<string,object> stream) {
            if(S(stream,"codec_name")!="hevc") throw new NotSupportedException("主要影像不是 HEVC");
            string pixel=S(stream,"pix_fmt");
            if(pixel!="yuv420p" && pixel!="yuv420p10le") throw new NotSupportedException("此 HEIC 色度／位元格式暫以 WIC 解碼："+pixel);
            string transfer=S(stream,"color_transfer"),primaries=S(stream,"color_primaries");
            if(transfer=="smpte2084" || transfer=="arib-std-b67" || (!String.IsNullOrEmpty(primaries) && primaries!="unknown" && primaries!="bt709"))
                throw new NotSupportedException("HDR／廣色域 HEIC 暫以 WIC 處理，避免錯誤色彩");
        }
        static int Rotation(Dictionary<string,object> owner) {
            foreach(var side in Rows(Get(owner,"side_data_list"))) {
                if(S(side,"side_data_type")!="Display Matrix") continue;
                // Reject reflection matrices instead of silently mirroring the image incorrectly.
                string matrix=S(side,"displaymatrix"); var lines=matrix.Split('\n').Where(l=>l.Contains(":")).ToArray();
                if(lines.Length>=2) {
                    Func<string,long[]> row=l=>l.Substring(l.IndexOf(':')+1).Split(new [] {' ','\t'},StringSplitOptions.RemoveEmptyEntries).Select(x=>Int64.Parse(x,CultureInfo.InvariantCulture)).ToArray();
                    var a=row(lines[0]); var b=row(lines[1]);
                    if(a.Length<2 || b.Length<2 || (double)a[0]*b[1]-(double)a[1]*b[0]<0) throw new NotSupportedException("鏡像 HEIC 暫用 WIC");
                }
                double angle; if(!Double.TryParse(S(side,"rotation"),NumberStyles.Float,CultureInfo.InvariantCulture,out angle)) throw new NotSupportedException("無法判定 HEIC 方向");
                int rotation=((int)Math.Round(-angle)%360+360)%360;
                if(rotation%90!=0) throw new NotSupportedException("非直角旋轉 HEIC 暫用 WIC");
                return rotation;
            }
            return 0;
        }
        public static HeicPlan Build(Dictionary<string,object> root,int edge,long primaryItem=-1) {
            var streams=Rows(Get(root,"streams")).Where(x=>S(x,"codec_type")=="video").ToArray();
            var groups=Rows(Get(root,"stream_groups")).ToArray();
            var grids=groups.Where(g=>Rows(Get(g,"components")).Any(c=>N(c,"nb_tiles")>0)).ToArray();
            var primary=grids.Where(g=>primaryItem>=0?Id(g)==primaryItem:N(Obj(Get(g,"disposition")),"default")==1).ToArray();
            Dictionary<string,object> group=primary.Length==1?primary[0]:grids.Length==1?grids[0]:null;
            var plan=new HeicPlan(); int rotation=0; var graph=new StringBuilder();
            if(group!=null) {
                var comp=Rows(Get(group,"components")).First(c=>N(c,"nb_tiles")>0);
                var tileRows=Rows(Get(comp,"tiles")).ToArray();
                if(tileRows.Length==0) tileRows=Rows(Get(comp,"subcomponents")).ToArray();
                var members=Rows(Get(group,"streams")).ToArray();
                if(tileRows.Length!=N(comp,"nb_tiles") || tileRows.Length<1 || tileRows.Length>64) throw new NotSupportedException("HEIC 分塊結構／分塊數不支援");
                plan.Width=N(comp,"width"); plan.Height=N(comp,"height"); plan.Tiles=tileRows.Length;
                int canvasW=N(comp,"coded_width"),canvasH=N(comp,"coded_height"),cropX=N(comp,"horizontal_offset"),cropY=N(comp,"vertical_offset");
                if(canvasW<=0 || canvasH<=0 || (long)canvasW*canvasH>128000000 || cropX<0 || cropY<0 || (long)cropX+plan.Width>canvasW || (long)cropY+plan.Height>canvasH) throw new NotSupportedException("HEIC 畫布超出限制");
                var layouts=new List<string>(); var rectangles=new List<int[]>(); var used=new HashSet<int>(); long decodedPixels=0;
                for(int i=0;i<tileRows.Length;i++) {
                    var tile=tileRows[i]; int local=N(tile,"stream_index",-1);
                    if(local<0 || local>=members.Length) throw new NotSupportedException("HEIC 分塊索引無效");
                    var stream=members[local]; CheckStream(stream); int index=N(stream,"index",-1);
                    if(index<0 || !used.Add(index)) throw new NotSupportedException("HEIC 重複分塊需使用 WIC");
                    int x=N(tile,"tile_horizontal_offset",-1),y=N(tile,"tile_vertical_offset",-1),w=N(stream,"width"),h=N(stream,"height");
                    if(x<0 || y<0 || w<=0 || h<=0 || (long)x+w>canvasW || (long)y+h>canvasH) throw new NotSupportedException("HEIC 分塊超出畫布");
                    foreach(var r in rectangles) if(x<r[0]+r[2] && x+w>r[0] && y<r[1]+r[3] && y+h>r[1]) throw new NotSupportedException("重疊 HEIC 分塊暫用 WIC");
                    rectangles.Add(new [] {x,y,w,h});
                    decodedPixels+=(long)w*h; if(decodedPixels>128000000) throw new NotSupportedException("HEIC 分塊像素超出限制");
                    string format=S(stream,"pix_fmt")=="yuv420p10le"?"p010le":"nv12";
                    graph.Append("[0:").Append(index).Append("]hwdownload,format=").Append(format).Append(",format=bgra[t").Append(i).Append("];");
                    layouts.Add(x+"_"+y);
                }
                if(decodedPixels!=(long)canvasW*canvasH) throw new NotSupportedException("非完整方格 HEIC 畫布暫用 WIC");
                if(plan.Tiles==1) graph.Append("[t0]null");
                else { for(int i=0;i<plan.Tiles;i++) graph.Append("[t").Append(i).Append("]"); graph.Append("xstack=inputs=").Append(plan.Tiles).Append(":layout=").Append(String.Join("|",layouts)).Append(":fill=black"); }
                graph.Append(",crop=").Append(plan.Width).Append(':').Append(plan.Height).Append(':').Append(cropX).Append(':').Append(cropY).Append(":exact=1");
                rotation=Rotation(comp); if(rotation==0) rotation=Rotation(group);
                graph.Append(RotateFilter(rotation));
                if(rotation==90 || rotation==270) { int swap=plan.Width; plan.Width=plan.Height; plan.Height=swap; }
                Size(plan,edge);
                graph.Append(",scale=").Append(plan.OutputWidth).Append(':').Append(plan.OutputHeight).Append(":flags=bilinear,format=bgra[out]");
            } else {
                if(groups.Length>0) throw new NotSupportedException("未知或有歧義的 HEIC 合成結構");
                var defaults=streams.Where(x=>primaryItem>=0?Id(x)==primaryItem:N(Obj(Get(x,"disposition")),"default")==1).ToArray();
                var stream=defaults.Length==1?defaults[0]:streams.Length==1?streams[0]:null;
                if(stream==null) throw new NotSupportedException("無法確定 HEIC 主要影像");
                CheckStream(stream); plan.Width=N(stream,"width"); plan.Height=N(stream,"height"); plan.Tiles=1;
                rotation=Rotation(stream); if(rotation==90 || rotation==270) { int swap=plan.Width; plan.Width=plan.Height; plan.Height=swap; }
                Size(plan,edge); int outW=plan.OutputWidth,outH=plan.OutputHeight;
                if(rotation==90 || rotation==270) { int swap=outW; outW=outH; outH=swap; }
                // CUDA resize before transfer; NV12 needs even dimensions. Final exact scaling/crop is CPU.
                int gpuW=Math.Max(2,(outW+1)/2*2),gpuH=Math.Max(2,(outH+1)/2*2);
                graph.Append("[0:").Append(N(stream,"index")).Append("]scale_cuda=").Append(gpuW).Append(':').Append(gpuH).Append(":format=nv12,hwdownload,format=nv12,format=bgra").Append(RotateFilter(rotation));
                graph.Append(",scale=").Append(plan.OutputWidth).Append(':').Append(plan.OutputHeight).Append(":flags=bilinear[out]"); plan.CudaResize=true;
            }
            plan.Filter=graph.ToString(); return plan;
        }
        static long Id(Dictionary<string,object> row) { string text=S(row,"id"); long id;
            return text.StartsWith("0x")?Int64.TryParse(text.Substring(2),NumberStyles.HexNumber,CultureInfo.InvariantCulture,out id)?id:-1:Int64.TryParse(text,out id)?id:-1;
        }
        public static long ReadPrimary(string path) {
            using(var stream=File.OpenRead(path)) using(var reader=new BinaryReader(stream)) {
                CheckAuxiliary(reader,stream.Length); stream.Position=0; return FindPrimary(reader,stream.Length,false);
            }
        }
        static void CheckAuxiliary(BinaryReader reader,long end) {
            var stream=reader.BaseStream;
            while(stream.Position+8<=end) {
                long start=stream.Position; ulong size=Big(reader,4); string type=Encoding.ASCII.GetString(reader.ReadBytes(4)); long header=8;
                if(size==1) { size=Big(reader,8);header=16; } else if(size==0) size=(ulong)(end-start);
                if(size<(ulong)header || size>(ulong)(end-start)) throw new InvalidDataException("HEIC box 邊界無效");
                if(type=="meta") {
                    long bytes=(long)size-header; if(bytes>16*1024*1024) throw new NotSupportedException("HEIC metadata 過大");
                    string metadata=Encoding.ASCII.GetString(reader.ReadBytes((int)bytes));
                    if(metadata.Contains("urn:mpeg:hevc:2015:auxid:1\0") || metadata.Contains("urn:mpeg:mpegB:cicp:systems:auxiliary:alpha")) throw new NotSupportedException("透明 HEIC 暫用 WIC，避免遺失 alpha");
                }
                stream.Position=start+(long)size;
            }
        }
        static ulong Big(BinaryReader reader,int count) { ulong n=0;for(int i=0;i<count;i++)n=(n<<8)|reader.ReadByte();return n; }
        static long FindPrimary(BinaryReader reader,long end,bool meta) {
            var stream=reader.BaseStream;
            while(stream.Position+8<=end) {
                long start=stream.Position; ulong size=Big(reader,4); string type=Encoding.ASCII.GetString(reader.ReadBytes(4)); long header=8;
                if(size==1) { size=Big(reader,8);header=16; } else if(size==0) size=(ulong)(end-start);
                if(size<(ulong)header || size>(ulong)(end-start)) throw new InvalidDataException("HEIC box 邊界無效");
                long next=start+(long)size;
                if(type=="meta" && !meta && stream.Position+4<=next) { stream.Position+=4;long found=FindPrimary(reader,next,true);if(found>=0)return found; }
                else if(type=="pitm" && meta && stream.Position+6<=next) {
                    int version=reader.ReadByte(); stream.Position+=3;
                    if(version>1 || stream.Position+(version==0?2:4)>next) throw new InvalidDataException("HEIC primary item 無效");
                    return (long)Big(reader,version==0?2:4);
                }
                stream.Position=next;
            }
            return -1;
        }
        static string RotateFilter(int rotation) { return rotation==90?",transpose=clock":rotation==180?",hflip,vflip":rotation==270?",transpose=cclock":""; }
        static void Size(HeicPlan p,int edge) {
            if(p.Width<=0 || p.Height<=0 || (long)p.Width*p.Height>(edge==0?64000000L:128000000L)) throw new NotSupportedException("HEIC 圖片尺寸超出限制");
            double scale=edge<=0?1:Math.Min(1,(double)edge/Math.Max(p.Width,p.Height));
            p.OutputWidth=Math.Max(1,(int)Math.Round(p.Width*scale));p.OutputHeight=Math.Max(1,(int)Math.Round(p.Height*scale));
        }
    }
}
