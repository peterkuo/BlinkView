using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;

namespace BlinkView {
    static partial class ArchiveSource {
        // Only real pages go into the viewer. Unknown volumes have no placeholder
        // paths, page numbers, or pick identities. First and Last are inclusive.
        internal sealed class ComicWindow {
            internal string Path,Identity;
            internal bool Recursive;
            internal int First,Last,Total;
            internal string[] Files,Regular;
            internal ISet<string> Formats;
            internal bool Has(int step) {return step<0?First>0:Last+1<Total;}
        }
        static string[] PartFiles(string primary,Catalog catalog,Part part,ISet<string> formats) {
            return PagesOf(primary,catalog,part).Where(page=>formats.Contains(Path.GetExtension(page.Name)))
                .Select(page=>primary+Path.DirectorySeparatorChar+page.Name.Replace('/',Path.DirectorySeparatorChar)).ToArray();
        }
        static string[] GroupFiles(Catalog c,ComicWindow window,int number) {
            ArchiveScope.Token.ThrowIfCancellationRequested();
            if(window.Regular.Length>0) {
                if(number==0)return window.Regular;
                number--;
            }
            return PartFiles(window.Path,c,c.Volumes.Parts[number],window.Formats);
        }
        internal static ComicWindow OpenComicWindow(string primary,bool recursive,ISet<string> formats,string saved,CancellationToken token) {
            if(!CollectionContainer(primary))return null;
            using(new ArchiveScope(ArchiveScope.Interactive,token)) {
                primary=NormalizeArchivePath(primary);
                var c=GetCatalog(primary);
                var book=GetCollection(primary,c);
                if(book==null||book.Parts.All(p=>p.Stored))return null;
                var regular=primary.EndsWith(".cbc",StringComparison.OrdinalIgnoreCase)?new string[0]:
                    BookFormats.ReadingOrder(primary,ReadPages(primary,c,recursive,formats,token));
                int offset=regular.Length==0?0:1;
                var window=new ComicWindow {Path=primary,Identity=c.Identity,Recursive=recursive,Regular=regular,
                    Formats=new HashSet<string>(formats,StringComparer.OrdinalIgnoreCase),Total=book.Parts.Count+offset};
                string archive,name;
                if(!String.IsNullOrEmpty(saved)&&Split(saved,out archive,out name)&&String.Equals(archive,primary,StringComparison.OrdinalIgnoreCase)) {
                    Part part=LookupPart(book,name);
                    if(part!=null)window.First=book.Parts.IndexOf(part)+offset;
                }
                window.Files=GroupFiles(c,window,window.First);
                if(window.First!=0&&!window.Files.Contains(saved,PicturePath.Comparer)) {
                    window.First=0;
                    window.Files=GroupFiles(c,window,0);
                }
                window.Last=window.First;
                while(window.Files.Length==0&&window.Has(1))window.Files=GroupFiles(c,window,++window.Last);
                if(window.Files.Length==0&&primary.EndsWith(".cbc",StringComparison.OrdinalIgnoreCase))return null;
                return window;
            }
        }
        internal static ComicWindow AdvanceComicWindow(ComicWindow from,int step,bool end,CancellationToken token) {
            if(step!=1&&step!=-1)throw new ArgumentOutOfRangeException("step");
            if(!from.Has(step))return null;
            using(new ArchiveScope(false,token)) {
                token.ThrowIfCancellationRequested();
                var c=GetCatalog(from.Path);
                if(c.Identity!=from.Identity||c.Retired)throw new OperationCanceledException();
                // A distant Home/End does not have to decompress any intervening
                // volumes. Keep the existing span when the new index touches it.
                int at=end?(step>0?from.Total-1:0):(step>0?from.Last+1:from.First-1);
                for(;at>=0&&at<from.Total;at+=end?-step:step) {
                    if(at>=from.First&&at<=from.Last)break;
                    var pages=GroupFiles(c,from,at);
                    if(pages.Length==0)continue;
                    token.ThrowIfCancellationRequested();
                    bool join=!end||at==from.First-1||at==from.Last+1;
                    return new ComicWindow {Path=from.Path,Identity=c.Identity,Recursive=from.Recursive,Regular=from.Regular,Formats=from.Formats,Total=from.Total,
                        First=join?Math.Min(at,from.First):at,Last=join?Math.Max(at,from.Last):at,
                        Files=!join?pages:(step>0?from.Files.Concat(pages):pages.Concat(from.Files)).ToArray()};
                }
                // We inspected every remaining group on this side. Retain the
                // rendered pages and remember the boundary, including empty tails.
                return new ComicWindow {Path=from.Path,Identity=from.Identity,Recursive=from.Recursive,Regular=from.Regular,Formats=from.Formats,Total=from.Total,
                    First=step<0?0:from.First,Last=step>0?from.Total-1:from.Last,Files=from.Files};
            }
        }
    }
}
