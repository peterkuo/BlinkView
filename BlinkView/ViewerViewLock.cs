using System;
using System.Windows;
using System.Windows.Controls;

namespace BlinkView {
    sealed partial class Viewer {
        const string ViewLockLabel="鎖定縮放與位置";
        readonly MenuItem viewLockOption=new MenuItem {IsCheckable=true,IsEnabled=false};
        LockedViewport viewLock;
        bool fitAfterUnlock;
        readonly DocumentPageZoom pdfPageZoom=new DocumentPageZoom();
        bool HasPresentedView {get{return surface.Picture!=null&&!awaitingPicture&&
            PicturePath.Comparer.Equals(current,presentedPath);}}
        bool CanToggleViewLock {get{return !stripMode&&!fileBusy&&!restoringWork&&!benchmarking&&
            (viewLock!=null||files.Length>0);}}

        void InitializeViewLock() {
            var bar=new DockPanel {Background=SystemColors.MenuBrush};
            InitializeViewOptions(bar);
            InitializePdfTraditional();
            bar.Children.Add(mainMenu);
            top.Child=bar;
            surface.ViewAdjusted=()=>{pdfSearchRevealPath=null;RememberLockedView();MatchPhotoPixels();};
            surface.SizeChanged+=delegate {
                var view=gridSide>1?GridViewport:viewLock;
                if(view!=null&&!view.Fit&&HasPresentedView) {
                    if(gridSide>1)ApplyCellViewport(PageSlot(index),surface,view);
                    else ApplyViewport(surface,view);
                }
                else RefitLongImageOnResize();
            };
        }

        void UpdateViewLockControl() {
            viewLockOption.IsChecked=viewLock!=null;
            viewLockOption.IsEnabled=CanToggleViewLock;
        }

        void ToggleViewLock() {
            if(CanToggleViewLock) {
                if(viewLock==null) {
                    if(gridSide==1&&!HasPresentedView) return;
                    viewLock=gridSide>1?gridView??LockedViewport.FitWindow:CaptureViewport(surface);
                    ClearUnlockedGridView();
                    fitAfterUnlock=false;
                    Notice(I18n.T("已鎖定縮放與位置（按 L 解除）"));
                } else {
                    if(gridSide>1&&!viewLock.Fit)SetUnlockedGridView(viewLock);
                    fitAfterUnlock=gridSide==1;
                    viewLock=null;
                    rawWindow.Clear();
                    Notice(I18n.T("已解除縮放與位置鎖定"));
                }
            }
            UpdateViewLockControl();
            UpdateInfo();
        }

        void ResetViewLock() {
            rawWindow.Clear();
            viewLock=null;
            fitAfterUnlock=false;
            ClearGridViewport();
            UpdateViewLockControl();
        }

        void SetFitView(bool fill) {
            rawWindow.Clear();
            CancelRawInspection();
            if(stripMode) { StripResetWidth(); return; }
            if(gridSide>1) {
                if(fill||files.Length==0||fileBusy||restoringWork||benchmarking)return;
                ClearGridViewport();
                if(viewLock!=null)viewLock=LockedViewport.FitWindow;
                ApplyGridViewToPage();
                UpdateStatus();
                return;
            }
            if(SinglePhotoView && (!awaitingPicture || pendingZoomPage==playbackPageVersion))
                photoTimings.Begin(playbackPageVersion,System.Diagnostics.Stopwatch.GetTimestamp());
            if(awaitingPicture) {
                if(SinglePhotoView && pendingZoomPage==playbackPageVersion) {
                    pendingZoomPage=-1;
                    if(loadingDetail && detailPath==current) {
                        loader.EndPhotoZoom();detailPath=null;Request(false);
                    }
                }
                return;
            }
            CancelLeftHoldPending();
            bool heldLoupe=singleLoupeActive||leftLoupeActive;
            singleLoupeActive=leftLoupeActive=false;
            if(heldLoupe) {
                surface.Cursor=null;
                if(System.Windows.Input.Mouse.Captured==surface)System.Windows.Input.Mouse.Capture(null);
            }
            pdfPageZoom.Clear();
            longImageScrollActive=false;
            pendingLongImageAutoScroll=false;
            longImageEdgeBuffer.Reset();
            surface.Fit(fill);
            if(!fill && loadingDetail && surface.Picture!=null && surface.Picture.FitRaster && detailPath==current) {
                loader.EndPhotoZoom();detailPath=null;Request(false);
            }
            SchedulePhotoResize();
            RememberLockedView();
        }

        void RememberLockedView() {
            if(viewLock!=null&&gridSide==1&&HasPresentedView)viewLock=CaptureViewport(surface);
        }

        static string PdfDocumentOf(string path) {
            if(String.IsNullOrEmpty(path)) return null;
            string document,entry;
            return PdfSource.Split(path,out document,out entry)?document:null;
        }

        void RememberPdfZoomForNavigation(string nextPath) {
            if(gridSide!=1 || viewLock!=null || restoringBrowse || pendingView!=null) {pdfPageZoom.Clear();return;}
            bool temporary=singleLoupeActive||leftLoupeActive;
            bool manual=!surface.FitMode||(surface.FillMode&&surface.RetainFitPlacement);
            double? scale=HasPresentedView&&manual&&!longImageScrollActive&&!temporary?
                (double?)(surface.Zoom*surface.DeviceScale):null;
            if(scale.HasValue&&HorizontalDocument()!=null)RememberPdfPan(SingleReadingWidth(),surface.ActualWidth,surface.Pan.X);
            pdfPageZoom.Navigate(PdfDocumentOf(current),PdfDocumentOf(nextPath),scale,pdfScrollCrossing<0);
        }

        string pdfInitialReadingDocument;
        bool ApplyInitialPdfReadingZoom() {
            if(gridSide!=1||viewLock!=null||surface.Picture==null||!surface.Picture.PdfTextReadingPage||
                restoringBrowse||pendingView!=null)return false;
            string document=PdfDocumentOf(current);
            if(document==null||String.Equals(document,pdfInitialReadingDocument,StringComparison.OrdinalIgnoreCase))return false;
            pdfInitialReadingDocument=document;
            int width=settings.PdfPageRenderWidth>0?settings.PdfPageRenderWidth:PdfSource.DefaultTextPageWidth;
            ApplyPdfPageZoom(width/(double)surface.Picture.Width);
            return true;
        }

        bool ApplyPendingPdfZoom() {
            bool fromBottom=pdfPageZoom.FromBottom;
            double? scale=pdfPageZoom.Take(PdfDocumentOf(current));
            if(!scale.HasValue || gridSide!=1 || viewLock!=null || surface.Picture==null) return false;
            ApplyPdfPageZoomAtEdge(scale.Value,fromBottom);
            return true;
        }

        void ApplyPdfPageZoom(double physicalScale) {
            ApplyPdfPageZoomAtEdge(physicalScale,false);
        }

        void ApplyPdfPageZoomAtEdge(double physicalScale,bool fromBottom) {
            surface.FitMode=surface.FillMode=false;
            surface.Zoom=physicalScale/surface.DeviceScale;
            double top=surface.Picture.PdfTextReadingPage||pdfScrollDirection!=0?
                Math.Max(0.0,(SingleReadingHeight()-surface.ActualHeight)*0.5):0.0;
            surface.Pan=new Vector(HorizontalDocument()==null?0:PdfPan(SingleReadingWidth(),surface.ActualWidth),fromBottom?-top:top);
            surface.Refresh();
        }

        static Size OrientedImageSize(ImageSurface image) {
            var picture=image.Picture;
            return image.Rotation%180==0?new Size(picture.Width,picture.Height):new Size(picture.Height,picture.Width);
        }

        static int DisplayOrientation(ImageSurface image) {
            return JpegDirectionWriter.RotatedOrientation(image.Picture.Orientation,image.Rotation/90);
        }

        static LockedViewport CaptureViewport(ImageSurface image) {
            var size=OrientedImageSize(image);
            return new LockedViewport(image.FitMode,image.FillMode,image.Zoom,image.DeviceScale,
                (int)size.Width,(int)size.Height,image.Pan.X,image.Pan.Y,image.ActualWidth,image.ActualHeight,DisplayOrientation(image));
        }

        static void ApplyViewport(ImageSurface image,LockedViewport view,bool moving=false) {
            if(view==null||view.Fit) {
                image.Fit(view!=null&&view.Fill,moving);
                return;
            }
            if(image.Picture==null)return;
            image.FitMode=false;
            image.FillMode=false;
            double deviceScale=image.DeviceScale;
            image.Zoom=view.PhysicalZoom/deviceScale;
            var size=OrientedImageSize(image);
            double x,y;
            view.ResolvePan((int)size.Width,(int)size.Height,DisplayOrientation(image),
                image.ActualWidth,image.ActualHeight,deviceScale,out x,out y);
            image.Pan=new Vector(x,y);
            image.Refresh(moving);
        }
    }
}
