using System;
using System.Diagnostics;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
namespace BlinkView {
    sealed partial class Viewer {
        FolderChanges folderMonitor, folderWatchCheck;
        CancellationTokenSource folderSyncCancel;
        long folderNextCheck;
        int folderRetrySeconds;
        bool manualFolderRefresh;
        readonly DispatcherTimer folderSyncTimer=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(500) };
        void InitializeFolderSync() { folderSyncTimer.Tick+=delegate { SyncFolder(); };folderSyncTimer.Start(); }
        void StopFolderSync() {
            if(folderMonitor!=null) folderMonitor.Dispose();
            folderMonitor=null;
            if(folderSyncCancel!=null) folderSyncCancel.Cancel();
            folderSyncCancel=null;
            folderNextCheck=0;
            manualFolderRefresh=false;
            folderRetrySeconds=0;
            rotationWrites.Clear();
        }
        async void WatchFolder() {
            StopFolderSync();if(openedFolder==null || listSource!=null) return;
            var monitor=new FolderChanges(openedFolder,recursiveRoot!=null);
            folderMonitor=monitor;
            await CheckFolderWatch(monitor);
        }
        async Task<bool> CheckFolderWatch(FolderChanges monitor) {
            folderWatchCheck=monitor;
            try {
                await Task.Run(()=>monitor.CheckWatcher());
                if(folderMonitor!=monitor) return false;
                folderNextCheck=Stopwatch.GetTimestamp()+5*Stopwatch.Frequency;
                return true;
            } catch(Exception ex) {
                if(folderMonitor==monitor) RetryFolderSync(monitor,ex);
                return false;
            } finally {
                if(folderWatchCheck==monitor) folderWatchCheck=null;
            }
        }
        void RetryFolderSync(FolderChanges monitor,Exception error) {
            monitor.WatcherLost();
            if(folderRetrySeconds==0) {
                Notice(I18n.T("資料夾暫時無法同步，將自動重試。"));
                AppLog.Write("FolderSync","Folder synchronization will retry.",error);
            }
            folderRetrySeconds=folderRetrySeconds==0?2:Math.Min(15,folderRetrySeconds*2);
            folderNextCheck=Stopwatch.GetTimestamp()+folderRetrySeconds*Stopwatch.Frequency;
        }
        // Replacing the active checkpoint in a watched album must not rebuild
        // the catalog and queue another checkpoint. Ignore only a whole batch
        // containing that destination and its directly linked temp renames.
        // Keep mixed batches intact, including both ends of every rename.
        static bool OnlyPickCheckpoint(FolderChangeBatch batch,string checkpoint,string[] catalog) {
            if(batch.Overflow||String.IsNullOrEmpty(checkpoint)||
                !batch.Paths.Contains(checkpoint,StringComparer.OrdinalIgnoreCase))return false;
            string folder=Path.GetDirectoryName(checkpoint);
            foreach(string path in batch.Paths) {
                if(!String.Equals(path,checkpoint,StringComparison.OrdinalIgnoreCase)) {
                    // ReplaceFile can rename the prior destination to a
                    // ~RF...TMP as well as moving our stage into place.
                    if(!String.Equals(Path.GetDirectoryName(path),folder,StringComparison.OrdinalIgnoreCase)||
                        !path.EndsWith(".tmp",StringComparison.OrdinalIgnoreCase)||
                        !batch.Renames.Any(r=>
                            (PicturePath.Comparer.Equals(r.Key,path)&&PicturePath.Comparer.Equals(r.Value,checkpoint))||
                            (PicturePath.Comparer.Equals(r.Key,checkpoint)&&PicturePath.Comparer.Equals(r.Value,path))))return false;
                }
                // These names could also be directories in a recursive scan.
                if(Directory.Exists(path))return false;
                string child=path+Path.DirectorySeparatorChar;
                if(catalog.Any(p=>p.StartsWith(child,StringComparison.OrdinalIgnoreCase)))return false;
            }
            return true;
        }
        void RequestFolderRefresh() {
            // F5 needs directory enumeration, not a working change notification handle.
            manualFolderRefresh=true;
            folderMonitor.RefreshAll();
            SyncFolder();
        }
        async void SyncFolder() {
            if(!CanSyncFolder()) return;
            var monitor=folderMonitor;
            long now=Stopwatch.GetTimestamp();
            if(!manualFolderRefresh) {
                if(monitor.NeedsWatcher&&folderRetrySeconds>0&&now<folderNextCheck) return;
                if(monitor.NeedsWatcher||now>=folderNextCheck) {
                    if(!await CheckFolderWatch(monitor)||monitor!=folderMonitor||!CanSyncFolder()) return;
                }
            }
            bool manual=manualFolderRefresh;
            var batch=monitor.Take(manual);if(batch==null) return;
            manualFolderRefresh=false;
            // Cover changes between this scan and a later successful watcher attachment.
            if(manual&&monitor.NeedsWatcher)monitor.RefreshAll();
            if(!batch.Overflow && !String.IsNullOrEmpty(settings.MarkListPath) && batch.Paths.All(p=>PicturePath.Comparer.Equals(p,settings.MarkListPath)||(p.StartsWith(settings.MarkListPath+".",StringComparison.OrdinalIgnoreCase)&&p.EndsWith(".tmp",StringComparison.OrdinalIgnoreCase)))) return;
            string root=openedFolder;bool recursive=recursiveRoot!=null;int ticket=openVersion;
            var pendingBatch=batch;
            var checkpoint=autoPath;
            var expectedWrites=batch.Overflow?rotationWrites.ToArray():batch.Paths.Where(rotationWrites.ContainsKey)
                .Select(path=>new KeyValuePair<string,FileStamp>(path,rotationWrites[path])).ToArray();
            var snapshot=catalogFiles;var included=lastListOptions==null?settings.ScanExtensions():lastListOptions.FolderExtensions;var cancel=new CancellationTokenSource();folderSyncCancel=cancel;
            try {
                var scan=await Task.Run(()=> {
                    cancel.Token.ThrowIfCancellationRequested();
                    if(OnlyPickCheckpoint(batch,checkpoint,snapshot))return null;
                    // Rotate already refreshed its own pixels. Keep genuine edits, renames and removals.
                    var unchanged=new HashSet<string>(PicturePath.Comparer);
                    if(!batch.Overflow)foreach(var write in expectedWrites)
                        if(FileStamp.Same(write.Value,FileStamp.Read(write.Key)))unchanged.Add(write.Key);
                    batch=batch.Without(path=>JpegDirectionWriter.IsTemporary(path)||unchanged.Contains(path));
                    if(!batch.Overflow&&batch.Paths.Length==0)return null;
                    monitor.CheckRoot();
                    var partial=recursive && batch.Paths.Any(ArchiveSource.SupportsFolderExpand)?null:FolderDelta.TryApply(snapshot,batch,included,cancel.Token);
                    if(partial!=null) {
                        monitor.CheckRoot();
                        return partial;
                    }
                    Func<string,string[]> expandZip=zip=>ArchiveSource.ReadFolderZip(zip,recursive,included,cancel.Token,false,message=>{});
                    ScanResult found;
                    using(batch.Overflow?new ArchiveSource.RefreshScope():null)
                        found=FolderCatalog.Scan(root,recursive,included,new NaturalOrder(),cancel.Token,expandZip:expandZip);
                    var removed=batch.Paths.Where(PathAvailability.Missing).ToArray();
                    var presentFiles=new HashSet<string>(found.Files,PicturePath.Comparer);
                    found.Files=found.Files.Concat(snapshot.Where(p=>!presentFiles.Contains(p) && !removed.Any(r=>FolderChanges.Within(p,r)) && !PathAvailability.Missing(ArchiveSource.Container(p)) && (!ArchiveSource.IsEntry(p) || !batch.Touches(p)))).Distinct(PicturePath.Comparer).ToArray();
                    monitor.CheckRoot();
                    return found;
                },cancel.Token);
                if(cancel.IsCancellationRequested || ticket!=openVersion || folderMonitor!=monitor) return;
                if(fileBusy || scanning || arranging || catalogFiles!=snapshot) {
                    manualFolderRefresh|=manual;
                    monitor.Requeue(pendingBatch);
                    monitor.RefreshAll();
                    return;
                }
                foreach(var write in expectedWrites)rotationWrites.Remove(write.Key);
                if(scan==null) return;
                bool hadView=!awaitingPicture;var savedView=CaptureBrowse();
                var present=new HashSet<string>(scan.Files,PicturePath.Comparer);string preferred=batch.Renamed(current);
                FollowWatchedPickRenames(batch,present);
                if(preferred!=null && !present.Contains(preferred) && catalogOptions.Pairing==RawPairMode.Separate) {
                    // Prefer the following surviving image, then the preceding one.
                    preferred=files.Skip(Math.Max(0,index+1)).Concat(files.Take(Math.Max(0,index)).Reverse()).FirstOrDefault(p=>present.Contains(p));
                }
                loader.Reset(batch.Overflow);version=-1;
                loader.InvalidateMatching(batch.Touches);
                for(int i=0;i<cellImages.Length;i++) if(cellPaths[i]!=null && batch.Touches(cellPaths[i])) { cellImages[i].Picture=null;cellImages[i].ReleaseFastView(); }
                if(current!=null && batch.Touches(current)) { surface.ReleaseFastView();sizePath=null;infoDataPath=null; }
                catalogFiles=scan.Files;
                bool applied=await ApplyCatalog(preferred,false,true,callerToken:cancel.Token,watchedChanges:batch);
                if(cancel.IsCancellationRequested||ticket!=openVersion||folderMonitor!=monitor) return;
                if(!applied) {
                    if(catalogFiles==scan.Files) catalogFiles=snapshot;
                    monitor.Requeue(pendingBatch);
                    monitor.RefreshAll();
                    return;
                }
                skippedFolders=scan.SkippedDirectories;
                if(hadView && current==batch.Renamed(savedView.Path)) {
                    savedView.Path=current;pendingView=savedView;if(!awaitingPicture) RestorePendingView();
                }
                if(folderRetrySeconds>0&&!monitor.NeedsWatcher) {
                    folderRetrySeconds=0;
                    Notice(I18n.T("資料夾同步已恢復。"));
                }
            } catch(OperationCanceledException) { }
            catch(Exception ex) {
                if(ticket==openVersion && folderMonitor==monitor) {
                    monitor.Requeue(pendingBatch);
                    RetryFolderSync(monitor,ex);
                }
            }
            finally {
                if(cancel.IsCancellationRequested&&folderMonitor==monitor&&ticket==openVersion) {
                    manualFolderRefresh|=manual;
                    monitor.Requeue(pendingBatch);
                }
                if(Object.ReferenceEquals(folderSyncCancel,cancel)) folderSyncCancel=null;
                cancel.Dispose();
            }
        }
        bool CanSyncFolder() {
            return IsActive&&WindowState!=System.Windows.WindowState.Minimized&&!renameDialogOpen&&
                folderMonitor!=null&&(manualFolderRefresh||folderWatchCheck!=folderMonitor)&&folderSyncCancel==null&&
                !scanning&&!arranging&&!incomingBusy&&!fileBusy&&!benchmarking&&!restoringWork;
        }
    }
}
