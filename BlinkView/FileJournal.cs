using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
namespace BlinkView {
    enum FileAction { Copy, Move, Delete, Rename, Rotate }
    // A view records the gaps created by its first move/delete. Redo uses
    // the same gaps. Never retain a full working list for a sparse edit.
    sealed class FileView {
        public object WorkId;
        struct Gap {
            public string Path,Before,After;
            public int At;
        }
        Gap[] gaps;
        string[] dense;
        public string[] Remove(string[] paths,ISet<string> removed) {
            if(gaps!=null||dense!=null)return paths.Where(p=>!removed.Contains(p)).ToArray();
            var kept=new List<string>(Math.Max(0,paths.Length-removed.Count));
            var changed=new List<Gap>();
            foreach(string path in paths) {
                if(!removed.Contains(path))kept.Add(path);
                else if(dense==null) {
                    // On x64 a gap occupies four pointer-sized words, including
                    // padding. For a dense batch the original array is cheaper.
                    if((long)(changed.Count+1)*4>=paths.Length) {
                        dense=paths;changed=null;
                    } else changed.Add(new Gap{Path=path,At=kept.Count});
                }
            }
            if(dense==null) {
                gaps=changed.ToArray();
                for(int i=0;i<gaps.Length;i++) {
                    int at=gaps[i].At;
                    if(at>0)gaps[i].Before=kept[at-1];
                    if(at<kept.Count)gaps[i].After=kept[at];
                }
            }
            return kept.Count==paths.Length?paths:kept.ToArray();
        }
        public string[] Restore(string[] paths,ISet<string> restored) {
            if(dense!=null)return FileJournal.RestorePaths(paths,dense,restored);
            if(gaps==null||gaps.Length==0)return paths;
            var present=new Dictionary<string,int>(paths.Length,PicturePath.Comparer);
            for(int i=0;i<paths.Length;i++)present[paths[i]]=i;
            var inserts=new Dictionary<int,List<string>>();
            for(int i=0;i<gaps.Length;) {
                var first=gaps[i];
                int end=i+1;
                while(end<gaps.Length&&gaps[end].At==first.At)end++;
                int at;
                if(first.Before!=null&&present.TryGetValue(first.Before,out at))at++;
                else {
                    if(first.After==null||!present.TryGetValue(first.After,out at))at=Math.Min(first.At,paths.Length);
                    // A partial undo may have already restored the end of this run.
                    for(int j=i;j<end;j++) {
                        int existing;
                        if(present.TryGetValue(gaps[j].Path,out existing)){at=existing;break;}
                    }
                }
                for(;i<end;i++) {
                    string path=gaps[i].Path;
                    int existing;
                    if(present.TryGetValue(path,out existing)){at=existing+1;continue;}
                    if(!restored.Contains(path))continue;
                    List<string> group;
                    if(!inserts.TryGetValue(at,out group))inserts[at]=group=new List<string>();
                    group.Add(path);
                }
            }
            if(inserts.Count==0)return paths;
            var result=new List<string>(paths.Length+gaps.Length);
            for(int i=0;i<=paths.Length;i++) {
                List<string> group;
                if(inserts.TryGetValue(i,out group))result.AddRange(group);
                if(i<paths.Length)result.Add(paths[i]);
            }
            return result.ToArray();
        }
    }
    sealed class FileRecord {
        public FileAction Action;public bool WasPicked;public FileView[] Views;public FileRecord[] Batch;public bool Applied=true;public bool Permanent;
        public string Source,Destination,Recycled;
        public bool CopyUndoUnavailable;
        FileFingerprint fingerprint;
        // The other end of this edge, from the last time the file was there.
        // A cross-volume return normally has a different NTFS file ID.
        internal FileFingerprint PreviousEnd {get; private set;}
        internal FileFingerprint CurrentEnd {get{return fingerprint;}}
        internal FileStamp MoveSource,MoveTarget;
        internal int? MovedRating;
        // Only transfer UI marks to the exact version that was delivered.
        // Metadata access works even when a reader has just locked the image.
        internal FileStamp CheckedTarget(string path) {
            var expected=MoveTarget;
            if(expected==null)return null;
            var current=VerifiedFile.ReadIdentity(path);
            return expected.SameObject(current)&&FileStamp.Same(expected,current)?expected:null;
        }
        internal void CaptureMove(string path,FileFingerprint before,FileStamp delivered) {
            var actual=FileFingerprint.ReadDelivered(path,before,delivered);
            // A competing writer can replace the new path before Capture.
            // Never grant undo permission over that replacement.
            if(!before.MatchesMove(actual)||delivered==null||!delivered.SameFile(actual.Stamp))
                throw new FileChangedException(path);
            fingerprint=actual;
            PreviousEnd=before;
            MoveSource=before.Stamp;
            MoveTarget=fingerprint.Stamp;
        }
        internal FileFingerprint VerifiedMove(string path) {
            var actual=FileFingerprint.Read(path);
            if(fingerprint==null||!fingerprint.Matches(actual))throw new FileChangedException(path);
            // A verified rename round trip changes ChangeTime without changing identity.
            return actual;
        }
        internal void BeforeRecycle(string path,FileFingerprint verified) {
            fingerprint=verified??FileFingerprint.Read(path);
            FileAccessCheck.Verify(path,fingerprint.Stamp);
            MoveSource=fingerprint.Stamp;MoveTarget=null;
        }
        internal void AfterRestore(string path) {
            // Never authorize another undo/redo over a different file occupying this path.
            var actual=FileFingerprint.ReadDelivered(path,fingerprint,fingerprint.Stamp);
            if(!fingerprint.Matches(actual))throw new FileChangedException(path);
            fingerprint=actual;
            MoveTarget=fingerprint.Stamp;
        }
        internal bool RebindEnd(string path,FileFingerprint before,FileFingerprint after,FileRecord skip) {
            if(this==skip)return false;
            if(Batch!=null) {
                foreach(var item in Batch)if(item.RebindEnd(path,before,after,skip))return true;
                return false;
            }
            if(Action==FileAction.Rotate) {
                if(!ViewOnly&&PicturePath.Comparer.Equals(Source,path)) {
                    if(RotationStamp==null||!RotationStamp.Matches(before))return true;
                    RotationStamp=after;
                }
                return false;
            }
            // Stop at the FIRST matching path, even if its ID rejects the transfer.
            // Earlier paths are only reached by actually replaying the intervening move.
            string live=Applied?Destination:Source;
            if((!Applied&&Action==FileAction.Copy)||!PicturePath.Comparer.Equals(live,path))return false;
            if(fingerprint!=null&&fingerprint.Matches(before))fingerprint=after;
            return true;
        }
        public int QuarterTurns;
        public bool ViewOnly;
        public FileStamp ViewStamp;
        public FileFingerprint RotationStamp;
        public int Position; public string Root=null,ListPath=null,Folder=null;
        public void Capture(string path) { fingerprint=FileFingerprint.Read(path); }
        public FileFingerprint RestoredImage(string path,FileStamp displayed) {
            if(Batch!=null) {
                foreach(var item in Batch) {
                    var known=item.RestoredImage(path,displayed);
                    if(known!=null)return known;
                }
                return null;
            }
            return !Applied&&Action==FileAction.Delete&&PicturePath.Comparer.Equals(Source,path)&&
                fingerprint!=null&&FileStamp.Same(displayed,fingerprint.Stamp)?fingerprint:null;
        }
    }
    sealed class FileChangedException : IOException {
        public FileChangedException(string path) : base(I18n.T("檔案已變更或無法核對")+Environment.NewLine+path) {}
    }
    static class FileAccessCheck {
        internal static IOException Error(int code,string path,string fallback) {
            if(code==2||code==3)return new FileChangedException(path);
            string reason=code==32||code==33?I18n.T("檔案使用中，請關閉占用的程式後重試。"):
                code==5?I18n.T("檔案唯讀或權限不足"):
                code==80||code==183?I18n.T("目的地已有同名檔案或資料夾"):fallback;
            return new IOException(reason+Environment.NewLine+path,unchecked((int)0x80070000)|code);
        }
        internal static FileStream Read(string path,FileShare share) {
            try {return new FileStream(path,FileMode.Open,FileAccess.Read,share,65536,FileOptions.SequentialScan);}
            catch(IOException e){throw Error(e.HResult&65535,path,I18n.T("無法讀寫檔案"));}
            catch(UnauthorizedAccessException){throw Error(5,path,null);}
        }
        internal static void Verify(string path,FileStamp expected) {
            using(var file=Read(path,FileShare.ReadWrite|FileShare.Delete))
                if(!FileStamp.Same(expected,FileStamp.FromHandle(file.SafeFileHandle)))throw new FileChangedException(path);
        }
    }
    sealed class FileFingerprint {
        public FileStamp Stamp {get; private set;}
        byte[] digest;
        public static FileFingerprint Read(string path) {
            using(var stream=FileAccessCheck.Read(path,FileShare.Read))
                return ReadStream(stream,path);
        }
        internal static FileFingerprint ReadDelivered(string path,FileFingerprint before,FileStamp receipt) {
            try {return Read(path);}
            catch(IOException error) {
                int code=error.HResult&65535;
                if((code!=32&&code!=33)||before==null||receipt==null)throw;
                // A reader acquired an exclusive lock after a successful move.
                // Keep the expected digest only for the exact delivered object.
                // VerifiedMove always re-reads the bytes before undo or redo.
                var current=VerifiedFile.ReadIdentity(path);
                if(current==null)throw;
                if(!receipt.SameObject(current)||!receipt.SameFile(current))throw new FileChangedException(path);
                return new FileFingerprint {Stamp=current,digest=before.digest};
            }
        }
        internal static FileFingerprint ReadStream(FileStream stream,string path) {
            var result=new FileFingerprint();
            using(var hash=SHA256.Create()) {
                result.Stamp=FileStamp.FromHandle(stream.SafeFileHandle);
                if(result.Stamp==null)throw new FileChangedException(path);
                result.digest=hash.ComputeHash(stream);
            }
            return result;
        }
        public static FileFingerprint ReadDisplayed(string path,FileStamp displayed,FileFingerprint restored) {
            var result=Read(path);
            // Shell may update ChangeTime after restoring an item. Only the already
            // verified bytes of that exact restored file can authorize this exception.
            if(restored==null ? !FileStamp.Same(displayed,result.Stamp) :
               !FileStamp.Same(displayed,restored.Stamp)||!restored.Matches(result))
                throw new FileChangedException(path);
            return result;
        }
        public bool Matches(FileFingerprint other) {
            return other!=null && Stamp.SameFile(other.Stamp) && digest.SequenceEqual(other.digest);
        }
        internal bool SameBytes(FileFingerprint other) {
            return other!=null&&Stamp.Length==other.Stamp.Length&&digest.SequenceEqual(other.digest);
        }
        internal bool MatchesMove(FileFingerprint other) {
            // A cross-volume move creates a new object. Accept only the
            // complete verified contents, then bind history to its new ID.
            return other!=null&&Stamp.Length==other.Stamp.Length&&
                (!Stamp.SameVolume(other.Stamp)||Stamp.SameFile(other.Stamp))&&digest.SequenceEqual(other.digest);
        }
        public bool Matches(string path) {
            try {
                return Matches(Read(path));
            } catch(IOException) {return false;} catch(UnauthorizedAccessException) {return false;}
        }
    }
    sealed class RecycleUnavailableException : IOException {
        public RecycleUnavailableException() : base("這個磁碟不提供本程式可確認的資源回收桶；未刪除檔案。") {}
    }

    class ConfirmedFiles {
        readonly Dictionary<string,FileFingerprint> confirmed=new Dictionary<string,FileFingerprint>(StringComparer.OrdinalIgnoreCase);
        public ConfirmedFiles(IEnumerable<string> paths):this(paths,null) {}
        public ConfirmedFiles(IEnumerable<string> paths,IDictionary<string,FileStamp> selected) {
            foreach(string path in paths) {
                try {
                    FileStamp picked;
                    if(selected==null)confirmed[path]=FileFingerprint.Read(path);
                    else if(selected.TryGetValue(path,out picked)&&picked!=null) {
                        // Match the handle used to hash the file, not a later path lookup.
                        var candidate=FileFingerprint.Read(path);
                        if(FileStamp.Same(picked,candidate.Stamp))confirmed[path]=candidate;
                    }
                }
                catch(IOException) {} catch(UnauthorizedAccessException) {}
            }
        }
        public FileFingerprint Verify(string path) {
            FileFingerprint original;
            if(!confirmed.TryGetValue(path,out original)||!original.Matches(FileFingerprint.Read(path)))throw new FileChangedException(path);
            return original;
        }
    }

    // The confirmation list fixes the maximum permission for each path.
    sealed class BatchDeletePlan : ConfirmedFiles {
        readonly HashSet<string> permanent;
        readonly Func<string,bool> canRecycle;
        public BatchDeletePlan(IEnumerable<string> paths,Func<string,bool> canRecycle):this(paths,canRecycle,null) {}
        public BatchDeletePlan(IEnumerable<string> paths,Func<string,bool> canRecycle,IDictionary<string,FileStamp> selected):base(paths,selected) {
            this.canRecycle=canRecycle;
            permanent=new HashSet<string>(paths.Where(p=>!canRecycle(p)),StringComparer.OrdinalIgnoreCase);
        }
        public int PermanentCount {get{return permanent.Count;}}
        public bool IsPermanent(string path) {return permanent.Contains(path);}
        public FileRecord Execute(FileJournal journal,string path,string[] catalog) {
            bool direct=!canRecycle(path);
            if(direct&&!IsPermanent(path))return null;
            var verified=Verify(path);
            try {return journal.DeleteConfirmed(path,catalog,direct,verified);}
            catch(RecycleUnavailableException) {return null;}
        }
    }

    sealed class FileJournal {
        public Func<string,bool> CanRecycleCopy;
        readonly Func<string,string> recycle;
        readonly Action<string,string> restore,move;
        internal Func<string,string,FileStamp,FileStamp> CheckedMove;
        internal Func<string,FileStamp,string> CheckedRecycle;
        internal Action<string,string,FileStamp> CheckedRestore;
        string RecycleExpected(string path,FileRecord record) {
            return CheckedRecycle==null?recycle(path):CheckedRecycle(path,record.MoveSource);
        }
        FileStamp MoveExpected(string source,string target,FileStamp stamp) {
            if(CheckedMove!=null)return CheckedMove(source,target,stamp);
            move(source,target);
            return FileStamp.ReadPhysical(target);
        }
        readonly List<FileRecord> undo=new List<FileRecord>(),redo=new List<FileRecord>();
        FileRecord partialBatch;
        public FileJournal(Func<string,string> recycle,Action<string,string> restore,Action<string,string> move) { this.recycle=recycle; this.restore=restore; this.move=move; }
        public static void Vacant(string path) { if(File.Exists(path)||Directory.Exists(path)) throw FileAccessCheck.Error(183,path,null); }
        static string SafeOutputLeaf(string source) {
            string raw=source??"";
            int sep=raw.LastIndexOfAny(new[]{'\\','/'});
            string leaf=sep>=0?raw.Substring(sep+1):raw;
            char[] invalid=Path.GetInvalidFileNameChars();
            var sb=new System.Text.StringBuilder(leaf.Length);
            for(int i=0;i<leaf.Length;i++) {
                char ch=leaf[i];
                sb.Append(ch<32||Array.IndexOf(invalid,ch)>=0?'_':ch);
            }
            string clean=sb.ToString().Trim().TrimEnd('.',' ');
            if(String.IsNullOrEmpty(clean))clean="file";
            if(RenamePolicy.IsWindowsDeviceName(clean))clean="_"+clean;
            return clean;
        }
        public static string Destination(string source,string folder) {
            folder=Path.GetFullPath(folder);
            if(!Directory.Exists(folder)) throw new DirectoryNotFoundException("請先建立並在選項指定目的資料夾："+folder);
            bool archiveEntry=ArchiveSource.IsEntry(source);
            if(!archiveEntry && String.Equals(Path.GetDirectoryName(Path.GetFullPath(source)).TrimEnd(Path.DirectorySeparatorChar),folder.TrimEnd(Path.DirectorySeparatorChar),StringComparison.OrdinalIgnoreCase)) throw new IOException("目的資料夾與原資料夾相同。");
            string leaf=archiveEntry?SafeOutputLeaf(source):Path.GetFileName(source);
            string name=Path.GetFileNameWithoutExtension(leaf),ext=Path.GetExtension(leaf),path=Path.Combine(folder,leaf);
            for(int i=1;File.Exists(path)||Directory.Exists(path);i++) { if(i>100000) throw new IOException("同名檔案過多。"); path=Path.Combine(folder,name+" ("+i+")"+ext); }
            return path;
        }
        public static string CopyDestination(string source,string materialized,string folder) {
            // Lazy PDF entries have virtual .png names. Only the lease knows
            // if this page was exported losslessly as an embedded JPEG.
            if(PdfSource.IsEntry(source))
                source=Path.ChangeExtension(source,Path.GetExtension(materialized));
            return Destination(source,folder);
        }
        // S and "Copy this image" publish a visible file. Batch export uses ExportBatch.
        static void CopyVisible(string from,string to,FileRecord record) {
            Vacant(to); string temp=Path.Combine(Path.GetDirectoryName(to),".blinkview-"+Guid.NewGuid().ToString("N")+".tmp");
            try {
                File.Copy(from,temp,false);
                FileAttributes attributes=File.GetAttributes(temp);
                if((attributes&FileAttributes.Hidden)!=0) {
                    attributes&=~FileAttributes.Hidden;
                    File.SetAttributes(temp,attributes==0?FileAttributes.Normal:attributes);
                }
                record.Capture(temp);
                File.Move(temp,to);
            } finally {
                // A read-only source can also leave a read-only staging file.
                if(File.Exists(temp)) {
                    FileAttributes attributes=File.GetAttributes(temp);
                    if((attributes&FileAttributes.ReadOnly)!=0)File.SetAttributes(temp,FileAttributes.Normal);
                    File.Delete(temp);
                }
            }
        }
        public FileRecord Execute(FileAction action,string source,string folder,string[] catalog,int position,bool recordHistory=true) {
            return ExecuteVerified(action,source,folder,catalog,position,recordHistory,null);
        }
        public FileRecord ExecuteVerified(FileAction action,string source,string folder,string[] catalog,int position,bool recordHistory,FileFingerprint expected) {
            bool archiveEntry=ArchiveSource.IsEntry(source);
            if(!archiveEntry)source=Path.GetFullPath(source);
            var record=new FileRecord {Action=action,Source=source,Position=position};
            if(archiveEntry) {
                if(action!=FileAction.Copy)throw new IOException("封存檔內圖片為唯讀。");
                using(var lease=ArchiveSource.Materialize(source)) {
                    record.Destination=CopyDestination(source,lease.Path,folder);
                    CopyVisible(lease.Path,record.Destination,record);
                }
            } else {
                File.GetAttributes(source);
                if(action==FileAction.Delete) {
                    record.BeforeRecycle(source,expected);
                    record.Recycled=RecycleExpected(source,record);
                }
                else {
                    if(action==FileAction.Move&&expected==null)expected=FileFingerprint.Read(source);
                    record.Destination=Destination(source,folder);
                    if(action==FileAction.Copy) {
                        CopyVisible(source,record.Destination,record);
                    } else {
                        // Resolving a free destination can take time on a network share.
                        if(expected==null)throw new FileChangedException(source);
                        FileAccessCheck.Verify(source,expected.Stamp);
                        var delivered=MoveExpected(source,record.Destination,expected.Stamp);
                        record.CaptureMove(record.Destination,expected,delivered);
                    }
                }
            }
            if(recordHistory)Remember(record);
            return record;
        }

        public FileRecord ExecutePermanentDelete(string source,string[] catalog,int position,FileFingerprint expected=null) {
            source=Path.GetFullPath(source);
            if(ArchiveSource.IsEntry(source))throw new IOException("封存檔內圖片為唯讀。");
            var record=new FileRecord {Action=FileAction.Delete,Permanent=true,Source=source,Position=position};
            File.GetAttributes(source);
            VerifiedFile.Delete(source,(expected??FileFingerprint.Read(source)).Stamp);
            return record;
        }
        internal FileRecord DeleteConfirmed(string source,string[] catalog,bool permanent,FileFingerprint verified) {
            var record=new FileRecord {Action=FileAction.Delete,Source=source,Position=-1,Permanent=permanent};
            record.BeforeRecycle(source,verified);
            if(permanent)VerifiedFile.Delete(source,verified.Stamp);else record.Recycled=RecycleExpected(source,record);
            return record;
        }

        public FileRecord Rename(string source,string destination,string[] catalog,int position) {
            return RenameVerified(source,destination,catalog,position,null);
        }
        public FileRecord RenameVerified(string source,string destination,string[] catalog,int position,FileFingerprint expected) {
            var record=new FileRecord {Action=FileAction.Rename,Source=source,Destination=destination,Position=position};
            var before=expected??FileFingerprint.Read(source);
            record.CaptureMove(destination,before,VerifiedFile.Move(source,destination,before.Stamp,false));
            Remember(record);
            return record;
        }

        void Remember(FileRecord record) {
            if(partialBatch!=null) {
                undo.Remove(partialBatch);
                partialBatch.Batch=partialBatch.Batch.Where(item=>item.Applied).ToArray();
                if(partialBatch.Batch.Length>0)undo.Add(partialBatch);
                partialBatch=null;
            }
            if(record.Action==FileAction.Copy && CanRecycleCopy!=null)
                record.CopyUndoUnavailable=record.Batch==null?!CanRecycleCopy(record.Destination)
                    :record.Batch.Any(item=>!CanRecycleCopy(item.Destination));
            if(!record.CopyUndoUnavailable)undo.Add(record);
            while(undo.Count>100)undo.RemoveAt(0);
            redo.Clear();
        }

        public FileFingerprint RestoredImage(string path,FileStamp displayed) {
            var recent=partialBatch??(redo.Count==0?null:redo[redo.Count-1]);
            return recent==null||recent.Action!=FileAction.Delete?null:recent.RestoredImage(path,displayed);
        }
        public FileRecord PendingRotation(bool forward) {
            var stack=forward?redo:undo;
            if(partialBatch!=null||stack.Count==0)return null;
            var r=stack[stack.Count-1];
            return r.Action==FileAction.Rotate?r:null;
        }
        static void Rebind(List<FileRecord> stack,string path,FileFingerprint before,FileFingerprint after,FileRecord skip) {
            for(int i=stack.Count-1;i>=0;i--)
                if(stack[i].RebindEnd(path,before,after,skip))break;
        }
        // Only advance the history after the writer (or the view transform) succeeded.
        public void CommitRotation(FileRecord r,FileFingerprint before,FileFingerprint after,bool? forward) {
            if(before!=null) {
                Rebind(undo,r.Source,before,after,r);
                Rebind(redo,r.Source,before,after,r);
            }
            r.RotationStamp=after;
            if(!forward.HasValue){Remember(r);return;}
            if(PendingRotation(forward.Value)!=r)throw new InvalidOperationException();
            var stack=forward.Value?redo:undo;
            stack.RemoveAt(stack.Count-1);
            (forward.Value?undo:redo).Add(r);
        }

        public FileRecord AddBatch(FileRecord[] records) {
            if(records.Length==0)return null;
            var batch=new FileRecord {Action=records[0].Action,Batch=records};
            Remember(batch);
            return batch;
        }

        public static string[] RestorePaths(string[] paths,string[] original,ISet<string> restored) {
            var present=new HashSet<string>(paths,PicturePath.Comparer);
            var positions=new Dictionary<string,int>(PicturePath.Comparer);
            var missing=new List<string>();
            for(int i=0;i<original.Length;i++) {
                positions[original[i]]=i;
                if(restored.Contains(original[i])&&!present.Contains(original[i]))missing.Add(original[i]);
            }
            if(missing.Count==0)return paths;
            var merged=new List<string>(paths.Length+missing.Count);
            int next=0;
            foreach(var path in paths) {
                int position;
                if(!positions.TryGetValue(path,out position))position=original.Length;
                while(next<missing.Count&&positions[missing[next]]<position)merged.Add(missing[next++]);
                merged.Add(path);
            }
            while(next<missing.Count)merged.Add(missing[next++]);
            return merged.ToArray();
        }

        void RestoreExpected(FileRecord record,string target) {
            Vacant(target);
            var proof=record.VerifiedMove(record.Recycled);
            if(CheckedRestore==null)restore(record.Recycled,target);
            else CheckedRestore(record.Recycled,target,proof.Stamp);
            record.AfterRestore(target);
        }
        void Change(FileRecord record,bool apply) {
            if(record.Action==FileAction.Copy) {
                if(apply) {
                    RestoreExpected(record,record.Destination);
                } else {
                    record.BeforeRecycle(record.Destination,record.VerifiedMove(record.Destination));
                    record.Recycled=RecycleExpected(record.Destination,record);
                }
            } else if(record.Action==FileAction.Move||record.Action==FileAction.Rename) {
                string source=apply?record.Source:record.Destination;
                string target=apply?record.Destination:record.Source;
                if(record.Action==FileAction.Move||!PicturePath.Comparer.Equals(source,target))Vacant(target);
                var previous=record.PreviousEnd;
                var verified=record.VerifiedMove(source);
                var receipt=record.Action==FileAction.Move?MoveExpected(source,target,verified.Stamp):
                    VerifiedFile.Move(source,target,verified.Stamp,false);
                record.CaptureMove(target,verified,receipt);
                Rebind(apply?redo:undo,target,previous,record.CurrentEnd,record);
            } else if(apply) {
                var proof=record.VerifiedMove(record.Source);
                record.BeforeRecycle(record.Source,proof);
                record.Recycled=RecycleExpected(record.Source,record);
            } else {
                RestoreExpected(record,record.Source);
            }
            record.Applied=apply;
        }

        void ChangeBatch(FileRecord batch,bool apply,Action<FileRecord> changed) {
            var records=apply?batch.Batch:batch.Batch.Reverse();
            foreach(var record in records) {
                if(record.Applied==apply)continue;
                try {Change(record,apply);}
                catch(Exception ex) {
                    if(batch.Batch.Any(item=>item.Applied)&&batch.Batch.Any(item=>!item.Applied))partialBatch=batch;
                    int completed=batch.Batch.Count(item=>item.Applied==apply);
                    throw new IOException((apply?"整批重做":"整批復原")+"已完成 "+completed+" / "+batch.Batch.Length+"，剩餘 "+(batch.Batch.Length-completed)+
                        "。處理下列問題後再按 "+(apply?"Ctrl+Y":"Ctrl+Z")+"。\n"+ex.Message,ex);
                }
                if(changed!=null)changed(record);
            }
            partialBatch=null;
        }

        FileRecord ChangeHistory(bool apply,Action<FileRecord> changed) {
            var from=apply?redo:undo;
            var to=apply?undo:redo;
            var record=partialBatch??(from.Count==0?null:from[from.Count-1]);
            if(record==null)return null;
            if(record.Action==FileAction.Rotate)return null;
            if(record.Batch!=null)ChangeBatch(record,apply,changed);
            else {
                Change(record,apply);
                if(changed!=null)changed(record);
            }
            if(from.Remove(record))to.Add(record);
            return record;
        }
        public FileRecord Undo(Action<FileRecord> changed=null) {return ChangeHistory(false,changed);}
        public FileRecord Redo(Action<FileRecord> changed=null) {return ChangeHistory(true,changed);}
    }
}
