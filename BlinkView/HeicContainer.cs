using System;
using System.IO;
using System.Collections.Generic;
using System.Text;

namespace BlinkView {
    sealed class HeicExtent {
        public long Offset;
        public long Length;
    }

    sealed class HeicContainerInfo {
        public long PrimaryItemId=-1;
        public int Width;
        public int Height;
        public int Rotation; // 0, 90, 180, 270 clockwise display rotation derived from irot
        public bool HasMirror;
        public bool HasAlpha;
        public bool IsTiledGrid;
        public bool HasWideGamutOrHdr;
        public bool IsHdrTransfer;
        // The fused HEVC converter accepts 8-bit 4:2:0 only. hvcC lists
        // chromaFormat, bitDepthLumaMinus8 and bitDepthChromaMinus8 at 16..18.
        public static bool IsHevc420Eight(byte[] hvcc) {
            return hvcc!=null && hvcc.Length>23 && hvcc[0]==1 &&
                (hvcc[16]&3)==1 && (hvcc[17]&7)==0 && (hvcc[18]&7)==0;
        }
        public bool SupportsHevc {
            get {
                return CanFastDecode && !IsAv1 && !RequiresWic && IsHevc420Eight(PrimaryHvcC) &&
                    (!HasNclx || MatrixCoefficients==1 || MatrixCoefficients==5 || MatrixCoefficients==6);
            }
        }
        public bool SupportsAv1 {
            get {
                return CanFastDecode && IsAv1 && !RequiresWic && Av1Main420Eight &&
                    (!HasNclx || MatrixCoefficients==1 || MatrixCoefficients==5 || MatrixCoefficients==6);
            }
        }
        public bool HasNclx;
        public int MatrixCoefficients;
        public bool FullRange=true;
        public string ColorSummary="";
        public byte[] IccProfile;
        public bool HasThumbnail;
        public long ThumbnailItemId=-1;
        public bool RequiresWic;
        public bool IsJpegContent;
        public string WicReason="";

        // Fast in-process decode metadata (populated from meta/iloc/ipco/dimg)
        public bool CanFastDecode;
        public bool IsAv1;
        internal bool Av1Main420Eight,ThreeEightBitChannels;
        internal bool OrdinaryStill {
            get {
                if(!CanFastDecode || RequiresWic || HasAlpha || HasMirror || HasWideGamutOrHdr ||
                   IsHdrTransfer || IsTiledGrid || IccProfile!=null || Rotation!=0 ||
                   Width<=0 || Height<=0 || TileExtents==null || TileExtents.Count!=1)return false;
                return IsAv1 ? Av1Main420Eight && ThreeEightBitChannels && HasNclx &&
                    (MatrixCoefficients==1 || MatrixCoefficients==5 || MatrixCoefficients==6) : SupportsHevc;
            }
        }
        public int GridRows;
        public int GridCols;
        public int GridOutW;
        public int GridOutH;
        public byte[] PrimaryHvcC;
        public List<HeicExtent> TileExtents; // 1 item for non-grid, rows*cols items for grid
        public byte[] ThumbnailHvcC;
        public bool ThumbnailIsAv1;
        public HeicExtent ThumbnailExtent;
        public int ThumbnailRotation;
    }

    // Fast pure-C# ISO-BMFF container inspector for HEIC/HEIF.
    // Reads only the top-level meta box (and tiny grid payload) without spawning ffprobe.exe.
    static class HeicContainer {
        sealed class BoxRef {
            public string Type;
            public long Start;
            public long HeaderSize;
            public long Size;
            public long PayloadStart { get { return Start+HeaderSize; } }
            public long End { get { return Start+Size; } }
        }

        sealed class ItemLoc {
            public int ConstructionMethod;
            public List<HeicExtent> Extents=new List<HeicExtent>();
        }

        static ulong ReadBE(byte[] b,int offset,int count) {
            ulong v=0;
            for(int i=0;i<count;i++)v=(v<<8)|b[offset+i];
            return v;
        }

        static ulong ReadStreamBE(BinaryReader r,int count) {
            ulong v=0;
            for(int i=0;i<count;i++)v=(v<<8)|r.ReadByte();
            return v;
        }

        static List<BoxRef> ParseBoxes(byte[] data,long start,long end,bool tolerant=false) {
            var list=new List<BoxRef>();
            long pos=start;
            while(pos+8<=end) {
                ulong size=ReadBE(data,(int)pos,4);
                string type=Encoding.ASCII.GetString(data,(int)pos+4,4);
                // Gracefully stop on trailing zero-padding at end of container.
                if(size==0&&type=="\0\0\0\0")break;
                long header=8;
                if(size==1) {
                    if(pos+16>end) { if(tolerant)break; throw new InvalidDataException("HEIC 擴充 box 邊界無效。"); }
                    size=ReadBE(data,(int)pos+8,8);
                    header=16;
                } else if(size==0) {
                    size=(ulong)(end-pos);
                }
                if(size<(ulong)header||size>(ulong)(end-pos)) {
                    if(tolerant)break;
                    throw new InvalidDataException("HEIC box 邊界無效："+type);
                }
                list.Add(new BoxRef {Type=type,Start=pos,HeaderSize=header,Size=(long)size});
                pos+=(long)size;
            }
            return list;
        }

        public static HeicContainerInfo Inspect(string path) {
            using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete,65536)) {
                return Inspect(stream);
            }
        }

        public static HeicContainerInfo Inspect(Stream stream) {
            var info=new HeicContainerInfo();
            long length=stream.Length;
            if(length>=3) {
                long pos0=stream.Position;
                int b0=stream.ReadByte(),b1=stream.ReadByte(),b2=stream.ReadByte();
                stream.Position=pos0;
                if(b0==0xFF&&b1==0xD8&&b2==0xFF) {
                    info.IsJpegContent=true;
                    info.RequiresWic=true;
                    info.WicReason="檔案內容為 JPEG（副檔名為 .heic）";
                    return info;
                }
            }
            byte[] metaBytes=null;
            using(var reader=new BinaryReader(stream,Encoding.ASCII,true)) {
                while(stream.Position+8<=length) {
                    long start=stream.Position;
                    ulong size=ReadStreamBE(reader,4);
                    string type=Encoding.ASCII.GetString(reader.ReadBytes(4));
                    if(size==0&&type=="\0\0\0\0")break;
                    long header=8;
                    if(size==1) {
                        if(stream.Position+8>length)throw new InvalidDataException("HEIC 擴充 box 邊界無效。");
                        size=ReadStreamBE(reader,8);
                        header=16;
                    } else if(size==0) {
                        size=(ulong)(length-start);
                    }
                    if(size<(ulong)header||size>(ulong)(length-start)) {
                        break; // Tolerate non-standard or truncated trailing box; fall back to WIC if meta absent.
                    }
                    long next=start+(long)size;
                    if(type=="meta") {
                        long payloadLen=(long)size-header;
                        if(payloadLen>16*1024*1024)throw new NotSupportedException("HEIC metadata 過大");
                        metaBytes=reader.ReadBytes((int)payloadLen);
                        if(metaBytes.Length!=payloadLen)throw new EndOfStreamException("HEIC meta 區段不完整。");
                        break;
                    }
                    stream.Position=next;
                }
            }
            if(metaBytes!=null)ParseMeta(metaBytes,stream,info);
            FinalizeDecision(info);
            return info;
        }

        static void ParseMeta(byte[] meta,Stream fileStream,HeicContainerInfo info) {
            if(meta.Length<4)return;
            string ascii=Encoding.ASCII.GetString(meta);
            if(ascii.Contains("urn:mpeg:hevc:2015:auxid:1\0")||ascii.Contains("urn:mpeg:mpegB:cicp:systems:auxiliary:alpha"))
                info.HasAlpha=true;

            var children=ParseBoxes(meta,4,meta.Length,true);
            BoxRef pitm=null,iinf=null,iprp=null,iref=null,iloc=null,idat=null;
            foreach(var b in children) {
                if(b.Type=="pitm")pitm=b;
                else if(b.Type=="iinf")iinf=b;
                else if(b.Type=="iprp")iprp=b;
                else if(b.Type=="iref")iref=b;
                else if(b.Type=="iloc")iloc=b;
                else if(b.Type=="idat")idat=b;
            }

            if(pitm!=null&&pitm.Size-pitm.HeaderSize>=6) {
                int p=(int)pitm.PayloadStart;
                int ver=meta[p];
                if(ver==0&&p+6<=pitm.End)info.PrimaryItemId=(long)ReadBE(meta,p+4,2);
                else if(ver==1&&p+8<=pitm.End)info.PrimaryItemId=(long)ReadBE(meta,p+4,4);
                else throw new InvalidDataException("HEIC primary item 無效");
            }

            var itemTypes=new Dictionary<uint,string>();
            if(iinf!=null)ParseIinf(meta,iinf,itemTypes);

            var dimgTiles=new List<uint>();
            if(iref!=null&&info.PrimaryItemId>=0) {
                ParseIref(meta,iref,(uint)info.PrimaryItemId,info,dimgTiles);
            }

            if(info.PrimaryItemId>=0) {
                string primaryType;
                if(itemTypes.TryGetValue((uint)info.PrimaryItemId,out primaryType)&&primaryType=="grid")
                    info.IsTiledGrid=true;
            }

            var itemProps=new Dictionary<uint,List<int>>();
            List<BoxRef> props=null;
            if(iprp!=null) {
                props=ParseIprp(meta,iprp,info,itemProps);
            }

            var locs=new Dictionary<uint,ItemLoc>();
            if(iloc!=null)ParseIloc(meta,iloc,locs);

            // Populate fast-decode tile extents & hvcC when structure is standard HEVC (single or grid).
            if(info.PrimaryItemId>=0&&props!=null&&locs.Count>0) {
                uint primaryId=(uint)info.PrimaryItemId;
                if(info.IsTiledGrid&&dimgTiles.Count>0) {
                    // Read grid descriptor (8 or 12 bytes) from idat or fileStream.
                    byte[] gridDesc=ReadItemBytes(meta,idat,fileStream,locs,primaryId,64);
                    if(gridDesc!=null&&gridDesc.Length>=8) {
                        int flags=gridDesc[1];
                        int rows=gridDesc[2]+1;
                        int cols=gridDesc[3]+1;
                        int outW,outH;
                        if((flags&1)!=0&&gridDesc.Length>=12) {
                            outW=(int)ReadBE(gridDesc,4,4);
                            outH=(int)ReadBE(gridDesc,8,4);
                        } else {
                            outW=(int)ReadBE(gridDesc,4,2);
                            outH=(int)ReadBE(gridDesc,6,2);
                        }
                        if(rows>0&&cols>0&&rows*cols==dimgTiles.Count&&outW>0&&outH>0) {
                            string firstType;
                            bool isAv1Grid=itemTypes.TryGetValue(dimgTiles[0],out firstType)&&firstType=="av01";
                            byte[] tileHvcc=isAv1Grid?null:FindPropPayload(meta,props,itemProps,dimgTiles[0],"hvcC");
                            var extents=new List<HeicExtent>(dimgTiles.Count);
                            bool allValid=isAv1Grid||(tileHvcc!=null&&tileHvcc.Length>23);
                            string expectType=isAv1Grid?"av01":"hvc1";
                            for(int i=0;i<dimgTiles.Count&&allValid;i++) {
                                string ttype;
                                if(itemTypes.TryGetValue(dimgTiles[i],out ttype)&&ttype!=expectType) { allValid=false; break; }
                                ItemLoc loc;
                                if(!locs.TryGetValue(dimgTiles[i],out loc)||loc.ConstructionMethod!=0||loc.Extents.Count!=1) { allValid=false; break; }
                                extents.Add(loc.Extents[0]);
                            }
                            if(allValid) {
                                info.IsAv1=isAv1Grid;
                                info.GridRows=rows;
                                info.GridCols=cols;
                                info.GridOutW=outW;
                                info.GridOutH=outH;
                                info.PrimaryHvcC=tileHvcc;
                                info.TileExtents=extents;
                                info.CanFastDecode=true;
                            }
                        }
                    }
                } else if(!info.IsTiledGrid) {
                    string ptype;
                    bool hasType=itemTypes.TryGetValue(primaryId,out ptype);
                    bool isAv1=hasType&&ptype=="av01";
                    bool isHevc=!hasType||ptype=="hvc1";
                    ItemLoc loc;
                    if(isAv1&&locs.TryGetValue(primaryId,out loc)&&loc.ConstructionMethod==0&&loc.Extents.Count==1) {
                        info.IsAv1=true;
                        info.GridRows=1;
                        info.GridCols=1;
                        info.GridOutW=info.Width;
                        info.GridOutH=info.Height;
                        info.TileExtents=new List<HeicExtent> { loc.Extents[0] };
                        info.CanFastDecode=true;
                    } else if(isHevc) {
                        byte[] hvcc=FindPropPayload(meta,props,itemProps,primaryId,"hvcC");
                        if(hvcc!=null&&hvcc.Length>23&&locs.TryGetValue(primaryId,out loc)&&loc.ConstructionMethod==0&&loc.Extents.Count==1) {
                            info.GridRows=1;
                            info.GridCols=1;
                            info.GridOutW=info.Width;
                            info.GridOutH=info.Height;
                            info.PrimaryHvcC=hvcc;
                            info.TileExtents=new List<HeicExtent> { loc.Extents[0] };
                            info.CanFastDecode=true;
                        }
                    }
                }

                // Also extract thumbnail extent & hvcC/av01 if available.
                if(info.HasThumbnail&&info.ThumbnailItemId>=0) {
                    uint tid=(uint)info.ThumbnailItemId;
                    string ttype;
                    bool hasTType=itemTypes.TryGetValue(tid,out ttype);
                    bool tIsAv1=hasTType&&ttype=="av01";
                    ItemLoc tloc;
                    if(locs.TryGetValue(tid,out tloc)&&tloc.ConstructionMethod==0&&tloc.Extents.Count==1) {
                        byte[] thvcc=tIsAv1?null:FindPropPayload(meta,props,itemProps,tid,"hvcC");
                        if(tIsAv1||((!hasTType||ttype=="hvc1")&&thvcc!=null&&thvcc.Length>23)) {
                            info.ThumbnailIsAv1=tIsAv1;
                            info.ThumbnailHvcC=thvcc;
                            info.ThumbnailExtent=tloc.Extents[0];
                            byte[] tirot=FindPropPayload(meta,props,itemProps,tid,"irot");
                            info.ThumbnailRotation=(tirot!=null&&tirot.Length>=1)?(360-((tirot[0]&3)*90))%360:info.Rotation;
                        }
                    }
                }
            }
        }

        static byte[] FindPropPayload(byte[] meta,List<BoxRef> props,Dictionary<uint,List<int>> itemProps,uint itemId,string propType) {
            List<int> list;
            if(!itemProps.TryGetValue(itemId,out list))return null;
            foreach(int idx in list) {
                if(idx<1||idx>props.Count)continue;
                var b=props[idx-1];
                if(b.Type!=propType)continue;
                int len=(int)(b.Size-b.HeaderSize);
                if(len<=0)continue;
                byte[] payload=new byte[len];
                Buffer.BlockCopy(meta,(int)b.PayloadStart,payload,0,len);
                return payload;
            }
            return null;
        }

        static byte[] ReadItemBytes(byte[] meta,BoxRef idat,Stream fileStream,Dictionary<uint,ItemLoc> locs,uint itemId,int maxLen) {
            ItemLoc loc;
            if(!locs.TryGetValue(itemId,out loc)||loc.Extents.Count==0)return null;
            long total=0;
            foreach(var e in loc.Extents) {
                if(e.Offset<0||e.Length<0||e.Length>maxLen-total)return null;
                total+=e.Length;
            }
            if(total<=0||total>maxLen)return null;
            byte[] buf=new byte[total];
            int dst=0;
            if(loc.ConstructionMethod==1) {
                if(idat==null)return null;
                foreach(var e in loc.Extents) {
                    if(e.Offset>idat.End-idat.PayloadStart)return null;
                    long pos=idat.PayloadStart+e.Offset;
                    if(pos<idat.PayloadStart||e.Length>idat.End-pos)return null;
                    Buffer.BlockCopy(meta,(int)pos,buf,dst,(int)e.Length);
                    dst+=(int)e.Length;
                }
                return buf;
            }
            if(loc.ConstructionMethod==0&&fileStream!=null&&fileStream.CanSeek) {
                long saved=fileStream.Position;
                try {
                    foreach(var e in loc.Extents) {
                        if(e.Offset<0||e.Offset>fileStream.Length||e.Length>fileStream.Length-e.Offset)return null;
                        fileStream.Position=e.Offset;
                        int read=0;
                        while(read<e.Length) {
                            int n=fileStream.Read(buf,dst+read,(int)e.Length-read);
                            if(n<=0)return null;
                            read+=n;
                        }
                        dst+=(int)e.Length;
                    }
                    return buf;
                } finally { fileStream.Position=saved; }
            }
            return null;
        }

        static void ParseIloc(byte[] meta,BoxRef iloc,Dictionary<uint,ItemLoc> locs) {
            int p=(int)iloc.PayloadStart;
            if(p+8>iloc.End)return;
            int version=meta[p];
            p+=4;
            int offsetSize=(meta[p]>>4)&0xF;
            int lengthSize=meta[p]&0xF;
            int baseOffsetSize=(meta[p+1]>>4)&0xF;
            int indexSize=(version==1||version==2)?(meta[p+1]&0xF):0;
            if((offsetSize!=0&&offsetSize!=4&&offsetSize!=8)||(lengthSize!=0&&lengthSize!=4&&lengthSize!=8)||
               (baseOffsetSize!=0&&baseOffsetSize!=4&&baseOffsetSize!=8)||(indexSize!=0&&indexSize!=4&&indexSize!=8))return;
            p+=2;
            int idSize=version<2?2:4;
            if(p+idSize>iloc.End)return;
            uint itemCount=(uint)ReadBE(meta,p,idSize);
            p+=idSize;
            int totalExtents=0;
            int extentStride=indexSize+offsetSize+lengthSize;

            for(uint i=0;i<itemCount;i++) {
                if(p+idSize+2>iloc.End)break;
                uint itemId=(uint)ReadBE(meta,p,idSize);
                p+=idSize;
                int method=0;
                if(version==1||version==2) {
                    if(p+2>iloc.End)break;
                    method=(int)(ReadBE(meta,p,2)&0xF);
                    p+=2;
                }
                if(p+2+baseOffsetSize+2>iloc.End)break;
                p+=2; // data_reference_index
                long baseOff=baseOffsetSize>0?(long)ReadBE(meta,p,baseOffsetSize):0;
                p+=baseOffsetSize;
                int extentCount=(int)ReadBE(meta,p,2);
                p+=2;
                if(baseOff<0||(extentStride==0&&extentCount>1))continue;

                var item=new ItemLoc {ConstructionMethod=method};
                for(int e=0;e<extentCount;e++) {
                    if(totalExtents>=65536||p+extentStride>iloc.End)break;
                    p+=indexSize;
                    long off=offsetSize>0?(long)ReadBE(meta,p,offsetSize):0;
                    p+=offsetSize;
                    long len=lengthSize>0?(long)ReadBE(meta,p,lengthSize):0;
                    p+=lengthSize;
                    if(off<0||len<0||baseOff>Int64.MaxValue-off)continue;
                    item.Extents.Add(new HeicExtent {Offset=baseOff+off,Length=len});
                    totalExtents++;
                }
                locs[itemId]=item;
            }
        }

        static void ParseIinf(byte[] meta,BoxRef iinf,Dictionary<uint,string> itemTypes) {
            int p=(int)iinf.PayloadStart;
            if(p+6>iinf.End)return;
            int version=meta[p];
            p+=4;
            int countSize=version==0?2:4;
            if(p+countSize>iinf.End)return;
            p+=countSize;
            var entries=ParseBoxes(meta,p,iinf.End,true);
            foreach(var infe in entries) {
                if(infe.Type!="infe"||infe.Size-infe.HeaderSize<8)continue;
                int ep=(int)infe.PayloadStart;
                int ver=meta[ep];
                ep+=4;
                if(ver==2&&ep+8<=infe.End) {
                    uint id=(uint)ReadBE(meta,ep,2);
                    string t=Encoding.ASCII.GetString(meta,ep+4,4);
                    itemTypes[id]=t;
                } else if(ver==3&&ep+10<=infe.End) {
                    uint id=(uint)ReadBE(meta,ep,4);
                    string t=Encoding.ASCII.GetString(meta,ep+6,4);
                    itemTypes[id]=t;
                }
            }
        }

        static void ParseIref(byte[] meta,BoxRef iref,uint primaryId,HeicContainerInfo info,List<uint> dimgTiles) {
            int p=(int)iref.PayloadStart;
            if(p+4>iref.End)return;
            int version=meta[p];
            int idSize=version==0?2:4;
            var refs=ParseBoxes(meta,p+4,iref.End,true);
            foreach(var r in refs) {
                int pos=(int)r.PayloadStart;
                if(pos+idSize+2>r.End)continue;
                uint fromId=(uint)ReadBE(meta,pos,idSize);
                int count=(int)ReadBE(meta,pos+idSize,2);
                pos+=idSize+2;
                for(int i=0;i<count&&pos+idSize<=r.End;i++) {
                    uint toId=(uint)ReadBE(meta,pos,idSize);
                    pos+=idSize;
                    if(r.Type=="thmb"&&toId==primaryId&&!info.HasThumbnail) {
                        info.HasThumbnail=true;
                        info.ThumbnailItemId=fromId;
                    } else if(r.Type=="dimg"&&fromId==primaryId) {
                        info.IsTiledGrid=true;
                        dimgTiles.Add(toId);
                    }
                }
            }
        }

        static List<BoxRef> ParseIprp(byte[] meta,BoxRef iprp,HeicContainerInfo info,Dictionary<uint,List<int>> itemProps) {
            var children=ParseBoxes(meta,iprp.PayloadStart,iprp.End,true);
            BoxRef ipco=null;
            var ipmas=new List<BoxRef>();
            foreach(var c in children) {
                if(c.Type=="ipco")ipco=c;
                else if(c.Type=="ipma")ipmas.Add(c);
            }
            if(ipco==null)return null;
            var props=ParseBoxes(meta,ipco.PayloadStart,ipco.End,true);

            foreach(var ipma in ipmas) {
                int p=(int)ipma.PayloadStart;
                if(p+8>ipma.End)continue;
                int ver=meta[p];
                uint flags=(uint)ReadBE(meta,p+1,3);
                p+=4;
                uint entryCount=(uint)ReadBE(meta,p,4);
                p+=4;
                int idSize=ver<1?2:4;
                bool largeProp=(flags&1)!=0;
                for(uint i=0;i<entryCount;i++) {
                    if(p+idSize+1>ipma.End)break;
                    uint itemId=(uint)ReadBE(meta,p,idSize);
                    p+=idSize;
                    int assocCount=meta[p++];
                    List<int> list;
                    if(!itemProps.TryGetValue(itemId,out list)) { list=new List<int>(assocCount); itemProps[itemId]=list; }
                    for(int j=0;j<assocCount;j++) {
                        int propIdx;
                        if(largeProp) {
                            if(p+2>ipma.End)break;
                            propIdx=(int)(ReadBE(meta,p,2)&0x7FFF);
                            p+=2;
                        } else {
                            if(p+1>ipma.End)break;
                            propIdx=meta[p++]&0x7F;
                        }
                        list.Add(propIdx);
                    }
                }
            }

            List<int> primaryProps;
            if(info.PrimaryItemId>=0&&itemProps.TryGetValue((uint)info.PrimaryItemId,out primaryProps)) {
                foreach(int idx in primaryProps) {
                    if(idx<1||idx>props.Count)continue;
                    var prop=props[idx-1];
                    int p=(int)prop.PayloadStart;
                    int len=(int)(prop.Size-prop.HeaderSize);
                    if(prop.Type=="ispe"&&len>=12) {
                        info.Width=(int)ReadBE(meta,p+4,4);
                        info.Height=(int)ReadBE(meta,p+8,4);
                    } else if(prop.Type=="av1C"&&len>=4) {
                        // AV1 configuration version 1, Main, 8-bit, color, subsampled in both axes.
                        info.Av1Main420Eight=meta[p]==0x81 && (meta[p+1]&0xe0)==0 && (meta[p+2]&0x7c)==0x0c;
                    } else if(prop.Type=="pixi"&&len>=8) {
                        info.ThreeEightBitChannels=meta[p+4]==3 && meta[p+5]==8 && meta[p+6]==8 && meta[p+7]==8;
                    } else if(prop.Type=="irot"&&len>=1) {
                        int ccw=(meta[p]&3)*90;
                        info.Rotation=(360-ccw)%360;
                    } else if(prop.Type=="imir") {
                        info.HasMirror=true;
                    } else if(prop.Type=="clap") {
                        info.RequiresWic=true;
                    } else if(prop.Type=="colr"&&len>=4) {
                        string ctype=Encoding.ASCII.GetString(meta,p,4);
                        if(ctype=="nclx"&&len>=10) {
                            int primaries=(int)ReadBE(meta,p+4,2);
                            int transfer=(int)ReadBE(meta,p+6,2);
                            int matrix=(int)ReadBE(meta,p+8,2);
                            bool fullRange=len>=11?((meta[p+10]&0x80)!=0):true;
                            info.HasNclx=true;
                            info.MatrixCoefficients=matrix;
                            info.FullRange=fullRange;
                            if(transfer==16||transfer==18) {
                                info.HasWideGamutOrHdr=true;
                                info.IsHdrTransfer=true;
                                info.ColorSummary=transfer==16?"HDR PQ":"HDR HLG";
                            } else if(primaries!=0&&primaries!=1&&primaries!=2) {
                                info.HasWideGamutOrHdr=true;
                                info.ColorSummary=primaries==12?"Display P3":primaries==9?"BT.2020":"廣色域("+primaries+")";
                            }
                        } else if((ctype=="prof"||ctype=="rICC")&&len>4) {
                            byte[] icc=new byte[len-4];
                            Buffer.BlockCopy(meta,p+4,icc,0,icc.Length);
                            info.IccProfile=icc;
                            string profileHint=Encoding.ASCII.GetString(icc,0,Math.Min(icc.Length,512));
                            if(profileHint.IndexOf("Display P3",StringComparison.OrdinalIgnoreCase)>=0||
                               profileHint.IndexOf("P3",StringComparison.OrdinalIgnoreCase)>=0) {
                                info.HasWideGamutOrHdr=true;
                                info.ColorSummary="ICC Display P3";
                            } else if(profileHint.IndexOf("sRGB",StringComparison.OrdinalIgnoreCase)<0) {
                                info.HasWideGamutOrHdr=true;
                                info.ColorSummary="ICC Profile";
                            }
                        }
                    }
                }
            }
            return props;
        }

        static void FinalizeDecision(HeicContainerInfo info) {
            if(info.HasAlpha) {
                info.RequiresWic=true;
                info.WicReason="透明 HEIC 直接使用 WIC，避免遺失 alpha";
            } else if(info.IsHdrTransfer) {
                info.RequiresWic=true;
                info.WicReason="HDR HEIC（"+info.ColorSummary+"）直接使用 WIC，確保色調對應正確";
            } else if(info.HasMirror) {
                info.RequiresWic=true;
                info.WicReason="鏡像 HEIC 直接使用 WIC";
            } else if(info.HasWideGamutOrHdr&&info.IccProfile==null) {
                // Wide gamut without an embedded ICC profile (e.g. nclx-only BT.2020/P3) stays on WIC.
                info.RequiresWic=true;
                info.WicReason="廣色域 HEIC（"+info.ColorSummary+"，無內嵌 ICC）直接使用 WIC";
            }
            // Note: ICC Display P3 (info.IccProfile != null) is NOW supported by in-process HeicFastDecoder
            // via WPF ColorConvertedBitmap!
        }
    }
}
