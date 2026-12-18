using System;
using System.IO;
using System.Collections.Generic;
using System.Text;

namespace BlinkView {
    // Lossless orientation write-back for HEIC (ISO-BMFF / HEIF) via irot property.
    // Preserves original HEVC bitstream, color profiles (colr), EXIF, multi-frame & auxiliary images,
    // and keeps primary image and thumbnail (thmb) orientation synchronized.
    static class HeicDirectionWriter {
        sealed class BoxSpan {
            public string Type;
            public long Start;
            public long HeaderSize;
            public long Size;
            public long PayloadStart { get { return Start+HeaderSize; } }
            public long End { get { return Start+Size; } }
        }

        sealed class IpmaEntry {
            public uint ItemId;
            public List<IpmaAssoc> Assocs=new List<IpmaAssoc>();
        }

        sealed class IpmaAssoc {
            public bool Essential;
            public int PropertyIndex; // 1-based into ipco
        }

        static ulong ReadBE(byte[] b,int offset,int count) {
            ulong v=0;
            for(int i=0;i<count;i++)v=(v<<8)|b[offset+i];
            return v;
        }

        static void WriteBE(byte[] b,int offset,int count,ulong value) {
            for(int i=count-1;i>=0;i--) { b[offset+i]=(byte)(value&0xFF); value>>=8; }
        }

        static List<BoxSpan> ParseBoxes(byte[] data,long start,long end) {
            var list=new List<BoxSpan>();
            long pos=start;
            while(pos+8<=end) {
                ulong size=ReadBE(data,(int)pos,4);
                string type=Encoding.ASCII.GetString(data,(int)pos+4,4);
                long header=8;
                if(size==1) {
                    if(pos+16>end)throw new InvalidDataException("HEIC 擴充 box 邊界無效。");
                    size=ReadBE(data,(int)pos+8,8);
                    header=16;
                } else if(size==0) {
                    size=(ulong)(end-pos);
                }
                if(size<(ulong)header||pos+(long)size>end)throw new InvalidDataException("HEIC box 邊界無效："+type);
                list.Add(new BoxSpan {Type=type,Start=pos,HeaderSize=header,Size=(long)size});
                pos+=(long)size;
            }
            return list;
        }

        public static void Rewrite(Stream source,Stream output,int quarterTurns) {
            int turns=((quarterTurns%4)+4)%4;
            byte[] file;
            using(var ms=new MemoryStream()) { source.CopyTo(ms); file=ms.ToArray(); }
            if(file.Length<16)throw new InvalidDataException("無效的 HEIC 檔案。");
            var topBoxes=ParseBoxes(file,0,file.Length);
            if(topBoxes.Count==0||topBoxes[0].Type!="ftyp")throw new InvalidDataException("HEIC 缺少 ftyp 檔頭。");
            if(turns==0) { output.Write(file,0,file.Length); return; }

            BoxSpan metaBox=null;
            foreach(var b in topBoxes)if(b.Type=="meta") { metaBox=b; break; }
            if(metaBox==null||metaBox.Size-metaBox.HeaderSize<12)throw new InvalidDataException("HEIC 缺少有效的 meta 區塊。");

            long metaChildrenStart=metaBox.PayloadStart+4; // FullBox version+flags
            var metaBoxes=ParseBoxes(file,metaChildrenStart,metaBox.End);
            BoxSpan pitmBox=null,iprpBox=null,irefBox=null,ilocBox=null;
            foreach(var b in metaBoxes) {
                if(b.Type=="pitm")pitmBox=b;
                else if(b.Type=="iprp")iprpBox=b;
                else if(b.Type=="iref")irefBox=b;
                else if(b.Type=="iloc")ilocBox=b;
            }
            if(pitmBox==null||iprpBox==null)throw new InvalidDataException("HEIC 缺少 pitm 或 iprp 結構。");

            uint primaryId=ParsePitm(file,pitmBox);
            var iprpChildren=ParseBoxes(file,iprpBox.PayloadStart,iprpBox.End);
            BoxSpan ipcoBox=null;
            var ipmaBoxes=new List<BoxSpan>();
            foreach(var b in iprpChildren) {
                if(b.Type=="ipco")ipcoBox=b;
                else if(b.Type=="ipma")ipmaBoxes.Add(b);
            }
            if(ipcoBox==null||ipmaBoxes.Count!=1)
                throw new NotSupportedException("此 HEIC 的屬性關聯結構不支援無損旋轉寫回（ipma 數量異常）。");
            BoxSpan ipmaBox=ipmaBoxes[0];

            var props=ParseBoxes(file,ipcoBox.PayloadStart,ipcoBox.End);
            int ipmaVersion; uint ipmaFlags;
            var entries=ParseIpma(file,ipmaBox,out ipmaVersion,out ipmaFlags);

            // Identify target items: primary item + any thumbnail items pointing to primary via iref 'thmb'.
            var targetItems=new HashSet<uint> { primaryId };
            if(irefBox!=null) {
                foreach(uint thmb in FindThumbnails(file,irefBox,primaryId))targetItems.Add(thmb);
            }

            // Check if all target items have dedicated (non-shared with non-targets) irot properties we can update in-place.
            var propUsers=new Dictionary<int,HashSet<uint>>();
            var itemEntryMap=new Dictionary<uint,IpmaEntry>();
            foreach(var e in entries) {
                itemEntryMap[e.ItemId]=e;
                foreach(var a in e.Assocs) {
                    HashSet<uint> set;
                    if(!propUsers.TryGetValue(a.PropertyIndex,out set)) { set=new HashSet<uint>(); propUsers[a.PropertyIndex]=set; }
                    set.Add(e.ItemId);
                }
            }

            bool canInPlace=true;
            var inPlaceTargets=new Dictionary<int,byte>(); // propIndex -> new irot byte
            foreach(uint itemId in targetItems) {
                IpmaEntry entry;
                if(!itemEntryMap.TryGetValue(itemId,out entry)) { canInPlace=false; break; }
                int irotProp=-1;
                bool hasMirror=false;
                foreach(var a in entry.Assocs) {
                    if(a.PropertyIndex<1||a.PropertyIndex>props.Count)continue;
                    string t=props[a.PropertyIndex-1].Type;
                    if(t=="irot") { if(irotProp>=0) { canInPlace=false; break; } irotProp=a.PropertyIndex; }
                    else if(t=="imir")hasMirror=true;
                }
                if(!canInPlace||irotProp<0) { canInPlace=false; break; }
                // Ensure this irot property is not shared with any non-target item.
                HashSet<uint> users;
                if(propUsers.TryGetValue(irotProp,out users)) {
                    foreach(uint u in users)if(!targetItems.Contains(u)) { canInPlace=false; break; }
                }
                if(!canInPlace)break;
                var pbox=props[irotProp-1];
                if(pbox.Size-pbox.HeaderSize<1) { canInPlace=false; break; }
                byte oldVal=file[pbox.PayloadStart];
                byte newVal=ComputeNextIrot(oldVal,turns,hasMirror);
                byte existing;
                if(inPlaceTargets.TryGetValue(irotProp,out existing)&&existing!=newVal) { canInPlace=false; break; }
                inPlaceTargets[irotProp]=newVal;
            }

            if(canInPlace&&inPlaceTargets.Count>0) {
                byte[] updated=(byte[])file.Clone();
                foreach(var kv in inPlaceTargets) {
                    var pbox=props[kv.Key-1];
                    updated[pbox.PayloadStart]=kv.Value;
                }
                output.Write(updated,0,updated.Length);
                return;
            }

            // Path B: Append new irot box(es) to ipco, update ipma, adjust meta/iprp/ipco sizes and iloc offsets.
            // Safety check: only allow growing meta if no mdat precedes meta with unknown external offset references,
            // and we can cleanly rewrite iloc offsets for items located after metaBox.End.
            var newIrotBoxes=new List<byte[]>();
            var itemToNewProp=new Dictionary<uint,int>();
            int nextPropIndex=props.Count+1;

            foreach(uint itemId in targetItems) {
                IpmaEntry entry;
                if(!itemEntryMap.TryGetValue(itemId,out entry)) {
                    entry=new IpmaEntry {ItemId=itemId};
                    entries.Add(entry);
                    itemEntryMap[itemId]=entry;
                }
                byte oldVal=0;
                bool hasMirror=false;
                int oldIrotIdx=-1;
                for(int i=0;i<entry.Assocs.Count;i++) {
                    int pidx=entry.Assocs[i].PropertyIndex;
                    if(pidx<1||pidx>props.Count)continue;
                    string t=props[pidx-1].Type;
                    if(t=="irot") {
                        oldVal=file[props[pidx-1].PayloadStart];
                        oldIrotIdx=i;
                    } else if(t=="imir")hasMirror=true;
                }
                byte nextVal=ComputeNextIrot(oldVal,turns,hasMirror);
                byte[] irotBox=new byte[]{0,0,0,9,(byte)'i',(byte)'r',(byte)'o',(byte)'t',nextVal};
                newIrotBoxes.Add(irotBox);
                int assignedIndex=nextPropIndex++;
                itemToNewProp[itemId]=assignedIndex;
                if(oldIrotIdx>=0) {
                    entry.Assocs[oldIrotIdx].PropertyIndex=assignedIndex;
                    entry.Assocs[oldIrotIdx].Essential=false;
                } else {
                    entry.Assocs.Add(new IpmaAssoc {Essential=false,PropertyIndex=assignedIndex});
                }
            }

            // Build new ipco
            byte[] newIpco;
            using(var ms=new MemoryStream()) {
                int oldPayloadLen=(int)(ipcoBox.Size-ipcoBox.HeaderSize);
                int newTotalLen=8+oldPayloadLen+newIrotBoxes.Count*9;
                byte[] hdr=new byte[8];
                WriteBE(hdr,0,4,(ulong)newTotalLen);
                Encoding.ASCII.GetBytes("ipco",0,4,hdr,4);
                ms.Write(hdr,0,8);
                ms.Write(file,(int)ipcoBox.PayloadStart,oldPayloadLen);
                foreach(var nb in newIrotBoxes)ms.Write(nb,0,nb.Length);
                newIpco=ms.ToArray();
            }

            // Build new ipma
            bool needLargeProp=nextPropIndex-1>127;
            uint newIpmaFlags=needLargeProp?(ipmaFlags|1u):ipmaFlags;
            byte[] newIpma=BuildIpma(ipmaVersion,newIpmaFlags,entries);

            // Build new iprp
            byte[] newIprp;
            using(var ms=new MemoryStream()) {
                var body=new MemoryStream();
                foreach(var child in iprpChildren) {
                    if(child==ipcoBox)body.Write(newIpco,0,newIpco.Length);
                    else if(child==ipmaBox)body.Write(newIpma,0,newIpma.Length);
                    else body.Write(file,(int)child.Start,(int)child.Size);
                }
                byte[] bodyBytes=body.ToArray();
                byte[] hdr=new byte[8];
                WriteBE(hdr,0,4,(ulong)(8+bodyBytes.Length));
                Encoding.ASCII.GetBytes("iprp",0,4,hdr,4);
                ms.Write(hdr,0,8);
                ms.Write(bodyBytes,0,bodyBytes.Length);
                newIprp=ms.ToArray();
            }

            long metaDelta=newIprp.Length-iprpBox.Size;
            byte[] newIloc=null;
            if(ilocBox!=null&&metaDelta!=0) {
                newIloc=ShiftIloc(file,ilocBox,metaBox.End,metaDelta);
            }
            if(newIloc!=null&&newIloc.Length!=ilocBox.Size)
                throw new NotSupportedException("HEIC iloc 偏移調整超出就地大小限制，已保留原檔。");

            // Check if any moov/trak box exists after meta (e.g., Live Photo / multi-frame video track) that has stco/co64 offsets.
            // If so and metaDelta != 0, reject safely rather than corrupting track offsets.
            if(metaDelta!=0) {
                foreach(var b in topBoxes) {
                    if(b.Type=="moov")
                        throw new NotSupportedException("含影片軌的動態 HEIC 在無現有 irot 時無法安全重定位偏移量，已保留原檔。");
                }
            }

            // Build new meta
            byte[] newMeta;
            using(var ms=new MemoryStream()) {
                var body=new MemoryStream();
                body.Write(file,(int)metaBox.PayloadStart,4); // FullBox version+flags
                foreach(var child in metaBoxes) {
                    if(child==iprpBox)body.Write(newIprp,0,newIprp.Length);
                    else if(child==ilocBox&&newIloc!=null)body.Write(newIloc,0,newIloc.Length);
                    else body.Write(file,(int)child.Start,(int)child.Size);
                }
                byte[] bodyBytes=body.ToArray();
                byte[] hdr=new byte[8];
                WriteBE(hdr,0,4,(ulong)(8+bodyBytes.Length));
                Encoding.ASCII.GetBytes("meta",0,4,hdr,4);
                ms.Write(hdr,0,8);
                ms.Write(bodyBytes,0,bodyBytes.Length);
                newMeta=ms.ToArray();
            }

            foreach(var b in topBoxes) {
                if(b==metaBox)output.Write(newMeta,0,newMeta.Length);
                else output.Write(file,(int)b.Start,(int)b.Size);
            }
        }

        // ISO/IEC 23008-12: irot angle is counter-clockwise (angle * 90 deg CCW).
        // Rotating 90 deg CW decrements irot by 1 (mod 4) when not mirrored, or increments by 1 when mirrored (since imir follows irot).
        static byte ComputeNextIrot(byte oldVal,int cwTurns,bool hasMirror) {
            int angle=oldVal&3;
            int delta=hasMirror?cwTurns:(4-(cwTurns%4))%4;
            int next=(angle+delta)&3;
            return (byte)((oldVal&~3)|next);
        }

        static uint ParsePitm(byte[] file,BoxSpan pitm) {
            int p=(int)pitm.PayloadStart;
            int version=file[p];
            if(version==0)return (uint)ReadBE(file,p+4,2);
            if(version==1)return (uint)ReadBE(file,p+4,4);
            throw new InvalidDataException("不支援的 HEIC pitm 版本。");
        }

        static List<uint> FindThumbnails(byte[] file,BoxSpan iref,uint primaryId) {
            var thumbs=new List<uint>();
            int p=(int)iref.PayloadStart;
            int version=file[p];
            int idSize=version==0?2:4;
            var refs=ParseBoxes(file,iref.PayloadStart+4,iref.End);
            foreach(var r in refs) {
                if(r.Type!="thmb")continue;
                int pos=(int)r.PayloadStart;
                if(pos+idSize+2>r.End)continue;
                uint fromId=(uint)ReadBE(file,pos,idSize);
                int count=(int)ReadBE(file,pos+idSize,2);
                pos+=idSize+2;
                for(int i=0;i<count&&pos+idSize<=r.End;i++) {
                    uint toId=(uint)ReadBE(file,pos,idSize);
                    pos+=idSize;
                    if(toId==primaryId)thumbs.Add(fromId);
                }
            }
            return thumbs;
        }

        static List<IpmaEntry> ParseIpma(byte[] file,BoxSpan ipma,out int version,out uint flags) {
            int p=(int)ipma.PayloadStart;
            version=file[p];
            flags=(uint)ReadBE(file,p+1,3);
            p+=4;
            uint entryCount=(uint)ReadBE(file,p,4);
            p+=4;
            int idSize=version<1?2:4;
            bool largeProp=(flags&1)!=0;
            var list=new List<IpmaEntry>((int)entryCount);
            for(uint i=0;i<entryCount;i++) {
                if(p+idSize+1>ipma.End)throw new InvalidDataException("HEIC ipma 結構不完整。");
                uint itemId=(uint)ReadBE(file,p,idSize);
                p+=idSize;
                int assocCount=file[p++];
                var e=new IpmaEntry {ItemId=itemId};
                for(int j=0;j<assocCount;j++) {
                    if(largeProp) {
                        if(p+2>ipma.End)throw new InvalidDataException("HEIC ipma 關聯不完整。");
                        ushort raw=(ushort)ReadBE(file,p,2);
                        p+=2;
                        e.Assocs.Add(new IpmaAssoc {Essential=(raw&0x8000)!=0,PropertyIndex=raw&0x7FFF});
                    } else {
                        if(p+1>ipma.End)throw new InvalidDataException("HEIC ipma 關聯不完整。");
                        byte raw=file[p++];
                        e.Assocs.Add(new IpmaAssoc {Essential=(raw&0x80)!=0,PropertyIndex=raw&0x7F});
                    }
                }
                list.Add(e);
            }
            return list;
        }

        static byte[] BuildIpma(int version,uint flags,List<IpmaEntry> entries) {
            int idSize=version<1?2:4;
            bool largeProp=(flags&1)!=0;
            using(var body=new MemoryStream()) {
                byte[] vh=new byte[8];
                vh[0]=(byte)version;
                WriteBE(vh,1,3,flags);
                WriteBE(vh,4,4,(ulong)entries.Count);
                body.Write(vh,0,8);
                byte[] buf=new byte[4];
                foreach(var e in entries) {
                    WriteBE(buf,0,idSize,e.ItemId);
                    body.Write(buf,0,idSize);
                    body.WriteByte((byte)e.Assocs.Count);
                    foreach(var a in e.Assocs) {
                        if(largeProp) {
                            ushort v=(ushort)((a.Essential?0x8000:0)|(a.PropertyIndex&0x7FFF));
                            WriteBE(buf,0,2,v);
                            body.Write(buf,0,2);
                        } else {
                            byte v=(byte)((a.Essential?0x80:0)|(a.PropertyIndex&0x7F));
                            body.WriteByte(v);
                        }
                    }
                }
                byte[] bodyBytes=body.ToArray();
                byte[] full=new byte[8+bodyBytes.Length];
                WriteBE(full,0,4,(ulong)full.Length);
                Encoding.ASCII.GetBytes("ipma",0,4,full,4);
                Buffer.BlockCopy(bodyBytes,0,full,8,bodyBytes.Length);
                return full;
            }
        }

        static byte[] ShiftIloc(byte[] file,BoxSpan iloc,long thresholdOffset,long delta) {
            byte[] copy=new byte[iloc.Size];
            Buffer.BlockCopy(file,(int)iloc.Start,copy,0,(int)iloc.Size);
            int p=(int)iloc.HeaderSize;
            int version=copy[p];
            p+=4;
            int offsetSize=(copy[p]>>4)&0xF;
            int lengthSize=copy[p]&0xF;
            int baseOffsetSize=(copy[p+1]>>4)&0xF;
            int indexSize=(version==1||version==2)?(copy[p+1]&0xF):0;
            p+=2;
            uint itemCount=(uint)(version<2?ReadBE(copy,p,2):ReadBE(copy,p,4));
            p+=(version<2?2:4);

            for(uint i=0;i<itemCount;i++) {
                p+=(version<2?2:4); // item_ID
                int constructionMethod=0;
                if(version==1||version==2) {
                    constructionMethod=(int)(ReadBE(copy,p,2)&0xF);
                    p+=2;
                }
                p+=2; // data_reference_index
                int baseOffsetPos=p;
                ulong baseOffset=baseOffsetSize>0?ReadBE(copy,p,baseOffsetSize):0;
                p+=baseOffsetSize;
                int extentCount=(int)ReadBE(copy,p,2);
                p+=2;

                if(constructionMethod==0) {
                    if(baseOffsetSize>0&&(long)baseOffset>=thresholdOffset) {
                        long updated=(long)baseOffset+delta;
                        if(updated<0||(baseOffsetSize==4&&updated>uint.MaxValue))
                            throw new NotSupportedException("HEIC iloc base_offset 調整溢位。");
                        WriteBE(copy,baseOffsetPos,baseOffsetSize,(ulong)updated);
                    } else if(baseOffset==0&&offsetSize>0) {
                        int ep=p;
                        for(int e=0;e<extentCount;e++) {
                            ep+=indexSize;
                            ulong extOff=ReadBE(copy,ep,offsetSize);
                            if((long)extOff>=thresholdOffset) {
                                long updated=(long)extOff+delta;
                                if(updated<0||(offsetSize==4&&updated>uint.MaxValue))
                                    throw new NotSupportedException("HEIC iloc extent_offset 調整溢位。");
                                WriteBE(copy,ep,offsetSize,(ulong)updated);
                            }
                            ep+=offsetSize+lengthSize;
                        }
                    }
                }
                p+=extentCount*(indexSize+offsetSize+lengthSize);
            }
            return copy;
        }
    }
}
