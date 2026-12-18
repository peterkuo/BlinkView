using System;using System.Linq;using System.Diagnostics;using System.Windows;using System.Windows.Input;using System.Windows.Media;using System.Windows.Threading;
namespace BlinkView {
 sealed partial class Viewer {
  int playbackPageVersion;bool randomPriority,randomHeld;
  string presentedPath,presentedPosition;
  int stagedLoaderVersion=-1;
  int preparedRandomVersion=-1,recordedRandomVersion=-1;BrowsePoint lastRenderedBrowse;
  static long PlaybackMilliseconds {get {return Stopwatch.GetTimestamp()*1000/Stopwatch.Frequency;}}
  void InitializeRandomPlayback() {
   CompositionTarget.Rendering+=RememberRenderedPage;
   Closed+=delegate {CompositionTarget.Rendering-=RememberRenderedPage;};
   PreviewMouseDown+=delegate {StopRandomHold();};PreviewMouseWheel+=delegate {StopRandomHold();};
  }
  void RememberRenderedPage(object sender,EventArgs e) {
   if(recordedRandomVersion!=playbackPageVersion && PagePresented && RandomPageSettled()) {lastRenderedBrowse=CaptureBrowse();recordedRandomVersion=playbackPageVersion;}
  }
  string[] NextRandomCandidate() {
   int size=GridModes.Cells(gridSide);
   if(settings.RandomWholePage&&gridSide>1) return randomSamples.Prepare(files,size).FirstOrDefault()??new string[0];
   var starts=randomPages.Prepare(files,SeparatePages?1:size,gridSide>1?PageStart:index);
   return starts.Length==0?new string[0]:files.Skip(starts[0]).Take(PageCount(starts[0])).ToArray();
  }
  bool PrepareRandomCandidate() {
   var next=NextRandomCandidate();if(next.Length==0) {StopRandomHold();return false;}
   if(next.All(p=>loader.PreviewReady(p,GridEdge)||loader.PreviewError(p,GridEdge).Length>0)) return true;
   if(preparedRandomVersion!=playbackPageVersion||stagedLoaderVersion!=loader.RequestGeneration) {
    preparedRandomVersion=playbackPageVersion;Picture ignored;
    // Stage the next page as visible work without changing UI state. Its callbacks
    // have a different loader version, so the current frame remains untouched.
    stagedLoaderVersion=loader.Request(next[0],GridEdge,Neighbors(),GridEdge,out ignored,Math.Max(0,files.Length-1),next).Version;
   }
   return false;
  }
  void StartRandomHold(){if(randomHeld)return;StopSequentialHold();preparedRandomVersion=-1;randomHeld=true;holdGeneration++;}
  void StopRandomHold(){if(randomHeld){randomHeld=false;holdGeneration++;}}
  void AdvanceRandomHeld(){if(!randomHeld||!PagePresented||!RandomPageSettled()||!PrepareRandomCandidate())return;int previous=playbackPageVersion;RandomJump();if(previous==playbackPageVersion)StopRandomHold();}
  bool RandomPageSettled() {
   if(current==null||awaitingPicture) return false;
   if(gridSide==1) return surface.Picture!=null||loader.PreviewError(current,GridEdge).Length>0;
   for(int slot=0;slot<PageCount(PageStart);slot++) {
    int mapped=PageIndex(slot);if(mapped<0) continue;string path=files[mapped];
    bool ready=mapped==index?surface.Picture!=null:cellPaths[slot]==path&&cellImages[slot].Picture!=null;
    if(!ready&&loader.PreviewError(path,GridEdge).Length==0) return false;
   }
   return true;
  }
  string RandomReadyLabel() {
   if(files.Length==0) return "";int size=GridModes.Cells(gridSide);string[] next;
   if(settings.RandomWholePage&&gridSide>1) next=randomSamples.Prepare(files,size).FirstOrDefault()??new string[0];
   else {var starts=randomPages.Prepare(files,SeparatePages?1:size,gridSide>1?PageStart:index);next=starts.Length==0?new string[0]:files.Skip(starts[0]).Take(PageCount(starts[0])).ToArray();}
   return " · "+I18n.F("下一隨機頁 {0}/{1}",next.Count(p=>loader.PreviewReady(p,GridEdge)),next.Length);
  }
  bool HoldingOldPicture {get {return gridSide==1&&DisplayedSinglePath!=null&&!PicturePath.Comparer.Equals(current,presentedPath);}}
 }
}
