using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Linq;
using System.Text;
using SharpCompress.Archives;
using SharpCompress.Common;

namespace BlinkView {
    static partial class ArchiveSource {
        // A direct open may opt into one level. Folder scans use only the outer index.
        sealed class Part {
            internal string Name,Folder;
            internal bool Stored;
            internal uint Crc;
            internal long Size;
            internal volatile Meta[] Pages;
            internal Dictionary<string,Meta> ByName;
            internal readonly SemaphoreSlim Writer=new SemaphoreSlim(1,1);
        }
        sealed class Collection {
            internal ZipVolumeReader Layout;
            internal readonly Dictionary<string,Part> Folders=new Dictionary<string,Part>(StringComparer.Ordinal);
            internal readonly List<Part> Parts=new List<Part>();
            internal int Entries;
            internal volatile bool Partial;
        }
        static bool IsVolume(string name) {
            switch(Path.GetExtension(name).ToLowerInvariant()) {
                case ".zip":case ".cbz":case ".rar":case ".cbr":return true;
            }
            return false;
        }
        static bool CollectionContainer(string path) {
            switch(Path.GetExtension(path).ToLowerInvariant()) {
                case ".zip":case ".cbz":case ".cbc":return true;
            }
            return false;
        }
        static bool Usable(IArchiveEntry entry) {
            return !entry.IsDirectory&&!entry.IsEncrypted&&String.IsNullOrEmpty(entry.LinkTarget)&&
                entry.Size>=0&&entry.Size<=MaxEntryBytes;
        }
        static bool BadVolume(Exception e) {
            return e is IOException||e is InvalidDataException||e is NotSupportedException||
                e is ArgumentException||e is FormatException||e is OverflowException||CoreError(e);
        }
        static List<KeyValuePair<string,string>> VolumeOrder(Dictionary<string,IArchiveEntry> entries,IArchiveEntry manifest,Collection index) {
            var order=new List<KeyValuePair<string,string>>();
            if(manifest==null) {
                foreach(string key in entries.Keys.OrderBy(x=>x,Comparer<string>.Create(PhotoCatalog.Natural)))
                    order.Add(new KeyValuePair<string,string>(key,null));
                return order;
            }
            // A single manifest has the same byte guard as one EPUB document.
            if(!Usable(manifest)||manifest.Size>2*1024*1024)throw new InvalidDataException();
            var data=new byte[(int)manifest.Size];
            using(var input=manifest.OpenEntryStream()) {
                int n=0;
                while(n<data.Length) {
                    ArchiveScope.Token.ThrowIfCancellationRequested();
                    int got=input.Read(data,n,data.Length-n);
                    if(got==0)throw new InvalidDataException();
                    n+=got;
                }
                if(input.ReadByte()!=-1)throw new InvalidDataException();
            }
            var seen=new HashSet<string>(StringComparer.Ordinal);
            using(var lines=new StringReader(new UTF8Encoding(false,true).GetString(data).TrimStart('\uFEFF'))) {
                string line;
                while((line=lines.ReadLine())!=null) {
                    ArchiveScope.Token.ThrowIfCancellationRequested();
                    if(String.IsNullOrWhiteSpace(line))continue;
                    int colon=line.IndexOf(':');
                    string name=SafeName((colon<0?line:line.Substring(0,colon)).Trim());
                    if(name==null||!entries.ContainsKey(name)){index.Partial=true;continue;}
                    if(!seen.Add(name))continue;
                    string title=colon<0?null:line.Substring(colon+1).Trim();
                    order.Add(new KeyValuePair<string,string>(name,title));
                }
            }
            return order;
        }
        static Collection GetCollection(string path,Catalog c) {
            if(!c.HasVolumes)return null;
            if(c.Volumes!=null)return c.Volumes;
            // The password gate covers only the outer directory and manifest.
            return ArchivePasswords.Run(path,"#volumes",password=>{
                if(c.Volumes!=null)return c.Volumes;
                var index=new Collection();
                var set=ResolveVolumes(path);
                if(set.Files.Length==1)
                    using(var file=Open(path))index.Layout=ZipVolumeReader.TryOpen(file,ArchiveScope.Token);
                using(var session=OpenSession(path,password,set)) {
                    if(session.IsSequential||session.Archive.Type!=ArchiveType.Zip)throw new InvalidDataException();
                    var volumes=new Dictionary<string,IArchiveEntry>(StringComparer.Ordinal);
                    IArchiveEntry manifest=null;
                    foreach(var e in session.Archive.Entries) {
                        ArchiveScope.Token.ThrowIfCancellationRequested();
                        if(++index.Entries>MaxEntries){index.Partial=true;break;}
                        string name=SafeName(e.Key);
                        if(name==null||e.IsDirectory||!String.IsNullOrEmpty(e.LinkTarget))continue;
                        if(IsVolume(name)&&!volumes.ContainsKey(name))volumes.Add(name,e);
                        if(manifest==null&&name.Equals("comics.txt",StringComparison.OrdinalIgnoreCase))manifest=e;
                    }
                    var folders=new HashSet<string>(c.Items.Concat(c.Others).Select(m=>m.Name.Split('/')[0]),StringComparer.Ordinal);
                    bool cbc=Path.GetExtension(path).Equals(".cbc",StringComparison.OrdinalIgnoreCase);
                    foreach(var pair in VolumeOrder(volumes,cbc?manifest:null,index)) {
                        ArchiveScope.Token.ThrowIfCancellationRequested();
                        var entry=volumes[pair.Key];
                        if(entry.IsEncrypted||entry.Size<=0||entry.Size>MaxTemporaryBytes){index.Partial=true;continue;}
                        string basis=SanitizeDiskFileName(String.IsNullOrWhiteSpace(pair.Value)?pair.Key:pair.Value);
                        if(basis.Length>120)basis=basis.Substring(0,120);
                        string folder=basis;
                        for(int k=2;!folders.Add(folder);k++)folder=basis+" ("+k+")";
                        var part=new Part {Name=pair.Key,Folder=folder,Size=entry.Size,Crc=(uint)entry.Crc,
                            Stored=index.Layout!=null&&index.Layout.IsStored(pair.Key,entry.Size,(uint)entry.Crc)};
                        index.Folders.Add(folder,part);
                        index.Parts.Add(part);
                    }
                }
                ArchiveScope.Token.ThrowIfCancellationRequested();
                if(c.Retired)throw new OperationCanceledException();
                c.Volumes=index;
                return index;
            });
        }

        static T VisitPart<T>(string path,Catalog c,Part part,Func<IArchive,T> visit) {
            if(part.Stored) {
                using(var file=Open(path)) {
                    bool stored;
                    using(var range=c.Volumes.Layout.Open(file,part.Name,part.Size,part.Crc,out stored)) {
                        if(!stored||range==null)throw new InvalidDataException();
                        using(var inner=ArchiveFactory.OpenArchive(range,Options(null)))return visit(inner);
                    }
                }
            }
            using(var loan=SpoolVolume(path,c,part))
            using(var file=Open(loan.Path))
            using(var inner=ArchiveFactory.OpenArchive(file,Options(null)))return visit(inner);
        }
        static Meta[] PagesOf(string path,Catalog c,Part part) {
            var known=part.Pages;
            if(known!=null)return known;
            var token=ArchiveScope.Token;
            if(c.Retired)throw new OperationCanceledException();
            var index=c.Volumes;
            lock(index) {
                if(part.Pages!=null)return part.Pages;
                if(index.Entries>=MaxEntries) {
                    index.Partial=true;
                    part.ByName=new Dictionary<string,Meta>(StringComparer.Ordinal);
                    return part.Pages=new Meta[0];
                }
            }
            int count=0;
            Meta[] pages;
            try {
                pages=VisitPart(path,c,part,inner=>{
                    if((inner.Type!=ArchiveType.Zip&&inner.Type!=ArchiveType.Rar)||inner.IsSolid||!inner.IsComplete)
                        throw new InvalidDataException();
                    var list=new List<Meta>();
                    var seen=new HashSet<string>(StringComparer.Ordinal);
                    foreach(var image in inner.Entries) {
                        token.ThrowIfCancellationRequested();
                        if(++count>MaxEntries-index.Entries){index.Partial=true;break;}
                        string name=SafeName(image.Key);
                        if(name==null||!imageTypes.Contains(Path.GetExtension(name))||!seen.Add(name))continue;
                        if(!Usable(image)){index.Partial=true;continue;}
                        list.Add(new Meta {Volume=part.Name,Member=name,Virtual=true,Size=image.Size});
                    }
                    return list.OrderBy(p=>p.Member,Comparer<string>.Create(PhotoCatalog.Natural)).ToArray();
                });
            } catch(Exception ex) {
                if(ex is VolumeSpaceException||!BadVolume(ex))throw;
                index.Partial=true;
                AppLog.Write("Archive","Skipped unreadable comic volume: "+AppLog.SafeName(part.Name),ex);
                pages=new Meta[0];
            }
            var byName=new Dictionary<string,Meta>(StringComparer.Ordinal);
            foreach(var page in pages) {
                token.ThrowIfCancellationRequested();
                string leaf=SanitizeDiskFileName(page.Member.Replace("%","%25").Replace("/","%2F"));
                string name=part.Folder+"/"+leaf;
                for(int k=2;byName.ContainsKey(name);k++)name=part.Folder+"/"+k+"-"+leaf;
                if(SafeName(name)==null){index.Partial=true;continue;}
                page.Name=name;
                byName.Add(name,page);
            }
            lock(index) {
                token.ThrowIfCancellationRequested();
                if(c.Retired)throw new OperationCanceledException();
                if(part.Pages==null) {
                    if(count>MaxEntries-index.Entries) {
                        index.Partial=true;
                        int keep=Math.Max(0,MaxEntries-index.Entries);
                        pages=pages.Take(keep).ToArray();
                        byName=pages.Where(p=>p.Name!=null).ToDictionary(p=>p.Name,StringComparer.Ordinal);
                    }
                    index.Entries+=Math.Min(count,Math.Max(0,MaxEntries-index.Entries));
                    part.ByName=byName;
                    part.Pages=pages.Where(p=>p.Name!=null).ToArray();
                }
                return part.Pages;
            }
        }
        static Part LookupPart(Collection index,string name) {
            int slash=name.IndexOf('/');
            Part part;
            return slash>0&&index.Folders.TryGetValue(name.Substring(0,slash),out part)?part:null;
        }
        static Meta FindPage(Catalog c,string path,string name) {
            if(c.Mobi!=null) {
                int page;
                if(!Int32.TryParse(Path.GetFileNameWithoutExtension(name),out page)||page<1||page>c.Items.Count)return null;
                var entry=c.Items[page-1];
                return entry.Name==name?entry:null;
            }
            if(c.Volumes==null) {
                var regular=c.Items.FirstOrDefault(e=>e.Name.Equals(name,StringComparison.Ordinal));
                if(regular!=null||!c.HasVolumes)return regular;
            }
            if(c.HasVolumes&&name.IndexOf('/')>0) {
                var part=LookupPart(GetCollection(path,c),name);
                if(part!=null) {
                    PagesOf(path,c,part);
                    Meta member;
                    return part.ByName.TryGetValue(name,out member)?member:null;
                }
            }
            return c.Items.FirstOrDefault(e=>e.Name.Equals(name,StringComparison.Ordinal));
        }
        static Lease ReadVolumePage(string path,Catalog c,Meta page) {
            var part=LookupPart(c.Volumes,page.Name);
            return VisitPart(path,c,part,inner=>{
                if(inner.IsSolid||(inner.Type!=ArchiveType.Zip&&inner.Type!=ArchiveType.Rar))throw new InvalidDataException();
                foreach(var image in inner.Entries.Take(MaxEntries)) {
                    ArchiveScope.Token.ThrowIfCancellationRequested();
                    if(SafeName(image.Key)!=page.Member)continue;
                    if(!Usable(image)||image.Size!=page.Size)throw new InvalidDataException();
                    Store(c,page.Name,image.Size,(uint)image.Crc,()=>image.OpenEntryStream(),false,inner.Type==ArchiveType.Zip,null);
                    var lease=Cached(Key(c.Identity,page.Name));
                    if(lease!=null)return lease;
                    break;
                }
                throw new FileNotFoundException();
            });
        }
    }
}
