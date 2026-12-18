using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BlinkView {
    // Immutable snapshot. No worker reads WPF objects. The same mapping is used
    // to request, validate and draw, including physical-pixel snapping at 1:1.
    sealed class RawViewport {
        readonly double vw,vh,zoom,dpi,panX,panY;
        readonly int angle;
        readonly bool mirror;
        readonly LockedViewport anchor;
        internal RawViewport(ImageSurface surface,bool next) {
            vw=surface.ActualWidth;vh=surface.ActualHeight;
            dpi=surface.DeviceScale;zoom=next?1/dpi:surface.Zoom;
            if(next || surface.Picture==null)return;
            angle=surface.Rotation;mirror=surface.FlipHorizontal;
            anchor=surface.RawAnchor;
            bool swap=angle%180!=0;
            panX=surface.Pan.X/(swap?surface.Picture.Height:surface.Picture.Width);
            panY=surface.Pan.Y/(swap?surface.Picture.Width:surface.Picture.Height);
        }
        internal Int32Rect Visible(int w,int h,out Matrix placement) {
            placement=Matrix.Identity;
            if(vw<=0 || vh<=0 || !(dpi*zoom>=0.999999) || angle%90!=0)return Int32Rect.Empty;
            int rw=angle%180==0?w:h,rh=angle%180==0?h:w;
            double x=vw/2+panX*rw,y=vh/2+panY*rh;
            // The camera JPEG may fit entirely at 100%. Its clamped pan
            // must not replace the subject position of the developed frame.
            if(anchor!=null && !anchor.Fit) {
                x=vw/2+LockedViewport.Pan(anchor.X,rw*zoom,vw);
                y=vh/2+LockedViewport.Pan(anchor.Y,rh*zoom,vh);
            }
            if(Math.Abs(zoom*dpi-1)<0.000001) {
                double a=rw*zoom*dpi/2,b=rh*zoom*dpi/2;
                x=(Math.Round(x*dpi-a)+a)/dpi;
                y=(Math.Round(y*dpi-b)+b)/dpi;
            }
            placement.Translate(-w/2.0,-h/2.0);
            placement.Scale(zoom,zoom);
            placement.Rotate(angle);
            if(mirror)placement.Scale(-1,1);
            placement.Translate(x,y);
            var inverse=placement;
            inverse.Invert();
            var rect=Rect.Transform(new Rect(0,0,vw,vh),inverse);
            rect.Intersect(new Rect(0,0,w,h));
            if(rect.IsEmpty)return Int32Rect.Empty;
            int left=(int)Math.Floor(rect.Left),top=(int)Math.Floor(rect.Top);
            return new Int32Rect(left,top,(int)Math.Ceiling(rect.Right)-left,(int)Math.Ceiling(rect.Bottom)-top);
        }
    }

    sealed class RawFocus {
        internal BitmapSource Pixels;
        internal int W,H;
        internal Int32Rect Area;
        internal FileStamp Stamp;
        internal PhotoDisplay Colors;
        internal bool Drawn;
        internal int Generation;
        internal long Bytes {get {return 4L*Area.Width*Area.Height;}}
        internal bool Covers(RawViewport view,out Matrix placement) {
            var now=view.Visible(W,H,out placement);
            return !now.IsEmpty && now.X>=Area.X && now.Y>=Area.Y &&
                now.X+now.Width<=Area.X+Area.Width && now.Y+now.Height<=Area.Y+Area.Height;
        }
    }

    sealed partial class ImageSurface {
        internal RawFocus EarlyRaw;
        internal LockedViewport RawAnchor;
        internal Picture FocusSource;
        bool PaintRawFocus(DrawingContext dc) {
            var tile=EarlyRaw;
            if(tile!=null)tile.Drawn=false;
            if(tile==null || Picture!=FocusSource || FitMode || DisplayColors!=tile.Colors || AnimationFrame!=null ||
                !FileStamp.Same(Picture.SourceStamp,tile.Stamp))return false;
            Matrix placement;
            var area=tile.Area;
            // Never paste a fraction of a new crop over the potentially
            // differently cropped in-camera JPEG. Pan outside? Use that JPEG.
            if(!tile.Covers(new RawViewport(this,false),out placement))return false;
            dc.PushTransform(new MatrixTransform(placement));
            dc.DrawImage(tile.Pixels,new Rect(area.X,area.Y,area.Width,area.Height));
            dc.Pop();
            tile.Drawn=true;
            return true;
        }
    }
    static partial class RawDevelopment {
        internal sealed partial class Demand {
            internal volatile RawViewport Viewport;
            readonly object focusGate=new object();
            RawFocus tile;
            Loader owner;
            Action<RawFocus> deliver;
            bool closed;
            internal bool HasFocus {get {lock(focusGate)return tile!=null;}}
            internal void Subscribe(Action<RawFocus> callback) {
                RawFocus ready;
                lock(focusGate) {if(closed)return;deliver=callback;ready=tile;}
                if(ready!=null)callback(ready);
            }
            internal void Publish(RawFocus part,Loader source) {
                Action<RawFocus> show;
                lock(focusGate) {
                    if(closed || tile!=null || !source.ChargeAuxiliaryPixels(part.Bytes))return;
                    owner=source;tile=part;show=deliver;
                }
                if(show!=null)show(part);
            }
            internal void Drop() {
                lock(focusGate) {
                    closed=true;
                    if(tile!=null)owner.ChargeAuxiliaryPixels(-tile.Bytes);
                    tile=null;owner=null;deliver=null;
                }
            }
        }
        const int ViewOffer=-1438;
        static partial class Bayer {
            [DllImport(BayerDll,CallingConvention=C)] static extern int bv_can_region(IntPtr raw);
            [DllImport(BayerDll,CallingConvention=C)] static extern int bv_region(IntPtr raw,int x,int y,int w,int h,[Out] int[] info);
            [DllImport(BayerDll,CallingConvention=C)] static extern IntPtr bv_roi_data(IntPtr raw);
            static bool OfferView(IntPtr raw,int w,int h,BinaryWriter writer,IntPtr pipe,BinaryReader request) {
                if(bv_can_region(raw)!=1)return true;
                writer.Write(ViewOffer);writer.Write(w);writer.Write(h);writer.Flush();
                int width=request.ReadInt32();
                if(width==0)return true;
                int height=request.ReadInt32(),left=request.ReadInt32(),top=request.ReadInt32();
                if(width<16 || height<16 || width>w || height>h || left<0 || top<0 || left>w-width || top>h-height)return false;
                var info=new int[4];
                if(bv_region(raw,left,top,width,height,info)!=0 || info[0]!=left || info[1]!=top ||
                    info[2]!=width || info[3]!=height)return false;
                IntPtr pixels=bv_roi_data(raw);
                return pixels!=IntPtr.Zero && SendPixels(writer,pipe,pixels,width,height)==0;
            }
        }

        internal sealed partial class Session {
            void AcceptView(Demand demand,FileStamp stamp,string path,PhotoDisplay colors,CancellationToken token,
                Loader source,ref Action<long> started) {
                int w=output.ReadInt32(),h=output.ReadInt32();
                if(w>65535 || h>65535 || Area(w,h)<=0)throw new InvalidDataException();
                // Re-read the latest viewport after unpack. A preload may have
                // become foreground, or the user may already have panned.
                var view=demand==null?null:demand.Viewport;
                Matrix unused;
                var box=view==null?Int32Rect.Empty:view.Visible(w,h,out unused);
                long area=(long)box.Width*box.Height;
                // The qualified CR2 (EOS 7D) exceeded the two-level display
                // tolerance through monitor ICC. Still accelerate the full image.
                // Use identified geometry, not the suffix of a possibly renamed
                // file. The current policy admits only the 7D at this size.
                bool colorSafe=colors==PhotoDisplay.Standard || w!=5202 || h!=3464;
                bool use=colorSafe && box.Width>=16 && box.Height>=16 && area<(long)w*h && !demand.HasFocus && source.AllowBayer &&
                    source.AuxiliaryRoom>=8L*w*h+4*area && Room(18L*w*h+12*area);
                token.ThrowIfCancellationRequested();
                input.Write(use?box.Width:0);
                if(use) {input.Write(box.Height);input.Write(box.X);input.Write(box.Y);}
                input.Flush();
                if(started!=null) {
                    var notify=started;
                    started=null;
                    notify((long)w*h);
                }
                if(!use)return;
                if(output.ReadInt32()!=box.Width || output.ReadInt32()!=box.Height)throw new InvalidDataException();
                BitmapSource image;
                ReadSlice(output,box.Width,box.Height,new byte[checked(box.Width*3*Math.Min(box.Height,128))],
                    token,colors,out image);
                token.ThrowIfCancellationRequested();
                if(!FileStamp.Same(stamp,FileStamp.ReadPhysical(path)))throw new InvalidDataException();
                demand.Publish(new RawFocus{W=w,H=h,Area=box,Stamp=stamp,Colors=colors,Pixels=image},source);
            }
        }
    }
}
