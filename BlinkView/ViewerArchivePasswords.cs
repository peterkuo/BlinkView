using System;using System.Collections.Generic;using System.IO;using System.Linq;using System.Threading;using System.Threading.Tasks;using System.Windows;using System.Windows.Controls;using System.Windows.Input;using System.Windows.Media;
namespace BlinkView {
 sealed partial class Viewer {
  readonly SemaphoreSlim passwordDialogs=new SemaphoreSlim(1,1);string lastPasswordArchive,failedPasswordArchive;string[] lastOtherTargets;
  void InitializeArchivePasswords() {
   ArchivePasswords.Vault=Settings.Temporary?null:PasswordVault.WindowsVault();ArchivePasswords.Prompt=AskArchivePassword;
   ArchivePasswords.Notice=text=>{if(!Dispatcher.HasShutdownStarted)Dispatcher.BeginInvoke(new Action(()=>Notice(I18n.T(text))));};
   ArchivePasswords.Unlocked=(file,entry)=>{
    if(!Dispatcher.HasShutdownStarted)Dispatcher.BeginInvoke(new Action(()=>{
     if(IsLoaded&&(IsVisibleArchive(file)||incomingBusy))Notice(PasswordUnlockMessage(entry));
    }));
   };
   ArchiveSource.Progress=(archive,text)=>{if(!Dispatcher.HasShutdownStarted)Dispatcher.BeginInvoke(new Action(()=>{if(IsVisibleArchive(archive)||incomingBusy)Notice(text);}));};
  }
  bool IsVisibleArchive(string archive) {return (gridSide>1?VisiblePage():current==null?new string[0]:new[]{current}).Any(p=>String.Equals(ArchiveSource.Container(p),archive,StringComparison.OrdinalIgnoreCase));}
  static Border PasswordSafetyNotice(string message) {
   var row=new DockPanel();
   row.Children.Add(new TextBlock {Text="⚠",FontFamily=new FontFamily("Segoe UI Symbol"),FontSize=18,
    Foreground=SystemParameters.HighContrast?SystemColors.WindowTextBrush:Brushes.DarkGoldenrod,Margin=new Thickness(0,0,8,0)});
   row.Children.Add(new TextBlock {Text=message,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center});
   return new Border {Child=row,Background=new SolidColorBrush(Color.FromArgb(24,235,168,0)),CornerRadius=new CornerRadius(4),
    Padding=new Thickness(10,8,10,8),Margin=new Thickness(0,0,0,12)};
  }
  PasswordChoice AskArchivePassword(string archive,bool explicitRequest,bool wrong,CancellationToken token) {
   if(Dispatcher.HasShutdownStarted)return new PasswordChoice {Deferred=true};bool timedOut=ArchiveScope.CandidatesTimedOut;passwordDialogs.Wait(token);
   try{return Dispatcher.Invoke(new Func<PasswordChoice>(()=>{
    if(!IsLoaded||(!explicitRequest&&!IsVisibleArchive(archive)))return new PasswordChoice {Deferred=true};lastPasswordArchive=archive;
    var dialog=new Window {Owner=this,Title=I18n.T("檔案密碼"),FlowDirection=UiFlowDirection,Width=520,SizeToContent=SizeToContent.Height,MaxHeight=SystemParameters.WorkArea.Height-40,ResizeMode=ResizeMode.NoResize,WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=Background,Foreground=Foreground};var panel=new StackPanel {Margin=new Thickness(20)};dialog.Content=new ScrollViewer {Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    panel.Children.Add(new TextBlock {ToolTip=archive,Text=Path.GetFileName(archive)+"\n"+(wrong?I18n.T("密碼無效，或檔案已損壞；可重新輸入或取消。"):timedOut?I18n.T("自動嘗試尚未完成。可輸入密碼或繼續嘗試。"):I18n.T("可用密碼未能解鎖，請輸入密碼。")),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,12)});
    var input=new PasswordBox {Background=Brushes.White,Foreground=Brushes.Black,Margin=new Thickness(0,0,0,12)};panel.Children.Add(input);
    var remember=new CheckBox {Content=new TextBlock {Text=I18n.T("記住此檔案的密碼"),TextWrapping=TextWrapping.Wrap},Foreground=Foreground,Margin=new Thickness(0,4,0,4)};var common=new CheckBox {Content=new TextBlock {Text=I18n.T("加入常用密碼清單（PDF 與壓縮檔共用）"),TextWrapping=TextWrapping.Wrap},Foreground=Foreground,Margin=new Thickness(0,4,0,4)};panel.Children.Add(remember);panel.Children.Add(common);
    var commonExtra=new StackPanel {Margin=new Thickness(20,4,0,4),Visibility=Visibility.Collapsed};
    commonExtra.Children.Add(new TextBlock {Text=I18n.T("密碼名稱（選填）"),Margin=new Thickness(0,0,0,4)});
    var noteBox=new TextBox {Background=Brushes.White,Foreground=Brushes.Black,MaxLength=200,Margin=new Thickness(0,0,0,6)};commonExtra.Children.Add(noteBox);
    panel.Children.Add(commonExtra);
    common.Checked+=delegate{commonExtra.Visibility=Visibility.Visible;};common.Unchecked+=delegate{commonExtra.Visibility=Visibility.Collapsed;};
    panel.Children.Add(PasswordSafetyNotice(I18n.T("私人或機密檔案請勿勾選。兩項都不勾選時，輸入的密碼只供本次程式使用。")));
    var row=new WrapPanel {HorizontalAlignment=HorizontalAlignment.Right};panel.Children.Add(row);var ok=new Button {Content=I18n.T("解鎖"),IsDefault=true,Padding=new Thickness(18,6,18,6)};var cancel=new Button {Content=I18n.T("取消"),IsCancel=true,Margin=new Thickness(10,0,0,0),Padding=new Thickness(18,6,18,6)};row.Children.Add(ok);PasswordChoice result=null;
    if(timedOut) {
     var more=new Button {Content=I18n.T("繼續嘗試常用密碼"),Margin=new Thickness(10,0,0,0),Padding=new Thickness(18,6,18,6)};
     more.Click+=delegate {result=new PasswordChoice{Continue=true};dialog.DialogResult=true;};
     row.Children.Add(more);
    }
    row.Children.Add(cancel);
    ok.Click+=delegate{if(input.Password.Length>1024){MessageBox.Show(dialog,I18n.T("密碼最多 1024 字元。"));return;}result=new PasswordChoice {Password=input.Password,Remember=remember.IsChecked==true,Common=common.IsChecked==true,Note=(noteBox.Text??"").Trim()};dialog.DialogResult=true;};dialog.Loaded+=delegate{input.Focus();};
    using(token.Register(()=>{if(!Dispatcher.HasShutdownStarted)Dispatcher.BeginInvoke(new Action(()=>{if(dialog.IsVisible)dialog.Close();}));})){if(token.IsCancellationRequested)return new PasswordChoice {Deferred=true};dialog.ShowDialog();}input.Clear();if(!token.IsCancellationRequested){failedPasswordArchive=result==null?archive:null;UpdateRetryActions();}return result;
   }));}finally{passwordDialogs.Release();}
  }
  string PasswordTarget() {return ArchiveSource.IsEntry(current)?ArchiveSource.Container(current):lastPasswordArchive;}
  string PasswordRetryLabel(string path) {return I18n.F("重新輸入檔案密碼：{0}",Path.GetFileName(path));}
  static string PasswordUnlockMessage(PasswordCandidate entry) {
   if(!String.IsNullOrEmpty(entry.Name))return I18n.F("已用「{0}」解鎖",entry.Name);
   if(entry.SavedForFile)return I18n.T("已用此檔案儲存的密碼解鎖");
   return I18n.T(entry.Common?"已用常用密碼解鎖":"已用本次輸入的密碼解鎖");
  }
  async void RetryArchivePassword(string path) {
   if(path==null||fileBusy||restoringWork||incomingBusy)return;
   string selected=current;
   try {
    await Task.Run(()=>ArchivePasswords.Retry(path));
    if(!IsLoaded||selected!=current)return;
    failedPasswordArchive=null;
    UpdateRetryActions();
    if(IsVisibleArchive(path))RetryCurrentPage();else OpenPath(path);
   } catch {Notice(I18n.T("無法重試：檔案不存在或無法存取。"));}
  }
  static string ImportPasswordFile(string path,List<CommonPasswordEntry> values) {
   int added=0,skipped=0;
   var existing=new System.Collections.Generic.HashSet<string>(values.Select(x=>x.Password),StringComparer.Ordinal);
   foreach(string rawLine in File.ReadAllLines(path)) {
    if(String.IsNullOrEmpty(rawLine))continue;
    string line=rawLine.TrimEnd('\r','\n');
    if(line.Length==0)continue;
    string pwd=line,note="";
    int tab=line.IndexOf('\t');
    if(tab>0){pwd=line.Substring(0,tab);note=line.Substring(tab+1).Trim();}
    if(pwd.Length==0||pwd.Length>1024||!existing.Add(pwd)){skipped++;continue;}
    if(values.Count>=PasswordVault.CommonLimit){skipped++;continue;}
    if(note.Length>200)note=note.Substring(0,200);
    values.Add(new CommonPasswordEntry{Password=pwd,Note=note});
    added++;
   }
   return I18n.F("已匯入 {0} 筆密碼（略過 {1} 筆重複或超額）。記得按「儲存清單設定」套用。",added,skipped)
    +"\n\n"+I18n.T("原始文字檔仍含明文密碼，請妥善保管或自行刪除。");
  }
  void ArchivePasswordSettings() {
   var vault=ArchivePasswords.Vault;if(vault==null)return;bool commonOn;string revision;CommonPasswordEntry[] snapshot;try{snapshot=vault.EditCommonEntries(out commonOn,out revision);}catch(Exception ex){Notice(ex.Message);return;}var values=snapshot.ToList();
   var dialog=new Window {Owner=this,Title=I18n.T("檔案密碼管理"),FlowDirection=UiFlowDirection,Width=600,SizeToContent=SizeToContent.Height,MaxHeight=SystemParameters.WorkArea.Height-40,WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=Background,Foreground=Foreground};
   var panel=new StackPanel {Margin=new Thickness(18)};dialog.Content=new ScrollViewer {Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
   panel.Children.Add(PasswordSafetyNotice(I18n.T("請勿儲存私人或機密檔案的密碼。密碼由目前 Windows 帳戶加密保護，但同一帳戶下的其他程式仍可能讀取。")));
   var enabled=new CheckBox {Content=new TextBlock{Text=I18n.T("自動嘗試 PDF 與壓縮檔的常用密碼（最多 200 筆）"),TextWrapping=TextWrapping.Wrap},IsChecked=commonOn,Foreground=Foreground,Margin=new Thickness(0,0,0,6)};panel.Children.Add(enabled);
   var showPlain=new CheckBox {Content=new TextBlock{Text=I18n.T("顯示明文密碼（僅限本次開啟的視窗）"),TextWrapping=TextWrapping.Wrap},IsChecked=false,Foreground=Foreground,Margin=new Thickness(0,0,0,8)};panel.Children.Add(showPlain);
   var list=new ListBox {Height=190,Margin=new Thickness(0,0,0,10)};panel.Children.Add(list);
   Action refresh=()=>{
    int sel=list.SelectedIndex;
    bool plainAll=showPlain.IsChecked==true;
    list.ItemsSource=values.Select((x,i)=>{
     string pwd=plainAll?x.Password:"••••••••";
     string note=String.IsNullOrWhiteSpace(x.Note)?"":"  —  "+x.Note;
     return (i+1)+". "+pwd+note;
    }).ToArray();
    if(sel>=0&&sel<values.Count) list.SelectedIndex=sel;
   };
   refresh();
   showPlain.Checked+=delegate{refresh();};showPlain.Unchecked+=delegate{refresh();};
   panel.Children.Add(new TextBlock {Text=I18n.T("密碼"),Margin=new Thickness(0,2,0,4)});
   var input=new PasswordBox {Background=Brushes.White,Foreground=Brushes.Black,Margin=new Thickness(0,0,0,8)};panel.Children.Add(input);
   panel.Children.Add(new TextBlock {Text=I18n.T("密碼名稱（選填）"),Margin=new Thickness(0,0,0,4)});
   var noteInput=new TextBox {Background=Brushes.White,Foreground=Brushes.Black,MaxLength=200,Margin=new Thickness(0,0,0,6)};panel.Children.Add(noteInput);
   list.SelectionChanged+=delegate{if(list.SelectedIndex>=0&&list.SelectedIndex<values.Count){noteInput.Text=values[list.SelectedIndex].Note??"";}};
   var row=new WrapPanel {Margin=new Thickness(0,4,0,8)};panel.Children.Add(row);
   Action<string,Action> button=(label,action)=>{var b=new Button {Content=I18n.T(label),Padding=new Thickness(10,5,10,5),Margin=new Thickness(0,0,8,4)};b.Click+=delegate{try{action();}catch(Exception ex){MessageBox.Show(dialog,ex.Message,I18n.T("密碼設定"));}};row.Children.Add(b);};
   button("新增",()=>{
    if(input.Password.Length==0||input.Password.Length>1024)throw new ArgumentException(I18n.T("請輸入 1～1024 字元的密碼。"));
    if(values.Any(x=>x.Password==input.Password))throw new ArgumentException(I18n.T("此密碼已在清單中。"));
    if(values.Count>=PasswordVault.CommonLimit)throw new ArgumentException(I18n.T("常用密碼最多 200 筆，請先刪除一筆。"));
    values.Add(new CommonPasswordEntry{Password=input.Password,Note=(noteInput.Text??"").Trim()});
    input.Clear();noteInput.Clear();refresh();list.SelectedIndex=values.Count-1;
   });
   button("更新選取名稱",()=>{
    int i=list.SelectedIndex;if(i<0||i>=values.Count)return;
    values[i].Note=(noteInput.Text??"").Trim();refresh();
   });
   button("刪除",()=>{int i=list.SelectedIndex;if(i>=0){values.RemoveAt(i);noteInput.Clear();refresh();}});
   button("上移",()=>{int i=list.SelectedIndex;if(i>0){var v=values[i];values.RemoveAt(i);values.Insert(i-1,v);list.SelectedIndex=i-1;refresh();}});
   button("下移",()=>{int i=list.SelectedIndex;if(i>=0&&i<values.Count-1){var v=values[i];values.RemoveAt(i);values.Insert(i+1,v);list.SelectedIndex=i+1;refresh();}});
   button("從 TXT 匯入…",()=>{
    var ofd=new Microsoft.Win32.OpenFileDialog {Title=I18n.T("匯入明文常用密碼清單（每行一筆，可用 Tab 加備註）"),Filter=I18n.T("文字檔")+"|*.txt;*.lst;*.csv|*.*|*.*"};
    if(ofd.ShowDialog(dialog)!=true)return;
    int previousCount=values.Count;
    var summary=ImportPasswordFile(ofd.FileName,values);
    if(values.Count>previousCount)enabled.IsChecked=true;
    // Mask imported passwords even if the list was revealed before choosing the file.
    if(showPlain.IsChecked==true)showPlain.IsChecked=false;else refresh();
    MessageBox.Show(dialog,summary,I18n.T("密碼設定"));
   });
   var status=new TextBlock {TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,8),Text=vault.Warning??I18n.F("已記住 {0} 個檔案。",vault.SavedCount)};panel.Children.Add(status);
   var row2=new WrapPanel {Margin=new Thickness(0,0,0,8)};panel.Children.Add(row2);
   Action<string,Action> button2=(label,action)=>{var b=new Button {Content=label,Padding=new Thickness(10,5,10,5),Margin=new Thickness(0,0,8,4)};b.Click+=delegate{try{action();}catch(Exception ex){MessageBox.Show(dialog,ex.Message,I18n.T("密碼設定"));}};row2.Children.Add(b);};
   button2(I18n.F("忘記此檔案的密碼（立即）：{0}",PasswordTarget()==null?I18n.T("無目標"):Path.GetFileName(PasswordTarget())),()=>{string a=PasswordTarget();if(a==null)throw new IOException(I18n.T("目前沒有可忘記密碼的檔案。"));vault.Forget(ArchivePasswords.Identity(a));status.Text=I18n.T("已刪除此檔的持久密碼；本次已解鎖內容仍保留。");});
   button2(I18n.T("清除全部已存密碼（立即）"),()=>{vault.Clear();revision=vault.Revision;values.Clear();enabled.IsChecked=false;noteInput.Clear();refresh();status.Text=I18n.T("已清除持久保存；本次已解鎖內容仍保留至關閉程式。");});
   var save=new Button {Content=I18n.T("儲存清單設定"),Padding=new Thickness(18,7,18,7),Margin=new Thickness(0,8,0,0),HorizontalAlignment=HorizontalAlignment.Left};panel.Children.Add(save);
   save.Click+=delegate{try{vault.SetCommonEntries(values.ToArray(),enabled.IsChecked==true,revision);dialog.Close();}catch(Exception ex){MessageBox.Show(dialog,ex.Message,I18n.T("未保存"));}};
   dialog.ShowDialog();input.Clear();noteInput.Clear();
  }
  bool otherGroupByType=true;
  int otherSortMode=0;
  static readonly NaturalOrder otherNaturalOrder=new NaturalOrder();
  static int CompareNaturalPath(string a,string b) {
   string[] pa=(a??"").Replace('\\','/').Split('/');
   string[] pb=(b??"").Replace('\\','/').Split('/');
   int len=Math.Min(pa.Length,pb.Length);
   for(int i=0;i<len;i++) {
    int cmp=otherNaturalOrder.Compare(pa[i],pb[i]);
    if(cmp!=0)return cmp;
   }
   return pa.Length.CompareTo(pb.Length);
  }
  static ArchiveSource.OtherEntry[] FilterAndSortOtherEntries(ArchiveSource.OtherEntry[] source,string query,bool groupByType,int sortMode) {
   if(source==null||source.Length==0)return new ArchiveSource.OtherEntry[0];
   string[] terms=String.IsNullOrWhiteSpace(query)?null:query.Trim().Split(new[]{' ','\t'},StringSplitOptions.RemoveEmptyEntries);
   IEnumerable<ArchiveSource.OtherEntry> seq=source;
   if(terms!=null&&terms.Length>0) {
    seq=seq.Where(e=>{
     string text=e.DisplayName??"";
     for(int i=0;i<terms.Length;i++) if(text.IndexOf(terms[i],StringComparison.OrdinalIgnoreCase)<0) return false;
     return true;
    });
   }
   return SortOtherEntries(seq.ToArray(),groupByType,sortMode);
  }
  static ArchiveSource.OtherEntry[] SortOtherEntries(ArchiveSource.OtherEntry[] source,bool groupByType,int sortMode) {
   if(source==null||source.Length<=1)return source??new ArchiveSource.OtherEntry[0];
   var copy=(ArchiveSource.OtherEntry[])source.Clone();
   Array.Sort(copy,(a,b)=>{
    if(groupByType) {
     int p=a.Priority.CompareTo(b.Priority);
     if(p!=0)return p;
    }
    if(sortMode==1) {
     int s=b.Size.CompareTo(a.Size);
     if(s!=0)return s;
    }
    return CompareNaturalPath(a.DisplayName,b.DisplayName);
   });
   return copy;
  }
  string[] OtherFilesTargets() {
   var roots=openingSource==null?lastOtherTargets:openingSource.OtherPaths;
   if(roots==null||roots.Length==0||roots.All(p=>(PdfSource.Supports(p)||TiffBook.IsTiff(p))&&!Directory.Exists(p)))return null;
   if(openingSource==null)return roots;
   // A standalone manifest keeps its existing per-picture companion view.
   if(roots.Length==1&&openingSource.IsSingleSource(roots[0])&&ListReader.Supports(roots[0])&&listSource!=null) {
    string picture=FocusedPicture()??current;
    if(picture!=null)return new[]{ArchiveSource.IsEntry(picture)?ArchiveSource.Container(picture):Path.GetDirectoryName(picture)};
   }
   return roots;
  }
  void ShowSourceOtherFiles() {
   var targets=OtherFilesTargets();
   if(targets!=null&&targets.Length>0)ShowOtherFiles(targets,null,true);
  }
  string OtherFilesTitle(string[] targets) {
   string name=ArchiveSource.SourceName(targets[0]);
   if(targets.Length>1)return I18n.T("來源內其他檔案…").TrimEnd('…')+" — "+I18n.F("{0} 等 {1} 項",name,targets.Length);
   bool archive=ArchiveSource.Supports(targets[0])&&!Directory.Exists(targets[0]);
   return I18n.T(archive?"壓縮檔內其他檔案":"資料夾內其他檔案")+" — "+name;
  }
  void ShowOtherFiles(string[] targets,string preferredFile,bool useCatalog) {
   if(targets.Length==1&&PdfSource.Supports(targets[0])&&!incomingBusy&&!Directory.Exists(targets[0])){Notice(I18n.T("此 PDF 沒有可列出的其他檔案。"));return;}
   var originalSource=openingSource;
   ArchiveSource.OtherEntry[] rawEntries=null;
   var entries=new ArchiveSource.OtherEntry[0];
   var dialog=new Window {
    Owner=this,Title=OtherFilesTitle(targets),
    FlowDirection=UiFlowDirection,Width=680,Height=520,MinWidth=520,MinHeight=360,
    WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=Background,Foreground=Foreground
   };
   var root=new DockPanel {Margin=new Thickness(16)};dialog.Content=root;
   var header=new TextBlock {
    Text=I18n.T("正在整理清單…"),
    TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,8)
   };
   DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);
   var sortBar=new WrapPanel {Margin=new Thickness(0,0,0,10),VerticalAlignment=VerticalAlignment.Center};
   sortBar.Children.Add(new TextBlock {Text=I18n.T("排序："),VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,6,0)});
   var sortBox=new ComboBox {MinWidth=195,Margin=new Thickness(0,0,12,0),VerticalAlignment=VerticalAlignment.Center};
   sortBox.Items.Add(I18n.T("按名稱（按目錄）"));
   sortBox.Items.Add(I18n.T("按檔案大小（大在前、無視目錄）"));
   sortBox.SelectedIndex=otherSortMode==1?1:0;
   sortBar.Children.Add(sortBox);
   var groupCheck=new CheckBox {Content=I18n.T("按類型分類（影片在前）"),IsChecked=otherGroupByType,Foreground=Foreground,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,12,0)};
   sortBar.Children.Add(groupCheck);
   sortBar.Children.Add(new TextBlock {Text=I18n.T("搜尋："),VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,6,0)});
   var filterBox=new TextBox {Width=165,Padding=new Thickness(6,3,6,3),VerticalAlignment=VerticalAlignment.Center,ToolTip=I18n.T("輸入關鍵字即時過濾（空白分隔多詞）")};
   sortBar.Children.Add(filterBox);
   DockPanel.SetDock(sortBar,Dock.Top);root.Children.Add(sortBar);
   var bottom=new DockPanel {Margin=new Thickness(0,10,0,0)};DockPanel.SetDock(bottom,Dock.Bottom);root.Children.Add(bottom);
   var status=new TextBlock {TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,12,0)};
   var btnRow=new WrapPanel {HorizontalAlignment=HorizontalAlignment.Right};
   DockPanel.SetDock(btnRow,Dock.Right);bottom.Children.Add(btnRow);bottom.Children.Add(status);
   var openBtn=new Button {Content=I18n.T("以預設程式開啟"),Padding=new Thickness(14,6,14,6),Margin=new Thickness(0,0,8,0),IsDefault=true};
   var saveBtn=new Button {Content=I18n.T("在檔案總管定位"),Padding=new Thickness(12,6,12,6),Margin=new Thickness(0,0,8,0)};
   var closeBtn=new Button {Content=I18n.T("關閉"),Padding=new Thickness(12,6,12,6),IsCancel=true};
   btnRow.Children.Add(openBtn);btnRow.Children.Add(saveBtn);btnRow.Children.Add(closeBtn);
   var list=new ListBox();
   root.Children.Add(list);
   list.SelectionChanged+=delegate {
    var selected=list.SelectedItem as ArchiveSource.OtherEntry;
    saveBtn.Content=I18n.T(selected!=null&&selected.ArchivePath!=null?"另存出來…":"在檔案總管定位");
   };
   bool busy=false;
   bool loaded=false;
   Action bindEntries=()=>{
    if(rawEntries==null)return;
    var selected=list.SelectedItem as ArchiveSource.OtherEntry;
    string keepPath=selected==null?preferredFile:selected.FullPath;
    entries=FilterAndSortOtherEntries(rawEntries,filterBox.Text,otherGroupByType,otherSortMode);
    header.Text=I18n.T("列出未加入本次看圖清單的檔案。")+"  "+entries.Length.ToString("N0")+" / "+rawEntries.Length.ToString("N0")+
        (loaded?"":" · "+I18n.T("正在整理清單…"));
    list.ItemsSource=entries;
    int idx=0;
    if(!String.IsNullOrEmpty(keepPath)) {
     int found=Array.FindIndex(entries,e=>PicturePath.Comparer.Equals(e.FullPath,keepPath));
     if(found>=0)idx=found;
    }
    if(entries.Length>0){list.SelectedIndex=idx;list.ScrollIntoView(list.SelectedItem);}
    openBtn.IsEnabled=saveBtn.IsEnabled=!busy&&entries.Length>0;
   };
   openBtn.IsEnabled=saveBtn.IsEnabled=false;
   sortBox.SelectionChanged+=delegate{otherSortMode=sortBox.SelectedIndex==1?1:0;bindEntries();};
   groupCheck.Click+=delegate{otherGroupByType=groupCheck.IsChecked==true;bindEntries();};
   filterBox.TextChanged+=delegate{bindEntries();};
   filterBox.PreviewKeyDown+=(s,ke)=>{
    if(ke.Key==Key.Down&&entries.Length>0){list.SelectedIndex=Math.Min(entries.Length-1,list.SelectedIndex+1);list.ScrollIntoView(list.SelectedItem);ke.Handled=true;}
    else if(ke.Key==Key.Up&&entries.Length>0){list.SelectedIndex=Math.Max(0,list.SelectedIndex-1);list.ScrollIntoView(list.SelectedItem);ke.Handled=true;}
    else if(ke.Key==Key.Escape&&!String.IsNullOrEmpty(filterBox.Text)){filterBox.Clear();ke.Handled=true;}
   };
   dialog.PreviewKeyDown+=(s,ke)=>{
    if(ke.Key==Key.F&&Keyboard.Modifiers==ModifierKeys.Control){filterBox.Focus();filterBox.SelectAll();ke.Handled=true;}
   };
   var cts=new CancellationTokenSource();
   var token=cts.Token;
   dialog.Closed+=delegate{cts.Cancel();};
   Func<Task> openSelected=async ()=>{
    if(busy||list.SelectedIndex<0||list.SelectedIndex>=entries.Length)return;
    var item=entries[list.SelectedIndex];
    bool archive=item.ArchivePath!=null;
    if(archive&&item.BlockedExec){MessageBox.Show(dialog,I18n.T("基於安全考量，禁止直接從壓縮檔執行程式或腳本檔；請改用「另存出來…」自行檢查。"),I18n.T("安全提示"));return;}
    if(!archive&&ArchiveSource.Supports(item.FullPath)) {
     dialog.Close();StartIncoming(new[]{item.FullPath},false);return;
    }
    if(!archive&&item.BlockedExec&&MessageBox.Show(dialog,I18n.T("此檔案為可執行檔或腳本，確定要直接執行嗎？"),I18n.T("安全提示"),MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
    busy=true;openBtn.IsEnabled=saveBtn.IsEnabled=false;
    try {
     string tempFile=item.FullPath;
     if(archive) {
      status.Text=I18n.T("正在解壓並開啟…");
      tempFile=await Task.Run(()=>ArchiveSource.ExtractOtherToTemp(item.ArchivePath,item.Name,token),token);
     }
     token.ThrowIfCancellationRequested();
     System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(tempFile){UseShellExecute=true});
     status.Text=I18n.F("已交由系統預設程式開啟：{0}",Path.GetFileName(item.Name));
    } catch(OperationCanceledException) {}
    catch(Exception ex) {if(!token.IsCancellationRequested){status.Text=ex.Message;MessageBox.Show(dialog,ex.Message,I18n.T("無法開啟"));}}
    finally {busy=false;openBtn.IsEnabled=saveBtn.IsEnabled=entries.Length>0;}
   };
   openBtn.Click+=async delegate{await openSelected();};
   list.MouseDoubleClick+=async delegate{await openSelected();};
   saveBtn.Click+=async delegate{
    if(busy||list.SelectedIndex<0||list.SelectedIndex>=entries.Length)return;
    var item=entries[list.SelectedIndex];
    if(item.ArchivePath==null) {
     try {System.Diagnostics.Process.Start("explorer.exe","/select,\""+item.FullPath+"\"");}
     catch(Exception ex){status.Text=ex.Message;}
     return;
    }
    var sfd=new Microsoft.Win32.SaveFileDialog {FileName=Path.GetFileName(item.Name.Replace('/','\\'))};
    FileStamp confirmed=null;
    sfd.FileOk+=delegate {confirmed=FileStamp.ReadPhysical(sfd.FileName);};
    if(sfd.ShowDialog(dialog)!=true)return;
    busy=true;openBtn.IsEnabled=saveBtn.IsEnabled=false;
    status.Text=I18n.T("正在另存檔案…");
    pendingCopies.Enter();
    try {
     await Task.Run(()=>ArchiveSource.ExtractOtherToFile(item.ArchivePath,item.Name,sfd.FileName,confirmed,token),token);
     status.Text=I18n.F("已另存至：{0}",sfd.FileName);
    } catch(OperationCanceledException) {}
    catch(Exception ex) {if(!token.IsCancellationRequested){status.Text=ex.Message;MessageBox.Show(dialog,ex.Message,I18n.T("儲存失敗"));}}
    finally {pendingCopies.Leave();busy=false;openBtn.IsEnabled=saveBtn.IsEnabled=entries.Length>0;}
   };
   closeBtn.Click+=delegate{dialog.Close();};
   dialog.Loaded+=async delegate {
    list.Focus();
    try {
     while(useCatalog&&(scanning||incomingBusy)) {
      await Task.Delay(80,token);
      if(!ReferenceEquals(originalSource,openingSource)){dialog.Close();return;}
     }
     if(useCatalog)targets=OtherFilesTargets();
     if(targets==null||targets.Length==0){dialog.Close();return;}
     dialog.Title=OtherFilesTitle(targets);
     string[] snapshot=useCatalog?(viewingMarks&&marksReturn!=null?marksReturn.Catalog:PickSource):new string[0];
     IProgress<ArchiveSource.OtherEntry[]> progress=new Progress<ArchiveSource.OtherEntry[]>(batch=>{
      if(!loaded&&!token.IsCancellationRequested){rawEntries=batch;bindEntries();}
     });
     var errors=new List<string>();
     var result=await Task.Run(()=>{
      var catalog=new HashSet<string>(snapshot,PicturePath.Comparer);
      return ArchiveSource.ListSourceOtherFiles(targets,catalog,token,progress.Report,errors.Add);
     },token);
     if(token.IsCancellationRequested)return;
     loaded=true;rawEntries=result;bindEntries();
     if(errors.Count>0)status.Text=String.Join(Environment.NewLine,errors);
    } catch(OperationCanceledException) {} catch(Exception ex){if(!token.IsCancellationRequested)header.Text=ex.Message;}
   };
   try {dialog.ShowDialog();} finally {cts.Dispose();}
  }
 }
}
