using System;using System.IO;using System.Linq;using System.Diagnostics;using System.Collections.Generic;using System.Runtime.InteropServices;using System.Threading.Tasks;using System.Windows;using System.Windows.Controls;using System.Windows.Input;using System.Windows.Media.Imaging;using System.Windows.Threading;
namespace BlinkView {
 sealed partial class Viewer {
  [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
  static extern bool SystemParametersInfoW(uint uiAction,uint uiParam,string pvParam,uint fWinIni);
  const uint SPI_SETDESKWALLPAPER=0x0014,SPIF_UPDATEINIFILE=0x01,SPIF_SENDCHANGE=0x02;
  readonly DispatcherTimer exchangeTimer=new DispatcherTimer {Interval=TimeSpan.FromSeconds(15)};bool exchangeChecking;
  bool suppressNextRightMenu;
  readonly HashSet<string> externalTargets=new HashSet<string>(PicturePath.Comparer);
  void InitializeExchange() {
   // Refresh on activation, watcher notification or explicit retry; no periodic disk polling.
   PreviewMouseRightButtonDown+=delegate { suppressNextRightMenu=false; };
   surface.PreviewMouseRightButtonUp+=delegate(object sender,MouseButtonEventArgs e) {
    if(suppressNextRightMenu) {suppressNextRightMenu=false;e.Handled=true;return;}
    if(gridSide==1) {
     e.Handled=true;
     if(!TryOpenPdfSelectionMenu(surface,e.GetPosition(surface)))ShowPictureMenu(-1);
    }
   };
  }
  ContextMenu ExchangeMenu(string path) {
   var menu=new ContextMenu {FlowDirection=UiFlowDirection};
   if(path!=null)menu.Items.Add(new MenuItem {Header=ArchiveSource.Label(path),IsEnabled=false});
   menu.Items.Add(PickCommand(path,true));
   if(Ratable(path))menu.Items.Add(StarsMenu(path,true));
   menu.Items.Add(InspectPicksCommand());
   if(gridSide>1) {
    var selection=new MenuItem {Header=I18n.T("選取")};
    selection.Items.Add(Command("全選本頁",PickDisplayedPage,"Ctrl+A",files.Length>0));
    selection.Items.Add(Command("加選到這張",()=>{
     if(!RequirePictureTarget(path))return;
     var page=VisiblePage().ToArray();
     int at=Array.FindIndex(page,p=>PicturePath.Comparer.Equals(p,path));
     if(at>=0)PickCell(page,at,ModifierKeys.Shift);
    },"Shift+Space",path!=null));
    selection.Items.Add(Command("反選本頁",InvertPagePicks,enabled:files.Length>0));
    selection.Items.Add(Command("清除本頁選取",ClearPagePicks,enabled:files.Length>0));
    menu.Items.Add(selection);
   }
   var copy=new MenuItem {Header=I18n.T("複製")};
   copy.Items.Add(CopyImageCommand(path));
   copy.Items.Add(Command("區域截圖／裁切…",BeginCropMode,"C",path!=null));
   copy.Items.Add(Command("複製完整路徑",()=>CopyPicturePath(path),"Ctrl+Shift+C",path!=null));
   if(path!=null&&ArchiveSource.IsEntry(path))
    copy.Items.Add(Command(PdfSource.IsEntry(path)?"複製 PDF 路徑與頁碼":"複製壓縮檔內路徑",()=>CopyLocation(path,true)));
   copy.Items.Add(Command("複製目前頁的路徑清單",CopyPagePaths,enabled:gridSide>1?files.Length>0:path!=null));
   menu.Items.Add(copy);
   if(CanOpenDetailView)menu.Items.Add(Command("框選細節區域…",()=>OpenDetailView(true)));
   menu.Items.Add(Command(InspectorLabel(path),()=>ShowImageInspector(path),"I",path!=null));
   menu.Items.Add(new Separator());
   menu.Items.Add(Command("順時針旋轉 90°",()=>{if(gridSide>1&&path!=null){focusPath=path;UpdatePickMarks();}Rotate(1);},"T",path!=null));
   menu.Items.Add(Command("逆時針旋轉 90°",()=>{if(gridSide>1&&path!=null){focusPath=path;UpdatePickMarks();}Rotate(3);},"Shift+T",path!=null));
   bool canModifyFile=path!=null&&!settings.ReadOnlyReview&&!ArchiveSource.IsEntry(path);
   var stripTarget=canModifyFile?CaptureStripTarget(path):null;
   menu.Items.Add(Command("重新命名…",()=>RenameCurrent(path,stripTarget),"F2",canModifyFile));
   menu.Items.Add(FileActionCommand(FileAction.Copy,path));
   menu.Items.Add(FileActionCommand(FileAction.Move,path,stripTarget));
   menu.Items.Add(FileActionCommand(FileAction.Delete,path,stripTarget));
   menu.Items.Add(new Separator());
   menu.Items.Add(Command("另存圖片為…",()=>SaveCurrentImageAs(path),"Ctrl+S",path!=null));
   menu.Items.Add(Command("設為桌面背景",()=>SetAsDesktopWallpaper(path),enabled:path!=null));
   menu.Items.Add(Command("在檔案總管定位這張",()=>RevealPicture(path),"Ctrl+Enter",path!=null));
   if(OtherFilesTargets()!=null)menu.Items.Add(Command("來源內其他檔案…",ShowSourceOtherFiles,"V"));
   AddExternalCommands(menu,path);
   if(PageLoadFailed()) menu.Items.Add(Command("重試目前頁載入",RetryCurrentPage));
   string archive=failedPasswordArchive;
   if(archive!=null) menu.Items.Add(Command(PasswordRetryLabel(archive),()=>RetryArchivePassword(archive)));
   menu.Items.Add(new Separator());
   menu.Items.Add(Command("偏好設定…",OpenPreferencesFromMenu,"Ctrl+,"));
   return menu;
  }
  async void SetAsDesktopWallpaper(string path) {
   if(!RequirePictureTarget(path))return;
   try {
    var result=await Task.Run(()=>{
     string wallpaperPath;
     bool isEntry=ArchiveSource.IsEntry(path);
     string ext=isEntry?"":(Path.GetExtension(path)??"").ToLowerInvariant();
     bool nativeSupported=!isEntry&&(ext==".jpg"||ext==".jpeg"||ext==".png"||ext==".bmp");
     if(nativeSupported&&File.Exists(path)) {
      wallpaperPath=Path.GetFullPath(path);
     } else {
      Picture pic;
      using(var scope=new ArchiveScope(true,System.Threading.CancellationToken.None)) pic=Decoder.Read(path,0);
      string dir=PackagePaths.DataRoot;
      Directory.CreateDirectory(dir);
      string outFile=Path.Combine(dir,"wallpaper.png");
      string tmpFile=outFile+".tmp";
      var enc=new PngBitmapEncoder();
      enc.Frames.Add(BitmapFrame.Create(pic.Bitmap));
      using(var fs=new FileStream(tmpFile,FileMode.Create,FileAccess.Write,FileShare.None)) enc.Save(fs);
      if(File.Exists(outFile)) File.Replace(tmpFile,outFile,null); else File.Move(tmpFile,outFile);
      wallpaperPath=outFile;
     }
     bool ok=SystemParametersInfoW(SPI_SETDESKWALLPAPER,0,wallpaperPath,SPIF_UPDATEINIFILE|SPIF_SENDCHANGE);
     return Tuple.Create(ok,ok?0:Marshal.GetLastWin32Error());
    });
    if(!IsLoaded)return;
    if(result.Item1)
     Notice(I18n.T("已設為桌面背景。"));
    else
     Notice(I18n.T("設定桌面背景失敗：")+"Win32 "+result.Item2);
   } catch(Exception ex) {
    if(IsLoaded) Notice(I18n.T("設定桌面背景失敗：")+ex.GetBaseException().Message);
   }
  }
  void ShowPictureMenu() {
   ShowPictureMenu(gridSide>1?TargetGridSlot():-1,false);
  }
  void ShowPictureMenu(int slot,bool fromMouse=true) {
   if(menuActive)LeaveMenu(false);
   if(fileBusy||restoringWork||benchmarking)return;
   StopSequentialHold();StopRandomHold();StopSlideshow();
   string path=gridSide>1?DisplayedGridPath(slot,true):FocusedPicture();
   if(gridSide>1&&fromMouse) {
    if(path==null)return;
    SetGridTarget(slot);
   }
   var menu=ExchangeMenu(path);
   menu.PlacementTarget=slot>=0&&slot<cellHosts.Length?(UIElement)cellHosts[slot]:stripMode?(UIElement)stripSurface:surface;
   menu.Placement=fromMouse?System.Windows.Controls.Primitives.PlacementMode.MousePoint:System.Windows.Controls.Primitives.PlacementMode.Center;
   ContextMenu=menu;
   menu.Closed+=delegate {if(ReferenceEquals(ContextMenu,menu))ContextMenu=null;};
   menu.Opened+=delegate {
    Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>{
     if(!menu.IsOpen)return;
     var first=menu.Items.OfType<MenuItem>().FirstOrDefault(item=>item.IsEnabled);
     if(first!=null)first.Focus();
    }));
   };
   menu.IsOpen=true;
  }

  bool EpubJump {
   get {return openingSource!=null&&openingSource.OtherPaths!=null&&openingSource.OtherPaths.Length==1&&
    BookFormats.IsEpub(openingSource.OtherPaths[0]);}
  }
  // Virtualize the visual rows. A long table of contents should cost only
  // its page/title pairs until the reader scrolls them into view.
  sealed class BookChapterList : ListBox {
   protected override void PrepareContainerForItemOverride(DependencyObject element,object item) {
    base.PrepareContainerForItemOverride(element,item);
    var chapter=(KeyValuePair<int,string>)item;
    var row=(ListBoxItem)element;
    var line=new DockPanel();
    var page=new TextBlock {Text=(chapter.Key+1).ToString(),Margin=new Thickness(8,0,0,0)};
    DockPanel.SetDock(page,Dock.Right);
    line.Children.Add(page);
    line.Children.Add(new TextBlock {Text=chapter.Value,TextTrimming=TextTrimming.CharacterEllipsis});
    row.Content=line;
    row.ToolTip=chapter.Value;
    row.Padding=new Thickness(5,4,5,4);
   }
  }
  async void GotoPicture() {
            if(ActiveComics!=null&&!await CompleteComicList())return;
   if(files.Length==0)return;
   string pdf=CurrentPdfDocument();
   int count=pdf==null?files.Length:PdfCatalogPageCount(pdf);
   var dialog=new Window {Owner=this,Title=I18n.T(pdf!=null?"跳到 PDF 頁面…":EpubJump?"跳到頁面…":"跳到第幾張"),FlowDirection=UiFlowDirection,SizeToContent=SizeToContent.WidthAndHeight,WindowStartupLocation=WindowStartupLocation.CenterOwner};
   var panel=new StackPanel {Margin=new Thickness(16),MinWidth=270};dialog.Content=panel;
   panel.Children.Add(new TextBlock {Text=pdf==null?I18n.F("輸入張數（1～{0}）",count):I18n.F("輸入頁碼（1～{0}）或百分比（如 50%）",count)});
   var input=new TextBox {Text=(pdf==null?index+1:PdfTextSearch.PageNumber(current)).ToString(),Margin=new Thickness(0,8,0,8)};panel.Children.Add(input);
   var message=new TextBlock();panel.Children.Add(message);
   var originalList=files;
   int target=0;
   string originalPage=current;
   KeyValuePair<int,string>[] contents=null;
   int chapterSlot=panel.Children.Count;
   Action<KeyValuePair<int,string>[]> showChapters=rows=>{
    if(rows==null||rows.Length==0)return;
    contents=rows;
    if(pdf==null)dialog.Title=I18n.T("跳到頁面…");
    panel.Children.Insert(chapterSlot,new TextBlock {Text=I18n.T("書內目錄"),Margin=new Thickness(0,4,0,4)});
    var chapters=new BookChapterList {Tag="BookChapters",Width=306,MaxHeight=Math.Min(230,Math.Max(78,ActualHeight*0.4)),
     HorizontalContentAlignment=HorizontalAlignment.Stretch,Margin=new Thickness(0,0,0,10),ItemsSource=contents};
    ScrollViewer.SetHorizontalScrollBarVisibility(chapters,ScrollBarVisibility.Disabled);
    int currentZero=pdf!=null?Math.Max(0,PdfTextSearch.PageNumber(current)-1):index;
    chapters.SelectedIndex=Array.FindLastIndex(contents,pair=>pair.Key<=currentZero);
    chapters.PreviewKeyDown+=delegate(object sender,KeyEventArgs e) {
     if(e.Key!=Key.Enter||chapters.SelectedIndex<0)return;
     e.Handled=true;
     target=contents[chapters.SelectedIndex].Key+1;
     dialog.DialogResult=true;
    };
    chapters.PreviewMouseDown+=delegate(object sender,MouseButtonEventArgs e) {
     if(e.ChangedButton!=MouseButton.Left)return;
     var row=ItemsControl.ContainerFromElement(chapters,e.OriginalSource as DependencyObject) as ListBoxItem;
     int at=row==null?-1:chapters.ItemContainerGenerator.IndexFromContainer(row);
     if(at<0)return;
     e.Handled=true;
     target=contents[at].Key+1;
     dialog.DialogResult=true;
    };
    if(chapters.SelectedIndex>=0)chapters.Loaded+=delegate {chapters.ScrollIntoView(chapters.SelectedItem);};
    panel.Children.Insert(chapterSlot+1,chapters);
   };
   if(pdf==null&&!IsSample)showChapters(ArchiveSource.Chapters(originalList).ToArray());
   if(pdf!=null&&!IsSample&&PdfAnnotator.IsAvailable)dialog.Loaded+=async delegate {
    using(var owner=new System.Threading.CancellationTokenSource()) {
     EventHandler close=delegate {owner.Cancel();};
     dialog.Closed+=close;
     try {
      var token=owner.Token;
      var rows=await ReadPdfDetails(pdf,DisplayedStamp(originalPage),token,()=>PdfAnnotator.ReadBookmarks(pdf,token));
      if(!token.IsCancellationRequested&&dialog.IsVisible&&IsLoaded&&files==originalList&&originalPage==current)
       showChapters(rows);
     } finally {dialog.Closed-=close;}
    }
   };
   var buttons=new WrapPanel();panel.Children.Add(buttons);
   var go=new Button {Content=I18n.T("跳轉"),IsDefault=true,Padding=new Thickness(8)};buttons.Children.Add(go);
   buttons.Children.Add(new Button {Content=I18n.T("取消"),IsCancel=true,Padding=new Thickness(8)});
   go.Click+=delegate {
    if(pdf!=null)target=PdfJumpPageNumber(input.Text,count);
    else Int32.TryParse(input.Text,out target);
    if(target>=1&&target<=count)dialog.DialogResult=true;
    else message.Text=I18n.T(pdf==null?"請輸入有效張數。":"請輸入有效的頁碼或百分比。");
   };
   dialog.Loaded+=delegate {input.Focus();input.SelectAll();};
   if(dialog.ShowDialog()==true) {
    if(pdf!=null&&(files!=originalList||current!=originalPage)||contents!=null&&files!=originalList)return;
    if(pdf!=null) {JumpToPdfPage(pdf,target);return;}
    if(stripMode&&(EpubJump||contents!=null&&contents.Length>0)) {StripJumpToIndex(target-1);Keyboard.Focus(this);return;}
    JumpTo(target-1,alignPage:true);
    if(gridSide>1&&index>=0)SetGridFocus(PageSlot(index),waitForPage:true);
   }
   System.Windows.Input.Keyboard.Focus(this);
  }
  void CopyPicturePath(string path) { CopyLocation(path,false); }
  static string PictureLocation(string path,bool inside) {
   string container,entry;
   if(!ArchiveSource.Split(path,out container,out entry))return path;
   if(!inside)return container;
   return PdfSource.IsEntry(path)?container+"  (PDF p. "+PdfTextSearch.PageNumber(path)+")":entry;
  }
  void CopyLocation(string path,bool inside) {
   if(!RequirePictureTarget(path))return;
   CancelClipboardImage();
   try {Clipboard.SetText(PictureLocation(path,inside));Notice(I18n.T("已複製檔案路徑"));}
   catch(Exception ex) {Notice(I18n.T("複製失敗：")+ex.Message);}
  }
  async void SaveCurrentImageAs(string explicitTarget=null) {
   string source=explicitTarget??FocusedPicture();
   if(!RequirePictureTarget(source)||!RequireDrawnFile(source))return;
   var displayed=DisplayedStamp(source);
   if(displayed==null){Notice(I18n.T("圖片尚未顯示，請稍候再操作。"));return;}
   StopSequentialHold();StopRandomHold();StopSlideshow();
   string arc,entry;
   bool isEntry=ArchiveSource.Split(source,out arc,out entry);
   string defaultName=Path.GetFileName(isEntry?entry:source);
   if(String.IsNullOrEmpty(defaultName))defaultName="image.png";
   string origExt=Path.GetExtension(defaultName)??"";
   string filter="";
   if(origExt.Length>1)filter=I18n.F("原始格式 (*{0})",origExt.ToLowerInvariant())+"|*"+origExt.ToLowerInvariant()+"|";
   filter+="PNG (*.png)|*.png|JPEG (*.jpg;*.jpeg)|*.jpg;*.jpeg|BMP (*.bmp)|*.bmp|TIFF (*.tif;*.tiff)|*.tif;*.tiff|"+I18n.T("所有檔案 (*.*)")+"|*.*";
   string initDir=null;
   try {
    string refPath=isEntry?arc:source;
    string dir=Path.GetDirectoryName(Path.GetFullPath(refPath));
    if(!String.IsNullOrEmpty(dir)&&Directory.Exists(dir))initDir=dir;
   } catch {}
   var dlg=new Microsoft.Win32.SaveFileDialog {
    Title=I18n.T("另存圖片為…"),
    FileName=defaultName,
    DefaultExt=origExt.Length>1?origExt:".png",
    Filter=filter,
    OverwritePrompt=true
   };
   if(initDir!=null)dlg.InitialDirectory=initDir;
   FileStamp replace;
   if(!ChooseImageCopyPath(dlg,source,true,out replace))return;
   string dest=dlg.FileName;
   fileBusy=true;
   try {
    await Task.Run(()=>WriteDisplayedImageCopy(source,dest,replace,displayed));
    Notice(I18n.F("已另存至：{0}",dest));
   } catch(Exception ex) {
    Notice(I18n.F("另存失敗：{0}",ex.GetBaseException().Message));
   } finally {
    fileBusy=false;
   }
  }
  void CopyPagePaths() {try {var paths=gridSide>1?VisiblePage().ToArray():FocusedPicture()==null?new string[0]:new[]{FocusedPicture()};if(paths.Length==0) {Notice(I18n.T("目前頁沒有圖片。"));return;}CancelClipboardImage();Clipboard.SetText(String.Join("\r\n",paths));Notice(I18n.F("已複製本頁 {0} 個路徑。",paths.Length));}catch(Exception ex) {Notice(I18n.T("複製失敗：")+ex.Message);}}
  async void CopyMarkedPaths() {try {var paths=await Task.Run(()=>MarkedList.Read(settings.MarkListPath));if(paths.Length==0) {Notice(I18n.T("標記清單是空的。"));return;}Clipboard.SetText(String.Join("\r\n",paths));Notice(I18n.F("已複製標記清單 {0} 個路徑。",paths.Length));}catch(Exception ex) {Notice(I18n.T("複製標記清單失敗：")+ex.Message);}}
  void NewViewer() {try {Process.Start(new ProcessStartInfo(System.Reflection.Assembly.GetExecutingAssembly().Location,"--new-window") {UseShellExecute=false});}catch(Exception ex) {Notice(I18n.T("無法另開視窗：")+ex.Message);}}
  ExternalProgram[] ExternalPrograms() {
   try {
    if(String.IsNullOrEmpty(settings.ExternalEditors))
     return ExternalProgram.ReadSettings(null,settings.ExternalEditor);
    var entries=new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<string[][]>(settings.ExternalEditors);
    return ExternalProgram.ReadSettings(entries??new string[0][],null);
   } catch(ArgumentException){return new ExternalProgram[0];}
   catch(InvalidOperationException){return new ExternalProgram[0];}
  }

  void AddExternalCommands(ItemsControl menu,string path,bool numbered=false) {
   var programs=ExternalPrograms();
   if(numbered)Array.Clear(externalNumberItems,0,externalNumberItems.Length);
   menu.Items.Add(new Separator());
   for(int i=0;i<programs.Length;i++) {
    var entry=programs[i];
    bool archive=path!=null&&ArchiveSource.IsEntry(path);
    string caption=archive?I18n.F("匯出後以 {0} 開啟…",entry.Name):I18n.F("以 {0} 開啟這張",entry.Name)+(entry.AskArguments?"…":"");
    bool hasNumber=numbered&&i<externalNumberItems.Length;
    string displayCaption=hasNumber?"_"+(i+1)+". "+caption.Replace("_","__"):caption;
    string shortcut=i<externalNumberItems.Length?(i==0?"Ctrl+E / Ctrl+Alt+1":"Ctrl+Alt+"+(i+1)):"";
    var command=Command(displayCaption,()=>OpenExternalEditor(path,entry),shortcut,enabled:path!=null&&!settings.ReadOnlyReview);
    if(hasNumber)externalNumberItems[i]=command;
    menu.Items.Add(command);
   }
   menu.Items.Add(Command(programs.Length==0?"新增外部程式…":"管理外部程式…",()=>Preferences(4)));
  }

  void LaunchExternalProgramByIndex(int slotIndex) {
   var programs=ExternalPrograms();
   if(programs.Length==0) {
    Notice(I18n.T("尚未設定外部程式；請於「檔案整理與外部程式」分頁新增後即可按 Ctrl+E 一鍵啟動。"));
    Preferences(4);
    return;
   }
   if(slotIndex<0||slotIndex>=programs.Length) {
    Notice(I18n.F("尚未設定第 {0} 個外部程式；目前共設定 {1} 個。",slotIndex+1,programs.Length));
    return;
   }
   string target=FocusedPicture()??current;
   OpenExternalEditor(target,programs[slotIndex],autoTempForArchive:true);
  }

  string AskExternalArguments(ExternalProgram program) {
   var dialog=new Window {Owner=this,Title=I18n.T("外部程式的命令列參數"),FlowDirection=UiFlowDirection,Width=560,SizeToContent=SizeToContent.Height,
    ResizeMode=ResizeMode.NoResize,WindowStartupLocation=WindowStartupLocation.CenterOwner};
   dialog.PreviewKeyDown+=delegate(object sender,KeyEventArgs e){SuppressExternalDigitRepeat(e);};
   var panel=new StackPanel {Margin=new Thickness(16)};
   dialog.Content=panel;
   panel.Children.Add(new TextBlock {Text=I18n.F("{0} · 本次開啟使用的參數",program.Name),TextWrapping=TextWrapping.Wrap});
   var field=new TextBox {Text=program.Arguments,Margin=new Thickness(0,8,0,0)};
   panel.Children.Add(field);
   var buttons=new StackPanel {Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,12,0,0)};
   panel.Children.Add(buttons);
   var open=new Button {Content=I18n.T("開啟"),IsDefault=true,Padding=new Thickness(12,5,12,5)};
   open.Click+=delegate{dialog.DialogResult=true;};buttons.Children.Add(open);
   buttons.Children.Add(new Button {Content=I18n.T("取消"),IsCancel=true,Padding=new Thickness(12,5,12,5),Margin=new Thickness(6,0,0,0)});
   dialog.Loaded+=delegate{field.Focus();field.CaretIndex=field.Text.Length;};
   return dialog.ShowDialog()==true?field.Text:null;
  }

  void OpenExternalEditor(string path,ExternalProgram program,bool autoTempForArchive=false) {
   OpenWithExport(path,program,autoTempForArchive,ChooseEditorCopy);
  }
  Tuple<string,FileStamp> ChooseEditorCopy(string path) {
   var picker=new Microsoft.Win32.SaveFileDialog {Title=I18n.T("匯出圖片並開啟"),
    FileName=ArchiveSource.IsEntry(path)?Path.GetFileName(ArchiveSource.Label(path)):"Image.png",OverwritePrompt=true};
   FileStamp replace;
   return ChooseImageCopyPath(picker,path,true,out replace)?Tuple.Create(picker.FileName,replace):null;
  }
  async void OpenWithExport(string path,ExternalProgram program,bool autoTempForArchive,
                           Func<string,Tuple<string,FileStamp>> chooseCopy) {
   if(!RequirePictureTarget(path)||!CanModifyFiles())return;
   var shown=DisplayedStamp(path);
   if(shown==null){Notice(I18n.T("檔案已變更或無法核對，已略過。"));return;}
   string arguments=program.AskArguments?AskExternalArguments(program):program.Arguments;
   if(arguments==null)return;
   // Window-owned PNGs are reclaimed on close. Never give an editor that
   // path, even for the shortcut that normally auto-exports archive pages.
   bool archive=ArchiveSource.IsEntry(path);
   string source=archive||ClipboardFile.IsPaste(path)?null:path;
   if(source!=null){LaunchEditor(path,program,arguments,source,shown);return;}
   bool temporary=archive&&autoTempForArchive;
   var choice=temporary?null:chooseCopy(path);
   if(!temporary&&choice==null)return;
   // The closing handler must keep our input alive through Process.Start.
   // It never waits for the external application itself to exit.
   pendingCopies.Enter();
   try {
    var copy=await Task.Run(()=>{
     using(var scope=new ArchiveScope(true,System.Threading.CancellationToken.None)) {
      if(temporary) {
       using(var guard=ExportBatch.GuardSource(path,shown))
       using(var prepared=ClipboardFile.Prepare(path,System.Threading.CancellationToken.None)) {
        prepared.KeepForPaste();
        return Tuple.Create(prepared.Path,FileStamp.ReadPhysical(prepared.Path));
       }
      }
      WriteDisplayedImageCopy(path,choice.Item1,choice.Item2,shown);
      return Tuple.Create(choice.Item1,FileStamp.ReadPhysical(choice.Item1));
     }
    });
    LaunchEditor(copy.Item1,program,arguments,null,copy.Item2);
   } catch(Exception ex){Notice(I18n.T("無法匯出圖片：")+ex.GetBaseException().Message);}
   finally {pendingCopies.Leave();}
  }
  void LaunchEditor(string path,ExternalProgram program,string arguments,string source,FileStamp shown) {
   try {
    if(!String.Equals(Path.GetExtension(program.Executable),".exe",StringComparison.OrdinalIgnoreCase))
     throw new InvalidOperationException(I18n.T("僅支援 .exe 外部程式。"));
    var info=new ProcessStartInfo(program.Executable,ExternalCommandLine.Build(arguments,path)) {
     UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(program.Executable)
    };
    FileAccessCheck.Verify(path,shown);
    var process=Process.Start(info);
    if(source!=null)externalTargets.Add(source);
    if(process!=null) {
     process.Exited+=delegate {
      process.Dispose();
      if(source!=null&&!Dispatcher.HasShutdownStarted)Dispatcher.BeginInvoke(new Action(()=>{externalTargets.Add(source);RefreshExternalImages();}));
     };
     process.EnableRaisingEvents=true;
    }
    Notice(I18n.T("已交給外部程式。"));
   } catch(Exception ex) {Notice(I18n.T("無法交給外部程式：")+ex.Message);}
  }

  sealed class ExternalProgramFields {
   public TextBox Name,Path,Arguments;
   public CheckBox Ask;
  }

  Func<string> ExternalEditorsField(Panel parent) {
   var entries=new StackPanel();parent.Children.Add(entries);
   Action<ExternalProgram> add=entry=>{
    var item=new StackPanel {Margin=new Thickness(0,4,0,10)};entries.Children.Add(item);
    var tools=new StackPanel {Orientation=Orientation.Horizontal};item.Children.Add(tools);
    var title=new TextBox {Text=entry.Name,MinWidth=160,ToolTip=I18n.T("選單名稱")};tools.Children.Add(title);
    var file=ExternalEditorField(item,entry.Executable);
    item.Children.Add(new TextBlock {Text=I18n.T("命令列參數（選填）"),Margin=new Thickness(0,6,0,3)});
    var arguments=new TextBox {Text=entry.Arguments,ToolTip="{file}"};
    item.Children.Add(arguments);
    var ask=new CheckBox {Content=I18n.T("開啟前詢問參數"),IsChecked=entry.AskArguments,Foreground=Foreground,Margin=new Thickness(0,4,0,0)};
    item.Children.Add(ask);
    item.Tag=new ExternalProgramFields {Name=title,Path=file,Arguments=arguments,Ask=ask};
    Action<string,Action> button=(label,action)=>{
     var control=new Button {Content=I18n.T(label),Margin=new Thickness(4,0,0,0)};tools.Children.Add(control);
     control.Click+=delegate{action();};
    };
    Action<int> move=delta=>{
     int index=entries.Children.IndexOf(item),target=index+delta;
     if(target<0||target>=entries.Children.Count)return;
     entries.Children.RemoveAt(index);entries.Children.Insert(target,item);
    };
    button("上移",()=>move(-1));button("下移",()=>move(1));button("移除",()=>entries.Children.Remove(item));
   };
   foreach(var entry in ExternalPrograms())add(entry);
   var create=new Button {Content=I18n.T("新增外部程式"),HorizontalAlignment=HorizontalAlignment.Left};parent.Children.Add(create);
   create.Click+=delegate{add(new ExternalProgram());};
   return ()=>{
    var programs=new List<string[]>();
    foreach(StackPanel item in entries.Children) {
     var fields=(ExternalProgramFields)item.Tag;
     string name=fields.Name.Text.Trim(),path=fields.Path.Text.Trim(),arguments=fields.Arguments.Text;
     bool ask=fields.Ask.IsChecked==true;
     if(name.Length==0&&path.Length==0&&String.IsNullOrWhiteSpace(arguments)&&!ask)continue;
     if(path.Length==0)throw new ArgumentException(I18n.T("請選擇現有的 EXE 檔。"));
     path=Path.GetFullPath(path);
     if(!File.Exists(path)||!Path.GetExtension(path).Equals(".exe",StringComparison.OrdinalIgnoreCase))
      throw new ArgumentException(I18n.T("請選擇現有的 EXE 檔。"));
     programs.Add(new ExternalProgram {
      Name=name.Length>0?name:Path.GetFileNameWithoutExtension(path),Executable=path,Arguments=arguments,AskArguments=ask
     }.ToSettings());
    }
    return new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(programs);
   };
  }

  TextBox ExternalEditorField(Panel parent,string value) {
   var row=new DockPanel();parent.Children.Add(row);var pick=new Button {Content=I18n.T("選擇程式…"),Padding=new Thickness(10,4,10,4),Margin=new Thickness(8,0,0,0)};DockPanel.SetDock(pick,Dock.Right);row.Children.Add(pick);var field=new TextBox {Text=value};row.Children.Add(field);
   pick.Click+=delegate {var dialog=new Microsoft.Win32.OpenFileDialog {Title=I18n.T("外部圖片處理程式"),Filter="EXE (*.exe)|*.exe",CheckFileExists=true};if(dialog.ShowDialog(this)==true) field.Text=dialog.FileName;};return field;
  }
  async void RefreshExternalImages() {
   if(!IsActive||WindowState==WindowState.Minimized||exchangeChecking||fileBusy||restoringWork||scanning||arranging||incomingBusy||renameDialogOpen||current==null||!IsLoaded) return;
   exchangeChecking=true;int ticket=openVersion,rotation=rotationSaveVersion;string selected=current;var paths=(gridSide>1?VisiblePage():new[]{current}).ToArray();var point=CaptureBrowse();var targets=externalTargets.ToArray();externalTargets.Clear();
   try {
    var result=await Task.Run(()=> {var local=paths.Where(p=>!PathAvailability.Remote(p)&&!PathAvailability.Placeholder(p)).ToArray();var validate=local.Concat(targets).Distinct(PicturePath.Comparer).ToArray();return Tuple.Create(loader.ValidateCached(validate),local.Where(p=>PathAvailability.Missing(p)).ToArray());});
    if(ticket!=openVersion||!IsLoaded||restoringWork)return;
    if(rotation!=rotationSaveVersion){externalTargets.UnionWith(targets);return;}
    if(fileBusy)return;
    var stale=result.Item1;
    // Activation can precede the queued rename. Keep the old path, pick and
    // viewport together until the watcher applies the complete batch.
    if(folderMonitor!=null&&result.Item2.Length>0) {
     folderMonitor.ReportMissing(result.Item2);
     return;
    }
    if(result.Item2.Length>0&&catalogOptions.Pairing!=RawPairMode.Separate) {
     var remaining=catalogFiles.Except(result.Item2,PicturePath.Comparer).ToArray();
     rotationFilterHold.ExceptWith(result.Item2);
     await ApplyCatalog(current,preserve:true,newSource:remaining);
     return;
    }
    if(result.Item2.Length>0) {var before=files;string old=current;string first=files.Length>0?files[PageStart]:null;files=files.Where(p=>!result.Item2.Contains(p,PicturePath.Comparer)).ToArray();catalogFiles=catalogFiles.Where(p=>!result.Item2.Contains(p,PicturePath.Comparer)).ToArray();rotationFilterHold.ExceptWith(result.Item2);deferredFiles=null;samplePage=SamplePages.Surviving(samplePage,files);gridStart=Math.Max(0,Array.IndexOf(files,first));index=Array.IndexOf(files,RenamePolicy.NextSurvivor(before,old,files));if(index<0) {EmptyWork();return;}if(files[index]!=current) {Navigate();return;}}if(stale.Length==0) return;
    for(int i=0;i<cellPaths.Length;i++) if(cellPaths[i]!=null&&stale.Contains(cellPaths[i],PicturePath.Comparer)) {cellImages[i].Picture=null;cellImages[i].ReleaseFastView();}
    if(current==selected && stale.Contains(current,PicturePath.Comparer)) {surface.ReleaseFastView();infoDataPath=sizePath=null;pendingView=point;resetViewOnLoad=false;Request(detailPath==current);}
    else if(current!=null&&VisiblePage().Any(path=>stale.Contains(path,PicturePath.Comparer)))Request(detailPath==current);
    RefreshGrid();
   }catch(Exception ex) {Notice(I18n.T("無法更新外部修改的圖片")+" · "+ex.Message);}finally {exchangeChecking=false;}
  }
 }
}
