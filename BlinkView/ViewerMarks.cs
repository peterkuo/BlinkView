using System;using System.IO;using System.Linq;using System.Collections.Generic;using System.Threading.Tasks;using System.Windows;using System.Windows.Controls;using Microsoft.Win32;
namespace BlinkView {
 sealed partial class Viewer {
  string loadedMarkPath;
  HashSet<string> marked=new HashSet<string>(PicturePath.Comparer);int marksRevision;
  string MarkPrefix(string path) {return path!=null && marked.Contains(path)?"★ ":"";}
  void AcceptMarks(string[] paths) {marksRevision++;loadedMarkPath=settings.MarkListPath;marked=new HashSet<string>(paths,PicturePath.Comparer);UpdateStatus();}
  async void ReloadMarks() {
   string path=settings.MarkListPath;int ticket=++marksRevision;if(!PicturePath.Comparer.Equals(path,loadedMarkPath)) {marked.Clear();loadedMarkPath=path;UpdateStatus();}
   try {var values=await Task.Run(()=>MarkedList.Read(path));if(ticket==marksRevision && path==settings.MarkListPath) AcceptMarks(values);}
   catch(Exception ex) {if(ticket==marksRevision) Notice(I18n.T("無法讀取標記清單：")+ex.Message);}
  }
  string PickMarkList(string existing) {
   var dialog=new SaveFileDialog {Title=I18n.T("選擇或建立標記清單（每行一個完整路徑）"),Filter=I18n.T("UTF-8 文字清單|*.txt"),DefaultExt=".txt",AddExtension=true,OverwritePrompt=false,CheckPathExists=true};
   if(!String.IsNullOrWhiteSpace(existing)) dialog.FileName=existing;
   return dialog.ShowDialog(this)==true?dialog.FileName:null;
  }
  TextBox MarkListField(Panel parent,string path) {
   var row=new DockPanel();parent.Children.Add(row);var button=new Button {Content=I18n.T("選擇／建立…"),Padding=new Thickness(10,4,10,4),Margin=new Thickness(8,0,0,0)};DockPanel.SetDock(button,Dock.Right);row.Children.Add(button);var field=new TextBox {Text=path};row.Children.Add(field);
   button.Click+=delegate {string chosen=PickMarkList(field.Text);if(chosen!=null) field.Text=chosen;};return field;
  }
  async void ToggleMark() {
   if(!RequireSelection() || !CanOrganize(true) || current==null) return;StopSlideshow();
   if(String.IsNullOrWhiteSpace(settings.MarkListPath)) {string chosen=PickMarkList("");if(chosen==null) return;try {var value=settings.Clone();value.MarkListPath=chosen;value.Save();settings.CopyFrom(value);}catch(Exception ex) {Notice(I18n.T("無法保存清單設定：")+ex.Message);return;}}
   string source=current,path=settings.MarkListPath;fileBusy=true;
   try {bool added=false;var values=await Task.Run(()=>MarkedList.Toggle(path,source,out added));AcceptMarks(values);if(viewingMarks) {if(added) pendingUnmarks.Remove(source);else pendingUnmarks.Add(source);}
    Notice(I18n.T(added?"已加入標記清單：":"已取消標記：")+Path.GetFileName(source));if(added && settings.MarkAdvance) AdvanceMarked();}
   catch(Exception ex) {Notice(I18n.T("標記未保存：")+ex.Message);}
   finally {fileBusy=false;UpdateStatus();}
  }
  void AdvanceMarked() {
   if(gridSide==1) {Move(1);return;}int slot=PageSlot(index);if(slot<0) return;
   if(slot+1<PageCount(PageStart)) {ShowGridSelection();JumpTo(PageIndex(slot+1),false);}
   else if(!IsSample && PageStart+PageCount(PageStart)<files.Length) {BrowseGridPage(1);ShowGridSelection();RefreshGrid();}
  }
 }
}
