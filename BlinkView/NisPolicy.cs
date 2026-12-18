using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
namespace BlinkView {
    static class NisPolicy {
        public const long MaxPixels=16777216;
        public static bool Plan(int w,int h,int logicalWidth,double physicalZoom,out int ow,out int oh) {
            ow=w; oh=h;
            if(w<=0 || h<=0 || logicalWidth<=0 || (Double.IsNaN(physicalZoom) || Double.IsInfinity(physicalZoom))) return false;
            if(physicalZoom<=1.0001 || (long)w*h>MaxPixels || w>8192 || h>8192) return false;
            double scale=physicalZoom*logicalWidth/w;
            scale=Math.Min(scale,Math.Min(8192.0/Math.Max(w,h),Math.Sqrt((double)MaxPixels/((long)w*h))));
            if(scale<=1.01) return false;
            ow=Math.Max(w,(int)Math.Floor(w*scale)); oh=Math.Max(h,(int)Math.Floor(h*scale));
            return ow>w && oh>h;
        }
        public static IEnumerable<int[]> Passes(int w,int h,int ow,int oh) {
            if(w<1 || h<1 || ow<w || oh<h) throw new ArgumentOutOfRangeException();
            while(w<ow || h<oh) { int nw=(int)Math.Min(ow,(long)w*2),nh=(int)Math.Min(oh,(long)h*2); yield return new [] {w,h,nw,nh}; w=nw;h=nh; }
        }
    }
    // Port of NVIDIA NIS_Config.h NVScalerUpdateConfig, SDR mode. MIT license in licenses/.
    [StructLayout(LayoutKind.Sequential,Pack=4)]
    struct NisConfig {
        public float DetectRatio,DetectThreshold,MinContrastRatio,RatioNorm;
        public float ContrastBoost,Epsilon,SharpStartY,SharpScaleY;
        public float SharpStrengthMin,SharpStrengthScale,SharpLimitMin,SharpLimitScale;
        public float ScaleX,ScaleY,DstNormX,DstNormY,SrcNormX,SrcNormY;
        public uint InputX,InputY,InputWidth,InputHeight,OutputX,OutputY,OutputWidth,OutputHeight;
        public float Reserved0,Reserved1;
        public static NisConfig Create(int w,int h,int ow,int oh,int strength) {
            if(w<1 || h<1 || ow<w || oh<h || (long)ow>w*2L || (long)oh>h*2L) throw new ArgumentOutOfRangeException();
            float slider=Math.Max(0,Math.Min(100,strength))/100f-0.5f;
            float max=slider>=0?1.25f:1.75f,min=slider>=0?1.25f:1f,limit=slider>=0?1.25f:1f;
            float smin=Math.Max(0,0.4f+slider*min*1.2f),smax=1.6f+slider*max*1.8f;
            float lmin=Math.Max(0.1f,0.14f+slider*limit*0.32f),lmax=0.5f+slider*limit*0.6f;
            return new NisConfig { DetectRatio=2*1127f/1024f,DetectThreshold=64f/1024f,MinContrastRatio=2,RatioNorm=1f/8,
                ContrastBoost=1,Epsilon=1f/255,SharpStartY=0.45f,SharpScaleY=1f/(0.9f-0.45f),
                SharpStrengthMin=smin,SharpStrengthScale=smax-smin,SharpLimitMin=lmin,SharpLimitScale=lmax-lmin,
                ScaleX=(float)w/ow,ScaleY=(float)h/oh,DstNormX=1f/ow,DstNormY=1f/oh,SrcNormX=1f/w,SrcNormY=1f/h,
                InputWidth=(uint)w,InputHeight=(uint)h,OutputWidth=(uint)ow,OutputHeight=(uint)oh };
        }
    }
}
