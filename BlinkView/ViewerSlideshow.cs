using System;using System.Linq;using System.Collections.Generic;using System.Windows;
namespace BlinkView {sealed partial class Viewer {
 readonly SlideClock slideClock=new SlideClock();bool slidePlaying,slideAdvancing;int slideConsecutiveErrors;
 readonly Queue<string[]> slideDeck=new Queue<string[]>();string[] slideSource;int slideSide;bool slideWhole;
 void InitializeSlideshow(){slideshow.Interval=TimeSpan.FromMilliseconds(16);slideshow.Tick+=delegate{TickSlideshow();};}
 void ResetSlideTimer(){slideClock.Reset();}
 void EndSlideshow(bool announce){slidePlaying=false;slideConsecutiveErrors=0;slideshow.Stop();slideClock.Reset();slideDeck.Clear();slideSource=null;if(announce)Notice(I18n.T("投影片已停止"));UpdateStatus();}
 void ToggleSlideshow(){if(slidePlaying){EndSlideshow(true);return;}if(files.Length==0){Notice(I18n.T("沒有可播放的圖片"));return;}StopRandomHold();StopSequentialHold();HideGridFocus();slidePlaying=true;slideConsecutiveErrors=0;slideSource=null;slideClock.Reset();slideshow.Start();Notice(I18n.F("投影片：{0} · {1} 秒 · {2}",I18n.T(settings.SlideRandom?"隨機":"順序"),(settings.SlideMilliseconds/1000.0).ToString("0.###"),I18n.T(settings.SlideLoop?"循環":"末尾停止")));UpdateStatus();}
 bool TrySkipBrokenSlide() {
  if(!slidePlaying||files.Length<2)return false;
  int limit=Math.Min(files.Length,20);
  if(++slideConsecutiveErrors>=limit)return false;
  int capturedVersion=version;
  var skipTimer=new System.Windows.Threading.DispatcherTimer {Interval=TimeSpan.FromMilliseconds(150)};
  skipTimer.Tick+=delegate {
   skipTimer.Stop();
   if(!slidePlaying||!IsLoaded||version!=capturedVersion)return;
   AdvanceSlideshowNow();
  };
  skipTimer.Start();
  return true;
 }
 void AdvanceSlideshowNow() {
  if(!slidePlaying)return;
  slideAdvancing=true;
  try {
   if(settings.SlideRandom) {
    if(!Object.ReferenceEquals(slideSource,files)||slideSide!=gridSide||slideWhole!=settings.RandomWholePage)BuildSlideDeck();
    if(slideDeck.Count==0){if(!settings.SlideLoop){EndSlideshow(false);Notice(I18n.T("投影片：本輪播放完畢"));return;}BuildSlideDeck();}
    if(slideDeck.Count==0){ResetSlideTimer();return;}
    var next=slideDeck.Dequeue();RememberRandom();ClearGridReturn();pageTrail.Clear();samplePage=settings.RandomWholePage&&gridSide>1?next:null;gridStart=Array.IndexOf(files,next[0]);index=gridStart;Navigate(applyRotationFilter:true);
   } else {
    int end=gridSide>1?PageStart+PageCount(PageStart):index+1;
    if(end>=files.Length){if(scanning){ResetSlideTimer();return;}if(!settings.SlideLoop){EndSlideshow(false);Notice(I18n.T("投影片：已到末尾"));return;}JumpTo(0);}
    else Browse(1);
   }
   ResetSlideTimer();
  } finally {slideAdvancing=false;}
 }
 void BuildSlideDeck(){
  slideDeck.Clear();slideSource=files;slideSide=gridSide;slideWhole=settings.RandomWholePage;
  foreach(var page in SlidePages.Build(files,gridSide,SeparatePages,settings.RandomWholePage,VisiblePage().ToArray(),gridSide==1?index:PageStart,new Random()))slideDeck.Enqueue(page);
 }
 void TickSlideshow(){
  if(!slidePlaying)return;
  bool active=IsActive&&IsEnabled&&WindowState!=WindowState.Minimized&&!fileBusy&&!restoringWork&&!benchmarking&&!EditingText()&&!FileSearchOpen&&!sequentialHeld&&!randomHeld;
  if(!slideClock.Due(playbackPageVersion,active&&PagePresented,PlaybackMilliseconds,settings.SlideMilliseconds))return;
  slideAdvancing=true;
  try{
   if(settings.SlideRandom){
    if(!Object.ReferenceEquals(slideSource,files)||slideSide!=gridSide||slideWhole!=settings.RandomWholePage)BuildSlideDeck();
    if(slideDeck.Count==0){if(!settings.SlideLoop){EndSlideshow(false);Notice(I18n.T("投影片：本輪播放完畢"));return;}BuildSlideDeck();}
    if(slideDeck.Count==0){ResetSlideTimer();return;}
    var next=slideDeck.Dequeue();RememberRandom();ClearGridReturn();pageTrail.Clear();samplePage=settings.RandomWholePage&&gridSide>1?next:null;gridStart=Array.IndexOf(files,next[0]);index=gridStart;Navigate(applyRotationFilter:true);
   }else{
    int end=gridSide>1?PageStart+PageCount(PageStart):index+1;
    if(end>=files.Length){if(scanning){ResetSlideTimer();return;}if(!settings.SlideLoop){EndSlideshow(false);Notice(I18n.T("投影片：已到末尾"));return;}JumpTo(0);}
    else Browse(1);
   }
   ResetSlideTimer();
  }finally{slideAdvancing=false;}
 }
}}
