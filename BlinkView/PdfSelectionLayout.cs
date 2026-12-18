using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media;

namespace BlinkView {
    sealed class PdfSelectionLayout {
        internal struct Glyph {
            public Rect Box;
            public string Text;
        }
        public readonly List<Glyph> Glyphs=new List<Glyph>();

        public int Hit(Point point,bool nearest,double width,double height) {
            int best=-1;
            double distance=Double.PositiveInfinity;
            for(int i=0;i<Glyphs.Count;i++) {
                Rect r=Glyphs[i].Box;
                if(r.IsEmpty)continue;
                if(r.Contains(point))return i;
                if(!nearest)continue;
                double dx=Math.Max(0,Math.Max(r.Left-point.X,point.X-r.Right))*width;
                double dy=Math.Max(0,Math.Max(r.Top-point.Y,point.Y-r.Bottom))*height;
                double d=dx*dx+dy*dy;
                if(d<distance){best=i;distance=d;}
            }
            return best;
        }

        public IEnumerable<Rect> HighlightLines(int anchor,int end) {
            Rect line=Rect.Empty,previous=Rect.Empty;
            for(int i=Math.Min(anchor,end);i<=Math.Max(anchor,end);i++) {
                var glyph=Glyphs[i];
                Rect r=glyph.Box;
                if(r.IsEmpty&&glyph.Text!="\n"&&glyph.Text!="\r")continue;
                if(!line.IsEmpty&&(r.IsEmpty||
                    Math.Min(previous.Bottom,r.Bottom)-Math.Max(previous.Top,r.Top)<Math.Min(previous.Height,r.Height)*0.45||
                    Math.Max(previous.Left-r.Right,r.Left-previous.Right)>2*Math.Max(previous.Width,r.Width))) {
                    yield return line;line=Rect.Empty;
                }
                if(!r.IsEmpty) {line.Union(r);previous=r;}
            }
            if(!line.IsEmpty)yield return line;
        }

        public string Selected(int anchor,int end) {
            var text=new StringBuilder();
            for(int i=Math.Min(anchor,end);i<=Math.Max(anchor,end);i++)text.Append(Glyphs[i].Text);
            return text.ToString();
        }
    }

    static partial class PdfTraditional {
        // Use the same shaping and placement as RenderPlanOnPage. Only build individual
        // hit areas when a reader interacts with this page, never for the prefetch queue.
        static Rect[] ReplacementCells(PagePlan plan,TextRun run,string text,CancellationToken token) {
            if(text.Length==1)return new[]{run.PaintInk};
            Typeface face=plan.Font??run.OriginalFace;
            if(plan.Font!=null&&run.Bold)face=new Typeface(face.FontFamily,face.Style,FontWeights.Bold,face.Stretch);
            var culture=CultureInfo.GetCultureInfo(plan.Rule==PdfTextRule.Japanese?"ja-JP":
                plan.Rule==PdfTextRule.Portuguese?"pt-PT":plan.Rule==PdfTextRule.Simplified?"zh-CN":"zh-TW");
            var shaped=new FormattedText(text,culture,FlowDirection.LeftToRight,face,run.PaintSize,Brushes.Black,1.0);
            var cells=new Rect[text.Length];
            for(int i=0;i<cells.Length;i++) {
                token.ThrowIfCancellationRequested();
                var geometry=shaped.BuildHighlightGeometry(new Point(),i,1);
                Rect r=geometry==null?Rect.Empty:geometry.Bounds;
                cells[i]=r.IsEmpty?Rect.Empty:new Rect((run.PaintX+r.X*run.PaintScaleX)/run.PaintWidth,
                    (run.PaintY+r.Y)/run.PaintHeight,r.Width*run.PaintScaleX/run.PaintWidth,r.Height/run.PaintHeight);
                if(!cells[i].IsEmpty)cells[i].Intersect(new Rect(cells[i].X,run.PaintInk.Y,cells[i].Width,run.PaintInk.Height));
            }
            return cells;
        }

        public static PdfSelectionLayout ReadSelectionLayout(string entry,PagePlan plan,CancellationToken token) {
            var spans=new Dictionary<int,TextRun>();
            var result=WithDocumentPage(entry,token,(doc,page,number)=>{
                if(!CanCopyText(doc))return null;
                var tp=FPDFText_LoadPage(page);
                if(tp==IntPtr.Zero)return null;
                try {
                    var layout=new PdfSelectionLayout();
                    var replaced=new Dictionary<IntPtr,TextRun>();
                    if(plan!=null)foreach(var run in plan.ChangedRuns)
                        replaced[FPDFPage_GetObject(page,run.Order)]=run;
                    var emitted=new HashSet<IntPtr>();
                    var rects=new List<Rect>(1);
                    PdfBounds bounds;
                    if(FPDF_GetPageBoundingBox(page,out bounds)==0)return null;
                    int count=FPDFText_CountChars(tp);
                    for(int i=0;i<count;i++) {
                        token.ThrowIfCancellationRequested();
                        uint c=FPDFText_GetUnicode(tp,i);
                        if(c==0||c>0x10ffff||(c>=0xd800&&c<=0xdfff))continue;
                        IntPtr obj=FPDFText_GetTextObject(tp,i);
                        bool lineBreak=c==13||c==10;
                        TextRun run;
                        if(!lineBreak&&obj!=IntPtr.Zero&&replaced.TryGetValue(obj,out run)) {
                            if(!emitted.Add(obj))continue;
                            string text=plan.IsTextConverted?run.Converted:run.Text;
                            if(text.Length>0)spans.Add(layout.Glyphs.Count,run);
                            for(int j=0;j<text.Length;j++)layout.Glyphs.Add(new PdfSelectionLayout.Glyph {
                                Text=text[j].ToString(),Box=Rect.Empty});
                            continue;
                        }
                        if(!lineBreak&&obj!=IntPtr.Zero&&FPDFTextObj_GetTextRenderMode(obj)==3)continue;
                        rects.Clear();
                        if(!lineBreak&&obj!=IntPtr.Zero)
                            AddSearchBox(rects,page,1048576,bounds,SearchGlyphBox(tp,i,c));
                        layout.Glyphs.Add(new PdfSelectionLayout.Glyph {Text=Char.ConvertFromUtf32((int)c),
                            Box=rects.Count==0?Rect.Empty:rects[0]});
                    }
                    return layout;
                } finally {FPDFText_ClosePage(tp);}
            });
            // WPF shaping can run after releasing PDFium's process-wide render slot.
            if(result!=null)foreach(var span in spans) {
                token.ThrowIfCancellationRequested();
                TextRun run=span.Value;
                string text=plan.IsTextConverted?run.Converted:run.Text;
                var cells=ReplacementCells(plan,run,text,token);
                for(int j=0;j<cells.Length;j++) {
                    var glyph=result.Glyphs[span.Key+j];glyph.Box=cells[j];result.Glyphs[span.Key+j]=glyph;
                }
            }
            return result;
        }
    }
}
