using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;

namespace BlinkView {
    internal static class ZipVolumeChecks {
        const long Gap=1L<<32;
        const string Name="中文.cbz";

        // Simulate a 4 GiB prefix and (for Store) 4 GiB of zero bytes
        // before "Book". No large allocations, files or sequential reads.
        sealed class Sparse : MemoryStream {
            readonly byte[] data;
            readonly int payload;
            readonly long hole;
            internal long ReadBytes;
            internal Sparse(byte[] bytes,int offset,bool stored) {
                data=bytes;payload=offset;hole=stored?Gap:0;
            }
            public override long Length {get{return Gap+hole+data.Length;}}
            public override long Position {get;set;}
            public override long Seek(long offset,SeekOrigin origin) {
                return Position=offset+(origin==SeekOrigin.Begin?0:origin==SeekOrigin.End?Length:Position);
            }
            public override int Read(byte[] buffer,int offset,int count) {
                int n=(int)Math.Min(count,Length-Position);
                ReadBytes+=n;
                for(int i=0;i<n;i++,Position++) {
                    long p=Position-Gap;
                    buffer[offset+i]=p<0 || (p>=payload && p<payload+hole)?(byte)0:data[p<payload?p:p-hole];
                }
                return n;
            }
        }

        static byte[] Fixture(bool store,bool signature,uint crc,out int payload,out int descriptor) {
            byte[] name=Encoding.UTF8.GetBytes(Name),bytes=Encoding.ASCII.GetBytes("Book");
            long size=store?Gap+4:4;
            if(!store)using(var packed=new MemoryStream()) {
                using(var d=new DeflateStream(packed,CompressionMode.Compress,true))d.Write(bytes,0,4);
                bytes=packed.ToArray();
            }
            long packedSize=store?size:bytes.Length;
            using(var file=new MemoryStream())
            using(var w=new BinaryWriter(file)) {
                ushort method=(ushort)(store?0:8);
                w.Write(0x04034b50);w.Write((ushort)45);w.Write((ushort)0x808);w.Write(method);w.Write(0);
                w.Write(0);w.Write(-1);w.Write(-1);w.Write((ushort)name.Length);w.Write((ushort)20);w.Write(name);
                w.Write((ushort)1);w.Write((ushort)16);w.Write(0L);w.Write(0L);
                payload=(int)file.Position;
                w.Write(bytes);
                descriptor=(int)file.Position;
                if(signature)w.Write(0x08074b50);
                w.Write(crc);w.Write(packedSize);w.Write(size);
                long directory=file.Position+Gap+(store?Gap:0);
                w.Write(0x02014b50);w.Write((ushort)45);w.Write((ushort)45);w.Write((ushort)0x808);w.Write(method);w.Write(0);
                w.Write(crc);w.Write(-1);w.Write(-1);w.Write((ushort)name.Length);w.Write((ushort)28);
                w.Write(0);w.Write((ushort)0);w.Write(0);w.Write(-1);w.Write(name);
                w.Write((ushort)1);w.Write((ushort)24);w.Write(size);w.Write(packedSize);w.Write(Gap);
                long end=file.Position+Gap+(store?Gap:0);
                w.Write(0x06064b50);w.Write(44L);w.Write((ushort)45);w.Write((ushort)45);w.Write(0);w.Write(0);
                w.Write(1L);w.Write(1L);w.Write(end-directory);w.Write(directory);
                w.Write(0x07064b50);w.Write(0);w.Write(end);w.Write(1);
                w.Write(0x06054b50);w.Write(0);w.Write((ushort)1);w.Write((ushort)1);
                w.Write((int)(end-directory));w.Write(-1);w.Write((ushort)0);
                return file.ToArray();
            }
        }

        internal static int Run() {
            int count=0;
            Action<bool,string> check=(ok,label)=>{if(!ok)throw new InvalidDataException("ZIP64 "+label);count++;};
            foreach(bool store in new[]{true,false}) {
                // CRC32 for 2^32 zeros followed by "Book", or "Book" alone.
                uint crc=store?0x8cb1240eu:0x6bd70c0fu;
                long size=store?Gap+4:4;
                int start,desc;
                var data=Fixture(store,store,crc,out start,out desc);
                using(var file=new Sparse(data,start,store)) {
                    var index=ZipVolumeReader.TryOpen(file,CancellationToken.None);
                    check(index!=null && index.IsStored(Name,size,crc)==store,"index");
                    bool stored;
                    check(index.Open(file,Name,size,crc+1,out stored)==null,"CRC mismatch");
                    using(var segment=index.Open(file,Name,size,crc,out stored)) {
                        check(segment!=null && stored==store && segment.CanSeek,"descriptor");
                        if(store)segment.Seek(-4,SeekOrigin.End);
                        using(var input=store?segment:new DeflateStream(segment,CompressionMode.Decompress,true))
                        using(var reader=new StreamReader(input))
                            check(reader.ReadToEnd()=="Book","bounded read");
                    }
                    check(file.CanRead && file.ReadBytes<70000,"partial I/O and lifetime");
                    bool cancelled=false;
                    try {ZipVolumeReader.TryOpen(file,new CancellationToken(true));}
                    catch(OperationCanceledException) {cancelled=true;}
                    check(cancelled,"cancellation");
                    data[desc]^=1;
                    check(index.Open(file,Name,size,crc,out stored)==null,"invalid descriptor");
                    data[data.Length-6]=0;
                    check(ZipVolumeReader.TryOpen(file,CancellationToken.None)==null,"directory offset");
                }
            }
            return count;
        }
    }
}
