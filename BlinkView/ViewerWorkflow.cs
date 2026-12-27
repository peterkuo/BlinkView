using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
namespace BlinkView {
    sealed partial class Viewer {
        readonly DispatcherTimer loadingHint=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(180) };
        Key repeatKey;int repeatGeneration;
        void QueueRepeat(Key key) {
            if(key==Key.R){StopSequentialHold();StartRandomHold();return;}
            StartSequentialHold(key);
        }
        sealed class BrowsePoint {
            public string[] Sample;public string Path,First;public int Side,Index,Rotation;public double Zoom;public Vector Pan;public bool Fit,Fill;
        }
        readonly List<BrowsePoint> browseBack=new List<BrowsePoint>(),browseForward=new List<BrowsePoint>();
        BrowsePoint pendingView;bool restoringBrowse;
        string[] deferredFiles;
        string sizePath,sizeText="";
        BrowsePoint CaptureBrowse() { return new BrowsePoint { Sample=IsSample?(string[])samplePage.Clone():null,Path=current,First=files.Length>0?files[PageStart]:null,Side=gridSide,Index=index,Rotation=surface.Rotation,Zoom=surface.Zoom,Pan=surface.Pan,Fit=surface.FitMode,Fill=surface.FillMode }; }
        void RememberBrowse() { }
        void RememberRandom() {
            if(restoringBrowse || current==null) return;
            if(lastRenderedBrowse==null) return;
            if(browseBack.Count>0 && Object.ReferenceEquals(browseBack[browseBack.Count-1],lastRenderedBrowse)) return;
            browseBack.Add(lastRenderedBrowse);if(browseBack.Count>100) browseBack.RemoveAt(0);browseForward.Clear();
        }
        void ClearBrowseHistory() {readingMetrics.NewSource();StopRandomHold();randomPriority=false;lastRenderedBrowse=null;recordedRandomVersion=-1; samplePage=null;randomSamples.Reset(); pageTrail.Clear(); browseBack.Clear();browseForward.Clear();pendingView=null;deferredFiles=null;rotationFilterHold.Clear();pdfInitialReadingDocument=null;}
        void BrowseHistory(bool forward) {
            if(viewingMarks && pendingUnmarks.Count>0) {int at=LeaveMarkedPage(index);if(at<0) return;index=at;}
            var from=forward?browseForward:browseBack;var to=forward?browseBack:browseForward;
            while(from.Count>0) {
                var p=from[from.Count-1];from.RemoveAt(from.Count-1);
                var survivors=SamplePages.Surviving(p.Sample,files);int next=Array.FindIndex(files,f=>PicturePath.Comparer.Equals(f,p.Path));if(p.Sample!=null&&survivors==null)continue;if(next<0&&survivors!=null)next=Array.IndexOf(files,survivors[0]);if(next<0)continue;
                if(forward) to.Add(CaptureBrowse());restoringBrowse=true;pageTrail.Clear();
                try {
                    StopSlideshow();ClearGridReturn();samplePage=null;index=next;SetGridSide(p.Side);
                    int start=Array.FindIndex(files,f=>PicturePath.Comparer.Equals(f,p.First));
                    gridStart=start>=0 && next>=start && next<start+p.Side*p.Side?start:next;
                    samplePage=SamplePages.Surviving(p.Sample,files);if(IsSample) gridStart=PageIndex(0);
                    if(IsSample && PageSlot(index)<0) index=PageIndex(0);
                    gridSelectionVisible=false;pendingView=p.Path==files[index]?p:null;Navigate(applyRotationFilter:true);
                } finally { restoringBrowse=false; }return;
            }
            Notice(I18n.T("目前篩選條件下沒有可返回的頁面。"));
        }
        void RestorePendingView() {
            var p=pendingView;if(p==null || p.Path!=current) return;pendingView=null;
            surface.Rotation=p.Rotation;
            if(gridSide>1||viewLock!=null)ApplyViewport(surface,gridSide>1?GridViewport:viewLock);
            else if(p.Fit)surface.Fit(p.Fill);
            else {
                surface.FitMode=false;surface.FillMode=p.Fill;
                surface.Zoom=p.Zoom;surface.Pan=p.Pan;surface.Refresh();
            }
            if(gridSide==1&&!surface.FitMode)Detail();
        }
        void ActivateDeferredOrder() {
            if(deferredFiles==null) return;
            string first=files.Length>0?files[PageStart]:null;files=deferredFiles;deferredFiles=null;
            index=Array.FindIndex(files,p=>PicturePath.Comparer.Equals(p,current));
            if(index<0) index=files.Length>0?0:-1;
            int start=Array.FindIndex(files,p=>PicturePath.Comparer.Equals(p,first));
            gridStart=start>=0?start:Math.Max(0,index);
        }
        string NextReadyLabel() {if(randomPriority) return RandomReadyLabel();
            if(loader==null || index<0) return "";int size=GridModes.Cells(gridSide),start=gridSide>1?PageStart+FolderPages.Count(files,PageStart,size,SeparatePages):index+1;
            int total=PageCount(start);if(total<=0) return "";int ready=0;
            for(int i=0;i<total;i++) if(loader.PreviewReady(files[start+i],GridEdge)) ready++;
            return " · "+(ready==total?I18n.T(gridSide>1?"下一頁已就緒":"下一張已就緒"):I18n.F(gridSide>1?"下一頁 {0}/{1} 就緒":"下一張 {0}/{1} 就緒",ready,total));
        }
        System.Threading.CancellationTokenSource sizeReadCts;
        string CatalogLabel() {
            string[] labels={"清單／目錄順序","檔名↑","檔名↓","拍照日期↑","拍照日期↓","大小↑","大小↓"};
            if(current!=sizePath) {
                var prevSizeCts=sizeReadCts;sizeReadCts=null;if(prevSizeCts!=null){try{prevSizeCts.Cancel();}catch{}}
                sizePath=current;sizeText="";
                if(current!=null) {
                    string path=current;
                    var cts=new System.Threading.CancellationTokenSource();sizeReadCts=cts;var token=cts.Token;
                    System.Threading.Tasks.Task.Run(()=> {
                        using(new ArchiveScope(false,token))
                        using(new PdfSource.PriorityScope(PdfSource.RenderPriority.Preload)) {
                            token.ThrowIfCancellationRequested();
                            return PhotoCatalog.ReadSize(path);
                        }
                    },token).ContinueWith(t=> {
                        try {
                            if(t.IsCanceled || t.IsFaulted || Dispatcher.HasShutdownStarted) return;
                            long? val=t.Result;
                            Dispatcher.BeginInvoke(new Action(()=> {
                                if(sizeReadCts!=cts||current!=path||sizePath!=path)return;
                                sizeText=val.HasValue?(val.Value/1048576.0).ToString("0.##")+" MiB":I18n.T("大小未知");
                                UpdateStatus();
                            }));
                        } finally {
                            try { cts.Dispose(); } catch {}
                        }
                    });
                }
            }
            return I18n.T(labels[(int)catalogOptions.Sort])+(deferredFiles!=null?I18n.T("（下次換頁套用）"):"")+(sizeText.Length>0?" · "+sizeText:"");
        }
    }
}
