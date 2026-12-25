using System;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BlinkViewPlugins {
    public static partial class DetailView {
        // Optional official extension. The first ten slots always have their v1 meaning.
        // A preset describes pixels, never a screen position or a previously rendered tile.
        const int variantSize=16,recipeSize=20;
        public static int[][] AnalyzeVariants(BitmapSource source,Int32Rect selection,CancellationToken token) {
            var basic=AnalyzeDetail(source,selection,token);
            var local=LocalPreset(basic);
            var difference=MeasureColorAxis(source,selection,token);
            return difference==null?new[]{basic,local}:new[]{basic,local,difference};
        }
        static int[] LocalPreset(int[] basic) {
            var local=new int[variantSize];
            local[3]=50;local[4]=basic[4];local[9]=255;local[10]=75;
            return local;
        }

        // Recipes retain the first sixteen slots. The last four are gamma in
        // hundredths, inversion, brightness in byte levels, and a stable ID.
        // The ID labels the result; only the adjustable values affect pixels.
        static int[] Recipe(int id,int[] axis,int[] preset) {
            var settings=new int[recipeSize];
            settings[3]=50;settings[9]=255;settings[16]=100;settings[19]=id;
            if(preset!=null)Array.Copy(preset,settings,preset.Length);
            if(axis!=null)Array.Copy(axis,11,settings,11,4);
            return settings;
        }
        public static int[][] AnalyzeRecipes(BitmapSource source,Int32Rect selection,CancellationToken token) {
            return BuildRecipes(source,selection,token,false);
        }
        // Fixed slots for the gallery. Original and smart share ID 0, but
        // are independent settings. A missing color axis leaves slot 4 null.
        public static int[][] AnalyzeGallery(BitmapSource source,Int32Rect selection,CancellationToken token) {
            return BuildRecipes(source,selection,token,true);
        }
        static int[][] BuildRecipes(BitmapSource source,Int32Rect selection,CancellationToken token,bool gallery) {
            DetailStats stats;
            var basic=AnalyzeOriginal(source,selection,token,out stats);
            var axis=MeasureColorAxis(source,selection,token);
            var smart=Recipe(0,axis,basic);
            var local=Recipe(1,axis,LocalPreset(basic));

            // Reuse the original selection's samples. Lift dark midtones more
            // on darker subjects while keeping black and white anchored.
            var shadows=Recipe(3,axis,null);
            shadows[16]=Math.Max(120,240-stats.LowerQuartile);
            shadows[4]=basic[4];

            // Avoid sharpening independent grain or quantization in flat areas.
            var texture=Recipe(4,axis,null);
            texture[4]=basic[4];
            if(stats.HasTexture) {
                texture[10]=Math.Max(20,50-4*stats.LumaGrain);
                texture[2]=Math.Max(8,32-4*stats.LumaGrain);
            }
            var smooth=Recipe(5,axis,null);
            smooth[4]=Math.Min(90,40+6*stats.ChromaGrain);
            smooth[5]=Math.Min(80,25+7*stats.LumaGrain);
            var gray=axis==null?null:Recipe(2,axis,axis);
            if(!gallery)return gray==null?new[]{smart,shadows,local,texture,smooth}:
                new[]{smart,shadows,local,gray,texture,smooth};

            // Sharpen only. Let the effect fall to zero on noisy selections
            // rather than applying additional contrast or smoothing.
            var sharp=Recipe(6,axis,null);
            if(stats.HasTexture)sharp[2]=Math.Max(0,32-6*stats.LumaGrain);
            return new[]{Recipe(0,axis,null),smart,shadows,local,gray,texture,sharp,smooth};
        }

        public static BitmapSource RenderVariant(BitmapSource source,Int32Rect output,Int32Rect selection,
                int[] settings,double dx,double dy,CancellationToken token) {
            ValidateVariant(settings,variantSize);
            return RenderCore(source,output,selection,settings,dx,dy,0,token);
        }
        static void ValidateVariant(int[] settings,int size) {
            if(settings==null||settings.Length!=size||settings[10]<0||settings[10]>100||
               settings[15]<0||settings[15]>100||settings[14]<0||settings[14]>28*256||
               Math.Abs((long)settings[11])+Math.Abs((long)settings[12])>4097||
               Math.Abs((long)settings[13])>255*256)
                throw new ArgumentException("settings");
        }
        public static BitmapSource RenderRecipe(BitmapSource source,Int32Rect output,Int32Rect selection,
                int[] settings,double dx,double dy,CancellationToken token) {
            ValidateVariant(settings,recipeSize);
            if(settings[16]<25||settings[16]>400||settings[17]<0||settings[17]>1||
               settings[18]<-100||settings[18]>100||settings[19]<0||settings[19]>6||
               (settings[15]>0&&settings[14]==0))throw new ArgumentException("settings");
            return RenderCore(source,output,selection,settings,dx,dy,0,token);
        }
        public static BitmapSource RenderRecipeV2(BitmapSource source,Int32Rect output,Int32Rect selection,
                int[] settings,double dx,double dy,int blurModel,CancellationToken token) {
            ValidateVariant(settings,recipeSize);
            if(settings[16]<25||settings[16]>400||settings[17]<0||settings[17]>1||
               settings[18]<-100||settings[18]>100||settings[19]<0||settings[19]>6||
               (settings[15]>0&&settings[14]==0)||(blurModel!=0&&blurModel!=1))throw new ArgumentException("settings");
            return RenderCore(source,output,selection,settings,dx,dy,blurModel,token);
        }

        static byte[] RecipeCurve(int[] settings) {
            if(settings.Length!=recipeSize||(settings[16]==100&&settings[17]==0&&settings[18]==0))return null;
            var curve=new byte[256];
            for(int i=0;i<curve.Length;i++) {
                int value=Clamp(255*Math.Pow(i/255.0,100.0/settings[16])+settings[18]);
                curve[i]=(byte)(settings[17]==0?value:255-value);
            }
            return curve;
        }

        // Measure coherent variation of R-G and B-G. A patch of grey with
        // random chroma noise should not win just because its range is large.
        public static int[] MeasureColorAxis(BitmapSource source,Int32Rect box,CancellationToken token) {
            token.ThrowIfCancellationRequested();
            if(source.Format!=PixelFormats.Bgra32)source=new FormatConvertedBitmap(source,PixelFormats.Bgra32,null,0);
            if(box.Width<2||box.Height<2)return null;
            int side=Math.Min(box.Width,box.Height)<12?2:4;
            int step=Math.Max(side,(int)Math.Ceiling(Math.Sqrt((double)box.Width*box.Height/65536)));
            int cols=1+(box.Width-side)/step,rows=1+(box.Height-side)/step;
            var r=new double[checked(cols*rows)];var b=new double[r.Length];
            var strip=new byte[checked(box.Width*side*4)];
            int n=0;
            double mr=0,mb=0,rr=0,rb=0,bb=0,noiseR=0,noiseB=0,noiseRB=0;
            for(int y=0;y<=box.Height-side;y+=step) {
                token.ThrowIfCancellationRequested();
                source.CopyPixels(new Int32Rect(box.X,box.Y+y,box.Width,side),strip,box.Width*4,0);
                for(int x=0;x<=box.Width-side;x+=step) {
                    double s=0,t=0,ss=0,tt=0,st=0,sum=0;
                    for(int dy=0;dy<side;dy++)for(int dx=0;dx<side;dx++) {
                        int i=4*(dy*box.Width+x+dx);
                        double a=strip[i+3],u=strip[i+2]-strip[i+1],v=strip[i]-strip[i+1];
                        sum+=a;s+=a*u;t+=a*v;ss+=a*u*u;tt+=a*v*v;st+=a*u*v;
                    }
                    if(sum<side*side*32)continue;
                    s/=sum;t/=sum;
                    noiseR+=ss/sum-s*s;noiseB+=tt/sum-t*t;noiseRB+=st/sum-s*t;
                    r[n]=s;b[n]=t;n++;
                    double dr=s-mr,db=t-mb;
                    mr+=dr/n;mb+=db/n;rr+=dr*(s-mr);bb+=db*(t-mb);rb+=dr*(t-mb);
                }
            }
            if(n<4||rr+bb<0.1*n)return null;
            // Dominant eigenvector of the two-dimensional chroma covariance.
            // Canonical sign prevents identical selections flipping black and white.
            double angle=0.5*Math.Atan2(2*rb,rr-bb);
            double cr=Math.Cos(angle),cb=Math.Sin(angle);
            double scale=4096/(Math.Abs(cr)+Math.Abs(cb));
            if((Math.Abs(cr)>=Math.Abs(cb)?cr:cb)<0)scale=-scale;
            int wr=(int)Math.Round(cr*scale),wb=(int)Math.Round(cb*scale);
            cr=wr/4096.0;cb=wb/4096.0;
            double signal=(cr*cr*rr+2*cr*cb*rb+cb*cb*bb)/n;
            double noise=Math.Max(0,(cr*cr*noiseR+2*cr*cb*noiseRB+cb*cb*noiseB)/n);
            if(signal<Math.Max(0.04,0.55*noise))return null;
            token.ThrowIfCancellationRequested();
            for(int i=0;i<n;i++)r[i]=r[i]*cr+b[i]*cb;
            // JPEG chroma blocks can be uniform inside a block yet change at
            // random between blocks. Require some spatial support for weak axes.
            if(signal<100&&cols>=5&&rows>=5&&n==rows*cols) {
                double horizontal=0,vertical=0;
                for(int i=0;i<n;i++) {
                    if(i%cols>=2){double d=r[i]-r[i-2];horizontal+=d*d;}
                    if(i>=2*cols){double d=r[i]-r[i-2*cols];vertical+=d*d;}
                }
                if(Math.Min(horizontal/(rows*(cols-2)),vertical/(cols*(rows-2)))>1.4*signal)return null;
            }
            Array.Sort(r,0,n);
            double low=r[n/100],high=r[n-1-n/100];
            if(high-low<0.75)return null;
            var preset=new int[variantSize];
            preset[3]=50;preset[9]=255;preset[11]=wr;preset[12]=wb;
            preset[13]=(int)Math.Round((high+low)*128);
            // Preserve headroom at the default 75%. Limit gain in noisy patches.
            double gain=Math.Min(28,Math.Min(280/(high-low),32/Math.Max(0.01,Math.Sqrt(noise))));
            preset[14]=(int)Math.Round(gain*256);preset[15]=75;
            return preset;
        }

        static void Separate(byte[] data,int length,int[] preset,CancellationToken token) {
            double gain=preset[14]/256.0*preset[15]/100,center=preset[13]/256.0;
            for(int i=0;i<length;i+=4) {
                if((i&65535)==0)token.ThrowIfCancellationRequested();
                if(data[i+3]==0)continue;
                int d=(data[i+2]-data[i+1])*preset[11]+(data[i]-data[i+1])*preset[12];
                byte gray=Clamp(127.5+(d/4096.0-center)*gain);
                data[i]=data[i+1]=data[i+2]=gray;
            }
        }

        // Contrast-limited luminance histograms. Use the same cell centres for a
        // tiny preview, a viewport and an export, even at a partial right/bottom edge.
        sealed class LocalContrast {
            const int size=80;
            readonly BitmapSource source;
            readonly Int32Rect roi;
            readonly int nx,ny,x0,x1;
            readonly float amount;
            readonly int[] projection;
            readonly byte[] pixels=new byte[size*size*4];
            readonly int[] hist=new int[256];
            readonly float[][] rows={null,null};
            readonly int[] tags={-1,-1};
            readonly CancellationToken token;
            public LocalContrast(BitmapSource source,Int32Rect roi,Int32Rect output,int strength,int[] projection,CancellationToken token) {
                this.source=source;this.roi=roi;this.token=token;this.projection=projection;amount=strength/100f;
                nx=1+(roi.Width-1)/size;ny=1+(roi.Height-1)/size;
                x0=Math.Max(0,(int)Math.Floor(Position(output.X,roi.X,nx,roi.Width)));
                x1=Math.Min(nx-1,1+(int)Math.Floor(Position(output.X+output.Width-1,roi.X,nx,roi.Width)));
            }
            static double Position(int x,int origin,int cells,int length) {
                return (x-origin+0.5)*cells/length-0.5;
            }
            // Only the two rows bracketing the current output scanline are live.
            float[] Row(int y) {
                int id=y&1;
                if(tags[id]==y)return rows[id];
                float[] maps=rows[id]??(rows[id]=new float[checked((x1-x0+1)*256)]);
                int top=(int)((long)y*roi.Height/ny),h=(int)((long)(y+1)*roi.Height/ny)-top;
                for(int x=x0;x<=x1;x++) {
                    token.ThrowIfCancellationRequested();
                    int left=(int)((long)x*roi.Width/nx),w=(int)((long)(x+1)*roi.Width/nx)-left;
                    source.CopyPixels(new Int32Rect(roi.X+left,roi.Y+top,w,h),pixels,w*4,0);
                    // For combined recipes, map the same projected tone as the
                    // output. Raw luminance gradients are not chroma differences.
                    if(projection!=null)Separate(pixels,w*h*4,projection,token);
                    Array.Clear(hist,0,hist.Length);
                    int total=0;
                    for(int i=0;i<w*h*4;i+=4) {
                        int a=pixels[i+3];
                        total+=a;hist[(int)(Luma(pixels,i)+0.5)]+=a;
                    }
                    int start=(x-x0)*256;
                    if(total<8*255){Array.Clear(maps,start,256);continue;}
                    int lo=0,hi=255;
                    for(int s=0;lo<255&&s+hist[lo]<=total/50;lo++)s+=hist[lo];
                    for(int s=0;hi>0&&s+hist[hi]<=total/50;hi--)s+=hist[hi];
                    // Suppress quantization in flat cells. Spread the clipped mass
                    // uniformly, so it contributes no additional contrast.
                    double blend=amount*Math.Min(1,Math.Max(0,(hi-lo-3)/9.0));
                    int cap=Math.Max(1,5*total/256),retained=0;
                    for(int k=0;k<256;k++)retained+=Math.Min(hist[k],cap);
                    int cdf=0;
                    for(int k=0;k<256;k++) {
                        int n=Math.Min(hist[k],cap);
                        maps[start+k]=(float)(blend*((cdf+n*0.5)*256-(k+0.5)*retained)/total);
                        cdf+=n;
                    }
                }
                tags[id]=y;return maps;
            }
            public void Apply(byte[] data,int width,int height,int left,int top) {
                int first=Math.Max(left,roi.X),last=Math.Min(left+width,roi.X+roi.Width);
                for(int y=Math.Max(top,roi.Y);y<Math.Min(top+height,roi.Y+roi.Height);y++) {
                    token.ThrowIfCancellationRequested();
                    double v=Math.Max(0,Math.Min(ny-1,Position(y,roi.Y,ny,roi.Height)));
                    int iy=(int)v;float fy=(float)(v-iy);
                    var a=Row(iy);var b=Row(Math.Min(iy+1,ny-1));
                    for(int x=first;x<last;x++) {
                        int i=((y-top)*width+x-left)*4;
                        if(data[i+3]==0)continue;
                        double u=Math.Max(0,Math.Min(nx-1,Position(x,roi.X,nx,roi.Width)));
                        int ix=(int)u;float fx=(float)(u-ix);
                        int l=(int)(Luma(data,i)+0.5)+(ix-x0)*256,r=ix+1<nx?l+256:l;
                        double shift=(a[l]+fx*(a[r]-a[l]))*(1-fy)+(b[l]+fx*(b[r]-b[l]))*fy;
                        for(int k=0;k<3;k++)data[i+k]=Clamp(data[i+k]+shift);
                    }
                }
            }
        }
    }
}
