using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace BlinkView {
    sealed class ClipboardFile : IDisposable {
        static readonly string cacheRoot=System.IO.Path.Combine(PackagePaths.TempRoot,"BlinkView-Clipboard");
        readonly string stage;
        internal IDisposable SourceGuard;
        bool published;
        public readonly string Path;

        ClipboardFile(string file,string stage=null) {
            Path=file;
            this.stage=stage;
        }

        internal static bool IsPaste(string path) {
            return System.IO.Path.GetFullPath(path).StartsWith(
                System.IO.Path.Combine(PackagePaths.TempRoot,"BlinkView-Paste")+System.IO.Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase);
        }
        public static ClipboardFile Prepare(string source,CancellationToken token,string root=null) {
            token.ThrowIfCancellationRequested();
            string archive,member;
            bool entry=ArchiveSource.Split(source,out archive,out member);
            if(!entry) {
                string file=System.IO.Path.GetFullPath(source);
                if(!File.Exists(file))throw new FileNotFoundException("目前無法存取圖片檔案，可能離線或已移除。",source);
                if(!IsPaste(file))return new ClipboardFile(file);
                // A pasted screenshot is deleted with its window. Give the
                // clipboard its own copy, just as for an extracted archive page.
                member=System.IO.Path.GetFileName(file);
            }

            string name=member.Substring(member.LastIndexOf('/')+1);
            if(name.Length>255||RenamePolicy.IsWindowsDeviceName(name))
                throw new IOException("壓縮檔內的圖片檔名無法用於 Windows。");
            using(var lease=entry?ArchiveSource.Materialize(source):null) {
                string stage=System.IO.Path.Combine(root??cacheRoot,Guid.NewGuid().ToString("N"));
                string file=System.IO.Path.Combine(stage,name);
                Directory.CreateDirectory(stage);
                var prepared=new ClipboardFile(file,stage);
                try {
                    using(var input=new FileStream(entry?lease.Path:source,FileMode.Open,FileAccess.Read,FileShare.Read))
                    using(var output=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                        var buffer=new byte[65536];
                        int read;
                        while((read=input.Read(buffer,0,buffer.Length))>0) {
                            token.ThrowIfCancellationRequested();
                            output.Write(buffer,0,read);
                        }
                    }
                    token.ThrowIfCancellationRequested();
                    return prepared;
                } catch {
                    prepared.Dispose();
                    throw;
                }
            }
        }

        public void KeepForPaste() {published=true;}

        public void Dispose() {
            if(SourceGuard!=null){SourceGuard.Dispose();SourceGuard=null;}
            if(stage!=null&&!published)TryDeleteStage(stage);
        }

        public static void TrimOldStages(IEnumerable<string> clipboardPaths,string root=null) {
            // A recent stage may still be in use by Explorer or another BlinkView window.
            var protectedStages=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try {
                foreach(string path in clipboardPaths)
                    protectedStages.Add(System.IO.Path.GetDirectoryName(path));
                string directory=root??cacheRoot;
                if(!Directory.Exists(directory))return;
                DateTime cutoff=DateTime.UtcNow.AddDays(-7);
                foreach(string folder in Directory.EnumerateDirectories(directory)) {
                    Guid id;
                    if(Guid.TryParseExact(System.IO.Path.GetFileName(folder),"N",out id) &&
                        !protectedStages.Contains(folder)&&Directory.GetLastWriteTimeUtc(folder)<cutoff)
                        TryDeleteStage(folder);
                }
            } catch(IOException){} catch(UnauthorizedAccessException){} catch(ArgumentException){}
        }

        static void TryDeleteStage(string folder) {
            try {
                if((File.GetAttributes(folder)&FileAttributes.ReparsePoint)==0)Directory.Delete(folder,true);
            } catch(IOException){} catch(UnauthorizedAccessException){}
        }
    }
}
