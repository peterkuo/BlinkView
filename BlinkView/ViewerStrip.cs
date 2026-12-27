using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace BlinkView {
    sealed class StripSurface : ComicSurface {
        readonly DispatcherTimer qualityTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(70) };
        Point dragStart;
        bool dragging, dragMoved;

        public int ScalingMode = 1;
        public bool FlowFirst = true;
        public Action<DrawingContext, double, double> RenderCallback;
        public Action<MouseWheelEventArgs> WheelInput;
        public Action<double, double> DragDelta;
        public Action DragStarted;
        public Action DragEnded;
        public Action<Point> DoubleClicked;
        public Action<Point> Clicked;
        public Action<Point> RightClicked;
        public Action ViewportResized;

        public StripSurface() {
            ClipToBounds = true;
            Focusable = true;
            ApplySampling(false);
            qualityTimer.Tick += delegate {
                qualityTimer.Stop();
                ApplySampling(false);
                InvalidateVisual();
            };
            SizeChanged += delegate {
                if (ViewportResized != null) ViewportResized();
            };
            MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e) {
                Focus();
                if (e.ClickCount == 2) {
                    dragging = false;
                    dragMoved = false;
                    ReleaseMouseCapture();
                    Cursor = Cursors.Arrow;
                    if (DoubleClicked != null) DoubleClicked(e.GetPosition(this));
                    e.Handled = true;
                    return;
                }
                dragStart = e.GetPosition(this);
                dragging = true;
                dragMoved = false;
                CaptureMouse();
                if (DragStarted != null) DragStarted();
                e.Handled = true;
            };
            MouseMove += delegate(object sender, MouseEventArgs e) {
                if (!dragging || !IsMouseCaptured) return;
                if (e.LeftButton != MouseButtonState.Pressed) {
                    dragging = false;
                    dragMoved = false;
                    ReleaseMouseCapture();
                    Cursor = Cursors.Arrow;
                    return;
                }
                Point p = e.GetPosition(this);
                double dx = p.X - dragStart.X;
                double dy = p.Y - dragStart.Y;
                if (!dragMoved) {
                    if (Math.Abs(dx) < SystemParameters.MinimumHorizontalDragDistance &&
                        Math.Abs(dy) < SystemParameters.MinimumVerticalDragDistance) return;
                    dragMoved = true;
                    Cursor = Cursors.ScrollNS;
                }
                dragStart = p;
                if (DragDelta != null) DragDelta(dx, dy);
                e.Handled = true;
            };
            MouseLeftButtonUp += delegate(object sender, MouseButtonEventArgs e) {
                bool click = dragging && !dragMoved;
                bool endedDrag = dragging && dragMoved;
                dragging = false;
                dragMoved = false;
                ReleaseMouseCapture();
                Cursor = Cursors.Arrow;
                if (endedDrag && DragEnded != null) DragEnded();
                if (click && Clicked != null) Clicked(e.GetPosition(this));
            };
            LostMouseCapture += delegate {
                bool endedDrag = dragging && dragMoved;
                dragging = false;
                dragMoved = false;
                Cursor = Cursors.Arrow;
                if (endedDrag && DragEnded != null) DragEnded();
            };
            MouseRightButtonUp += delegate(object sender, MouseButtonEventArgs e) {
                if (RightClicked != null) {
                    RightClicked(e.GetPosition(this));
                    e.Handled = true;
                }
            };
            MouseWheel += delegate(object sender, MouseWheelEventArgs e) {
                if (WheelInput != null) WheelInput(e);
            };
        }

        public void ApplySampling(bool moving) {
            RenderOptions.SetBitmapScalingMode(this,
                ScalingMode == 3 ? BitmapScalingMode.NearestNeighbor :
                (ScalingMode == 0 || (moving && FlowFirst)) ? BitmapScalingMode.Linear :
                BitmapScalingMode.Fant);
        }

        public void Stop() {
            qualityTimer.Stop();
            ClearLayer();
        }

        public void Redraw(bool moving) {
            if (moving) {
                ApplySampling(true);
                qualityTimer.Stop();
                qualityTimer.Start();
            } else {
                qualityTimer.Stop();
                ApplySampling(false);
            }
            InvalidateVisual();
        }

        protected override void PaintSurface(DrawingContext dc) {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
            if (RenderCallback != null) RenderCallback(dc, ActualWidth, ActualHeight);
        }
    }

    sealed partial class Viewer {
        bool stripMode;
        StripSurface stripSurface;
        readonly StripPlan stripPlan = new StripPlan();
        double stripScrollY, stripTargetScrollY, stripPanX;
        bool stripFitWidth = true;
        double stripPhysicalZoom = 1.0;
        double stripWidthReference;
        string stripPendingWidthReference;
        string stripReturnPath,stripEntryPath;
        // Borrow the already-presented base only across the viewport cache reset
        // at mode entry. Never pin an extra bitmap or reuse it after a reload.
        WeakReference stripEntryBase;
        Point stripReturnCenter;
        double stripReturnPixelWidth;
        bool stripResumeFit,stripResumeFill,stripEntryFlip;
        int stripEntryRotation;
        readonly Dictionary<int, Rect> stripRetryTargets = new Dictionary<int, Rect>();
        const string StripUniformWidthLabel="統一頁寬";
        const string StripUniformWidthTip="以目前顯示的頁寬為基準。寬度相差超過 10% 的頁面會等比例調整。";
        readonly MenuItem stripUniformWidthOption=new MenuItem {IsCheckable=true,Visibility=Visibility.Collapsed};
        int stripDirection = 1;
        bool stripPdfPageJump;
        int stripPageTurnIndex=-1;
        bool stripAdjacentPageTurn;
        bool stripAnimating, stripClosed;
        long stripAnimLastTicks, stripLastRequestTicks;
        int stripLastFirst = -1, stripLastLast = -1, stripLastDirection;
        int stripRefreshQueued;
        string[] stripFilesSnapshot;
        int stripSession;
        // Only an explicit menu command may outlive the temporary change of current page.
        sealed class StripFileTarget {
            internal int Session,Generation;
            internal string[] Files;
            internal string Path;
            internal FileStamp Stamp;
        }
        StripFileTarget CaptureStripTarget(string path) {
            return !stripMode||path==null?null:new StripFileTarget {
                Session=stripSession,Generation=openVersion,Files=files,Path=path,Stamp=DisplayedStamp(path)
            };
        }
        bool RequireFileTarget(string path,StripFileTarget target) {
            if(target==null)return RequirePictureTarget(path)&&RequireDrawnFile(path);
            if(fileBusy||restoringWork||benchmarking)return false;
            // DisplayedStamp accepts only visible, painted pages of the current strip snapshot.
            if(stripMode&&target.Session==stripSession&&target.Generation==openVersion&&
               target.Files==files&&target.Path==path&&FileStamp.Same(target.Stamp,DisplayedStamp(path)))return true;
            Notice(I18n.T("圖片尚未顯示，請稍候再操作。"));
            return false;
        }
        readonly HashSet<string> stripDrawnPaths=new HashSet<string>(PicturePath.Comparer);
        readonly Dictionary<string,FileStamp> stripDrawnStamps=new Dictionary<string,FileStamp>(PicturePath.Comparer);
        bool RequireDrawnFile(string path) {
            if(!stripMode || (stripFilesSnapshot==files && stripDrawnPaths.Contains(path)))return true;
            Notice(I18n.T("圖片尚未顯示，請稍候再操作。"));
            return false;
        }
        readonly DispatcherTimer stripPoll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        long stripScaleReplan;

        static readonly Brush StripPlaceholderBg = MakeFrozenBrush(Color.FromArgb(26, 255, 255, 255));
        static readonly Brush StripPlaceholderText = MakeFrozenBrush(Color.FromArgb(190, 180, 195, 215));
        static readonly Brush StripPickBadgeBg = MakeFrozenBrush(Color.FromArgb(205, 42, 165, 92));
        static readonly Pen StripPlaceholderPen = MakeFrozenPen(Color.FromArgb(35, 255, 255, 255), 1.0);
        static readonly Typeface StripUiTypeface = new Typeface(new FontFamily("Segoe UI, Microsoft JhengHei UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

        static Pen MakeFrozenPen(Color color, double thickness) {
            var b = new SolidColorBrush(color);
            b.Freeze();
            var p = new Pen(b, thickness);
            p.Freeze();
            return p;
        }

        void InitializeStrip(Grid stage) {
            stripSurface = new StripSurface { Visibility = Visibility.Collapsed };
            HookPdfSelection(stripSurface);
            stripSurface.RenderCallback = RenderStrip;
            stripSurface.WheelInput = OnStripWheel;
            stripSurface.DragStarted = StopStripAnimation;
            stripSurface.DragDelta = OnStripDragDelta;
            stripSurface.DragEnded = delegate { if (stripMode) SyncStripVisibleAspects(true); };
            stripSurface.DoubleClicked = pos => {
                int hit=stripPlan.FindIndexAtY(stripScrollY+pos.Y);
                if(hit>=0&&hit<files.Length){index=hit;ExitStripMode(true,true);}
            };
            stripSurface.Clicked = OnStripClick;
            stripSurface.RightClicked = OnStripRightClick;
            stripSurface.ViewportResized = OnStripViewportResized;
            stage.Children.Add(stripSurface);

            stripPoll.Tick += delegate {
                stripPoll.Stop();
                if (!stripMode || stripClosed || WindowState == WindowState.Minimized) return;
                if(stripScaleReplan!=0) {
                    if(Stopwatch.GetTimestamp()<stripScaleReplan) {ScheduleStripCheck();return;}
                    if(PdfSource.IsEntry(current)&&loader.GetBestCached(current)==null) {
                        // A late base will notify us. Never spin on a broken page.
                        if(loader.VisibleWorkPending)ScheduleStripCheck();
                        return;
                    }
                    stripScaleReplan=0;
                    if(!stripFitWidth&&stripPhysicalZoom>1&&PdfSource.IsEntry(current)) {
                        RequestStripWindow(true);
                        QueuePdfZoomRender();
                    }
                }
                SyncStripVisibleAspects(true);
                stripSurface.Redraw(false);
            };

        }

        // Completions drive the display. Only an outstanding zoom deadline or a
        // still missing visible base needs a fallback wake-up.
        void ScheduleStripCheck() {
            if(stripClosed||!stripMode||stripPoll.IsEnabled||WindowState==WindowState.Minimized)return;
            long ticks=stripScaleReplan-Stopwatch.GetTimestamp();
            double delay=ticks>0?Math.Ceiling(ticks*1000.0/Stopwatch.Frequency):180;
            if(stripScaleReplan!=0&&ticks<=0&&loader.GetBestCached(current)!=null)delay=1;
            stripPoll.Interval=TimeSpan.FromMilliseconds(Math.Max(1,delay));
            stripPoll.Start();
        }

        void CloseStrip() {
            EndPdfSkim(false);
            stripClosed = true;
            StopStripAnimation();
            stripPoll.Stop();
            if (stripSurface != null) stripSurface.Stop();
        }

        double StripViewportWidth() {
            double w = stripSurface != null && stripSurface.ActualWidth > 1 ? stripSurface.ActualWidth :
                (imageHost != null && imageHost.ActualWidth > 1 ? imageHost.ActualWidth : Math.Max(320.0, ActualWidth));
            return Math.Max(120.0, w);
        }

        double StripViewportHeight() {
            double h = stripSurface != null && stripSurface.ActualHeight > 1 ? stripSurface.ActualHeight :
                (imageHost != null && imageHost.ActualHeight > 1 ? imageHost.ActualHeight : Math.Max(200.0, ActualHeight));
            return Math.Max(120.0, h);
        }

        double StripContentWidth() {
            return StripViewportWidth();
        }

        double StripPageFraction(int at,bool fit) {
            if(!fit||!settings.ComicAutoTrim||loader==null||at<0||at>=files.Length)return 1;
            var pic=loader.GetAnyPreview(files[at]);
            return pic==null?1:1-2*pic.ComicTrim;
        }
        double StripCurrentPhysicalZoom() {
            double pixels=stripPlan.PixelWidthOf(index);
            return pixels>0.0?stripPlan.WidthOf(index)*surface.DeviceScale/pixels/StripPageFraction(index,stripFitWidth):stripFitWidth?1.0:stripPhysicalZoom;
        }

        double? StripDisplayedPercent {
            get {return stripPlan.PixelWidthOf(index)>0?(double?)Math.Round(StripCurrentPhysicalZoom()*100):null;}
        }

        string StripZoomText() {
            double? percent=StripDisplayedPercent;
            string zoom=percent.HasValue?percent.Value+"%":"";
            if(stripFitWidth)zoom=zoom.Length==0?I18n.T("適合頁寬"):I18n.F("適合頁寬（{0}）",zoom);
            return (zoom.Length==0?"":zoom+" · ")+I18n.T("連續捲動")+
                (settings.StripUniformWidth?" · "+I18n.T(StripUniformWidthLabel):"");
        }

        double StripVisibleWidth() {
            int first,last;
            double width=0.0;
            if(stripPlan.VisibleRange(stripScrollY,StripViewportHeight(),0.0,out first,out last))
                for(int i=first;i<=last;i++) width=Math.Max(width,stripPlan.WidthOf(i));
            return width>0.0?width:StripContentWidth();
        }

        void ApplyStripSizing() {
            double vh=StripViewportHeight();
            stripScrollY=SetStripLayout(stripScrollY,vh);
            stripTargetScrollY=stripScrollY;
        }

        double SetStripLayout(double scrollY,double viewportHeight) {
            return stripPlan.SetLayout(StripContentWidth(),stripFitWidth?0.0:stripPhysicalZoom/surface.DeviceScale,
                scrollY,viewportHeight,stripWidthReference);
        }

        void CaptureStripWidthReference() {
            stripWidthReference=stripPlan.PixelWidthOf(index);
            var pic=stripWidthReference<=0.0?StripCurrentPicture():null;
            if(pic!=null)stripWidthReference=pic.Width;
            stripPendingWidthReference=stripWidthReference<=0.0?current:null;
        }

        bool SetStripSize(int at,Picture pic,ref double scroll,double vh) {
            bool swap=(ViewTurns(files[at])&1)!=0;
            return stripPlan.UpdateAspect(at,swap?pic.Height:pic.Width,swap?pic.Width:pic.Height,ref scroll,vh);
        }

        Matrix StripTransform(string path,Rect frame) {
            var m=Matrix.Identity;
            double cx=frame.X+frame.Width/2,cy=frame.Y+frame.Height/2;
            m.RotateAt(90*ViewTurns(path),cx,cy);
            if(stripMirrors.Contains(path))m.ScaleAt(-1,1,cx,cy);
            return m;
        }

        bool UpdateStripAspect(int at,Picture pic,double viewportHeight) {
            double oldEnd=stripPlan.MaxScroll(viewportHeight);
            bool atEnd=oldEnd>0&&Math.Abs(stripScrollY-oldEnd)<0.01;
            bool changed=SetStripSize(at,pic,ref stripScrollY,viewportHeight);
            if(stripPendingWidthReference!=null&&pic.Width>0&&
                PicturePath.Comparer.Equals(stripPendingWidthReference,files[at])) {
                stripWidthReference=stripPlan.PixelWidthOf(at);
                stripPendingWidthReference=null;
                stripScrollY=SetStripLayout(stripScrollY,viewportHeight);
                changed=true;
            }
            if(atEnd&&changed)stripScrollY=stripPlan.MaxScroll(viewportHeight);
            return changed;
        }

        int StripDecodeEdge() {
            double px = StripVisibleWidth() * surface.DeviceScale;
            if (px <= previewEdge) return previewEdge;
            return Math.Min(8192, (int)Math.Ceiling(px / 512.0) * 512);
        }

        void ClampStripPanX() {
            double vw = StripViewportWidth();
            double cw = StripVisibleWidth();
            if (cw <= vw + 0.5) {
                stripPanX = 0.0;
            } else {
                double maxPan = (cw - vw) * 0.5;
                if (stripPanX > maxPan) stripPanX = maxPan;
                if (stripPanX < -maxPan) stripPanX = -maxPan;
            }
        }

        void QueueStripRefresh() {
            if (stripClosed || !stripMode) return;
            if (Interlocked.Exchange(ref stripRefreshQueued, 1) != 0) return;
            if (!Dispatcher.HasShutdownStarted) {
                Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(delegate {
                    Interlocked.Exchange(ref stripRefreshQueued, 0);
                    if (!stripClosed && stripMode) {
                        SyncStripVisibleAspects(true);
                        stripSurface.Redraw(stripAnimating);
                        UpdatePdfTraditional();
                        QueuePdfZoomRender();
                        RefreshInspectorIfOpen();
                        UpdatePdfSearchBoxes();
                    }
                }));
            }
        }

        void ToggleStripMode() {
            if (fileBusy || benchmarking || restoringWork) return;
            if (stripMode) ExitStripMode(true, true, true);
            else EnterStripMode();
        }

        void EnterStripMode() { StartStrip(false); }

        void StartStrip(bool openingBook) {StartStripAt(openingBook,null);}
        void StartStripAt(bool openingBook,RecentFolders.ReadingPosition cropPosition) {
            if (files.Length == 0 || index < 0) {
                Notice(I18n.T("請先開啟圖片或書籍。"));
                return;
            }
            if (cropActive) EndCropMode();
            if (gridSide > 1) {
                int slot = KeyboardGridSingleSlot();
                if (slot >= 0) index = PageIndex(slot);
                ClearGridReturn();
                SetGridSide(1);
            }
            StopSlideshow();
            StopAnimation();
            StopSequentialHold();
            StopRandomHold();
            CancelSelectionGesture();
            HideHoverUi();

            bool pdf = PdfSource.IsEntry(files[index]);
            EndSingleMiddleLoupe();
            EndLeftHoldLoupe();
            var entry=HasPresentedView&&current==files[index]?surface.Picture:null;
            Point center=new Point(0.5,0.5);
            double scale=1;
            bool atTop=false;
            stripResumeFit=entry!=null&&surface.FitMode;
            stripResumeFill=stripResumeFit&&surface.FillMode;
            stripEntryPath=entry==null?null:current;
            ResetPdfSelection();
            stripEntryRotation=surface.Rotation;
            stripEntryFlip=surface.FlipHorizontal;
            // Continuous mode owns its loading feedback, including when the previous single page was pending.
            loadingHint.Stop();
            awaitingPicture=false;
            if(entry!=null) {
                var size=OrientedImageSize(surface);
                double w=size.Width*surface.Zoom,h=size.Height*surface.Zoom;
                scale=w*surface.DeviceScale/size.Width;
                double x=StripPlan.PageCenter(w,surface.Pan.X);
                center=new Point(x,StripPlan.PageCenter(h,surface.Pan.Y));
                atTop=stripEntryRotation==0&&h>=surface.ActualHeight&&Math.Abs((h-surface.ActualHeight)*0.5-surface.Pan.Y)<0.5;
            }
            surface.ClearHistory();
            stripSession++;
            stripMode = true;
            pdfPageZoom.Clear();
            stripReturnPath = null;
            stripFitWidth = !openingBook&&entry==null&&!pdf;
            stripPhysicalZoom = scale;
            stripWidthReference=0.0;
            stripPendingWidthReference=!stripFitWidth&&settings.StripUniformWidth?files[index]:null;
            stripPanX = 0.0;
            stripDirection = 1;
            stripLastFirst = -1;
            stripLastLast = -1;
            stripSurface.ScalingMode = settings.ScalingMode;
            stripSurface.FlowFirst = settings.FlowFirst;

            surface.Visibility = Visibility.Collapsed;
            contactSheet.Visibility = Visibility.Collapsed;
            hint.Visibility = Visibility.Collapsed;
            stripSurface.Visibility = Visibility.Visible;

            var resume=cropPosition??(openingBook&&TrackingReadingPosition?pendingResume:null);
            if(resume!=null&&resume.Page==files[index]) {
                stripFitWidth=resume.Strip&&resume.Fit;
                stripPhysicalZoom=resume.Width/resume.PixelWidth;
                stripWidthReference=settings.StripUniformWidth?resume.PixelWidth:0;
                if(settings.StripUniformWidth&&resume.ReferenceWidth>0&&resume.Scale>0) {
                    stripWidthReference=resume.ReferenceWidth;stripPhysicalZoom=resume.Scale;
                }
                stripPendingWidthReference=null;
            } else resume=null;
            RebuildStripPlan(index,entry,resume);
            if(resume!=null) {
                PlaceStripReadingAnchor(resume);
                pendingResume=null;
            } else if(entry!=null) {
                double height=StripViewportHeight();
                stripScrollY=stripPlan.ClampScroll(stripPlan.TopOf(index)+(atTop?0:stripPlan.HeightOf(index)*center.Y-height*0.5),height);
                stripTargetScrollY=stripScrollY;
                stripPanX=StripPlan.PanForPageCenter(center.X,stripPlan.WidthOf(index),StripViewportWidth());
                if(HorizontalDocument()!=null)RememberPdfPan(stripPlan.WidthOf(index),StripViewportWidth(),stripPanX);
            }
            RequestStripWindow(true);
            // A fully cached entry may receive no decoder callback.
            SyncStripVisibleAspects(true);
            stripEntryBase=pdf&&entry!=null?new WeakReference(entry):null;
            stripSurface.Redraw(false);
            stripSurface.Focus();
            UpdateChrome();
            UpdateStatus();
            if(!openingBook)Notice(I18n.T("連續捲動")+" · A "+I18n.T("適合頁寬")+" · Ctrl+W "+I18n.T("單張模式"));
        }

        static Point RotatePagePoint(Point point,int rotation) {
            switch((rotation%360+360)%360) {
                case 90:return new Point(1-point.Y,point.X);
                case 180:return new Point(1-point.X,1-point.Y);
                case 270:return new Point(point.Y,1-point.X);
                default:return point;
            }
        }

        void ExitStripMode(bool showNotice, bool navigateSingle,bool useViewportCenter=false) {
            if (!stripMode) return;
            stripReturnPath=null;
            if(navigateSingle&&stripPlan.Count==files.Length&&files.Length>0) {
                double vh=StripViewportHeight();
                if(useViewportCenter)index=stripPlan.CurrentIndex(stripScrollY,vh);
                if(index>=0&&index<files.Length) {
                    double w=stripPlan.WidthOf(index),h=stripPlan.HeightOf(index);
                    double panX=StripPlan.PanForPageCenter(StripPlan.PageCenter(w,StripItemPan(files[index],w,StripViewportWidth())),w,StripViewportWidth());
                    stripReturnCenter=new Point(StripPlan.PageCenter(w,panX),
                        Math.Max(0,Math.Min(1,(stripScrollY+vh*0.5-stripPlan.TopOf(index))/h)));
                    double fraction=StripPageFraction(index,stripFitWidth);
                    stripReturnCenter=new Point(0.5+(stripReturnCenter.X-0.5)*fraction,
                        0.5+(stripReturnCenter.Y-0.5)*fraction);
                    stripReturnPixelWidth=w*surface.DeviceScale/fraction;
                    stripReturnPath=files[index];
                }
            }
            EndPdfSkim(false);
            stripMode = false;
            TrimStripHits(0,-1);
            longRows.Reset();
            stripEntryBase=null;
            ResetPdfSelection();stripTextPages.Clear();
            stripRetryTargets.Clear();
            StopStripAnimation();
            stripPoll.Stop();
            if (stripSurface != null) stripSurface.Stop();
            stripScaleReplan=0;
            stripDrawnPaths.Clear();stripDrawnStamps.Clear();
            stripFilesSnapshot = null;
            stripSurface.Visibility = Visibility.Collapsed;
            if (gridSide == 1) surface.Visibility = Visibility.Visible;

            if (navigateSingle && files.Length > 0 && index >= 0 && index < files.Length) {
                current = files[index];
                Navigate();
            }
            UpdateChrome();
            UpdateStatus();
            if (showNotice) Notice(I18n.T("單張模式"));
        }

        bool ApplyStripReturnView() {
            if(stripReturnPath==null||stripReturnPath!=current||surface.Picture==null)return false;
            stripReturnPath=null;
            pdfPageZoom.Clear();
            surface.Rotation=ViewTurns(current)*90;
            surface.FlipHorizontal=stripMirrors.Contains(current);
            var size=OrientedImageSize(surface);
            Point center=stripReturnCenter;
            surface.Zoom=stripReturnPixelWidth/(surface.DeviceScale*size.Width);
            surface.Pan=new Vector((0.5-center.X)*size.Width*surface.Zoom,(0.5-center.Y)*size.Height*surface.Zoom);
            surface.FitMode=stripResumeFit;
            surface.FillMode=stripResumeFill;
            surface.RetainFitPlacement=stripResumeFit;
            surface.Refresh();
            if(viewLock!=null)viewLock=CaptureViewport(surface);
            return true;
        }

        void RestoreStripCatalog(int target,RecentFolders.ReadingPosition anchor) {
            int at=anchor==null?-1:Array.FindIndex(files,p=>PicturePath.Comparer.Equals(p,anchor.Page));
            StopStripAnimation();
            RebuildStripPlan(at>=0?at:target,null,at>=0?anchor:null);
            if(at>=0)PlaceStripReadingAnchor(anchor);
            SyncStripCurrentIndex(true);
            stripSurface.Redraw(false);UpdateStatus();
        }

        void PlaceStripReadingAnchor(RecentFolders.ReadingPosition anchor) {
            PlaceStripReadingAnchorAt(anchor,index);
        }

        void PlaceStripReadingAnchorAt(RecentFolders.ReadingPosition anchor,int at) {
            double vh=StripViewportHeight(),w=stripPlan.WidthOf(at);
            stripScrollY=stripPlan.ClampScroll(stripPlan.TopOf(at)+anchor.Y*stripPlan.HeightOf(at)-(anchor.Strip?0:vh*0.5),vh);
            stripTargetScrollY=stripScrollY;
            stripPanX=StripPlan.PanForPageCenter(anchor.X,w,StripViewportWidth());
            if(HorizontalDocument()!=null)RememberPdfPan(w,StripViewportWidth(),stripPanX);
        }

        void RebuildStripPlan(int targetIndex,Picture entry=null,RecentFolders.ReadingPosition anchor=null) {
            stripPhotoPace.Reset();
            stripDrawnPaths.Clear();stripDrawnStamps.Clear();
            stripFilesSnapshot = files;
            double cw = StripContentWidth();
            double vh = StripViewportHeight();
            stripPlan.Reset(files.Length, cw);
            // Seed aspects from any already-cached pictures around the target for an immediate accurate layout.
            int seedFrom = Math.Max(0, targetIndex - 12);
            int seedTo = Math.Min(files.Length - 1, targetIndex + 24);
            double dummy = 0.0;
            if(anchor!=null)stripPlan.UpdateAspect(targetIndex,anchor.PixelWidth,anchor.PixelHeight,ref dummy,vh);
            for (int i = seedFrom; i <= seedTo; i++) {
                Picture pic = i==targetIndex&&entry!=null?entry:loader!=null?loader.GetBestCached(files[i]):null;
                if (pic != null && pic.Width > 0 && pic.Height > 0) {
                    SetStripSize(i,pic,ref dummy,vh);
                }
            }
            if(stripPendingWidthReference!=null) {
                int reference=Array.FindIndex(files,path=>PicturePath.Comparer.Equals(path,stripPendingWidthReference));
                if(reference>=0)stripWidthReference=stripPlan.PixelWidthOf(reference);
                else {
                    stripWidthReference=stripPlan.PixelWidthOf(targetIndex);
                    stripPendingWidthReference=targetIndex>=0&&targetIndex<files.Length?files[targetIndex]:null;
                }
                if(stripWidthReference>0.0)stripPendingWidthReference=null;
            }
            SetStripLayout(0.0,vh);
            int clampedIdx = files.Length == 0 ? 0 : Math.Max(0, Math.Min(files.Length - 1, targetIndex));
            stripScrollY = stripPlan.ClampScroll(stripPlan.TopOf(clampedIdx), vh);
            stripTargetScrollY = stripScrollY;
            ClampStripPanX();
            stripLastFirst = -1;
            stripLastLast = -1;
            if (files.Length > 0 && clampedIdx < files.Length) {
                index = clampedIdx;
                current = files[clampedIdx];
                presentedPath = current;
                presentedPosition = (index + 1) + "/" + files.Length;
            }
        }

        void StripSyncAfterNavigate() {
            if (!stripMode) return;
            if (files.Length == 0 || index < 0) {
                ExitStripMode(false, false);
                return;
            }
            if (!Object.ReferenceEquals(stripFilesSnapshot, files) || stripPlan.Count != files.Length) {
                RebuildStripPlan(index);
            } else {
                StripJumpToIndex(index);
                return;
            }
            RequestStripWindow(true);
            stripSurface.Redraw(false);
            UpdateStatus();
        }

        void StripJumpToIndex(int targetIndex) {
            EndPdfSkim(false);
            stripQualityAction="PageJump";
            if (!stripMode || files.Length == 0) return;
            if((targetIndex<0||targetIndex>=files.Length)&&TryComicJump(targetIndex<0?-1:1))return;
            if(comicJump!=null&&!readingWholeComic)CancelComicJump();
            int clamped = Math.Max(0, Math.Min(files.Length - 1, targetIndex));
            StopStripAnimation();
            double vh = StripViewportHeight();
            stripDirection = clamped >= index ? 1 : -1;
            stripPdfPageJump = true;
            stripAdjacentPageTurn=Math.Abs(clamped-index)==1;
            stripPageTurnIndex=clamped;
            stripScrollY = stripPlan.ClampScroll(stripPlan.TopOf(clamped), vh);
            stripTargetScrollY = stripScrollY;
            index = clamped;
            current = files[index];
            presentedPath = current;
            presentedPosition = (index + 1) + "/" + files.Length;
            SyncStripVisibleAspects(true);
            RequestStripWindow(true);
            stripSurface.Redraw(false);
            UpdateStatus();
        }

        void StripScrollBy(double deltaY, bool smooth) {
            if (!stripMode || files.Length == 0) return;
            if (Math.Abs(deltaY) < 0.01) return;
            CancelOppositeComicJump(Math.Sign(deltaY));
            pdfSearchRevealPath=null;
            stripDirection = deltaY >= 0 ? 1 : -1;
            double vh = StripViewportHeight();
            double baseY = smooth && stripAnimating ? stripTargetScrollY : stripScrollY;
            double next = stripPlan.ClampScroll(baseY + deltaY, vh);
            if(ActiveComics!=null) {
                double rest=baseY+deltaY-next;
                double distance=deltaY>0?stripPlan.MaxScroll(vh)-next:next;
                if(distance<=vh)TryComicJump(Math.Sign(deltaY),scroll:rest,warm:Math.Abs(rest)<0.01);
            }
            StripScrollTo(next, smooth);
        }

        void StripScrollTo(double targetY, bool smooth) {
            if (!stripMode || files.Length == 0) return;
            if(stripQualityAction=="ProgressDrag"&&comicJump!=null&&!readingWholeComic)CancelComicJump();
            stripPdfPageJump = false;
            double vh = StripViewportHeight();
            double clamped = stripPlan.ClampScroll(targetY, vh);
            if(Math.Abs(clamped-stripScrollY)>0.5) {
                if(vh>0&&!PdfSource.IsEntry(current)) {
                    double distance=Math.Abs(clamped-(smooth&&stripAnimating?stripTargetScrollY:stripScrollY))/vh;
                    if(distance>2)stripPhotoPace.Reset();else stripPhotoPace.Move(ReadingSeconds,distance);
                }
                if(vh>0&&PdfSource.IsEntry(current)) {
                    double origin=smooth&&stripAnimating?stripTargetScrollY:stripScrollY;
                    ObservePdfSkim((clamped-origin)/vh);
                }
                if(stripQualityAction=="Wheel"&&vh>0&&PdfSource.IsEntry(current)) {
                    double start=smooth&&stripAnimating?stripTargetScrollY:stripScrollY;
                    if(Math.Abs(clamped-start)>0.5)
                        pdfWheelPace.Move(ReadingSeconds,(clamped-start)/vh,loader.PdfBaseSeconds(current));
                } else pdfWheelPace.Reset();
                loader.BeginReaderInput();
                if(PdfSource.IsEntry(current))readingMetrics.Input();
            }
            if (!smooth || Math.Abs(clamped - stripScrollY) < 1.0) {
                StopStripAnimation();
                stripScrollY = clamped;
                stripTargetScrollY = clamped;
                SyncStripVisibleAspects(true);
                SyncStripCurrentIndex(true);
                stripSurface.Redraw(false);
                return;
            }
            stripTargetScrollY = clamped;
            StartStripAnimation();
        }

        void StartStripAnimation() {
            if (stripAnimating) return;
            stripAnimating = true;
            stripAnimLastTicks = Stopwatch.GetTimestamp();
            CompositionTarget.Rendering += OnStripAnimationFrame;
        }

        void StopStripAnimation() {
            if (!stripAnimating) return;
            stripAnimating = false;
            CompositionTarget.Rendering -= OnStripAnimationFrame;
        }

        void OnStripAnimationFrame(object sender, EventArgs e) {
            if (!stripMode || stripClosed) {
                StopStripAnimation();
                return;
            }
            long now = Stopwatch.GetTimestamp();
            double dt = (now - stripAnimLastTicks) / (double)Stopwatch.Frequency;
            stripAnimLastTicks = now;
            if (dt <= 0.0) dt = 1.0 / 60.0;
            if (dt > 0.05) dt = 0.05;

            double diff = stripTargetScrollY - stripScrollY;
            if (Math.Abs(diff) < 0.6) {
                stripScrollY = stripPlan.ClampScroll(stripTargetScrollY, StripViewportHeight());
                StopStripAnimation();
                SyncStripVisibleAspects(true);
                SyncStripCurrentIndex(true);
                stripSurface.Redraw(false);
                return;
            }
            double alpha = 1.0 - Math.Exp(-18.0 * dt);
            stripScrollY = stripPlan.ClampScroll(stripScrollY + diff * alpha, StripViewportHeight());
            SyncStripVisibleAspects(false);
            SyncStripCurrentIndex(false);
            stripSurface.Redraw(true);
        }

        void OnStripWheel(MouseWheelEventArgs e) {
            stripQualityAction="Wheel";
            e.Handled = true;
            if (!stripMode || files.Length == 0 || fileBusy || benchmarking || restoringWork || e.Delta == 0) return;
            bool rightHeld = e.RightButton == MouseButtonState.Pressed;
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            if (rightHeld || ctrl) {
                if (rightHeld) suppressNextRightMenu = true;
                StripZoomStep(Math.Pow(1.12, e.Delta / 120.0));
                return;
            }
            double step = Math.Max(110.0, StripViewportHeight() * 0.22);
            StripScrollBy(-(e.Delta / 120.0) * step, settings.StripSmoothScroll);
        }

        void ToggleStripSmoothScroll() {
            settings.StripSmoothScroll = !settings.StripSmoothScroll;
            if (!settings.StripSmoothScroll && stripAnimating) {
                StopStripAnimation();
                stripScrollY = stripPlan.ClampScroll(stripTargetScrollY, StripViewportHeight());
                if (stripMode && stripSurface != null) {
                    SyncStripVisibleAspects(true);
                    SyncStripCurrentIndex(true);
                    stripSurface.Redraw(false);
                }
            }
            Notice(I18n.T(settings.StripSmoothScroll ? "已開啟平滑捲動" : "已關閉平滑捲動"));
            SaveMenuSettings();
        }

        void UpdateStripUniformWidthControl() {
            stripUniformWidthOption.Visibility=stripMode?Visibility.Visible:Visibility.Collapsed;
            stripUniformWidthOption.IsChecked=settings.StripUniformWidth;
            stripUniformWidthOption.IsEnabled=!fileBusy&&!benchmarking&&!restoringWork;
            string label=I18n.T(StripUniformWidthLabel);
            if(stripMode&&settings.StripUniformWidth) {
                double width=stripFitWidth?StripContentWidth()*surface.DeviceScale:stripWidthReference*stripPhysicalZoom;
                if(width>0)label+=" · "+I18n.F("基準 {0} px",Math.Round(width));
            }
            if(!Equals(stripUniformWidthOption.Header,label))stripUniformWidthOption.Header=label;
        }

        void ToggleStripUniformWidth() {
            if(fileBusy||benchmarking||restoringWork) {UpdateStripUniformWidthControl();return;}
            settings.StripUniformWidth=!settings.StripUniformWidth;
            if(settings.StripUniformWidth&&stripMode&&!stripFitWidth)CaptureStripWidthReference();
            else {
                stripWidthReference=0.0;
                stripPendingWidthReference=null;
            }
            UpdateStripUniformWidthControl();
            if(stripMode&&!stripFitWidth)RefreshStripZoom(false);
            else if(stripMode)UpdateInfo();
            SaveMenuSettings();
        }

        void OnStripDragDelta(double dx, double dy) {
            stripQualityAction="Pan";
            if (!stripMode || files.Length == 0) return;
            pdfSearchRevealPath=null;
            double vh = StripViewportHeight();
            if (Math.Abs(dy) > 0.01) {
                stripDirection = dy < 0 ? 1 : -1;
                CancelOppositeComicJump(stripDirection);
                stripPdfPageJump = false;
            }
            stripScrollY = stripPlan.ClampScroll(stripScrollY - dy, vh);
            stripTargetScrollY = stripScrollY;
            if(HorizontalDocument()!=null) {
                double w=stripPlan.WidthOf(index),vw=StripViewportWidth();
                if(dx!=0)RememberPdfPan(w,vw,PdfPan(w,vw)+dx);
            } else if (StripVisibleWidth() > StripViewportWidth() + 0.5) {
                stripPanX += dx;
                ClampStripPanX();
            }
            SyncStripVisibleAspects(false);
            SyncStripCurrentIndex(false);
            stripSurface.Redraw(true);
        }

        void OnStripRightClick(Point pos) {
            if (suppressNextRightMenu) {
                suppressNextRightMenu = false;
                return;
            }
            if (!stripMode || files.Length == 0 || fileBusy || restoringWork || benchmarking || TryOpenPdfSelectionMenu(stripSurface,pos)) return;
            StopStripAnimation();
            int before=index;
            int hit = stripPlan.FindIndexAtY(stripScrollY + pos.Y);
            if (hit >= 0 && hit < files.Length && hit != index) {
                index = hit;
                current = files[index];
                presentedPath = current;
                presentedPosition = (index + 1) + "/" + files.Length;
                UpdateStatus();
            }
            ShowPictureMenu(-1,true);
            if(before!=index&&ContextMenu!=null) {
                var source=files;
                // Click handlers must see the targeted page, even when WPF closes the menu first.
                ContextMenu.Closed+=delegate {
                    Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle,new Action(()=>{
                        if(IsLoaded&&stripMode&&files==source&&index==hit&&ContextMenu==null)SyncStripCurrentIndex(false);
                    }));
                };
            }
        }

        void OnStripClick(Point position) {
            int hit=stripPlan.FindIndexAtY(stripScrollY+position.Y);
            Rect target;
            if(stripRetryTargets.TryGetValue(hit,out target)&&target.Contains(position))
                RetryStripPage(hit);
        }

        bool StripPageLoadFailed(int at) {
            return stripMode&&at>=0&&at<files.Length&&
                loader.PreviewError(files[at],StripDecodeEdge()).Length>0&&loader.GetBestCached(files[at])==null;
        }

        void RetryStripPage(int at) {
            if(fileBusy||restoringWork||benchmarking||!StripPageLoadFailed(at))return;
            string path=files[at];
            loader.Invalidate(path);
            stripRetryTargets.Remove(at);
            RequestStripWindow(true,path);
            UpdateRetryActions();
            stripSurface.Redraw(stripAnimating);
        }

        void OnStripViewportResized() {
            if (!stripMode || files.Length == 0) return;
            ApplyStripSizing();
            ClampStripPanX();
            SchedulePdfViewportUpdate();
            RequestStripWindow(false);
            stripSurface.Redraw(false);
        }

        void StripZoomStep(double factor) {
            if (!stripMode || files.Length == 0) return;
            StripSetPhysicalZoom((stripFitWidth?StripCurrentPhysicalZoom():stripPhysicalZoom)*factor);
        }

        void StripResetWidth() {
            if (!stripMode || files.Length == 0) return;
            stripPanX = 0.0;
            stripResumeFit=stripResumeFill=false;
            stripWidthReference=0.0;
            stripPendingWidthReference=null;
            RefreshStripZoom(true);
        }

        void StripSetPhysicalZoom(double scale) {
            stripQualityAction="Zoom";
            if(!stripMode || files.Length==0 || Double.IsNaN(scale) || Double.IsInfinity(scale)) return;
            pdfSearchRevealPath=null;
            if(settings.StripUniformWidth&&stripWidthReference<=0.0&&stripPendingWidthReference==null)CaptureStripWidthReference();
            stripResumeFit=stripResumeFill=false;
            stripPhysicalZoom=Math.Max(0.01,Math.Min(32.0,scale));
            RefreshStripZoom(false);
        }

        void RefreshStripZoom(bool fit) {
            EndPdfSkim(false);
            StopStripAnimation();
            // SetLayout preserves the page-frame fraction. When clipping changes
            // preserve the original image row instead, except at the book top.
            double vh=StripViewportHeight(),center=stripScrollY+vh*0.5;
            int at=fit!=stripFitWidth&&settings.ComicAutoTrim&&stripScrollY>0.5?stripPlan.FindIndexAtY(center):-1;
            double fraction=at<0?1:StripPageFraction(at,true);
            double row=0;
            if(fraction<1) {
                double offset=(center-stripPlan.TopOf(at))/stripPlan.HeightOf(at)-0.5;
                row=Math.Max(0,Math.Min(1,0.5+(fit?offset/fraction:offset*fraction)));
            }
            stripFitWidth=fit;
            ApplyStripSizing();
            if(fraction<1)stripTargetScrollY=stripScrollY=stripPlan.ClampScroll(
                stripPlan.TopOf(at)+row*stripPlan.HeightOf(at)-vh*0.5,vh);
            ClampStripPanX();
            // Publish the new scale before starting any new jobs. Replan once
            // after settling even when the reader never moves the wheel.
            string doc=PdfDocumentOf(current);
            if(doc!=null)loader.SetPdfReadingScale(doc,stripFitWidth?1:stripPhysicalZoom,stripWidthReference);
            stripScaleReplan=doc!=null&&!stripFitWidth&&stripPhysicalZoom>1?
                Stopwatch.GetTimestamp()+Stopwatch.Frequency*Loader.PdfSettleMs/1000:0;
            stripPoll.Stop();
            RequestStripWindow(true);
            QueuePdfZoomRender();
            stripSurface.Redraw(false);
            UpdateInfo();
        }

        void SyncStripCurrentIndex(bool forceRequest) {
            if (!stripMode || files.Length == 0) return;
            double vh = StripViewportHeight();
            int nextIdx = stripPlan.CurrentIndex(stripScrollY, vh);
            if (nextIdx >= 0 && nextIdx < files.Length && nextIdx != index) {
                index = nextIdx;
                current = files[index];
                presentedPath = current;
                presentedPosition = (index + 1) + "/" + files.Length;
                if(pdfSearchDocument!=null&&!IsPdfPageOf(current,pdfSearchDocument))ResetPdfSearch();
                UpdatePdfTraditional();
                UpdateInfo();
                RefreshInspectorIfOpen();
                UpdatePdfSearchBoxes();
            }
            UpdateReadingProgress();
            RequestStripWindow(forceRequest);
            QueuePdfZoomRender();
        }

        void SyncStripVisibleAspects(bool queueDetails) {
            if (!stripMode || files.Length == 0 || loader == null || stripPlan.Count != files.Length) return;
            double vh = StripViewportHeight();
            int first, last;
            if (!stripPlan.VisibleRange(stripScrollY, vh, settings.DisableBackgroundPreload||PdfSource.IsEntry(current)?0:vh*0.5, out first, out last)) return;
            int edge = StripDecodeEdge();
            List<KeyValuePair<string, int>> details = (queueDetails && !stripAnimating) ? new List<KeyValuePair<string, int>>() : null;

            double oldScroll = stripScrollY;
            for (int i = first; i <= last; i++) {
                string path = files[i];
                Picture pic = loader.GetBestCached(path);
                if (pic == null || pic.Width <= 0 || pic.Height <= 0) continue;
                if (UpdateStripAspect(i,pic,vh)) {
                    double shift = stripScrollY - oldScroll;
                    if (Math.Abs(shift) > 0.01) {
                        stripTargetScrollY = stripPlan.ClampScroll(stripTargetScrollY + shift, vh);
                        oldScroll = stripScrollY;
                    }
                }
                // Tall webtoon panels decoded with a preview budget can still need higher horizontal pixels
                // when zoomed in; refine visible panels asynchronously via Loader.QueueGridDetails.
                double stripPxWidth=stripPlan.WidthOf(i)*surface.DeviceScale;
                // Region-capable PDFs already refine via QueuePdfZoomRender. An edge-zero
                // grid upgrade swaps the Picture under those bands and invalidates them.
                if (details != null && !LongRasterSource.Active(pic) && !pic.PdfDirectOriginal &&
                    pic.PdfReadingPlan==null && !CanRefineNativePreview(pic) &&
                    pic.Bitmap != null && pic.PixelWidth < Math.Min(pic.Width, stripPxWidth * 0.90)) {
                    int neededLongEdge = (int)Math.Ceiling(Math.Max(stripPxWidth, stripPxWidth * ((double)pic.Height / Math.Max(1.0, pic.Width))));
                    int maxOrig = Math.Max(pic.Width, pic.Height);
                    int targetEdge = (neededLongEdge >= maxOrig || TallImagePolicy.IsExtremeAspect(pic.Width, pic.Height)) ? 0 : Math.Min(16384, neededLongEdge);
                    if (targetEdge == 0 || targetEdge > edge) {
                        details.Add(new KeyValuePair<string, int>(path, targetEdge));
                    }
                }
            }
            if (details != null && details.Count > 0) {
                loader.QueueGridDetails(details);
            }
        }

        void RequestStripWindow(bool force,string retryPath=null) {
            if (!stripMode || files.Length == 0 || loader == null || stripPlan.Count != files.Length) return;
            if(singlePresenter!=null)StopSingleGpu();
            double vh = StripViewportHeight();
            int first, last;
            if (!stripPlan.VisibleRange(stripScrollY, vh, PdfSource.IsEntry(current)?0:vh*0.5, out first, out last)) return;
            long now = Stopwatch.GetTimestamp();
            if (!force && first == stripLastFirst && last == stripLastLast && stripDirection==stripLastDirection && (now - stripLastRequestTicks) < Stopwatch.Frequency / 4) {
                return;
            }
            stripLastFirst = first;
            stripLastLast = last;
            stripLastDirection = stripDirection;
            stripLastRequestTicks = now;

            int activeIdx = Math.Max(0, Math.Min(files.Length - 1, index));
            string activePath = files[activeIdx];
            if(!pdfViewportTimer.IsEnabled)UpdatePdfPreviewViewport(activePath);
            int edge = StripDecodeEdge();

            var visible = new List<string>();
            for (int i = first; i <= last; i++) {
                if (i != activeIdx) visible.Add(files[i]);
            }
            if(retryPath!=null&&retryPath!=activePath) {
                visible.Remove(retryPath);
                visible.Insert(0,retryPath);
            }
            bool pdfBases=PdfSource.IsEntry(activePath)||visible.Any(PdfSource.IsEntry);
            if(pdfBases&&settings.PdfScreenLimit>0) {
                int next=stripDirection<0?first-1:last+1;
                int opposite=stripDirection<0?last+1:first-1;
                if(next>=0 && next<files.Length && PdfSource.IsEntry(files[next]) && !visible.Contains(files[next]))
                    visible.Add(files[next]);
                // A single reverse scroll near a seam can expose the opposite page.
                double gap=stripDirection<0?stripPlan.TopOf(last+1)-(stripScrollY+vh):stripScrollY-stripPlan.TopOf(first);
                if(gap<=vh*2 && opposite>=0 && opposite<files.Length && PdfSource.IsEntry(files[opposite]) && !visible.Contains(files[opposite]))
                    visible.Add(files[opposite]);
            }
            // Predict in screens, then map to source pages. A tall page may cover
            // the whole horizon, whereas a screen of short images needs several.
            int screens=pdfBases?ReadingScreens(loader.PdfBaseSeconds(activePath)):
                ResourcePolicy.ScreenTarget(settings.ResourceMode,stripPhotoPace.Screens(ReadingSeconds,settings.AheadLimit),settings.AheadLimit);
            int stepSign=stripDirection<0?-1:1;
            int far=stripPlan.FindIndexAtY(stripScrollY+(stepSign>0?vh:0)+stepSign*vh*screens);
            int ahead=screens==0?0:Math.Min(settings.AheadLimit,Math.Max(1,stepSign>0?far-last:first-far));
            int behind=screens==0?0:Math.Min(settings.BehindLimit,Math.Max(1,last-first+1));
            int[] prefetchIdx = StripPlan.PrefetchIndices(first, last, files.Length, stripDirection, ahead, behind);
            var neighbors = new List<string>(prefetchIdx.Length);
            for (int i = 0; i < prefetchIdx.Length; i++) {
                string p = files[prefetchIdx[i]];
                if (!PicturePath.Comparer.Equals(p, activePath)) neighbors.Add(p);
            }

            Picture ready;
            loader.ConfigureNeighbors(ahead+behind,0);
            long screenBytes=0,seamBytes=0;
            string[] history=null;
            if(pdfBases && !stripFitWidth && stripPhysicalZoom>1 && PdfTraditional.HasRenderer) {
                double dpi=surface.DeviceScale;
                double width=Math.Min(StripViewportWidth(),stripPlan.WidthOf(activeIdx))*dpi;
                screenBytes=4L*(long)Math.Ceiling(width+PdfSource.RegionPadding)*(long)Math.Ceiling(vh*dpi+PdfSource.RegionPadding);
                // A split viewport has two independently aligned raster regions.
                double step=StripPlan.PageScrollStep(vh);
                // Keep the same reverse-reading window as the region cache.
                // These are existing images only, never new work or pinned pages.
                int trail=ResourcePolicy.HistoryScreens(settings.ResourceMode,Math.Max(1,stripScreenDepth),
                    ReadingSeconds<reviewUntil,false,loader.MemoryPressure);
                int from,to;
                if(stripPlan.VisibleRange(stripScrollY,vh,step*trail,out from,out to)) {
                    history=new string[to-from+1];
                    Array.Copy(files,from,history,0,history.Length);
                }
                if((activeIdx>0&&stripPlan.TopOf(activeIdx)>stripScrollY-step)||
                    (activeIdx+1<files.Length&&stripPlan.TopOf(activeIdx+1)<stripScrollY+vh+step))
                    seamBytes=4L*(long)Math.Ceiling(width+PdfSource.RegionPadding)*PdfSource.RegionPadding;
            }
            var job = loader.Request(activePath, edge, neighbors, edge, out ready, Math.Max(0, files.Length - 1), visible, 0,
                PdfReadingPagesAhead(activePath,stripDirection<0?first:last,stripDirection),reserveStripBases:pdfBases,
                screenRows:pdfBases?0:(int)Math.Ceiling(vh*surface.DeviceScale),
                stripDemand:new PdfStripDemand{ScreenBytes=screenBytes,SeamBytes=seamBytes,History=history,
                    Predict=settings.PdfScreenLimit>0,ReusePreload=stripQualityAction=="Wheel"||screenBytes>0});
            version = job.Version;
            if(screenBytes>0&&!compactingStripBases&&loader.NeedsStripCompaction)
                CompactStripBases(activePath,visible,edge);
            if(pdfBases && loader.QualityNeedsRoom)TrimPdfQualityCache();
            double oldScroll=stripScrollY;
            if (ready != null && UpdateStripAspect(activeIdx,ready,vh)) {
                stripTargetScrollY = stripPlan.ClampScroll(stripTargetScrollY+stripScrollY-oldScroll,vh);
            }
            if(ready!=null)UpdatePdfTraditional();
            if(stripScaleReplan!=0)ScheduleStripCheck();
        }

        bool compactingStripBases;
        async void CompactStripBases(string activePath,List<string> adjacent,int edge) {
            compactingStripBases=true;
            try {
                int generation=stripScreenGeneration;
                foreach(string path in adjacent.Concat(new[]{activePath})) {
                    var original=loader.GetPreview(path,edge);
                    long pixels=loader.StripCompactPixels(original);
                    if(pixels==0||original!=loader.GetBestCached(path)||
                        !PdfBaseUndersized(original,PdfStripWidth(original)*surface.DeviceScale))continue;
                    var next=await System.Threading.Tasks.Task.Run(()=>original.CompactPdfBase(pixels));
                    if(pdfTraditionalClosed||!stripMode||stripFitWidth||stripPhysicalZoom<=1||
                        generation!=stripScreenGeneration||edge!=StripDecodeEdge())break;
                    if(!loader.PublishCompactBase(path,edge,original,next,pixels))continue;
                    // All these regions use the original logical page and the very
                    // same reading plan. Rebind before the next paint, including an
                    // already rendering region about to return to this dispatcher.
                    foreach(var request in new[]{pdfZoomTarget,pdfZoomAttempted,pdfQualityRunning,failedStripScreen})
                        if(request!=null&&request.Matches(path,original))request.Picture=next;
                    foreach(var frame in pdfQualityFrames.Values.Concat(stripRegionHistory)) {
                        if(frame.Request.Matches(path,original))frame.Request.Picture=next;
                        if(frame.Failed!=null&&frame.Failed.Matches(path,original))frame.Failed.Picture=next;
                    }
                    SchedulePdfQuality(false);
                }
            } catch(Exception ex) {AppLog.Write("PDF overview","Could not compact cached page",ex);}
            finally {compactingStripBases=false;}
        }

        Picture StripCurrentPicture() {
            if (!stripMode || loader == null || index < 0 || index >= files.Length) return null;
            return loader.GetBestCached(files[index]);
        }

        static double SnapStripBoundary(double y, double dpi, double origin) {
            return (Math.Floor(y * dpi + origin + 0.5) - origin) / dpi;
        }

        PdfRefinement StripRegionForDisplay(string path,Picture pic,double width,Rect visible,PdfRefinement latest) {
            if(stripRegionHistory.Count==0||pic==null||(latest!=null&&!latest.ResizePreview&&latest.Bounds.Contains(visible)))return latest;
            for(int i=0;i<stripRegionHistory.Count;i++) {
                var saved=stripRegionHistory[i];
                if(Math.Abs(saved.Request.DisplayWidth-width)>1||!saved.Request.Matches(path,pic)||
                    !saved.Frame.Bounds.Contains(visible))continue;
                saved.Speculative=false;
                if(i>0) {stripRegionHistory.RemoveAt(i);stripRegionHistory.Insert(0,saved);}
                return saved.Frame;
            }
            return latest;
        }

        // During a small scroll the viewport can straddle two already-rendered bands.
        // Their opaque pixels use the same page transform, including the sampling overlap.
        Rect DrawStripBands(DrawingContext dc,Rect page,Rect visible,string path,Picture pic,double width,PdfRefinement primary) {
            if(primary!=null&&!primary.CoversPage)primary.Draw(dc,page);
            if(primary!=null&&primary.ResizePreview)primary=null; // Exact bands may still cover the old image.
            if(primary!=null&&trackStripPaints)readingMetrics.Monitor.Band(primary.Bounds);
            Rect bounds=primary!=null?primary.Bounds:Rect.Empty;
            if(bounds.Contains(visible)||stripRegionHistory.Count==0)return bounds;
            // On reverse scroll a hole at the top must not hide already sharp rows below.
            var missing=new List<Rect>{visible};
            if(!bounds.IsEmpty)PdfPaintMonitor.Subtract(missing,bounds);
            foreach(var saved in stripRegionHistory) {
                Rect band=saved.Frame.Bounds;
                if(Math.Abs(saved.Request.DisplayWidth-width)>1||!saved.Request.Matches(path,pic))continue;
                bool needed=false;
                foreach(Rect gap in missing)if(gap.Left<band.Right&&gap.Right>band.Left&&gap.Top<band.Bottom&&gap.Bottom>band.Top) {needed=true;break;}
                if(!needed)continue;
                saved.Frame.Draw(dc,page);saved.Speculative=false;
                if(trackStripPaints)readingMetrics.Monitor.Band(band);
                PdfPaintMonitor.Subtract(missing,band);
                if(missing.Count==0)return visible;
            }
            return bounds;
        }

        sealed class StripQualityWait {
            public long Started,Paint;
            public string Action,Reason,State;
            public Rect View,SharpBounds;
            public double Width;
        }
        static readonly int stripLogProcessId=CurrentLogProcessId();
        static int CurrentLogProcessId() {
            using(var process=Process.GetCurrentProcess())return process.Id;
        }
        bool stripPaintSharp;
        bool trackStripPaints=true; // The probe may bypass observation for an overhead comparison.
        long stripPaintSerial;
        readonly ReadingPace stripPhotoPace=new ReadingPace();
        string stripQualityAction="Open";
        readonly Dictionary<string,StripQualityWait> stripQualityWaits=new Dictionary<string,StripQualityWait>(PicturePath.Comparer);

        void ObserveStripQuality(string path,Picture pic,double width,Rect visible,Rect bounds) {
            bool baseReady=pic!=null&&pic.Bitmap!=null&&pic.PixelWidth+1>=
                (pic.PdfDirectOriginal||pic.PdfTextReadingPage?width:Math.Min(width,pic.Width));
            bool movingSample=stripSurface.FlowFirst&&stripSurface.ScalingMode!=0&&
                stripSurface.ScalingMode!=3&&RenderOptions.GetBitmapScalingMode(stripSurface)==BitmapScalingMode.Linear;
            bool ready=(baseReady||bounds.Contains(visible))&&!movingSample;
            if(trackStripPaints)readingMetrics.Monitor.Observe(path,true,width,surface.DeviceScale,stripPhysicalZoom,visible,
                pic==null||pic.Bitmap==null?0:pic.PixelWidth,baseReady,movingSample);
            if(loader.ReadingTrace!=null)loader.TraceReading(ready?"sharp":pic==null||pic.Bitmap==null?"blank":"soft",
                path,stripPaintSerial,(long)Math.Round(width),pic==null?0:pic.PixelWidth,
                (long)Math.Round(visible.Top*1000000),(long)Math.Round(visible.Bottom*1000000));
            if(!ready)stripPaintSharp=false;
            StripQualityWait wait;
            if(stripQualityWaits.TryGetValue(path,out wait)&&
                (stripPaintSerial-wait.Paint>1||Math.Abs(wait.Width-width)>1)) {
                stripQualityWaits.Remove(path);wait=null;
            }
            if(ready&&wait==null)return;
            if(ready) {
                stripQualityWaits.Remove(path);
                Rect overlap=Rect.Intersect(wait.View,visible);
                if(overlap.IsEmpty||overlap.Width<=0||overlap.Height<=0||wait.SharpBounds.Contains(overlap))return;
                string message=String.Format(CultureInfo.InvariantCulture,
                    "pid="+stripLogProcessId+" document={0} page={1} mode=strip action={2} reason={3} elapsedMs={4:F0} widthPx={5:F0} zoom={6:F0}% dpi={7:F2} visible={8} finalRegion={9} smooth={10} finalSampling={11} {12}",
                    AppLog.SafeName(Path.GetDirectoryName(path)),AppLog.SafeName(path),wait.Action,wait.Reason,
                    (Stopwatch.GetTimestamp()-wait.Started)*1000.0/Stopwatch.Frequency,width,stripPhysicalZoom*100,
                    surface.DeviceScale,visible.ToString(CultureInfo.InvariantCulture),bounds.ToString(CultureInfo.InvariantCulture),
                    settings.StripSmoothScroll,RenderOptions.GetBitmapScalingMode(stripSurface),wait.State);
                AppLog.QueuePdfQuality(message);
                return;
            }
            if(wait==null||wait.Action!=stripQualityAction||!wait.View.IntersectsWith(visible)) {
                if(stripQualityWaits.Count>=32)stripQualityWaits.Clear();
                PdfQualityFrame cached;
                bool has=pdfQualityFrames.TryGetValue(path,out cached);
                string why=pic==null||pic.Bitmap==null?"base-not-ready":
                    movingSample&&(baseReady||bounds.Contains(visible))?"motion-sampling":
                    !bounds.IsEmpty?"outside-cached-region":!has?"no-sharp-frame":
                    !cached.Request.Matches(path,pic)?"base-replaced":cached.Frame==null?"render-failed":"scale-changed";
                wait=new StripQualityWait {Started=Stopwatch.GetTimestamp(),Action=stripQualityAction,Reason=why,Width=width,
                    State=String.Format(CultureInfo.InvariantCulture,
                    "basePx={0}x{1} cacheMiB={2}/{3} pressure={4} targetPage={5} runningPage={6} priorRegion={7} initialView={8} engine={9}",
                    pic==null?0:pic.PixelWidth,pic==null?0:pic.PixelHeight,loader.CacheBytes>>20,loader.CacheBudget>>20,
                    loader.MemoryPressure,pdfZoomTarget==null?"-":AppLog.SafeName(pdfZoomTarget.Path),
                    pdfQualityRunning==null?"-":AppLog.SafeName(pdfQualityRunning.Path),bounds.ToString(CultureInfo.InvariantCulture),
                    visible.ToString(CultureInfo.InvariantCulture),pic==null?"-":pic.Engine)};
                stripQualityWaits[path]=wait;
            }
            wait.View=visible;wait.SharpBounds=movingSample?Rect.Empty:bounds;wait.Paint=stripPaintSerial;
        }

        void RenderStrip(DrawingContext normal, double vw, double vh) {
            stripDrawnPaths.Clear();stripDrawnStamps.Clear();
            stripTextPages.Clear();
            stripRetryTargets.Clear();
            if (stripClosed || !stripMode || files.Length == 0 || vw <= 0 || vh <= 0) return;
            if (stripPlan.Count != files.Length) return;

            double dpi = surface.DeviceScale;
            bool integerZoom=!stripFitWidth && Math.Abs(stripPhysicalZoom-Math.Round(stripPhysicalZoom))<1e-9;
            double verticalDpi=dpi, originY=0.0;
            if(integerZoom) {
                var source=PresentationSource.FromVisual(stripSurface);
                if(source!=null&&source.RootVisual!=null&&source.CompositionTarget!=null) {
                    var transform=source.CompositionTarget.TransformToDevice;
                    var origin=stripSurface.TransformToAncestor(source.RootVisual).Transform(new Point());
                    verticalDpi=transform.M22;
                    originY=transform.Transform(origin).Y;
                }
            }
            // Keep edge pages eligible when snapping moves them by a fraction of a pixel.
            double overscan=integerZoom?1.0/verticalDpi:0.0;
            int first, last;
            if (!stripPlan.VisibleRange(stripScrollY, vh, overscan, out first, out last)) return;

            bool hasRows=stripEntryBase!=null && LongRasterSource.Active(stripEntryBase.Target as Picture);
            if (loader != null) {
                bool aspectChanged = false;
                double oldScroll = stripScrollY;
                for (int i = first; i <= last; i++) {
                    Picture cached = loader.GetBestCached(files[i]);
                    hasRows|=LongRasterSource.Active(cached);
                    if (cached != null && cached.Width > 0 && cached.Height > 0 &&
                        UpdateStripAspect(i,cached,vh)) {
                        double shift = stripScrollY - oldScroll;
                        if (Math.Abs(shift) > 0.01) {
                            stripTargetScrollY = stripPlan.ClampScroll(stripTargetScrollY + shift, vh);
                            oldScroll = stripScrollY;
                        }
                        aspectChanged = true;
                    }
                }
                if (aspectChanged) {
                    if (!stripPlan.VisibleRange(stripScrollY, vh, overscan, out first, out last)) return;
                    hasRows=stripEntryBase!=null && LongRasterSource.Active(stripEntryBase.Target as Picture);
                    for (int i = first; i <= last && !hasRows; i++) {
                        Picture cached = loader.GetBestCached(files[i]);
                        hasRows|=LongRasterSource.Active(cached);
                    }
                }
            }

            bool missingBase=false;
            ++stripPaintSerial;
            if(trackStripPaints)readingMetrics.Monitor.Begin();
            stripPaintSharp=true;
            TrimStripHits(first,last);
            int edge = StripDecodeEdge();
            double drawScroll=integerZoom?SnapStripBoundary(stripScrollY,verticalDpi,0.0):stripScrollY;
            // At an exact page jump, rounding the scroll and the page independently
            // can expose the last pixel of a page outside the requested range.
            if(integerZoom&&stripPdfPageJump&&index>=0&&index<stripPlan.Count&&
                Math.Abs(stripPlan.TopOf(index)-stripScrollY)<1e-7&&
                SnapStripBoundary(stripScrollY-drawScroll,verticalDpi,originY)>0)
                drawScroll+=1.0/verticalDpi;
            if(stripEntryBase!=null&&current!=stripEntryPath)stripEntryBase=null;
            if(hasRows) {
                if(!integerZoom)originY=LongRasterWindow.Origin(stripSurface);
                PlanStripRows(drawScroll,vh,dpi);
            } else longRows.Reset();

            for (int i = first; i <= last; i++) {
                double w=stripPlan.WidthOf(i);
                double itemPan=StripItemPan(files[i],w,vw);
                double x=Math.Round(((vw-w)*0.5+itemPan)*dpi)/dpi;
                double pageTop = stripPlan.TopOf(i) - drawScroll;
                double pageBottom = stripPlan.TopOf(i + 1) - drawScroll;
                double y0=pageTop, y1=pageBottom;
                if(integerZoom) {
                    y0=SnapStripBoundary(pageTop,verticalDpi,originY);
                    y1=SnapStripBoundary(pageBottom,verticalDpi,originY);
                    if(y1<=y0||y1<=0.0||y0>=vh)continue;
                }
                double h = Math.Max(0.000001, y1 - y0);
                Rect rect = new Rect(x, y0, w, h);

                string path = files[i];
                Picture pic = loader != null ? loader.GetBestCached(path) : null;
                if(stripEntryBase!=null&&path==stripEntryPath) {
                    if(pic==null&&Object.ReferenceEquals(surface.Picture,stripEntryBase.Target))pic=surface.Picture;
                    else stripEntryBase=null;
                }
                var frame=rect;
                var transform=StripTransform(path,frame);
                bool transformed=!transform.IsIdentity&&pic!=null&&pic.Bitmap!=null;
                if(transformed) {
                    if((ViewTurns(path)&1)!=0) {
                        rect=new Rect(x+(w-h)/2,y0+(h-w)/2,h,w);
                    }
                }
                // rect is now in the bitmap's orientation. Keep layout and
                // position tied to the original page, changing only its raster.
                if(pic!=null&&!pic.IsPdf&&pic.Rows==null&&loader!=null)
                    pic=loader.PreviewForDisplay(path,pic,rect.Width*dpi,rect.Height*verticalDpi);
                var dc=stripSurface.PageLayer(normal,ClarityMode(pic,settings.ComicClarityStrength>=200?StripCurrentPhysicalZoom():1));
                // Preserve the frame and all page offsets. Expand the image
                // inside that frame and clip before drawing page decorations.
                bool trim=stripFitWidth&&settings.ComicAutoTrim&&pic!=null&&pic.ComicTrim>0&&pic.Bitmap!=null;
                if(trim) {
                    dc.PushClip(new RectangleGeometry(frame));
                    double extra=pic.ComicTrim/(1-2*pic.ComicTrim);
                    rect.Inflate(rect.Width*extra,rect.Height*extra);
                }
                if(transformed)dc.PushTransform(new MatrixTransform(transform));
                var refinement=PdfPageDisplayImage(path,pic,rect.Width);
                Rect visible=Rect.Empty;
                if(path.IndexOf(".pdf"+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)>=0) {
                    Rect clip=Rect.Intersect(frame,new Rect(0,0,vw,vh));
                    if(transformed&&!clip.IsEmpty){var inv=transform;inv.Invert();clip=Rect.Transform(clip,inv);}
                    if(!clip.IsEmpty&&clip.Width>0&&clip.Height>0) {
                        visible=new Rect((clip.X-rect.X)/rect.Width,(clip.Y-rect.Y)/rect.Height,clip.Width/rect.Width,clip.Height/rect.Height);
                        visible.Intersect(new Rect(0,0,1,1));
                        refinement=StripRegionForDisplay(path,pic,rect.Width*dpi,visible,refinement);
                        if(pic==null||pic.Bitmap==null)ObserveStripQuality(path,pic,w*dpi,visible,Rect.Empty);
                    }
                }
                if (pic != null && pic.Bitmap != null) {
                    if (refinement!=null&&refinement.CoversPage) {
                        refinement.Draw(dc,rect);
                    } else if(transformed) {
                        if(pic.Slices==null||pic.Slices.Length==0)dc.DrawImage(pic.IsPdf?pic.Bitmap:photoDisplay.View(pic.Bitmap,pic.SourceProfile),rect);
                        else {
                            double sy=rect.Top;
                            foreach(var part in pic.Slices) {
                                if(part==null)continue;
                                double dh=rect.Height*part.PixelHeight/pic.PixelHeight;
                                var partRect=new Rect(rect.X,sy,rect.Width,dh);
                                // Don't queue color work for offscreen slices of a rotated photo.
                                if(pic.IsPdf||Rect.Transform(partRect,transform).IntersectsWith(new Rect(0,0,vw,vh)))
                                    dc.DrawImage(pic.IsPdf?part:photoDisplay.ViewSlice(part,pic.SourceProfile,stripSurface),partRect);
                                sy+=dh;
                            }
                        }
                    } else if(LongRasterSource.Active(pic) && w*dpi>pic.PixelWidth) {
                        longRows.Draw(dc,pic,rect,-y0/h,(vh-y0)/h,verticalDpi,originY,
                            clip=>LongRasterWindow.Preview(dc,pic,rect,photoDisplay,stripSurface,clip));
                    } else if (pic.Slices != null && pic.Slices.Length > 0) {
                        int totalPxH = pic.PixelHeight;
                        int sliceStep = pic.SliceHeight > 0 ? pic.SliceHeight : TallImagePolicy.MaxSliceHeight;
                        double pageHeight = Math.Max(0.000001, pageBottom - pageTop);
                        int firstSlice, lastSlice;
                        if (TallImagePolicy.ComputeVisibleSliceRange(pic.Slices.Length, sliceStep, totalPxH, y0, h, 0.0, vh, out firstSlice, out lastSlice)) {
                            for (int s = firstSlice; s <= lastSlice; s++) {
                                var slice = pic.Slices[s];
                                if (slice == null) continue;
                                int py0 = s * sliceStep;
                                int py1 = py0 + slice.PixelHeight;
                                // Round each shared edge from its original page coordinate.
                                double sy0 = pageTop + (double)py0 * pageHeight / totalPxH;
                                double sy1 = pageTop + (double)py1 * pageHeight / totalPxH;
                                if(integerZoom) {
                                    sy0=py0==0?y0:SnapStripBoundary(sy0,verticalDpi,originY);
                                    sy1=py1==totalPxH?y1:SnapStripBoundary(sy1,verticalDpi,originY);
                                    if(sy1<=sy0)continue;
                                }
                                dc.DrawImage(pic.IsPdf?slice:photoDisplay.ViewSlice(slice,pic.SourceProfile,stripSurface), new Rect(x, sy0, w, Math.Max(0.000001, sy1 - sy0)));
                            }
                        }
                    } else {
                        dc.DrawImage(pic.IsPdf?pic.Bitmap:photoDisplay.View(pic.Bitmap,pic.SourceProfile), rect);
                    }
                    if(!visible.IsEmpty) {
                        Rect drawn=DrawStripBands(dc,rect,visible,path,pic,rect.Width*dpi,refinement);
                        ObserveStripQuality(path,pic,w*dpi,visible,drawn);
                    } else if(refinement!=null&&!refinement.CoversPage)refinement.Draw(dc,rect);
                    if(pic.PdfHasVisibleText) {
                        stripTextPages[path]=frame;
                        DrawPdfSelection(dc,rect,path,pic);
                    }
                    if(y1>0 && y0<vh && x+w>0 && x<vw){
                        stripDrawnPaths.Add(path);
                        stripDrawnStamps[path]=pic.SourceStamp;
                    }
                    if(waitingForOpeningFrame && y1>0 && y0<vh)waitingForOpeningFrame=false;
                    DrawStripHits(dc,rect,path);
                    if(transformed)dc.Pop();
                    if(trim)dc.Pop();
                } else {
                    dc.DrawRectangle(StripPlaceholderBg, StripPlaceholderPen, rect);
                    string err = loader != null ? loader.PreviewError(path, edge) : "";
                    if(err.Length==0&&y1>0&&y0<vh)missingBase=true;
                    if(err.Length>0&&path==current)waitingForOpeningFrame=false;
                    string label = "#" + (i + 1) + " · " + (err.Length > 0 ? I18n.T("無法載入 · 可重試") : I18n.T("載入中…"));
                    var ft = new FormattedText(label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, StripUiTypeface, 14.0, StripPlaceholderText, dpi);
                    double left=Math.Max(0,x), right=Math.Min(vw,x+w);
                    double top=Math.Max(0,y0), bottom=Math.Min(vh,y1);
                    double tx=left+Math.Max(8.0,(right-left-ft.Width)*0.5);
                    double ty=top+Math.Max(0.0,(bottom-top-ft.Height)*0.5);
                    if (ty + ft.Height > 0 && ty < vh) {
                        if(err.Length>0&&right>left&&bottom>top) {
                            Rect target=new Rect(tx-6.0,ty-4.0,ft.Width+12.0,ft.Height+8.0);
                            target.Intersect(new Rect(left,top,right-left,bottom-top));
                            if(!target.IsEmpty) {
                                stripRetryTargets.Add(i,target);
                                dc.DrawRoundedRectangle(StripPlaceholderBg,StripPlaceholderPen,target,4.0,4.0);
                            }
                        }
                        dc.DrawText(ft, new Point(tx, ty));
                    }
                }

                if (!idleCursorHidden && picked.Contains(path)) {
                    double badgeY = Math.Max(y0 + 10.0, 10.0);
                    if (badgeY + 22.0 <= y1 - 4.0) {
                        Rect badge = new Rect(Math.Max(10.0, x + 10.0), badgeY, 24.0, 22.0);
                        dc.DrawRoundedRectangle(StripPickBadgeBg, null, badge, 4.0, 4.0);
                        var checkText = new FormattedText("✓", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, StripUiTypeface, 13.0, Brushes.White, dpi);
                        dc.DrawText(checkText, new Point(badge.X + (badge.Width - checkText.Width) * 0.5, badge.Y + (badge.Height - checkText.Height) * 0.5));
                    }
                }
            }

            if(stripScaleReplan!=0&&loader.GetBestCached(current)!=null || missingBase&&loader.VisibleWorkPending)
                ScheduleStripCheck();
            else if(stripScaleReplan==0)stripPoll.Stop();
            loader.ReaderPainted();
            if(trackStripPaints)readingMetrics.Monitor.End();
            if(PdfSource.IsEntry(current))readingMetrics.Paint(stripPaintSharp);
            UpdateReadingProgress();
        }
    }
}
