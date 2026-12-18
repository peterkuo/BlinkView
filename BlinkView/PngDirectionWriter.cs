using System;
using System.IO;
using System.IO.Compression;
using System.Collections.Generic;
using System.Text;

namespace BlinkView {
    // Lossless pixel rotation for standard single-frame PNG files.
    // Preserves full bit depth (1/2/4/8/16), color type (grayscale, RGB, palette, GA, RGBA),
    // transparency (alpha/tRNS), ICC/color chunks, and metadata chunks without lossy re-encoding.
    static class PngDirectionWriter {
        static readonly byte[] Signature={137,80,78,71,13,10,26,10};
        static readonly uint[] CrcTable=BuildCrcTable();

        static uint[] BuildCrcTable() {
            var table=new uint[256];
            for(uint n=0;n<256;n++) {
                uint c=n;
                for(int k=0;k<8;k++)c=(c&1)!=0?(0xEDB88320u^(c>>1)):(c>>1);
                table[n]=c;
            }
            return table;
        }

        static uint ComputeCrc(byte[] type,byte[] data,int offset,int count) {
            uint c=0xFFFFFFFFu;
            for(int i=0;i<4;i++)c=CrcTable[(c^type[i])&0xFF]^(c>>8);
            for(int i=0;i<count;i++)c=CrcTable[(c^data[offset+i])&0xFF]^(c>>8);
            return c^0xFFFFFFFFu;
        }

        static uint ReadBE32(byte[] b,int offset) {
            return ((uint)b[offset]<<24)|((uint)b[offset+1]<<16)|((uint)b[offset+2]<<8)|b[offset+3];
        }

        static void WriteBE32(byte[] b,int offset,uint value) {
            b[offset]=(byte)(value>>24);
            b[offset+1]=(byte)(value>>16);
            b[offset+2]=(byte)(value>>8);
            b[offset+3]=(byte)value;
        }

        static void ReadExact(Stream s,byte[] buf,int offset,int count) {
            int pos=0;
            while(pos<count) {
                int n=s.Read(buf,offset+pos,count-pos);
                if(n<=0)throw new EndOfStreamException("PNG 檔案不完整。");
                pos+=n;
            }
        }

        sealed class Chunk {
            public string Type;
            public byte[] TypeBytes;
            public byte[] Data;
        }

        public static void Rewrite(Stream source,Stream output,int quarterTurns) {
            int turns=((quarterTurns%4)+4)%4;
            byte[] sig=new byte[8];
            ReadExact(source,sig,0,8);
            for(int i=0;i<8;i++)if(sig[i]!=Signature[i])throw new InvalidDataException("無效的 PNG 檔頭。");

            var chunks=new List<Chunk>();
            bool seenEnd=false;
            byte[] header=new byte[8];
            byte[] crcBuf=new byte[4];
            while(!seenEnd) {
                int first=source.ReadByte();
                if(first<0)throw new EndOfStreamException("PNG 缺少 IEND 區塊。");
                header[0]=(byte)first;
                ReadExact(source,header,1,7);
                uint len=ReadBE32(header,0);
                if(len>128u*1024u*1024u)throw new InvalidDataException("PNG 區塊大小超出限制。");
                byte[] typeBytes=new byte[]{header[4],header[5],header[6],header[7]};
                string type=Encoding.ASCII.GetString(typeBytes);
                byte[] data=new byte[len];
                if(len>0)ReadExact(source,data,0,(int)len);
                ReadExact(source,crcBuf,0,4);
                uint storedCrc=ReadBE32(crcBuf,0);
                if(ComputeCrc(typeBytes,data,0,data.Length)!=storedCrc)
                    throw new InvalidDataException("PNG 區塊校驗碼錯誤："+type);
                if(type=="acTL"||type=="fcTL"||type=="fdAT")
                    throw new NotSupportedException("多幀 APNG 暫不支援無損寫回，已保留原檔與動畫內容。");
                chunks.Add(new Chunk {Type=type,TypeBytes=typeBytes,Data=data});
                if(type=="IEND")seenEnd=true;
            }

            if(chunks.Count==0||chunks[0].Type!="IHDR"||chunks[0].Data.Length!=13)
                throw new InvalidDataException("無效的 PNG IHDR 區塊。");

            if(turns==0) {
                output.Write(Signature,0,8);
                foreach(var c in chunks)WriteChunk(output,c.TypeBytes,c.Data);
                return;
            }

            byte[] ihdr=chunks[0].Data;
            int width=(int)ReadBE32(ihdr,0);
            int height=(int)ReadBE32(ihdr,4);
            int bitDepth=ihdr[8];
            int colorType=ihdr[9];
            int compression=ihdr[10];
            int filterMethod=ihdr[11];
            int interlace=ihdr[12];
            if(width<=0||height<=0||(long)width*height>64000000L)
                throw new InvalidDataException("PNG 尺寸無效或超過 6,400 萬像素。");
            if(compression!=0||filterMethod!=0)
                throw new NotSupportedException("不支援的 PNG 壓縮或濾波方式。");
            if(interlace!=0)
                throw new NotSupportedException("交錯式（Adam7）PNG 暫不支援無損像素旋轉，已保留原檔。");

            int channels;
            switch(colorType) {
                case 0: channels=1; break; // Grayscale
                case 2: channels=3; break; // RGB
                case 3: channels=1; break; // Palette
                case 4: channels=2; break; // Grayscale + Alpha
                case 6: channels=4; break; // RGBA
                default: throw new NotSupportedException("不支援的 PNG 色彩類型："+colorType);
            }
            if(!(bitDepth==1||bitDepth==2||bitDepth==4||bitDepth==8||bitDepth==16))
                throw new NotSupportedException("不支援的 PNG 位元深度："+bitDepth);
            if(colorType==3&&bitDepth>8)throw new InvalidDataException("索引色 PNG 位元深度無效。");
            if((colorType==2||colorType==4||colorType==6)&&bitDepth<8)throw new InvalidDataException("PNG 位元深度與色彩類型不符。");

            byte[] idatCombined;
            using(var ms=new MemoryStream()) {
                foreach(var c in chunks)if(c.Type=="IDAT")ms.Write(c.Data,0,c.Data.Length);
                idatCombined=ms.ToArray();
            }
            if(idatCombined.Length<6)throw new InvalidDataException("PNG 缺少有效的 IDAT 影像資料。");

            int bitsPerPixel=channels*bitDepth;
            int srcStride=(int)(((long)width*bitsPerPixel+7)/8);
            int bpp=Math.Max(1,(bitsPerPixel+7)/8);
            byte[] raw=DecompressZlib(idatCombined,(long)(srcStride+1)*height);
            byte[] pixels=Unfilter(raw,height,srcStride,bpp);

            int dstW=(turns%2==1)?height:width;
            int dstH=(turns%2==1)?width:height;
            int dstStride=(int)(((long)dstW*bitsPerPixel+7)/8);
            byte[] rotated=RotatePixels(pixels,width,height,dstW,dstH,bitsPerPixel,srcStride,dstStride,turns);
            byte[] filtered=FilterNone(rotated,dstH,dstStride);
            byte[] compressed=CompressZlib(filtered);

            byte[] newIhdr=(byte[])ihdr.Clone();
            WriteBE32(newIhdr,0,(uint)dstW);
            WriteBE32(newIhdr,4,(uint)dstH);

            output.Write(Signature,0,8);
            bool idatWritten=false;
            for(int i=0;i<chunks.Count;i++) {
                var c=chunks[i];
                if(c.Type=="IHDR") {
                    WriteChunk(output,c.TypeBytes,newIhdr);
                } else if(c.Type=="IDAT") {
                    if(!idatWritten) {
                        WriteIdatChunks(output,compressed);
                        idatWritten=true;
                    }
                } else if(c.Type=="pHYs"&&c.Data.Length==9&&(turns%2==1)) {
                    byte[] phys=(byte[])c.Data.Clone();
                    Buffer.BlockCopy(c.Data,4,phys,0,4);
                    Buffer.BlockCopy(c.Data,0,phys,4,4);
                    WriteChunk(output,c.TypeBytes,phys);
                } else if(c.Type=="eXIf"&&c.Data.Length>=8) {
                    // Pixels are physically rotated; normalize EXIF Orientation to 1 if present so viewers do not double-rotate.
                    byte[] exif=NormalizeTiffOrientation(c.Data);
                    WriteChunk(output,c.TypeBytes,exif);
                } else {
                    WriteChunk(output,c.TypeBytes,c.Data);
                }
            }
        }

        static byte[] NormalizeTiffOrientation(byte[] tiff) {
            try {
                byte[] wrapped=new byte[tiff.Length+6];
                wrapped[0]=69;wrapped[1]=120;wrapped[2]=105;wrapped[3]=102;wrapped[4]=0;wrapped[5]=0;
                Buffer.BlockCopy(tiff,0,wrapped,6,tiff.Length);
                int current=JpegDirectionWriter.ReadOrientationFromExif(wrapped);
                if(current<=1)return tiff;
                int resetTurns=JpegDirectionWriter.RotationBetween(current,1)/90;
                if(resetTurns==0)return tiff;
                byte[] updated=JpegDirectionWriter.UpdateExifPublic(wrapped,resetTurns);
                byte[] result=new byte[updated.Length-6];
                Buffer.BlockCopy(updated,6,result,0,result.Length);
                return result;
            } catch {
                return tiff;
            }
        }

        static void WriteIdatChunks(Stream output,byte[] compressed) {
            byte[] idatType=new byte[]{(byte)'I',(byte)'D',(byte)'A',(byte)'T'};
            const int maxChunk=65536;
            int offset=0;
            while(offset<compressed.Length) {
                int len=Math.Min(maxChunk,compressed.Length-offset);
                WriteChunkSlice(output,idatType,compressed,offset,len);
                offset+=len;
            }
        }

        static void WriteChunk(Stream output,byte[] typeBytes,byte[] data) {
            WriteChunkSlice(output,typeBytes,data,0,data.Length);
        }

        static void WriteChunkSlice(Stream output,byte[] typeBytes,byte[] data,int offset,int count) {
            byte[] lenBuf=new byte[4];
            WriteBE32(lenBuf,0,(uint)count);
            output.Write(lenBuf,0,4);
            output.Write(typeBytes,0,4);
            if(count>0)output.Write(data,offset,count);
            uint crc=ComputeCrc(typeBytes,data,offset,count);
            WriteBE32(lenBuf,0,crc);
            output.Write(lenBuf,0,4);
        }

        static byte[] DecompressZlib(byte[] data,long expectedLength) {
            if(data.Length<6)throw new InvalidDataException("無效的 zlib 資料。");
            byte cmf=data[0],flg=data[1];
            if((cmf&0x0F)!=8||(((cmf<<8)|flg)%31)!=0)throw new InvalidDataException("無效的 zlib 標頭。");
            if((flg&0x20)!=0)throw new NotSupportedException("不支援含預設字典的 PNG zlib 串流。");
            using(var input=new MemoryStream(data,2,data.Length-6,false))
            using(var deflate=new DeflateStream(input,CompressionMode.Decompress,true))
            using(var output=new MemoryStream((int)Math.Min(expectedLength,int.MaxValue))) {
                byte[] buf=new byte[65536];
                int n;
                while((n=deflate.Read(buf,0,buf.Length))>0) {
                    if(output.Length+n>expectedLength)throw new InvalidDataException("PNG 解壓縮資料超出預期長度。");
                    output.Write(buf,0,n);
                }
                if(output.Length!=expectedLength)throw new InvalidDataException("PNG 解壓縮資料長度不符。");
                return output.ToArray();
            }
        }

        static byte[] CompressZlib(byte[] raw) {
            using(var ms=new MemoryStream()) {
                ms.WriteByte(0x78);
                ms.WriteByte(0x9C);
                using(var deflate=new DeflateStream(ms,CompressionMode.Compress,true)) {
                    deflate.Write(raw,0,raw.Length);
                }
                uint adler=Adler32(raw);
                byte[] tail=new byte[4];
                WriteBE32(tail,0,adler);
                ms.Write(tail,0,4);
                return ms.ToArray();
            }
        }

        static uint Adler32(byte[] data) {
            const uint mod=65521u;
            uint a=1,b=0;
            for(int i=0;i<data.Length;i++) {
                a=(a+data[i])%mod;
                b=(b+a)%mod;
            }
            return (b<<16)|a;
        }

        static byte[] Unfilter(byte[] raw,int height,int stride,int bpp) {
            byte[] dst=new byte[checked(height*stride)];
            for(int y=0;y<height;y++) {
                int srcRow=y*(stride+1);
                byte filter=raw[srcRow];
                int dstRow=y*stride;
                int prevRow=(y-1)*stride;
                for(int x=0;x<stride;x++) {
                    byte v=raw[srcRow+1+x];
                    byte a=x>=bpp?dst[dstRow+x-bpp]:(byte)0;
                    byte b=y>0?dst[prevRow+x]:(byte)0;
                    byte c=(y>0&&x>=bpp)?dst[prevRow+x-bpp]:(byte)0;
                    byte r;
                    switch(filter) {
                        case 0: r=v; break;
                        case 1: r=(byte)(v+a); break;
                        case 2: r=(byte)(v+b); break;
                        case 3: r=(byte)(v+((a+b)>>1)); break;
                        case 4: r=(byte)(v+Paeth(a,b,c)); break;
                        default: throw new InvalidDataException("無效的 PNG 掃描線濾波類型："+filter);
                    }
                    dst[dstRow+x]=r;
                }
            }
            return dst;
        }

        static byte Paeth(byte a,byte b,byte c) {
            int p=a+b-c;
            int pa=Math.Abs(p-a),pb=Math.Abs(p-b),pc=Math.Abs(p-c);
            if(pa<=pb&&pa<=pc)return a;
            if(pb<=pc)return b;
            return c;
        }

        static byte[] FilterNone(byte[] pixels,int height,int stride) {
            byte[] raw=new byte[checked(height*(stride+1))];
            for(int y=0;y<height;y++) {
                int dstRow=y*(stride+1);
                raw[dstRow]=0;
                Buffer.BlockCopy(pixels,y*stride,raw,dstRow+1,stride);
            }
            return raw;
        }

        static byte[] RotatePixels(byte[] src,int srcW,int srcH,int dstW,int dstH,int bitsPerPixel,int srcStride,int dstStride,int turns) {
            byte[] dst=new byte[checked(dstH*dstStride)];
            if(bitsPerPixel>=8&&(bitsPerPixel%8)==0) {
                int bpp=bitsPerPixel/8;
                for(int y=0;y<srcH;y++) {
                    int sRow=y*srcStride;
                    for(int x=0;x<srcW;x++) {
                        int dx,dy;
                        MapPoint(x,y,srcW,srcH,turns,out dx,out dy);
                        int sOff=sRow+x*bpp;
                        int dOff=dy*dstStride+dx*bpp;
                        for(int k=0;k<bpp;k++)dst[dOff+k]=src[sOff+k];
                    }
                }
            } else {
                int mask=(1<<bitsPerPixel)-1;
                for(int y=0;y<srcH;y++) {
                    int sRow=y*srcStride;
                    for(int x=0;x<srcW;x++) {
                        int sBit=x*bitsPerPixel;
                        int sByte=sRow+(sBit>>3);
                        int sShift=8-bitsPerPixel-(sBit&7);
                        int val=(src[sByte]>>sShift)&mask;

                        int dx,dy;
                        MapPoint(x,y,srcW,srcH,turns,out dx,out dy);
                        int dBit=dx*bitsPerPixel;
                        int dByte=dy*dstStride+(dBit>>3);
                        int dShift=8-bitsPerPixel-(dBit&7);
                        dst[dByte]|=(byte)(val<<dShift);
                    }
                }
            }
            return dst;
        }

        static void MapPoint(int x,int y,int w,int h,int turns,out int dx,out int dy) {
            if(turns==1) { dx=h-1-y; dy=x; }
            else if(turns==2) { dx=w-1-x; dy=h-1-y; }
            else if(turns==3) { dx=y; dy=w-1-x; }
            else { dx=x; dy=y; }
        }
    }
}
