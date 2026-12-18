using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
namespace BlinkView {
    static class NisChecks {
        static void Check(bool ok,string name) { if(!ok) throw new Exception("NIS: "+name); }
        public static void Run(string fixture) {
            int w,h;
            Check(NisPolicy.Plan(1920,1080,1920,2,out w,out h) && w==3840 && h==2160,"1080p to physical 4K");
            Check(!NisPolicy.Plan(1920,1080,1920,1,out w,out h),"native pixels bypass");
            Check(!NisPolicy.Plan(4000,3000,4000,0.9,out w,out h),"downscale bypass");
            Check(!NisPolicy.Plan(8000,6000,8000,2,out w,out h),"large upload guard");
            Check(!NisPolicy.Plan(0,100,100,2,out w,out h) && !NisPolicy.Plan(100,100,100,Double.NaN,out w,out h),"invalid plan");
            Check(NisPolicy.Plan(640,480,640,4.5,out w,out h) && w==2880 && h==2160,"small image full display size");
            var passes=NisPolicy.Passes(640,480,w,h).ToArray();
            Check(passes.Length==3 && passes.Last()[2]==2880 && passes.Last()[3]==2160,"multi-pass exact final target");
            foreach(var p in passes) Check(p[2]<=p[0]*2 && p[3]<=p[1]*2 && p[2]>=p[0] && p[3]>=p[1],"each pass within upstream scale range");
            for(int x=1;x<=4000;x+=127) for(int y=1;y<=4000;y+=139) {
                if(!NisPolicy.Plan(x,y,x,32,out w,out h)) continue;
                Check((long)w*h<=NisPolicy.MaxPixels && w<=8192 && h<=8192,"bounded allocation");
                foreach(var p in NisPolicy.Passes(x,y,w,h)) NisConfig.Create(p[0],p[1],p[2],p[3],25);
            }
            Check(Marshal.SizeOf(typeof(NisConfig))==112 && Marshal.OffsetOf(typeof(NisConfig),"InputWidth").ToInt32()==80,"HLSL constant buffer layout");
            // Independent binary oracle produced by compiling NVIDIA's original C++ header.
            using(var reader=new BinaryReader(File.OpenRead(fixture))) {
                int count=0;
                while(reader.BaseStream.Position<reader.BaseStream.Length) {
                    int iw=reader.ReadInt32(),ih=reader.ReadInt32(),ow=reader.ReadInt32(),oh=reader.ReadInt32(),strength=reader.ReadInt32();
                    byte[] expected=reader.ReadBytes(112),actual=new byte[112];var config=NisConfig.Create(iw,ih,ow,oh,strength);
                    IntPtr mem=Marshal.AllocHGlobal(112);
                    try { Marshal.StructureToPtr(config,mem,false);Marshal.Copy(mem,actual,0,112); } finally { Marshal.FreeHGlobal(mem); }
                    for(int i=0;i<28;i++) {
                        if(i>=18 && i<26) Check(BitConverter.ToUInt32(expected,i*4)==BitConverter.ToUInt32(actual,i*4),"upstream viewport oracle");
                        else Check(Math.Abs(BitConverter.ToSingle(expected,i*4)-BitConverter.ToSingle(actual,i*4))<0.000001f,"upstream coefficient oracle");
                    }
                    count++;
                }
                Check(count==15,"all reference configurations");
            }
        }
    }
}
