using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace BlinkView {
    sealed partial class Viewer {
        Grid pdfSearchHost;
        Border pdfSearchPanel;
        TextBox pdfSearchBox;
        ListBox pdfSearchResults;
        TextBlock pdfSearchStatus;
        Button pdfSearchPrev,pdfSearchNext,pdfSearchByName;
        string pdfSearchDocument;
        PdfTextSearch pdfTextSearch;
        CancellationTokenSource pdfSearchJob;
        readonly HashSet<string> pdfSearchHitPages=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string pdfSearchQuery,pdfSearchBoxPath,pdfSearchRevealPath;
        CancellationTokenSource pdfSearchBoxJob;
        Rect[] pdfSearchBoxes;
        int[] pdfSearchColors;
        WrapPanel pdfSearchLegend;
        readonly Dictionary<string,Tuple<Rect[],int[]>> stripHitGeometry=new Dictionary<string,Tuple<Rect[],int[]>>(PicturePath.Comparer);
        readonly Dictionary<string,CancellationTokenSource> stripHitJobs=new Dictionary<string,CancellationTokenSource>(PicturePath.Comparer);
        readonly List<string> pdfJumpBack=new List<string>(),pdfJumpForward=new List<string>();
        bool PdfSearchOpen {get{return pdfSearchPanel!=null&&pdfSearchPanel.Visibility==Visibility.Visible;}}

        string CurrentPdfDocument() {
            string path,entry;
            return PdfSource.Split(current,out path,out entry)?path:null;
        }

        static bool IsPdfPageOf(string entry,string document) {
            return entry!=null&&document!=null&&entry.Length>document.Length&&
                (entry[document.Length]=='\\'||entry[document.Length]=='/')&&
                entry.StartsWith(document,StringComparison.OrdinalIgnoreCase);
        }

        void OpenSearch() {
            string document=CurrentPdfDocument();
            if(document==null)OpenFileSearch();
            else OpenPdfSearch(document);
        }

        void InitializePdfSearch() {
            pdfSearchPanel=new Border {Visibility=Visibility.Collapsed,HorizontalAlignment=HorizontalAlignment.Right,
                VerticalAlignment=VerticalAlignment.Top,Background=SystemColors.WindowBrush,BorderBrush=SystemColors.ActiveBorderBrush,
                BorderThickness=new Thickness(1),Margin=new Thickness(8),Padding=new Thickness(12)};
            var layout=new DockPanel();
            pdfSearchPanel.Child=layout;
            var heading=new DockPanel();
            var close=new Button {Content="×",ToolTip=I18n.T("關閉（Esc）"),Padding=new Thickness(8,1,8,1)};
            System.Windows.Automation.AutomationProperties.SetName(close,I18n.T("關閉（Esc）"));
            close.Click+=delegate {ClosePdfSearch(true);};
            DockPanel.SetDock(close,Dock.Right);heading.Children.Add(close);
            heading.Children.Add(new TextBlock {Text=I18n.T("搜尋 PDF 原文"),FontWeight=FontWeights.SemiBold,
                Foreground=SystemColors.WindowTextBrush,VerticalAlignment=VerticalAlignment.Center});
            DockPanel.SetDock(heading,Dock.Top);layout.Children.Add(heading);

            var input=new DockPanel {Margin=new Thickness(0,7,0,0)};
            var search=new Button {Content=I18n.T("搜尋"),Padding=new Thickness(8,3,8,3),Margin=new Thickness(6,0,0,0)};
            search.Click+=delegate {RunPdfSearch();};
            DockPanel.SetDock(search,Dock.Right);input.Children.Add(search);
            pdfSearchBox=new TextBox {Padding=new Thickness(6,3,6,3),MaxLength=1024};
            System.Windows.Automation.AutomationProperties.SetName(pdfSearchBox,I18n.T("搜尋 PDF 原文"));
            var clear=new Button {Content="ⓧ",ToolTip=I18n.T("清除搜尋結果"),Padding=new Thickness(5,2,5,2)};
            System.Windows.Automation.AutomationProperties.SetName(clear,I18n.T("清除搜尋結果"));
            clear.Click+=delegate {pdfSearchBox.Clear();ClearPdfSearchResults();pdfSearchBox.Focus();};
            DockPanel.SetDock(clear,Dock.Right);input.Children.Add(clear);
            pdfSearchBox.TextChanged+=delegate {if(String.IsNullOrWhiteSpace(pdfSearchBox.Text))ClearPdfSearchResults();};
            input.Children.Add(pdfSearchBox);
            DockPanel.SetDock(input,Dock.Top);layout.Children.Add(input);

            var hint=new TextBlock {Text=I18n.T("空格或 | 表示「或」，雙引號搜尋完整詞組。"),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,0)};
            DockPanel.SetDock(hint,Dock.Top);layout.Children.Add(hint);
            pdfSearchLegend=new WrapPanel();
            var legend=new ScrollViewer {Content=pdfSearchLegend,MaxHeight=84,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
            DockPanel.SetDock(legend,Dock.Top);layout.Children.Add(legend);
            pdfSearchStatus=new TextBlock {Margin=new Thickness(0,7,0,7),TextWrapping=TextWrapping.Wrap,Foreground=SystemColors.WindowTextBrush};
            DockPanel.SetDock(pdfSearchStatus,Dock.Top);layout.Children.Add(pdfSearchStatus);
            var controls=new WrapPanel {Margin=new Thickness(0,7,0,0)};
            pdfSearchPrev=new Button {Content=I18n.T("上一個命中頁"),ToolTip="Shift+F3",IsEnabled=false,Padding=new Thickness(7,3,7,3)};
            pdfSearchNext=new Button {Content=I18n.T("下一個命中頁"),ToolTip="F3",IsEnabled=false,Padding=new Thickness(7,3,7,3),Margin=new Thickness(6,0,0,0)};
            pdfSearchPrev.Click+=delegate {StepPdfSearch(-1);};
            pdfSearchNext.Click+=delegate {StepPdfSearch(1);};
            pdfSearchByName=new Button {Content=I18n.T("按檔名找圖…"),Padding=new Thickness(7,3,7,3),Margin=new Thickness(6,0,0,0),Visibility=Visibility.Collapsed};
            pdfSearchByName.Click+=delegate {ClosePdfSearch(false);OpenFileSearch();};
            controls.Children.Add(pdfSearchPrev);controls.Children.Add(pdfSearchNext);controls.Children.Add(pdfSearchByName);
            DockPanel.SetDock(controls,Dock.Bottom);layout.Children.Add(controls);

            pdfSearchResults=new ListBox {MaxHeight=310,HorizontalContentAlignment=HorizontalAlignment.Stretch};
            System.Windows.Automation.AutomationProperties.SetName(pdfSearchResults,I18n.T("PDF 搜尋結果"));
            ScrollViewer.SetCanContentScroll(pdfSearchResults,true);
            ScrollViewer.SetHorizontalScrollBarVisibility(pdfSearchResults,ScrollBarVisibility.Disabled);
            VirtualizingPanel.SetVirtualizationMode(pdfSearchResults,VirtualizationMode.Recycling);
            pdfSearchResults.ItemTemplate=PdfSearchTemplate();
            pdfSearchResults.PreviewMouseLeftButtonUp+=(sender,e)=>{
                var row=ItemsControl.ContainerFromElement(pdfSearchResults,e.OriginalSource as DependencyObject) as ListBoxItem;
                if(row!=null)JumpToPdfSearchResult(row.Content as PdfSearchRow);
            };
            layout.Children.Add(pdfSearchResults);
            pdfSearchHost.Children.Add(pdfSearchPanel);Panel.SetZIndex(pdfSearchPanel,37);
            ClearPdfSearchResults();
        }

        sealed class PdfSearchRow {
            public PdfSearchMatch Match;
            public string Heading {get{return I18n.F("第 {0} 頁 · {1} 處",Match.Page,Match.Count.ToString("N0"));}}
            public Brush Highlight {get{return PdfKeywordOverlay.ColorFor(Match.Term);}}
            public string Before {get{return Match.Snippet.Substring(0,Match.SnippetMatchStart);}}
            public string Keyword {get{return Match.Snippet.Substring(Match.SnippetMatchStart,Match.SnippetMatchLength);}}
            public string After {get{return Match.Snippet.Substring(Match.SnippetMatchStart+Match.SnippetMatchLength);}}
        }

        static DataTemplate PdfSearchTemplate() {
            var row=new FrameworkElementFactory(typeof(StackPanel));
            row.SetValue(FrameworkElement.MarginProperty,new Thickness(0,3,0,3));
            var title=new FrameworkElementFactory(typeof(TextBlock));
            title.SetValue(TextBlock.FontWeightProperty,FontWeights.SemiBold);
            title.SetBinding(TextBlock.TextProperty,new Binding("Heading"));
            row.AppendChild(title);
            var snippet=new FrameworkElementFactory(typeof(TextBlock));
            snippet.SetValue(TextBlock.TextWrappingProperty,TextWrapping.Wrap);
            snippet.SetValue(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);
            snippet.SetValue(FrameworkElement.MaxHeightProperty,54.0);
            foreach(string part in new[]{"Before","Keyword","After"}) {
                var run=new FrameworkElementFactory(typeof(Run));
                run.SetBinding(Run.TextProperty,new Binding(part) {Mode=BindingMode.OneWay});
                if(part=="Keyword") {
                    run.SetBinding(Run.BackgroundProperty,new Binding("Highlight"));
                    run.SetValue(Run.ForegroundProperty,Brushes.Black);
                    run.SetValue(Run.FontWeightProperty,FontWeights.SemiBold);
                }
                snippet.AppendChild(run);
            }
            row.AppendChild(snippet);
            return new DataTemplate {VisualTree=row};
        }

        void SizePdfSearchPanel() {
            if(pdfSearchPanel==null)return;
            pdfSearchPanel.Width=Math.Min(390,Math.Max(0,pdfSearchHost.ActualWidth-16));
            pdfSearchPanel.MaxHeight=Math.Max(0,pdfSearchHost.ActualHeight-16);
        }

        void UsePdfSearchDocument(string document) {
            if(String.Equals(document,pdfSearchDocument,StringComparison.OrdinalIgnoreCase))return;
            ResetPdfSearch();
            pdfSearchDocument=document;
        }

        void OpenPdfSearch(string document) {
            if(fileBusy||restoringWork||benchmarking)return;
            CloseFileSearch(false);
            UsePdfSearchDocument(document);
            if(pdfSearchPanel==null)InitializePdfSearch();
            if(pdfTextSearch!=null&&!pdfTextSearch.IsCurrent) {pdfTextSearch=null;ClearPdfSearchResults();}
            StopSequentialHold();StopRandomHold();StopSlideshow();CancelSelectionGesture();
            pdfSearchPanel.FlowDirection=UiFlowDirection;
            SizePdfSearchPanel();
            pdfSearchPanel.Visibility=Visibility.Visible;
            pdfSearchBox.Focus();pdfSearchBox.SelectAll();
        }

        void FocusPdfViewer() {
            if(stripMode)stripSurface.Focus();else surface.Focus();
        }

        void ClosePdfSearch(bool focusViewer) {
            if(!PdfSearchOpen)return;
            pdfSearchPanel.Visibility=Visibility.Collapsed;
            if(focusViewer)FocusPdfViewer();
        }

        void CancelPdfSearch() {
            var job=pdfSearchJob;
            pdfSearchJob=null;
            if(job!=null)job.Cancel();
        }

        void ClearPdfSearchResults() {
            CancelPdfSearch();
            pdfSearchQuery=null;pdfSearchRevealPath=null;
            pdfSearchHitPages.Clear();
            foreach(var task in stripHitJobs.Values)task.Cancel();
            stripHitJobs.Clear();stripHitGeometry.Clear();
            if(pdfSearchLegend!=null)pdfSearchLegend.Children.Clear();
            if(stripMode&&stripSurface!=null)stripSurface.InvalidateVisual();
            ClearPdfSearchBoxes();
            if(pdfSearchPanel==null)return;
            pdfSearchResults.Items.Clear();
            pdfSearchByName.Visibility=Visibility.Collapsed;
            pdfSearchPrev.IsEnabled=pdfSearchNext.IsEnabled=false;
            pdfSearchStatus.Text=I18n.T("輸入關鍵字並按 Enter 搜尋。");
        }

        void ResetPdfSearch() {
            ClosePdfSearch(PdfSearchOpen&&pdfSearchPanel.IsKeyboardFocusWithin);
            ClearPdfSearchResults();
            if(pdfSearchBox!=null)pdfSearchBox.Clear();
            if(pdfTextSearch!=null)loader.SetSearchDocument(null);
            pdfTextSearch=null;pdfSearchDocument=null;
            pdfJumpBack.Clear();pdfJumpForward.Clear();
        }

        void RefreshPdfSearchLanguage() {
            if(pdfSearchPanel==null)return;
            ClosePdfSearch(true);
            ClearPdfSearchResults();
            pdfSearchHost.Children.Remove(pdfSearchPanel);
            pdfSearchPanel=null;pdfSearchBox=null;pdfSearchResults=null;
        }

        async void RunPdfSearch() {
            if(!PdfSearchOpen||fileBusy||restoringWork||benchmarking)return;
            string query=pdfSearchBox.Text.Trim();
            ClearPdfSearchResults();
            if(new PdfTerms(query).Words.Length==0||!IsPdfPageOf(current,pdfSearchDocument))return;
            if(pdfTextSearch==null||!pdfTextSearch.IsCurrent)pdfTextSearch=new PdfTextSearch(pdfSearchDocument,loader);
            var source=pdfTextSearch;
            var job=new CancellationTokenSource();
            pdfSearchQuery=query;
            pdfSearchJob=job;
            pdfSearchStatus.Text=I18n.T("正在搜尋…");
            IProgress<PdfSearchProgress> updates=new Progress<PdfSearchProgress>(data=>{
                if(ReferenceEquals(pdfSearchJob,job))ShowPdfSearchProgress(data);
            });
            try {await Task.Run(()=>source.Scan(query,job.Token,updates.Report),job.Token);}
            catch(OperationCanceledException) {}
            catch(Exception ex) {
                if(ReferenceEquals(pdfSearchJob,job)) {
                    ClearPdfSearchResults();
                    pdfSearchStatus.Text=I18n.T("無法讀取這份 PDF 的文字層。");
                    AppLog.Write("PDF search","Could not read the PDF text layer",ex);
                }
            } finally {
                if(ReferenceEquals(pdfSearchJob,job))pdfSearchJob=null;
                job.Dispose();
            }
        }

        void ShowPdfSearchProgress(PdfSearchProgress data) {
            foreach(var match in data.Matches) {
                pdfSearchHitPages.Add(match.Entry);
                pdfSearchResults.Items.Add(new PdfSearchRow {Match=match});
            }
            UpdatePdfSearchBoxes();
            var words=new PdfTerms(pdfSearchQuery).Words;
            pdfSearchLegend.Children.Clear();
            if(words.Length>1)for(int i=0;i<words.Length;i++) {
                var chip=new TextBlock {Text=words[i]+" × "+data.Counts[i],Background=PdfKeywordOverlay.ColorFor(i),
                    Foreground=Brushes.Black,Padding=new Thickness(4,1,4,1),Margin=new Thickness(0,4,5,0)};
                pdfSearchLegend.Children.Add(chip);
            }
            if(stripMode)stripSurface.InvalidateVisual();
            bool found=data.HitPages>0;
            pdfSearchPrev.IsEnabled=pdfSearchNext.IsEnabled=found;
            string status=I18n.F("找到 {0} 頁、{1} 處",data.HitPages.ToString("N0"),data.Hits.ToString("N0"));
            if(data.Scanned<data.Total)status+=" · "+I18n.F("已搜尋 {0} / {1} 頁",data.Scanned,data.Total);
            else {
                if(!data.HasText&&data.Unreadable==0)pdfSearchByName.Visibility=Visibility.Visible;
                if(!found&&data.Unreadable==data.Total&&data.Total>0)status=I18n.T("無法讀取這份 PDF 的文字層。");
                else if(!found)status=I18n.T(data.HasText||data.Unreadable>0?"找不到符合的原文。":"這份 PDF 沒有可擷取的文字。");
                if(data.Unreadable>0)status+=" · "+I18n.F("{0} 頁無法讀取",data.Unreadable);
            }
            pdfSearchStatus.Text=status;
        }

        void JumpToPdfSearchResult(PdfSearchRow row) {
            if(row==null)return;
            if(pdfTextSearch==null||!pdfTextSearch.IsCurrent) {
                ClearPdfSearchResults();
                Notice(I18n.T("PDF 已變更，請重新搜尋。"));
                return;
            }
            pdfSearchResults.SelectedItem=row;
            if(PdfSearchOpen)pdfSearchResults.ScrollIntoView(row);
            pdfSearchRevealPath=row.Match.Entry;
            if(JumpToPdfEntry(pdfSearchDocument,row.Match.Entry,true))UpdatePdfSearchBoxes();
            else pdfSearchRevealPath=null;
        }

        Rect[] PdfSearchBoxesFor(string entry) {
            return entry!=null&&String.Equals(entry,pdfSearchBoxPath,StringComparison.OrdinalIgnoreCase)?pdfSearchBoxes:null;
        }

        void InvalidatePdfSearchBoxes() {
            if(stripMode&&stripSurface!=null)stripSurface.InvalidateVisual();
            else surface.InvalidateVisual();
        }

        void ClearPdfSearchBoxes() {
            if(pdfSearchBoxJob!=null) {pdfSearchBoxJob.Cancel();pdfSearchBoxJob=null;}
            bool wasVisible=pdfSearchBoxes!=null&&pdfSearchBoxes.Length>0;
            pdfSearchBoxPath=null;pdfSearchBoxes=null;pdfSearchColors=null;
            if(wasVisible)InvalidatePdfSearchBoxes();
        }

        async void UpdatePdfSearchBoxes() {
            if(pdfSearchRevealPath!=null&&!String.Equals(current,pdfSearchRevealPath,StringComparison.OrdinalIgnoreCase))pdfSearchRevealPath=null;
            if(current==null||!pdfSearchHitPages.Contains(current)) {ClearPdfSearchBoxes();return;}
            if(String.Equals(current,pdfSearchBoxPath,StringComparison.OrdinalIgnoreCase)) {RevealPdfSearchBox();return;}
            ClearPdfSearchBoxes();
            pdfSearchBoxPath=current;
            var source=pdfTextSearch;
            string query=pdfSearchQuery;
            int page=PdfTextSearch.PageNumber(current);
            var job=new CancellationTokenSource();
            pdfSearchBoxJob=job;
            try {
                var colors=new List<int>();
                var boxes=await Task.Run(()=>source.IsCurrent?PdfTraditional.ReadSearchBoxes(source.Path,page,query,job.Token,colors):new Rect[0],job.Token);
                if(!ReferenceEquals(job,pdfSearchBoxJob)||!source.IsCurrent)return;
                pdfSearchBoxes=boxes;pdfSearchColors=colors.ToArray();
                RevealPdfSearchBox();
                InvalidatePdfSearchBoxes();
            } catch(OperationCanceledException) {}
            catch(Exception ex) {
                if(ReferenceEquals(job,pdfSearchBoxJob))AppLog.Write("PDF search","Could not locate search results on the page",ex);
            } finally {
                if(ReferenceEquals(job,pdfSearchBoxJob))pdfSearchBoxJob=null;
                job.Dispose();
            }
        }

        // Neighboring visible pages also keep their marks. Release geometry as they leave.
        void TrimStripHits(int first,int last) {
            if(stripHitJobs.Count==0&&stripHitGeometry.Count==0)return;
            var keep=new HashSet<string>(PicturePath.Comparer);
            for(int i=first;i<=last&&i<files.Length;i++)if(i>=0)keep.Add(files[i]);
            foreach(var key in new List<string>(stripHitGeometry.Keys))if(!keep.Contains(key))stripHitGeometry.Remove(key);
            foreach(var key in new List<string>(stripHitJobs.Keys))if(!keep.Contains(key)){
                stripHitJobs[key].Cancel();stripHitJobs.Remove(key);
            }
        }
        void DrawStripHits(DrawingContext dc,Rect rect,string path) {
            if(!pdfSearchHitPages.Contains(path))return;
            if(path==pdfSearchBoxPath&&pdfSearchBoxes!=null) {
                PdfKeywordOverlay.Draw(dc,rect,pdfSearchBoxes,1,pdfSearchColors);return;
            }
            Tuple<Rect[],int[]> cached;
            if(stripHitGeometry.TryGetValue(path,out cached))PdfKeywordOverlay.Draw(dc,rect,cached.Item1,1,cached.Item2);
            else if(path!=pdfSearchBoxPath&&!stripHitJobs.ContainsKey(path))LoadStripHits(path);
        }
        async void LoadStripHits(string path) {
            var job=new CancellationTokenSource();
            stripHitJobs[path]=job;
            var source=pdfTextSearch;
            var query=pdfSearchQuery;
            var colors=new List<int>();
            try {
                var boxes=await Task.Run(()=>PdfTraditional.ReadSearchBoxes(source.Path,PdfTextSearch.PageNumber(path),query,job.Token,colors),job.Token);
                if(job.IsCancellationRequested||!stripMode||!source.IsCurrent)return;
                stripHitGeometry[path]=Tuple.Create(boxes,colors.ToArray());
                stripSurface.InvalidateVisual();
            }catch(OperationCanceledException){}
            catch(Exception ex){AppLog.Write("PDF search",ex.Message);}
            finally {if(!job.IsCancellationRequested)stripHitJobs.Remove(path);job.Dispose();}
        }

        void RevealPdfSearchBox() {
            if(pdfSearchRevealPath==null||pdfSearchBoxes==null||pdfSearchBoxes.Length==0||
                !String.Equals(current,pdfSearchRevealPath,StringComparison.OrdinalIgnoreCase))return;
            var stripPicture=stripMode?StripCurrentPicture():null;
            if(stripMode?stripPicture==null:!HasPresentedView)return;
            pdfSearchRevealPath=null;
            var box=pdfSearchBoxes[0];
            double x=box.X+box.Width/2,y=box.Y+box.Height/2;
            if(stripMode) {
                double vh=StripViewportHeight(),vw=StripViewportWidth();
                // Match StripTransform: page rotation first, then a horizontal mirror.
                var point=RotatePagePoint(new Point(x,y),90*ViewTurns(current));
                x=stripMirrors.Contains(current)?1-point.X:point.X;
                y=point.Y;
                UpdateStripAspect(index,stripPicture,vh);
                double hitY=stripPlan.TopOf(index)+y*stripPlan.HeightOf(index)-stripScrollY;
                if(hitY<24||hitY>vh-24) {
                    StopStripAnimation();
                    stripScrollY=stripTargetScrollY=stripPlan.ScrollForPageCenter(index,y,vh);
                    stripPdfPageJump=true;
                    UpdateReadingProgress();
                }
                double width=stripPlan.WidthOf(index);
                double hitX=(vw-width)/2+x*width+StripItemPan(current,width,vw);
                if(hitX<24||hitX>vw-24)RememberPdfPan(width,vw,StripPlan.PanForPageCenter(x,width,vw));
                RequestStripWindow(true);
                stripSurface.InvalidateVisual();
            } else if(gridSide==1&&viewLock==null&&!surface.FitMode) {
                var matrix=Matrix.Identity;
                matrix.Rotate(surface.Rotation);
                if(surface.FlipHorizontal)matrix.Scale(-1,1);
                var offset=matrix.Transform(new Vector((x-0.5)*surface.Picture.Width*surface.Zoom,(y-0.5)*surface.Picture.Height*surface.Zoom));
                var hit=offset+surface.Pan;
                double px=Math.Abs(hit.X)>surface.ActualWidth/2-24?-offset.X:surface.Pan.X;
                double py=Math.Abs(hit.Y)>surface.ActualHeight/2-24?-offset.Y:surface.Pan.Y;
                if(px!=surface.Pan.X||py!=surface.Pan.Y) {
                    StopPdfPageScroll();
                    surface.Pan=new Vector(px,py);
                    surface.Refresh();
                    QueuePdfZoomRender();
                }
            }
        }

        // Set only while dispatching an explicit next / previous hit. Do not
        // remember the query, predict on typing, or scan the disk for entries.
        string nextSearchPage;
        // The results panel lists the whole document. Only a filtered-out hit
        // needs an index of the current list to skip a potentially long gap.
        int ReachablePdfHit(int row,int delta,ref HashSet<string> visible) {
            int count=pdfSearchResults.Items.Count;
            for(int i=0;i<count;i++,row=(row+delta+count)%count) {
                string entry=((PdfSearchRow)pdfSearchResults.Items[row]).Match.Entry;
                if(!IsPdfPageOf(entry,pdfSearchDocument))continue;
                if(visible==null) {
                    if(Array.IndexOf(files,entry)>=0)return row;
                    visible=new HashSet<string>(files,StringComparer.OrdinalIgnoreCase);
                }
                if(visible.Contains(entry))return row;
            }
            return -1;
        }
        void StepPdfSearch(int delta) {
            int count=pdfSearchResults.Items.Count;
            if(count==0)return;
            int page=PdfTextSearch.PageNumber(current);
            int row=delta>0?0:count-1;
            while(row>=0&&row<count) {
                int candidate=((PdfSearchRow)pdfSearchResults.Items[row]).Match.Page;
                if(delta>0?candidate>page:candidate<page)break;
                row+=delta;
            }
            if(row<0||row>=count)row=delta>0?0:count-1;
            HashSet<string> visible=null;
            row=ReachablePdfHit(row,delta,ref visible);
            if(row<0) {Notice(I18n.T("這一頁不在目前的瀏覽清單。"));return;}
            var target=(PdfSearchRow)pdfSearchResults.Items[row];
            if(count>1&&!stripMode&&gridSide==1&&settings.PdfScreenLimit>0) {
                int next=ReachablePdfHit((row+delta+count)%count,delta,ref visible);
                if(next>=0&&next!=row)nextSearchPage=((PdfSearchRow)pdfSearchResults.Items[next]).Match.Entry;
            }
            try {JumpToPdfSearchResult(target);}
            finally {nextSearchPage=null;}
        }

        bool HandlePdfSearchKey(KeyEventArgs e) {
            if(menuActive||fileBusy||restoringWork||benchmarking)return false;
            var modifiers=Keyboard.Modifiers;
            if(PdfSearchOpen&&modifiers==ModifierKeys.None&&e.Key==Key.Escape) {ClosePdfSearch(true);e.Handled=true;return true;}
            if(!IsPdfPageOf(current,pdfSearchDocument)&&!PdfSearchOpen)return false;
            Key key=EventKey(e);
            if(modifiers==ModifierKeys.Alt&&(key==Key.Left||key==Key.Right)) {
                if(!e.IsRepeat)StepPdfJumpHistory(key==Key.Right);
                e.Handled=true;return true;
            }
            if(e.Key==Key.F3&&(modifiers==ModifierKeys.None||modifiers==ModifierKeys.Shift)&&pdfSearchResults!=null&&pdfSearchResults.Items.Count>0) {
                if(!e.IsRepeat)StepPdfSearch(modifiers==ModifierKeys.Shift?-1:1);
                e.Handled=true;return true;
            }
            if(!PdfSearchOpen||!pdfSearchPanel.IsKeyboardFocusWithin)return false;
            if(e.Key==Key.F&&modifiers==ModifierKeys.Control) {pdfSearchBox.Focus();pdfSearchBox.SelectAll();e.Handled=true;}
            else if((e.Key==Key.Down||e.Key==Key.Up)&&modifiers==ModifierKeys.None&&pdfSearchBox.IsKeyboardFocused&&pdfSearchResults.Items.Count>0) {
                pdfSearchResults.SelectedIndex=e.Key==Key.Down?0:pdfSearchResults.Items.Count-1;
                pdfSearchResults.ScrollIntoView(pdfSearchResults.SelectedItem);
                pdfSearchResults.Focus();e.Handled=true;
            }
            else if(e.Key==Key.Enter&&modifiers==ModifierKeys.None&&pdfSearchBox.IsKeyboardFocused) {
                if(!e.IsRepeat)RunPdfSearch();e.Handled=true;
            } else if(e.Key==Key.Enter&&modifiers==ModifierKeys.None&&pdfSearchResults.IsKeyboardFocusWithin) {
                if(!e.IsRepeat)JumpToPdfSearchResult(pdfSearchResults.SelectedItem as PdfSearchRow);e.Handled=true;
            }
            return true;
        }

        int PdfCatalogPageCount(string document) {
            int count=0;
            foreach(string entry in catalogFiles)
                if(IsPdfPageOf(entry,document))count=Math.Max(count,PdfTextSearch.PageNumber(entry));
            return count;
        }

        static int PdfJumpPageNumber(string value,int count) {
            value=value.Trim();
            bool percent=value.EndsWith("%",StringComparison.Ordinal)||value.EndsWith("％",StringComparison.Ordinal);
            int number;
            if(!Int32.TryParse(percent?value.Substring(0,value.Length-1):value,NumberStyles.Integer,CultureInfo.CurrentCulture,out number))return 0;
            if(percent)return number>=0&&number<=100?ListNavigation.AtPercent(count,number)+1:0;
            return number>=1&&number<=count?number:0;
        }

        void JumpToPdfPage(string document,int page) {
            UsePdfSearchDocument(document);
            string entry=Array.Find(files,path=>IsPdfPageOf(path,document)&&PdfTextSearch.PageNumber(path)==page);
            JumpToPdfEntry(document,entry,true);
        }

        bool JumpToPdfEntry(string document,string entry,bool remember) {
            if(fileBusy||restoringWork||benchmarking||!IsPdfPageOf(current,document))return false;
            int next=entry==null?-1:Array.FindIndex(files,path=>String.Equals(path,entry,StringComparison.OrdinalIgnoreCase));
            if(next<0) {Notice(I18n.T("這一頁不在目前的瀏覽清單。"));return false;}
            if(remember&&!String.Equals(current,entry,StringComparison.OrdinalIgnoreCase)) {
                RememberPdfJump(pdfJumpBack,current);
                pdfJumpForward.Clear();
            }
            StopSequentialHold();StopRandomHold();StopSlideshow();
            if(stripMode)StripJumpToIndex(next);
            else {
                JumpTo(next,alignPage:true,activateOrder:false,applyRotationFilter:false);
                if(gridSide>1)SetGridFocus(PageSlot(index),waitForPage:!PagePresented);
            }
            FocusPdfViewer();
            return true;
        }

        static void RememberPdfJump(List<string> history,string entry) {
            history.Add(entry);
            if(history.Count>100)history.RemoveAt(0);
        }

        bool StepPdfJumpHistory(bool forward) {
            if(!IsPdfPageOf(current,pdfSearchDocument))return false;
            var from=forward?pdfJumpForward:pdfJumpBack;
            var to=forward?pdfJumpBack:pdfJumpForward;
            while(from.Count>0) {
                string entry=from[from.Count-1],previous=current;
                from.RemoveAt(from.Count-1);
                if(String.Equals(entry,previous,StringComparison.OrdinalIgnoreCase))continue;
                if(JumpToPdfEntry(pdfSearchDocument,entry,false)) {RememberPdfJump(to,previous);return true;}
            }
            return false;
        }
    }

    static class PdfKeywordOverlay {
        static readonly Brush[] palette={Brushes.Gold,Brushes.LightGreen,Brushes.LightSkyBlue,Brushes.Orange,Brushes.Plum,Brushes.LightPink};
        public static Brush ColorFor(int i){return palette[i%palette.Length];}

        static Brush FrozenBrush(Color color) {
            var brush=new SolidColorBrush(color);brush.Freeze();return brush;
        }

        public static void Draw(DrawingContext dc,Rect page,Rect[] boxes,double scale,int[] colors) {
            if(boxes==null||boxes.Length==0||scale<=0)return;
            double inset=0.6/scale;
            dc.PushClip(new RectangleGeometry(page));
            int i=0;
            var outlines=new Pen[palette.Length];var fills=new Brush[palette.Length];
            foreach(var box in boxes) {
                int k=colors==null?0:colors[i++]%palette.Length;
                if(outlines[k]==null) {
                    Color c=((SolidColorBrush)palette[k]).Color;
                    fills[k]=FrozenBrush(Color.FromArgb(42,c.R,c.G,c.B));
                    outlines[k]=new Pen(k==0?FrozenBrush(Color.FromRgb(239,170,0)):palette[k],1.2/scale);
                }
                var fill=fills[k];var outline=outlines[k];
                var rect=new Rect(page.X+box.X*page.Width,page.Y+box.Y*page.Height,box.Width*page.Width,box.Height*page.Height);
                if(rect.Width>2*inset&&rect.Height>2*inset) {
                    rect.Inflate(-inset,-inset);
                    dc.DrawRectangle(fill,outline,rect);
                } else dc.DrawRectangle(fill,null,rect);
            }
            dc.Pop();
        }
    }
}
