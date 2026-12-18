using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace BlinkView {
    sealed partial class Viewer {
        LockedViewport gridView;
        string[] gridViewPage;
        GridViewportBookmark restoringGridViewport;
        readonly HashSet<string> restoringGridCells=new HashSet<string>(PicturePath.Comparer);
        int gridPanSlot=-1;
        string gridPanPath,gridDetailPriority;
        Point gridPanLast,gridPanOrigin;
        bool gridPanMoved;
        bool singleLoupeActive,singleLoupeFill;
        bool leftHoldPending,leftLoupeActive,leftLoupeFill;
        int singleLoupePercent=100;
        Point leftHoldDownPos;
        readonly DispatcherTimer leftHoldTimer=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(150) };
        Point singleLoupeLast;
        Point middleLoupeNorm=new Point(0.5,0.5);
        readonly Vector[] cellPanOffsets=new Vector[36];
        readonly DispatcherTimer gridDetailDelay=new DispatcherTimer(DispatcherPriority.Background) {
            Interval=TimeSpan.FromMilliseconds(70)
        };

        LockedViewport GridViewport {get{return viewLock??gridView;}}
        bool GridFit {get{return GridViewport==null||GridViewport.Fit;}}
        bool CanAdjustGridView {get{return gridSide>1&&!fileBusy&&!restoringWork&&!benchmarking&&!FileSearchOpen&&!menuActive;}}

        void InitializeGridView() {
            gridDetailDelay.Tick+=delegate {gridDetailDelay.Stop();RefreshGrid();};
            contactSheet.PreviewMouseMove+=GridPanMove;
            contactSheet.PreviewMouseUp+=(sender,e)=>{
                if(gridPanSlot<0||e.ChangedButton!=MouseButton.Middle)return;
                e.Handled=true;
                bool wasClick=!gridPanMoved;
                StopGridPan();
                if(wasClick&&CanAdjustGridView&&!GridFit)FitWindow();
            };
            contactSheet.LostMouseCapture+=delegate {if(Mouse.Captured!=contactSheet)StopGridPan();};
            surface.PreviewMouseDown+=SingleMiddleLoupeStart;
            surface.PreviewMouseMove+=SingleMiddleLoupeMove;
            surface.PreviewMouseUp+=(sender,e)=>{
                if(!singleLoupeActive||e.ChangedButton!=MouseButton.Middle)return;
                e.Handled=true;
                EndSingleMiddleLoupe();
            };
            surface.LostMouseCapture+=delegate {
                if(singleLoupeActive&&Mouse.Captured!=surface)EndSingleMiddleLoupe();
                if(leftLoupeActive&&Mouse.Captured!=surface)EndLeftHoldLoupe();
            };
            leftHoldTimer.Tick+=OnLeftHoldTimerTick;
            surface.PreviewMouseDown+=SingleLeftHoldDown;
            surface.PreviewMouseMove+=SingleLeftHoldMove;
            surface.PreviewMouseUp+=SingleLeftHoldUp;
            Deactivated+=delegate {StopGridPan();EndSingleMiddleLoupe();CancelLeftHoldPending();EndLeftHoldLoupe();};
            Closed+=delegate {gridDetailDelay.Stop();leftHoldTimer.Stop();};
        }

        void ClearUnlockedGridView() {
            gridView=null;
            gridViewPage=null;
        }

        void ClearGridViewport() {
            ClearUnlockedGridView();
            ClearPendingGridRestore();
            StopGridPan();
            Array.Clear(cellPanOffsets,0,cellPanOffsets.Length);
            gridDetailPriority=null;
            gridDetailDelay.Stop();
            if(loader!=null)loader.CancelGridDetails();
        }

        void ClearPendingGridRestore() {restoringGridViewport=null;restoringGridCells.Clear();}

        GridViewportBookmark CaptureGridViewportBookmark() {
            var cells=new Dictionary<string,LockedViewport>(PicturePath.Comparer);
            for(int slot=0;slot<PageCount(PageStart);slot++) {
                string path=DisplayedGridPath(slot,true);
                var image=GridImage(slot);
                if(path!=null&&image.ActualWidth>1&&image.ActualHeight>1)cells[path]=CaptureViewport(image);
            }
            return new GridViewportBookmark(GridViewport,cells,pageTrail.Where(i=>i>=0&&i<files.Length).Select(i=>files[i]));
        }

        void RestoreGridViewportBookmark(GridViewportBookmark bookmark) {
            if(bookmark==null)return;
            if(viewLock!=null)viewLock=bookmark.View;
            else if(!bookmark.View.Fit)SetUnlockedGridView(bookmark.View);
            if(bookmark.View.Fit)return;
            restoringGridViewport=bookmark;
            restoringGridCells.Clear();
            foreach(string path in VisiblePage())if(bookmark.CellView(path)!=null)restoringGridCells.Add(path);
        }

        void RestoreCellViewport(int slot,ImageSurface image) {
            if(restoringGridViewport==null||slot<0||slot>=cellHosts.Length||!ReferenceEquals(image,GridImage(slot)))return;
            int at=PageIndex(slot);
            if(at<0||at>=files.Length||!restoringGridCells.Contains(files[at]))return;
            var host=cellHosts[slot];
            // Reparenting can leave single-image dimensions until the next layout pass.
            // Keep the bookmark pending until this cell has its actual grid geometry.
            if(host==null||host.ActualWidth<=1||host.ActualHeight<=1||
                Math.Abs(image.ActualWidth-host.ActualWidth)>0.5||Math.Abs(image.ActualHeight-host.ActualHeight)>0.5)return;
            var saved=restoringGridViewport.CellView(files[at]);
            if(saved==null||image.Picture==null)return;
            var size=OrientedImageSize(image);double x,y;
            saved.ResolvePan((int)size.Width,(int)size.Height,DisplayOrientation(image),image.ActualWidth,image.ActualHeight,image.DeviceScale,out x,out y);
            cellPanOffsets[slot]=new Vector(x-image.Pan.X,y-image.Pan.Y);
            restoringGridCells.Remove(files[at]);
            if(restoringGridCells.Count==0)restoringGridViewport=null;
        }

        void SetUnlockedGridView(LockedViewport view) {
            if(gridView==null)gridViewPage=VisiblePage().ToArray();
            gridView=view;
        }

        bool ResetGridViewOnPageChange() {
            if(gridView==null||gridViewPage.SequenceEqual(VisiblePage(),PicturePath.Comparer))return false;
            ClearGridViewport();
            return true;
        }

        ImageSurface GridImage(int slot) {return PageIndex(slot)==index?surface:cellImages[slot];}

        void SetGridViewFrom(ImageSurface image,string path,int slot=-1) {
            gridGpu.Motion();
            ClearPendingGridRestore();
            Vector offset=slot>=0&&slot<cellPanOffsets.Length?cellPanOffsets[slot]:new Vector();
            if(offset.X!=0||offset.Y!=0)image.Pan-=offset;
            var view=CaptureViewport(image);
            if(viewLock!=null)viewLock=view;else SetUnlockedGridView(view);
            gridDetailPriority=path;
            if(!gridDetailDelay.IsEnabled)loader.CancelGridDetails();
            gridDetailDelay.Stop();
            gridDetailDelay.Start();
            ApplyGridViewToPage(true);
        }

        // Zoom already accounts for cell layout, EXIF and manual rotation. Keep
        // the requested raster in the picture's own axes, even for a turned cell.
        Picture GridDisplayPicture(ImageSurface image,string path,Picture picture) {
            if(loader==null||path==null||picture==null||picture.IsPdf||picture.Direct!=null||picture.Rows!=null||
                image.AnimationFrame!=null||image.ActualWidth<=1||image.ActualHeight<=1)return picture;
            double scale=image.Zoom*image.DeviceScale;
            return loader.PreviewForDisplay(path,picture,picture.Width*scale,picture.Height*scale);
        }

        void MatchGridDisplay(ImageSurface image,string path) {
            var original=image.Picture;
            var display=GridDisplayPicture(image,path,original);
            if(display==original)return;
            image.Picture=display;
            image.InvalidateVisual();
        }

        void ApplyCellViewport(int slot,ImageSurface image,LockedViewport view,bool moving=false) {
            ApplyViewport(image,view,moving);
            if(slot>=0&&slot<cellPaths.Length)MatchGridDisplay(image,image==surface?presentedPath:cellPaths[slot]);
            RestoreCellViewport(slot,image);
            if(slot>=0&&slot<cellPanOffsets.Length&&view!=null&&!view.Fit) {
                var offset=cellPanOffsets[slot];
                if(offset.X!=0||offset.Y!=0){image.Pan+=offset;image.Refresh(moving);}
            }
        }

        void ApplyGridViewToPage(bool moving=false) {
            var view=GridViewport;
            int selectedSlot=PageSlot(index);
            for(int i=0;i<cellImages.Length;i++)
                if(cellImages[i].IsVisible&&cellImages[i].Picture!=null)ApplyCellViewport(i,cellImages[i],view,moving);
            if(HasPresentedView&&surface.IsVisible)ApplyCellViewport(selectedSlot,surface,view,moving);
            else UpdateInfo();
        }

        void GridZoom(int slot,MouseWheelEventArgs e) {
            bool rightHeld=e.RightButton==MouseButtonState.Pressed;
            if((Keyboard.Modifiers&ModifierKeys.Control)==0&&!rightHeld)return;
            if(rightHeld)suppressNextRightMenu=true;
            e.Handled=true;
            if(!CanAdjustGridView||e.Delta==0||gridPanSlot>=0)return;
            string path=DisplayedGridPath(slot,true);
            if(path==null)return;
            CancelSelectionGesture();
            StopRandomHold();StopSlideshow();
            var image=GridImage(slot);
            image.ZoomAt(Math.Pow(1.2,e.Delta/120.0),e.GetPosition(image));
            SetGridViewFrom(image,path,slot);
        }

        int GridViewAnchorSlot() {
            int slot=GridFocusSlot();
            if(slot>=0&&DisplayedGridPath(slot,true)!=null)return slot;
            for(int i=0;i<PageCount(PageStart);i++)
                if(DisplayedGridPath(i,true)!=null)return i;
            return -1;
        }

        void GridZoomStep(double factor) {
            if(!CanAdjustGridView||gridPanSlot>=0)return;
            int slot=GridViewAnchorSlot();
            if(slot<0)return;
            string path=DisplayedGridPath(slot,true);
            if(path==null)return;
            CancelSelectionGesture();
            StopRandomHold();StopSlideshow();
            var image=GridImage(slot);
            image.ZoomAt(factor,new Point(image.ActualWidth/2,image.ActualHeight/2));
            SetGridViewFrom(image,path,slot);
        }

        void GridPanDelta(double dx,double dy) {
            if(!CanAdjustGridView||GridFit)return;
            int slot=GridViewAnchorSlot();
            if(slot<0)return;
            string path=DisplayedGridPath(slot,true);
            if(path==null)return;
            var image=GridImage(slot);
            image.Pan+=new Vector(dx,dy);
            image.FitMode=image.FillMode=false;
            image.ClampPan();
            SetGridViewFrom(image,path,slot);
        }

        void GridPanStart(int slot,MouseButtonEventArgs e) {
            if(e.ChangedButton!=MouseButton.Middle)return;
            e.Handled=true;
            if(!CanAdjustGridView||downSlot>=0||gridPanSlot>=0)return;
            string path=DisplayedGridPath(slot,true);
            if(path==null)return;
            CancelSelectionGesture();
            StopRandomHold();StopSlideshow();
            if(GridFit)return;
            if(!Mouse.Capture(contactSheet))return;
            gridPanSlot=slot;
            gridPanPath=path;
            gridPanOrigin=gridPanLast=e.GetPosition(contactSheet);
            gridPanMoved=false;
            contactSheet.Cursor=Cursors.SizeAll;
        }

        void SingleMiddleLoupeStart(object sender,MouseButtonEventArgs e) {
            if(e.ChangedButton!=MouseButton.Middle||gridSide!=1||singleLoupeActive)return;
            if(!surface.AcceptInput||surface.Picture==null||fileBusy||restoringWork||benchmarking||cropActive||FileSearchOpen||menuActive)return;
            if(!surface.FitMode) {
                e.Handled=true;
                StopRandomHold();StopSlideshow();
                FitWindow();
                return;
            }
            e.Handled=true;
            StopRandomHold();StopSlideshow();
            var pt=e.GetPosition(surface);
            double oldZoom=Math.Max(0.0001,surface.Zoom);
            Vector oldPan=surface.Pan;
            double imgDx=(pt.X-surface.ActualWidth*0.5-oldPan.X)/oldZoom;
            double imgDy=(pt.Y-surface.ActualHeight*0.5-oldPan.Y)/oldZoom;
            singleLoupeFill=surface.FillMode;
            singleLoupePercent=100;
            singleLoupeActive=true;
            surface.FillMode=false; surface.FitMode=false;
            surface.Zoom=1.0/surface.DeviceScale;
            surface.Pan=new Vector((pt.X-surface.ActualWidth*0.5)-imgDx*surface.Zoom,(pt.Y-surface.ActualHeight*0.5)-imgDy*surface.Zoom);
            surface.ClampPan();
            surface.Refresh();
            Detail();
            singleLoupeLast=pt;
            CaptureMiddleLoupeNorm();
            surface.Cursor=Cursors.SizeAll;
            Mouse.Capture(surface);
        }

        void CaptureMiddleLoupeNorm() {
            if(surface.Picture==null||surface.Zoom<=0)return;
            double rw=surface.Rotation%180==0?surface.Picture.Width:surface.Picture.Height;
            double rh=surface.Rotation%180==0?surface.Picture.Height:surface.Picture.Width;
            if(rw<=0||rh<=0)return;
            double imgDx=(singleLoupeLast.X-surface.ActualWidth*0.5-surface.Pan.X)/surface.Zoom;
            double imgDy=(singleLoupeLast.Y-surface.ActualHeight*0.5-surface.Pan.Y)/surface.Zoom;
            middleLoupeNorm=new Point(Math.Max(0,Math.Min(1,0.5+imgDx/rw)),Math.Max(0,Math.Min(1,0.5+imgDy/rh)));
        }

        void ApplyMiddleLoupeToCurrent() {
            if((!singleLoupeActive&&!leftLoupeActive)||gridSide!=1||surface.Picture==null)return;
            if(leftLoupeActive) {
                if(Mouse.LeftButton!=MouseButtonState.Pressed) { EndLeftHoldLoupe(); return; }
            } else {
                if(Mouse.MiddleButton!=MouseButtonState.Pressed) { EndSingleMiddleLoupe(); return; }
            }
            resetViewOnLoad=false;
            surface.FitMode=surface.FillMode=false;
            surface.Zoom=singleLoupePercent/100.0/surface.DeviceScale;
            double rw=surface.Rotation%180==0?surface.Picture.Width:surface.Picture.Height;
            double rh=surface.Rotation%180==0?surface.Picture.Height:surface.Picture.Width;
            double imgDx=(middleLoupeNorm.X-0.5)*rw;
            double imgDy=(middleLoupeNorm.Y-0.5)*rh;
            surface.Pan=new Vector((singleLoupeLast.X-surface.ActualWidth*0.5)-imgDx*surface.Zoom,(singleLoupeLast.Y-surface.ActualHeight*0.5)-imgDy*surface.Zoom);
            surface.ClampPan();
            surface.Refresh();
            Detail();
        }

        void ZoomSingleLoupePercent(int percent) {
            if((!singleLoupeActive&&!leftLoupeActive)||gridSide!=1||surface.Picture==null)return;
            double oldZoom=Math.Max(0.0001,surface.Zoom);
            Vector oldPan=surface.Pan;
            Point anchor=Mouse.GetPosition(surface);
            if(anchor.X>=0&&anchor.Y>=0&&anchor.X<=surface.ActualWidth&&anchor.Y<=surface.ActualHeight)
                singleLoupeLast=anchor;
            double imgDx=(singleLoupeLast.X-surface.ActualWidth*0.5-oldPan.X)/oldZoom;
            double imgDy=(singleLoupeLast.Y-surface.ActualHeight*0.5-oldPan.Y)/oldZoom;
            singleLoupePercent=percent;
            surface.FillMode=false; surface.FitMode=false;
            surface.Zoom=percent/100.0/surface.DeviceScale;
            surface.Pan=new Vector((singleLoupeLast.X-surface.ActualWidth*0.5)-imgDx*surface.Zoom,(singleLoupeLast.Y-surface.ActualHeight*0.5)-imgDy*surface.Zoom);
            surface.ClampPan();
            surface.Refresh();
            Detail();
            CaptureMiddleLoupeNorm();
        }

        void CancelLeftHoldPending() {
            leftHoldPending=false;
            leftHoldTimer.Stop();
        }

        void SingleLeftHoldDown(object sender,MouseButtonEventArgs e) {
            if(e.ChangedButton!=MouseButton.Left)return;
            if(e.ClickCount>=2) { CancelLeftHoldPending(); if(leftLoupeActive)EndLeftHoldLoupe(); return; }
            if(gridSide!=1||stripMode||cropActive||!settings.LeftHoldZoom||singleLoupeActive||leftLoupeActive)return;
            if(!surface.AcceptInput||surface.Picture==null||!surface.FitMode)return;
            if(fileBusy||restoringWork||benchmarking||FileSearchOpen||menuActive)return;
            if((Keyboard.Modifiers&(ModifierKeys.Alt|ModifierKeys.Control))!=0)return;
            leftHoldPending=true;
            leftHoldDownPos=e.GetPosition(surface);
            leftHoldTimer.Stop();
            leftHoldTimer.Start();
        }

        void OnLeftHoldTimerTick(object sender,EventArgs e) {
            leftHoldTimer.Stop();
            if(!leftHoldPending)return;
            leftHoldPending=false;
            if(Mouse.LeftButton!=MouseButtonState.Pressed||gridSide!=1||stripMode||cropActive||!settings.LeftHoldZoom)return;
            if(!surface.AcceptInput||surface.Picture==null||!surface.FitMode)return;
            if(fileBusy||restoringWork||benchmarking||FileSearchOpen||menuActive||singleLoupeActive||leftLoupeActive)return;
            if((Keyboard.Modifiers&(ModifierKeys.Alt|ModifierKeys.Control))!=0)return;
            var pt=Mouse.GetPosition(surface);
            if((pt-leftHoldDownPos).Length>=5.0)return;
            StopRandomHold();StopSlideshow();
            double oldZoom=Math.Max(0.0001,surface.Zoom);
            Vector oldPan=surface.Pan;
            double imgDx=(pt.X-surface.ActualWidth*0.5-oldPan.X)/oldZoom;
            double imgDy=(pt.Y-surface.ActualHeight*0.5-oldPan.Y)/oldZoom;
            leftLoupeFill=surface.FillMode;
            singleLoupePercent=100;
            leftLoupeActive=true;
            longImageScrollActive=false; longImageEdgeBuffer.Reset(); pendingLongImageAutoScroll=false;
            surface.FillMode=false; surface.FitMode=false;
            surface.Zoom=1.0/surface.DeviceScale;
            surface.Pan=new Vector((pt.X-surface.ActualWidth*0.5)-imgDx*surface.Zoom,(pt.Y-surface.ActualHeight*0.5)-imgDy*surface.Zoom);
            surface.Refresh();
            Detail();
            singleLoupeLast=pt;
            CaptureMiddleLoupeNorm();
            surface.Cursor=Cursors.SizeAll;
            Mouse.Capture(surface);
        }

        Vector ScaleLoupePanDelta(Vector delta) {
            if(surface.Picture==null||surface.ActualWidth<=1||surface.ActualHeight<=1)return delta;
            double rw=surface.Rotation%180==0?surface.Picture.Width:surface.Picture.Height;
            double rh=surface.Rotation%180==0?surface.Picture.Height:surface.Picture.Width;
            double sx=Math.Min(8.0,Math.Max(1.0,(rw*surface.Zoom)/surface.ActualWidth));
            double sy=Math.Min(8.0,Math.Max(1.0,(rh*surface.Zoom)/surface.ActualHeight));
            return new Vector(delta.X*sx,delta.Y*sy);
        }

        void SingleLeftHoldMove(object sender,MouseEventArgs e) {
            if(leftHoldPending) {
                if(e.LeftButton!=MouseButtonState.Pressed||gridSide!=1||stripMode||cropActive||!surface.FitMode) { CancelLeftHoldPending(); return; }
                var p=e.GetPosition(surface);
                if((p-leftHoldDownPos).Length>=5.0)CancelLeftHoldPending();
                return;
            }
            if(!leftLoupeActive)return;
            if(e.LeftButton!=MouseButtonState.Pressed||gridSide!=1||stripMode) { EndLeftHoldLoupe(); return; }
            e.Handled=true;
            var pos=e.GetPosition(surface);
            Vector delta=pos-singleLoupeLast;
            if(delta.X==0&&delta.Y==0)return;
            singleLoupeLast=pos;
            if(surface.AcceptInput&&surface.Picture!=null) {
                surface.FitMode=surface.FillMode=false;
                surface.Pan+=ScaleLoupePanDelta(delta);
                surface.ClampPan();
                surface.Refresh(true);
                CaptureMiddleLoupeNorm();
            }
        }

        void SingleLeftHoldUp(object sender,MouseButtonEventArgs e) {
            if(e.ChangedButton!=MouseButton.Left)return;
            CancelLeftHoldPending();
            if(!leftLoupeActive)return;
            e.Handled=true;
            EndLeftHoldLoupe();
        }

        void EndLeftHoldLoupe() {
            CancelLeftHoldPending();
            if(!leftLoupeActive)return;
            bool restoreFill=leftLoupeFill;
            leftLoupeActive=false;
            surface.Cursor=null;
            if(Mouse.Captured==surface)Mouse.Capture(null);
            if(gridSide==1&&!stripMode&&surface.Picture!=null) {
                surface.Fit(restoreFill);
                SchedulePhotoResize();
            }
        }

        void SingleMiddleLoupeMove(object sender,MouseEventArgs e) {
            if(!singleLoupeActive)return;
            if(e.MiddleButton!=MouseButtonState.Pressed||gridSide!=1) { EndSingleMiddleLoupe(); return; }
            e.Handled=true;
            var pos=e.GetPosition(surface);
            Vector delta=pos-singleLoupeLast;
            if(delta.X==0&&delta.Y==0)return;
            singleLoupeLast=pos;
            if(surface.AcceptInput&&surface.Picture!=null) {
                surface.FitMode=surface.FillMode=false;
                surface.Pan+=ScaleLoupePanDelta(delta);
                surface.ClampPan();
                surface.Refresh(true);
                CaptureMiddleLoupeNorm();
            }
        }

        void EndSingleMiddleLoupe() {
            if(!singleLoupeActive)return;
            singleLoupeActive=false;
            surface.Cursor=null;
            if(Mouse.Captured==surface)Mouse.Capture(null);
            if(gridSide==1&&surface.Picture!=null) { SetFitView(singleLoupeFill); }
        }

        void GridPanMove(object sender,MouseEventArgs e) {
            if(gridPanSlot<0)return;
            if(e.MiddleButton!=MouseButtonState.Pressed||!CanAdjustGridView||
                !PicturePath.Comparer.Equals(gridPanPath,DisplayedGridPath(gridPanSlot))) {
                StopGridPan();
                return;
            }
            e.Handled=true;
            var position=e.GetPosition(contactSheet);
            if(!gridPanMoved&&(position-gridPanOrigin).Length>=4)gridPanMoved=true;
            Vector delta=position-gridPanLast;
            if(delta.X==0&&delta.Y==0)return;
            gridPanLast=position;
            var image=GridImage(gridPanSlot);
            image.Pan+=delta;
            image.FitMode=image.FillMode=false;
            image.ClampPan();
            SetGridViewFrom(image,gridPanPath,gridPanSlot);
        }

        void StopGridPan() {
            if(gridPanSlot<0)return;
            gridPanSlot=-1;
            gridPanPath=null;
            contactSheet.Cursor=null;
            if(Mouse.Captured==contactSheet)Mouse.Capture(null);
        }

        void RefineGridPicture(ImageSurface image,string path,int count,List<KeyValuePair<string,int>> requests) {
            var view=GridViewport;
            if(image==surface||!GridFit)MatchGridDisplay(image,path);
            Picture currentPicture=image.Picture;
            if(view==null||view.Fit||currentPicture==null)return;
            // A detail request rounds up to a decode tier. Don't rebind that
            // larger tier when the current preview already spans the viewport.
            if(!currentPicture.IsPdf&&currentPicture.Rows==null&&image.AnimationFrame==null&&
                LruCache.Covers(currentPicture,currentPicture.Width*view.PhysicalZoom,currentPicture.Height*view.PhysicalZoom))return;
            int edge=view.DetailEdge(currentPicture.Width,currentPicture.Height,GridEdge,loader.GridDetailBudget,count);
            if(edge<=Math.Max(currentPicture.PixelWidth,currentPicture.PixelHeight))return;
            var detail=requests==null?loader.GetExactPreview(path,edge):loader.GetPreview(path,edge);
            if(detail!=null) {
                if(!ReferenceEquals(currentPicture,detail)&&
                    detail.PixelWidth>=currentPicture.PixelWidth&&
                    detail.PixelHeight>=currentPicture.PixelHeight) {
                    image.Picture=detail;
                    int slot=Array.IndexOf(cellImages,image);
                    ApplyCellViewport(slot>=0?slot:PageSlot(index),image,view);
                }
            } else if(requests!=null)requests.Add(new KeyValuePair<string,int>(path,edge));
        }
    }
}
