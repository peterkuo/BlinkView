using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
namespace BlinkView {
    static class FileJournalChecks {
        static void Check(bool condition,string name) { if(!condition) throw new Exception("File journal: "+name); }
        public static void Run() {
            string root=Path.Combine(Path.GetTempPath(),"BlinkView-journal-"+Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            try {
                string dest=Path.Combine(root,"dest"),trash=Path.Combine(root,"trash"); Directory.CreateDirectory(dest); Directory.CreateDirectory(trash);
                Func<string,string> recycle=p=> { string t=Path.Combine(trash,Guid.NewGuid().ToString("N")); File.Move(p,t); return t; };
                var journal=new FileJournal(recycle,File.Move,File.Move);
                string a=Path.Combine(root,"a.jpg"); File.WriteAllText(a,"original");
                string collision=Path.Combine(dest,"a.jpg"); File.WriteAllText(collision,"existing");
                var r=journal.Execute(FileAction.Copy,a,dest,new [] {a},0);
                Check(r.Destination!=collision && File.ReadAllText(collision)=="existing" && File.Exists(a),"collision suffix and source retained");
                journal.Undo(); Check(!File.Exists(r.Destination) && File.Exists(a),"copy undo only removes own copy");
                File.WriteAllText(a,"source changed later"); journal.Redo(); Check(File.ReadAllText(r.Destination)=="original","redo restores exact copied content");
                File.WriteAllText(r.Destination,"externally edited"); bool failed=false;
                try { journal.Undo(); } catch(IOException) { failed=true; } Check(failed && File.Exists(r.Destination),"external edit refuses destructive undo");
                journal=new FileJournal(recycle,File.Move,File.Move);
                r=journal.Execute(FileAction.Move,a,dest,new [] {a},0); Check(!File.Exists(a) && File.Exists(r.Destination),"move");
                File.WriteAllText(a,"new occupant"); failed=false; try { journal.Undo(); } catch(IOException) { failed=true; }
                Check(failed && File.ReadAllText(a)=="new occupant" && File.Exists(r.Destination),"undo conflict preserves both");
                File.Delete(a); journal.Undo(); Check(File.Exists(a) && !File.Exists(r.Destination),"move undo retry"); journal.Redo(); Check(!File.Exists(a),"move redo"); journal.Undo();
                r=journal.Execute(FileAction.Delete,a,null,new [] {a},0); Check(!File.Exists(a) && File.Exists(r.Recycled),"recycle");
                journal.Undo(); Check(File.Exists(a),"restore delete"); journal.Redo(); Check(!File.Exists(a),"redo delete"); journal.Undo();
                var shown=FileStamp.ReadPhysical(a);
                var proof=journal.RestoredImage(a,shown);
                Check(proof!=null,"identity of restored delete");
                var modified=File.GetLastWriteTimeUtc(a);
                File.SetAttributes(a,File.GetAttributes(a)|FileAttributes.Hidden);
                Check(proof.Matches(FileFingerprint.ReadDisplayed(a,shown,proof)),"delayed metadata after restore");
                File.SetAttributes(a,FileAttributes.Normal);
                File.WriteAllText(a,"source changed Later");
                File.SetLastWriteTimeUtc(a,modified);
                failed=false;
                try {FileFingerprint.ReadDisplayed(a,shown,proof);}catch(FileChangedException){failed=true;}
                Check(failed,"same size in-place edit after undo must fail");
                journal.Execute(FileAction.Copy,a,dest,new [] {a},0); Check(journal.Redo()==null,"new operation clears redo");
                var denied=new FileJournal(p=> { throw new IOException("recycling unavailable"); },File.Move,File.Move);
                failed=false; try { denied.Execute(FileAction.Delete,a,null,new [] {a},0); } catch(IOException) { failed=true; }
                Check(failed && File.Exists(a) && denied.Undo()==null,"failed operation leaves source and journal intact");
                failed=false; try { FileJournal.Destination(a,root); } catch(IOException) { failed=true; } Check(failed,"same folder rejected");
                CheckCopyAttributes(root,dest,recycle);
                CheckBatches(root,dest,recycle);
                CheckReviewHistory(root,dest,recycle);
                CheckRenameChain(Path.Combine(root,"chain"),recycle,false);
                CheckRenameChain(Path.Combine(root,"replaced"),recycle,true);
                CheckSparseViews(root);
            } finally { Directory.Delete(root,true); }
        }
        static void CheckRenameChain(string folder,Func<string,string> recycle,bool replace) {
            Directory.CreateDirectory(folder);
            string a=Path.Combine(folder,"a.bmp"),b=Path.Combine(folder,"b.bmp"),c=Path.Combine(folder,"c.bmp");
            var journal=new FileJournal(recycle,File.Move,File.Move);
            using(var image=new System.Drawing.Bitmap(24,16))image.Save(a,System.Drawing.Imaging.ImageFormat.Bmp);
            var start=new FileRecord {Source=a,Action=FileAction.Rotate,QuarterTurns=1};
            var last=new FileRecord {Source=c,Action=FileAction.Rotate,QuarterTurns=1};
            Action<FileRecord,bool?> turn=(record,forward)=>{
                var before=FileFingerprint.Read(record.Source);
                if(forward.HasValue)Check(journal.PendingRotation(forward.Value)==record&&
                    record.RotationStamp.Matches(before),"rotation identity across renames");
                ImageDirectionWriter.Save(record.Source,forward==false?3:1);
                journal.CommitRotation(record,before,FileFingerprint.Read(record.Source),forward);
            };
            // A turn on each end exercises both directions of the rename chain.
            if(!replace)turn(start,null);
            var first=journal.Rename(a,b,new[]{a},0);
            if(replace) {
                string original=Path.Combine(folder,"original.bmp");
                File.Move(b,original);
                using(var image=new System.Drawing.Bitmap(24,16)) {
                    image.SetPixel(0,0,System.Drawing.Color.Red);
                    image.Save(b,System.Drawing.Imaging.ImageFormat.Bmp);
                }
                File.SetLastWriteTimeUtc(b,File.GetLastWriteTimeUtc(original));
                Check(FileStamp.Same(FileStamp.Read(original),FileStamp.Read(b)),"replacement matches length and time");
            }
            var second=journal.Rename(b,c,new[]{b},0);
            turn(last,null);turn(last,false);
            Check(journal.Undo()==second&&File.Exists(b),"undo second rename after rotation");
            if(replace) {
                bool rejected=false;
                try {journal.Undo();}catch(FileChangedException){rejected=true;}
                Check(rejected&&!File.Exists(a)&&File.Exists(b)&&first.Applied,"external replacement breaks rename chain");
                return;
            }
            Check(journal.Undo()==first&&File.Exists(a),"undo first rename after rotation");
            turn(start,false);turn(start,true);
            Check(journal.Redo()==first&&File.Exists(b),"redo first rename after rotation");
            Check(journal.Redo()==second&&File.Exists(c),"redo second rename after rotation");
            turn(last,true);
        }
        static void CheckSparseViews(string root) {
            var paths=Enumerable.Range(0,80).Select(i=>Path.Combine(root,i+".png")).ToArray();
            var append=Path.Combine(root,"appended.png");
            var random=new Random(1403);
            for(int trial=0;trial<240;trial++) {
                int count=1+trial%paths.Length;
                var order=paths.OrderBy(p=>random.Next()).Take(count).ToArray();
                var removed=new HashSet<string>(order,PicturePath.Comparer);
                var view=new FileView();
                var remaining=view.Remove(paths,removed).Concat(new[]{append}).ToArray();
                var partial=new HashSet<string>(order.Take(count/2),PicturePath.Comparer);
                var actual=view.Restore(remaining,partial);
                Check(actual.SequenceEqual(FileJournal.RestorePaths(remaining,paths,partial)),"partial undo order "+trial);
                var full=view.Restore(actual,removed);
                Check(full.SequenceEqual(paths.Concat(new[]{append})),"restored relative order "+trial);
                Check(view.Remove(full,removed).SequenceEqual(remaining),"redo content "+trial);
            }
            var strip=new FileView();
            var remove=new HashSet<string>(paths.Take(3).Concat(paths.Skip(78)),PicturePath.Comparer);
            var rest=strip.Remove(paths,remove).Concat(new[]{append}).ToArray();
            foreach(string path in remove.Reverse())rest=strip.Restore(rest,new HashSet<string>{path});
            Check(rest.SequenceEqual(paths.Concat(new[]{append})),"sparse restore both ends");
            var history=new RecentFolders(Path.Combine(root,"offline.txt"));
            var offline=Path.Combine(root,"unmounted");
            history.Put(offline,false,Path.Combine(offline,"page.png"));
            history.PutArchive(offline+".cbz",Path.Combine(offline+".cbz","photo.png"));
            Check(history.ListRecent(10).Length==2,"recent menu does not filter unavailable sources");
            string drive=Path.GetPathRoot(Path.GetFullPath(root));
            history.Put(drive,false,paths[0]);
            Check(history.ListRecent(1).Single().TargetPath==drive&&history.Get(drive,false)==paths[0],"recent drive root changed");
            history.Put(drive,true,paths[1]);
            Check(history.ListRecent(1).Single().TargetPath==drive&&history.Get(drive,true)==paths[1],"recursive drive root changed");
        }
        static void CheckReviewHistory(string root,string dest,Func<string,string> recycle) {
            var journal=new FileJournal(recycle,File.Move,File.Move);
            string a=Path.Combine(root,"portrait.png"),b=Path.Combine(root,"trip.png");
            using(var bmp=new System.Drawing.Bitmap(24,16))bmp.Save(a,System.Drawing.Imaging.ImageFormat.Png);
            journal.Rename(a,b,new[]{a},0);
            var rotation=new FileRecord {Source=b,Action=FileAction.Rotate,QuarterTurns=1};
            Action<bool?> turn=forward=>{
                var before=FileFingerprint.Read(b);
                ImageDirectionWriter.Save(b,forward==false?3:1);
                journal.CommitRotation(rotation,before,FileFingerprint.Read(b),forward);
            };
            turn(null);turn(false);
            Check(journal.Undo().Action==FileAction.Rename&&File.Exists(a),"undo rename after saved rotation");
            journal.Redo();
            Check(journal.PendingRotation(true)==rotation&&rotation.RotationStamp.Matches(b),"redo rotation after rename");
            turn(true);turn(false);
            journal.CanRecycleCopy=p=>false;
            var denied=journal.Execute(FileAction.Copy,b,dest,new[]{b},0);
            Check(denied.CopyUndoUnavailable,"unavailable single undo not advertised");
            var batch=journal.AddBatch(new[]{journal.Execute(FileAction.Copy,b,dest,new[]{b},0,false)});
            Check(batch.CopyUndoUnavailable&&journal.Undo().Action==FileAction.Rename&&File.Exists(a)&&
                File.Exists(denied.Destination)&&File.Exists(batch.Batch[0].Destination),"unavailable copy did not block earlier undo");
            string storage=Path.Combine(root,"recent.txt");
            var older=new RecentFolders(storage);var active=new RecentFolders(storage);
            older.Put(root,false,a);
            long pending=DateTime.UtcNow.Ticks;
            using(File.Open(storage,FileMode.Open,FileAccess.Read,FileShare.Read))
                Check(!active.Clear(),"locked history must report failure");
            Check(active.Get(root,false)==a&&active.Clear(),"retry history clear");
            older.PutObserved(root,false,a,pending,false);
            older.PutPosition(root,false,new RecentFolders.ReadingPosition{Page=a},pending);
            Check(active.Get(root,false)==null&&File.ReadAllLines(storage).Length==1,"late history write rejected");
            older.PutObserved(root,false,a,DateTime.UtcNow.AddSeconds(1).Ticks,false);
            Check(active.Get(root,false)==a,"new navigation after clear");
        }
        static void CheckCopyAttributes(string root,string dest,Func<string,string> recycle) {
            var journal=new FileJournal(recycle,File.Move,File.Move);
            string source=Path.Combine(root,"hidden.jpg"),existing=Path.Combine(dest,"hidden.jpg");
            File.WriteAllText(source,"hidden image");File.WriteAllText(existing,"existing");
            File.SetAttributes(source,FileAttributes.Hidden|FileAttributes.ReadOnly|FileAttributes.Archive);
            string copy=null;
            try {
                var before=File.GetAttributes(source);
                var record=journal.Execute(FileAction.Copy,source,dest,new[]{source},0);
                copy=record.Destination;
                Check(File.GetAttributes(source)==before&&File.ReadAllText(source)=="hidden image","hidden source unchanged");
                Check(copy!=existing&&File.ReadAllText(existing)=="existing","hidden copy collision");
                Check(File.GetAttributes(copy)==(before&~FileAttributes.Hidden)&&File.ReadAllText(copy)=="hidden image","only Hidden cleared");
                var batch=ExportBatch.Run(new[]{source,existing},Directory.CreateDirectory(Path.Combine(root,"batch-copies")).FullName,
                    System.Threading.CancellationToken.None,null);
                Check(batch.Completed.Count==2&&batch.Failed==0&&batch.Completed.All(r=>File.ReadAllText(r.Source)==File.ReadAllText(r.Destination)),
                    "batch copy kept distinct files");
                Check(File.GetAttributes(source)==before&&!Directory.EnumerateFiles(dest,".blinkview-*.tmp").Any(),"source attributes and staging cleanup");
            } finally {
                File.SetAttributes(source,FileAttributes.Normal);
                if(File.Exists(copy))File.SetAttributes(copy,FileAttributes.Normal);
            }
        }
        static void CheckBatches(string folder,string destination,Func<string,string> recycle) {
            string a=Path.Combine(folder,"batch-a.jpg"),b=Path.Combine(folder,"batch-b.jpg"),c=Path.Combine(folder,"untouched.jpg");
            File.WriteAllText(a,"a");File.WriteAllText(b,"b");File.WriteAllText(c,"c");
            var paths=new[]{a,b,c};
            var journal=new FileJournal(recycle,File.Move,File.Move);
            var first=journal.Execute(FileAction.Move,a,destination,paths,0,recordHistory:false);
            var second=journal.Execute(FileAction.Move,b,destination,paths,1,recordHistory:false);
            first.WasPicked=second.WasPicked=true;
            var batch=journal.AddBatch(new[]{first,second});

            File.WriteAllText(a,"collision");
            var changed=new List<FileRecord>();
            bool failed=false;
            try {journal.Undo(changed.Add);} catch(IOException ex) {failed=ex.Message.Contains("1 / 2");}
            Check(failed&&changed.SequenceEqual(new[]{second})&&!second.Applied&&first.Applied,"partial move undo reports the restored item");
            Check(File.ReadAllText(a)=="collision"&&File.Exists(first.Destination)&&File.ReadAllText(b)=="b","move conflict preserves both files");
            Check(journal.Redo()==batch&&second.Applied&&!File.Exists(b),"opposite command replays only the restored item");
            changed.Clear();
            try {journal.Undo(changed.Add);} catch(IOException) {}
            Check(changed.SequenceEqual(new[]{second}),"batch can become partial again after reversal");
            File.Delete(a);changed.Clear();
            Check(journal.Undo(changed.Add)==batch&&changed.SequenceEqual(new[]{first}),"same direction only retries unfinished undo");
            Check(File.ReadAllText(a)=="a"&&File.ReadAllText(b)=="b"&&File.Exists(c)&&first.WasPicked,"whole batch leaves untouched records and picks intact");

            File.WriteAllText(second.Destination,"another file");
            changed.Clear();
            try {journal.Redo(changed.Add);} catch(IOException) {}
            Check(changed.SequenceEqual(new[]{first})&&!File.Exists(a)&&File.Exists(b),"partial redo reports only successful moves");
            Check(journal.Undo()==batch&&File.Exists(a)&&File.ReadAllText(second.Destination)=="another file","reverse partial redo preserves conflicting destination");
            File.Delete(second.Destination);

            var originals=new[]{a,b};
            journal=new FileJournal(recycle,File.Move,File.Move);
            var recycled=originals.Select((path,at)=>journal.Execute(FileAction.Delete,path,null,paths,at,recordHistory:false)).ToArray();
            batch=journal.AddBatch(recycled);
            Check(originals.All(path=>!File.Exists(path))&&File.Exists(c),"only completed recycle entries are in the batch");
            Check(journal.Undo()==batch&&originals.All(File.Exists)&&journal.Undo()==null,"one undo restores both recycled files");
            Check(journal.Redo()==batch&&recycled.All(r=>r.Applied&&!File.Exists(r.Source)&&File.Exists(r.Recycled)),"one redo recycles both files again");

            var restored=new HashSet<string>(new[]{a,b},StringComparer.OrdinalIgnoreCase);
            var appended=Path.Combine(folder,"appended.jpg");
            Check(FileJournal.RestorePaths(new[]{c,appended},paths,restored).SequenceEqual(new[]{a,b,c,appended}),"restore keeps the original source sequence and appended files");
            Check(FileJournal.RestorePaths(new[]{a,c,appended},paths,restored).SequenceEqual(new[]{a,b,c,appended}),"restore skips files already present in the source list");
        }
    }
}
