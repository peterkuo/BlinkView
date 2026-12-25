using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BlinkViewPlugins {
    public static partial class DetailView {
        // 0 = luminance, 1 = red, 2 = green, 3 = blue, in a BGRA buffer.
        static double Channel(byte[] pixels,int at,int channel) {
            return channel==0?Luma(pixels,at):pixels[at+3-channel];
        }
        public static int[] MeasureLevels(BitmapSource source,Int32Rect selection,int channel,CancellationToken token) {
            if(channel<0||channel>3)throw new ArgumentOutOfRangeException("channel");
            if(source.Format!=PixelFormats.Bgra32)source=new FormatConvertedBitmap(source,PixelFormats.Bgra32,null,0);
            var bins=new long[256];
            // Stratify large selections; keep the result independent of the viewport.
            int step=Math.Max(1,(int)Math.Ceiling(Math.Sqrt((double)selection.Width*selection.Height/500000)));
            var row=new byte[checked(4*selection.Width)];
            long count=0;
            for(int y=0;y<selection.Height;y+=step) {
                token.ThrowIfCancellationRequested();
                source.CopyPixels(new Int32Rect(selection.X,selection.Y+y,selection.Width,1),row,row.Length,0);
                for(int x=0;x<selection.Width;x+=step) {
                    int i=4*x;
                    if(row[i+3]==0)continue;
                    bins[(int)Math.Round(Channel(row,i,channel))]++;
                    count++;
                }
            }
            long clip=count/100;
            int black=0,white=255;
            for(long n=0;black<255&&n+bins[black]<=clip;black++)n+=bins[black];
            for(long n=0;white>0&&n+bins[white]<=clip;white--)n+=bins[white];
            return black<white?new[]{black,white}:new[]{0,255};
        }

        static int BinAt(int[,] bins,int channel,int rank) {
            for(int value=0;value<255;value++) {
                rank-=bins[channel,value];
                if(rank<0)return value;
            }
            return 255;
        }

        // Choose from original pixels. Compare coherent local edges and robust tonal
        // range against high-frequency variation before giving up full color.
        public static int[] AnalyzeDetail(BitmapSource source,Int32Rect selection,CancellationToken token) {
            DetailStats stats;
            return AnalyzeOriginal(source,selection,token,out stats);
        }
        struct DetailStats {
            public int LowerQuartile,LumaGrain,ChromaGrain;
            public bool HasTexture;
        }
        static int[] AnalyzeOriginal(BitmapSource source,Int32Rect selection,CancellationToken token,out DetailStats stats) {
            token.ThrowIfCancellationRequested();
            stats=new DetailStats();
            if(source.Format!=PixelFormats.Bgra32)source=new FormatConvertedBitmap(source,PixelFormats.Bgra32,null,0);
            var settings=new[]{0,0,0,50,0,0,0,0,0,255};
            var tones=new int[4,256];var noise=new int[5,256];
            var edges=new double[4];
            var sums=new double[4];var squares=new double[4];
            var across=new double[4];var down=new double[4];
            int pixels=0,blocks=0;
            int step=Math.Max(1,(int)Math.Ceiling(Math.Sqrt((double)selection.Width*selection.Height/160000)));
            var top=new byte[checked(selection.Width*4)];var bottom=new byte[top.Length];
            for(int y=0;y<selection.Height;y+=step) {
                token.ThrowIfCancellationRequested();
                int row=selection.Y+y;
                source.CopyPixels(new Int32Rect(selection.X,row,selection.Width,1),top,top.Length,0);
                int next=Math.Min(y+1,selection.Height-1);
                source.CopyPixels(new Int32Rect(selection.X,selection.Y+next,selection.Width,1),bottom,bottom.Length,0);
                // Stagger the sampled columns so repeating strokes do not always fall between samples.
                for(int x=(y/step)%Math.Min(step,Math.Max(1,selection.Width));x<selection.Width;x+=step) {
                    int i=x*4,j=Math.Min(x+1,selection.Width-1)*4;
                    bool neighbors=top[i+3]>0&&top[j+3]>0&&bottom[i+3]>0&&bottom[j+3]>0;
                    if(top[i+3]==0)continue;
                    pixels++;
                    double lightResidual=0,chromaResidual=0;
                    for(int c=0;c<4;c++) {
                        double a=Channel(top,i,c);
                        tones[c,(int)Math.Round(a)]++;
                        if(!neighbors)continue;
                        double b=Channel(top,j,c),d=Channel(bottom,i,c),e=Channel(bottom,j,c);
                        double horizontal=Math.Abs(a-b+d-e)/2,vertical=Math.Abs(a-d+b-e)/2;
                        double residual=(a-b-d+e)/2;
                        sums[c]+=a;squares[c]+=a*a;
                        across[c]+=(a-b)*(a-b);down[c]+=(a-d)*(a-d);
                        edges[c]+=Math.Max(0,Math.Max(horizontal,vertical)-Math.Abs(residual));
                        noise[c,Math.Min(255,(int)Math.Round(Math.Abs(residual)))]++;
                        if(c==0)lightResidual=residual;
                        else chromaResidual=Math.Max(chromaResidual,Math.Abs(residual-lightResidual));
                    }
                    if(neighbors){noise[4,Math.Min(255,(int)Math.Round(chromaResidual))]++;blocks++;}
                }
            }
            if(pixels==0)return settings;
            // Absolute mixed differences estimate grain while cancelling a straight edge.
            int best=0,trim=pixels/400;
            var low=new int[4];var high=new int[4];var scores=new double[4];var grain=new int[4];
            for(int c=0;c<4;c++) {
                low[c]=BinAt(tones,c,trim);high[c]=BinAt(tones,c,pixels-1-trim);
                grain[c]=blocks==0?0:BinAt(noise,c,blocks/2);
                scores[c]=Math.Max(0,high[c]-low[c]-9*grain[c])/(1.0+grain[c]*0.25);
            }
            // Independent grain has roughly twice its variance in adjacent squared
            // differences. A line has coherent pixels in at least one direction.
            if(blocks>=32)for(int c=0;c<4;c++) {
                double variation=squares[c]-sums[c]*sums[c]/blocks;
                if(Math.Min(across[c],down[c])>=1.55*variation)scores[c]=0;
            }
            if(scores[0]<90) {
                for(int c=1;c<4;c++)
                    if(scores[c]>scores[0]*1.5+3 && scores[c]>scores[best] &&
                       edges[c]>1.35*edges[0]+0.001*blocks)best=c;
            }
            stats.LowerQuartile=BinAt(tones,0,pixels/4);
            stats.HasTexture=scores[0]>=2&&edges[0]>0;
            if(blocks>=32) {
                stats.LumaGrain=grain[0];
                stats.ChromaGrain=BinAt(noise,4,blocks/2);
            }
            settings[7]=best;
            if(stats.ChromaGrain>=4)settings[4]=20;
            if(scores[best]<2 || edges[best]<=0)return settings;
            // Limit gain so quantisation and sensor noise do not become strong contours.
            int width=Math.Max(high[best]-low[best],Math.Min(255,32+12*grain[best]));
            int black=Math.Max(0,Math.Min(255-width,(high[best]+low[best]-width)/2));
            settings[8]=black;settings[9]=black+width;
            return settings;
        }

        static void Denoise(byte[] pixels,int width,int height,int chroma,int luminance,CancellationToken token) {
            var input=(byte[])pixels.Clone();
            var po=new ParallelOptions { CancellationToken=token };
            Parallel.For(0,height,po,y=>{
                for(int x=0;x<width;x++) {
                    int i=4*(y*width+x);
                    if(input[i+3]==0)continue;
                    double center=Luma(input,i),sum=0,blue=0,green=0,red=0;
                    for(int yy=Math.Max(0,y-1);yy<=Math.Min(height-1,y+1);yy++)
                        for(int xx=Math.Max(0,x-1);xx<=Math.Min(width-1,x+1);xx++) {
                            int j=4*(yy*width+xx);
                            double diff=(Luma(input,j)-center)/16.0;
                            double weight=input[j+3]/(1+diff*diff);
                            blue+=weight*input[j];green+=weight*input[j+1];red+=weight*input[j+2];sum+=weight;
                        }
                    blue=blue/sum-input[i];green=green/sum-input[i+1];red=red/sum-input[i+2];
                    double light=(19*blue+183*green+54*red)/256.0;
                    double shift=light*(luminance-chroma)/100;
                    pixels[i]=Clamp(input[i]+shift+blue*chroma/100);
                    pixels[i+1]=Clamp(input[i+1]+shift+green*chroma/100);
                    pixels[i+2]=Clamp(input[i+2]+shift+red*chroma/100);
                }
            });
        }

        // A uniform disk PSF. Row prefixes keep the cost linear in radius.
        static unsafe void DiskSum(float[] input,float[] output,double[] prefix,int width,int height,int[] spans,CancellationToken token) {
            int stride=width+1,radius=spans.Length/2;
            var po=new ParallelOptions { CancellationToken=token };
            Parallel.For(0,height,po,y=>{
                fixed(float* pIn=input)
                fixed(double* pPre=prefix) {
                    float* src=pIn+y*width;
                    double* dst=pPre+y*stride;
                    dst[0]=0;
                    double sum=0;
                    for(int x=0;x<width;x++) {
                        sum+=src[x];
                        dst[x+1]=sum;
                    }
                }
            });
            Parallel.For(0,height,po,y=>{
                int yMin=Math.Max(-radius,-y),yMax=Math.Min(radius,height-y-1);
                fixed(double* pPre=prefix)
                fixed(float* pOut=output)
                fixed(int* pSpans=spans) {
                    float* dst=pOut+y*width;
                    for(int x=0;x<width;x++) {
                        double sum=0;
                        for(int dy=yMin;dy<=yMax;dy++) {
                            int span=pSpans[radius+dy];
                            double* row=pPre+(y+dy)*stride;
                            int x1=x+span+1; if(x1>width)x1=width;
                            int x0=x-span; if(x0<0)x0=0;
                            sum+=row[x1]-row[x0];
                        }
                        dst[x]=(float)sum;
                    }
                }
            });
        }
        const int iterations=4;
        static void RestoreFocus(byte[] pixels,int width,int height,int radius,int noise,CancellationToken token) {
            int n=checked(width*height);
            var observed=new float[n];var estimate=new float[n];var work=new float[n];var blurred=new float[n];var area=new float[n];
            var prefix=new double[checked((width+1)*height)];
            var spans=new int[2*radius+1];
            for(int dy=-radius;dy<=radius;dy++)spans[dy+radius]=(int)Math.Sqrt(radius*radius-dy*dy);
            for(int i=0;i<n;i++){observed[i]=estimate[i]=(float)Luma(pixels,4*i);work[i]=pixels[4*i+3]/255f;}
            DiskSum(work,area,prefix,width,height,spans,token);
            // Damped Richardson–Lucy on luminance. Alpha acts as sample coverage.
            double gain=1-0.0075*noise;
            for(int pass=0;pass<iterations;pass++) {
                for(int i=0;i<n;i++)work[i]=estimate[i]*pixels[4*i+3]/255f;
                DiskSum(work,blurred,prefix,width,height,spans,token);
                for(int i=0;i<n;i++)work[i]=(float)((observed[i]+1)/(blurred[i]/Math.Max(0.001f,area[i])+1))*pixels[4*i+3]/255f;
                DiskSum(work,blurred,prefix,width,height,spans,token);
                for(int i=0;i<n;i++)if(area[i]>0)
                    estimate[i]=(float)Math.Min(255,Math.Max(0,(estimate[i]+1)*(1+gain*(blurred[i]/area[i]-1))-1));
            }
            for(int i=0;i<n;i++)if(pixels[4*i+3]!=0) {
                double delta=estimate[i]-observed[i];
                for(int k=0;k<3;k++)pixels[4*i+k]=Clamp(pixels[4*i+k]+delta);
            }
        }

        static unsafe void GaussianSum(float[] input,float[] temp,float[] output,int width,int height,float[] kernel,CancellationToken token) {
            int rad=kernel.Length/2;
            var po=new ParallelOptions { CancellationToken=token };
            Parallel.For(0,height,po,y=>{
                fixed(float* pIn=input,pTmp=temp,pK=kernel) {
                    float* src=pIn+y*width;
                    float* dst=pTmp+y*width;
                    for(int x=0;x<width;x++) {
                        float sum=0;
                        for(int dx=-rad;dx<=rad;dx++) {
                            int sx=x+dx;
                            if(sx<0)sx=0; else if(sx>=width)sx=width-1;
                            sum+=src[sx]*pK[dx+rad];
                        }
                        dst[x]=sum;
                    }
                }
            });
            Parallel.For(0,height,po,y=>{
                fixed(float* pTmp=temp,pOut=output,pK=kernel) {
                    float* dst=pOut+y*width;
                    for(int x=0;x<width;x++) {
                        float sum=0;
                        for(int dy=-rad;dy<=rad;dy++) {
                            int sy=y+dy;
                            if(sy<0)sy=0; else if(sy>=height)sy=height-1;
                            sum+=pTmp[sy*width+x]*pK[dy+rad];
                        }
                        dst[x]=sum;
                    }
                }
            });
        }

        static void RestoreFocusGaussian(byte[] pixels,int width,int height,int radius,int noise,CancellationToken token) {
            int n=checked(width*height);
            double sigma=Math.Max(0.6,radius*0.55);
            int rad=Math.Max(1,(int)Math.Ceiling(2.5*sigma));
            var kernel=new float[2*rad+1];
            double ksum=0;
            for(int i=-rad;i<=rad;i++) {
                double v=Math.Exp(-(i*i)/(2.0*sigma*sigma));
                kernel[i+rad]=(float)v;
                ksum+=v;
            }
            for(int i=0;i<kernel.Length;i++)kernel[i]=(float)(kernel[i]/ksum);

            var observed=new float[n];var estimate=new float[n];var work=new float[n];
            var temp=new float[n];var blurred=new float[n];var area=new float[n];
            for(int i=0;i<n;i++){observed[i]=estimate[i]=(float)Luma(pixels,4*i);work[i]=pixels[4*i+3]/255f;}
            GaussianSum(work,temp,area,width,height,kernel,token);
            double gain=1.0-0.0075*noise;
            const int gaussIters=6;
            for(int pass=0;pass<gaussIters;pass++) {
                for(int i=0;i<n;i++)work[i]=estimate[i]*(pixels[4*i+3]/255f);
                GaussianSum(work,temp,blurred,width,height,kernel,token);
                for(int i=0;i<n;i++)work[i]=(float)((observed[i]+1.0)/(blurred[i]/Math.Max(0.001f,area[i])+1.0))*(pixels[4*i+3]/255f);
                GaussianSum(work,temp,blurred,width,height,kernel,token);
                for(int i=0;i<n;i++)if(area[i]>0.001f)
                    estimate[i]=(float)Math.Min(255.0,Math.Max(0.0,(estimate[i]+1.0)*(1.0+gain*(blurred[i]/area[i]-1.0))-1.0));
            }
            for(int i=0;i<n;i++)if(pixels[4*i+3]!=0) {
                double delta=estimate[i]-observed[i];
                for(int k=0;k<3;k++)pixels[4*i+k]=Clamp(pixels[4*i+k]+delta);
            }
        }

        static unsafe void MotionLineSum(float[] input,float[] output,int width,int height,float[] offX,float[] offY,CancellationToken token) {
            int count=offX.Length;
            float inv=1.0f/count;
            var po=new ParallelOptions { CancellationToken=token };
            Parallel.For(0,height,po,y=>{
                fixed(float* pIn=input,pOut=output,pOx=offX,pOy=offY) {
                    float* dst=pOut+y*width;
                    for(int x=0;x<width;x++) {
                        float sum=0;
                        for(int s=0;s<count;s++) {
                            float sx=x+pOx[s],sy=y+pOy[s];
                            int ix=(int)Math.Floor(sx),iy=(int)Math.Floor(sy);
                            float fx=sx-ix,fy=sy-iy;
                            int x0=ix<0?0:(ix>=width?width-1:ix);
                            int x1=ix+1<0?0:(ix+1>=width?width-1:ix+1);
                            int y0=iy<0?0:(iy>=height?height-1:iy);
                            int y1=iy+1<0?0:(iy+1>=height?height-1:iy+1);
                            float v00=pIn[y0*width+x0],v10=pIn[y0*width+x1];
                            float v01=pIn[y1*width+x0],v11=pIn[y1*width+x1];
                            sum+=(v00*(1-fx)+v10*fx)*(1-fy)+(v01*(1-fx)+v11*fx)*fy;
                        }
                        dst[x]=sum*inv;
                    }
                }
            });
        }

        static void RestoreMotionRL(byte[] pixels,int width,int height,double dx,double dy,int noise,CancellationToken token) {
            double len=Math.Sqrt(dx*dx+dy*dy);
            if(len<1.5)return;
            int samples=Math.Max(3,Math.Min(65,(int)Math.Ceiling(len)+1));
            var fwdX=new float[samples];var fwdY=new float[samples];
            var adjX=new float[samples];var adjY=new float[samples];
            for(int s=0;s<samples;s++) {
                double t=(double)s/(samples-1)-0.5;
                fwdX[s]=(float)(t*dx);fwdY[s]=(float)(t*dy);
                adjX[s]=-fwdX[s];adjY[s]=-fwdY[s];
            }
            int n=checked(width*height);
            var observed=new float[n];var estimate=new float[n];var work=new float[n];
            var blurred=new float[n];var area=new float[n];
            for(int i=0;i<n;i++){observed[i]=estimate[i]=(float)Luma(pixels,4*i);work[i]=pixels[4*i+3]/255f;}
            MotionLineSum(work,area,width,height,fwdX,fwdY,token);
            double gain=1.0-0.0075*noise;
            const int motionIters=6;
            for(int pass=0;pass<motionIters;pass++) {
                for(int i=0;i<n;i++)work[i]=estimate[i]*(pixels[4*i+3]/255f);
                MotionLineSum(work,blurred,width,height,fwdX,fwdY,token);
                for(int i=0;i<n;i++)work[i]=(float)((observed[i]+1.0)/(blurred[i]/Math.Max(0.001f,area[i])+1.0))*(pixels[4*i+3]/255f);
                MotionLineSum(work,blurred,width,height,adjX,adjY,token);
                for(int i=0;i<n;i++)if(area[i]>0.001f)
                    estimate[i]=(float)Math.Min(255.0,Math.Max(0.0,(estimate[i]+1.0)*(1.0+gain*(blurred[i]/area[i]-1.0))-1.0));
            }
            for(int i=0;i<n;i++)if(pixels[4*i+3]!=0) {
                double delta=estimate[i]-observed[i];
                for(int k=0;k<3;k++)pixels[4*i+k]=Clamp(pixels[4*i+k]+delta);
            }
        }

        // settings: tone, color, sharpness, regularization, chroma noise, luma noise,
        // defocus radius, channel, black point and white point.
        public static BitmapSource RenderAdvanced(BitmapSource source,Int32Rect output,Int32Rect selection,
                int[] settings,double dx,double dy,CancellationToken token) {
            if(settings==null||settings.Length!=10)throw new ArgumentException("settings");
            return RenderCore(source,output,selection,settings,dx,dy,0,token);
        }
        static BitmapSource RenderCore(BitmapSource source,Int32Rect output,Int32Rect selection,
                int[] settings,double dx,double dy,int blurModel,CancellationToken token) {
            token.ThrowIfCancellationRequested();
            for(int i=0;i<6;i++)if(settings[i]<0||settings[i]>100)throw new ArgumentOutOfRangeException("settings");
            int radius=settings[6],channel=settings[7],black=settings[8],white=settings[9];
            if(radius<0||radius>6||channel<0||channel>3||black<0||white>255||white<=black)throw new ArgumentOutOfRangeException("settings");
            bool naturalBlur=blurModel==1;
            if(settings.Length==10&&radius==0&&channel==0&&black==0&&white==255&&settings[4]+settings[5]==0&&!naturalBlur)
                return RenderStack(source,output,selection,settings[0],settings[1],settings[2],dx,dy,settings[3],token);
            if(source.Format!=PixelFormats.Bgra32)source=new FormatConvertedBitmap(source,PixelFormats.Bgra32,null,0);
            bool hasMotion=dx!=0||dy!=0;
            bool denoise=settings[4]+settings[5]>0,legacy=settings[0]+settings[1]+settings[2]>0||(hasMotion&&!naturalBlur);
            int motionMargin=0;
            if(hasMotion) {
                if(naturalBlur)motionMargin=(int)Math.Ceiling(Math.Sqrt(dx*dx+dy*dy)*1.5);
                else MotionKernel(dx,dy,settings[3],out motionMargin);
            }
            int blurHalo=radius>0?(naturalBlur?Math.Max(1,(int)Math.Ceiling(2.5*Math.Max(0.6,radius*0.55)))*12:2*iterations*radius):0;
            int halo=(denoise?1:0)+blurHalo+Math.Max(motionMargin,legacy?5:0);
            bool separate=settings.Length>10&&settings[15]>0,levels=channel!=0||black!=0||white!=255;
            LocalContrast local=null;
            if(settings.Length>10&&settings[10]>0&&selection.Width>0&&selection.Height>0)
                local=new LocalContrast(source,selection,new Int32Rect(output.X-halo,output.Y,output.Width+2*halo,output.Height),
                    settings[10],separate&&settings.Length==recipeSize?settings:null,token);
            bool filters=denoise||radius>0||(hasMotion&&naturalBlur)||separate||local!=null||levels||legacy;
            var curve=RecipeCurve(settings);
            var result=new WriteableBitmap(output.Width,output.Height,96,96,PixelFormats.Bgra32,null);
            int stride=checked(output.Width*4);
            int stripStep=halo>0&&output.Width>0&&((long)output.Width*output.Height<=4L*1024*1024)?output.Height:(halo>0?256:64);
            var band=new byte[checked(stride*Math.Min(stripStep,output.Height))];
            for(int first=output.Y;first<output.Y+output.Height;first+=stripStep) {
                token.ThrowIfCancellationRequested();
                int rows=Math.Min(stripStep,output.Y+output.Height-first);
                var strip=new Int32Rect(output.X,first,output.Width,rows);
                source.CopyPixels(strip,band,stride,0);
                int x=Math.Max(output.X,selection.X),y=Math.Max(first,selection.Y);
                int right=Math.Min(output.X+output.Width,selection.X+selection.Width),end=Math.Min(first+rows,selection.Y+selection.Height);
                if(filters&&x<right&&y<end) {
                    int left=Math.Max(0,x-halo),top=Math.Max(0,y-halo);
                    int w=Math.Min(source.PixelWidth,right+halo)-left,h=Math.Min(source.PixelHeight,end+halo)-top;
                    var input=new byte[checked(4*w*h)];
                    source.CopyPixels(new Int32Rect(left,top,w,h),input,w*4,0);
                    if(denoise)Denoise(input,w,h,settings[4],settings[5],token);
                    if(radius>0) {
                        if(naturalBlur)RestoreFocusGaussian(input,w,h,radius,settings[3],token);
                        else RestoreFocus(input,w,h,radius,settings[3],token);
                    }
                    if(hasMotion&&naturalBlur)RestoreMotionRL(input,w,h,dx,dy,settings[3],token);
                    if(separate)Separate(input,input.Length,settings,token);
                    if(local!=null)local.Apply(input,w,h,left,top);
                    if(levels)for(int i=0;i<input.Length;i+=4) {
                        if(input[i+3]==0)continue;
                        double value=Channel(input,i,channel);
                        double stretch=Math.Max(0,Math.Min(255,(value-black)*255/(white-black)));
                        for(int k=0;k<3;k++)input[i+k]=Clamp(channel==0?input[i+k]+stretch-value:stretch);
                    }
                    var area=new Int32Rect(x-left,y-top,right-x,end-y);
                    if(legacy) {
                        var patch=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,input,w*4);
                        var filtered=RenderStack(patch,area,area,settings[0],settings[1],settings[2],naturalBlur?0:dx,naturalBlur?0:dy,settings[3],token);
                        w=area.Width;input=new byte[checked(w*area.Height*4)];filtered.CopyPixels(input,w*4,0);
                        top=y;left=x;
                    }
                    for(int py=y;py<end;py++)
                        Buffer.BlockCopy(input,4*((py-top)*w+x-left),band,(py-first)*stride+4*(x-output.X),4*(right-x));
                }
                // Map final RGB once, only inside the selection. With just a
                // tone curve the copied band is all we need, even for exports.
                if(curve!=null&&x<right)for(int py=y;py<end;py++) {
                    token.ThrowIfCancellationRequested();
                    int start=(py-first)*stride+4*(x-output.X);
                    for(int i=start;i<start+4*(right-x);i+=4) {
                        if(band[i+3]==0)continue;
                        band[i]=curve[band[i]];band[i+1]=curve[band[i+1]];band[i+2]=curve[band[i+2]];
                    }
                }
                result.WritePixels(new Int32Rect(0,first-output.Y,output.Width,rows),band,stride,0);
            }
            result.Freeze();return result;
        }
    }
}
