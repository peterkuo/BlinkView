using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading;
using System.Windows.Data;
using System.Windows.Media.Imaging;
using System.Linq;
using System.Threading.Tasks;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace BlinkView {
 sealed partial class Viewer {
  HashSet<string> picked = new HashSet<string>(PicturePath.Comparer);
  readonly Dictionary<string,FileStamp> pickedCopyStamps=new Dictionary<string,FileStamp>(PicturePath.Comparer);
  string anchor;
  string[] selectionCatalog,scopeFiles,scopeCatalog,scopeSource;
  string[] sourcePaths,viewPaths,viewCatalogPaths;
  HashSet<string> sourceSet,viewSet,viewCatalogSet;
  int pickVersion,scopePickVersion=-1;
  PickScope pickScope;
  Rect dragBounds;
  WorkSnapshot mother;
  readonly PickRound pickRound=new PickRound();
  PickBrowseMode pickBrowseMode;
  bool inSubset {get{return pickBrowseMode!=PickBrowseMode.Source;}}
  string[] PickSource {get{return mother==null?catalogFiles:mother.Catalog;}}
  Window pickedReviewWindow;
  PickedWindowPlacement pickedWindowPlacement;
  Action refreshPickedWindow;
  bool pickedWindowRefreshQueued;
  bool displayFullPickPaths;
  readonly Button pickButton = new Button();
  readonly Button returnToListButton = new Button();
  readonly Border selectionBox = new Border { BorderBrush=Brushes.Gold, BorderThickness=new Thickness(1), Background=new SolidColorBrush(Color.FromArgb(48,255,215,0)), IsHitTestVisible=false };
  Canvas selectionCanvas;
  Button singlePickCheck;

  static readonly Brush PickUncheckedBg=MakeFrozenBrush(Color.FromArgb(165,16,20,28));
  static readonly Brush PickUncheckedBorder=MakeFrozenBrush(Color.FromArgb(190,255,255,255));
  static Brush MakeFrozenBrush(Color c) { var b=new SolidColorBrush(c); b.Freeze(); return b; }

  static Button CreatePickCheck() {
   var template=new ControlTemplate(typeof(Button));
   var bd=new FrameworkElementFactory(typeof(Border));
   bd.SetValue(Border.CornerRadiusProperty,new CornerRadius(14));
   bd.SetValue(Border.BackgroundProperty,new TemplateBindingExtension(Control.BackgroundProperty));
   bd.SetValue(Border.BorderBrushProperty,new TemplateBindingExtension(Control.BorderBrushProperty));
   bd.SetValue(Border.BorderThicknessProperty,new TemplateBindingExtension(Control.BorderThicknessProperty));
   var cp=new FrameworkElementFactory(typeof(ContentPresenter));
   cp.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Center);
   cp.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
   bd.AppendChild(cp);
   template.VisualTree=bd;
   return new Button {
    Content="✓",Foreground=Brushes.Black,Background=Brushes.Gold,BorderBrush=Brushes.Gold,
    FontSize=15,FontWeight=FontWeights.Bold,
    Width=28,Height=28,Margin=new Thickness(8,8,0,0),BorderThickness=new Thickness(1.5),
    Focusable=false,Cursor=Cursors.Hand,Template=template,
    HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top,
    Visibility=Visibility.Collapsed,IsHitTestVisible=false
   };
  }

  void ShowPickCheck(Button check,string path,bool isChecked,bool hovered=false) {
   bool show=path!=null&&!idleCursorHidden&&(isChecked||
    (!pointerIdle&&!gridPagingHidesEmptyPicks&&(inSubset||hovered)&&!IsReadingSlot(check.Tag is int?(int)check.Tag:-1)));
   check.Visibility=show?Visibility.Visible:Visibility.Collapsed;
   check.IsHitTestVisible=show;
   if(isChecked) {
    check.Background=Brushes.Gold;
    check.BorderBrush=Brushes.Gold;
    check.Foreground=Brushes.Black;
    check.Content="✓";
   } else {
    check.Background=PickUncheckedBg;
    check.BorderBrush=PickUncheckedBorder;
    check.Foreground=Brushes.White;
    check.Content="";
   }
   check.ToolTip=path!=null?I18n.T(isChecked?"取消勾選":"勾選這張"):null;
  }

  void TogglePick(string path) {
   anchor=path;
   if(picked.Add(path))RecordPick(path);
   else {
    picked.Remove(path);
    pickedCopyStamps.Remove(path);
    if(!inSubset)pickRound.Remove(path);
   }
   PicksChanged();
  }
  Point dragStart,leftPanLast;
  int downSlot=-1;
  bool dragging,leftPanning;
  ModifierKeys downModifiers;
  string[] dragPage;
  string focusPath;
  int recentGridSide;
  int pendingZoomPage=-1, pendingPercent;
  bool pendingZoomTimed;
  double pendingFactor;
  Point pendingAnchor;

  void InitializeSelection(Grid stage) {
   selectionCanvas=new Canvas {IsHitTestVisible=false};
   selectionCanvas.Children.Add(selectionBox);
   selectionBox.Visibility=Visibility.Collapsed;
   stage.Children.Add(selectionCanvas);
   Panel.SetZIndex(selectionCanvas,20);
   singlePickCheck=CreatePickCheck();
   singlePickCheck.Margin=new Thickness(12,12,0,0);
   singlePickCheck.Click+=delegate {if(gridSide==1&&!stripMode)ToggleCurrentPick();};
   stage.Children.Add(singlePickCheck);Panel.SetZIndex(singlePickCheck,22);
   infoPanel.SizeChanged+=delegate {PositionSinglePickCheck();};
   var bar=new StackPanel {Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Bottom,Margin=new Thickness(0,0,0,12)};
   returnToListButton.Margin=new Thickness(12,0,0,0);
   bar.Children.Add(pickButton);bar.Children.Add(returnToListButton);
   stage.Children.Add(bar);Panel.SetZIndex(bar,21);
   pickButton.Click+=delegate { TogglePickedWindow(); };
   returnToListButton.Click+=delegate { ReturnToOriginalList(); };
   Closed+=delegate {CancelSelectionGesture();};
   contactSheet.PreviewMouseMove+=delegate(object sender,MouseEventArgs e) {
    if(downSlot<0 || e.LeftButton!=MouseButtonState.Pressed)return;
    Point now=e.GetPosition(contactSheet);
    if(!dragging && !leftPanning) {
     if(Math.Abs(now.X-dragStart.X)<SystemParameters.MinimumHorizontalDragDistance && Math.Abs(now.Y-dragStart.Y)<SystemParameters.MinimumVerticalDragDistance)return;
     // A drag on a page never starts a selection, even at fit or with
     // a modifier held. Consume a fit drag so release cannot become a click.
     bool reading=IsReadingSlot(downSlot);
     if(reading&&GridFit) {CancelSelectionGesture();return;}
     if(!GridFit && (reading || downModifiers==ModifierKeys.None || downModifiers==ModifierKeys.Alt)) {
      leftPanning=true;leftPanLast=dragStart;contactSheet.Cursor=Cursors.SizeAll;
     } else {
      dragging=true;
     }
    }
    if(leftPanning) {
     Vector delta=now-leftPanLast;leftPanLast=now;
     if(delta.X!=0||delta.Y!=0) {
      string path=DisplayedGridPath(downSlot,true);
      if(path!=null) {
       var image=GridImage(downSlot);
       if((downModifiers&ModifierKeys.Alt)!=0) {
        restoringGridCells.Remove(path);
        if(downSlot>=0&&downSlot<cellPanOffsets.Length)cellPanOffsets[downSlot]+=delta;
        image.Pan+=delta;image.FitMode=image.FillMode=false;image.Refresh(true);
       } else {
        image.Pan+=delta;image.FitMode=image.FillMode=false;
        SetGridViewFrom(image,path,downSlot);
       }
      }
     }
     return;
    }
    var bounds=new Rect(dragStart,now);dragBounds=bounds;UpdatePickMarks();
    Point origin=contactSheet.TranslatePoint(bounds.TopLeft,selectionCanvas);
    Canvas.SetLeft(selectionBox,origin.X);Canvas.SetTop(selectionBox,origin.Y);
    selectionBox.Width=bounds.Width;selectionBox.Height=bounds.Height;selectionBox.Visibility=Visibility.Visible;
   };
   contactSheet.PreviewMouseLeftButtonUp+=delegate(object sender,MouseButtonEventArgs e) {
    if(downSlot<0)return;
    int slot=downSlot;bool wasDragging=dragging,wasPanning=leftPanning;var modifiers=downModifiers;var page=dragPage;
    Rect bounds=new Rect(dragStart,e.GetPosition(contactSheet));
    downSlot=-1;dragging=false;leftPanning=false;contactSheet.Cursor=null;selectionBox.Visibility=Visibility.Collapsed;
    if(Mouse.Captured==contactSheet)Mouse.Capture(null);
    e.Handled=true;
    if(wasPanning)return;
    if(!page.SequenceEqual(VisiblePage(),PicturePath.Comparer))return;
    if(wasDragging) {
     var slots=Enumerable.Range(0,page.Length).Where(i=>DisplayedGridPath(i,true)!=null&&!IsReadingSlot(i)&&bounds.Contains(cellHosts[i].TranslatePoint(new Point(cellHosts[i].ActualWidth/2,cellHosts[i].ActualHeight/2),contactSheet)));
     ApplyPicks(page,slots.Select(i=>page[i]),true);
    } else {
     if((modifiers&ModifierKeys.Shift)!=0) {
      PickCell(page,slot,ModifierKeys.Shift);
     } else if((modifiers&ModifierKeys.Control)!=0) {
      PickCell(page,slot,ModifierKeys.None);
     } else {
      SetGridTarget(slot);
      if(!IsReadingSlot(slot))anchor=page[slot];
     }
    }
   };
   contactSheet.LostMouseCapture+=delegate {downSlot=-1;dragging=false;leftPanning=false;contactSheet.Cursor=null;selectionBox.Visibility=Visibility.Collapsed;UpdatePickMarks();};
   UpdateSelectionButtons();
  }

  void ForgetClick() { }

  void CancelSelectionGesture() {
   downSlot=-1;dragging=false;leftPanning=false;contactSheet.Cursor=null;
   selectionBox.Visibility=Visibility.Collapsed;
   if(Mouse.Captured==contactSheet)Mouse.Capture(null);
  }

  void GridPickDown(int slot,MouseButtonEventArgs e) {
   if(fileBusy||benchmarking||restoringWork)return;
   if(slidePlaying)EndSlideshow(false);
   if(DisplayedGridPath(slot,true)==null){Notice(I18n.T("圖片尚未顯示，請稍候再操作。"));return;}
   var page=VisiblePage().ToArray();
   if(slot>=page.Length)return;
   e.Handled=true;
   if(e.ClickCount==2&&Keyboard.Modifiers==ModifierKeys.None) {
    CancelSelectionGesture();
    OpenGridDetail(slot,0,0,new Point());return;
   }
   CancelSelectionGesture();
   dragPage=page;
   if(slot>=dragPage.Length)return;
   downSlot=slot;downModifiers=Keyboard.Modifiers;dragStart=e.GetPosition(contactSheet);
   Mouse.Capture(contactSheet, CaptureMode.SubTree);
  }

  void PickCell(string[] page,int slot,ModifierKeys mods) {
   if(slot<0||slot>=page.Length||!PicturePath.Comparer.Equals(page[slot],DisplayedGridPath(slot,true)))return;
   string path=page[slot];bool range=(mods&ModifierKeys.Shift)!=0;
   int first=range && anchor!=null
    ? Array.FindIndex(files,p=>PicturePath.Comparer.Equals(p,anchor)) : -1;
   int last=PageIndex(slot);
   if(first>=0 && last>=0 && last<files.Length) {
    int start=Math.Min(first,last);
    AddPicks(files.Skip(start).Take(Math.Abs(last-first)+1));PicksChanged();
   } else if(range) Notice(I18n.T("先勾選一張作為範圍起點。"));
   else TogglePick(path);
   SetGridTarget(slot);
  }

  void UpdatePickMarks() {
   if(gridSide<2){UpdateSelectionButtons();if(stripMode&&stripSurface!=null)stripSurface.InvalidateVisual();return;}
   int preview=0;
   for(int i=0;i<cellHosts.Length;i++) {
    if(pickChecks[i]==null)continue;
    int at=i<PageCount(PageStart)?PageIndex(i):-1;
    var displayed=DisplayedGridPath(i);
    bool existing=displayed!=null&&picked.Contains(displayed);
    bool inside=dragging&&displayed!=null&&!IsReadingSlot(i)&&dragBounds.Contains(cellHosts[i].TranslatePoint(new Point(cellHosts[i].ActualWidth/2,cellHosts[i].ActualHeight/2),contactSheet));
    bool isChecked=inside||existing;
    if(isChecked)preview++;
    ShowPickCheck(pickChecks[i],displayed,isChecked,cellHosts[i]!=null&&cellHosts[i].IsMouseOver);
    bool focused=!GridFocusWaiting&&at>=0&&at<files.Length&&(focusPath!=null?PicturePath.Comparer.Equals(files[at],focusPath):at==index&&gridSelectionVisible);
    cellBorders[i].BorderBrush=GridFrameBrush(at>=0&&at<files.Length?files[at]:null,focused);
   }
   if(dragging) {
    int onPage=VisiblePage().Count(picked.Contains);
    var scope=CurrentPickScope();
    SetPickButtonLabel(scope.Total-onPage+preview,scope.Candidates,scope.Unlisted);
   } else UpdateSelectionButtons();
  }

  void ApplyPicks(string[] page,IEnumerable<string> selection,bool add) {
   if(!add) {
    picked.ExceptWith(page);
    if(!inSubset)foreach(string p in page)pickRound.Remove(p);
   }
   AddPicks(selection);PicksChanged();UpdatePickMarks();
  }

  string[] AllSelectedPaths() {return PickSource.Where(picked.Contains).ToArray();}

  void InvertPicks(string[] paths) {
   picked.SymmetricExceptWith(paths);
   var containers=new Dictionary<string,FileStamp>(StringComparer.OrdinalIgnoreCase);
   foreach(string path in paths) {
    if(picked.Contains(path))RecordPick(path,containers);
    else pickedCopyStamps.Remove(path);
   }
   if(!inSubset)foreach(string p in paths)if(!picked.Contains(p))pickRound.Remove(p);
   anchor=null;PicksChanged();UpdatePickMarks();
  }

  string[] SelectedPaths() {return files.Where(picked.Contains).ToArray();}
  static string PickedCountLabel(int count) {return I18n.F("已勾選 {0} 張",count.ToString("N0"));}
  static string CurrentPicksCountLabel(int count) {return I18n.F("目前勾選 {0} 張",count.ToString("N0"));}
  static string CandidateCountLabel(int count) {return I18n.F("候選 {0} 張",count.ToString("N0"));}
  static string PickRangeLabel(int listed,int unlisted) {
   return I18n.F("可瀏覽 {0} 張 · 清單外 {1} 張",listed.ToString("N0"),unlisted.ToString("N0"));
  }
  struct PickScope {
   // Total and Candidates match the paths the review window can actually list.
   // A distant Home/End can leave verified checks outside a lazy comic range.
   public int Total,Visible,Filtered,OutsideReview,Candidates,Unlisted;
   public bool HasReview {get{return Candidates>0||Unlisted>0;}}
   public string Summary {
    get {
     string summary=PickedCountLabel(Total);
     if(OutsideReview+Unlisted>0)summary+=" · "+PickRangeLabel(Visible,OutsideReview+Unlisted);
     else if(Filtered>0)summary+=" · "+I18n.F("篩選內 {0} 張",Visible.ToString("N0"));
     if(Filtered>0)summary+=" · "+I18n.F("隱藏 {0} 張",Filtered.ToString("N0"));
     return summary;
    }
   }
  }

  static HashSet<string> CachedPaths(string[] paths,ref string[] previous,ref HashSet<string> cached) {
   if(!ReferenceEquals(paths,previous)) {
    cached=new HashSet<string>(paths,PicturePath.Comparer);
    previous=paths;
   }
   return cached;
  }

  HashSet<string> AvailablePickPaths() {return CachedPaths(PickSource,ref sourcePaths,ref sourceSet);}

  FileStamp PickedCopyStamp(string path) {
   FileStamp stamp;
   return pickedCopyStamps.TryGetValue(path,out stamp)?stamp:null;
  }

  Dictionary<string,PickedRow> reviewRows;
  FileStamp SelectionStamp(string path,Dictionary<string,FileStamp> containers) {
   var drawn=DisplayedStamp(path);
   // All entry points (including invert, select all and copying unchecked
   // rows) must honor what was shown. Conflicting views require a refresh.
   PickedRow row;
   if(reviewRows!=null&&reviewRows.TryGetValue(path,out row)&&row.HasShownPreview)
    return drawn==null||FileStamp.Same(drawn,row.PreviewStamp)?row.PreviewStamp:null;
   if(drawn!=null)return drawn;
   // Range selection can include unseen entries. Inspect each book only once
   // and never recall a cloud placeholder just to record a check mark.
   string container=ArchiveSource.Container(path);
   FileStamp stamp;
   if(containers!=null&&containers.TryGetValue(container,out stamp))return stamp;
   var parts=ArchiveSource.PictureVolumes(path);
   stamp=PathAvailability.Placeholder(container)||(parts!=null&&parts.Any(p=>PathAvailability.Placeholder(p)))?null:FileStamp.ForPicture(path);
   if(containers!=null)containers[container]=stamp;
   return stamp;
  }

  void RecordPick(string path,Dictionary<string,FileStamp> containers=null) {
   pickedCopyStamps[path]=SelectionStamp(path,containers);
   pickRound.Record(path);
  }

  void AddPicks(IEnumerable<string> paths) {
   AddVerifiedPicks(paths,null);
  }

  void AddVerifiedPicks(IEnumerable<string> paths,IDictionary<string,FileStamp> verified) {
   var containers=new Dictionary<string,FileStamp>(StringComparer.OrdinalIgnoreCase);
   foreach(string path in paths)if(picked.Add(path)) {
    if(verified==null)RecordPick(path,containers);
    else {
     FileStamp expected;
     verified.TryGetValue(path,out expected);
     pickedCopyStamps[path]=expected;
     pickRound.Record(path);
    }
   }
  }

  void RefreshRotatedPick(string path,FileStamp before,FileStamp after) {
   if(picked.Contains(path)&&FileStamp.Same(PickedCopyStamp(path),before))pickedCopyStamps[path]=after;
  }

  void RemapPickedCopy(string from,string to) {
   var prior=PickedCopyStamp(from);
   pickedCopyStamps.Remove(from);
   var renamed=PathAvailability.Placeholder(to)?null:FileStamp.ForPicture(to);
   // Rename changes NTFS ChangeTime. Only the same physical object may follow.
   pickedCopyStamps[to]=prior!=null&&prior.SameFile(renamed)?renamed:null;
  }

  void PicksChanged() {
   if(picked.Count==0)pickedCopyStamps.Clear();
   else if(pickedCopyStamps.Count>picked.Count)
    foreach(var old in pickedCopyStamps.Keys.Where(p=>!picked.Contains(p)).ToArray())pickedCopyStamps.Remove(old);
   pickVersion++;QueuePickSave();
  }

  void FollowWatchedPickRenames(FolderChangeBatch batch,HashSet<string> present) {
   if(batch.Renames.Length==0)return;
   Func<string,string> remap=path=>{
    string renamed=batch.Renamed(path);
    return present.Contains(renamed)?renamed:path;
   };
   RemapRatings(remap);
   pickRound.Remap(remap);
   foreach(var source in picked) {
    var target=remap(source);
    if(!String.Equals(source,target,StringComparison.Ordinal))RemapPickedCopy(source,target);
   }
   picked=new HashSet<string>(picked.Select(remap),PicturePath.Comparer);
   anchor=remap(anchor);
   if(pickedWindowPlacement!=null)pickedWindowPlacement.SelectedPath=remap(pickedWindowPlacement.SelectedPath);
   PicksChanged();
  }

  PickScope CurrentPickScope() {
   var source=PickSource;
   if(scopePickVersion==pickVersion&&ReferenceEquals(scopeFiles,files)&&ReferenceEquals(scopeCatalog,catalogFiles)&&ReferenceEquals(scopeSource,source))
    return pickScope;
   scopeFiles=files;scopeCatalog=catalogFiles;scopeSource=source;scopePickVersion=pickVersion;
   int total=picked.Count;
   var span=openingSource==null?null:openingSource.Comics;
   bool comic=span!=null&&ReferenceEquals(span.Files,source);
   if(total>0&&(comic||!ReferenceEquals(selectionCatalog,source)))total=picked.Count(AvailablePickPaths().Contains);
   int inside=total;
   if(inside>0&&!ReferenceEquals(source,catalogFiles))
    inside=picked.Count(CachedPaths(catalogFiles,ref viewCatalogPaths,ref viewCatalogSet).Contains);
   int visible=inside;
   if(visible>0&&files.Length<catalogFiles.Length)
    visible=picked.Count(CachedPaths(files,ref viewPaths,ref viewSet).Contains);
   int candidates=pickRound.Count;
   if(candidates>total)candidates=pickRound.Candidates.Count(AvailablePickPaths().Contains);
   pickScope=new PickScope {Total=total,Visible=visible,Filtered=inside-visible,
    OutsideReview=total-inside,Candidates=candidates,Unlisted=comic?picked.Count-total:0};
   return pickScope;
  }

  string NoVisiblePicksMessage() {
   var scope=CurrentPickScope();
   return scope.Total>0||scope.Unlisted>0?I18n.T("沒有可瀏覽的勾選圖片。按 B 檢視勾選清單。"):I18n.T("請先勾選圖片。");
  }

  const string ShowCandidatesLabel="只看候選圖片";
  const string ShowCurrentPicksLabel="只看目前勾選";
  const string TrimCandidatesLabel="候選清單只保留目前勾選";
  const string ReturnToListLabel="返回原清單";
  static string ExportPickedPathsLabel(int count) {return I18n.F("匯出已勾選 {0} 張的路徑（TXT）…",count.ToString("N0"));}

  void SetPickButtonLabel(int selected,int candidates,int unlisted) {
   string label=unlisted>0?PickRangeLabel(selected,unlisted):
    selected>0?PickedCountLabel(selected):candidates>0?CandidateCountLabel(candidates):
    pickedReviewWindow!=null?I18n.T("關閉勾選視窗"):null;
   if(!String.Equals(pickButton.Content as string,label,StringComparison.Ordinal))pickButton.Content=label;
   pickButton.Visibility=label==null?Visibility.Collapsed:Visibility.Visible;
  }

  void PositionSinglePickCheck() {
   if(singlePickCheck==null) return;
   double topOffset=12;
   if(InfoVisible && infoPanel!=null && infoPanel.Visibility==Visibility.Visible) {
    double h=infoPanel.ActualHeight;
    if(h<24) h=Math.Max(h,infoPanel.DesiredSize.Height);
    if(h<24) h=28;
    topOffset=Math.Ceiling(h)+12;
   }
   singlePickCheck.Margin=new Thickness(12,topOffset,0,0);
  }

  void UpdateSelectionButtons() {
   var source=PickSource;
   if(!restoringWork&&!ReferenceEquals(selectionCatalog,source)) {
    selectionCatalog=source;
    if(picked.Count>0) {
     var available=AvailablePickPaths();
     var span=openingSource==null?null:openingSource.Comics;
     if(span!=null&&ReferenceEquals(span.Files,source))
      picked.RemoveWhere(p=>!available.Contains(p)&&!span.MayContainPick(p,PickedCopyStamp(p)));
     else picked.IntersectWith(available);
    }
    PicksChanged();
   }
   // The strip paints checked badges in page coordinates. Its hidden
   // single surface may still own the picture from before Ctrl+W.
   string singlePath=gridSide==1&&!stripMode?DisplayedSinglePath:null;
   ShowPickCheck(singlePickCheck,singlePath,singlePath!=null&&picked.Contains(singlePath));
   PositionSinglePickCheck();
   var scope=CurrentPickScope();
   SetPickButtonLabel(scope.Total,scope.Candidates,scope.Unlisted);
   pickButton.ToolTip=pickedReviewWindow!=null?I18n.T("關閉勾選視窗"):scope.Total>0||scope.Unlisted>0?scope.Summary:I18n.T("開啟勾選視窗");
   returnToListButton.Content=I18n.T(ReturnToListLabel);
   returnToListButton.Visibility=inSubset?Visibility.Visible:Visibility.Collapsed;
   PositionHoverBar();
   QueuePickedWindowRefresh();
  }

  void OpenGridDetail(int slot,int percent,double factor,Point position) {
   int target=PageIndex(slot);if(target<0||target>=files.Length)return;
   if(!RequirePictureTarget(DisplayedGridPath(slot,true)))return;
   if(GridFocusSlot()!=slot||IsReadingSlot(slot))SetGridTarget(slot);
   EnterGridSingle(target);
   if(gridSide!=1)return;
   pendingZoomPage=playbackPageVersion;pendingPercent=percent;pendingFactor=factor;pendingAnchor=position;
   pendingZoomTimed=false;
   ApplyDetailZoom();
  }

  void ApplyDetailZoom() {
   if(pendingZoomPage!=playbackPageVersion||awaitingPicture||gridSide!=1||surface.Picture==null)return;
   pendingZoomPage=-1;
   if(pendingPercent>0) {
    ZoomRequested(pendingPercent,pendingZoomTimed);
    if(pendingAnchor.X>0||pendingAnchor.Y>0) {
     double x=Math.Max(0,Math.Min(1,pendingAnchor.X)),y=Math.Max(0,Math.Min(1,pendingAnchor.Y));
     surface.Pan=new Vector((0.5-x)*surface.Picture.Width*surface.Zoom,(0.5-y)*surface.Picture.Height*surface.Zoom);
     surface.Refresh();
    }
   } else if(pendingFactor>0) {
    double x=Math.Max(0,Math.Min(1,pendingAnchor.X)),y=Math.Max(0,Math.Min(1,pendingAnchor.Y));
    surface.Scale(pendingFactor,new Point(surface.ActualWidth*x,surface.ActualHeight*y));
   }
  }

  int GridFocusSlot() {
   if(focusPath==null)return gridSelectionVisible?PageSlot(index):-1;
   for(int slot=0;slot<PageCount(PageStart);slot++) {
    int at=PageIndex(slot);
    if(at>=0&&at<files.Length&&PicturePath.Comparer.Equals(focusPath,files[at]))return slot;
   }
   return -1;
  }
  void PickRange() {
   int slot=TargetGridSlot();
   if(!RequirePictureTarget(DisplayedGridPath(slot,true)))return;
   PickCell(VisiblePage().ToArray(),slot,ModifierKeys.Shift);
  }
  MenuItem PickCommand(string path,bool context=false) {
   return Command(picked.Contains(path)?"取消勾選這張":"勾選這張",
    ()=>TogglePickTarget(context?path:FocusedPicture()),"Space",path!=null);
  }
  MenuItem InspectPicksCommand() {
   var scope=CurrentPickScope();
   return Command("勾選視窗",TogglePickedWindow,"B",scope.HasReview||pickedReviewWindow!=null);
  }
  void ToggleKeyboardDetail() {
   if(files.Length==0||GridFocusWaiting)return;
   if(stripMode){ExitStripMode(true,true);return;}
   if(gridSide>1){int slot=KeyboardGridSingleSlot();if(slot>=0)OpenGridDetail(slot,0,0,new Point());return;}
   if(returnGridSide>1){ToggleSingleGrid();return;}
   int side=recentGridSide>1?recentGridSide:GridModes.Cycle(1,false,settings.GridModes);
   if(side>1) {
    SetGridSide(side,FolderPages.Containing(files,index,GridModes.Cells(side),SeparatePages));
    if(IsReadingSlot(PageSlot(index)))hiddenGridTarget=current;
    else focusPath=current;
    RefreshGrid();
   }
  }

  void OpenGridPercent(int percent) {
   int slot=KeyboardGridSingleSlot();
   Point anchorPt=new Point();
   if(slot>=0&&!GridFocusActive&&HoveredGridSlot()==slot&&cellHosts[slot]!=null&&cellHosts[slot].ActualWidth>0&&cellHosts[slot].ActualHeight>0) {
    var pt=Mouse.GetPosition(cellHosts[slot]);
    anchorPt=new Point(Math.Max(0,Math.Min(1,pt.X/cellHosts[slot].ActualWidth)),Math.Max(0,Math.Min(1,pt.Y/cellHosts[slot].ActualHeight)));
   }
   if(slot<0) {
    var selected=SelectedPaths();
    slot=selected.Length==1?Array.FindIndex(VisiblePage().ToArray(),p=>PicturePath.Comparer.Equals(p,selected[0])):-1;
   }
   if(slot<0){Notice(I18n.T("請先將滑鼠移到圖片上或點選圖片（亦可單按 Shift 顯示焦點框）。"));return;}
   OpenGridDetail(slot,percent,0,anchorPt);
  }

  void ForgetSelectionWork() {
   ResetRatings();
   ResetFileSearch();
   ResetPdfSearch();
   ResetViewLock();
   if(pickedReviewWindow!=null)pickedReviewWindow.Close();
   pickedWindowPlacement=null;
   pickRound.Reset();
   restoreCycleFocus=false;workId=new object();
   picked.Clear();focusPath=null;mother=null;pickBrowseMode=PickBrowseMode.Source;anchor=null;
   PicksChanged();CancelSelectionGesture();
  }

  async void ShowPickedView(PickBrowseMode mode,Action<string> feedback=null) {
   var report=feedback??Notice;
   if(!CanOrganize(report:report))return;
   var members=mode==PickBrowseMode.Candidates
    ?pickRound.Candidates.Where(AvailablePickPaths().Contains).ToArray()
    :AllSelectedPaths();
   if(members.Length==0){report(I18n.T("這份勾選清單是空的。"));return;}
   if(!await SwitchPickedView(mode,members,report))return;
   if(pickedReviewWindow!=null)pickedReviewWindow.Close();
   Activate();surface.Focus();
   string label=mode==PickBrowseMode.Candidates?ShowCandidatesLabel:ShowCurrentPicksLabel;
   Notice(I18n.F("{0} · {1} 張",label,files.Length.ToString("N0")));
  }

  async Task<bool> SwitchPickedView(PickBrowseMode mode,string[] members,Action<string> report) {
   var full=mother??CaptureWork();
   if(full==null){report(I18n.T("沒有可瀏覽的來源清單。"));return false;}
   var next=CaptureWork(includeEmpty:true);
   var destination=RenamePolicy.NextSurvivor(files,next.Point.Path,members);
   bool samePicture=PicturePath.Comparer.Equals(next.Point.Path,destination);
   next.Id=new object();next.Files=next.Catalog=members;next.Deferred=null;next.Folder=next.Root=next.List=null;
   next.ReturnSide=0;next.ReturnSample=null;next.ReturnViewport=null;next.ReturnFocus=null;next.Trail=new int[0];next.Selection=false;next.FocusPath=null;next.Hold=false;
   next.Back=next.Forward=new BrowsePoint[0];next.Marks=false;next.MarkParent=null;next.PendingUnmarks=new string[0];
   next.RotationHold=new string[0];
   next.Point.Sample=null;next.Point.First=destination;next.Point.Path=destination;
   if(!samePicture){next.Point.Fit=true;next.Point.Fill=false;next.Point.Rotation=0;}
   next.Options=new CatalogOptions();next.EmptyView=null;next.OldResults=false;
   var previousMother=mother;
   mother=full;
   if(!await RestoreWork(next,report)){mother=previousMother;return false;}

   pickBrowseMode=mode;anchor=null;PicksChanged();
   if(files.Length==0)hint.Text=I18n.T("勾選清單是空的。按「返回原清單」回到來源。");
   RefreshGrid();UpdateSelectionButtons();
   return true;
  }

  async void TrimCandidates(Action<string> feedback=null) {
   var report=feedback??Notice;
   if(!CanOrganize(report:report))return;
   var available=AvailablePickPaths();
   var members=pickBrowseMode==PickBrowseMode.Candidates
    ?pickRound.Candidates.Where(path=>available.Contains(path)&&picked.Contains(path)).ToArray()
    :AllSelectedPaths();
   if((pickBrowseMode==PickBrowseMode.Candidates||pickBrowseMode==PickBrowseMode.Current)&&!await SwitchPickedView(pickBrowseMode,members,report))return;
   pickRound.Keep(members.Concat(picked.Where(p=>!available.Contains(p))));
   PicksChanged();UpdatePickMarks();
  }

  void PickAllCandidates() {
   if(!ReviewControlsAvailable)return;
   AddPicks(pickRound.Candidates.Where(AvailablePickPaths().Contains));
   PicksChanged();UpdatePickMarks();
  }

  void ClearAllPicks() {
   if(!ReviewControlsAvailable)return;
   if(CurrentPickScope().Unlisted>0)picked.RemoveWhere(AvailablePickPaths().Contains);
   else picked.Clear();
   anchor=null;PicksChanged();UpdatePickMarks();
  }

  async void ReturnToOriginalList() {
   if(mother==null||!CanOrganize())return;
   if(!await RestoreWork(mother))return;
   pickBrowseMode=PickBrowseMode.Source;
   mother=null;anchor=null;PicksChanged();RefreshGrid();UpdateSelectionButtons();
   Notice(I18n.T("已返回原清單。"));
  }

  void PickDisplayedPage() {
   var page=Enumerable.Range(0,PageCount(PageStart)).Select(i=>DisplayedGridPath(i,true)).Where(p=>p!=null).ToArray();
   ApplyPicks(page,page,true);
  }
  void ClearPagePicks() {ApplyPicks(VisiblePage().ToArray(),new string[0],false);}
  void InvertPagePicks() {
   var page=VisiblePage().ToArray();ApplyPicks(page,page.Where(p=>!picked.Contains(p)).ToArray(),false);
  }

  static HashSet<string> MissingReviewPaths(string[] source) {
   var missing=new HashSet<string>(PicturePath.Comparer);
   var books=new Dictionary<string,List<string>>(StringComparer.OrdinalIgnoreCase);
   foreach(string path in source) {
    string book,entry;
    if(!ArchiveSource.Split(path,out book,out entry)||PdfSource.Supports(book)) {
     if(PathAvailability.Missing(path))missing.Add(path);
     continue;
    }
    List<string> paths;
    if(!books.TryGetValue(book,out paths))books[book]=paths=new List<string>();
    paths.Add(path);
   }
   // Probe a container only once. Never infer a deletion from a locked,
   // damaged, encrypted or partially enumerated directory.
   foreach(var pair in books) {
    PathState state=PathAvailability.Probe(pair.Key);
    if(state==PathState.Missing) {missing.UnionWith(pair.Value);continue;}
    if(state!=PathState.Present||ArchiveSource.CheckPreload(pair.Key,CancellationToken.None)!=PreloadDecision.AllowLocal)continue;
    var names=ArchiveSource.CompleteEntryNames(pair.Key);
    if(names==null)continue;
    foreach(string path in pair.Value)
     if(!names.Contains(path.Substring(pair.Key.Length+1).Replace('\\','/')))missing.Add(path);
   }
   return missing;
  }

  void ReconcileSavedSelection(HashSet<string> removed) {
   if(removed.Count==0)return;
   foreach(var path in removed)photoStars.Remove(path);
   picked.ExceptWith(removed);
   pickRound.Keep(pickRound.Candidates.Where(path=>!removed.Contains(path)));
   if(removed.Contains(anchor))anchor=null;
   if(removed.Contains(focusPath))focusPath=null;
   PicksChanged();
   if(mother!=null) {
    if(mother.Options.Pairing!=RawPairMode.Separate)mother.NeedsArrangement=true;
    mother.Files=mother.Files.Where(path=>!removed.Contains(path)).ToArray();
    mother.Catalog=mother.Catalog.Where(path=>!removed.Contains(path)).ToArray();
    if(mother.Deferred!=null)mother.Deferred=mother.Deferred.Where(path=>!removed.Contains(path)).ToArray();
   }
  }

  async void AddSelectionToMarks(string[] paths) {
   if(paths.Length==0||!CanOrganize())return;
   if(String.IsNullOrWhiteSpace(settings.MarkListPath)){Notice(I18n.T("請先在偏好設定指定標記清單。"));return;}
   string markPath=settings.MarkListPath;
   try {
    var result=await Task.Run(()=>MarkedList.Update(markPath,rows=>{
     var existing=new HashSet<string>(rows,PicturePath.Comparer);
     rows.AddRange(paths.Where(existing.Add));return true;
    }));
    if(markPath==settings.MarkListPath)AcceptMarks(result);
    Notice(I18n.F("已加入標記清單 {0} 張",paths.Length.ToString("N0")));
   }catch(Exception ex){Notice(I18n.T("標記未保存：")+ex.Message);}
  }

  bool preparingFiles;
  async void OrganizeSelected(FileAction action,string[] paths,Func<string,bool> canRecycle) {
   if(!CanOrganize()||!CanModifyFiles())return;
   if(paths.Length==0){Notice(NoVisiblePicksMessage());return;}
   var allowed=paths.Where(path=>!ArchiveSource.IsEntry(path)).ToArray();
   if(allowed.Length==0){Notice(I18n.T("勾選的圖片都在唯讀封存檔內。"));return;}
   string destination=action==FileAction.Move?settings.MoveFolder:null;
   if(action==FileAction.Move&&String.IsNullOrWhiteSpace(destination)){FileOptions();return;}
   if(preparingFiles)return;
   int generation=openVersion,selection=pickVersion;
   var expected=CapturePickStamps(allowed);
   ConfirmedFiles confirmation;
   preparingFiles=true;
   try {
    confirmation=await Task.Run(()=>action==FileAction.Delete
     ?new BatchDeletePlan(allowed,canRecycle,expected):new ConfirmedFiles(allowed,expected));
   } catch(Exception ex){Notice(ex.Message);return;}
   finally {preparingFiles=false;}
   if(!IsLoaded||generation!=openVersion||!CanOrganize()||!CanModifyFiles())return;
   if(selection!=pickVersion){Notice(I18n.T("檔案已變更或無法核對，已略過。"));return;}
   var deletion=confirmation as BatchDeletePlan;
   int permanentCount=deletion==null?0:deletion.PermanentCount;
   string verb=I18n.T(action==FileAction.Move?"移動":(permanentCount==allowed.Length&&permanentCount>0?"永久刪除":"移到資源回收桶"));
   string title=permanentCount==0?BatchActionLabel(action,allowed.Length).TrimEnd('…')
    :(permanentCount==allowed.Length?I18n.F("永久刪除已勾選 {0} 張（不經資源回收桶）",allowed.Length):I18n.F("刪除已勾選 {0} 張（含 {1} 張永久刪除）",allowed.Length,permanentCount));
   var dialog=new Window {Owner=this,Title=title,FlowDirection=UiFlowDirection,Width=740,Height=470,WindowStartupLocation=WindowStartupLocation.CenterOwner};
   var body=new DockPanel {Margin=new Thickness(12)};dialog.Content=body;
   string warnText=permanentCount>0?"\n"+I18n.T("注意：沒有資源回收桶的位置將直接永久刪除，無法使用 Ctrl+Z 復原。"):"";
   var summary=new TextBlock {Text=title+(paths.Length>allowed.Length?" · "+I18n.F("略過 {0} 張封存圖片",paths.Length-allowed.Length):"")+warnText,
    TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,8)};
   DockPanel.SetDock(summary,Dock.Top);body.Children.Add(summary);
   var buttons=new StackPanel {Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
   DockPanel.SetDock(buttons,Dock.Bottom);body.Children.Add(buttons);
   var cancel=new Button {Content=I18n.T("取消"),IsCancel=true,IsDefault=true,Margin=new Thickness(4),Padding=new Thickness(8)};
   var confirm=new Button {Content=permanentCount>0?I18n.F("確認{0}",verb):title,Margin=new Thickness(4),Padding=new Thickness(8)};
   buttons.Children.Add(cancel);buttons.Children.Add(confirm);confirm.Click+=delegate{dialog.DialogResult=true;};
   var targets=new ListBox {ItemsSource=paths.Select(path=>(ArchiveSource.IsEntry(path)?I18n.T("略過（封存唯讀）")+"  ":(deletion!=null&&deletion.IsPermanent(path)?I18n.T("永久刪除（無法復原）")+"  ":""))+path).ToArray()};
   if(destination!=null){var folder=new TextBlock {Text=I18n.F("目的資料夾 {0}",destination),TextWrapping=TextWrapping.Wrap};DockPanel.SetDock(folder,Dock.Top);body.Children.Add(folder);}
   body.Children.Add(targets);
   dialog.Loaded+=delegate {cancel.Focus();};
   if(dialog.ShowDialog()!=true||!IsLoaded||generation!=openVersion||!CanOrganize()||!CanModifyFiles())return;
   if(selection!=pickVersion){Notice(I18n.T("檔案已變更或無法核對，已略過。"));return;}

   var catalog=catalogFiles;
   var views=CaptureFileViews();
   var errors=new List<string>();
   int done=0,donePermanent=0,failed=0,processed=0,unavailable=0,changedFiles=0;
   using(var cancellation=new System.Threading.CancellationTokenSource()) {
    var progress=new Window {Owner=this,Title=verb,FlowDirection=UiFlowDirection,Width=480,SizeToContent=SizeToContent.Height,WindowStartupLocation=WindowStartupLocation.CenterOwner};
    var panel=new StackPanel {Margin=new Thickness(16)};progress.Content=panel;
    var statusText=new TextBlock {Text="0 / "+allowed.Length,Margin=new Thickness(0,0,0,10)};panel.Children.Add(statusText);
    var stop=new Button {Content=I18n.T("取消剩餘項目"),HorizontalAlignment=HorizontalAlignment.Right,Padding=new Thickness(8)};panel.Children.Add(stop);
    bool finished=false;
    Action cancelRemaining=()=>{cancellation.Cancel();stop.IsEnabled=false;statusText.Text=I18n.T("目前檔案處理完畢後停止。");};
    stop.Click+=delegate{cancelRemaining();};
    progress.PreviewKeyDown+=delegate(object sender,KeyEventArgs e){if(e.Key==Key.Escape){e.Handled=true;cancelRemaining();}};
    progress.Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e){if(!finished){e.Cancel=true;cancelRemaining();}};
    var timer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(120)};
    timer.Tick+=delegate {if(!cancellation.IsCancellationRequested)statusText.Text=System.Threading.Volatile.Read(ref processed)+" / "+allowed.Length;};
    progress.Show();timer.Start();
    try {
     await RunFileAction(changed=>{
      var undoable=new List<FileRecord>();
      foreach(string path in allowed) {
       if(cancellation.IsCancellationRequested)break;
       try {
        var record=deletion==null?journal.ExecuteVerified(action,path,destination,catalog,-1,false,confirmation.Verify(path))
         :deletion.Execute(journal,path,catalog);
        if(record==null)unavailable++;
        else {
         record.WasPicked=true;record.Views=views;
         if(record.Permanent)donePermanent++;else undoable.Add(record);
         changed(record);done++;
        }
       } catch(FileChangedException) {
        changedFiles++;
        if(errors.Count<12)errors.Add(I18n.T("檔案已變更或無法核對，已略過。")+" "+Path.GetFileName(path));
       } catch(Exception ex) {
        failed++;
        if(errors.Count<12)errors.Add(Path.GetFileName(path)+" · "+ex.Message);
       }
       System.Threading.Volatile.Write(ref processed,done+failed+unavailable+changedFiles);
      }
      return journal.AddBatch(undoable.ToArray());
     },false,false);
     int undoableDone=done-donePermanent;
     if(processed>0||cancellation.IsCancellationRequested)Notice(I18n.F("{0}{1} · 成功 {2} 張",verb,I18n.T(cancellation.IsCancellationRequested?"已取消剩餘項目":"完成"),done)+(donePermanent>0?I18n.F("（永久刪除 {0} 張）",donePermanent):"")+I18n.F(" · 失敗 {0} 張 · 略過 {1} 張",failed,paths.Length-done-failed)+(unavailable>0?I18n.F("（其中 {0} 張無法回收，已保留原檔）",unavailable):"")+(undoableDone>0?" · "+I18n.T("Ctrl+Z 可復原可回收項目"):""));
    } finally {timer.Stop();finished=true;progress.Close();}
   }
   if(errors.Count>0)
    MessageBox.Show(this,String.Join("\n",errors),verb,MessageBoxButton.OK,MessageBoxImage.Information);
  }

  async void RefreshSubset() {
   if(!inSubset||!CanOrganize())return;
   var source=catalogFiles;int generation=openVersion;
   try {
    var removed=await Task.Run(()=>{using(new ArchiveSource.RefreshScope())return MissingReviewPaths(source);});
    if(!IsLoaded||!inSubset||generation!=openVersion||source!=catalogFiles||fileBusy||restoringWork)return;
    loader.Reset(true);version=-1;
    ReconcileSavedSelection(removed);
    catalogFiles=source.Where(p=>!removed.Contains(p)).ToArray();
    await ApplyCatalog(current);
   } catch(Exception ex) {
    if(IsLoaded)Notice(ex.Message);
   }
  }

  void ToggleCurrentPick() {TogglePickTarget(FocusedPicture());}
  void ToggleQuickPickedView() {
   if(inSubset) { ReturnToOriginalList(); return; }
   var scope=CurrentPickScope();
   if(scope.Total==0) { Notice(scope.Unlisted>0?NoVisiblePicksMessage():I18n.T("目前尚未勾選任何圖片（按 Space 可勾選）。")); return; }
   ShowPickedView(PickBrowseMode.Current);
  }
  void TogglePickTarget(string path) {
   if(!RequirePictureTarget(path))return;
   TogglePick(path);
   UpdatePickMarks();
  }

  void ExportPickedPaths(string[] paths) {
   if(paths.Length==0){Notice(I18n.T("請先勾選圖片。"));return;}
   var dialog=new Microsoft.Win32.SaveFileDialog {
    Title=ExportPickedPathsLabel(paths.Length).TrimEnd('…'),Filter=I18n.T("UTF-8 文字檔|*.txt"),DefaultExt=".txt",
    AddExtension=true,OverwritePrompt=true,FileName="BlinkView-Picks.txt"
   };
   FileStamp confirmed=null;
   dialog.FileOk+=delegate {confirmed=FileStamp.ReadPhysical(dialog.FileName);};
   if(dialog.ShowDialog(this)!=true)return;
   try {
    AtomicOutput.Write(new string[0],dialog.FileName,confirmed,stream=>{
     using(var writer=new StreamWriter(stream,new System.Text.UTF8Encoding(true),4096,true))
      foreach(var path in paths)writer.WriteLine(path);
    },CancellationToken.None);
    Notice(I18n.F("已匯出 {0} 筆勾選路徑（TXT）。",paths.Length.ToString("N0")));
   }catch(Exception ex){Notice(I18n.T("無法匯出勾選路徑：")+ex.Message);}
  }

  void LoadLegacyPicks() {
   try {
    var saved=new HashSet<string>(MarkedList.Read(settings.MarkListPath),PicturePath.Comparer);
    var matches=files.Where(saved.Contains).ToArray();
    AddPicks(matches);PicksChanged();RefreshGrid();UpdateSelectionButtons();
    Notice(I18n.F("已從舊標記清單帶入 {0} 張本集圖片。",matches.Length));
   }catch(Exception ex){Notice(I18n.T("無法讀取舊標記清單：")+ex.Message);}
  }

  static ScrollViewer FindSelectionScroll(DependencyObject visual) {
   var scroll=visual as ScrollViewer;
   if(scroll!=null)return scroll;
   for(int i=0;i<VisualTreeHelper.GetChildrenCount(visual);i++) {
    scroll=FindSelectionScroll(VisualTreeHelper.GetChild(visual,i));
    if(scroll!=null)return scroll;
   }
   return null;
  }

  sealed class PickedWindowPlacement {
   public string SelectedPath;
   public double ScrollOffset;
   public Rect Bounds;
   public WindowState State;
  }

  bool ReviewControlsAvailable {get{return !fileBusy&&!restoringWork&&!benchmarking&&!renameDialogOpen;}}

  void QueuePickedWindowRefresh() {
   if(refreshPickedWindow==null||pickedWindowRefreshQueued)return;
   pickedWindowRefreshQueued=true;
   Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{
    pickedWindowRefreshQueued=false;
    if(refreshPickedWindow!=null)refreshPickedWindow();
   }));
  }

  void TogglePickedWindow() {
   if(pickedReviewWindow!=null)pickedReviewWindow.Close();
   else ShowPicked();
  }

  const double ThumbnailWidth=76,ThumbnailHeight=52;
  class ThumbnailRow : INotifyPropertyChanged {
   public string Path {get;private set;}
   public bool Attempted;
   public int PreviewVersion;
   public bool RecheckPreview;
   BitmapSource preview;
   public event PropertyChangedEventHandler PropertyChanged;

   protected ThumbnailRow(string path) {Path=path;}

   public BitmapSource Preview {get{return preview;}}
   public FileStamp PreviewStamp {get;private set;}
   public bool HasShownPreview {get;private set;}
   public void InvalidatePreview() {
    // Retain the last shown identity until new pixels arrive. This does not
    // authorize a replacement file for an already checked item.
    PreviewVersion++;
    Attempted=false;RecheckPreview=true;
    ShowPreview(null,null);
   }
   public void ShowPreview(BitmapSource value,FileStamp stamp) {
    // Virtualization releases pixels, not the identity of the last image
    // seen. A missing stamp on a shown image must fail closed at export.
    if(value!=null) {PreviewStamp=stamp;HasShownPreview=true;RecheckPreview=false;}
    if(ReferenceEquals(preview,value))return;
    preview=value;NotifyChanged("Preview");
   }

   protected void NotifyChanged(string property) {
    var changed=PropertyChanged;
    if(changed!=null)changed(this,new PropertyChangedEventArgs(property));
   }
  }

  sealed class PickedRow : ThumbnailRow {
   readonly string name;
   string reason;
   bool fullPath;
   public string Label {get;private set;}
   bool isPicked;

   public PickedRow(string path):base(path) {
    name=System.IO.Path.GetFileName(path);
   }

   public void Update(bool selected,bool showFullPath,string unavailableReason) {
    IsPicked=selected;
    if(fullPath==showFullPath&&reason==unavailableReason)return;
    reason=unavailableReason;fullPath=showFullPath;
    Label=(reason.Length==0?"":"["+reason+"] ")+(fullPath?Path:name);
    NotifyChanged("Label");
   }

   public bool IsPicked {
    get{return isPicked;}
    set {
     if(isPicked==value)return;
     isPicked=value;NotifyChanged("IsPicked");
    }
   }

  }

  static DataTemplate PickedRowTemplate(RoutedEventHandler checkClicked,MouseButtonEventHandler pictureClicked) {
   var panel=new FrameworkElementFactory(typeof(DockPanel));
   var check=new FrameworkElementFactory(typeof(CheckBox));
   check.SetValue(DockPanel.DockProperty,Dock.Left);
   check.SetValue(FrameworkElement.MarginProperty,new Thickness(0,0,8,0));
   check.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
   check.SetValue(FrameworkElement.ToolTipProperty,I18n.T("勾選／取消勾選"));
   check.SetBinding(System.Windows.Automation.AutomationProperties.NameProperty,new Binding("Label"));
   check.SetBinding(CheckBox.IsCheckedProperty,new Binding("IsPicked"){Mode=BindingMode.TwoWay,UpdateSourceTrigger=UpdateSourceTrigger.PropertyChanged});
   check.AddHandler(CheckBox.ClickEvent,checkClicked);
   panel.AppendChild(check);

   var picture=new FrameworkElementFactory(typeof(DockPanel));
   picture.SetValue(Panel.BackgroundProperty,Brushes.Transparent);
   picture.AddHandler(UIElement.MouseLeftButtonDownEvent,pictureClicked);
   panel.AppendChild(picture);
   var image=new FrameworkElementFactory(typeof(Image));
   image.SetValue(DockPanel.DockProperty,Dock.Left);
   image.SetValue(FrameworkElement.WidthProperty,ThumbnailWidth);
   image.SetValue(FrameworkElement.HeightProperty,ThumbnailHeight);
   image.SetValue(FrameworkElement.MarginProperty,new Thickness(0,0,8,0));
   image.SetValue(Image.StretchProperty,Stretch.Uniform);
   image.SetBinding(Image.SourceProperty,new Binding("Preview"));
   picture.AppendChild(image);
   var name=new FrameworkElementFactory(typeof(TextBlock));
   name.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
   name.SetValue(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);
   name.SetBinding(TextBlock.TextProperty,new Binding("Label"));
   name.SetBinding(FrameworkElement.ToolTipProperty,new Binding("Path"));
   picture.AppendChild(name);
   return new DataTemplate {VisualTree=panel};
  }

  void LoadVisibleThumbnails(FrameworkElement owner,ListBox list) {
   var timer=new DispatcherTimer(DispatcherPriority.Background) {Interval=TimeSpan.FromMilliseconds(60)};
   ScrollViewer scroll=null;
   CancellationTokenSource request=null;
   var onScreen=new HashSet<ThumbnailRow>();
   ThumbnailRow loading=null;
   Action updateViewport=()=>{
    if(!owner.IsVisible||loader==null)return;
    scroll=scroll??FindSelectionScroll(list);
    if(scroll==null)return;
    int first=Math.Max(0,(int)scroll.VerticalOffset);
    int end=Math.Min(list.Items.Count,first+(int)Math.Ceiling(scroll.ViewportHeight)+1);
    var next=new HashSet<ThumbnailRow>();
    for(int i=first;i<end;i++) {
     var row=list.Items[i] as ThumbnailRow;
     if(row!=null)next.Add(row);
    }
    foreach(var row in onScreen) {
     if(next.Contains(row))continue;
     row.ShowPreview(null,null);row.Attempted=false;
    }
    onScreen=next;
    if(loading!=null&&!onScreen.Contains(loading))request.Cancel();
    foreach(var row in onScreen) {
     if(row.Preview!=null||row.Attempted||row.RecheckPreview)continue;
     var cached=loader.GetPreview(row.Path,GridEdge);
     if(cached==null&&!PdfSource.IsEntry(row.Path))cached=loader.GetAnyPreview(row.Path);
     if(cached!=null&&cached.Bitmap!=null) {
      if(!cached.IsPdf&&cached.Width>0&&cached.Height>0) {
       var source=PresentationSource.FromVisual(list);
       double dpi=source!=null&&source.CompositionTarget!=null?source.CompositionTarget.TransformToDevice.M11:surface.DeviceScale;
       double scale=dpi*Math.Min(ThumbnailWidth/cached.Width,ThumbnailHeight/cached.Height);
       cached=loader.PreviewForDisplay(row.Path,cached,cached.Width*scale,cached.Height*scale);
       // Bitmap on a sliced photo is only the first band. Let the existing
       // thumbnail worker decode the whole image when there is no smaller copy.
       if(cached.Slices!=null&&cached.Slices.Length>1)continue;
      }
      row.ShowPreview(cached.IsPdf?cached.Bitmap:photoDisplay.ReadyView(cached.Bitmap,cached.SourceProfile),cached.SourceStamp);
      row.Attempted=row.Preview!=null;
     }
    }
   };
   list.AddHandler(ScrollViewer.ScrollChangedEvent,new ScrollChangedEventHandler((sender,e)=>updateViewport()));
   timer.Tick+=async delegate {
    updateViewport();
    if(!owner.IsVisible||loader==null)return;
    var window=Window.GetWindow(list);
    if((window!=null&&window.WindowState==WindowState.Minimized)||loader.HasVisibleWork) {
     if(request!=null)request.Cancel();
     return;
    }
    if(request!=null)return;
    var row=onScreen.FirstOrDefault(candidate=>!candidate.Attempted);
    if(row==null)return;
    row.Attempted=true;loading=row;
    int previewVersion=row.PreviewVersion;
    request=new CancellationTokenSource();
    var token=request.Token;
    try {
     var display=photoDisplay;
     FileStamp stamp=null;
     var pixels=await Task.Run(()=>{
      if(ArchiveSource.CheckPreload(row.Path,token)!=PreloadDecision.AllowLocal)return null;
      using(var scope=new ArchiveScope(false,token)) {
       bool review=row is PickedRow;
       if(review&&(stamp=FileStamp.ForPicture(row.Path))==null)return null;
       var picture=Decoder.Read(row.Path,128);
       if(review&&!FileStamp.Same(stamp,FileStamp.ForPicture(row.Path)))return null;
       return picture.IsPdf?picture.Bitmap:display.View(picture.Bitmap,picture.SourceProfile);
      }
     },token);
     if(previewVersion!=row.PreviewVersion)return;
     if(display!=photoDisplay)row.Attempted=false;
     else if(owner.IsVisible&&!token.IsCancellationRequested&&onScreen.Contains(row))row.ShowPreview(pixels,stamp);
    }catch(OperationCanceledException){}catch(Exception) {
     // The filename remains usable when a thumbnail is unavailable.
    }finally {
     if(token.IsCancellationRequested)row.Attempted=false;
     request.Dispose();request=null;loading=null;
    }
   };
   Action stop=()=>{
    timer.Stop();
    if(request!=null)request.Cancel();
    foreach(var row in onScreen){row.ShowPreview(null,null);row.Attempted=false;}
    onScreen.Clear();
   };
   owner.IsVisibleChanged+=delegate{if(owner.IsVisible)timer.Start();else stop();};
   owner.Unloaded+=delegate{stop();scroll=null;};
   if(owner.IsVisible)timer.Start();
  }

  void ShowPicked() {
   var scope=CurrentPickScope();
   if(!scope.HasReview){Notice(I18n.T("請先勾選圖片。"));return;}
   StopSequentialHold();StopRandomHold();StopSlideshow();

   var resume=pickedWindowPlacement;
   var dialog=new Window {Owner=this,Title=I18n.T("勾選視窗"),FlowDirection=UiFlowDirection,Width=820,Height=540,MinWidth=600,MinHeight=340,
    WindowStyle=WindowStyle.ToolWindow,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.CenterOwner};
   if(resume!=null&&!resume.Bounds.IsEmpty) {
    dialog.WindowStartupLocation=WindowStartupLocation.Manual;
    dialog.Left=resume.Bounds.Left;dialog.Top=resume.Bounds.Top;
    dialog.Width=resume.Bounds.Width;dialog.Height=resume.Bounds.Height;
    dialog.WindowState=resume.State;
   }
   Action close=()=>{
    dialog.Close();
    if(IsLoaded){Activate();surface.Focus();}
   };
   dialog.PreviewKeyDown+=delegate(object sender,KeyEventArgs e) {
    if(Keyboard.Modifiers!=ModifierKeys.None||(e.Key!=Key.B&&e.Key!=Key.Escape))return;
    e.Handled=true;
    if(!e.IsRepeat)close();
   };

   var body=new DockPanel {Margin=new Thickness(12)};
   dialog.Content=body;
   var header=new DockPanel {Margin=new Thickness(0,0,0,8)};
   DockPanel.SetDock(header,Dock.Top);body.Children.Add(header);
   var fullPath=new CheckBox {Content=I18n.T("顯示完整路徑"),IsChecked=displayFullPickPaths,Margin=new Thickness(8,0,0,0),
    VerticalAlignment=VerticalAlignment.Top};
   DockPanel.SetDock(fullPath,Dock.Right);header.Children.Add(fullPath);
   var summary=new TextBlock {FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap};
   header.Children.Add(summary);

   var columns=new Grid();
   columns.ColumnDefinitions.Add(new ColumnDefinition {Width=new GridLength(1,GridUnitType.Star)});
   columns.ColumnDefinitions.Add(new ColumnDefinition {Width=new GridLength(280)});
   body.Children.Add(columns);
   var left=new DockPanel();
   columns.Children.Add(left);
   var pictureHint=new TextBlock {TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,0),
    Visibility=Visibility.Collapsed};
   DockPanel.SetDock(pictureHint,Dock.Bottom);left.Children.Add(pictureHint);
   Action<string> showHint=message=>{pictureHint.Text=message;pictureHint.Visibility=Visibility.Visible;};
   var list=new ListBox {HorizontalContentAlignment=HorizontalAlignment.Stretch};
   ScrollViewer.SetCanContentScroll(list,true);
   VirtualizingPanel.SetIsVirtualizing(list,true);
   VirtualizingPanel.SetVirtualizationMode(list,VirtualizationMode.Recycling);
   VirtualizingPanel.SetScrollUnit(list,ScrollUnit.Item);
   left.Children.Add(list);

   var right=new DockPanel {Margin=new Thickness(12,0,0,0)};
   Grid.SetColumn(right,1);columns.Children.Add(right);
   var closeButton=new Button {Content=I18n.T("關閉"),HorizontalAlignment=HorizontalAlignment.Right,
    Padding=new Thickness(12,5,12,5),Margin=new Thickness(0,8,0,0)};
   closeButton.Click+=delegate{close();};
   DockPanel.SetDock(closeButton,Dock.Bottom);right.Children.Add(closeButton);
   var actions=new StackPanel();
   right.Children.Add(new ScrollViewer {Content=actions,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
    HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});

   var buttonText=new FrameworkElementFactory(typeof(TextBlock));
   buttonText.SetValue(TextBlock.TextWrappingProperty,TextWrapping.Wrap);
   buttonText.SetBinding(TextBlock.TextProperty,new Binding("."));
   var caption=new DataTemplate {VisualTree=buttonText};
   Func<Panel,string,Action,Button> button=(group,name,action)=>{
    var control=new Button {Content=I18n.T(name),ContentTemplate=caption,Margin=new Thickness(0,0,0,4),
     Padding=new Thickness(8,5,8,5),HorizontalContentAlignment=HorizontalAlignment.Left};
    group.Children.Add(control);
    control.Click+=delegate{action();};
    return control;
   };

   var candidates=button(actions,ShowCandidatesLabel,()=>ShowPickedView(PickBrowseMode.Candidates,showHint));
   var currentPicks=button(actions,ShowCurrentPicksLabel,()=>ShowPickedView(PickBrowseMode.Current,showHint));

   var management=new StackPanel {Margin=new Thickness(0,8,0,8)};
   actions.Children.Add(management);
   var clear=button(management,"清除目前勾選",ClearAllPicks);
   var restore=button(management,"勾選所有候選",PickAllCandidates);
   var trim=button(management,TrimCandidatesLabel,()=>TrimCandidates(showHint));

   var fileActions=new StackPanel();
   actions.Children.Add(fileActions);
   var batchTitle=new TextBlock {FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,0,5)};
   var batchDetail=new TextBlock {TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,5)};
   var scopeSelector=new ComboBox {Name="PickScopeSelector",SelectedIndex=-1,Margin=new Thickness(0,2,0,6)};
   scopeSelector.Items.Add(I18n.T("篩選內的勾選"));
   scopeSelector.Items.Add(I18n.T("全部勾選"));
   scopeSelector.SelectedIndex=0;
   fileActions.Children.Add(scopeSelector);
   fileActions.Children.Add(batchTitle);fileActions.Children.Add(batchDetail);
   Func<string[]> targetsForScope=()=>scopeSelector.IsVisible&&scopeSelector.SelectedIndex==1?AllSelectedPaths():SelectedPaths();
   Action<FileAction> organization=action=>{
    if(!ReviewControlsAvailable)return;
    var targets=targetsForScope();
    if(targets.Length==0)return;
    if(action==FileAction.Copy)CopyPictures(targets,close);
    else {close();OrganizeSelected(action,targets,ShellFiles.SupportsRecycleBin);}
   };
   var copy=button(fileActions,"複製圖片…",()=>organization(FileAction.Copy));
   var pairOptions=new StackPanel();
   var pairBox=new Expander {Header=I18n.T(CopyPair),Content=pairOptions,Margin=new Thickness(0,3,0,6)};
   var includeSide=new CheckBox {Content=I18n.T("包含現有 XMP"),Margin=new Thickness(0,4,0,6)};
   var pairChoice=new ComboBox {Margin=new Thickness(0,0,0,4)};
   foreach(var label in new[]{"只複製 RAW","只複製 JPEG","同時複製 RAW 和 JPEG"})pairChoice.Items.Add(I18n.T(label));
   pairChoice.SelectedIndex=0;pairOptions.Children.Add(pairChoice);pairOptions.Children.Add(includeSide);
   Action<Handoff> send=mode=>{
    if(!ReviewControlsAvailable)return;
    var items=targetsForScope();
    if(items.Length==0)return;
    close();HandoffFiles(items,mode,includeSide.IsChecked==true);
   };
   button(pairOptions,CopyPair,()=>send(pairChoice.SelectedIndex==0?Handoff.Raw:pairChoice.SelectedIndex==1?Handoff.Jpeg:Handoff.Both));
   fileActions.Children.Add(pairBox);
   var starWrite=button(fileActions,ExportRating,()=>send(Handoff.Write));
   var move=button(fileActions,"移動圖片…",()=>organization(FileAction.Move));
   var recycle=button(fileActions,"移到資源回收桶…",()=>organization(FileAction.Delete));
   var copyList=button(fileActions,"",()=>{
    if(!ReviewControlsAvailable||!inSubset)return;
    CopyPictures(files,close,copyBrowseList:true);
   });
   var export=button(fileActions,"匯出路徑（TXT）…",delegate {
    if(!ReviewControlsAvailable||CurrentPickScope().Total==0)return;
    var targets=targetsForScope();close();ExportPickedPaths(targets);
   });

   var saveProgress=button(actions,"儲存挑片進度…",()=>SavePickSession(dialog));
   button(actions,"開啟挑片進度…",()=>{close();OpenPickSession();});
   list.ItemTemplate=PickedRowTemplate(
    (sender,e)=>{
     var check=(CheckBox)sender;
     var row=(PickedRow)check.DataContext;
     if(!ReviewControlsAvailable||!AvailablePickPaths().Contains(row.Path)) {
      row.IsPicked=picked.Contains(row.Path);
      return;
     }
     if(check.IsChecked==true) {if(picked.Add(row.Path))RecordPick(row.Path);}
     else {picked.Remove(row.Path);pickedCopyStamps.Remove(row.Path);}
     PicksChanged();UpdatePickMarks();
    },
    (sender,e)=>{
     if(e.ClickCount!=2||!ReviewControlsAvailable)return;
     e.Handled=true;
     var row=(PickedRow)((FrameworkElement)sender).DataContext;
     int at=Array.FindIndex(files,path=>PicturePath.Comparer.Equals(path,row.Path));
     if(at<0) {
      bool filtered=CachedPaths(catalogFiles,ref viewCatalogPaths,ref viewCatalogSet).Contains(row.Path);
      showHint(I18n.T(filtered?"這張圖片被篩選隱藏。":"這張圖片在瀏覽清單外。"));
      return;
     }
     list.SelectedItem=row;close();
     int slot=gridSide>1?PageSlot(at):-1;
     if(slot>=0)OpenGridDetail(slot,0,0,new Point());
     else {JumpTo(at,alignPage:true);if(gridSide>1)ToggleSingleGrid();}
    });

   PickedRow[] rows=new PickedRow[0];
   int rowVersion=-1;
   string[] observedFiles=null,observedCatalog=null,observedSource=null;
   bool observedFullPath=false,observedAvailable=false,observedReadOnly=false;
   refreshPickedWindow=()=>{
    bool available=ReviewControlsAvailable;
    bool readOnly=settings.ReadOnlyReview;
    var root=PickSource;
    if(rowVersion==pickVersion&&ReferenceEquals(observedFiles,files)&&ReferenceEquals(observedCatalog,catalogFiles)&&
       ReferenceEquals(observedSource,root)&&observedFullPath==displayFullPickPaths&&
       observedAvailable==available&&observedReadOnly==readOnly)return;
    bool newScope=observedFiles!=files||observedSource!=root;
    bool refreshed=observedCatalog!=null&&(observedCatalog!=catalogFiles||observedSource!=root);
    rowVersion=pickVersion;observedFiles=files;observedCatalog=catalogFiles;observedSource=root;
    observedFullPath=displayFullPickPaths;observedAvailable=available;observedReadOnly=readOnly;

    var allowed=AvailablePickPaths();
    var paths=pickRound.Candidates.Where(allowed.Contains).ToArray();
    if(!rows.Select(row=>row.Path).SequenceEqual(paths,StringComparer.Ordinal)) {
     var selected=list.SelectedItem as PickedRow;
     int oldIndex=list.SelectedIndex;
     var scroll=FindSelectionScroll(list);
     double offset=scroll==null?0:scroll.VerticalOffset;
     rows=paths.Select(path=>{
      PickedRow row;
      return reviewRows!=null&&reviewRows.TryGetValue(path,out row)&&row.Path==path?row:new PickedRow(path);
     }).ToArray();
     reviewRows=rows.ToDictionary(row=>row.Path,PicturePath.Comparer);
     list.ItemsSource=rows;
     if(rows.Length>0)list.SelectedItem=(selected==null?null:
      rows.FirstOrDefault(row=>PicturePath.Comparer.Equals(row.Path,selected.Path)))
      ??rows[Math.Max(0,Math.Min(oldIndex,rows.Length-1))];
     if(scroll!=null)scroll.ScrollToVerticalOffset(offset);
    }
    var visible=CachedPaths(files,ref viewPaths,ref viewSet);
    var catalog=CachedPaths(catalogFiles,ref viewCatalogPaths,ref viewCatalogSet);
    foreach(var row in rows) {
     if(refreshed&&(row.HasShownPreview||row.Attempted))row.InvalidatePreview();
     row.Update(picked.Contains(row.Path),displayFullPickPaths,visible.Contains(row.Path)?"":I18n.T(catalog.Contains(row.Path)?"篩選隱藏":"清單外"));
    }

    var count=CurrentPickScope();
    summary.Text=CurrentPicksCountLabel(count.Total)+"　"+CandidateCountLabel(count.Candidates);
    if(count.Unlisted>0)summary.Text+="　"+PickRangeLabel(count.Total,count.Unlisted);
    candidates.IsEnabled=count.Candidates>0;
    currentPicks.IsEnabled=count.Total>0;
    clear.IsEnabled=available&&count.Total>0;
    bool different=count.Visible<count.Total;
    scopeSelector.Visibility=different?Visibility.Visible:Visibility.Collapsed;
    if(!different||newScope)scopeSelector.SelectedIndex=0;
    bool all=different&&scopeSelector.SelectedIndex==1;
    int n=all?count.Total:count.Visible;
    export.IsEnabled=available&&n>0;
    saveProgress.IsEnabled=CanSavePickSession;
    trim.IsEnabled=count.Candidates>0;
    restore.IsEnabled=available&&count.Candidates>count.Total;
    int writable=readOnly?0:all?AllSelectedPaths().Count(p=>!ArchiveSource.IsEntry(p)):BatchTargetCount(FileAction.Move,count);
    copy.Content=I18n.T("複製圖片…")+" ("+n+")";
    move.Content=I18n.T("移動圖片…")+" ("+writable+")";
    recycle.Content=I18n.T("移到資源回收桶…")+" ("+writable+")";
    export.Content=ExportPickedPathsLabel(n);
    copyList.Content=CopyBrowseListLabel(files.Length);
    copyList.Visibility=inSubset&&count.Visible<files.Length?Visibility.Visible:Visibility.Collapsed;
    copyList.IsEnabled=available;
    copy.IsEnabled=available&&n>0;
    pairBox.Visibility=starWrite.Visibility=n>0&&paths.Any(p=>{
     bool raw;return !ArchiveSource.IsEntry(p)&&RawPairView.Stem(p,out raw)!=null;
    })?Visibility.Visible:Visibility.Collapsed;
    pairBox.IsEnabled=copy.IsEnabled;
    starWrite.IsEnabled=copy.IsEnabled&&!readOnly&&photoStars.Count>0;
    move.IsEnabled=recycle.IsEnabled=available&&writable>0;
    batchTitle.Text=I18n.F("對目前勾選的 {0} 張",n.ToString("N0"));
    batchDetail.Visibility=writable!=n?Visibility.Visible:Visibility.Collapsed;
    batchDetail.Text=I18n.F("移動／回收略過 {0} 張",n-writable);
   };
   scopeSelector.SelectionChanged+=delegate {if(refreshPickedWindow!=null){rowVersion=-1;refreshPickedWindow();}};
   fullPath.Checked+=delegate {displayFullPickPaths=true;refreshPickedWindow();};
   fullPath.Unchecked+=delegate {displayFullPickPaths=false;refreshPickedWindow();};
   list.SelectionChanged+=delegate {pictureHint.Visibility=Visibility.Collapsed;};
   dialog.Loaded+=delegate {
    if(resume!=null) {
     var selected=rows.FirstOrDefault(row=>PicturePath.Comparer.Equals(row.Path,resume.SelectedPath));
     if(selected!=null)list.SelectedItem=selected;
    }
    list.Focus();
   };
   if(resume!=null)dialog.ContentRendered+=delegate {
    var scroll=FindSelectionScroll(list);
    if(scroll!=null)scroll.ScrollToVerticalOffset(resume.ScrollOffset);
   };
   dialog.Closing+=delegate {
    var scroll=FindSelectionScroll(list);
    var selected=list.SelectedItem as PickedRow;
    pickedWindowPlacement=new PickedWindowPlacement {
     SelectedPath=selected==null?null:selected.Path,Bounds=dialog.RestoreBounds,
     State=dialog.WindowState==WindowState.Maximized?WindowState.Maximized:WindowState.Normal,
     ScrollOffset=scroll==null?0:scroll.VerticalOffset
    };
   };
   dialog.Closed+=delegate {
    pickedReviewWindow=null;refreshPickedWindow=null;reviewRows=null;
    UpdateSelectionButtons();
   };
   LoadVisibleThumbnails(dialog,list);
   pickedReviewWindow=dialog;
   refreshPickedWindow();
   dialog.Show();
   UpdateSelectionButtons();
  }
 }
}
