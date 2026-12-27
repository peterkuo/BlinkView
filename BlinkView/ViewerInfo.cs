using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
namespace BlinkView {
 sealed partial class Viewer {
  readonly StackPanel infoPanel=new StackPanel {HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(8,6,40,0),IsHitTestVisible=false};
  readonly OverlayText infoZoom=new OverlayText(),infoCount=new OverlayText();
  OpeningSource openingSource;

  sealed class OpeningSource {
   internal ArchiveSource.ComicWindow Comics;
   readonly string firstName;
   string singlePath;
   readonly int count;
   public string[] OtherPaths {get; private set;}
   public OpeningSource(string[] inputs,bool clipboardBitmap=false,string folder=null) {
    string firstPath=inputs[0];
    count=inputs.Length;
    OtherPaths=folder!=null?new[]{ArchiveSource.SourcePath(folder)}:inputs.ToArray();
    if(count==1)singlePath=firstPath;
    if(clipboardBitmap)return;
    string path=ArchiveSource.Container(firstPath).Replace('/','\\').TrimEnd('\\');
    firstName=path.Substring(path.LastIndexOf('\\')+1);
    if(firstName.Length==2&&firstName[1]==':')firstName+="\\";
   }
   readonly List<SourceScan> scans=new List<SourceScan>();
   public SourceScan[] Scans {get{return scans.ToArray();}}
   public void RememberScan(IEnumerable<string> paths,ListReadOptions options) {
    var saved=paths.Distinct(PicturePath.Comparer).ToArray();
    if(saved.Length==0)return;
    var prior=scans.LastOrDefault();
    if(prior!=null&&prior.Options.SameScope(options)) {
     scans[scans.Count-1]=new SourceScan(prior.Paths.Union(saved,PicturePath.Comparer).ToArray(),prior.Options);
    } else scans.Add(new SourceScan(saved,options.Snapshot()));
   }
   // Preserve the opening label. Only the paths used to rescan or inspect explicit sources move.
   public void RemapFile(string from,string to) {
    singlePath=RenamePolicy.Replace(singlePath,from,to);
    SetOtherPaths(RenamePolicy.Replace(OtherPaths,from,to));
    for(int i=0;i<scans.Count;i++) {
     var scan=scans[i];
     if(scan.Paths.Contains(from,PicturePath.Comparer))
      scans[i]=new SourceScan(RenamePolicy.Replace(scan.Paths,from,to),scan.Options);
    }
   }
   public string SinglePath {get{return singlePath;}}
   public void SetOtherPaths(IEnumerable<string> paths) {
    OtherPaths=paths.Distinct(PicturePath.Comparer).ToArray();
   }
   public string Label() {
    if(firstName==null)return I18n.T("剪貼簿圖片");
    return count==1?firstName:I18n.F("{0} 等 {1} 項",firstName,count);
   }
   public bool IsSingleSource(string path) {
    return PicturePath.Comparer.Equals(singlePath,path);
   }
  }
  long infoDynamicAt;string infoDynamic="",infoDataPath,infoDate="",infoSize="",infoExif="";int infoDataFields;
  bool HasInfo(int n) {return (settings.InfoFields&(1<<n))!=0;}
  void InitializeInfo(Grid stage) {
   var row=new Grid();row.ColumnDefinitions.Add(new ColumnDefinition());row.ColumnDefinitions.Add(new ColumnDefinition {Width=GridLength.Auto});row.ColumnDefinitions.Add(new ColumnDefinition {Width=GridLength.Auto});
   row.Children.Add(filename);Grid.SetColumn(infoZoom,1);row.Children.Add(infoZoom);Grid.SetColumn(infoCount,2);row.Children.Add(infoCount);infoPanel.Children.Add(row);infoPanel.Children.Add(overlayInfo);
   var normal=new SolidColorBrush(Color.FromArgb(190,195,200,208));foreach(var t in new[]{filename,infoZoom,infoCount,overlayInfo}) {t.FontSize=12;t.Foreground=normal;t.Padding=new Thickness(10,5,10,5);t.VerticalAlignment=VerticalAlignment.Top;}
   infoZoom.FontFamily=infoCount.FontFamily=new FontFamily("Consolas");infoZoom.TextAlignment=infoCount.TextAlignment=TextAlignment.Right;overlayInfo.Padding=new Thickness(10,0,10,5);stage.Children.Add(infoPanel);
  }
  string InfoTargetPath() {
   if(stripMode) return index>=0&&index<files.Length?files[index]:current;
   if(gridSide==1) return DisplayedSinglePath;
   int slot=TargetGridSlot();
   if(slot>=0) { int at=PageIndex(slot); if(at>=0&&at<files.Length) return files[at]; }
   return current;
  }
  Picture InfoTargetPicture() {
   if(stripMode) return StripCurrentPicture();
   if(gridSide==1) return surface.Picture;
   int slot=TargetGridSlot();
   if(slot>=0&&slot<cellImages.Length) {
    int at=PageIndex(slot);
    if(at>=0&&at<files.Length) return at==index?surface.Picture:cellImages[slot].Picture;
   }
   return surface.Picture;
  }
  CancellationTokenSource infoDataCts;
  void LoadInfoData(string target) {
   int wanted=settings.InfoFields&(2|4|(1<<13));if(PicturePath.Comparer.Equals(target,infoDataPath) && wanted==infoDataFields) return;
   var prevCts=infoDataCts;infoDataCts=null;if(prevCts!=null){try{prevCts.Cancel();}catch{}}
   infoDataPath=target;infoDataFields=wanted;infoDate=infoSize=infoExif="";infoDynamicAt=0;if(target==null || wanted==0) return;string path=target;
   var cts=new CancellationTokenSource();infoDataCts=cts;var token=cts.Token;
   Task.Run(()=> {
    using(new ArchiveScope(false,token))
    using(new PdfSource.PriorityScope(PdfSource.RenderPriority.Preload)) {
     token.ThrowIfCancellationRequested();
     long? size=(wanted&2)!=0?PhotoCatalog.ReadSize(path):null;
     token.ThrowIfCancellationRequested();
     DateTime? date=(wanted&4)!=0?PhotoDates.Read(path):null;
     token.ThrowIfCancellationRequested();
     string exif=(wanted&(1<<13))!=0?PhotoExif.Read(path):"";
     return new[]{size.HasValue?(size.Value/1048576.0).ToString("0.##")+" MiB":I18n.T("大小未知"),date.HasValue?date.Value.ToString("yyyy-MM-dd HH:mm:ss"):I18n.T("無拍攝日期"),exif};
    }
   },token).ContinueWith(task=> {
    try {
     if(task.IsCanceled || Dispatcher.HasShutdownStarted) return;
     Dispatcher.BeginInvoke(new Action(()=> {
      if(infoDataCts!=cts||infoDataPath!=path||!PicturePath.Comparer.Equals(InfoTargetPath(),path)||infoDataFields!=wanted)return;
      if(task.IsFaulted) {infoSize=infoDate=I18n.T("資料讀取失敗");infoExif="";}
      else {infoSize=task.Result[0];infoDate=task.Result[1];infoExif=task.Result[2];}
      if(gridSide>1)UpdateInfo();else UpdateStatus();
     }));
    } finally {
     try { cts.Dispose(); } catch {}
    }
   });
  }
  string ReadingName(string path,bool identifyItem) {
   bool ignored;
   return ReadingItemName(path,identifyItem,out ignored);
  }
  string ReadingItemName(string path,bool identifyItem,out bool bookPage) {
   bookPage=false;
   if(String.IsNullOrEmpty(path))return "";
   string container,entry;
   if(ArchiveSource.Split(path,out container,out entry)) {
    bool pdf=PdfSource.Supports(container);
    bookPage=pdf||BookFormats.IsImageBook(container)||TiffBook.IsTiff(container);
    if(pdf)return identifyItem?"#"+PdfTextSearch.PageNumber(path):"";
    return Path.GetFileName(entry);
   }
   if(!identifyItem&&openingSource!=null&&openingSource.IsSingleSource(path))return "";
   return Path.GetFileName(path);
  }
  string lastPhotoQuality,lastPhotoRenderer;
  string PhotoQualityText() {
   var pic=surface.Picture;
   if(gridSide!=1||stripMode||pic==null||pic.IsPdf||pic.Rows!=null||surface.AnimationFrame!=null||
      surface.Zoom*surface.DeviceScale<1-0.000001||surface.ShowingHistory||!HasPresentedView)return "";
   if(rawInspectPending)return I18n.T("正在解碼 RAW…");
   if(ShowingDevelopedRaw)return I18n.T("RAW · 完整解碼");
   if(RegionEnabled())return RegionQualityText();
   string preview=ImageSurface.PreviewLabel(pic);
   if(preview==null)return pic.Engine=="WIC / RAW"?"RAW · WIC":I18n.T("原圖");
   if(loadingDetail&&!pic.RawPreview)return I18n.T("正在載入原圖");
   if(PicturePath.Comparer.Equals(pageLoadErrorPath,current))return I18n.T("預覽（原圖載入失敗）");
   return preview;
  }
  void UpdateInfo() {
   if((rawInspectPending || rawOwner!=null || RawWarming) && !SinglePhotoView)ReleaseRawInspection();
   if(viewOptionsMenu.IsOpen)UpdateStripUniformWidthControl();
   infoPanel.Width=Math.Max(100,imageHost.ActualWidth-50);
   string shown=InfoTargetPath();
   filename.Text=MarkPrefix(shown)+StarsPrefix(shown)+ReadingName(shown,false);
   TrackPickView(shown);
   filename.ToolTip=filename.Text.Length==0?null:shown;
   string sourceName=openingSource==null?null:openingSource.Label();
   if(viewingMarks)sourceName=I18n.F("已標記圖片 — {0}",sourceName);
   Title=(String.IsNullOrEmpty(sourceName)?"":sourceName+" — ")+I18n.AppName+" "+AppVersion.Display;
   if(shown!=null&&!HoldingOldPicture&&!awaitingPicture)LoadInfoData(shown);
   else if(shown==null && surface.ShowingHistory)LoadInfoData(null);
   string count=index<0?"":stripMode?(index+1)+"/"+files.Length:IsSample?I18n.T("抽樣")+" "+samplePage.Length+"/"+files.Length:gridSide>1?(PageStart+1)+"–"+(PageStart+PageCount(PageStart))+"/"+files.Length:(index+1)+"/"+files.Length;
   if(gridSide==1&&!stripMode)count=shown==null?"":HoldingOldPicture?presentedPosition:count;
   var comics=ActiveComics;
   if(comics!=null)count=(comics.Has(-1)?"… ":"")+count+(comics.Has(1)?" …":"");
   infoCount.Text=(Topmost?"📌 ":"")+(settings.ReadOnlyReview?I18n.T("唯讀")+" ":"")+(viewingMarks?I18n.T("標記")+" ":"")+count;
   var gridZoom=gridSide>1&&!GridFit?GridViewport:null;
   string quality=PhotoQualityText();
   // A quality transition and the subsequent renderer update can be much
   // closer together than the normal half-second diagnostics interval.
   if(lastPhotoQuality!=quality || (quality.Length>0&&HasInfo(11)&&lastPhotoRenderer!=surface.FastStatus)) {
    lastPhotoQuality=quality;lastPhotoRenderer=surface.FastStatus;infoDynamicAt=0;
   }
   infoZoom.Text=stripMode?StripZoomText():gridZoom==null&&(surface.Picture==null||(awaitingPicture&&!HoldingOldPicture))?"":Math.Round(
       (gridZoom==null?surface.Zoom*surface.DeviceScale:gridZoom.PhysicalZoom)*100)+"%"+(quality.Length==0?"":" · "+quality)+(viewLock!=null?" · "+I18n.T("鎖定"):"")+(gridSide==1&&surface.FlipHorizontal?" · "+I18n.T("鏡像"):"");
   if(HoldingOldPicture)return;
   var lines=new List<string>();var items=new List<string>();var pic=InfoTargetPicture();
   if(HasInfo(0) && pic!=null && !awaitingPicture) items.Add(pic.Width+" × "+pic.Height);if(HasInfo(1) && infoSize.Length>0) items.Add(infoSize);if(HasInfo(2) && infoDate.Length>0) items.Add(infoDate);if(items.Count>0) lines.Add(String.Join(" · ",items));items.Clear();
   if(HasInfo(13) && infoExif.Length>0) lines.Add(infoExif);
   if(HasInfo(3) && shown!=null) items.Add(shown);if(HasInfo(4)) items.Add(I18n.T(new[]{"清單／目錄順序","檔名↑","檔名↓","拍照日期↑","拍照日期↓","大小↑","大小↓"}[(int)catalogOptions.Sort])+(catalogOptions.GroupDirectories?" · "+I18n.T("按目錄分組"):""));
   if(HasInfo(5))items.Add(FilterSummary());if(items.Count>0) lines.Add(String.Join(" · ",items));
   long now=Stopwatch.GetTimestamp();if(infoDynamicAt==0 || now-infoDynamicAt>Stopwatch.Frequency/2) {
    infoDynamicAt=now;var dynamicLines=new List<string>();items.Clear();
    if(HasInfo(6)) {
     if(gridSide>1)items.Add(PageReadyLabel().Trim(' ','·'));
     else if(awaitingPicture||(quality.Length>0&&loadingDetail)||quality==I18n.T("正在載入原圖"))items.Add(I18n.T("載入中"));
     else if(quality.Length>0&&(quality==I18n.T("預覽")||PicturePath.Comparer.Equals(pageLoadErrorPath,current)||
             (pic!=null && (pic.RawPreview || (pic.Metrics!=null && pic.Metrics.UsedEmbeddedThumbnail)))))items.Add(I18n.T("預覽"));
     else items.Add(I18n.T("圖片已就緒"));
    }
    if(HasInfo(7)) items.Add(loader.PreloadStatus+NextReadyLabel());if(HasInfo(8)) items.Add((loader.CacheBytes/1073741824.0).ToString("0.00")+" GiB · "+loader.CacheCount);if(items.Count>0) dynamicLines.Add(String.Join(" · ",items));items.Clear();
    if(HasInfo(9) && pic!=null && !awaitingPicture) items.Add(I18n.T("解碼：")+pic.Engine);if(HasInfo(10)) items.Add(timing);if(HasInfo(12)) items.Add(I18n.T("放大偏好：")+I18n.T(ScaleNames[settings.ScalingMode]));if(HasInfo(11)) items.Add(I18n.T(surface.FastStatus));if(items.Count>0) dynamicLines.Add(String.Join(" · ",items));infoDynamic=String.Join("\n",dynamicLines);
   }
   if(infoDynamic.Length>0) lines.Add(infoDynamic);overlayInfo.Text=String.Join("\n",lines);overlayInfo.Visibility=lines.Count==0?Visibility.Collapsed:Visibility.Visible;
   status.Text=count; // diagnostic tooltip remains available internally, no bottom row.
  }
 }
}
