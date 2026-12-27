using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
namespace BlinkView {
    sealed partial class Viewer {
        bool fileBusy,scanning,arranging;
        string openedFolder;
        ScanFeed activeScan;
        readonly System.Diagnostics.Stopwatch scanClock=new System.Diagnostics.Stopwatch();
        readonly System.Collections.Generic.HashSet<string> scanSeen=new System.Collections.Generic.HashSet<string>(PicturePath.Comparer);
        readonly System.Collections.Generic.List<string> scanVisible=new System.Collections.Generic.List<string>();
        bool replenishScan;
        int pendingScanNeighbors=-1;
        volatile int arrangeDone,arrangeTotal;
        readonly DispatcherTimer scanTimer=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(250) };
        readonly OverlayText scanNotice=new OverlayText { Foreground=Brushes.LightGray,FontSize=13,TextAlignment=TextAlignment.Center,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Bottom,Margin=new Thickness(25,0,25,60),IsHitTestVisible=false,Visibility=Visibility.Collapsed };
        void BeginScan(ScanFeed feed) {
            activeScan=feed; scanSeen.Clear(); scanVisible.Clear(); replenishScan=false; scanClock.Restart();
            foreach(string p in files) if(scanSeen.Add(p)) scanVisible.Add(p);
            PumpScan();
        }
        // FrameDrawn runs inside OnRender. Replan only after WPF has returned,
        // allowing pending user input to supersede this particular request.
        int queuedScanNeighbors=-1;
        void QueueScanNeighbors() {
            int ticket=pendingScanNeighbors;
            if(ticket!=version || ticket==queuedScanNeighbors || !HasPresentedView)return;
            queuedScanNeighbors=ticket;
            Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(delegate {
                if(queuedScanNeighbors==ticket)queuedScanNeighbors=-1;
                if(pendingScanNeighbors==ticket)ResumeScanNeighbors();
            }));
        }
        void SupplementScanNeighbors() {
            loader.ConfigureNeighbors(settings.DisableBackgroundPreload?0:files.Length,0);
            if(detailPath==current || SingleBook || !loader.Supplement(version,current,CurrentPhotoFit(),index,Neighbors()))
                Request(detailPath==current);
            else if(loader.SingleNext!=null)QueueSingleNext();
        }
        void ResumeScanNeighbors() {
            if(pendingScanNeighbors<0)return;
            if(pendingScanNeighbors!=version || !IsLoaded || gridSide!=1 || stripMode || pageLoadErrorPath==current) {
                loader.WithdrawNext(pendingScanNeighbors);
                pendingScanNeighbors=-1;
                return;
            }
            if(!HasPresentedView || surface.DrawnPicture!=surface.Picture)return;
            pendingScanNeighbors=-1;
            SupplementScanNeighbors();
        }
        void PumpScan() {
            ResumeScanNeighbors();
            if(activeScan!=null) {
                var update=activeScan.Take(); int before=files.Length;
                foreach(string p in update.Added) if(scanSeen.Add(p)) scanVisible.Add(p);
                if(scanVisible.Count!=before) {
                    files=scanVisible.ToArray();catalogFiles=files;
                    if(index<0) { index=0; Navigate(); }
                    else if(before-index-1<scanLead) replenishScan=true;
                }
                if(replenishScan && !awaitingPicture && current!=null) { replenishScan=false; Request(detailPath==current); }
                scanNotice.Text=I18n.T(update.Phase)+" · "+I18n.F("已檢查 {0} 個檔案 · 找到 {1} 張 · 可瀏覽 {2} 張 · {3} 個目錄 · {4} 秒",update.Examined.ToString("N0"),update.Found.ToString("N0"),files.Length.ToString("N0"),update.Directories,(int)scanClock.Elapsed.TotalSeconds)+"\n"+update.Folder+(update.Skipped>0?" · "+I18n.F("略過 {0} 個目錄",update.Skipped):"");
                scanNotice.Visibility=HasInfo(6)?Visibility.Visible:Visibility.Collapsed; UpdateStatus();
            } else if(arranging) {
                scanNotice.Text=(arrangeTotal>0 && arrangeDone<arrangeTotal?I18n.F("整理列表／讀取拍照日期 {0} / {1}",arrangeDone.ToString("N0"),arrangeTotal.ToString("N0")):I18n.T("正在排序列表"))+" · "+I18n.F("可繼續瀏覽 · {0} 秒",(int)scanClock.Elapsed.TotalSeconds);
                scanNotice.Visibility=HasInfo(6)?Visibility.Visible:Visibility.Collapsed;
            } else scanNotice.Visibility=Visibility.Collapsed;
        }
        readonly FileJournal journal=new FileJournal(ShellFiles.Recycle,ShellFiles.Move,ShellFiles.Move){CanRecycleCopy=ShellFiles.SupportsRecycleBin,CheckedMove=ShellFiles.MoveChecked,CheckedRecycle=ShellFiles.RecycleChecked,CheckedRestore=ShellFiles.RestoreChecked};
        readonly OverlayText fileNotice=new OverlayText { Foreground=Brushes.LightGray,FontSize=14,TextAlignment=TextAlignment.Center,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Bottom,Margin=new Thickness(35,0,35,30),IsHitTestVisible=false,Visibility=Visibility.Collapsed };
        readonly DispatcherTimer noticeTimer=new DispatcherTimer { Interval=TimeSpan.FromSeconds(5) };
        void InitializeFileUi(Grid stage) { stage.Children.Add(fileNotice); stage.Children.Add(scanNotice); scanTimer.Tick+=delegate { PumpScan(); }; scanTimer.Start(); noticeTimer.Tick+=delegate { noticeTimer.Stop(); fileNotice.Visibility=Visibility.Collapsed; }; }
        void Notice(string text) { fileNotice.Text=text; fileNotice.Visibility=Visibility.Visible; noticeTimer.Stop(); noticeTimer.Start(); }
        static Task<T> StaWork<T>(Func<T> action) {
            var done=new TaskCompletionSource<T>();
            var thread=new Thread(()=> { try { done.SetResult(action()); } catch(Exception ex) { done.SetException(ex); } }) { IsBackground=true,Name="BlinkView file operation" };
            thread.SetApartmentState(ApartmentState.STA); thread.Start(); return done.Task;
        }
        bool CanOrganize(bool marking=false,Action<string> report=null) {
            if(batchExportBusy && !marking) {(report??Notice)(I18n.T("正在批次複製圖片。仍可瀏覽及勾選。"));return false;}
            if(fileBusy || preparingFiles || benchmarking || renameDialogOpen) {
                if(report!=null)report(I18n.T("正在處理圖片，請稍候再試。"));
                return false;
            }
            if(scanning || arranging || incomingBusy || restoringWork) { (report??Notice)(I18n.T("正在掃描、排序或切換清單，請稍候再試。")); return false; }
            return true;
        }
        // The cache can already hold a newer decode. Bind the operation to the last paint.
        FileStamp DisplayedStamp(string path) {
            if(stripMode) {
                FileStamp stamp;
                return stripFilesSnapshot==files&&stripDrawnPaths.Contains(path)&&stripDrawnStamps.TryGetValue(path,out stamp)?stamp:null;
            }
            Picture drawn=null;
            if(gridSide==1) {
                if(PicturePath.Comparer.Equals(path,DisplayedSinglePath))drawn=surface.DrawnPicture;
            } else for(int slot=0;slot<PageCount(PageStart);slot++) {
                if(!PicturePath.Comparer.Equals(path,DisplayedGridPath(slot,true)))continue;
                drawn=(PageIndex(slot)==index?surface:cellImages[slot]).DrawnPicture;
                break;
            }
            return drawn==null?null:drawn.SourceStamp;
        }
        void ReportTargetError(string path,Exception ex) {
            if(ex is FileChangedException) {
                loader.Invalidate(path);
                if(stripMode){RequestStripWindow(true);stripSurface.Redraw(false);}
                else if(current!=null){Request(detailPath==current);RefreshGrid();}
            }
            Notice(ex.Message);
        }
        void Organize(FileAction action,string source) {OrganizeTarget(action,source,null);}
        async void OrganizeTarget(FileAction action,string source,StripFileTarget stripTarget) {
            if(!RequireFileTarget(source,stripTarget)||!CanOrganize())return;
            if(gridSide>1&&(action==FileAction.Copy?!GridFocusActive||idleFocusHidden:!VisibleGridFocus(source))) {
                int slot=TargetGridSlot();
                if(slot<0||!PicturePath.Comparer.Equals(source,DisplayedGridPath(slot,true)))return;
                SetGridFocus(slot);
                if(action!=FileAction.Copy)return; // Never move/delete with an invisible focus.
            }
            if(action!=FileAction.Copy) {
                if(ArchiveSource.IsEntry(source)) {Notice(I18n.T("封存檔內圖片為唯讀；請先複製到資料夾再編輯。"));return;}
                if(!CanModifyFiles())return;
            }
            ActivateDeferredOrder();
            string destination=action==FileAction.Copy?settings.CopyFolder:settings.MoveFolder;
            if(action!=FileAction.Delete&&String.IsNullOrWhiteSpace(destination)){ChooseFileDestination(action);return;}
            FileFingerprint confirmation=null;
            var displayed=DisplayedStamp(source);
            if(action!=FileAction.Copy) {
                var restoredImage=journal.RestoredImage(source,displayed);
                int generation=openVersion;
                preparingFiles=true;
                try {confirmation=await Task.Run(()=>FileFingerprint.ReadDisplayed(source,displayed,restoredImage));}
                catch(Exception ex){if(generation==openVersion&&IsLoaded)ReportTargetError(source,ex);return;}
                finally {preparingFiles=false;}
                if(!IsLoaded||generation!=openVersion||!CanOrganize()||!CanModifyFiles()||
                    !RequireFileTarget(source,stripTarget)||!FileStamp.Same(displayed,DisplayedStamp(source)))return;
            }
            int position=Array.IndexOf(files,source);
            if(position<0)position=index;
            bool permanentDelete=action==FileAction.Delete&&!ShellFiles.SupportsRecycleBin(source);
            if(permanentDelete) {
                int confirmGen=openVersion;
                var answer=MessageBox.Show(this,
                    I18n.T("此位置（網路磁碟／卸除式磁碟）不提供資源回收桶。\n確定要直接永久刪除這個檔案嗎？（刪除後無法使用 Ctrl+Z 復原）")+"\n\n"+Path.GetFileName(source),
                    I18n.T("確認永久刪除"),
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning,
                    MessageBoxResult.No);
                if(answer!=MessageBoxResult.Yes||!IsLoaded||confirmGen!=openVersion||!CanOrganize()||!CanModifyFiles()||
                    !RequireFileTarget(source,stripTarget))return;
            }
            bool wasPicked=picked.Contains(source);
            var views=action==FileAction.Copy?null:CaptureFileViews();
            var catalog=catalogFiles;
            await RunFileAction(changed=>{
                if(confirmation!=null&&!confirmation.Matches(FileFingerprint.Read(source)))throw new FileChangedException(source);
                var record=action==FileAction.Copy
                    ?ExportBatch.CopySingle(journal,source,destination,catalog,position,displayed)
                    :permanentDelete
                        ?journal.ExecutePermanentDelete(source,catalog,position,confirmation)
                        :journal.ExecuteVerified(action,source,destination,catalog,position,true,confirmation);
                record.WasPicked=wasPicked;
                record.Views=views;
                changed(record);
                return record;
            },false,false);
        }

        async void HistoryAction(bool redo) {
            if(!CanOrganize())return;
            var rotation=journal.PendingRotation(redo);
            if(rotation!=null) {
                if(rotation.ViewOnly||CanModifyFiles())await ExecuteTurn(rotation,redo);
                return;
            }
            if(!CanModifyFiles())return;
            await RunFileAction(changed=>redo?journal.Redo(changed):journal.Undo(changed),true,!redo);
        }

        FileView[] CaptureFileViews() {
            var views=new List<FileView>{new FileView{WorkId=workId}};
            foreach(var saved in new[]{mother,marksReturn}.Where(saved=>saved!=null).Distinct())
                views.Add(new FileView{WorkId=saved.Id});
            return views.ToArray();
        }

        async Task ApplyFileChanges(List<FileRecord> changes) {
            foreach(var record in changes) {
                if(record.Action!=FileAction.Copy)loader.Invalidate(record.Source);
                if(record.Destination!=null)loader.Invalidate(record.Destination);
            }
            var physical=changes.Where(r=>r.Action==FileAction.Move||r.Action==FileAction.Delete).ToArray();
            if(physical.Length==0){if(current!=null)Request(detailPath==current);return;}

            var removed=new HashSet<string>(physical.Where(r=>r.Applied).Select(r=>r.Source),PicturePath.Comparer);
            var restored=new HashSet<string>(physical.Where(r=>!r.Applied).Select(r=>r.Source),PicturePath.Comparer);
            var views=physical[0].Views??new FileView[0];
            foreach(var moved in physical.Where(r=>r.Applied)) {
                // Redo may follow a new rating, explicit clear, or deselection.
                moved.WasPicked=picked.Contains(moved.Source)&&FileStamp.Same(PickedCopyStamp(moved.Source),moved.MoveSource);
                moved.MovedRating=null;
                StarMark mark;
                if(photoStars.TryGetValue(moved.Source,out mark)) {
                    if(moved.MoveSource!=null&&mark.Identity==moved.MoveSource.SessionIdentity())moved.MovedRating=mark.Value;
                    photoStars.Remove(moved.Source);starsDirty=true;
                }
            }
            picked.ExceptWith(removed);
            rotationFilterHold.ExceptWith(removed);

            foreach(var saved in new[]{mother,marksReturn}.Where(snapshot=>snapshot!=null).Distinct()) {
                var savedOrigin=views.FirstOrDefault(view=>view.WorkId==saved.Id);
                if(removed.Count>0) {
                    if(saved.Options.Pairing!=RawPairMode.Separate)saved.NeedsArrangement=true;
                    saved.Files=saved.Files.Where(path=>!removed.Contains(path)).ToArray();
                    saved.Catalog=savedOrigin==null?saved.Catalog.Where(path=>!removed.Contains(path)).ToArray():savedOrigin.Remove(saved.Catalog,removed);
                    if(saved.Deferred!=null)saved.Deferred=saved.Deferred.Where(path=>!removed.Contains(path)).ToArray();
                    saved.RotationHold=saved.RotationHold.Where(path=>!removed.Contains(path)).ToArray();
                }
                if(savedOrigin==null||restored.Count==0)continue;
                var catalog=savedOrigin.Restore(saved.Catalog,restored);
                if(!ReferenceEquals(saved.Catalog,catalog)) {
                    saved.Catalog=catalog;saved.Deferred=null;saved.NeedsArrangement=true;
                }
            }

            PicksChanged();
            var origin=views.FirstOrDefault(view=>view.WorkId==workId);
            bool sourceRestored=mother!=null&&views.Any(view=>view.WorkId==mother.Id);
            if(restored.Count>0&&(origin!=null||sourceRestored)) {
                var catalog=origin==null?catalogFiles:origin.Restore(catalogFiles,restored);
                var available=mother==null?new HashSet<string>(catalog,PicturePath.Comparer):AvailablePickPaths();
                var verified=new Dictionary<string,FileStamp>(PicturePath.Comparer);
                foreach(var moved in physical.Where(r=>!r.Applied&&available.Contains(r.Source))) {
                    if(!moved.WasPicked&&!moved.MovedRating.HasValue)continue;
                    var stamp=moved.CheckedTarget(moved.Source);
                    if(stamp==null)continue;
                    if(moved.WasPicked)verified[moved.Source]=stamp;
                    if(moved.MovedRating.HasValue) {
                        photoStars[moved.Source]=new StarMark(moved.MovedRating.Value,stamp.SessionIdentity());
                        starsDirty=true;
                    }
                }
                AddVerifiedPicks(verified.Keys,verified);
                if(sourceRestored&&pickBrowseMode==PickBrowseMode.Candidates)
                    catalog=FileJournal.RestorePaths(catalog,pickRound.Candidates.ToArray(),restored);
                PicksChanged();
                if(!ReferenceEquals(catalog,catalogFiles)) {
                    catalogFiles=catalog;
                    deferredFiles=null;
                    await ApplyCatalog(current,fileOperation:true);
                    return;
                }
            }
            if(removed.Count>0&&catalogFiles.Any(removed.Contains)) {
                var stripAnchor=CaptureStripReadingPosition();
                var before=files;
                var first=VisiblePage().FirstOrDefault(path=>!removed.Contains(path));
                catalogFiles=origin==null?catalogFiles.Where(path=>!removed.Contains(path)).ToArray():origin.Remove(catalogFiles,removed);
                if(removed.Contains(anchor))anchor=null;
                // Deleting a representative can expose its mate. Re-evaluate
                // only the surviving source, never expand the removal set.
                if(catalogOptions.Pairing!=RawPairMode.Separate&&await ApplyCatalog(current,preserve:true,fileOperation:true))return;
                files=files.Where(path=>!removed.Contains(path)).ToArray();
                deferredFiles=null;pageTrail.Clear();randomSamples.Reset();
                if(removed.Contains(focusPath))focusPath=null;
                samplePage=SamplePages.Surviving(samplePage,files);
                var preferred=RenamePolicy.NextSurvivor(before,current,files);
                index=Array.FindIndex(files,path=>PicturePath.Comparer.Equals(path,preferred));
                if(index<0){EmptyWork();return;}
                if(IsSample&&PageSlot(index)<0)index=PageIndex(0);
                gridStart=IsSample?PageIndex(0):Math.Max(0,Array.IndexOf(files,first));
                if(PageSlot(index)<0)gridStart=FolderPages.Containing(files,index,GridModes.Cells(gridSide),SeparatePages);
                if(stripMode) {
                    playbackPageVersion++;presentation.Reset();
                    RestoreStripCatalog(index,stripAnchor);
                    UpdatePdfTraditional();UpdateInfo();RefreshInspectorIfOpen();UpdatePdfSearchBoxes();
                    return;
                }
                if(!PicturePath.Comparer.Equals(current,files[index])){Navigate();return;}
                playbackPageVersion++;presentation.Reset();PrepareGridSelection();
            }
            if(current!=null)Request(detailPath==current);
        }

        async Task<bool> RunFileAction(Func<Action<FileRecord>,FileRecord> action,bool history,bool undoing) {
            fileBusy=true;StopFolderSync();StopSlideshow();StopSequentialHold();StopRandomHold();
            seekTimer.Stop();mainMenu.IsEnabled=false;readingRail.IsEnabled=false;
            string busyNotice=I18n.T("正在處理檔案…");
            loader.Reset(false);version=-1;Notice(busyNotice);
            var changes=new List<FileRecord>();
            FileRecord record=null;
            Exception failure=null;
            try {
                try {
                    record=await StaWork(()=>{
                        if(!loader.WaitIdle(15000))throw new IOException(I18n.T("圖片仍在讀取中，請稍後重試。"));
                        using(var scope=new ArchiveScope(true,CancellationToken.None))return action(changes.Add);
                    });
                } catch(Exception ex) {failure=ex;}

                if(record!=null&&record.Action==FileAction.Rename)await ApplyRename(record,undoing,history);
                else await ApplyFileChanges(changes);

                if(failure!=null) {
                    MessageBox.Show(this,failure.Message,I18n.T("檔案操作未完成"),MessageBoxButton.OK,MessageBoxImage.Information);
                    return false;
                }
                if(record==null) {
                    if(history)Notice(undoing?I18n.T("沒有可復原的操作。"):I18n.T("沒有可重做的操作。"));
                    return false;
                }
                if(record.Action==FileAction.Rename)return true;
                string verb=I18n.T(history?(undoing?"已復原":"已重做"):record.Action==FileAction.Copy?"已複製":record.Action==FileAction.Move?"已移動":(record.Permanent?"已永久刪除":"已移到資源回收桶"));
                if(record.Batch!=null)Notice(I18n.F("{0} {1} 張",verb,record.Batch.Length));
                else Notice(verb+" "+Path.GetFileName(record.Source)+(record.Destination!=null?" → "+Path.GetDirectoryName(record.Destination):"")+(history||record.Permanent?"":"　"+I18n.T(record.CopyUndoUnavailable?"此目的地不支援 Ctrl+Z 復原。":"Ctrl+Z 可復原")));
                return true;
            } catch(Exception ex) {
                if(current!=null)Request(detailPath==current);
                MessageBox.Show(this,ex.Message,I18n.T("檔案操作未完成"),MessageBoxButton.OK,MessageBoxImage.Information);
                return false;
            } finally {
                if(fileNotice.Text==busyNotice){noticeTimer.Stop();fileNotice.Visibility=Visibility.Collapsed;}
                fileBusy=false;WatchFolder();mainMenu.IsEnabled=true;UpdateStatus();
            }
        }

        static string BatchActionLabel(FileAction action,int count) {
            string n=count.ToString("N0");
            if(action==FileAction.Copy)return I18n.F("複製已勾選的 {0} 張…",n);
            if(action==FileAction.Move)return I18n.F("移動已勾選的 {0} 張…",n);
            return I18n.F("將已勾選的 {0} 張移到資源回收桶…",n);
        }

        static string CopyBrowseListLabel(int count) {
            return I18n.F("複製瀏覽清單的 {0} 張…",count.ToString("N0"));
        }

        string[] batchCountFiles;
        int batchCountVersion=-1,batchWritableCount;
        int BatchTargetCount(FileAction action,PickScope scope) {
            if(action==FileAction.Copy||scope.Visible==0)return scope.Visible;
            if(batchCountVersion!=pickVersion||!ReferenceEquals(batchCountFiles,files)) {
                batchCountVersion=pickVersion;batchCountFiles=files;
                batchWritableCount=files.Count(path=>picked.Contains(path)&&!ArchiveSource.IsEntry(path));
            }
            return batchWritableCount;
        }

        void ChooseFileDestination(FileAction action) {
            bool copy=action==FileAction.Copy;
            string title=I18n.T(copy?"複製這張":"移動這張")+" ("+(copy?"S":"F")+")";
            string hint=I18n.T("只設定目的資料夾。這次不會複製或移動，請再按一次快捷鍵。");
            using(var picker=new System.Windows.Forms.FolderBrowserDialog {
                Description=title+"\n"+hint+"\nCtrl+S · "+I18n.T("另存圖片為…")
            }) {
                if(picker.ShowDialog()!=System.Windows.Forms.DialogResult.OK)return;
                if(copy)settings.CopyFolder=picker.SelectedPath;else settings.MoveFolder=picker.SelectedPath;
                Notice(title+" · "+picker.SelectedPath+"\n"+hint);
                SaveMenuSettings();
            }
        }
        bool CanUseFileAction(FileAction action,string path) {
            return path!=null&&(action==FileAction.Copy||!settings.ReadOnlyReview&&!ArchiveSource.IsEntry(path));
        }
        MenuItem FileActionCommand(FileAction action,string path,StripFileTarget stripTarget=null) {
            string name=action==FileAction.Copy?"複製這張":action==FileAction.Move?"移動這張":"將這張移到資源回收桶";
            string key=action==FileAction.Copy?"S":action==FileAction.Move?"F":"D / Delete";
            bool enabled=CanUseFileAction(action,path);
            return Command(name,()=>OrganizeTarget(action,path,stripTarget),key,enabled);
        }

        void PerformFileAction(FileAction action) {
            Organize(action,FocusedPicture());
        }
        void FileOptions() { Preferences(4); }
        TextBox FolderField(Panel parent,string value) {
            var row=new DockPanel(); parent.Children.Add(row);
            var browse=new Button { Content=I18n.T("瀏覽…"),Margin=new Thickness(8,0,0,0),Padding=new Thickness(10,4,10,4) }; DockPanel.SetDock(browse,Dock.Right); row.Children.Add(browse);
            var field=new TextBox { Text=value,VerticalContentAlignment=VerticalAlignment.Center }; row.Children.Add(field);
            browse.Click+=delegate { using(var picker=new System.Windows.Forms.FolderBrowserDialog { Description=I18n.T("瀏覽…"),SelectedPath=field.Text }) { if(picker.ShowDialog()==System.Windows.Forms.DialogResult.OK) field.Text=picker.SelectedPath; } };
            return field;
        }
    }
}
