using System;using System.Linq;using System.Windows;using System.Windows.Input;using System.Windows.Threading;
namespace BlinkView {
 sealed partial class Viewer {
  long lastNisInput;
  readonly DispatcherTimer nisRecoveryTimer=new DispatcherTimer(DispatcherPriority.Background) {Interval=TimeSpan.FromMilliseconds(500)};
  void InitializeNisRecovery() {
   PreviewKeyDown+=delegate {lastNisInput=PlaybackMilliseconds;};PreviewMouseDown+=delegate {lastNisInput=PlaybackMilliseconds;};PreviewMouseWheel+=delegate {lastNisInput=PlaybackMilliseconds;};PreviewMouseMove+=delegate {if(Mouse.LeftButton==MouseButtonState.Pressed) lastNisInput=PlaybackMilliseconds;};
   nisRecoveryTimer.Tick+=delegate {
    if(!IsActive||!IsEnabled||WindowState==WindowState.Minimized||fileBusy||benchmarking||awaitingPicture||randomHeld||sequentialHeld||PlaybackMilliseconds-lastNisInput<1500||!RandomPageSettled()) return;
    // One retry per tick; native device construction/rendering stays on the worker.
    foreach(var view in new[]{surface}.Concat(cellImages.Where(i=>i!=null)).Distinct())
     if(view.TryRecoverFast(PlaybackMilliseconds)) break;
   };
   nisRecoveryTimer.Start();Closed+=delegate {nisRecoveryTimer.Stop();};
  }
 }
}
