using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace BlinkView {
    // Use WPF's implicit sampler. No readback, recompression, or extra
    // full-resolution image in the loader. WPF can run ps_2_0 in software.
    sealed class ComicClarityEffect : ShaderEffect {
        static readonly DependencyProperty InputProperty=RegisterPixelShaderSamplerProperty(
            "Input",typeof(ComicClarityEffect),0,SamplingMode.NearestNeighbor);
        static readonly DependencyProperty ParametersProperty=DependencyProperty.Register(
            "Parameters",typeof(Point),typeof(ComicClarityEffect),
            new UIPropertyMetadata(new Point(1,1.05),PixelShaderConstantCallback(1)));
        public Brush Input { get {return (Brush)GetValue(InputProperty);} set {SetValue(InputProperty,value);} }
        public Point Parameters { get {return (Point)GetValue(ParametersProperty);} set {SetValue(ParametersProperty,value);} }

        static readonly DependencyProperty RadiusProperty=DependencyProperty.Register(
            "Radius",typeof(double),typeof(ComicClarityEffect),
            new UIPropertyMetadata(1.0,PixelShaderConstantCallback(2)));
        readonly int strength;
        readonly bool wide;
        ComicClarityEffect(PixelShader pixel,bool auto,int strength,bool wide) {
            PixelShader=pixel;
            DdxUvDdyUvRegisterIndex=0;
            this.strength=strength;
            this.wide=wide;
            Parameters=new Point(auto?1:0,(auto?1.05:1.25)*(strength/100.0));
            SetValue(RadiusProperty,wide?2.0:1.0);
            UpdateShaderValue(RadiusProperty);
            UpdateShaderValue(InputProperty);
            UpdateShaderValue(ParametersProperty);
            Freeze();
        }
        [ThreadStatic] static ComicClarityEffect automatic,forced;
        [ThreadStatic] static bool unavailable;
        [ThreadStatic] static PixelShader pixel;
        internal static ComicClarityEffect For(int mode,int strength,double scale) {
            if(mode==2||unavailable)return null;
            // Reuse the shader while dragging. Keep at most one effect per mode
            // and radius, even when several windows use different strengths.
            bool wide=strength>=200&&scale>=1.999;
            var previous=mode==1?forced:automatic;
            if(previous!=null&&previous.strength==strength&&previous.wide==wide)return previous;
            try {
                if(pixel==null) {
                    pixel=new PixelShader();
                    using(var input=new MemoryStream(Convert.FromBase64String(ComicClarityShader.Code)))
                        pixel.SetStreamSource(input);
                    pixel.Freeze();
                }
                var effect=new ComicClarityEffect(pixel,mode==0,strength,wide);
                if(mode==1)forced=effect;else automatic=effect;
                return effect;
            } catch(Exception ex) {
                unavailable=true;
                AppLog.Write("Clarity",ex.GetType().Name);
                return null;
            }
        }
    }

    // One viewport-sized layer for eligible page pixels. Adjacent raster
    // slices share the same sampler, so the filter has no tile boundaries.
    // Normal pictures, text pages and controls stay on their normal paths.
    abstract class ComicSurface : FrameworkElement {
        readonly DrawingVisual raster=new DrawingVisual();
        DrawingContext layer;
        internal bool ClarityActive {get;private set;}
        protected ComicSurface() {AddVisualChild(raster);}
        protected override int VisualChildrenCount {get{return 1;}}
        protected override Visual GetVisualChild(int index) {
            if(index!=0)throw new ArgumentOutOfRangeException("index");
            return raster;
        }
        internal DrawingContext PageLayer(DrawingContext normal,ComicClarityEffect effect) {
            if(effect==null)return normal;
            if(layer!=null)return layer;
            if(raster.Effect!=effect)raster.Effect=effect;
            layer=raster.RenderOpen();
            layer.PushClip(new RectangleGeometry(new Rect(RenderSize)));
            return layer;
        }
        protected sealed override void OnRender(DrawingContext dc) {
            try {PaintSurface(dc);}
            finally {
                if(layer!=null) {
                    layer.Pop();
                    layer.Close();
                    layer=null;
                    ClarityActive=true;
                } else if(ClarityActive) {
                    raster.Effect=null;
                    raster.RenderOpen().Close();
                    ClarityActive=false;
                }
            }
        }
        protected abstract void PaintSurface(DrawingContext dc);
    }

    sealed partial class ImageSurface {
        internal Func<Picture,double,ComicClarityEffect> ComicMode;
    }

    sealed partial class Viewer {
        static bool ComicPageAllowed(Picture p) {
            return p!=null&&(!p.IsPdf||p.PdfNativeImagePage&&!p.PdfHasVisibleText);
        }
        bool ComicClarityAvailable {
            get {
                if(current==null)return false;
                if(!PdfSource.IsEntry(current))return true;
                return ComicPageAllowed(stripMode?StripCurrentPicture():surface.Picture);
            }
        }
        ComicClarityEffect ClarityMode(Picture p,double scale) {
            int mode=settings.ComicTextClarity;
            if(mode==2||!ComicPageAllowed(p)||mode==0&&!(p.IsPdf||p.BookImage))return null;
            return ComicClarityEffect.For(mode,settings.ComicClarityStrength,scale);
        }
        void RefreshComicClarity() {
            surface.InvalidateVisual();
            if(stripSurface!=null&&stripMode)stripSurface.InvalidateVisual();
            if(gridSide>1)foreach(var cell in cellImages)if(cell!=null)cell.InvalidateVisual();
        }
    }
}
