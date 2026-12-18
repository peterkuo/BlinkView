using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
namespace BlinkView {
    sealed partial class Viewer {
        readonly RecentFolders recentFolders=new RecentFolders(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"BlinkView","recent-folders.txt"));
        StackPanel recentWelcomePanel;
        readonly DispatcherTimer readingCheckpoint=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(750) };
        OpeningSource resumeOwner;
        string resumeDocument;
        bool? resumeRecursion;
        RecentFolders.ReadingPosition pendingResume,lastPosition;
        long positionChanged,firstUnsavedChange;
        bool resumeStarting,positionDirty;

        void BeginReadingResume(string doc,RecentFolders.ReadingPosition saved,bool? recursive=null) {
            readingCheckpoint.Stop();
            resumeOwner=openingSource;resumeDocument=doc;resumeRecursion=recursive;
            lastPosition=pendingResume=saved;positionDirty=false;
        }
        bool TrackingReadingPosition {
            get {return resumeOwner!=null&&resumeOwner==openingSource&&settings.RememberFolder&&!viewingMarks;}
        }
        bool FitsRemainingStripPage(RecentFolders.ReadingPosition p) {
            double width=p.Fit?StripViewportWidth():p.Width/surface.DeviceScale;
            return (1-p.Y)*width*p.PixelHeight/p.PixelWidth>=StripViewportHeight()+1;
        }
        static bool InReadingFolder(string page,string folder,bool recursive) {
            if(!FolderChanges.Within(page,folder))return false;
            if(recursive)return true;
            string parent=Path.GetDirectoryName(page);
            return parent!=null&&String.Equals(parent.TrimEnd('\\','/'),folder.TrimEnd('\\','/'),StringComparison.OrdinalIgnoreCase);
        }
        RecentFolders.ReadingPosition CaptureStripReadingPosition() {
            if(!stripMode)return null;
            var p=new RecentFolders.ReadingPosition();
            if(stripFilesSnapshot!=files||stripPlan.Count!=files.Length||files.Length==0)return null;
            // Anchor the top visible pixel. Learning an earlier page's height moves its
            // absolute scroll offset but does not change this page-relative coordinate.
            int at=stripPlan.FindIndexAtY(stripScrollY);
            p.Page=files[at];p.PixelWidth=stripPlan.PixelWidthOf(at);p.PixelHeight=stripPlan.PixelHeightOf(at);
            if(p.PixelWidth<=0||p.PixelHeight<=0)return null;
            double w=stripPlan.WidthOf(at);
            p.Width=w*surface.DeviceScale;p.X=StripPlan.PageCenter(w,StripItemPan(p.Page,w,StripViewportWidth()));
            p.Y=Unit((stripScrollY-stripPlan.TopOf(at))/stripPlan.HeightOf(at));p.Fit=stripFitWidth;p.Strip=true;
            p.ReferenceWidth=stripWidthReference;p.Scale=stripPhysicalZoom;
            return p;
        }
        void ObserveReadingPosition() {
            if(!TrackingReadingPosition||resumeStarting||pendingResume!=null||WindowState==WindowState.Minimized||
                !IsLoaded||current==null||gridSide!=1||awaitingPicture||singleLoupeActive||leftLoupeActive||
                PresentationSource.FromVisual(surface)==null)return;
            RecentFolders.ReadingPosition p;
            if(stripMode) {
                p=CaptureStripReadingPosition();if(p==null)return;
            } else {
                if(!HasPresentedView)return;
                p=new RecentFolders.ReadingPosition();
                p.Page=current;p.PixelWidth=surface.Picture.Width;p.PixelHeight=surface.Picture.Height;
                p.Width=p.PixelWidth*surface.Zoom*surface.DeviceScale;
                var size=OrientedImageSize(surface);
                double x=StripPlan.PageCenter(size.Width*surface.Zoom,surface.Pan.X);
                var center=RotatePagePoint(new Point(surface.FlipHorizontal?1-x:x,StripPlan.PageCenter(size.Height*surface.Zoom,surface.Pan.Y)),-surface.Rotation);
                p.X=center.X;p.Y=center.Y;p.Fit=surface.FitMode;p.Fill=surface.FillMode;
                p.Rotation=(surface.Rotation%360+360)%360;p.Flip=surface.FlipHorizontal;
            }
            if(p.Width<=0||p.Same(lastPosition))return;
            if(resumeRecursion.HasValue) {
                if(!InReadingFolder(p.Page,resumeDocument,resumeRecursion.Value))return;
            } else if(!FolderChanges.Within(p.Page,resumeDocument))return;
            lastPosition=p;positionChanged=DateTime.UtcNow.Ticks;
            if(!positionDirty)firstUnsavedChange=positionChanged;
            positionDirty=true;
            if(!readingCheckpoint.IsEnabled)readingCheckpoint.Start();
        }
        void FlushReadingPosition() {
            if(!TrackingReadingPosition||!positionDirty||recentFolders.PutPosition(resumeDocument,resumeRecursion,lastPosition,positionChanged)) {
                positionDirty=false;readingCheckpoint.Stop();
            }
        }
        void CheckpointIfDue(object sender,EventArgs args) {
            long now=DateTime.UtcNow.Ticks;
            if(now-positionChanged>=TimeSpan.TicksPerMillisecond*650||now-firstUnsavedChange>=TimeSpan.TicksPerSecond*5)
                FlushReadingPosition();
        }
        bool RestoreSingleReadingPosition() {
            var p=pendingResume;
            if(!TrackingReadingPosition||p==null||p.Page!=current||surface.Picture==null)return false;
            double scale=p.Width/(surface.Picture.Width*surface.DeviceScale);
            SetTurns(current,p.Rotation/90);
            if(p.Flip)stripMirrors.Add(current);else stripMirrors.Remove(current);
            surface.Rotation=p.Rotation;surface.FlipHorizontal=p.Flip;
            surface.FitMode=p.Fit&&!p.Strip;surface.FillMode=p.Fill;surface.RetainFitPlacement=surface.FitMode;
            surface.Zoom=scale;
            if(surface.FitMode)surface.Refresh();
            var size=OrientedImageSize(surface);
            double w=size.Width*surface.Zoom,h=size.Height*surface.Zoom;
            var center=RotatePagePoint(new Point(p.X,p.Y),p.Rotation);
            double y=(0.5-center.Y)*h-(p.Strip?surface.ActualHeight*0.5:0);
            surface.Pan=new Vector((0.5-(p.Flip?1-center.X:center.X))*w,y);
            if(HorizontalDocument()!=null)RememberPdfPan(w,surface.ActualWidth,surface.Pan.X);
            surface.Refresh();pendingResume=null;
            return true;
        }
        long recentPageStamp;
        int recentOpenVersion;
        string recentPage;
        void NoteRecentPage() {
            if(recentPage==current&&recentOpenVersion==openVersion)return;
            recentOpenVersion=openVersion;recentPage=current;
            recentPageStamp=DateTime.UtcNow.Ticks;
        }
        void RememberFolder() {
            if(TrackingReadingPosition&&gridSide==1) {ObserveReadingPosition();FlushReadingPosition();return;}
            if(!settings.RememberFolder||current==null||awaitingPicture) return;
            if(openedFolder!=null && listSource==null) {
                recentFolders.PutObserved(openedFolder,recursiveRoot!=null,current,recentPageStamp,
                    openingSource!=null&&!openingSource.IsSingleSource(openedFolder));
            } else if(ArchiveSource.IsEntry(current))
                recentFolders.PutObserved(ArchiveSource.Container(current),null,current,recentPageStamp,false);
        }
        string RememberedPicture(string folder,bool recursive) {
            if(!settings.RememberFolder) return null;string path=recentFolders.Get(folder,recursive);
            if(path==null || !File.Exists(path) || !settings.ScanExtensions().Contains(Path.GetExtension(path)) || !FileFilter.Compile(catalogOptions)(path)) return null;
            return recursive?FolderChanges.Within(path,folder)?path:null:String.Equals(Path.GetDirectoryName(path),folder,StringComparison.OrdinalIgnoreCase)?path:null;
        }
        int recentRequest;
        async void OpenRecentEntry(RecentFolders.RecentItem item) {
            if(item==null||fileBusy||restoringWork||benchmarking) return;
            int ticket=++recentRequest,opening=openVersion,incoming=incomingVersion;
            bool found=await System.Threading.Tasks.Task.Run(()=>item.IsArchive?File.Exists(item.TargetPath):Directory.Exists(item.TargetPath));
            if(!IsLoaded||ticket!=recentRequest||opening!=openVersion||incoming!=incomingVersion||
                fileBusy||restoringWork||benchmarking)return;
            if(!found){Notice(I18n.T("路徑暫時無法存取或不存在，保留原工作。"));return;}
            if(item.IsArchive) StartIncoming(new[]{item.TargetPath},false);
            else OpenPath(item.TargetPath,item.Recursive);
        }
        void ClearRecentHistory() {
            if(!recentFolders.Clear()) {
                Notice(I18n.T("無法清除最近瀏覽紀錄，請稍後再試。"));
                return;
            }
            positionDirty=false;readingCheckpoint.Stop();
            recentRequest++;
            RefreshWelcomeRecents();
            Notice(I18n.T("已清除最近瀏覽紀錄。"));
        }
        void RefreshWelcomeRecents() {
            if(recentWelcomePanel!=null) {
                recentWelcomePanel.Children.Clear();
                recentWelcomePanel.Visibility=Visibility.Collapsed;
            }
        }
    }
}
