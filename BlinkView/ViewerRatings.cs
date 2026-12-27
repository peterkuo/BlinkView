using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Threading;
namespace BlinkView {
 sealed partial class Viewer {
  sealed class StarMark {
   public readonly int Value;
   public readonly string Identity;
   public StarMark(int value,string identity) {Value=value;Identity=identity;}
  }
  Dictionary<string,StarMark> photoStars=new Dictionary<string,StarMark>(PicturePath.Comparer);
  bool starsDirty;
  bool Ratable(string path) {
   return !stripMode&&!viewingMarks&&!IsSample&&listSource==null&&!cropActive&&path!=null&&
    !ArchiveSource.IsEntry(path)&&!PdfSource.IsEntry(path)&&path.Length>3&&path[1]==':'&&
    PhotoCatalog.Extensions.Contains(Path.GetExtension(path));
  }
  string StarsPrefix(string path) {
   StarMark mark;
   if(path==null||!photoStars.TryGetValue(path,out mark)||mark.Value==0)return "";
   var stamp=DisplayedStamp(path);
   return stamp!=null&&mark.Identity==stamp.SessionIdentity()?new string('★',mark.Value)+"  ":"";
  }
  void RatePhoto(string path,int value) {
   if(!Ratable(path)||value<0||value>5||!CanOrganize(true)||!RequirePictureTarget(path)||!RequireDrawnFile(path))return;
   var stamp=DisplayedStamp(path);
   if(stamp==null||!AvailablePickPaths().Contains(path))return;
   photoStars[path]=new StarMark(value,stamp.SessionIdentity());
   starsDirty=true;PicksChanged();UpdateInfo();
   Notice(value==0?I18n.T("已清除星等"):new string('★',value));
  }
  void RefreshRotatedRating(string path,FileStamp before,FileStamp after) {
   StarMark mark;
   // Preserve an explicit zero, too. A stale mark must stay bound to its
   // old file so a subsequent checkpoint still rejects a replacement.
   if(!photoStars.TryGetValue(path,out mark)||mark.Identity!=before.SessionIdentity())return;
   photoStars[path]=new StarMark(mark.Value,after.SessionIdentity());
   starsDirty=true;
  }
  void RemapRatings(Func<string,string> remap) {
   foreach(var p in photoStars.ToArray()) {
    string next=remap(p.Key);
    if(next==p.Key)continue;
    starsDirty=true;
    photoStars.Remove(p.Key);
    var stamp=FileStamp.ReadPhysical(next);
    if(stamp==null)continue;
    string id=stamp.SessionIdentity();
    if(id.Substring(0,id.LastIndexOf('-'))==p.Value.Identity.Substring(0,p.Value.Identity.LastIndexOf('-')))
     photoStars[next]=new StarMark(p.Value.Value,id);
   }
  }
  async void ReviewStars(int min) {
   if(!CanOrganize())return;
   var currentCheck=PickSessionGuard();
   var source=mother==null?files:mother.Files;
   var marks=new Dictionary<string,StarMark>(photoStars,PicturePath.Comparer);
   var next=await Task.Run(()=>source.Where(p=>{
    StarMark m;
    if(!marks.TryGetValue(p,out m)||m.Value<min)return false;
    var f=FileStamp.ReadPhysical(p);
    return f!=null&&f.SessionIdentity()==m.Identity;
   }).ToArray());
   if(!currentCheck()||!CanOrganize())return;
   if(next.Length==0){Notice(I18n.T("沒有符合星等的照片。"));return;}
   if(await SwitchPickedView(PickBrowseMode.Rated,next,Notice))
    Notice(I18n.F("{0} 星以上 · {1} 張",min,files.Length));
  }
  MenuItem StarsMenu(string path,bool context) {
   var top=new MenuItem {Header=I18n.T("照片星等")};
   var subset=new MenuItem {Header=I18n.T("只看指定星等以上")};
   for(int i=0;i<=5;i++) {
    int n=i;
    string stars=new string('★',i);
    var set=Command(i==0?"清除星等":stars,()=>RatePhoto(context?path:FocusedPicture(),n),"Shift+"+n);
    set.IsChecked=i>0&&StarsPrefix(path).Trim()==stars;
    top.Items.Add(set);
    if(n>0)subset.Items.Add(Command(stars,()=>ReviewStars(n)));
   }
   top.Items.Add(new Separator());top.Items.Add(subset);
   top.ToolTip=I18n.T("星等只套用到目前的照片，匯出 XMP 時才會寫入旁檔。");
   if(!context)top.Items.Add(Command(ImportRating,()=>HandoffFiles(files,Handoff.Read)));
   return top;
  }

  // Opt in by choosing the session file. Never save over an external change.
  DispatcherTimer pickSaveTimer;
  string autoPath,autoLastShown,autoId;
  FileStamp autoStamp;
  int autoChange,autoSide,autoSkipped;
  double autoZoom;
  bool autoPending,enableOnSave;
  int pausePickSave;
  Task pickWriteTask;
  CancellationTokenSource autoWriting;
  void StopPickSave() {
   if(pickSaveTimer!=null)pickSaveTimer.Stop();
   if(autoWriting!=null)autoWriting.Cancel();
   autoPath=autoLastShown=autoId=null;autoStamp=null;autoPending=false;autoSkipped=0;
  }
  void ResetRatings() {
   StopPickSave();photoStars.Clear();starsDirty=false;
  }
  static string PickSaveSummary(PickSession state) {
   return PickProgressTitle+" · "+I18n.F("已完成 {0} 項，略過或失敗 {1} 項。",
    state.Catalog.Length-state.ChangedPhotos,state.ChangedPhotos);
  }
  void OnPickFileSaved(string path,PickSession state) {
   var enable=enableOnSave||autoPath!=null;
   StopPickSave();starsDirty=false;
   if(!enable)return;
   autoStamp=FileStamp.ReadPhysical(path);
   if(autoStamp==null)throw new IOException();
   autoId=state.Revision;autoPath=path;autoSkipped=state.ChangedPhotos;
   autoLastShown=InfoTargetPath();autoSide=gridSide;autoZoom=surface.Zoom;
  }
  MenuItem AutoSavePickMenu() {
   var item=Command("自動儲存挑片進度…",()=>{
    if(autoPath!=null){StopPickSave();return;}
    enableOnSave=true;
    try {SavePickSession(this);}finally {enableOnSave=false;}
   },enabled:autoPath!=null||CanSavePickSession);
   item.IsChecked=autoPath!=null;
   if(autoPath!=null)item.ToolTip=autoPath;
   return item;
  }
  void TrackPickView(string path) {
   if(autoPath==null||restoringWork||path==null)return;
   if(autoLastShown==path&&autoSide==gridSide&&autoZoom==surface.Zoom)return;
   autoLastShown=path;autoSide=gridSide;autoZoom=surface.Zoom;QueuePickSave();
  }
  void QueuePickSave() {
   if(autoPath==null)return;
   autoPending=true;autoChange++;
   if(pickSaveTimer==null) {
    pickSaveTimer=new DispatcherTimer {Interval=TimeSpan.FromSeconds(2)};
    pickSaveTimer.Tick+=delegate {FlushPickSave();};
   }
   // Coalesce continuous navigation, but still checkpoint long sessions.
   if(!pickSaveTimer.IsEnabled)pickSaveTimer.Start();
  }
  void FlushPickSave() {
   if(pausePickSave!=0||autoWriting!=null||!CanSavePickSession)return;
   pickSaveTimer.Stop();
   if(autoPath==null||!IsLoaded||!autoPending)return;
   pickWriteTask=WritePickSave();
  }
  async Task WritePickSave() {
   int version=autoChange;
   string path=autoPath;
   var cancel=autoWriting=new CancellationTokenSource();
   try {
    var state=PickSession.Capture(this);
    state.Expected=autoStamp;state.Automatic=true;state.ExpectedId=autoId;
    var stamp=await Task.Run(()=>{state.Write(path,cancel.Token);return FileStamp.ReadPhysical(path);});
    if(cancel.IsCancellationRequested)return;
    if(stamp==null)throw new IOException();
    autoStamp=stamp;autoId=state.Revision;
    if(state.ChangedPhotos>0&&autoSkipped!=state.ChangedPhotos)Notice(PickSaveSummary(state));
    autoSkipped=state.ChangedPhotos;
    if(version==autoChange){autoPending=false;starsDirty=false;}
   }catch(Exception) {
    if(!cancel.IsCancellationRequested) {
     StopPickSave();
     // Losing the destination does not mean the last change was saved.
     autoPending=true;
     Notice(I18n.T("自動儲存已停止，請另存挑片進度。"));
    }
   }finally {autoWriting=null;cancel.Dispose();}
  }
 }
}
