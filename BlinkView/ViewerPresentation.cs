using System;using System.Threading;using System.Threading.Tasks;using System.Windows;using System.Windows.Input;using System.Windows.Media;using System.Windows.Threading;
namespace BlinkView {
 sealed partial class Viewer {
  readonly PresentationGate presentation=new PresentationGate();
  [System.Runtime.InteropServices.DllImport("dwmapi.dll",PreserveSig=true)]static extern int DwmFlush();
  int failedConfirmationPage=-1;bool confirmationQueued;bool sequentialHeld,advanceQueued;int holdGeneration;
  bool PagePresented {get{return IsActive&&IsEnabled&&WindowState!=WindowState.Minimized&&presentation.Ready(playbackPageVersion,PlaybackMilliseconds);}}
  void InitializePresentation(){
   CompositionTarget.Rendering+=ObservePresentation;
   PreviewKeyUp+=delegate(object sender,KeyEventArgs e){if(e.Key==Key.Left||e.Key==Key.Right||e.Key==Key.Up||e.Key==Key.Down)StopSequentialHold();};
   Deactivated+=delegate{StopSequentialHold();presentation.Reset();};
   PreviewMouseDown+=delegate{StopSequentialHold();};PreviewMouseWheel+=delegate{StopSequentialHold();};
   Closed+=delegate{StopSequentialHold();CompositionTarget.Rendering-=ObservePresentation;};
  }
  bool WaitingForFolderPicture(string path) {
   if(!IsLoaded || WindowState==WindowState.Minimized || !surface.IsVisible || stripMode ||
      !PicturePath.Comparer.Equals(current,path)) return false;
   if(!awaitingPicture && PicturePath.Comparer.Equals(pageLoadErrorPath,path)) return false;
   return !HasPresentedView || surface.Picture!=surface.DrawnPicture;
  }
  async Task WaitForFolderPicture(string path,CancellationToken token) {
   var done=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
   EventHandler check=delegate { if(!WaitingForFolderPicture(path)) done.TrySetResult(true); };
   // Rendering can pause when minimized. The existing scan timer also observes failures and view changes.
   CompositionTarget.Rendering+=check;
   scanTimer.Tick+=check;
   try {
    using(token.Register(()=>done.TrySetCanceled())) await done.Task;
   } finally {
    CompositionTarget.Rendering-=check;
    scanTimer.Tick-=check;
   }
  }
  void StopSequentialHold(){if(sequentialHeld){sequentialHeld=false;holdGeneration++;}}
  void StartSequentialHold(Key key){if(!sequentialHeld||repeatKey!=key){StopRandomHold();repeatKey=key;sequentialHeld=true;holdGeneration++;}}
  void ObservePresentation(object sender,EventArgs e){
   var frame=e as RenderingEventArgs;if(frame==null)return;
   bool drawn=PageWasDrawn();presentation.Observe(playbackPageVersion,drawn,IsActive&&IsEnabled&&WindowState!=WindowState.Minimized,frame.RenderingTime.Ticks,PlaybackMilliseconds);
   if(failedConfirmationPage!=playbackPageVersion&&presentation.CanConfirm(playbackPageVersion,frame.RenderingTime.Ticks)&&!confirmationQueued){
    int page=playbackPageVersion;confirmationQueued=true;
    Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(delegate{
     confirmationQueued=false;
     if(page!=playbackPageVersion||!IsActive||!IsEnabled||WindowState==WindowState.Minimized||!PageWasDrawn())return;
     bool success=false;try{success=DwmFlush()>=0;}catch(System.Runtime.InteropServices.ExternalException){}catch(DllNotFoundException){}catch(EntryPointNotFoundException){}
     if(page!=playbackPageVersion||!IsActive||!IsEnabled||WindowState==WindowState.Minimized||!PageWasDrawn())return;
     if(!success){failedConfirmationPage=page;StopSequentialHold();StopRandomHold();Notice(I18n.T("畫面同步失敗，已停止連續翻頁。可用 Home、End 或滑桿重新定位。"));return;}
     presentation.Confirm(page,success);
     // The last cell can finish before presentation. No other grid refresh is guaranteed.
     if(waitingFocusPage==page&&PagePresented){waitingFocusPage=-1;UpdatePickMarks();}
     QueuePresentedAdvance();
    }));
   }
   QueuePresentedAdvance();
  }
  void QueuePresentedAdvance(){
   if(!PagePresented||advanceQueued||(!sequentialHeld&&!randomHeld))return;
   int page=playbackPageVersion,hold=holdGeneration;advanceQueued=true;
   Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(delegate{
    advanceQueued=false;if(page!=playbackPageVersion||hold!=holdGeneration||!PagePresented)return;
    if(!IsActive||!IsEnabled||fileBusy||restoringWork||benchmarking||EditingText()||Keyboard.Modifiers!=ModifierKeys.None){StopSequentialHold();StopRandomHold();return;}
    if(sequentialHeld){if(!Keyboard.IsKeyDown(repeatKey)){StopSequentialHold();return;}Browse(repeatKey==Key.Right||repeatKey==Key.Down?1:-1);}
    else if(randomHeld){if(!Keyboard.IsKeyDown(Key.R)){StopRandomHold();return;}AdvanceRandomHeld();}
   }));
  }
  bool PageWasDrawn(){
   if(current==null||awaitingPicture)return false;
   if(gridSide==1)return surface.Picture!=null?Object.ReferenceEquals(surface.Picture,surface.DrawnPicture)&&surface.IsVisible:loader.PreviewError(current,GridEdge).Length>0;
   for(int slot=0;slot<PageCount(PageStart);slot++){
    int at=PageIndex(slot);if(at<0)return false;string path=files[at];var image=at==index?surface:cellImages[slot];
    if(image.Picture!=null){if(!image.IsVisible||!Object.ReferenceEquals(image.Picture,image.DrawnPicture)||(at!=index&&cellPaths[slot]!=path))return false;}
    else if(!cellFailed[slot]||cellPaths[slot]!=path||!cellMessages[slot].IsVisible||
     (loader.PreviewError(path,GridEdge).Length==0&&(at!=index||pageLoadErrorPath!=path)))return false;
   }
   return true;
  }
 }
}
