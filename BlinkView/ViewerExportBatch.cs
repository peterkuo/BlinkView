using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace BlinkView {
 sealed partial class Viewer {
  TaskCompletionSource<bool> batchExportFinished;
  bool closingAfterExport, batchExportBusy;
  CancellationTokenSource batchExportCancel;

  Dictionary<string,FileStamp> CaptureCopySources(string[] paths,bool copyBrowseList) {
   var selected=new Dictionary<string,FileStamp>(PicturePath.Comparer);
   var containers=new Dictionary<string,FileStamp>(StringComparer.OrdinalIgnoreCase);
   foreach(string path in paths)selected[path]=copyBrowseList&&!picked.Contains(path)
    ?SelectionStamp(path,containers):PickedCopyStamp(path);
   return selected;
  }

  // The disposable review build supplies a folder without interacting with the shell.
  partial void SupplyExportFolder(ref string folder);
  async void CopyPictures(string[] paths,Action closeReview,bool copyBrowseList=false) {
   if(batchExportBusy||fileBusy||restoringWork){Notice(I18n.T("另有檔案工作進行中。"));return;}
   if(paths.Length==0){Notice(NoVisiblePicksMessage());return;}
   batchExportBusy=true;
   batchExportFinished=new TaskCompletionSource<bool>();
   Window progressWindow=null;
   bool finished=false;
   try {
    // The review window owns the last shown thumbnail identities.
    var selected=CaptureCopySources(paths,copyBrowseList);
    closeReview();
    string caption=copyBrowseList?CopyBrowseListLabel(paths.Length):BatchActionLabel(FileAction.Copy,paths.Length);
    string folder=null;
    SupplyExportFolder(ref folder);
    if(folder==null)using(var picker=new System.Windows.Forms.FolderBrowserDialog {
     Description=caption.TrimEnd('…')+I18n.T("（同名檔會另取檔名）"),
     SelectedPath=settings.CopyFolder
    }) {
     if(picker.ShowDialog()!=System.Windows.Forms.DialogResult.OK)return;
     folder=picker.SelectedPath;
    }
    if(closingAfterExport)return;

    batchExportCancel=new CancellationTokenSource();
    var token=batchExportCancel.Token;
    progressWindow=new Window {Owner=this,Title=I18n.T("複製圖片"),FlowDirection=UiFlowDirection,Width=500,Height=220,
     WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=Background,Foreground=Foreground};
    var panel=new StackPanel {Margin=new Thickness(18)};
    progressWindow.Content=panel;
    var status=new TextBlock {Text=I18n.F("正在複製 {0} / {1} 張",0,paths.Length.ToString("N0")),TextWrapping=TextWrapping.Wrap};
    panel.Children.Add(status);
    var bar=new ProgressBar {Height=16,Minimum=0,Maximum=paths.Length,Margin=new Thickness(0,15,0,15)};
    panel.Children.Add(bar);
    var cancel=new Button {Content=I18n.T("取消剩餘複製"),Padding=new Thickness(12,5,12,5)};
    panel.Children.Add(cancel);
    Action cancelCopy=()=>{
     batchExportCancel.Cancel();
     cancel.IsEnabled=false;
     status.Text=I18n.T("正在取消複製。已完成的圖片會保留。");
    };
    cancel.Click+=delegate{cancelCopy();};
    progressWindow.Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e){
     if(!finished){e.Cancel=true;cancelCopy();}
    };

    progressWindow.Show();
    IProgress<Tuple<int,int,string>> reporter=new Progress<Tuple<int,int,string>>(item=>{
     if(!IsLoaded||finished||token.IsCancellationRequested)return;
     status.Text=I18n.F("正在複製 {0} / {1} 張",item.Item1.ToString("N0"),item.Item2.ToString("N0"))+"\n"+item.Item3;
     bar.Value=item.Item1;
    });
    var result=await Task.Run(()=>ExportBatch.RunChecked(paths,folder,selected,token,
     (done,total,name)=>reporter.Report(Tuple.Create(done,total,name))));
    var batch=journal.AddBatch(result.Completed.ToArray());
    finished=true;
    progressWindow.Close();
    progressWindow=null;

    if(!IsLoaded)return;
    int succeeded=result.Completed.Count;
    int remaining=result.Total-succeeded-result.Failed;
    string message=I18n.F("{0} · 成功 {1} 張 · 失敗 {2} 張 · 未處理 {3} 張",result.Cancelled?I18n.T("批次複製已取消"):I18n.T("批次複製完成"),succeeded,result.Failed,remaining);
    if(batch!=null&&batch.CopyUndoUnavailable)message+=" "+I18n.T("此目的地不支援 Ctrl+Z 復原。");
    else if(succeeded>0)message+=I18n.T(settings.ReadOnlyReview
     ?"。關閉唯讀檢閱後，可在本次工作階段按 Ctrl+Z 復原。"
     :"。本次工作階段可按 Ctrl+Z 整批復原。");
    Notice(message);
    if(result.Errors.Count>0&&!closingAfterExport) {
     var summary=new Window {Owner=this,Title=I18n.T("複製結果（失敗項目，最多 200 筆）"),FlowDirection=UiFlowDirection,Width=650,Height=400,
      WindowStartupLocation=WindowStartupLocation.CenterOwner};
     summary.Content=new TextBox {Text=String.Join("\r\n",result.Errors),IsReadOnly=true,
      TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
     summary.Show();
    }
   } catch(Exception ex) {
    if(IsLoaded)Notice(I18n.T("批次複製未完成。")+ex.Message);
   } finally {
    batchExportBusy=false;
    finished=true;
    if(progressWindow!=null)progressWindow.Close();
    if(batchExportCancel!=null){batchExportCancel.Dispose();batchExportCancel=null;}
    batchExportFinished.TrySetResult(true);
   }
  }
 }
}
