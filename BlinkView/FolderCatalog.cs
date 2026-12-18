using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace BlinkView {
    sealed class NaturalOrder : IComparer<string> {
        [DllImport("shlwapi.dll",CharSet=CharSet.Unicode)]
        static extern int StrCmpLogicalW(string x,string y);

        internal struct NamedPath {
            public readonly string Path,Name;
            public NamedPath(string path) {Path=path;Name=System.IO.Path.GetFileName(path);}
        }
        internal static int Compare(NamedPath left,NamedPath right) {
            int byName=StrCmpLogicalW(left.Name,right.Name);
            return byName!=0?byName:PicturePath.Comparer.Compare(left.Path,right.Path);
        }
        public int Compare(string x,string y) {return Compare(new NamedPath(x),new NamedPath(y));}
    }
    sealed class ScanResult { public string[] Files; public int SkippedDirectories; }
    sealed class ScanUpdate {
        public string[] Added; public string Folder,Phase;
        public int Examined,Found,Directories,Skipped;
    }
    sealed class ScanFeed {
        readonly object gate=new object(); readonly List<string> pending=new List<string>();
        ScanUpdate latest=new ScanUpdate { Added=new string[0],Folder="",Phase="準備掃描" };
        public void Report(ScanUpdate update) { lock(gate) { pending.AddRange(update.Added); latest=update; } }
        public ScanUpdate Take() { lock(gate) {
            var result=new ScanUpdate { Added=pending.ToArray(),Folder=latest.Folder,Phase=latest.Phase,Examined=latest.Examined,Found=latest.Found,Directories=latest.Directories,Skipped=latest.Skipped };
            pending.Clear(); return result;
        } }
    }
    static class FolderCatalog {
        static void Sort(List<string> paths,IComparer<string> order,CancellationToken token) {
            int comparisons=0;
            try {
                if(order is NaturalOrder && paths.Count>=128) {
                    // Precompute each leaf once. Comparing full paths otherwise allocates two names per comparison.
                    var keys=new NaturalOrder.NamedPath[paths.Count];
                    for(int i=0;i<keys.Length;i++) {
                        token.ThrowIfCancellationRequested();
                        keys[i]=new NaturalOrder.NamedPath(paths[i]);
                    }
                    Array.Sort(keys,delegate(NaturalOrder.NamedPath left,NaturalOrder.NamedPath right) {
                        if((++comparisons & 255)==0) token.ThrowIfCancellationRequested();
                        return NaturalOrder.Compare(left,right);
                    });
                    for(int i=0;i<keys.Length;i++) paths[i]=keys[i].Path;
                    return;
                }
                paths.Sort(delegate(string left,string right) {
                    if((++comparisons & 255)==0) token.ThrowIfCancellationRequested();
                    return order.Compare(left,right);
                });
            } catch(InvalidOperationException) {
                // List.Sort wraps exceptions from its comparer.
                token.ThrowIfCancellationRequested();
                throw;
            }
            token.ThrowIfCancellationRequested();
        }
        public static ScanResult Scan(string root,bool recursive,ISet<string> extensions,IComparer<string> order,CancellationToken token,Action<string> firstFile=null,Func<string,bool> previewFilter=null,Action<ScanUpdate> progress=null,Func<string,string[]> expandZip=null) {
            var files=new List<string>(); var pending=new Stack<string>(); int skipped=0; bool announced=false;
            var batch=new List<string>(); var timer=Stopwatch.StartNew();
            int examined=0,found=0,visited=0; string location=root,phase="掃描檔案";
            Action<bool> publish=force=> {
                if(progress==null || (!force && batch.Count<128 && timer.ElapsedMilliseconds<150)) return;
                progress(new ScanUpdate { Added=batch.ToArray(),Folder=location,Phase=phase,Examined=examined,Found=found,Directories=visited,Skipped=skipped });
                batch.Clear(); timer.Restart();
            };
            pending.Push(root);
            while(pending.Count>0) {
                token.ThrowIfCancellationRequested(); string folder=pending.Pop(); location=folder; visited++; phase="掃描檔案"; publish(true);
                var local=new List<string>(); var children=new List<string>(); var zips=new List<string>(); var seenArchives=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                string first=null;
                Action<string> addImage=image=> {
                    local.Add(image); found++;
                    if(!announced && firstFile!=null && previewFilter==null &&
                        (first==null || order.Compare(image,first)<0)) first=image;
                };
                try {
                    foreach(string path in Directory.EnumerateFiles(folder)) {
                        token.ThrowIfCancellationRequested(); examined++; string ext=Path.GetExtension(path);
                        bool include=extensions.Contains(ext);
                        if(include) addImage(path);
                        else if(recursive && expandZip!=null && ArchiveSource.SupportsFolderExpand(path)) {
                            string primary=ArchiveSource.NormalizeArchivePath(path);
                            if(seenArchives.Add(primary)) zips.Add(primary);
                        }
                        publish(false);
                    }
                    // A loose picture at the root can be read while its neighboring archives are indexed.
                    if(folder==root && first!=null) { announced=true; firstFile(first); token.ThrowIfCancellationRequested(); }
                    foreach(string zip in zips) {
                        token.ThrowIfCancellationRequested();
                        foreach(string image in expandZip(zip)) {
                            token.ThrowIfCancellationRequested();
                            addImage(image);
                            publish(false);
                        }
                    }
                    if(!announced && first!=null) { announced=true; firstFile(first); token.ThrowIfCancellationRequested(); }
                    phase="掃描子目錄"; publish(true);
                    if(recursive) foreach(string child in Directory.EnumerateDirectories(folder)) {
                        token.ThrowIfCancellationRequested(); publish(false);
                        try { if((File.GetAttributes(child)&FileAttributes.ReparsePoint)==0) children.Add(child); else skipped++; }
                        catch(UnauthorizedAccessException) { skipped++; } catch(IOException) { skipped++; }
                    }
                } catch(UnauthorizedAccessException) { skipped++; } catch(IOException) { skipped++; }
                phase="整理目錄順序"; publish(true);
                Sort(local,order,token); files.AddRange(local);
                // Only stream files to the UI AFTER this directory is sorted so browsing forward never jumps or repeats.
                foreach(string sortedPath in local) {
                    token.ThrowIfCancellationRequested();
                    if(previewFilter==null || previewFilter(sortedPath)) {
                        batch.Add(sortedPath);
                        if(!announced && firstFile!=null) { announced=true; firstFile(sortedPath); }
                    }
                    publish(false);
                }
                token.ThrowIfCancellationRequested();
                if(batch.Count>0) publish(true);
                Sort(children,order,token);
                for(int i=children.Count-1;i>=0;i--) pending.Push(children[i]);
            }
            phase="掃描完成"; publish(true);
            return new ScanResult { Files=files.ToArray(),SkippedDirectories=skipped };
        }
    }
}
