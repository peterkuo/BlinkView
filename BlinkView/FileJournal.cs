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
        public string AdvanceRotation(string path,FileFingerprint before,FileFingerprint after) {
            if(Batch!=null) {
                foreach(var item in Batch)item.AdvanceRotation(path,before,after);
                return path;
            }
            if(Action==FileAction.Rotate) {
                if(RotationStamp!=null&&PicturePath.Comparer.Equals(Source,path)&&RotationStamp.Matches(before))
                    RotationStamp=after;
                return path;
            }
            // Destination is the live path for an applied rename, move or copy.
            // Rebase only the verified predecessor, never an external edit.
            string live=Applied?Destination:Source;
            if((!Applied&&Action==FileAction.Copy)||!PicturePath.Comparer.Equals(live,path))return path;
            if(fingerprint==null||!fingerprint.Matches(before))return Action==FileAction.Rename?null:path;
            fingerprint=after;
            if(Action==FileAction.Rename)return Applied?Source:Destination;
            return path;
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
        public void VerifyConfirmation(FileFingerprint expected) {
            if(!expected.Matches(fingerprint)||!FileStamp.Same(expected.Stamp,fingerprint.Stamp))throw new FileChangedException(Source);
        }
        public void Verify(string path) {
            if(fingerprint==null || !fingerprint.Matches(path)) throw new FileChangedException(path);
        }
    }
    sealed class FileChangedException : IOException {
        public FileChangedException(string path) : base("檔案已遺失或被外部修改，停止操作："+path) {}
    }
    sealed class FileFingerprint {
        public FileStamp Stamp {get; private set;}
        byte[] digest;
        public static FileFingerprint Read(string path) {
            var result=new FileFingerprint();
            using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.SequentialScan))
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
        public ConfirmedFiles(IEnumerable<string> paths) {
            foreach(string path in paths) {
                try {confirmed[path]=FileFingerprint.Read(path);}
                catch(IOException) {} catch(UnauthorizedAccessException) {}
            }
        }
        public void Verify(string path) {
            FileFingerprint original;
            if(!confirmed.TryGetValue(path,out original)||!original.Matches(path))throw new FileChangedException(path);
        }
    }

    // The confirmation list fixes the maximum permission for each path.
    sealed class BatchDeletePlan : ConfirmedFiles {
        readonly HashSet<string> permanent;
        readonly Func<string,bool> canRecycle;
        public BatchDeletePlan(IEnumerable<string> paths,Func<string,bool> canRecycle):base(paths) {
            this.canRecycle=canRecycle;
            permanent=new HashSet<string>(paths.Where(p=>!canRecycle(p)),StringComparer.OrdinalIgnoreCase);
        }
        public int PermanentCount {get{return permanent.Count;}}
        public bool IsPermanent(string path) {return permanent.Contains(path);}
        public FileRecord Execute(FileJournal journal,string path,string[] catalog) {
            bool direct=!canRecycle(path);
            if(direct&&!IsPermanent(path))return null;
            Verify(path);
            try {return journal.DeleteConfirmed(path,catalog,direct);}
            catch(RecycleUnavailableException) {return null;}
        }
    }

    sealed class FileJournal {
        public Func<string,bool> CanRecycleCopy;
        readonly Func<string,string> recycle;
        readonly Action<string,string> restore,move;
        readonly List<FileRecord> undo=new List<FileRecord>(),redo=new List<FileRecord>();
        FileRecord partialBatch;
        public FileJournal(Func<string,string> recycle,Action<string,string> restore,Action<string,string> move) { this.recycle=recycle; this.restore=restore; this.move=move; }
        public static void Vacant(string path) { if(File.Exists(path)||Directory.Exists(path)) throw new IOException("目的位置已有同名檔案，未覆蓋："+path); }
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
        static void CopyVisible(string from,string to) {
            Vacant(to); string temp=Path.Combine(Path.GetDirectoryName(to),".blinkview-"+Guid.NewGuid().ToString("N")+".tmp");
            try {
                File.Copy(from,temp,false);
                FileAttributes attributes=File.GetAttributes(temp);
                if((attributes&FileAttributes.Hidden)!=0) {
                    attributes&=~FileAttributes.Hidden;
                    File.SetAttributes(temp,attributes==0?FileAttributes.Normal:attributes);
                }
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
            bool archiveEntry=ArchiveSource.IsEntry(source);
            if(!archiveEntry)source=Path.GetFullPath(source);
            var record=new FileRecord {Action=action,Source=source,Position=position};
            if(archiveEntry) {
                if(action!=FileAction.Copy)throw new IOException("封存檔內圖片為唯讀。");
                using(var lease=ArchiveSource.Materialize(source)) {
                    record.Destination=CopyDestination(source,lease.Path,folder);
                    CopyVisible(lease.Path,record.Destination);
                }
                record.Capture(record.Destination);
            } else {
                File.GetAttributes(source);
                if(action==FileAction.Delete)record.Recycled=recycle(source);
                else {
                    record.Destination=Destination(source,folder);
                    if(action==FileAction.Copy)CopyVisible(source,record.Destination);else move(source,record.Destination);
                    record.Capture(record.Destination);
                }
            }
            if(recordHistory)Remember(record);
            return record;
        }

        public FileRecord ExecutePermanentDelete(string source,string[] catalog,int position) {
            source=Path.GetFullPath(source);
            if(ArchiveSource.IsEntry(source))throw new IOException("封存檔內圖片為唯讀。");
            var record=new FileRecord {Action=FileAction.Delete,Permanent=true,Source=source,Position=position};
            File.GetAttributes(source);
            File.Delete(source);
            if(File.Exists(source))throw new IOException("無法刪除檔案："+source);
            return record;
        }
        internal FileRecord DeleteConfirmed(string source,string[] catalog,bool permanent) {
            var record=new FileRecord {Action=FileAction.Delete,Source=source,Position=-1,Permanent=permanent};
            if(permanent)File.Delete(source);else record.Recycled=recycle(source);
            return record;
        }

        public FileRecord Rename(string source,string destination,string[] catalog,int position) {
            return RenameVerified(source,destination,catalog,position,null);
        }
        public FileRecord RenameVerified(string source,string destination,string[] catalog,int position,FileFingerprint expected) {
            var record=new FileRecord {Action=FileAction.Rename,Source=source,Destination=destination,Position=position};
            record.Capture(source);
            if(expected!=null)record.VerifyConfirmation(expected);
            RenamePolicy.Move(source,destination);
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
        // Walk out from the current path independently in each direction.
        // Only a verified rename can carry the rotation across a change of name.
        static void AdvanceRotations(List<FileRecord> stack,string path,FileFingerprint before,FileFingerprint after) {
            for(int i=stack.Count-1;i>=0&&path!=null;i--)
                path=stack[i].AdvanceRotation(path,before,after);
        }
        // Only advance the history after the writer (or the view transform) succeeded.
        public void CommitRotation(FileRecord r,FileFingerprint before,FileFingerprint after,bool? forward) {
            if(before!=null) {
                AdvanceRotations(undo,r.Source,before,after);
                AdvanceRotations(redo,r.Source,before,after);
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

        void Change(FileRecord record,bool apply) {
            if(record.Action==FileAction.Copy) {
                if(apply) {
                    Vacant(record.Destination);
                    restore(record.Recycled,record.Destination);
                    record.Capture(record.Destination);
                } else {
                    record.Verify(record.Destination);
                    record.Recycled=recycle(record.Destination);
                }
            } else if(apply) {
                record.Verify(record.Source);
                if(record.Action==FileAction.Delete)record.Recycled=recycle(record.Source);
                else {
                    if(record.Action==FileAction.Rename)RenamePolicy.Move(record.Source,record.Destination);
                    else {Vacant(record.Destination);move(record.Source,record.Destination);}
                    record.Capture(record.Destination);
                }
            } else {
                if(record.Action==FileAction.Rename) {
                    record.Verify(record.Destination);
                    RenamePolicy.Move(record.Destination,record.Source);
                } else {
                    Vacant(record.Source);
                    if(record.Action==FileAction.Delete)restore(record.Recycled,record.Source);
                    else {record.Verify(record.Destination);move(record.Destination,record.Source);}
                }
                record.Capture(record.Source);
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
