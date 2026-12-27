using System;using System.IO;using System.Linq;using System.Text;using System.Collections.Generic;using System.Threading;using System.Threading.Tasks;using System.Windows;using System.Windows.Controls;using System.Windows.Controls.Primitives;using System.Windows.Input;using System.Windows.Threading;
namespace BlinkView {
 // One lifetime per viewer. No count-based sweep of files another viewer may
 // still need for zoom, export, append, or redo. An exclusive marker also
 // protects active windows in other processes during crash recovery.
 sealed class PastedImages : IDisposable {
  string folder;
  FileStream owner;
  static void Reclaim(string dir) {
   try {
    Guid id;
    if(!Guid.TryParseExact(Path.GetFileName(dir),"N",out id)||
       (File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0)return;
    string marker=Path.Combine(dir,".owner");
    using(File.Open(marker,FileMode.Open,FileAccess.ReadWrite,FileShare.None)) {
     foreach(string path in Directory.EnumerateFiles(dir,"paste-*.png")) {
      var name=Path.GetFileNameWithoutExtension(path);
      if(name.Length==38&&Guid.TryParseExact(name.Substring(6),"N",out id))
       File.Delete(path);
     }
    }
    File.Delete(marker);
    Directory.Delete(dir,false);
   } catch(IOException) {} catch(UnauthorizedAccessException) {}
  }
  string NewPath() {
   if(owner==null) {
    string root=Directory.CreateDirectory(Path.Combine(PackagePaths.TempRoot,"BlinkView-Paste")).FullName;
    foreach(string dir in Directory.GetDirectories(root))Reclaim(dir);
    folder=Directory.CreateDirectory(Path.Combine(root,Guid.NewGuid().ToString("N"))).FullName;
    owner=File.Open(Path.Combine(folder,".owner"),FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);
   }
   return Path.Combine(folder,"paste-"+Guid.NewGuid().ToString("N")+".png");
  }
  internal string SavePng(Stream png) {
   // Validate the PNG header with the same reader as Windows, then transfer
   // compressed bytes without decoding and re-encoding an entire photo.
   var decoder=new System.Windows.Media.Imaging.PngBitmapDecoder(png,
    System.Windows.Media.Imaging.BitmapCreateOptions.DelayCreation,System.Windows.Media.Imaging.BitmapCacheOption.None);
   if(decoder.Frames.Count==0||decoder.Frames[0].PixelWidth<=0||decoder.Frames[0].PixelHeight<=0)throw new InvalidDataException();
   png.Position=0;
   string path=NewPath();
   using(var fs=File.Open(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))png.CopyTo(fs);
   return path;
  }
  public string Save(System.Windows.Media.Imaging.BitmapSource bitmap) {
   if(bitmap==null)return null;
   string path=NewPath();
   var enc=new System.Windows.Media.Imaging.PngBitmapEncoder();
   enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
   using(var fs=File.Open(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))enc.Save(fs);
   return path;
  }
  public void Dispose() {
   if(owner==null)return;
   owner.Dispose();owner=null;Reclaim(folder);
  }
 }
 sealed partial class Viewer {
  // Only the final continuation may ask the modal question. Its nested
  // dispatcher would otherwise let completion race the first batch.
  static bool CanPumpIncoming(bool committed,int picks,bool dirty,bool pending) {
   return committed||(picks==0&&!dirty&&!pending);
  }
  CancellationTokenSource incomingCancel;int incomingVersion;bool incomingBusy;readonly Queue<LaunchRequest> launchQueue=new Queue<LaunchRequest>();
  readonly DispatcherTimer launchTimer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(200)};
  bool launchScheduled,launchClosed;
  void InitializeIncoming() {Closed+=delegate{pastedImages.Dispose();};launchTimer.Tick+=delegate {launchTimer.Stop();ScheduleLaunch();};}
  void ScheduleLaunch() {
   if(launchClosed||launchScheduled||launchTimer.IsEnabled||launchQueue.Count==0)return;
   launchScheduled=true;
   Dispatcher.BeginInvoke(DispatcherPriority.Normal,new Action(delegate {
    try {
     if(launchClosed)return;
     bool waitingForAppendBase=launchQueue.Peek().Append && scanCancellation!=null;
     if(fileBusy||restoringWork||incomingBusy||renameDialogOpen||!IsEnabled||waitingForAppendBase){launchTimer.Start();return;}
     HandleLaunch(launchQueue.Dequeue());
    } finally {launchScheduled=false;ScheduleLaunch();}
   }));
  }
  void CloseIncomingQueue() {launchClosed=true;launchTimer.Stop();launchQueue.Clear();}
  public void ReceiveLaunch(LaunchRequest request) {
   if(launchClosed)return;
   if(request.Paths.Length>0)launchQueue.Enqueue(request);
   if(WindowState==WindowState.Minimized) WindowState=fullScreen?WindowState.Normal:oldState==WindowState.Minimized?WindowState.Normal:oldState;
   Show();Activate();ScheduleLaunch();
  }
  void HandleLaunch(LaunchRequest request) {
   if(request.Paths.Length==0) return;
   if(request.FromExplorer && request.Paths.Length==1 && !ListReader.Supports(request.Paths[0])) OpenPathCore(request.Paths[0],null,null,false,true);
   else if(!request.Append && !request.ListMode && request.Paths.Length==1 && !ListReader.Supports(request.Paths[0])) OpenPath(request.Paths[0],request.Recursive?(bool?)true:null);
   else StartIncoming(request.Paths,request.Append,forceRecursive:request.Recursive);
  }
  static bool EditingText() {return Keyboard.FocusedElement is TextBoxBase || Keyboard.FocusedElement is PasswordBox || (Keyboard.FocusedElement is ComboBox && ((ComboBox)Keyboard.FocusedElement).IsEditable);}
  readonly PastedImages pastedImages=new PastedImages();
  void PasteIncoming(bool append) {
   if(fileBusy||restoringWork) return;
   try {PasteData(Clipboard.GetDataObject(),append);}
   catch(Exception ex) {Notice(I18n.T("無法讀取剪貼簿：")+ex.Message);}
  }
  void PasteData(IDataObject data,bool append) {
    string[] paths=new string[0];
    bool fromBitmap=false;
    string snapshot=ClipboardPictureData.Snapshot(data,pastedImages);
    if(snapshot!=null) {paths=new[]{snapshot};fromBitmap=true;}
    else if(data!=null&&data.GetDataPresent(DataFormats.FileDrop)) paths=data.GetData(DataFormats.FileDrop) as string[]??new string[0];
    else if(data!=null&&data.GetDataPresent(DataFormats.Bitmap)) {
     string staged=pastedImages.Save(data.GetData(DataFormats.Bitmap) as System.Windows.Media.Imaging.BitmapSource);
     if(!String.IsNullOrEmpty(staged)) { paths=new[]{staged}; fromBitmap=true; }
    } else if(data!=null&&data.GetDataPresent(DataFormats.UnicodeText)) paths=Incoming.TextPaths(data.GetData(DataFormats.UnicodeText) as string??"",Environment.CurrentDirectory);
    if(paths.Length==0) {Notice(I18n.T("剪貼簿沒有圖片、檔案或路徑清單。"));return;}
    paths=paths.Select(Incoming.ResolveShortcut).ToArray();
    if(!append && !fromBitmap && paths.Length==1 && !ListReader.Supports(paths[0]) && !ArchiveSource.Supports(paths[0])) OpenPath(paths[0]);
    else StartIncoming(paths,append,clipboardBitmap:fromBitmap);
  }
  void DropIncoming(DragEventArgs e) {
   if(EditingText()) return;e.Handled=true;if(fileBusy||restoringWork) return;
   try {string[] paths=e.Data.GetData(DataFormats.FileDrop) as string[];if(paths==null && e.Data.GetDataPresent(DataFormats.UnicodeText)) paths=Incoming.TextPaths((string)e.Data.GetData(DataFormats.UnicodeText),Environment.CurrentDirectory);if(paths!=null && paths.Length>0){paths=paths.Select(Incoming.ResolveShortcut).ToArray();if(WindowState==WindowState.Minimized) WindowState=fullScreen?WindowState.Normal:oldState==WindowState.Minimized?WindowState.Normal:oldState;Activate();surface.Focus();bool append=(e.KeyStates&DragDropKeyStates.ShiftKey)!=0;if(!append && paths.Length==1 && !ListReader.Supports(paths[0]) && !ArchiveSource.Supports(paths[0])) OpenPath(paths[0]); else StartIncoming(paths,append);}}catch(Exception ex) {Notice(I18n.T("無法接收拖放內容：")+ex.Message);}
  }
  void CancelIncoming(bool cancelFolder=true) {CancelComicJump();if(pendingScanNeighbors>=0)loader.WithdrawNext(pendingScanNeighbors);pendingScanNeighbors=-1;++pathProbeVersion;if(scanCancellation!=null && (cancelFolder || activeScan==null)) scanCancellation.Cancel();if(incomingBusy && activeScan==null) {scanning=false;scanNotice.Visibility=Visibility.Collapsed;}++incomingVersion;if(incomingCancel!=null) incomingCancel.Cancel();incomingBusy=false;}
  async void RefreshIncoming(string[] paths,ListReadOptions chosen=null,SourceScan[] scans=null) {
   if(fileBusy||restoringWork||batchExportBusy)return;
   CancelIncoming();incomingCancel=new CancellationTokenSource();var token=incomingCancel.Token;int ticket=incomingVersion;incomingBusy=true;if(viewCancellation!=null)viewCancellation.Cancel();++viewRevision;arranging=false;
   var options=chosen??new ListReadOptions {IncludeSubfolders=settings.IncludeSubfolders,FolderExtensions=settings.ScanExtensions()};var ordering=CopyOptions(catalogOptions);
   Notice(I18n.T("正在重新讀取；成功後更新列表，期間可繼續瀏覽。"));
   Exception failure=null;
   try {
    var before=catalogFiles;
    var opened=openingSource==null?null:openingSource.Comics;
    string refreshPage=current;
    bool comicScan=opened!=null&&opened.Files==files&&scans!=null&&scans.Length==1&&paths.Length==1&&
        String.Equals(paths[0],opened.Path,StringComparison.OrdinalIgnoreCase);
    var result=await Task.Run(()=>{using(new ArchiveSource.RefreshScope()) {
     if(comicScan) {
      var part=Incoming.ReadForViewer(paths,scans[0].Options,token,null,false,refreshPage);
      if(part.Failures>0||part.Files.Length==0)throw new IOException(part.Errors.FirstOrDefault()??I18n.T("沒有可用圖片，保留原清單。"));
      return part;
     }
     var fresh=scans==null?Incoming.Stage(paths,options,token):Incoming.Rescan(scans,token);
     // Stored CBCs bypass the lazy window. Empty folders may legitimately
     // clear the view, but an unreadable replacement book must not.
     if(fresh.Files.Length==0&&before!=null&&before.Length!=0&&paths.Length==1&&
        paths[0].EndsWith(".cbc",StringComparison.OrdinalIgnoreCase)&&
        ArchiveSource.IsEntry(before[0])&&String.Equals(ArchiveSource.Container(before[0]),paths[0],StringComparison.OrdinalIgnoreCase))
       throw new IOException(I18n.T("沒有可用圖片，保留原清單。"));
     // A temporarily unreadable TIFF must not turn a virtual book into one writable photo.
     if(before!=null&&ArchiveSource.LostTiffPages(before,fresh.Files,token))throw new InvalidDataException("TIFF");
     return fresh;
    }},token);
    int missing=0;var view=await Task.Run(()=> {using(var scope=new ArchiveScope(true,token))return PhotoCatalog.ArrangeView(result.Files,ordering,p=>{var d=PhotoDates.Read(p);if(!d.HasValue)missing++;return d;},token);},token);
    var arranged=result.Comics!=null?result.Files:view.Files;
    var search=pdfTextSearch;
    bool changedPdf=search!=null&&!await Task.Run(()=>search.IsCurrent,token);
    if(ticket!=incomingVersion||token.IsCancellationRequested||!IsLoaded||fileBusy)return;
    if(scans==null&&arranged.Length==0&&!holdRenamedOrder){oldFilterResults=true;Notice(I18n.T("重新讀取後沒有符合篩選的圖片，保留原工作。"));return;}
    // Only retire the old page when the rescan commits. Original-text pages
    // can share the same path and a null reading plan across replacements.
    ResetPdfSelection();
    if(changedPdf&&ReferenceEquals(search,pdfTextSearch))ResetPdfSearch();
    var stripAnchor=CaptureStripReadingPosition();
    var point=CaptureBrowse();if(awaitingPicture){point.Fit=true;point.Fill=false;point.Rotation=0;}bool selectedFrame=gridSelectionVisible;
    bool paired=ordering.Pairing!=RawPairMode.Separate;
    string remembered=HiddenTargetOnPage(hiddenGridTarget);
    if(paired)remembered=view.ForDisplay(remembered);
    string selected=RenamePolicy.NextSurvivor(files,paired?view.ForDisplay(PairTarget(current)):current,arranged);
    if(paired){point.First=view.ForDisplay(point.First);MapPairFocus(view,selected);}
    CancelActiveWork();rotationFilterHold.Clear();oldFilterResults=false;loader.Reset(true);catalogFiles=result.Files;files=arranged;lastImportErrors=result.Errors;if(scans==null)lastListOptions=options;unknownDates=missing;holdRenamedOrder=false;
    if(openingSource!=null)openingSource.Comics=result.Comics;
    deferredFiles=null;samplePage=SamplePages.Surviving(samplePage,files);
    if(files.Length==0) {
     emptyFilterView=point;EmptyWork();
    } else {
     index=Array.FindIndex(files,p=>PicturePath.Comparer.Equals(p,selected));if(index<0)index=0;
     if(IsSample&&PageSlot(index)<0)index=PageIndex(0);int first=Array.FindIndex(files,p=>PicturePath.Comparer.Equals(p,point.First));gridStart=IsSample?PageIndex(0):first>=0&&index>=first&&index<first+GridModes.Cells(gridSide)?first:index;gridSelectionVisible=selectedFrame;
     if(stripMode)RestoreStripCatalog(index,stripAnchor);
     else Navigate();
     if(!stripMode&&point!=null&&PicturePath.Comparer.Equals(point.Path,current)){pendingView=point;if(!awaitingPicture)RestorePendingView();}
    }
    hiddenGridTarget=HiddenTargetOnPage(remembered);
    WatchFolder();Notice(BookWarning(result)??I18n.F("重新讀取完成：{0} 張，略過 {1} 筆。",files.Length.ToString("N0"),result.Skipped)+(result.Errors.Length>0?" "+I18n.T("偏好設定 → Log 記錄可查看原因。"):""));
   }catch(OperationCanceledException){}catch(Exception ex){failure=ex;}
   finally{if(ticket==incomingVersion){incomingBusy=false;UpdateStatus();}}
   if(failure!=null&&ticket==incomingVersion&&IsLoaded){
    if(paths.Length==1&&ListReader.Supports(paths[0])&&(failure is ListMappingException||failure is DecoderFallbackException)){var choice=ChooseListFormat(paths[0],failure.Message,options);if(choice!=null){RefreshIncoming(paths,choice);return;}}
    oldFilterResults=true;UpdateStatus();Notice(I18n.F("重新讀取未完成：{0}；保留原工作。",failure.Message));
   }
  }
  static string BookWarning(ListReadResult result) {
   return result.IncompleteBook?I18n.T("部分書籍內容無法顯示，僅列出可讀取的圖片。"):null;
  }
  async void StartIncoming(string[] paths,bool append,ListReadOptions chosen=null,bool preserveAppendOrder=false,bool forceRecursive=false,bool clipboardBitmap=false) {
   if(fileBusy||restoringWork) return;if(append && viewingMarks) {if(!await RestoreWork(marksReturn)) return;}if(append){AppendIncoming(paths,chosen,preserveAppendOrder,clipboardBitmap,forceRecursive);return;}CancelIncoming();incomingCancel=new CancellationTokenSource();var token=incomingCancel.Token;int ticket=incomingVersion;incomingBusy=true;
   var options=chosen??new ListReadOptions();
   options.IncludeSubfolders=forceRecursive||settings.IncludeSubfolders;options.FolderExtensions=settings.ScanExtensions();
   var feed=new ScanFeed();bool committed=false;
   bool imagesContinuous=settings.OpenImageBooksContinuous,otherContinuous=settings.OpenOtherPdfsContinuous;
   bool? openingImageBook=null;
   ArchiveSource.ComicWindow comics=null;
   string savedPage=paths.Length==1&&settings.RememberFolder&&ArchiveSource.Supports(paths[0])?recentFolders.GetArchive(paths[0]):null;
   int accepted=0;
   // Do not pump more batches while the modal pick decision runs its nested dispatcher.
   bool deciding=false;
   Action<string[]> accept=delegate(string[] added) {
    if(ticket!=incomingVersion||!IsLoaded||fileBusy)return;
    if(added.Length>0) {
     if(!committed) {
      if(picked.Count>0||starsDirty||autoPending) {
       deciding=true;
       bool proceed=ConfirmExitWithPicks(picked.Count);
       deciding=false;
       if(ticket!=incomingVersion||!IsLoaded)return;
       if(!proceed){CancelIncoming();return;}
      }
      RememberFolder();
      CancelWorkForBook(comics==null?null:comics.Identity,true);ForgetSelectionWork();ClearBrowseHistory();ClearGridReturn();if(stripMode)ExitStripMode(false,false);LeaveMarksContext();
      files=catalogFiles=new string[0];index=-1;current=detailPath=presentedPath=presentedPosition=null;
      surface.Picture=null;surface.ReleaseFastView();
      catalogOptions=new CatalogOptions {GroupDirectories=false};holdRenamedOrder=false;
      openingSource=new OpeningSource(paths,clipboardBitmap){Comics=comics};
      waitingForOpeningFrame=true;
      openingSource.RememberScan(paths,options);
      openedFolder=recursiveRoot=null;listSource=paths.Length==1&&ListReader.Supports(paths[0])?paths[0]:null;
      lastListOptions=options;committed=true;scanning=true;scanClock.Restart();
     }
     files=files.Length==0?added:files.Concat(added).ToArray();catalogFiles=files;accepted+=added.Length;
     if(index<0&&openingImageBook.HasValue) {
      if(gridSide!=1)SetGridSide(1);
      int at=0;
      RecentFolders.ReadingPosition position=null;
      string book=ArchiveSource.Container(files[0]);
      if(settings.RememberFolder) {
       string saved=recentFolders.GetReadingPage(book,null,out position);
       if(!String.IsNullOrEmpty(saved))at=Math.Max(0,Array.FindIndex(files,f=>PicturePath.Comparer.Equals(f,saved)));
       if(position!=null&&PicturePath.Comparer.Equals(files[at],saved))position.Page=files[at];
      }
      index=gridStart=at;
      BeginReadingResume(book,position!=null&&position.Page==files[at]?position:null);
      resumeStarting=true;
      try {
       if((files.Length>1||(comics!=null&&comics.Total>1))&&(openingImageBook.Value?imagesContinuous:otherContinuous))StartStrip(true);
       else Navigate();
      } finally {resumeStarting=false;}
     } else if(index<0){index=gridStart=0;Navigate();}
     else if(!awaitingPicture&&current!=null&&files.Length-index-1<=scanLead)Request(detailPath==current);
    }
    if(committed) {
     scanNotice.Text=I18n.F("已接收 {0} 張 · 可繼續瀏覽",accepted.ToString("N0"));
     scanNotice.Visibility=HasInfo(6)?Visibility.Visible:Visibility.Collapsed;UpdateStatus();
    }
   };
   Action pump=delegate {if(!deciding&&ticket==incomingVersion&&IsLoaded&&!fileBusy)accept(feed.Take().Added);};
   var timer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(100)};
   timer.Tick+=delegate{if(CanPumpIncoming(committed,picked.Count,starsDirty,autoPending))pump();};timer.Start();
   Notice(I18n.T("正在接收圖片，找到有效圖片後切換…"));
   Action earlyPump=()=>{if(CanPumpIncoming(committed,picked.Count,starsDirty,autoPending))pump();};
   Exception failure=null;
   try {
    var result=await Task.Run(()=> {
     using(var scope=new ArchiveScope(true,token))return Incoming.ReadForViewer(paths,options,token,update=>{
      feed.Report(update);
      if(update.Found==1&&update.Added.Length>0)Dispatcher.BeginInvoke(DispatcherPriority.Background,earlyPump);
     },imagesContinuous!=otherContinuous,savedPage);
    },token);
    // A save can start after the first batch. Do not drop the tail while
    // fileBusy prevents the dispatcher from accepting it.
    while(fileBusy&&ticket==incomingVersion&&IsLoaded)await Task.Delay(timer.Interval,token);
    if(ticket!=incomingVersion||!IsLoaded||token.IsCancellationRequested)return;
    comics=result.Comics;
    openingImageBook=result.OpeningImageBook;
    if(openingImageBook.HasValue)accept(result.Files);else pump();
    if(ticket!=incomingVersion)return;
    if(committed) {
     var sources=result.Sources;
     if(!openingImageBook.HasValue&&paths.Length==1&&sources.Length==1&&PhotoCatalog.Extensions.Contains(Path.GetExtension(sources[0]))&&
        !ArchiveSource.IsEntry(sources[0])&&File.Exists(sources[0]))sources=new[]{Path.GetDirectoryName(sources[0])};
     openingSource.SetOtherPaths(sources);
    }
    lastImportErrors=result.Errors;
    if(accepted==0&&paths.Length>1&&result.Sources.Length>0) {
     lastOtherTargets=result.Sources;
     ShowOtherFiles(lastOtherTargets,null,false);
    } else if(accepted==0&&paths.Length==1&&ArchiveSource.Supports(paths[0])&&!ArchiveSource.IsEpub(paths[0])&&!BookFormats.IsMobi(paths[0])&&ArchiveSource.CachedFileCount(paths[0])>0) {
     lastOtherTargets=new[]{paths[0]};
     Notice(I18n.T("列出未加入本次看圖清單的檔案。"));
     ShowOtherFiles(lastOtherTargets,null,false);
    } else {
     Notice(BookWarning(result)??(accepted>0?I18n.F("新增 {0} 張 · 略過 {1} 筆",accepted.ToString("N0"),result.Skipped.ToString("N0")):I18n.T("沒有可用圖片，保留原清單。")+" · "+I18n.F("略過 {0} 筆",result.Skipped.ToString("N0")))+
      (accepted==0&&result.Errors.Length>0?" · "+result.Errors[0]:""));
     if(!openingImageBook.HasValue&&accepted>0&&index==0&&paths.Length==1&&settings.RememberFolder&&ArchiveSource.Supports(paths[0])) {
      string savedEntry=recentFolders.GetArchive(paths[0]);
      if(!String.IsNullOrEmpty(savedEntry)) {
       int at=Array.FindIndex(files,f=>PicturePath.Comparer.Equals(f,savedEntry));
       if(at>0) JumpTo(at,alignPage:true);
      }
     }
    }
   }
   catch(OperationCanceledException) {}catch(Exception ex) {failure=ex;}
   finally {timer.Stop();if(ticket==incomingVersion) {pump();incomingBusy=false;if(committed) {scanning=false;scanNotice.Visibility=Visibility.Collapsed;UpdateStatus();}}}
   if(failure!=null && ticket==incomingVersion && IsLoaded) {
    if(paths.Length==1 && ListReader.Supports(paths[0]) && (failure is ListMappingException || failure is DecoderFallbackException)) {var selected=ChooseListFormat(paths[0],failure.Message,options);if(selected!=null) {StartIncoming(paths,append,selected,preserveAppendOrder);return;}}
    Notice((committed?I18n.T("接收中斷，保留已接收的圖片。"):I18n.T("接收中斷，保留原清單。"))+" "+failure.Message);
   }
  }
 }
}
