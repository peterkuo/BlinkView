using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
namespace BlinkView {
    sealed partial class ImageSurface {
        bool fastEnabled,fastPaused;
        public bool FastEnabled {
            get {return fastEnabled;}
            set {
                if(fastEnabled==value)return;
                fastEnabled=value;
                if(!value)SuspendFast();
                InvalidateVisual();
            }
        }

        bool renderStatusQueued;
        public bool FastFailed { get { return fastFailed; } }
        public int FastStrength=15;
        public string FastStatus="尚無圖片",FastDetail="";
        NisWorker fastWorker;
        D3DImage fastImage;
        NisJob fastRequested,fastDisplayed;
        NisFrame fastFrame;
        bool fastClosed,fastFailed;readonly NisRecovery fastRecovery=new NisRecovery();
        static long NisMilliseconds {get {return System.Diagnostics.Stopwatch.GetTimestamp()*1000/System.Diagnostics.Stopwatch.Frequency;}}
        IntPtr fastWindow;
        Rect fastDrawRect;
        static bool Same(NisJob a,NisJob b) { return a!=null && b!=null && Object.ReferenceEquals(a.Bitmap,b.Bitmap) && a.Width==b.Width && a.Height==b.Height && a.Strength==b.Strength && a.CropX==b.CropX && a.CropY==b.CropY && a.CropWidth==b.CropWidth && a.CropHeight==b.CropHeight; }
        public void InitializeFast(IntPtr window) {
            fastWindow=window;
            if(fastImage!=null||fastClosed)return;
            fastImage=new D3DImage();
            fastImage.IsFrontBufferAvailableChanged+=delegate {
                if(fastClosed) return;
                if(fastImage.IsFrontBufferAvailable && fastFrame!=null) {
                    try { AttachFast(fastFrame); } catch(Exception ex) { FailFast(ex.Message); }
                }
                InvalidateVisual();
            };
        }
        void StartFastWorker() {
            if(fastWorker!=null||fastWindow==IntPtr.Zero||fastClosed||fastPaused||!FastEnabled)return;
            fastWorker=new NisWorker(fastWindow,delegate(NisJob job,NisFrame frame,string error) {
                if(Dispatcher.HasShutdownStarted) { if(frame!=null) frame.Dispose(); return; }
                Dispatcher.BeginInvoke(DispatcherPriority.Render,new Action(()=>CompleteFast(job,frame,error)));
            });
        }
        public void CancelFastPending() { if(fastWorker!=null) fastWorker.Cancel();fastRequested=null; }
        void ClearFastFrame() {
            var old=fastFrame;
            fastFrame=null;fastDisplayed=null;
            try {
                if(fastImage!=null) { fastImage.Lock();try { fastImage.SetBackBuffer(D3DResourceType.IDirect3DSurface9,IntPtr.Zero); } finally { fastImage.Unlock(); } }
            } finally {if(old!=null)old.Dispose();}
        }
        public bool HasFastWorker { get { return fastWorker!=null; } }
        internal bool HasFastWindow {get {return fastWindow!=IntPtr.Zero;}}
        public void ReleaseFastView() { CancelFastPending();ClearFastFrame();InvalidateVisual(); }
        public void CloseFast() { fastClosed=true;SuspendFast(); }
        public void SuspendFast() {
            fastRequested=null;
            if(fastWorker!=null) {fastWorker.Dispose();fastWorker=null;}
            ClearFastFrame();
        }
        internal void PauseFast(bool pause) {
            if(fastPaused==pause||fastClosed)return;
            fastPaused=pause;
            if(pause)SuspendFast();
            if(FastEnabled)InvalidateVisual();
        }
        public void RetryFast() {fastRecovery.Reset();RestartFast();}
        public bool TryRecoverFast(long now) {
            if(!fastFailed||fastClosed||fastPaused||!FastEnabled||!AcceptInput||Picture==null||Zoom*DeviceScale<=1.0001||qualityTimer.IsEnabled||!IsVisible) return false;
            if(!fastRecovery.TryBegin(now,true)) return false;
            RestartFast();return true;
        }
        void RestartFast() {
            SuspendFast();
            fastFailed=false;FastDetail="NIS 重新啟用中";
            InvalidateVisual();
        }
        public void ToggleFast() { FastEnabled=!FastEnabled;if(Changed!=null) Changed(); }
        void AttachFast(NisFrame frame) {
            fastImage.Lock();
            try { fastImage.SetBackBuffer(D3DResourceType.IDirect3DSurface9,frame.Surface.NativePointer);fastImage.AddDirtyRect(new Int32Rect(0,0,frame.Width,frame.Height)); }
            finally { fastImage.Unlock(); }
        }
        void FailFast(string error) { fastFailed=true;fastRecovery.Failed(NisMilliseconds);FastDetail=error+" · "+fastRecovery.Status;CancelFastPending();ClearFastFrame(); }
        void CompleteFast(NisJob job,NisFrame frame,string error) {
            if(fastClosed || fastPaused || !FastEnabled || !AcceptInput || Picture==null || !Object.ReferenceEquals(job,fastRequested) || !Object.ReferenceEquals(Picture.Bitmap,job.Bitmap)) { if(frame!=null) frame.Dispose();return; }
            if(error!=null) { FailFast(error);InvalidateVisual();if(Changed!=null) Changed();return; }
            if(frame==null) return;
            try {
                if(fastImage.IsFrontBufferAvailable) AttachFast(frame);
                var old=fastFrame;fastFrame=frame;fastDisplayed=job;if(old!=null) old.Dispose();
                FastDetail=frame.Detail;
            } catch(Exception ex) { frame.Dispose();FailFast(ex.Message); }
            InvalidateVisual();if(Changed!=null) Changed();
        }
        ImageSource DisplaySource(ImageSource source,string label) {
            if(FastStatus!=label) {
                FastStatus=label;
                if(!renderStatusQueued && !fastClosed && !Dispatcher.HasShutdownStarted) {
                    renderStatusQueued=true;Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(delegate {
                        renderStatusQueued=false;if(!fastClosed && Changed!=null) Changed();
                    }));
                }
            }
            return source;
        }

        public string RenderStatusText { get { return FastStatus; } }
        // Sharing a nominal size with the source does not turn a thumbnail
        // or a camera's embedded JPEG into a full-resolution photo.
        internal static string PreviewLabel(Picture pic) {
            if(pic.RawPreview)return "RAW · "+I18n.T("內嵌預覽");
            if(pic.Metrics!=null&&pic.Metrics.UsedEmbeddedThumbnail)return I18n.T("內嵌預覽");
            if(pic.Width<=0||pic.Height<=0||pic.PixelWidth<pic.Width||pic.PixelHeight<pic.Height)
                return I18n.T("預覽");
            return null;
        }
        ImageSource FastSource() {
            if(Picture==null) { CancelFastPending();ClearFastFrame();return DisplaySource(null,I18n.T("尚無圖片")); }
            if(fastDisplayed!=null && !Object.ReferenceEquals(fastDisplayed.Bitmap,Picture.Bitmap)) ClearFastFrame();
            fastDrawRect=new Rect(-Picture.Width/2.0,-Picture.Height/2.0,Picture.Width,Picture.Height);
            double zoom=Zoom*DeviceScale;
            if(Picture.PdfTextReadingPage&&Picture.PixelWidth>Picture.Width) {
                CancelFastPending();return DisplaySource(Picture.Bitmap,Picture.Engine);
            }
            if(zoom<=1.0001) {
                CancelFastPending();
                if(zoom<0.9999)return DisplaySource(Picture.Bitmap,SamplingLabel+"｜"+I18n.T("縮小"));
                var preview=Picture.IsPdf?null:PreviewLabel(Picture);
                return DisplaySource(Picture.Bitmap,preview==null?I18n.T("原尺寸｜100%"):preview+"｜100%");
            }
            if(!FastEnabled||fastPaused) { CancelFastPending();return DisplaySource(Picture.Bitmap,SamplingLabel+"｜"+(RenderCapability.Tier>>16>0?I18n.T("WPF 硬體加速可用"):I18n.T("軟體呈現"))); }
            if(fastFailed) return DisplaySource(Picture.Bitmap,I18n.T("一般縮放｜NIS 暫時無法使用"));
            if(!AcceptInput || fastClosed || fastWindow==IntPtr.Zero) return DisplaySource(Picture.Bitmap,I18n.T("普通｜等待圖片／NIS 初始化"));
            if(qualityTimer.IsEnabled && FlowFirst) { CancelFastPending();return DisplaySource(Picture.Bitmap,I18n.T("普通｜操作中，暫緩 NIS")); }
            if(Picture.Slices!=null && Picture.Slices.Length>0) {
                CancelFastPending();return DisplaySource(Picture.Bitmap,SamplingLabel+"｜"+I18n.T("超長圖切片呈現"));
            }
            if(Picture.PixelWidth<Picture.Width || Picture.PixelHeight<Picture.Height) {
                CancelFastPending();return DisplaySource(Picture.Bitmap,I18n.T("普通｜預覽解析度不足，等待原尺寸"));
            }
            int[] crop=ViewportPlan.Crop(Picture.Width,Picture.Height,ActualWidth,ActualHeight,Zoom,Pan.X,Pan.Y,Rotation);
            if(crop==null) { CancelFastPending();return DisplaySource(Picture.Bitmap,I18n.T("普通｜圖片位於畫面外")); }
            int w,h;
            if(!NisPolicy.Plan(crop[2],crop[3],crop[2],zoom,out w,out h)) {
                CancelFastPending();return DisplaySource(Picture.Bitmap,I18n.T("普通｜NIS 尺寸限制"));
            }
            var source=Picture.Bitmap;var displayPixels=DisplayPixels(source);var area=new Int32Rect(crop[0],crop[1],crop[2],crop[3]);
            var wanted=new NisJob { Bitmap=source,Width=w,Height=h,Strength=FastStrength,CropX=crop[0],CropY=crop[1],CropWidth=crop[2],CropHeight=crop[3],
                Input=delegate { var image=new CroppedBitmap(displayPixels,area);image.Freeze();return image; } };
            if(Same(wanted,fastDisplayed)) {
                CancelFastPending();
                fastDrawRect=new Rect(crop[0]-Picture.Width/2.0,crop[1]-Picture.Height/2.0,crop[2],crop[3]);
                return fastImage.IsFrontBufferAvailable?DisplaySource(fastImage,I18n.F("NIS｜可視區域・銳化 {0}%",fastDisplayed.Strength)):DisplaySource(Picture.Bitmap,I18n.T("普通｜NIS 顯示表面不可用"));
            }
            if(!Same(wanted,fastRequested)) { StartFastWorker();fastRequested=wanted;fastWorker.Request(wanted); }
            // A mode label always describes the source drawn in this frame, never an older NIS result.
            return DisplaySource(Picture.Bitmap,I18n.T("普通｜NIS 處理中…"));
        }
    }
}
