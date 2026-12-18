using System;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows;

namespace BlinkView {
    internal static class TrimChecks {
        static int tests;
        internal static void Test() {
            Check("null",null);
            var white=Page(640,960,255,0.10);
            Check("white 10%",white,0.06,0.08);
            Check("black 12%",Page(1024,784,0,0.12),0.08,0.10);
            Check("JPEG margin",Page(800,1000,251,0.1,"noise"),0.06,0.08);
            Check("large matte",Page(500,800,255,0.22),0.12,0.12);
            Check("black page",Page(720,1024,0,0.5));
            Check("white page",Page(720,1024,255,0.5));
            Check("full bleed",Page(640,960,255,0));
            Check("narrow",Page(640,960,255,0.015));
            Check("not neutral",Page(640,960,255,0.1,"tint"));
            Check("alpha",Page(640,960,255,0.1,"alpha"));
            Check("gradient white",Page(640,960,255,0.1,"gradient"));
            Check("gradient black",Page(640,960,0,0.1,"gradient"));
            Check("one-sided",Page(640,960,255,0.12,"oneside"));
            Check("safe asymmetry",Page(640,960,255,0.12,"asym"),0.02,0.04);
            Check("dialogue",Page(640,960,255,0.1,"dialogue"));
            Check("page number",Page(640,960,255,0.1,"number"));
            Check("thin rule",Page(640,960,255,0.1,"rule"));
            Check("pixel between samples",Page(640,960,255,0.1,"speck"));
            Check("edge color",Page(640,960,0,0.1,"red"));
            Check("tiny preview",Page(48,56,255,0.1));
            Check("strip",Page(320,2700,255,0.12));
            Check("wide",Page(2700,320,0,0.12));
            Check("turned",Page(960,640,255,0.1),0.06,0.08);
            Check("fit preview",Page(320,480,255,0.1),0.06,0.08);
            Check("larger preview",Page(1280,1920,255,0.1),0.06,0.08);
            Check("same source",white,0.06,0.08);
            var pixel=new byte[4];
            white.CopyPixels(new Int32Rect(0,0,1,1),pixel,4,0);
            if(white.PixelWidth!=640 || white.PixelHeight!=960 || pixel[0]!=255)throw new Exception("source changed");
            Console.WriteLine("Trim checks PASS: {0}",tests);
        }
        static void Check(string name,BitmapSource b,double lower=0,double upper=0) {
            double v=ComicTrimDetector.Detect(b);
            if(v<lower || v>upper)throw new Exception(name+" unexpected crop "+v);
            tests++;
            Console.WriteLine("{0} {1:F2}",name,v);
        }
        static BitmapSource Page(int w,int h,int paper,double margin,string tag="") {
            var px=new byte[w*h*4];
            for(int y=0;y<h;y++) for(int x=0;x<w;x++) {
                bool content=x>=w*margin && x<w*(1-margin) && y>=h*margin && y<h*(1-margin);
                int v=content?96:paper;
                if(tag=="gradient")v=(int)(paper+(paper==0?1:-1)*y*128.0/h);
                if(tag=="oneside" && x<w/2 && y<h/2)v=90;
                if(tag=="asym" && x>w*0.055 && x<w/2 && y>h/3 && y<h/2)v=90;
                if(tag=="dialogue" && x>w*0.2&&x<w*0.7&&y>=10&&y<=13)v=0;
                if(tag=="number" && x>=316&&x<=324&&y>=947&&y<=953)v=8;
                if(tag=="rule" && x==23 && y>100 && y<300)v=10;
                if(tag=="noise"&&!content)v=251+((x*13+y*7)%5)-2;
                if(tag=="speck" && x==23&&y==23)v=0;
                int p=(y*w+x)*4;
                px[p]=px[p+1]=px[p+2]=(byte)v;
                if(tag=="tint")px[p+1]=212;
                if(tag=="red" && x==23 && y==23)px[p+2]=255;
                px[p+3]=(byte)(tag=="alpha" && x==23 && y==23?0:255);
            }
            var r=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,px,w*4);
            r.Freeze();
            return r;
        }
    }
}
