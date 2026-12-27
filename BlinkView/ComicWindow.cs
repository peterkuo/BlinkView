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
            internal bool Recursive,Partial;
            internal FileStamp[] Sources;
            internal string[] PartNames;
            internal int First,Last,Total;
            internal string[] Files,Regular;
            internal ISet<string> Formats;
            internal bool Has(int step) {return step<0?First>0:Last+1<Total;}
            // A lazy range is not evidence that a checked page elsewhere in
            // this same physical book disappeared. Never probe disk on the UI thread.
            internal bool MayContainPick(string page,FileStamp selected) {
                if(!(Partial||Has(-1)||Has(1))||page.Length<=Path.Length+1||
                    page[Path.Length]!=System.IO.Path.DirectorySeparatorChar||!page.StartsWith(Path,StringComparison.OrdinalIgnoreCase)||
                    !FileStamp.SamePhysical(selected,Sources[0]))return false;
                var other=selected.OtherVolumes;
                if(other==null)return Sources.Length==1;
                if(other.Length+1!=Sources.Length)return false;
                for(int i=0;i<other.Length;i++)if(!FileStamp.SamePhysical(other[i],Sources[i+1]))return false;
                return true;
            }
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
        // RefreshScope can retire a catalog before the viewer accepts a new
        // list. A catalog GUID identifies a cache, not the physical book.
        static FileStamp[] ComicSources(string path,FileStamp[] expected=null) {
            var parts=ResolveVolumes(path).Files;
            if(expected!=null&&expected.Length!=parts.Length)throw new IOException(I18n.T("檔案已變更或無法核對"));
            var stamps=expected??new FileStamp[parts.Length];
            for(int i=0;i<parts.Length;i++) {
                ArchiveScope.Token.ThrowIfCancellationRequested();
                var stamp=FileStamp.ReadPhysical(parts[i]);
                if(stamp==null||expected!=null&&!FileStamp.Same(stamp,expected[i]))
                    throw new IOException(I18n.T("檔案已變更或無法核對"));
                if(expected==null)stamps[i]=stamp;
            }
            return stamps;
        }
        static Catalog ComicCatalog(ComicWindow from) {
            ComicSources(from.Path,from.Sources);
            var c=GetCatalog(from.Path);
            if(c.Retired)throw new OperationCanceledException();
            if(c.Identity!=from.Identity) {
                var index=GetCollection(from.Path,c);
                if(index==null||!from.PartNames.SequenceEqual(index.Parts.Select(p=>p.Name)))
                    throw new IOException(I18n.T("檔案已變更或無法核對"));
            }
            return c;
        }
        static ComicWindow ComicSpan(Catalog c,ComicWindow from,int first,int last,string[] pages) {
            ComicSources(from.Path,from.Sources);
            if(c.Retired)throw new OperationCanceledException();
            return new ComicWindow {Path=from.Path,Identity=c.Identity,Recursive=from.Recursive,Regular=from.Regular,
                Formats=from.Formats,Total=from.Total,Sources=from.Sources,PartNames=from.PartNames,
                First=first,Last=last,Files=pages,Partial=from.Partial||c.Partial||c.Volumes.Partial};
        }
        internal static ComicWindow CompleteComicWindow(ComicWindow from,CancellationToken token) {
            using(new ArchiveScope(false,token)) {
                var c=ComicCatalog(from);
                bool collection;
                var all=ReadOrdered(from.Path,from.Recursive,from.Formats,token,false,out collection);
                return ComicSpan(c,from,0,from.Total-1,all);
            }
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
                    Sources=ComicSources(primary),PartNames=book.Parts.Select(p=>p.Name).ToArray(),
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
                return ComicSpan(c,window,window.First,window.Last,window.Files);
            }
        }
        internal static ComicWindow AdvanceComicWindow(ComicWindow from,int step,bool end,CancellationToken token) {
            if(step!=1&&step!=-1)throw new ArgumentOutOfRangeException("step");
            if(!from.Has(step))return null;
            using(new ArchiveScope(false,token)) {
                token.ThrowIfCancellationRequested();
                var c=ComicCatalog(from);
                // A distant Home/End does not have to decompress any intervening
                // volumes. Keep the existing span when the new index touches it.
                int at=end?(step>0?from.Total-1:0):(step>0?from.Last+1:from.First-1);
                for(;at>=0&&at<from.Total;at+=end?-step:step) {
                    if(at>=from.First&&at<=from.Last)break;
                    var pages=GroupFiles(c,from,at);
                    if(pages.Length==0)continue;
                    token.ThrowIfCancellationRequested();
                    bool join=!end||at==from.First-1||at==from.Last+1;
                    int first=end&&step<0?0:join?Math.Min(at,from.First):at;
                    int last=end&&step>0?from.Total-1:join?Math.Max(at,from.Last):at;
                    return ComicSpan(c,from,first,last,!join?pages:(step>0?from.Files.Concat(pages):pages.Concat(from.Files)).ToArray());
                }
                // We inspected every remaining group on this side. Retain the
                // rendered pages and remember the boundary, including empty tails.
                return ComicSpan(c,from,step<0?0:from.First,step>0?from.Total-1:from.Last,from.Files);
            }
        }
    }
}
