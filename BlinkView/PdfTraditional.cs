using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BlinkView {
    // The scanner and the PDFium geometry pass must consume identical, non-overlapping spans.
    sealed class PdfTerms {
        public readonly string[] Words;
        public PdfTerms(string query) {
            var terms=new List<string>();
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var word=new StringBuilder();
            bool quoted=false;
            foreach(char ch in query??String.Empty) {
                if(ch=='"'||ch=='“'||ch=='”'){quoted=!quoted;continue;}
                if(!quoted&&(Char.IsWhiteSpace(ch)||ch=='|'||ch=='｜')) {
                    if(word.Length>0&&seen.Add(word.ToString()))terms.Add(word.ToString());
                    word.Clear();
                } else word.Append(ch);
            }
            if(word.Length>0&&seen.Add(word.ToString()))terms.Add(word.ToString());
            Words=terms.ToArray();
        }

        public struct Hit {public int Start,Length,ColorIndex;}
        public IEnumerable<Hit> Matches(string text,CancellationToken token) {
            if(Words.Length==0)yield break;
            var next=new int[Words.Length];
            for(int i=0;i<next.Length;i++)next[i]=-2;
            int cursor=0;
            while(cursor<text.Length) {
                token.ThrowIfCancellationRequested();
                int best=-1;
                for(int i=0;i<Words.Length;i++) {
                    if(next[i]!=-1&&next[i]<cursor)next[i]=PdfTraditional.FindOriginalText(text,Words[i],cursor);
                    if(next[i]>=0&&(best<0||next[i]<next[best]||
                        next[i]==next[best]&&Words[i].Length>Words[best].Length))best=i;
                }
                if(best<0)yield break;
                yield return new Hit {Start=next[best],Length=Words[best].Length,ColorIndex=best};
                cursor=next[best]+Words[best].Length;
            }
        }
    }

    enum PdfTextRule { Original, Taiwan, TaiwanPhrases, Simplified, Japanese, Portuguese }

    sealed class PdfTextConversion {
        public readonly PdfTextRule Rule;
        public readonly Func<string,CancellationToken,string> Convert;
        public readonly Func<string,CancellationToken,string> ConvertFallback;
        public readonly Func<bool> MissingRuntime;

        public PdfTextConversion(PdfTextRule rule,Func<string,CancellationToken,string> convert,
            Func<string,CancellationToken,string> fallback=null,Func<bool> missingRuntime=null) {
            MissingRuntime=missingRuntime;
            ConvertFallback=fallback;
            Rule=rule;Convert=convert;
        }
    }

    sealed class PdfTextRestrictedException : IOException {}

    // This is a display variant. PDFium only edits its in-memory page; the source is opened read-only.
    static partial class PdfTraditional {
        const string Library="pdfium.dll";
        // One final WPF image must fit the supported surface dimensions. PDFium
        // can draw it in horizontal bands, including form widgets, at the same scale.
        public const long MaxRasterBytes=4L*PdfSource.MaxDirectRasterSide*PdfSource.MaxDirectRasterSide;
        static readonly object nativeGate=new object();
        static readonly int[] nativeWaiters=new int[3];
        static bool nativeBusy;
        static bool discardNativeDocument;
        static NativeDocument nativeDocument;
        const int NativeIdleMilliseconds=15000,NativeUseLimit=64;
        static readonly Timer nativeIdleTimer=new Timer(ExpireNativeDocument,null,Timeout.Infinite,Timeout.Infinite);
        static readonly string nativePath=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"native","pdfium",Library);
        static readonly Lazy<Dictionary<string,FontFamily>> installedReadingFamilies=
            new Lazy<Dictionary<string,FontFamily>>(FindInstalledReadingFamilies);
        internal const int MaxReadingFont=5;
        static readonly Lazy<Typeface[]> readingFonts=new Lazy<Typeface[]>(FindReadingFonts);
        static bool initialized;

        static Dictionary<string,FontFamily> FindInstalledReadingFamilies() {
            var result=new Dictionary<string,FontFamily>(StringComparer.OrdinalIgnoreCase);
            foreach(var family in Fonts.SystemFontFamilies) {
                AddReadingFamily(result,family.Source,family);
                foreach(string name in family.FamilyNames.Values)
                    AddReadingFamily(result,name,family);
            }
            // PDFs can name the same face by its PostScript name instead of its Windows family.
            FontFamily kai,song;
            if(!result.ContainsKey("DFKaiShu-SB-Estd-BF")&&result.TryGetValue("DFKai-SB",out kai))
                result.Add("DFKaiShu-SB-Estd-BF",kai);
            if(!result.ContainsKey("STSong-Light")&&result.TryGetValue("STSong",out song))
                result.Add("STSong-Light",song);
            return result;
        }

        static void AddReadingFamily(Dictionary<string,FontFamily> map,string name,FontFamily family) {
            if(String.IsNullOrEmpty(name))return;
            if(!map.ContainsKey(name))map.Add(name,family);
            string compact=name.Replace(" ",String.Empty);
            if(compact.Length!=name.Length&&!map.ContainsKey(compact))map.Add(compact,family);
        }

        internal static bool TryResolveReadingFamily(Dictionary<string,FontFamily> installed,string name,out FontFamily family) {
            family=null;
            if(installed==null||String.IsNullOrEmpty(name))return false;
            if(installed.TryGetValue(name,out family))return true;
            string candidate=name.Trim();
            int comma=candidate.IndexOf(',');
            if(comma>0)candidate=candidate.Substring(0,comma).Trim();
            if(installed.TryGetValue(candidate,out family))return true;
            string compact=candidate.Replace(" ",String.Empty);
            if(installed.TryGetValue(compact,out family))return true;
            int dash=compact.LastIndexOf('-');
            if(dash>0&&IsPdfFontStyleSuffix(compact.Substring(dash+1))) {
                string stem=compact.Substring(0,dash);
                if(installed.TryGetValue(stem,out family))return true;
                compact=stem;
            }
            if(compact.EndsWith("PSMT",StringComparison.OrdinalIgnoreCase)&&compact.Length>4&&
                installed.TryGetValue(compact.Substring(0,compact.Length-4),out family))return true;
            if(compact.EndsWith("PS",StringComparison.OrdinalIgnoreCase)&&compact.Length>2&&
                installed.TryGetValue(compact.Substring(0,compact.Length-2),out family))return true;
            if(compact.EndsWith("MT",StringComparison.OrdinalIgnoreCase)&&compact.Length>2&&
                installed.TryGetValue(compact.Substring(0,compact.Length-2),out family))return true;
            return false;
        }

        static bool IsPdfFontStyleSuffix(string suffix) {
            if(String.IsNullOrEmpty(suffix))return false;
            string s=suffix;
            if(s.EndsWith("MT",StringComparison.OrdinalIgnoreCase)&&s.Length>2)s=s.Substring(0,s.Length-2);
            return s.Equals("Regular",StringComparison.OrdinalIgnoreCase)||
                s.Equals("Bold",StringComparison.OrdinalIgnoreCase)||
                s.Equals("Italic",StringComparison.OrdinalIgnoreCase)||
                s.Equals("Oblique",StringComparison.OrdinalIgnoreCase)||
                s.Equals("BoldItalic",StringComparison.OrdinalIgnoreCase)||
                s.Equals("BoldOblique",StringComparison.OrdinalIgnoreCase)||
                s.Equals("Light",StringComparison.OrdinalIgnoreCase)||
                s.Equals("Medium",StringComparison.OrdinalIgnoreCase)||
                s.Equals("Semibold",StringComparison.OrdinalIgnoreCase)||
                s.Equals("DemiBold",StringComparison.OrdinalIgnoreCase);
        }

        static string PdfFontName(IntPtr font,bool family) {
            var bytes=new byte[256];
            var capacity=new UIntPtr((uint)bytes.Length);
            ulong count=(family?FPDFFont_GetFamilyName(font,bytes,capacity):FPDFFont_GetBaseFontName(font,bytes,capacity)).ToUInt64();
            if(count<2||count>(ulong)bytes.Length)return String.Empty;
            string name=Encoding.UTF8.GetString(bytes,0,(int)count-1).Trim();
            if(name.Length>7&&name[6]=='+'&&name.Take(6).All(c=>c>='A'&&c<='Z'))name=name.Substring(7);
            return name;
        }

        static Typeface OriginalReadingFace(IntPtr font) {
            if(font==IntPtr.Zero)return null;
            FontFamily family;
            var installed=installedReadingFamilies.Value;
            if(!TryResolveReadingFamily(installed,PdfFontName(font,true),out family)&&
                !TryResolveReadingFamily(installed,PdfFontName(font,false),out family))return null;
            int angle;
            var style=FPDFFont_GetItalicAngle(font,out angle)!=0&&angle!=0?FontStyles.Italic:FontStyles.Normal;
            int weight=FPDFFont_GetWeight(font);
            return new Typeface(family,style,weight>=600?FontWeights.Bold:FontWeights.Normal,FontStretches.Normal);
        }

        static readonly object fallbackLogGate=new object();
        static readonly HashSet<string> fallbackLogged=new HashSet<string>(StringComparer.Ordinal);
        static void RecordReadingFallback(ReadingPage result,string reason,string detail=null) {
            if(String.IsNullOrEmpty(reason))return;
            string key=String.IsNullOrEmpty(detail)?reason:reason+":"+detail;
            if(result!=null&&String.IsNullOrEmpty(result.FallbackReason))result.FallbackReason=key;
            bool emit;
            lock(fallbackLogGate) {
                if(fallbackLogged.Count>=128)fallbackLogged.Clear();
                emit=fallbackLogged.Add(key);
            }
            if(emit)AppLog.Write("PDF reading","Fallback ("+key+")");
        }

        static bool UseOriginalReadingFaces(IntPtr page,TextRun[] runs,CancellationToken token,out string missingFont) {
            missingFont=null;
            var sources=new Dictionary<IntPtr,Tuple<Typeface,GlyphTypeface>>();
            bool any=false;
            foreach(var run in runs) {
                token.ThrowIfCancellationRequested();
                IntPtr font=FPDFTextObj_GetFont(FPDFPage_GetObject(page,run.Order));
                Tuple<Typeface,GlyphTypeface> source;
                if(!sources.TryGetValue(font,out source)) {
                    var face=OriginalReadingFace(font);
                    GlyphTypeface glyph;
                    if(face!=null&&face.TryGetGlyphTypeface(out glyph))source=Tuple.Create(face,glyph);
                    else if(missingFont==null&&font!=IntPtr.Zero) {
                        string name=PdfFontName(font,true);
                        if(String.IsNullOrEmpty(name))name=PdfFontName(font,false);
                        missingFont=String.IsNullOrEmpty(name)?"unknown":name;
                    }
                    sources.Add(font,source);
                }
                if(source!=null&&run.Converted.All(c=>Char.IsWhiteSpace(c)||source.Item2.CharacterToGlyphMap.ContainsKey(c))) {
                    run.OriginalFace=source.Item1;
                    any=true;
                }
            }
            return any;
        }

        static Typeface[] FindReadingFonts() {
            var installed=Fonts.SystemFontFamilies.ToArray();
            string[][] choices={
                new[]{"Microsoft JhengHei","SimHei"},
                new[]{"SimSun","STSong","Noto Serif TC"},
                new[]{"YouYuan","Yuanti SC","Gen Jyuu Gothic","GenJyuuGothic","源泉圓體"},
                new[]{"DFKai-SB","KaiTi","STKaiti"},
                new[]{"PMingLiU"}
            };
            var result=new Typeface[MaxReadingFont+1];
            for(int i=0;i<choices.Length;i++) {
                foreach(var name in choices[i]) {
                    var family=installed.FirstOrDefault(f=>String.Equals(f.Source,name,StringComparison.OrdinalIgnoreCase)||
                        f.FamilyNames.Values.Any(n=>String.Equals(n,name,StringComparison.OrdinalIgnoreCase)));
                    if(family==null)continue;
                    result[i+1]=new Typeface(family,FontStyles.Normal,FontWeights.Normal,FontStretches.Normal);
                    break;
                }
            }
            return result;
        }
        public static Typeface GetReadingTypeface(int index,string family) {
            if(!String.IsNullOrEmpty(family)) {
                var installed=Fonts.SystemFontFamilies.FirstOrDefault(f=>String.Equals(f.Source,family,StringComparison.OrdinalIgnoreCase));
                return installed==null?null:new Typeface(installed,FontStyles.Normal,FontWeights.Normal,FontStretches.Normal);
            }
            return index>0&&index<=MaxReadingFont?readingFonts.Value[index]:null;
        }
        public static bool IsReadingFontAvailable(int index) {
            return index==0||(index>0&&index<=MaxReadingFont&&readingFonts.Value[index]!=null);
        }

        internal sealed class TextRun {
            public double X,Right,Baseline,Size,Bottom,Top;
            public double OriginX,EmWidth;
            // The first successful paint records the transform for on-demand selection geometry.
            public double PaintX,PaintY,PaintSize,PaintScaleX,PaintWidth,PaintHeight;
            public Rect PaintInk;
            public Color Color;
            public bool Bold,KeepNative;
            public string Text,Converted;
            public Typeface OriginalFace;
            public int Order,LineOffset;
        }
        internal sealed class Decoration { public int Order; public Rect Bounds; }
        sealed class TextLine {
            public readonly List<TextRun> Runs=new List<TextRun>();
            public string Text,Converted;
            public TextRun First {get{return Runs[0];}}
        }
        [StructLayout(LayoutKind.Sequential)] struct PdfMatrix { public float A,B,C,D,E,F; }
        [StructLayout(LayoutKind.Sequential)] internal struct PdfBounds { public float Left,Top,Right,Bottom; }
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int GetBlock(IntPtr state,uint offset,IntPtr dest,uint length);
        [StructLayout(LayoutKind.Sequential)] struct FileAccess { public uint Length; public GetBlock Read; public IntPtr State; }

        public static bool HasRenderer {get{return File.Exists(nativePath);}}

        // A plan has only managed layout data. A later render reopens the same revision and
        // hides the objects by page order, without extracting or converting text again.
        internal sealed class BandGlyphs {
            public int Width,Height;
            public Action<byte[]> Theme;
            public WeakReference Drawing;
        }

        internal sealed class PagePlan {
            public volatile BandGlyphs LastBandGlyphs;
            // Frozen vector text from the final accepted base paint. The PDF backdrop is separate.
            public DrawingGroup BaseGlyphs;
            public Action<byte[]> BaseGlyphTheme;
            public long BaseGlyphBytes;
            public PdfBounds Box;
            public TextRun[] ChangedRuns;
            public Decoration[] Decorations;
            public string Text,Entry;
            public FileStamp Stamp;
            public Typeface Font;
            public bool IsTextConverted;
            public PdfTextRule Rule;
        }
        internal sealed class ReadingPage {
            public bool HasText;
            public bool MissingRuntime;
            public string FallbackReason;
            public PagePlan Plan;
            public BitmapSource Bitmap;
            public int LogicalWidth,LogicalHeight;
        }

        public static ReadingPage ReadPage(string entry,int edge,int preferredWidth,Action<byte[]> theme,PdfTextConversion conversion,CancellationToken token,
            Typeface font=null,PdfSource.RasterViewport viewport=default(PdfSource.RasterViewport)) {
            var stamp=conversion==null&&font==null?null:FileStamp.Read(entry);
            List<TextLine> lines=null;
            var decorations=new List<Decoration>();
            var box=new PdfBounds();
            string readFallback=null;
            var result=WithDocumentPage(entry,token,(doc,page,number)=>{
                if(!CanCopyText(doc))return null;
                IntPtr textPage=FPDFText_LoadPage(page);
                if(textPage==IntPtr.Zero)return null;
                try {
                    if(!HasVisibleTextOnPage(textPage,token))return null;
                    if(stamp!=null) {
                        try {lines=ReadPlanLines(page,textPage,font!=null,decorations,token,out box,out readFallback);}
                        catch(OperationCanceledException) {throw;}
                        catch(OutOfMemoryException) {throw;}
                        catch(Exception ex) {AppLog.Write("PDF reading","Could not read page text",ex);}
                    }
                } finally {FPDFText_ClosePage(textPage);}
                return new ReadingPage {HasText=true};
            });
            if(result!=null&&!String.IsNullOrEmpty(readFallback))RecordReadingFallback(result,readFallback);
            if(result==null||lines==null||lines.Count==0)return result;

            // No native page or object handle leaves a WithDocumentPage callback.
            PagePlan plan;
            try {plan=PreparePage(entry,stamp,box,lines,decorations,conversion,font,token,result);}
            catch(OperationCanceledException) {throw;}
            catch(OutOfMemoryException) {throw;}
            catch(Exception ex) {AppLog.Write("PDF reading","Could not prepare page text",ex);return result;}
            if(plan==null)return result;
            int width,height;
            double pw=plan.Box.Right-plan.Box.Left,ph=plan.Box.Top-plan.Box.Bottom;
            PdfSource.ComputeRenderSize(pw,ph,0,0,edge,out width,out height,preferredWidth);
            result.LogicalWidth=width;result.LogicalHeight=height;
            long basePixels=viewport.PixelLimit>0?Math.Min(viewport.PixelLimit,MaxRasterBytes/4):MaxRasterBytes/4;
            if(viewport.StripBaseBytes>0&&plan.Font!=null&&basePixels<(long)width*height) {
                // Include the reusable drawing in the overview estimate. Do not let
                // dense text squeeze a page below the existing minimum reading width.
                long vectorPixels=ReadingGlyphBytes(plan)/4;
                long minimum=(long)PdfSource.MinPageRenderWidth*PdfSource.MinPageRenderWidth*height/width;
                basePixels=Math.Min(basePixels,Math.Max(minimum,basePixels-vectorPixels));
            }
            double scale=Math.Min(1,Math.Min(Math.Sqrt(basePixels/((double)width*height)),PdfSource.MaxDirectRasterSide/(double)Math.Max(width,height)));
            width=Math.Max(1,(int)Math.Floor(width*scale));height=Math.Max(1,(int)Math.Floor(height*scale));
            int targetWidth,targetHeight;
            if(viewport.TryReadingSize(edge,result.LogicalWidth,result.LogicalHeight,ph/pw,MaxRasterBytes/4,out targetWidth,out targetHeight)) {
                width=targetWidth;height=targetHeight;
            }
            var region=new Int32Rect(0,0,width,height);
            if(!ValidReadingRegion(plan,width,height,region))return result;
            var kept=new List<TextRun>();
            var glyphs=BuildReadingGlyphs(plan,width,height,theme,token,kept);
            if(glyphs==null)return result;
            KeepOriginalRuns(plan,lines,kept);
            if(plan.ChangedRuns.Length==0)return result;
            kept.Clear();

            // Only hiding native objects and rasterizing the backdrop require the PDFium slot.
            var background=ReadBackgroundPixels(region,theme,token,(stride,pixels)=>WithPage(entry,token,page=>{
                if(!FileStamp.Same(stamp,FileStamp.Read(entry)))return false;
                foreach(var run in plan.ChangedRuns) {
                    token.ThrowIfCancellationRequested();
                    if(!HideReadingRun(page,run))kept.Add(run);
                }
                return RenderIntoBuffer(page,width,height,region,stride,pixels,token,IntPtr.Zero);
            }));
            if(background==null)return result;
            if(kept.Count!=0) {
                // A run that PDFium could not hide is already part of the backdrop.
                KeepOriginalRuns(plan,lines,kept);
                if(plan.ChangedRuns.Length==0)return result;
                kept.Clear();
                glyphs=BuildReadingGlyphs(plan,width,height,theme,token,kept);
                if(glyphs==null||kept.Count!=0)return result;
            }
            var visual=new DrawingVisual();
            using(var dc=visual.RenderOpen())
                dc.DrawImage(ComposeReadingBand(background,region,glyphs),new Rect(0,0,width,height));
            token.ThrowIfCancellationRequested();
            var bitmap=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
            bitmap.Render(visual);bitmap.Freeze();
            token.ThrowIfCancellationRequested();
            if(!FileStamp.Same(stamp,FileStamp.Read(entry)))return null;
            // Charge the retained WPF drawing to the same cache as its page. Tiny
            // previews use the on-demand path when their vector layer would cost more.
            long glyphBytes=ReadingGlyphBytes(plan);
            // A small strip overview can still carry the vector layer for the next
            // display-width band. Picture.Bytes charges it together with the bitmap.
            long bitmapBytes=(long)width*height*4;
            if(plan.Font!=null&&(glyphBytes<=bitmapBytes||glyphBytes+bitmapBytes<=viewport.StripBaseBytes)) {
                plan.BaseGlyphs=glyphs;plan.BaseGlyphTheme=theme;plan.BaseGlyphBytes=glyphBytes;
            }
            result.Bitmap=bitmap;result.Plan=plan;
            return result;
        }

        static long ReadingGlyphBytes(PagePlan plan) {
            return 2048L*plan.ChangedRuns.Length+64L*plan.Text.Length;
        }

        public static ImageSource RenderPlan(string entry,PagePlan plan,int width,int height,Action<byte[]> theme,CancellationToken token) {
            return RenderPlanRegion(entry,plan,width,height,new Int32Rect(0,0,width,height),theme,token);
        }

        public static ImageSource RenderPlanRegion(string entry,PagePlan plan,int width,int height,Int32Rect region,Action<byte[]> theme,CancellationToken token) {
            if(plan==null||!String.Equals(entry,plan.Entry,StringComparison.OrdinalIgnoreCase)||
                !FileStamp.Same(plan.Stamp,FileStamp.Read(entry)))return null;
            var result=WithPage(entry,token,page=>RenderPlanOnPage(page,plan,width,height,theme,token,region));
            return FileStamp.Same(plan.Stamp,FileStamp.Read(entry))?result:null;
        }

        public static BitmapSource RenderOriginalPage(string entry,int edge,int preferredWidth,int textPageRenderWidth,int rasterWidth,int rasterHeight,
            bool inspectText,CancellationToken token,PdfSource.RasterViewport viewport,bool allowWidgets,out bool hasText,out Size logicalSize) {
            bool visibleText=false;
            hasText=false;
            logicalSize=Size.Empty;
            Size requested=Size.Empty;
            if(!HasRenderer)return null;
            try {
                var frame=WithDocumentPage(entry,token,(doc,page,number)=>{
                    if(inspectText) {
                        IntPtr textPage=FPDFText_LoadPage(page);
                        if(textPage!=IntPtr.Zero) {
                            try {visibleText=HasVisibleTextOnPage(textPage,token);}
                            finally {FPDFText_ClosePage(textPage);}
                        }
                    }
                    bool widgets;
                    if(!CanRenderOriginalPage(doc,page,allowWidgets,out widgets))return null;
                    double w=FPDF_GetPageWidthF(page)*96.0/72.0,h=FPDF_GetPageHeightF(page)*96.0/72.0;
                    if(!(w>=1.0&&h>=1.0)||Double.IsInfinity(w)||Double.IsInfinity(h))return null;
                    int width,height;
                    int readingWidth=visibleText&&textPageRenderWidth>0?textPageRenderWidth:preferredWidth;
                    PdfSource.ComputeRenderSize(w,h,rasterWidth,rasterHeight,edge,out width,out height,readingWidth);
                    requested=new Size(width,height);
                    if(viewport.Width==0&&viewport.Height==0&&
                        Math.Max(width,height)>PdfSource.MaxDirectRasterSide&&
                        Math.Max(w,h)/Math.Min(w,h)>=TallImagePolicy.LongImageAspectRatioThreshold)return null;
                    var renderViewport=visibleText&&textPageRenderWidth>0&&edge>=PdfSource.ReadingPreviewEdge?
                        new PdfSource.RasterViewport(viewport.Width,0,viewport.PixelLimit):viewport;
                    if((!visibleText&&viewport.ReadingScale<=1)||!viewport.TryReadingSize(edge,width,height,h/w,PdfSource.MaxReadingRasterPixels,out width,out height,visibleText))
                        PdfSource.FitDirectRaster(width,height,renderViewport,out width,out height);
                    var region=new Int32Rect(0,0,width,height);
                    return widgets?RenderWithWidgets(doc,page,number,width,height,region,null,token):
                        RenderBackground(page,width,height,region,null,token);
                });
                token.ThrowIfCancellationRequested();
                hasText=visibleText;
                logicalSize=requested;
                return frame;
            } catch(OperationCanceledException) {throw;}
            catch(OutOfMemoryException) {throw;}
            catch(Exception ex) {
                AppLog.Write("PDFium rendering","Falling back to the Windows renderer",ex);
                hasText=visibleText;
                return null;
            }
        }

        public static BitmapSource RenderOriginalRegion(string entry,int width,int height,Int32Rect region,Action<byte[]> theme,CancellationToken token) {
            if(width<1||height<1||region.X<0||region.Y<0||region.Width<1||region.Height<1||
                region.Width>width-region.X||region.Height>height-region.Y||
                Math.Max(region.Width,region.Height)>PdfSource.MaxDirectRasterSide||
                !HasRenderer)return null;
            var stamp=FileStamp.Read(entry);
            if(stamp==null)return null;
            var result=WithDocumentPage(entry,token,(doc,page,number)=>{
                bool widgets;
                if(!CanRenderOriginalPage(doc,page,true,out widgets))return null;
                return widgets?RenderWithWidgets(doc,page,number,width,height,region,theme,token):
                    RenderBackground(page,width,height,region,theme,token);
            });
            token.ThrowIfCancellationRequested();
            return FileStamp.Same(stamp,FileStamp.Read(entry))?result:null;
        }

        public static string ExtractText(string entry,CancellationToken token) {
            return WithDocumentPage(entry,token,(doc,page,number)=>{
                if(!CanCopyText(doc))throw new PdfTextRestrictedException();
                IntPtr textPage=FPDFText_LoadPage(page);
                if(textPage==IntPtr.Zero)return null;
                try {
                    int count=Math.Min(64000,FPDFText_CountChars(textPage));
                    if(count<=0)return String.Empty;
                    var bytes=new byte[(count*2+1)*2];
                    int copied=FPDFText_GetText(textPage,0,count,bytes);
                    if(copied<=1||copied>bytes.Length/2)return String.Empty;
                    return Encoding.Unicode.GetString(bytes,0,(copied-1)*2).Replace("\0",String.Empty).Trim();
                } finally {FPDFText_ClosePage(textPage);}
            });
        }

        static bool CanCopyText(IntPtr doc) {
            const uint copyContent=0x10;
            return (FPDF_GetDocPermissions(doc)&copyContent)!=0;
        }

        internal static string[] ReadSearchText(string path,int[] pages,CancellationToken token) {
            if(!HasRenderer)return null;
            using(new PdfSource.PriorityScope(PdfSource.RenderPriority.Preload)) {
                return WithDocument(path,token,doc=>{
                    if(!CanCopyText(doc))return null;
                    var result=new string[pages.Length];
                    int pageCount=FPDF_GetPageCount(doc);
                    for(int i=0;i<pages.Length;i++) {
                        token.ThrowIfCancellationRequested();
                        if(pages[i]<0||pages[i]>=pageCount)continue;
                        IntPtr page=FPDF_LoadPage(doc,pages[i]);
                        if(page==IntPtr.Zero)continue;
                        try {
                            IntPtr textPage=FPDFText_LoadPage(page);
                            if(textPage==IntPtr.Zero)continue;
                            try {result[i]=ReadOriginalSearchText(textPage);}
                            finally {FPDFText_ClosePage(textPage);}
                        } finally {FPDF_ClosePage(page);}
                    }
                    return result;
                });
            }
        }

        static string ReadOriginalSearchText(IntPtr textPage) {
            int count=FPDFText_CountChars(textPage);
            // Report pathological pages as unreadable instead of silently searching a prefix.
            if(count<0||count>2*1024*1024)return null;
            if(count==0)return String.Empty;
            var bytes=new byte[(count*2+1)*2];
            int copied=FPDFText_GetText(textPage,0,count,bytes);
            return copied>0&&copied<=bytes.Length/2?Encoding.Unicode.GetString(bytes,0,(copied-1)*2):null;
        }

        internal static int FindOriginalText(string text,string query,int start) {
            return text.IndexOf(query,start,StringComparison.OrdinalIgnoreCase);
        }

        internal static Rect[] ReadSearchBoxes(string path,int pageNumber,string query,CancellationToken token,List<int> colors) {
            if(!HasRenderer||pageNumber<1||String.IsNullOrEmpty(query))return new Rect[0];
            using(new PdfSource.PriorityScope(PdfSource.RenderPriority.Visible)) {
                return WithDocument(path,token,doc=>{
                    if(!CanCopyText(doc))return null;
                    IntPtr page=FPDF_LoadPage(doc,pageNumber-1);
                    if(page==IntPtr.Zero)return null;
                    try {
                        IntPtr textPage=FPDFText_LoadPage(page);
                        if(textPage==IntPtr.Zero)return null;
                        try {return SearchBoxesOnPage(page,textPage,query,token,colors);}
                        finally {FPDFText_ClosePage(textPage);}
                    } finally {FPDF_ClosePage(page);}
                })??new Rect[0];
            }
        }

        static Rect[] SearchBoxesOnPage(IntPtr page,IntPtr textPage,string query,CancellationToken token,List<int> colors) {
            const int pageUnits=1048576,maxBoxes=1024;
            var boxes=new List<Rect>();
            string text=ReadOriginalSearchText(textPage);
            PdfBounds bounds;
            if(String.IsNullOrEmpty(text)||FPDF_GetPageBoundingBox(page,out bounds)==0)return boxes.ToArray();
            foreach(var hit in new PdfTerms(query).Matches(text,token)) {
                if(boxes.Count>=maxBoxes)break;
                int at=hit.Start;
                token.ThrowIfCancellationRequested();
                int first=FPDFText_GetCharIndexFromTextIndex(textPage,at);
                int last=FPDFText_GetCharIndexFromTextIndex(textPage,at+hit.Length-1);
                if(first<0||last<first)continue;
                Rect segment=Rect.Empty,previous=Rect.Empty;
                for(int index=first;index<=last&&boxes.Count<maxBoxes;index++) {
                    uint unicode=FPDFText_GetUnicode(textPage,index);
                    if(unicode=='\r'||unicode=='\n') {
                        AddSearchBox(boxes,page,pageUnits,bounds,segment);
                        segment=previous=Rect.Empty;
                        continue;
                    }
                    Rect glyph=SearchGlyphBox(textPage,index,unicode);
                    if(glyph.IsEmpty)continue;
                    if(!previous.IsEmpty&&!SameSearchSegment(previous,glyph)) {
                        AddSearchBox(boxes,page,pageUnits,bounds,segment);
                        segment=Rect.Empty;
                    }
                    segment.Union(glyph);
                    previous=glyph;
                }
                if(boxes.Count<maxBoxes)AddSearchBox(boxes,page,pageUnits,bounds,segment);
                while(colors.Count<boxes.Count)colors.Add(hit.ColorIndex);
            }
            return boxes.ToArray();
        }

        static Rect SearchGlyphBox(IntPtr textPage,int index,uint unicode) {
            double left,right,bottom,top;
            if(FPDFText_GetCharBox(textPage,index,out left,out right,out bottom,out top)==0||
                !(left<right&&bottom<top)||Double.IsInfinity(right-left)||Double.IsInfinity(top-bottom))return Rect.Empty;
            // Some East Asian glyph bounds include a large negative side bearing.
            // For horizontal Han text, keep the highlight within the glyph's advance.
            if((unicode>=0x3400&&unicode<=0x9fff)||(unicode>=0xf900&&unicode<=0xfaff)||(unicode>=0x20000&&unicode<=0x323af)) {
                double x,y;
                PdfBounds loose;
                float angle=FPDFText_GetCharAngle(textPage,index);
                if(angle>=0&&angle<0.01&&FPDFText_GetCharOrigin(textPage,index,out x,out y)!=0&&
                    FPDFText_GetLooseCharBox(textPage,index,out loose)!=0) {
                    double advance=loose.Right-x,height=top-bottom;
                    if(advance>=height*0.5&&advance<=height*2.0&&x<right&&loose.Right>left) {
                        left=Math.Max(left,x);right=Math.Min(right,loose.Right);
                    }
                }
            }
            return new Rect(left,bottom,right-left,top-bottom);
        }

        static bool SameSearchSegment(Rect first,Rect second) {
            double overlapX=Math.Min(first.Right,second.Right)-Math.Max(first.Left,second.Left);
            double overlapY=Math.Min(first.Bottom,second.Bottom)-Math.Max(first.Top,second.Top);
            return (overlapY>=Math.Min(first.Height,second.Height)*0.45&&overlapX>=-Math.Max(first.Height,second.Height))||
                (overlapX>=Math.Min(first.Width,second.Width)*0.6&&overlapY>=-Math.Max(first.Width,second.Width)*0.25);
        }

        static void AddSearchBox(List<Rect> boxes,IntPtr page,int pageUnits,PdfBounds bounds,Rect glyphs) {
            if(glyphs.IsEmpty)return;
            double left=Math.Max(glyphs.Left,bounds.Left),right=Math.Min(glyphs.Right,bounds.Right);
            double top=Math.Min(glyphs.Bottom,bounds.Top),bottom=Math.Max(glyphs.Top,bounds.Bottom);
            if(!(left<right&&bottom<top))return;
            int x0,y0,x1,y1;
            if(FPDF_PageToDevice(page,0,0,pageUnits,pageUnits,0,left,top,out x0,out y0)==0||
                FPDF_PageToDevice(page,0,0,pageUnits,pageUnits,0,right,bottom,out x1,out y1)==0)return;
            var box=new Rect(new Point(x0/(double)pageUnits,y0/(double)pageUnits),new Point(x1/(double)pageUnits,y1/(double)pageUnits));
            box.Intersect(new Rect(0,0,1,1));
            if(!box.IsEmpty&&box.Width>0&&box.Height>0)boxes.Add(box);
        }

        static bool HasVisibleTextOnPage(IntPtr textPage,CancellationToken token) {
            int count=Math.Min(64000,FPDFText_CountChars(textPage));
            for(int i=0;i<count;i++) {
                token.ThrowIfCancellationRequested();
                uint unicode=FPDFText_GetUnicode(textPage,i);
                if(unicode<=32||unicode==0xfffd||(unicode>=0xe000&&unicode<=0xf8ff))continue;
                IntPtr obj=FPDFText_GetTextObject(textPage,i);
                if(obj==IntPtr.Zero)continue;
                int mode=FPDFTextObj_GetTextRenderMode(obj);
                if(mode>=0&&mode!=3&&mode!=7)return true;
            }
            return false;
        }

        static T WithPage<T>(string entry,CancellationToken token,Func<IntPtr,T> read) {
            return WithDocumentPage(entry,token,(doc,page,number)=>read(page));
        }

        static T WithDocumentPage<T>(string entry,CancellationToken token,Func<IntPtr,IntPtr,int,T> read) {
            string file,name;int ordinal;
            if(!PdfSource.Split(entry,out file,out name)||!Path.GetExtension(name).Equals(".png",StringComparison.OrdinalIgnoreCase)||
                !Int32.TryParse(Path.GetFileNameWithoutExtension(name),NumberStyles.None,CultureInfo.InvariantCulture,out ordinal)||ordinal<1)return default(T);
            return WithDocument(file,token,doc=>{
                IntPtr page=FPDF_LoadPage(doc,ordinal-1);
                if(page==IntPtr.Zero)return default(T);
                try {return read(doc,page,ordinal-1);}
                finally {FPDF_ClosePage(page);}
            });
        }

        public static int TryGetPageCount(string path,CancellationToken token) {
            if(!HasRenderer)return 0;
            try {
                try {return WithDocument(path,token,FPDF_GetPageCount);}
                catch(ArchivePasswordException) {
                    // Each attempt owns the PDFium slot only while native code is running.
                    using(new ArchiveScope(ArchiveScope.Interactive,token))
                        return ArchivePasswords.Run(path,"#pdf-native",password=>{
                            int count=WithDocument(path,token,FPDF_GetPageCount,password);
                            if(count<=0)throw new PdfNativeOpenException();
                            return count;
                        },true);
                }
            } catch(OperationCanceledException) {throw;}
            catch(OutOfMemoryException) {throw;}
            catch(ArchivePasswordException) {throw;}
            catch(PdfNativeOpenException) {return 0;}
            catch(Exception ex) {
                AppLog.Write("PDFium catalog","Could not enumerate the PDF",ex);
                return 0;
            }
        }

        sealed class PdfNativeOpenException : IOException {}

        static void EnterNative(CancellationToken token) {
            lock(nativeGate) {
                // PDFium still runs serially. Visible work can pass background
                // previews that are waiting for the current call to finish.
                const int foreground=(int)PdfSource.RenderPriority.Foreground;
                const int visible=(int)PdfSource.RenderPriority.Visible;
                int priority=(int)PdfSource.PriorityScope.Current;
                nativeWaiters[priority]++;
                try {
                    while(true) {
                        token.ThrowIfCancellationRequested();
                        int promoted=(int)PdfSource.PriorityScope.Current;
                        if(promoted!=priority) {
                            nativeWaiters[priority]--;
                            priority=promoted;
                            nativeWaiters[priority]++;
                        }
                        if(!nativeBusy&&(priority==foreground||nativeWaiters[foreground]==0&&
                            (priority==visible||nativeWaiters[visible]==0))) {
                            nativeBusy=true;
                            return;
                        }
                        Monitor.Wait(nativeGate,20);
                    }
                } finally {nativeWaiters[priority]--;}
            }
        }

        // Read-only callbacks use the existing PDFium slot and random-access
        // reader. The native handle must never leave the callback.
        internal static T WithDocument<T>(string file,CancellationToken token,Func<IntPtr,T> read,string password=null) {
            EnterNative(token);
            NativeDocument document=null;
            bool finished=false;
            try {
                token.ThrowIfCancellationRequested();
                if(!initialized) {
                    if(LoadLibraryEx(nativePath,IntPtr.Zero,0x00000100|0x00000800)==IntPtr.Zero)return default(T);
                    FPDF_InitLibrary();initialized=true;
                }
                var stamp=FileStamp.ReadPhysical(file);
                bool same=nativeDocument!=null&&String.Equals(nativeDocument.Path,file,StringComparison.OrdinalIgnoreCase);
                if(same&&FileStamp.Same(nativeDocument.Stamp,stamp))document=nativeDocument;
                else {
                    // Prefetch/search in a different file should not displace the foreground document.
                    bool retain=nativeDocument==null||same||PdfSource.PriorityScope.Current==PdfSource.RenderPriority.Foreground;
                    if(retain)CloseNativeDocument();
                    try {document=NativeDocument.Open(file,stamp,token,password);}
                    catch(ArchivePasswordException) {
                        if(password!=null)throw;
                        string unlocked=ArchivePasswords.SessionPassword(file);
                        if(unlocked==null)throw;
                        document=NativeDocument.Open(file,stamp,token,unlocked);
                    }
                    if(document==null)return default(T);
                    if(retain&&stamp!=null)nativeDocument=document;
                }
                document.Token=token;
                document.Uses++;
                T result=read(document.Handle);
                token.ThrowIfCancellationRequested();
                finished=true;
                return result;
            } finally {
                lock(nativeGate) {
                    try {
                        if(document!=null) {
                            document.Token=CancellationToken.None;
                            if(!Object.ReferenceEquals(document,nativeDocument))document.Dispose();
                            else if(!finished||token.IsCancellationRequested||document.Uses>=NativeUseLimit)CloseNativeDocument();
                            else {
                                document.LastUse=Stopwatch.GetTimestamp();
                                nativeIdleTimer.Change(NativeIdleMilliseconds,Timeout.Infinite);
                            }
                        }
                        if(discardNativeDocument)CloseNativeDocument();
                    } finally {
                        discardNativeDocument=false;nativeBusy=false;Monitor.PulseAll(nativeGate);
                    }
                }
            }
        }

        internal static bool TryRunNativeExclusive<T>(Func<T> action,out T result) {
            EnterNative(CancellationToken.None);
            try {
                if(!initialized) {
                    if(LoadLibraryEx(nativePath,IntPtr.Zero,0x00000100|0x00000800)==IntPtr.Zero) {
                        result=default(T);
                        return false;
                    }
                    FPDF_InitLibrary();initialized=true;
                }
                result=action();
                return true;
            } finally {
                lock(nativeGate) {
                    try {
                        if(discardNativeDocument)CloseNativeDocument();
                    } finally {
                        discardNativeDocument=false;nativeBusy=false;Monitor.PulseAll(nativeGate);
                    }
                }
            }
        }

        internal static void ReleaseNativeDocument() {
            lock(nativeGate) {
                if(nativeBusy)discardNativeDocument=true;
                else CloseNativeDocument();
            }
        }

        internal static void ReleaseNativeDocumentAndWait() {
            lock(nativeGate) {
                while(nativeBusy) {
                    discardNativeDocument=true;
                    Monitor.Wait(nativeGate,20);
                }
                CloseNativeDocument();
                discardNativeDocument=false;
            }
        }

        static void ExpireNativeDocument(object state) {
            lock(nativeGate) {
                if(nativeDocument==null)return;
                if(nativeBusy) {nativeIdleTimer.Change(1000,Timeout.Infinite);return;}
                double elapsed=(Stopwatch.GetTimestamp()-nativeDocument.LastUse)*1000.0/Stopwatch.Frequency;
                if(elapsed>=NativeIdleMilliseconds)CloseNativeDocument();
                else nativeIdleTimer.Change(Math.Max(1,(int)Math.Ceiling(NativeIdleMilliseconds-elapsed)),Timeout.Infinite);
            }
        }

        // Called by the owner of the native slot, or with the gate held while idle.
        static void CloseNativeDocument() {
            var document=nativeDocument;
            nativeDocument=null;
            nativeIdleTimer.Change(Timeout.Infinite,Timeout.Infinite);
            if(document!=null)document.Dispose();
        }

        sealed class NativeDocument : IDisposable {
            readonly FileStream input;
            readonly byte[] buffer=new byte[65536];
            readonly GetBlock reader;
            public readonly string Path;
            public readonly FileStamp Stamp;
            public IntPtr Handle;
            public CancellationToken Token;
            public int Uses;
            public long LastUse;

            NativeDocument(string file,FileStamp stamp,CancellationToken token) {
                Path=file;Stamp=stamp;Token=token;
                input=new FileStream(file,FileMode.Open,FileAccessMode,FileShare.ReadWrite|FileShare.Delete);
                reader=Read;
            }

            public static NativeDocument Open(string file,FileStamp stamp,CancellationToken token,string password) {
                var document=new NativeDocument(file,stamp,token);
                bool opened=false;
                byte[] bytes=null;
                try {
                    long length=document.input.Length;
                    if(length<=0||length>UInt32.MaxValue)return null;
                    if(password!=null) {
                        if(password.IndexOf('\0')>=0)throw new ArchivePasswordException();
                        bytes=Encoding.UTF8.GetBytes(password+"\0");
                    }
                    var access=new FileAccess {Length=(uint)length,Read=document.reader};
                    document.Handle=FPDF_LoadCustomDocument(ref access,bytes);
                    const uint passwordError=4;
                    uint error=document.Handle==IntPtr.Zero?FPDF_GetLastError():0;
                    token.ThrowIfCancellationRequested();
                    if(error==passwordError)throw new ArchivePasswordException();
                    opened=document.Handle!=IntPtr.Zero;
                    return opened?document:null;
                } finally {
                    if(bytes!=null)Array.Clear(bytes,0,bytes.Length);
                    if(!opened)document.Dispose();
                }
            }

            int Read(IntPtr state,uint offset,IntPtr dest,uint length) {
                try {
                    if(Token.IsCancellationRequested||offset+(long)length>input.Length)return 0;
                    input.Position=offset;
                    for(long done=0;done<length;) {
                        if(Token.IsCancellationRequested)return 0;
                        int count=input.Read(buffer,0,(int)Math.Min(buffer.Length,length-done));
                        if(count<=0)return 0;
                        Marshal.Copy(buffer,0,new IntPtr(dest.ToInt64()+done),count);done+=count;
                    }
                    return 1;
                } catch(IOException) {return 0;}
            }

            public void Dispose() {
                try {if(Handle!=IntPtr.Zero) {FPDF_CloseDocument(Handle);Handle=IntPtr.Zero;}}
                finally {input.Dispose();GC.KeepAlive(reader);}
            }
        }

        static bool CanRenderOriginalPage(IntPtr doc,IntPtr page,bool allowWidgets,out bool widgets) {
            widgets=false;
            // The PDFium annotation pass draws static annotations. Widgets need a
            // form-fill pass, and XFA keeps the Windows compatibility renderer.
            if(FPDF_GetFormType(doc)>1)return false;
            int count=FPDFPage_GetAnnotCount(page);
            if(count<0||count>256)return false;
            for(int i=0;i<count;i++) {
                IntPtr annotation=FPDFPage_GetAnnot(page,i);
                if(annotation==IntPtr.Zero)return false;
                int subtype;
                try {subtype=FPDFAnnot_GetSubtype(annotation);}
                finally {FPDFPage_CloseAnnot(annotation);}
                if(subtype==20) {
                    if(!allowWidgets)return false;
                    widgets=true;
                }
            }
            return true;
        }

        static bool CollectReadingAnnotations(IntPtr page,List<Decoration> decorations,bool replaceFont) {
            int count=FPDFPage_GetAnnotCount(page);
            if(count<0||count>256)return false;
            for(int i=0;i<count;i++) {
                IntPtr annotation=FPDFPage_GetAnnot(page,i);
                if(annotation==IntPtr.Zero)return false;
                try {
                    int type=FPDFAnnot_GetSubtype(annotation);
                    if(type==2&&FPDFAnnot_GetAP(annotation,0,IntPtr.Zero,0)<=2)continue;
                    // Widgets require a separate form-fill pass. Static annotations are
                    // rendered by the native backdrop above the original page content.
                    PdfBounds bounds;
                    if(!replaceFont||type==20||FPDFAnnot_GetRect(annotation,out bounds)==0||
                        !(bounds.Right>=bounds.Left&&bounds.Top>=bounds.Bottom))return false;
                    decorations.Add(new Decoration {Order=int.MaxValue,Bounds=new Rect(bounds.Left,bounds.Bottom,
                        bounds.Right-bounds.Left,bounds.Top-bounds.Bottom)});
                } finally {FPDFPage_CloseAnnot(annotation);}
            }
            return true;
        }

        static List<TextLine> ReadPlanLines(IntPtr page,IntPtr textPage,bool replaceFont,List<Decoration> decorations,
            CancellationToken token,out PdfBounds box,out string fallbackReason) {
            box=new PdfBounds();
            fallbackReason=null;
            if(FPDFPage_GetRotation(page)!=0) {fallbackReason="rotation";return null;}
            if(!replaceFont&&FPDFPage_HasTransparency(page)!=0) {fallbackReason="transparency";return null;}
            if(FPDF_GetPageBoundingBox(page,out box)==0) {fallbackReason="bbox";return null;}
            double pw=box.Right-box.Left,ph=box.Top-box.Bottom;
            if(pw<1||ph<1||Math.Max(pw,ph)/Math.Min(pw,ph)>=TallImagePolicy.LongImageAspectRatioThreshold) {fallbackReason="aspect";return null;}
            if(!CollectReadingAnnotations(page,decorations,replaceFont)) {fallbackReason="annotations";return null;}
            return ReadLines(page,textPage,box,decorations,replaceFont,token,out fallbackReason);
        }

        static PagePlan PreparePage(string entry,FileStamp stamp,PdfBounds box,List<TextLine> lines,List<Decoration> decorations,
            PdfTextConversion conversion,Typeface font,CancellationToken token,ReadingPage result) {
            bool converted=conversion!=null&&ConvertLines(lines,conversion,token,result);
            var runs=lines.SelectMany(line=>line.Runs).ToArray();
            bool textChanged=converted&&runs.Any(run=>!String.Equals(run.Text,run.Converted,StringComparison.Ordinal));
            if(font==null&&!textChanged)return null;
            var changed=runs.Where(run=>!run.KeepNative&&(font==null?run.Text!=run.Converted:!String.IsNullOrWhiteSpace(run.Text))).ToArray();
            if(changed.Length==0)return null;
            if(font==null) {
                string missingFont=null;
                bool matched=WithPage(entry,token,page=>FileStamp.Same(stamp,FileStamp.Read(entry))&&
                    UseOriginalReadingFaces(page,changed,token,out missingFont));
                if(missingFont!=null)RecordReadingFallback(result,"font-miss",missingFont);
                if(!matched)return null;
            }
            return new PagePlan {Box=box,ChangedRuns=changed,Decorations=decorations.ToArray(),Entry=entry,Stamp=stamp,
                Text=String.Join(Environment.NewLine,lines.Select(line=>textChanged?line.Converted:line.Text)),
                Font=font,IsTextConverted=textChanged,Rule=textChanged?conversion.Rule:PdfTextRule.Original};
        }

        static bool ValidReadingRegion(PagePlan plan,int width,int height,Int32Rect region) {
            if(width<=0||height<=0||(long)region.Width*region.Height*4>MaxRasterBytes||region.Width>8192||region.Height>8192)return false;
            var box=plan.Box;
            return Math.Abs((width/(double)height)/((box.Right-box.Left)/(box.Top-box.Bottom))-1)<=0.025;
        }

        static ImageSource RenderPlanOnPage(IntPtr page,PagePlan plan,int width,int height,Action<byte[]> theme,CancellationToken token,
            Int32Rect region) {
            if(region.IsEmpty)region=new Int32Rect(0,0,width,height);
            if(!ValidReadingRegion(plan,width,height,region))return null;
            bool partial=region.Width!=width||region.Height!=height;
            var cache=partial?plan.LastBandGlyphs:null;
            var reused=cache!=null&&cache.Width==width&&cache.Height==height&&cache.Theme==theme?
                cache.Drawing.Target as DrawingGroup:null;
            var glyphs=reused;
            if(glyphs==null&&plan.BaseGlyphs!=null&&plan.BaseGlyphTheme==theme) {
                var run=plan.ChangedRuns[0];
                var scaled=new DrawingGroup {Transform=new ScaleTransform(width/run.PaintWidth,height/run.PaintHeight)};
                scaled.Children.Add(plan.BaseGlyphs);
                scaled.Freeze();
                glyphs=scaled;
            }
            if(glyphs==null)glyphs=BuildReadingGlyphs(plan,width,height,theme,token,null);
            if(glyphs==null)return null;
            foreach(var run in plan.ChangedRuns) {
                token.ThrowIfCancellationRequested();
                if(!HideReadingRun(page,run))return null;
            }
            var background=RenderBackground(page,width,height,region,theme,token);
            if(background==null)return null;
            token.ThrowIfCancellationRequested();
            var result=ComposeReadingBand(background,region,glyphs);
            if(partial&&reused==null)plan.LastBandGlyphs=new BandGlyphs {Width=width,Height=height,Theme=theme,Drawing=new WeakReference(glyphs)};
            return result;
        }

        static DrawingGroup BuildReadingGlyphs(PagePlan plan,int width,int height,Action<byte[]> theme,CancellationToken token,List<TextRun> kept) {
            var box=plan.Box;
            double pw=box.Right-box.Left,ph=box.Top-box.Bottom;
            double sx=width/pw,sy=height/ph;
            var bold=plan.Font==null?null:new Typeface(plan.Font.FontFamily,plan.Font.Style,FontWeights.Bold,plan.Font.Stretch);
            var culture=CultureInfo.GetCultureInfo(plan.Rule==PdfTextRule.Japanese?"ja-JP":
                plan.Rule==PdfTextRule.Portuguese?"pt-PT":plan.Rule==PdfTextRule.Simplified?"zh-CN":"zh-TW");
            var glyphs=new DrawingGroup();
            using(var dc=glyphs.Open()) {
                foreach(var run in plan.ChangedRuns) {
                    token.ThrowIfCancellationRequested();
                    var font=plan.Font==null?run.OriginalFace:run.Bold?bold:plan.Font;
                    if(font==null) {
                        if(kept==null)return null;
                        kept.Add(run);
                        continue;
                    }
                    var c=run.Color;
                    byte[] bgra={c.B,c.G,c.R,255};if(theme!=null)theme(bgra);
                    var brush=new SolidColorBrush(Color.FromArgb(c.A,bgra[2],bgra[1],bgra[0]));brush.Freeze();
                    double size=run.Size*sy;
                    var formatted=new FormattedText(plan.IsTextConverted?run.Converted:run.Text,culture,FlowDirection.LeftToRight,font,size,brush,1.0);
                    double x=(run.X-box.Left)*sx;
                    double y=(box.Top-run.Baseline)*sy-formatted.Baseline;
                    double available=(run.Right-run.X)*sx+size*0.15;
                    Rect ink=formatted.BuildGeometry(new Point()).Bounds;
                    if(ink.IsEmpty) {
                        if(kept==null)return null;
                        kept.Add(run);continue;
                    }
                    double compress;
                    if(plan.Font==null) {
                        compress=Math.Min(1,available/Math.Max(1,formatted.Width));
                        if(compress<0.7||x<0||y<0||y+formatted.Height>height+size*0.2) {
                            if(kept==null)return null;
                            kept.Add(run);continue;
                        }
                    } else if(run.Text.Length==1&&IsCjk(run.Text[0])&&
                        (!plan.IsTextConverted||(run.Converted.Length==1&&IsCjk(run.Converted[0])))) {
                        // A separately positioned ideograph uses its own text origin and horizontal em.
                        // Native ink bounds can extend half a cell left of that origin.
                        x=(run.OriginX-box.Left)*sx;
                        compress=run.EmWidth*sx/Math.Max(1,formatted.Width);
                    } else {
                        // A single punctuation mark can have a full-width advance but narrow ink.
                        // Fit the ink to its original run and preserve the baseline.
                        // Small layout differences are preferable to rejecting a readable font.
                        // Keep narrow columns legible and let the page clip at its own edges.
                        compress=Math.Max(0.7,Math.Min(1,available/Math.Max(1,ink.Width)));
                        double bearing=Math.Max(0,Math.Min(available-ink.Width*compress,ink.Left*compress));
                        x+=bearing-ink.Left*compress;
                    }
                    var replacement=new Rect(box.Left+(x+ink.Left*compress)/sx, box.Top-(y+ink.Bottom)/sy,
                        ink.Width*compress/sx,ink.Height/sy);
                    replacement.Union(new Rect(run.X,run.Bottom,run.Right-run.X,run.Top-run.Bottom));
                    // The native backdrop retains artwork order for text we leave in place.
                    // Keep those runs isolated so one overlapping mark cannot veto a whole page.
                    if((plan.Font==null||kept!=null)&&plan.Decorations.Any(item=>item.Order>run.Order&&item.Bounds.IntersectsWith(replacement))) {
                        if(kept==null)return null;
                        kept.Add(run);
                        continue;
                    }
                    if(kept!=null) {
                        run.PaintX=x;run.PaintY=y;run.PaintSize=size;run.PaintScaleX=compress;
                        run.PaintWidth=width;run.PaintHeight=height;
                        run.PaintInk=new Rect((x+ink.X*compress)/width,(y+ink.Y)/height,
                            ink.Width*compress/width,ink.Height/height);
                    }
                    dc.PushTransform(new TranslateTransform(x,y));
                    dc.PushTransform(new ScaleTransform(compress,1));
                    dc.DrawText(formatted,new Point());dc.Pop();dc.Pop();
                }
            }
            return glyphs;
        }

        static void KeepOriginalRuns(PagePlan plan,List<TextLine> readingLines,List<TextRun> kept) {
            if(kept.Count!=0) {
                var rendered=plan.ChangedRuns.Except(kept).ToArray();
                plan.ChangedRuns=rendered;
                plan.IsTextConverted=plan.IsTextConverted&&rendered.Any(run=>run.Text!=run.Converted);
                var preserved=new HashSet<TextRun>(kept);
                plan.Text=String.Join(Environment.NewLine,readingLines.Select(line=>{
                    if(!plan.IsTextConverted)return line.Text;
                    var text=new StringBuilder(line.Converted);
                    foreach(var run in line.Runs) {
                        if(!preserved.Contains(run))continue;
                        run.Converted=run.Text;
                        for(int i=0;i<run.Text.Length;i++)text[run.LineOffset+i]=run.Text[i];
                    }
                    line.Converted=text.ToString();
                    return line.Converted;
                }));
            }
        }

        static bool HideReadingRun(IntPtr page,TextRun run) {
            var obj=FPDFPage_GetObject(page,run.Order);
            return obj!=IntPtr.Zero&&FPDFPageObj_GetType(obj)==1&&FPDFPageObj_SetIsActive(obj,0)!=0;
        }

        static ImageSource ComposeReadingBand(BitmapSource background,Int32Rect region,DrawingGroup glyphs) {
            var drawing=new DrawingGroup();
            var clip=new Rect(region.X,region.Y,region.Width,region.Height);
            drawing.Children.Add(new ImageDrawing(background,clip));
            drawing.Children.Add(glyphs);
            drawing.ClipGeometry=new RectangleGeometry(clip);
            drawing.Transform=new TranslateTransform(-region.X,-region.Y);
            var result=new DrawingImage(drawing);result.Freeze();
            return result;
        }

        static List<TextLine> ReadLines(IntPtr page,IntPtr textPage,PdfBounds box,List<Decoration> decorations,bool replaceFont,CancellationToken token,out string fallbackReason) {
            fallbackReason=null;
            int count=FPDFPage_CountObjects(page),length=0,formBudget=16384;
            if(count<1||count>16384) {fallbackReason=count>16384?"object-limit":null;return null;}
            var runs=new List<TextRun>();
            for(int i=0;i<count;i++) {
                token.ThrowIfCancellationRequested();
                var obj=FPDFPage_GetObject(page,i);
                int type=FPDFPageObj_GetType(obj);
                PdfMatrix matrix;float size,left,bottom,right,top;uint r,g,b,a;
                if(FPDFPageObj_GetBounds(obj,out left,out bottom,out right,out top)==0||right<left||top<bottom) {fallbackReason="bad-bounds";return null;}
                var bounds=new Rect(left,bottom,right-left,top-bottom);
                bool keepNative=type==5;
                PdfMatrix placement=default(PdfMatrix);
                if(keepNative) {
                    // A translated single-text form often holds a folio. Keep its PDF clipping,
                    // paint order and original text while replacing independent body text.
                    IntPtr child=FPDFFormObj_CountObjects(obj)==1?FPDFFormObj_GetObject(obj,0):IntPtr.Zero;
                    if(child==IntPtr.Zero||FPDFPageObj_GetType(child)!=1||FPDFPageObj_GetMatrix(obj,out placement)==0||
                        placement.A!=1||placement.D!=1||placement.B!=0||placement.C!=0) {
                        decorations.Add(new Decoration {Order=i,Bounds=bounds});
                        if(!replaceFont&&decorations.Count>4096) {fallbackReason="decoration-limit";return null;}
                        var nativeText=new StringBuilder();
                        ReadFormText(obj,textPage,nativeText,0,ref formBudget,token);
                        length+=nativeText.Length;
                        if(length>64000) {fallbackReason="text-length-limit";return null;}
                        if(nativeText.Length>0)runs.Add(new TextRun {Order=i,KeepNative=true,X=left,Right=right,
                            Baseline=bottom,Size=12,Bottom=bottom,Top=top,Text=nativeText.ToString()});
                        continue;
                    }
                    obj=child;
                    decorations.Add(new Decoration {Order=i,Bounds=bounds});
                } else if(type!=1) {
                    if(!replaceFont&&type!=2&&type!=3) {fallbackReason="object-type";return null;}
                    bounds=IntersectClipBounds(obj,bounds);
                    if(!bounds.IsEmpty) {
                        decorations.Add(new Decoration {Order=i,Bounds=bounds});
                        if(!replaceFont&&decorations.Count>4096) {fallbackReason="decoration-limit";return null;}
                    }
                    continue;
                }
                int renderMode=FPDFTextObj_GetTextRenderMode(obj);
                if(right==left||top==bottom||renderMode==3)continue;
                bool syntheticBold=renderMode==2;
                bool readable=FPDFPageObj_GetMatrix(obj,out matrix)!=0&&(renderMode==0||syntheticBold);
                // Initialize all metrics even when a native-only text object has no usable font.
                bool hasSize=FPDFTextObj_GetFontSize(obj,out size)!=0;
                bool hasColor=FPDFPageObj_GetFillColor(obj,out r,out g,out b,out a)!=0&&a>0;
                if(syntheticBold&&hasColor&&!IsSyntheticBoldStroke(obj,r,g,b))readable=false;
                matrix.E+=placement.E;matrix.F+=placement.F;
                double em=size*matrix.D;
                readable=readable&&Math.Abs(matrix.B)<=0.01&&Math.Abs(matrix.C)<=0.01&&matrix.A>0&&matrix.D>0&&
                    hasSize&&hasColor&&em>=4&&em<=120&&matrix.F>=box.Bottom&&matrix.F<=box.Top&&left>=box.Left-1&&right<=box.Right+1;
                if(!readable) {
                    decorations.Add(new Decoration {Order=i,Bounds=bounds});
                    if(!replaceFont)continue;
                    keepNative=true;
                    em=Math.Max(4,Math.Min(120,top-bottom));matrix.E=left;matrix.F=bottom;
                }
                uint bytes=FPDFTextObj_GetText(obj,textPage,null,0);
                if(bytes==2)continue;
                if(bytes<4||bytes>65536||bytes%2!=0) {
                    decorations.Add(new Decoration {Order=i,Bounds=bounds});
                    continue;
                }
                var utf16=new byte[(int)bytes];
                if(FPDFTextObj_GetText(obj,textPage,utf16,bytes)!=bytes) {
                    decorations.Add(new Decoration {Order=i,Bounds=bounds});continue;
                }
                string text=Encoding.Unicode.GetString(utf16,0,utf16.Length-2);
                length+=text.Length;
                if(length>(replaceFont?64000:24000)) {fallbackReason="text-length-limit";return null;}
                if(text.Any(ch=>Char.IsControl(ch)||Char.IsSurrogate(ch)||ch=='\ufffd'||(ch>='\ue000'&&ch<='\uf8ff'))) {
                    keepNative=true;decorations.Add(new Decoration {Order=i,Bounds=bounds});
                }
                IntPtr font=FPDFTextObj_GetFont(obj);
                runs.Add(new TextRun {Order=i,KeepNative=keepNative,X=Math.Max(box.Left,Math.Min(left,matrix.E)),Right=right,
                    OriginX=matrix.E,EmWidth=size*matrix.A,
                    Baseline=matrix.F,Size=em,Bottom=bottom,Top=top,Text=text,Color=Color.FromArgb((byte)a,(byte)r,(byte)g,(byte)b),
                    Bold=syntheticBold||(font!=IntPtr.Zero&&FPDFFont_GetWeight(font)>=600)});
            }
            var lines=new List<TextLine>();
            foreach(var run in runs.OrderByDescending(r=>r.Baseline)) {
                var line=lines.Count==0?null:lines[lines.Count-1];
                if(line==null||Math.Abs(line.First.Baseline-run.Baseline)>Math.Max(0.8,line.First.Size*0.12)) {
                    line=new TextLine();lines.Add(line);
                }
                line.Runs.Add(run);
            }
            if(!replaceFont&&lines.Count>180) {fallbackReason="line-limit";return null;}
            foreach(var line in lines) {
                line.Runs.Sort((a,b)=>a.X.CompareTo(b.X));
                var text=new StringBuilder();TextRun last=null;
                foreach(var run in line.Runs) {
                    if(last!=null) {
                        double gap=run.X-last.Right;
                        if(!replaceFont&&gap<(-Math.Min(run.Size,last.Size)*0.35)) {
                            run.KeepNative=true;last.KeepNative=true;
                        }
                        if(gap>line.First.Size*0.35)text.Append(' ');
                    }
                    run.LineOffset=text.Length;
                    text.Append(run.Text);last=run;
                }
                line.Text=text.ToString();
            }
            return lines;
        }

        // Opaque forms stay in PDFium's native background. Preserve their readable text
        // in the Info panel even when adjacent top-level body text uses a reading font.
        static void ReadFormText(IntPtr form,IntPtr textPage,StringBuilder text,int depth,ref int budget,CancellationToken token) {
            if(depth>=16)return;
            int count=FPDFFormObj_CountObjects(form);
            for(int i=0;i<count&&budget>0&&text.Length<64000;i++) {
                token.ThrowIfCancellationRequested();budget--;
                var child=FPDFFormObj_GetObject(form,(uint)i);
                if(child==IntPtr.Zero)continue;
                int type=FPDFPageObj_GetType(child);
                if(type==5)ReadFormText(child,textPage,text,depth+1,ref budget,token);
                if(type!=1||FPDFTextObj_GetTextRenderMode(child)==3)continue;
                uint bytes=FPDFTextObj_GetText(child,textPage,null,0);
                if(bytes<4||bytes>65536||bytes%2!=0)continue;
                var utf16=new byte[(int)bytes];
                if(FPDFTextObj_GetText(child,textPage,utf16,bytes)==bytes)
                    text.Append(Encoding.Unicode.GetString(utf16,0,(int)bytes-2));
            }
        }

        static Rect IntersectClipBounds(IntPtr obj,Rect bounds) {
            var clip=FPDFPageObj_GetClipPath(obj);
            if(clip==IntPtr.Zero)return bounds;
            int paths=FPDFClipPath_CountPaths(clip);
            if(paths<1||paths>16)return bounds;
            for(int i=0;i<paths&&!bounds.IsEmpty;i++) {
                int segments=FPDFClipPath_CountPathSegments(clip,i);
                if(segments<3||segments>128)continue;
                Rect clipBounds=Rect.Empty;
                for(int k=0;k<segments;k++) {
                    var segment=FPDFClipPath_GetPathSegment(clip,i,k);
                    float x,y;
                    if(segment==IntPtr.Zero||FPDFPathSegment_GetPoint(segment,out x,out y)==0||
                        Single.IsNaN(x)||Single.IsNaN(y)||Single.IsInfinity(x)||Single.IsInfinity(y)) {
                        clipBounds=Rect.Empty;break;
                    }
                    clipBounds.Union(new Point(x,y));
                }
                if(!clipBounds.IsEmpty&&clipBounds.Width>0&&clipBounds.Height>0)bounds.Intersect(clipBounds);
            }
            return bounds;
        }

        static bool IsCjk(char ch) {return ch>='\u3400'&&ch<='\u9fff';}

        static bool ConvertLines(List<TextLine> lines,PdfTextConversion conversion,CancellationToken token,ReadingPage result) {
            var paragraphs=new List<List<TextLine>>();
            foreach(var line in lines) {
                var para=paragraphs.Count==0?null:paragraphs[paragraphs.Count-1];
                var before=para==null?null:para[para.Count-1];
                if(before==null||before.First.Baseline-line.First.Baseline>line.First.Size*2.0||
                    Math.Abs(before.First.X-line.First.X)>line.First.Size*2.5||Math.Abs(before.First.Size-line.First.Size)>line.First.Size*0.12) {
                    para=new List<TextLine>();paragraphs.Add(para);
                }
                para.Add(line);
            }
            var source=paragraphs.Select(p=>String.Concat(p.Select(l=>l.Text)).Replace('\r',' ').Replace('\n',' ')).ToArray();
            if(conversion.Rule<PdfTextRule.Portuguese&&!source.Any(s=>s.Any(IsCjk)))return false;
            token.ThrowIfCancellationRequested();
            if(conversion.MissingRuntime!=null&&conversion.MissingRuntime()) {
                result.MissingRuntime=true;
                return false;
            }
            string output=conversion.Convert(String.Join("\n",source),token);
            if(output==null)return false;
            var converted=output.Replace("\r\n","\n").Split('\n');
            if(converted.Length!=source.Length)return false;
            if(conversion.Rule==PdfTextRule.TaiwanPhrases) {
                var retry=new List<int>();
                for(int i=0;i<source.Length;i++)
                    if(converted[i].Length!=source[i].Length)retry.Add(i);
                if(retry.Count>0) {
                    token.ThrowIfCancellationRequested();
                    // Batch the paragraphs that no longer fit the original glyph positions.
                    string fallback=conversion.ConvertFallback==null?null:
                        conversion.ConvertFallback(String.Join("\n",retry.Select(i=>source[i])),token);
                    var plain=fallback==null?null:fallback.Replace("\r\n","\n").Split('\n');
                    for(int j=0;j<retry.Count;j++) {
                        int i=retry[j];
                        converted[i]=plain!=null&&plain.Length==retry.Count&&plain[j].Length==source[i].Length?
                            plain[j]:source[i];
                    }
                }
            }
            for(int i=0;i<source.Length;i++) {
                if(converted[i].Length!=source[i].Length)return false;
                int offset=0;
                foreach(var line in paragraphs[i]) {
                    line.Converted=converted[i].Substring(offset,line.Text.Length);
                    foreach(var run in line.Runs) {
                        run.Converted=line.Converted.Substring(run.LineOffset,run.Text.Length);
                        if(run.KeepNative&&run.Converted!=run.Text) {
                            run.Converted=run.Text;
                            line.Converted=line.Converted.Remove(run.LineOffset,run.Text.Length).Insert(run.LineOffset,run.Text);
                        }
                    }
                    offset+=line.Text.Length;
                }
            }
            return true;
        }

        static BitmapSource RenderBackground(IntPtr page,int width,int height,Action<byte[]> theme,CancellationToken token=default(CancellationToken)) {
            return RenderBackground(page,width,height,new Int32Rect(0,0,width,height),theme,token);
        }

        static BitmapSource RenderWithWidgets(IntPtr document,IntPtr page,int number,int pageWidth,int pageHeight,
            Int32Rect region,Action<byte[]> theme,CancellationToken token) {
            var getPage=new GetFormPage((info,doc,index)=>index==number?page:IntPtr.Zero);
            var getCurrentPage=new GetCurrentFormPage((info,doc)=>page);
            var infoBlock=new FormFillInfo {
                Version=2,XfaDisabled=1,
                Invalidate=Marshal.GetFunctionPointerForDelegate(ignoreInvalidation),
                SetCursor=Marshal.GetFunctionPointerForDelegate(ignoreFormControl),
                SetTimer=Marshal.GetFunctionPointerForDelegate(ignoreFormTimer),
                KillTimer=Marshal.GetFunctionPointerForDelegate(ignoreFormControl),
                GetPage=Marshal.GetFunctionPointerForDelegate(getPage),
                GetCurrentPage=Marshal.GetFunctionPointerForDelegate(getCurrentPage),
                GetRotation=Marshal.GetFunctionPointerForDelegate(formViewRotation)
            };
            // PDFium retains the address of this interface until the form environment closes.
            var storage=GCHandle.Alloc(infoBlock,GCHandleType.Pinned);
            try {
                IntPtr form=FPDFDOC_InitFormFillEnvironment(document,storage.AddrOfPinnedObject());
                if(form==IntPtr.Zero)return null;
                try {
                    FORM_OnAfterLoadPage(page,form);
                    try {return RenderBackground(page,pageWidth,pageHeight,region,theme,token,form);}
                    finally {FORM_OnBeforeClosePage(page,form);}
                } finally {FPDFDOC_ExitFormFillEnvironment(form);}
            } finally {storage.Free();GC.KeepAlive(getPage);GC.KeepAlive(getCurrentPage);}
        }

        // ABI of FPDF_FORMFILLINFO version 2. Leave JavaScript and all external/XFA callbacks null.
        [StructLayout(LayoutKind.Sequential)]
        struct FormFillInfo {
            public int Version;
            public IntPtr Release,Invalidate,OutputSelectedRect,SetCursor,SetTimer,KillTimer,GetLocalTime,OnChange;
            public IntPtr GetPage,GetCurrentPage,GetRotation,ExecuteNamedAction,SetTextFieldFocus,DoUriAction,DoGoToAction,JsPlatform;
            public int XfaDisabled;
            public IntPtr DisplayCaret,GetCurrentPageIndex,SetCurrentPage,GotoUrl,GetPageViewRect,PageEvent,PopupMenu,OpenFile,EmailTo,UploadTo;
            public IntPtr GetPlatform,GetLanguage,DownloadFromUrl,PostRequestUrl,PutRequestUrl,OnFocusChange,DoUriActionWithModifier;
        }
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr GetFormPage(IntPtr info,IntPtr document,int index);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr GetCurrentFormPage(IntPtr info,IntPtr document);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void InvalidateFormArea(IntPtr info,IntPtr page,double left,double top,double right,double bottom);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void FormControl(IntPtr info,int value);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FormTimer(IntPtr info,int milliseconds,IntPtr callback);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FormViewRotation(IntPtr info,IntPtr page);
        static readonly InvalidateFormArea ignoreInvalidation=(info,page,left,top,right,bottom)=>{};
        static readonly FormControl ignoreFormControl=(info,value)=>{};
        static readonly FormTimer ignoreFormTimer=(info,milliseconds,callback)=>0;
        static readonly FormViewRotation formViewRotation=(info,page)=>0;

        static BitmapSource RenderBackground(IntPtr page,int pageWidth,int pageHeight,Int32Rect region,Action<byte[]> theme,CancellationToken token,IntPtr form=default(IntPtr)) {
            return ReadBackgroundPixels(region,theme,token,(stride,pixels)=>RenderIntoBuffer(page,pageWidth,pageHeight,region,stride,pixels,token,form));
        }

        static BitmapSource ReadBackgroundPixels(Int32Rect region,Action<byte[]> theme,CancellationToken token,Func<int,IntPtr,bool> render) {
            int width=region.Width,height=region.Height;
            int stride=width*4;
            if(theme==null) {
                // WPF copies the pixels into its own bitmap. Keep the scratch buffer off the managed large object heap.
                int length=checked(stride*height);
                IntPtr scratch=Marshal.AllocHGlobal(length);
                try {
                    if(!render(stride,scratch))return null;
                    token.ThrowIfCancellationRequested();
                    var original=BitmapSource.Create(width,height,96,96,PixelFormats.Bgr32,null,scratch,length,stride);
                    original.Freeze();
                    return original;
                } finally {Marshal.FreeHGlobal(scratch);}
            }
            var pixels=new byte[stride*height];
            var pin=GCHandle.Alloc(pixels,GCHandleType.Pinned);
            try {
                if(!render(stride,pin.AddrOfPinnedObject()))return null;
            } finally {pin.Free();}
            token.ThrowIfCancellationRequested();
            theme(pixels);
            var image=BitmapSource.Create(width,height,96,96,PixelFormats.Bgr32,null,pixels,stride);image.Freeze();return image;
        }

        static bool RenderIntoBuffer(IntPtr page,int pageWidth,int pageHeight,Int32Rect region,int stride,IntPtr pixels,CancellationToken token,IntPtr form) {
            // The caller already owns the entire bounded raster. Splitting that
            // same allocation forces PDFium to interpret the page repeatedly.
            token.ThrowIfCancellationRequested();
            return RenderNativeBand(page,pageWidth,pageHeight,region,stride,pixels,token,form);
        }

        static bool RenderNativeBand(IntPtr page,int pageWidth,int pageHeight,Int32Rect region,int stride,IntPtr pixels,CancellationToken token,IntPtr form) {
            var bmp=FPDFBitmap_CreateEx(region.Width,region.Height,3,pixels,stride); // BGRx
            if(bmp==IntPtr.Zero)return false;
            try {
                if(FPDFBitmap_FillRect(bmp,0,0,region.Width,region.Height,0xffffffff)==0)return false;
                if(token.CanBeCanceled) {
                    if(!RenderCancellable(page,bmp,-region.X,-region.Y,pageWidth,pageHeight,token))return false;
                } else FPDF_RenderPageBitmap(bmp,page,-region.X,-region.Y,pageWidth,pageHeight,0,1);
                if(form!=IntPtr.Zero) {
                    token.ThrowIfCancellationRequested();
                    FPDF_FFLDraw(form,bmp,page,-region.X,-region.Y,pageWidth,pageHeight,0,1);
                }
                return true;
            } finally {FPDFBitmap_Destroy(bmp);}
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NeedToPause(IntPtr state);
        [StructLayout(LayoutKind.Sequential)] struct RenderPause {
            public int Version;
            public NeedToPause Callback;
            public IntPtr User;
        }
        const int ContinueRender=1,RenderFinished=2;

        static bool RenderCancellable(IntPtr page,IntPtr bitmap,int x,int y,int width,int height,CancellationToken token) {
            token.ThrowIfCancellationRequested();
            var pause=new RenderPause {Version=1,Callback=state=>token.IsCancellationRequested?1:0};
            try {
                int status=FPDF_RenderPageBitmap_Start(bitmap,page,x,y,width,height,0,1,ref pause);
                while(status==ContinueRender) {
                    token.ThrowIfCancellationRequested();
                    status=FPDF_RenderPage_Continue(page,ref pause);
                }
                token.ThrowIfCancellationRequested();
                return status==RenderFinished;
            } finally {FPDF_RenderPage_Close(page);GC.KeepAlive(pause.Callback);}
        }

        const System.IO.FileAccess FileAccessMode=System.IO.FileAccess.Read;
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern IntPtr LoadLibraryEx(string file,IntPtr reserved,uint flags);
        [DllImport(Library)] static extern void FPDF_InitLibrary();
        [DllImport(Library)] static extern IntPtr FPDF_LoadCustomDocument(ref FileAccess access,byte[] password);
        [DllImport(Library)] static extern uint FPDF_GetLastError();
        [DllImport(Library)] static extern int FPDF_GetPageCount(IntPtr document);
        [DllImport(Library)] static extern uint FPDF_GetDocPermissions(IntPtr document);
        [DllImport(Library)] static extern IntPtr FPDFDOC_InitFormFillEnvironment(IntPtr document,IntPtr info);
        [DllImport(Library)] static extern void FPDFDOC_ExitFormFillEnvironment(IntPtr form);
        [DllImport(Library)] static extern void FORM_OnAfterLoadPage(IntPtr page,IntPtr form);
        [DllImport(Library)] static extern void FORM_OnBeforeClosePage(IntPtr page,IntPtr form);
        [DllImport(Library)] static extern void FPDF_FFLDraw(IntPtr form,IntPtr bitmap,IntPtr page,int x,int y,int width,int height,int rotation,int flags);
        [DllImport(Library)] static extern void FPDF_CloseDocument(IntPtr doc);
        [DllImport(Library)] static extern IntPtr FPDF_LoadPage(IntPtr doc,int index);
        [DllImport(Library)] static extern void FPDF_ClosePage(IntPtr page);
        [DllImport(Library)] static extern float FPDF_GetPageWidthF(IntPtr page);
        [DllImport(Library)] static extern float FPDF_GetPageHeightF(IntPtr page);
        [DllImport(Library)] static extern int FPDF_GetFormType(IntPtr document);
        [DllImport(Library)] static extern int FPDFPage_GetRotation(IntPtr page);
        [DllImport(Library)] static extern int FPDFPage_GetAnnotCount(IntPtr page);
        [DllImport(Library)] static extern IntPtr FPDFPage_GetAnnot(IntPtr page,int index);
        [DllImport(Library)] static extern int FPDFAnnot_GetRect(IntPtr annotation,out PdfBounds bounds);
        [DllImport(Library)] static extern int FPDFAnnot_GetSubtype(IntPtr annot);
        [DllImport(Library)] static extern uint FPDFAnnot_GetAP(IntPtr annot,int mode,IntPtr buffer,uint size);
        [DllImport(Library)] static extern void FPDFPage_CloseAnnot(IntPtr annot);
        [DllImport(Library)] static extern int FPDFPage_HasTransparency(IntPtr page);
        [DllImport(Library)] static extern int FPDF_GetPageBoundingBox(IntPtr page,out PdfBounds bounds);
        [DllImport(Library)] static extern IntPtr FPDFText_LoadPage(IntPtr page);
        [DllImport(Library)] static extern void FPDFText_ClosePage(IntPtr textPage);
        [DllImport(Library)] static extern int FPDFText_CountChars(IntPtr textPage);
        [DllImport(Library)] static extern int FPDFText_GetText(IntPtr textPage,int start,int count,[Out] byte[] text);
        [DllImport(Library)] static extern int FPDFText_GetCharIndexFromTextIndex(IntPtr textPage,int index);
        [DllImport(Library)] static extern int FPDFText_GetCharBox(IntPtr textPage,int index,out double left,out double right,out double bottom,out double top);
        [DllImport(Library)] static extern int FPDFText_GetLooseCharBox(IntPtr textPage,int index,out PdfBounds bounds);
        [DllImport(Library)] static extern int FPDFText_GetCharOrigin(IntPtr textPage,int index,out double x,out double y);
        [DllImport(Library)] static extern float FPDFText_GetCharAngle(IntPtr textPage,int index);
        [DllImport(Library)] static extern int FPDF_PageToDevice(IntPtr page,int x,int y,int width,int height,int rotate,double px,double py,out int dx,out int dy);
        [DllImport(Library)] static extern uint FPDFText_GetUnicode(IntPtr textPage,int index);
        [DllImport(Library)] static extern IntPtr FPDFText_GetTextObject(IntPtr textPage,int index);
        [DllImport(Library)] static extern int FPDFPage_CountObjects(IntPtr page);
        [DllImport(Library)] static extern IntPtr FPDFPage_GetObject(IntPtr page,int index);
        [DllImport(Library)] static extern int FPDFPageObj_GetType(IntPtr obj);
        [DllImport(Library)] static extern int FPDFFormObj_CountObjects(IntPtr form);
        [DllImport(Library)] static extern IntPtr FPDFFormObj_GetObject(IntPtr form,uint index);
        [DllImport(Library)] static extern int FPDFPageObj_GetMatrix(IntPtr obj,out PdfMatrix matrix);
        [DllImport(Library)] static extern int FPDFPageObj_GetBounds(IntPtr obj,out float l,out float b,out float r,out float t);
        [DllImport(Library)] static extern IntPtr FPDFPageObj_GetClipPath(IntPtr obj);
        [DllImport(Library)] static extern int FPDFClipPath_CountPaths(IntPtr clip);
        [DllImport(Library)] static extern int FPDFClipPath_CountPathSegments(IntPtr clip,int path);
        [DllImport(Library)] static extern IntPtr FPDFClipPath_GetPathSegment(IntPtr clip,int path,int segment);
        [DllImport(Library)] static extern int FPDFPathSegment_GetPoint(IntPtr segment,out float x,out float y);
        static bool IsSyntheticBoldStroke(IntPtr obj,uint r,uint g,uint b) {
            uint sr,sg,sb,sa;
            if(FPDFPageObj_GetStrokeColor(obj,out sr,out sg,out sb,out sa)==0)return false;
            if(sa==0)return true;
            return Math.Abs((int)sr-(int)r)<=24&&Math.Abs((int)sg-(int)g)<=24&&Math.Abs((int)sb-(int)b)<=24;
        }

        [DllImport(Library)] static extern int FPDFPageObj_GetFillColor(IntPtr obj,out uint r,out uint g,out uint b,out uint a);
        [DllImport(Library)] static extern int FPDFPageObj_GetStrokeColor(IntPtr obj,out uint r,out uint g,out uint b,out uint a);
        [DllImport(Library)] static extern int FPDFPageObj_SetIsActive(IntPtr obj,int active);
        [DllImport(Library)] static extern int FPDFTextObj_GetTextRenderMode(IntPtr obj);
        [DllImport(Library)] static extern int FPDFTextObj_GetFontSize(IntPtr obj,out float size);
        [DllImport(Library)] static extern uint FPDFTextObj_GetText(IntPtr obj,IntPtr page,[Out] byte[] text,uint length);
        [DllImport(Library)] static extern IntPtr FPDFTextObj_GetFont(IntPtr obj);
        [DllImport(Library)] static extern UIntPtr FPDFFont_GetFamilyName(IntPtr font,[Out] byte[] buffer,UIntPtr length);
        [DllImport(Library)] static extern UIntPtr FPDFFont_GetBaseFontName(IntPtr font,[Out] byte[] buffer,UIntPtr length);
        [DllImport(Library)] static extern int FPDFFont_GetWeight(IntPtr font);
        [DllImport(Library)] static extern int FPDFFont_GetItalicAngle(IntPtr font,out int angle);
        [DllImport(Library)] static extern IntPtr FPDFBitmap_CreateEx(int w,int h,int format,IntPtr buffer,int stride);
        [DllImport(Library)] static extern int FPDFBitmap_FillRect(IntPtr bitmap,int x,int y,int w,int h,uint color);
        [DllImport(Library)] static extern void FPDF_RenderPageBitmap(IntPtr bitmap,IntPtr page,int x,int y,int w,int h,int rotate,int flags);
        [DllImport(Library)] static extern int FPDF_RenderPageBitmap_Start(IntPtr bitmap,IntPtr page,int x,int y,int w,int h,int rotate,int flags,ref RenderPause pause);
        [DllImport(Library)] static extern int FPDF_RenderPage_Continue(IntPtr page,ref RenderPause pause);
        [DllImport(Library)] static extern void FPDF_RenderPage_Close(IntPtr page);
        [DllImport(Library)] static extern void FPDFBitmap_Destroy(IntPtr bitmap);
    }
}
