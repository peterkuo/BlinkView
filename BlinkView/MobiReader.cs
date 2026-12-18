using System;
using System.IO;
using System.Text;
using System.Threading;

namespace BlinkView {
    internal sealed class MobiUnsupportedException : NotSupportedException {
        internal readonly bool Encrypted;
        internal MobiUnsupportedException(bool encrypted) { Encrypted=encrypted; }
    }

    // A dual-format book places the
    // compatible MOBI stream first and shares its image records with KF8.
    internal sealed partial class MobiReader {
        // Bounds on markup and EXTH metadata only. Images remain on disk.
        const int MaxMarkup=64*1024*1024,MaxMetadata=2*1024*1024;
        readonly long[] offsets;
        int first;
        internal int Boundary {get;private set;}
        internal bool IsComic {get;private set;}
        internal bool? RightToLeft {get;private set;}
        internal string Html {get;private set;}
        internal int Version {get;private set;}
        internal int Cover {get;private set;}
        internal int ImageCount {get;private set;}
        internal int TextRecordCount {get;private set;}
        internal long FileLength {get;private set;}

        internal long Offset(int recindex) {
            return recindex>0 && recindex<=ImageCount ? offsets[first+recindex-1] : -1;
        }
        internal long Size(int recindex) {
            return recindex>0 && recindex<=ImageCount ? offsets[first+recindex]-offsets[first+recindex-1] : -1;
        }

        static int U16(byte[] b,int p) {return b[p]*256+b[p+1];}
        static long U32(byte[] b,int p) {return (long)U16(b,p)*65536+U16(b,p+2);}
        static bool Tag(byte[] b,int p,string name) {
            for(int i=0;i<name.Length;i++)if(b[p+i]!=name[i])return false;
            return true;
        }
        static void Read(Stream file,long offset,byte[] data,int count,CancellationToken token) {
            token.ThrowIfCancellationRequested();
            if(file.Position!=offset)file.Position=offset;
            int at=0;
            while(at<count) {
                token.ThrowIfCancellationRequested();
                int n=file.Read(data,at,Math.Min(count-at,65536));
                if(n<=0)throw new InvalidDataException();
                at+=n;
            }
        }

        internal static MobiReader Open(Stream file,CancellationToken token) {
            token.ThrowIfCancellationRequested();
            if(file==null || !file.CanRead || !file.CanSeek)throw new InvalidDataException();
            long position=file.Position;
            try {return new MobiReader(file,token);}
            finally {file.Position=position;}
        }

        MobiReader(Stream file,CancellationToken token) {
            FileLength=file.Length;
            byte[] pdb=new byte[78];
            Read(file,0,pdb,pdb.Length,token);
            int count=U16(pdb,76);
            // BOOKMOBI is a record database, with one inline directory.
            if(!Tag(pdb,60,"BOOKMOBI") || (U16(pdb,32)&1)!=0 || U32(pdb,72)!=0 ||
                count==0 || 78+8*count>FileLength)throw new InvalidDataException();
            byte[] table=new byte[count*8];
            Read(file,78,table,table.Length,token);
            offsets=new long[count+1];
            offsets[count]=FileLength;
            for(int i=0;i<count;i++) {
                long pos=U32(table,i*8);
                if(pos<78+table.Length || pos>=FileLength || (i>0 && pos<=offsets[i-1]))
                    throw new InvalidDataException();
                offsets[i]=pos;
            }

            long headerBytes=offsets[1]-offsets[0];
            if(headerBytes<112)throw new InvalidDataException();
            byte[] h=new byte[(int)Math.Min(headerBytes,244)];
            Read(file,offsets[0],h,h.Length,token);
            long end=16+U32(h,20);
            if(!Tag(h,16,"MOBI") || end<112 || end>headerBytes)throw new InvalidDataException();
            if(U16(h,12)!=0 || (end>=180 && U32(h,168)!=UInt32.MaxValue &&
                U32(h,172)!=0 && U32(h,172)!=UInt32.MaxValue))throw new MobiUnsupportedException(true);
            long version=U32(h,36);
            if(version==0 || version>8)throw new MobiUnsupportedException(false);
            Version=(int)version;
            TextRecordCount=U16(h,8);
            long nonText=U32(h,80);
            if(TextRecordCount>=count || (nonText!=0 && nonText<=TextRecordCount))throw new InvalidDataException();
            long cover=UInt32.MaxValue,resources=0,boundary=0;
            if(end>=132 && (U32(h,128)&64)!=0)
                ReadExth(file,offsets[0]+end,headerBytes-end,token,out cover,out resources,out boundary);
            long image=U32(h,108);
            if(image!=0 && image!=UInt32.MaxValue) {
                if(image<=TextRecordCount || image>count)throw new InvalidDataException();
                first=(int)image;
                long limit=count;
                if(resources>0)limit=Math.Min(limit,image+resources);
                if(boundary>image && boundary<=count)limit=Math.Min(limit,boundary-1);
                if(end>=196) {
                    // MOBI6 has an inclusive last-content field. KF8 uses the
                    // same four bytes for the following flow descriptor record.
                    long stop=Version==8 ? U32(h,192) : U16(h,194)+1;
                    if(stop>image)limit=Math.Min(limit,stop);
                }
                for(int p=200;p<=208 && end>=p+4;p+=8) {
                    long index=U32(h,p);
                    if(index>=image)limit=Math.Min(limit,index);
                }
                // Older files can omit all content bounds except their terminal record.
                if(limit==count && limit>image && offsets[count]-offsets[count-1]==4) {
                    var tail=new byte[4];
                    Read(file,offsets[count-1],tail,4,token);
                    if(U32(tail,0)==0xe98e0d0a)limit--;
                }
                ImageCount=(int)(limit-image);
                if(cover<ImageCount)Cover=(int)cover+1;
            }

            if(boundary>TextRecordCount+1 && boundary<count && (image==0 || image==UInt32.MaxValue || boundary>image))
                Boundary=(int)boundary;
            Html=DecodeText(file,0,h,token);
        }

        string DecodeText(Stream file,int origin,byte[] h,CancellationToken token) {
            int compression=U16(h,0),records=U16(h,8),blockSize=U16(h,10);
            long length=U32(h,4),end=16+U32(h,20);
            bool kf8=U32(h,36)==8;
            if(compression!=1 && compression!=2 && !(kf8 && compression==17480))throw new MobiUnsupportedException(false);
            long codePage=U32(h,28);
            if(codePage!=65001 && codePage!=1252)throw new MobiUnsupportedException(false);
            if(origin+records>=offsets.Length-1 || (records>0 && blockSize==0))throw new InvalidDataException();

            // Some KF8 producers put just the HTML byte count in PalmDOC.
            // FDST describes the complete stream, including appended CSS.
            if(kf8 && end>=196)
                length=ReadFlows(file,origin,records,U32(h,192),length,token);
            if(length>MaxMarkup || length>(long)blockSize*records)throw new InvalidDataException();
            long minSource=compression==1?length:compression==2?(length+4)/5:0;
            if(offsets[origin+records+1]-offsets[origin+1]<minSource)throw new InvalidDataException();
            var huff=compression==17480 ? new Huff(this,file,origin,records,h,token):null;
            int flags=U32(h,36)>=5 && end>=244 ? U16(h,242) : 0;
            var text=new byte[(int)length];
            var block=new byte[blockSize*(huff==null?2:4)+64];
            int at=0;
            for(int i=origin+1;i<=origin+records;i++) {
                int n=Body(file,offsets[i],offsets[i+1],block,flags,token);
                int stop=Math.Min(at+blockSize,text.Length);
                if(compression==1) {
                    if(n>stop-at)throw new InvalidDataException();
                    Buffer.BlockCopy(block,0,text,at,n);
                    at+=n;
                } else if(huff!=null)at=huff.Decode(block,0,n,text,at,stop,0);
                else at=Expand(block,n,text,at,stop);
            }
            if(at!=length)throw new InvalidDataException();
            token.ThrowIfCancellationRequested();
            if(flowEnds!=null) {
                at=flowEnds[0];
                if(flowEnds.Length>1)flowBytes=text;
            }
            try {
                codec=Encoding.GetEncoding((int)codePage,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
                return codec.GetString(text,0,at);
            } catch(DecoderFallbackException ex) {throw new InvalidDataException("Invalid MOBI text.",ex);}
        }

        void ReadExth(Stream file,long start,long remaining,CancellationToken token,
            out long cover,out long resources,out long boundary) {
            cover=UInt32.MaxValue;resources=boundary=0;
            if(remaining<12)throw new InvalidDataException();
            var header=new byte[12];
            Read(file,start,header,12,token);
            long length=U32(header,4),count=U32(header,8);
            if(!Tag(header,0,"EXTH") || length<12 || length>remaining || length>MaxMetadata ||
                count>(length-12)/8)throw new InvalidDataException();
            var fields=new byte[(int)length-12];
            Read(file,start+12,fields,fields.Length,token);
            int p=0;
            for(int i=0;i<count;i++) {
                token.ThrowIfCancellationRequested();
                if(fields.Length-p<8)throw new InvalidDataException();
                long tag=U32(fields,p),size=U32(fields,p+4);
                if(size<8 || size>fields.Length-p)throw new InvalidDataException();
                if(size==12) {
                    if(tag==201)cover=U32(fields,p+8);
                    if(tag==125)resources=U32(fields,p+8);
                    if(tag==121)boundary=U32(fields,p+8);
                }
                if(tag==123 && size==13 && Tag(fields,p+8,"comic"))IsComic=true;
                if(tag==527 && size==11) {
                    if(Tag(fields,p+8,"rtl"))RightToLeft=true;
                    if(Tag(fields,p+8,"ltr"))RightToLeft=false;
                }
                p+=(int)size;
            }
        }

        // Strip indexing trailers from the back. Each length includes its
        // own backward variable integer. UTF-8 overlap is separate and will
        // be present again at the start of the next record.
        static int Body(Stream file,long start,long end,byte[] block,int flags,CancellationToken token) {
            long length=end-start;
            bool loaded=length<=block.Length;
            if(loaded)Read(file,start,block,(int)length,token);
            for(int bits=flags>>1;bits!=0;bits>>=1) {
                if((bits&1)==0)continue;
                int p=loaded?(int)length:(int)Math.Min(length,4);
                if(!loaded)Read(file,start+length-p,block,p,token);
                int size=0,n=0;
                for(;;) {
                    if(n==4 || p==0)throw new InvalidDataException();
                    int b=block[--p];
                    size|=(b&127)<<(7*n++);
                    if((b&128)!=0)break;
                }
                if(size<n || size>length)throw new InvalidDataException();
                length-=size;
            }
            if((flags&1)!=0) {
                if(length==0)throw new InvalidDataException();
                if(!loaded)Read(file,start+length-1,block,1,token);
                length-=1+(block[loaded?(int)length-1:0]&3);
            }
            // PalmDOC can consume two bytes per literal, HUFF up to 32 bits per symbol.
            if(length<0 || length>block.Length)throw new InvalidDataException();
            if(!loaded)Read(file,start,block,(int)length,token);
            return (int)length;
        }

        static int Expand(byte[] block,int n,byte[] text,int start,int stop) {
            int write=start;
            for(int p=0;p<n;) {
                int c=block[p++];
                if(c>0 && c<=8) {
                    if(c>n-p || c>stop-write)throw new InvalidDataException();
                    Buffer.BlockCopy(block,p,text,write,c);
                    write+=c;p+=c;
                } else if(c<128) {
                    if(write==stop)throw new InvalidDataException();
                    text[write++]=(byte)c;
                } else if(c<192) {
                    if(p==n)throw new InvalidDataException();
                    int pair=((c&63)<<8)|block[p++];
                    int distance=pair>>3,run=3+(pair&7);
                    if(distance==0 || distance>write-start || run>stop-write)throw new InvalidDataException();
                    // Short back-references can overlap the destination.
                    for(int i=0;i<run;i++,write++)text[write]=text[write-distance];
                } else {
                    if(stop-write<2)throw new InvalidDataException();
                    text[write++]=32;
                    text[write++]=(byte)(c^128);
                }
            }
            return write;
        }
    }
}
