using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Linq;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace BlinkView {
    sealed class InspectedPhotoInfo {
        public string DisplayPath="";
        public string Format="";
        public int Width,Height;
        public long FileBytes=-1;
        public string DateTaken="";
        public string Camera="",Lens="",ExposureSummary="",Software="",ColorSpace="";
        public bool HasGps;
        public double Latitude,Longitude;
        public bool HasAiInfo;
        public string AiSource="";
        public string AiPositive="";
        public string AiNegative="";
        public string AiSettings="";
        public string AiRaw="";
        public string PdfReadingText;
        public Dictionary<string,string> ShootingSettings;
    }

    static class PhotoInspector {
        public static InspectedPhotoInfo Inspect(string path,Picture loaded) {
            var info=new InspectedPhotoInfo { DisplayPath=path??"" };
            if(String.IsNullOrEmpty(path)) return info;
            if(loaded!=null) {
                info.Width=loaded.Width;
                info.Height=loaded.Height;
            }
            if(PdfSource.IsEntry(path)) {
                info.Format="PDF";
                if(loaded!=null&&loaded.PdfReadingPlan!=null&&loaded.PdfReadingPlan.IsTextConverted)info.PdfReadingText=loaded.PdfReadingPlan.Text;
                long? pdfSize=PdfSource.Size(path);
                if(pdfSize.HasValue) info.FileBytes=pdfSize.Value;
                return info;
            }
            if(ArchiveSource.IsEntry(path)) {
                using(var lease=ArchiveSource.Materialize(path)) {
                    PopulateFromFile(lease.Path,Path.GetExtension(ArchiveSource.Label(path)),info);
                }
                return info;
            }
            PopulateFromFile(path,Path.GetExtension(path),info);
            return info;
        }

        static void PopulateFromFile(string realPath,string extHint,InspectedPhotoInfo info) {
            try {
                var fi=new FileInfo(realPath);
                if(!fi.Exists) return;
                info.FileBytes=fi.Length;
                string ext=(String.IsNullOrEmpty(extHint)?fi.Extension:extHint)??"";
                info.Format=ext.TrimStart('.').ToUpperInvariant();

                DateTime? dt=PhotoDates.Read(realPath);
                if(dt.HasValue) info.DateTaken=dt.Value.ToString("yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture);
                info.ExposureSummary=PhotoExif.Read(realPath);

                // 1. Read WIC metadata (dimensions, camera/software/GPS/EXIF UserComment)
                try {
                    using(var fs=new FileStream(realPath,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)) {
                        var dec=BitmapDecoder.Create(fs,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None);
                        if(dec.Frames.Count>0) {
                            var frame=dec.Frames[0];
                            if(info.Width<=0||info.Height<=0) {
                                info.Width=frame.PixelWidth;
                                info.Height=frame.PixelHeight;
                            }
                            var meta=frame.Metadata as BitmapMetadata;
                            if(meta!=null) ExtractWicMetadata(meta,info);
                        }
                    }
                } catch { }

                // 2. Read PNG text chunks (tEXt / iTXt / zTXt) for Stable Diffusion / ComfyUI / NovelAI
                if(ext.Equals(".png",StringComparison.OrdinalIgnoreCase) && fi.Length<=256L*1024*1024) {
                    TryExtractPngChunks(realPath,info);
                }
                // 3. Read WebP EXIF chunk if WIC didn't expose AI UserComment
                if(!info.HasAiInfo && ext.Equals(".webp",StringComparison.OrdinalIgnoreCase) && fi.Length<=128L*1024*1024) {
                    TryExtractWebpText(realPath,info);
                }
            } catch { }
        }

        static void ExtractWicMetadata(BitmapMetadata meta,InspectedPhotoInfo info) {
            string make=QueryStr(meta,"/app1/ifd/{ushort=271}","/ifd/{ushort=271}");
            string model=QueryStr(meta,"/app1/ifd/{ushort=272}","/ifd/{ushort=272}");
            if(model.Length>0) info.Camera=make.Length>0&&!model.StartsWith(make,StringComparison.OrdinalIgnoreCase)?make+" "+model:model;
            else if(make.Length>0) info.Camera=make;

            info.Lens=QueryStr(meta,"/app1/ifd/exif/{ushort=42036}","/ifd/exif/{ushort=42036}","/xmp/aux:Lens");
            info.Software=QueryStr(meta,"/app1/ifd/{ushort=305}","/ifd/{ushort=305}","/xmp/xmp:CreatorTool");

            object csObj=QueryObj(meta,"/app1/ifd/exif/{ushort=40961}","/ifd/exif/{ushort=40961}");
            if(csObj!=null) {
                int cs;
                if(Int32.TryParse(Convert.ToString(csObj,CultureInfo.InvariantCulture),out cs))
                    info.ColorSpace=cs==1?"sRGB":cs==65535?"EXIF 未指定色域":("EXIF #"+cs);
            }

            // GPS
            double lat,lon;
            if(TryReadGpsCoord(meta,"/app1/ifd/gps/{ushort=2}","/ifd/gps/{ushort=2}",QueryStr(meta,"/app1/ifd/gps/{ushort=1}","/ifd/gps/{ushort=1}"),out lat) &&
               TryReadGpsCoord(meta,"/app1/ifd/gps/{ushort=4}","/ifd/gps/{ushort=4}",QueryStr(meta,"/app1/ifd/gps/{ushort=3}","/ifd/gps/{ushort=3}"),out lon)) {
                if(!(Math.Abs(lat)<0.000001 && Math.Abs(lon)<0.000001) && Math.Abs(lat)<=90 && Math.Abs(lon)<=180) {
                    info.HasGps=true;
                    info.Latitude=lat;
                    info.Longitude=lon;
                }
            }

            // EXIF UserComment (37510) / ImageDescription (270) for SD JPEG/WebP
            object uc=QueryObj(meta,"/app1/ifd/exif/{ushort=37510}","/ifd/exif/{ushort=37510}");
            string ucText=DecodeUserComment(uc);
            if(LooksLikeAiMetadata(ucText)) ParseAiText("parameters",ucText,info);
            if(!info.HasAiInfo) {
                string desc=QueryStr(meta,"/app1/ifd/{ushort=270}","/ifd/{ushort=270}");
                if(LooksLikeAiMetadata(desc))
                    ParseAiText("parameters",desc,info);
            }
        }

        static bool LooksLikeAiMetadata(string text) {
            if(String.IsNullOrWhiteSpace(text)) return false;
            if(text.IndexOf("Steps:",StringComparison.OrdinalIgnoreCase)>=0
                || text.IndexOf("Negative prompt:",StringComparison.OrdinalIgnoreCase)>=0
                || text.IndexOf("Sampler:",StringComparison.OrdinalIgnoreCase)>=0
                || text.IndexOf("CFG scale:",StringComparison.OrdinalIgnoreCase)>=0) return true;
            string trimmed=text.TrimStart();
            if(trimmed.StartsWith("{",StringComparison.Ordinal) &&
                (trimmed.IndexOf("\"prompt\"",StringComparison.OrdinalIgnoreCase)>=0
                || trimmed.IndexOf("\"class_type\"",StringComparison.OrdinalIgnoreCase)>=0
                || trimmed.IndexOf("\"uc\"",StringComparison.OrdinalIgnoreCase)>=0
                || trimmed.IndexOf("\"seed\"",StringComparison.OrdinalIgnoreCase)>=0)) return true;
            return false;
        }

        static string DecodeUserComment(object raw) {
            if(raw==null) return "";
            var blob=raw as BitmapMetadataBlob;
            byte[] bytes=blob!=null?blob.GetBlobValue():(raw as byte[]);
            if(bytes!=null && bytes.Length>8) {
                string prefix=Encoding.ASCII.GetString(bytes,0,8);
                if(prefix.StartsWith("UNICODE",StringComparison.OrdinalIgnoreCase)) {
                    // Detect UTF-16BE vs UTF-16LE by checking null byte positions in ASCII range
                    int evenZeros=0,oddZeros=0;
                    int sampleEnd=Math.Min(bytes.Length,40);
                    for(int i=8;i+1<sampleEnd;i+=2) {
                        if(bytes[i]==0 && bytes[i+1]!=0) evenZeros++;
                        else if(bytes[i]!=0 && bytes[i+1]==0) oddZeros++;
                    }
                    var enc=evenZeros>oddZeros?Encoding.BigEndianUnicode:Encoding.Unicode;
                    return enc.GetString(bytes,8,bytes.Length-8).Trim('\0',' ','\r','\n');
                }
                if(prefix.StartsWith("ASCII",StringComparison.OrdinalIgnoreCase))
                    return Encoding.UTF8.GetString(bytes,8,bytes.Length-8).Trim('\0',' ','\r','\n');
                return Encoding.UTF8.GetString(bytes).Trim('\0',' ','\r','\n');
            }
            string str=raw as string;
            return str!=null?str.Trim('\0',' ','\r','\n'):"";
        }

        static bool TryReadGpsCoord(BitmapMetadata meta,string q1,string q2,string refStr,out double degrees) {
            degrees=0;
            object v=QueryObj(meta,q1,q2);
            if(v==null) return false;
            ulong[] arr=v as ulong[];
            if(arr!=null && arr.Length>=3) {
                double d=RationalToDouble(arr[0]);
                double m=RationalToDouble(arr[1]);
                double s=RationalToDouble(arr[2]);
                if(Double.IsNaN(d)||Double.IsNaN(m)||Double.IsNaN(s)) return false;
                degrees=d+m/60.0+s/3600.0;
                if(refStr.Equals("S",StringComparison.OrdinalIgnoreCase)||refStr.Equals("W",StringComparison.OrdinalIgnoreCase))
                    degrees=-degrees;
                return true;
            }
            return false;
        }

        static double RationalToDouble(ulong raw) {
            uint num=(uint)(raw&0xFFFFFFFFUL);
            uint den=(uint)(raw>>32);
            return den==0?0:(double)num/den;
        }

        static object QueryObj(BitmapMetadata meta,params string[] paths) {
            foreach(string q in paths) {
                try { if(meta.ContainsQuery(q)) { var v=meta.GetQuery(q); if(v!=null) return v; } } catch { }
            }
            return null;
        }

        static string QueryStr(BitmapMetadata meta,params string[] paths) {
            object v=QueryObj(meta,paths);
            return v==null?"":Convert.ToString(v,CultureInfo.InvariantCulture).Trim().Trim('\0');
        }

        static void TryExtractPngChunks(string path,InspectedPhotoInfo info) {
            var chunks=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            using(var fs=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)) {
                byte[] sig=new byte[8];
                if(fs.Read(sig,0,8)!=8||sig[0]!=0x89||sig[1]!=0x50||sig[2]!=0x4E||sig[3]!=0x47) return;
                byte[] hdr=new byte[8];
                while(fs.Read(hdr,0,8)==8) {
                    int len=(hdr[0]<<24)|(hdr[1]<<16)|(hdr[2]<<8)|hdr[3];
                    if(len<0||len>16*1024*1024) break;
                    string type=Encoding.ASCII.GetString(hdr,4,4);
                    if(type=="IEND") break;
                    if(type=="tEXt"||type=="iTXt"||type=="zTXt") {
                        byte[] data=new byte[len];
                        if(ReadExact(fs,data,len)!=len) break;
                        fs.Seek(4,SeekOrigin.Current); // CRC
                        string k,val;
                        if(DecodePngTextChunk(type,data,out k,out val) && !String.IsNullOrEmpty(k) && !String.IsNullOrEmpty(val))
                            chunks[k]=val;
                    } else {
                        fs.Seek((long)len+4,SeekOrigin.Current);
                    }
                }
            }
            string paramVal;
            if(chunks.TryGetValue("parameters",out paramVal)) {
                ParseAiText("Stable Diffusion / WebUI",paramVal,info);
                return;
            }
            string commentVal;
            if(chunks.TryGetValue("Comment",out commentVal) && commentVal.TrimStart().StartsWith("{",StringComparison.Ordinal)) {
                string sw; chunks.TryGetValue("Software",out sw);
                if(TryParseNovelAiJson(commentVal,sw,info)) return;
            }
            string promptJson;
            if(chunks.TryGetValue("prompt",out promptJson) && promptJson.TrimStart().StartsWith("{",StringComparison.Ordinal)) {
                if(TryParseComfyUiJson(promptJson,info)) return;
            }
            string workflowJson;
            if(chunks.TryGetValue("workflow",out workflowJson) && workflowJson.TrimStart().StartsWith("{",StringComparison.Ordinal)) {
                info.HasAiInfo=true;
                info.AiSource="ComfyUI Workflow";
                info.AiRaw=workflowJson;
                info.AiSettings=I18n.T("ComfyUI 工作流程 JSON。可在下方複製完整參數匯回 ComfyUI。");
            }
        }

        static int ReadExact(Stream s,byte[] buf,int len) {
            int total=0;
            while(total<len) {
                int n=s.Read(buf,total,len-total);
                if(n<=0) break;
                total+=n;
            }
            return total;
        }

        static bool DecodePngTextChunk(string type,byte[] data,out string keyword,out string text) {
            keyword=null; text=null;
            int nul=Array.IndexOf(data,(byte)0);
            if(nul<=0) return false;
            keyword=Encoding.ASCII.GetString(data,0,nul);
            if(type=="tEXt") {
                int start=nul+1;
                text=DecodeUtf8OrLatin1(data,start,data.Length-start);
                return true;
            }
            if(type=="zTXt") {
                if(nul+2>=data.Length || data[nul+1]!=0) return false;
                // Skip 2-byte zlib header after compression method
                int zStart=nul+4;
                if(zStart>=data.Length) return false;
                using(var ms=new MemoryStream(data,zStart,data.Length-zStart))
                using(var ds=new DeflateStream(ms,CompressionMode.Decompress))
                using(var outMs=new MemoryStream()) {
                    ds.CopyTo(outMs);
                    byte[] raw=outMs.ToArray();
                    text=DecodeUtf8OrLatin1(raw,0,raw.Length);
                    return true;
                }
            }
            if(type=="iTXt") {
                int pos=nul+1;
                if(pos+2>data.Length) return false;
                byte compFlag=data[pos++];
                pos++; // compMethod
                int nulLang=Array.IndexOf(data,(byte)0,pos);
                if(nulLang<0) return false;
                pos=nulLang+1;
                int nulTrans=Array.IndexOf(data,(byte)0,pos);
                if(nulTrans<0) return false;
                pos=nulTrans+1;
                if(pos>data.Length) return false;
                if(compFlag==1) {
                    if(pos+2>=data.Length) return false;
                    using(var ms=new MemoryStream(data,pos+2,data.Length-(pos+2)))
                    using(var ds=new DeflateStream(ms,CompressionMode.Decompress))
                    using(var outMs=new MemoryStream()) {
                        ds.CopyTo(outMs);
                        byte[] raw=outMs.ToArray();
                        text=Encoding.UTF8.GetString(raw);
                        return true;
                    }
                }
                text=Encoding.UTF8.GetString(data,pos,data.Length-pos);
                return true;
            }
            return false;
        }

        static string DecodeUtf8OrLatin1(byte[] data,int offset,int count) {
            if(count<=0) return "";
            try {
                var utf8=new UTF8Encoding(false,true);
                return utf8.GetString(data,offset,count);
            } catch {
                return Encoding.GetEncoding(28591).GetString(data,offset,count);
            }
        }

        static void TryExtractWebpText(string path,InspectedPhotoInfo info) {
            try {
                byte[] bytes=File.ReadAllBytes(path);
                if(bytes.Length<16 || Encoding.ASCII.GetString(bytes,0,4)!="RIFF" || Encoding.ASCII.GetString(bytes,8,4)!="WEBP") return;
                int pos=12;
                while(pos+8<=bytes.Length) {
                    string fourcc=Encoding.ASCII.GetString(bytes,pos,4);
                    int chunkLen=BitConverter.ToInt32(bytes,pos+4);
                    if(chunkLen<0||pos+8+chunkLen>bytes.Length) break;
                    if(fourcc=="EXIF"||fourcc=="XMP ") {
                        string decoded=TryScanUnicodeOrUtf8Parameters(bytes,pos+8,chunkLen);
                        if(decoded.Length>0) {
                            ParseAiText("Stable Diffusion / WebP",decoded,info);
                            if(info.HasAiInfo) return;
                        }
                    }
                    pos+=8+chunkLen+(chunkLen&1);
                }
            } catch { }
        }

        static string TryScanUnicodeOrUtf8Parameters(byte[] buf,int start,int len) {
            byte[] marker=Encoding.ASCII.GetBytes("UNICODE\0");
            for(int i=start;i+marker.Length+8<=start+len;i++) {
                bool match=true;
                for(int j=0;j<marker.Length;j++) if(buf[i+j]!=marker[j]) { match=false; break; }
                if(match) {
                    int rem=start+len-(i+8);
                    byte[] sub=new byte[rem+8];
                    Buffer.BlockCopy(buf,i,sub,0,rem+8);
                    string s=DecodeUserComment(sub);
                    int nul=s.IndexOf('\0');
                    if(nul>0) s=s.Substring(0,nul);
                    if(s.IndexOf("Steps:",StringComparison.OrdinalIgnoreCase)>=0||s.IndexOf("Negative prompt:",StringComparison.OrdinalIgnoreCase)>=0)
                        return s;
                }
            }
            string utf=Encoding.UTF8.GetString(buf,start,len);
            int idx=utf.IndexOf("Steps:",StringComparison.OrdinalIgnoreCase);
            if(idx>0) {
                int head=utf.LastIndexOf('\0',idx);
                int tail=utf.IndexOf('\0',idx);
                string sub=utf.Substring(head>=0?head+1:0,(tail>idx?tail:utf.Length)-(head>=0?head+1:0)).Trim();
                if(sub.Length>8) return sub;
            }
            return "";
        }

        static void ParseAiText(string sourceLabel,string raw,InspectedPhotoInfo info) {
            if(String.IsNullOrWhiteSpace(raw)) return;
            raw=raw.Replace("\r\n","\n").Replace("\r","\n").Trim();
            info.HasAiInfo=true;
            info.AiSource=sourceLabel;
            info.AiRaw=raw;

            int negIdx=raw.IndexOf("\nNegative prompt:",StringComparison.OrdinalIgnoreCase);
            if(negIdx<0 && raw.StartsWith("Negative prompt:",StringComparison.OrdinalIgnoreCase)) negIdx=0;
            int stepsIdx=raw.LastIndexOf("\nSteps:",StringComparison.OrdinalIgnoreCase);
            if(stepsIdx<0 && raw.StartsWith("Steps:",StringComparison.OrdinalIgnoreCase)) stepsIdx=0;

            if(negIdx>=0) {
                info.AiPositive=raw.Substring(0,negIdx).Trim();
                int negStart=negIdx+(raw[negIdx]=='\n'?1:0)+"Negative prompt:".Length;
                if(stepsIdx>negIdx) {
                    info.AiNegative=raw.Substring(negStart,stepsIdx-negStart).Trim();
                    info.AiSettings=raw.Substring(stepsIdx+(raw[stepsIdx]=='\n'?1:0)).Trim();
                } else {
                    info.AiNegative=raw.Substring(negStart).Trim();
                }
            } else if(stepsIdx>=0) {
                info.AiPositive=raw.Substring(0,stepsIdx).Trim();
                info.AiSettings=raw.Substring(stepsIdx+(raw[stepsIdx]=='\n'?1:0)).Trim();
            } else {
                info.AiPositive=raw;
            }
        }

        static bool TryParseNovelAiJson(string json,string software,InspectedPhotoInfo info) {
            try {
                var ser=new JavaScriptSerializer { MaxJsonLength=16*1024*1024 };
                var dict=ser.Deserialize<Dictionary<string,object>>(json);
                if(dict==null) return false;
                object pObj;
                if(!dict.TryGetValue("prompt",out pObj)) return false;
                info.HasAiInfo=true;
                info.AiSource=!String.IsNullOrEmpty(software)?software:"NovelAI";
                info.AiPositive=Convert.ToString(pObj,CultureInfo.InvariantCulture);
                object ucObj;
                if(dict.TryGetValue("uc",out ucObj)) info.AiNegative=Convert.ToString(ucObj,CultureInfo.InvariantCulture);
                var parts=new List<string>();
                foreach(string k in new[]{"steps","sampler","scale","seed","strength","noise"}) {
                    object v;
                    if(dict.TryGetValue(k,out v)&&v!=null) parts.Add(k+": "+Convert.ToString(v,CultureInfo.InvariantCulture));
                }
                info.AiSettings=String.Join(", ",parts);
                info.AiRaw=json;
                return true;
            } catch { return false; }
        }

        static bool TryParseComfyUiJson(string json,InspectedPhotoInfo info) {
            try {
                var ser=new JavaScriptSerializer { MaxJsonLength=16*1024*1024 };
                var nodes=ser.Deserialize<Dictionary<string,object>>(json);
                if(nodes==null||nodes.Count==0) return false;
                var prompts=new List<string>();
                var models=new List<string>();
                var settings=new List<string>();

                foreach(var kv in nodes) {
                    var node=kv.Value as Dictionary<string,object>;
                    if(node==null) continue;
                    object ctObj,inObj;
                    string classType=node.TryGetValue("class_type",out ctObj)?Convert.ToString(ctObj,CultureInfo.InvariantCulture):"";
                    var inputs=node.TryGetValue("inputs",out inObj)?inObj as Dictionary<string,object>:null;
                    if(inputs==null) continue;

                    if(classType.IndexOf("CLIPTextEncode",StringComparison.OrdinalIgnoreCase)>=0 ||
                       classType.IndexOf("Prompt",StringComparison.OrdinalIgnoreCase)>=0) {
                        object tObj;
                        if(inputs.TryGetValue("text",out tObj) && tObj is string) {
                            string t=((string)tObj).Trim();
                            if(t.Length>0 && !prompts.Contains(t)) prompts.Add(t);
                        }
                    }
                    if(classType.IndexOf("CheckpointLoader",StringComparison.OrdinalIgnoreCase)>=0 ||
                       classType.IndexOf("UNETLoader",StringComparison.OrdinalIgnoreCase)>=0) {
                        foreach(string mk in new[]{"ckpt_name","unet_name","model_name"}) {
                            object mObj;
                            if(inputs.TryGetValue(mk,out mObj) && mObj is string) models.Add((string)mObj);
                        }
                    }
                    if(classType.IndexOf("KSampler",StringComparison.OrdinalIgnoreCase)>=0) {
                        foreach(string sk in new[]{"steps","cfg","sampler_name","scheduler","seed","noise_seed","denoise"}) {
                            object sObj;
                            if(inputs.TryGetValue(sk,out sObj) && !(sObj is System.Collections.IEnumerable && !(sObj is string)))
                                settings.Add(sk+": "+Convert.ToString(sObj,CultureInfo.InvariantCulture));
                        }
                    }
                }
                info.HasAiInfo=true;
                info.AiSource="ComfyUI";
                info.AiRaw=json;
                if(prompts.Count>0) info.AiPositive=prompts[0];
                if(prompts.Count>1) info.AiNegative=String.Join("\n---\n",prompts.Skip(1));
                var allMeta=new List<string>();
                if(models.Count>0) allMeta.Add("Model: "+String.Join(", ",models.Distinct()));
                if(settings.Count>0) allMeta.Add(String.Join(", ",settings));
                info.AiSettings=String.Join(" | ",allMeta);
                return true;
            } catch { return false; }
        }
    }

    sealed partial class Viewer {
        Border inspectorPanel;
        Button inspectorCloseBtn;
        TextBlock inspectorHeaderTitle,inspectorStatusMsg;
        StackPanel inspectorBody;
        ScrollViewer inspectorScroll;
        InspectedPhotoInfo inspectorCurrentInfo;
        string inspectorCurrentPath;
        BitmapSource inspectorCurrentPicBitmap;
        int inspectorVersion;
        bool inspectorReadPending,inspectorSourceChanged;
        int inspectorCopyVersion;
        PdfTraditional.PagePlan inspectorPdfPlan;
        PdfTextConversion inspectorPdfConversion;
        CancellationTokenSource inspectorPdfTextJob;
        bool inspectorPdfOriginalExpanded,inspectorPdfDisplayExpanded;

        bool InspectorOpen {
            get { return inspectorPanel!=null && inspectorPanel.Visibility==Visibility.Visible; }
        }

        void InitializeInspector(Grid stage) {
            var drawerBg=new SolidColorBrush(Color.FromArgb(228,16,20,29)); drawerBg.Freeze();
            var drawerBorder=new SolidColorBrush(Color.FromArgb(90,130,165,210)); drawerBorder.Freeze();
            var accent=new SolidColorBrush(Color.FromRgb(126,208,255)); accent.Freeze();
            var headerBg=new SolidColorBrush(Color.FromArgb(180,22,28,40)); headerBg.Freeze();

            var dock=new DockPanel();

            var header=new Border {
                Background=headerBg,
                BorderBrush=drawerBorder,
                BorderThickness=new Thickness(0,0,0,1),
                Padding=new Thickness(14,10,10,10)
            };
            var headerDock=new DockPanel();
            inspectorCloseBtn=new Button {
                Content="✕",
                ToolTip=I18n.T("關閉（I / Esc）"),
                Focusable=false,
                Cursor=Cursors.Hand,
                Padding=new Thickness(8,2,8,2),
                Margin=new Thickness(8,0,0,0),
                Background=Brushes.Transparent,
                Foreground=Brushes.White,
                BorderBrush=drawerBorder,
                BorderThickness=new Thickness(1)
            };
            inspectorCloseBtn.Click+=delegate { CloseInspector(); };
            DockPanel.SetDock(inspectorCloseBtn,Dock.Right);
            headerDock.Children.Add(inspectorCloseBtn);

            inspectorHeaderTitle=new TextBlock {
                Text=I18n.T("圖片資訊"),
                Foreground=accent,
                FontSize=14,
                FontWeight=FontWeights.SemiBold,
                TextTrimming=TextTrimming.CharacterEllipsis,
                VerticalAlignment=VerticalAlignment.Center
            };
            headerDock.Children.Add(inspectorHeaderTitle);
            header.Child=headerDock;
            DockPanel.SetDock(header,Dock.Top);
            dock.Children.Add(header);

            var footer=new Border {
                Background=headerBg,
                BorderBrush=drawerBorder,
                BorderThickness=new Thickness(0,1,0,0),
                Padding=new Thickness(14,7,14,7)
            };
            inspectorStatusMsg=new TextBlock {
                Foreground=Brushes.LightGreen,
                FontSize=12,
                TextWrapping=TextWrapping.Wrap
            };
            footer.Child=inspectorStatusMsg;
            DockPanel.SetDock(footer,Dock.Bottom);
            dock.Children.Add(footer);

            inspectorBody=new StackPanel { Margin=new Thickness(10,8,10,8) };
            inspectorScroll=new ScrollViewer {
                VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
                Focusable=false,
                Content=inspectorBody
            };
            dock.Children.Add(inspectorScroll);

            inspectorPanel=new Border {
                Width=328,
                HorizontalAlignment=HorizontalAlignment.Left,
                VerticalAlignment=VerticalAlignment.Top,
                Margin=new Thickness(12,38,0,16),
                CornerRadius=new CornerRadius(10),
                Background=drawerBg,
                BorderBrush=drawerBorder,
                BorderThickness=new Thickness(1),
                Visibility=Visibility.Collapsed,
                Child=dock
            };
            CommandManager.AddPreviewExecutedHandler(inspectorPanel,delegate(object sender,ExecutedRoutedEventArgs e) {
                if(e.Command!=ApplicationCommands.Copy)return;
                var box=e.OriginalSource as TextBox??Keyboard.FocusedElement as TextBox;
                if(box==null||!box.IsReadOnly||!IsVisualDescendant(box,inspectorPanel))return;
                e.Handled=true;
                CopyInspectorText(box.SelectedText,I18n.T("已複製"));
            });
            stage.SizeChanged+=delegate {
                if(inspectorPanel!=null && stage.ActualHeight>120)
                    inspectorPanel.MaxHeight=Math.Max(220,stage.ActualHeight-56);
            };
            Panel.SetZIndex(inspectorPanel,92);
            stage.Children.Add(inspectorPanel);
            Closed+=delegate {CancelInspectorPdfText();CancelPhotoInfoRead();};
        }

        void RefreshInspectorUiLanguage() {
            if(inspectorCloseBtn!=null) inspectorCloseBtn.ToolTip=I18n.T("關閉（I / Esc）");
            if(InspectorOpen) {
                inspectorPanel.FlowDirection=UiFlowDirection;
                if(inspectorCurrentInfo!=null) RenderInspectorContent(inspectorCurrentInfo,false);
                else if(inspectorHeaderTitle!=null) inspectorHeaderTitle.Text=I18n.T(InspectorLabel(inspectorCurrentPath));
            }
        }

        static string InspectorLabel(string path) {
            return PdfSource.IsEntry(path)?"本頁資訊":"圖片資訊";
        }
        void ShowImageInspector(string explicitTarget=null) {
            if(explicitTarget==null && InspectorOpen) {
                CloseInspector();
                return;
            }
            string target=explicitTarget??FocusedPicture()??InfoTargetPath();
            if(!RequirePictureTarget(target)) return;
            if(stageArea!=null && stageArea.ActualHeight>120)
                inspectorPanel.MaxHeight=Math.Max(220,stageArea.ActualHeight-56);
            inspectorPanel.Visibility=Visibility.Visible;
            inspectorPanel.FlowDirection=UiFlowDirection;
            if(hoverPrevBtn!=null) hoverPrevBtn.Visibility=Visibility.Collapsed;
            Picture matchingPic=PicturePath.Comparer.Equals(target,InfoTargetPath())?InfoTargetPicture():null;
            LoadInspectorAsync(target,matchingPic,true);
            surface.Focus();
        }

        void CloseInspector() {
            if(!InspectorOpen) return;
            CancelInspectorPdfText();
            CancelPhotoInfoRead();photoInfoExpanded=false;
            inspectorPdfOriginalExpanded=inspectorPdfDisplayExpanded=false;
            inspectorReadPending=false;
            inspectorVersion++;
            inspectorPanel.Visibility=Visibility.Collapsed;
            inspectorCurrentInfo=null;
            inspectorCurrentPath=null;
            inspectorCurrentPicBitmap=null;
            inspectorPdfPlan=null;
            inspectorPdfConversion=null;
            surface.Focus();
        }

        FileStamp inspectorStamp;
        void RefreshInspectorIfOpen() {
            if(!InspectorOpen) return;
            string target=FocusedPicture()??InfoTargetPath();
            if(String.IsNullOrEmpty(target)) {
                CancelPhotoInfoRead();CancelInspectorPdfText();
                inspectorReadPending=false;
                inspectorVersion++;
                inspectorCurrentPath=null;
                inspectorCurrentInfo=null;
                inspectorCurrentPicBitmap=null;
                inspectorPdfPlan=null;
                inspectorPdfConversion=null;
                inspectorHeaderTitle.Text=I18n.T("圖片資訊");
                inspectorBody.Children.Clear();
                inspectorStatusMsg.Text="";
                return;
            }
            Picture pic=PicturePath.Comparer.Equals(target,InfoTargetPath())?InfoTargetPicture():loader.GetBestCached(target);
            var stamp=pic==null?DisplayedStamp(target):pic.SourceStamp;
            bool samePath=PicturePath.Comparer.Equals(target,inspectorCurrentPath)
                &&(inspectorStamp==stamp||FileStamp.Same(inspectorStamp,stamp));
            if(samePath&&(inspectorSourceChanged||inspectorCurrentInfo!=null||(inspectorReadPending&&ReferenceEquals(inspectorCurrentPicBitmap,pic==null?null:pic.Bitmap)))&&
                ReferenceEquals(inspectorPdfPlan,pic==null?null:pic.PdfReadingPlan)&&
                ReferenceEquals(inspectorPdfConversion,PdfSource.IsEntry(target)?loader.PdfTextConversionFor(target):null))return;
            LoadInspectorAsync(target,pic,!samePath);
        }

        void LoadInspectorAsync(string target,Picture pic,bool resetStatus) {
            CancelInspectorPdfText();
            CancelPhotoInfoRead();inspectorCurrentInfo=null;
            inspectorReadPending=true;
            inspectorSourceChanged=false;
            int ticket=++inspectorVersion;
            inspectorCurrentPath=target;
            var expected=inspectorStamp=pic==null?DisplayedStamp(target):pic.SourceStamp;
            inspectorPdfPlan=pic==null?null:pic.PdfReadingPlan;
            inspectorPdfConversion=PdfSource.IsEntry(target)?loader.PdfTextConversionFor(target):null;
            inspectorCurrentPicBitmap=pic!=null?pic.Bitmap:null;
            if(inspectorHeaderTitle!=null)
                inspectorHeaderTitle.Text=ReadingName(target,true);
            if(resetStatus && inspectorStatusMsg!=null)
                inspectorStatusMsg.Text=I18n.T("讀取中…");
            if(resetStatus)inspectorBody.Children.Clear();

            Task.Run(delegate {
                // Inspect uses the displayed dimensions but opens the path for GPS and EXIF.
                // Never combine those values across a replacement, including during a read.
                if(expected==null||!FileStamp.Same(expected,FileStamp.ForPicture(target)))return null;
                var info=PhotoInspector.Inspect(target,pic);
                return FileStamp.Same(expected,FileStamp.ForPicture(target))?info:null;
            }).ContinueWith(delegate(Task<InspectedPhotoInfo> t) {
                var fault=t.IsFaulted?t.Exception:null;
                if(Dispatcher.HasShutdownStarted) return;
                Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(delegate {
                    if(ticket!=inspectorVersion || !InspectorOpen) return;
                    inspectorReadPending=false;
                    if(fault!=null || t.Result==null) {
                        inspectorBody.Children.Clear();
                        inspectorSourceChanged=fault==null;
                        inspectorStatusMsg.Text=I18n.T(inspectorSourceChanged?"檔案已變更或無法核對":"讀取失敗");
                        return;
                    }
                    inspectorCurrentInfo=t.Result;
                    RenderInspectorContent(t.Result,resetStatus);
                }));
            });
        }

        void RenderInspectorContent(InspectedPhotoInfo info,bool clearStatus) {
            var accent=new SolidColorBrush(Color.FromRgb(126,208,255)); accent.Freeze();
            var subtle=new SolidColorBrush(Color.FromRgb(168,182,200)); subtle.Freeze();
            var cardBg=new SolidColorBrush(Color.FromArgb(200,26,32,44)); cardBg.Freeze();
            var cardBorder=new SolidColorBrush(Color.FromArgb(65,140,170,210)); cardBorder.Freeze();
            var boxBg=new SolidColorBrush(Color.FromRgb(14,18,26)); boxBg.Freeze();
            var mono=new FontFamily("Consolas, Segoe UI, Microsoft JhengHei UI");

            if(inspectorHeaderTitle!=null)
                inspectorHeaderTitle.Text=ReadingName(info.DisplayPath,true);
            if(clearStatus && inspectorStatusMsg!=null)
                inspectorStatusMsg.Text=I18n.T("可繼續按 ← / → 瀏覽，資訊即時更新（I / Esc 關閉）");

            inspectorBody.Children.Clear();

            Action<string,string> copyText=(val,msg)=>CopyInspectorText(val,msg);

            Func<string,Action,Button> makeBtn=(label,act)=>{
                var b=new Button {
                    Content=label,Padding=new Thickness(9,4,9,4),Margin=new Thickness(0,0,6,6),
                    Cursor=Cursors.Hand,Focusable=false,FontSize=12
                };
                b.Click+=delegate { act(); };
                return b;
            };

            if(ArchiveSource.IsEntry(info.DisplayPath)) {
                var unlock=ArchivePasswords.CurrentUnlock(ArchiveSource.Container(info.DisplayPath));
                if(unlock!=null)inspectorBody.Children.Add(new TextBlock {
                    Text=PasswordUnlockMessage(unlock),Foreground=accent,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,10)
                });
            }
            if(PdfSource.IsEntry(info.DisplayPath))AddInspectorPdfText(info.DisplayPath,info.PdfReadingText,makeBtn,copyText);

            // 1. Basic & EXIF Card
            var metaCard=new Border {
                Background=cardBg,BorderBrush=cardBorder,BorderThickness=new Thickness(1),
                CornerRadius=new CornerRadius(7),Padding=new Thickness(11,9,11,9),Margin=new Thickness(0,0,0,10)
            };
            var metaStack=new StackPanel();
            metaStack.Children.Add(new TextBlock {
                Text=I18n.T("檔案與拍攝資訊"),FontSize=13.5,FontWeight=FontWeights.SemiBold,Foreground=accent,Margin=new Thickness(0,0,0,6)
            });

            var kvGrid=new Grid();
            kvGrid.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(108) });
            kvGrid.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(1,GridUnitType.Star) });

            Action<string,string> addRow=(k,v)=>{
                if(String.IsNullOrWhiteSpace(v)) return;
                int r=kvGrid.RowDefinitions.Count;
                kvGrid.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });
                var lbl=new TextBlock { Text=k,Foreground=subtle,FontSize=12,Margin=new Thickness(0,2,8,2),TextWrapping=TextWrapping.Wrap };
                var val=new TextBox { Text=v,IsReadOnly=true,AcceptsReturn=true,Foreground=Brushes.White,FontSize=12,
                    TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,2,0,2),Padding=new Thickness(0),
                    BorderThickness=new Thickness(0),Background=Brushes.Transparent,Cursor=Cursors.IBeam };
                Grid.SetRow(lbl,r); Grid.SetColumn(lbl,0);
                Grid.SetRow(val,r); Grid.SetColumn(val,1);
                kvGrid.Children.Add(lbl); kvGrid.Children.Add(val);
            };

            addRow(I18n.T("檔案路徑"),info.DisplayPath);
            if(info.Width>0&&info.Height>0) {
                double mp=(info.Width*(double)info.Height)/1000000.0;
                addRow(I18n.T("影像尺寸"),info.Width+" × "+info.Height+" ("+mp.ToString("0.0",CultureInfo.InvariantCulture)+" MP)"+(info.Format.Length>0?" · "+info.Format:""));
            }
            if(info.FileBytes>=0)
                addRow(I18n.T("檔案大小"),(info.FileBytes/1048576.0).ToString("0.00",CultureInfo.InvariantCulture)+" MiB ("+info.FileBytes.ToString("N0")+" bytes)");
            addRow(I18n.T("拍攝／建立時間"),info.DateTaken);
            addRow(I18n.T("拍攝參數 (EXIF)"),info.ExposureSummary);
            if(info.ExposureSummary.Length==0) {
                addRow(I18n.T("相機型號"),info.Camera);
                addRow(I18n.T("鏡頭"),info.Lens);
            }
            addRow(I18n.T("色彩空間"),I18n.T(info.ColorSpace));
            addRow(I18n.T("建立軟體"),info.Software);
            string coord=info.HasGps?info.Latitude.ToString("0.000000",CultureInfo.InvariantCulture)+", "+
                info.Longitude.ToString("0.000000",CultureInfo.InvariantCulture):null;
            addRow(I18n.T("GPS 拍攝座標"),coord);
            metaStack.Children.Add(kvGrid);

            var metaBtns=new System.Windows.Controls.Primitives.UniformGrid {Columns=info.HasGps?2:1,
                HorizontalAlignment=info.HasGps?HorizontalAlignment.Stretch:HorizontalAlignment.Left,Margin=new Thickness(0,8,0,0)};
            metaBtns.Children.Add(makeBtn(I18n.T("複製完整路徑"),()=>copyText(info.DisplayPath,I18n.T("已複製檔案路徑"))));
            if(info.HasGps) {
                metaBtns.Children.Add(makeBtn(I18n.T("在 Google Maps 開啟地點…"),()=>{
                    try {
                        WebTransfer().OpenMap(coord);
                    } catch(Exception ex) { inspectorStatusMsg.Text=ex.Message; }
                }));
            }
            foreach(Button button in metaBtns.Children) {
                button.Content=new TextBlock {Text=(string)button.Content,TextWrapping=TextWrapping.Wrap,TextAlignment=TextAlignment.Center};
                button.Margin=metaBtns.Children.Count>1?new Thickness(3,0,3,0):new Thickness(0);
            }
            metaStack.Children.Add(metaBtns);
            metaCard.Child=metaStack;
            inspectorBody.Children.Add(metaCard);

            if(!PdfSource.IsEntry(info.DisplayPath)&&PhotoInfoPlugin.Available)AddPhotoInfoSection(info);

            // 3. AI Generation Parameters Card (when present)
            if(info.HasAiInfo) {
                var aiCard=new Border {
                    Background=cardBg,BorderBrush=accent,BorderThickness=new Thickness(1),
                    CornerRadius=new CornerRadius(7),Padding=new Thickness(11,9,11,9),Margin=new Thickness(0,0,0,10)
                };
                var aiStack=new StackPanel();
                aiStack.Children.Add(new TextBlock {
                    Text="✨ "+I18n.T("AI 生圖參數")+(info.AiSource.Length>0?" ("+info.AiSource+")":""),
                    FontSize=13.5,FontWeight=FontWeights.SemiBold,Foreground=accent,Margin=new Thickness(0,0,0,6)
                });

                var aiBtns=new WrapPanel { Margin=new Thickness(0,0,0,6) };
                if(!String.IsNullOrEmpty(info.AiPositive))
                    aiBtns.Children.Add(makeBtn(I18n.T("複製正向 Prompt (C)"),()=>copyText(info.AiPositive,I18n.T("已複製正向 Prompt！"))));
                if(!String.IsNullOrEmpty(info.AiNegative))
                    aiBtns.Children.Add(makeBtn(I18n.T("複製負向 Prompt"),()=>copyText(info.AiNegative,I18n.T("已複製負向 Prompt！"))));
                if(!String.IsNullOrEmpty(info.AiRaw))
                    aiBtns.Children.Add(makeBtn(I18n.T("複製完整生圖參數"),()=>copyText(info.AiRaw,I18n.T("已複製完整生圖參數！"))));
                aiStack.Children.Add(aiBtns);

                Func<string,string,int,StackPanel> makeBox=(title,val,maxH)=>{
                    var sp=new StackPanel { Margin=new Thickness(0,3,0,5) };
                    sp.Children.Add(new TextBlock { Text=title,Foreground=subtle,FontSize=11.5,Margin=new Thickness(0,0,0,2) });
                    sp.Children.Add(new TextBox {
                        Text=val,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,
                        MaxHeight=maxH,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                        Background=boxBg,Foreground=Brushes.White,BorderBrush=cardBorder,
                        FontFamily=mono,FontSize=11.5,Padding=new Thickness(6,5,6,5)
                    });
                    return sp;
                };

                if(!String.IsNullOrEmpty(info.AiPositive))
                    aiStack.Children.Add(makeBox(I18n.T("正向提示詞 (Prompt)"),info.AiPositive,120));
                if(!String.IsNullOrEmpty(info.AiNegative))
                    aiStack.Children.Add(makeBox(I18n.T("負向提示詞 (Negative Prompt)"),info.AiNegative,85));
                if(!String.IsNullOrEmpty(info.AiSettings))
                    aiStack.Children.Add(makeBox(I18n.T("模型與採樣參數 (Seed / Steps / CFG / Model)"),info.AiSettings,75));

                aiCard.Child=aiStack;
                inspectorBody.Children.Add(aiCard);
            }
        }

        void CancelInspectorPdfText() {
            if(inspectorPdfTextJob!=null)inspectorPdfTextJob.Cancel();
            inspectorPdfTextJob=null;
        }

        Expander CreateInspectorPdfTextSection(string header,Func<string,Action,Button> makeBtn,Action<string,string> copyText,
            out Action<string,string> update) {
            var text=new TextBox {IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,
                MaxHeight=250,Padding=new Thickness(7),VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                FlowDirection=FlowDirection.LeftToRight,Visibility=Visibility.Collapsed};
            var status=new TextBlock {TextWrapping=TextWrapping.Wrap,Foreground=Brushes.LightGray,Margin=new Thickness(0,3,0,6)};
            var copy=makeBtn(I18n.T("複製本頁文字"),()=>copyText(text.Text,I18n.T("已複製本頁文字")));
            UIElement actionHost=copy;
            if(GoogleTranslationPlugin.Available) {
                var actions=new WrapPanel {Margin=new Thickness(0,6,0,0)};
                actions.Children.Add(copy);
                foreach(string target in TranslationTargets()) {
                    string t=target;
                    var trBtn=makeBtn(I18n.F("翻譯成{0}",TargetName(t)),()=>{
                        if(!String.IsNullOrWhiteSpace(text.Text))TranslatePdfSelection(t,text.Text);
                    });
                    trBtn.Margin=new Thickness(6,0,0,0);
                    actions.Children.Add(trBtn);
                }
                actionHost=actions;
            }
            actionHost.Visibility=Visibility.Collapsed;
            var area=new StackPanel {Margin=new Thickness(0,6,0,0)};
            area.Children.Add(status);area.Children.Add(text);area.Children.Add(actionHost);
            update=(value,message)=>{
                text.Text=value??String.Empty;
                text.Visibility=actionHost.Visibility=value!=null?Visibility.Visible:Visibility.Collapsed;
                status.Text=message??String.Empty;
                status.Visibility=message!=null?Visibility.Visible:Visibility.Collapsed;
            };
            return new Expander {Header=header,Content=area,Foreground=Brushes.White,
                Margin=new Thickness(0,0,0,10)};
        }

        void AddInspectorPdfText(string path,string readingText,Func<string,Action,Button> makeBtn,Action<string,string> copyText) {
            CancelInspectorPdfText();
            bool converting=inspectorPdfConversion!=null;
            Action<string,string> updateOriginal;
            var original=CreateInspectorPdfTextSection(converting?I18n.T("本頁文字（原文）"):I18n.T("本頁文字"),makeBtn,copyText,out updateOriginal);
            Expander display=null;
            Action<string,string> updateDisplay=null;
            if(converting) {
                display=CreateInspectorPdfTextSection(I18n.T("本頁文字（顯示）"),makeBtn,copyText,out updateDisplay);
                if(readingText!=null)updateDisplay(readingText,null);
            }

            bool originalRead=false;
            Action<string,string> updateExtractedText=(value,message)=>{
                updateOriginal(value,message);
                if(display!=null&&readingText==null)updateDisplay(value,message);
            };
            Action loadOriginal=async delegate {
                if(originalRead||inspectorPdfTextJob!=null)return;
                var job=new CancellationTokenSource();inspectorPdfTextJob=job;
                Func<bool> stillCurrent=()=>inspectorPdfTextJob==job&&!job.IsCancellationRequested;
                try {
                    updateExtractedText(null,I18n.T("讀取中…"));
                    var value=await Task.Run(()=>PdfTraditional.ExtractText(path,job.Token),job.Token);
                    if(!stillCurrent())return;
                    originalRead=true;
                    if(String.IsNullOrWhiteSpace(value))updateExtractedText(null,I18n.T("這一頁沒有可擷取的 PDF 文字。"));
                    else updateExtractedText(value,null);
                } catch(OperationCanceledException) { }
                catch(PdfTextRestrictedException) {
                    if(stillCurrent()) {
                        originalRead=true;
                        updateExtractedText(null,I18n.T("文件權限禁止擷取文字。"));
                    }
                }
                catch(Exception ex) {
                    if(!stillCurrent())return;
                    updateExtractedText(null,I18n.T("讀取失敗"));
                    AppLog.Write("PDF text","Could not read the current page",ex);
                } finally {
                    if(inspectorPdfTextJob==job)inspectorPdfTextJob=null;
                    job.Dispose();
                }
            };
            original.Expanded+=delegate {inspectorPdfOriginalExpanded=true;loadOriginal();};
            original.Collapsed+=delegate {
                inspectorPdfOriginalExpanded=false;
                if(display==null||readingText!=null||!display.IsExpanded)CancelInspectorPdfText();
            };
            inspectorBody.Children.Add(original);
            original.IsExpanded=inspectorPdfOriginalExpanded;
            if(display!=null) {
                display.Expanded+=delegate {inspectorPdfDisplayExpanded=true;if(readingText==null)loadOriginal();};
                display.Collapsed+=delegate {
                    inspectorPdfDisplayExpanded=false;
                    if(readingText==null&&!original.IsExpanded)CancelInspectorPdfText();
                };
                inspectorBody.Children.Add(display);
                display.IsExpanded=inspectorPdfDisplayExpanded;
            }
        }

        Action<IntPtr,string> writeClipboardText=ClipboardText.Write;
        static Action CheckedTextWriter(IntPtr owner,string text,Action<IntPtr,string> write,uint sequence,Func<uint> current) {
            return delegate {
                ClipboardPictureData.CheckSequence(sequence,current(),System.Threading.CancellationToken.None);
                if(write==ClipboardText.Write)ClipboardText.WriteIfCurrent(owner,text,sequence);
                else write(owner,text);
            };
        }

        async void CopyInspectorText(string text,string success,bool toast=false) {
            if(String.IsNullOrEmpty(text))return;
            int ticket=++inspectorCopyVersion,view=inspectorVersion;
            Func<bool> isCurrent=()=>InspectorOpen&&ticket==inspectorCopyVersion&&view==inspectorVersion;
            CancelClipboardImage();
            var owner=new System.Windows.Interop.WindowInteropHelper(this).Handle;
            var write=CheckedTextWriter(owner,text,writeClipboardText,ClipboardPictureData.Sequence(),ClipboardPictureData.Sequence);
            var error=await WriteInspectorClipboardAsync(write,isCurrent);
            if(!isCurrent()||error is OperationCanceledException)return;
            if(error==null) {
                inspectorStatusMsg.Text=success;
                if(toast)Notice(success);
            } else {
                AppLog.Write("Clipboard","Failed to copy inspector text (0x"+error.HResult.ToString("X8")+").",error);
                inspectorStatusMsg.Text=I18n.T(error.HResult==ClipboardText.CannotOpen?
                    "目前無法開啟剪貼簿，請稍後再試。":"複製失敗");
            }
        }

        static async Task<Exception> WriteInspectorClipboardAsync(Action write,Func<bool> isCurrent) {
            // Let the dispatcher run between attempts to acquire the clipboard.
            const int attempts=4;
            for(int i=1;isCurrent();i++) {
                try {
                    write();
                    return null;
                } catch(ExternalException ex) {
                    if(ex.HResult!=ClipboardText.CannotOpen||i>=attempts)return ex;
                } catch(Exception ex) {return ex;}
                await Task.Delay(60*i);
            }
            return null;
        }

        static bool IsVisualDescendant(DependencyObject child,DependencyObject ancestor) {
            DependencyObject cur=child;
            while(cur!=null) {
                if(Object.ReferenceEquals(cur,ancestor)) return true;
                cur=VisualTreeHelper.GetParent(cur);
            }
            return false;
        }

        bool HandleInspectorKey(KeyEventArgs e) {
            if(!InspectorOpen || menuActive || cropActive || FileSearchOpen || renameDialogOpen) return false;
            if(e.Key==Key.Escape && Keyboard.Modifiers==ModifierKeys.None) {
                CloseInspector();
                e.Handled=true;
                return true;
            }
            if(e.Key==Key.I && Keyboard.Modifiers==ModifierKeys.None && !e.IsRepeat) {
                var editable=Keyboard.FocusedElement as TextBox;
                if(editable!=null&&!editable.IsReadOnly&&IsVisualDescendant(editable,inspectorPanel))return false;
                CloseInspector();
                e.Handled=true;
                return true;
            }
            if(Keyboard.Modifiers==ModifierKeys.None &&
               (e.Key==Key.Left || e.Key==Key.Right || e.Key==Key.Up || e.Key==Key.Down || e.Key==Key.PageUp || e.Key==Key.PageDown)) {
                var focusedBox=Keyboard.FocusedElement as TextBox;
                if(focusedBox!=null && focusedBox.IsReadOnly && IsVisualDescendant(focusedBox,inspectorPanel)) {
                    if(focusedBox.AcceptsReturn)return false;
                    surface.Focus();
                    return false;
                }
            }
            if(e.Key==Key.C && Keyboard.Modifiers==ModifierKeys.None && !e.IsRepeat &&
               inspectorCurrentInfo!=null && inspectorCurrentInfo.HasAiInfo && !String.IsNullOrEmpty(inspectorCurrentInfo.AiPositive)) {
                var tb=Keyboard.FocusedElement as TextBox;
                if(tb==null || tb.SelectionLength==0) {
                    CopyInspectorText(inspectorCurrentInfo.AiPositive,I18n.T("已複製正向 Prompt！"),true);
                    e.Handled=true;
                    return true;
                }
            }
            return false;
        }
    }
}
