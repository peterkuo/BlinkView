using System;
using System.IO;
using System.Collections.Generic;
using System.Text;

namespace BlinkView {
    // Lossless orientation write-back for WebP via RIFF VP8X + EXIF chunk.
    // Never re-encodes VP8/VP8L bitstreams; preserves ICCP, ALPH, ANIM/ANMF, and XMP chunks verbatim.
    static class WebpDirectionWriter {
        sealed class RiffChunk {
            public string FourCC;
            public byte[] Data;
        }

        static uint ReadU32(byte[] b,int o) { return (uint)(b[o]|(b[o+1]<<8)|(b[o+2]<<16)|(b[o+3]<<24)); }
        static void WriteU32(byte[] b,int o,uint v) { b[o]=(byte)v;b[o+1]=(byte)(v>>8);b[o+2]=(byte)(v>>16);b[o+3]=(byte)(v>>24); }
        static uint ReadU24(byte[] b,int o) { return (uint)(b[o]|(b[o+1]<<8)|(b[o+2]<<16)); }
        static void WriteU24(byte[] b,int o,uint v) { b[o]=(byte)v;b[o+1]=(byte)(v>>8);b[o+2]=(byte)(v>>16); }

        public static int ReadExifOrientation(byte[] fileBytes) {
            try {
                if(fileBytes==null||fileBytes.Length<12)return 1;
                if(Encoding.ASCII.GetString(fileBytes,0,4)!="RIFF"||Encoding.ASCII.GetString(fileBytes,8,4)!="WEBP")return 1;
                int pos=12;
                while(pos+8<=fileBytes.Length) {
                    string tag=Encoding.ASCII.GetString(fileBytes,pos,4);
                    uint size=ReadU32(fileBytes,pos+4);
                    pos+=8;
                    if(pos+size>fileBytes.Length)break;
                    if(tag=="EXIF"&&size>=8) {
                        byte[] payload=new byte[size];
                        Buffer.BlockCopy(fileBytes,pos,payload,0,(int)size);
                        return ReadOrientationFromWebpExif(payload);
                    }
                    pos+=(int)size+((size&1)!=0?1:0);
                }
            } catch { }
            return 1;
        }

        static int ReadOrientationFromWebpExif(byte[] payload) {
            byte[] wrapped=HasExifPrefix(payload)?payload:AddExifPrefix(payload);
            return JpegDirectionWriter.ReadOrientationFromExif(wrapped);
        }

        static bool HasExifPrefix(byte[] b) {
            return b.Length>=6&&b[0]==69&&b[1]==120&&b[2]==105&&b[3]==102&&b[4]==0&&b[5]==0;
        }

        static byte[] AddExifPrefix(byte[] tiff) {
            byte[] wrapped=new byte[tiff.Length+6];
            wrapped[0]=69;wrapped[1]=120;wrapped[2]=105;wrapped[3]=102;wrapped[4]=0;wrapped[5]=0;
            Buffer.BlockCopy(tiff,0,wrapped,6,tiff.Length);
            return wrapped;
        }

        public static void Rewrite(Stream source,Stream output,int quarterTurns) {
            int turns=((quarterTurns%4)+4)%4;
            byte[] all;
            using(var ms=new MemoryStream()) { source.CopyTo(ms); all=ms.ToArray(); }
            if(all.Length<12||Encoding.ASCII.GetString(all,0,4)!="RIFF"||Encoding.ASCII.GetString(all,8,4)!="WEBP")
                throw new InvalidDataException("無效的 WebP 檔頭。");
            if(turns==0) { output.Write(all,0,all.Length); return; }

            var chunks=new List<RiffChunk>();
            int pos=12;
            while(pos+8<=all.Length) {
                string tag=Encoding.ASCII.GetString(all,pos,4);
                uint size=ReadU32(all,pos+4);
                pos+=8;
                if((long)pos+size>all.Length)throw new InvalidDataException("WebP 區塊不完整："+tag);
                byte[] data=new byte[size];
                Buffer.BlockCopy(all,pos,data,0,(int)size);
                chunks.Add(new RiffChunk {FourCC=tag,Data=data});
                pos+=(int)size+((size&1)!=0?1:0);
            }
            if(chunks.Count==0)throw new InvalidDataException("WebP 沒有影像區塊。");

            RiffChunk vp8x=null;
            RiffChunk exif=null;
            bool hasIcc=false,hasAlpha=false,hasXmp=false,hasAnim=false;
            int width=0,height=0;

            foreach(var c in chunks) {
                if(c.FourCC=="VP8X")vp8x=c;
                else if(c.FourCC=="EXIF") {
                    if(exif!=null)throw new InvalidDataException("WebP 含多個 EXIF 區塊，無法確定方向。");
                    exif=c;
                }
                else if(c.FourCC=="ICCP")hasIcc=true;
                else if(c.FourCC=="ALPH")hasAlpha=true;
                else if(c.FourCC=="XMP ")hasXmp=true;
                else if(c.FourCC=="ANIM"||c.FourCC=="ANMF")hasAnim=true;
                else if(c.FourCC=="VP8 "&&width==0)ParseVp8Size(c.Data,out width,out height);
                else if(c.FourCC=="VP8L"&&width==0)ParseVp8lSize(c.Data,out width,out height,out hasAlpha);
            }

            if(vp8x==null) {
                if(width<=0||height<=0)throw new InvalidDataException("無法解析 WebP 影像尺寸。");
                byte[] xdata=new byte[10];
                byte flags=0x08; // EXIF bit
                if(hasIcc)flags|=0x20;
                if(hasAlpha)flags|=0x10;
                if(hasXmp)flags|=0x04;
                if(hasAnim)flags|=0x02;
                xdata[0]=flags;
                WriteU24(xdata,4,(uint)(width-1));
                WriteU24(xdata,7,(uint)(height-1));
                vp8x=new RiffChunk {FourCC="VP8X",Data=xdata};
                chunks.Insert(0,vp8x);
            } else {
                if(vp8x.Data.Length!=10)throw new InvalidDataException("無效的 WebP VP8X 區塊。");
                vp8x.Data=(byte[])vp8x.Data.Clone();
                vp8x.Data[0]|=0x08; // Ensure EXIF flag is set
            }

            if(exif==null) {
                byte[] fresh=JpegDirectionWriter.UpdateExifPublic(JpegDirectionWriter.NewExifPublic(),turns);
                byte[] rawTiff=new byte[fresh.Length-6];
                Buffer.BlockCopy(fresh,6,rawTiff,0,rawTiff.Length);
                chunks.Add(new RiffChunk {FourCC="EXIF",Data=rawTiff});
            } else {
                bool hadPrefix=HasExifPrefix(exif.Data);
                byte[] wrapped=hadPrefix?exif.Data:AddExifPrefix(exif.Data);
                byte[] updated=JpegDirectionWriter.UpdateExifPublic(wrapped,turns);
                if(hadPrefix)exif.Data=updated;
                else {
                    byte[] rawTiff=new byte[updated.Length-6];
                    Buffer.BlockCopy(updated,6,rawTiff,0,rawTiff.Length);
                    exif.Data=rawTiff;
                }
            }

            long bodyLen=4; // "WEBP"
            foreach(var c in chunks)bodyLen+=8+c.Data.Length+((c.Data.Length&1)!=0?1:0);
            if(bodyLen>uint.MaxValue)throw new InvalidDataException("WebP 輸出超出 RIFF 大小上限。");

            byte[] riffHeader=new byte[12];
            Encoding.ASCII.GetBytes("RIFF",0,4,riffHeader,0);
            WriteU32(riffHeader,4,(uint)bodyLen);
            Encoding.ASCII.GetBytes("WEBP",0,4,riffHeader,8);
            output.Write(riffHeader,0,12);

            byte[] chunkHead=new byte[8];
            foreach(var c in chunks) {
                Encoding.ASCII.GetBytes(c.FourCC,0,4,chunkHead,0);
                WriteU32(chunkHead,4,(uint)c.Data.Length);
                output.Write(chunkHead,0,8);
                output.Write(c.Data,0,c.Data.Length);
                if((c.Data.Length&1)!=0)output.WriteByte(0);
            }
        }

        // The native static decoder returns scaled pixels only. Inspect the coded image, not an animated canvas.
        internal static bool TryFrameSize(byte[] data,out int width,out int height) {
            width=height=0;
            if(data==null || data.Length<12 || Encoding.ASCII.GetString(data,0,4)!="RIFF" ||
                Encoding.ASCII.GetString(data,8,4)!="WEBP")return false;
            int pos=12;
            while(pos<=data.Length-8) {
                uint tag=ReadU32(data,pos),size=ReadU32(data,pos+4);
                pos+=8;
                long end=(long)pos+size+(size&1);
                if(end>data.Length)return false;
                if(tag==0x20385056 || tag==0x4c385056) { // VP8 or VP8L, with or without a preceding VP8X
                    var header=new byte[Math.Min(size,10u)];
                    Buffer.BlockCopy(data,pos,header,0,header.Length);
                    if(tag==0x20385056)ParseVp8Size(header,out width,out height);
                    else {bool alpha;ParseVp8lSize(header,out width,out height,out alpha);}
                    return width>0 && height>0;
                }
                pos=(int)end;
            }
            return false;
        }

        static void ParseVp8Size(byte[] data,out int width,out int height) {
            width=height=0;
            if(data.Length<10)return;
            if(data[3]!=0x9D||data[4]!=0x01||data[5]!=0x2A)return;
            width=(data[6]|(data[7]<<8))&0x3FFF;
            height=(data[8]|(data[9]<<8))&0x3FFF;
        }

        static void ParseVp8lSize(byte[] data,out int width,out int height,out bool alpha) {
            width=height=0;alpha=false;
            if(data.Length<5||data[0]!=0x2F)return;
            uint bits=ReadU32(data,1);
            width=(int)(bits&0x3FFF)+1;
            height=(int)((bits>>14)&0x3FFF)+1;
            alpha=((bits>>28)&1)!=0;
        }
    }
}
