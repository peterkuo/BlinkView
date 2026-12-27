using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;

namespace BlinkView {
 sealed partial class Viewer {
  // This file is an explicitly saved review, never an automatically opened
  // source of file operations. Keep the schema independent of Settings,
  // caches, plug-ins, passwords, the undo journal and the WPF visual tree.
  sealed class PickSession {
   public string[] Catalog,Identities,Candidates,Checked,Roots;
   public int[] Stars;
   public string Revision;
   [ScriptIgnore] internal string ExpectedId;
   [ScriptIgnore] internal FileStamp Expected;
   [ScriptIgnore] internal bool Automatic;
   [ScriptIgnore] internal int ChangedPhotos;
   [ScriptIgnore] internal Dictionary<string,StarMark> Marks;
   [ScriptIgnore] internal Dictionary<string,FileStamp> CheckedStamps;
   public string SingleSource,Folder,RecursiveRoot;
   public Scan[] Scans;
   public View Original,Subset;
   public PickBrowseMode Mode;

   public sealed class Scan {
    public string[] Paths,Formats;
    public bool Recursive;
    public ListReadOptions Options() {
     return new ListReadOptions {IncludeSubfolders=Recursive,
      FolderExtensions=new HashSet<string>(Formats,StringComparer.OrdinalIgnoreCase)};
    }
   }

   public sealed class View {
    public string[] Visible,Deferred;
    public CatalogOptions Options;
    public bool Hold,ShowFocus,Fit,Fill;
    public string Focus,HiddenTarget,Path,First,ReturnFocus,ReturnFirst,ReturnSelected;
    public int Side,Rotation,ReturnSide,ReturnColumn;
    public double Zoom,X,Y;
    public static View Capture(WorkSnapshot work,double scale) {
     var p=work.Files.Length==0&&work.EmptyView!=null?work.EmptyView:work.Point;
     if(p.Sample!=null || work.ReturnSample!=null || work.List!=null || work.Marks || work.NeedsArrangement)
      throw new NotSupportedException();
     return new View {
      Visible=work.Files,Deferred=work.Deferred,Options=CopyOptions(work.Options),
      Hold=work.Hold,ShowFocus=work.Selection,Focus=work.FocusPath,HiddenTarget=work.HiddenTarget,
      Path=p.Path,First=p.First,Side=p.Side,Rotation=p.Rotation,
      Fit=p.Fit,Fill=p.Fill,Zoom=p.Zoom*scale,X=p.Pan.X*scale,Y=p.Pan.Y*scale,
      ReturnSide=work.ReturnSide,ReturnFirst=work.ReturnFirst,ReturnSelected=work.ReturnSelected,
      ReturnFocus=work.ReturnFocus,ReturnColumn=work.ReturnFocusColumn
     };
    }
    public WorkSnapshot Rebuild(HashSet<string> live,OpeningSource source,string[] originals,
      ListReadOptions options,double scale,bool separate,bool skipped,CancellationToken token,bool allowEmpty=false) {
     Require(Side>=1&&Side<=GridModes.PairSide&&ReturnSide>=0&&ReturnSide<=GridModes.PairSide&&
       Options!=null&&Enum.IsDefined(typeof(PhotoSort),Options.Sort)&&Enum.IsDefined(typeof(RawPairMode),Options.Pairing)&&
       Zoom>=0&&Zoom<=10000&&Math.Abs(X)<1e12&&Math.Abs(Y)<1e12);
     if(allowEmpty&&Visible.Length==0&&!Options.FilterPaused&&FilterHistory.HasCriteria(Options)) {
      return new WorkSnapshot {
       Id=new object(),Files=Visible,Catalog=originals,Source=source,Options=Options,ListOptions=options,Hold=Hold,
       Point=new BrowsePoint {Side=Side,Index=-1,Fit=true},
       EmptyView=Path!=null&&live.Contains(Path)?new BrowsePoint {Path=Path,First=First,Side=Side,Fit=Fit,Fill=Fill,
        Zoom=Zoom/scale,Rotation=Rotation,Pan=new Vector(X/scale,Y/scale)}:null,
       Back=new BrowsePoint[0],Forward=new BrowsePoint[0],Trail=new int[0],RotationHold=new string[0],PendingUnmarks=new string[0]
      };
     }
     // Rebuild only when a saved file disappeared. A former representative's
     // surviving mate must already belong to the identity-checked catalog.
     var pairs=skipped&&originals!=null&&Options.Pairing!=RawPairMode.Separate
      ?PhotoCatalog.ArrangeView(originals,Options,PhotoDates.Read,token):null;
     string[] list=pairs==null?Visible.Where(live.Contains).Distinct(PicturePath.Comparer).ToArray():pairs.PreserveOrder(Visible);
     if(list.Length==0)return null;
     var included=new HashSet<string>(list,PicturePath.Comparer);
     Func<string,string> map=p=>pairs==null?p:pairs.ForDisplay(p);
     string selected=RenamePolicy.NextSurvivor(Visible,map(Path),list);
     int at=Array.IndexOf(list,selected),first=Array.IndexOf(list,map(First));
     bool groups=separate&&Options.GroupDirectories;
     if(first<0||at<first||at>=first+FolderPages.Count(list,first,GridModes.Cells(Side),groups))
      first=FolderPages.Containing(list,at,GridModes.Cells(Side),groups);
     int back=Array.IndexOf(list,map(ReturnFirst));
     if(back<0&&ReturnSide>1)back=FolderPages.Containing(list,at,GridModes.Cells(ReturnSide),groups);
     bool same=PicturePath.Comparer.Equals(Path,selected);
     return new WorkSnapshot {
      Id=new object(),Files=list,Catalog=originals??list,
      Deferred=Deferred==null?null:Deferred.Where(live.Contains).Distinct(PicturePath.Comparer).ToArray(),
      Source=source,Options=Options,ListOptions=options,Hold=Hold,
      Selection=ShowFocus,FocusPath=included.Contains(map(Focus))?map(Focus):ShowFocus?selected:null,
      HiddenTarget=included.Contains(map(HiddenTarget))?map(HiddenTarget):null,
      Point=new BrowsePoint {Side=Side,Index=at,Path=selected,First=list[first],Fit=Fit||!same||Zoom==0,
       Fill=Fill&&same,Zoom=Zoom/scale,Rotation=same?Rotation:0,Pan=new Vector(X/scale,Y/scale)},
      ReturnSide=ReturnSide,ReturnStart=Math.Max(0,back),ReturnFirst=back<0?null:list[back],
      ReturnSelected=included.Contains(map(ReturnSelected))?map(ReturnSelected):selected,
      ReturnIndex=Math.Max(0,Array.IndexOf(list,map(ReturnSelected))),ReturnFocus=included.Contains(map(ReturnFocus))?map(ReturnFocus):selected,
      ReturnFocusColumn=ReturnColumn,Back=new BrowsePoint[0],Forward=new BrowsePoint[0],
      Trail=new int[0],RotationHold=new string[0],PendingUnmarks=new string[0]
     };
    }
   }

   public sealed class Resumed {
    internal PickSession OriginalData;
    internal WorkSnapshot Full,Review;
    internal PickBrowseMode Mode;
    internal string[] Candidates,Checked;
    internal Dictionary<string,FileStamp> CheckedStamps;
    internal int Skipped;
   }

   public static PickSession Capture(Viewer viewer) {
    var current=viewer.CaptureWork();
    var all=viewer.mother??current;
    var source=all.Source;
    if(source==null||all.Catalog.Length==0||source.OtherPaths.Length==0)throw new NotSupportedException();
    return new PickSession {
     Marks=new Dictionary<string,StarMark>(viewer.photoStars,PicturePath.Comparer),
     CheckedStamps=viewer.CapturePickStamps(viewer.picked),
     Catalog=all.Catalog,Original=View.Capture(all,viewer.surface.DeviceScale),
     Mode=viewer.pickBrowseMode,Subset=viewer.inSubset?View.Capture(current,viewer.surface.DeviceScale):null,
     Folder=all.Folder,RecursiveRoot=all.Root,SingleSource=source.SinglePath,Roots=source.OtherPaths,
     Scans=source.Scans.Select(s=>new Scan {Paths=s.Paths,Recursive=s.Options.IncludeSubfolders,Formats=s.Options.FolderExtensions.ToArray()}).ToArray(),
     Candidates=viewer.pickRound.Candidates.ToArray(),Checked=viewer.picked.ToArray()
    };
   }

   // Files contain local paths. Only opt in by selecting a file in a dialog.
   // DPAPI binds both paths and metadata to the Windows user and detects damage.
   const int MaxBytes=64*1024*1024;
   static readonly byte[] purpose=Encoding.ASCII.GetBytes("BlinkView/bvpicks/1");
   static JavaScriptSerializer Serializer() {
    return new JavaScriptSerializer {MaxJsonLength=MaxBytes,RecursionLimit=12};
   }
   static void Require(bool ok) {if(!ok)throw new InvalidDataException();}
   internal sealed class LocalPaths {
    readonly HashSet<string> folders=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    const FileAttributes Avoid=FileAttributes.ReparsePoint|FileAttributes.Offline|(FileAttributes)0x40000|(FileAttributes)0x400000;
    public bool Safe(string path,bool directory,bool mayBeMissing=false) {
     if(String.IsNullOrEmpty(path)||path.Length<3||path[1]!=':'||path[2]!='\\'||!Char.IsLetter(path[0])||
       path.IndexOf(':',2)>=0||path.IndexOf('|')>=0||Path.GetFullPath(path)!=path||
       path.IndexOf("\\BlinkView-Paste\\",StringComparison.OrdinalIgnoreCase)>=0)return false;
     var root=path.Substring(0,3);
     if(folders.Add(root)) {
      var kind=new DriveInfo(root).DriveType;
      if(kind!=DriveType.Fixed&&kind!=DriveType.Removable){folders.Remove(root);return false;}
     }
     string parent=Path.GetDirectoryName(path);
     if(parent!=null&&!folders.Contains(parent)&&!Safe(parent,true))return false;
     if(path.Length==3)return directory;
     FileAttributes attrs;
     try {attrs=File.GetAttributes(path);}
     catch(FileNotFoundException) {return mayBeMissing;}
     if((attrs&Avoid)!=0||((attrs&FileAttributes.Directory)!=0)!=directory)return false;
     if(directory)folders.Add(path);
     return true;
    }
    public bool IsPhoto(string path) {
     return PhotoCatalog.Extensions.Contains(Path.GetExtension(path))&&Safe(path,false);
    }
    public void CheckRoot(string path) {
     // A source may have been removed. Never follow a network shortcut or a
     // reparse point while restoring a list. No rescans take place on load.
     try {
      if(!Safe(path,true,true)&&!IsPhoto(path))throw new InvalidDataException();
     } catch(DirectoryNotFoundException) { }
    }
   }
   void CheckRoots(LocalPaths local) {
    Require(Catalog.Length>0&&Roots.Length>0&&Scans.Length>0&&Enum.IsDefined(typeof(PickBrowseMode),Mode));
    foreach(var scan in Scans)Require(scan.Paths.Length>0&&scan.Formats.All(PhotoCatalog.Extensions.Contains));
    foreach(string p in Roots.Concat(Scans.SelectMany(s=>s.Paths)).Concat(new[]{SingleSource,Folder,RecursiveRoot})
      .Where(p=>p!=null).Distinct(StringComparer.OrdinalIgnoreCase))local.CheckRoot(p);
   }
   static PickSession Read(string path,out FileStamp stamp) {
    Require(path.EndsWith(".bvpicks",StringComparison.OrdinalIgnoreCase)&&new LocalPaths().Safe(path,false));
    byte[] bytes;
    using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read)) {
     stamp=FileStamp.FromHandle(stream.SafeFileHandle);
     Require(stamp!=null&&stream.Length>0&&stream.Length<=MaxBytes);
     using(var reader=new BinaryReader(stream))bytes=reader.ReadBytes((int)stream.Length);
    }
    var raw=ProtectedData.Unprotect(bytes,purpose,DataProtectionScope.CurrentUser);
    var data=Serializer().Deserialize<PickSession>(Encoding.UTF8.GetString(raw));
    Require(data!=null&&data.Catalog.Length==data.Identities.Length&&data.Catalog.Length>0);
    return data;
   }
   public void Write(string path,CancellationToken token) {
    token.ThrowIfCancellationRequested();
    var local=new LocalPaths();
    Require(path.EndsWith(".bvpicks",StringComparison.OrdinalIgnoreCase)&&local.Safe(path,false,true));
    FileStamp prior=null;
    var old=File.Exists(path)?Read(path,out prior):null;
    if(Automatic&&(old==null||old.Revision!=ExpectedId||!FileStamp.Same(prior,Expected)))throw new IOException();
    Revision=Guid.NewGuid().ToString("N");
    CheckRoots(local);
    Identities=new string[Catalog.Length];
    Stars=new int[Catalog.Length];
    var changed=new HashSet<string>(PicturePath.Comparer);
    for(int i=0;i<Catalog.Length;i++) {
     token.ThrowIfCancellationRequested();
     if(!local.IsPhoto(Catalog[i]))throw new NotSupportedException();
     var stamp=FileStamp.ReadPhysical(Catalog[i]);
     Require(stamp!=null);
     string identity=stamp.SessionIdentity();
     FileStamp selected;
     if(CheckedStamps!=null&&CheckedStamps.TryGetValue(Catalog[i],out selected)&&!FileStamp.Same(selected,stamp)) {
      changed.Add(Catalog[i]);continue;
     }
     StarMark mark;
     if(Marks!=null&&Marks.TryGetValue(Catalog[i],out mark)) {
      // Never bind an earlier decision to a same-name replacement. Leave
      // a null identity so validation counts it among changed photos, even
      // if the earlier file subsequently returns to its original path.
      if(mark.Identity!=identity) {changed.Add(Catalog[i]);continue;}
      Stars[i]=mark.Value+1; // 0 = untouched, 1 = explicitly cleared
     }
     Identities[i]=identity;
    }
    ChangedPhotos=changed.Count;
    if(ChangedPhotos!=0) {
     Candidates=Candidates.Where(p=>!changed.Contains(p)).ToArray();
     Checked=Checked.Where(p=>!changed.Contains(p)).ToArray();
    }
    token.ThrowIfCancellationRequested();
    var raw=Encoding.UTF8.GetBytes(Serializer().Serialize(this));
    Require(raw.Length<=MaxBytes);
    // Exercise the same schema and view reconstruction before publication.
    // Only the verified source paths from the write pass may be restored.
    var decoded=Serializer().Deserialize<PickSession>(Encoding.UTF8.GetString(raw));
    var live=new HashSet<string>(Catalog,PicturePath.Comparer);
    live.ExceptWith(changed);
    Require(live.Count>0);
    decoded.Rebuild(live,Catalog.Where(live.Contains).ToArray(),1,false,token);
    var bytes=ProtectedData.Protect(raw,purpose,DataProtectionScope.CurrentUser);
    Require(bytes.Length<=MaxBytes);
    using(var guard=prior==null?null:new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete,1)) {
     if(guard!=null&&!FileStamp.Same(prior,FileStamp.FromHandle(guard.SafeFileHandle)))throw new IOException();
     CheckedPacket.Publish(path,bytes,prior,".bvpicks.tmp",token);
    }
   }
   public static Resumed Load(string path,double dpi,bool separate,CancellationToken token) {
    token.ThrowIfCancellationRequested();
    FileStamp unused;
    return Validate(Read(path,out unused),dpi,separate,token);
   }
   public static Resumed Validate(PickSession data,double dpi,bool separate,CancellationToken token) {
    token.ThrowIfCancellationRequested();
    var local=new LocalPaths();
    data.CheckRoots(local);
    Require(data.Stars==null||data.Stars.Length==data.Catalog.Length);
    data.Marks=new Dictionary<string,StarMark>(PicturePath.Comparer);
    var selected=new HashSet<string>(data.Checked,PicturePath.Comparer);
    var checkedStamps=new Dictionary<string,FileStamp>(PicturePath.Comparer);
    var live=new HashSet<string>(PicturePath.Comparer);
    var list=new List<string>();
    for(int i=0;i<data.Catalog.Length;i++) {
     token.ThrowIfCancellationRequested();
     string photo=data.Catalog[i];
     try {
      if(!local.IsPhoto(photo))continue;
      var stamp=FileStamp.ReadPhysical(photo);
      if(stamp!=null&&stamp.SessionIdentity()==data.Identities[i]&&live.Add(photo)) {
       list.Add(photo);
       if(selected.Contains(photo))checkedStamps.Add(photo,stamp);
       int n=data.Stars==null?0:data.Stars[i];
       if(n>=1&&n<=6)data.Marks[photo]=new StarMark(n-1,data.Identities[i]);
      }
     }catch(IOException) { } catch(UnauthorizedAccessException) { }
    }
    token.ThrowIfCancellationRequested();
    Require(list.Count>0);
    var result=data.Rebuild(live,list.ToArray(),dpi,separate,token);
    result.CheckedStamps=checkedStamps;
    return result;
   }
   Resumed Rebuild(HashSet<string> live,string[] list,double dpi,bool separate,CancellationToken token) {
    var data=this;
    var opening=new OpeningSource(data.SingleSource==null?data.Roots:new[]{data.SingleSource});
    opening.SetOtherPaths(data.Roots);
    foreach(var scan in data.Scans)opening.RememberScan(scan.Paths,scan.Options());
    var options=data.Scans.Last().Options();
    var subset=data.Subset==null?null:data.Subset.Rebuild(live,opening,null,options,dpi,separate,false,token);
    var full=data.Original.Rebuild(live,opening,list,options,dpi,separate,list.Length<data.Catalog.Length,token,
     subset!=null&&data.Mode!=PickBrowseMode.Source);
    Require(full!=null);
    full.Folder=data.Folder;full.Root=data.RecursiveRoot;
    return new Resumed {OriginalData=data,Full=full,Review=subset,Mode=subset==null?PickBrowseMode.Source:data.Mode,
     Candidates=data.Candidates.Where(live.Contains).ToArray(),Checked=data.Checked.Where(live.Contains).ToArray(),
     Skipped=data.Catalog.Length-list.Length};
   }
  }
  Dictionary<string,FileStamp> CapturePickStamps(IEnumerable<string> paths) {
   var stamps=new Dictionary<string,FileStamp>(PicturePath.Comparer);
   foreach(string path in paths)stamps[path]=PickedCopyStamp(path);
   return stamps;
  }
  bool CanSavePickSession {
   get {return ReviewControlsAvailable&&!preparingFiles&&!batchExportBusy&&!scanning&&!arranging&&!stripMode&&!IsSample&&
     !viewingMarks&&!cropActive&&listSource==null&&files.Length!=0&&openingSource!=null&&
     !ArchiveSource.IsEntry(files[0])&&PhotoCatalog.Extensions.Contains(Path.GetExtension(files[0]));}
  }

  // A modal dialog pumps the dispatcher. An external open, rescan or switch
  // may both start and finish before the picker, progress or exit dialog
  // returns. A busy flag alone cannot tell that the original work is gone.
  Func<bool> PickSessionGuard() {
   var id=workId;
   var list=files;
   var source=catalogFiles;
   int selection=pickVersion,probe=pathProbeVersion,work=workVersion,order=viewRevision,open=openVersion;
   return ()=>IsLoaded&&workId==id&&files==list&&catalogFiles==source&&pickVersion==selection&&
    pathProbeVersion==probe&&workVersion==work&&viewRevision==order&&openVersion==open;
  }

  static string PickProgressTitle {get{return I18n.T("挑片進度（限此 Windows 帳戶）");}}
  static string PickProgressFilter {get{return PickProgressTitle+"|*.bvpicks";}}

  void OfferPickSessionSave(Panel row,Window dialog) {
   if(!CanSavePickSession)return;
   var current=PickSessionGuard();
   var save=new Button {Content=new TextBlock {Text=I18n.T("儲存進度並繼續…"),
    TextWrapping=TextWrapping.Wrap,MaxWidth=340},Margin=new Thickness(0,0,8,6),Padding=new Thickness(14,6,14,6)};
   save.Click+=delegate {
    if(!current()){dialog.DialogResult=false;return;}
    if(SavePickSession(dialog)&&dialog.IsVisible)dialog.DialogResult=current();
   };
   row.Children.Add(save);
  }

  // ConfirmExitWithPicks must have the result before the close or incoming
  // request can continue. A modal progress window keeps the dispatcher alive
  // while the worker checks identities. Closing it requests cancellation.
  static bool RunPickSessionJob(Window owner,Func<CancellationToken,Task> job) {
   var wait=new Window {Owner=owner,Title=PickProgressTitle,ShowInTaskbar=false,
    FlowDirection=owner.FlowDirection,WindowStartupLocation=WindowStartupLocation.CenterOwner,
    Width=360,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize};
   var panel=new StackPanel {Margin=new Thickness(16)};
   panel.Children.Add(new TextBlock {Text=I18n.T("正在處理挑片進度…"),TextWrapping=TextWrapping.Wrap});
   var cancel=new Button {Content=I18n.T("取消"),Padding=new Thickness(12,5,12,5),Margin=new Thickness(0,10,0,0),
    HorizontalAlignment=HorizontalAlignment.Right};
   panel.Children.Add(cancel);wait.Content=panel;
   using(var stop=new CancellationTokenSource()) {
    bool done=false,success=false;
    Exception failure=null;
    Action abort=()=>{cancel.IsEnabled=false;stop.Cancel();};
    cancel.Click+=delegate {abort();};
    wait.Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e) {
     if(!done){e.Cancel=true;abort();}
    };
    wait.Loaded+=async delegate {
     try {await job(stop.Token);success=!stop.IsCancellationRequested;}
     catch(OperationCanceledException) { }
     catch(Exception ex){failure=ex;}
     finally {done=true;wait.Close();}
    };
    wait.ShowDialog();
    if(failure!=null)throw failure;
    return success;
   }
  }

  bool SavePickSession(Window owner) {
   try {
    if(!CanSavePickSession)throw new NotSupportedException();
    var current=PickSessionGuard();
    var picker=new Microsoft.Win32.SaveFileDialog {Title=PickProgressTitle,Filter=PickProgressFilter,
     DefaultExt=".bvpicks",AddExtension=true,OverwritePrompt=true};
    if(picker.ShowDialog(owner)!=true||!current())return false;
    if(!CanSavePickSession)throw new NotSupportedException();
    string path=picker.FileName;
    var snapshot=PickSession.Capture(this);
    if(!RunPickSessionJob(owner,t=>Task.Run(()=>snapshot.Write(path,t),t)))return false;
    if(!current())return false;
    OnPickFileSaved(path,snapshot);
    if(owner==pickedReviewWindow)owner.Close();
    Notice(snapshot.ChangedPhotos==0?I18n.T("已儲存挑片進度。"):PickSaveSummary(snapshot));
    return true;
   }catch(Exception ex) {
    if(!owner.IsVisible)return false;
    MessageBox.Show(owner,ex is NotSupportedException?
     I18n.T("只支援本機照片和資料夾，請先完成掃描並離開連續捲動。"):
     I18n.T("無法儲存挑片進度，請確認照片、檔名和儲存位置。"),PickProgressTitle,MessageBoxButton.OK,MessageBoxImage.Warning);
    return false;
   }
  }

  async Task<bool> ResumePickSession(PickSession.Resumed data) {
   pausePickSave++;
   try {return await ResumePickSessionCore(data);}
   finally {pausePickSave--;}
  }
  async Task<bool> ResumePickSessionCore(PickSession.Resumed data) {
   // Validation, cancellation and the decision about the existing picks all
   // precede the switch. Never execute an old journal or an imported command.
   if(!IsLoaded||!CanOrganize()||cropActive)return false;
   var current=PickSessionGuard();
   if(picked.Count>0||starsDirty||autoPending) {
    if(!ConfirmExitWithPicks(picked.Count)||!current()||!CanOrganize()||cropActive)return false;
    // The user may have spent minutes in the prompt or saved a different
    // session to the same path. Recheck the originally chosen snapshot.
    var original=data.OriginalData;
    double dpi=surface.DeviceScale;
    bool separate=settings.SeparateFolders;
    if(!RunPickSessionJob(this,t=>Task.Run(()=>data=PickSession.Validate(original,dpi,separate,t),t)))return false;
   }
   if(!current()||!CanOrganize()||cropActive)return false;
   CancelIncoming();
   if(stripMode)ExitStripMode(false,false);
   ResetPdfSelection();
   ResetViewLock();
   var saved=data.Review??data.Full;
   foreach(var item in new[]{data.Full,data.Review}) {
    if(item==null)continue;
    item.SingleInfo=singleInfoMode;item.MultiInfo=multiInfoMode;
   }
   if(!await RestoreWork(saved))return false;
   ForgetSelectionWork();
   workId=saved.Id;
   mother=data.Review!=null?data.Full:null;pickBrowseMode=data.Mode;
   focusPath=saved.FocusPath;gridSelectionVisible=saved.Selection;gridSelectionPage=PageStart;
   photoStars=data.OriginalData.Marks;
   pickRound.Record(data.Candidates);AddVerifiedPicks(data.Checked,data.CheckedStamps);PicksChanged();
   lastImportErrors=new string[0];lastOtherTargets=null;
   UpdatePickMarks();RefreshGrid();UpdateSelectionButtons();UpdateChrome();
   Notice(I18n.F("已恢復挑片進度，略過 {0} 張遺失或變更的照片。",data.Skipped.ToString("N0")));
   return true;
  }

  async void OpenPickSession() {
   if(!CanOrganize()||cropActive)return;
   try {
    var current=PickSessionGuard();
    var picker=new Microsoft.Win32.OpenFileDialog {Title=PickProgressTitle,Filter=PickProgressFilter,
     CheckFileExists=true,Multiselect=false};
    if(picker.ShowDialog(this)!=true||!current())return;
    string path=picker.FileName;
    double dpi=surface.DeviceScale;
    bool separate=settings.SeparateFolders;
    PickSession.Resumed result=null;
    if(!RunPickSessionJob(this,t=>Task.Run(()=>{result=PickSession.Load(path,dpi,separate,t);},t)))return;
    if(current())await ResumePickSession(result);
   }catch(Exception) {
    if(!IsVisible)return;
    MessageBox.Show(this,I18n.T("無法開啟挑片進度，請確認帳戶、檔案和原始照片。"),PickProgressTitle,
     MessageBoxButton.OK,MessageBoxImage.Warning);
   }
  }
 }
}
