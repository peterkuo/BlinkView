using System;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Media3D;

namespace BlinkView {
    // Use WPF's implicit sampler. No readback, recompression, or extra
    // full-resolution image in the loader. WPF can run ps_2_0 in software.
    sealed class ComicClarityEffect : ShaderEffect {
        static readonly DependencyProperty InputProperty=RegisterPixelShaderSamplerProperty(
            "Input",typeof(ComicClarityEffect),0,SamplingMode.NearestNeighbor);
        static readonly DependencyProperty ParametersProperty=DependencyProperty.Register(
            "Parameters",typeof(Point3D),typeof(ComicClarityEffect),
            new UIPropertyMetadata(new Point3D(1,1.05,0),PixelShaderConstantCallback(1)));
        public Brush Input { get {return (Brush)GetValue(InputProperty);} set {SetValue(InputProperty,value);} }
        public Point3D Parameters { get {return (Point3D)GetValue(ParametersProperty);} set {SetValue(ParametersProperty,value);} }

        static readonly DependencyProperty RadiusProperty=DependencyProperty.Register(
            "Radius",typeof(double),typeof(ComicClarityEffect),
            new UIPropertyMetadata(1.0,PixelShaderConstantCallback(2)));
        readonly int strength;
        readonly bool wide;
        internal int Style {get;private set;}
        ComicClarityEffect(PixelShader pixel,bool auto,int strength,bool wide,int style) {
            PixelShader=pixel;
            DdxUvDdyUvRegisterIndex=0;
            this.strength=strength;
            this.wide=wide;
            Style=style;
            double gain=strength/100.0;
            Parameters=new Point3D(auto?1:0,style==0?(auto?1.05:1.25)*gain:gain,style==2?1:0);
            SetValue(RadiusProperty,wide?2.0:1.0);
            UpdateShaderValue(RadiusProperty);
            UpdateShaderValue(InputProperty);
            UpdateShaderValue(ParametersProperty);
            Freeze();
        }
        [ThreadStatic] static ComicClarityEffect automatic,forced;
        [ThreadStatic] static bool unavailable,detailFailed;
        [ThreadStatic] static PixelShader pixel,detailPixel,rebuildPixel;
        [field:ThreadStatic] internal static event Action DetailUnavailable;
        internal static bool SupportsDetail {
            get {
                return !detailFailed && RenderOptions.ProcessRenderMode!=RenderMode.SoftwareOnly
                    && (RenderCapability.Tier>>16)>=2 && RenderCapability.IsPixelShaderVersionSupported(3,0);
            }
        }
        // A driver can reject bytecode on the composition thread after the
        // managed load succeeded. Repaint even if the reader has stopped.
        static void DetailFailed(object sender,EventArgs e) {
            if(detailFailed)return;
            detailFailed=true;
            PixelShader.InvalidPixelShaderEncountered-=DetailFailed;
            detailPixel=null;
            rebuildPixel=null;
            AppLog.Write("Clarity","Detail unavailable, using Natural");
            var notify=DetailUnavailable;
            if(notify!=null)notify();
        }
        static PixelShader LoadShader(string bytes) {
            var result=new PixelShader();
            using(var input=new MemoryStream(Convert.FromBase64String(bytes)))
                result.SetStreamSource(input);
            result.Freeze();
            return result;
        }
        internal static ComicClarityEffect For(int mode,int strength,double scale,int style) {
            if(mode==2||unavailable)return null;
            // Reuse the most recent frozen effect per mode, including when
            // the requested detail style has fallen back to Natural.
            bool wide=strength>=200&&scale>=1.999;
            var previous=mode==1?forced:automatic;
            if(previous!=null&&previous.strength==strength&&previous.wide==wide&&previous.Style==style)return previous;
            try {
                if(style==3&&rebuildPixel==null) {
                    PixelShader.InvalidPixelShaderEncountered+=DetailFailed;
                    rebuildPixel=LoadShader(ComicClarityShader.RebuildCode);
                } else if((style==1||style==2)&&detailPixel==null) {
                    PixelShader.InvalidPixelShaderEncountered+=DetailFailed;
                    detailPixel=LoadShader(ComicClarityShader.DetailCode);
                }
                if(style==0&&pixel==null)pixel=LoadShader(ComicClarityShader.Code);
                var chosen=style==0?pixel:(style==3?rebuildPixel:detailPixel);
                var effect=new ComicClarityEffect(chosen,mode==0,strength,wide,style);
                if(mode==1)forced=effect;else automatic=effect;
                return effect;
            } catch(Exception ex) {
                AppLog.Write("Clarity",ex.GetType().Name);
                if(style!=0) {
                    DetailFailed(null,EventArgs.Empty);
                    return For(mode,strength,scale,0);
                }
                unavailable=true;
                return null;
            }
        }
    }

    sealed class PhotoInspectEffect : ShaderEffect {
        static readonly DependencyProperty InputProperty=RegisterPixelShaderSamplerProperty(
            "Input",typeof(PhotoInspectEffect),0,SamplingMode.NearestNeighbor);
        static readonly DependencyProperty FlagsProperty=DependencyProperty.Register(
            "Flags",typeof(Point3D),typeof(PhotoInspectEffect),
            new UIPropertyMetadata(new Point3D(0,0,0),PixelShaderConstantCallback(1)));
        public Brush Input { get {return (Brush)GetValue(InputProperty);} set {SetValue(InputProperty,value);} }
        public Point3D Flags { get {return (Point3D)GetValue(FlagsProperty);} set {SetValue(FlagsProperty,value);} }

        PhotoInspectEffect(PixelShader pixel,bool clipping,bool peaking) {
            PixelShader=pixel;
            DdxUvDdyUvRegisterIndex=0;
            Flags=new Point3D(clipping?1:0,peaking?1:0,0);
            UpdateShaderValue(InputProperty);
            UpdateShaderValue(FlagsProperty);
            Freeze();
        }
        [ThreadStatic] static PixelShader inspectPixel;
        [ThreadStatic] static bool inspectUnavailable;
        [ThreadStatic] static PhotoInspectEffect[] cache;

        internal static PhotoInspectEffect For(bool clipping,bool peaking) {
            if((!clipping&&!peaking)||inspectUnavailable)return null;
            int idx=(clipping?1:0)|(peaking?2:0);
            if(cache==null)cache=new PhotoInspectEffect[4];
            if(cache[idx]!=null)return cache[idx];
            try {
                if(inspectPixel==null) {
                    var s=new PixelShader();
                    using(var input=new MemoryStream(Convert.FromBase64String(ComicClarityShader.InspectCode)))
                        s.SetStreamSource(input);
                    s.Freeze();
                    inspectPixel=s;
                }
                cache[idx]=new PhotoInspectEffect(inspectPixel,clipping,peaking);
                return cache[idx];
            } catch(Exception ex) {
                AppLog.Write("PhotoInspect",ex.GetType().Name);
                inspectUnavailable=true;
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
        internal DrawingContext PageLayer(DrawingContext normal,ShaderEffect effect) {
            if(effect==null)return normal;
            if(layer!=null)return layer;
            if(raster.Effect!=effect)raster.Effect=effect;
            layer=raster.RenderOpen();
            layer.PushClip(new RectangleGeometry(new Rect(RenderSize)));
            return layer;
        }
        internal void ClearLayer() {
            if(ClarityActive) {
                raster.Effect=null;
                raster.RenderOpen().Close();
                ClarityActive=false;
            }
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
        internal Func<Picture,double,ShaderEffect> ComicMode;
    }

    sealed partial class Viewer {
        bool photoClipping,photoPeaking;
        readonly System.Windows.Controls.MenuItem photoClippingOption=new System.Windows.Controls.MenuItem {IsCheckable=true};
        readonly System.Windows.Controls.MenuItem photoPeakingOption=new System.Windows.Controls.MenuItem {IsCheckable=true};

        void TogglePhotoClipping() {
            photoClipping=!photoClipping;
            RefreshComicClarity();
            Notice(I18n.T(photoClipping?"過曝／欠曝警告：開（紅＝過曝、藍＝欠曝）":"過曝／欠曝警告：關"));
        }
        void TogglePhotoPeaking() {
            photoPeaking=!photoPeaking;
            RefreshComicClarity();
            Notice(I18n.T(photoPeaking?"對焦峰值：開":"對焦峰值：關"));
        }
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
        bool DetailAvailable {
            get {
                if(!ComicClarityEffect.SupportsDetail)return false;
                var source=PresentationSource.FromVisual(this);
                var target=source==null?null:source.CompositionTarget as HwndTarget;
                return target!=null && target.RenderMode!=RenderMode.SoftwareOnly;
            }
        }
        void OnDetailUnavailable() {
            if(settings.ComicClarityStyle!=0)Dispatcher.BeginInvoke(new Action(RefreshComicClarity));
        }
        ShaderEffect ClarityMode(Picture p,double scale) {
            if((photoClipping||photoPeaking)&&p!=null&&!p.IsPdf) {
                var inspect=PhotoInspectEffect.For(photoClipping,photoPeaking);
                if(inspect!=null)return inspect;
            }
            int mode=settings.ComicTextClarity;
            if(mode==2||!ComicPageAllowed(p)||mode==0&&!(p.IsPdf||p.BookImage))return null;
            int style=settings.ComicClarityStyle;
            if(style!=0&&!DetailAvailable)style=0;
            return ComicClarityEffect.For(mode,settings.ComicClarityStrength,scale,style);
        }
        void RefreshComicClarity() {
            surface.InvalidateVisual();
            if(stripSurface!=null&&stripMode)stripSurface.InvalidateVisual();
            if(gridSide>1)foreach(var cell in cellImages)if(cell!=null)cell.InvalidateVisual();
        }
    }
}
