using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
namespace BlinkView {
    sealed partial class Viewer {
        int gridSide=1,gridEdge=2048,pdfGridEdge=2048,gridStart;
        bool mangaSpread;
        bool SeparatePages { get { return settings.SeparateFolders && catalogOptions.GroupDirectories; } }
        WeakReference<string[]> pairedList;
        byte[] authoredPairs;
        bool manualPairs;
        bool? authoredRtl;
        void EnsureBookLayout() {
            string[] last;
            if(pairedList!=null&&pairedList.TryGetTarget(out last)&&last==files)return;
            pairedList=new WeakReference<string[]>(files);
            authoredPairs=ArchiveSource.BookLayout(files,out authoredRtl);
            manualPairs=false;
        }
        byte[] BookPairs {
            get {
                if(gridSide!=GridModes.PairSide||IsSample||files.Length<2)return null;
                EnsureBookLayout();
                return manualPairs?null:authoredPairs;
            }
        }
        bool EffectiveMangaRtl {
            get {
                if(!settings.MangaAutoDirection||IsSample||gridSide!=GridModes.PairSide||files.Length<2)return settings.MangaRtl;
                EnsureBookLayout();
                return authoredRtl??settings.MangaRtl;
            }
        }
        int BookStart(int target,int fallback) {
            var groups=BookPairs;
            if(groups==null||target<0||target>=groups.Length)return fallback;
            if(groups[target]==0&&PageCount(target-1)==2)return target-1;
            return target;
        }
        bool SoloWideActive { get { return gridSide==GridModes.PairSide && settings.MangaSoloWide && !IsSample; } }
        bool IsWideAt(int fileIndex) {
            if(fileIndex<0 || fileIndex>=files.Length) return false;
            string path=files[fileIndex];
            Picture pic=null;
            if(fileIndex==index && surface.Picture!=null && PicturePath.Comparer.Equals(presentedPath,path))
                pic=surface.Picture;
            else if(loader!=null)
                pic=loader.GetAnyPreview(path);
            return pic!=null && MangaSpreadPlan.IsWide(pic.Width,pic.Height);
        }
        bool IsCurrentSpreadSingle() {
            if(files.Length==0)return false;
            int start=PageStart;
            if(BookPairs!=null)return PageCount(start)==1;
            return SoloWideActive&&IsWideAt(start);
        }
        int PreviousPageStart(int start) {
            if(BookPairs!=null)return BookStart(start-1,start-1);
            if(SoloWideActive) {
                return MangaSpreadPlan.PreviousStart(start,IsWideAt,(a,b)=>!SeparatePages || PicturePath.Comparer.Equals(Path.GetDirectoryName(files[a]),Path.GetDirectoryName(files[b])),true);
            }
            return FolderPages.Previous(files,start,GridModes.Cells(gridSide),SeparatePages);
        }
        int PageCount(int start) {
            if(IsSample && start==PageStart) return samplePage.Length;
            int baseCount=FolderPages.Count(files,start,GridModes.Cells(gridSide),SeparatePages);
            var groups=BookPairs;
            if(groups!=null&&baseCount>1&&groups[start]!=2)return 1;
            if(SoloWideActive) return MangaSpreadPlan.SpreadCount(start,baseCount,IsWideAt,true);
            return baseCount;
        }
        int PageStart { get { return Math.Max(0,Math.Min(gridStart,Math.Max(0,files.Length-1))); } }
        bool gridSelectionVisible;
        int gridSelectionPage=-1;
        string DisplayedSinglePath {get{return surface.Picture==null?null:presentedPath;}}

        string DisplayedGridPath(int slot,bool drawnOnly=false) {
            if(slot<0||slot>=PageCount(PageStart))return null;
            int at=PageIndex(slot);
            if(at<0||at>=files.Length)return null;
            string path=files[at];
            var image=at==index?surface:cellImages[slot];
            if(image.Picture==null||drawnOnly&&image.DrawnPicture==null)return null;
            string bound=at==index?presentedPath:cellPaths[slot];
            return PicturePath.Comparer.Equals(path,bound)?path:null;
        }

        string FocusedPicture() {
            if(stripMode) return index>=0&&index<files.Length?files[index]:null;
            if(gridSide>1)return DisplayedGridPath(TargetGridSlot(),true);
            return surface.DrawnPicture!=null&&PicturePath.Comparer.Equals(current,DisplayedSinglePath)?DisplayedSinglePath:null;
        }

        bool RequirePictureTarget(string path) {
            if(fileBusy||restoringWork||benchmarking)return false;
            if(path!=null) {
                if(stripMode&&PicturePath.Comparer.Equals(path,FocusedPicture()))return true;
                if(gridSide==1&&PicturePath.Comparer.Equals(path,FocusedPicture()))return true;
                if(gridSide>1)for(int slot=0;slot<PageCount(PageStart);slot++)
                    if(PicturePath.Comparer.Equals(path,DisplayedGridPath(slot,true)))return true;
            }
            if(gridSide>1&&!GridFocusActive&&path==null)
                Notice(I18n.T("請先左鍵點選一張圖片（或單按 Shift 顯示焦點框），再進行操作。"));
            else Notice(I18n.T("圖片尚未顯示，請稍候再操作。"));
            return false;
        }

        bool RequireSelection() {return RequirePictureTarget(FocusedPicture());}
        void SelectInPage(int dx,int dy) { ShowGridSelection();int slot=PageSlot(index);int next=PageNavigation.Select(slot,0,PageCount(PageStart),gridSide,dx,dy);JumpTo(PageIndex(next),false);RefreshGrid(); }
        void ShowGridSelection() { gridSelectionVisible=true;gridSelectionPage=PageStart; }
        readonly System.Collections.Generic.Stack<int> pageTrail=new System.Collections.Generic.Stack<int>();bool pageStepping;
        // A RAM hit can synchronously re-enter RefreshGrid via Fit, CommitLoadedPicture,
        // Request and Navigate. Bind the final page before returning to the dispatcher.
        int gridPageDepth;
        void BrowseGridPage(int delta) { ChangeGridPage(delta,false); }
        void SlideGridPair(int delta) {
            if(gridSide!=GridModes.PairSide||IsSample||files.Length<2)return;
            ChangeGridPage(delta,true);
        }
        void ChangeGridPage(int delta,bool slide) {
            CancelOppositeComicJump(delta);
            if(ActiveComics!=null&&(delta>0?PageStart+PageCount(PageStart)>=files.Length:PageStart==0)&&TryComicJump(Math.Sign(delta)))return;
            HideEmptyGridPicksForPaging();
            gridPageDepth++;
            try {
                if(slide)SlideGridPairCore(delta);
                else BrowseGridPageCore(delta);
            } finally {
                if(--gridPageDepth==0)RefreshGrid();
            }
        }
        void BrowseGridPageCore(int delta) {
            bool hadFocus=GridFocusActive;
            int oldSlot=TargetGridSlot();
            int oldCol=preferredFocusColumn;
            gridSelectionVisible=false;focusPath=null;preferredFocusColumn=-1;waitingFocusPage=-1;ForgetClick();
            bool leavingSample=IsSample;if(leavingSample) { gridStart=PageIndex(0);index=gridStart;samplePage=null; }
            int next=delta>0?PageStart+PageCount(PageStart):PreviousPageStart(PageStart);
            if(delta<0 && pageTrail.Count>0) {int old=pageTrail.Pop();if(old>=0 && old<PageStart) next=old;}
            if(next>=0 && next<files.Length) {if(delta>0) pageTrail.Push(PageStart);pageStepping=true;try {JumpTo(next);} finally {pageStepping=false;}}
            else if(leavingSample||rotationFilterHold.Count>0){direction=delta;Navigate(applyRotationFilter:true);}
            if(oldSlot>=0) {
                int count=PageCount(PageStart);
                if(count>0) {
                    int targetSlot=Math.Min(Math.Max(0,oldSlot),count-1);
                    preferredFocusColumn=oldCol>=0?oldCol:targetSlot%GridModes.Columns(gridSide);
                    if(hadFocus)SetGridFocus(targetSlot,keepColumn:true,waitForPage:true);
                    else hiddenGridTarget=files[PageIndex(targetSlot)];
                }
            }
        }
        void SlideGridPairCore(int delta) {
            int next=Math.Max(0,Math.Min(files.Length-1,PageStart+delta));
            if(next==PageStart)return;
            bool hadFocus=GridFocusActive;
            int oldSlot=TargetGridSlot();
            int oldCol=preferredFocusColumn;
            gridSelectionVisible=false;focusPath=null;preferredFocusColumn=-1;waitingFocusPage=-1;ForgetClick();
            // Explicit one-page adjustment takes precedence until leaving
            // the pair view or switching to another list.
            if(BookPairs!=null)manualPairs=true;
            pageTrail.Clear();pageStepping=true;
            try { direction=delta>=0?1:-1;gridStart=next;index=next;Navigate(applyRotationFilter:true); }
            finally { pageStepping=false; }
            if(oldSlot>=0) {
                int count=PageCount(PageStart);
                if(count>0) {
                    int targetSlot=Math.Min(Math.Max(0,oldSlot),count-1);
                    preferredFocusColumn=oldCol>=0?oldCol:targetSlot%GridModes.Columns(gridSide);
                    if(hadFocus)SetGridFocus(targetSlot,keepColumn:true,waitForPage:true);
                    else hiddenGridTarget=files[PageIndex(targetSlot)];
                }
            }
        }
        int returnGridSide,returnGridIndex,returnGridStart;
        bool inspectingGridPhoto,enteringGridSingle;
        int GridComparisonStart {
            get {
                if(!GridComparison.Supports(GridModes.Cells(gridSide)) || IsSample || slidePlaying || readingDrag ||
                   randomPriority || settings.LegacyWindow || !GridFit)return -1;
                int start=PageStart;
                return PageCount(start)==GridModes.Cells(gridSide)?start:-1;
            }
        }
        string returnGridSelected,returnGridFirst,returnGridFocus;
        int returnGridFocusColumn;string[] returnSample,returnGridBases;
        GridViewportBookmark returnGridViewport;
        void ClearGridReturn() { gridSelectionVisible=false;returnGridSide=0;returnSample=returnGridBases=null;returnGridSelected=null;returnGridFirst=returnGridFocus=null;returnGridViewport=null; }
        void EnterGridSingle(int target) {
            if(gridSide<=1||fileBusy||benchmarking||target<0||target>=files.Length)return;
            // Save every cell before changing the selected surface or starting a load.
            returnGridViewport=CaptureGridViewportBookmark();
            recentGridSide=gridSide;returnGridSide=gridSide;returnGridIndex=target;returnGridStart=PageStart;returnGridSelected=files[target];
            // Capture the exact cell keys before samplePage and GridEdge change. No pixel references.
            returnGridBases=PdfSource.IsEntry(returnGridSelected)?null:VisiblePage().Select(p=>gridEdge+"|"+p).ToArray();
            int focus=GridFocusSlot();returnGridFocus=focus>=0?files[PageIndex(focus)]:null;returnGridFocusColumn=preferredFocusColumn;
            returnGridFirst=files[PageStart];returnSample=samplePage==null?null:(string[])samplePage.Clone();samplePage=null;
            if(target!=index)direction=target>index?1:-1;
            index=target;
            inspectingGridPhoto=!PdfSource.IsEntry(returnGridSelected);
            SetGridSide(1);
        }
        void ToggleSingleGrid() {
            if(fileBusy || benchmarking || index<0) return;
            if(gridSide>1) {
                int slot=TargetGridSlot();if(slot>=0)EnterGridSingle(PageIndex(slot));
            } else {
                int side=returnGridSide>1?returnGridSide:GridModes.Cycle(1,false,settings.GridModes);if(side==1) return;
                bool moved=returnGridSide>1&&!PicturePath.Comparer.Equals(files[index],returnGridSelected);
                int first=Array.FindIndex(files,p=>PicturePath.Comparer.Equals(p,returnGridFirst));
                int start=first>=0?first:Math.Min(returnGridStart,Math.Max(0,files.Length-1));
                var restored=SamplePages.Surviving(returnSample,files);
                if(restored!=null&&!restored.Contains(files[index],PicturePath.Comparer))restored=null;
                var restoredFocus=moved?files[index]:returnGridFocus;
                int restoredColumn=returnGridFocusColumn;
                var restoredViewport=returnGridViewport;
                if(restored!=null&&restored.Length>0) {
                    start=Array.IndexOf(files,restored[0]);

                } else if(index<start||index>=start+FolderPages.Count(files,start,GridModes.Cells(side),SeparatePages)) {
                    start=FolderPages.Containing(files,index,GridModes.Cells(side),SeparatePages);
                }
                // The keyboard and double-click both return here. Only count a
                // drawn single that stayed on the selected photo.
                if(GridComparison.Supports(GridModes.Cells(side))) {
                    bool inspected=inspectingGridPhoto && !moved && returnSample==null && !awaitingPicture &&
                        surface.Picture!=null && surface.DrawnPicture==surface.Picture &&
                        PicturePath.Comparer.Equals(returnGridSelected,DisplayedSinglePath);
                    loader.InspectedGridPhoto(start,inspected?index-start:-1);
                }
                ClearGridReturn();
                SetGridSide(side,start,restored,restoredViewport);
                if(IsReadingSlot(PageSlot(index))) {
                    hiddenGridTarget=files[index];
                    restoredFocus=null;
                }
                focusPath=restoredFocus;
                if(GridFocusSlot()<0)focusPath=restoredFocus==null?null:files[index];
                preferredFocusColumn=moved?PageSlot(index)%GridModes.Columns(side):restoredColumn;
                if(!moved&&restoredViewport!=null)foreach(string path in restoredViewport.PageTrail.Reverse()) {
                    int at=Array.FindIndex(files,p=>PicturePath.Comparer.Equals(p,path));
                    if(at>=0)pageTrail.Push(at);
                }
                UpdatePickMarks();
            }
        }
        Grid imageHost;
        readonly Grid contactSheet=new Grid { Visibility=Visibility.Collapsed };
        readonly Grid[] cellHosts=new Grid[36];
        readonly ImageSurface[] cellImages=new ImageSurface[36];
        readonly Button[] pickChecks=new Button[36];
        readonly Border[] cellBorders=new Border[36];
        readonly OverlayText[] cellLabels=new OverlayText[36],cellMessages=new OverlayText[36];
        readonly string[] cellPaths=new string[36];
        readonly bool[] cellFailed=new bool[36];
        // Slot lifetime only. Use exact path identity, including case-sensitive
        // archive entries. Decorations and decoded animation state stay live.
        sealed class GridFileInfo {
            internal readonly string Path,Name;
            internal readonly bool MayAnimate,BookPage;
            internal GridFileInfo(string path,string name,bool bookPage) {
                Path=path;Name=name;MayAnimate=AnimatedDecoder.IsAnimationName(name);BookPage=bookPage;
            }
        }
        readonly GridFileInfo[] gridFiles=new GridFileInfo[36];
        GridFileInfo GridFile(int slot,string path) {
            var item=gridFiles[slot];
            if(item==null||!Object.ReferenceEquals(item.Path,path)) {
                bool book;
                string name=ReadingItemName(path,true,out book);
                gridFiles[slot]=item=new GridFileInfo(path,name,book);
            }
            return item;
        }
        readonly DispatcherTimer gridPoll=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(120) };
        readonly DispatcherTimer gridResize=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(100) };
        int gridRefreshQueued;
        void QueueGridRefresh() {
            if(gridClosed||gridSide<=1)return;
            if(System.Threading.Interlocked.Exchange(ref gridRefreshQueued,1)!=0)return;
            if(!Dispatcher.HasShutdownStarted)
                Dispatcher.BeginInvoke(DispatcherPriority.Render,new Action(()=>{
                    System.Threading.Interlocked.Exchange(ref gridRefreshQueued,0);
                    if(!gridClosed&&gridSide>1)RefreshGrid();
                }));
        }
        bool gridUpdating,gridClosed;
        int GridEdge { get {
            if(gridSide!=1)return PdfSource.IsEntry(current)?pdfGridEdge:gridEdge;
            return photoScreen!=null && SinglePhotoView?photoScreen.Edge:previewEdge;
        } }
        void InitializeGrid(Grid stage) {
            InitializeGridRenderer();imageHost=stage; stage.Children.Add(contactSheet);
            for(int n=0;n<36;n++) {
                int slot=n;
                var cell=new Grid { Background=Brushes.Transparent,ClipToBounds=true };
                var image=new ImageSurface {DisplayColors=photoDisplay,GridRenderer=gridGpu,ComicMode=ClarityMode}; cellImages[n]=image;cellHosts[n]=cell;
                cell.Children.Add(image);
                var tick=CreatePickCheck();
                tick.Tag=slot;
                tick.Click+=delegate {
                    string path=DisplayedGridPath(slot,true);
                    if(!RequirePictureTarget(path))return;
                    CancelSelectionGesture();
                    TogglePick(path);
                    UpdatePickMarks();
                };
                pickChecks[n]=tick;cell.Children.Add(tick);Panel.SetZIndex(tick,4);
                cell.MouseEnter+=delegate {
                    if(gridSide<2||dragging)return;
                    string path=DisplayedGridPath(slot);
                    ShowPickCheck(tick,path,path!=null&&picked.Contains(path),true);
                };
                cell.MouseLeave+=delegate {
                    if(gridSide<2||dragging)return;
                    string path=DisplayedGridPath(slot);
                    ShowPickCheck(tick,path,path!=null&&picked.Contains(path),false);
                };
                var label=new OverlayText { Foreground=Brushes.LightGray,FontSize=12,Margin=new Thickness(6),VerticalAlignment=VerticalAlignment.Top,TextWrapping=TextWrapping.Wrap,IsHitTestVisible=false };
                var message=new OverlayText { Foreground=Brushes.Gray,FontSize=12,Margin=new Thickness(8),HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.Wrap,IsHitTestVisible=false };
                cellLabels[n]=label;cellMessages[n]=message;cell.Children.Add(label);cell.Children.Add(message);
                Panel.SetZIndex(label,2);Panel.SetZIndex(message,2);
                var border=new Border { BorderThickness=new Thickness(1),Margin=new Thickness(1),Child=cell,BorderBrush=Brushes.Transparent };
                cellBorders[n]=border;contactSheet.Children.Add(border);
                cell.PreviewMouseRightButtonUp+=delegate(object sender,MouseButtonEventArgs e) {
                    if(suppressNextRightMenu) {suppressNextRightMenu=false;e.Handled=true;return;}
                    if(gridSide>1&&slot<PageCount(PageStart)) {e.Handled=true;ShowPictureMenu(slot);}
                };
                cell.PreviewMouseLeftButtonDown+=delegate(object sender,MouseButtonEventArgs e) {if(!tick.IsMouseOver)GridPickDown(slot,e);};
                cell.PreviewMouseDown+=(sender,e)=>GridPanStart(slot,e);
                cell.PreviewMouseWheel+=(sender,e)=>GridZoom(slot,e);
                image.SizeChanged+=delegate {
                    if(!image.FitMode&&image.Picture!=null&&image.IsVisible)ApplyCellViewport(slot,image,GridViewport);
                    else if(gridSide>1&&image.FitMode&&image.Picture!=null&&image.IsVisible)MatchGridDisplay(image,cellPaths[slot]);
                };
            }
            surface.SizeChanged+=delegate {
                if(gridSide>1&&surface.FitMode&&HasPresentedView)MatchGridDisplay(surface,presentedPath);
            };
            InitializeSelection(stage);
            InitializeGridView();
            contactSheet.PreviewMouseWheel+=delegate(object sender,MouseWheelEventArgs e) {
                if((Keyboard.Modifiers&ModifierKeys.Control)!=0||e.RightButton==MouseButtonState.Pressed)return;
                e.Handled=true;
                if(fileBusy||benchmarking||restoringWork||e.Delta==0)return;
                StopGridPan();
                CancelSelectionGesture();Browse(e.Delta>0?-1:1);
            };
            gridPoll.Tick+=delegate { RefreshGrid(); };
            // SizeChanged on each ImageSurface immediately rescales the current
            // bitmap through WPF. Only submit a new decode plan after resize.
            stage.SizeChanged+=delegate {
                if(gridSide<=1)return;
                gridResize.Stop();
                if(current==null||PdfSource.IsEntry(current))UpdateGridSize();
                else gridResize.Start();
            };
            gridResize.Tick+=delegate {gridResize.Stop();UpdateGridSize();};
        }
        void UpdateGridSize() {
            if(gridClosed||gridSide<=1||WindowState==WindowState.Minimized)return;
            int old=GridEdge;
            ChooseGridEdge();
            if(old!=GridEdge&&current!=null)Request(false);
        }
        void ChooseGridEdge() {
            double pixels=Math.Max(imageHost.ActualWidth/GridModes.Columns(gridSide),imageHost.ActualHeight/GridModes.Rows(gridSide))*surface.DeviceScale;
            gridEdge=GridPlan.PreviewEdge(pixels);
            pdfGridEdge=Math.Max(256,Math.Min(8192,(int)Math.Ceiling(pixels/128)*128));
        }
        bool restoreCycleFocus;
        void CycleGrid(bool reverse) {
            int side=GridModes.Cycle(gridSide,reverse,settings.GridModes);
            if(side==gridSide||fileBusy||benchmarking)return;
            bool showFocus=gridSide>1?GridFocusActive:restoreCycleFocus;
            bool fromSample=IsSample;
            int target;
            if(gridSide>1) {
                int slot=KeyboardGridSingleSlot();
                target=slot>=0?PageIndex(slot):(fromSample?PageIndex(0):index);
            } else {
                target=index;
            }
            if(viewingMarks&&pendingUnmarks.Count>0)target=LeaveMarkedPage(target);
            if(target<0&&files.Length>0)return;
            CancelSelectionGesture();
            restoreCycleFocus=side==1&&showFocus&&target>=0;
            index=target;
            samplePage=null;
            ClearGridReturn();
            SetGridSide(side,FolderPages.Containing(files,index,GridModes.Cells(side),SeparatePages));
            if(side>1&&showFocus&&index>=0)SetGridTarget(PageSlot(index));
            if(fromSample)Notice(I18n.T("已回到連續瀏覽"));
        }
        void SetGridSide(int side,int? pageStart=null,string[] samples=null,GridViewportBookmark restoredViewport=null) {
            if(fileBusy || benchmarking || side==gridSide) return;
            // Transfer the inspected frame before leaving the single view.
            // A grid cell itself still uses only the smaller preview.
            if(gridSide==1 && side>1 && rawOwner!=null)ReleaseRawInspection(returningToGrid:true);
            gridPagingHidesEmptyPicks=false;gridPickAnchor=null;
            gridResize.Stop();
            if(stripMode && side>1) ExitStripMode(false,false);
            ClearGridViewport();
            fitAfterUnlock=false;
            if(side>1)restoreCycleFocus=false;
            StopSlideshow();pageTrail.Clear();gridSelectionVisible=false;focusPath=null;preferredFocusColumn=-1;waitingFocusPage=-1;gridSide=side;gridStart=pageStart??Math.Max(0,index);if(pageStart.HasValue)samplePage=samples;surface.FillMode=false;ChooseGridEdge();
            if(side==GridModes.PairSide&&!IsSample)gridStart=BookStart(index,gridStart);
            if(side!=GridModes.PairSide&&(side!=1||returnGridSide!=GridModes.PairSide))manualPairs=false;
            StopAnimation();
            if(side>1) recentGridSide=side;
            surface.GridRenderer=side==1?null:gridGpu;
            surface.RefitOnGridExit=side==1 && index>=0 && index<files.Length &&
                !stripMode && viewLock==null && !PdfSource.IsEntry(files[index]);
            gridGpu.PageChanged(-1);
            if(side==1)gridGpu.Reset();
            if(side==1) {
                Array.Clear(gridFiles,0,gridFiles.Length);
                DetachSelected();imageHost.Children.Insert(0,surface);contactSheet.Visibility=Visibility.Collapsed;gridPoll.Stop();
                for(int i=0;i<36;i++) { cellImages[i].Picture=null;cellImages[i].AnimationFrame=null;cellImages[i].ReleaseFastView();cellPaths[i]=null; }
                ChoosePreviewEdge();
            } else {
                int rows=GridModes.Rows(side),cols=GridModes.Columns(side),cells=GridModes.Cells(side);
                contactSheet.RowDefinitions.Clear();contactSheet.ColumnDefinitions.Clear();
                for(int i=0;i<rows;i++) contactSheet.RowDefinitions.Add(new RowDefinition());
                for(int i=0;i<cols;i++) contactSheet.ColumnDefinitions.Add(new ColumnDefinition());
                for(int i=0;i<36;i++) { Grid.SetRow(cellBorders[i],i/cols);Grid.SetColumn(cellBorders[i],i%cols);Grid.SetColumnSpan(cellBorders[i],1);cellBorders[i].Visibility=i<cells?Visibility.Visible:Visibility.Collapsed; }
                contactSheet.Visibility=Visibility.Visible;
            }
            if(side>1)RestoreGridViewportBookmark(restoredViewport);
            ApplyPairSpreadLayout();
            if(index>=0) {
                enteringGridSingle=side==1;
                try {Navigate();if(side==1 && awaitingPicture)surface.Fit();}
                finally {enteringGridSingle=false;}
            } else RefreshGrid();
            UpdateChrome();
            Notice(side==1?I18n.T("單張模式"):I18n.T(GridModes.ShortLabel(side))+" · "+I18n.T("雙擊往返 · X 切換"));
        }
        void DetachSelected() { var parent=surface.Parent as Panel;if(parent!=null) parent.Children.Remove(surface); }
        void PrepareGridSelection() {
            if(gridSide==1) return;
            StopGridPan();
            if(PageSlot(index)<0) { samplePage=null;gridStart=index;gridSelectionVisible=false; }
            int slot=PageSlot(index);
            if(slot<0 || slot>=36) return;
            if(surface.Parent!=cellHosts[slot]) { DetachSelected();cellHosts[slot].Children.Insert(0,surface); }
            surface.Picture=null;surface.ReleaseFastView();
            // A synchronous hit must already see the new page's viewport.
            if(gridPageDepth!=0)ResetGridViewOnPageChange();
            else RefreshGrid();
        }
        void RefreshGrid() {
            if(gridPageDepth!=0 || WindowState==WindowState.Minimized || gridClosed || gridSide==1 || gridUpdating || loader==null) return;
            gridUpdating=true;
            try {
                bool waitingForPreview=false;
                int edge=GridEdge;
                // If a newly decoded wide page split the pair, keep the selected page visible.
                if(SoloWideActive && index==PageStart+1 && PageCount(PageStart)==1)gridStart=index;
                ApplyPairSpreadLayout();
                int start=PageStart;
                gridGpu.PageChanged(start);
                int count=PageCount(start);
                bool resetViewport=ResetGridViewOnPageChange();
                List<KeyValuePair<string,int>> details=GridFit||gridDetailDelay.IsEnabled||
                    gridPanSlot>=0||sequentialHeld||randomHeld?null:new List<KeyValuePair<string,int>>();
                if(start!=gridSelectionPage) gridSelectionVisible=false;
                for(int slot=0;slot<36;slot++) {
                    bool used=slot<count;
                    int mapped=used?PageIndex(slot):-1;
                    string path=mapped>=0?files[mapped]:null;used=path!=null;
                    var image=cellImages[slot];
                    bool changed=!PicturePath.Comparer.Equals(cellPaths[slot],path);
                    if(changed) { image.Picture=null;image.AnimationFrame=null;image.Rotation=ViewTurns(path)*90;image.ReleaseFastView();cellPaths[slot]=path; }
                    if(used&&(image.Rotation!=ViewTurns(path)*90||image.FlipHorizontal!=stripMirrors.Contains(path))) {
                        image.Rotation=ViewTurns(path)*90;image.FlipHorizontal=stripMirrors.Contains(path);image.Refresh();
                    }
                    bool selected=used && mapped==index;
                    bool focused=!GridFocusWaiting && used && (focusPath!=null?PicturePath.Comparer.Equals(path,focusPath):selected&&gridSelectionVisible);
                    // Catalog sorting may move the selected path without calling Navigate.
                    if(selected && surface.Parent!=cellHosts[slot]) {
                        DetachSelected();cellHosts[slot].Children.Insert(0,surface);
                        if(HasPresentedView)ApplyCellViewport(slot,surface,GridViewport);
                    }
                    image.Visibility=selected?Visibility.Collapsed:Visibility.Visible;
                    cellBorders[slot].BorderBrush=GridFrameBrush(path,focused);
                    double topOffset=InfoVisible && slot<GridModes.Columns(gridSide)?Math.Max(28,infoPanel.ActualHeight+12):6;
                    cellLabels[slot].Margin=new Thickness(42,topOffset,6,6);
                    pickChecks[slot].Margin=new Thickness(8,slot==0&&InfoVisible?Math.Max(8,infoPanel.ActualHeight+8):8,0,0);
                    cellFailed[slot]=false;
                    if(!used)gridFiles[slot]=null;
                    cellLabels[slot].Text=used?MarkPrefix(path)+GridFile(slot,path).Name:"";
                    cellLabels[slot].Foreground=infoMode==1?Brushes.Lime:Brushes.LightGray;
                    cellLabels[slot].Visibility=CellInfoVisible?Visibility.Visible:Visibility.Collapsed;
                    if(!used) {ShowPickCheck(pickChecks[slot],null,false);image.Picture=null;image.AnimationFrame=null;image.ReleaseFastView();cellMessages[slot].Text="";image.InvalidateVisual();continue; }
                    if(!selected) {
                        Picture picture=loader.GetPreview(path,edge);
                        // During a layout switch the old slot may belong to another
                        // file. Only borrow a raster indexed by the new path.
                        bool pending=picture==null;
                        if(pending&&GridFit&&!PdfSource.IsEntry(path)) {
                            if(image.Picture==null)picture=loader.GetAnyPreview(path);
                            waitingForPreview=true;
                        }
                        // Compare the actual display candidate before replacing a cell.
                        // Rebinding the nominal grid level on each refresh drops its GPU texture.
                        if(!resetViewport&&image.Picture!=null&&picture!=null&&
                            image.Picture.Width==picture.Width&&image.Picture.Height==picture.Height)
                            picture=GridDisplayPicture(image,path,picture);
                        if(picture!=null&&!Object.ReferenceEquals(image.Picture,picture)&&
                            (GridFit||image.Picture==null||picture.Bytes>=image.Picture.Bytes)) {
                            image.Picture=picture;
                            ApplyCellViewport(slot,image,GridViewport,pending);
                        } else if(resetViewport&&image.Picture!=null)ApplyCellViewport(slot,image,GridViewport);
                        bool settingsChanged=image.ScalingMode!=surface.ScalingMode || image.FlowFirst!=surface.FlowFirst || image.FastEnabled!=surface.FastEnabled || image.FastStrength!=surface.FastStrength;
                        image.ScalingMode=surface.ScalingMode;image.FlowFirst=surface.FlowFirst;image.FastEnabled=surface.FastEnabled;image.FastStrength=surface.FastStrength;
                        if(image.FastEnabled&&image.Picture!=null&&!image.HasFastWindow)image.InitializeFast(new System.Windows.Interop.WindowInteropHelper(this).Handle);
                        if(settingsChanged) image.InvalidateVisual();
                    } else {
                        image.Picture=null;image.AnimationFrame=null;image.ReleaseFastView();
                        if(resetViewport&&HasPresentedView)ApplyCellViewport(slot,surface,GridViewport);
                    }
                    string visiblePath=DisplayedGridPath(slot);
                    if(visiblePath!=null)RefineGridPicture(selected?surface:image,visiblePath,count,details);
                    if(!dragging)ShowPickCheck(pickChecks[slot],visiblePath,visiblePath!=null&&picked.Contains(visiblePath),cellHosts[slot].IsMouseOver);
                    string failure=loader.PreviewError(path,edge);
                    bool failed=failure.Length>0||(selected&&pageLoadErrorPath==path&&!awaitingPicture);
                    cellFailed[slot]=visiblePath==null&&failed;
                    waitingForPreview|=visiblePath==null&&!failed;
                    cellMessages[slot].Text=visiblePath!=null?"":failed?I18n.T("無法載入 · 可重試"):I18n.T("載入中");
                    cellMessages[slot].Visibility=visiblePath==null?Visibility.Visible:Visibility.Collapsed;
                }
                if(details!=null&&details.Count>0) {
                    string focus=GridFocusActive?files[PageIndex(GridFocusSlot())]:null;
                    loader.QueueGridDetails(details.OrderBy(pair=>pair.Key==gridDetailPriority?0:pair.Key==focus?1:2));
                }
                if(waitingForPreview&&loader.VisibleWorkPending) gridPoll.Start();
                else gridPoll.Stop();
            } finally { gridUpdating=false; }
            SyncGridAnimations();
            UpdateRetryActions();
        }
        void RetryGridFast() {
            var active=cellImages.Where(i=>i!=null&&(i.HasFastWorker||i.FastFailed)).ToArray();
            surface.SuspendFast();foreach(var image in active) image.SuspendFast();
            surface.RetryFast();foreach(var image in active) image.RetryFast();
        }
        void ApplyPairSpreadLayout() {
            if(gridSide==GridModes.PairSide) {
                bool soloWide=IsCurrentSpreadSingle();
                var layout=MangaSpreadPlan.ComputeLayout(mangaSpread,EffectiveMangaRtl,soloWide);
                Grid.SetRow(cellBorders[0],0); Grid.SetColumn(cellBorders[0],layout.Slot0Column); Grid.SetColumnSpan(cellBorders[0],layout.Slot0ColumnSpan);
                cellBorders[0].Visibility=Visibility.Visible;
                Grid.SetRow(cellBorders[1],0); Grid.SetColumn(cellBorders[1],layout.Slot1Column); Grid.SetColumnSpan(cellBorders[1],1);
                cellBorders[1].Visibility=layout.Slot1Visible?Visibility.Visible:Visibility.Collapsed;
                if(layout.SeamlessCenter) {
                    if(layout.Slot0Column==1) {
                        cellBorders[0].Margin=new Thickness(0,1,1,1);
                        cellBorders[0].BorderThickness=new Thickness(0,1,1,1);
                        cellBorders[1].Margin=new Thickness(1,1,0,1);
                        cellBorders[1].BorderThickness=new Thickness(1,1,0,1);
                    } else {
                        cellBorders[0].Margin=new Thickness(1,1,0,1);
                        cellBorders[0].BorderThickness=new Thickness(1,1,0,1);
                        cellBorders[1].Margin=new Thickness(0,1,1,1);
                        cellBorders[1].BorderThickness=new Thickness(0,1,1,1);
                    }
                } else {
                    cellBorders[0].Margin=new Thickness(1);
                    cellBorders[0].BorderThickness=new Thickness(1);
                    cellBorders[1].Margin=new Thickness(1);
                    cellBorders[1].BorderThickness=new Thickness(1);
                }
                int oldAlign0=cellImages[0].HorizontalAlign;
                int oldAlign1=cellImages[1].HorizontalAlign;
                int oldSurfAlign=surface.HorizontalAlign;
                int selSlot=PageSlot(index);
                cellImages[0].HorizontalAlign=layout.Slot0HorizontalAlign;
                cellImages[1].HorizontalAlign=layout.Slot1HorizontalAlign;
                surface.HorizontalAlign=selSlot==0?layout.Slot0HorizontalAlign:(selSlot==1?layout.Slot1HorizontalAlign:0);
                if(surface.HorizontalAlign!=oldSurfAlign && surface.Picture!=null) {
                    if(surface.FitMode) surface.Fit(surface.FillMode); else surface.Refresh();
                }
                if(cellImages[0].HorizontalAlign!=oldAlign0 && cellImages[0].Picture!=null) {
                    if(cellImages[0].FitMode) cellImages[0].Fit(cellImages[0].FillMode); else cellImages[0].Refresh();
                }
                if(cellImages[1].HorizontalAlign!=oldAlign1 && cellImages[1].Picture!=null) {
                    if(cellImages[1].FitMode) cellImages[1].Fit(cellImages[1].FillMode); else cellImages[1].Refresh();
                }
            } else {
                for(int i=0;i<36;i++) {
                    Grid.SetColumnSpan(cellBorders[i],1);
                    cellImages[i].HorizontalAlign=0;
                    cellBorders[i].Margin=new Thickness(1);
                    cellBorders[i].BorderThickness=new Thickness(1);
                }
                surface.HorizontalAlign=0;
            }
        }
        void ToggleMangaSpread() {
            if(fileBusy||benchmarking) return;
            if(stripMode) ExitStripMode(false,false);
            if(gridSide!=GridModes.PairSide) {
                int slot=TargetGridSlot();
                if(slot>=0)index=PageIndex(slot);
                mangaSpread=true;
                if(files.Length>0 && index>=0) {
                    ClearGridReturn();
                    int start=FolderPages.Containing(files,index,GridModes.Cells(GridModes.PairSide),SeparatePages);
                    if(settings.MangaSoloWide&&start<index&&(IsWideAt(start)||IsWideAt(index)))start=index;
                    SetGridSide(GridModes.PairSide,start);
                    hiddenGridTarget=current;
                }
                Notice(I18n.T(EffectiveMangaRtl
                    ?"已開啟 2×1 漫畫右至左無縫跨頁（右頁在前、中縫貼合；Ctrl+←/→ 微調單頁）"
                    :"已開啟 2×1 雙頁左至右無縫跨頁（左頁在前、中縫貼合；Ctrl+←/→ 微調單頁）"));
                return;
            }
            mangaSpread=!mangaSpread;
            ApplyPairSpreadLayout();
            RefreshGrid();
            if(surface.FitMode) surface.Fit(surface.FillMode); else surface.Refresh();
            for(int i=0;i<2;i++) if(cellImages[i].Picture!=null) { if(cellImages[i].FitMode) cellImages[i].Fit(cellImages[i].FillMode); else cellImages[i].Refresh(); }
            Notice(I18n.T(mangaSpread
                ?(EffectiveMangaRtl?"已切換為漫畫右至左無縫跨頁（右頁在前、中縫貼合）":"已切換為雙頁左至右無縫跨頁（左頁在前、中縫貼合）")
                :"已關閉雙頁無縫"));
        }
        void SetMangaRtl(bool rtl) {
            if(gridSide!=GridModes.PairSide)return;
            settings.MangaRtl=rtl;
            settings.MangaAutoDirection=false;
            UpdateMangaDirection();
        }
        void AutoMangaDirection() {
            if(gridSide!=GridModes.PairSide)return;
            settings.MangaAutoDirection=true;
            UpdateMangaDirection();
        }
        void UpdateMangaDirection() {
            bool rtl=EffectiveMangaRtl;
            ApplyPairSpreadLayout();
            RefreshGrid();
            if(surface.FitMode) surface.Fit(surface.FillMode); else surface.Refresh();
            for(int i=0;i<2;i++) if(cellImages[i].Picture!=null) { if(cellImages[i].FitMode) cellImages[i].Fit(cellImages[i].FillMode); else cellImages[i].Refresh(); }
            Notice(I18n.T(rtl?"已切換為右頁先（日式漫畫：右 → 左）":"已切換為左頁先（歐美漫畫／畫冊：左 → 右）"));
            SaveMenuSettings();
        }
        void ToggleMangaSoloWide() {
            if(gridSide!=GridModes.PairSide||IsSample)return;
            settings.MangaSoloWide=!settings.MangaSoloWide;
            pageTrail.Clear();
            ApplyPairSpreadLayout();
            RefreshGrid();
            if(surface.FitMode) surface.Fit(surface.FillMode); else surface.Refresh();
            for(int i=0;i<2;i++) if(cellImages[i].Picture!=null) { if(cellImages[i].FitMode) cellImages[i].Fit(cellImages[i].FillMode); else cellImages[i].Refresh(); }
            UpdateStatus();
            Notice(I18n.T(settings.MangaSoloWide?"已開啟橫圖自動獨佔整屏（雙頁跨頁圖）":"已關閉橫圖自動獨佔整屏"));
            SaveMenuSettings();
        }
        void SetPdfThemeScope(int scope) {
            scope=Math.Max(0,Math.Min(1,scope));
            settings.PdfThemeScope=scope;
            PdfSource.ThemeScope=scope;
            ReloadPdfReadingPages();
            Notice(I18n.T(scope==0?"PDF 配色套用範圍：僅一般文件頁（不影響純圖漫畫）":"PDF 配色套用範圍：全部 PDF 頁（含純圖掃描漫畫）"));
            SaveMenuSettings();
        }
        void ReloadPdfReadingPages(string document=null) {
            // Retire in-flight renders before dropping the cached PDF frames.
            loader.Reset(false);
            version=loader.RequestGeneration;
            if(document==null)loader.InvalidateMatching(PdfSource.IsEntry);
            else loader.InvalidateMatching(path=>IsPdfPageOf(path,document));
            RefreshPdfPages(true);
        }
        void RefreshPdfPages(bool reloadSelection=false) {
            ClearPdfZoomRender();
            if(files.Length==0) return;
            if(stripMode) {
                if(reloadSelection||files.Any(PdfSource.IsEntry)) { RequestStripWindow(true); QueueStripRefresh(); }
                return;
            }
            if(gridSide>1) {
                if(VisiblePage().Any(PdfSource.IsEntry)) {
                    for(int i=0;i<cellImages.Length;i++) {
                        if(cellPaths[i]!=null && PdfSource.IsEntry(cellPaths[i])) {
                            cellImages[i].Picture=null;
                            cellImages[i].AnimationFrame=null;
                            cellImages[i].ReleaseFastView();
                        }
                    }
                    detailPath=null;
                }
                if(current!=null&&(reloadSelection||PdfSource.IsEntry(current)))Request(false);
                else RefreshGrid();
                return;
            }
            if(current!=null && PdfSource.IsEntry(current)) {
                detailPath=null;
                Request(false);
            } else if(reloadSelection&&current!=null)Request(detailPath==current);
        }
        void CloseGrid() { gridClosed=true;gridResize.Stop();gridPoll.Stop();StopGridAnimations();foreach(var image in cellImages) if(image!=null) image.CloseFast(); }
    }
}
