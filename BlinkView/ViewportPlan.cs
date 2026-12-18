using System;
namespace BlinkView {
    // Carries a manual scale across pages of one document, including skipped
    // loading requests. Other documents and ordinary image navigation reset it.
    sealed class DocumentPageZoom {
        string document;
        double? pending;
        public bool FromBottom {get;private set;}
        public void Clear() {document=null;pending=null;FromBottom=false;}
        public void Navigate(string fromDocument,string toDocument,double? manualScale,bool fromBottom=false) {
            if(String.IsNullOrEmpty(fromDocument) || !String.Equals(fromDocument,toDocument,StringComparison.OrdinalIgnoreCase)) {Clear();return;}
            if(manualScale.HasValue && manualScale.Value>0.0 && !Double.IsNaN(manualScale.Value) && !Double.IsInfinity(manualScale.Value)) {
                document=toDocument;pending=manualScale;
            } else if(!String.Equals(document,toDocument,StringComparison.OrdinalIgnoreCase)) Clear();
            FromBottom=pending.HasValue&&fromBottom;
        }
        public double? Take(string forDocument) {
            double? result=Peek(forDocument);
            Clear();return result;
        }
        public double? Peek(string forDocument) {
            return !String.IsNullOrEmpty(forDocument)&&String.Equals(document,forDocument,StringComparison.OrdinalIgnoreCase)?pending:null;
        }
    }

    static class ViewportPlan {
        public const bool DefaultLeftHoldZoom = true;
        // Inverse of translate -> rotate -> scale; pad source pixels for the filter footprint.
        public static int[] Crop(int width,int height,double viewportWidth,double viewportHeight,double zoom,double panX,double panY,int rotation) {
            if(width<1 || height<1 || viewportWidth<=0 || viewportHeight<=0 || zoom<=0) return null;
            double rad=-rotation*Math.PI/180,cos=Math.Cos(rad),sin=Math.Sin(rad);
            double minX=Double.MaxValue,minY=Double.MaxValue,maxX=Double.MinValue,maxY=Double.MinValue;
            foreach(double x in new[]{-viewportWidth/2-panX,viewportWidth/2-panX}) foreach(double y in new[]{-viewportHeight/2-panY,viewportHeight/2-panY}) {
                double sx=(x*cos-y*sin)/zoom+width/2.0,sy=(x*sin+y*cos)/zoom+height/2.0;
                minX=Math.Min(minX,sx);maxX=Math.Max(maxX,sx);minY=Math.Min(minY,sy);maxY=Math.Max(maxY,sy);
            }
            int left=(int)Math.Max(0,Math.Min(width,Math.Floor(minX)-8)),top=(int)Math.Max(0,Math.Min(height,Math.Floor(minY)-8));
            int right=(int)Math.Max(0,Math.Min(width,Math.Ceiling(maxX)+8)),bottom=(int)Math.Max(0,Math.Min(height,Math.Ceiling(maxY)+8));
            return right>left && bottom>top?new[]{left,top,right-left,bottom-top}:null;
        }
        // Keep at least one corner reachable to the viewport center so the image can never be dragged off-screen.
        public static void ClampPan(double panX,double panY,double rw,double rh,double zoom,out double clampedX,out double clampedY) {
            if(rw<=0 || rh<=0 || zoom<=0 || Double.IsNaN(zoom) || Double.IsInfinity(zoom)) {
                clampedX=0; clampedY=0; return;
            }
            double maxPanX=rw*zoom*0.5;
            double maxPanY=rh*zoom*0.5;
            clampedX=Double.IsNaN(panX)?0:Math.Max(-maxPanX,Math.Min(maxPanX,panX));
            clampedY=Double.IsNaN(panY)?0:Math.Max(-maxPanY,Math.Min(maxPanY,panY));
        }
    }
}
