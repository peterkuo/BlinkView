using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
namespace BlinkView {
    sealed class FolderChangeBatch {
        public string[] Paths;public KeyValuePair<string,string>[] Renames;public bool Overflow;
        HashSet<string> touched;
        public bool Touches(string path) {
            if(Overflow) return true;if(touched==null) touched=new HashSet<string>(Paths,StringComparer.OrdinalIgnoreCase);
            while(!String.IsNullOrEmpty(path)) { if(touched.Contains(path)) return true;path=Path.GetDirectoryName(path); }return false;
        }
        public string Renamed(string path) {
            foreach(var pair in Renames) if(FolderChanges.Within(path,pair.Key)) path=pair.Value+path.Substring(pair.Key.Length);
            return path;
        }
        public FolderChangeBatch Without(Func<string,bool> ignore) {
            return new FolderChangeBatch {
                Paths=Paths.Where(path=>!ignore(path)).ToArray(),
                Renames=Renames.Where(pair=>!ignore(pair.Key)&&!ignore(pair.Value)).ToArray(),
                Overflow=Overflow
            };
        }
    }
    sealed class FolderChanges : IDisposable {
        readonly object gate=new object();readonly HashSet<string> paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly List<KeyValuePair<string,string>> renames=new List<KeyValuePair<string,string>>();FileSystemWatcher watcher;
        readonly string root;
        readonly bool recursive;
        bool overflow, reconnect, disposed;
        DateTime changed;
        public static bool Within(string path,string root) { return path!=null && root!=null && (path.Equals(root,StringComparison.OrdinalIgnoreCase) || path.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)); }
        public FolderChanges(string root,bool recursive) {
            this.root=root;
            this.recursive=recursive;
        }
        public bool NeedsWatcher { get { lock(gate) return watcher==null||reconnect; } }

        public void CheckRoot() {
            if((File.GetAttributes(root)&FileAttributes.Directory)==0)
                throw new DirectoryNotFoundException(root);
        }

        // Called on the background worker. The queued changes belong to the
        // folder session and survive replacement of the Windows watcher handle.
        public void CheckWatcher() {
            CheckRoot();
            FileSystemWatcher old;
            lock(gate) {
                if(disposed||(watcher!=null&&!reconnect)) return;
                old=watcher;
                watcher=null;
                reconnect=false;
            }
            if(old!=null) old.Dispose();
            var next=new FileSystemWatcher(root) { IncludeSubdirectories=recursive,NotifyFilter=NotifyFilters.FileName|NotifyFilters.DirectoryName|NotifyFilters.LastWrite|NotifyFilters.Size,InternalBufferSize=32768 };
            try {
                next.Created+=OnChanged;next.Changed+=OnChanged;next.Deleted+=OnChanged;
                next.Renamed+=delegate(object sender,RenamedEventArgs e) { lock(gate) { Add(e.OldFullPath);Add(e.FullPath);if(renames.Count<4096) renames.Add(new KeyValuePair<string,string>(e.OldFullPath,e.FullPath));else overflow=true; } };
                next.Error+=delegate(object sender,ErrorEventArgs e) {
                    if(e.GetException() is InternalBufferOverflowException) RefreshAll();
                    else WatcherLost();
                };
                next.EnableRaisingEvents=true;
                lock(gate) {
                    if(disposed) return;
                    watcher=next;
                    next=null;
                }
            } finally {
                if(next!=null) next.Dispose();
            }
        }
        void Add(string path) { if(paths.Count<4096) paths.Add(path);else overflow=true;changed=DateTime.UtcNow; }
        void OnChanged(object sender,FileSystemEventArgs e) { if(e.ChangeType==WatcherChangeTypes.Changed && Directory.Exists(e.FullPath)) return;lock(gate) Add(e.FullPath); }
        public void ReportMissing(IEnumerable<string> missing) {
            lock(gate) {
                if(disposed)return;
                foreach(string path in missing)Add(path);
            }
        }
        public void RefreshAll() { lock(gate) { overflow=true;changed=DateTime.UtcNow; } }
        public void WatcherLost() { lock(gate) { reconnect=overflow=true;changed=DateTime.UtcNow; } }
        public void Requeue(FolderChangeBatch batch) {
            lock(gate) {
                foreach(var path in batch.Paths)Add(path);
                if(renames.Count+batch.Renames.Length<=4096)renames.InsertRange(0,batch.Renames);
                else overflow=true;
                overflow|=batch.Overflow;
                changed=DateTime.UtcNow;
            }
        }
        public FolderChangeBatch Take(bool immediate=false) { lock(gate) {
            if((paths.Count==0 && !overflow) || (!immediate&&(DateTime.UtcNow-changed).TotalMilliseconds<750)) return null;
            var b=new FolderChangeBatch { Paths=paths.ToArray(),Renames=renames.ToArray(),Overflow=overflow };paths.Clear();renames.Clear();overflow=false;return b;
        } }
        public void Dispose() {
            FileSystemWatcher old;
            lock(gate) { disposed=true;old=watcher;watcher=null; }
            if(old!=null) old.Dispose();
        }
    }
}
