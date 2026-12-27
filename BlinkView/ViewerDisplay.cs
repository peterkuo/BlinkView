using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
#if BLINKVIEW_PMV2
// Direct csc builds lack the SDK-generated attribute. Opt into WPF's 4.8
// DPI behavior in this executable only, without changing the shared config.
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]
#endif
namespace BlinkView {
 sealed partial class Viewer {
  HwndSource displaySource;double? displayPercent;bool displayChanged;bool restoreFullscreen;
  readonly DispatcherTimer displayTimer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(180)};
  readonly DispatcherTimer pdfMonitorTimer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(180)};
  readonly DispatcherTimer pdfViewportTimer=new DispatcherTimer(DispatcherPriority.Background) {Interval=TimeSpan.FromMilliseconds(160)};
  readonly DispatcherTimer photoResizeTimer=new DispatcherTimer(DispatcherPriority.Background) {Interval=TimeSpan.FromMilliseconds(160)};
  IntPtr photoMonitor;
  PhotoFit photoScreen;
  // WPF is system-DPI aware. Monitor rectangles may be virtualized on the
  // second display. DEVMODEW's current mode is already in physical pixels.
  [StructLayout(LayoutKind.Explicit,Size=220)] struct PhotoDisplayMode {
   [FieldOffset(68)] public ushort Size;
   [FieldOffset(172)] public int Width;
   [FieldOffset(176)] public int Height;
  }
  [DllImport("user32.dll",CharSet=CharSet.Unicode)]
  static extern bool EnumDisplaySettings(string device,int mode,ref PhotoDisplayMode data);
  bool SyncPhotoMonitor() {
   if(displaySource==null || displaySource.IsDisposed || WindowState==WindowState.Minimized)return false;
   IntPtr hwnd=displaySource.Handle,monitor=MonitorFromWindow(hwnd,2);
   if(monitor==IntPtr.Zero || monitor==photoMonitor)return false;
   var mode=new PhotoDisplayMode {Size=(ushort)Marshal.SizeOf(typeof(PhotoDisplayMode))};
   string device=System.Windows.Forms.Screen.FromHandle(hwnd).DeviceName;
   if(String.IsNullOrEmpty(device) || !EnumDisplaySettings(device,-1,ref mode) || mode.Width<=0 || mode.Height<=0) {
    var info=new MonitorData {Size=Marshal.SizeOf(typeof(MonitorData))};
    if(!GetMonitorInfo(monitor,ref info))return false;
    mode.Width=info.Monitor.Right-info.Monitor.Left;
    mode.Height=info.Monitor.Bottom-info.Monitor.Top;
    if(mode.Width<=0 || mode.Height<=0)return false;
   }
   photoMonitor=monitor;
   if(photoScreen!=null && photoScreen.Width==mode.Width && photoScreen.Height==mode.Height)return false;
   photoScreen=new PhotoFit(mode.Width,mode.Height,PreviewEdgeFor(Math.Max(mode.Width,mode.Height)));
   return true;
  }
  bool SinglePhotoView {get {return gridSide==1 && !stripMode && current!=null && !PdfSource.IsEntry(current);}}
  bool CanUsePhotoPreview {
   get {return SinglePhotoView && HasPresentedView && !resetViewOnLoad && pendingCrop==null && !cropActive &&
    surface.Picture.Rows==null && !surface.Picture.IsPdf && surface.AnimationFrame==null &&
    !singleLoupeActive && !leftLoupeActive && surface.Zoom>0;}
  }
  bool PhotoPreviewEnough(Picture p) {
   double scale=surface.Zoom*surface.DeviceScale;
   return scale<1 && LruCache.Covers(p,p.Width*scale,p.Height*scale);
  }
  void MatchPhotoPixels() {
   if(rawInspectPending && (surface.FitMode || surface.Zoom*surface.DeviceScale<0.999999))CancelRawInspection();
   if(ShowingDevelopedRaw)return;
   if(!CanUsePhotoPreview || loader==null)return;
   // A cache hit can arrive synchronously while the reparented surface
   // still fits the old grid cell. SizeChanged will choose at the new size.
   if(enteringGridSingle && surface.FitMode)return;
   var shown=surface.Picture;
   double scale=surface.Zoom*surface.DeviceScale;
   if(scale>=1)return;
   var pool=singlePresenter==null?null:singlePresenter.Pool;
   var chosen=loader.PreviewForDisplay(current,shown,shown.Width*scale,shown.Height*scale,pool);
   if(!PhotoPreviewEnough(chosen))return;
   if(loadingDetail && detailPath==current) {
    loader.EndPhotoZoom();detailPath=null;
    RequestPicture(false,true); // invalidate the outstanding full-size delivery
    return;
   }
   if(chosen==shown)return;
   detailPath=null;
   if(chosen.Direct!=null) {
    var presenter=singlePresenter;
    if(presenter==null || presenter.Pool.Colors!=photoDisplay || presenter.Stopped)return;
    // Zooming into a RAM original leaves the last D3D front buffer intact.
    // Only reattach an exact match. Other textures need a versioned swap.
    if(presenter.ShownPicture==null || presenter.ShownPicture.Target!=chosen ||
       presenter.Shown==null || !presenter.Shown.Image.IsFrontBufferAvailable) {
     if(!presenter.Busy && loader.GetPreview(current,GridEdge)==chosen)RequestPicture(false,true);
     return;
    }
    surface.SingleImage=presenter.Shown.Image;
   }
   surface.ReleaseFastView();
   surface.Picture=chosen;
   surface.InvalidateVisual();
  }
  bool CanKeepPhotoPlan() {
   return SinglePhotoView && current==presentedPath && surface.FitMode && !surface.FillMode &&
    !awaitingPicture && !loadingDetail && !resetViewOnLoad && surface.Rotation%180==0 &&
    surface.Picture!=null && (surface.Picture.FitRaster || surface.Picture.FullPhotoPreview) &&
    !PhotoNeedsPixels() && photoMonitor!=IntPtr.Zero && displaySource!=null && !displaySource.IsDisposed &&
    photoMonitor==MonitorFromWindow(displaySource.Handle,2);
  }
  PhotoFit CurrentPhotoFit() {
   if(!SinglePhotoView)return null;
   if(photoScreen!=null)return photoScreen;
   // Only fall back to the arranged viewport before a display is available.
   if(imageHost==null || imageHost.ActualWidth<=1 || imageHost.ActualHeight<=1)return null;
   double scale=surface.DeviceScale;
   return new PhotoFit((int)Math.Ceiling(imageHost.ActualWidth*scale),(int)Math.Ceiling(imageHost.ActualHeight*scale),GridEdge);
  }
  bool PhotoNeedsPixels() {
   var p=surface.Picture;
   if(gridSide!=1 || stripMode || !surface.FitMode || p==null || (!p.FitRaster && !CanUsePhotoPreview) || current!=presentedPath ||
      detailPath==current || pageLoadErrorPath==current || awaitingPicture || WindowState==WindowState.Minimized)return false;
   if(p.PixelWidth>=p.Width && p.PixelHeight>=p.Height)return false;
   double scale=surface.Zoom*surface.DeviceScale;
   return p.PixelWidth+0.01<p.Width*scale || p.PixelHeight+0.01<p.Height*scale;
  }
  void SchedulePhotoResize() {
   photoResizeTimer.Stop();
   MatchPhotoPixels();
   if(PhotoNeedsPixels())photoResizeTimer.Start();
  }
  [StructLayout(LayoutKind.Sequential)] struct DisplayRect {public int Left,Top,Right,Bottom;}
  [StructLayout(LayoutKind.Sequential)] struct MonitorData {public int Size;public DisplayRect Monitor,Work;public uint Flags;}
  [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr window,uint flags);
  [DllImport("user32.dll",CharSet=CharSet.Auto)] static extern bool GetMonitorInfo(IntPtr monitor,ref MonitorData data);
  [DllImport("user32.dll",SetLastError=true)] static extern bool SetWindowPos(IntPtr window,IntPtr after,int x,int y,int width,int height,uint flags);
  void InitializeDisplay() {
   SourceInitialized+=delegate {
    displaySource=HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
    if(displaySource!=null)displaySource.AddHook(DisplayMessage);
#if BLINKVIEW_PMV2
    if(displaySource!=null)displaySource.DpiChanged+=BeforeMonitorDpiChange;
#endif
    SyncPhotoMonitor();
    SyncPdfPageRenderWidth();
   };
   LocationChanged+=delegate {
    if(settings.PdfPageRenderWidth!=0)return;
    pdfMonitorTimer.Stop();pdfMonitorTimer.Start();
   };
   pdfMonitorTimer.Tick+=delegate {pdfMonitorTimer.Stop();if(IsLoaded)SyncPdfPageRenderWidth();};
   surface.SizeChanged+=delegate {SchedulePdfViewportUpdate();SchedulePhotoResize();};
   photoResizeTimer.Tick+=delegate {
    photoResizeTimer.Stop();
    if(!IsLoaded || !PhotoNeedsPixels())return;
    if(surface.FillMode || surface.Rotation%180!=0) {Detail();return;}
    var fit=CurrentPhotoFit();if(fit==null)return;
    int w,h;var p=surface.Picture;fit.Target(p.Width,p.Height,out w,out h);
    if(p.PixelWidth>=w && p.PixelHeight>=h)return;
    // A borrowed grid image can need a new monitor preview. A decoder
    // already at its limit must not feed the same result back into the timer.
    if(!p.FitRaster) {
     var ready=loader.GetPreview(current,GridEdge);
     if(ready!=null && ready.PixelWidth<=p.PixelWidth && ready.PixelHeight<=p.PixelHeight)return;
    }
    Request(false);
   };
   pdfViewportTimer.Tick+=delegate {
    pdfViewportTimer.Stop();
    bool changed=UpdatePdfPreviewViewport(current);
    // Even a resize within a 256px bucket may expose another region.
    if(stripMode) {
     if(changed)RequestStripWindow(true);
     QueueStripRefresh();
    } else {
     if(changed)Request(false);
     QueuePdfZoomRender();
    }
   };
   StateChanged+=delegate {
    if(WindowState==WindowState.Minimized) {restoreFullscreen=fullScreen;return;}
    if(restoreFullscreen) {
     restoreFullscreen=false;
     displayTimer.Stop();
     displayTimer.Start();
    }
   };
   displayTimer.Tick+=delegate {displayTimer.Stop();RepairDisplay();};
#if BLINKVIEW_PMV2
   Closed+=delegate {if(displaySource!=null)displaySource.DpiChanged-=BeforeMonitorDpiChange;};
#endif
   Closed+=delegate {displayTimer.Stop();pdfMonitorTimer.Stop();pdfViewportTimer.Stop();photoResizeTimer.Stop();if(displaySource!=null) displaySource.RemoveHook(DisplayMessage);};
  }
  void SchedulePdfViewportUpdate() {
   if(gridSide!=1||!PdfSource.IsEntry(current))return;
   pdfViewportTimer.Stop();pdfViewportTimer.Start();
  }
  bool UpdatePdfPreviewViewport(string path) {
   if(loader==null||!PdfSource.IsEntry(path))return false;
   int width=0,height=0;
   long pixelLimit=0;
   if(gridSide==1) {
    double dipWidth=stripMode?StripViewportWidth():surface.ActualWidth;
    double dipHeight=surface.ActualHeight;
    if(dipWidth>1&&(stripMode||dipHeight>1)) {
     // The configured width describes the logical page. Bound the base bitmap by the viewport.
     // Bucket small resize changes so they don't repeatedly invalidate the page cache.
     width=PdfViewportBucket(dipWidth*surface.DeviceScale);
     if(stripMode) {
      // A tall page may extend far beyond the strip viewport. Its visible detail arrives separately.
      int visibleHeight=PdfViewportBucket(StripViewportHeight()*surface.DeviceScale);
      pixelLimit=Math.Max(8L<<20,(long)width*visibleHeight*5/4);
     } else height=PdfViewportBucket(dipHeight*surface.DeviceScale);
    }
   }
   if(!loader.SetPdfPreviewViewport(new PdfSource.RasterViewport(width,height,pixelLimit)))return false;
   // Keep matching detail frames on screen. The quality planner checks the
   // new visible area and replaces only the detail that needs another render.
   return true;
  }
  static int PdfViewportBucket(double pixels) {
   return Math.Max(256,(int)Math.Min(PdfSource.MaxDirectRasterSide,Math.Ceiling(pixels/256.0)*256));
  }
  int CurrentMonitorPixelWidth() {
   var hwnd=new WindowInteropHelper(this).Handle;
   var info=new MonitorData {Size=Marshal.SizeOf(typeof(MonitorData))};
   if(hwnd!=IntPtr.Zero&&GetMonitorInfo(MonitorFromWindow(hwnd,2),ref info))
    return Math.Max(1,info.Monitor.Right-info.Monitor.Left);
   return (int)Math.Max(1,Math.Round(SystemParameters.PrimaryScreenWidth*surface.DeviceScale));
  }
  bool SyncPdfPageRenderWidth() {
   bool automatic=settings.PdfPageRenderWidth==0;
   int width=automatic?CurrentMonitorPixelWidth():settings.PdfPageRenderWidth;
   if(loader==null||!loader.SetPdfPageRenderWidth(Math.Min(PdfSource.MaxPageRenderWidth,width),automatic))return false;
   version=loader.RequestGeneration;
   RefreshPdfPages(true);
   return true;
  }
#if BLINKVIEW_PMV2
  bool monitorDpiPending;
  void BeforeMonitorDpiChange(object sender,HwndDpiChangedEventArgs e) {
   // HwndSource notifies us before WPF applies the new scale and suggested
   // bounds. Do not mark handled. Use the final WPF layout before user input.
   photoMonitor=IntPtr.Zero;
   QueueMonitorProfileRefresh();
   if(!IsLoaded||monitorDpiPending)return;
   monitorDpiPending=true;
   displayTimer.Stop();
   int source=openVersion,revision=viewRevision,side=gridSide,rotation=surface.Rotation;
   string path=current;
   bool strip=stripMode;
   var reading=strip?CaptureStripReadingPosition():null;
   int topPage=reading==null?-1:stripPlan.FindIndexAtY(stripScrollY);
   var grid=side>1&&!GridFit&&files.Length>0?CaptureGridViewportBookmark():null;
   var single=!strip&&side==1&&HasPresentedView&&!surface.FitMode&&viewLock==null?CaptureViewport(surface):null;
   Rect selection=CaptureDpiCrop();
   var pending=pendingView;
   double oldScale=e.OldDpi.DpiScaleX;
   Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(delegate {
    monitorDpiPending=false;
    if(!IsLoaded)return;
    displayTimer.Stop();displayTimer.Start();
    if(source!=openVersion||revision!=viewRevision||side!=gridSide||strip!=stripMode||
       path!=current||rotation!=surface.Rotation)return;
    double scale=surface.DeviceScale;
    if(pending!=null&&pending==pendingView&&!pending.Fit) {
     pending.Zoom*=oldScale/scale;
     pending.Pan*=oldScale/scale;
    }
    if(strip) {
     if(reading!=null&&stripFilesSnapshot==files&&topPage<files.Length&&topPage>=0&&files[topPage]==reading.Page) {
      ApplyStripSizing();
      PlaceStripReadingAnchorAt(reading,topPage);
     }
     OnStripViewportResized();
    } else if(side>1) {
     if(grid!=null)RestoreGridViewportBookmark(grid);
     ApplyGridViewToPage();
    } else if(HasPresentedView) {
     if(single!=null&&viewLock==null)ApplyViewport(surface,single);
     else RefreshDisplayView(surface.Zoom*oldScale,false);
     RestoreDpiCrop(selection);
    }
   }));
  }
#endif
  IntPtr DisplayMessage(IntPtr hwnd,int msg,IntPtr w,IntPtr l,ref bool handled) {
   // DISPLAYCHANGE, DPICHANGED, setting/work-area changes. Let WPF process first.
   if(msg==0x007e||msg==0x02e0)photoMonitor=IntPtr.Zero;
#if BLINKVIEW_PMV2
   // A simultaneous WM_SETTINGCHANGE must not reset the restored viewport.
   if(msg==0x007e||msg==0x001a) {displayTimer.Stop();displayTimer.Start();}
#else
   if(msg==0x007e||msg==0x02e0||msg==0x001a) {displayChanged=true;if(!displayPercent.HasValue) displayPercent=surface.Zoom*surface.DeviceScale;displayTimer.Stop();displayTimer.Start();}
#endif
   return IntPtr.Zero;
  }
  void FillCurrentMonitor() {
   var handle=new WindowInteropHelper(this).Handle;if(handle==IntPtr.Zero) return;
   var info=new MonitorData {Size=Marshal.SizeOf(typeof(MonitorData))};
   if(GetMonitorInfo(MonitorFromWindow(handle,2),ref info)) {
    WindowState=WindowState.Normal;var r=info.Monitor;
    SetWindowPos(handle,IntPtr.Zero,r.Left,r.Top,r.Right-r.Left,r.Bottom-r.Top,0x0014);
   }
  }
  void RepairDisplay() {
   if(!IsLoaded||WindowState==WindowState.Minimized) return;
   double percent=displayPercent??surface.Zoom*surface.DeviceScale;
   bool recenter=displayChanged;
   displayPercent=null;
   displayChanged=false;
   if(fullScreen) FillCurrentMonitor();
   Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(delegate {
    if(!IsLoaded) return;UpdateLayout();
    RefreshDisplayView(percent,recenter);
#if !BLINKVIEW_PMV2
    if(pendingView!=null) {if(recenter)pendingView.Pan=new Vector();if(!pendingView.Fit) pendingView.Zoom=surface.Zoom;}
#endif
    ChoosePreviewEdge();ChooseGridEdge();
    if(!SyncPdfPageRenderWidth()) {RefreshGrid();if(current!=null)RequestForDisplay();}
   }));
  }
  void RefreshDisplayView(double physicalZoom,bool recenter) {
   if(stripMode) {OnStripViewportResized();return;}
   if(gridSide>1)ApplyGridViewToPage();
   else if(viewLock!=null&&HasPresentedView)ApplyViewport(surface,viewLock);
   else if(surface.FitMode)surface.Fit(surface.FillMode);
   else {
    surface.Zoom=physicalZoom/surface.DeviceScale;
    if(recenter)surface.Pan=new Vector();
    surface.Refresh();
   }
  }
 }
}
