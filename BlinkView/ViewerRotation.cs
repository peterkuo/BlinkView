using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace BlinkView {
    sealed partial class Viewer {
        bool savingRotation;
        readonly Queue<int> queuedTurns=new Queue<int>();
        readonly Dictionary<string,int> viewTurns=new Dictionary<string,int>(PicturePath.Comparer);
        readonly HashSet<string> stripMirrors=new HashSet<string>(PicturePath.Comparer);
        int ViewTurns(string path) {
            int turns;
            return path!=null&&viewTurns.TryGetValue(path,out turns)?turns:0;
        }
        void SetTurns(string path,int turns) {
            if(turns%4==0)viewTurns.Remove(path);else viewTurns[path]=turns%4;
        }
        string pendingRotationPath;
        int pendingRotationTurns=1;
        int rotationSaveVersion;
        readonly Dictionary<string,FileStamp> rotationWrites=new Dictionary<string,FileStamp>(PicturePath.Comparer);
        readonly HashSet<string> rotationFilterHold=new HashSet<string>(PicturePath.Comparer);

        void RotateWhenReady(string path) {
            if(pendingRotationPath!=path)return;
            pendingRotationPath=null;
            int turns=pendingRotationTurns;
            pendingRotationTurns=1;
            Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>{
                if(IsLoaded&&!fileBusy&&current==path&&gridSide>1&&focusPath==path)Rotate(path,turns);
            }));
        }

        void Rotate() {Rotate(null,1);}
        void Rotate(int quarterTurns) {Rotate(null,quarterTurns);}

        async void Rotate(string readyGridPath,int quarterTurns=1) {
            int step=((quarterTurns%4)+4)%4;
            if(step==0)return;
            if(!savingRotation&&readyGridPath==null&&!RequireSelection())return;
            if(!savingRotation) {
                StopSequentialHold();StopRandomHold();
                seekTimer.Stop();
                if(slidePlaying)EndSlideshow(false);
            }
            if(!savingRotation&&gridSide>1) {
                int slot=TargetGridSlot();
                if(slot<0||slot>=PageCount(PageStart))return;
                int target=PageIndex(slot);
                focusPath=files[target];
                UpdatePickMarks();
                if(target!=index||awaitingPicture) {
                    pendingRotationPath=files[target];
                    pendingRotationTurns=step;
                    if(target!=index)JumpTo(target,false);
                    return;
                }
            }
            if(savingRotation){queuedTurns.Enqueue(step);return;}
            if(!stripMode&&(awaitingPicture||surface.Picture==null))return;
            string path=current;
            if(path==null||!RequireDrawnFile(path))return;
            bool preview=!settings.SaveJpegRotation||settings.ReadOnlyReview||ArchiveSource.IsEntry(path)||!ImageDirectionWriter.Supports(path);
            queuedTurns.Enqueue(step);
            var displayed=DisplayedStamp(path);
            while(queuedTurns.Count!=0&&IsLoaded) {
                var record=new FileRecord {Action=FileAction.Rotate,Source=path,QuarterTurns=queuedTurns.Dequeue(),ViewOnly=preview};
                if(!await ExecuteTurn(record,null,displayed)){queuedTurns.Clear();break;}
                if(!preview)displayed=record.RotationStamp.Stamp;
            }
        }

        async Task<bool> ExecuteTurn(FileRecord record,bool? forward,FileStamp displayed=null) {
            string path=record.Source;
            int step=forward==false?4-record.QuarterTurns:record.QuarterTurns;
            string physical=ArchiveSource.Container(path);
            FileFingerprint before=null,after=null;
            var restoredImage=forward.HasValue||record.ViewOnly?null:journal.RestoredImage(path,displayed);
            bool written=false;
            fileBusy=true;savingRotation=!forward.HasValue;
            try {
                if(!record.ViewOnly) {
                    ++rotationSaveVersion;
                    if(folderSyncCancel!=null)folderSyncCancel.Cancel();
                    loader.Cancel();
                }
                // In-memory views share history order with disk operations. Never write a container.
                await Task.Run(()=>{
                    if(record.ViewOnly) {
                        var stamp=FileStamp.Read(physical);
                        if(forward.HasValue&&!FileStamp.Same(record.ViewStamp,stamp))throw new FileChangedException(physical);
                        record.ViewStamp=stamp;
                        return;
                    }
                    before=forward.HasValue?FileFingerprint.Read(physical):FileFingerprint.ReadDisplayed(physical,displayed,restoredImage);
                    if(forward.HasValue&&(record.RotationStamp==null||!record.RotationStamp.Matches(before)))
                        throw new FileChangedException(physical);
                    if(ArchiveSource.IsEntry(path))throw new FileChangedException(path);
                    var published=ImageDirectionWriter.SaveRotationChecked(path,step,before.Stamp);
                    written=true;
                    after=FileFingerprint.Read(path);
                    // A competing rename between publication and hashing must never
                    // inherit this rotation's journal, rating or checked state.
                    if(!FileStamp.Same(published,after.Stamp))throw new FileChangedException(path);
                });
                journal.CommitRotation(record,before,after,forward);
            } catch(Exception ex) {
                if(written&&!forward.HasValue)journal.CommitRotation(record,before,null,null);
                Notice(ex.GetBaseException().Message);
                return false;
            } finally {fileBusy=savingRotation=false;}
            if(!IsLoaded)return true;
            if(written) {
                RefreshRotatedPick(path,before.Stamp,after.Stamp);
                RefreshRotatedRating(path,before.Stamp,after.Stamp);
                // A checkpoint stores every catalog identity, even if this
                // particular image has no rating and is currently unchecked.
                PicksChanged();
            }
            bool here=PicturePath.Comparer.Equals(current,path);
            if(record.ViewOnly) {
                SetTurns(path,ViewTurns(path)+step);
            } else {
                var stamp=FileStamp.Read(path);
                if(stamp!=null) {
                    if(folderMonitor!=null)rotationWrites[path]=stamp;
                    if(FileFilter.MatchesSize(catalogOptions,stamp.Length))rotationFilterHold.Remove(path);
                    else rotationFilterHold.Add(path);
                }
                sizePath=infoDataPath=null;HeicProbeCache.Invalidate(path);
                loader.Reset(false);loader.Invalidate(path);
                Notice(I18n.F("已將旋轉方向無損存回 {0} 原檔。",ImageDirectionWriter.FormatLabel(path)));
            }
            if(stripMode) {
                stripEntryBase=null;
                if(here) {
                    double vh=StripViewportHeight(),dummy=0;
                    double w=stripPlan.PixelWidthOf(index),h=stripPlan.PixelHeightOf(index);
                    if(w>0&&h>0&&(step&1)!=0)stripPlan.UpdateAspect(index,h,w,ref dummy,vh);
                    StopStripAnimation();
                    stripScrollY=stripTargetScrollY=stripPlan.ScrollForPageCenter(index,0.5,vh);
                }
                SyncStripVisibleAspects(true);RequestStripWindow(true);stripSurface.Redraw(false);
            } else if(!record.ViewOnly) {
                if(here)surface.Rotation=ViewTurns(path)*90;
                if(current!=null)Request(detailPath==current);
            } else if(here) {
                surface.Rotation=ViewTurns(path)*90;
                var view=gridSide>1?GridViewport:viewLock;
                if(view!=null)ApplyViewport(surface,view);
                else if(surface.FitMode)surface.Fit(surface.FillMode);else surface.Refresh();
                SchedulePhotoResize();
            }
            if(gridSide>1)RefreshGrid();
            return true;
        }

        void ApplyRotatedSizeFilter() {
            var prior=files;
            int first=gridSide==1?index:PageStart;
            int destination=RotationFilter.NextIndex(prior,index,direction,rotationFilterHold);
            int firstVisible=RotationFilter.NextIndex(prior,first,1,rotationFilterHold);
            files=prior.Where(path=>!rotationFilterHold.Contains(path)).ToArray();
            if(deferredFiles!=null)
                deferredFiles=deferredFiles.Where(path=>!rotationFilterHold.Contains(path)).ToArray();
            rotationFilterHold.Clear();
            samplePage=SamplePages.Surviving(samplePage,files);
            if(files.Length==0)return;
            index=Math.Max(0,Array.IndexOf(files,prior[destination]));
            if(gridSide>1) {
                gridStart=IsSample?Array.IndexOf(files,samplePage[0]):Math.Max(0,Array.IndexOf(files,prior[firstVisible]));
                if(PageSlot(index)<0)index=PageIndex(0);
            }
            if(focusPath!=null&&Array.IndexOf(files,focusPath)<0)focusPath=null;
            randomSamples.Reset();
        }
    }
}
