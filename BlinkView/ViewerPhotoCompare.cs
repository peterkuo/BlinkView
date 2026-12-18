using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BlinkView {
 sealed partial class Viewer {
  static bool ComparisonFile(string path) {
   // Path-only checks on the UI thread. Verify the local volume and actual file on a worker.
   if(String.IsNullOrEmpty(path)||path.StartsWith(@"\\",StringComparison.Ordinal)||
      AnimatedDecoder.IsAnimationName(path)||!Loader.CatalogRaster(path))return false;
   // CatalogRaster also accepts ZIP/CBZ members. Avoid ArchiveSource.Split
   // here as that would probe the filesystem while handling arrow keys.
   for(int dot=path.IndexOf('.');dot>=0;dot=path.IndexOf('.',dot+1)) {
    int end=path.IndexOfAny(compareSeparators,dot);
    if(end<0)break;
    if(ArchiveSource.Supports(path.Substring(0,end)))return false;
    dot=end;
   }
   return true;
  }
  static readonly char[] compareSeparators={'/','\\'};
  bool CanComparePhotos() {
   return files.Length>1&&!stripMode&&!IsSample&&!fileBusy&&!scanning&&!incomingBusy&&!arranging&&
    !restoringWork&&!benchmarking&&!cropActive&&
    !slidePlaying&&!savingRotation&&ComparisonFile(FocusedPicture());
  }
  void ShowPhotoCompare() {
   if(!CanComparePhotos())return;
   var path=FocusedPicture();
   int at=Array.FindIndex(files,p=>PicturePath.Comparer.Equals(p,path));
   if(at<0)return;
   var dialog=new PhotoCompareWindow(this,at);
   if(!dialog.HasPair) {Notice(I18n.T("至少需要兩張本機照片。"));return;}
   dialog.ShowDialog();
   UpdatePickMarks();
  }

  // Independent view state. Never turn the reference into a selection, reorder the
  // source list, or issue a main-view navigation while the dialog is open.
  sealed class PhotoCompareWindow:Window {
   sealed class Pane {
    public readonly ImageSurface View=new ImageSurface();
    public readonly TextBlock Caption=new TextBlock {Foreground=Brushes.White,Margin=new Thickness(8,5,8,5),
     TextTrimming=TextTrimming.CharacterEllipsis};
    public readonly DockPanel Panel=new DockPanel {Margin=new Thickness(1)};
    public int Index,Revision;
    public bool Failed,FullTried,RawFailed,MissingRuntime;
    public long Charge,RawCharge;
    public Picture Borrowed,Preview;
    public CancellationTokenSource Developing;
    public Pane(int index) {
     Index=index;
     DockPanel.SetDock(Caption,Dock.Bottom);
     Panel.Children.Add(Caption);Panel.Children.Add(View);
    }
   }
   readonly Viewer viewer;
   readonly RawRuntimePrompt rawPrompt=new RawRuntimePrompt();
   readonly Loader source;
   readonly string[] paths;
   readonly Button pin,advance,pick;
   Pane reference,candidate;
   bool closed,busy,checkingCandidate,inspectRaw;
   double zoom;
   Vector center;
   int mode; // 0 split, 1 reference, 2 candidate
   string device;
   PhotoDisplay display;
   public bool HasPair {get{return candidate.Index>=0;}}
   public PhotoCompareWindow(Viewer viewer,int start) {
    this.viewer=viewer;paths=viewer.files;source=viewer.loader;
    reference=new Pane(start);candidate=new Pane(Next(start,1));
    if(!HasPair)return;
    Owner=viewer;Title=I18n.T("固定照片比較…").TrimEnd('…');
    Background=Brushes.Black;WindowStartupLocation=WindowStartupLocation.CenterOwner;
    Width=viewer.ActualWidth;Height=viewer.ActualHeight;MinWidth=440;MinHeight=310;
    if(viewer.WindowState==WindowState.Maximized||viewer.fullScreen)WindowState=WindowState.Maximized;
    var root=new DockPanel();Content=root;
    var bar=new WrapPanel {FlowDirection=UiFlowDirection,Background=SystemColors.ControlBrush};
    DockPanel.SetDock(bar,Dock.Top);root.Children.Add(bar);
    var images=new Grid();root.Children.Add(images);
    images.ColumnDefinitions.Add(new ColumnDefinition());images.ColumnDefinitions.Add(new ColumnDefinition());
    foreach(var pane in new[]{reference,candidate}) {
     images.Children.Add(pane.Panel);
     pane.View.ScalingMode=viewer.settings.ScalingMode;
     pane.View.ViewAdjusted=()=>Adjusted(pane);
     pane.View.FrameDrawn=()=>{if(!closed)UpdateButtons();};
     pane.View.DoubleClicked=()=>Layout(mode==0?(pane==reference?1:2):0);
    }
    Add(bar,I18n.T("上一張"),"←",()=>Move(-1));
    Add(bar,I18n.T("下一張"),"→",()=>Move(1));
    Add(bar,I18n.T("原位交替"),"Z",Alternate);
    Add(bar,I18n.T("並排比較"),"X",()=>Layout(0));
    Add(bar,I18n.T("適合視窗"),"A",()=>SetScale(0));
    Add(bar,"100%","1",()=>SetScale(1));
    pin=Add(bar,I18n.T("設為比較基準"),"",Promote);
    advance=Add(bar,I18n.T("設為基準並前進"),"↑",()=>ApplyCandidate(true));
    pick=Add(bar,"","",()=>ApplyCandidate(false));
    Add(bar,I18n.T("關閉"),"Esc",Close);
    PreviewKeyDown+=Pressed;
    Loaded+=delegate {Layout(0);MonitorChanged();};
    LocationChanged+=delegate {if(IsLoaded&&!closed)MonitorChanged();};
    Closed+=delegate {
     closed=true;Free(reference);Free(candidate);
     reference.View.CloseFast();candidate.View.CloseFast();
    };
   }
   static Button Add(WrapPanel bar,string title,string key,Action action) {
    var b=new Button {Content=title+(key==""?"":"  "+key),Margin=new Thickness(2),Padding=new Thickness(7,4,7,4)};
    b.Click+=delegate {action();};bar.Children.Add(b);return b;
   }
   int Next(int at,int delta) {
    for(int n=0;n<paths.Length;n++) {
     at=(at+delta+paths.Length)%paths.Length;
     if(!PicturePath.Comparer.Equals(paths[at],paths[reference.Index])&&ComparisonFile(paths[at]))return at;
    }
    return -1;
   }
   void Pressed(object sender,KeyEventArgs e) {
    if(Keyboard.Modifiers!=ModifierKeys.None)return;
    e.Handled=HandleKey(e.Key,e.IsRepeat);
   }
   bool HandleKey(Key key,bool repeat) {
    switch(key) {
     case Key.Right:Move(1);break;
     case Key.Left:Move(-1);break;
     case Key.Z:if(!repeat)Alternate();break;
     case Key.X:Layout(0);break;
     case Key.Up:if(!repeat)ApplyCandidate(true);break;
     case Key.Space:if(!repeat)ApplyCandidate(false);break;
     case Key.A:SetScale(0);break;
     case Key.D1:case Key.NumPad1:if(!repeat)SetScale(1);break;
     case Key.Escape:Close();break;
     default:return false;
    }
    return true;
   }
   void Layout(int next) {
    mode=next;
    Grid.SetColumn(reference.Panel,0);Grid.SetColumn(candidate.Panel,mode==0?1:0);
    foreach(var pane in new[]{reference,candidate}) {
     Grid.SetColumnSpan(pane.Panel,mode==0?1:2);
     pane.Panel.Visibility=mode==0||(pane==reference?mode==1:mode==2)?Visibility.Visible:Visibility.Hidden;
     Position(pane);
    }
    RefreshLabels();
   }
   void Alternate() { Layout(mode==2?1:2); }
   void Move(int direction) {
    int next=Next(candidate.Index,direction);
    if(next<0||next==candidate.Index&&!candidate.Failed)return;
    Free(candidate);
    candidate.Index=next;
    if(mode==1)Layout(2);
    RefreshLabels();Fill();
   }
   bool Current(Pane pane) {
    var v=pane.View;
    return !closed&&v.Picture!=null&&v.DrawnPicture==v.Picture&&!viewer.fileBusy&&
     (viewer.files==paths||viewer.files.Length>pane.Index&&
      PicturePath.Comparer.Equals(viewer.files[pane.Index],paths[pane.Index]));
   }
   void Promote() {
    if(!pin.IsEnabled||!Current(candidate)||!Current(reference))return;
    var previous=reference;reference=candidate;candidate=previous;
    Layout(0);
   }
   async void ApplyCandidate(bool advanceReference) {
    if(!pick.IsEnabled||!Current(candidate)||checkingCandidate||mode==1)return;
    var pane=candidate;
    int at=pane.Index,revision=pane.Revision;
    var image=pane.View.Picture;
    checkingCandidate=true;UpdateButtons();
    try {
     FileStamp stamp;
     try {stamp=await Task.Run(()=>FileStamp.ReadPhysical(paths[at]));}
     catch(Exception ex) {AppLog.Write("Compare","Source unavailable",ex);stamp=null;}
     if(pane!=candidate||at!=pane.Index||revision!=pane.Revision||!Current(pane)||mode==1)return;
     if(!FileStamp.Same(image.SourceStamp,stamp)||!FileStamp.Same(pane.View.Picture.SourceStamp,stamp)) {
      Free(pane);RefreshLabels();Fill();return;
     }
     if(advanceReference) {
      // Keep the winning pane, including any development in flight. Scan
      // from its position, wrapping like Right. Two photos simply swap.
      candidate=reference;reference=pane;
      int next=Next(at,1);
      if(next>=0&&(next!=candidate.Index||candidate.Failed)) {
       Free(candidate);candidate.Index=next;
      }
      Layout(0);Fill();
     } else {
      viewer.TogglePick(paths[at]);viewer.UpdatePickMarks();
     }
    } finally {checkingCandidate=false;if(!closed)RefreshLabels();}
   }
   // A shared physical scale and normalized centre preserve composition across
   // portrait and landscape frames. Fit is computed separately for each pane.
   void Adjusted(Pane pane) {
    var v=pane.View;
    if(v.Picture==null)return;
    zoom=v.Zoom*v.DeviceScale;
    bool turn=v.Rotation%180!=0;
    center=new Vector(v.Pan.X/((turn?v.Picture.Height:v.Picture.Width)*v.Zoom),
                      v.Pan.Y/((turn?v.Picture.Width:v.Picture.Height)*v.Zoom));
    Position(pane==reference?candidate:reference);
    RefreshLabels();Fill();
   }
   void SetScale(double ratio) {
    // A wheel gesture alone never requests sensor data. Once requested, keep
    // the subject through preview replacement and subsequent candidate moves.
    inspectRaw=ratio==1;
    zoom=ratio;
    if(!inspectRaw)center=new Vector();
    foreach(var pane in new[]{reference,candidate}) {
     pane.FullTried=pane.RawFailed=pane.MissingRuntime=false;
     if(!inspectRaw)ReleaseRaw(pane);
    }
    Position(reference);Position(candidate);
    RefreshLabels();Fill();
   }
   void Position(Pane pane) {
    var v=pane.View;
    if(v.Picture==null)return;
    if(zoom==0){v.Fit();return;}
    v.FitMode=false;v.Zoom=zoom/v.DeviceScale;
    bool turn=v.Rotation%180!=0;
    v.Pan=new Vector(center.X*(turn?v.Picture.Height:v.Picture.Width)*v.Zoom,
                     center.Y*(turn?v.Picture.Width:v.Picture.Height)*v.Zoom);
    v.Refresh();
   }
   void UpdateButtons() {
    advance.IsEnabled=pick.IsEnabled=!checkingCandidate&&mode!=1&&Current(candidate);
    pin.IsEnabled=pick.IsEnabled&&Current(reference);
   }
   bool NeedsRawPrompt() {
    return !closed && inspectRaw && viewer.loader==source &&
     ((reference.MissingRuntime && reference.Panel.IsVisible) ||
      (candidate.MissingRuntime && candidate.Panel.IsVisible));
   }
   void RefreshLabels() {
    foreach(var pane in new[]{reference,candidate}) {
     string path=paths[pane.Index],name=Path.GetFileName(path);
     var p=pane.View.Picture;
     string quality=p==null?(pane.Failed?I18n.T("讀取失敗"):I18n.T("載入中")):
      p.Engine=="LibRaw"?I18n.T("RAW · 完整解碼"):
      ImageSurface.PreviewLabel(p)??(p.Engine=="WIC / RAW"?"RAW · WIC":I18n.T("原圖"));
     if(NeedsRaw(pane)&&pane.Developing!=null)quality+=" · "+I18n.T("正在解碼 RAW…");
     else if(pane.RawFailed)quality+=" · "+I18n.T("無法完整解碼 RAW，保留目前影像。");
     string prefix=viewer.picked.Contains(path)?"✓  ":"";
     string ratio=zoom==0?"":Math.Round(zoom*100)+"% · ";
     pane.Caption.Text=prefix+ratio+quality+"   "+(pane==reference?I18n.F("比較基準：{0}",name):name);
     pane.Caption.ToolTip=quality+"\n"+path;
    }
    pick.Content=(viewer.picked.Contains(paths[candidate.Index])?I18n.T("取消勾選"):I18n.T("勾選"))+"  Space";
    UpdateButtons();
    if(NeedsRawPrompt())rawPrompt.Queue(this,NeedsRawPrompt);
   }
   async void MonitorChanged() {
    string name=System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(this).Handle).DeviceName;
    if(name==device)return;
    device=name;
    display=null;
    Free(reference);Free(candidate);RefreshLabels();
    var colors=viewer.photoDisplay;
    if(name!=viewer.colorDevice) {
     try {
      colors=await Task.Run(()=>{
       string path=viewer.ReadMonitorProfile(name);
       return String.IsNullOrEmpty(path)?PhotoDisplay.Standard:PhotoDisplay.ForMonitor(path);
      });
     }catch(Exception ex) {
      colors=PhotoDisplay.Standard;AppLog.Write("Compare ICC","Monitor profile unavailable",ex);
     }
    }
    if(closed||name!=device)return;
    display=colors;Fill();
   }
   void Free(Pane pane) {
    pane.Revision++;
    ReleaseRaw(pane);
    pane.View.Picture=null;pane.View.ReleaseFastView();
    if(pane.Charge>0)source.ChargeAuxiliaryPixels(-pane.Charge);
    pane.Charge=0;pane.Borrowed=null;pane.Failed=false;pane.FullTried=false;
   }
   void ReleaseRaw(Pane pane) {
    if(pane.Developing!=null)pane.Developing.Cancel();
    pane.RawFailed=pane.MissingRuntime=false;
    if(pane.View.Picture==null||pane.View.Picture.Engine!="LibRaw")return;
    pane.View.Picture=pane.Preview;pane.Preview=null;
    pane.View.DisplayColors=PhotoDisplay.Standard; // Compare previews are already in monitor RGB.
    pane.View.ReleaseFastView();
    if(pane.RawCharge>0)source.ChargeAuxiliaryPixels(-pane.RawCharge);
    pane.RawCharge=0;
   }
   bool NeedsRaw(Pane pane) {
    var p=pane.View.Picture;
    return inspectRaw&&p!=null&&p.Engine!="LibRaw"&&!pane.RawFailed&&
     RawPreviewDecoder.IsRawExtension(Path.GetExtension(paths[pane.Index]));
   }
   bool NeedsOriginal(Pane pane) {
    var p=pane.View.Picture;
    return p!=null&&!pane.FullTried&&zoom>0&&!p.RawPreview&&!pane.RawFailed&&!NeedsRaw(pane)&&
     (p.PixelWidth<p.Width*Math.Min(1,zoom)||p.PixelHeight<p.Height*Math.Min(1,zoom));
   }
   // Borrow the main view's exact frame when possible. Otherwise transfer a
   // same-monitor cache hit or serialize with the viewer's normal RAW worker.
   // Keep the charged preview beneath it so A and failures need no second read.
   async Task Develop(Pane pane) {
    int at=pane.Index,generation=source.RawEpoch;
    string path=paths[at];
    var colors=display;
    var preview=pane.View.Picture;
    if(!viewer.rawInspectPending)viewer.CancelRawWarm();
    using(var job=new CancellationTokenSource()) {
     pane.Developing=job;
     RefreshLabels();
     Picture frame=null;
     bool missingRuntime=false;
     try {
      var prepared=viewer.rawOwner==source&&viewer.rawPath==path&&viewer.rawColors==colors&&
       viewer.rawEpoch==generation?viewer.rawVisible:null;
      if(prepared!=null||(!source.CriticalMemoryPressure&&source.AuxiliaryRoom>0)) {
       if(prepared==null&&colors==viewer.photoDisplay)prepared=source.TakeRaw(path);
       frame=await Task.Run(delegate {
        if(PathAvailability.Remote(path)||PathAvailability.Placeholder(path)||
           !FileStamp.Same(preview.SourceStamp,FileStamp.ReadPhysical(path)))return null;
        if(prepared!=null&&FileStamp.Same(preview.SourceStamp,prepared.SourceStamp))return prepared;
        var demand=new RawDevelopment.Demand {Spare=viewer.rawPartner};
        demand.Promote();
        return viewer.rawSession.ReadAhead(path,colors,job.Token,source,demand);
       },job.Token);
      }
     } catch(RawDevelopment.MissingRuntimeException) {
      missingRuntime=true;
     } catch(Exception ex) {
      if(!job.IsCancellationRequested)AppLog.Write("Compare RAW",ex.GetType().Name);
     } finally {pane.Developing=null;}
     if(closed||job.IsCancellationRequested||!inspectRaw||display!=colors||
        pane.Index!=at||pane.View.Picture!=preview)return;
     bool sameSource=viewer.loader==source && generation==source.RawEpoch &&
       (viewer.files==paths || (viewer.files.Length>at && PicturePath.Comparer.Equals(viewer.files[at],path)));
     if(!sameSource||frame==null||frame.Engine!="LibRaw"||!FileStamp.Same(preview.SourceStamp,frame.SourceStamp)) {
      pane.MissingRuntime=sameSource&&missingRuntime;
      pane.RawFailed=true;return;
     }
     long cost=frame==viewer.rawVisible?0:frame.Bytes;
     if(cost>0&&!source.ChargeAuxiliaryPixels(cost)){pane.RawFailed=true;return;}
     pane.RawCharge=cost;pane.Preview=preview;
     pane.View.ReleaseFastView();
     pane.View.DisplayColors=colors;
     pane.View.Picture=frame;
     Position(pane);
    }
   }
   sealed class Result {
    public Picture Item,Borrowed;
    public long Bytes;
   }
   // Use a cache entry only while the exact file stamp is still valid. WPF
   // direct textures are bound to a different surface, so use the RAM path.
   Result Read(string path,PhotoDisplay colors,int edge,long room) {
    if(PathAvailability.Remote(path)||PathAvailability.Placeholder(path))return null;
    var stamp=FileStamp.ReadPhysical(path);if(stamp==null)return null;
    Picture cached=source.PeekRows(path);
    Picture p=cached;
    if(p==null||p.Bitmap==null||p.Direct!=null||p.Rows!=null||p.Region!=null||
       !FileStamp.Same(stamp,p.SourceStamp)||(p.Metrics!=null&&p.Metrics.UsedEmbeddedThumbnail)||
       (edge>0?Math.Max(p.PixelWidth,p.PixelHeight)<Math.Min(edge,Math.Max(p.Width,p.Height)):
        p.PixelWidth<p.Width||p.PixelHeight<p.Height)) {
     if(room<4)return null;
     if(edge>0)edge=Math.Min(edge,(int)Math.Sqrt(room/4));
     try {p=Decoder.ReadForDisplay(path,edge,0,false,null,display:colors);}
     finally {GpuJpeg.ReleaseThread();FastImageDecoder.ReleaseThread();}
    }
    if(p==null||p.Bitmap==null||p.PixelWidth<=0||p.PixelHeight<=0)return null;
    var result=new Result();
    var output=new Picture {Width=p.Width,Height=p.Height,DecodedWidth=p.PixelWidth,DecodedHeight=p.PixelHeight,
     Orientation=p.Orientation,Metrics=p.Metrics,RawPreview=p.RawPreview,Engine=p.Engine,SourceStamp=stamp,
     SliceHeight=p.SliceHeight};
    result.Item=output;
    bool shares=p==cached&&source.PeekRows(path)==cached;
    if(p.Slices==null||p.Slices.Length==0) {
     output.Bitmap=colors.View(p.Bitmap,p.SourceProfile);
     shares=shares&&(output.Bitmap==p.Bitmap||output.Bitmap==p.PreparedColors);
    } else {
     output.Slices=new BitmapSource[p.Slices.Length];
     for(int i=0;i<p.Slices.Length;i++) {
      var slice=colors.View(p.Slices[i],p.SourceProfile);
      output.Slices[i]=slice;
      shares=shares&&(slice==p.Slices[i]||p.PreparedSlices!=null&&p.PreparedSlices[i]==slice);
     }
     output.Bitmap=output.Slices[0];
    }
    if(!FileStamp.Same(stamp,FileStamp.ReadPhysical(path)))return null;
    if(shares)result.Borrowed=p;
    else result.Bytes=output.Bytes;
    return result;
   }
   void CheckLease(Pane pane) {
    var image=pane.View.Picture;
    if(image!=null&&image.Engine=="LibRaw"&&pane.RawCharge==0&&image!=viewer.rawVisible) {
     if(source.ChargeAuxiliaryPixels(image.Bytes))pane.RawCharge=image.Bytes;
     else {ReleaseRaw(pane);pane.RawFailed=true;Position(pane);}
    }
    if(pane.Borrowed==null||source.PeekRows(paths[pane.Index])==pane.Borrowed)return;
    pane.Borrowed=null;
    long cost=(pane.Preview??pane.View.Picture).Bytes;
    if(source.ChargeAuxiliaryPixels(cost))pane.Charge=cost;
    else if(pane.Preview!=null)pane.Preview=null; // Drop the hidden base before the visible frame.
    else {Free(pane);pane.Failed=true;}
   }
   async void Fill() {
    if(busy||closed||display==null)return;
    busy=true;
    try {
     // Serialize raster reads and coalesce key repeats. A slow RAW development
     // for the reference must not block a different candidate's preview.
     while(!closed&&display!=null) {
      CheckLease(reference);CheckLease(candidate);
      Pane pane=reference.View.Picture==null&&!reference.Failed?reference:
       candidate.View.Picture==null&&!candidate.Failed?candidate:
       NeedsOriginal(candidate)?candidate:NeedsOriginal(reference)?reference:null;
      if(pane==null)break;
      int at=pane.Index,revision=pane.Revision;
      var colors=display;
      var old=pane.View.Picture;
      bool detail=old!=null;
      long room=Math.Max(0,source.AuxiliaryRoom);
      if(detail) {
       pane.FullTried=true;
       long area=(long)old.Width*old.Height;
       if(area>TallImagePolicy.MaxFullPixels||area>room/4)continue;
      }
      int edge=detail?0:Math.Max(1,(int)Math.Ceiling(Math.Max(ActualWidth,ActualHeight)*pane.View.DeviceScale));
      Result result=null;
      try {result=await Task.Run(()=>Read(paths[at],colors,edge,room));}
      catch(Exception ex) {AppLog.Write("Compare","Photo decode failed",ex);}
      if(closed||display!=colors||at!=pane.Index||revision!=pane.Revision||old!=pane.View.Picture)continue;
      if(detail&&(zoom==0||result==null||!FileStamp.Same(old.SourceStamp,result.Item.SourceStamp)||
         result.Item.PixelWidth<old.PixelWidth||result.Item.PixelHeight<old.PixelHeight))continue;
      if(result!=null&&result.Borrowed!=null&&source.PeekRows(paths[at])!=result.Borrowed) {
       result.Borrowed=null;result.Bytes=result.Item.Bytes;
      }
      if(result==null||(result.Bytes!=pane.Charge&&!source.ChargeAuxiliaryPixels(result.Bytes-pane.Charge))) {
       if(!detail)pane.Failed=true;
      } else {
       pane.Charge=result.Bytes;pane.Borrowed=result.Borrowed;
       var v=pane.View;
       v.Rotation=90*viewer.ViewTurns(paths[at]);
       v.FlipHorizontal=viewer.stripMirrors.Contains(paths[at]);
       v.Picture=result.Item;
       Position(pane);
      }
      RefreshLabels();
     }
    } finally {busy=false;}
    if(closed||display==null)return;
    RefreshLabels();
    if(reference.Developing!=null||candidate.Developing!=null)return;
    var target=NeedsRaw(reference)?reference:NeedsRaw(candidate)?candidate:null;
    if(target!=null) {
     await Develop(target);
     if(!closed){RefreshLabels();Fill();}
    }
   }
  }
 }
}
