using System;using System.Linq;using System.Diagnostics;using System.Threading.Tasks;using System.Windows;using System.Windows.Threading;using System.Windows.Controls;
namespace BlinkView {
 sealed partial class Viewer {
  static string ResourceModeName(int mode) {
   return mode==ResourcePolicy.Economy?I18n.T("節約"):mode==ResourcePolicy.Performance?I18n.T("效能"):I18n.T("平衡");
  }
  readonly DispatcherTimer resourceTimer=new DispatcherTimer {Interval=TimeSpan.FromSeconds(2)};bool resourceSampling;int lastActivity=-1;
  void InitializeResources() {LoadDiagnosticsTracker.Translator=I18n.T;resourceTimer.Tick+=delegate {SampleResources();};resourceTimer.Start();UpdateResourceState();}
  void UpdateResourceState() {
   if(loader==null) return;
   loader.PhotoExperiments(settings);
   if(!settings.JpegHistory || settings.DisableBackgroundPreload || settings.ResourceMode==ResourcePolicy.Economy)
    surface.ClearHistory();
   int state=WindowState==WindowState.Minimized?0:IsActive?2:1;loader.SetResources(settings.ResourceMode,state,ResourcePolicy.PixelCeiling(settings.CacheMiB));
   if(state==0) {
    // SetResources already parks the workers and releases scratch. Keep
    // reusable frames unless the requested mode or actual pressure says otherwise.
    if(settings.ResourceMode==ResourcePolicy.Economy || loader.MemoryPressure)StopSingleGpu();
    repeatGeneration++;StopSlideshow();surface.CancelFastPending();foreach(var image in cellImages) image.CancelFastPending();gridPoll.Stop();}
   else if(lastActivity>=0 && lastActivity<2 && state==2) {if(stripMode)RequestStripWindow(true);else if(current!=null)Request(detailPath==current);surface.Refresh();}
   lastActivity=state;
   RefreshPdfQualityResources();
  }
  async void SampleResources() {if(resourceSampling||!IsLoaded) return;resourceSampling=true;try {await Task.Run(()=>{
   loader.SampleResources();if(loader.MemoryPressure)PdfTraditional.ReleaseNativeDocument();
  });if(IsLoaded){CheckSingleGpuResources();gridGpu.CheckResources();RefreshPdfQualityResources();RefreshAnimationResources();if(HasLongRowViewport())longRows.Refresh();else longRows.Reset();}}catch {}finally {resourceSampling=false;}}
  bool HasLongRowViewport() {return WindowState!=WindowState.Minimized && (stripMode || (gridSide==1 && (LongRasterSource.Active(surface.Picture)||RegionEnabled())));}
  bool CanModifyCurrent() {if(ArchiveSource.IsEntry(current)) {Notice(I18n.T("封存檔內圖片為唯讀；請先複製到資料夾再編輯。"));return false;}return CanModifyFiles();}
  bool CanModifyFiles() {if(!settings.ReadOnlyReview) return true;Notice(I18n.T("唯讀檢閱：禁止改名、移動、刪除與復原／重做；可在偏好設定關閉。"));return false;}
  string DiagnosticSummary() {
   var picture=surface.Picture;return "BlinkView "+AppVersion.Display+" · Windows "+Environment.OSVersion.Version+" · "+(Environment.Is64BitProcess?"x64":"x86")+
    "\n"+I18n.F("圖片：{0}；本頁 {1} 格；列表 {2} 張",picture==null?I18n.T("尚未載入"):picture.Width+" × "+picture.Height,GridModes.Cells(gridSide),files.Length)+
    "\n"+I18n.F("解碼：{0}；縮放偏好：{1}",picture==null?I18n.T("未完成"):picture.Engine,I18n.T(ScaleNames[settings.ScalingMode]))+
    "\n"+I18n.T("實際呈現：")+I18n.T(surface.FastStatus)+"\n"+I18n.F("資源：{0}；唯讀檢閱：{1}",ResourceModeName(settings.ResourceMode),settings.ReadOnlyReview)+
    "\n"+I18n.F("像素快取 {0} / {1} MiB；版本數 {2}",(loader.CacheBytes/(double)(1L<<20)).ToString("F0"),(loader.CacheBudget/(double)(1L<<20)).ToString("F0"),loader.CacheCount)+
    "\n"+loader.MemoryDetail+"\n"+loader.PreloadStatus+"\n"+I18n.T("待預載／活動工作：")+loader.PendingPreloads+"\n"+loader.NavigationDiagnostic+"\n"+readingMetrics.Summary()+
    "\n"+photoTimings.Description()+"\n"+photoTimings.Summary()+
    "\n"+loader.ParallelSummary+
    "\nGPU extra: enabled="+settings.GpuExtraParallel+" processAdmissions="+GpuJpeg.AggressiveAdmissions+
    "\nPhoto retired MiB="+(loader.RetiredPhotoBytes>>20)+" requests="+loader.PhotoReleaseRequests+
    " input MiB="+(loader.PhotoInputBytes>>20)+" requests="+loader.PhotoInputRequests+
    "\n"+I18n.T("診斷不含圖片路徑；未自動上傳。")+(Settings.Temporary?"\n"+I18n.T("暫時預設模式：偏好不寫回。"):"");
  }
  string pageLoadErrorPath;
  readonly Button retryPageButton=new Button {Content=I18n.T("重試目前頁載入"),Visibility=Visibility.Collapsed};
  readonly Button retryPasswordButton=new Button {Visibility=Visibility.Collapsed};
  void InitializeRetryActions(Grid stage) {
   var retryPanel=new StackPanel {Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center,
    VerticalAlignment=VerticalAlignment.Bottom,Margin=new Thickness(0,0,0,64)};
   retryPanel.Children.Add(retryPageButton);
   retryPanel.Children.Add(retryPasswordButton);
   stage.Children.Add(retryPanel);
   Panel.SetZIndex(retryPanel,22);
   retryPageButton.Click+=delegate {RetryCurrentPage();};
   retryPasswordButton.Click+=delegate {RetryArchivePassword(failedPasswordArchive);};
  }
  bool PageLoadFailed() {
   if(stripMode)return StripPageLoadFailed(index);
   return current!=null&&(current==pageLoadErrorPath||gridSide>1&&Array.Exists(cellMessages,item=>item!=null&&item.Text==I18n.T("無法載入 · 可重試")));
  }
  void UpdateRetryActions() {
   retryPageButton.Content=I18n.T("重試目前頁載入");
   retryPageButton.Visibility=PageLoadFailed()?Visibility.Visible:Visibility.Collapsed;
   retryPasswordButton.Visibility=failedPasswordArchive!=null?Visibility.Visible:Visibility.Collapsed;
   if(failedPasswordArchive!=null)retryPasswordButton.Content=PasswordRetryLabel(failedPasswordArchive);
  }
  void RetryCurrentPage() {if(current==null||fileBusy||restoringWork) return;if(stripMode){RetryStripPage(index);return;}pageLoadErrorPath=null;loader.Reset(false);foreach(var p in gridSide>1?VisiblePage():new[]{current}) loader.Invalidate(p);Request(detailPath==current);Notice(I18n.T("正在重試目前頁，列表與位置保留。"));}
  void CopyDiagnostics() {try {Clipboard.SetText(DiagnosticSummary());Notice(I18n.T("已複製診斷摘要（不含檔名／路徑）。"));}catch(Exception ex) {Notice(I18n.T("複製診斷失敗：")+ex.Message);}}
 }
}
