using System;
using System.Windows;
using System.Windows.Input;

namespace BlinkView {
 sealed partial class Viewer {
  Key shiftTap=Key.None;
  int preferredFocusColumn=-1, waitingFocusPage=-1;
  bool GridFocusActive {get{return gridSide>1&&(focusPath!=null||gridSelectionVisible)&&GridFocusSlot()>=0;}}
  bool GridFocusWaiting {get{return waitingFocusPage==playbackPageVersion&&!PagePresented;}}
  bool VisibleGridFocus(string path) {
   int slot=GridFocusSlot();
   return slot>=0&&!GridFocusWaiting&&!idleFocusHidden&&cellBorders[slot].IsVisible&&
    cellBorders[slot].BorderBrush==activeGridFrame&&PicturePath.Comparer.Equals(path,DisplayedGridPath(slot,true));
  }
  bool CanToggleGridFocus {get{return IsActive&&gridSide>1&&!menuActive&&!(ContextMenu!=null&&ContextMenu.IsOpen)
      &&!EditingText()&&!renameDialogOpen&&!fileBusy&&!restoringWork&&!benchmarking;}}

  int HoveredGridSlot() {
   if(gridSide<=1)return -1;
   int count=PageCount(PageStart);
   for(int i=0;i<count;i++)
    if(cellHosts[i]!=null&&cellHosts[i].IsVisible&&cellHosts[i].IsMouseOver)return i;
   return -1;
  }

  // Shift switches arrow handling, never the logical picture.
  string hiddenGridTarget;
  int TargetGridSlot() {
   if(gridSide<=1)return -1;
   int focus=GridFocusSlot();
   if(focus>=0)return focus;
   if(hiddenGridTarget!=null)for(int i=0;i<PageCount(PageStart);i++) {
    int at=PageIndex(i);
    if(at>=0&&at<files.Length&&PicturePath.Comparer.Equals(files[at],hiddenGridTarget))return i;
   }
   return PageSlot(index);
  }

  int KeyboardGridSingleSlot() {return TargetGridSlot();}

  void InitializeGridFocus() {
   PreviewKeyUp+=delegate(object sender,KeyEventArgs e) {
    if(e.Key!=shiftTap||shiftTap==Key.None)return;
    shiftTap=Key.None;
    if(CanToggleGridFocus&&Keyboard.Modifiers==ModifierKeys.None) {
     ToggleGridFocus();e.Handled=true;
    }
   };
   PreviewMouseDown+=delegate {shiftTap=Key.None;};
   PreviewMouseUp+=delegate {shiftTap=Key.None;};
   PreviewMouseWheel+=delegate {shiftTap=Key.None;};
   Deactivated+=delegate {shiftTap=Key.None;};
  }
  void TrackShiftTap(KeyEventArgs e) {
   if(!e.IsRepeat&&(e.Key==Key.LeftShift||e.Key==Key.RightShift)&&shiftTap==Key.None
       &&Keyboard.Modifiers==ModifierKeys.Shift&&downSlot<0&&CanToggleGridFocus)shiftTap=e.Key;
   else if(e.Key!=shiftTap||!e.IsRepeat)shiftTap=Key.None;
  }
  // PairSide is the reading layout even with a gap. In a mixed grid use
  // the slot's cached source kind, never a filesystem probe on mouse move.
  bool IsReadingSlot(int slot) {
   if(stripMode||gridSide==GridModes.PairSide)return true;
   if(gridSide==1)return surface.Picture!=null&&(surface.Picture.BookImage||surface.Picture.IsPdf);
   if(slot<0||slot>=PageCount(PageStart))return false;
   int at=PageIndex(slot);
   return at>=0&&at<files.Length&&GridFile(slot,files[at]).BookPage;
  }

  // A click can target a page for Z, Space and the menu without making
  // arrows step through cells. Explicit keyboard focus still uses SetGridFocus.
  void SetGridTarget(int slot) {
   if(slot<0||slot>=PageCount(PageStart))return;
   if(!IsReadingSlot(slot)){SetGridFocus(slot);return;}
   RememberGridTarget(slot);
  }
  void HideGridFocus() { RememberGridTarget(GridFocusSlot()); }
  void RememberGridTarget(int slot) {
   if(slot>=0)hiddenGridTarget=files[PageIndex(slot)];
   focusPath=null;gridSelectionVisible=false;preferredFocusColumn=-1;waitingFocusPage=-1;
   UpdatePickMarks();
  }
  void ToggleGridFocus() {
   if(gridSide<2||PageCount(PageStart)==0)return;
   if(GridFocusActive){HideGridFocus();Notice(I18n.T("左右翻頁"));return;}
   if(slidePlaying)EndSlideshow(false);
   StopSequentialHold();
   StopRandomHold();
   SetGridFocus(Math.Max(0,TargetGridSlot()));
   Notice(I18n.T("方向鍵移動焦點框"));
  }
  void SetGridFocus(int slot,bool keepColumn=false,bool waitForPage=false) {
   if(slot<0||slot>=PageCount(PageStart))return;
   if(slidePlaying)EndSlideshow(false);
   WakeFullscreenFocus();
   hiddenGridTarget=null;focusPath=files[PageIndex(slot)];gridSelectionVisible=false;
   if(loader!=null&&previewEdge>GridEdge)loader.PreferGridFocus(focusPath,previewEdge);
   waitingFocusPage=waitForPage?playbackPageVersion:-1;
   if(!keepColumn)preferredFocusColumn=slot%GridModes.Columns(gridSide);
   UpdatePickMarks();
  }
  void MoveGridFocus(int dx,int dy,bool repeat) {
   if(gridSide==GridModes.PairSide&&EffectiveMangaRtl&&!IsCurrentSpreadSingle()&&dx!=0)dx=-dx;
   if(repeat&&GridFocusWaiting)return;
   int slot=GridFocusSlot(),count=PageCount(PageStart);
   if(slot<0||slot>=count)return;
   int cols=GridModes.Columns(gridSide);
   int column=preferredFocusColumn<0?slot%cols:preferredFocusColumn;
   int step=dx!=0?dx:dy;
   int row=slot/cols+dy;
   int next=dy==0?slot+dx:row<0?-1:row*cols+column;
   if(dy!=0&&row>=0&&row*cols<count)next=Math.Min(next,count-1);
   if(next>=0&&next<count) {
    if(dy!=0)preferredFocusColumn=column;
    if(rotationFilterHold.Count>0&&next!=slot) {
     direction=step;index=PageIndex(next);
     Navigate(applyRotationFilter:true);
     SetGridFocus(PageSlot(index),dy!=0,true);
     return;
    }
    SetGridFocus(next,dy!=0);
    return;
   }
   if(!IsSample&&rotationFilterHold.Count==0&&(step<0?PageStart==0:PageStart+count>=files.Length))return;
   if(repeat&&!PagePresented)return;
   int version=playbackPageVersion;
   Browse(step);
   if(version==playbackPageVersion){SetGridFocus(slot,dy!=0);return;}
   count=PageCount(PageStart);
   if(count==0)return;
   if(dy!=0)preferredFocusColumn=column;
   int destination=dy==0?(step<0?count-1:0):
       step<0?Math.Min((count-1)/cols*cols+column,count-1):Math.Min(column,count-1);
   SetGridFocus(destination,dy!=0,true);
  }
 }
}
