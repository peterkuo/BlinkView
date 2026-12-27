using System;using System.IO;using System.Linq;using System.Collections.Generic;using System.Threading.Tasks;
namespace BlinkView {
 sealed partial class Viewer {
  object workId=new object();
  sealed class WorkSnapshot {
   public object Id;
   public bool NeedsArrangement;
   public string[] Files,Catalog,Deferred,ReturnSample,PendingUnmarks,RotationHold;public BrowsePoint Point,EmptyView;public bool OldResults;public BrowsePoint[] Back,Forward;public int[] Trail;
   public OpeningSource Source;
   public string Folder,Root,List,ReturnSelected,ReturnFirst,FocusPath,HiddenTarget;public int ReturnSide,ReturnIndex,ReturnStart,SingleInfo,MultiInfo;public bool Selection,Hold,Marks;
   public CatalogOptions Options;public ListReadOptions ListOptions;public WorkSnapshot MarkParent;
   public GridViewportBookmark ReturnViewport;public string ReturnFocus;public int ReturnFocusColumn;
  }
  WorkSnapshot marksReturn;bool viewingMarks,switchingWork,restoringWork;int workVersion;
  readonly HashSet<string> pendingUnmarks=new HashSet<string>(PicturePath.Comparer);
  static BrowsePoint ClonePoint(BrowsePoint p) {if(p==null) return null;return new BrowsePoint {Path=p.Path,First=p.First,Side=p.Side,Index=p.Index,Rotation=p.Rotation,Zoom=p.Zoom,Pan=p.Pan,Fit=p.Fit,Fill=p.Fill,Sample=p.Sample==null?null:(string[])p.Sample.Clone()};}
  static CatalogOptions CopyOptions(CatalogOptions value) {var copy=new CatalogOptions();foreach(var f in typeof(CatalogOptions).GetFields()) f.SetValue(copy,f.GetValue(value));return copy;}
  // The loader's primary image and the last clicked page can differ on a spread.
  // Never transfer the click to a different page occupying the same slot.
  string HiddenTargetOnPage(string path) {
   return path==null||stripMode||gridSide<=1||focusPath!=null||gridSelectionVisible?null:
    VisiblePage().FirstOrDefault(p=>PicturePath.Comparer.Equals(p,path));
  }
  WorkSnapshot CaptureWork(bool includeEmpty=false) {
   if(!includeEmpty&&files.Length==0&&catalogFiles.Length==0) return null;var point=CaptureBrowse();if(awaitingPicture) {point.Fit=true;point.Fill=false;point.Rotation=0;}
   return new WorkSnapshot {Id=workId,EmptyView=ClonePoint(emptyFilterView),OldResults=oldFilterResults,Files=files,Catalog=catalogFiles.Length>0?catalogFiles:files,Deferred=deferredFiles,Point=point,Back=browseBack.Select(ClonePoint).ToArray(),Forward=browseForward.Select(ClonePoint).ToArray(),Trail=pageTrail.ToArray(),Folder=openedFolder,Root=recursiveRoot,List=listSource,Source=openingSource,Options=CopyOptions(catalogOptions),ListOptions=lastListOptions,ReturnSide=returnGridSide,ReturnIndex=returnGridIndex,ReturnStart=returnGridStart,ReturnSelected=returnGridSelected,ReturnFirst=returnGridFirst,ReturnSample=returnSample,ReturnViewport=returnGridViewport,ReturnFocus=returnGridFocus,ReturnFocusColumn=returnGridFocusColumn,SingleInfo=singleInfoMode,MultiInfo=multiInfoMode,Selection=gridSelectionVisible,FocusPath=focusPath,HiddenTarget=HiddenTargetOnPage(hiddenGridTarget),Hold=holdRenamedOrder,Marks=viewingMarks,MarkParent=marksReturn,PendingUnmarks=pendingUnmarks.ToArray(),RotationHold=rotationFilterHold.ToArray()};
  }
  void CancelActiveWork() {CancelWorkForBook(null);}
  void CancelWorkForBook(string keepComic,bool replaceSources=false) {
   CancelComicJump();
   if(openingSource!=null&&openingSource.Comics!=null&&openingSource.Comics.Identity!=keepComic)
    ArchiveSource.ReleaseComicVolumes(openingSource.Comics.Identity);
   waitingForOpeningFrame=false;StopSequentialHold();presentation.Reset();StopRandomHold();++pathProbeVersion;
   ReleaseRawInspection();
   surface.ClearHistory();
   bookPace.Reset();
   RememberFolder();StopSlideshow();StopFolderSync();++openVersion;++viewRevision;if(scanCancellation!=null) scanCancellation.Cancel();if(viewCancellation!=null) viewCancellation.Cancel();activeScan=null;scanning=arranging=false;deferredFiles=null;refreshOrder=null;refreshSelected=null;scanNotice.Visibility=System.Windows.Visibility.Collapsed;loader.Reset(replaceSources);version=-1;
  }
  void LeaveMarksContext() {emptyFilterView=null;oldFilterResults=false;viewingMarks=false;marksReturn=null;pendingUnmarks.Clear();}
  static void MapSavedPairs(WorkSnapshot saved,RawPairView view) {
   var point=saved.Point;
   string selected=view.ForDisplay(point.Path);
   if(!PicturePath.Comparer.Equals(point.Path,selected)) {
    point.Path=selected;point.Fit=true;point.Fill=false;point.Rotation=0;
   }
   point.First=view.ForDisplay(point.First);
   saved.FocusPath=view.ForDisplay(saved.FocusPath);
   saved.HiddenTarget=view.ForDisplay(saved.HiddenTarget);
   saved.ReturnFocus=view.ForDisplay(saved.ReturnFocus);
   saved.ReturnFirst=view.ForDisplay(saved.ReturnFirst);
   saved.ReturnSelected=view.ForDisplay(saved.ReturnSelected);
  }
  async Task<bool> RestoreWork(WorkSnapshot saved,Action<string> report=null) {
   if(saved==null) return false;int ticket=++workVersion;restoringWork=true;CancelActiveWork();
   try {
    var source=saved.Catalog;
    var view=saved.NeedsArrangement
      ?await Task.Run(()=>PhotoCatalog.ArrangeView(source,saved.Options,PhotoDates.Read,System.Threading.CancellationToken.None))
      :null;
    if(ticket!=workVersion||!IsLoaded)return false;
    var visible=view==null?saved.Files:view.Files;
    if(view!=null&&saved.Options.Pairing!=RawPairMode.Separate)MapSavedPairs(saved,view);
    var held=new HashSet<string>(saved.RotationHold,PicturePath.Comparer);
    if(saved.NeedsArrangement&&held.Count>0) {
     held.ExceptWith(visible);
     visible=RotationFilter.Retain(saved.Files,visible,source,held);
    }
    var wanted=new[]{saved.Point.Path}.Concat(saved.Point.Sample??visible.Skip(Math.Max(0,Array.IndexOf(visible,saved.Point.First))).Take(saved.Point.Side*saved.Point.Side)).Where(p=>p!=null).ToArray();
    var missing=await Task.Run(()=>{
     loader.ValidateCached(wanted);
     return new HashSet<string>(wanted.Where(PathAvailability.Missing),PicturePath.Comparer);
    });
    if(ticket!=workVersion||!IsLoaded)return false;
    if(missing.Count>0&&saved.Options.Pairing!=RawPairMode.Separate) {
     source=source.Where(p=>!missing.Contains(p)).ToArray();
     view=await Task.Run(()=>PhotoCatalog.ArrangeView(source,saved.Options,PhotoDates.Read,System.Threading.CancellationToken.None));
     if(ticket!=workVersion||!IsLoaded)return false;
     visible=view.PreserveOrder(visible);
     MapSavedPairs(saved,view);
    }
    switchingWork=true;try {
     // ActiveComics and retained picks belong to the exact lazy catalog, not the subset.
     bool sameSpan=missing.Count==0&&visible==source&&saved.Source!=null&&saved.Source.Comics!=null&&source==saved.Source.Comics.Files;
     workId=saved.Id;ClearBrowseHistory();ClearGridReturn();
     files=sameSpan?visible:visible.Where(p=>!missing.Contains(p)).ToArray();
     catalogFiles=sameSpan?source:source.Where(p=>!missing.Contains(p)).ToArray();
     deferredFiles=saved.Deferred==null?null:saved.Deferred.Where(p=>!missing.Contains(p)).ToArray();
     if(held.Count>0)rotationFilterHold.UnionWith(files.Where(held.Contains));
     emptyFilterView=ClonePoint(saved.EmptyView);oldFilterResults=saved.OldResults;catalogOptions=CopyOptions(saved.Options);lastListOptions=saved.ListOptions;openedFolder=saved.Folder;recursiveRoot=saved.Root;listSource=saved.List;openingSource=saved.Source;holdRenamedOrder=saved.Hold;viewingMarks=saved.Marks;marksReturn=saved.MarkParent;
     pendingUnmarks.Clear();foreach(var p in saved.PendingUnmarks) pendingUnmarks.Add(p);
     string selected=RenamePolicy.NextSurvivor(saved.Files,saved.Point.Path,files);var survivingSample=SamplePages.Surviving(saved.Point.Sample,files);if(survivingSample!=null && survivingSample.Length>0 && !survivingSample.Contains(selected,PicturePath.Comparer)) selected=survivingSample[0];index=Array.FindIndex(files,p=>PicturePath.Comparer.Equals(p,selected));
     SetGridSide(saved.Point.Side);samplePage=SamplePages.Surviving(saved.Point.Sample,files);gridStart=Math.Max(0,Array.FindIndex(files,p=>PicturePath.Comparer.Equals(p,saved.Point.First)));if(IsSample) gridStart=PageIndex(0);
     returnGridSide=saved.ReturnSide;returnGridIndex=saved.ReturnIndex;returnGridStart=saved.ReturnStart;returnGridSelected=saved.ReturnSelected;returnGridFirst=saved.ReturnFirst;returnSample=SamplePages.Surviving(saved.ReturnSample,files);
     returnGridViewport=saved.ReturnViewport;returnGridFocus=saved.ReturnFocus;returnGridFocusColumn=saved.ReturnFocusColumn;
     browseBack.AddRange(saved.Back.Select(ClonePoint));browseForward.AddRange(saved.Forward.Select(ClonePoint));foreach(int at in saved.Trail.Reverse()) pageTrail.Push(at);
     singleInfoMode=saved.SingleInfo;multiInfoMode=saved.MultiInfo;focusPath=saved.FocusPath;gridSelectionVisible=saved.Selection;gridSelectionPage=PageStart;pendingView=ClonePoint(saved.Point);if(pendingView.Path!=selected) pendingView=null;
    }finally {switchingWork=false;}
    foreach(var image in cellImages) {image.Picture=null;image.ReleaseFastView();}StopSingleGpu();surface.Picture=null;surface.ReleaseFastView();
    if(index>=0) {restoringBrowse=true;try {Navigate();}finally {restoringBrowse=false;}}else EmptyWork();
    hiddenGridTarget=HiddenTargetOnPage(saved.HiddenTarget);
    WatchFolder();UpdateChrome();return true;
   }catch(Exception ex) {(report??Notice)(I18n.T("無法切換清單")+" · "+ex.Message);return false;}finally {if(ticket==workVersion) restoringWork=false;}
  }
  void EmptyWork() {waitingForOpeningFrame=false;if(stripMode)ExitStripMode(false,false);index=-1;current=detailPath=presentedPath=null;presentedPosition=null;surface.Picture=null;surface.ReleaseFastView();foreach(var cell in cellImages){cell.Picture=null;cell.ReleaseFastView();}awaitingPicture=false;surface.AcceptInput=true;surface.Refresh();hint.Text=I18n.T("目前列表沒有可顯示的圖片。Ctrl+L 修改篩選，或右鍵暫停／清除篩選。");hint.Visibility=System.Windows.Visibility.Visible;RefreshGrid();UpdateStatus();}
  async void ToggleMarkedView() {
   if(fileBusy || restoringWork || incomingBusy) return;
   if(viewingMarks) {var parent=marksReturn;await RestoreWork(parent);return;}
   string path=settings.MarkListPath;if(String.IsNullOrWhiteSpace(path)) {Notice(I18n.T("請先在偏好設定指定標記清單。"));return;}
   try {
    int ticket=openVersion;var all=await Task.Run(()=>MarkedList.Read(path));var paths=await Task.Run(()=>all.Where(ArchiveSource.Exists).Where(p=>PhotoCatalog.Extensions.Contains(Path.GetExtension(p))).ToArray());if(ticket!=openVersion || !IsLoaded) return;if(paths.Length==0) {Notice(I18n.T("標記清單沒有可讀取的圖片。"));return;}
    AcceptMarks(all);var parent=CaptureWork();if(parent==null) {Notice(I18n.T("請先開啟圖片或書籍。"));return;}CancelIncoming();CancelActiveWork();ClearBrowseHistory();ClearGridReturn();marksReturn=parent;workId=new object();emptyFilterView=null;oldFilterResults=false;viewingMarks=true;pendingUnmarks.Clear();catalogOptions=new CatalogOptions {GroupDirectories=false};catalogFiles=files=paths;openedFolder=recursiveRoot=listSource=null;index=gridStart=0;Navigate();Notice(I18n.T("檢視已標記圖片 · Shift+B 返回原工作。"));
   }catch(Exception ex) {Notice(I18n.T("無法讀取標記清單：")+ex.Message);}
  }
  int LeaveMarkedPage(int target) {
   if(!viewingMarks || pendingUnmarks.Count==0) return target;
   string desired=target>=0 && target<files.Length?files[target]:null;var before=files;string first=files.Length>0?files[PageStart]:null;
   files=files.Where(p=>!pendingUnmarks.Contains(p)||marked.Contains(p)).ToArray();catalogFiles=catalogFiles.Where(p=>!pendingUnmarks.Contains(p)||marked.Contains(p)).ToArray();deferredFiles=null;pendingUnmarks.Clear();samplePage=SamplePages.Surviving(samplePage,files);gridStart=Math.Max(0,Array.IndexOf(files,first));index=Array.IndexOf(files,current);randomSamples.Reset();
   if(files.Length==0) {EmptyWork();return -1;}string next=RenamePolicy.NextSurvivor(before,desired,files);return Array.IndexOf(files,next);
  }
  void RemapSnapshot(WorkSnapshot work,string from,string to) {
   if(work==null)return;
   if(work.ReturnViewport!=null)work.ReturnViewport=work.ReturnViewport.Remap(from,to);
   work.ReturnFocus=RenamePolicy.Replace(work.ReturnFocus,from,to);
   work.HiddenTarget=RenamePolicy.Replace(work.HiddenTarget,from,to);
   if((settings.RenameRefresh||work.Options.Pairing!=RawPairMode.Separate)&&work.Catalog.Contains(from,PicturePath.Comparer)) {
    work.NeedsArrangement=true;work.Deferred=null;work.RotationHold=new string[0];
   }
   work.Files=RenamePolicy.Replace(work.Files,from,to);work.Catalog=RenamePolicy.Replace(work.Catalog,from,to);work.Deferred=RenamePolicy.Replace(work.Deferred,from,to);work.ReturnSample=RenamePolicy.Replace(work.ReturnSample,from,to);work.ReturnFirst=RenamePolicy.Replace(work.ReturnFirst,from,to);work.ReturnSelected=RenamePolicy.Replace(work.ReturnSelected,from,to);work.PendingUnmarks=RenamePolicy.Replace(work.PendingUnmarks,from,to);work.RotationHold=RenamePolicy.Replace(work.RotationHold,from,to);work.FocusPath=RenamePolicy.Replace(work.FocusPath,from,to);RemapPoint(work.Point,from,to);RemapPoint(work.EmptyView,from,to);foreach(var p in work.Back.Concat(work.Forward)) RemapPoint(p,from,to);RemapSnapshot(work.MarkParent,from,to);
  }
 }
}
