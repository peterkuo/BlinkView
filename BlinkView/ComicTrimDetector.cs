using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BlinkView {
    // Run on the worker's existing decoded raster, before publishing it.
    // The result is the fraction removed from EACH side in fit mode.
    internal static class ComicTrimDetector {
        internal static double Detect(BitmapSource image) {
            if(image==null || image is BitmapFrame || image is BitmapImage && ((BitmapImage)image).CacheOption!=BitmapCacheOption.OnLoad)
                return 0;
            try { return Sample(image); }
            catch(ArgumentException) {return 0;}
            catch(InvalidOperationException) {return 0;}
            catch(NotSupportedException) {return 0;}
            catch(System.IO.IOException) {return 0;}
            catch(System.Runtime.InteropServices.COMException) {return 0;}
        }

        static double Sample(BitmapSource image) {
            int w=image.PixelWidth,h=image.PixelHeight;
            if(Math.Min(w,h)<96 || Math.Max(w,h)>3L*Math.Min(w,h))return 0;
            PixelFormat f=image.Format;
            bool alpha=f==PixelFormats.Pbgra32 || f==PixelFormats.Bgra32;
            if(!alpha && f!=PixelFormats.Bgr32 && f!=PixelFormats.Bgr24 && f!=PixelFormats.Rgb24)return 0;
            int bytes=f.BitsPerPixel/8;
            // One scanline must fit in the verifier's 64 KiB scratch space.
            const int scratch=65536;
            if(w>scratch/bytes)return 0;
            var data=new byte[scratch];
            int stride=w*bytes;
            image.CopyPixels(new Int32Rect(0,0,w,1),data,stride,0);
            int paper=data[0];
            if(paper>8 && paper<247)return 0;
            // A sparse thumbnail of the decoded preview. Require substantial
            // ink and an abrupt transition near the first non-paper sample.
            int nx=Math.Min(128,w),ny=Math.Min(128,h),ink=0;
            double border=0.5,strong=0.5;
            for(int j=0;j<ny;j++) {
                int y=j*(h-1)/(ny-1);
                if(y>0)image.CopyPixels(new Int32Rect(0,y,w,1),data,stride,0);
                double dy=(double)Math.Min(y,h-1-y)/h;
                for(int i=0;i<nx;i++) {
                    int x=i*(w-1)/(nx-1),p=x*bytes;
                    if(alpha && data[p+3]!=255)return 0;
                    int d=Math.Max(Math.Abs(data[p]-paper),Math.Max(Math.Abs(data[p+1]-paper),Math.Abs(data[p+2]-paper)));
                    if(d<=4)continue;
                    double dist=Math.Min(dy,(double)Math.Min(x,w-1-x)/w);
                    if(dist<0.035)return 0;
                    border=Math.Min(border,dist);
                    if(d>=64){ink++;strong=Math.Min(strong,dist);}
                }
            }
            if(ink*100<nx*ny || strong>border+0.02)return 0;
            // Round down in 2% steps with a 1.5% safety margin. Limit the
            // experimental enlargement to 1/(1-2*0.12) even on title pages.
            double trim=Math.Min(6,Math.Floor((border-0.015)*50))/50;
            if(trim<=0)return 0;
            int bx=(int)Math.Ceiling(w*trim)+1,by=(int)Math.Ceiling(h*trim)+1;
            // Verify every discarded pixel, including tiny page numbers and
            // one-pixel rules between samples. Never allocate a cropped image.
            if(!Uniform(image,data,bytes,alpha,paper,0,0,w,by) ||
               !Uniform(image,data,bytes,alpha,paper,0,h-by,w,by) ||
               !Uniform(image,data,bytes,alpha,paper,0,by,bx,h-2*by) ||
               !Uniform(image,data,bytes,alpha,paper,w-bx,by,bx,h-2*by))return 0;
            return trim;
        }

        static bool Uniform(BitmapSource image,byte[] data,int bytes,bool alpha,int paper,int x,int y,int w,int h) {
            int stride=w*bytes,step=data.Length/stride,lo=paper-4,hi=paper+4;
            for(int n=0;n<h;n+=step) {
                int rows=Math.Min(step,h-n);
                image.CopyPixels(new Int32Rect(x,y+n,w,rows),data,stride,0);
                for(int i=0;i<rows*stride;i+=bytes) {
                    if(data[i]<lo||data[i]>hi||data[i+1]<lo||data[i+1]>hi||
                       data[i+2]<lo||data[i+2]>hi||(alpha&&data[i+3]!=255))return false;
                }
            }
            return true;
        }
    }
}
