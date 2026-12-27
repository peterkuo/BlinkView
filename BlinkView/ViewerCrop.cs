using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BlinkView {
    sealed partial class Viewer {
        bool cropActive;
        CancellationTokenSource cropRenderJob;
        string cropPath;
        FileStamp cropStamp;
        double cropAspect; // 0 = free, >0 = width/height
        bool cropHasSelection;
        Rect cropRect; // in cropOverlay coordinates
        int cropDragMode; // 0=none, 1=new, 2=move, 3=NW, 4=NE, 5=SW, 6=SE
        Point cropDragStart;
        Rect cropDragOrig;

        Grid cropOverlay;
        Canvas cropCanvas;
        Border cropMaskTop, cropMaskBottom, cropMaskLeft, cropMaskRight, cropFrame, cropSizeBadge, cropActionBar;
        TextBlock cropSizeText, cropRatioTitle, cropHintTitle;
        Button[] cropRatioButtons;
        Button cropSwapButton, cropCopyBtn, cropSaveBtn, cropExtBtn, cropCancelBtn;

        static readonly double[] CropRatioValues = { 0, 16.0 / 9.0, 4.0 / 3.0, 1.0 };
        static readonly string[] CropRatioLabels = { "自由", "16:9", "4:3", "1:1" };

        void InitializeCrop(Grid stage) {
            Closed+=delegate {if(cropRenderJob!=null)cropRenderJob.Cancel();};
            var dimBrush = new SolidColorBrush(Color.FromArgb(145, 0, 0, 0)); dimBrush.Freeze();
            var accent = new SolidColorBrush(Color.FromRgb(126, 208, 255)); accent.Freeze();
            var pillBg = new SolidColorBrush(Color.FromArgb(228, 18, 22, 30)); pillBg.Freeze();
            var pillBorder = new SolidColorBrush(Color.FromArgb(72, 255, 255, 255)); pillBorder.Freeze();

            cropOverlay = new Grid { Visibility = Visibility.Collapsed, Background = Brushes.Transparent, ClipToBounds = true, Cursor = Cursors.Cross };
            cropCanvas = new Canvas { IsHitTestVisible = false };
            cropOverlay.Children.Add(cropCanvas);

            cropMaskTop = new Border { Background = dimBrush };
            cropMaskBottom = new Border { Background = dimBrush };
            cropMaskLeft = new Border { Background = dimBrush };
            cropMaskRight = new Border { Background = dimBrush };
            cropFrame = new Border { BorderBrush = accent, BorderThickness = new Thickness(1.5), Background = Brushes.Transparent, Visibility = Visibility.Collapsed };
            cropCanvas.Children.Add(cropMaskTop);
            cropCanvas.Children.Add(cropMaskBottom);
            cropCanvas.Children.Add(cropMaskLeft);
            cropCanvas.Children.Add(cropMaskRight);
            cropCanvas.Children.Add(cropFrame);

            cropSizeText = new TextBlock { Foreground = Brushes.White, FontSize = 12, FontFamily = new FontFamily("Consolas"), FontWeight = FontWeights.SemiBold };
            cropSizeBadge = new Border { Background = pillBg, BorderBrush = pillBorder, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 3, 8, 3), Child = cropSizeText, Visibility = Visibility.Collapsed };
            cropCanvas.Children.Add(cropSizeBadge);

            // Top ratio bar
            var topBarPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            cropRatioTitle = new TextBlock { Text = I18n.T("截圖比例："), Foreground = new SolidColorBrush(Color.FromRgb(190, 202, 218)), FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 0) };
            topBarPanel.Children.Add(cropRatioTitle);
            cropRatioButtons = new Button[CropRatioValues.Length];
            for (int i = 0; i < CropRatioValues.Length; i++) {
                int idx = i;
                var btn = MakeCropButton(I18n.T(CropRatioLabels[i]), null);
                btn.Margin = new Thickness(2, 0, 2, 0);
                btn.Click += delegate { SetCropAspect(CropRatioValues[idx]); };
                cropRatioButtons[i] = btn;
                topBarPanel.Children.Add(btn);
            }
            cropSwapButton = MakeCropButton(I18n.T("直／橫翻轉"), "16:9 ↔ 9:16 / 4:3 ↔ 3:4");
            cropSwapButton.Margin = new Thickness(6, 0, 4, 0);
            cropSwapButton.Click += delegate { SwapCropAspect(); };
            topBarPanel.Children.Add(cropSwapButton);
            cropHintTitle = new TextBlock { Text = I18n.T("· 拖曳框選，Enter 複製，Ctrl+S 另存，Esc 取消"), Foreground = new SolidColorBrush(Color.FromRgb(150, 165, 185)), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 8, 0) };
            topBarPanel.Children.Add(cropHintTitle);

            var topBar = new Border {
                Background = pillBg, BorderBrush = pillBorder, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(18), Padding = new Thickness(8, 5, 8, 5),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 14, 0, 0), Cursor = Cursors.Arrow, Child = topBarPanel
            };
            cropOverlay.Children.Add(topBar);

            // Floating action bar below selection
            var actPanel = new StackPanel { Orientation = Orientation.Horizontal };
            cropCopyBtn = MakeCropButton(I18n.T("複製到剪貼簿 (Enter)"), null);
            cropCopyBtn.Background = new SolidColorBrush(Color.FromArgb(65, 126, 208, 255));
            cropCopyBtn.Click += delegate { ExecuteCropCopy(); };
            cropSaveBtn = MakeCropButton(I18n.T("另存新檔… (Ctrl+S)"), null);
            cropSaveBtn.Margin = new Thickness(4, 0, 4, 0);
            cropSaveBtn.Click += delegate { ExecuteCropSave(); };
            cropExtBtn = MakeCropButton(I18n.T("交給外部程式 ▾"), null);
            cropExtBtn.Margin = new Thickness(0, 0, 4, 0);
            cropExtBtn.Click += delegate { ShowCropExternalMenu(cropExtBtn); };
            cropCancelBtn = MakeCropButton(I18n.T("取消 (Esc)"), null);
            cropCancelBtn.Click += delegate { EndCropMode(); };
            actPanel.Children.Add(cropCopyBtn);
            actPanel.Children.Add(cropSaveBtn);
            actPanel.Children.Add(cropExtBtn);
            actPanel.Children.Add(cropCancelBtn);

            cropActionBar = new Border {
                Background = pillBg, BorderBrush = pillBorder, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(16), Padding = new Thickness(6, 4, 6, 4),
                Cursor = Cursors.Arrow, Visibility = Visibility.Collapsed, Child = actPanel
            };
            cropOverlay.Children.Add(cropActionBar);
            cropActionBar.HorizontalAlignment = HorizontalAlignment.Left;
            cropActionBar.VerticalAlignment = VerticalAlignment.Top;

            cropOverlay.MouseLeftButtonDown += OnCropMouseDown;
            cropOverlay.MouseMove += OnCropMouseMove;
            cropOverlay.MouseLeftButtonUp += OnCropMouseUp;
            cropOverlay.MouseRightButtonUp += delegate(object s, MouseButtonEventArgs e) { e.Handled = true; EndCropMode(); };
            cropOverlay.SizeChanged += delegate { if (cropActive) UpdateCropVisuals(); };

            stage.Children.Add(cropOverlay);
            Panel.SetZIndex(cropOverlay, 95);
            UpdateCropRatioButtons();
        }

        static Button MakeCropButton(string text, string tip) {
            var hoverBg = new SolidColorBrush(Color.FromArgb(60, 255, 255, 255)); hoverBg.Freeze();
            var tpl = new ControlTemplate(typeof(Button));
            var bd = new FrameworkElementFactory(typeof(Border));
            bd.Name = "bd";
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(12));
            bd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            bd.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            bd.AppendChild(cp);
            tpl.VisualTree = bd;
            var trg = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            trg.Setters.Add(new Setter(Border.BackgroundProperty, hoverBg, "bd"));
            tpl.Triggers.Add(trg);
            return new Button {
                Content = text, ToolTip = tip, Foreground = Brushes.White, Background = Brushes.Transparent,
                BorderThickness = new Thickness(0), Padding = new Thickness(10, 4, 10, 4),
                FontSize = 12.5, Focusable = false, Cursor = Cursors.Hand, Template = tpl
            };
        }

        bool cropReturnToGrid,cropReturnToStrip,cropFlip;
        RecentFolders.ReadingPosition cropAnchor;
        string pendingCrop;
        void BeginCropMode() {
            CancelRawInspection();
            if (fileBusy || restoringWork || benchmarking || cropActive || files.Length==0) return;
            string path=FocusedPicture();
            if(path==null) {if(surface.ShowingHistory)RequirePictureTarget(null);return;}
            cropPath=path;
            cropStamp=DisplayedStamp(path);
            cropReturnToGrid=gridSide>1;
            cropReturnToStrip=stripMode;
            cropAnchor=CaptureStripReadingPosition();
            if(stripMode) ExitStripMode(false,true);
            else if(gridSide>1)OpenGridDetail(TargetGridSlot(),0,0,new Point());
            if(gridSide!=1||stripMode||!PicturePath.Comparer.Equals(path,current))return;
            pendingCrop=path;
            ResumePendingCrop();
        }

        void ResumePendingCrop() {
            if(pendingCrop==null||!PicturePath.Comparer.Equals(pendingCrop,current)||!HasPresentedView||stripMode||gridSide!=1)return;
            if(surface.Picture.Direct!=null && surface.Picture.Region==null) { Detail();return; }
            pendingCrop=null;
            if(cropStamp==null)cropStamp=surface.Picture.SourceStamp;
            cropFlip=surface.FlipHorizontal;
            if (cropFlip) { surface.FlipHorizontal = false; surface.Refresh(); UpdateInfo(); }
            StopSlideshow(); StopSequentialHold(); StopRandomHold(); HideHoverUi(); CloseInspector(); SuspendAnimationForModal();
            CloseDetailView();
            cropActive = true;
            cropHasSelection = false;
            cropDragMode = 0;
            cropRect = Rect.Empty;
            cropOverlay.Visibility = Visibility.Visible;
            if (cropRatioTitle != null) cropRatioTitle.Text = I18n.T("截圖比例：");
            if (cropSwapButton != null) cropSwapButton.Content = I18n.T("直／橫翻轉");
            if (cropHintTitle != null) cropHintTitle.Text = I18n.T("· 拖曳框選，Enter 複製，Ctrl+S 另存，Esc 取消");
            if (cropCopyBtn != null) cropCopyBtn.Content = I18n.T("複製到剪貼簿 (Enter)");
            if (cropSaveBtn != null) cropSaveBtn.Content = I18n.T("另存新檔… (Ctrl+S)");
            if (cropExtBtn != null) cropExtBtn.Content = I18n.T("交給外部程式 ▾");
            if (cropCancelBtn != null) cropCancelBtn.Content = I18n.T("取消 (Esc)");
            UpdateCropRatioButtons();
            UpdateCropVisuals();
            Keyboard.Focus(this);
        }

        void EndCropMode() {
            if (!cropActive) return;
            if(cropRenderJob!=null)cropRenderJob.Cancel();
            cropActive = false;
            cropPath=null;cropStamp=null;
            cropHasSelection = false;
            cropDragMode = 0;
            if (cropOverlay.IsMouseCaptured) cropOverlay.ReleaseMouseCapture();
            cropOverlay.Visibility = Visibility.Collapsed;
            if(cropFlip){surface.FlipHorizontal=true;surface.Refresh();UpdateInfo();}
            bool returnGrid = cropReturnToGrid;
            cropReturnToGrid = false;
            animModalSuspended = false;
            if (returnGrid && gridSide == 1 && returnGridSide > 1) ToggleSingleGrid();
            else if(cropReturnToStrip&&gridSide==1&&!stripMode) {
                cropReturnToStrip=false;
                var anchor=cropAnchor;
                cropAnchor=null;
                if(anchor!=null) {
                    int at=Array.FindIndex(files,p=>PicturePath.Comparer.Equals(p,anchor.Page));
                    if(at>=0){index=at;current=files[at];}else anchor=null;
                }
                StartStripAt(false,anchor);
                SyncStripCurrentIndex(false);
                return;
            } else ResumeAnimationAfterModal();
            SchedulePhotoResize();
            Keyboard.Focus(this);
        }

        void SetCropAspect(double ratio) {
            cropAspect = ratio;
            UpdateCropRatioButtons();
            if (cropHasSelection && cropAspect > 0) {
                Rect bounds = CropImageScreenBounds();
                if (bounds.Width >= 2 && bounds.Height >= 2) {
                    double cx = cropRect.X + cropRect.Width / 2.0, cy = cropRect.Y + cropRect.Height / 2.0;
                    double w = cropRect.Width, h = w / cropAspect;
                    if (h > bounds.Height) { h = bounds.Height; w = h * cropAspect; }
                    if (w > bounds.Width) { w = bounds.Width; h = w / cropAspect; }
                    double x = Math.Max(bounds.Left, Math.Min(bounds.Right - w, cx - w / 2.0));
                    double y = Math.Max(bounds.Top, Math.Min(bounds.Bottom - h, cy - h / 2.0));
                    cropRect = new Rect(x, y, Math.Max(4, w), Math.Max(4, h));
                    UpdateCropVisuals();
                }
            }
        }

        void SwapCropAspect() {
            if (cropAspect <= 0 || Math.Abs(cropAspect - 1.0) < 0.001) return;
            SetCropAspect(1.0 / cropAspect);
        }

        void UpdateCropRatioButtons() {
            if (cropRatioButtons == null) return;
            var activeBg = new SolidColorBrush(Color.FromArgb(85, 126, 208, 255)); activeBg.Freeze();
            for (int i = 0; i < CropRatioValues.Length; i++) {
                double r = CropRatioValues[i];
                bool match = (r == 0 && cropAspect == 0) || (r > 0 && cropAspect > 0 && (Math.Abs(cropAspect - r) < 0.01 || Math.Abs(cropAspect - 1.0 / r) < 0.01));
                cropRatioButtons[i].Background = match ? activeBg : Brushes.Transparent;
                if (r > 0 && Math.Abs(r - 1.0) > 0.01 && match && cropAspect < 1.0)
                    cropRatioButtons[i].Content = i == 1 ? "9:16" : "3:4";
                else
                    cropRatioButtons[i].Content = I18n.T(CropRatioLabels[i]);
            }
            if (cropSwapButton != null) cropSwapButton.IsEnabled = cropAspect > 0 && Math.Abs(cropAspect - 1.0) > 0.001;
        }

        Rect CropImageScreenBounds() {
            var pic = surface.Picture;
            if (pic == null) return Rect.Empty;
            int rot = ((surface.Rotation % 360) + 360) % 360;
            double rotW = rot % 180 == 0 ? pic.Width : pic.Height;
            double rotH = rot % 180 == 0 ? pic.Height : pic.Width;
            double sw = rotW * surface.Zoom, sh = rotH * surface.Zoom;
            double cx = surface.ActualWidth / 2.0 + surface.Pan.X;
            double cy = surface.ActualHeight / 2.0 + surface.Pan.Y;
            Point topLeft = surface.TranslatePoint(new Point(cx - sw / 2.0, cy - sh / 2.0), cropOverlay);
            Rect raw = new Rect(topLeft.X, topLeft.Y, sw, sh);
            Rect view = new Rect(0, 0, Math.Max(0, cropOverlay.ActualWidth), Math.Max(0, cropOverlay.ActualHeight));
            raw.Intersect(view);
            return raw.IsEmpty ? Rect.Empty : raw;
        }

        Rect CropImageFullScreenRect() {
            var pic = surface.Picture;
            if (pic == null) return Rect.Empty;
            int rot = ((surface.Rotation % 360) + 360) % 360;
            double rotW = rot % 180 == 0 ? pic.Width : pic.Height;
            double rotH = rot % 180 == 0 ? pic.Height : pic.Width;
            double sw = rotW * surface.Zoom, sh = rotH * surface.Zoom;
            double cx = surface.ActualWidth / 2.0 + surface.Pan.X;
            double cy = surface.ActualHeight / 2.0 + surface.Pan.Y;
            Point topLeft = surface.TranslatePoint(new Point(cx - sw / 2.0, cy - sh / 2.0), cropOverlay);
            return new Rect(topLeft.X, topLeft.Y, sw, sh);
        }

        int HitTestCrop(Point p) {
            if (!cropHasSelection) return 1;
            const double m = 11;
            bool nearL = Math.Abs(p.X - cropRect.Left) <= m;
            bool nearR = Math.Abs(p.X - cropRect.Right) <= m;
            bool nearT = Math.Abs(p.Y - cropRect.Top) <= m;
            bool nearB = Math.Abs(p.Y - cropRect.Bottom) <= m;
            if (nearL && nearT) return 3;
            if (nearR && nearT) return 4;
            if (nearL && nearB) return 5;
            if (nearR && nearB) return 6;
            if (cropRect.Contains(p)) return 2;
            return 1;
        }

        void OnCropMouseDown(object sender, MouseButtonEventArgs e) {
            if (!cropActive) return;
            Point p = e.GetPosition(cropOverlay);
            if (e.ClickCount == 2 && cropHasSelection && cropRect.Contains(p)) {
                e.Handled = true;
                ExecuteCropCopy();
                return;
            }
            Rect bounds = CropImageScreenBounds();
            if (bounds.IsEmpty) return;
            cropDragMode = HitTestCrop(p);
            if (cropDragMode == 1) {
                p = ClampPoint(p, bounds);
                cropDragStart = p;
                cropRect = new Rect(p, p);
                cropHasSelection = false;
            } else {
                cropDragStart = p;
                cropDragOrig = cropRect;
            }
            cropOverlay.CaptureMouse();
            e.Handled = true;
        }

        void OnCropMouseMove(object sender, MouseEventArgs e) {
            if (!cropActive) return;
            Point p = e.GetPosition(cropOverlay);
            if (cropDragMode == 0) {
                int hit = HitTestCrop(p);
                cropOverlay.Cursor = hit == 2 ? Cursors.SizeAll : (hit == 3 || hit == 6) ? Cursors.SizeNWSE : (hit == 4 || hit == 5) ? Cursors.SizeNESW : Cursors.Cross;
                return;
            }
            Rect bounds = CropImageScreenBounds();
            if (bounds.IsEmpty) return;
            if (cropDragMode == 2) {
                double dx = p.X - cropDragStart.X, dy = p.Y - cropDragStart.Y;
                double x = Math.Max(bounds.Left, Math.Min(bounds.Right - cropDragOrig.Width, cropDragOrig.X + dx));
                double y = Math.Max(bounds.Top, Math.Min(bounds.Bottom - cropDragOrig.Height, cropDragOrig.Y + dy));
                cropRect = new Rect(x, y, cropDragOrig.Width, cropDragOrig.Height);
            } else {
                Point anchor = cropDragMode == 1 ? cropDragStart
                    : cropDragMode == 3 ? cropDragOrig.BottomRight
                    : cropDragMode == 4 ? cropDragOrig.BottomLeft
                    : cropDragMode == 5 ? cropDragOrig.TopRight
                    : cropDragOrig.TopLeft;
                Point cur = ClampPoint(p, bounds);
                cropRect = BuildConstrainedRect(anchor, cur, bounds, cropAspect);
                if (cropRect.Width >= 4 && cropRect.Height >= 4) cropHasSelection = true;
            }
            UpdateCropVisuals();
        }

        void OnCropMouseUp(object sender, MouseButtonEventArgs e) {
            if (!cropActive || cropDragMode == 0) return;
            cropDragMode = 0;
            if (cropOverlay.IsMouseCaptured) cropOverlay.ReleaseMouseCapture();
            if (cropRect.Width < 4 || cropRect.Height < 4) { cropHasSelection = false; cropRect = Rect.Empty; }
            UpdateCropVisuals();
            e.Handled = true;
        }

        static Point ClampPoint(Point p, Rect r) {
            return new Point(Math.Max(r.Left, Math.Min(r.Right, p.X)), Math.Max(r.Top, Math.Min(r.Bottom, p.Y)));
        }

        static Rect BuildConstrainedRect(Point anchor, Point cur, Rect bounds, double aspect) {
            double dx = cur.X - anchor.X, dy = cur.Y - anchor.Y;
            if (aspect <= 0) {
                double x = Math.Min(anchor.X, cur.X), y = Math.Min(anchor.Y, cur.Y);
                return new Rect(x, y, Math.Abs(dx), Math.Abs(dy));
            }
            int sx = dx >= 0 ? 1 : -1, sy = dy >= 0 ? 1 : -1;
            double maxW = sx > 0 ? bounds.Right - anchor.X : anchor.X - bounds.Left;
            double maxH = sy > 0 ? bounds.Bottom - anchor.Y : anchor.Y - bounds.Top;
            double w = Math.Abs(dx), h = Math.Abs(dy);
            if (w / aspect > h) h = w / aspect; else w = h * aspect;
            if (w > maxW) { w = maxW; h = w / aspect; }
            if (h > maxH) { h = maxH; w = h * aspect; }
            double left = sx > 0 ? anchor.X : anchor.X - w;
            double top = sy > 0 ? anchor.Y : anchor.Y - h;
            return new Rect(left, top, Math.Max(0, w), Math.Max(0, h));
        }

        void UpdateCropVisuals() {
            double W = cropOverlay.ActualWidth, H = cropOverlay.ActualHeight;
            if (W <= 0 || H <= 0) return;
            if (!cropHasSelection || cropRect.IsEmpty) {
                SetBox(cropMaskTop, 0, 0, W, H);
                cropMaskBottom.Visibility = cropMaskLeft.Visibility = cropMaskRight.Visibility = Visibility.Collapsed;
                cropFrame.Visibility = cropSizeBadge.Visibility = cropActionBar.Visibility = Visibility.Collapsed;
                return;
            }
            cropMaskTop.Visibility = cropMaskBottom.Visibility = cropMaskLeft.Visibility = cropMaskRight.Visibility = Visibility.Visible;
            SetBox(cropMaskTop, 0, 0, W, Math.Max(0, cropRect.Top));
            SetBox(cropMaskBottom, 0, cropRect.Bottom, W, Math.Max(0, H - cropRect.Bottom));
            SetBox(cropMaskLeft, 0, cropRect.Top, Math.Max(0, cropRect.Left), cropRect.Height);
            SetBox(cropMaskRight, cropRect.Right, cropRect.Top, Math.Max(0, W - cropRect.Right), cropRect.Height);

            cropFrame.Visibility = Visibility.Visible;
            SetBox(cropFrame, cropRect.Left, cropRect.Top, cropRect.Width, cropRect.Height);

            Int32Rect px = ComputeCropPixelRect();
            cropSizeText.Text = px.Width + " × " + px.Height;
            cropSizeBadge.Visibility = Visibility.Visible;
            double badgeY = cropRect.Top >= 32 ? cropRect.Top - 28 : cropRect.Top + 6;
            Canvas.SetLeft(cropSizeBadge, Math.Max(6, Math.Min(W - 110, cropRect.Left)));
            Canvas.SetTop(cropSizeBadge, badgeY);

            cropActionBar.Visibility = cropDragMode == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (cropDragMode == 0) {
                cropActionBar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                double aw = cropActionBar.DesiredSize.Width, ah = cropActionBar.DesiredSize.Height;
                double ax = Math.Max(8, Math.Min(W - aw - 8, cropRect.Left + (cropRect.Width - aw) / 2.0));
                double ay = cropRect.Bottom + 10 + ah <= H ? cropRect.Bottom + 10 : Math.Max(56, cropRect.Top - ah - 10);
                cropActionBar.Margin = new Thickness(ax, ay, 0, 0);
            }
        }

        static void SetBox(FrameworkElement el, double x, double y, double w, double h) {
            Canvas.SetLeft(el, x); Canvas.SetTop(el, y);
            el.Width = Math.Max(0, w); el.Height = Math.Max(0, h);
        }

        Picture CropPicture(out bool photo) {
            var shown=surface.Picture;
            photo=shown!=null && !shown.IsPdf && !shown.RawPreview && !ShowingDevelopedRaw &&
                !RawPreviewDecoder.IsRawExtension(Path.GetExtension(current));
            if(shown==null || ShowingDevelopedRaw || shown.Region!=null || current==null)return shown;
            var cached=loader.GetExactPreview(current,0);
            if(cached==null || cached.Bitmap==null || !FileStamp.Same(shown.SourceStamp,cached.SourceStamp))return shown;
            if(photo && (cached.Width!=shown.Width || cached.Height!=shown.Height ||
                cached.Orientation!=shown.Orientation || !FullCropPixels(cached)))return shown;
            return cached;
        }

        static bool FullCropPixels(Picture p) {
            return p.Bitmap!=null && p.PixelWidth==p.Width && p.PixelHeight==p.Height &&
                (p.Metrics==null || !p.Metrics.UsedEmbeddedThumbnail);
        }

        bool TryCropPixelSize(out int outW,out int outH) {
            bool photo;
            var pic=CropPicture(out photo);
            outW=outH=0;
            if (pic == null || (pic.Bitmap == null && pic.Region==null)) return false;
            int rot = ((surface.Rotation % 360) + 360) % 360;
            bool original=photo||pic.PdfDirectOriginal||pic.Region!=null;
            int width=original?pic.Width:pic.PixelWidth;
            int height=original?pic.Height:pic.PixelHeight;
            outW = rot % 180 == 0 ? width : height;
            outH = rot % 180 == 0 ? height : width;
            return outW>0&&outH>0;
        }

#if BLINKVIEW_PMV2
        Rect CaptureDpiCrop() {
            if(!cropActive)return Rect.Empty;
            // A drag anchor belongs to the old overlay coordinates.
            cropDragMode=0;
            if(cropOverlay.IsMouseCaptured)cropOverlay.ReleaseMouseCapture();
            int w,h;
            if(!cropHasSelection||cropRect.IsEmpty||!TryCropPixelSize(out w,out h))return Rect.Empty;
            Int32Rect px=ComputeCropPixelRect();
            return new Rect((double)px.X/w,(double)px.Y/h,(double)px.Width/w,(double)px.Height/h);
        }

        void RestoreDpiCrop(Rect selection) {
            if(!cropActive||!cropHasSelection||selection.IsEmpty)return;
            Rect image=CropImageFullScreenRect();
            if(image.IsEmpty||image.Width<1||image.Height<1)return;
            // Preserve the selected source pixels, even if an edge is now off screen.
            cropRect=new Rect(image.Left+selection.Left*image.Width,image.Top+selection.Top*image.Height,
                selection.Width*image.Width,selection.Height*image.Height);
            UpdateCropVisuals();
        }
#endif

        Int32Rect ComputeCropPixelRect() {
            int outW,outH;
            if(!TryCropPixelSize(out outW,out outH))return Int32Rect.Empty;
            Rect full = CropImageFullScreenRect();
            if (full.Width < 1 || full.Height < 1) return new Int32Rect(0, 0, outW, outH);
            Rect target = cropHasSelection && !cropRect.IsEmpty ? cropRect : CropImageScreenBounds();
            if (target.IsEmpty) return new Int32Rect(0, 0, outW, outH);
            double u0 = (target.Left - full.Left) / full.Width;
            double v0 = (target.Top - full.Top) / full.Height;
            double u1 = (target.Right - full.Left) / full.Width;
            double v1 = (target.Bottom - full.Top) / full.Height;
            int x = Math.Max(0, Math.Min(outW - 1, (int)Math.Round(u0 * outW)));
            int y = Math.Max(0, Math.Min(outH - 1, (int)Math.Round(v0 * outH)));
            int r = Math.Max(x + 1, Math.Min(outW, (int)Math.Round(u1 * outW)));
            int b = Math.Max(y + 1, Math.Min(outH, (int)Math.Round(v1 * outH)));
            return new Int32Rect(x, y, r - x, b - y);
        }

        async Task<BitmapSource> BuildCroppedBitmap() {
            bool photo;
            var pic=CropPicture(out photo);
            if (pic == null || (pic.Bitmap == null && pic.Region==null)) return null;
            if(!PicturePath.Comparer.Equals(cropPath,current) || !FileStamp.Same(cropStamp,pic.SourceStamp))
                throw new IOException(I18n.T("檔案已變更或無法核對，已略過。"));
            int rot = ((surface.Rotation % 360) + 360) % 360;
            Int32Rect rect = ComputeCropPixelRect();
            if (rect.Width <= 0 || rect.Height <= 0) return null;
            if(photo || pic.Region!=null || pic.PdfDirectOriginal&&(pic.PixelWidth!=pic.Width||pic.PixelHeight!=pic.Height)) {
                string path=current;
                var owner=loader;
                var theme=pic.PdfDirectOriginal?PdfSource.ThemeForPage(!pic.PdfNativeImagePage):null;
                if((photo||pic.Region!=null) && (long)rect.Width*rect.Height>TallImagePolicy.MaxFullPixels)
                    throw new InvalidOperationException(I18n.T("無法取得原尺寸圖片。"));
                var job=new CancellationTokenSource();
                cropRenderJob=job;
                try {
                    var source=await Task.Run(()=>{
                        if(photo)return RenderPhotoCrop(owner,path,pic,rect,rot,job.Token);
                        using(var guard=ExportBatch.GuardSource(path,pic.SourceStamp))
                            return RenderOriginalCrop(path,pic,rect,rot,theme,job.Token);
                    },job.Token);
                    job.Token.ThrowIfCancellationRequested();
                    if(!cropActive || !HasPresentedView || owner!=loader || !PicturePath.Comparer.Equals(path,current) ||
                        !FileStamp.Same(pic.SourceStamp,surface.Picture.SourceStamp) ||
                        rot!=((surface.Rotation%360)+360)%360 || rect!=ComputeCropPixelRect())
                        throw new OperationCanceledException();
                    return source;
                } catch {
                    job.Token.ThrowIfCancellationRequested();
                    throw;
                } finally {cropRenderJob=null;job.Dispose();}
            }
            if (rot == 0 && pic.Slices != null && pic.Slices.Length > 0) {
                return pic.CropRegion(rect);
            }
            BitmapSource src = pic.ComposeFullBitmap();
            if (rot != 0) src = new TransformedBitmap(src, new RotateTransform(rot));
            var cropped = new CroppedBitmap(src, rect);
            cropped.Freeze();
            return cropped;
        }

        static Int32Rect CropSourceRect(Int32Rect rect,int width,int height,int rotation) {
            Int32Rect region=rect;
            if(rotation==90)region=new Int32Rect(rect.Y,height-rect.X-rect.Width,rect.Height,rect.Width);
            else if(rotation==180)region=new Int32Rect(width-rect.X-rect.Width,height-rect.Y-rect.Height,rect.Width,rect.Height);
            else if(rotation==270)region=new Int32Rect(width-rect.Y-rect.Height,rect.X,rect.Height,rect.Width);
            return region;
        }

        static BitmapSource RenderPhotoRegion(Loader owner,string path,Picture pic,Int32Rect rect,int rotation,CancellationToken token) {
            long bytes=(long)rect.Width*rect.Height*4;
            if(!owner.ChargeAuxiliaryPixels(bytes))throw new IOException(I18n.T("無法取得原尺寸圖片。"));
            try {
                var part=RenderOriginalCrop(path,pic,rect,rotation,null,token);
                return PhotoDisplay.Convert(part,pic.SourceProfile,null);
            } finally {owner.ChargeAuxiliaryPixels(-bytes);}
        }

        static BitmapSource RenderPhotoCrop(Loader owner,string path,Picture pic,Int32Rect rect,int rotation,CancellationToken token) {
            using(var scope=new ArchiveScope(true,token))
            using(var guard=ExportBatch.GuardSource(path,pic.SourceStamp)) {
                token.ThrowIfCancellationRequested();
                if(pic.Region!=null)return RenderPhotoRegion(owner,path,pic,rect,rotation,token);
                var full=pic;
                long charge=0;
                if(!FullCropPixels(pic)) {
                    long pixels=(long)pic.Width*pic.Height;
                    if(pixels>TallImagePolicy.MaxFullPixels || !owner.ChargeAuxiliaryPixels(pixels*4)) {
                        // A small selection may still fit. Probe a private descriptor, never mutate the displayed preview.
                        var probe=new Picture {Bitmap=pic.Bitmap,Width=pic.Width,Height=pic.Height,Orientation=pic.Orientation,
                            SourceStamp=pic.SourceStamp,SourceProfile=pic.SourceProfile,Metrics=pic.Metrics};
                        LongRasterSource.PrepareRegion(path,probe);
                        token.ThrowIfCancellationRequested();
                        if(probe.Region!=null)return RenderPhotoRegion(owner,path,probe,rect,rotation,token);
                        throw new IOException(I18n.T("無法取得原尺寸圖片。"));
                    }
                    charge=pixels*4;
                }
                try {
                    if(charge!=0) {
                        try {full=Decoder.Read(path,0);}
                        finally {GpuJpeg.ReleaseThread();FastImageDecoder.ReleaseThread();HeicFastDecoder.ReleaseThread();}
                        token.ThrowIfCancellationRequested();
                        int angle=JpegDirectionWriter.RotationBetween(full.Orientation,pic.Orientation);
                        if(!FullCropPixels(full) || (angle%180==0?full.Width:full.Height)!=pic.Width ||
                            (angle%180==0?full.Height:full.Width)!=pic.Height ||
                            (angle==0 && full.Orientation!=pic.Orientation))
                            throw new IOException(I18n.T("無法取得原尺寸圖片。"));
                        rotation=(rotation+angle)%360;
                    }
                    // Crop the source-space samples before rotation, including across slice boundaries.
                    var region=CropSourceRect(rect,full.Width,full.Height,rotation);
                    BitmapSource image=full.CropRegion(region);
                    if(rotation!=0)image=new TransformedBitmap(image,new RotateTransform(rotation));
                    if(!image.IsFrozen)image.Freeze();
                    token.ThrowIfCancellationRequested();
                    // A WPF CroppedBitmap otherwise retains the temporary full decode after its budget is returned.
                    if(charge!=0 && full.Slices==null && (region.Width!=full.Width || region.Height!=full.Height)) {
                        int stride=checked((rect.Width*image.Format.BitsPerPixel+7)/8);
                        byte[] data=new byte[checked(stride*rect.Height)];
                        image.CopyPixels(data,stride,0);
                        image=BitmapSource.Create(rect.Width,rect.Height,96,96,image.Format,image.Palette,data,stride);
                        image.Freeze();
                    }
                    return image;
                } finally {if(charge!=0)owner.ChargeAuxiliaryPixels(-charge);}
            }
        }

        static BitmapSource RenderOriginalCrop(string path,Picture picture,Int32Rect rect,int rotation,Action<byte[]> theme,CancellationToken token) {
            int width=picture.Width,height=picture.Height;
            Int32Rect region=CropSourceRect(rect,width,height,rotation);
            BitmapSource image;
            if(picture.Region!=null) {
                // Read original samples, never the scaled or monitor-corrected view.
                using(var reader=new LongRasterReader())image=reader.Read(picture.Region,region,null);
            } else image=PdfTraditional.RenderOriginalRegion(path,width,height,region,theme,token);
            if(image==null) {
                using(new ArchiveScope(false,token)) {
                    int actualWidth,actualHeight;
                    var full=PdfSource.RenderTrack2Bitmap(path,0,out actualWidth,out actualHeight,width);
                    int x=(int)((long)region.X*actualWidth/width),y=(int)((long)region.Y*actualHeight/height);
                    int right=Math.Max(x+1,(int)((long)(region.X+region.Width)*actualWidth/width));
                    int bottom=Math.Max(y+1,(int)((long)(region.Y+region.Height)*actualHeight/height));
                    image=new CroppedBitmap(full,new Int32Rect(x,y,right-x,bottom-y));
                }
            }
            token.ThrowIfCancellationRequested();
            if(rotation!=0)image=new TransformedBitmap(image,new RotateTransform(rotation));
            if(!image.IsFrozen)image.Freeze();
            return image;
        }

        async void ExecuteCropCopy() {
            try {
                await CopyCropAsync(ClipboardPictureData.Sequence,Clipboard.SetImage);
            } catch (OperationCanceledException) { } catch (Exception ex) {
                Notice(I18n.T("複製截圖失敗：") + ex.Message);
            }
        }

        async Task CopyCropAsync(Func<uint> sequence,Action<BitmapSource> publish) {
            if(cropRenderJob!=null)return;
            uint expected=sequence();
            CancelClipboardImage();
            int ticket=++inspectorCopyVersion;
            var job=new CancellationTokenSource();
            clipboardImageJob=job;
            try {
                var bmp = await BuildCroppedBitmap();
                if(!IsLoaded || ticket!=inspectorCopyVersion || job.IsCancellationRequested)return;
                if (bmp == null) { EndCropMode(); return; }
                using(var guard=ExportBatch.GuardSource(cropPath,cropStamp)) {
                    ClipboardPictureData.CheckSequence(expected,sequence(),job.Token);
                    publish(bmp);
                }
                EndCropMode();
                Notice(I18n.F("已複製截圖到剪貼簿（{0} × {1}）。", bmp.PixelWidth, bmp.PixelHeight));
            } finally {
                if(ReferenceEquals(clipboardImageJob,job))clipboardImageJob=null;
                job.Dispose();
            }
        }

        string SaveCroppedToDisk(BitmapSource bmp, string dialogTitle) {
            string baseName = current != null ? Path.GetFileNameWithoutExtension(ArchiveSource.Label(current)) : "BlinkView";
            var dlg = new Microsoft.Win32.SaveFileDialog {
                Title = dialogTitle,
                Filter = I18n.T("PNG 圖片 (*.png)|*.png|JPEG 圖片 (*.jpg)|*.jpg"),
                FileName = baseName + "_crop.png",
                OverwritePrompt = true
            };
            if (current != null && !ArchiveSource.IsEntry(current)) {
                string dir = Path.GetDirectoryName(current);
                if (!String.IsNullOrEmpty(dir) && Directory.Exists(dir)) dlg.InitialDirectory = dir;
            }
            string source=current;
            var stamp=cropStamp;
            FileStamp replace;
            if(!ChooseImageCopyPath(dlg,source,false,out replace))return null;
            if(!cropActive || !HasPresentedView || !PicturePath.Comparer.Equals(source,current) ||
                !FileStamp.Same(stamp,surface.Picture.SourceStamp))
                throw new IOException(I18n.T("檔案已變更或無法核對，已略過。"));
            string destination=dlg.FileName;
            using(var guard=ExportBatch.GuardSource(source,stamp))
                WriteImageCopy(source,destination,replace,false,s=>EncodeImageCopy(bmp,destination,s),CancellationToken.None);
            return destination;
        }

        async void ExecuteCropSave() {
            if(cropRenderJob!=null)return;
            try {
                var bmp = await BuildCroppedBitmap();
                if (bmp == null) { EndCropMode(); return; }
                string saved = SaveCroppedToDisk(bmp, I18n.T("另存截圖"));
                if (saved == null) return;
                EndCropMode();
                Notice(I18n.F("已儲存截圖：{0}（{1} × {2}）。", Path.GetFileName(saved), bmp.PixelWidth, bmp.PixelHeight));
            } catch (OperationCanceledException) { } catch (Exception ex) {
                Notice(I18n.T("儲存截圖失敗：") + ex.Message);
            }
        }

        void ShowCropExternalMenu(Button anchorButton) {
            var programs = ExternalPrograms();
            var menu = new ContextMenu { PlacementTarget = anchorButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom, FlowDirection = UiFlowDirection };
            for (int i = 0; i < programs.Length; i++) {
                var entry = programs[i];
                var item = new MenuItem { Header = I18n.F("另存後以 {0} 開啟…", entry.Name), IsEnabled = !settings.ReadOnlyReview };
                item.Click += delegate { ExecuteCropExternal(entry); };
                menu.Items.Add(item);
            }
            if (programs.Length > 0) menu.Items.Add(new Separator());
            var manage = new MenuItem { Header = I18n.T(programs.Length == 0 ? "新增外部程式…" : "管理外部程式…") };
            manage.Click += delegate { EndCropMode(); Preferences(4); };
            menu.Items.Add(manage);
            menu.IsOpen = true;
        }

        async void ExecuteCropExternal(ExternalProgram program) {
            if(cropRenderJob!=null)return;
            if (!CanModifyFiles()) return;
            string arguments = program.AskArguments ? AskExternalArguments(program) : program.Arguments;
            if (arguments == null) return;
            try {
                var bmp = await BuildCroppedBitmap();
                if (bmp == null) { EndCropMode(); return; }
                string saved = SaveCroppedToDisk(bmp, I18n.F("另存截圖並以 {0} 開啟", program.Name));
                if (saved == null) return;
                if (!String.Equals(Path.GetExtension(program.Executable), ".exe", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(I18n.T("僅支援 .exe 外部程式。"));
                var info = new System.Diagnostics.ProcessStartInfo(program.Executable, ExternalCommandLine.Build(arguments, saved)) {
                    UseShellExecute = false,
                    WorkingDirectory = Path.GetDirectoryName(program.Executable)
                };
                var proc = System.Diagnostics.Process.Start(info);
                if (proc != null) { proc.Exited += delegate { proc.Dispose(); }; proc.EnableRaisingEvents = true; }
                EndCropMode();
                Notice(I18n.F("已儲存截圖並交給 {0}。", program.Name));
            } catch (OperationCanceledException) { } catch (Exception ex) {
                Notice(I18n.T("無法交給外部程式：") + ex.Message);
            }
        }

        bool HandleCropKey(KeyEventArgs e) {
            if(!cropActive&&pendingCrop!=null&&e.Key==Key.Escape){pendingCrop=null;e.Handled=true;return true;}
            if (!cropActive) return false;
            e.Handled = true;
            if (e.IsRepeat) return true;
            if (e.Key == Key.Escape) { EndCropMode(); return true; }
            if (e.Key == Key.Enter || (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control)) { ExecuteCropCopy(); return true; }
            if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control) { ExecuteCropSave(); return true; }
            if (Keyboard.Modifiers == ModifierKeys.None) {
                if (e.Key == Key.D1 || e.Key == Key.NumPad1) SetCropAspect(CropRatioValues[0]);
                else if (e.Key == Key.D2 || e.Key == Key.NumPad2) SetCropAspect(CropRatioValues[1]);
                else if (e.Key == Key.D3 || e.Key == Key.NumPad3) SetCropAspect(CropRatioValues[2]);
                else if (e.Key == Key.D4 || e.Key == Key.NumPad4) SetCropAspect(CropRatioValues[3]);
                else if (e.Key == Key.R || e.Key == Key.Tab) SwapCropAspect();
            }
            return true;
        }
    }
}
