using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace BlinkView {
    sealed partial class Viewer {
        readonly Canvas readingRail=new Canvas {Width=22,Margin=new Thickness(0,8,0,8),
            HorizontalAlignment=HorizontalAlignment.Right,Background=Brushes.Transparent,
            Visibility=Visibility.Hidden,ClipToBounds=true,Focusable=false};
        readonly Border readingThumb=new Border {Width=7,CornerRadius=new CornerRadius(4),
            Background=Brushes.LightGray,BorderBrush=Brushes.DimGray,BorderThickness=new Thickness(1),
            IsHitTestVisible=false};
        readonly DispatcherTimer seekTimer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(33)};
        bool readingDrag,dragStrip,dragMoved;
        int dragSide,dragWork;
        double dragExtent,dragVisible,dragThumb,dragTravel,grabOffset,dragPosition;
        double[] dragPageTops;
        string readingSeekPath;
        double readingSeekCenter;

        static double Unit(double value) {return Math.Max(0,Math.Min(1,value));}

        void InitializeReadingProgress(Grid stage) {
            InitializePdfHorizontalRail(stage);
            var track=new Border {Width=2,Background=Brushes.Gray,Opacity=0.30,IsHitTestVisible=false};
            Canvas.SetLeft(track,12.5);
            readingRail.Children.Add(track);
            Canvas.SetLeft(readingThumb,10);
            readingRail.Children.Add(readingThumb);
            Panel.SetZIndex(readingRail,16);
            stage.Children.Add(readingRail);
            readingRail.SizeChanged+=delegate {track.Height=readingRail.ActualHeight;EndReadingDrag(false);UpdateReadingProgress();};
            readingRail.MouseEnter+=delegate {readingThumb.Opacity=0.95;};
            readingRail.MouseLeave+=delegate {if(!readingDrag)readingThumb.Opacity=0.58;};
            readingThumb.Opacity=0.58;
            readingRail.MouseLeftButtonDown+=delegate(object sender,MouseButtonEventArgs e) {
                BeginReadingDrag(e.GetPosition(readingRail).Y);e.Handled=true;
            };
            readingRail.MouseMove+=delegate(object sender,MouseEventArgs e) {
                if(readingDrag)MoveReadingDrag(e.GetPosition(readingRail).Y);
            };
            readingRail.MouseLeftButtonUp+=delegate(object sender,MouseButtonEventArgs e) {
                if(readingDrag) {MoveReadingDrag(e.GetPosition(readingRail).Y);EndReadingDrag(true);e.Handled=true;}
            };
            readingRail.LostMouseCapture+=delegate {EndReadingDrag(false);};
            Deactivated+=delegate {EndReadingDrag(false);};
            seekTimer.Tick+=delegate {seekTimer.Stop();CommitReadingSeek();};
        }

        // Wide pages share a scroll fraction. A narrow single page can also be
        // dragged on its canvas; remember that placement separately, in DIPs.
        double pdfHorizontalFraction=0.5;
        double pdfNarrowPan;
        string horizontalPath,horizontalDocument;
        int horizontalWork=-1;

        string HorizontalDocument() {
            if(horizontalPath!=current||horizontalWork!=openVersion) {
                string doc=PdfDocumentOf(current);
                if(horizontalWork!=openVersion||!String.Equals(horizontalDocument,doc,StringComparison.OrdinalIgnoreCase)) {
                    pdfHorizontalFraction=0.5;
                    pdfNarrowPan=0;
                }
                horizontalDocument=doc;horizontalPath=current;horizontalWork=openVersion;
            }
            return horizontalDocument;
        }

        double SingleReadingWidth() {
            return surface.Picture==null?0:OrientedImageSize(surface).Width*surface.Zoom;
        }

        void RememberPdfPan(double width,double viewport,double pan) {
            if(width<=0||viewport<=0)return;
            if(width>viewport)pdfHorizontalFraction=Unit(0.5-pan/(width-viewport));
            else if(!stripMode)pdfNarrowPan=pan;
        }

        double PdfPan(double width,double viewport) {
            if(width>viewport)return (0.5-pdfHorizontalFraction)*(width-viewport);
            return stripMode?0:Math.Max(-width*0.5,Math.Min(width*0.5,pdfNarrowPan));
        }

        double StripItemPan(string path,double width,double viewport) {
            if(IsPdfPageOf(path,HorizontalDocument()))return PdfPan(width,viewport);
            double limit=Math.Max(0,(width-viewport)*0.5);
            return Math.Max(-limit,Math.Min(limit,stripPanX));
        }

        readonly Canvas pdfHorizontalRail=new Canvas {Height=20,VerticalAlignment=VerticalAlignment.Bottom,
            Margin=new Thickness(8,0,24,0),Background=Brushes.Transparent,Visibility=Visibility.Hidden,
            ClipToBounds=true,Focusable=false};
        readonly Border pdfHorizontalThumb=new Border {Height=7,CornerRadius=new CornerRadius(4),
            Background=Brushes.LightGray,BorderBrush=Brushes.DimGray,BorderThickness=new Thickness(1),
            IsHitTestVisible=false,Opacity=0.58};
        double horizontalGrab,horizontalDragTravel,horizontalDragThumb;
        string horizontalDragDocument;
        int horizontalDragWork;

        void InitializePdfHorizontalRail(Grid stage) {
            var track=new Border {Height=2,Background=Brushes.Gray,Opacity=0.30,IsHitTestVisible=false};
            Canvas.SetTop(track,11);
            Canvas.SetTop(pdfHorizontalThumb,8.5);
            pdfHorizontalRail.Children.Add(track);
            pdfHorizontalRail.Children.Add(pdfHorizontalThumb);
            Panel.SetZIndex(pdfHorizontalRail,16);
            stage.Children.Add(pdfHorizontalRail);
            pdfHorizontalRail.SizeChanged+=delegate {track.Width=pdfHorizontalRail.ActualWidth;UpdatePdfHorizontalRail();};
            pdfHorizontalRail.MouseLeftButtonDown+=delegate(object sender,MouseButtonEventArgs e) {
                BeginPdfHorizontalDrag(e.GetPosition(pdfHorizontalRail).X);
                e.Handled=true;
            };
            pdfHorizontalRail.MouseMove+=delegate(object sender,MouseEventArgs e) {
                if(pdfHorizontalRail.IsMouseCaptured)MovePdfHorizontalThumb(e.GetPosition(pdfHorizontalRail).X);
            };
            pdfHorizontalRail.MouseLeftButtonUp+=delegate(object sender,MouseButtonEventArgs e) {
                if(pdfHorizontalRail.IsMouseCaptured) {
                    MovePdfHorizontalThumb(e.GetPosition(pdfHorizontalRail).X);
                    pdfHorizontalRail.ReleaseMouseCapture();e.Handled=true;
                }
            };
            pdfHorizontalRail.LostMouseCapture+=delegate {UpdatePdfHorizontalRail();};
            pdfHorizontalRail.MouseEnter+=delegate {pdfHorizontalThumb.Opacity=0.95;};
            pdfHorizontalRail.MouseLeave+=delegate {pdfHorizontalThumb.Opacity=0.58;};
            Deactivated+=delegate {if(pdfHorizontalRail.IsMouseCaptured)pdfHorizontalRail.ReleaseMouseCapture();};
        }

        void BeginPdfHorizontalDrag(double x) {
            if(!pdfHorizontalRail.IsVisible||!pdfHorizontalRail.IsEnabled)return;
            horizontalDragThumb=pdfHorizontalThumb.Width;
            horizontalDragTravel=pdfHorizontalRail.ActualWidth-horizontalDragThumb;
            if(horizontalDragTravel<=0)return;
            double offset=x-Canvas.GetLeft(pdfHorizontalThumb);
            horizontalGrab=offset>=0&&offset<=horizontalDragThumb?offset:horizontalDragThumb/2;
            horizontalDragDocument=HorizontalDocument();horizontalDragWork=openVersion;
            if(pdfHorizontalRail.CaptureMouse())MovePdfHorizontalThumb(x);
        }

        void MovePdfHorizontalThumb(double x) {
            double travel=horizontalDragTravel;
            if(travel>0&&horizontalDragWork==openVersion&&horizontalDragDocument==HorizontalDocument())
                SetPdfHorizontalPosition(Unit((x-horizontalGrab)/travel));
        }

        bool PdfHorizontalRange(out double width,out double viewport) {
            width=viewport=0;
            if(HorizontalDocument()==null||files.Length==0||(!stripMode&&(gridSide!=1||!HasPresentedView)))return false;
            width=stripMode?stripPlan.WidthOf(index):SingleReadingWidth();
            viewport=stripMode?StripViewportWidth():surface.ActualWidth;
            return viewport>0&&width>viewport;
        }

        bool CanCenterPdfHorizontally {
            get { return (stripMode||(gridSide==1&&HasPresentedView))&&HorizontalDocument()!=null; }
        }

        void SetPdfHorizontalPosition(double fraction) {
            double width,viewport;
            bool wide=PdfHorizontalRange(out width,out viewport);
            if(HorizontalDocument()==null||(!stripMode&&gridSide!=1))return;
            pdfHorizontalFraction=fraction;
            if(fraction==0.5)pdfNarrowPan=0;
            if(stripMode) {
                stripSurface.Redraw(true);
            } else if(HasPresentedView) {
                if(surface.FitMode)surface.RetainFitPlacement=true;
                surface.Pan=new Vector(wide?PdfPan(width,viewport):0,surface.Pan.Y);
                surface.Refresh(true);RememberLockedView();
            }
            pdfSearchRevealPath=null;
            QueuePdfZoomRender(true);
            UpdatePdfHorizontalRail();
        }

        void UpdatePdfHorizontalRail() {
            double width,viewport;
            bool show=PdfHorizontalRange(out width,out viewport);
            pdfHorizontalRail.Visibility=show?Visibility.Visible:Visibility.Hidden;
            pdfHorizontalRail.IsEnabled=show&&!benchmarking&&!fileBusy&&!restoringWork;
            if(pdfHorizontalRail.IsMouseCaptured&&(!pdfHorizontalRail.IsEnabled||horizontalDragWork!=openVersion||
                horizontalDragDocument!=horizontalDocument))pdfHorizontalRail.ReleaseMouseCapture();
            if(!show)return;
            double fraction=stripMode?pdfHorizontalFraction:Unit(0.5-surface.Pan.X/(width-viewport));
            double length=pdfHorizontalRail.ActualWidth;
            double thumb=pdfHorizontalRail.IsMouseCaptured?horizontalDragThumb:Math.Min(length,Math.Max(28,length*viewport/width));
            pdfHorizontalThumb.Width=thumb;
            Canvas.SetLeft(pdfHorizontalThumb,(length-thumb)*fraction);
        }

        double SingleReadingHeight() {
            var pic=surface.Picture;
            return pic==null?0:surface.Zoom*(surface.Rotation%180==0?pic.Height:pic.Width);
        }

        void ReadingRange(out double extent,out double visible,out double start) {
            extent=files.Length;visible=1;start=Math.Max(0,index);
            if(stripMode&&stripPlan.Count==files.Length) {
                extent=stripPlan.TotalHeight;visible=StripViewportHeight();start=stripScrollY;
            } else if(gridSide!=1) {
                start=PageStart;visible=PageCount(PageStart);
            } else if(surface.Picture!=null&&current==presentedPath&&surface.ActualHeight>0) {
                double h=SingleReadingHeight();
                if(h<=0)return;
                double center=0.5-surface.Pan.Y/h,half=surface.ActualHeight/(2*h);
                double first=Unit(center-half);
                visible=Unit(center+half)-first;
                start+=first;
            }
        }

        void UpdateReadingProgress() {
            ObserveReadingPosition();
            UpdatePdfHorizontalRail();
            if(readingDrag) {
                if(ReadingDragValid())return;
                EndReadingDrag(false);
            }
            double extent,visible,start;
            ReadingRange(out extent,out visible,out start);
            bool show=files.Length>0&&extent-visible>0.000001;
            readingRail.Visibility=show?Visibility.Visible:Visibility.Hidden;
            readingRail.IsEnabled=show&&!benchmarking&&!fileBusy&&!restoringWork;
            if(!show)return;
            double height=readingRail.ActualHeight;
            double thumb=Math.Min(height,Math.Max(28,height*visible/extent));
            readingThumb.Height=thumb;
            Canvas.SetTop(readingThumb,(height-thumb)*Unit(start/(extent-visible)));
        }

        bool ReadingDragValid() {
            return dragWork==openVersion&&dragStrip==stripMode&&dragSide==gridSide&&
                files.Length>0&&!fileBusy&&!benchmarking&&!restoringWork;
        }

        void BeginReadingDrag(double y) {
            if(!readingRail.IsEnabled||readingDrag)return;
            double start;
            ReadingRange(out dragExtent,out dragVisible,out start);
            dragThumb=readingThumb.Height;dragTravel=readingRail.ActualHeight-dragThumb;
            if(dragTravel<=0||dragExtent<=dragVisible||!readingRail.CaptureMouse())return;
            StopPdfPageScroll();
            readingDrag=true;dragMoved=false;dragSide=gridSide;dragStrip=stripMode;dragWork=openVersion;
            if(stripMode) {StopStripAnimation();dragPageTops=stripPlan.SnapshotPageTops();}
            dragPosition=Unit(start/(dragExtent-dragVisible));
            double offset=y-dragPosition*dragTravel;
            grabOffset=offset>=0&&offset<=dragThumb?offset:dragThumb/2;
            readingThumb.Opacity=0.95;
            MoveReadingDrag(y);
        }

        void MoveReadingDrag(double y) {
            if(!ReadingDragValid()){EndReadingDrag(false);return;}
            double position=Unit((y-grabOffset)/dragTravel);
            if(Math.Abs(position-dragPosition)<1e-12)return;
            dragMoved=true;dragPosition=position;
            Canvas.SetTop(readingThumb,position*dragTravel);
            // Render at most once per tick during a drag. Release flushes the final position.
            if(!seekTimer.IsEnabled)seekTimer.Start();
        }

        void EndReadingDrag(bool commit) {
            if(!readingDrag)return;
            if(commit&&dragMoved)CommitReadingSeek();
            seekTimer.Stop();
            readingDrag=false;dragPageTops=null;
            if(readingRail.IsMouseCaptured)readingRail.ReleaseMouseCapture();
            readingThumb.Opacity=readingRail.IsMouseOver?0.95:0.58;
            UpdateFullscreenRail();
            UpdateReadingProgress();
        }

        void CommitReadingSeek() {
            if(!readingDrag||!ReadingDragValid())return;
            StopSlideshow();
            double start=dragPosition*(dragExtent-dragVisible);
            if(stripMode) {
                if(stripPlan.Count!=dragPageTops.Length-1)return;
                // Map the frozen pointer position to a page and a fraction within that page.
                int at=Array.BinarySearch(dragPageTops,start);
                if(at<0)at=~at-1;
                at=Math.Max(0,Math.Min(at,stripPlan.Count-1));
                double part=(start-dragPageTops[at])/(dragPageTops[at+1]-dragPageTops[at]);
                double target=dragPosition>=1?stripPlan.MaxScroll(StripViewportHeight()):
                    stripPlan.TopOf(at)+part*stripPlan.HeightOf(at);
                stripDirection=target>=stripScrollY?1:-1;
                stripQualityAction="ProgressDrag";
                StripScrollTo(target,false);
                return;
            }
            double center=start+dragVisible/2;
            int next=gridSide==1?(int)Math.Floor(center):(int)Math.Round(start);
            next=Math.Max(0,Math.Min(files.Length-1,next));
            if(gridSide!=1&&dragPosition>=1&&next+PageCount(next)<files.Length)
                next=files.Length-1;
            if(gridSide==1?next!=index:PageStart!=next||IsSample) {
                next=LeaveMarkedPage(next);
                if(next<0||next>=files.Length)return;
                samplePage=null;gridSelectionVisible=false;gridStart=next;
                direction=next>=index?1:-1;index=next;
                if(gridSide==1)SetReadingSeekTarget(next,center);
                Navigate(applyRotationFilter:true);
            } else if(gridSide==1) {
                SetReadingSeekTarget(next,center);
                ApplyReadingSeekPosition();
            }
        }

        void SetReadingSeekTarget(int page,double center) {
            readingSeekPath=files[page];
            readingSeekCenter=dragPosition<=0?0:dragPosition>=1?1:Unit(center-page);
        }

        void ApplyReadingSeekPosition() {
            if(readingSeekPath==null||readingSeekPath!=presentedPath||gridSide!=1||stripMode)return;
            readingSeekPath=null;
            double h=SingleReadingHeight(),vh=surface.ActualHeight;
            if(h<=0||vh<=0)return;
            double limit=Math.Max(0,(h-vh)/2);
            double pan=Math.Max(-limit,Math.Min(limit,(0.5-readingSeekCenter)*h));
            if(Math.Abs(surface.Pan.Y-pan)<0.0001)return;
            if(surface.FitMode)surface.RetainFitPlacement=true;
            surface.Pan=new Vector(surface.Pan.X,pan);
            surface.Refresh(true);
            if(surface.ViewAdjusted!=null)surface.ViewAdjusted();
        }
    }
}
