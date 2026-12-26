using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace BlinkView {
    static partial class ArchiveSource {
        // A spool is seekable backing for one compressed container, not a decoded
        // image. Never charge it to the ordinary 2 GiB extracted-image LRU.
        sealed class VolumeSpaceException:IOException {
            internal VolumeSpaceException():base(new Win32Exception(112).Message) {}
        }
        const long DiskHeadroom=1024L*1024*1024;
        static long pendingVolumeBytes;
        internal static Func<uint,byte[],int,uint> VolumeChecksum {get;set;}
        internal static uint ManagedVolumeCrc(uint previous,byte[] data,int count) {return ~Crc(~previous,data,count);}
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern bool GetDiskFreeSpaceEx(string path,out long available,out long total,out long free);
        static long FreeForVolumes() {
            long available,total,free;
            if(!GetDiskFreeSpaceEx(root,out available,out total,out free))throw new Win32Exception(Marshal.GetLastWin32Error());
            return available;
        }
        // Spools are working files. On a new expansion keep the last one
        // for reversal as well as any being read. Extracted pages have their
        // own LRU, so eviction here does not invalidate an on-screen page.
        internal static void ReleaseComicVolumes(string id) {
            lock(gate) {
                string prefix=id+"|";
                foreach(var entry in cache.Where(p=>p.Value.Volume&&p.Key.StartsWith(prefix,StringComparison.Ordinal)).ToArray()) {
                    entry.Value.Retired=true;
                    if(entry.Value.Leases==0)RemoveRetired(entry.Key,entry.Value);
                }
            }
        }
        static void TrimWorkingVolumes() {
            var idle=cache.Where(p=>p.Value.Volume&&p.Value.Leases==0).OrderByDescending(p=>p.Value.Used).ToArray();
            for(int i=1;i<idle.Length;i++)RemoveRetired(idle[i].Key,idle[i].Value);
        }
        static void MakeRoom(long needed,Func<long> free) {
            if(free()-DiskHeadroom-pendingVolumeBytes>=needed)return;
            foreach(var victim in cache.Where(p=>p.Value.Volume&&p.Value.Leases==0).OrderBy(p=>p.Value.Used).ToArray()) {
                RemoveRetired(victim.Key,victim.Value);
                if(free()-DiskHeadroom-pendingVolumeBytes>=needed)return;
            }
            throw new VolumeSpaceException();
        }

        static Lease SpoolVolume(string path,Catalog c,Part part) {
            var token=ArchiveScope.Token;
            var key=Key(c.Identity,part.Name);
            var ready=Cached(key);
            if(ready!=null)return ready;
            part.Writer.Wait(token);
            try {
                ready=Cached(key);
                if(ready!=null)return ready;
                if(c.Volumes.Layout!=null&&c.Volumes.Layout.CanOpen(part.Name,part.Size,part.Crc)) {
                    using(var file=Open(path)) {
                        bool stored;
                        using(var packed=c.Volumes.Layout.Open(file,part.Name,part.Size,part.Crc,out stored)) {
                            if(packed==null||stored)throw new InvalidDataException();
                            using(var input=new DeflateStream(packed,CompressionMode.Decompress,true))
                                return WriteVolume(c,part,key,input);
                        }
                    }
                }
                // Preserve the library path for split ZIP, uncommon compression
                // methods and legacy filename encodings. No nested passwords.
                using(var session=OpenSession(path,null,ResolveVolumes(path))) {
                    var entry=session.Archive.Entries.Take(MaxEntries).FirstOrDefault(e=>SafeName(e.Key)==part.Name);
                    if(entry==null||entry.Size!=part.Size||(uint)entry.Crc!=part.Crc||entry.IsEncrypted||
                        entry.IsDirectory||!String.IsNullOrEmpty(entry.LinkTarget))throw new InvalidDataException();
                    using(var input=entry.OpenEntryStream())return WriteVolume(c,part,key,input);
                }
            } finally {part.Writer.Release();}
        }
        static Lease WriteVolume(Catalog c,Part part,string key,Stream input) {
            var token=ArchiveScope.Token;
            long pending=part.Size;
            if(pending<=0||pending>MaxTemporaryBytes)throw new InvalidDataException();
            string file;
            lock(gate) {
                EnsureRoot();
                token.ThrowIfCancellationRequested();
                if(c.Retired)throw new OperationCanceledException();
                file=Path.Combine(root,Guid.NewGuid().ToString("N")+".volume");
                TrimWorkingVolumes();
                MakeRoom(pending,FreeForVolumes);
                pendingVolumeBytes+=pending;
            }
            bool keep=false;
            try {
                var crc32=VolumeChecksum??ManagedVolumeCrc;
                uint crc=0;
                var buffer=new byte[128*1024];
                long remaining=pending;
                using(var output=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.SequentialScan)) {
                    for(;;) {
                        token.ThrowIfCancellationRequested();
                        if(c.Retired)throw new OperationCanceledException();
                        int n=input.Read(buffer,0,buffer.Length);
                        if(n==0)break;
                        if(n>remaining)throw new InvalidDataException();
                        output.Write(buffer,0,n);
                        crc=crc32(crc,buffer,n);
                        remaining-=n;
                        if(pending-remaining>=16*1024*1024)lock(gate) {
                            if(closed)throw new OperationCanceledException();
                            pendingVolumeBytes-=pending-remaining;
                            pending=remaining;
                            MakeRoom(0,FreeForVolumes);
                        }
                    }
                }
                if(remaining!=0||crc!=part.Crc)throw new InvalidDataException();
                lock(gate) {
                    token.ThrowIfCancellationRequested();
                    if(closed||c.Retired)throw new OperationCanceledException();
                    cache.Add(key,new Cache {File=file,Size=part.Size,Used=++ticks,Volume=true,Leases=1});
                    keep=true;
                    return new Lease {Key=key,Path=file};
                }
            } catch(IOException ex) {
                if((ex.HResult&65535)==112||(ex.HResult&65535)==39)throw new VolumeSpaceException();
                throw;
            } finally {
                lock(gate)pendingVolumeBytes-=pending;
                if(!keep)try{File.Delete(file);}catch(IOException){}catch(UnauthorizedAccessException){}
            }
        }
    }
}
