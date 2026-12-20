// Original, deterministic input illustrations. Never draw on a screenshot.
using System;
using System.IO;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

static class ArtworkSamples {
    const int W=1920,H=1020,Shore=637;
    static readonly int[,] Ink={
        {0xE55C65,0xFFD384,0xDE7763,0x924A61,0x483659,0x1C2740,0xFFAB70},
        {0x1887AD,0xAAECD5,0x67BBC2,0x348A9E,0x145E76,0x0C3049,0x64DCC5},
        {0x28246E,0xEFABDA,0xAE72BF,0x6B53AA,0x453F86,0x181E46,0xC280C8},
        {0xE59738,0xFFEDAC,0xC9A058,0x7E835B,0x36605D,0x123744,0xE0C679}
    };
    static Color C(int i,int k) {return Color.FromArgb(Ink[i,k]|unchecked((int)0xff000000));}
    public static Color Sky(int i) {
        Color a=C(i,0), b=C(i,1);
        return Color.FromArgb((a.R*2+b.R)/3,(a.G*2+b.G)/3,(a.B*2+b.B)/3);
    }
    public static string Make(string dir) {
        string[] titles={"01 Ember","02 Glacier","03 Twilight","04 Amber"};
        for(int i=0;i<4;i++) {
            using(var b=new Bitmap(W,H,PixelFormat.Format24bppRgb)) {
                using(var g=Graphics.FromImage(b)) Draw(g,i);
                b.Save(Path.Combine(dir,titles[i]+".png"),ImageFormat.Png);
            }
        }
        return Path.Combine(dir,titles[0]+".png");
    }
    static void Draw(Graphics g,int i) {
        var r=new Random(37+11*i);
        int sun=new[]{1260,670,1040,810}[i], level=new[]{338,268,200,374}[i];
        g.SmoothingMode=SmoothingMode.AntiAlias;
        using(var sky=new LinearGradientBrush(new Point(0,0),new Point(0,Shore),C(i,0),C(i,1)))
            g.FillRectangle(sky,0,0,W,Shore);
        for(int j=6;j>=0;j--) {
            int rad=146-i*13+j*42;
            using(var glow=new SolidBrush(Color.FromArgb(j==0?248:12,255,249,205)))
                g.FillEllipse(glow,sun-rad,level-rad,2*rad,2*rad);
        }
        using(var tint=new SolidBrush(Color.FromArgb(65,255,244,210))) {
            for(int j=0;j<48;j++) g.FillEllipse(tint,r.Next(-230,W),r.Next(190,470),r.Next(48,480),r.Next(2,10));
            if(i==2) for(int j=0;j<320;j++)g.FillEllipse(tint,r.Next(W),r.Next(360),3,3);
        }
        for(int k=2;k<=5;k++) {
            var ridge=new Point[W+3];
            double noise=0;
            int offset=r.Next(350);
            using(var brush=new SolidBrush(C(i,k))) {
                for(int x=0;x<=W;x++) {
                    double d=(x-sun)/1200.0;
                    noise=noise*.98+r.NextDouble()*5-2.5;
                    double y=267+k*88-320*d*d+noise+43*Math.Sin(x*.008+offset)+16*Math.Sin(x*.019+offset);
                    ridge[x]=new Point(x,(int)y);
                    if(k>=4 && y<Shore && r.Next(4)==0) Pine(g,brush,x,(int)y+6,r.Next(10,35));
                }
                ridge[W+1]=new Point(W,H);ridge[W+2]=new Point(0,H);
                g.FillPolygon(brush,ridge);
            }
        }
        using(var lake=new LinearGradientBrush(new Point(0,Shore),new Point(0,H),C(i,6),C(i,4)))
            g.FillRectangle(lake,0,Shore,W,H-Shore);
        for(int j=0;j<1800;j++) {
            int y=r.Next(Shore,H),x=r.Next(W);
            bool light=Math.Abs(x-sun)<r.Next(25,150+(y-Shore)/4);
            using(var wave=new SolidBrush(Color.FromArgb(light?162:54,light?Color.Cornsilk:C(i,r.Next(2,6)))))
                g.FillEllipse(wave,x,y,r.Next(6,88),r.Next(1,5));
        }
        using(var ink=new SolidBrush(C(i,5))) {
            for(int j=0;j<6;j++) {
                int x=W-sun+r.Next(-150,165),y=r.Next(140,290),a=r.Next(12,36);
                g.FillPolygon(ink,new[]{new Point(x-a,y-8),new Point(x,y),new Point(x+a,y-14),new Point(x,y+6)});
            }
            int boat=sun+(i%2==0?-305:340),water=783;
            g.FillPolygon(ink,new[]{new Point(boat-76,water),new Point(boat+88,water-6),new Point(boat+64,water+14),new Point(boat-55,water+14)});
            g.FillRectangle(ink,boat,water-185,4,185);
            g.FillPolygon(Brushes.Cornsilk,new[]{new Point(boat-6,water-177),new Point(boat-6,water-10),new Point(boat-86,water-10)});
            g.FillPolygon(Brushes.Ivory,new[]{new Point(boat+11,water-154),new Point(boat+11,water-12),new Point(boat+68,water-16)});
            for(int j=0;j<245;j++) {
                int d=r.Next(620),x=i%2==0?d:W-d,y=846+d/3;
                Pine(g,ink,x,y+80,r.Next(155,715)*(740-d)/740);
            }
        }
    }
    static void Pine(Graphics g,Brush b,int x,int y,int h) {
        g.FillRectangle(b,x-h/90,y-h,Math.Max(1,h/45),h);
        for(int j=1;j<=12;j++) {
            int a=j*h/72,v=y-h+j*h/14;
            g.FillPolygon(b,new[]{new Point(x-a,v),new Point(x,v-a-h/13),new Point(x+a,v),new Point(x,v-a/4)});
        }
    }
}
