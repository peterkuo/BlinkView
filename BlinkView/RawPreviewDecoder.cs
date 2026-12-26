using System;
using System.IO;
using System.Text;
using System.Diagnostics;
using System.Collections.Generic;

namespace BlinkView {
    // Ultra-fast Camera RAW preview extractor -> routes embedded JPEG preview straight to GPU nvJPEG (or WIC CPU).
    // Supports DNG, CR3, CR2, NEF, ARW, RAF, ORF, RW2 without external tools or temp files.
    static class RawPreviewDecoder {
        public static bool IsRawExtension(string ext) {
            return PhotoCatalog.IsRawExtension(ext);
        }

        struct JpegCandidate {
            public int Offset;
            public int Length;
        }

        public static bool TryReadJpegGridThumbnail(string path,int edge,out Picture picture) {
            picture=null;
            if(edge<=0||edge>640||String.IsNullOrEmpty(path))return false;
            try {
                var fi=new FileInfo(path);
                // Only worthwhile when the full JPEG is large (>= 1.5 MiB); smaller JPEGs already decode in ~1-2 ms.
                if(!fi.Exists||fi.Length<1536L*1024)return false;
                var sw=Stopwatch.StartNew();
                int headerCap=(int)Math.Min(fi.Length,65536);
                byte[] hdr=new byte[headerCap];
                int readLen=0;
                using(var fs=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,32768)) {
                    while(readLen<headerCap) {
                        int n=fs.Read(hdr,readLen,headerCap-readLen);
                        if(n<=0)break;
                        readLen+=n;
                    }
                }
                long readMs=sw.ElapsedMilliseconds; sw.Restart();
                if(readLen<64||hdr[0]!=0xFF||hdr[1]!=0xD8)return false;

                int mainW=0,mainH=0;
                int orientation=1,thumbnailOrientation=0;
                int thumbOff=-1,thumbLen=0;

                int p=2;bool completeHeader=false;
                while(p+4<=readLen) {
                    if(hdr[p]!=0xFF)break;
                    while(p<readLen&&hdr[p]==0xFF)p++;
                    if(p>=readLen)break;
                    byte marker=hdr[p++];
                    if(marker==0xDA) {completeHeader=true;break;}
                    if(marker==0xD9)break;
                    if(marker==0x01||(marker>=0xD0&&marker<=0xD7))continue;
                    if(p+2>readLen)break;
                    int segLen=(hdr[p]<<8)|hdr[p+1];
                    if(segLen<2||p+segLen>readLen)break;
                    int payload=p+2;
                    int payloadLen=segLen-2;

                    if(marker==0xE1&&payloadLen>=14&&
                       hdr[payload]=='E'&&hdr[payload+1]=='x'&&hdr[payload+2]=='i'&&hdr[payload+3]=='f'&&
                       hdr[payload+4]==0&&hdr[payload+5]==0) {
                        int tiffBase=payload+6;
                        int tiffEnd=payload+payloadLen;
                        if(tiffBase+8<=tiffEnd&&((hdr[tiffBase]=='I'&&hdr[tiffBase+1]=='I')||(hdr[tiffBase]=='M'&&hdr[tiffBase+1]=='M'))) {
                            bool le=hdr[tiffBase]=='I';
                            uint ifd0=ReadU32(hdr,tiffBase+4,le);
                            ParseExifIfd0AndThumb(hdr,tiffBase,tiffEnd,le,ifd0,out orientation,out thumbnailOrientation,out thumbOff,out thumbLen);
                        }
                    } else if((marker==0xC0||marker==0xC1||marker==0xC2)&&payloadLen>=5&&mainW==0) {
                        mainH=(hdr[payload+1]<<8)|hdr[payload+2];
                        mainW=(hdr[payload+3]<<8)|hdr[payload+4];
                    }
                    p+=segLen;
                }

                if(thumbOff<0||thumbLen<1024||thumbOff+thumbLen>readLen||!IsJpegAt(hdr,thumbOff))return false;
                int tw,th;
                if(!ReadJpegSize(hdr,thumbOff,thumbLen,out tw,out th)||tw<=0||th<=0)return false;
                int minThumbEdge=Math.Max(240,(int)Math.Round(edge*0.65));
                if(Math.Max(tw,th)<minThumbEdge)return false;

                int displayMainW=mainW,displayMainH=mainH;
                if(orientation>=5&&orientation<=8&&mainW>0&&mainH>0) { int t=displayMainW; displayMainW=displayMainH; displayMainH=t; }

                if(thumbnailOrientation<0)return false;
                int applyOrient=thumbnailOrientation;
                if(applyOrient==0&&orientation==1)applyOrient=1;
                if(applyOrient==0) {
                    // Mirroring and 180° rotations have no geometric signature.
                    // For axis-swapping rotations, accept only one matching aspect.
                    if(orientation<5||displayMainW<=0||displayMainH<=0)return false;
                    double mainRatio=(double)displayMainW/displayMainH;
                    bool matchesUpright=SameThumbnailAspect(mainRatio,(double)tw/th);
                    bool matchesRaw=SameThumbnailAspect(mainRatio,(double)th/tw);
                    if(matchesUpright==matchesRaw)return false;
                    applyOrient=matchesUpright?1:orientation;
                }
                if(displayMainW>0&&displayMainH>0) {
                    double thumbRatio=applyOrient>=5?(double)th/tw:(double)tw/th;
                    if(!SameThumbnailAspect((double)displayMainW/displayMainH,thumbRatio))return false;
                }

                // A thumbnail can have different primaries from the main image. Use the
                // scaled main JPEG for tagged files and for incomplete marker headers.
                if(!completeHeader||PhotoDisplay.TaggedJpeg(hdr))return false;
                byte[] thumbBytes=Slice(hdr,thumbOff,thumbLen);
                long probeMs=sw.ElapsedMilliseconds;
                picture=CpuDecoder.ReadMemory(thumbBytes,0,applyOrient,"EXIF 內嵌預覽","JPG",readMs,probeMs);
                if(picture==null||picture.Bitmap==null)return false;
                if(displayMainW>0&&displayMainH>0) { picture.Width=displayMainW; picture.Height=displayMainH; }
                if(picture.Metrics!=null) picture.Metrics.UsedEmbeddedThumbnail=true;
                return true;
            } catch {
                picture=null;
                return false;
            }
        }

        static bool SameThumbnailAspect(double main,double thumbnail) {
            return Math.Abs(main-thumbnail)/Math.Max(0.01,main)<=0.08;
        }

        static void ParseExifIfd0AndThumb(byte[] data,int tiffBase,int tiffEnd,bool le,uint ifd0Rel,out int orientation,
            out int thumbnailOrientation,out int thumbOff,out int thumbLen) {
            orientation=1; thumbnailOrientation=0; thumbOff=-1; thumbLen=0;
            long abs0=tiffBase+(long)ifd0Rel;
            if(ifd0Rel==0||abs0+2>tiffEnd)return;
            int count0=ReadU16(data,(int)abs0,le);
            int p0=(int)abs0+2;
            if(p0+count0*12+4>tiffEnd)return;
            for(int i=0;i<count0;i++,p0+=12) {
                ushort tag=ReadU16(data,p0,le);
                if(tag==0x0112) {
                    ushort type=ReadU16(data,p0+2,le);
                    uint val=ReadTagScalar(data,p0,type,le);
                    if(val>=1&&val<=8)orientation=(int)val;
                }
            }
            uint ifd1Rel=ReadU32(data,p0,le);
            long abs1=tiffBase+(long)ifd1Rel;
            if(ifd1Rel==0||abs1+2>tiffEnd)return;
            int count1=ReadU16(data,(int)abs1,le);
            int p1=(int)abs1+2;
            if(p1+count1*12>tiffEnd)return;
            long jOff=-1,jLen=-1;
            for(int i=0;i<count1;i++,p1+=12) {
                ushort tag=ReadU16(data,p1,le);
                ushort type=ReadU16(data,p1+2,le);
                uint val=ReadTagScalar(data,p1,type,le);
                if(tag==0x0201)jOff=val;
                else if(tag==0x0202)jLen=val;
                else if(tag==0x0112)thumbnailOrientation=type==3&&val>=1&&val<=8?(int)val:-1;
            }
            if(jOff>0&&jLen>=1024&&tiffBase+jOff+jLen<=tiffEnd) {
                thumbOff=(int)(tiffBase+jOff);
                thumbLen=(int)jLen;
            }
        }

        // The same index walker can address the legacy byte array or a small window on disk.
        sealed class PreviewIndex {
            readonly Stream file;
            public readonly byte[] Buffer;
            int windowStart,windowLength,windowReads;
            public bool Incomplete;
            public PreviewIndex(byte[] bytes) { Buffer=bytes; windowLength=bytes.Length; }
            public PreviewIndex(Stream file) { this.file=file; Buffer=new byte[4096]; }
            public int At(int offset,int count) {
                if(offset>=windowStart && (long)offset+count<=(long)windowStart+windowLength)return offset-windowStart;
                if(file==null)throw new EndOfStreamException();
                // A broken directory or JPEG header must not turn probing into unbounded tiny seeks.
                if(++windowReads>256)throw new IOException("RAW index probe limit");
                file.Position=offset;
                windowStart=offset;
                windowLength=file.Read(Buffer,0,Buffer.Length);
                while(windowLength<count) {
                    int n=file.Read(Buffer,windowLength,Buffer.Length-windowLength);
                    if(n==0)throw new EndOfStreamException();
                    windowLength+=n;
                }
                return 0;
            }
            public byte ByteAt(int offset) {return Buffer[At(offset,1)];}
            public ushort U16(int offset,bool le) {return ReadU16(Buffer,At(offset,2),le);}
            public uint U32(int offset,bool le) {return ReadU32(Buffer,At(offset,4),le);}
            public bool OnDisk {get{return file!=null;}}
        }

        // Probe only the headers. A file with a misleading extension must go
        // through the normal format detection and its allocation safeguards.
        internal static bool OpeningSize(Stream file,bool jpeg,out int width,out int height) {
            width=height=0;
            if(file.Length<24 || file.Length>Int32.MaxValue)return false;
            var index=new PreviewIndex(file);
            if(jpeg)return index.U16(0,false)==0xffd8 && ReadJpegSize(index,0,(int)file.Length,out width,out height);
            if(index.U32(0,false)!=0x89504e47 || index.U32(4,false)!=0x0d0a1a0a ||
               index.U32(8,false)!=13 || index.U32(12,false)!=0x49484452)return false;
            width=(int)index.U32(16,false);
            height=(int)index.U32(20,false);
            return width>0 && height>0;
        }

        static bool ReadJpegSize(byte[] data,int start,int length,out int width,out int height) {
            return ReadJpegSize(new PreviewIndex(data),start,length,out width,out height);
        }

        static bool ReadJpegSize(PreviewIndex source,int start,int length,out int width,out int height) {
            width=0; height=0;
            int end=start+length;
            int p=start+2;
            while(p<=end-4) {
                if(source.ByteAt(p)!=0xFF)return false;
                while(p<end&&source.ByteAt(p)==0xFF)p++;
                if(p>=end)return false;
                byte marker=source.ByteAt(p++);
                if(marker==0xD9||marker==0xDA)return false;
                if(marker==0x01||(marker>=0xD0&&marker<=0xD7))continue;
                if(p>end-2)return false;
                int segLen=source.U16(p,false);
                if(segLen<2||segLen>end-p)return false;
                if((marker>=0xC0&&marker<=0xC3)||(marker>=0xC5&&marker<=0xC7)||(marker>=0xC9&&marker<=0xCB)||(marker>=0xCD&&marker<=0xCF)) {
                    if(segLen>=7&&marker<=0xC2&&source.ByteAt(p+2)==8) {
                        height=source.U16(p+3,false);
                        width=source.U16(p+5,false);
                        return width>0&&height>0;
                    }
                    return false;
                }
                p+=segLen;
            }
            return false;
        }

        static bool TryIndexedPreview(string path,int edge,out byte[] jpeg,out int orientation,out long probeMs) {
            jpeg=null;orientation=1;probeMs=0;
            string ext=Path.GetExtension(path);
            if(edge<=0||!(String.Equals(ext,".nef",StringComparison.OrdinalIgnoreCase)||
                String.Equals(ext,".cr2",StringComparison.OrdinalIgnoreCase)))return false;
            try {
                using(var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,1)) {
                    long size=file.Length;
                    if(size<64||size>Int32.MaxValue)return false;
                    var timer=Stopwatch.StartNew();
                    var source=new PreviewIndex(file);
                    ushort order=source.U16(0,false);
                    bool le=order==0x4949;
                    if((!le&&order!=0x4d4d)||source.U16(2,le)!=42)return false;
                    var candidates=new List<JpegCandidate>();
                    int offset=-1,length=0;
                    ScanTiffIfd(source,0,(int)size,le,source.U32(4,le),true,new HashSet<uint>(),candidates,ref offset,ref length,ref orientation);
                    // Smaller indexed previews require the original whole-file JPEG search.
                    if(source.Incomplete||length<32768)return false;
                    SelectPreview(source,edge,candidates,ref offset,ref length);
                    probeMs=timer.ElapsedMilliseconds;
                    file.Position=offset;
                    byte[] payload=new byte[length];
                    for(int used=0;used<length;) {
                        int n=file.Read(payload,used,length-used);
                        if(n==0)return false;
                        used+=n;
                    }
                    jpeg=payload;
                    return true;
                }
            } catch(IOException) {return false;}
            catch(UnauthorizedAccessException) {return false;}
        }

        public static bool TryRead(string path,int edge,bool useGpu,out Picture picture,out string reason,PhotoDisplay display=null) {
            picture=null; reason=null;
            try {
                var sw=Stopwatch.StartNew();
                byte[] jpeg;
                int rawOrient;
                long readMs,extractMs;
                if(TryIndexedPreview(path,edge,out jpeg,out rawOrient,out extractMs)) {
                    readMs=sw.ElapsedMilliseconds-extractMs;
                    sw.Restart();
                } else {
                    byte[] data=FileBytes.Read(path);
                    readMs=sw.ElapsedMilliseconds; sw.Restart();
                    if(!ExtractPreview(data,edge,out jpeg,out rawOrient)||jpeg==null||jpeg.Length<128) {
                        if(RawDevelopment.TryFlashRawHalfPreview(path,useGpu,display,edge,out picture))
                            return true;
                        reason="找不到內嵌 JPEG 預覽";
                        return false;
                    }
                    extractMs=0;
                }
                int pw,ph;
                if((edge==0||edge>=1024)&&ReadJpegSize(jpeg,0,jpeg.Length,out pw,out ph)&&Math.Max(pw,ph)>0&&Math.Max(pw,ph)<1024) {
                    if(RawDevelopment.TryFlashRawHalfPreview(path,useGpu,display,edge,out picture))
                        return true;
                }
                int jpegOrient=JpegOrientation.Read(jpeg);
                int orientation=jpegOrient>1?jpegOrient:(rawOrient>=1&&rawOrient<=8?rawOrient:1);
                extractMs+=sw.ElapsedMilliseconds;
                string fmt=(Path.GetExtension(path)??".RAW").TrimStart('.').ToUpperInvariant();

                if(useGpu) {
                    string gpuErr;
                    if(GpuJpeg.TryReadBytes(jpeg,edge,orientation,"GPU / RAW 預覽",fmt,readMs,extractMs,out picture,out gpuErr,display))
                        return true;
                }
                picture=CpuDecoder.ReadMemory(jpeg,edge,orientation,"CPU / RAW 預覽",fmt,readMs,extractMs);
                return picture!=null;
            } catch(Exception ex) {
                reason=ex.GetBaseException().Message;
                return false;
            }
        }

        public static bool ExtractPreview(byte[] data,out byte[] jpeg,out int orientation) {
            return ExtractPreview(data,0,out jpeg,out orientation);
        }

        public static bool ExtractPreview(byte[] data,int targetEdge,out byte[] jpeg,out int orientation) {
            jpeg=null; orientation=1;
            if(data==null||data.Length<64)return false;

            // 1. Fujifilm RAF: ASCII "FUJIFILMCCD-RAW " header, BE32 JPEG offset at 84, length at 88.
            if(data.Length>=92&&data[0]=='F'&&data[1]=='U'&&data[2]=='J'&&data[3]=='I'&&
               data[4]=='F'&&data[5]=='I'&&data[6]=='L'&&data[7]=='M') {
                uint off=ReadBE32(data,84);
                uint len=ReadBE32(data,88);
                if(len>=1024&&(long)off+len<=data.Length&&IsPreviewJpeg(data,(int)off,(int)len)) {
                    jpeg=Slice(data,(int)off,(int)len);
                    orientation=JpegOrientation.Read(jpeg);
                    return true;
                }
            }

            int bestOff=-1,bestLen=0;
            var candidates=new List<JpegCandidate>();

            // 2. Canon CR3 (ISO-BMFF ftyp)
            if(data.Length>=16&&data[4]=='f'&&data[5]=='t'&&data[6]=='y'&&data[7]=='p') {
                ScanCr3(data,0,data.Length,candidates,ref bestOff,ref bestLen,ref orientation);
            }
            // 3. TIFF-based RAW (DNG, CR2, NEF, ARW, ORF, RW2)
            else if((data[0]=='I'&&data[1]=='I')||(data[0]=='M'&&data[1]=='M')) {
                bool le=(data[0]=='I');
                ushort magic=ReadU16(data,2,le);
                if(magic==42||magic==0x4F52||magic==0x5352||magic==0x0055) {
                    uint firstIfd=ReadU32(data,4,le);
                    var visited=new HashSet<uint>();
                    ScanTiffIfd(new PreviewIndex(data),0,data.Length,le,firstIfd,true,visited,candidates,ref bestOff,ref bestLen,ref orientation);
                }
            }

            // 4. Fallback JPEG stream scan if structural parse didn't find a large preview (>= 32 KiB).
            if(bestLen<32768) {
                int scanOff,scanLen;
                if(FindLargestEmbeddedJpeg(data,out scanOff,out scanLen)&&scanLen>bestLen) {
                    bestOff=scanOff; bestLen=scanLen;
                    candidates.Add(new JpegCandidate { Offset=scanOff,Length=scanLen });
                }
            }

            SelectPreview(new PreviewIndex(data),targetEdge,candidates,ref bestOff,ref bestLen);

            if(bestOff>=0&&bestLen>=128&&(long)bestOff+bestLen<=data.Length) {
                jpeg=Slice(data,bestOff,bestLen);
                return true;
            }
            return false;
        }

        static void SelectPreview(PreviewIndex source,int targetEdge,List<JpegCandidate> candidates,ref int bestOff,ref int bestLen) {
            // 5. Multi-grid right-sized preview selection: if targetEdge <= 1024 and multiple previews exist,
            //    pick the smallest preview whose pixel edge >= targetEdge (and aspect matches the largest preview).
            if(targetEdge>0&&targetEdge<=1024&&candidates.Count>1&&bestOff>=0) {
                int bw,bh;
                double bestRatio=ReadJpegSize(source,bestOff,bestLen,out bw,out bh)&&bh>0?(double)bw/bh:0;
                int chosenOff=bestOff,chosenLen=bestLen;
                int minRequiredEdge=Math.Max(320,targetEdge);
                for(int i=0;i<candidates.Count;i++) {
                    var c=candidates[i];
                    if(c.Length>=chosenLen)continue;
                    int cw,ch;
                    if(!ReadJpegSize(source,c.Offset,c.Length,out cw,out ch)||cw<=0||ch<=0)continue;
                    if(Math.Max(cw,ch)<minRequiredEdge)continue;
                    if(bestRatio>0) {
                        double cr=(double)cw/ch;
                        if(Math.Abs(cr-bestRatio)/Math.Max(0.01,bestRatio)>0.08)continue;
                    }
                    chosenOff=c.Offset; chosenLen=c.Length;
                }
                bestOff=chosenOff; bestLen=chosenLen;
            }
        }

        static void ScanCr3(byte[] data,int start,int end,List<JpegCandidate> candidates,ref int bestOff,ref int bestLen,ref int orientation,int depth=0) {
            if(depth>32)return;
            int pos=start;
            while(pos+8<=end) {
                ulong size=ReadBE32(data,pos);
                string type=Encoding.ASCII.GetString(data,pos+4,4);
                int hdr=8;
                if(size==1) {
                    if(pos+16>end)break;
                    ulong hi=ReadBE32(data,pos+8),lo=ReadBE32(data,pos+12);
                    size=(hi<<32)|lo;
                    hdr=16;
                } else if(size==0) size=(ulong)(end-pos);
                if(size<(ulong)hdr||size>(ulong)(end-pos))break;
                int boxEnd=pos+(int)size;
                int payload=pos+hdr;

                if(type=="moov"||type=="trak"||type=="mdia"||type=="minf"||type=="stbl") {
                    ScanCr3(data,payload,boxEnd,candidates,ref bestOff,ref bestLen,ref orientation,depth+1);
                } else if(type=="uuid"&&payload+16<boxEnd) {
                    // Canon CR3 stores CMT1 (TIFF IFD0) and PRVW (JPEG preview) inside uuid boxes.
                    ScanCr3(data,payload+16,boxEnd,candidates,ref bestOff,ref bestLen,ref orientation,depth+1);
                } else if(type=="PRVW"&&payload+16<boxEnd) {
                    // PRVW layout: 4-byte version/flags + 2 unknown + 2 w + 2 h + 2 unknown + 4 jpegSize + jpegData
                    int jLen=(int)ReadBE32(data,payload+12);
                    int jOff=payload+16;
                    if(jLen>=1024&&jLen<=boxEnd-jOff&&IsPreviewJpeg(data,jOff,jLen)) {
                        candidates.Add(new JpegCandidate { Offset=jOff,Length=jLen });
                        if(jLen>bestLen) { bestOff=jOff; bestLen=jLen; }
                    }
                } else if(type=="CMT1"&&payload+16<boxEnd) {
                    if((data[payload]=='I'&&data[payload+1]=='I')||(data[payload]=='M'&&data[payload+1]=='M')) {
                        bool le=data[payload]=='I';
                        uint ifd=ReadU32(data,payload+4,le);
                        var vis=new HashSet<uint>();
                        int dummyOff=-1,dummyLen=0;
                        ScanTiffIfd(new PreviewIndex(data),payload,boxEnd,le,ifd,true,vis,candidates,ref dummyOff,ref dummyLen,ref orientation);
                    }
                }
                pos=boxEnd;
            }
        }

        static void ScanTiffIfd(PreviewIndex source,int tiffBase,int tiffEnd,bool le,uint relOffset,bool isRoot,HashSet<uint> visited,List<JpegCandidate> candidates,ref int bestOff,ref int bestLen,ref int orientation) {
            if(relOffset==0)return;
            if(!visited.Add(relOffset)||visited.Count>64) {source.Incomplete=true;return;}
            long abs=tiffBase+(long)relOffset;
            if(abs+2>tiffEnd) {source.Incomplete=true;return;}
            int count=source.U16((int)abs,le);
            int p=(int)abs+2;
            if((long)p+count*12>tiffEnd||(source.OnDisk&&count>2048)) {source.Incomplete=true;return;}

            long jpegOff=-1,jpegLen=-1,stripOff=-1,stripLen=-1;
            var subIfds=new List<uint>();

            for(int i=0;i<count;i++,p+=12) {
                int entry=source.At(p,12);
                byte[] record=source.Buffer;
                ushort tag=ReadU16(record,entry,le);
                ushort type=ReadU16(record,entry+2,le);
                uint cnt=ReadU32(record,entry+4,le);
                uint val=ReadTagScalar(record,entry,type,le);

                if(source.OnDisk) {
                    bool scalar=tag==0x0201||tag==0x0202||(isRoot&&tag==0x0112);
                    bool singleStrip=(tag==0x0111||tag==0x0117)&&cnt==1;
                    if((scalar||singleStrip)&&(cnt!=1||(type!=3&&type!=4)))source.Incomplete=true;
                    if(tag==0x014A&&(cnt==0||(type!=4&&type!=13)))source.Incomplete=true;
                }
                if(isRoot&&tag==0x0112&&val>=1&&val<=8) orientation=(int)val;
                else if(tag==0x0201) jpegOff=val;
                else if(tag==0x0202) jpegLen=val;
                else if(tag==0x0111&&cnt==1) stripOff=val;
                else if(tag==0x0117&&cnt==1) stripLen=val;
                else if(tag==0x002E&&cnt>=1024) {
                    // Panasonic RW2 JpgFromRaw
                    ConsiderCandidate(source,tiffBase,tiffEnd,ReadU32(record,entry+8,le),cnt,candidates,ref bestOff,ref bestLen);
                } else if(tag==0x014A&&cnt>0) {
                    if(cnt>32) {source.Incomplete=true;continue;}
                    // SubIFDs
                    if(cnt==1) subIfds.Add(val);
                    else {
                        long listOff=tiffBase+(long)ReadU32(record,entry+8,le);
                        if(listOff>=0&&listOff+cnt*4<=tiffEnd) {
                            for(int k=0;k<(int)cnt;k++) subIfds.Add(source.U32((int)listOff+k*4,le));
                        } else source.Incomplete=true;
                    }
                }
            }

            ConsiderCandidate(source,tiffBase,tiffEnd,jpegOff,jpegLen,candidates,ref bestOff,ref bestLen);
            ConsiderCandidate(source,tiffBase,tiffEnd,stripOff,stripLen,candidates,ref bestOff,ref bestLen);

            foreach(uint sub in subIfds)
                ScanTiffIfd(source,tiffBase,tiffEnd,le,sub,false,visited,candidates,ref bestOff,ref bestLen,ref orientation);

            if((long)p+4<=tiffEnd) {
                uint nextIfd=source.U32(p,le);
                if(nextIfd>0) ScanTiffIfd(source,tiffBase,tiffEnd,le,nextIfd,false,visited,candidates,ref bestOff,ref bestLen,ref orientation);
            } else source.Incomplete=true;
        }

        static void ConsiderCandidate(PreviewIndex source,int tiffBase,int tiffEnd,long relOff,long len,List<JpegCandidate> candidates,ref int bestOff,ref int bestLen) {
            if(relOff<=0||len<1024||len>64*1024*1024)return;
            long abs=tiffBase+relOff;
            if(abs<0||abs+len>tiffEnd) {source.Incomplete=true;return;}
            int w,h;
            if(source.U16((int)abs,false)==0xffd8&&source.ByteAt((int)abs+2)==0xff&&ReadJpegSize(source,(int)abs,(int)len,out w,out h)) {
                candidates.Add(new JpegCandidate { Offset=(int)abs,Length=(int)len });
                if(len>bestLen) { bestOff=(int)abs; bestLen=(int)len; }
            }
        }

        static bool FindLargestEmbeddedJpeg(byte[] data,out int bestOff,out int bestLen) {
            bestOff=-1; bestLen=0;
            int n=data.Length;
            for(int i=0;i+4<n;i++) {
                if(data[i]!=0xFF||data[i+1]!=0xD8||data[i+2]!=0xFF)continue;
                byte m=data[i+3];
                if(!(m==0xE0||m==0xE1||m==0xE2||m==0xDB||m==0xC0||m==0xC2||m==0xC4))continue;
                int end=MeasureJpegEnd(data,i);
                if(end>i+1024) {
                    int len=end-i;
                    if(IsPreviewJpeg(data,i,len)) {
                        if(len>bestLen) { bestOff=i; bestLen=len; }
                        i=end-1;
                    }
                }
            }
            return bestOff>=0;
        }

        static int MeasureJpegEnd(byte[] data,int start) {
            int p=start+2,n=data.Length;
            bool sawSos=false;
            while(p+2<=n) {
                if(data[p]!=0xFF) {
                    if(!sawSos)return -1;
                    // Inside entropy-coded scan: search for marker
                    while(p<n&&data[p]!=0xFF)p++;
                    if(p+1>=n)return -1;
                }
                while(p<n&&data[p]==0xFF)p++;
                if(p>=n)return -1;
                byte marker=data[p++];
                if(marker==0x00||(marker>=0xD0&&marker<=0xD7))continue; // stuffed 0xFF or RSTn
                if(marker==0xD9)return sawSos?p:-1; // EOI
                if(marker==0xD8)return -1; // nested SOI unexpected
                if(p+2>n)return -1;
                int segLen=(data[p]<<8)|data[p+1];
                if(segLen<2||p+segLen>n)return -1;
                p+=segLen;
                if(marker==0xDA)sawSos=true; // SOS
            }
            return -1;
        }

        static bool IsJpegAt(byte[] b,int o) {
            return o>=0&&o+3<b.Length&&b[o]==0xFF&&b[o+1]==0xD8&&b[o+2]==0xFF;
        }

        static bool IsPreviewJpeg(byte[] data,int offset,int length) {
            int width,height;
            // RAW containers can also store sensor data in lossless JPEG.
            return IsJpegAt(data,offset)&&ReadJpegSize(data,offset,length,out width,out height);
        }

        static byte[] Slice(byte[] b,int off,int len) {
            byte[] r=new byte[len];
            Buffer.BlockCopy(b,off,r,0,len);
            return r;
        }

        static uint ReadBE32(byte[] b,int o) { return (uint)((b[o]<<24)|(b[o+1]<<16)|(b[o+2]<<8)|b[o+3]); }
        static ushort ReadU16(byte[] b,int o,bool le) { return le?(ushort)(b[o]|(b[o+1]<<8)):(ushort)((b[o]<<8)|b[o+1]); }
        static uint ReadU32(byte[] b,int o,bool le) {
            return le
                ?(uint)(b[o]|(b[o+1]<<8)|(b[o+2]<<16)|(b[o+3]<<24))
                :(uint)((b[o]<<24)|(b[o+1]<<16)|(b[o+2]<<8)|b[o+3]);
        }
        static uint ReadTagScalar(byte[] b,int entryOff,ushort type,bool le) {
            if(type==3)return ReadU16(b,entryOff+8,le);
            if(type==4||type==13)return ReadU32(b,entryOff+8,le);
            if(type==1)return b[entryOff+8];
            return ReadU32(b,entryOff+8,le);
        }
    }
}
