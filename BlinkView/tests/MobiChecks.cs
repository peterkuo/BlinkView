using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BlinkView {
    internal static class MobiChecks {
        static readonly HashSet<string> Formats=new HashSet<string>(StringComparer.OrdinalIgnoreCase){".png",".jpg",".jpeg"};
        const int RecordCount=6, Header=78+8*RecordCount+2;
        const string One="<img recindex='00001'/>";
        const string Two="<IMG HEIGHT='96' ReCInDeX = \"00002\">";

        static byte[] Tile(Color color,bool jpeg=false) {
            const int w=64,h=96;
            var pixels=Enumerable.Range(0,w*h).SelectMany(i=>new byte[]{color.B,color.G,color.R,255}).ToArray();
            var bitmap=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,pixels,w*4);
            BitmapEncoder encoder=new PngBitmapEncoder();
            if(jpeg)encoder=new JpegBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using(var output=new MemoryStream()) {
                encoder.Save(output);
                return output.ToArray();
            }
        }

        // PDB, PalmDOC and MOBI integers are big-endian.
        static void Put(byte[] b,int at,int n,int size=4) {
            while(size>0) {b[at+--size]=(byte)(n&255);n>>=8;}
        }

        // Record 0 holds PalmDOC + MOBI6 + optional EXTH + title. One uncompressed
        // text record, three resources and a terminal marker complete the database.
        static byte[] Book(string body,byte[] first,byte[] second,byte[] thumb,int cover=-1,byte[] encoded=null) {
            byte[] text=encoded??Encoding.UTF8.GetBytes("<html><head><title>Test</title></head><body>"+body+"</body></html>");
            int title=248+(cover<0?0:36);
            byte[] h=new byte[title+8];
            Put(h,0,1,2);Put(h,4,text.Length);Put(h,8,1,2);Put(h,10,4096,2);
            Encoding.ASCII.GetBytes("MOBI").CopyTo(h,16);
            Put(h,20,232);Put(h,24,2);Put(h,28,65001);Put(h,32,1234);Put(h,36,6);
            for(int i=40;i<=76;i+=4)Put(h,i,-1);
            Put(h,80,2);Put(h,84,title);Put(h,88,4);Put(h,92,9);Put(h,104,6);Put(h,108,2);
            Put(h,192,1,2);Put(h,194,4,2);Put(h,196,1);
            foreach(int i in new[]{164,168,200,208,224,232,236,244})Put(h,i,-1);
            if(cover>=0) {
                Put(h,128,64);
                Encoding.ASCII.GetBytes("EXTH").CopyTo(h,248);
                Put(h,252,36);Put(h,256,2);
                Put(h,260,201);Put(h,264,12);Put(h,268,cover);
                Put(h,272,202);Put(h,276,12);Put(h,280,2);
            }
            Encoding.ASCII.GetBytes("Test").CopyTo(h,title);
            var records=new[]{h,text,first,second,thumb,new byte[]{0xe9,0x8e,0x0d,0x0a}};
            var data=new byte[Header+records.Sum(r=>r.Length)];
            Encoding.ASCII.GetBytes("Test").CopyTo(data,0);
            Encoding.ASCII.GetBytes("BOOKMOBI").CopyTo(data,60);
            Put(data,68,2*RecordCount+1);Put(data,76,RecordCount,2);
            int offset=Header;
            for(int i=0;i<records.Length;i++) {
                Put(data,78+i*8,offset);Put(data,82+i*8,i*2);
                records[i].CopyTo(data,offset);offset+=records[i].Length;
            }
            return data;
        }

        static string[] Read(string path) {
            return ArchiveSource.Read(path,true,Formats,CancellationToken.None,false);
        }
        static bool Page(string path,byte[] expected) {
            using(var lease=ArchiveSource.Materialize(path))return File.ReadAllBytes(lease.Path).SequenceEqual(expected);
        }
        static bool Rejected(string path,bool? encrypted=null) {
            try {Read(path);return false;}
            catch(InvalidDataException) {return !encrypted.HasValue;}
            catch(IOException ex) {
                var unsupported=ex.InnerException as MobiUnsupportedException;
                return encrypted.HasValue ? unsupported!=null&&unsupported.Encrypted==encrypted.Value : unsupported==null;
            }
        }
        static bool Cancelled(Action attempt) {
            try {attempt();return false;}
            catch(OperationCanceledException) {return true;}
        }

        internal static int Run(string folder) {
            int count=0;
            Action<bool,string> check=(ok,label)=>{if(!ok)throw new InvalidDataException("MOBI: "+label);count++;};
            string directory=Directory.CreateDirectory(Path.Combine(folder,Guid.NewGuid().ToString("N"))).FullName;
            Func<string,byte[],string> write=(name,data)=>{
                string file=Path.Combine(directory,name+".mobi");
                File.WriteAllBytes(file,data);return file;
            };
            try {
                // Exercise the codec even on machines without the Calibre samples.
                Func<byte[],int,int,int,byte[]> palm=(data,decodedLength,compression,flags)=>{
                    var b=Book("",new byte[2],new byte[2],new byte[2],-1,data);
                    Put(b,Header,compression,2);Put(b,Header+4,decodedLength);
                    Put(b,Header+28,1252);Put(b,Header+242,flags,2);
                    return b;
                };
                var compressed=palm(new byte[]{65,128,15,211,1,128},14,2,0);
                using(var input=new MemoryStream(compressed)) {
                    input.Position=7;
                    var reader=MobiReader.Open(input,CancellationToken.None);
                    check(reader.Html=="AAAAAAAAAAA S€"&&input.Position==7,"PalmDOC overlap, space pair, CP1252 literal and cursor");
                }
                var trailer=new byte[9001];
                trailer[0]=65;trailer[8999]=128+8999/128;trailer[9000]=8999%128;
                using(var input=new MemoryStream(palm(trailer,1,1,3)))
                    check(MobiReader.Open(input,CancellationToken.None).Html=="A","large index trailer and UTF-8 overlap");
                check(Rejected(write("bad-distance",palm(new byte[]{128,8},3,2,0))),"invalid PalmDOC copy distance");
                check(Rejected(write("bad-trailer",palm(new byte[]{65,128},1,1,2))),"invalid trailer size");
                check(Rejected(write("bad-literal",palm(new byte[]{3,65},3,2,0))),"invalid literal span");
                check(Rejected(write("overflow",palm(new byte[]{65,128,15},5,2,0))),"PalmDOC longer than declared");
                var red=Tile(Colors.Red);var blue=Tile(Colors.Blue);var green=Tile(Colors.Green,true);
                const string body=Two+"<mbp:pagebreak/>"+One+Two;
                var book=Book(body,red,blue,green);
                string path=write("ordered",book);
                var stop=new CancellationToken(true);
                check(Cancelled(()=>ArchiveSource.Read(path,true,Formats,stop,false)),"cancel before indexing");
                var pages=Read(path);
                check(pages.Length==3&&pages.Distinct(PicturePath.Comparer).Count()==3,"repeated references have distinct pages");
                check(pages.All(p=>ArchiveSource.IsEntry(p)&&ArchiveSource.Container(p)==path),"read-only virtual pages");
                using(new ArchiveScope(false,stop))
                    check(Cancelled(()=>Page(pages[0],blue)),"cancel before extraction");
                check(Page(pages[0],blue)&&Page(pages[1],red)&&Page(pages[2],blue),"recindex order, quoting and case");

                using(var original=ArchiveSource.Materialize(pages[0]))
                using(var repeat=ArchiveSource.Materialize(pages[2]))
                    check(original.Path==repeat.Path,"same resource uses one cache entry");
                // Keep size, timestamp and member names fixed. A live lease on the old
                // first page must survive F5 without becoming the new page's backing file.
                using(var old=ArchiveSource.Materialize(pages[0])) {
                    DateTime stamp=File.GetLastWriteTimeUtc(path);
                    write("ordered",Book(body,blue,red,green));File.SetLastWriteTimeUtc(path,stamp);
                    check(new FileInfo(path).Length==book.Length,"replacement size");
                    using(new ArchiveSource.RefreshScope()) {
                        var refreshed=Read(path);
                        check(refreshed.SequenceEqual(pages),"stable page names on refresh");
                        using(var current=ArchiveSource.Materialize(refreshed[0])) {
                            check(current.Path!=old.Path&&File.ReadAllBytes(current.Path).SequenceEqual(red),"F5 sees replacement");
                            check(File.ReadAllBytes(old.Path).SequenceEqual(blue),"old lease still readable");
                        }
                    }
                }
                using(File.Open(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None)) {}

                // The EXTH metadata points at another record holding
                // the very same bytes as the first inline image.
                var twin=Read(write("same-cover",Book(One+One,red,red,green,1)));
                check(twin.Length==2&&Page(twin[0],red)&&Page(twin[1],red),
                    "suppress extra cover only and keep both authored first pages");
                var mid=Read(write("mid-cover",Book(Two+One,red,blue,green,0)));
                check(mid.Length==2&&Page(mid[0],blue)&&Page(mid[1],red),
                    "preserve explicitly referenced cover in authored position");
                var toc=Read(write("toc",Book(One+"<nav epub:type='toc'><a>Title</a>"+Two+"</nav>"+Two,red,blue,green)));
                check(toc.Length==2&&Page(toc[0],red)&&Page(toc[1],blue),"only named table of contents is hidden");
                check(MobiBook.ReadOrder(One+"<nav>Body</nav>",CancellationToken.None)==null,"ordinary visible body text");
                check(MobiBook.ReadOrder(One+"<nav epub:type='toc'>Title</nav>Body",CancellationToken.None)==null,"visible text after TOC");
                check(MobiSpine.Parse("<spine><itemref skelid='1'/></spine>",1,CancellationToken.None)==null,"ignore incomplete RESC");
                Func<string,MobiBook> openBody=content=>{
                    using(var s=new MemoryStream(Book(content,red,blue,green)))
                        return MobiBook.Open(s,CancellationToken.None);
                };
                var headed=openBody("<h1>第一章</h1>"+One+"<figcaption>圖 <em>1</em></figcaption>"+Two);
                check(headed.HasOmittedText&&headed.Pages.Count==2&&headed.ReadingRtl==null,"caption warning without invented reading direction");
                check(!openBody(One+"<h6> &nbsp; </h6>").HasOmittedText,"empty heading");
                check(openBody("<h2>"+One+"</h2>"+Two).Pages.Count==2,"heading image preserved");
                string full="<h3>"+new string('章',160)+"</h3>";
                check(openBody(full+One+"<mbp:pagebreak/>"+full+Two).Pages.Count==2,"marked page resets the caption allowance");
                check(openBody(full+One+"<figcaption>X</figcaption>"+Two).Pages.Count==0,"combine caption lengths per page");
                check(openBody("<h6>Title<p>Body</p></h6>"+One).Pages.Count==0,"never hide paragraphs inside headings");
                check(openBody(One+"<h2>unclosed").Pages.Count==0,"unclosed heading");
                check(openBody("<h2>Title</h2>"+One+"<p>X</p>").Pages.Count==0,"prose with chapter heading");
                foreach(string direction in new[]{"ltr","rtl","default"}) {
                    bool? expected=direction=="default"?(bool?)null:direction=="rtl";
                    var metadata=Encoding.UTF8.GetBytes("RESC<spine page-progression-direction='"+direction+"'><itemref skelid='0'/></spine>");
                    using(var s=new MemoryStream(Book(One,red,blue,metadata))) {
                        var directional=MobiBook.Open(s,CancellationToken.None);
                        check(directional.ReadingRtl==expected&&directional.SpreadSides==null,"explicit RESC direction without spread hints "+direction);
                    }
                }
                var exth=Book(One,red,blue,green,0);
                Put(exth,Header+272,527);Put(exth,Header+276,11);
                Encoding.ASCII.GetBytes("rtl").CopyTo(exth,Header+280);
                using(var s=new MemoryStream(exth))
                    check(MobiBook.Open(s,CancellationToken.None).ReadingRtl==true,"EXTH direction without RESC");
                const string nav="<nav type='toc'><ol><li><a href='kindle:pos:fid:0001:off:0000000000'>One</a></li></ol></nav>";
                check(MobiBook.ReadOrder(One+nav+Two,CancellationToken.None,true).Count==2,"KF8 internal table");
                check(MobiBook.ReadOrder(One+nav.Replace("kindle:pos:fid:","https://")+Two,CancellationToken.None,true)==null,"external link is not a Kindle index");
                check(MobiBook.ReadOrder(One+nav.Replace("</li>","</li><p>caption</p>")+Two,CancellationToken.None,true)==null,"do not hide a caption in a TOC");
                check(MobiBook.ReadOrder(One+nav+"caption"+Two,CancellationToken.None,true)==null,"retain text after index");
                var added=Read(write("cover",Book(One,red,blue,green,1)));
                check(added.Length==2&&Page(added[0],blue)&&Page(added[1],red),"EXTH cover is zero-based, thumbnail omitted");
                var listed=Read(write("listed",Book(Two+One,red,blue,green,1)));
                check(listed.Length==2&&Page(listed[0],blue)&&Page(listed[1],red),"referenced cover not duplicated");
                var mixed=Read(write("mixed",Book(One+Two,red,green,blue)));
                check(ArchiveSource.Read(ArchiveSource.Container(mixed[0]),false,new HashSet<string>{".jpg"},CancellationToken.None,false)
                    .SequenceEqual(mixed),"a JPG search preference must not silently drop PNG book pages");
                check(mixed.Length==2&&Page(mixed[0],red)&&Page(mixed[1],green),"mixed PNG and JPEG");
                check(Read(write("novel",Book("<p>這是正文。</p>"+One,red,blue,green,1))).Length==0,"prose with cover and illustration");
                check(Rejected(write("badref",Book("<img recindex='99999'>",red,blue,green))),"bad image index");
                check(Rejected(write("badresource",Book(One,Encoding.ASCII.GetBytes("not an image record"),blue,green))),"non-image resource");

                Action<string,int,int,int> corrupt=(name,at,value,size)=>{
                    var damaged=(byte[])book.Clone();Put(damaged,at,value,size);
                    check(Rejected(write(name,damaged)),name);
                };
                corrupt("truncated-directory",76,65535,2);
                corrupt("offset-inside-directory",78,64,4);
                corrupt("duplicate-offset",86,Header,4);
                corrupt("offset-at-end",94,book.Length,4);
                corrupt("first-image-overlaps-text",Header+108,1,4);
                var encrypted=(byte[])book.Clone();Put(encrypted,Header+12,2,2);
                check(Rejected(write("encrypted",encrypted),true),"encrypted file is identified");
                var huff=(byte[])book.Clone();Put(huff,Header,17480,2);
                check(Rejected(write("huff",huff),false),"unsupported compression is not encryption");
                var badExth=Book(One,red,blue,green,1);
                Put(badExth,Header+264,0);
                check(Rejected(write("bad-exth",badExth)),"EXTH entry cannot have zero length");
                return count;
            } finally {
                foreach(string path in Directory.GetFiles(directory,"*.mobi"))File.Delete(path);
                Directory.Delete(directory);
            }
        }
    }
}
