using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BlinkView {
    static class TiffChecks {
        static readonly CancellationToken None=CancellationToken.None;
        static void Require(bool ok,string label) {
            if(!ok)throw new Exception("TIFF check failed: "+label);
        }
        static void Expect<T>(Action action,string label) where T:Exception {
            try {action();}
            catch(T) {return;}
            throw new Exception("TIFF check failed: "+label);
        }
        static byte[] Pixels(BitmapSource src) {
            var image=new FormatConvertedBitmap(src,PixelFormats.Bgra32,null,0);
            int stride=checked(src.PixelWidth*4);
            var data=new byte[checked(stride*src.PixelHeight)];
            image.CopyPixels(data,stride,0);
            return data;
        }
        static void CheckSample(string path) {
            var book=TiffBook.TryOpen(path,None);
            Require(book!=null&&book.Count==3,path+" page count");
            using(var stream=File.OpenRead(path)) {
                var decoder=new TiffBitmapDecoder(stream,BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.None);
                Require(decoder.Frames.Count==book.Count,path+" WIC page count");
                for(int i=0;i<book.Count;i++) {
                    var actual=book.Frame(i,0,None);
                    var expected=decoder.Frames[i];
                    Require(actual.Bitmap!=null&&actual.Width==expected.PixelWidth&&actual.Height==expected.PixelHeight&&
                        Pixels(actual.Bitmap).SequenceEqual(Pixels(expected)),path+" page "+(i+1)+" WIC parity");
                }
            }
            Console.WriteLine("OK {0} {1} TIFF pages match WIC",Path.GetFileName(path),book.Count);
        }
        // B/G encode the source coordinates and R identifies the original IFD.
        static BitmapSource Make(int w,int h,int tint) {
            var pixels=new byte[4*w*h];
            for(int i=0;i<w*h;i++) {
                pixels[4*i]=(byte)(i%w);
                pixels[4*i+1]=(byte)(i/w);
                pixels[4*i+2]=(byte)tint;
                pixels[4*i+3]=255;
            }
            var bmp=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,pixels,w*4);
            bmp.Freeze();
            return bmp;
        }
        static int NextLink(byte[] data,int at) {
            return at+2+12*BitConverter.ToUInt16(data,at);
        }
        static int TagValue(byte[] data,int at,int tag) {
            int end=NextLink(data,at);
            for(int i=at+2;i<end;i+=12)
                if(BitConverter.ToUInt16(data,i)==tag)return i+8;
            throw new Exception("Missing generated TIFF tag "+tag);
        }
        static void WriteLittleEndian(string path,int pages) {
            var encoder=new TiffBitmapEncoder {Compression=TiffCompressOption.Zip};
            for(int i=0;i<pages;i++) {
                var src=i==9?Make(13,9201,19):Make(80,48,10+i);
                var meta=new BitmapMetadata("tiff");
                meta.SetQuery("/ifd/{ushort=274}",(ushort)(i%8+1));
                if(i==8)meta.SetQuery("/ifd/{ushort=254}",(uint)1);
                var profile=i==0?new ReadOnlyCollection<ColorContext>(new[]{new ColorContext(PixelFormats.Bgra32)}):null;
                encoder.Frames.Add(BitmapFrame.Create(src,null,meta,profile));
            }
            using(var stream=File.Create(path))encoder.Save(stream);
            if(pages<9)return;
            // WIC can reset NewSubfileType when writing. Mark IFD 9 as a thumbnail.
            var data=File.ReadAllBytes(path);
            int at=BitConverter.ToInt32(data,4);
            for(int i=0;i<8;i++)at=BitConverter.ToInt32(data,NextLink(data,at));
            data[TagValue(data,at,254)]=1;
            File.WriteAllBytes(path,data);
        }
        static void Put(byte[] data,int at,int n,int size) {
            for(;size>0;n>>=8)data[at+--size]=(byte)n;
        }
        // A second writer independent of WIC, two uncompressed 3x2 grayscale pages.
        static void WriteBigEndian(string path) {
            int[] tags={256,257,258,259,262,273,277,278,279};
            int bytes=6+12*tags.Length;
            var data=new byte[8+2*bytes+12];
            data[0]=data[1]=77;
            Put(data,2,42,2);
            Put(data,4,8,4);
            for(int page=0;page<2;page++) {
                int at=8+bytes*page,strip=8+bytes*2+page*6;
                int[] values={3,2,8,1,1,strip,1,2,6};
                Put(data,at,tags.Length,2);
                for(int i=0;i<tags.Length;i++) {
                    int off=at+2+i*12;
                    Put(data,off,tags[i],2);
                    Put(data,off+2,i==5?4:3,2);
                    Put(data,off+4,1,4);
                    Put(data,off+8,values[i],i==5?4:2);
                }
                if(page==0)Put(data,at+bytes-4,at+bytes,4);
                for(int p=0;p<6;p++)data[strip+p]=(byte)(page*100+p);
            }
            File.WriteAllBytes(path,data);
        }
        static void CheckFrames(TiffBook book) {
            int[] x0={0,79,79,0,0,0,79,79};
            int[] y0={0,0,47,47,0,47,47,0};
            for(int i=0;i<8;i++) {
                var frame=book.Frame(i,0,None);
                var size=book.Size(i,None);
                Require(frame.Bitmap!=null&&frame.Bitmap.IsFrozen&&frame.Slices==null,"frozen frame");
                Require(frame.Width==(i>=4?48:80)&&frame.Height==(i>=4?80:48)&&
                    size.Width==frame.Width&&size.Height==frame.Height,"oriented size");
                var rgb=Pixels(frame.Bitmap);
                Require(rgb[0]==x0[i]&&rgb[1]==y0[i]&&rgb[2]==10+i&&frame.Orientation==i+1,"orientation "+(i+1));
                var small=book.Frame(i,20,None);
                Require(small.Bitmap.PixelWidth==frame.Width/4&&small.Bitmap.PixelHeight==frame.Height/4,"preview size");
                using(var exported=new MemoryStream()) {
                    book.WritePng(i,exported,None);
                    exported.Position=0;
                    var png=BitmapFrame.Create(exported,BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.OnLoad);
                    if(i==0)Require(frame.SourceProfile!=null&&png.ColorContexts!=null&&png.ColorContexts.Count>0,"ICC export");
                    Require(rgb.SequenceEqual(Pixels(png)),"PNG pixels");
                }
            }
            var tall=book.Frame(8,0,None);
            Require(tall.Slices!=null&&tall.Slices.Length>1&&tall.Slices.All(s=>s.IsFrozen)&&
                tall.Slices.Sum(s=>s.PixelHeight)==9201,"tall slices");
            using(var output=new MemoryStream()) {
                book.WritePng(8,output,None);
                output.Position=0;
                var saved=BitmapFrame.Create(output);
                Require(saved.PixelHeight==tall.Height&&Pixels(saved).SequenceEqual(tall.Slices.SelectMany(Pixels)),"all PNG rows");
            }
        }
        static void CheckGenerated(string path) {
            WriteBigEndian(path);
            var mm=TiffBook.TryOpen(path,None);
            Require(mm!=null&&mm.Count==2&&Pixels(mm.Frame(1,0,None).Bitmap)[0]==100,"big endian");
            WriteLittleEndian(path,1);
            Require(TiffBook.TryOpen(path,None)==null,"generated single TIFF remains a photo");
            WriteLittleEndian(path,10);
            var book=TiffBook.TryOpen(path,None);
            Require(book!=null&&book.Count==9,"skip reduced copy");
            CheckFrames(book);
            using(var c=new CancellationTokenSource()) {
                int rented=0,returned=0;
                Expect<OperationCanceledException>(()=>book.Frame(8,0,c.Token,n=>{rented++;c.Cancel();return new byte[n];},b=>returned++),"mid-read cancel");
                Require(returned>0&&rented==returned,"return buffers after cancellation");
                Expect<OperationCanceledException>(()=>book.Frame(0,0,c.Token),"frame cancel");
                Expect<OperationCanceledException>(()=>TiffBook.TryOpen(path,c.Token),"index cancel");
            }
            Parallel.For(0,8,new ParallelOptions {MaxDegreeOfParallelism=2},i=>
                Require(Pixels(book.Frame(i,0,None).Bitmap)[2]==10+i,"parallel frame "+i));
            using(File.Open(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None)) {}
            var page=Path.Combine(path,"0001.png");
            var pages=new[]{page};
            Require(ArchiveSource.LostTiffPages(pages,new[]{path},None)&&!ArchiveSource.LostTiffPages(pages,pages,None),"rescan cannot drop the book");
            Require(ArchiveSource.ListSourceOtherFiles(new[]{path},new System.Collections.Generic.HashSet<string>(pages),None,null,null).Length==0,"V hides TIFF source");
            string previous;
            using(var lease=ArchiveSource.Materialize(page))previous=lease.Path;
            var oldDate=File.GetLastWriteTimeUtc(path);
            var original=File.ReadAllBytes(path);
            File.Move(path,path+".old");
            File.WriteAllBytes(path,original);
            File.SetLastWriteTimeUtc(path,oldDate);
            using(var lease=ArchiveSource.Materialize(page))Require(lease.Path!=previous,"export after replacement");
            Expect<IOException>(()=>book.Frame(0,0,None),"stale index after same size and timestamp replacement");
            int link=NextLink(original,BitConverter.ToInt32(original,4));
            var damaged=(byte[])original.Clone();
            int second=BitConverter.ToInt32(damaged,link);
            Array.Clear(damaged,TagValue(damaged,second,256),4);
            File.WriteAllBytes(path,damaged);
            var bad=TiffBook.TryOpen(path,None);
            Require(bad!=null&&bad.Count==9&&Pixels(bad.Frame(0,0,None).Bitmap)[2]==10,"page before damaged width");
            Expect<FileFormatException>(()=>bad.Frame(1,0,None),"damaged width");
            Require(Pixels(bad.Frame(2,0,None).Bitmap)[2]==12,"page after damaged width");
            Array.Copy(original,4,original,link,4);
            File.WriteAllBytes(path,original);
            Require(TiffBook.TryOpen(path,None)==null,"cycle");
            Require(ArchiveSource.CompleteEntryNames(path)==null,"uncertain pages must not clear picks");
            File.WriteAllBytes(path,new byte[]{73,73,42,0,255,255,255,255});
            Require(TiffBook.TryOpen(path,None)==null,"out of bounds");
        }
        internal static void Run(string root) {
            root=Path.GetFullPath(root);
            Require(!TiffBook.IsTiff("x.jpg")&&TiffBook.IsTiff("file.TIFF"),"extension");
            var single=Path.Combine(root,"single.tif");
            Require(File.Exists(single)&&TiffBook.TryOpen(single,None)==null,"single TIFF remains a photo");
            CheckSample(Path.Combine(root,"multi.tif"));
            var upstream=Path.Combine(root,"upstream","multipage.tiff");
            if(File.Exists(upstream))CheckSample(upstream);
            var temp=Path.Combine(Path.GetTempPath(),"BlinkView-Tiff-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            var path=Path.Combine(temp,"probe.tif");
            try {CheckGenerated(path);}
            finally {
                File.Delete(path+".old");
                File.Delete(path);
                Directory.Delete(temp);
            }
            Console.WriteLine("TIFF checks PASS");
        }
    }
}
