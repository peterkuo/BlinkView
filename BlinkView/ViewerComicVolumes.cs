using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace BlinkView {
    sealed partial class Viewer {
        ArchiveSource.ComicWindow ActiveComics {
            get {
                var span=openingSource==null?null:openingSource.Comics;
                return span!=null&&span.Files==files&&!viewingMarks&&(span.Has(1)||span.Has(-1))?span:null;
            }
        }
        // These operations need absolute page numbers or a complete set of
        // names. Ordinary reading, Home/End and F5 must not come through here.
        bool readingWholeComic;
        async Task<bool> CompleteComicList() {
            var from=ActiveComics;
            if(from==null)return true;
            if(readingWholeComic||incomingBusy||fileBusy||arranging)return false;
            CancelComicJump();
            var owner=comicJump=new CancellationTokenSource();
            var token=owner.Token;
            readingWholeComic=true;
            try {
                Notice(I18n.T("正在重新讀取；成功後更新列表，期間可繼續瀏覽。"));
                var complete=await Task.Run(()=>ArchiveSource.CompleteComicWindow(from,token),token);
                if(token.IsCancellationRequested||!IsLoaded||ActiveComics!=from||fileBusy||arranging)return false;
                var all=complete.Files;
                int at=Array.IndexOf(all,files[index]);
                if(at<0)return false;
                var anchor=stripMode?CaptureStripReadingPosition():null;
                gridStart=Math.Max(0,gridStart+at-index);
                index=at;
                pageTrail.Clear();
                files=catalogFiles=all;
                openingSource.Comics=complete;
                if(stripMode)RestoreStripCatalog(at,anchor);
                else if(gridSide>1)Navigate();
                else UpdateStatus();
                if(complete.Partial)Notice(I18n.T("部分書籍內容無法顯示，僅列出可讀取的圖片。"));
                return true;
            } catch(OperationCanceledException) {return false;}
              catch(Exception ex) {
                if(!token.IsCancellationRequested&&IsLoaded)Notice(ex.Message);
                return false;
            } finally {
                if(comicJump==owner)comicJump=null;
                readingWholeComic=false;
                owner.Dispose();
            }
        }
        CancellationTokenSource comicJump;
        int comicDirection,comicFrom,comicTurns;
        string comicPage;
        bool comicEnd,comicFolder,comicWarm;
        double comicScroll;
        void CancelComicJump() {
            if(comicJump!=null)comicJump.Cancel();
            comicJump=null;
            comicTurns=0;
        }
        void CancelOppositeComicJump(int direction) {
            if(comicJump!=null&&!readingWholeComic&&comicDirection!=Math.Sign(direction))CancelComicJump();
        }
        void BrowsePageKey(int step,bool repeat) {
            // Repeated keydown is a skim. Only another distinct page press
            // while a real turn is waiting adds a page to that request.
            if(comicJump!=null&&!readingWholeComic&&!comicWarm&&!comicFolder&&!comicEnd&&comicScroll==0&&
                comicDirection==step&&comicFrom==index&&comicPage==current) {
                if(!repeat)comicTurns++;
                return;
            }
            if(gridSide>1)BrowseGridPage(step);else Browse(step);
        }
        bool ComicFolderBoundary(int step) {
            var span=ActiveComics;
            if(span==null)return false;
            int edge=step>0?files.Length-1:0;
            if(!PicturePath.Comparer.Equals(Path.GetDirectoryName(files[index]),Path.GetDirectoryName(files[edge])))return false;
            return span.Has(step)?TryComicJump(step,false,true):TryComicJump(-step,true,true);
        }
        bool TryComicJump(int step,bool end=false,bool folder=false,double scroll=0,bool warm=false) {
            var span=ActiveComics;
            if(span==null||fileBusy||restoringWork||arranging||IsSample)return false;
            if(!span.Has(step)) {
                if(end&&comicJump!=null&&!readingWholeComic)CancelComicJump();
                return false;
            }
            if(warm&&settings.DisableBackgroundPreload)return false;
            if(readingWholeComic)return true;
            if(!warm){comicFrom=index;comicPage=current;}
            if(comicJump!=null) {
                if(warm)return false;
                if(comicDirection==step&&comicEnd==end) {
                    if(comicFolder||folder||comicWarm||scroll!=0)comicTurns=0;
                    if(scroll!=0&&(stripQualityAction=="PageDown"||stripQualityAction=="PageUp"))scroll+=comicScroll;
                    comicFolder=folder;comicWarm=false;comicScroll=scroll;
                    return true;
                }
                CancelComicJump();
            }
            comicDirection=step;comicEnd=end;comicFolder=folder;comicScroll=scroll;comicWarm=warm;
            comicTurns=0;
            comicJump=new CancellationTokenSource();
            LoadComicPart(span,step,end,comicJump);
            return true;
        }
        async void LoadComicPart(ArchiveSource.ComicWindow from,int step,bool end,CancellationTokenSource owner) {
            var token=owner.Token;
            ArchiveSource.ComicWindow to=null;
            try {
                to=await Task.Run(()=>ArchiveSource.AdvanceComicWindow(from,step,end,token),token);
                if(token.IsCancellationRequested||comicJump!=owner||!IsLoaded||ActiveComics!=from||fileBusy||arranging)return;
                bool warm=comicWarm,folder=comicFolder;
                double scroll=comicScroll;
                int turns=comicTurns;
                comicJump=null;
                if(to==null)return;
                // An old request must never pull the reader back after a reversal.
                if(!warm&&scroll==0&&(index!=comicFrom||current!=comicPage))return;
                if(scroll!=0&&(!stripMode||stripDirection!=step))return;
                if(to.Files==from.Files) {
                    openingSource.Comics=to;
                    UpdateStatus();
                    if(!warm&&folder)JumpFolder(end?-step:step);
                    // Empty volumes beyond the current span still consume the
                    // user's Home/End request. Apply it to the last real page.
                    else if(!warm&&end) {
                        if(stripMode)StripScrollTo(step>0?stripPlan.MaxScroll(StripViewportHeight()):0,false);
                        else {
                            bool framed=GridFocusActive;
                            int edge=step>0?files.Length-1:0;
                            if(gridSide>1&&edge!=PageStart)HideEmptyGridPicksForPaging();
                            JumpTo(edge,alignPage:true);
                            if(framed&&gridSide>1)SetGridFocus(PageSlot(index));
                        }
                    }
                    return;
                }
                if(warm&&!stripMode)return;
                var anchor=stripMode?CaptureStripReadingPosition():null;
                // The anchor is the rendered position. A quick volume load
                // may complete before smooth scrolling reaches the boundary.
                if((warm||scroll!=0)&&stripAnimating)scroll+=stripTargetScrollY-stripScrollY;
                int original=index;
                int inserted=to.Files.Length-files.Length;
                int target=end?(step>0?to.Files.Length-1:0):(step>0?files.Length:inserted-1);
                if(turns>0&&!stripMode&&gridSide==1) {
                    // A burst can land directly on its final single page.
                    int skip=Math.Min(turns,step>0?to.Files.Length-1-target:target);
                    target+=skip*step;
                    turns-=skip;
                }
                if(folder) {
                    string name=Path.GetDirectoryName(to.Files[target]);
                    while(target>0&&PicturePath.Comparer.Equals(name,Path.GetDirectoryName(to.Files[target-1])))target--;
                }
                int offset=step<0&&!end?inserted:0;
                if(!warm&&scroll==0)RememberBrowse();
                pageTrail.Clear();
                openingSource.Comics=to;
                files=catalogFiles=to.Files;
                if(warm||scroll!=0) {
                    index=original+offset;
                    gridStart+=offset;
                    if(stripMode) {
                        RestoreStripCatalog(index,anchor);
                        if(scroll!=0)StripScrollBy(scroll,settings.StripSmoothScroll);
                    } else if(gridSide>1)Navigate();
                    else UpdateStatus();
                    return;
                }
                StopSlideshow();
                direction=step;
                index=gridStart=target;
                gridSelectionVisible=false;focusPath=null;waitingFocusPage=-1;
                if(stripMode) {
                    RebuildStripPlan(target);
                    StripJumpToIndex(target);
                    if(end&&step>0&&!folder)StripScrollTo(stripPlan.MaxScroll(StripViewportHeight()),false);
                } else Navigate();
                if(folder)Notice("📁 "+FolderJumpLabel(Path.GetDirectoryName(files[target])));
                while(turns-->0&&!stripMode) {
                    int before=index;
                    BrowsePageKey(step,false);
                    if(comicJump!=null&&!comicWarm) {comicTurns=turns;break;}
                    if(index==before)break;
                }
            } catch(OperationCanceledException) {
            } catch(Exception ex) {
                if(IsLoaded&&!token.IsCancellationRequested) {
                    AppLog.Write("Archive","Comic volume",ex);
                    if(!comicWarm)Notice(ex.Message);
                }
            } finally {
                if(comicJump==owner)comicJump=null;
                if(!token.IsCancellationRequested&&IsLoaded&&to!=null&&to.Partial&&!from.Partial&&
                    openingSource!=null&&openingSource.Comics==to)
                    Notice(I18n.T("部分書籍內容無法顯示，僅列出可讀取的圖片。"));
                owner.Dispose();
            }
        }
    }
}
