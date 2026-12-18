using System;using System.IO;using System.Linq;using System.Threading;using System.Threading.Tasks;using System.Windows;using System.Windows.Controls;
namespace BlinkView {
 sealed partial class Viewer {
  CatalogOptions[] recentFilters=new CatalogOptions[0];Task historySave=Task.FromResult(0);
  bool EmptyFilteredList {get{return files.Length==0&&catalogFiles.Length>0&&!catalogOptions.FilterPaused&&FilterHistory.HasCriteria(catalogOptions);}}
  static string FilterHistoryPath {get{return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"BlinkView","filters.bin");}}
  string FilterSummary(bool detailed=true){return (scanning||incomingBusy?I18n.T("目前已找到")+" · ":"")+I18n.F(catalogOptions.Pairing==RawPairMode.Separate?"符合 {0} / 來源 {1} 張":"顯示 {0} 格 / 來源 {1} 個檔案",files.Length.ToString("N0"),catalogFiles.Length.ToString("N0"))+" · "+(arranging?I18n.T("新列表計算中")+" · ":"")+(catalogOptions.FilterPaused?I18n.T("篩選已暫停"):FilterHistory.HasCriteria(catalogOptions)?I18n.T("篩選啟用"):I18n.T("全部圖片"))+(FilterHistory.HasCriteria(catalogOptions)?" · "+(detailed?FilterHistory.Describe(catalogOptions):ShortFilterLabel()):"");}
  string ShortFilterLabel(){string value=FilterHistory.Describe(catalogOptions);return value.Length>100?value.Substring(0,100)+"…":value;}
  bool CanChangeFilter(){if(fileBusy||scanning||incomingBusy||restoringWork||benchmarking||closingAfterExport){Notice(I18n.T("目前作業完成後可調整篩選。"));return false;}return true;}
  async void ApplyFilterFromUi(CatalogOptions candidate){if(!CanChangeFilter())return;await ApplyCatalog(current,false,false,candidate);}
  void ToggleFilter(){if(!CanChangeFilter())return;if(!FilterHistory.HasCriteria(catalogOptions)){Notice(I18n.T("目前沒有篩選條件。"));return;}var value=CopyOptions(catalogOptions);value.FilterPaused=!value.FilterPaused;ApplyFilterFromUi(value);}
  void ClearFilter(){if(!CanChangeFilter())return;ApplyFilterFromUi(new CatalogOptions{Pairing=catalogOptions.Pairing,Sort=catalogOptions.Sort,FormulaSort=catalogOptions.FormulaSort,GroupDirectories=catalogOptions.GroupDirectories});}
  async void RememberFilter(CatalogOptions value){if(value.FilterPaused||!FilterHistory.HasCriteria(value))return;recentFilters=FilterHistory.Add(recentFilters,value);if(Settings.Temporary)return;var pending=historySave=historySave.ContinueWith(t=>FilterHistory.Save(FilterHistoryPath,value),TaskScheduler.Default);try{await pending;}catch(Exception ex){if(IsLoaded)Notice(I18n.T("篩選已套用，但最近條件未儲存：")+ex.GetBaseException().Message);}}
  void AddRecentFilters(Panel panel,TextBox filter,TextBox formulaFilter,CheckBox regex,ComboBox scope,CheckBox sensitive,TextBox min,TextBox max,ComboBox unit){
   var row=new StackPanel{Margin=new Thickness(0,10,0,0)};panel.Children.Add(row);var message=new TextBlock{Text=I18n.T("最近 20 組條件：選取只填入欄位，按套用才生效。"),TextWrapping=TextWrapping.Wrap};row.Children.Add(message);
   try{if(!Settings.Temporary)recentFilters=FilterHistory.Read(FilterHistoryPath);}catch(Exception ex){message.Text=I18n.T("最近條件無法讀取，可清除後重新記錄：")+ex.Message;}
   var history=recentFilters;var choices=new ComboBox{ItemsSource=history.Select(FilterHistory.Describe).ToArray(),Margin=new Thickness(0,6,0,6)};row.Children.Add(choices);
   choices.SelectionChanged+=delegate{int i=choices.SelectedIndex;if(i<0||i>=history.Length)return;var o=history[i];filter.Text=o.Filter;formulaFilter.Text=o.FormulaFilter??"";regex.IsChecked=o.RegexMode;scope.SelectedIndex=o.FullPath?1:0;sensitive.IsChecked=o.CaseSensitive;unit.SelectedIndex=1;min.Text=o.MinBytes.HasValue?(o.MinBytes.Value/1048576m).ToString():"";max.Text=o.MaxBytes.HasValue?(o.MaxBytes.Value/1048576m).ToString():"";};
   var clear=new Button{Content=I18n.T("清除最近條件"),HorizontalAlignment=HorizontalAlignment.Left};row.Children.Add(clear);clear.Click+=async delegate{clear.IsEnabled=false;try{try{await historySave;}catch{}recentFilters=Settings.Temporary?new CatalogOptions[0]:await Task.Run(()=>FilterHistory.Save(FilterHistoryPath,null,true));choices.ItemsSource=new string[0];message.Text=I18n.T("最近條件已清除；目前套用的篩選保持不變。");}catch(Exception ex){message.Text=I18n.T("無法清除最近條件：")+ex.Message;}finally{clear.IsEnabled=true;}};
  }
  async void AppendIncoming(string[] paths,ListReadOptions chosen,bool preserveOrder=false,bool clipboardBitmap=false,bool forceRecursive=false){
   if(ActiveComics!=null&&!await CompleteComicList())return;
   CancelIncoming(false);if(viewCancellation!=null)viewCancellation.Cancel();++viewRevision;arranging=false;
   incomingCancel=new CancellationTokenSource();var token=incomingCancel.Token;int ticket=incomingVersion,work=openVersion;incomingBusy=true;
   var options=chosen??new ListReadOptions();options.IncludeSubfolders=forceRecursive||settings.IncludeSubfolders;options.FolderExtensions=settings.ScanExtensions();Notice(I18n.T("正在附加來源，完成後套用目前條件…"));
   try{
    var result=await Task.Run(()=>Incoming.Stage(paths,options,token,true),token);if(ticket!=incomingVersion||work!=openVersion||token.IsCancellationRequested||!IsLoaded)return;
    var parent=mother;
    var source=PickSource;
    var known=new System.Collections.Generic.HashSet<string>(source,PicturePath.Comparer);
    var tail=result.Files.Where(known.Add).ToArray();
    int skipped=result.Skipped+result.Files.Length-tail.Length;
    if(tail.Length==0) {
     var prior=openingSource!=null?openingSource.OtherPaths:(lastOtherTargets??new string[0]);
     var merged=prior.Union(result.Sources,StringComparer.OrdinalIgnoreCase).ToArray();
     if(openingSource!=null) {
      openingSource.RememberScan(result.Sources,options);
      openingSource.SetOtherPaths(merged);
      if(result.Sources.Length>0) {
       if(parent==null){StopFolderSync();openedFolder=recursiveRoot=listSource=null;}
       else parent.Folder=parent.Root=parent.List=null;
      }
     }
     else lastOtherTargets=merged;
     lastImportErrors=result.Errors;
     if(merged.Length>prior.Length)Notice(I18n.T("已附加來源；按 V 查看其他檔案。"));
     else Notice(I18n.F("新增 {0} 張 · 略過 {1} 筆",0,skipped.ToString("N0")));
     return;
    }
    var combined=source.Concat(tail).ToArray();
    if(parent==null) {
     await ApplyCatalog(current,newSource:combined,callerToken:token,appendTail:preserveOrder?tail:null);
     if(ticket!=incomingVersion||token.IsCancellationRequested||!IsLoaded||!ReferenceEquals(catalogFiles,combined))return;
     StopFolderSync();openedFolder=recursiveRoot=listSource=null;lastListOptions=options;
    } else {
     // A picked view keeps its membership. Append the new images to its source.
     RawPairView projection=null;
     var visible=await Task.Run(()=>{
      if(parent.Options.Pairing!=RawPairMode.Separate) {
       projection=PhotoCatalog.ArrangeView(combined,parent.Options,PhotoDates.Read,token);
       return preserveOrder?projection.PreserveOrder(parent.Files.Concat(tail)):projection.Files;
      }
      if(!preserveOrder)return PhotoCatalog.Arrange(combined,parent.Options,PhotoDates.Read,token);
      var prior=parent.NeedsArrangement?PhotoCatalog.Arrange(source,parent.Options,PhotoDates.Read,token):parent.Files;
      var matches=FileFilter.Compile(parent.Options);
      return prior.Concat(tail.Where(path=>{token.ThrowIfCancellationRequested();return matches(path);})).ToArray();
     },token);
     if(ticket!=incomingVersion||work!=openVersion||token.IsCancellationRequested||!IsLoaded||parent!=mother)return;
     if(projection!=null)MapSavedPairs(parent,projection);
     parent.Catalog=combined;parent.Files=visible;parent.NeedsArrangement=false;parent.Deferred=null;
     parent.Folder=parent.Root=parent.List=null;parent.ListOptions=options;
    }
    if(openingSource==null) {
     openingSource=new OpeningSource(paths,clipboardBitmap);
     openingSource.SetOtherPaths((lastOtherTargets??new string[0]).Concat(result.Sources));
    } else openingSource.SetOtherPaths(openingSource.OtherPaths.Concat(result.Sources));
    openingSource.RememberScan(result.Sources,options);
    if(parent!=null)parent.Source=openingSource;
    lastImportErrors=result.Errors;Notice(BookWarning(result)??I18n.F("新增 {0} 張 · 略過 {1} 筆",tail.Length.ToString("N0"),skipped.ToString("N0")));
   }catch(OperationCanceledException){}catch(Exception ex){if(ticket==incomingVersion&&IsLoaded){if(paths.Length==1&&ListReader.Supports(paths[0])&&(ex is ListMappingException||ex is System.Text.DecoderFallbackException)){var choice=ChooseListFormat(paths[0],ex.Message,options);if(choice!=null){AppendIncoming(paths,choice,preserveOrder,clipboardBitmap,forceRecursive);return;}}Notice(I18n.T("附加未完成，保留原清單。")+" "+ex.Message);}}
   finally{if(ticket==incomingVersion){incomingBusy=false;UpdateStatus();}}
  }
 }
}
