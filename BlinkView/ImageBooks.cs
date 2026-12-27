using System;
using System.Collections.Generic;
using System.Threading;
using System.IO;
using System.Linq;

namespace BlinkView {
    // Extension checks only. No file I/O on directory enumeration or input events.
    static class BookFormats {
        internal static readonly string[] Comics = {".cbz", ".cbr", ".cb7", ".cbt", ".cbc"};
        internal static readonly string[] Epub = {".epub",".kepub"};
        internal static readonly string[] Kindle={".mobi",".azw3"};
        internal static bool IsAzw3(string path) {return String.Equals(Path.GetExtension(path),".azw3",StringComparison.OrdinalIgnoreCase);}
        internal static bool IsMobi(string path) {return Kindle.Contains(Path.GetExtension(path),StringComparer.OrdinalIgnoreCase);}
        internal static string[] ReadingOrder(string path,string[] pages) {
            if(Comics.Contains(Path.GetExtension(path),StringComparer.OrdinalIgnoreCase))
                return pages.OrderBy(p=>p,System.Collections.Generic.Comparer<string>.Create(PhotoCatalog.Natural)).ToArray();
            return pages;
        }
        internal static bool IsEpub(string path) {
            return path!=null && Epub.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
        }
        internal static bool IsImageBook(string path) {
            string ext=Path.GetExtension(path);
            return Comics.Contains(ext,StringComparer.OrdinalIgnoreCase) || Epub.Contains(ext,StringComparer.OrdinalIgnoreCase) || IsMobi(ext);
        }
    }

    // Input is a physical source, output is an ordered array of stable virtual paths.
    // Individual consumers hold a lease only for the duration of their read.
    interface IImageBookSource {
        string[] Read(string path,bool recursive,ISet<string> formats,CancellationToken token,bool interactive,bool classify,out bool imageBook);
        ArchiveSource.Lease OpenPage(string path,string source,string entry);
    }
    static class BookSources {
        static readonly IImageBookSource archive=new ArchiveBook(),pdf=new PdfBook();
        internal static IImageBookSource For(string source) {
            return PdfSource.Supports(source)?pdf:archive;
        }
        sealed class ArchiveBook : IImageBookSource {
            public string[] Read(string path,bool recursive,ISet<string> formats,CancellationToken token,bool interactive,bool classify,out bool imageBook) {
                imageBook=BookFormats.IsImageBook(path)||TiffBook.IsTiff(path);
                bool collection;
                var pages=ArchiveSource.ReadOrdered(path,recursive,formats,token,interactive,out collection);
                imageBook|=collection;
                token.ThrowIfCancellationRequested();
                return pages;
            }
            public ArchiveSource.Lease OpenPage(string path,string source,string entry) {
                return ArchiveSource.MaterializeEntry(source,entry);
            }
        }
        sealed class PdfBook : IImageBookSource {
            public string[] Read(string path,bool recursive,ISet<string> formats,CancellationToken token,bool interactive,bool classify,out bool imageBook) {
                return PdfSource.ReadBook(path,token,interactive,classify,out imageBook);
            }
            public ArchiveSource.Lease OpenPage(string path,string source,string entry) {
                return PdfSource.Materialize(path);
            }
        }
    }

    static partial class ArchiveSource {
        static string FrameName(int at) {return (at+1).ToString("D4",System.Globalization.CultureInfo.InvariantCulture)+".png";}
        internal static bool IsFrameName(string path,int start) {
            int length=path.Length-start;
            if(length<8||length>10||!path.EndsWith(".png",StringComparison.Ordinal))return false;
            for(int i=start;i<path.Length-4;i++)if(path[i]<'0'||path[i]>'9')return false;
            return true;
        }
        internal static bool LostTiffPages(string[] before,string[] after,CancellationToken token) {
            var physical=new HashSet<string>(after.Where(TiffBook.IsTiff),StringComparer.OrdinalIgnoreCase);
            if(physical.Count==0)return false;
            foreach(string item in after) {
                token.ThrowIfCancellationRequested();
                if(item.EndsWith(".png",StringComparison.OrdinalIgnoreCase))physical.Remove(Path.GetDirectoryName(item));
            }
            return physical.Count!=0&&before.Any(item=>item.EndsWith(".png",StringComparison.OrdinalIgnoreCase)&&physical.Contains(Path.GetDirectoryName(item)));
        }
        internal static bool IsTiffBook(string path,CancellationToken token) {
            if(!TiffBook.IsTiff(path)||!File.Exists(path))return false;
            using(var scope=new ArchiveScope(false,token)) {
                token.ThrowIfCancellationRequested();
                return GetCatalog(path).Tiff!=null;
            }
        }
        internal static TiffBook.Raster ReadFrame(string source,string entry,int edge,Func<int,byte[]> rent,Action<byte[]> release) {
            var c=GetCatalog(source);
            int page;
            if(c.Tiff==null||!Int32.TryParse(Path.GetFileNameWithoutExtension(entry),out page)||
                page<1||page>c.Tiff.Count||FrameName(page-1)!=entry)throw new FileNotFoundException();
            return c.Tiff.Frame(page-1,edge,ArchiveScope.Token,rent,release);
        }

        // Read only metadata from the catalog already opened for this import.
        internal static bool IncompleteBook(string primary) {
            if(!BookFormats.IsEpub(primary)&&!BookFormats.IsMobi(primary)&&!CollectionContainer(primary))return false;
            Catalog c;
            lock(gate)if(!catalogs.TryGetValue(primary,out c))return false;
            return c.Partial || (c.Volumes!=null&&c.Volumes.Partial) || (c.Epub!=null&&c.Epub.HasOmittedText) ||
                (c.Mobi!=null&&c.Mobi.HasOmittedText);
        }

        // Duplicates share source bytes, but never a reading-position or selection key.
        // Called once per list in two-page view. Read only the immutable
        // in-memory catalog. ArchiveSource.Split would hit the filesystem.
        static Catalog MatchingBook(string[] files) {
            if(files==null||files.Length<2||String.IsNullOrEmpty(files[0]))return null;
            string first=files[0],primary=null;
            Catalog catalog=null;
            for(int i=first.LastIndexOf('\\');i>0;i=first.LastIndexOf('\\',i-1)) {
                string path=first.Substring(0,i);
                if(!BookFormats.IsMobi(path)&&!IsEpub(path))continue;
                lock(gate)if(!catalogs.TryGetValue(path,out catalog))continue;
                primary=path;
                break;
            }
            if(catalog==null||primary==null)return null;
            bool mobi=catalog.Mobi!=null;
            if(!mobi&&catalog.Epub==null)return null;
            if((mobi?catalog.Items.Count:catalog.EpubPages.Length)!=files.Length)return null;
            string prefix=primary+"\\";
            for(int i=0;i<files.Length;i++) {
                string name=mobi?catalog.Items[i].Name:catalog.EpubPages[i];
                if(!files[i].StartsWith(prefix,StringComparison.OrdinalIgnoreCase)||
                    files[i].Length!=prefix.Length+name.Length||
                    String.CompareOrdinal(files[i],prefix.Length,name.Replace('/','\\'),0,name.Length)!=0)return null;
            }
            return catalog;
        }
        // Chapter numbers are meaningful only for the complete original list.
        internal static IEnumerable<KeyValuePair<int,string>> Chapters(string[] files) {
            var c=MatchingBook(files);
            if(c==null||c.Partial||c.Epub==null)yield break;
            for(int i=0;i<c.Epub.Pages.Length;i++) {
                var page=c.Epub.Pages[i];
                if(page.ChapterStart&&!String.IsNullOrWhiteSpace(page.Chapter))
                    yield return new KeyValuePair<int,string>(i,page.Chapter);
            }
        }
        internal static byte[] BookGroups(string[] files) {
            bool? direction;
            return BookLayout(files,out direction);
        }
        internal static byte[] BookLayout(string[] files,out bool? direction) {
            var catalog=MatchingBook(files);
            direction=null;
            if(catalog==null)return null;
            bool mobi=catalog.Mobi!=null;
            if(mobi)direction=catalog.Mobi.ReadingRtl;
            else if(catalog.Epub.DirectionKnown)direction=catalog.Epub.RightToLeft;
            byte[] sides=mobi?catalog.Mobi.SpreadSides:catalog.Epub.SpreadSides;
            if(sides==null||sides.Length!=files.Length)return null;
            return MangaSpreadPlan.Bind(sides,mobi?catalog.Mobi.SpreadRtl:catalog.Epub.SpreadRtl);
        }

        static string[] EpubOrder(Catalog c,EpubCatalog.Book book) {
            var actual=c.Items.ToDictionary(i=>i.Name,StringComparer.Ordinal);
            var occupied=new HashSet<string>(actual.Keys.Concat(c.Others.Select(i=>i.Name)),StringComparer.Ordinal);
            var used=new HashSet<string>(StringComparer.Ordinal);
            c.Epub=book;
            var paths=new List<string>();
            foreach(var page in book.Pages) {
                ArchiveScope.Token.ThrowIfCancellationRequested();
                string name=page.Image;
                if(name==null || !used.Add(name)) {
                    string suffix=name==null?".png":Path.GetExtension(name);
                    string path="__blinkview__/"+(paths.Count+1).ToString("D6",System.Globalization.CultureInfo.InvariantCulture);
                    int collision=0;
                    while(!occupied.Add(path+suffix))path="__blinkview__/"+(paths.Count+1)+"-"+(++collision);
                    name=path+suffix;
                    c.Items.Add(new Meta {Name=name,Virtual=true,Page=page,Size=page.Image==null?0:actual[page.Image].Size});
                }
                paths.Add(name);
            }
            return paths.ToArray();
        }

        // Charge just the bytes actually written (including encoder seeks), without
        // allocating a second page-sized MemoryStream or bypassing the archive LRU.
        sealed class PageFile : FileStream {
            public long Charged;
            public PageFile(string path):base(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None) {}
            void Grow(long end) {
                ArchiveScope.Token.ThrowIfCancellationRequested();
                if(end<0||end>MaxEntryBytes)throw new IOException("單張圖片超過 512 MiB 解壓限制。");
                if(end<=Charged)return;
                Reserve(end-Charged);
                Charged=end;
            }
            public override void Write(byte[] data,int offset,int count) {Grow(checked(Position+count));base.Write(data,offset,count);}
            public override void WriteByte(byte b) {Grow(Position+1);base.WriteByte(b);}
            public override void SetLength(long length) {Grow(length);base.SetLength(length);}
        }
        static Lease GeneratePage(Catalog c,string name,Action<Stream> write) {
            string key=Key(c.Identity,name);
            Reserve(0);
            string path=Path.Combine(root,Guid.NewGuid().ToString("N")+".png");
            var output=new PageFile(path);
            bool keep=false;
            try {
                using(output)write(output);
                ArchiveScope.Token.ThrowIfCancellationRequested();
                lock(gate) {
                    if(closed||c.Retired)throw new OperationCanceledException();
                    if(!cache.ContainsKey(key)) {
                        cache.Add(key,new Cache {File=path,Size=output.Charged,Used=++ticks});
                        keep=true;
                    }
                    return Cached(key);
                }
            } finally {
                if(!keep) {
                    try {File.Delete(path);}
                    finally {if(!File.Exists(path))lock(gate)reserved-=output.Charged;}
                }
            }
        }
        static Lease ComposedPage(string path,Catalog c,Meta meta,string password) {
            return GeneratePage(c,meta.Name,output=>{
                Lease current=null;
                try {
                    EpubCatalog.Compose(meta.Page,image=>{
                        if(current!=null)current.Dispose();
                        current=Extract(path,image,c,password);
                        return current.Path;
                    },output,ArchiveScope.Token);
                } finally {if(current!=null)current.Dispose();}
            });
        }
    }
}
