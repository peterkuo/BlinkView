using System;using System.IO;using System.Linq;using System.Threading.Tasks;using System.Windows;using System.Windows.Controls;using System.Windows.Input;
namespace BlinkView {
 sealed partial class Viewer {
  bool holdRenamedOrder,renameDialogOpen;string[] refreshOrder;string refreshSelected;
  async void RenameCurrent(string explicitTarget=null,StripFileTarget stripTarget=null) {
   if(!CanModifyFiles()||!CanOrganize())return;
   string source=explicitTarget??FocusedPicture();
   if(!RequireFileTarget(source,stripTarget))return;
   if(ArchiveSource.IsEntry(source)){Notice(I18n.T("封存檔內圖片為唯讀。"));return;}
   StopSlideshow();ActivateDeferredOrder();
   var displayed=DisplayedStamp(source);
   var restoredImage=journal.RestoredImage(source,displayed);
   int generation=openVersion;
   FileFingerprint confirmed;
   preparingFiles=true;
   try {confirmed=await Task.Run(()=>FileFingerprint.ReadDisplayed(source,displayed,restoredImage));}
   catch(Exception ex) {if(generation==openVersion&&IsLoaded)ReportTargetError(source,ex);return;}
   finally {preparingFiles=false;}
   if(generation!=openVersion||!IsLoaded||!CanModifyFiles()||!CanOrganize()||
      !RequireFileTarget(source,stripTarget)||!FileStamp.Same(displayed,DisplayedStamp(source)))return;
   int sourceIndex=Array.IndexOf(files,source);
   var dialog=new Window {Owner=this,Title=I18n.T("重新命名"),FlowDirection=UiFlowDirection,Width=560,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize,WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=Background,Foreground=Foreground};
   var panel=new StackPanel {Margin=new Thickness(22)};dialog.Content=panel;panel.Children.Add(new TextBlock {Text=I18n.F("主檔名（保留副檔名 {0}）",Path.GetExtension(source)),Margin=new Thickness(0,0,0,10)});
   var field=new TextBox {Text=Path.GetFileNameWithoutExtension(source),Margin=new Thickness(0,0,0,12)};panel.Children.Add(field);var error=new TextBlock {TextWrapping=TextWrapping.Wrap};panel.Children.Add(error);
   var row=new StackPanel {Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};panel.Children.Add(row);var save=new Button {Content=I18n.T("重新命名"),IsDefault=true,Padding=new Thickness(14,6,14,6),Margin=new Thickness(0,10,10,0)};row.Children.Add(save);var cancel=new Button {Content=I18n.T("取消"),IsCancel=true,Padding=new Thickness(14,6,14,6),Margin=new Thickness(0,10,0,0)};row.Children.Add(cancel);bool running=false;
   save.Click+=async delegate {
    if(running) return;
    if(stripTarget!=null&&!RequireFileTarget(source,stripTarget)){dialog.DialogResult=false;return;}
    string target;try {target=RenamePolicy.Target(source,field.Text);if(target==source) {dialog.DialogResult=true;return;}if(!String.Equals(source,target,StringComparison.OrdinalIgnoreCase)) FileJournal.Vacant(target);}catch(Exception ex) {error.Text=ex.Message;field.Focus();return;}
    running=true;save.IsEnabled=cancel.IsEnabled=field.IsEnabled=false;
    bool success=await RunFileAction(changed=> {var record=journal.RenameVerified(source,target,catalogFiles,sourceIndex,confirmed);record.Root=recursiveRoot;record.Folder=openedFolder;record.ListPath=listSource;return record;},false,false);
    running=false;if(success) dialog.DialogResult=true;else {save.IsEnabled=cancel.IsEnabled=field.IsEnabled=true;error.Text=I18n.T("未完成，請修改名稱或取消。");field.Focus();}
   };
   dialog.Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e) {if(running) e.Cancel=true;};
   dialog.PreviewKeyDown+=delegate(object sender,KeyEventArgs e) {if(e.Key==Key.Escape) {e.Handled=true;if(!running) dialog.Close();}};
   dialog.Loaded+=delegate {field.Focus();field.SelectAll();};renameDialogOpen=true;try {dialog.ShowDialog();}finally {renameDialogOpen=false;}
  }
  void RemapPoint(BrowsePoint point,string from,string to) {if(point==null) return;point.Path=RenamePolicy.Replace(point.Path,from,to);point.First=RenamePolicy.Replace(point.First,from,to);point.Sample=RenamePolicy.Replace(point.Sample,from,to);}
  void RemapView(string from,string to) {
   bool remapStrip=stripMode&&stripFilesSnapshot==files;
   hiddenGridTarget=RenamePolicy.Replace(hiddenGridTarget,from,to);
   files=RenamePolicy.Replace(files,from,to);catalogFiles=RenamePolicy.Replace(catalogFiles,from,to);deferredFiles=RenamePolicy.Replace(deferredFiles,from,to);samplePage=RenamePolicy.Replace(samplePage,from,to);returnSample=RenamePolicy.Replace(returnSample,from,to);refreshOrder=RenamePolicy.Replace(refreshOrder,from,to);refreshSelected=RenamePolicy.Replace(refreshSelected,from,to);
   current=RenamePolicy.Replace(current,from,to);presentedPath=RenamePolicy.Replace(presentedPath,from,to);detailPath=RenamePolicy.Replace(detailPath,from,to);returnGridFirst=RenamePolicy.Replace(returnGridFirst,from,to);returnGridSelected=RenamePolicy.Replace(returnGridSelected,from,to);
   // A rename preserves page order and geometry. Rebind the list, then wait for fresh paint.
   if(remapStrip) {
    stripFilesSnapshot=files;stripDrawnPaths.Clear();stripDrawnStamps.Clear();
    stripSurface.Redraw(false);
   }
   if(rotationFilterHold.Remove(from))rotationFilterHold.Add(to);
   returnGridFocus=RenamePolicy.Replace(returnGridFocus,from,to);
   if(returnGridViewport!=null)returnGridViewport=returnGridViewport.Remap(from,to);
   if(restoringGridViewport!=null)restoringGridViewport=restoringGridViewport.Remap(from,to);
   var pendingCells=restoringGridCells.Select(p=>RenamePolicy.Replace(p,from,to)).ToArray();
   restoringGridCells.Clear();restoringGridCells.UnionWith(pendingCells);
   gridViewPage=RenamePolicy.Replace(gridViewPage,from,to);
   foreach(var point in browseBack.Concat(browseForward)) RemapPoint(point,from,to);
   RemapPoint(pendingView,from,to);RemapPoint(emptyFilterView,from,to);
   for(int i=0;i<cellPaths.Length;i++) cellPaths[i]=RenamePolicy.Replace(cellPaths[i],from,to);randomSamples.Reset();
   sizePath=null;infoDataPath=null;
  }
  async Task ApplyRename(FileRecord record,bool undoing,bool history) {
   string from=undoing?record.Destination:record.Source,to=undoing?record.Source:record.Destination;
   bool wasVisible=files.Contains(from,StringComparer.OrdinalIgnoreCase);
   if(openingSource!=null)openingSource.RemapFile(from,to);
   if(picked.Contains(from)||photoStars.ContainsKey(from)) {
    var delivered=record.CheckedTarget(to);
    if(picked.Remove(from)) {
     var previous=PickedCopyStamp(from);
     pickedCopyStamps.Remove(from);picked.Add(to);
     pickedCopyStamps[to]=FileStamp.Same(previous,record.MoveSource)?delivered:null;
    }
    StarMark mark;
    if(photoStars.TryGetValue(from,out mark)) {
     photoStars.Remove(from);starsDirty=true;
     if(delivered!=null&&mark.Identity==record.MoveSource.SessionIdentity())
      photoStars[to]=new StarMark(mark.Value,delivered.SessionIdentity());
    }
   }
   pickRound.Remap(from,to);RemapSnapshot(mother,from,to);PicksChanged();
   focusPath=RenamePolicy.Replace(focusPath,from,to);anchor=RenamePolicy.Replace(anchor,from,to);
   if(pickedWindowPlacement!=null)pickedWindowPlacement.SelectedPath=RenamePolicy.Replace(pickedWindowPlacement.SelectedPath,from,to);
   // Renaming changes NTFS ChangeTime and long-image row sources still refer to the old path.
   loader.Invalidate(from);loader.Invalidate(to);RemapView(from,to);RemapSnapshot(marksReturn,from,to);if(pendingUnmarks.Remove(from)) pendingUnmarks.Add(to);deferredFiles=null;holdRenamedOrder=!settings.RenameRefresh;
   string markWarning="";if(!String.IsNullOrWhiteSpace(settings.MarkListPath)) {
    try {var marks=await Task.Run(()=>MarkedList.Rename(settings.MarkListPath,from,to));AcceptMarks(marks);}
    catch(Exception ex) {markWarning="\n"+I18n.T("已改名，標記清單更新失敗。")+" "+ex.Message;}
   }
   string updateNote="";
   bool updated=false;
   if(settings.RenameRefresh||catalogOptions.Pairing!=RawPairMode.Separate) {
    string failure=I18n.T("已取消清單更新。");
    updated=await ApplyCatalog(current,preserve:!settings.RenameRefresh,fileOperation:true,reportError:reason=>failure=reason,releaseRotationHold:true);
    if(!updated) {
     holdRenamedOrder=true;
     updateNote=" · "+I18n.T("已改名，清單未更新。按 F5 重新整理。")+" "+failure;
    }
    else if(wasVisible&&!files.Contains(to,StringComparer.OrdinalIgnoreCase))updateNote=" · "+I18n.T("已移出目前篩選結果。");
   }else {
    var options=CopyOptions(catalogOptions);
    try {
     if(!await Task.Run(()=>FileFilter.Compile(options)(to)))updateNote=" · "+I18n.T("重新整理後將移出篩選結果。");
    }catch(Exception){}
   }
   if(!updated&&current!=null) {resetViewOnLoad=awaitingPicture;Request(detailPath==current);UpdateStatus();}
   RememberFolder();
   Notice((history?(undoing?I18n.T("已復原"):I18n.T("已重做"))+" · "+I18n.T("重新命名"):I18n.T("已重新命名"))+" · "+Path.GetFileName(to)+updateNote+markWarning);
  }
 }
}
