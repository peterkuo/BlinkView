using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BlinkView {
    // The catalog contains offsets, never a live decoder, file handle or pixels.
    // Only explicit TIFF opens probe the IFD chain. Folder scans stay metadata-only.
    sealed class TiffBook {
        struct Page {
            internal uint Directory;
            internal long Link;
            internal int Width,Height,Orientation;
            internal bool Swap { get {return Orientation>=5;} }
        }

        internal sealed class Raster {
            internal BitmapSource Bitmap;
            internal BitmapSource[] Slices;
            internal ColorContext SourceProfile;
            internal int SliceHeight,Width,Height,Orientation,DecodedWidth,DecodedHeight;
        }

        readonly string path;
        readonly FileStamp stamp;
        readonly bool little;
        readonly Page[] pages;
        TiffBook(string path,FileStamp stamp,bool little,List<Page> pages) {
            this.path=path; this.stamp=stamp; this.little=little; this.pages=pages.ToArray();
        }
        internal int Count { get {return pages.Length;} }
        internal static bool IsTiff(string path) {
            return path!=null && (path.EndsWith(".tif",StringComparison.OrdinalIgnoreCase) ||
                                  path.EndsWith(".tiff",StringComparison.OrdinalIgnoreCase));
        }
        static FileStream Open(string name) {
            return new FileStream(name,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        }
        static uint Field(byte[] b,int offset,int width,bool little) {
            uint v=0;
            for(int i=0;i<width;i++)v=(v<<8)|b[offset+(little?width-i-1:i)];
            return v;
        }
        static void Fill(FileStream file,byte[] buffer,int count) {
            for(int i=0;i<count;) {
                int got=file.Read(buffer,i,count-i);
                if(got==0)throw new EndOfStreamException();
                i+=got;
            }
        }

        // Classic TIFF only. SubIFDs, reduced-resolution copies and masks are
        // resources of a page. Page order follows next-IFD links, not file offsets.
        internal static TiffBook TryOpen(string path,CancellationToken token) {
            if(!IsTiff(path))return null;
            token.ThrowIfCancellationRequested();
            try {
                using(var file=Open(path)) {
                    var stamp=FileStamp.FromHandle(file.SafeFileHandle);
                    if(stamp==null)return null;
                    var b=new byte[12*64];
                    Fill(file,b,8);
                    bool little=b[0]==73;
                    if(b[0]!=b[1]||(!little&&b[0]!=77)||Field(b,2,2,little)!=42)return null;
                    var seen=new HashSet<uint>();
                    var pages=new List<Page>();
                    long budget=stamp.Length;
                    uint at=Field(b,4,4,little);
                    while(at!=0) {
                        token.ThrowIfCancellationRequested();
                        if(at<8||at>stamp.Length-6||!seen.Add(at)||seen.Count>ArchiveSource.MaxEntries)return null;
                        file.Position=at;
                        Fill(file,b,2);
                        int count=(int)Field(b,0,2,little);
                        long link=at+2L+count*12;
                        if(link>stamp.Length-4 || (budget-=count*12+6)<0)return null;
                        // Most single-page files need only their first link checked.
                        if(pages.Count==0) {
                            file.Position=link;
                            Fill(file,b,4);
                            if(Field(b,0,4,little)==0)return null;
                            file.Position=at+2L;
                        }
                        var page=new Page {Directory=at,Link=link,Orientation=1};
                        bool auxiliary=false;
                        while(count>0) {
                            token.ThrowIfCancellationRequested();
                            int chunk=Math.Min(count,b.Length/12);
                            Fill(file,b,chunk*12);
                            for(int i=0;i<chunk*12;i+=12) {
                                int tag=(int)Field(b,i,2,little),type=(int)Field(b,i+2,2,little);
                                if((type!=3&&type!=4)||Field(b,i+4,4,little)!=1)continue;
                                int value=(int)Field(b,i+8,type==3?2:4,little);
                                switch(tag) {
                                case 254: auxiliary|=(value&5)!=0; break;
                                case 255: auxiliary|=value==2; break;
                                case 256: page.Width=value; break;
                                case 257: page.Height=value; break;
                                case 274: if(value>=1&&value<=8)page.Orientation=value; break;
                                }
                            }
                            count-=chunk;
                        }
                        if(!auxiliary)pages.Add(page);
                        Fill(file,b,4);
                        at=Field(b,0,4,little);
                    }
                    if(pages.Count<2 || !FileStamp.Same(stamp,FileStamp.ReadPhysical(path)))return null;
                    return new TiffBook(path,stamp,little,pages);
                }
            } catch(IOException) {return null;}
            catch(UnauthorizedAccessException) {return null;}
        }

        Page GetPage(int index,CancellationToken token) {
            token.ThrowIfCancellationRequested();
            if((uint)index>=(uint)pages.Length)throw new ArgumentOutOfRangeException("index");
            Page p=pages[index];
            // Either axis can become the Pbgra32 output stride after orientation.
            if(p.Width<=0||p.Height<=0||Math.Max(p.Width,p.Height)>Int32.MaxValue/4)throw new FileFormatException();
            return p;
        }
        internal Size Size(int index,CancellationToken token) {
            var p=GetPage(index,token);
            return p.Swap?new Size(p.Height,p.Width):new Size(p.Width,p.Height);
        }

        // Expose only this IFD to WIC. Alter the two links in returned bytes
        // without touching the file or relocating strip, tile and profile data.
        sealed class PageStream:Stream {
            readonly FileStream file;
            readonly Page page;
            readonly bool little;
            readonly CancellationToken token;
            public PageStream(FileStream file,Page page,bool little,CancellationToken token) {
                this.file=file;this.page=page;this.little=little;this.token=token;
            }
            public override bool CanRead {get{return true;}}
            public override bool CanSeek {get{return true;}}
            public override bool CanWrite {get{return false;}}
            public override long Length {get{return file.Length;}}
            public override long Position {get{return file.Position;} set{file.Position=value;}}
            public override long Seek(long offset,SeekOrigin origin) {return file.Seek(offset,origin);}
            public override void Flush() {}
            public override void SetLength(long length) {throw new NotSupportedException();}
            public override void Write(byte[] b,int begin,int count) {throw new NotSupportedException();}
            public override int Read(byte[] b,int begin,int count) {
                token.ThrowIfCancellationRequested();
                long pos=file.Position;
                int got=file.Read(b,begin,count);
                for(int i=0;i<4;i++) {
                    long header=4+i-pos,end=page.Link+i-pos;
                    if(header>=0&&header<got)b[begin+(int)header]=(byte)(page.Directory>>((little?i:3-i)*8));
                    if(end>=0&&end<got)b[begin+(int)end]=0;
                }
                return got;
            }
        }

        static Transform Direction(int orientation) {
            switch(orientation) {
            case 2:return new ScaleTransform(-1,1);
            case 3:return new RotateTransform(180);
            case 4:return new ScaleTransform(1,-1);
            case 5:return new MatrixTransform(0,1,1,0,0,0);
            case 6:return new RotateTransform(90);
            case 7:return new MatrixTransform(0,-1,-1,0,0,0);
            case 8:return new RotateTransform(270);
            default:return null;
            }
        }

        void Decode(Page page,int edge,CancellationToken token,Action<BitmapSource,ColorContext> consume) {
            using(var file=Open(path))
            using(var view=new PageStream(file,page,little,token)) {
                if(!FileStamp.Same(stamp,FileStamp.FromHandle(file.SafeFileHandle)))throw new IOException();
                try {
                    var frame=BitmapFrame.Create(view,BitmapCreateOptions.PreservePixelFormat|BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.None);
                    if(frame.PixelWidth!=page.Width||frame.PixelHeight!=page.Height)throw new FileFormatException();
                    ColorContext profile=null;
                    try {
                        var profiles=frame.ColorContexts;
                        if(profiles!=null&&profiles.Count>0)profile=profiles[0];
                    } catch(Exception ex) {if(ex is OutOfMemoryException)throw;}
                    int w,h;
                    PhotoFit.Size(page.Width,page.Height,page.Orientation,edge,out w,out h);
                    BitmapSource src=frame;
                    if(w!=page.Width||h!=page.Height)
                        src=new TransformedBitmap(src,new ScaleTransform(w/(double)page.Width,h/(double)page.Height));
                    var transform=Direction(page.Orientation);
                    if(transform!=null)src=new TransformedBitmap(src,transform);
                    if(frame.Format==PixelFormats.Cmyk32&&profile!=null) {
                        src=new ColorConvertedBitmap(src,profile,new ColorContext(PixelFormats.Bgra32),PixelFormats.Bgra32);
                        profile=null;
                    }
                    if(src.Format!=PixelFormats.Pbgra32)src=new FormatConvertedBitmap(src,PixelFormats.Pbgra32,null,0);
                    token.ThrowIfCancellationRequested();
                    consume(src,profile);
                    if(!FileStamp.Same(stamp,FileStamp.ReadPhysical(path)))throw new IOException();
                } catch(Exception ex) {
                    // WIC may translate a canceled stream read to a codec error.
                    if(!(ex is OutOfMemoryException))token.ThrowIfCancellationRequested();
                    throw;
                }
                token.ThrowIfCancellationRequested();
            }
        }

        internal Raster Frame(int index,int edge,CancellationToken token,Func<int,byte[]> rent=null,Action<byte[]> release=null) {
            var page=GetPage(index,token);
            var r=new Raster {Width=page.Swap?page.Height:page.Width,Height=page.Swap?page.Width:page.Height,Orientation=page.Orientation};
            Decode(page,edge,token,(source,profile)=>{
                r.SourceProfile=profile;
                r.DecodedWidth=source.PixelWidth;r.DecodedHeight=source.PixelHeight;
                TallImagePolicy.CreateBitmapsFromSource(source,rent??(n=>new byte[n]),release??(b=>{}),out r.Bitmap,out r.Slices,out r.SliceHeight);
            });
            return r;
        }

        internal void WritePng(int index,Stream output,CancellationToken token) {
            var page=GetPage(index,token);
            if((long)page.Width*page.Height>TallImagePolicy.MaxFullPixels)throw new InvalidDataException();
            Decode(page,0,token,(source,profile)=>{
                var encoder=new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(source,null,null,profile==null?null:new ReadOnlyCollection<ColorContext>(new[]{profile})));
                encoder.Save(output);
            });
        }
    }
}
