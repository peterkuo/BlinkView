using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
namespace BlinkView {
 sealed partial class Viewer {
  string[] lastImportErrors=new string[0];
  ListReadOptions lastListOptions=new ListReadOptions();
  void OpenList(string path,bool clearCache,bool preserveOptions=false) {if(preserveOptions) RefreshIncoming(new[]{path},lastListOptions);else StartIncoming(new[]{path},false);}
  ListReadOptions ChooseListFormat(string path,string reason,ListReadOptions prior) {
   var dialog=new Window {Owner=this,Title=I18n.T("指定清單格式"),FlowDirection=UiFlowDirection,Width=680,SizeToContent=SizeToContent.Height,MaxHeight=SystemParameters.WorkArea.Height-40,WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=Background,Foreground=Foreground};
   var panel=new StackPanel {Margin=new Thickness(22)};dialog.Content=new ScrollViewer {Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};panel.Children.Add(new TextBlock {Text=reason,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,12)});
   panel.Children.Add(new TextBlock {Text=I18n.T("文字編碼")});int[] codes={65001,950,936,932,1200,1201};var encoding=new ComboBox {ItemsSource=new[]{I18n.T("UTF-8（自動辨識 BOM）"),I18n.T("Big5／繁體中文"),I18n.T("GBK／簡體中文"),I18n.T("Shift-JIS／日文"),"UTF-16 LE","UTF-16 BE"},SelectedIndex=Math.Max(0,Array.IndexOf(codes,prior.CodePage)),Margin=new Thickness(0,6,0,12)};panel.Children.Add(encoding);
   panel.Children.Add(new TextBlock {Text=I18n.T("完整路徑欄，或資料夾路徑欄")});var pathColumn=new ComboBox {Margin=new Thickness(0,6,0,12)};panel.Children.Add(pathColumn);
   panel.Children.Add(new TextBlock {Text=I18n.T("檔名欄（只有路徑與檔名分成兩欄時指定）")});var nameColumn=new ComboBox {Margin=new Thickness(0,6,0,12)};panel.Children.Add(nameColumn);
   var skip=new CheckBox {Content=I18n.T("第一筆是欄位標題，略過"),IsChecked=true,Foreground=Foreground,Margin=new Thickness(0,6,0,12)};panel.Children.Add(skip);
   var feedback=new TextBlock {TextWrapping=TextWrapping.Wrap};panel.Children.Add(feedback);
   var apply=new Button {Content=I18n.T("重新匯入"),IsDefault=true,Margin=new Thickness(0,14,0,0),Padding=new Thickness(14,7,14,7)};panel.Children.Add(apply);ListReadOptions result=null;
   Action preview=delegate {try {var row=ListReader.Preview(path,new ListReadOptions {CodePage=codes[encoding.SelectedIndex]});pathColumn.ItemsSource=new[]{I18n.T("自動辨識")}.Concat(row.Select((v,i)=>(i+1)+"："+v)).ToArray();nameColumn.ItemsSource=new[]{I18n.T("不另外組合檔名")}.Concat(row.Select((v,i)=>(i+1)+"："+v)).ToArray();pathColumn.SelectedIndex=0;nameColumn.SelectedIndex=0;feedback.Text=I18n.T("選擇自動辨識時，標題會自動判斷。路徑欄不明確時請手動指定。");apply.IsEnabled=true;}catch(Exception ex) {feedback.Text=ex.Message;apply.IsEnabled=false;}};
   encoding.SelectionChanged+=delegate {preview();};preview();apply.Click+=delegate {result=new ListReadOptions {CodePage=codes[encoding.SelectedIndex],PathColumn=pathColumn.SelectedIndex-1,NameColumn=nameColumn.SelectedIndex-1,SkipHeader=skip.IsChecked==true};dialog.DialogResult=true;};dialog.ShowDialog();return result;
  }
 }
}
