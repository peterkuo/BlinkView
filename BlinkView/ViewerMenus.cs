using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

namespace BlinkView {
 sealed partial class Viewer {
  readonly Menu mainMenu=new Menu {IsMainMenu=false,Background=SystemColors.MenuBrush,Foreground=SystemColors.MenuTextBrush};
  readonly Button viewOptionsButton=new Button {Background=SystemColors.MenuBrush,Foreground=SystemColors.MenuTextBrush,
   BorderThickness=new Thickness(0),Padding=new Thickness(10,6,10,6),VerticalAlignment=VerticalAlignment.Top};
  readonly ContextMenu viewOptionsMenu=new ContextMenu {Placement=PlacementMode.Custom};
  readonly MenuItem pdfPaletteOptions=new MenuItem(),pdfTextOptions=new MenuItem(),pdfFontOptions=new MenuItem();
  readonly MenuItem comicClarityOptions=new MenuItem();
  readonly MenuItem smoothScrollOption=new MenuItem {IsCheckable=true};
  readonly Separator pdfOptionsSeparator=new Separator {Visibility=Visibility.Collapsed};
  const int MangaMenu=3,OperationMenu=4,PreferencesMenu=7;
  readonly MenuItem[] externalNumberItems=new MenuItem[9];
  Key heldExternalDigit=Key.None;
  readonly MenuItem[] topMenus=new MenuItem[9];
  readonly string[] menuNames={"檔案","檢視","瀏覽","漫畫","操作","排序／篩選","勾選","偏好設定","說明"};
  readonly Key[] menuKeys={Key.F,Key.V,Key.N,Key.M,Key.O,Key.S,Key.B,Key.P,Key.H};
  bool altPressed,menuActive;
  int menuIndex;
  IInputElement beforeMenu;

  MenuItem Command(string name,Action action,string shortcut="",bool enabled=true,bool reportsBusy=false) {
   var item=new MenuItem {Header=I18n.T(name),InputGestureText=I18n.T(shortcut),IsEnabled=enabled,Foreground=SystemColors.MenuTextBrush};
   item.Click+=delegate {
    if(menuActive) LeaveMenu(true);
    if(reportsBusy||(!fileBusy&&!restoringWork&&!benchmarking))action();
   };
   return item;
  }
  static FlowDirection UiFlowDirection {
   get { return I18n.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight; }
  }
  void ApplyUiDirection() {
   var dir=UiFlowDirection;
   mainMenu.FlowDirection=dir;
   viewOptionsButton.FlowDirection=dir;
   viewOptionsMenu.FlowDirection=dir;
   if(infoPanel!=null) infoPanel.FlowDirection=dir;
   if(hint!=null) hint.FlowDirection=dir;
   if(welcomeButtons!=null) welcomeButtons.FlowDirection=dir;
   if(inspectorPanel!=null) inspectorPanel.FlowDirection=dir;
  }
  void RefreshMenuHeaders() {
   ApplyUiDirection();
   for(int i=0;i<topMenus.Length;i++)
    if(topMenus[i]!=null) topMenus[i].Header=I18n.T(menuNames[i])+" ("+menuKeys[i]+")";
   RefreshViewOptionsLabels();
   UpdatePdfTraditional();
   RefreshHoverUiLanguage();
   RefreshAnimationUiLanguage();
   RefreshInspectorUiLanguage();
   RefreshPdfSearchLanguage();
   if(files.Length==0 && !awaitingPicture)
    hint.Text=I18n.T("把圖片拖進來\n\n或按 Ctrl + O 開始看圖\n\n← → / 滾輪 切換    ·    Ctrl + 滾輪 縮放    ·    F11 全螢幕    ·    Alt 選單");
   if(welcomeOpenBtn!=null) welcomeOpenBtn.Content=I18n.T("開啟圖片…");
   if(welcomeFolderBtn!=null) welcomeFolderBtn.Content=I18n.T("開啟資料夾…");
   if(welcomeHelpBtn!=null) welcomeHelpBtn.Content=I18n.T("快速鍵與說明 (F1)");
   RefreshWelcomeRecents();
  }
  void RefreshViewOptionsLabels() {
   string label=I18n.T("顯示選項");
   compactMenu.ToolTip=I18n.T("更多");
   ArrangeMenuBar();
   viewOptionsButton.Content=label+" ▾";
   System.Windows.Automation.AutomationProperties.SetName(viewOptionsButton,label);
   pdfPaletteOptions.Header=I18n.T("PDF 閱讀配色");
   pdfTextOptions.Header=I18n.T("PDF 文字處理");
   comicClarityOptions.Header=I18n.T("漫畫文字增清");
   smoothScrollOption.Header=I18n.T("平滑捲動");
   pdfFontOptions.Header=I18n.T("PDF 閱讀字體");
   viewLockOption.Header=I18n.T(ViewLockLabel);
   photoClippingOption.Header=I18n.T("過曝／欠曝警告")+" (U)";
   photoPeakingOption.Header=I18n.T("對焦峰值")+" (G)";
   stripUniformWidthOption.Header=I18n.T(StripUniformWidthLabel);
   stripUniformWidthOption.ToolTip=I18n.T(StripUniformWidthTip);
  }
  void InitializeViewOptions(DockPanel bar) {
   RefreshViewOptionsLabels();
   viewOptionsMenu.Items.Add(viewLockOption);
   viewOptionsMenu.Items.Add(photoClippingOption);
   viewOptionsMenu.Items.Add(photoPeakingOption);
   photoClippingOption.Click+=delegate {TogglePhotoClipping();};
   photoPeakingOption.Click+=delegate {TogglePhotoPeaking();};
   viewOptionsMenu.Items.Add(detailOption);
   detailOption.Click+=delegate {OpenDetailView(false);};
   foreach(var entry in PluginCatalog.Extra("image")) {
    var item=Command(entry.Title,()=>OpenImageProvider(entry,false));
    viewOptionsMenu.Items.Add(item);
    viewOptionsMenu.Opened+=delegate {item.Visibility=DetailSingleImage&&HasPresentedView&&!cropActive?Visibility.Visible:Visibility.Collapsed;};
   }
   viewOptionsMenu.Items.Add(smoothScrollOption);
   viewOptionsMenu.Items.Add(stripUniformWidthOption);
   AddViewSubmenu(comicClarityOptions,PopulateComicClarityOptions);
   comicClarityOptions.SubmenuClosed+=delegate {
    if(!clarityStrengthDirty)return;
    clarityStrengthDirty=false;
    SaveMenuSettings();
   };
   viewOptionsMenu.Items.Add(pdfOptionsSeparator);
   AddViewSubmenu(pdfPaletteOptions,PopulatePdfPaletteOptions);
   AddViewSubmenu(pdfTextOptions,PopulatePdfTextRules);
   AddViewSubmenu(pdfFontOptions,PopulatePdfFontOptions);
   viewOptionsMenu.PlacementTarget=viewOptionsButton;
   viewOptionsMenu.CustomPopupPlacementCallback=(popup,target,offset)=>new[]{
    new CustomPopupPlacement(new Point(target.Width-popup.Width,target.Height),PopupPrimaryAxis.Horizontal),
    new CustomPopupPlacement(new Point(target.Width-popup.Width,-popup.Height),PopupPrimaryAxis.Horizontal)
   };
   viewOptionsButton.ContextMenu=viewOptionsMenu;
   viewOptionsButton.Click+=delegate {viewOptionsMenu.IsOpen=true;};
   viewOptionsMenu.Opened+=delegate {
    detailOption.Header=I18n.T("細節檢視");
    detailOption.Visibility=CanOpenDetailView?Visibility.Visible:Visibility.Collapsed;
    if(menuActive)LeaveMenu(false);
    StopSequentialHold();StopRandomHold();StopSlideshow();
    UpdateViewLockControl();
    bool showPhotoInspect=!stripMode&&current!=null&&!PdfSource.IsEntry(current);
    photoClippingOption.Visibility=showPhotoInspect?Visibility.Visible:Visibility.Collapsed;
    photoPeakingOption.Visibility=showPhotoInspect?Visibility.Visible:Visibility.Collapsed;
    photoClippingOption.IsChecked=photoClipping;
    photoPeakingOption.IsChecked=photoPeaking;
    smoothScrollOption.IsChecked=settings.StripSmoothScroll;
    smoothScrollOption.IsEnabled=!fileBusy&&!restoringWork&&!benchmarking;
    UpdateComicClarityControl();
    UpdateStripUniformWidthControl();
    UpdateMenuVisibility();
   };
   viewOptionsMenu.Closed+=delegate {
    UpdateMenuVisibility();
    if(hoverMenuVisible)ResetHoverTimer();
   };
   viewLockOption.Click+=delegate {ToggleViewLock();};
   smoothScrollOption.Click+=delegate {
    if(!fileBusy&&!restoringWork&&!benchmarking)ToggleStripSmoothScroll();
    smoothScrollOption.IsChecked=settings.StripSmoothScroll;
   };
   stripUniformWidthOption.Click+=delegate {ToggleStripUniformWidth();};
   DockPanel.SetDock(viewOptionsButton,Dock.Right);
   bar.Children.Add(viewOptionsButton);
  }
  void AddViewSubmenu(MenuItem menu,Action<MenuItem> populate) {
   menu.Visibility=Visibility.Collapsed;
   // A child gives this WPF item a submenu arrow before its first opening.
   menu.Items.Add(new MenuItem());
   menu.SubmenuOpened+=delegate(object sender,RoutedEventArgs e) {
    if(e.OriginalSource!=menu)return;
    menu.Items.Clear();
    populate(menu);
   };
   viewOptionsMenu.Items.Add(menu);
  }

  void UpdateComicClarityControl() {
   comicClarityOptions.Visibility=ComicClarityAvailable?Visibility.Visible:Visibility.Collapsed;
   comicClarityOptions.IsEnabled=!fileBusy&&!restoringWork&&!benchmarking;
  }

  void PopulateComicClarityOptions(MenuItem menu) {
   string[] labels={"自動","強制開啟","漫畫文字增清（關閉）"};
   for(int i=0;i<labels.Length;i++) {
    int mode=i;
    var item=Command(labels[i],()=>SelectComicClarity(mode));
    item.IsCheckable=true;
    item.IsChecked=settings.ComicTextClarity==mode;
    if(mode==0)item.ToolTip=I18n.T("僅在圖片書籍或純圖 PDF 中加強類似文字的筆畫。");
    if(mode==1)item.ToolTip=I18n.T("一般圖片也套用增清，可能讓雜訊更明顯。");
    menu.Items.Add(item);
   }
   menu.Items.Add(new Separator());
   bool enabled=settings.ComicTextClarity!=2;
   bool detail=enabled&&DetailAvailable;
   string[] styles={"自然","細字加深","細字加深（強）","線條重建（超清）"};
   for(int i=0;i<styles.Length;i++) {
    int style=i;
    var item=Command(styles[i],()=>SelectComicClarityStyle(style),enabled:enabled&&(i==0||detail));
    item.IsCheckable=true;
    item.IsChecked=settings.ComicClarityStyle==style;
    menu.Items.Add(item);
   }
   // Keep the saved choice checked, even when this renderer can only use Natural.
   if(enabled&&!detail)menu.Items.Add(new MenuItem {IsEnabled=false,Header=new TextBlock {
    Text=I18n.T("細字加深無法使用，目前套用「自然」。"),TextWrapping=TextWrapping.Wrap,MaxWidth=268}});
   menu.Items.Add(new Separator());
   var panel=new StackPanel {MinWidth=174,Margin=new Thickness(0,3,0,3)};
   var label=new TextBlock();
   var slider=new Slider {IsEnabled=enabled,Minimum=50,Maximum=300,Value=settings.ComicClarityStrength,
    TickFrequency=10,SmallChange=10,LargeChange=50,IsSnapToTickEnabled=true,IsMoveToPointEnabled=true};
   System.Windows.Automation.AutomationProperties.SetName(slider,I18n.T("強度"));
   Action show=()=>label.Text=I18n.T("強度")+"  "+settings.ComicClarityStrength+"%";
   show();
   slider.ValueChanged+=delegate {
    int value=(int)Math.Round(slider.Value);
    if(value==settings.ComicClarityStrength)return;
    settings.ComicClarityStrength=value;
    clarityStrengthDirty=true;
    show();
    RefreshComicClarity();
   };
   panel.Children.Add(label);
   panel.Children.Add(slider);
   menu.Items.Add(new MenuItem {Header=panel,StaysOpenOnClick=true,IsEnabled=enabled});
   var reset=Command("恢復強度為 100%",()=>slider.Value=100,enabled:enabled);
   reset.StaysOpenOnClick=true;
   menu.Items.Add(reset);
  }
  bool clarityStrengthDirty;

  void SelectComicClarity(int mode) {
   if(!ComicClarityAvailable||settings.ComicTextClarity==mode)return;
   settings.ComicTextClarity=mode;
   RefreshComicClarity();
   SaveMenuSettings();
  }

  void SelectComicClarityStyle(int style) {
   if(!ComicClarityAvailable||settings.ComicTextClarity==2||settings.ComicClarityStyle==style)return;
   settings.ComicClarityStyle=style;
   RefreshComicClarity();
   SaveMenuSettings();
  }

  void UpdatePdfOptionsVisibility(bool isPdf,bool hasText) {
   if(viewOptionsMenu.IsOpen)UpdateComicClarityControl();
   pdfPaletteOptions.Visibility=isPdf&&(PdfPalettePlugin.Available||PluginCatalog.Extra("palette").Any())?Visibility.Visible:Visibility.Collapsed;
   pdfTextOptions.Visibility=hasText&&PdfTextPlugin.Available?Visibility.Visible:Visibility.Collapsed;
   pdfFontOptions.Visibility=hasText&&PdfFontPlugin.Available?Visibility.Visible:Visibility.Collapsed;
   pdfOptionsSeparator.Visibility=pdfPaletteOptions.Visibility==Visibility.Visible||
    pdfTextOptions.Visibility==Visibility.Visible||pdfFontOptions.Visibility==Visibility.Visible?Visibility.Visible:Visibility.Collapsed;
  }

  void PopulatePdfPaletteOptions(MenuItem menu) {
   var activePalette=ActivePdfPalette();
   for(int ti=0;ti<(PdfPalettePlugin.Available?PdfReadingThemeNames.Length:1);ti++) {
    int capturedTheme=ti;
    var tItem=Command(PdfReadingThemeNames[ti],()=>SetPdfReadingTheme(capturedTheme));
    tItem.IsCheckable=true;tItem.IsChecked=ExternalPalette()==null&&activePalette==null&&settings.PdfReadingTheme==ti;
    menu.Items.Add(tItem);
   }
   menu.Items.Add(new Separator());
   foreach(var entry in PluginCatalog.Extra("palette")) {
    var item=Command(entry.Title,()=>{settings.PdfReadingTheme=0;settings.PdfCustomPaletteName="";settings.ExternalPalette=entry.Identity;ApplyPdfPalette();SaveMenuSettings();});
    item.IsCheckable=true;item.IsChecked=ExternalPalette()==entry;menu.Items.Add(item);
   }
   if(PdfPalettePlugin.Available)foreach(var palette in settings.PdfCustomPalettes.OrderBy(p=>p.Name,StringComparer.CurrentCultureIgnoreCase)) {
    var item=Command("",()=>SelectPdfPalette(0,palette));
    item.Header=new TextBlock {Text=palette.Name};
    item.IsCheckable=true;item.IsChecked=palette==activePalette;
    menu.Items.Add(item);
   }
   if(PdfPalettePlugin.Available)menu.Items.Add(Command("自訂配色…",EditPdfPalette));
   menu.Items.Add(new Separator());
   var documentScope=Command("僅套用一般文件頁（預設，不影響純圖漫畫）",()=>SetPdfThemeScope(0));
   documentScope.IsCheckable=true;documentScope.IsChecked=settings.PdfThemeScope==0;
   menu.Items.Add(documentScope);
   var scopeAll=Command("套用全部 PDF 頁（含純圖掃描漫畫）",()=>SetPdfThemeScope(1));
   scopeAll.IsCheckable=true;scopeAll.IsChecked=settings.PdfThemeScope==1;
   menu.Items.Add(scopeAll);
  }

  void PopulatePdfFontOptions(MenuItem menu) {
   var choice=loader.DocumentFontChoice(PdfDocumentOf(current));
   var inherit=Command("沿用偏好",()=>SetPdfReadingFont(-1));
   inherit.Header=I18n.T("沿用偏好")+" · "+(settings.PdfReadingFamily.Length>0?settings.PdfReadingFamily:I18n.T(PdfReadingFontNames[settings.PdfReadingFont]));
   inherit.IsCheckable=true;inherit.IsChecked=choice==null;
   menu.Items.Add(inherit);
   for(int i=0;i<PdfReadingFontNames.Length;i++) {
    int font=i;
    bool available=PdfTraditional.IsReadingFontAvailable(font);
    var item=Command(PdfReadingFontNames[font],()=>SetPdfReadingFont(font),enabled:available);
    item.IsCheckable=true;item.IsChecked=choice!=null&&choice.Family.Length==0&&choice.Preset==font;
    if(!available) {
     item.ToolTip=I18n.T("系統未安裝這類字體");
     ToolTipService.SetShowOnDisabled(item,true);
    }
    menu.Items.Add(item);
   }
   menu.Items.Add(new Separator());
   var custom=Command("選擇系統字體…",ChoosePdfReadingFont);
   if(choice!=null&&choice.Family.Length!=0) {custom.IsCheckable=true;custom.IsChecked=true;custom.ToolTip=choice.Family;}
   menu.Items.Add(custom);
  }

  void SaveMenuSettings() {
   if(settings.TrySave(true))return;
   Notice(I18n.T("本次變更只在這個視窗生效。請確認設定檔可寫入，再到偏好設定儲存。"));
  }
  void FitWindow() {SetFitView(false);}
  void ToggleInfo() {
   if(gridSide==1) {
    singleInfoMode=(singleInfoMode+1)%3;
    multiInfoMode=singleInfoMode==1?2:singleInfoMode==2?3:(multiInfoMode==1?1:0);
   } else {
    multiInfoMode=(multiInfoMode+1)%4;
    singleInfoMode=multiInfoMode==2?1:multiInfoMode==3?2:0;
   }
   UpdateChrome();
  }
  readonly MenuItem compactMenu=new MenuItem {Header="☰",Padding=new Thickness(12,6,12,6)};
  void ArrangeMenuBar() {
   if(mainMenu.ActualWidth<=0||topMenus.Any(m=>m==null))return;
   bool compact=mainMenu.ActualWidth<topMenus.Sum(m=>new System.Windows.Media.FormattedText(
    Convert.ToString(m.Header),System.Globalization.CultureInfo.CurrentUICulture,mainMenu.FlowDirection,
    new System.Windows.Media.Typeface(mainMenu.FontFamily,mainMenu.FontStyle,mainMenu.FontWeight,mainMenu.FontStretch),
    mainMenu.FontSize,System.Windows.Media.Brushes.Black,System.Windows.Media.VisualTreeHelper.GetDpi(mainMenu).PixelsPerDip).Width+34);
   if(compact==mainMenu.Items.Contains(compactMenu))return;
   if(menuActive)LeaveMenu(false);
   mainMenu.Items.Clear();compactMenu.Items.Clear();
   if(compact)mainMenu.Items.Add(compactMenu);
   foreach(var item in topMenus)(compact?compactMenu.Items:mainMenu.Items).Add(item);
  }
  void InitializeMenus() {
   compactMenu.ToolTip=I18n.T("更多");
   mainMenu.SizeChanged+=delegate {ArrangeMenuBar();};
   mainMenu.PreviewKeyDown+=delegate(object sender,KeyEventArgs e) {
    if(!SuppressExternalDigitRepeat(e))HandleExternalMenuDigit(e);
   };
   for(int i=0;i<topMenus.Length;i++) {
    int slot=i;
    var item=new MenuItem {Header=I18n.T(menuNames[i])+" ("+menuKeys[i]+")",Padding=new Thickness(12,6,12,6),
     ToolTip=i==PreferencesMenu?"Ctrl+,":null};
    item.ToolTipOpening+=delegate(object sender,ToolTipEventArgs e) { if(item.IsSubmenuOpen||AnySubmenuOpen()) e.Handled=true; };
    topMenus[i]=item;
    mainMenu.Items.Add(item);
    if(i==PreferencesMenu) {item.Click+=delegate {OpenPreferencesFromMenu();};continue;}
    // Keep HasItems true for WPF mouse/Alt navigation. The real entries
    // depend on the loaded source and are rebuilt whenever the menu opens.
    item.Items.Add(new MenuItem {IsEnabled=false});
    item.SubmenuOpened+=delegate(object sender,RoutedEventArgs e) {
     if(!Object.ReferenceEquals(e.OriginalSource,item))return;
     if(!item.IsSubmenuOpen)return;
     BeginMenu();
     menuIndex=slot;
     PopulateMenu(slot);
    };
   }
   PreviewKeyUp+=delegate(object sender,KeyEventArgs e) {
    if(!IsAlt(EventKey(e))||!altPressed)return;
    altPressed=false;
    e.Handled=true;
    if(menuActive)LeaveMenu(true);
    else {
     BeginMenu();
     menuIndex=0;
     FocusTopMenu();
    }
   };
   PreviewMouseDown+=delegate(object sender,MouseButtonEventArgs e) {
    if(menuActive&&!mainMenu.IsMouseOver&&!AnySubmenuOpen())LeaveMenu(false);
   };
   mainMenu.LostKeyboardFocus+=delegate {
    Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>{
     if(menuActive&&!mainMenu.IsKeyboardFocusWithin&&!AnySubmenuOpen())LeaveMenu(false);
    }));
   };
   PreviewMouseDown+=delegate {altPressed=false;};
   Deactivated+=delegate {altPressed=false;viewOptionsMenu.IsOpen=false;if(menuActive)LeaveMenu(false);};
  }

  void PopulateMenu(int slot) {
   var menu=topMenus[slot];
   menu.Items.Clear();
   Action<MenuItem> add=item=>menu.Items.Add(item);
   bool hasImages=files.Length>0;
   switch(slot) {
    case 0:
     add(Command("開啟檔案／資料夾…",OpenDialog,"Ctrl+O"));
     add(Command("附加到目前清單…",()=>OpenDialog(true),"Ctrl+I"));
     add(Command("開新視窗…",OpenNewWindow,"Ctrl+N"));
     var recentMenu=new MenuItem {Header=I18n.T("最近瀏覽"),Foreground=SystemColors.MenuTextBrush};
     var recentList=settings.RememberFolder?recentFolders.ListRecent(10):new RecentFolders.RecentItem[0];
     if(recentList.Length==0) {
      recentMenu.Items.Add(new MenuItem {Header=I18n.T("（無紀錄）"),IsEnabled=false});
     } else {
      foreach(var item in recentList) {
       var captured=item;
       string name=System.IO.Path.GetFileName(item.TargetPath.TrimEnd(System.IO.Path.DirectorySeparatorChar,System.IO.Path.AltDirectorySeparatorChar));
       if(String.IsNullOrEmpty(name)) name=item.TargetPath;
       string lastFile=System.IO.Path.GetFileName(item.LastImagePath??"");
       string lbl=(item.IsArchive?"📦 ":"📁 ")+name+(String.IsNullOrEmpty(lastFile)?"":"  ·  "+lastFile);
       var mi=new MenuItem {Header=lbl,ToolTip=item.TargetPath,Foreground=SystemColors.MenuTextBrush};
       mi.Click+=delegate { if(menuActive) LeaveMenu(true); OpenRecentEntry(captured); };
       recentMenu.Items.Add(mi);
      }
      recentMenu.Items.Add(new Separator());
      recentMenu.Items.Add(Command("清除最近瀏覽紀錄",ClearRecentHistory));
     }
     add(recentMenu);
     menu.Items.Add(new Separator());
     add(Command("另存圖片為…",()=>SaveCurrentImageAs(),"Ctrl+S",hasImages));
     menu.Items.Add(new Separator());
     add(Command("貼上圖片／路徑（取代）",()=>PasteIncoming(false),"Ctrl+V"));
     add(Command("貼上圖片／路徑（追加）",()=>PasteIncoming(true),"Ctrl+Shift+V"));
     add(Command("重新掃描",Reopen,"F5",HasRescanSource));
     break;
    case 1:
     var fit=Command(stripMode?"適合頁寬":"適合視窗",FitWindow,"A",hasImages&&(stripMode||gridSide>1||!awaitingPicture));
     fit.IsChecked=hasImages&&(stripMode?stripFitWidth:gridSide>1?GridFit:surface.FitMode&&!surface.FillMode);
     add(fit);
     double? stripPercent=stripMode&&!stripFitWidth?StripDisplayedPercent:null;
     for(int digit=1;digit<=5;digit++) {
      int percent=digit*100;
      var zoom=Command(percent+"%",()=>ZoomPercent(percent),digit.ToString(),hasImages);
      zoom.IsChecked=hasImages&&gridSide==1&&(stripMode?stripPercent==percent:!surface.FitMode&&Math.Abs(surface.Zoom*surface.DeviceScale-percent/100.0)<0.0001);
      add(zoom);
     }
     if((stripMode||gridSide==1)&&HorizontalDocument()!=null)
      add(Command("水平置中",()=>SetPdfHorizontalPosition(0.5),"M",CanCenterPdfHorizontally));
     var locked=Command(ViewLockLabel,ToggleViewLock,"L",CanToggleViewLock);
     locked.IsCheckable=true;locked.IsChecked=viewLock!=null;
     add(locked);
     menu.Items.Add(new Separator());
     var fullscreen=Command("全螢幕",ToggleFullscreen,"Enter / F11");
     fullscreen.IsChecked=fullScreen;
     add(fullscreen);
     var topmostItem=Command("釘選視窗最上層",ToggleTopmost,"Ctrl+T");
     topmostItem.IsCheckable=true;topmostItem.IsChecked=Topmost;
     add(topmostItem);
     add(Command("切換單張／多圖",ToggleKeyboardDetail,"Z",hasImages));
     if(CanComparePhotos())add(Command("固定照片比較…",ShowPhotoCompare));
     add(Command("循環多圖模式",()=>CycleGrid(false),"X"));
     var stripItem=Command("連續捲動",ToggleStripMode,"Ctrl+W",hasImages||stripMode);
     stripItem.IsCheckable=true;stripItem.IsChecked=stripMode;
     add(stripItem);
     menu.Items.Add(new Separator());
     add(Command("順時針旋轉 90°",()=>Rotate(1),"T",hasImages));
     add(Command("逆時針旋轉 90°",()=>Rotate(3),"Shift+T",hasImages));
     var flipItem=Command("水平鏡像翻轉檢視",ToggleFlipHorizontal,"H",hasImages&&gridSide==1);
     flipItem.IsCheckable=true;flipItem.IsChecked=gridSide==1&&(stripMode?stripMirrors.Contains(current):surface.FlipHorizontal);
     add(flipItem);
     add(Command("切換畫布底色（黑／棋盤格／灰／白）",CycleCanvasBackground,"K"));
     menu.Items.Add(new Separator());
     var inspItem=Command(InspectorLabel(hasImages?FocusedPicture()??InfoTargetPath():null),()=>ShowImageInspector(),"I",hasImages||InspectorOpen);
     inspItem.IsCheckable=true;inspItem.IsChecked=InspectorOpen;
     add(inspItem);
     add(Command("切換畫面資訊顯示",ToggleInfo,"Tab"));
     break;
    case 2:
     bool focusShown=GridFocusActive;
     bool screenKeys=hasImages&&(stripMode||gridSide==1&&(WaitingForPdfScrollPage||SinglePageScrollExtent>0));
     add(Command(gridSide>1?"上一頁":"上一張",()=>{if(gridSide>1)BrowseGridPage(-1);else Browse(-1);},focusShown?"PageUp":screenKeys?"←":"← / PageUp",hasImages));
     add(Command(gridSide>1?"下一頁":"下一張",()=>{if(gridSide>1)BrowseGridPage(1);else Browse(1);},focusShown?"PageDown":screenKeys?"→":"→ / PageDown",hasImages));
     if(screenKeys) {
      add(Command("往上捲一屏",()=>ScrollOneScreen(-1,true),"PageUp"));
      add(Command("往下捲一屏",()=>ScrollOneScreen(1,true),"PageDown"));
     } else if(hasImages && gridSide==1) {
      var hintText=new TextBlock {
       Text=I18n.T("按住 ← 或 → 逐張看。")+"\n"+
            I18n.T("按住 Page Up 或 Page Down 快速找位置，可能跳過幾張。")+"\n"+
            (settings.WheelZoom ? I18n.T("滾輪用來縮放。按住 Ctrl 快速滾動也可能跳過幾張。") :
                                  I18n.T("快速滾動滾輪也可能跳過幾張。")),
       TextWrapping=TextWrapping.Wrap,MaxWidth=320,Foreground=SystemColors.MenuTextBrush,
       Margin=new Thickness(0,3,0,3)
      };
      add(new MenuItem {Header=hintText,IsEnabled=false,Focusable=false});
     }
     if(focusShown)add(new MenuItem {Header=I18n.T("←／→ 移動焦點框"),IsEnabled=false});
     add(Command("清單中上一個資料夾",()=>JumpFolder(-1),"[",hasImages));
     add(Command("清單中下一個資料夾",()=>JumpFolder(1),"]",hasImages));
     bool pdfBrowsing=CurrentPdfDocument()!=null;
     add(Command(pdfBrowsing?"跳到 PDF 頁面…":EpubJump?"跳到頁面…":"跳到第幾張…",GotoPicture,"J",hasImages));
     add(Command(pdfBrowsing?"搜尋 PDF 原文":"按檔名找圖…",OpenSearch,"Ctrl+F",hasImages));
     if(pdfBrowsing)add(Command("按檔名找圖…",()=>{ClosePdfSearch(false);OpenFileSearch();},"",hasImages));
     if(OtherFilesTargets()!=null)add(Command("來源內其他檔案…",ShowSourceOtherFiles,"V"));
     menu.Items.Add(new Separator());
     add(Command(gridSide>1?"隨機一頁":"隨機一張",RandomJump,"R",hasImages));
     add(Command("返回隨機瀏覽位置",()=>BrowseHistory(false),"Shift+R",hasImages));
     add(Command("投影片播放／停止",ToggleSlideshow,"P",hasImages));
     break;
    case MangaMenu:
     var mangaItem=Command("雙頁無縫並排模式",ToggleMangaSpread,"Ctrl+M",hasImages);
     mangaItem.IsCheckable=true;mangaItem.IsChecked=mangaSpread&&gridSide==GridModes.PairSide;
     add(mangaItem);
     bool pair=hasImages&&gridSide==GridModes.PairSide;
     string pairHint=pair?"":I18n.T("限雙頁");
     var autoDirection=Command("自動（依書內方向）",AutoMangaDirection,pairHint,pair);
     autoDirection.IsCheckable=true;autoDirection.IsChecked=settings.MangaAutoDirection;
     add(autoDirection);
     var rtlItem=Command("右頁先（日式漫畫：右 → 左）",()=>SetMangaRtl(true),pairHint,pair);
     rtlItem.IsCheckable=true;rtlItem.IsChecked=!settings.MangaAutoDirection&&settings.MangaRtl;
     add(rtlItem);
     var ltrItem=Command("左頁先（歐美漫畫／畫冊：左 → 右）",()=>SetMangaRtl(false),pairHint,pair);
     ltrItem.IsCheckable=true;ltrItem.IsChecked=!settings.MangaAutoDirection&&!settings.MangaRtl;
     add(ltrItem);
     var soloWideItem=Command("橫圖自動獨佔整屏（雙頁跨頁圖）",ToggleMangaSoloWide,pairHint,pair&&!IsSample);
     soloWideItem.IsCheckable=true;soloWideItem.IsChecked=settings.MangaSoloWide;
     add(soloWideItem);
     bool canSlidePair=hasImages&&gridSide==GridModes.PairSide&&!IsSample&&files.Length>=2;
     add(Command("跨頁微調：向後偏移 1 頁",()=>SlideGridPair(1),"Ctrl+→",canSlidePair));
     add(Command("跨頁微調：向前偏移 1 頁",()=>SlideGridPair(-1),"Ctrl+←",canSlidePair));
     break;
    case OperationMenu:
     add(FileActionCommand(FileAction.Copy,FocusedPicture()));
     add(FileActionCommand(FileAction.Move,FocusedPicture()));
     add(FileActionCommand(FileAction.Delete,FocusedPicture()));
     add(CopyImageCommand(FocusedPicture()));
     add(Command("區域截圖／裁切…",BeginCropMode,"C",FocusedPicture()!=null));
     string pdfPath,pdfEntry;
     int pageIndex;
     if(!fileBusy&&!restoringWork&&!benchmarking&&TryGetCurrentPdfPage(out pdfPath,out pageIndex,out pdfEntry,false)) {
      menu.Items.Add(new Separator());
      add(Command("PDF 標註（塗鴉／文字／矩形／簽名圖）…",OpenPdfAnnotator,enabled:true));
      add(Command("複製 PDF 全文",CopyAllPdfText,enabled:true));
      add(Command("擷取 PDF 頁面另存…",ExtractPdfPagesDialog,enabled:true));
      AddPdfUnlockCommand(menu,pdfPath,pdfEntry);
     }
     AddExternalCommands(menu,FocusedPicture(),numbered:true);
     break;
    case 5:
     add(new MenuItem {Header=FilterSummary(),IsEnabled=false});
     add(Command("修改排序／篩選…",LibraryOptions,"Ctrl+L"));
     add(Command(catalogOptions.FilterPaused?"恢復篩選":"暫停篩選",ToggleFilter));
     if(CanChooseRawPairMode) {
      menu.Items.Add(new Separator());
      foreach(var mode in new[]{RawPairMode.Separate,RawPairMode.Jpeg,RawPairMode.Raw}) {
       var choice=Command(mode==RawPairMode.Separate?"RAW 與 JPEG 分開顯示":
        mode==RawPairMode.Jpeg?"同名配對，優先顯示 JPEG":"同名配對，優先顯示 RAW",
        ()=>SetRawPairMode(mode),enabled:!scanning&&!incomingBusy&&!arranging);
       choice.IsChecked=catalogOptions.Pairing==mode;
       add(choice);
      }
      add(new MenuItem {Header=I18n.T("勾選與檔案操作只套用到指定的檔案，不連動配對檔。"),IsEnabled=false});
     }
     break;
    case 6:
     var focus=Command("顯示焦點框",ToggleGridFocus,"單按 Shift",gridSide>1&&hasImages);
     focus.IsChecked=GridFocusActive;
     add(focus);
     add(PickCommand(FocusedPicture()));
     if(Ratable(FocusedPicture())) {
      add(StarsMenu(FocusedPicture(),false));
      add(BurstMenu());
     }
     var scope=CurrentPickScope();
     menu.Items.Add(new Separator());
     if(files.Length<catalogFiles.Length&&!catalogOptions.FilterPaused&&FilterHistory.HasCriteria(catalogOptions))
      add(Command("反選篩選結果",()=>InvertPicks(files),enabled:hasImages));
     add(Command("反選完整清單",()=>InvertPicks(catalogFiles),enabled:!inSubset&&catalogFiles.Length>0));
     menu.Items.Add(new Separator());
     add(InspectPicksCommand());
     add(Command("儲存挑片進度…",()=>SavePickSession(this),enabled:CanSavePickSession));
     add(AutoSavePickMenu());
     add(Command("開啟挑片進度…",OpenPickSession,enabled:!fileBusy&&!incomingBusy&&!restoringWork&&!cropActive));
     add(Command(ShowCandidatesLabel,()=>ShowPickedView(PickBrowseMode.Candidates),enabled:scope.Candidates>0,reportsBusy:true));
     add(Command(inSubset?ReturnToListLabel:ShowCurrentPicksLabel,ToggleQuickPickedView,inSubset?"Shift+B / Backspace":"Shift+B",inSubset||scope.Total>0,reportsBusy:true));
     add(Command(TrimCandidatesLabel,()=>TrimCandidates(),enabled:scope.Candidates>0,reportsBusy:true));
     break;
    case 8:
     add(Command("操作說明…",Help,"F1"));
     add(Command("開啟診斷紀錄檔…",()=> { if(!AppLog.OpenLogFile()) Notice(I18n.T("無法開啟診斷紀錄檔資料夾。")); }));
     menu.Items.Add(new Separator());
     add(Command("關於 閃視 BlinkView…",ShowAbout));
     break;
   }
  }

  static Key EventKey(KeyEventArgs e) {return e.Key==Key.System?e.SystemKey:e.Key;}
  static bool IsAlt(Key key) {return key==Key.LeftAlt||key==Key.RightAlt;}
  bool SuppressExternalDigitRepeat(KeyEventArgs e) {
   if(heldExternalDigit==Key.None||EventKey(e)!=heldExternalDigit)return false;
   if(!e.IsRepeat){heldExternalDigit=Key.None;return false;}
   e.Handled=true;return true;
  }
  bool HandleExternalMenuDigit(KeyEventArgs e) {
   if(!topMenus[OperationMenu].IsSubmenuOpen||Keyboard.Modifiers!=ModifierKeys.None)return false;
   Key key=EventKey(e);
   int number=key>=Key.D1&&key<=Key.D9?key-Key.D1:key>=Key.NumPad1&&key<=Key.NumPad9?key-Key.NumPad1:-1;
   if(number<0)return false;
   e.Handled=true;
   var item=externalNumberItems[number];
   if(!e.IsRepeat&&item!=null&&item.IsEnabled) {
    heldExternalDigit=key;
    item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,item));
   }
   return true;
  }
  bool HandleMenuKey(KeyEventArgs e) {
   if(HandleExternalMenuDigit(e))return true;
   Key key=EventKey(e);
   if(IsAlt(key)&&(Keyboard.Modifiers&~ModifierKeys.Alt)==ModifierKeys.None) {
    if(!e.IsRepeat)altPressed=true;
    e.Handled=true;
    return true;
   }
   altPressed=false;
   if(Keyboard.Modifiers==ModifierKeys.Alt) {
    int target=Array.IndexOf(menuKeys,key);
    if(target<0){if(menuActive)LeaveMenu(false);return true;}
    if(!e.IsRepeat){BeginMenu();OpenTopMenu(target);}
    e.Handled=true;
    return true;
   }
   if(!menuActive||compactMenu.IsSubmenuOpen)return false;
   var open=topMenus[menuIndex];
   switch(key) {
    case Key.Escape:
     if(open.IsSubmenuOpen){open.IsSubmenuOpen=false;FocusTopMenu();}
     else LeaveMenu(true);
     break;
    case Key.Left: case Key.Right:
     bool expanded=open.IsSubmenuOpen;
     open.IsSubmenuOpen=false;
     menuIndex=(menuIndex+(key==Key.Right?1:-1)+topMenus.Length)%topMenus.Length;
     if(expanded&&menuIndex!=PreferencesMenu)OpenTopMenu(menuIndex);else FocusTopMenu();
     break;
    case Key.Down: case Key.Enter:
     if(open.IsSubmenuOpen)return true;
     OpenTopMenu(menuIndex);
     break;
    case Key.V:
     if(menuIndex==2&&open.IsSubmenuOpen&&!e.IsRepeat) {
      LeaveMenu(true);
      if(!fileBusy&&!restoringWork&&!benchmarking)ShowSourceOtherFiles();
      e.Handled=true;return true;
     }
     return true;
    default: return true;
   }
   e.Handled=true;
   return true;
  }

  void BeginMenu() {
   if(menuActive)return;
   viewOptionsMenu.IsOpen=false;
   beforeMenu=mainMenu.IsKeyboardFocusWithin?surface:Keyboard.FocusedElement;
   menuActive=true;
   StopSequentialHold();StopRandomHold();StopSlideshow();
   UpdateMenuVisibility();
   if(fullScreen)top.UpdateLayout();
  }
  void FocusTopMenu() {
   if(mainMenu.Items.Contains(compactMenu)){compactMenu.Focus();compactMenu.IsSubmenuOpen=true;compactMenu.UpdateLayout();}
   topMenus[menuIndex].Focus();
  }
  void OpenPreferencesFromMenu() {
   if(menuActive)LeaveMenu(true);
   if(!fileBusy&&!restoringWork&&!benchmarking)Preferences();
  }
  void OpenTopMenu(int index) {
   if(index==PreferencesMenu){OpenPreferencesFromMenu();return;}
   for(int i=0;i<topMenus.Length;i++)if(i!=index)topMenus[i].IsSubmenuOpen=false;
   menuIndex=index;
   FocusTopMenu();
   var menu=topMenus[index];
   menu.IsSubmenuOpen=true;
   Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>{
    if(!menu.IsSubmenuOpen)return;
    var first=menu.Items.OfType<MenuItem>().FirstOrDefault(item=>item.IsEnabled);
    if(first!=null)first.Focus();
   }));
  }
  void LeaveMenu(bool restoreFocus) {
   menuActive=false;compactMenu.IsSubmenuOpen=false;
   for(int i=0;i<topMenus.Length;i++) {
    topMenus[i].IsSubmenuOpen=false;
   }
   UpdateMenuVisibility();
   if(restoreFocus&&(beforeMenu==null||Keyboard.Focus(beforeMenu)!=beforeMenu))surface.Focus();
   beforeMenu=null;
  }
  bool hoverMenuVisible;
  bool AnySubmenuOpen() {
   if(viewOptionsMenu.IsOpen||compactMenu.IsSubmenuOpen)return true;
   for(int i=0;i<topMenus.Length;i++) if(topMenus[i]!=null&&topMenus[i].IsSubmenuOpen) return true;
   return false;
  }
  void UpdateMenuVisibility() {
   Grid.SetRow(top,fullScreen?1:0);
   Panel.SetZIndex(top,40);
   top.VerticalAlignment=VerticalAlignment.Top;
   top.Visibility=!fullScreen||menuActive||hoverMenuVisible||viewOptionsMenu.IsOpen?Visibility.Visible:Visibility.Collapsed;
  }
 }
}
