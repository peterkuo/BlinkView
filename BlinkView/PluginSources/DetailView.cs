using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BlinkViewPlugins {
    public static partial class DetailView {
        // Keep the 1352 entry point for hosts using the first plug-in contract.
        public static BitmapSource Render(BitmapSource source,Int32Rect output,Int32Rect selection,
                                          int effect,int strength,CancellationToken token) {
            if(effect<0||effect>2||strength<1||strength>3)throw new ArgumentOutOfRangeException();
            int level=strength*25;
            return RenderStack(source,output,selection,effect==0?level:0,effect==1?level:0,effect==2?level:0,0,0,50,token);
        }

        struct Tap {public int X,Y; public double Weight;}

        // A centered, uniform linear exposure. Sample its regularized inverse
        // in frequency space, then window the spatial kernel to bound tile halos.
        static Tap[] MotionKernel(double dx,double dy,int noise,out int margin) {
            double length=Math.Sqrt(dx*dx+dy*dy);
            margin=0;
            if(length<1.5)return new Tap[0];
            if(!(length<=64.00001))throw new ArgumentOutOfRangeException("length");
            const int bins=256;
            var response=new double[bins/2+1];
            double k=0.008+0.22*Math.Pow(noise/100.0,2);
            response[0]=1;
            for(int f=1;f<response.Length;f++) {
                double a=Math.PI*f/bins;
                double h=Math.Sin(length*a)/(length*Math.Sin(a));
                response[f]=h*(1+k)/(h*h+k);
            }
            int radius=Math.Min(96,(int)Math.Ceiling(2.5*length));
            var weights=new Dictionary<Int32Rect,double>();
            for(int t=-radius;t<=radius;t++) {
                double sum=response[0]+response[bins/2]*((t&1)==0?1:-1);
                for(int f=1;f<bins/2;f++)sum+=2*response[f]*Math.Cos(2*Math.PI*f*t/bins);
                double weight=(sum/bins)*(0.5+0.5*Math.Cos(Math.PI*t/(radius+1)));
                double x=t*dx/length,y=t*dy/length;
                int ix=(int)Math.Floor(x),iy=(int)Math.Floor(y);
                for(int j=0;j<2;j++)for(int i=0;i<2;i++) {
                    double w=weight*(1-Math.Abs(x-ix-i))*(1-Math.Abs(y-iy-j));
                    if(Math.Abs(w)<1e-10)continue;
                    var key=new Int32Rect(ix+i,iy+j,1,1);
                    double prior;weights.TryGetValue(key,out prior);weights[key]=prior+w;
                }
            }
            var taps=new List<Tap>();
            foreach(var p in weights) {
                if(p.Key.X==0&&p.Key.Y==0)continue;
                taps.Add(new Tap {X=p.Key.X,Y=p.Key.Y,Weight=p.Value});
                margin=Math.Max(margin,Math.Max(Math.Abs(p.Key.X),Math.Abs(p.Key.Y)));
            }
            return taps.ToArray();
        }

        public static BitmapSource RenderStack(BitmapSource source,Int32Rect output,Int32Rect selection,
                    int tone,int color,int sharp,double dx,double dy,int noise,CancellationToken token) {
            if(tone<0||tone>100||color<0||color>100||sharp<0||sharp>100||noise<0||noise>100)
                throw new ArgumentOutOfRangeException();
            token.ThrowIfCancellationRequested();
            if(source.Format!=PixelFormats.Bgra32)source=new FormatConvertedBitmap(source,PixelFormats.Bgra32,null,0);
            int width=source.PixelWidth,height=source.PixelHeight,margin;
            var taps=MotionKernel(dx,dy,noise,out margin);
            margin=Math.Max(margin,tone+color>0?5:1);
            int stride=checked(output.Width*4);
            int left=Math.Max(0,output.X-margin),right=Math.Min(width,output.X+output.Width+margin);
            int columns=right-left,sourceStride=checked(columns*4),band=Math.Min(64,output.Height);
            var input=new byte[checked((band+2*margin)*sourceStride)];
            var pixels=new byte[checked(band*stride)];
            var luma=taps.Length==0?null:new float[input.Length/4];
            var offsets=new int[taps.Length];
            for(int t=0;t<taps.Length;t++)offsets[t]=taps[t].Y*columns+taps[t].X;
            var result=new WriteableBitmap(output.Width,output.Height,96,96,PixelFormats.Bgra32,null);
            int startX=Math.Max(selection.X,output.X),endX=Math.Min(selection.X+selection.Width,output.X+output.Width);
            for(int first=0;first<output.Height;first+=band) {
                token.ThrowIfCancellationRequested();
                int rows=Math.Min(band,output.Height-first),top=Math.Max(0,output.Y+first-margin);
                int bottom=Math.Min(height,output.Y+first+rows+margin);
                source.CopyPixels(new Int32Rect(left,top,columns,bottom-top),input,sourceStride,0);
                if(luma!=null)for(int i=0;i<(bottom-top)*columns;i++)luma[i]=(float)Luma(input,i*4);
                var po=new ParallelOptions { CancellationToken=token };
                Parallel.For(0,rows,po,row=>{
                    int y=output.Y+first+row,line=(y-top)*sourceStride;
                    Buffer.BlockCopy(input,line+4*(output.X-left),pixels,row*stride,stride);
                    if(y<selection.Y||y>=selection.Y+selection.Height)return;
                    for(int x=startX;x<endX;x++) {
                        int column=4*(x-left),i=line+column,dst=row*stride+4*(x-output.X);
                        if(input[i+3]==0)continue;
                        double lum=Luma(input,i),delta=0,cb=0,cg=0,cr=0;
                        if(tone+color>0) {
                            int a=line+4*(Math.Max(0,x-5)-left),b=line+4*(Math.Min(width-1,x+5)-left);
                            int c=(Math.Max(0,y-5)-top)*sourceStride+column,d=(Math.Min(height-1,y+5)-top)*sourceStride+column;
                            int w=input[a+3]+input[b+3]+input[c+3]+input[d+3];
                            if(w>0) {
                                double db=input[i]-Mean(input,a,b,c,d,0,w),dg=input[i+1]-Mean(input,a,b,c,d,1,w);
                                double dr=input[i+2]-Mean(input,a,b,c,d,2,w),contrast=(19*db+183*dg+54*dr)/256;
                                delta=tone/25.0*(0.65*contrast+0.30*(Math.Sqrt(lum/255)*255-lum));
                                cb=color*0.026*(db-contrast+0.45*(input[i]-lum));
                                cg=color*0.026*(dg-contrast+0.45*(input[i+1]-lum));
                                cr=color*0.026*(dr-contrast+0.45*(input[i+2]-lum));
                            }
                        }
                        if(sharp>0) {
                            int a=x>0?i-4:i,b=x<width-1?i+4:i,c=y>0?i-sourceStride:i,d=y<height-1?i+sourceStride:i;
                            int w=input[a+3]+input[b+3]+input[c+3]+input[d+3];
                            if(w>0)delta+=sharp*0.026*(lum-(Luma(input,a)*input[a+3]+Luma(input,b)*input[b+3]+Luma(input,c)*input[c+3]+Luma(input,d)*input[d+3])/w);
                        }
                        if(luma!=null) {
                            bool interior=x>=margin&&x<width-margin&&y>=margin&&y<height-margin;
                            for(int t=0;t<taps.Length;t++) {
                                int n=interior?i/4+offsets[t]:(Math.Max(0,Math.Min(height-1,y+taps[t].Y))-top)*columns
                                    +Math.Max(0,Math.Min(width-1,x+taps[t].X))-left;
                                delta+=taps[t].Weight*(luma[n]-lum)*(input[4*n+3]/255.0);
                            }
                        }
                        pixels[dst]=Clamp(input[i]+delta+cb);pixels[dst+1]=Clamp(input[i+1]+delta+cg);pixels[dst+2]=Clamp(input[i+2]+delta+cr);
                    }
                });
                result.WritePixels(new Int32Rect(0,first,output.Width,rows),pixels,stride,0);
            }
            result.Freeze();return result;
        }
        static double Luma(byte[] p,int i){return (19*p[i]+183*p[i+1]+54*p[i+2])/256.0;}
        static double Mean(byte[] p,int a,int b,int c,int d,int ch,int w) {
            return (p[a+ch]*p[a+3]+p[b+ch]*p[b+3]+p[c+ch]*p[c+3]+p[d+ch]*p[d+3])/(double)w;
        }
        static byte Clamp(double value){return (byte)Math.Max(0,Math.Min(255,(int)(value+0.5)));}
    }
}
