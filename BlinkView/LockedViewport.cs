using System;
using System.Collections.Generic;
using System.Linq;

namespace BlinkView {
    // Immutable view data, with no image/cache references. Paths keep cells and
    // page history attached to their images when a list is sorted or renamed.
    sealed class GridViewportBookmark {
        public readonly LockedViewport View;
        readonly Dictionary<string,LockedViewport> cells;
        readonly string[] trail;
        public GridViewportBookmark(LockedViewport view,IDictionary<string,LockedViewport> cellViews,IEnumerable<string> pageTrail) {
            View=view??LockedViewport.FitWindow;
            cells=cellViews==null?new Dictionary<string,LockedViewport>(StringComparer.OrdinalIgnoreCase):
                new Dictionary<string,LockedViewport>(cellViews,StringComparer.OrdinalIgnoreCase);
            trail=pageTrail==null?new string[0]:pageTrail.ToArray();
        }
        public LockedViewport CellView(string path) {
            LockedViewport value;
            return path!=null&&cells.TryGetValue(path,out value)?value:null;
        }
        public string[] PageTrail {get{return (string[])trail.Clone();}}
        public GridViewportBookmark Remap(string from,string to) {
            var remapped=new Dictionary<string,LockedViewport>(StringComparer.OrdinalIgnoreCase);
            foreach(var pair in cells)remapped[RenamePolicy.Replace(pair.Key,from,to)]=pair.Value;
            return new GridViewportBookmark(View,remapped,trail.Select(p=>RenamePolicy.Replace(p,from,to)));
        }
    }

    sealed class LockedViewport {
        public static readonly LockedViewport FitWindow=new LockedViewport(true,false,1,1,0,0,0,0);
        public readonly bool Fit,Fill;
        public readonly double PhysicalZoom,X,Y;
        readonly int imageWidth,imageHeight,orientation;
        readonly double screenWidth,screenHeight,screenPanX,screenPanY;

        public LockedViewport(bool fit,bool fill,double zoom,double deviceScale,int width,int height,double panX,double panY,
            double viewportWidth=0,double viewportHeight=0,int orientation=1) {
            Fit=fit;
            Fill=fill;
            PhysicalZoom=zoom*deviceScale;
            imageWidth=width;
            imageHeight=height;
            this.orientation=orientation;
            screenWidth=viewportWidth*deviceScale;
            screenHeight=viewportHeight*deviceScale;
            screenPanX=panX*deviceScale;
            screenPanY=panY*deviceScale;
            X=Anchor(panX,width*zoom);
            Y=Anchor(panY,height*zoom);
        }

        public void ResolvePan(int width,int height,int orientation,double viewportWidth,double viewportHeight,
            double deviceScale,out double x,out double y) {
            bool sameGeometry=width==imageWidth&&height==imageHeight&&orientation==this.orientation&&
                Math.Abs(screenWidth-viewportWidth*deviceScale)<0.01&&Math.Abs(screenHeight-viewportHeight*deviceScale)<0.01;
            double zoom=PhysicalZoom/deviceScale;
            x=sameGeometry?screenPanX/deviceScale:Pan(X,width*zoom,viewportWidth);
            y=sameGeometry?screenPanY/deviceScale:Pan(Y,height*zoom,viewportHeight);
        }

        static double Anchor(double pan,double size) {
            return size<=0?0.5:Math.Max(0,Math.Min(1,0.5-pan/size));
        }

        public static double Pan(double anchor,double imageSize,double viewportSize) {
            double limit=Math.Max(0,(imageSize-viewportSize)/2);
            return Math.Max(-limit,Math.Min(limit,(0.5-anchor)*imageSize));
        }

        public int DetailEdge(int width,int height,int previewEdge,long detailBytes,int visibleCount) {
            int max=Math.Max(width,height);
            if(Fit||max<=previewEdge)return 0;
            // The loader has already deducted the visible base images. Each BGRA pixel takes four bytes.
            double pixelBudget=detailBytes/(4.0*Math.Max(1,visibleCount));
            int budgetEdge=(int)Math.Min(8192,Math.Floor(max*Math.Min(1,Math.Sqrt(pixelBudget/(width*(double)height)))));
            double desiredEdge=Math.Ceiling(max*Math.Min(1,PhysicalZoom)/256)*256;
            int edge=(int)Math.Min(budgetEdge,desiredEdge);
            return edge>previewEdge?edge:0;
        }
    }
}
