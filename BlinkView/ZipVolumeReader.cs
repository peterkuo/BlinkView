using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace BlinkView {
    // Optional fast path for a single physical ZIP. SharpCompress still decides
    // which members to expose. Never use an offset without matching its central
    // name, size and CRC and checking the corresponding local header.
    internal sealed class ZipVolumeReader {
        sealed class Member {
            internal long Local,Limit,Size,Packed,NameOffset;
            internal int Flags,Method,NameLength;
            internal uint Crc;
            internal bool Wide;
        }
        readonly Dictionary<string,Member> members=new Dictionary<string,Member>(StringComparer.Ordinal);
        readonly long fileLength;
        static readonly Encoding Utf8=new UTF8Encoding(false,true);
        const uint Descriptor=0x08074b50;
        ZipVolumeReader(long length) {fileLength=length;}

        static int U16(byte[] b,int i) {return BitConverter.ToUInt16(b,i);}
        static uint U32(byte[] b,int i) {return BitConverter.ToUInt32(b,i);}
        static long U64(byte[] b,int i) {
            long n=BitConverter.ToInt64(b,i);
            if(n<0)throw new InvalidDataException();
            return n;
        }
        static void Read(Stream file,byte[] buffer,int count) {
            int offset=0;
            while(offset<count) {
                int n=file.Read(buffer,offset,count-offset);
                if(n<=0)throw new EndOfStreamException();
                offset+=n;
            }
        }
        static byte[] At(Stream file,long offset,int count) {
            if(file.Position!=offset)file.Position=offset;
            var bytes=new byte[count];
            Read(file,bytes,count);
            return bytes;
        }
        static bool CannotIndex(Exception ex) {
            return ex is IOException || ex is InvalidDataException || ex is NotSupportedException ||
                   ex is ArgumentException || ex is OverflowException || ex is ObjectDisposedException;
        }

        internal static ZipVolumeReader TryOpen(Stream file,CancellationToken token) {
            token.ThrowIfCancellationRequested();
            if(file==null)return null;
            try {
                lock(file) {
                    if(!file.CanRead || !file.CanSeek)return null;
                    long save=file.Position;
                    try {
                        var index=new ZipVolumeReader(file.Length);
                        return index.Index(file,token)?index:null;
                    } finally {file.Position=save;}
                }
            } catch(Exception ex) {
                token.ThrowIfCancellationRequested();
                if(!CannotIndex(ex))throw;
                return null;
            }
        }

        bool Index(Stream file,CancellationToken token) {
            if(fileLength<22)return false;
            int length=(int)Math.Min(22+UInt16.MaxValue,fileLength);
            byte[] end=At(file,fileLength-length,length);
            int p=length-22;
            while(p>=0 && (U32(end,p)!=0x06054b50 || U16(end,p+20)!=length-p-22))p--;
            if(p<0)return false;
            token.ThrowIfCancellationRequested();
            long limit=fileLength-length+p;
            long disk=U16(end,p+4),startDisk=U16(end,p+6),onDisk=U16(end,p+8),count=U16(end,p+10);
            long bytes=U32(end,p+12),start=U32(end,p+16);
            // A ZIP64 end record is legal even for a small archive. Cross-check
            // every populated classic field instead of assuming all are sentinels.
            if(limit>=20) {
                byte[] locator=At(file,limit-20,20);
                if(U32(locator,0)==0x07064b50) {
                    long record=U64(locator,8);
                    if(U32(locator,4)!=0 || U32(locator,16)!=1 || record>limit-20-56)return false;
                    byte[] z=At(file,record,56);
                    if(U32(z,0)!=0x06064b50 || U64(z,4)!=limit-20-record-12 ||
                        U32(z,16)!=0 || U32(z,20)!=0 || U64(z,24)!=U64(z,32))return false;
                    if((disk!=0 && disk!=UInt16.MaxValue) || (startDisk!=0 && startDisk!=UInt16.MaxValue) ||
                        (onDisk!=UInt16.MaxValue && onDisk!=U64(z,24)) || (count!=UInt16.MaxValue && count!=U64(z,32)) ||
                        (bytes!=UInt32.MaxValue && bytes!=U64(z,40)) || (start!=UInt32.MaxValue && start!=U64(z,48)))return false;
                    count=onDisk=U64(z,32);bytes=U64(z,40);start=U64(z,48);
                    disk=startDisk=0;limit=record;
                }
            }
            if(disk!=0 || startDisk!=0 || onDisk!=count || count>ArchiveSource.MaxEntries ||
                start>limit || bytes!=limit-start || count>bytes/46)return false;

            var ordered=new List<Member>((int)count);
            var header=new byte[46];
            file.Position=start;
            for(int i=0;i<count;i++) {
                token.ThrowIfCancellationRequested();
                if(limit-file.Position<46)return false;
                Read(file,header,46);
                if(U32(header,0)!=0x02014b50)return false;
                var m=new Member {
                    Flags=U16(header,8),Method=U16(header,10),Crc=U32(header,16),
                    Packed=U32(header,20),Size=U32(header,24),Local=U32(header,42),
                    NameLength=U16(header,28),NameOffset=file.Position
                };
                int extraLength=U16(header,30),comment=U16(header,32);
                if(m.NameLength==0 || m.NameLength+extraLength+comment>limit-file.Position)return false;
                byte[] name=At(file,m.NameOffset,m.NameLength);
                byte[] extra=At(file,file.Position,extraLength);
                if(comment!=0)file.Position+=comment;
                string unicode;
                if(!Extras(extra,name,m,U16(header,34),out unicode))return false;
                if(m.Local>start-30 || m.Packed>start-m.Local-30 || (m.Method==0 && m.Packed!=m.Size))return false;
                ordered.Add(m);

                // Match SharpCompress's default Framework reader: system code
                // page unless bit 11 or the Info-ZIP Unicode path is present.
                string key=(unicode??((m.Flags&0x800)!=0?Utf8:Encoding.Default).GetString(name)).Replace('\\','/');
                uint attributes=U32(header,38);
                if(key.EndsWith("/",StringComparison.Ordinal))continue;
                if(!Safe(key) || members.ContainsKey(key))return false;
                // Keep unsupported names in the map to detect ambiguity.
                if((attributes&16)!=0 || (attributes&0xf0000000u)==0xa0000000u)m.Method=-1;
                members.Add(key,m);
            }
            if(file.Position!=limit)return false;
            ordered.Sort((a,b)=>a.Local.CompareTo(b.Local));
            long next=start;
            for(int i=ordered.Count-1;i>=0;i--) {
                token.ThrowIfCancellationRequested();
                Member m=ordered[i];
                m.Limit=next;
                // Leave room for at least the local header and any descriptor.
                long available=next-m.Local-30-m.NameLength-((m.Flags&8)!=0?12:0);
                if(m.Packed>available)return false;
                next=m.Local;
            }
            return true;
        }

        static bool Safe(string name) {
            if(name.Length==0 || name.Length>2048)return false;
            foreach(string part in name.Split('/')) {
                if(part.Length==0 || part=="." || part==".." || (part.Length>=2 && part[1]==':'))return false;
                foreach(char c in part)if(c<32)return false;
            }
            return true;
        }
        static uint NameCrc(byte[] bytes) {
            uint crc=UInt32.MaxValue;
            foreach(byte b in bytes) {
                crc^=b;
                for(int i=0;i<8;i++)crc=(crc>>1)^((crc&1)!=0?0xedb88320u:0u);
            }
            return ~crc;
        }

        // ZIP64 supplies only fields whose ordinary counterparts overflowed,
        // in the order uncompressed, compressed, local offset, disk number.
        static bool Extras(byte[] data,byte[] name,Member m,int disk,out string unicode) {
            unicode=null;
            bool seen=false;
            m.Wide=m.Size==UInt32.MaxValue || m.Packed==UInt32.MaxValue;
            for(int pos=0;pos<data.Length;) {
                if(data.Length-pos<4)return false;
                int tag=U16(data,pos),n=U16(data,pos+2);
                pos+=4;
                if(n>data.Length-pos)return false;
                if(tag==1) {
                    if(seen)return false;
                    seen=true;
                    int p=pos,end=pos+n;
                    if(m.Size==UInt32.MaxValue) {
                        if(end-p<8)return false;
                        m.Size=U64(data,p);p+=8;
                    }
                    if(m.Packed==UInt32.MaxValue) {
                        if(end-p<8)return false;
                        m.Packed=U64(data,p);p+=8;
                    }
                    if(m.Local==UInt32.MaxValue) {
                        if(end-p<8)return false;
                        m.Local=U64(data,p);p+=8;
                    }
                    if(disk==UInt16.MaxValue) {
                        if(end-p<4 || U32(data,p)!=0)return false;
                        disk=0;
                    }
                } else if(tag==0x7075) {
                    if(unicode!=null || n<=5 || data[pos]!=1 || U32(data,pos+1)!=NameCrc(name))return false;
                    unicode=Utf8.GetString(data,pos+5,n-5);
                }
                pos+=n;
            }
            return disk==0 && (seen || (!m.Wide && m.Local!=UInt32.MaxValue));
        }

        Member Find(string entryName,long size,uint crc) {
            Member m;
            if(entryName==null || !members.TryGetValue(entryName.Replace('\\','/'),out m) ||
                m.Size!=size || m.Crc!=crc || (m.Flags&~0x080e)!=0 ||
                (m.Method!=0 && m.Method!=8))return null;
            return m;
        }
        internal bool CanOpen(string entryName,long size,uint crc) {
            return Find(entryName,size,crc)!=null;
        }
        internal bool IsStored(string entryName,long size,uint crc) {
            var m=Find(entryName,size,crc);
            return m!=null && m.Method==0;
        }
        internal Stream Open(Stream file,string entryName,long size,uint crc,out bool stored) {
            stored=false;
            Member m=Find(entryName,size,crc);
            if(m==null || file==null)return null;
            try {
                lock(file) {
                    if(!file.CanRead || !file.CanSeek || file.Length!=fileLength)return null;
                    long save=file.Position;
                    try {
                        long start=Payload(file,m,entryName.Replace('\\','/'));
                        if(start<0)return null;
                        stored=m.Method==0;
                        return new BookRangeStream(file,start,m.Packed);
                    } finally {file.Position=save;}
                }
            } catch(Exception ex) {
                if(!CannotIndex(ex))throw;
                stored=false;
                return null;
            }
        }
        static long Payload(Stream file,Member m,string entryName) {
            byte[] name=At(file,m.NameOffset,m.NameLength);
            byte[] local=At(file,m.Local,30);
            if(U32(local,0)!=0x04034b50 || U16(local,6)!=m.Flags || U16(local,8)!=m.Method ||
                U16(local,26)!=name.Length)return -1;
            int extraLength=U16(local,28);
            if(name.Length+extraLength>m.Limit-file.Position-m.Packed)return -1;
            byte[] localName=At(file,file.Position,name.Length);
            for(int i=0;i<name.Length;i++)if(name[i]!=localName[i])return -1;
            byte[] extra=At(file,file.Position,extraLength);
            var declared=new Member {Packed=U32(local,18),Size=U32(local,22),Crc=U32(local,14)};
            string unicode;
            if(!Extras(extra,name,declared,0,out unicode) ||
                (unicode!=null && unicode.Replace('\\','/')!=entryName))return -1;
            long start=file.Position;
            bool descriptor=(m.Flags&8)!=0;
            if((declared.Size!=m.Size && (!descriptor || declared.Size!=0)) ||
               (declared.Packed!=m.Packed && (!descriptor || declared.Packed!=0)) ||
               (declared.Crc!=m.Crc && (!descriptor || declared.Crc!=0)))return -1;
            if(descriptor) {
                long offset=start+m.Packed;
                bool wide=declared.Wide || m.Wide;
                int length=wide?20:12;
                if(m.Limit-offset<length)return -1;
                byte[] d=At(file,offset,(int)Math.Min(length+4,m.Limit-offset));
                if(!Match(d,0,wide,m) && !(d.Length>=length+4 && U32(d,0)==Descriptor && Match(d,4,wide,m)))return -1;
            }
            return start;
        }
        static bool Match(byte[] data,int p,bool wide,Member m) {
            if(U32(data,p)!=m.Crc)return false;
            return wide?(U64(data,p+4)==m.Packed && U64(data,p+12)==m.Size):
                        (U32(data,p+4)==m.Packed && U32(data,p+8)==m.Size);
        }
    }
}
