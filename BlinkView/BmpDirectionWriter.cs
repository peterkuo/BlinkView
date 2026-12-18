using System;
using System.IO;

namespace BlinkView {
    // Lossless pixel rotation for uncompressed BMP (BI_RGB / BI_BITFIELDS).
    // Preserves bit depth (1/4/8/16/24/32), palette, V4/V5 color masks/profiles, and alpha channel.
    static class BmpDirectionWriter {
        static ushort ReadU16(byte[] b,int o) { return (ushort)(b[o]|(b[o+1]<<8)); }
        static uint ReadU32(byte[] b,int o) { return (uint)(b[o]|(b[o+1]<<8)|(b[o+2]<<16)|(b[o+3]<<24)); }
        static int ReadI32(byte[] b,int o) { return (int)ReadU32(b,o); }
        static void WriteU32(byte[] b,int o,uint v) { b[o]=(byte)v;b[o+1]=(byte)(v>>8);b[o+2]=(byte)(v>>16);b[o+3]=(byte)(v>>24); }
        static void WriteI32(byte[] b,int o,int v) { WriteU32(b,o,(uint)v); }

        public static void Rewrite(Stream source,Stream output,int quarterTurns) {
            int turns=((quarterTurns%4)+4)%4;
            byte[] all;
            using(var ms=new MemoryStream()) { source.CopyTo(ms); all=ms.ToArray(); }
            if(all.Length<54||all[0]!='B'||all[1]!='M')throw new InvalidDataException("無效的 BMP 檔頭。");
            if(turns==0) { output.Write(all,0,all.Length); return; }

            uint pixelOffset=ReadU32(all,10);
            uint dibSize=ReadU32(all,14);
            if(dibSize<40||14+dibSize>all.Length||pixelOffset<14+dibSize||pixelOffset>all.Length)
                throw new NotSupportedException("不支援的 BMP 標頭格式（僅支援標準 BITMAPINFOHEADER/V4/V5）。");

            int width=ReadI32(all,18);
            int rawHeight=ReadI32(all,22);
            bool topDown=rawHeight<0;
            int height=Math.Abs(rawHeight);
            ushort planes=ReadU16(all,26);
            ushort bpp=ReadU16(all,28);
            uint compression=ReadU32(all,30);

            if(planes!=1||width<=0||height<=0||(long)width*height>64000000L)
                throw new InvalidDataException("BMP 尺寸無效或超過 6,400 萬像素。");
            if(compression!=0&&compression!=3)
                throw new NotSupportedException("壓縮式或非標準 BMP（compression="+compression+"）暫不支援無損寫回。");
            if(!(bpp==1||bpp==4||bpp==8||bpp==16||bpp==24||bpp==32))
                throw new NotSupportedException("不支援的 BMP 位元深度："+bpp);

            int srcStride=(int)((((long)width*bpp+31)/32)*4);
            long srcPixelBytes=(long)srcStride*height;
            if((long)pixelOffset+srcPixelBytes>all.Length)
                throw new InvalidDataException("BMP 像素資料不完整。");

            // Extract extra trailing data (e.g., embedded ICC profile in BITMAPV5HEADER located after pixels).
            long trailingOffset=(long)pixelOffset+srcPixelBytes;
            int trailingLen=all.Length>(int)trailingOffset?(all.Length-(int)trailingOffset):0;

            int dstW=(turns%2==1)?height:width;
            int dstH=(turns%2==1)?width:height;
            int dstStride=(int)((((long)dstW*bpp+31)/32)*4);
            byte[] dstPixels=new byte[checked(dstStride*dstH)];

            for(int sy=0;sy<height;sy++) {
                // Visual row y=0 is top of image.
                int srcFileRow=topDown?sy:(height-1-sy);
                int srcRowOff=(int)pixelOffset+srcFileRow*srcStride;
                for(int sx=0;sx<width;sx++) {
                    int dx,dy;
                    if(turns==1) { dx=height-1-sy; dy=sx; }
                    else if(turns==2) { dx=width-1-sx; dy=height-1-sy; }
                    else { dx=sy; dy=width-1-sx; }
                    int dstFileRow=topDown?dy:(dstH-1-dy);
                    int dstRowOff=dstFileRow*dstStride;

                    if(bpp>=8) {
                        int bytesPerPixel=bpp/8;
                        int sOff=srcRowOff+sx*bytesPerPixel;
                        int dOff=dstRowOff+dx*bytesPerPixel;
                        for(int k=0;k<bytesPerPixel;k++)dstPixels[dOff+k]=all[sOff+k];
                    } else {
                        int mask=(1<<bpp)-1;
                        int sBit=sx*bpp;
                        int val=(all[srcRowOff+(sBit>>3)]>>(8-bpp-(sBit&7)))&mask;
                        int dBit=dx*bpp;
                        dstPixels[dstRowOff+(dBit>>3)]|=(byte)(val<<(8-bpp-(dBit&7)));
                    }
                }
            }

            byte[] header=new byte[pixelOffset];
            Buffer.BlockCopy(all,0,header,0,(int)pixelOffset);
            uint newTotal=checked((uint)(pixelOffset+dstPixels.Length+trailingLen));
            WriteU32(header,2,newTotal);
            WriteI32(header,18,dstW);
            WriteI32(header,22,topDown?-dstH:dstH);
            WriteU32(header,34,(uint)dstPixels.Length);
            if(turns%2==1) {
                int xPpm=ReadI32(all,38),yPpm=ReadI32(all,42);
                WriteI32(header,38,yPpm);
                WriteI32(header,42,xPpm);
            }
            // Adjust V5 profile offset if profile sits after pixel data.
            if(dibSize>=124&&trailingLen>0) {
                uint profileData=ReadU32(all,14+112);
                uint profileSize=ReadU32(all,14+116);
                if(profileSize>0&&14+profileData>=trailingOffset) {
                    long delta=(long)dstPixels.Length-srcPixelBytes;
                    WriteU32(header,14+112,(uint)(profileData+delta));
                }
            }

            output.Write(header,0,header.Length);
            output.Write(dstPixels,0,dstPixels.Length);
            if(trailingLen>0)output.Write(all,(int)trailingOffset,trailingLen);
        }
    }
}
