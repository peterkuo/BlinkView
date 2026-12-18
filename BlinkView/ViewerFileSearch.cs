using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace BlinkView {
    sealed partial class Viewer {
        readonly Border fileSearchPanel=new Border {Visibility=Visibility.Collapsed,
            HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Top,
            Background=SystemColors.WindowBrush,BorderBrush=SystemColors.ActiveBorderBrush,
            BorderThickness=new Thickness(1),Margin=new Thickness(8),Padding=new Thickness(12)};
        readonly TextBox fileSearchText=new TextBox {Padding=new Thickness(6,4,6,4)};
        readonly CheckBox fileSearchPath=new CheckBox {Content=I18n.T("也搜尋資料夾路徑"),Foreground=SystemColors.WindowTextBrush,Margin=new Thickness(0,8,0,0)};
        readonly TextBlock fileSearchStatus=new TextBlock {Margin=new Thickness(0,7,0,7),TextWrapping=TextWrapping.Wrap};
        readonly ListBox fileSearchResults=new ListBox {MaxHeight=330,HorizontalContentAlignment=HorizontalAlignment.Stretch};
        readonly Button fileSearchGo=new Button {Content=I18n.T("跳到這張"),HorizontalAlignment=HorizontalAlignment.Right,
            Padding=new Thickness(9,4,9,4),Margin=new Thickness(0,8,0,0),IsEnabled=false};
        readonly DispatcherTimer fileSearchTimer=new DispatcherTimer(DispatcherPriority.Background) {Interval=TimeSpan.FromMilliseconds(80)};
        readonly DispatcherTimer searchTargetTimer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(1600)};
        string[] fileSearchSource;
        CancellationTokenSource fileSearchJob;
        string searchTargetPath,fileSearchWarning;
        readonly Brush activeGridFrame=ColorBrush(101,221,204);
        readonly Brush locatedGridFrame=ColorBrush(255,204,102);
        bool FileSearchOpen {get{return fileSearchPanel.Visibility==Visibility.Visible;}}

        sealed class FileSearchRow : ThumbnailRow {
            public string Name {get;private set;}
            public string Folder {get;private set;}

            public FileSearchRow(string path):base(path) {
                int at=FileNameSearch.NameStart(path);
                Name=path.Substring(at);
                Folder=at>0?path.Substring(0,at-1):"";
            }
        }

        readonly TextBlock fileSearchHeading=new TextBlock {FontWeight=FontWeights.SemiBold,
            Foreground=SystemColors.WindowTextBrush,Margin=new Thickness(0,0,0,7)};

        void InitializeFileSearch(Grid stage) {
            fileSearchStatus.Foreground=SystemColors.WindowTextBrush;
            fileSearchResults.Foreground=SystemColors.WindowTextBrush;
            var layout=new DockPanel();
            fileSearchPanel.Child=layout;
            DockPanel.SetDock(fileSearchHeading,Dock.Top);layout.Children.Add(fileSearchHeading);
            DockPanel.SetDock(fileSearchText,Dock.Top);layout.Children.Add(fileSearchText);
            fileSearchPath.Foreground=SystemColors.WindowTextBrush;
            DockPanel.SetDock(fileSearchPath,Dock.Top);layout.Children.Add(fileSearchPath);
            DockPanel.SetDock(fileSearchStatus,Dock.Top);layout.Children.Add(fileSearchStatus);
            DockPanel.SetDock(fileSearchGo,Dock.Bottom);layout.Children.Add(fileSearchGo);
            layout.Children.Add(fileSearchResults);
            System.Windows.Automation.AutomationProperties.SetName(fileSearchText,FileSearchHint);
            System.Windows.Automation.AutomationProperties.SetName(fileSearchResults,I18n.T("符合的圖片"));
            ScrollViewer.SetCanContentScroll(fileSearchResults,true);
            ScrollViewer.SetHorizontalScrollBarVisibility(fileSearchResults,ScrollBarVisibility.Disabled);
            VirtualizingPanel.SetIsVirtualizing(fileSearchResults,true);
            VirtualizingPanel.SetVirtualizationMode(fileSearchResults,VirtualizationMode.Recycling);
            VirtualizingPanel.SetScrollUnit(fileSearchResults,ScrollUnit.Item);
            fileSearchResults.ItemTemplate=FileSearchTemplate();
            stage.Children.Add(fileSearchPanel);Panel.SetZIndex(fileSearchPanel,36);
            stage.SizeChanged+=delegate {
                fileSearchPanel.Width=Math.Min(450,Math.Max(0,stage.ActualWidth-16));
                fileSearchPanel.MaxHeight=Math.Max(0,stage.ActualHeight-16);
            };
            fileSearchText.TextChanged+=delegate { QueueFileSearch(true); };
            fileSearchPath.Checked+=delegate { UpdateFileSearchScope(); };
            fileSearchPath.Unchecked+=delegate { UpdateFileSearchScope(); };
            fileSearchResults.SelectionChanged+=delegate {fileSearchGo.IsEnabled=fileSearchResults.SelectedItem!=null;};
            fileSearchResults.MouseDoubleClick+=(sender,e)=>{
                var container=ItemsControl.ContainerFromElement(fileSearchResults,e.OriginalSource as DependencyObject) as ListBoxItem;
                if(container==null)return;
                e.Handled=true;
                JumpToSearchResult(container.Content as FileSearchRow);
            };
            fileSearchGo.Click+=delegate {JumpToSearchResult(fileSearchResults.SelectedItem as FileSearchRow);};
            fileSearchTimer.Tick+=delegate {RunFileSearch();};
            searchTargetTimer.Tick+=delegate {searchTargetTimer.Stop();searchTargetPath=null;RefreshGrid();};
            LoadVisibleThumbnails(fileSearchPanel,fileSearchResults);
            Closed+=delegate {CancelFileSearch();searchTargetTimer.Stop();};
        }

        string FileSearchHint {get{return fileSearchPath.IsChecked==true?I18n.T("輸入檔名或路徑關鍵字"):I18n.T("輸入檔名關鍵字");}}

        void UpdateFileSearchScope() {
            System.Windows.Automation.AutomationProperties.SetName(fileSearchText,FileSearchHint);
            QueueFileSearch(true);
        }

        static DataTemplate FileSearchTemplate() {
            var row=new FrameworkElementFactory(typeof(DockPanel));
            row.SetValue(FrameworkElement.MarginProperty,new Thickness(0,3,0,3));
            row.SetBinding(FrameworkElement.ToolTipProperty,new Binding("Path"));
            var image=new FrameworkElementFactory(typeof(Image));
            image.SetValue(DockPanel.DockProperty,Dock.Left);
            image.SetValue(FrameworkElement.WidthProperty,62.0);
            image.SetValue(FrameworkElement.HeightProperty,44.0);
            image.SetValue(FrameworkElement.MarginProperty,new Thickness(0,0,8,0));
            image.SetValue(Image.StretchProperty,Stretch.Uniform);
            image.SetBinding(Image.SourceProperty,new Binding("Preview"));
            row.AppendChild(image);
            var labels=new FrameworkElementFactory(typeof(StackPanel));
            labels.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
            foreach(string property in new[]{"Name","Folder"}) {
                var text=new FrameworkElementFactory(typeof(TextBlock));
                text.SetValue(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);
                if(property=="Folder")text.SetValue(TextBlock.OpacityProperty,0.74);
                text.SetBinding(TextBlock.TextProperty,new Binding(property));
                labels.AppendChild(text);
            }
            row.AppendChild(labels);
            return new DataTemplate {VisualTree=row};
        }

        async void OpenFileSearch() {
            if(ActiveComics!=null&&!await CompleteComicList())return;
            if(files.Length==0)return;
            if(fileBusy||restoringWork||benchmarking)return;
            if(!FileSearchOpen) {
                StopSequentialHold();StopRandomHold();StopSlideshow();
                CancelSelectionGesture();
                seekTimer.Stop();
                fileSearchHeading.Text=I18n.T("搜尋圖片檔名");
                fileSearchPath.Content=I18n.T("也搜尋資料夾路徑");
                fileSearchGo.Content=I18n.T("跳到這張");
                fileSearchPanel.Visibility=Visibility.Visible;
                QueueFileSearch(true);
            }
            fileSearchText.Focus();
            fileSearchText.SelectAll();
        }

        void CloseFileSearch(bool focusViewer) {
            if(!FileSearchOpen)return;
            fileSearchPanel.Visibility=Visibility.Collapsed;
            CancelFileSearch();
            fileSearchResults.ItemsSource=null;
            StopSlideshow();
            if(focusViewer)surface.Focus();
        }

        void ResetFileSearch() {
            CloseFileSearch(false);
            fileSearchSource=null;
            fileSearchText.Clear();
            fileSearchPath.IsChecked=false;
            searchTargetTimer.Stop();
            searchTargetPath=null;
        }

        bool jumpOnFileSearch;
        void CancelFileSearch() {
            jumpOnFileSearch=false;
            fileSearchTimer.Stop();
            if(fileSearchJob!=null)fileSearchJob.Cancel();
        }

        void QueueFileSearch(bool newQuery=false) {
            if(!FileSearchOpen||(!newQuery&&ReferenceEquals(fileSearchSource,files)))return;
            CancelFileSearch();
            fileSearchSource=files;
            if(newQuery){fileSearchResults.ItemsSource=null;fileSearchWarning=null;}
            bool empty=String.IsNullOrWhiteSpace(fileSearchText.Text);
            fileSearchStatus.Text=empty?FileSearchHint:I18n.T("正在搜尋…");
            if(!empty)fileSearchTimer.Start();
        }

        async void RunFileSearch() {
            fileSearchTimer.Stop();
            if(!FileSearchOpen)return;
            var source=fileSearchSource;
            string query=fileSearchText.Text;
            bool includePath=fileSearchPath.IsChecked==true;
            var prior=fileSearchResults.SelectedItem as FileSearchRow;
            string selected=prior==null?null:prior.Path;
            var job=new CancellationTokenSource();
            fileSearchJob=job;
            try {
                var rows=await Task.Run(()=>{
                    var paths=FileNameSearch.Find(source,query,job.Token,includePath);
                    var found=new FileSearchRow[paths.Length];
                    for(int i=0;i<paths.Length;i++){job.Token.ThrowIfCancellationRequested();found[i]=new FileSearchRow(paths[i]);}
                    return found;
                },job.Token);
                if(job.IsCancellationRequested||!ReferenceEquals(source,files)||!FileSearchOpen)return;
                fileSearchResults.ItemsSource=rows;
                string count=rows.Length==0?I18n.T("找不到符合的圖片"):I18n.F("符合 {0} 張",rows.Length.ToString("N0"));
                fileSearchStatus.Text=fileSearchWarning==null?count:fileSearchWarning+" · "+count;
                if(rows.Length>0) {
                    fileSearchResults.SelectedItem=rows.FirstOrDefault(row=>PicturePath.Comparer.Equals(row.Path,selected))??rows[0];
                    fileSearchResults.ScrollIntoView(fileSearchResults.SelectedItem);
                    if(jumpOnFileSearch)JumpToSearchResult(fileSearchResults.SelectedItem as FileSearchRow);
                }
            }catch(OperationCanceledException){}catch(Exception ex) {
                if(FileSearchOpen&&!job.IsCancellationRequested)fileSearchStatus.Text=I18n.T("無法搜尋圖片。")+ex.GetBaseException().Message;
            }finally {
                if(ReferenceEquals(fileSearchJob,job))fileSearchJob=null;
                job.Dispose();
            }
        }

        bool HandleFileSearchKey(KeyEventArgs e) {
            if(!FileSearchOpen||menuActive)return false;
            if(Keyboard.Modifiers==ModifierKeys.None&&e.Key==Key.Escape) {
                e.Handled=true;
                if(!e.IsRepeat)CloseFileSearch(true);
                return true;
            }
            if(!fileSearchPanel.IsKeyboardFocusWithin)return false;
            if(Keyboard.Modifiers==ModifierKeys.Control&&e.Key==Key.F) {
                e.Handled=true;
                if(!e.IsRepeat)OpenSearch();
            }else if(Keyboard.Modifiers==ModifierKeys.None) {
                if(e.Key==Key.Enter) {
                    e.Handled=true;
                    if(!e.IsRepeat)AcceptFileSearch();
                }else if(e.Key==Key.Up||e.Key==Key.Down) {
                    e.Handled=true;
                    if(fileSearchResults.Items.Count>0) {
                        int next=fileSearchResults.SelectedIndex+(e.Key==Key.Up?-1:1);
                        fileSearchResults.SelectedIndex=Math.Max(0,Math.Min(fileSearchResults.Items.Count-1,next));
                        fileSearchResults.ScrollIntoView(fileSearchResults.SelectedItem);
                    }
                    fileSearchText.Focus();
                }
            }
            return true;
        }

        void AcceptFileSearch() {
            if(String.IsNullOrWhiteSpace(fileSearchText.Text))return;
            if(fileSearchTimer.IsEnabled||fileSearchJob!=null) {
                jumpOnFileSearch=true;
                if(fileSearchTimer.IsEnabled)RunFileSearch();
            } else JumpToSearchResult(fileSearchResults.SelectedItem as FileSearchRow);
        }

        void JumpToSearchResult(FileSearchRow row) {
            if(row==null)return;
            if(fileBusy||restoringWork||benchmarking) {
                fileSearchStatus.Text=I18n.T("請等目前作業完成再跳轉。");
                return;
            }
            int next=Array.FindIndex(files,path=>PicturePath.Comparer.Equals(path,row.Path));
            if(next<0) {
                QueueFileSearch(true);
                fileSearchWarning=I18n.T("這張圖片已不在目前清單");
                fileSearchStatus.Text=fileSearchWarning;
                return;
            }
            CloseFileSearch(true);
            JumpTo(next,alignPage:true,activateOrder:false,applyRotationFilter:!rotationFilterHold.Contains(row.Path));
            if(gridSide==1||!PicturePath.Comparer.Equals(current,row.Path))return;
            SetGridFocus(PageSlot(index),waitForPage:!PagePresented);
        }

        Brush GridFrameBrush(string path,bool focused) {
            if(focused&&!idleFocusHidden)return activeGridFrame;
            if(searchTargetPath!=null&&path==current&&path==searchTargetPath)return locatedGridFrame;
            return Brushes.Transparent;
        }
    }
}
