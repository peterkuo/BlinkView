using System;
using System.Linq;
using System.IO;
using System.Threading;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Windows.Media.Imaging;

namespace BlinkView {
    static class ImageBookChecks {
        static void Require(bool ok,string label) {if(!ok)throw new Exception("Book check failed: "+label);}
        static string Digest(string path) {
            using(var file=File.OpenRead(path))using(var h=SHA256.Create())return Convert.ToBase64String(h.ComputeHash(file));
        }
        static readonly HashSet<string> Formats=new HashSet<string>(PhotoCatalog.Extensions,StringComparer.OrdinalIgnoreCase);
        static string[] CheckBook(string path,int count,int[] widths=null) {
            var before=Digest(path);
            var provider=BookSources.For(path);bool imageBook;
            var pages=provider.Read(path,true,Formats,CancellationToken.None,false,true,out imageBook);
            Require(imageBook,path+" book classification");
            using(new ArchiveSource.RefreshScope())Require(pages.SequenceEqual(provider.Read(path,true,Formats,CancellationToken.None,false,false,out imageBook)),path+" refresh");
            if(!TiffBook.IsTiff(path)) {
                var filtered=provider.Read(path,true,new HashSet<string>(),CancellationToken.None,false,false,out imageBook);
                Require(BookFormats.IsMobi(path)?pages.SequenceEqual(filtered):filtered.Length==0,path+" filter");
            }
            Require(pages.Length==count,path+" count="+pages.Length);
            Require(pages.Distinct(PicturePath.Comparer).Count()==count,path+" identity");
            var hashes=new string[count];
            foreach(int i in Enumerable.Range(0,count).Concat(Enumerable.Range(0,count).Reverse())) {
                string page=pages[i];
                Require(ArchiveSource.Exists(page)&&ArchiveSource.Container(page)==path,page);
                using(var lease=ArchiveSource.Materialize(page)) {
                    string digest=Digest(lease.Path);
                    Require(hashes[i]==null||digest==hashes[i],page+" repeat");
                    hashes[i]=digest;
                    using(var stream=File.OpenRead(lease.Path)) {
                        var image=BitmapDecoder.Create(stream,BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.OnLoad).Frames[0];
                        Require(image.PixelHeight>0&&(widths==null||widths[i]==image.PixelWidth),page+" width="+image.PixelWidth);
                    }
                }
            }
            try {provider.Read(path,true,Formats,new CancellationToken(true),false,false,out imageBook);throw new Exception("cancel ignored");}
            catch(OperationCanceledException) {}
            Require(Digest(path)==before,path+" modified");
            Console.WriteLine("OK {0} {1} pages",Path.GetFileName(path),count);
            return hashes;
        }
        static byte[] Bundle(params object[] entries) {
            using(var data=new MemoryStream()) {
                using(var zip=new System.IO.Compression.ZipArchive(data,System.IO.Compression.ZipArchiveMode.Create,true)) {
                    for(int i=0;i<entries.Length;i+=2) {
                        using(var part=zip.CreateEntry((string)entries[i]).Open()) {
                            var bytes=(byte[])entries[i+1];part.Write(bytes,0,bytes.Length);
                        }
                    }
                }
                return data.ToArray();
            }
        }
        static void CheckVolumes(string root,string folder) {
            var red=File.ReadAllBytes(Path.Combine(root,"source","1.png"));
            var blue=File.ReadAllBytes(Path.Combine(root,"source","10.png"));
            var a=Bundle("part/10.png",blue,"part/1.png",red,"../outside.png",red,"/evil.png",red,
                "next.cbz",Bundle("too-deep.png",red));
            var b=Bundle("part/1.png",blue);
            var path=Path.Combine(folder,"nested.zip");
            File.WriteAllBytes(path,Bundle("vol10.zip",b,"vol2.zip",a));
            var hashes=CheckBook(path,3,new[]{320,480,480});
            Require(hashes[0]!=hashes[2],"cross-volume names");
            Require(ArchiveSource.ReadFolderZip(path,true,Formats,CancellationToken.None,false,s=>{}).Length==0,"no implicit recursion");
            Require(ArchiveSource.CompleteEntryNames(path).Count==5,"collection completeness");
            var direct=Path.Combine(folder,"mixed.cbz");
            File.WriteAllBytes(direct,Bundle("cover.png",blue,"vol.cbz",a));
            CheckBook(direct,3,new[]{480,320,480});
            var cbc=Path.Combine(folder,"titles.cbc");
            var manifest=System.Text.Encoding.UTF8.GetBytes("\uFEFF../bad.cbz:bad\nx.cbz:第一卷\nbad.zip:broken\ny.cbz:第二卷\nx.cbz:duplicate");
            File.WriteAllBytes(cbc,Bundle("comics.txt",manifest,"x.cbz",a,"y.cbz",b,
                "bad.zip",new byte[5],"../bad.cbz",a,"ignore.cbz",b));
            CheckBook(cbc,3,new[]{320,480,480});
            var list=ArchiveSource.Read(cbc,false,Formats,CancellationToken.None,false);
            Require(list.Length==3&&list[0].Contains("第一卷")&&list[2].Contains("第二卷"),"manifest UTF-8 and volume grouping");
            Require(ArchiveSource.CompleteEntryNames(cbc)==null,"damaged volume is inconclusive");
            using(var old=ArchiveSource.Materialize(list[0])) {
                File.WriteAllBytes(cbc,Bundle("comics.txt",manifest,"x.cbz",b,"y.cbz",a));
                using(new ArchiveSource.RefreshScope())list=ArchiveSource.Read(cbc,false,Formats,CancellationToken.None,false);
                using(var fresh=ArchiveSource.Materialize(list[0])) {
                    Require(File.ReadAllBytes(old.Path).SequenceEqual(red)&&File.ReadAllBytes(fresh.Path).SequenceEqual(blue),"replaced nested book");
                }
            }
        }
        internal static void RunMobi(string root) {
            root=Path.GetFullPath(root);
            try {
                foreach(string name in new[]{"multi","plain","both","kf8","cover"})
                    CheckBook(Path.Combine(root,name+".mobi"),3,new[]{320,360,480});
                CheckBook(Path.Combine(root,"single.mobi"),1,new[]{320});
                CheckBook(Path.Combine(root,"long.mobi"),72,Enumerable.Range(320,72).ToArray());
                foreach(string name in new[]{"text","alice"}) {
                    string path=Path.Combine(root,name+".mobi");
                    if(name=="alice"&&!File.Exists(path))continue;
                    bool imageBook;
                    Require(BookSources.For(path).Read(path,true,Formats,CancellationToken.None,false,false,out imageBook).Length==0,name+" text");
                    Console.WriteLine("OK {0} text excluded",name);
                }
            } finally {ArchiveSource.Cleanup();}
        }
        internal static void Run(string root) {
            root=Path.GetFullPath(root);
            try {
                string[] reference=null;
                foreach(string ext in new[]{".cbz",".cbt",".cb7",".cbr"}) {
                    var pageHashes=CheckBook(Path.Combine(root,"multi"+ext),3,new[]{320,360,480});
                    Require(reference==null||reference.SequenceEqual(pageHashes),ext+" parity");reference=pageHashes;
                }
                CheckBook(Path.Combine(root,"single.cbz"),1);
                CheckBook(Path.Combine(root,"multi.cbc"),3,new[]{320,360,480});
                CheckBook(Path.Combine(root,"mixed.cbc"),4,new[]{320,360,480,480});
                var folder=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")));
                try {
                    TrimChecks.Test();
                    Console.WriteLine("EPUB checks PASS "+EpubChecks.Run(folder.FullName));
                    Console.WriteLine("ZIP range checks PASS "+ZipVolumeChecks.Run());
                    Console.WriteLine("Comic window checks PASS "+ComicWindowChecks.Run(folder.FullName));
                    MobiKf8Checks.Run();
                    Console.WriteLine("KF8 checks PASS");
                    Console.WriteLine("MOBI checks PASS "+MobiChecks.Run(folder.FullName));
                    CheckVolumes(root,folder.FullName);
                } finally {folder.Delete(true);}
                foreach(string name in new[]{"multi.epub","multi.kepub","multi.kepub.epub"})
                    CheckBook(Path.Combine(root,name),3,new[]{480,320,360});
                CheckBook(Path.Combine(root,"repeat.epub"),4,new[]{320,360,320,480});
                TiffChecks.Run(root);
                CheckBook(Path.Combine(root,"multi.tif"),3,new[]{320,360,480});
                Require(!ArchiveSource.IsTiffBook(Path.Combine(root,"single.tif"),CancellationToken.None),"single TIFF");
                var upstream=Path.Combine(root,"upstream");
                if(Directory.Exists(upstream)) {
                    CheckBook(Path.Combine(upstream,"multipage.tiff"),3,new[]{10,10,20});
                    foreach(string path in Directory.GetFiles(upstream,"*.epub"))CheckBook(path,9);
                    foreach(string path in Directory.GetFiles(upstream,"bobby*.cb*"))CheckBook(path,4);
                }
                Console.WriteLine("Image books PASS");
            } finally {ArchiveSource.Cleanup();}
        }
    }
}
