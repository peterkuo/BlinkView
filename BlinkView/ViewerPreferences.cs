using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
namespace BlinkView {
 sealed partial class Viewer {
  static void PackageFolderControls(Window owner, Panel page, bool ffmpeg) {
   page.Children.Add(new TextBlock {Text=I18n.T("商店版使用獨立的外掛和 FFmpeg 資料夾。請只加入信任的檔案，確認後重新啟動。移除商店版時，這些檔案也會移除。"),
    TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,6)});
   var row=new WrapPanel {Margin=new Thickness(0,0,0,8),IsEnabled=!Settings.Temporary};
   page.Children.Add(row);
   Func<string,Button> add=text=>{
    var b=new Button {Content=new TextBlock {Text=text,TextWrapping=TextWrapping.Wrap},Margin=new Thickness(0,0,6,6),Padding=new Thickness(10,5,10,5)};
    row.Children.Add(b);return b;
   };
   var folder=add(ffmpeg?I18n.T("開啟 native\\ffmpeg 資料夾"):I18n.T("開啟外掛資料夾"));
   var approve=add(I18n.T("允許載入目前的檔案"));
   var revoke=add(I18n.T("停止載入額外檔案"));
   var status=new TextBlock {TextWrapping=TextWrapping.Wrap};
   page.Children.Add(status);
   folder.Click+=delegate {
    try {
     var dir=PackageExtras.Folder(ffmpeg);
     Directory.CreateDirectory(dir);
     System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dir){UseShellExecute=true});
    } catch(Exception e){ MessageBox.Show(owner,e.Message,I18n.T("無法開啟資料夾")); }
   };
   RoutedEventHandler update=async delegate(object source,RoutedEventArgs args) {
    bool grant=source==approve;
    try {
     if(grant && MessageBox.Show(owner,PackageExtras.Folder(ffmpeg)+"\n\n"+I18n.T("這些檔案能以你的權限執行程式。確認來源可信並允許載入？"),
        "BlinkView",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
     row.IsEnabled=false;
     bool result=await Task.Run(()=>{if(grant)return PackageExtras.Approve(ffmpeg);PackageExtras.Revoke(ffmpeg);return true;});
     status.Text=result?I18n.T("重新啟動 BlinkView 後生效。"):I18n.T("沒有找到可用的檔案。");
    } catch(Exception e) { status.Text=e.Message; }
    finally {row.IsEnabled=!Settings.Temporary;}
   };
   approve.Click+=update;
   revoke.Click+=update;
  }
  // Poll only while the helper is acquiring its startup mutex. Stopping can
  // wait for a process exit, so keep it off the dispatcher too.
  static async Task ToggleShortcutAsync(Button button,Func<bool> open,Func<bool> running,Action start,Action stop,Action refresh) {
   if(!button.IsEnabled || !open())return;
   button.IsEnabled=false;
   try {
    bool wasRunning=running();
    await Task.Run(wasRunning?stop:start);
    for(int i=0;open()&&running()==wasRunning&&i<6;i++)await Task.Delay(25<<i);
   } finally {if(open()){button.IsEnabled=true;refresh();}}
  }
  static readonly string[] InfoNames={"像素尺寸","檔案大小","拍攝日期","目錄／完整路徑","排序方式","篩選條件","本頁／掃描與匯入進度","預載狀態","快取用量","解碼方式","處理耗時","實際縮放演算法／暫退原因","放大偏好","拍攝參數（相機／鏡頭／焦段／光圈／快門／ISO）"};
  static Button EverythingWebsiteButton(Window owner) {
   const string home="https://www.voidtools.com/";
   var button=new Button {Name="EverythingWebsite",Content=I18n.T("前往 Everything 官網下載")+" ↗",ToolTip=home,
    Padding=new Thickness(12,6,12,6),Margin=new Thickness(0,0,8,6)};
   button.Click+=delegate {OpenExternalUrl(owner,home);};
   return button;
  }
  static void ShowEverythingRecommendation(Window owner) {
   ShowPreferenceNote(owner,I18n.T("作者推薦")+" · Everything",I18n.T("用 Everything 找圖，用 BlinkView 看圖。"),new[]{
    I18n.T("Everything 是我最喜歡的 Windows 軟體之一。它找檔案很快、介面簡潔，又很省資源。設計 BlinkView 時，很多地方都受到它的啟發。"),
    I18n.T("我習慣先用 Everything 找到圖片或資料夾，再用 BlinkView 開啟。兩套軟體搭配起來很順手，真心推薦你也試試看！")},EverythingWebsiteButton);
  }
  static string PdfRuntimeMessage() {
   return I18n.T("找不到 Microsoft Visual C++ x64 執行階段。PDF 簡繁轉換暫時顯示原文，其他功能仍可使用。安裝後請重新啟動閃視。");
  }
  static Button PdfRuntimeDownload(Window owner) {
   return RuntimeDownload(owner,"PdfRuntimeDownload");
  }
  static Button RuntimeDownload(Window owner,string name) {
   const string url="https://aka.ms/vc14/vc_redist.x64.exe";
   var button=new Button {Name=name,HorizontalAlignment=HorizontalAlignment.Left,
    Content=new TextBlock {Text=I18n.T("前往微軟官方下載")+" ↗",TextWrapping=TextWrapping.Wrap},
    Padding=new Thickness(10,5,10,5),Margin=new Thickness(0,0,8,6),ToolTip=url};
   button.Click+=delegate {OpenExternalUrl(owner,url);};
   return button;
  }
  static void ShowPreferenceNote(Window owner,string title,string heading,string[] paragraphs,Func<Window,Button> link=null,bool defer=false) {
   var note=new Window {Owner=owner,Title=title,FlowDirection=owner.FlowDirection,
    Background=owner.Background,Foreground=owner.Foreground,WindowStartupLocation=WindowStartupLocation.CenterOwner,
    Width=500,MaxWidth=SystemParameters.WorkArea.Width-32,SizeToContent=SizeToContent.Height,
    MaxHeight=SystemParameters.WorkArea.Height-40,ShowInTaskbar=false};
   var panel=new StackPanel {Margin=new Thickness(24,22,24,14)};
   note.Content=new ScrollViewer {Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
   panel.Children.Add(new TextBlock {Text=heading,
    FontSize=18,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap});
   foreach(string paragraph in paragraphs)
    panel.Children.Add(new TextBlock {Text=paragraph,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,14,0,0)});
   if(!defer)panel.Children.Add(new TextBlock {Text="— TaiOne · BlinkView",Margin=new Thickness(0,12,0,20),HorizontalAlignment=HorizontalAlignment.Right});
   var row=new WrapPanel {HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,defer?20:0,0,0)};
   if(link!=null) {
    var button=link(note);
    if(defer)button.Click+=delegate {note.Close();};
    row.Children.Add(button);
   }
   row.Children.Add(new Button {Content=defer?I18n.T("稍後再說"):I18n.T("關閉"),IsCancel=true,Padding=new Thickness(16,6,16,6),Margin=new Thickness(0,0,0,6)});
   panel.Children.Add(row);
   note.ShowDialog();
  }
  // The dialog owns the draft. Only the save path may update the INI snapshot.
  sealed class PhotoPresetEditor {
   readonly PhotoOption[] profiles={PhotoProfiles.Suggested,PhotoProfiles.Inspection,
    PhotoProfiles.Browsing,PhotoProfiles.SmallMemory};
   readonly ComboBox choices=new ComboBox {Name="PhotoPreset",MinWidth=260,Margin=new Thickness(0,0,8,6)};
   readonly Button restore=new Button {Name="RestorePhotoPreset",Padding=new Thickness(10,4,10,4),Margin=new Thickness(0,0,0,6)};
   readonly Dictionary<PhotoOption,CheckBox> boxes;
   readonly int opening;
   int previous;
   bool syncing;
   public bool WholeProfile {get;private set;}
   public PhotoPresetEditor(StackPanel page,int position,int saved,params CheckBox[] controls) {
    boxes=controls.ToDictionary(b=>(PhotoOption)Enum.Parse(typeof(PhotoOption),b.Name));
    opening=Read();
    previous=saved;
    var row=new WrapPanel();
    row.Children.Add(new TextBlock {Text=I18n.T("快速套用"),TextWrapping=TextWrapping.Wrap,
     VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,8,6)});
    System.Windows.Automation.AutomationProperties.SetLabeledBy(choices,(TextBlock)row.Children[0]);
    foreach(string name in new[]{I18n.T("建議設定"),I18n.T("攝影師挑片"),I18n.T("大量作品瀏覽"),I18n.T("低記憶體環境"),I18n.T("自訂")})
     choices.Items.Add(new ComboBoxItem {IsEnabled=choices.Items.Count<profiles.Length,Content=name});
    restore.Content=new TextBlock {Text=I18n.T("恢復上次設定"),TextWrapping=TextWrapping.Wrap,MaxWidth=220};
    row.Children.Add(choices);row.Children.Add(restore);
    page.Children.Insert(position,row);
    page.Children.Insert(position+1,new TextBlock {
     Text=I18n.T("只變更下方九項。套用後才生效，灰色選項會保留到符合條件時再啟用。"),
     TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,8)});
    choices.SelectionChanged+=delegate {
     int i=choices.SelectedIndex;
     if(!syncing&&i>=0&&i<profiles.Length)Apply((int)profiles[i]);
    };
    restore.Click+=delegate {Apply(previous);};
    foreach(var box in controls) {box.Checked+=Edited;box.Unchecked+=Edited;}
    Refresh();
   }
   int Read() {
    int mask=0;
    foreach(var entry in boxes)if(entry.Value.IsChecked==true)mask|=(int)entry.Key;
    return mask;
   }
   void Edited(object sender,RoutedEventArgs e) {
    if(syncing)return;
    if(previous<0)previous=opening;
    Refresh();
   }
   void Apply(int target) {
    int current=Read();
    if(target<0||target==current)return;
    previous=current;
    WholeProfile=true;
    syncing=true;
    try {
     foreach(var entry in boxes)entry.Value.IsChecked=(target&(int)entry.Key)!=0;
    } finally {syncing=false;}
    Refresh();
   }
   void Refresh() {
    int mask=Read(),i=Array.IndexOf(profiles,(PhotoOption)mask);
    syncing=true;
    try {choices.SelectedIndex=i<0?profiles.Length:i;}
    finally {syncing=false;}
    restore.IsEnabled=previous>=0&&previous!=mask;
   }
   public void RecordTemporary(Settings draft) {
    if(Settings.Temporary&&opening!=Read())draft.PreviousPhotoChoices=opening;
   }
  }
  void Preferences(int category=-1) {
   StopSlideshow();var dialog=new Window {Owner=this,Title=I18n.T("偏好設定"),FlowDirection=UiFlowDirection,Width=920,MinWidth=760,Height=660,MaxHeight=SystemParameters.WorkArea.Height-40,WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=Background,Foreground=Foreground};
   var layout=new Grid {Margin=new Thickness(18)};layout.ColumnDefinitions.Add(new ColumnDefinition {Width=new GridLength(235)});layout.ColumnDefinitions.Add(new ColumnDefinition());layout.RowDefinitions.Add(new RowDefinition());layout.RowDefinitions.Add(new RowDefinition {Height=GridLength.Auto});dialog.Content=layout;
   var categoryIds=new[]{7,6,1,4,9,2,8,0,3,5};
   var catItemStyle=new Style(typeof(ListBoxItem)); catItemStyle.Setters.Add(new Setter(Control.PaddingProperty,new Thickness(10,7,10,7))); catItemStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty,HorizontalAlignment.Stretch));
   var catTextFactory=new FrameworkElementFactory(typeof(TextBlock));
   catTextFactory.SetValue(TextBlock.TextWrappingProperty,TextWrapping.Wrap);
   catTextFactory.SetBinding(TextBlock.TextProperty,new System.Windows.Data.Binding("."));
   var categories=new ListBox {ItemsSource=new[]{"一般常用","圖片格式與來源","瀏覽與多圖","檔案整理與外部程式","外掛","資訊顯示","系統整合與捷徑","進階：畫質與縮放","效能與資源","進階：診斷與 Log"}.Select(I18n.T).ToArray(),ItemContainerStyle=catItemStyle,ItemTemplate=new DataTemplate {VisualTree=catTextFactory},Margin=new Thickness(0,0,18,0)};
   ScrollViewer.SetHorizontalScrollBarVisibility(categories,ScrollBarVisibility.Disabled);
   layout.Children.Add(categories);
   var holder=new Grid();Grid.SetColumn(holder,1);layout.Children.Add(holder);
   var pages=Enumerable.Range(0,categoryIds.Length).Select(i=>new StackPanel {Margin=new Thickness(2,0,6,0)}).ToArray();
   var views=new UIElement[pages.Length];
   for(int i=0;i<pages.Length;i++) {
    if(i==5) {
     var dock=new DockPanel {Margin=new Thickness(0),Visibility=Visibility.Collapsed};
     views[i]=dock; holder.Children.Add(dock);
    } else {
     var s=new ScrollViewer {Content=pages[i],VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Visibility=Visibility.Collapsed};
     views[i]=s; holder.Children.Add(s);
    }
   }
   Action<Panel,string> label=(panel,text)=>panel.Children.Add(new TextBlock {Text=I18n.T(text),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,panel.Children.Count==0?0:10,0,6)});
   Func<Panel,string,bool,CheckBox> checkbox=(panel,text,on)=>{var c=new CheckBox {Content=new TextBlock {Text=I18n.T(text),TextWrapping=TextWrapping.Wrap},IsChecked=on,Foreground=Foreground,Margin=new Thickness(0,5,0,9)};panel.Children.Add(c);return c;};
   var disabledPlugins=OptionalPlugins.ReadDisabled();
   var pluginBoxes=new Dictionary<string,CheckBox>();
   var targetEditors=new Dictionary<string,Func<string>>();
   Func<string> readTranslationTargets=null;
   ComboBox fontPreference=null;
   ComboBox pdfTextRule=null;
   CheckBox pdfTextEnabled=null;
   var plugins=new[]{
    new {Id=OptionalPlugins.Colors,Name="PDF 閱讀配色",
     Description=I18n.T("在 PDF 套用預設配色，或自選文字色與背景色並命名儲存。"),
     SettingsText=I18n.T("在「顯示選項 → PDF 閱讀配色」切換配色、開啟選色器或輸入 RGB 色碼，並選擇套用範圍。")},
    new {Id=OptionalPlugins.Text,Name="PDF 文字處理",
     Description=I18n.T("在文字型 PDF 使用 OpenCC 簡繁轉換、日文新字體或歐洲葡語新拼法。"),
     SettingsText=I18n.T("顯示選項")+" → "+I18n.T("PDF 文字處理")},
    new {Id=OptionalPlugins.Fonts,Name="PDF 閱讀字體",
     Description=I18n.T("開啟含可辨識文字的 PDF 後，可替換支援的文字字體。選擇後會重新繪製目前 PDF。"),
     SettingsText=I18n.T("在「顯示選項 → PDF 閱讀字體」選擇原始字體、預設字體或 Windows 系統字體。")},
    new {Id=OptionalPlugins.Google,Name="Google 翻譯",
     Description=I18n.T("在 PDF 頁面拖選文字後按右鍵，可開啟 Google 翻譯網頁。"),
     SettingsText=I18n.T("目標語言依下列順序出現在右鍵選單。Google 會自動偵測來源語言。")},
    new {Id=OptionalPlugins.Photo,Name="相片資訊",
     Description=I18n.T("在 I 展開相片資訊，可固定基準並比較拍攝設定。"),
     SettingsText="I → "+I18n.T("相片資訊")},
    new {Id=OptionalPlugins.Details,Name="細節檢視",
     Description=I18n.T("單張看圖時可增強明暗、色差或銳利度，再另存副本。"),
     SettingsText=I18n.T("顯示選項")+" → "+I18n.T("細節檢視")}
   }.Concat(PluginCatalog.Packages.Where(p=>!PluginCatalog.Official(p.id)).Select(p=>new {
    Id=p.id,Name=p.name,Description=p.description??"",SettingsText=String.Join(" · ",p.entries.Select(PluginLocation).Distinct())
   })).ToArray();
   var installedPlugins=new HashSet<string>(plugins.Where(plugin=>OptionalPlugins.Installed(plugin.Id)).Select(plugin=>plugin.Id));
   string textSettingsOwner=PreferenceOwner("text",OptionalPlugins.Text);
   string fontSettingsOwner=PreferenceOwner("font",OptionalPlugins.Fonts);
   var pluginPage=pages[9];
   if(PackagePaths.IsPackaged)PackageFolderControls(dialog,pluginPage,false);
   else if(installedPlugins.Count<plugins.Length)
    label(pluginPage,"將外掛 ZIP 解壓到 BlinkView.exe 所在資料夾，再重新啟動 BlinkView。");
   if(installedPlugins.Count>0)
    label(pluginPage,Settings.Temporary?"暫時模式下無法儲存外掛開關。":"外掛開關會在重新啟動 BlinkView 後生效。");
   foreach(var plugin in plugins) {
    bool installed=installedPlugins.Contains(plugin.Id);
    var details=new StackPanel();
    var box=checkbox(details,plugin.Name,installed&&!disabledPlugins.Contains(plugin.Id));
    box.FontWeight=FontWeights.SemiBold;
    box.Margin=new Thickness(0,0,0,6);
    box.IsEnabled=installed&&!Settings.Temporary;
    if(installed)pluginBoxes.Add(plugin.Id,box);
    else details.Children.Add(new TextBlock {Text=I18n.T("未安裝"),Margin=new Thickness(0,0,0,6)});
    details.Children.Add(new TextBlock {Text=plugin.Description,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,6)});
    details.Children.Add(new TextBlock {Text=plugin.SettingsText,TextWrapping=TextWrapping.Wrap});
    if(plugin.Id==OptionalPlugins.Text&&installed&&OptionalPlugins.Enabled(plugin.Id)) {
     var status=new StackPanel {Name="PdfRuntimeStatus"};
     details.Children.Add(status);
     status.IsVisibleChanged+=async delegate {
      if(!status.IsVisible||status.Children.Count!=0)return;
      try {
       bool missing=await Task.Run(()=>PdfTextPlugin.MissingChineseRuntime());
       if(!missing||!status.IsVisible||status.Children.Count!=0)return;
       status.Children.Add(new TextBlock {Text=PdfRuntimeMessage(),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,6)});
       status.Children.Add(PdfRuntimeDownload(dialog));
      } catch(Exception ex) {AppLog.Write("Preferences","Could not check PDF runtime",ex);}
     };
    }
    var package=PluginCatalog.Find(plugin.Id);
    if(package!=null)foreach(var entry in package.entries.Where(e=>e.kind=="selection"&&!PluginCatalog.Primary(e))) {
     details.Children.Add(new TextBlock {Text=entry.Title});
     targetEditors.Add(entry.Identity,AddTargetEditor(details,ProviderTargets(entry)));
    }
    if(plugin.Id==OptionalPlugins.Google&&installed) readTranslationTargets=AddTranslationPreferences(details);
    if(plugin.Id==fontSettingsOwner&&PdfFontPlugin.Available) {
     var fonts=new ComboBox {Margin=new Thickness(0,6,0,0)};
     for(int i=0;i<PdfReadingFontNames.Length;i++)
      fonts.Items.Add(new ComboBoxItem {Content=I18n.T(PdfReadingFontNames[i]),Tag=i,IsEnabled=PdfTraditional.IsReadingFontAvailable(i)});
     fonts.SelectedIndex=settings.PdfReadingFont;
     if(settings.PdfReadingFamily.Length>0) {
      var saved=new ComboBoxItem {Content=settings.PdfReadingFamily,Tag=settings.PdfReadingFamily};
      fonts.Items.Add(saved);fonts.SelectedItem=saved;
     }
     bool listed=false;
     fonts.DropDownOpened+=delegate {
      if(listed)return;
      listed=true;
      foreach(string family in PdfFontPlugin.Families())
       if(!String.Equals(family,settings.PdfReadingFamily,StringComparison.OrdinalIgnoreCase))
        fonts.Items.Add(new ComboBoxItem {Content=family,Tag=family});
     };
     details.Children.Add(fonts);fontPreference=fonts;
    }
    if(plugin.Id==textSettingsOwner&&PdfTextPlugin.Available) {
     var textSettings=new StackPanel {Margin=new Thickness(0,6,0,0)};
     label(textSettings,"預設文字轉換規則");
     var rules=new ComboBox {Margin=new Thickness(0,0,0,5)};
     foreach(var rule in PdfTextPlugin.Rules) {
      var item=new ComboBoxItem {Content=PdfTextRuleLabel(rule),Tag=rule,
       IsEnabled=rule==PdfTextRule.Original||PdfTextPlugin.Get(rule)!=null};
      rules.Items.Add(item);
      if(rule==settings.PdfTextDefaultRule) rules.SelectedItem=item;
     }
     textSettings.Children.Add(rules);
     var example=new TextBlock {TextWrapping=TextWrapping.Wrap};
     textSettings.Children.Add(example);
     var enabled=checkbox(textSettings,"預設啟用文字轉換",settings.PdfTraditionalEnabled);
     Action refreshExample=()=>{
      var selected=rules.SelectedItem as ComboBoxItem;
      var rule=selected!=null?(PdfTextRule)selected.Tag:PdfTextRule.Original;
      string sample=PdfTextRuleExample(rule);
      example.Text=sample.Length==0?String.Empty:I18n.F("範例：{0}",sample);
      example.Visibility=sample.Length==0?Visibility.Collapsed:Visibility.Visible;
      enabled.IsEnabled=rule!=PdfTextRule.Original&&PdfTextPlugin.Get(rule)!=null;
     };
     rules.SelectionChanged+=delegate {refreshExample();};
     refreshExample();
     pdfTextRule=rules;pdfTextEnabled=enabled;
     details.Children.Add(textSettings);
    }
    pluginPage.Children.Add(new Border {Child=details,BorderBrush=SystemColors.ControlDarkBrush,
        BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(4),Padding=new Thickness(12),Margin=new Thickness(0,6,0,8)});
   }
   // 一般常用 (pages[7]) — everyday settings in plain language
   label(pages[7],"介面語言（lang\\*.json，套用後生效）");
   var langOptions=I18n.AvailableLanguages();
   int langIdx=Array.FindIndex(langOptions,o=>o.Code.Equals(settings.Language??"auto",StringComparison.OrdinalIgnoreCase));
   var langBox=new ComboBox {ItemsSource=langOptions,SelectedIndex=langIdx>=0?langIdx:0,Margin=new Thickness(0,0,0,10)};pages[7].Children.Add(langBox);
   label(pages[7],"起始位置（資料夾、封存檔、PDF 及最近開啟）");
   var startMode=new ComboBox {ItemsSource=new[]{I18n.T("一律從排序後的第一張開始"),I18n.T("回到上次觀看圖片")},SelectedIndex=settings.RememberFolder?1:0,Margin=new Thickness(0,0,0,10)};pages[7].Children.Add(startMode);
   label(pages[7],"單張模式滑鼠滾輪動作");
   var wheelMode=new ComboBox {ItemsSource=new[]{I18n.T("切換上一張／下一張（Ctrl + 滾輪縮放）"),I18n.T("直接縮放圖片（Ctrl + 滾輪切換上下張）")},SelectedIndex=settings.WheelZoom?1:0,Margin=new Thickness(0,0,0,10)};pages[7].Children.Add(wheelMode);
   var startFullscreen=checkbox(pages[7],"啟動時進入全螢幕（關閉程式時亦會自動記住視窗／全螢幕狀態）",settings.StartFullscreen);
   var idleHide=checkbox(pages[7],"全螢幕閒置時自動隱藏閱讀控制",settings.FullscreenAutoHide);
   label(pages[7],"閒置秒數（一般視窗隱藏空勾選框，全螢幕依上方設定）");
   var idleSeconds=new ComboBox {ItemsSource=new[]{2,3,5},SelectedItem=settings.FullscreenIdleSeconds,
    Margin=new Thickness(0,0,0,10)};
   pages[7].Children.Add(idleSeconds);
   label(pages[7],"開啟時使用連續捲動");
   var imageBooks=checkbox(pages[7],"圖片書籍（含多頁 TIFF、純圖 PDF）",settings.OpenImageBooksContinuous);
   imageBooks.ToolTip="CBZ · CBR · CB7 · CBT · CBC · EPUB · KEPUB · MOBI · AZW3 · TIFF · PDF";
   var otherPdfs=checkbox(pages[7],"其他多頁 PDF",settings.OpenOtherPdfsContinuous);
   var singleImageRecursive=checkbox(pages[7],"單獨開圖時，掃描所在目錄下的子資料夾與壓縮檔",settings.SingleImageIncludeSubfolders);
   var recursive=checkbox(pages[7],"開啟資料夾時，掃描子資料夾與壓縮檔",settings.IncludeSubfolders);
   var saveRotation=checkbox(pages[7],"按 T 旋轉時將方向無損存回原檔（JPEG／HEIC／PNG／WebP／BMP）",settings.SaveJpegRotation);
   var preloadCloud=checkbox(pages[7],"停留時預先下載瀏覽方向的下一張雲端照片（每次最多一張）",settings.PreloadNextCloudPhoto);
   var escapeCloses=checkbox(pages[7],"視窗模式下按 Esc 關閉程式（全螢幕時先退出全螢幕）",settings.EscapeClosesViewer);
   var leftHoldZoom=checkbox(pages[7],"適合視窗時按住左鍵暫時放大 100%（Ctrl／Alt + 左鍵拖出檔案）",settings.LeftHoldZoom);
   var autoLongImage=checkbox(pages[7],"單張長圖自動貼齊寬度並垂直捲動（高寬比 ≥ 2.5）",settings.AutoLongImageScroll);
   label(pages[7],"提示：D 或 Delete 鍵皆可刪除圖片（無回收桶的網路磁碟會先確認再永久刪除）；滑鼠移到畫面左右或底部邊緣會浮出常用操作鈕。");
   label(pages[0],"放大方式（套用後生效）");var scale=new ComboBox {ItemsSource=ScaleNames.Select(I18n.T).ToArray(),SelectedIndex=settings.ScalingMode};pages[0].Children.Add(scale);
   var flow=checkbox(pages[0],"流暢優先：操作中暫緩增強",settings.FlowFirst);
   var strengthLabel=new TextBlock();pages[0].Children.Add(strengthLabel);var strength=new Slider {Minimum=0,Maximum=100,Value=settings.FastStrength,TickFrequency=5,IsSnapToTickEnabled=true,Margin=new Thickness(0,10,0,15)};pages[0].Children.Add(strength);
   Action updateStrength=delegate {strengthLabel.Text=I18n.T("NIS 銳化強度：")+(int)strength.Value+"%";strength.IsEnabled=scale.SelectedIndex==2;};strength.ValueChanged+=delegate {updateStrength();};scale.SelectionChanged+=delegate {updateStrength();};updateStrength();
   label(pages[0],"雙線性較柔和；WPF 高品質使用 Fant，不是獨立雙三次。NIS 以 GPU 做縮放與銳化；最近鄰保留像素方塊。\n\nGPU 解碼與縮放是不同功能。NIS 尚未完成時，先顯示一般圖片，不等待增強。AI 功能不包含在本軟體。");
   label(pages[0],"一般 PDF 的 100% 頁寬（px）");
   var pdfAutoWidth=checkbox(pages[0],"自動",settings.PdfPageRenderWidth==0);
   var pdfWidth=new TextBox {Text=(settings.PdfPageRenderWidth==0?PdfSource.DefaultTextPageWidth:settings.PdfPageRenderWidth).ToString(),
    Width=108,HorizontalAlignment=HorizontalAlignment.Left,IsEnabled=pdfAutoWidth.IsChecked!=true};
   pages[0].Children.Add(pdfWidth);
   pdfAutoWidth.Click+=delegate {pdfWidth.IsEnabled=pdfAutoWidth.IsChecked!=true;};
   label(pages[0],"文字頁依閱讀倍率準備目前頁與預載頁。記憶體有限時優先畫出可見區域。純圖片漫畫使用原圖尺寸。");
   label(pages[1],"X 循環的多圖模式（單張永遠保留）");var modes=new Dictionary<int,CheckBox>();foreach(int side in new[]{GridModes.PairSide,2,3,4,5,6}) modes[side]=checkbox(pages[1],GridModes.Label(side),(settings.GridModes&(1<<side))!=0);
   label(pages[1],"投影片（P 播放／停止）");
   label(pages[1],"本頁完成呈現後的停留秒數（0.1–3600）");var slideSeconds=new TextBox {Text=(settings.SlideMilliseconds/1000.0).ToString("0.###",System.Globalization.CultureInfo.InvariantCulture)};pages[1].Children.Add(slideSeconds);
   var slideMode=new ComboBox {ItemsSource=new[]{I18n.T("順序播放"),I18n.T("隨機播放")},SelectedIndex=settings.SlideRandom?1:0};pages[1].Children.Add(slideMode);
   var slideLoop=checkbox(pages[1],"播放完畢後循環（取消勾選則停止）",settings.SlideLoop);
   label(pages[1],"多圖以整頁為單位；隨機沿用下方R模式，每輪將候選頁打亂。手動換頁、回到視窗或關閉對話框後重新計時；設定會記住，但啟動不自動播放。");
   label(pages[1],"R 的隨機方式");var randomMode=new ComboBox {ItemsSource=new[]{I18n.T("隨機起點後依序瀏覽"),I18n.T("從目前清單隨機抽一整頁，可跨資料夾")},SelectedIndex=settings.RandomWholePage?1:0};pages[1].Children.Add(randomMode);
   label(pages[1],"隨機起點：後續依序顯示，遵守目錄分頁設定。\n整頁抽樣：只從目前列表抽選，不額外掃描目錄；頁內不重複，抽中後依目前排序排列；R 換一組、Shift+R 返回。左右鍵從抽樣第一張回到連續分頁。抽樣不受目錄分頁限制。");
   var separate=checkbox(pages[1],"不同資料夾另起一頁（尾頁不足留空）",settings.SeparateFolders);
   label(pages[1],"適用於左右連續翻頁及 R 的連續模式；整頁抽樣不適用。\n只有排序／篩選中勾選「按目錄分組」時，目錄分頁才生效。\n取消目前張數不立即切換；雙擊仍可返回原多圖頁。全部取消則 X 只切回單張。");
   label(pages[1],catalogOptions.GroupDirectories?"目錄分頁：按上述設定生效。":"目錄分頁目前不生效：尚未啟用「按目錄分組」，偏好仍會保留。");
   label(pages[2],"預設主列：檔名   縮放比例   目前位置／總張數\n額外資訊依類別另起一行；處理方式放最後。\n多圖預設不顯示每格檔名；Tab 依序切換簡潔、詳細、亮眼、隱藏。單張維持一般、亮眼、隱藏，兩種模式各自保留狀態。");
   var info=new CheckBox[InfoNames.Length];
   label(pages[2],"圖片資料");
   foreach(int idx in new[]{0,1,2,13}) info[idx]=checkbox(pages[2],InfoNames[idx],(settings.InfoFields&(1<<idx))!=0);
   label(pages[2],"來源與排列");
   foreach(int idx in new[]{3,4,5}) info[idx]=checkbox(pages[2],InfoNames[idx],(settings.InfoFields&(1<<idx))!=0);
   label(pages[2],"載入與快取");
   foreach(int idx in new[]{6,7,8}) info[idx]=checkbox(pages[2],InfoNames[idx],(settings.InfoFields&(1<<idx))!=0);
   label(pages[2],"處理與效能");
   foreach(int idx in new[]{9,10,11,12}) info[idx]=checkbox(pages[2],InfoNames[idx],(settings.InfoFields&(1<<idx))!=0);
   label(pages[3],"資源使用策略");
   int[] resourceModes={ResourcePolicy.Economy,ResourcePolicy.Balanced,ResourcePolicy.Performance};
   var resources=new ComboBox {ItemsSource=resourceModes.Select(ResourceModeName).ToArray(),SelectedIndex=Array.IndexOf(resourceModes,settings.ResourceMode)};
   pages[3].Children.Add(resources);
   var strategyHint=new TextBlock {TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,6)};
   pages[3].Children.Add(strategyHint);
   Action describeStrategy=delegate {
    strategyHint.Text=resources.SelectedIndex==0?I18n.T("優先準備下一屏，儘早釋放讀過的畫面。"):
     resources.SelectedIndex==2?I18n.T("多預載並保留近期畫面，適合常回翻或放大。"):
     I18n.T("依閱讀速度與回翻習慣調整，兼顧流暢度與記憶體。");
   };
   resources.SelectionChanged+=delegate {describeStrategy();};describeStrategy();
   var stopPreload=checkbox(pages[3],"停用背景預載，僅載入目前畫面",settings.DisableBackgroundPreload);
   var legacyLimits=settings.LegacyWindow||settings.PdfPreloadScreens>=0?
    checkbox(pages[3],"沿用舊版預載限制（取消勾選恢復自動）",true):null;
   label(pages[3],"每個視窗的圖片快取上限");
   var cap=new ComboBox {ItemsSource=new[]{I18n.T("自動"),I18n.T("自訂上限")},SelectedIndex=settings.CacheMiB>0?1:0};
   pages[3].Children.Add(cap);
   var sizePanel=new StackPanel {Orientation=Orientation.Horizontal,Margin=new Thickness(0,6,0,0)};
   var memory=new TextBox {Text=((settings.CacheMiB>0?settings.CacheMiB:4096)/1024m).ToString("0.##########"),Width=108};
   sizePanel.Children.Add(memory);
   sizePanel.Children.Add(new TextBlock {Text="GiB",Margin=new Thickness(8,0,0,0),VerticalAlignment=VerticalAlignment.Center});
   pages[3].Children.Add(sizePanel);
   Action showSize=()=>sizePanel.Visibility=cap.SelectedIndex==1?Visibility.Visible:Visibility.Collapsed;
   cap.SelectionChanged+=delegate {showSize();};showSize();
   label(pages[3],"記憶體吃緊時會自動縮減。解碼和繪製另占記憶體。");
   label(pages[3],"多圖繪製");
   var gridDrawing=new ComboBox {ItemsSource=new[]{I18n.T("自動"),I18n.T("優先 GPU 加速"),I18n.T("相容模式（WPF）")},SelectedIndex=settings.GridDrawing};
   pages[3].Children.Add(gridDrawing);
   var keepTextures=checkbox(pages[3],"用閒置顯示記憶體保留近期多圖頁",settings.KeepGridTextures);
   Action showHistory=()=>keepTextures.Visibility=gridDrawing.SelectedIndex==1&&resources.SelectedIndex>0?Visibility.Visible:Visibility.Collapsed;
   gridDrawing.SelectionChanged+=delegate {showHistory();};resources.SelectionChanged+=delegate {showHistory();};showHistory();
   label(pages[3],"多圖繪製不影響解碼。畫面異常時可改用相容模式。");
   pages[3].Children.Add(new TextBlock {Text=I18n.T("實驗性功能"),FontWeight=FontWeights.SemiBold,
    FontSize=16,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,14,0,6)});
   int presetPosition=pages[3].Children.Count;
   Action<CheckBox,string> explainExperiment=(box,hint)=>{
    System.Windows.Automation.AutomationProperties.SetHelpText(box,hint);
    double indent=box.Margin.Left;
    box.Margin=new Thickness(indent,6,0,3);
    pages[3].Children.Add(new TextBlock {Text=hint,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(indent+18,0,0,6)});
   };
   var autoTrim=checkbox(pages[3],"圖片書籍自動裁白邊和黑邊",settings.ComicAutoTrim);
   autoTrim.Name="ComicAutoTrim";
   explainExperiment(autoTrim,I18n.T("適合視窗或頁寬時放大內容，可能裁到淡色細節。按 1 看原圖。"));
   var singleGpuDisplay=checkbox(pages[3],"單張 JPEG 直接在 GPU 顯示",settings.SingleGpuDisplay);
   singleGpuDisplay.Name="SingleGpuDisplay";
   explainExperiment(singleGpuDisplay,I18n.T("使用相容的 NVIDIA 顯卡連看大張 JPEG，可減少像素搬移，但會多用顯存。需開啟 GPU 解碼。"));
   var jpegScaled=checkbox(pages[3],"適窗時用 CPU 直接解碼縮小的 JPEG",settings.JpegScaledDecode);
   jpegScaled.Name="JpegScaledDecode";
   explainExperiment(jpegScaled,I18n.T("用 CPU 看高解析度照片時可縮短等待，部分照片可能偏色。仍優先使用 GPU。"));
   var jpegLimited=checkbox(pages[3],"只限漸進式 4:4:4 JPEG 的 1/4 解碼",settings.JpegScaleLimited);
   jpegLimited.Name="JpegScaleLimited";jpegLimited.Margin=new Thickness(18,3,0,8);
   explainExperiment(jpegLimited,I18n.T("重視色彩時建議勾選。符合條件的照片較少，取消限制可能更慢或有色差。"));
   var extraGpu=checkbox(pages[3],"連翻時增加 GPU 並行解碼",settings.GpuExtraParallel);
   extraGpu.Name="GpuExtraParallel";
   explainExperiment(extraGpu,I18n.T("同方向快翻且顯存充裕時可多預載。需開啟效能模式、GPU 解碼和背景預載，突然回翻可能要等。"));
   var useFlashRaw=checkbox(pages[3],"使用 FlashRaw 加速 RAW 顯影（GPU／AVX2，失敗自動回退 LibRaw）",settings.UseFlashRaw);
   useFlashRaw.Name="UseFlashRaw";
   explainExperiment(useFlashRaw,I18n.T("透過 Vulkan／DX12 GPU 與 AVX2 加速多廠牌 RAW 與富士 X-Trans 顯影。不支援或失敗時自動回退原有 LibRaw 路徑。"));
   var hugeRegions=checkbox(pages[3],"超過 2.56 億像素時只讀取可見區域的原圖",settings.HugePhotoRegions);
   hugeRegions.Name="HugePhotoRegions";
   explainExperiment(hugeRegions,I18n.T("檢查超大圖局部時可節省記憶體。僅限支援的單張圖片在 100% 顯示，平移可能要等。"));
   var regionFirst=checkbox(pages[3],"其他大圖優先讀取可見區域的原圖",settings.PhotoRegionFirst);
   regionFirst.Name="PhotoRegionFirst";
   explainExperiment(regionFirst,I18n.T("記憶體少、偶爾按 1 看細節時適用。會略過整張原圖預載，常放大或平移可能更慢。"));
   label(pages[3],"以下三項需要開啟背景預載，並使用平衡或效能模式。");
   var jpegHistory=checkbox(pages[3],"回看 JPEG 時先顯示記憶體中的壓縮預覽",settings.JpegHistory);
   jpegHistory.Name="JpegHistory";
   explainExperiment(jpegHistory,I18n.T("跨段回看大量本機 JPEG 時，可先看到較模糊的圖。壓縮會用到 CPU，也可能延後清晰畫面。"));
   var prepareOriginal=checkbox(pages[3],"停留或來回比較照片時預載原圖",settings.PreparePhotoOriginal);
   prepareOriginal.Name="PreparePhotoOriginal";
   explainExperiment(prepareOriginal,I18n.T("常按 1 檢查對焦時可少等，但會多用記憶體。僅限效能模式。"));
   var gridComparison=checkbox(pages[3],"多圖挑片時預載下一張可能檢查的照片",settings.GridComparisonPreload);
   gridComparison.Name="GridComparisonPreload";
   explainExperiment(gridComparison,I18n.T("在 4、9、16、25 或 36 格適窗檢視依序開單張時，多準備一張預覽。只翻整頁不會觸發，猜錯會多用記憶體。"));
   var photoPresets=new PhotoPresetEditor(pages[3],presetPosition,settings.PreviousPhotoChoices,
    singleGpuDisplay,jpegScaled,jpegLimited,extraGpu,hugeRegions,regionFirst,jpegHistory,prepareOriginal,gridComparison);
   var legacyHint=new TextBlock {Text=I18n.T("請先取消舊版預載限制。"),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(18,0,0,6)};
   pages[3].Children.Add(legacyHint);
   // Keep each saved choice when the current policy temporarily blocks it.
   RoutedEventHandler syncExperiments=delegate {
    bool preload=stopPreload.IsChecked!=true&&resources.SelectedIndex>0;
    bool limited=settings.LegacyWindow&&legacyLimits!=null&&legacyLimits.IsChecked==true;
    jpegLimited.IsEnabled=jpegScaled.IsChecked==true;
    extraGpu.IsEnabled=settings.UseGpuJpeg&&preload&&resourceModes[resources.SelectedIndex]==ResourcePolicy.Performance;
    jpegHistory.IsEnabled=preload;
    prepareOriginal.IsEnabled=preload&&resourceModes[resources.SelectedIndex]==ResourcePolicy.Performance;
    gridComparison.IsEnabled=preload&&!limited;
    legacyHint.Visibility=limited?Visibility.Visible:Visibility.Collapsed;
   };
   resources.SelectionChanged+=delegate {syncExperiments(null,null);};
   stopPreload.Checked+=syncExperiments;stopPreload.Unchecked+=syncExperiments;
   jpegScaled.Checked+=syncExperiments;jpegScaled.Unchecked+=syncExperiments;
   if(legacyLimits!=null){legacyLimits.Checked+=syncExperiments;legacyLimits.Unchecked+=syncExperiments;}
   syncExperiments(null,null);
   var readOnly=checkbox(pages[4],"唯讀檢閱：禁止旋轉寫回、改名、移動、刪除與復原／重做",settings.ReadOnlyReview);
   label(pages[4],"外部圖片處理程式");var editor=ExternalEditorsField(pages[4]);
   label(pages[4],"舊標記移轉（可將舊清單與本集重合的圖片加入勾選）");var marks=MarkListField(pages[4],settings.MarkListPath);
   
   label(pages[4],"F2 重新命名後更新列表");var renameMode=new ComboBox {ItemsSource=new[]{I18n.T("保留目前列表，F5 才重排／重篩"),I18n.T("立即依排序與篩選更新")},SelectedIndex=settings.RenameRefresh?1:0};pages[4].Children.Add(renameMode);
   label(pages[4],"S 複製目的地");var copy=FolderField(pages[4],settings.CopyFolder);label(pages[4],"F 移動目的地");var move=FolderField(pages[4],settings.MoveFolder);
   var legacy=new Button {Content=I18n.T("從舊標記清單帶入本集勾選"),Margin=new Thickness(0,6,0,12)};
   pages[4].Children.Add(legacy);
   legacy.Visibility=String.IsNullOrWhiteSpace(settings.MarkListPath)?Visibility.Collapsed:Visibility.Visible;
   legacy.IsEnabled=files.Length>0;
   legacy.ToolTip=I18n.T("使用已儲存的舊標記清單。若更換清單，請先儲存偏好。");
   legacy.Click+=delegate {dialog.Close();LoadLegacyPicks();};
   var archivePasswords=new Button {Content=I18n.T("檔案密碼管理…"),Padding=new Thickness(10,6,10,6),Margin=new Thickness(0,0,0,12)};pages[6].Children.Add(archivePasswords);archivePasswords.Click+=delegate{ArchivePasswordSettings();};
   label(pages[6],"開啟、拖放或貼上單張圖檔時，可瀏覽同資料夾的相鄰圖片。\n掃描的圖片副檔名（一般格式）");
   var currentScan=settings.ScanExtensions();
   var formats=new Dictionary<string,CheckBox>(StringComparer.OrdinalIgnoreCase);
   var commonPanel=new WrapPanel {Margin=new Thickness(0,2,0,8)}; pages[6].Children.Add(commonPanel);
   foreach(string ext in new[]{".jpg",".jpeg",".jfif",".jpe",".png",".heic",".heif",".hif",".avif",".webp",".bmp",".tif",".tiff",".gif"}) {
    var cb=new CheckBox {Content=ext.Substring(1).ToUpperInvariant(),IsChecked=currentScan.Contains(ext),Foreground=Foreground,Margin=new Thickness(0,0,8,8),Width=76};
    commonPanel.Children.Add(cb); formats[ext]=cb;
   }
   label(pages[6],"掃描的圖片副檔名（相機 RAW 內嵌預覽）");
   var rawPanel=new WrapPanel {Margin=new Thickness(0,2,0,8)}; pages[6].Children.Add(rawPanel);
   foreach(string ext in new[]{".dng",".cr3",".cr2",".nef",".arw",".raf",".orf",".rw2"}) {
    var cb=new CheckBox {Content=ext.Substring(1).ToUpperInvariant(),IsChecked=currentScan.Contains(ext),Foreground=Foreground,Margin=new Thickness(0,0,8,8),Width=76};
    rawPanel.Children.Add(cb); formats[ext]=cb;
   }
   label(pages[6],"適用於開啟資料夾及匯入清單中的資料夾。直接指定的圖片不受掃描格式限制。修改後，下次開啟資料夾或 F5 重新掃描時生效。");
   var ffHeader=new DockPanel {Margin=new Thickness(0,10,0,6)};
   var ffHelp=new Button {Name="FfmpegHelp",Content=I18n.T("說明"),Padding=new Thickness(12,4,12,4),Margin=new Thickness(8,0,0,0)};
   DockPanel.SetDock(ffHelp,Dock.Right);ffHeader.Children.Add(ffHelp);
   ffHeader.Children.Add(new TextBlock {Text=I18n.T("選配：FFmpeg 極速解碼元件（iPhone 照片 HEIC / AVIF / WebP）"),
    VerticalAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.Wrap});
   pages[6].Children.Add(ffHeader);
   string ffDir=PackagePaths.IsPackaged?FFmpegPaths.Folder:Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"native","ffmpeg");
   bool ffInstalled=File.Exists(Path.Combine(ffDir,"avcodec-63.dll"))&&File.Exists(Path.Combine(ffDir,"avutil-61.dll"))&&File.Exists(Path.Combine(ffDir,"swscale-10.dll"));
   if(PackagePaths.IsPackaged)ffInstalled=ffInstalled&&File.Exists(Path.Combine(ffDir,"swresample-7.dll"))&&FFmpegPaths.CanLoad();
   var ffStatus=new TextBlock {Name="FfmpegStatus",
    Text=ffInstalled?I18n.T("已偵測到 FFmpeg 解碼元件，無須重複安裝。"):I18n.T("尚未偵測到完整的 FFmpeg 解碼元件。"),
    TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,6),Foreground=Foreground
   };
   pages[6].Children.Add(ffStatus);
   ffHelp.Click+=delegate {
    var paragraphs=new List<string> {
     I18n.T("常看 iPhone 拍的 HEIC 照片嗎？我強烈建議使用 FFmpeg。Windows 缺少 HEIC 解碼器時，BlinkView 仍可用它開啟許多照片。連續翻看大圖時，也有機會更快、更省記憶體。"),
     PackagePaths.IsPackaged?I18n.T("商店版使用獨立的外掛和 FFmpeg 資料夾。請只加入信任的檔案，確認後重新啟動。移除商店版時，這些檔案也會移除。"):I18n.T("完整免安裝版已附 FFmpeg。精簡版為了縮小下載檔案，才需要另外安裝。BlinkView 會直接使用特定版本的 DLL，只下載 ffmpeg.exe 還不夠。")
    };
    if(!ffInstalled&&!PackagePaths.IsPackaged)paragraphs.Add(I18n.T("如果使用精簡版，請依偏好設定裡的步驟複製檔案，再重新開啟 BlinkView。只看 JPEG 或 PNG 可以略過。"));
    ShowPreferenceNote(dialog,"FFmpeg · "+I18n.T("說明"),ffStatus.Text,paragraphs.ToArray());
   };
   var ffRow=new WrapPanel {Margin=new Thickness(0,0,0,6)}; pages[6].Children.Add(ffRow);
   var ffDownloadBtn=new Button {Content=I18n.T("FFmpeg 下載頁（BtbN）…"),Padding=new Thickness(12,6,12,6),Margin=new Thickness(0,0,8,6)};
   var ffFolderBtn=new Button {Content=I18n.T("開啟 native\\ffmpeg 資料夾"),Padding=new Thickness(12,6,12,6),Margin=new Thickness(0,0,0,6)};
   ffRow.Children.Add(ffDownloadBtn);
   if(!PackagePaths.IsPackaged)ffRow.Children.Add(ffFolderBtn);
   ffDownloadBtn.Click+=delegate {
    try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://github.com/BtbN/FFmpeg-Builds/releases") { UseShellExecute=true }); }
    catch(Exception ex) { MessageBox.Show(dialog,ex.Message,I18n.T("無法開啟網頁")); }
   };
   ffFolderBtn.Click+=delegate {
    try { Directory.CreateDirectory(ffDir); System.Diagnostics.Process.Start("explorer.exe",ffDir); }
    catch(Exception ex) { MessageBox.Show(dialog,ex.Message,I18n.T("無法開啟資料夾")); }
   };
   if(PackagePaths.IsPackaged) {
    pages[6].Children.Add(new TextBlock {Text="win64-lgpl-shared.zip   →   bin\\   →   native\\ffmpeg\\\navcodec-63.dll · avutil-61.dll · swscale-10.dll · swresample-7.dll",
      TextWrapping=TextWrapping.Wrap});
    PackageFolderControls(dialog,pages[6],true);
   } else label(pages[6],"安裝方式：下載含 avcodec-63.dll／avutil-61.dll／swscale-10.dll 的 win64-lgpl-shared.zip 解壓後，將 bin\\ 內的 DLL 與 EXE 複製到 native\\ffmpeg\\ 資料夾，重新開啟 BlinkView 即自動啟用。");
   label(pages[4],"同名目的檔自動加編號，不覆蓋。D／Del 移到資源回收桶（無回收桶位置確認後永久刪除）；Ctrl+Z／Y 復原／重做。");

   // 系統整合與捷徑 (pages[8]) — HKCU zero-admin integration + Explorer Ctrl+Q + Everything
   label(pages[8],"目前由 BlinkView 預設開啟的格式");
   var defaultFormats=new TextBlock {Name="DefaultFormats",Text=I18n.T("讀取中…"),TextWrapping=TextWrapping.Wrap,
    FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,0,8)};
   pages[8].Children.Add(defaultFormats);
   var defaultsRow=new WrapPanel();
   var defaultAppBtn=new Button {Name="ConfigureDefaults",Content=I18n.T("設定預設開啟格式…"),Padding=new Thickness(12,6,12,6),Margin=new Thickness(0,0,8,6)};
   var unregisterBtn=new Button {Content=I18n.T("移除預設程式註冊"),Padding=new Thickness(12,6,12,6),Margin=new Thickness(0,0,0,6)};
   defaultsRow.Children.Add(defaultAppBtn);
   if(!PackagePaths.IsPackaged)defaultsRow.Children.Add(unregisterBtn);
   pages[8].Children.Add(defaultsRow);
   label(pages[8],"在 Windows 選擇格式，返回後清單會自動更新。");
   var integrationStatus=new TextBlock {TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,8),Foreground=Foreground};
   var staleRow=new StackPanel {Margin=new Thickness(0,0,0,10),Visibility=Visibility.Collapsed};
   var staleWarn=new TextBlock {Text=I18n.T("⚠ 偵測到程式位置已搬移，原本註冊的路徑已過期。"),Foreground=System.Windows.Media.Brushes.Gold,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,6)};
   var staleFixBtn=new Button {Content=I18n.T("一鍵更新為目前路徑"),Padding=new Thickness(12,6,12,6),HorizontalAlignment=HorizontalAlignment.Left};
   staleRow.Children.Add(staleWarn); staleRow.Children.Add(staleFixBtn);
   pages[8].Children.Add(staleRow);
   pages[8].Children.Add(integrationStatus);
   var ctxRow=new WrapPanel(); pages[8].Children.Add(ctxRow);
   var ctxToggleBtn=new Button {Padding=new Thickness(12,6,12,6),Margin=new Thickness(0,0,8,6)};
   ctxRow.Children.Add(ctxToggleBtn);
   if(!PackagePaths.IsPackaged)label(pages[8],"Windows 11 的右鍵選單項目位於「顯示其他選項」。");

   label(pages[8],"檔案總管 Ctrl + Q 快捷鍵");
   var ctrlQStatus=new TextBlock {TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,6),Foreground=Foreground};
   pages[8].Children.Add(ctrlQStatus);
   var ctrlQRow=new WrapPanel {Margin=new Thickness(0,0,0,6)}; pages[8].Children.Add(ctrlQRow);
   var ctrlQToggleBtn=new Button {Padding=new Thickness(12,6,12,6),Margin=new Thickness(0,0,8,6)};
   ctrlQRow.Children.Add(ctrlQToggleBtn);
   var ctrlQAutoStart=checkbox(pages[8],"開機自動啟動檔案總管 Ctrl + Q 快捷鍵（HKCU Run）",WindowsIntegration.IsExplorerShortcutAutoStart());
   if(PackagePaths.IsPackaged) {
    ctrlQAutoStart.Visibility=Visibility.Collapsed;
    var startup=new Button {Content=I18n.T("在 Windows 管理 Ctrl+Q 的開機啟動…"),Padding=new Thickness(12,6,12,6)};
    startup.Click+=delegate {
     try {System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:startupapps"){UseShellExecute=true});}
     catch(Exception ex){MessageBox.Show(dialog,ex.Message,I18n.T("開機啟動設定失敗"));}
    };
    ctrlQRow.Children.Add(startup);
   }

   label(pages[8],"Everything 快速鍵整合（在 Everything 選取資料夾或圖片直接開啟）");
   var evLinks=new WrapPanel {Margin=new Thickness(0,0,0,2)};
   evLinks.Children.Add(EverythingWebsiteButton(dialog));
   var recommend=new Button {Name="EverythingRecommendation",Content=I18n.T("作者推薦"),Padding=new Thickness(12,6,12,6),Margin=new Thickness(0,0,0,6)};
   recommend.Click+=delegate {ShowEverythingRecommendation(dialog);};
   evLinks.Children.Add(recommend);pages[8].Children.Add(evLinks);
   var evCmdBox=new TextBox {Text=WindowsIntegration.EverythingCommand(),IsReadOnly=true,Margin=new Thickness(0,0,0,8),FontFamily=new System.Windows.Media.FontFamily("Consolas")};
   pages[8].Children.Add(evCmdBox);
   var evRow=new WrapPanel {Margin=new Thickness(0,0,0,8)}; pages[8].Children.Add(evRow);
   var evCopyBtn=new Button {Content=I18n.T("複製 Everything 開啟指令"),Padding=new Thickness(12,6,12,6),Margin=new Thickness(0,0,8,6)};
   var evApplyBtn=new Button {Content=I18n.T("寫入 Everything 1.5a（需先關閉 Everything）"),Padding=new Thickness(12,6,12,6),Margin=new Thickness(0,0,0,6)};
   evRow.Children.Add(evCopyBtn);
   if(!PackagePaths.IsPackaged)evRow.Children.Add(evApplyBtn);
   label(pages[8],"手動設定方式（Everything 1.5a）：開啟「工具 → 選項 → 進階」將 custom_open_command01 設為上方指令，再到「鍵盤」為 File | Custom Open 1 綁定 Ctrl+Q（結果清單）。");

   // A return from Settings supersedes any shell query still in flight.
   int requestedDefaults=0;
   bool checkingDefaults=false;
   Action refreshDefaults=async delegate {
    if(!views[8].IsVisible)return;
    requestedDefaults++;
    if(checkingDefaults)return;
    checkingDefaults=true;
    try {
     while(views[8].IsVisible) {
      int request=requestedDefaults;
      string[] extensions=null;
      try {extensions=await Task.Run(()=>WindowsIntegration.GetDefaultFormats());}
      catch(Exception ex) {AppLog.Write("Windows associations","Cannot read default formats",ex);}
      if(request!=requestedDefaults)continue;
      if(views[8].IsVisible)defaultFormats.Text=extensions==null?I18n.T("無法讀取"):
       extensions.Length==0?I18n.T("尚無預設格式"):String.Join("  ·  ",extensions);
      break;
     }
    } finally {checkingDefaults=false;}
   };
   Action refreshIntegration=delegate {
    bool ctxOn=WindowsIntegration.IsContextMenuInstalled();
    bool regOn=WindowsIntegration.IsDefaultAppRegistered();
    integrationStatus.Text=I18n.T("右鍵選單：")+(ctxOn?I18n.T("已加入"):I18n.T("尚未加入"));
    ctxToggleBtn.Content=ctxOn?I18n.T("移除右鍵選單"):I18n.T("一鍵加入右鍵選單");
    unregisterBtn.IsEnabled=regOn;
    bool qRun=WindowsIntegration.IsExplorerShortcutRunning();
    bool foreign=qRun&&!WindowsIntegration.OwnsRunningShortcut();
    ctrlQStatus.Text=I18n.T("目前狀態：")+(qRun?I18n.T("執行中（通知區常駐）"):I18n.T("未啟動"));
    if(foreign)ctrlQStatus.Text=I18n.T("其他版本的 Ctrl+Q 工具正在執行。");
    ctrlQToggleBtn.IsEnabled=!foreign;
    if(PackagePaths.IsPackaged) {
     bool alias=File.Exists(WindowsIntegration.EverythingTarget);
     evCopyBtn.IsEnabled=alias;
     evCmdBox.Text=alias?WindowsIntegration.EverythingCommand():I18n.T("請先在 Windows 開啟 BlinkView 的應用程式執行別名。");
     evCmdBox.ToolTip=I18n.T("Windows 的應用程式執行別名可能已停用或被占用。請先確認 BlinkView 的設定。");
    }
    ctrlQToggleBtn.Content=qRun?I18n.T("停止 Ctrl + Q 工具"):I18n.T("立即啟動 Ctrl + Q 工具");
    staleRow.Visibility=WindowsIntegration.IsAnyPathStale()?Visibility.Visible:Visibility.Collapsed;
    refreshDefaults();
   };
   views[8].IsVisibleChanged+=delegate {if(views[8].IsVisible)refreshIntegration();};
   dialog.Activated+=delegate {if(views[8].IsVisible)refreshIntegration();};
   staleFixBtn.Click+=delegate {
    try { WindowsIntegration.RefreshRegisteredPaths(); refreshIntegration(); Notice(I18n.T("已將系統整合路徑更新為目前位置。")); }
    catch(Exception ex) { MessageBox.Show(dialog,ex.Message,I18n.T("設定未套用")); }
   };
   ctxToggleBtn.Click+=delegate {
    try { bool next=!WindowsIntegration.IsContextMenuInstalled(); WindowsIntegration.SetContextMenu(next); refreshIntegration(); Notice(I18n.T(next?"已加入檔案與資料夾右鍵選單。":"已移除右鍵選單。")); }
    catch(Exception ex) { MessageBox.Show(dialog,ex.Message,I18n.T("右鍵選單設定失敗")); }
   };
   defaultAppBtn.Click+=delegate {
    try { WindowsIntegration.RegisterDefaultAppAndOpenSettings(); unregisterBtn.IsEnabled=true; }
    catch(Exception ex) { MessageBox.Show(dialog,ex.Message,I18n.T("預設看圖設定失敗")); }
   };
   unregisterBtn.Click+=delegate {
    try { WindowsIntegration.UnregisterDefaultApp(); refreshIntegration(); Notice(I18n.T("已移除預設看圖註冊。")); }
    catch(Exception ex) { MessageBox.Show(dialog,ex.Message,I18n.T("移除註冊失敗")); }
   };
   ctrlQToggleBtn.Click+=async delegate {
    try {
     await ToggleShortcutAsync(ctrlQToggleBtn,()=>dialog.IsLoaded,WindowsIntegration.IsExplorerShortcutRunning,
         WindowsIntegration.StartExplorerShortcut,WindowsIntegration.StopExplorerShortcut,refreshIntegration);
    } catch(Exception ex) { if(dialog.IsLoaded)MessageBox.Show(dialog,ex.Message,I18n.T("Ctrl + Q 工具切換失敗")); }
   };
   ctrlQAutoStart.Click+=delegate {
    try { WindowsIntegration.SetExplorerShortcutAutoStart(ctrlQAutoStart.IsChecked==true); }
    catch(Exception ex) { ctrlQAutoStart.IsChecked=WindowsIntegration.IsExplorerShortcutAutoStart(); MessageBox.Show(dialog,ex.Message,I18n.T("開機啟動設定失敗")); }
   };
   evCopyBtn.Click+=delegate {
    if(PackagePaths.IsPackaged&&!File.Exists(WindowsIntegration.EverythingTarget)){refreshIntegration();return;}
    try { Clipboard.SetText(WindowsIntegration.EverythingCommand()); Notice(I18n.T("已複製 Everything 開啟指令。")); }
    catch(Exception ex) { MessageBox.Show(dialog,ex.Message,I18n.T("複製失敗")); }
   };
   evApplyBtn.Click+=delegate {
    try { string msg=WindowsIntegration.ApplyToEverythingIni(); MessageBox.Show(dialog,msg,I18n.T("Everything 設定完成"),MessageBoxButton.OK,MessageBoxImage.Information); }
    catch(Exception ex) { MessageBox.Show(dialog,ex.Message,I18n.T("Everything 設定提示"),MessageBoxButton.OK,MessageBoxImage.Information); }
   };
   var retry=new Button {Content=I18n.T("重新啟用 NIS 加速"),Margin=new Thickness(0,12,0,0),Padding=new Thickness(12,6,12,6)};pages[0].Children.Add(retry);
   var logDock=(DockPanel)views[5];
   var logTop=new WrapPanel {Margin=new Thickness(0,0,0,10)}; DockPanel.SetDock(logTop,Dock.Top); logDock.Children.Add(logTop);
   var runBenchmark=new Button {Content=I18n.T("執行解碼測試"),Padding=new Thickness(14,6,14,6),Margin=new Thickness(0,0,10,0),IsEnabled=current!=null&&!benchmarking};
   logTop.Children.Add(runBenchmark);
   runBenchmark.Click+=async delegate {
    runBenchmark.IsEnabled=false;
    try {await Benchmark();}
    catch(Exception ex) {AppLog.Write("Benchmark",ex.Message,ex);}
    finally {runBenchmark.IsEnabled=current!=null&&!benchmarking;}
   };
   var copyDiagnostic=new Button {Content=I18n.T("複製診斷摘要（省略檔名／路徑）"),Padding=new Thickness(14,6,14,6),Margin=new Thickness(0,10,0,0),HorizontalAlignment=HorizontalAlignment.Stretch};
   DockPanel.SetDock(copyDiagnostic,Dock.Bottom); logDock.Children.Add(copyDiagnostic);
   copyDiagnostic.Click+=delegate {CopyDiagnostics();};
   var diagnostic=new TextBox {IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Padding=new Thickness(8,6,8,6),FontFamily=new System.Windows.Media.FontFamily("Consolas"),FontSize=12};
   logDock.Children.Add(diagnostic);
   Action refresh=delegate {retry.Visibility=surface.FastFailed||cellImages.Any(i=>i!=null&&i.FastFailed)?Visibility.Visible:Visibility.Collapsed;diagnostic.Text=I18n.T("解碼測試")+"\n"+(benchmarking?I18n.T("測試中…"):I18n.T(benchmarkReport))+"\n\n"+I18n.T(surface.FastStatus)+"\n"+surface.FastDetail+"\n"+(surface.Picture==null?"":surface.Picture.Detail)+"\n"+I18n.T("HEIC 分析快取：")+HeicProbeCache.Count+"\n"+loader.MemoryDetail+"\n"+loader.NavigationDiagnostic+"\n"+readingMetrics.Summary()+"\n\n"+I18n.T("最近清單略過原因（最多 200 筆）")+"\n"+String.Join("\n",lastImportErrors);};refresh();
   retry.Click+=delegate {RetryGridFast();refresh();};
   var statusTimer=new System.Windows.Threading.DispatcherTimer {Interval=TimeSpan.FromSeconds(1)};statusTimer.Tick+=delegate {refresh();};statusTimer.Start();dialog.Closed+=delegate {statusTimer.Stop();};
   var saveError=new TextBlock {Name="PreferenceSaveError",TextWrapping=TextWrapping.Wrap,Visibility=Visibility.Collapsed,
    FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,10,0,0),Text=I18n.T("無法儲存偏好設定。請確認設定檔可寫入且未被鎖定，再按「套用並儲存」。")};
   Grid.SetRow(saveError,1);Grid.SetColumnSpan(saveError,2);layout.Children.Add(saveError);
   layout.RowDefinitions.Add(new RowDefinition {Height=GridLength.Auto});
   var buttons=new WrapPanel {HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,14,0,0)};Grid.SetRow(buttons,2);Grid.SetColumnSpan(buttons,2);layout.Children.Add(buttons);
   var save=new Button {Content=Settings.Temporary?I18n.T("僅本次套用"):I18n.T("套用並儲存"),IsDefault=true,Padding=new Thickness(20,7,20,7),Margin=new Thickness(0,0,10,0)};buttons.Children.Add(save);var cancel=new Button {Content=I18n.T("取消"),IsCancel=true,Padding=new Thickness(20,7,20,7)};buttons.Children.Add(cancel);
   categories.SelectionChanged+=delegate {for(int i=0;i<views.Length;i++) views[i].Visibility=categories.SelectedIndex>=0&&i==categoryIds[categories.SelectedIndex]?Visibility.Visible:Visibility.Collapsed;};
   int initialTab=category>=0?category:(settings.LastPreferenceTab>=0&&settings.LastPreferenceTab<pages.Length?settings.LastPreferenceTab:7);
   categories.SelectedIndex=Math.Max(0,Array.IndexOf(categoryIds,initialTab));
   save.Click+=delegate {
    saveError.Visibility=Visibility.Collapsed;
    try {
     double seconds;if(!Double.TryParse(slideSeconds.Text,System.Globalization.NumberStyles.AllowDecimalPoint,System.Globalization.CultureInfo.InvariantCulture,out seconds)||Double.IsNaN(seconds)||Double.IsInfinity(seconds)||seconds<0.1||seconds>3600)throw new ArgumentException(I18n.T("投影片間隔需為0.1～3600秒（小數點使用 .）。"));
     int m=0;
     if(cap.SelectedIndex==1&&!ResourcePolicy.TryCacheMiB(memory.Text,out m))
      throw new ArgumentException(I18n.T("請輸入至少 0.25 GiB 的有效數值。"));
     string cp=copy.Text.Trim(),mv=move.Text.Trim();if(cp.Length>0) {cp=Path.GetFullPath(cp);if(!Directory.Exists(cp)) throw new ArgumentException(I18n.T("複製目的目錄不存在。"));}if(mv.Length>0) {mv=Path.GetFullPath(mv);if(!Directory.Exists(mv)) throw new ArgumentException(I18n.T("移動目的目錄不存在。"));}
     string markPath=marks.Text.Trim();if(markPath.Length>0) {markPath=Path.GetFullPath(markPath);if(!Path.GetExtension(markPath).Equals(".txt",StringComparison.OrdinalIgnoreCase) || !Directory.Exists(Path.GetDirectoryName(markPath))) throw new ArgumentException(I18n.T("標記清單須為有效目錄中的 TXT 檔。"));MarkedList.Read(markPath);}
     string editors=editor();
     var value=settings.Clone();
     foreach(var editorPair in targetEditors)value.PluginTargets[editorPair.Key]=editorPair.Value();
     if(readTranslationTargets!=null)value.PdfGoogleTargets=readTranslationTargets();
     int pdfWidthPixels=0;
     if(pdfAutoWidth.IsChecked!=true&&(!Int32.TryParse(pdfWidth.Text,out pdfWidthPixels)||pdfWidthPixels<PdfSource.MinPageRenderWidth||pdfWidthPixels>PdfSource.MaxPageRenderWidth))
      throw new ArgumentException(I18n.F("PDF 算圖寬度需為 {0}～{1} px 的整數。",PdfSource.MinPageRenderWidth,PdfSource.MaxPageRenderWidth));
     value.PdfPageRenderWidth=pdfWidthPixels;
     value.DisableBackgroundPreload=stopPreload.IsChecked==true;
     if(legacyLimits!=null&&legacyLimits.IsChecked!=true) {
      value.BufferAhead=48;value.BufferBehind=16;value.PdfPreloadScreens=-1;
     }
     var selectedFont=fontPreference==null?null:fontPreference.SelectedItem as ComboBoxItem;
     if(selectedFont!=null) {
      value.PdfReadingFont=selectedFont.Tag is int?(int)selectedFont.Tag:0;
      value.PdfReadingFamily=selectedFont.Tag as string??"";
     }
     bool fontChanged=value.PdfReadingFont!=settings.PdfReadingFont||value.PdfReadingFamily!=settings.PdfReadingFamily;
     var selectedTextRule=pdfTextRule==null?null:pdfTextRule.SelectedItem as ComboBoxItem;
     if(selectedTextRule!=null) {
      value.PdfTextDefaultRule=(PdfTextRule)selectedTextRule.Tag;
      var provider=PdfTextPlugin.Provider(value.PdfTextDefaultRule);
      if(provider!=null||value.PdfTextDefaultRule!=settings.PdfTextDefaultRule)
       value.ExternalTextRule=provider==null?"":provider.Identity;
      value.PdfTraditionalEnabled=pdfTextEnabled.IsChecked==true;
     }
     var chosenLang=langBox.SelectedItem as LangOption;
     value.Language=chosenLang!=null?chosenLang.Code:"auto";
     value.EscapeClosesViewer=escapeCloses.IsChecked==true;value.SlideMilliseconds=(int)Math.Round(seconds*1000);value.SlideRandom=slideMode.SelectedIndex==1;value.SlideLoop=slideLoop.IsChecked==true;value.ResourceMode=resourceModes[resources.SelectedIndex];value.PreloadNextCloudPhoto=preloadCloud.IsChecked==true;value.ReadOnlyReview=readOnly.IsChecked==true;value.SaveJpegRotation=saveRotation.IsChecked==true;value.ExternalEditors=editors;value.ExternalEditor="";value.MarkListPath=markPath;value.RenameRefresh=renameMode.SelectedIndex==1;value.ScanFormats=String.Join(";",formats.Where(k=>k.Value.IsChecked==true).Select(k=>k.Key));if(value.ScanFormats.Length==0) throw new ArgumentException(I18n.T("至少選擇一種掃描格式。"));
     value.FullscreenAutoHide=idleHide.IsChecked==true;
     value.FullscreenIdleSeconds=(int)idleSeconds.SelectedItem;
     value.OpenImageBooksContinuous=imageBooks.IsChecked==true;
     value.OpenOtherPdfsContinuous=otherPdfs.IsChecked==true;
     value.SingleImageIncludeSubfolders=singleImageRecursive.IsChecked==true;value.IncludeSubfolders=recursive.IsChecked==true;value.RandomWholePage=randomMode.SelectedIndex==1;value.WheelZoom=wheelMode.SelectedIndex==1;value.StartFullscreen=startFullscreen.IsChecked==true;
     value.LeftHoldZoom=leftHoldZoom.IsChecked==true;value.AutoLongImageScroll=autoLongImage.IsChecked==true;
     value.ComicAutoTrim=autoTrim.IsChecked==true;
     value.SingleGpuDisplay=singleGpuDisplay.IsChecked==true;
     value.JpegHistory=jpegHistory.IsChecked==true;
     value.PreparePhotoOriginal=prepareOriginal.IsChecked==true;
     value.GridComparisonPreload=gridComparison.IsChecked==true;
     value.JpegScaledDecode=jpegScaled.IsChecked==true;
     value.JpegScaleLimited=jpegLimited.IsChecked==true;
     value.GpuExtraParallel=extraGpu.IsChecked==true;
     value.UseFlashRaw=useFlashRaw.IsChecked==true;
     value.HugePhotoRegions=hugeRegions.IsChecked==true;
     value.PhotoRegionFirst=regionFirst.IsChecked==true;
     value.GridDrawing=gridDrawing.SelectedIndex;
     value.KeepGridTextures=keepTextures.IsChecked==true;
     value.GridModes=modes.Where(k=>k.Value.IsChecked==true).Sum(k=>1<<k.Key);value.InfoFields=Enumerable.Range(0,info.Length).Where(i=>info[i].IsChecked==true).Sum(i=>1<<i);
     value.ScalingMode=scale.SelectedIndex;value.FastEnabled=value.ScalingMode==2;value.FastStrength=(int)strength.Value;value.FlowFirst=flow.IsChecked==true;value.SeparateFolders=separate.IsChecked==true;value.CopyFolder=cp;value.MoveFolder=mv;value.RememberFolder=startMode.SelectedIndex==1;value.CacheMiB=m;value.LastPreferenceTab=categoryIds[categories.SelectedIndex];
     bool autoLongChanged=settings.AutoLongImageScroll!=value.AutoLongImageScroll;
     bool pdfTextChanged=settings.PdfTextDefaultRule!=value.PdfTextDefaultRule||settings.PdfTraditionalEnabled!=value.PdfTraditionalEnabled;
     var pluginChanges=pluginBoxes.Select(item=>new KeyValuePair<string,bool>(item.Key,item.Value.IsChecked==true))
      .Where(item=>item.Value==disabledPlugins.Contains(item.Key)).ToArray();
     photoPresets.RecordTemporary(value);
     if(!value.TrySavePreferences(pluginChanges,photoPresets.WholeProfile)) {
      saveError.Visibility=Visibility.Visible;
      return;
     }
     bool exitRegion=RegionEnabled() && !((long)surface.Picture.Width*surface.Picture.Height>TallImagePolicy.MaxFullPixels?
      value.HugePhotoRegions:value.PhotoRegionFirst);
     bool trimChanged=settings.ComicAutoTrim!=value.ComicAutoTrim;
     bool singleChanged=trimChanged || settings.SingleGpuDisplay!=value.SingleGpuDisplay ||
      settings.JpegScaledDecode!=value.JpegScaledDecode || (value.JpegScaledDecode&&settings.JpegScaleLimited!=value.JpegScaleLimited) ||
      settings.HugePhotoRegions!=value.HugePhotoRegions || settings.PhotoRegionFirst!=value.PhotoRegionFirst;
     bool langChanged=!String.Equals(settings.Language,value.Language,StringComparison.OrdinalIgnoreCase);settings.CopyFrom(value);Decoder.UseFlashRaw=settings.UseFlashRaw;ResetReadingIdle();if(langChanged){I18n.Load(value.Language);RefreshMenuHeaders();}loader.PreloadNextCloudPhoto=value.PreloadNextCloudPhoto;UpdateResourceState();surface.ScalingMode=value.ScalingMode;surface.FastEnabled=value.FastEnabled;surface.FastStrength=value.FastStrength;surface.FlowFirst=value.FlowFirst;
     if(singleChanged) {
      singleBypass=null;
      if(!stripMode && surface.Picture!=null && surface.Picture.Region!=null)longRows.Reset();
      loader.Reset(true);
      if(exitRegion)detailPath=current;
     }
     gridGpu.Configure();
     if(autoLongChanged && gridSide==1 && !stripMode && viewLock==null && HasPresentedView) {
      if(value.AutoLongImageScroll) TryApplyAutoLongImageScroll(false);
      else if(longImageScrollActive) SetFitView(false);
     }
     pageTrail.Clear();if(gridSide>1 && index>=0 && PageSlot(index)<0) {gridStart=index;gridSelectionVisible=false;PrepareGridSelection();}
     bool pdfWidthChanged=SyncPdfPageRenderWidth();
     if(fontChanged)loader.SetPdfReadingFont(PdfTraditional.GetReadingTypeface(value.PdfReadingFont,value.PdfReadingFamily));
     if(pdfTextChanged)ApplyPdfTextRules();
     else if(fontChanged)ReloadPdfReadingPages();
     else if(!pdfWidthChanged&&current!=null) {if(stripMode)RequestStripWindow(true);else Request(detailPath==current);}
     surface.Refresh();infoDynamicAt=0;UpdateStatus();dialog.DialogResult=true;
    } catch(Exception ex) {MessageBox.Show(dialog,ex.Message,I18n.T("設定未套用"));}
   };
   dialog.Closed+=delegate {
    int tab=categoryIds[Math.Max(0,categories.SelectedIndex)];
    if(settings.LastPreferenceTab==tab||saveError.Visibility==Visibility.Visible)return;
    var placement=settings.Clone();placement.LastPreferenceTab=tab;
    if(placement.TrySave(true))settings.CopyFrom(placement);
   };
   dialog.ShowDialog();
  }
 }
}
