using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BlinkView {
    // The surface owns placement, clip, input and overlays. Pixel identity is
    // the frozen, monitor-correct view, never a filename or a slot number.
    struct GridRaster {
        internal readonly Picture Source;
        internal readonly BitmapSource Pixels;
        internal readonly Rect Bounds;
        internal readonly int Width,Height;
        internal GridRaster(Picture source,BitmapSource pixels,Rect bounds) {
            Source=source;Pixels=pixels;Bounds=bounds;
            Width=pixels.PixelWidth;Height=pixels.PixelHeight;
        }
    }
    interface IGridRenderer {
        void Forget(ImageSurface owner);
        // true only after recording a draw for these pixels in this context.
        bool Draw(ImageSurface owner,DrawingContext dc,GridRaster raster);
    }
    sealed class WpfGridRenderer : IGridRenderer {
        public void Forget(ImageSurface owner) {}
        internal static readonly WpfGridRenderer Instance=new WpfGridRenderer();
        public bool Draw(ImageSurface owner,DrawingContext dc,GridRaster raster) {
            dc.DrawImage(raster.Pixels,raster.Bounds);
            return true;
        }
    }
    sealed partial class ImageSurface {
        internal IGridRenderer GridRenderer;
        void DrawBaseImage(DrawingContext dc,ImageSource display,Rect target) {
            var source=display as BitmapSource;
            if(source==null){dc.DrawImage(display,target);return;}
            var pixels=DisplayPixels(source);
            if(GridRenderer==null||Picture.IsPdf||AnimationFrame!=null||source!=Picture.Bitmap||pixels==null){
                dc.DrawImage(pixels,target);return;
            }
            var raster=new GridRaster(Picture,pixels,target);
            if(!GridRenderer.Draw(this,dc,raster))
                WpfGridRenderer.Instance.Draw(this,dc,raster);
        }
    }
}
