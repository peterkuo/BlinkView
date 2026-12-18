using System;

namespace BlinkViewPlugins {
    public static class PdfPalette {
        enum Mapping { Channels, InvertedLightness, Luminance }

        static readonly Action<byte[]>[] presets={
            null,
            Build(0x3B3126,0xF4ECD8,Mapping.Channels),
            Build(0x1E222A,0xDCE2EC,Mapping.InvertedLightness),
            Build(0x1A1D22,0xE6E8EC,Mapping.Channels),
            Build(0xCCCCCC,0x000000,Mapping.Luminance)
        };

        public static Action<byte[]> Create(int preset,int ink,int paper) {
            if(preset==0)return Build(ink,paper,Mapping.Luminance);
            return preset>0&&preset<presets.Length?presets[preset]:null;
        }

        static byte[] ColorRamp(int first,int last) {
            var ramp=new byte[256];
            for(int i=0;i<ramp.Length;i++)
                ramp[i]=(byte)(((first&255)*(255-i)+(last&255)*i+127)/255);
            return ramp;
        }

        static Action<byte[]> Build(int first,int last,Mapping mapping) {
            var red=ColorRamp(first>>16,last>>16);
            var green=ColorRamp(first>>8,last>>8);
            var blue=ColorRamp(first,last);
            return buffer=>Apply(buffer,mapping,red,green,blue);
        }

        static unsafe void Apply(byte[] buffer,Mapping mapping,byte[] red,byte[] green,byte[] blue) {
            if(buffer==null||buffer.Length<4)return;
            fixed(byte* start=buffer,rampR=red,rampG=green,rampB=blue) {
                byte* end=start+buffer.Length/4*4;
                if(mapping==Mapping.Channels) {
                    for(byte* pixel=start;pixel<end;pixel+=4) {
                        pixel[0]=rampB[pixel[0]];
                        pixel[1]=rampG[pixel[1]];
                        pixel[2]=rampR[pixel[2]];
                    }
                } else if(mapping==Mapping.InvertedLightness) {
                    for(byte* pixel=start;pixel<end;pixel+=4) {
                        int b=pixel[0],g=pixel[1],r=pixel[2];
                        int min=b<g?b:g; if(r<min)min=r;
                        int max=b>g?b:g; if(r>max)max=r;
                        int shift=255-min-max;
                        pixel[0]=rampB[b+shift];
                        pixel[1]=rampG[g+shift];
                        pixel[2]=rampR[r+shift];
                    }
                } else {
                    for(byte* pixel=start;pixel<end;pixel+=4) {
                        int luminance=(19*pixel[0]+183*pixel[1]+54*pixel[2]+128)>>8;
                        pixel[0]=rampB[luminance];
                        pixel[1]=rampG[luminance];
                        pixel[2]=rampR[luminance];
                    }
                }
            }
        }
    }
}
