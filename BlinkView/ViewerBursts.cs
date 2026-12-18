using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace BlinkView {
 sealed partial class Viewer {
  // A single command looks only as far as its requested group. No reordering,
  // background indexing, persistent grouping or implicit picks.
  sealed class BurstSearch {
   sealed class Shot {
    public string Camera,Folder,Stem;
    public DateTime Taken;
    public FileStamp Stamp;
   }
   readonly PickSession.LocalPaths local=new PickSession.LocalPaths();
   readonly Dictionary<int,Shot> read=new Dictionary<int,Shot>();
   readonly string[] paths;
   readonly long gap;
   readonly CancellationToken token;

   public BurstSearch(string[] paths,int seconds,CancellationToken token) {
    this.paths=paths;gap=seconds*TimeSpan.TicksPerSecond;this.token=token;
   }
   static string Tag(BitmapMetadata meta,string key) {
    return meta.ContainsQuery(key)?(Convert.ToString(meta.GetQuery(key),CultureInfo.InvariantCulture)??"").Trim(' ','\0'):"";
   }
   Shot ReadShot(string path) {
    if(!local.IsPhoto(path))return null;
    using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)) {
     var before=FileStamp.FromHandle(stream.SafeFileHandle);
     var date=PhotoDates.Read(path);
     if(before==null||!date.HasValue)return null;
     token.ThrowIfCancellationRequested();
     // PhotoDates also accepts creation dates. Require the actual original
     // exposure time and a model on this handle, even for cached dates.
     var decoder=BitmapDecoder.Create(stream,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None);
     var meta=decoder.Frames[0].Metadata as BitmapMetadata;
     if(meta==null)return null;
     // The Windows RAW codec exposes the IFD but can throw for meta.Format.
     string root=meta.ContainsQuery("/ifd/{ushort=272}")?"/ifd/":"/app1/ifd/";
     string model=Tag(meta,root+"{ushort=272}");
     string original=Tag(meta,root+"exif/{ushort=36867}");
     if(model.Length==0||original!=date.Value.ToString("yyyy:MM:dd HH:mm:ss",CultureInfo.InvariantCulture))return null;
     string camera=Tag(meta,root+"{ushort=271}")+"\n"+model+"\n"+Tag(meta,root+"exif/{ushort=42033}");
     string fraction=Tag(meta,root+"exif/{ushort=37521}");
     DateTime taken=date.Value;
     if(fraction.Length>0) {
      int ticks;
      if(!Int32.TryParse(fraction.PadRight(7,'0').Substring(0,7),NumberStyles.None,CultureInfo.InvariantCulture,out ticks))return null;
      taken=taken.AddTicks(ticks);
     }
     if(!FileStamp.Same(before,FileStamp.ReadPhysical(path)))return null;
     return new Shot {Camera=camera,Folder=Path.GetDirectoryName(path),Stem=Path.GetFileNameWithoutExtension(path),
      Taken=taken,Stamp=before};
    }
   }
   Shot At(int i) {
    token.ThrowIfCancellationRequested();
    Shot value;
    if(read.TryGetValue(i,out value))return value;
    try {value=ReadShot(paths[i]);}
    catch(OperationCanceledException){throw;}
    catch(OutOfMemoryException){throw;}
    catch(Exception){value=null;} // Unreadable metadata breaks the run.
    read.Add(i,value);return value;
   }
   int Edge(int start,int step) {
    var prior=At(start);
    while(prior!=null&&start+step>=0&&start+step<paths.Length) {
     var next=At(start+step);
     if(next==null||!String.Equals(prior.Folder,next.Folder,StringComparison.OrdinalIgnoreCase)||
        prior.Camera!=next.Camera||Math.Abs(prior.Taken.Ticks-next.Taken.Ticks)>gap)break;
     start+=step;prior=next;
    }
    return start;
   }
   bool MultipleShots(int first,int last) {
    // A JPEG and its same-name RAW alone do not establish a burst.
    for(int i=first+1;i<=last;i++)
     if(!String.Equals(At(first).Stem,At(i).Stem,StringComparison.OrdinalIgnoreCase))return true;
    return false;
   }
   public string[] Find(int at,int direction,FileStamp displayed) {
    token.ThrowIfCancellationRequested();
    if(!local.IsPhoto(paths[at])||!FileStamp.Same(displayed,FileStamp.ReadPhysical(paths[at])))throw new IOException();
    int first=direction<=0?Edge(at,-1):at,last=direction>=0?Edge(at,1):at;
    if(direction!=0) {
     do {
      if(direction<0) {last=first-1;if(last<0)return null;first=Edge(last,-1);}
      else {first=last+1;if(first>=paths.Length)return null;last=Edge(first,1);}
     } while(!MultipleShots(first,last));
    } else if(!MultipleShots(first,last))return null;
    var members=new string[last-first+1];
    for(int i=first;i<=last;i++) {
     if(!FileStamp.Same(At(i).Stamp,FileStamp.ReadPhysical(paths[i])))throw new IOException();
     members[i-first]=paths[i];
    }
    if(!FileStamp.Same(displayed,FileStamp.ReadPhysical(paths[at])))throw new IOException();
    return members;
   }
  }

  int burstGapSeconds=1;
  CancellationTokenSource burstSearch;
  MenuItem BurstMenu() {
   var menu=new MenuItem {Header=I18n.T("連拍群組")};
   var pending=burstSearch;
   if(pending!=null) {
    menu.Items.Add(Command("取消",()=>{
     if(burstSearch==pending){pending.Cancel();Notice(I18n.T("已取消剩餘項目"));}
    }));
    return menu;
   }
   menu.IsEnabled=CanComparePhotos()&&!viewingMarks;
   menu.Items.Add(Command("本組第一張",()=>BrowseBurst(0)));
   menu.Items.Add(Command("上一組連拍",()=>BrowseBurst(-1)));
   menu.Items.Add(Command("下一組連拍",()=>BrowseBurst(1)));
   if(inSubset)menu.Items.Add(Command(ReturnToListLabel,ToggleQuickPickedView,"Shift+B / Backspace"));
   else menu.Items.Add(Command("只瀏覽本組",()=>BrowseBurst(0,true)));
   menu.Items.Add(new Separator());
   foreach(int seconds in new[]{1,2,5}) {
    var item=Command(I18n.F("相鄰拍攝間隔不超過 {0} 秒",seconds),()=>burstGapSeconds=seconds);
    item.IsChecked=burstGapSeconds==seconds;menu.Items.Add(item);
   }
   return menu;
  }

  async void BrowseBurst(int direction,bool only=false) {
   if(burstSearch!=null||!CanComparePhotos()||viewingMarks||only&&inSubset||!CanOrganize())return;
   var source=files;
   string focus=FocusedPicture();
   int at=Array.FindIndex(source,p=>PicturePath.Comparer.Equals(p,focus));
   if(at<0)return;
   var stamp=DisplayedStamp(focus);
   if(stamp==null){Notice(I18n.T("檔案已變更或無法核對，已略過。"));return;}
   var guard=PickSessionGuard();
   int page=playbackPageVersion;
   Func<bool> valid=()=>guard()&&page==playbackPageVersion&&CanComparePhotos()&&
    PicturePath.Comparer.Equals(focus,FocusedPicture())&&FileStamp.Same(stamp,DisplayedStamp(focus));
   var job=burstSearch=new CancellationTokenSource();
   var timer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(150)};
   timer.Tick+=delegate {if(!valid())job.Cancel();};
   timer.Start();
   Notice(I18n.T("讀取中…"));
   string[] group;
   try {
    var search=new BurstSearch(source,burstGapSeconds,job.Token);
    group=await Task.Run(()=>search.Find(at,direction,stamp),job.Token);
    if(job.IsCancellationRequested||!valid()||!CanOrganize())return;
   } catch(OperationCanceledException){return;}
   catch(Exception) {
    if(!job.IsCancellationRequested&&valid())Notice(I18n.T("檔案已變更或無法核對，已略過。"));
    return;
   } finally {timer.Stop();burstSearch=null;job.Dispose();}
   if(group==null) {
    Notice(I18n.T("找不到符合間隔的連拍。請確認相鄰照片有拍攝時間和相機資訊。"));return;
   }
   if(only) {
    if(!await SwitchPickedView(PickBrowseMode.Burst,group,Notice))return;
    if(pickedReviewWindow!=null)pickedReviewWindow.Close();
   }
   string destination=only?focus:group[0];
   int next=Array.FindIndex(files,p=>PicturePath.Comparer.Equals(p,destination));
   if(next<0)return;
   if(!PicturePath.Comparer.Equals(current,destination))
    JumpTo(next,alignPage:true,activateOrder:false,applyRotationFilter:false);
   if(gridSide>1&&PicturePath.Comparer.Equals(current,destination))SetGridFocus(PageSlot(index),waitForPage:!PagePresented);
   Notice(I18n.F("連拍共 {0} 張",only?files.Length:group.Length));
  }
 }
}
