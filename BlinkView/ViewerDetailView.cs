using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace BlinkView {
    sealed partial class Viewer {
        // Both registration and completion run on the window dispatcher.
        sealed class SaveLifetime {
            int active;
            TaskCompletionSource<bool> drained;
            public bool Busy {get{return active!=0;}}
            public Task Completion {get{return drained.Task;}}
            public void Enter(){if(active++==0)drained=new TaskCompletionSource<bool>();}
            public void Leave(){if(--active==0)drained.TrySetResult(true);}
        }
        readonly SaveLifetime pendingCopies=new SaveLifetime();
        readonly MenuItem detailOption=new MenuItem {Visibility=Visibility.Collapsed};
        Grid detailHost;
        sealed class DetailInputLayer : Grid {
            public Func<Point,bool> Accept;
            protected override HitTestResult HitTestCore(PointHitTestParameters hit) {
                return Accept(hit.HitPoint)?new PointHitTestResult(this,hit.HitPoint):null;
            }
        }
        DetailInputLayer detailPicker;
        Border detailBar;
        DockPanel detailDock;
        ScrollViewer detailShelf;
        UniformGrid detailResults;
        readonly TextBlock[] detailChoiceLabels=new TextBlock[8];
        TextBlock detailMotionInfo,detailNoiseHint,detailGalleryHint;
        Button detailCloseButton;
        WrapPanel detailGroups;
        Thickness detailPriorMargin;
        int[][] detailPresets;
        int detailMode;
        Button detailScopeButton,detailCompareButton,detailSaveButton,detailSaveMore,detailMotionButton,detailClearMotion;
        Slider detailNoise;
        PluginEntry detailProvider;
        DetailViewPlugin.AdvancedRender detailRenderer=DetailViewPlugin.Apply;
        int[] detailLevels;
        string detailPathActive;
        BitmapSource detailSource,detailTile;
        Int32Rect detailTileRect;
        Rect detailRegion=Rect.Empty,detailDrag=Rect.Empty;
        Point detailStart,detailEnd;
        Matrix detailPlacement;
        Vector detailMotion;
        enum DetailGesture { Create, Move, Resize, Motion }
        DetailGesture detailGesture;
        Point detailAnchor;
        bool detailPickOnly,detailOriginal,detailSelecting,detailDragging,detailMatrixReady,detailDrawingMotion,detailDirty;
        CancellationTokenSource detailLife,detailPaint,detailExport;
        readonly DispatcherTimer detailDebounce=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(90)};
        bool DetailSingleImage {get{return gridSide==1&&!stripMode&&!IsAnimationActive&&current!=null&&!PdfSource.IsEntry(current);}}
        bool CanOpenDetailView {get{return DetailSingleImage&&HasPresentedView&&!cropActive&&DetailViewPlugin.Render!=null;}}

        void InitializeDetailView(Grid stage) {
            detailHost=stage;
            stage.SizeChanged+=delegate {LayoutDetailShelf();};
            detailDebounce.Tick+=delegate {detailDebounce.Stop();surface.InvalidateVisual();};
            Closed+=delegate {CloseDetailView();};
        }
        Button DetailButton(Panel row,string label,Action action) {
            var button=MakeCropButton(label,null);
            button.IsEnabledChanged+=delegate {button.Opacity=button.IsEnabled?1:0.48;};
            button.Click+=delegate {action();};
            row.Children.Add(button);return button;
        }
        void DetailChoices(Button anchor,string[] labels,int selected,Action<int> choose) {
            var menu=new ContextMenu {FlowDirection=UiFlowDirection,PlacementTarget=anchor,Placement=PlacementMode.Bottom};
            for(int i=0;i<labels.Length;i++) {
                int n=i;
                var item=new MenuItem {Header=labels[i],IsChecked=n==selected};
                item.Click+=delegate {choose(n);};menu.Items.Add(item);
            }
            menu.IsOpen=true;
        }
        void CreateDetailControls() {
            detailPicker=new DetailInputLayer {Background=Brushes.Transparent,Visibility=Visibility.Collapsed,Cursor=Cursors.Cross};
            detailPicker.Accept=p=>detailSelecting||detailDragging||HitDetailRegion(detailPicker.TranslatePoint(p,surface));
            detailHost.Children.Add(detailPicker);Panel.SetZIndex(detailPicker,80);
            detailPicker.MouseLeftButtonDown+=delegate(object sender,MouseButtonEventArgs e) {
                if(StartDetailDrag(e.GetPosition(surface)))e.Handled=true;
            };
            detailPicker.MouseMove+=delegate(object sender,MouseEventArgs e) {
                if(!detailDragging){detailPicker.Cursor=detailSelecting?Cursors.Cross:DetailCorner(e.GetPosition(surface))>=0?Cursors.Cross:Cursors.SizeAll;return;}
                detailDrag=DetailDragBounds(e.GetPosition(surface));surface.InvalidateVisual();e.Handled=true;
            };
            detailPicker.MouseLeftButtonUp+=delegate(object sender,MouseButtonEventArgs e) {
                if(!detailDragging)return;
                Rect region=DetailDragBounds(e.GetPosition(surface));
                e.Handled=true;FinishDetailPick(region);
            };
            detailPicker.MouseWheel+=delegate(object sender,MouseWheelEventArgs e) {
                if(!detailDragging&&!detailSelecting&&surface.WheelInput!=null)surface.WheelInput(e);
            };
            detailPicker.LostMouseCapture+=delegate {if(detailDragging)CancelDetailPick();};
            var pane=new StackPanel();
            var row=new WrapPanel();
            bool official=detailProvider==null;
            detailScopeButton=DetailButton(row,"",()=>DetailChoices(detailScopeButton,new[]{I18n.T("全圖"),I18n.T("框選細節區域…")},detailRegion.IsEmpty?0:1,n=>{
                if(n==1)BeginDetailPick();else UseFullDetailImage();
            }));
            detailCompareButton=DetailButton(row,"",()=>{detailOriginal=!detailOriginal;RefreshDetailControls();surface.InvalidateVisual();});
            if(official)detailResetButton=DetailButton(row,I18n.T("全部重設"),ResetDetailEffects);

            // The close target never joins the wrapping row, even with long translations.
            var commands=new DockPanel {FlowDirection=FlowDirection.LeftToRight};
            row.FlowDirection=UiFlowDirection;
            detailCloseButton=DetailButton(commands,"×",CloseDetailView);
            detailCloseButton.ToolTip=I18n.T("關閉");
            System.Windows.Automation.AutomationProperties.SetName(detailCloseButton,I18n.T("關閉"));
            detailCloseButton.VerticalAlignment=VerticalAlignment.Top;
            detailCloseButton.Padding=new Thickness(7,0,7,2);detailCloseButton.FontSize=21;
            DockPanel.SetDock(detailCloseButton,Dock.Right);commands.Children.Add(row);

            detailResults=new UniformGrid {Columns=4,Rows=2,MaxWidth=480,Margin=new Thickness(0,4,0,2)};
            if(official) {
                detailGalleryHint=DetailHint(pane,I18n.T("依照片或選框調整，範例僅供示意。"));
                System.Windows.Automation.AutomationProperties.SetName(detailResults,I18n.T("效果範例"));
                pane.Children.Add(detailResults);
                CreateDetailExamples();
            }
            var actions=new WrapPanel();pane.Children.Add(actions);
            if(official)detailRestoreButton=DetailButton(actions,I18n.T("還原此效果"),()=>LoadDetailChoice(detailMode,true));
            detailSaveButton=DetailButton(actions,I18n.T("另存增強副本…"),()=>SaveDetailCopy(false));
            detailSaveMore=DetailButton(actions,"▾",()=>DetailChoices(detailSaveMore,new[]{I18n.T("只儲存框選區域…")},-1,n=>SaveDetailCopy(true)));
            detailSaveMore.ToolTip=I18n.T("只儲存框選區域…");
            detailGroups=new WrapPanel();pane.Children.Add(detailGroups);
            if(!official) {
                var labels=detailProvider.sliders??new string[0];
                var group=DetailSection(I18n.T("細節檢視"));
                for(int i=0;i<labels.Length;i++)AddDetailSlider(group,labels[i],i);
            } else {
                bool filters=DetailViewPlugin.HasFilters,recipes=detailLevels.Length==20;
                var tone=DetailSection(I18n.T("明暗與對比"));
                if(recipes) {
                    AddDetailSlider(tone,"亮度",18,100,-100);
                    AddDetailSlider(tone,"伽瑪",16,400,25);
                }
                AddDetailSlider(tone,"明暗細節",0);
                if(filters) {
                    AddDetailSlider(tone,"黑點",8,255);
                    AddDetailSlider(tone,"白點",9,255);
                }
                if(detailLevels.Length>=16)AddDetailSlider(tone,"局部對比",10);
                var color=DetailSection(I18n.T("色彩與色版"));
                if(filters) {
                    var tools=new WrapPanel();color.Children.Add(tools);
                    detailChannelButton=DetailButton(tools,"",()=>DetailChoices(detailChannelButton,
                        Array.ConvertAll(detailChannels,s=>I18n.T(s)),detailLevels[7],SetDetailChannel));
                    detailAutoLevels=DetailCheck(tools,I18n.T("自動拉伸"));
                    detailAutoLevels.Checked+=delegate {if(!syncingDetailFilters)MeasureDetailLevels();};
                    detailAutoLevels.Unchecked+=delegate {
                        if(syncingDetailFilters)return;
                        CancelDetailMeasure();SetDetailRange(0,255);ChangeDetailEffect();
                    };
                    if(recipes) {
                        detailInvert=DetailCheck(tools,I18n.T("反相"));
                        RoutedEventHandler invert=delegate {
                            if(syncingDetailFilters)return;
                            detailLevels[17]=detailInvert.IsChecked==true?1:0;ChangeDetailEffect();
                        };
                        detailInvert.Checked+=invert;detailInvert.Unchecked+=invert;
                    }
                }
                AddDetailSlider(color,"色差強調",1);
                if(detailLevels.Length>=16)AddDetailSlider(color,"色差分離",15);
                var texture=DetailSection(I18n.T("紋理與降噪"));
                AddDetailSlider(texture,"銳利化",2);
                if(filters) {
                    AddDetailSlider(texture,"彩色雜點",4);
                    AddDetailSlider(texture,"亮度顆粒",5);
                }
                var blur=DetailSection(I18n.T("去模糊"));
                if(filters) {
                    DetailHint(blur,I18n.T("失焦與手震擇一使用，後設定的會取代前一個。"));
                    DetailLabel(blur,I18n.T("失焦修復"));
                    DetailHint(blur,I18n.T("對焦不準時，先試 1～2 px。"));
                    AddDetailSlider(blur,"失焦半徑（px）",6,6);
                }
                DetailLabel(blur,I18n.T("手震修復"));
                DetailHint(blur,I18n.T("按下按鈕後，沿同一亮點或筆畫的拖影從頭拖到尾。按 Esc 取消。"));
                var motion=new WrapPanel {Margin=new Thickness(0,5,0,2)};blur.Children.Add(motion);
                detailMotionButton=DetailButton(motion,"",BeginDetailMotion);
                detailMotionButton.FontWeight=FontWeights.SemiBold;
                detailMotionButton.Padding=new Thickness(12,7,12,7);
                detailClearMotion=DetailButton(motion,I18n.T("清除"),()=>{
                    detailMotion=new Vector();ChangeDetailEffect();
                });
                detailClearMotion.ToolTip=I18n.T("清除拖影線");
                detailMotionInfo=DetailHint(blur,"");
                detailNoise=AddDetailSlider(blur,"抑制雜訊",3);
                detailNoiseHint=DetailHint(blur,"");
                if(DetailViewPlugin.HasBlurModels) {
                    detailNaturalBlur=new CheckBox {
                        Content=I18n.T("自然去模糊（高斯反卷積＋無鬼影手震）"),IsChecked=true,
                        Foreground=Brushes.White,Margin=new Thickness(0,6,0,2)
                    };
                    detailBlurModel=1;
                    detailNaturalBlur.Checked+=delegate {detailBlurModel=1;ChangeDetailEffect();};
                    detailNaturalBlur.Unchecked+=delegate {detailBlurModel=0;ChangeDetailEffect();};
                    blur.Children.Add(detailNaturalBlur);
                }
            }
            var background=ColorBrush(26,32,42);
            detailDock=new DockPanel {Background=background};
            // Keep original/effect comparison and close in reach while scrolling.
            var header=new Border {Child=commands,Background=ColorBrush(35,44,57),Padding=new Thickness(8,6,4,6)};
            DockPanel.SetDock(header,Dock.Top);
            detailBar=new Border {Child=pane,Background=background,Padding=new Thickness(9,3,9,8)};
            detailShelf=new ScrollViewer {Content=detailBar,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Background=background};
            detailDock.Children.Add(header);detailDock.Children.Add(detailShelf);
            detailHost.Children.Add(detailDock);Panel.SetZIndex(detailDock,81);
            detailBar.SizeChanged+=delegate {
                double space=Math.Max(1,detailBar.ActualWidth-19);
                int count=Math.Min(4,Math.Max(1,(int)(space/252)));
                foreach(FrameworkElement section in detailGroups.Children)section.Width=Math.Max(1,Math.Floor(space/count)-8);
            };
        }
        void LayoutDetailShelf() {
            if(detailShelf==null||detailPathActive==null)return;
            bool side=detailHost.ActualWidth>=840;
            double height=Math.Floor(detailHost.ActualHeight*0.48);
            detailDock.HorizontalAlignment=side?HorizontalAlignment.Right:HorizontalAlignment.Stretch;
            detailDock.VerticalAlignment=side?VerticalAlignment.Stretch:VerticalAlignment.Bottom;
            detailDock.Width=side?360:Double.NaN;
            detailDock.Height=side?Double.NaN:height;
            // Leave the whole image accessible, including the right and bottom edges.
            surface.Margin=side?new Thickness(0,0,360,0):new Thickness(0,0,0,height);
        }
        static void DetailLabel(Panel group,string text) {
            group.Children.Add(new TextBlock {Text=text,Foreground=Brushes.White,FontWeight=FontWeights.SemiBold,
                TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,0)});
        }
        static TextBlock DetailHint(Panel group,string text) {
            var hint=new TextBlock {Text=text,Foreground=ColorBrush(190,205,224),FontSize=12,
                TextWrapping=TextWrapping.Wrap,Margin=new Thickness(1,3,1,3)};
            group.Children.Add(hint);return hint;
        }
        StackPanel DetailSection(string caption) {
            var panel=new StackPanel {Margin=new Thickness(4,4,4,0)};
            panel.Children.Add(new TextBlock {Text=caption,Foreground=ColorBrush(134,205,249),FontWeight=FontWeights.SemiBold,
                TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,3,0,2)});
            detailGroups.Children.Add(panel);return panel;
        }
        CheckBox DetailCheck(Panel group,string title) {
            var choice=new CheckBox {Content=title,Foreground=Brushes.White,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(5)};
            group.Children.Add(choice);return choice;
        }
        static readonly string[] detailChannels={"彩色","紅色版","綠色版","藍色版"};
        readonly Slider[] detailFilterSliders=new Slider[20];
        CheckBox detailAutoLevels,detailInvert,detailNaturalBlur;
        volatile int detailBlurModel=1;
        Button detailChannelButton,detailRestoreButton,detailResetButton;
        bool syncingDetailFilters;
        CancellationTokenSource detailMeasure;
        static readonly int[] detailNeutral={0,0,0,50,0,0,0,0,0,255,0,0,0,0,0,0,100,0,0,0};
        static int[] InitialDetailValues(PluginEntry provider) {
            if(provider!=null)return new int[10];
            int count=DetailViewPlugin.HasRecipes?20:DetailViewPlugin.HasVariants?16:10;
            var values=new int[count];Array.Copy(detailNeutral,values,count);
            return values;
        }
        CancellationTokenSource detailAnalysis;

        void CancelDetailAnalysis() {
            if(detailAnalysis==null)return;
            detailAnalysis.Cancel();detailAnalysis=null;
        }
        sealed class DetailChoice {
            public int[] Values;
            public Vector Motion;
            public bool Stretch,Pending;
        }
        DetailChoice[] detailChoices;
        bool DetailGray {get{return detailLevels.Length>=16&&detailLevels[15]>0;}}
        void ClearDetailVariants() {
            CancelDetailAnalysis();
            detailMode=0;detailPresets=null;detailChoices=null;
        }
        int[] DetailRenderSettings() {
            var settings=(int[])detailLevels.Clone();
            if(DetailGray) {
                // Color controls are parked while inspecting the grayscale projection.
                settings[1]=settings[7]=0;
                if(settings.Length==16)settings[10]=0;
            }
            return settings;
        }
        void ResetDetailEffects() {
            if(detailChoices==null)return;
            for(int i=0;i<detailChoices.Length;i++)detailChoices[i]=new DetailChoice();
            ApplyDetailPreset(0,detailPresets[0],new Vector(),false);
        }
        void LoadDetailChoice(int mode,bool restore) {
            if(detailChoices==null||detailPresets[mode]==null)return;
            if(!restore&&mode==detailMode) {
                detailOriginal=false;RefreshDetailControls();surface.InvalidateVisual();return;
            }
            var prior=detailChoices[detailMode];
            prior.Values=(int[])detailLevels.Clone();
            prior.Motion=detailMotion;prior.Stretch=detailAutoLevels!=null&&detailAutoLevels.IsChecked==true;
            prior.Pending=detailMeasure!=null;
            var next=detailChoices[mode];
            if(restore){next.Values=null;next.Motion=new Vector();next.Stretch=next.Pending=false;}
            ApplyDetailPreset(mode,next.Values??detailPresets[mode],next.Motion,next.Stretch);
            if(next.Pending&&next.Stretch)MeasureDetailLevels();
            if(DetailGray)Notice(I18n.T("色差以灰階顯示，明暗不代表原色。"));
        }
        void ApplyDetailPreset(int mode,int[] chosen,Vector motion,bool stretch) {
            CancelDetailMeasure();
            syncingDetailFilters=true;
            try {
                detailMode=mode;detailMotion=motion;
                if(detailAutoLevels!=null)detailAutoLevels.IsChecked=stretch;
                Array.Copy(detailNeutral,detailLevels,detailLevels.Length);
                Array.Copy(chosen,detailLevels,Math.Min(chosen.Length,detailLevels.Length));
                if(detailInvert!=null)detailInvert.IsChecked=detailLevels[17]!=0;
                for(int i=0;i<detailLevels.Length;i++)
                    if(detailFilterSliders[i]!=null)detailFilterSliders[i].Value=detailLevels[i];
            } finally {syncingDetailFilters=false;}
            ChangeDetailEffect();
            detailDebounce.Stop();surface.InvalidateVisual();
        }
        static string DetailModeName(int mode) {
            switch(mode) {
                case 0:return I18n.T("原圖");
                case 1:return I18n.T("智慧增強");
                case 2:return I18n.T("暗部增強");
                case 3:return I18n.T("局部對比");
                case 4:return I18n.T("色差分離");
                case 5:return I18n.T("紋理增強");
                case 6:return I18n.T("銳利化");
                default:return I18n.T("去雜訊");
            }
        }
        bool DetailHasEffect() {
            if(detailProvider!=null||detailMotion.Length>0)return true;
            for(int i=0;i<detailLevels.Length;i++) {
                // Noise suppression by itself, a measured axis and the recipe ID do not change pixels.
                if(i==3||i>=11&&i<=14||i==19)continue;
                if(detailLevels[i]!=detailNeutral[i])return true;
            }
            return false;
        }
        bool DetailEdited(int index) {
            var edit=detailChoices[index];
            bool currentChoice=index==detailMode;
            var values=currentChoice?detailLevels:edit.Values;
            if(values==null)return false;
            if(currentChoice?detailMotion.Length>0||detailAutoLevels!=null&&detailAutoLevels.IsChecked==true:edit.Motion.Length>0||edit.Stretch)return true;
            var preset=detailPresets[index];
            for(int i=0;i<values.Length;i++)if(values[i]!=(i<preset.Length?preset[i]:detailNeutral[i]))return true;
            return false;
        }
        // A single, immutable chart. Source analysis only determines the settings,
        // never which positions exist or what thumbnails are shown.
        void CreateDetailExamples() {
            BitmapSource sheet;
            using(var stream=typeof(Viewer).Assembly.GetManifestResourceStream("BlinkView.DetailExamples.png"))
                sheet=new PngBitmapDecoder(stream,BitmapCreateOptions.None,BitmapCacheOption.OnLoad).Frames[0];
            int w=sheet.PixelWidth/4,h=sheet.PixelHeight/2;
            for(int i=0;i<8;i++) {
                int mode=i;
                string label=DetailModeName(mode);
                var btn=DetailButton(detailResults,label,()=>LoadDetailChoice(mode,false));
                btn.Padding=new Thickness(3,4,3,4);btn.Margin=new Thickness(1);
                ToolTipService.SetShowOnDisabled(btn,true);
                System.Windows.Automation.AutomationProperties.SetName(btn,label);
                var sample=new CroppedBitmap(sheet,new Int32Rect(i%4*w,i/4*h,w,h));sample.Freeze();
                var content=new StackPanel();
                var thumb=new Image {Source=sample,Stretch=Stretch.Uniform,MaxHeight=64};
                RenderOptions.SetBitmapScalingMode(thumb,BitmapScalingMode.HighQuality);
                content.Children.Add(thumb);
                var caption=detailChoiceLabels[i]=new TextBlock {Text=label,TextAlignment=TextAlignment.Center,
                    FontSize=12,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,3,0,0)};
                content.Children.Add(caption);btn.Content=content;
            }
        }
        void UseFullDetailImage() {
            detailPickOnly=false;
            if(detailSelecting)CancelDetailPick();
            // Opening directly in pick mode defers analysis until a scope is chosen.
            if(detailRegion.IsEmpty&&(detailChoices!=null||detailAnalysis!=null))return;
            detailRegion=Rect.Empty;detailPicker.Visibility=Visibility.Collapsed;
            AnalyzeDetailRegion();
        }
        async void AnalyzeDetailRegion() {
            if(detailSource==null)return;
            ResetDetailTile();
            if(detailProvider!=null){RefreshDetailControls();return;}
            CancelDetailMeasure();CancelDetailAnalysis();
            var job=CancellationTokenSource.CreateLinkedTokenSource(detailLife.Token);
            detailAnalysis=job;
            var source=detailSource;
            var selected=DetailPixels(detailRegion.IsEmpty?wholeDetailImage:detailRegion,source);
            detailOriginal=false;detailPresets=null;detailChoices=null;
            RefreshDetailControls();
            var neutral=InitialDetailValues(null);
            try {
                var presets=await Task.Run(()=>DetailViewPlugin.AnalyzeChoices(source,selected,neutral,job.Token),job.Token);
                if(job.IsCancellationRequested)return;
                detailPresets=presets;
            } catch(OperationCanceledException){return;}catch(Exception ex) {
                if(job.IsCancellationRequested)return;
                // Manual controls must remain usable after a failed analysis.
                detailPresets=new int[8][];detailPresets[0]=neutral;
                Notice(ex.GetBaseException().Message);
            } finally {
                if(detailAnalysis==job)detailAnalysis=null;
                job.Dispose();
            }
            detailChoices=new DetailChoice[8];
            for(int i=0;i<8;i++)detailChoices[i]=new DetailChoice();
            int slot=detailPresets[detailMode]!=null?detailMode:0;
            ApplyDetailPreset(slot,detailPresets[slot],new Vector(),false);
        }
        void SetDetailChannel(int channel) {
            detailLevels[7]=channel;
            if(detailAutoLevels.IsChecked==true)MeasureDetailLevels();
            ChangeDetailEffect();
        }
        void ChangeDetailEffect() {
            detailOriginal=false;
            if(detailPaint!=null){detailPaint.Cancel();detailPaint=null;}
            detailDirty=true;detailDebounce.Stop();detailDebounce.Start();
            RefreshDetailControls();surface.InvalidateVisual();
        }
        void CancelDetailMeasure() {
            if(detailMeasure!=null){detailMeasure.Cancel();detailMeasure=null;}
        }
        void SetDetailRange(int black,int white) {
            syncingDetailFilters=true;
            try {detailFilterSliders[8].Value=black;detailFilterSliders[9].Value=white;}
            finally {syncingDetailFilters=false;}
        }
        async void MeasureDetailLevels() {
            CancelDetailMeasure();
            if(detailSource==null||detailAutoLevels==null||detailAutoLevels.IsChecked!=true)return;
            var source=detailSource;int channel=detailLevels[7];
            var area=DetailPixels(detailRegion.IsEmpty?wholeDetailImage:detailRegion,source);
            var job=CancellationTokenSource.CreateLinkedTokenSource(detailLife.Token);detailMeasure=job;
            ChangeDetailEffect();
            try {
                var limits=await Task.Run(()=>DetailViewPlugin.Measure.Value(source,area,channel,job.Token),job.Token);
                if(!job.IsCancellationRequested){SetDetailRange(limits[0],limits[1]);ChangeDetailEffect();}
            } catch(OperationCanceledException){}catch(Exception ex) {
                if(!job.IsCancellationRequested){detailAutoLevels.IsChecked=false;Notice(ex.GetBaseException().Message);}
            } finally {if(detailMeasure==job)detailMeasure=null;job.Dispose();RefreshDetailControls();surface.InvalidateVisual();}
        }
        Slider AddDetailSlider(Panel row,string label,int index,int maximum=100,int minimum=0) {
            var group=new Grid {Margin=new Thickness(0,2,0,2),MinHeight=22};
            group.ColumnDefinitions.Add(new ColumnDefinition {Width=new GridLength(108)});
            group.ColumnDefinitions.Add(new ColumnDefinition());
            group.ColumnDefinitions.Add(new ColumnDefinition {Width=new GridLength(38)});
            var title=new TextBlock {Foreground=Brushes.White,Text=I18n.T(label),TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center};
            var number=new TextBlock {TextAlignment=TextAlignment.Right,VerticalAlignment=VerticalAlignment.Center};
            var slider=new Slider {Minimum=minimum,Maximum=maximum,Value=detailLevels[index],IsSnapToTickEnabled=true,
                TickFrequency=1,VerticalAlignment=VerticalAlignment.Center,FlowDirection=FlowDirection.LeftToRight};
            int neutral=detailProvider==null?detailNeutral[index]:0;
            System.Windows.Automation.AutomationProperties.SetName(slider,title.Text);
            slider.ToolTip=title.ToolTip=I18n.T("雙擊回到中性值");
            slider.PreviewMouseDoubleClick+=delegate(object sender,MouseButtonEventArgs e) {
                if(e.ChangedButton==MouseButton.Left){slider.Value=neutral;e.Handled=true;}
            };
            title.MouseLeftButtonDown+=delegate(object sender,MouseButtonEventArgs e) {
                if(e.ClickCount==2&&slider.IsEnabled){slider.Value=neutral;e.Handled=true;}
            };
            Action update=delegate {
                int value=detailLevels[index];
                number.Text=index==16?(value/100.0).ToString("0.00"):value.ToString();
                number.Foreground=value==neutral?Brushes.LightGray:Brushes.DeepSkyBlue;
                number.FontWeight=value==neutral?FontWeights.Normal:FontWeights.Bold;
            };
            detailFilterSliders[index]=slider;
            slider.ValueChanged+=delegate {
                int value=(int)Math.Round(slider.Value);
                if(!syncingDetailFilters&&(index==8||index==9)) {
                    CancelDetailMeasure();syncingDetailFilters=true;detailAutoLevels.IsChecked=false;syncingDetailFilters=false;
                    value=index==8?Math.Min(value,detailLevels[9]-1):Math.Max(value,detailLevels[8]+1);
                    if(value!=slider.Value){slider.Value=value;return;}
                }
                detailLevels[index]=value;update();
                if(syncingDetailFilters)return;
                if(detailProvider==null&&index==6&&value>0)detailMotion=new Vector();
                if(index==15&&value>0) {
                    CancelDetailMeasure();
                    syncingDetailFilters=true;detailAutoLevels.IsChecked=false;syncingDetailFilters=false;
                }
                ChangeDetailEffect();
            };
            update();Grid.SetColumn(slider,1);Grid.SetColumn(number,2);
            group.Children.Add(title);group.Children.Add(slider);group.Children.Add(number);row.Children.Add(group);return slider;
        }
        static void EnableDetailSlider(Slider slider,bool enabled) {
            slider.IsEnabled=enabled;
            ((FrameworkElement)slider.Parent).Opacity=enabled?1:0.48;
        }
        void RefreshDetailControls() {
            if(detailBar==null)return;
            bool available=detailSource!=null&&!detailSelecting&&!detailDragging&&detailAnalysis==null;
            bool effect=DetailHasEffect();
            if(detailProvider==null) {
                bool ready=detailChoices!=null;
                detailGroups.IsEnabled=ready&&(!detailSelecting||detailDrawingMotion);
                detailResetButton.IsEnabled=detailResults.IsEnabled=available&&ready;
                detailRestoreButton.IsEnabled=available&&ready&&DetailEdited(detailMode);
                detailGalleryHint.Text=detailAnalysis!=null?I18n.T("分析中…"):I18n.T("依照片或選框調整，範例僅供示意。");
                for(int i=0;i<8;i++) {
                    var button=(Button)detailResults.Children[i];
                    bool supported=!ready||detailPresets[i]!=null;
                    bool edited=ready&&supported&&DetailEdited(i);
                    button.IsEnabled=supported;
                    button.Background=i==detailMode?ColorBrush(25,100,148):Brushes.Transparent;
                    button.ToolTip=!supported?(i==4&&detailLevels.Length>=16?I18n.T("此區域沒有足夠的色差。"):
                        I18n.T("更新細節檢視外掛即可使用此效果。")):edited?I18n.T("候選已調整"):null;
                    detailChoiceLabels[i].Text=DetailModeName(i)+(edited?" •":"");
                }
                if(detailChannelButton!=null) {
                    detailChannelButton.IsEnabled=detailAutoLevels.IsEnabled=!DetailGray;
                    detailChannelButton.Content=DetailGray?I18n.T("色差分離"):I18n.T(detailChannels[detailLevels[7]])+" ▾";
                    EnableDetailSlider(detailFilterSliders[1],!DetailGray);
                    if(detailLevels.Length==16)EnableDetailSlider(detailFilterSliders[10],!DetailGray);
                    if(detailLevels.Length>=16) {
                        bool usable=ready&&detailLevels[14]>0;
                        EnableDetailSlider(detailFilterSliders[15],usable);
                        ((FrameworkElement)detailFilterSliders[15].Parent).ToolTip=usable?null:I18n.T("此區域沒有足夠的色差。");
                    }
                }
                bool marked=detailMotion.Length>0,active=marked||detailLevels[6]>0;
                detailMotionButton.Content=detailDrawingMotion?I18n.T("取消畫線"):marked?I18n.T("重畫拖影"):I18n.T("在照片上標記拖影");
                detailMotionButton.Background=detailDrawingMotion?ColorBrush(144,71,53):ColorBrush(19,106,164);
                detailMotionButton.IsEnabled=available||detailDrawingMotion;
                detailClearMotion.IsEnabled=available&&marked;
                detailMotionInfo.Visibility=marked?Visibility.Visible:Visibility.Collapsed;
                if(marked)detailMotionInfo.Text=I18n.F("拖影長度 {0} px · 角度 {1}°",detailMotion.Length.ToString("0.#"),
                    (Math.Round(Math.Atan2(detailMotion.Y,detailMotion.X)*180/Math.PI)+180)%180);
                EnableDetailSlider(detailNoise,active);
                detailNoiseHint.Text=active?I18n.T("調高可減少顆粒和重影，也會減弱修復效果。"):I18n.T("設定失焦半徑或標記拖影後生效。");
            }
            detailScopeButton.Content=I18n.T(detailRegion.IsEmpty?"全圖":"框選區域")+" ▾";
            detailScopeButton.IsEnabled=!detailDrawingMotion;
            detailSaveButton.Content=DetailSaveLabel();
            detailCompareButton.Content=I18n.T(detailOriginal?"看效果":"看原圖");
            detailCompareButton.IsEnabled=available&&effect;
            detailSaveButton.IsEnabled=available&&effect&&detailMeasure==null&&!detailDirty&&detailTile!=null&&!detailOriginal&&detailExport==null;
            detailSaveMore.Visibility=detailRegion.IsEmpty?Visibility.Collapsed:Visibility.Visible;
            detailSaveMore.IsEnabled=detailSaveButton.IsEnabled;
        }
        void OpenDetailView(bool pick) {OpenImageProvider(null,pick);}
        async void OpenImageProvider(PluginEntry entry,bool pick) {
            if(!DetailSingleImage||!HasPresentedView||cropActive)return;
            DetailViewPlugin.AdvancedRender render=entry==null?new DetailViewPlugin.AdvancedRender(delegate(BitmapSource s,Int32Rect o,Int32Rect sel,int[] lv,double dx,double dy,CancellationToken ct) {
                    return DetailViewPlugin.ApplyWithModel(s,o,sel,lv,dx,dy,detailBlurModel,ct);
                }):
                entry.Bind<DetailViewPlugin.AdvancedRender>("RenderAdvanced");
            if(render==null||(entry==null&&!CanOpenDetailView))return;
            if(entry==detailProvider&&detailPathActive==current){if(pick)BeginDetailPick();return;}
            CloseDetailView();HideHoverUi();StopSlideshow();StopSequentialHold();StopRandomHold();
            if(detailProvider!=entry) {
                if(detailBar!=null) {
                    detailHost.Children.Remove(detailDock);detailHost.Children.Remove(detailPicker);detailBar=null;
                    detailInvert=null;
                    detailAutoLevels=null;detailChannelButton=null;
                    Array.Clear(detailFilterSliders,0,detailFilterSliders.Length);
                }
            }
            detailProvider=entry;detailRenderer=render;
            string path=detailPathActive=current;
            var life=new CancellationTokenSource();detailLife=life;
            var token=life.Token;
            var picture=surface.Picture;
            if(detailBar==null) {detailLevels=InitialDetailValues(entry);CreateDetailControls();}
            detailPriorMargin=surface.Margin;LayoutDetailShelf();detailShelf.ScrollToTop();
            detailDock.Visibility=detailBar.Visibility=Visibility.Visible;surface.DrawDetails=DrawDetailView;
            RefreshDetailControls();surface.InvalidateVisual();
            if(pick){detailPickOnly=true;BeginDetailPick();}
            try {
                var source=await Task.Run(()=>{
                    token.ThrowIfCancellationRequested();
                    var full=picture;
                    if(full.PixelWidth!=full.Width||full.PixelHeight!=full.Height) {
                        using(var scope=new ArchiveScope(true,token)) {
                            try {full=Decoder.Read(path,0);}finally {GpuJpeg.ReleaseThread();}
                        }
                    }
                    token.ThrowIfCancellationRequested();
                    if(full.PixelWidth!=full.Width||full.PixelHeight!=full.Height)throw new IOException(I18n.T("無法取得原尺寸圖片。"));
                    BitmapSource bmp=full.ComposeFullBitmap();
                    int rotation=JpegDirectionWriter.RotationBetween(full.Orientation,picture.Orientation);
                    if(rotation!=0)bmp=new TransformedBitmap(bmp,new RotateTransform(rotation));
                    if(bmp.Format!=PixelFormats.Bgra32)bmp=new FormatConvertedBitmap(bmp,PixelFormats.Bgra32,null,0);
                    bmp.Freeze();return bmp;
                },token);
                if(token.IsCancellationRequested)return;
                detailSource=source;
                if(!detailPickOnly)AnalyzeDetailRegion();
                RefreshDetailControls();surface.InvalidateVisual();
            } catch(OperationCanceledException){}catch(Exception ex){if(!token.IsCancellationRequested){CloseDetailView();Notice(ex.GetBaseException().Message);}}
        }
        void BeginDetailPick() {
            detailDrawingMotion=false;StartDetailSelection();Notice(I18n.T("拖曳框選細節，Esc 取消。"));
        }
        void BeginDetailMotion() {
            if(detailDrawingMotion){CancelDetailPick();return;}
            detailPickOnly=false;detailDrawingMotion=true;StartDetailSelection();Notice(I18n.T("沿一道拖影從頭畫到尾，Esc 取消。"));
        }
        void StartDetailSelection() {
            HideHoverUi();detailSelecting=true;detailPicker.Cursor=Cursors.Cross;detailPicker.Visibility=Visibility.Visible;
            RefreshDetailControls();surface.Focus();surface.InvalidateVisual();
        }
        Point DetailPoint(Point view) {var m=detailPlacement;if(!m.HasInverse)return new Point(-1,-1);m.Invert();return m.Transform(view);}
        Point DetailCornerPoint(int id) {
            return new Point((id&1)==0?detailRegion.Left:detailRegion.Right,(id&2)==0?detailRegion.Top:detailRegion.Bottom);
        }
        int DetailCorner(Point view) {
            if(detailRegion.IsEmpty||!detailMatrixReady)return -1;
            int nearest=-1;double distance=9;
            for(int i=0;i<4;i++) {
                double d=(detailPlacement.Transform(DetailCornerPoint(i))-view).Length;
                if(d<=distance){nearest=i;distance=d;}
            }
            return nearest;
        }
        bool HitDetailRegion(Point view) {
            return detailMatrixReady&&!detailRegion.IsEmpty&&(DetailCorner(view)>=0||detailRegion.Contains(DetailPoint(view)));
        }
        bool StartDetailDrag(Point view) {
            Point p=DetailPoint(view);
            if(!detailMatrixReady||detailSource==null)return false;
            if(detailSelecting) {
                if(!wholeDetailImage.Contains(p))return false;
                detailGesture=detailDrawingMotion?DetailGesture.Motion:DetailGesture.Create;
            } else {
                int corner=DetailCorner(view);
                if(corner>=0){detailGesture=DetailGesture.Resize;detailAnchor=DetailCornerPoint(corner^3);}
                else if(!detailRegion.IsEmpty&&detailRegion.Contains(p))detailGesture=DetailGesture.Move;
                else return false;
            }
            detailStart=detailEnd=p;detailDrag=detailGesture==DetailGesture.Create?Rect.Empty:detailRegion;
            detailDragging=detailPicker.CaptureMouse();return detailDragging;
        }
        Rect DetailDragBounds(Point view) {
            var p=DetailPoint(view);detailEnd=new Point(Unit(p.X),Unit(p.Y));
            if(detailGesture==DetailGesture.Motion)return detailRegion;
            if(detailEnd==detailStart&&detailGesture!=DetailGesture.Create)return detailRegion;
            if(detailGesture==DetailGesture.Resize)return new Rect(detailAnchor,detailEnd);
            if(detailGesture==DetailGesture.Move)
                return new Rect(Math.Max(0,Math.Min(1-detailRegion.Width,detailRegion.X+(detailEnd.X-detailStart.X))),
                    Math.Max(0,Math.Min(1-detailRegion.Height,detailRegion.Y+(detailEnd.Y-detailStart.Y))),detailRegion.Width,detailRegion.Height);
            return new Rect(detailStart,detailEnd);
        }
        void FinishDetailPick(Rect region) {
            bool motion=detailDrawingMotion&&detailDragging;
            detailDragging=false;detailSelecting=false;detailDrawingMotion=false;detailDrag=Rect.Empty;
            if(detailPicker.IsMouseCaptured)detailPicker.ReleaseMouseCapture();
            if(detailPickOnly&&region.IsEmpty){CloseDetailView();return;}
            detailPickOnly=false;
            if(motion) {
                var vector=new Vector((detailEnd.X-detailStart.X)*detailSource.PixelWidth,(detailEnd.Y-detailStart.Y)*detailSource.PixelHeight);
                if(vector.Length>=1.5&&vector.Length<=64.00001){if(detailFilterSliders[6]!=null)detailFilterSliders[6].Value=0;detailMotion=vector;detailOriginal=false;ResetDetailTile();}
                else Notice(I18n.T("請畫 1.5 到 64 個原圖像素長的拖影線。"));
            } else if(!region.IsEmpty&&region.Width>0&&region.Height>0) {
                bool changed=detailRegion.IsEmpty||DetailPixels(region,detailSource)!=DetailPixels(detailRegion,detailSource);
                detailRegion=region;
                if(changed){detailOriginal=false;AnalyzeDetailRegion();}
            }
            detailPicker.Visibility=detailRegion.IsEmpty?Visibility.Collapsed:Visibility.Visible;
            RefreshDetailControls();surface.Focus();surface.InvalidateVisual();
        }
        void CancelDetailPick() {
            detailDrawingMotion=false;FinishDetailPick(Rect.Empty);
        }
        bool HandleDetailKey(KeyEventArgs e) {
            if(detailPathActive==null)return false;
            if(e.Key==Key.S&&Keyboard.Modifiers==ModifierKeys.Control){e.Handled=true;if(!e.IsRepeat)SaveDetailCopy(false);return true;}
            if(detailDock.IsKeyboardFocusWithin&&Keyboard.Modifiers==ModifierKeys.None) {
                if(e.Key==Key.Tab||e.Key==Key.Space||e.Key==Key.Enter)return true;
                if(Keyboard.FocusedElement is Slider&&(e.Key==Key.Left||e.Key==Key.Right||e.Key==Key.Up||
                    e.Key==Key.Down||e.Key==Key.PageUp||e.Key==Key.PageDown||e.Key==Key.Home||e.Key==Key.End))return true;
            }
            if(e.Key!=Key.Escape)return false;
            if(detailSelecting||detailDragging)CancelDetailPick();else CloseDetailView();
            e.Handled=true;return true;
        }
        void ResetDetailTile() {
            if(detailPaint!=null){detailPaint.Cancel();detailPaint=null;}
            detailDirty=false;detailDebounce.Stop();detailTile=null;detailTileRect=Int32Rect.Empty;surface.InvalidateVisual();
        }
        void CloseDetailView() {
            if(detailPathActive==null)return;
            detailPathActive=null;surface.DrawDetails=null;detailMatrixReady=false;
            detailDragging=false;detailSelecting=false;detailOriginal=false;detailPickOnly=false;detailDrawingMotion=false;detailMotion=new Vector();
            detailDebounce.Stop();detailRegion=detailDrag=Rect.Empty;
            if(detailPicker.IsMouseCaptured)detailPicker.ReleaseMouseCapture();
            detailDock.Visibility=detailPicker.Visibility=detailBar.Visibility=Visibility.Collapsed;
            surface.Margin=detailPriorMargin;
            ClearDetailVariants();CancelDetailMeasure();
            if(detailProvider==null)ApplyDetailPreset(0,InitialDetailValues(null),new Vector(),false);
            detailLife.Cancel();detailLife.Dispose();detailLife=null;
            ResetDetailTile();detailSource=null;surface.Focus();
        }
        static Int32Rect DetailPixels(Rect normalized,BitmapSource bitmap) {
            if(normalized.IsEmpty||normalized.Width<=0||normalized.Height<=0)return Int32Rect.Empty;
            int w=bitmap.PixelWidth,h=bitmap.PixelHeight;
            int x=Math.Max(0,(int)Math.Floor(normalized.Left*w)),y=Math.Max(0,(int)Math.Floor(normalized.Top*h));
            int right=Math.Min(w,(int)Math.Ceiling(normalized.Right*w)),bottom=Math.Min(h,(int)Math.Ceiling(normalized.Bottom*h));
            return right<=x||bottom<=y?Int32Rect.Empty:new Int32Rect(x,y,right-x,bottom-y);
        }
        static Rect DetailRect(Rect page,Rect area) {
            return new Rect(page.X+area.X*page.Width,page.Y+area.Y*page.Height,area.Width*page.Width,area.Height*page.Height);
        }
        static Rect PixelBounds(Int32Rect r){return new Rect(r.X,r.Y,r.Width,r.Height);}
        static readonly Rect wholeDetailImage=new Rect(0,0,1,1);
        bool DrawDetailView(DrawingContext dc,Rect page,Matrix placement) {
            detailPlacement=placement;detailMatrixReady=placement.HasInverse;
            if(detailSource==null||detailPathActive!=current||!detailMatrixReady)return false;
            var selected=detailRegion.IsEmpty?wholeDetailImage:detailRegion;
            var inverse=placement;inverse.Invert();
            var visible=new MatrixTransform(inverse).TransformBounds(new Rect(surface.RenderSize));
            visible.Intersect(selected);
            var needed=DetailPixels(visible,detailSource);
            bool showTile=!detailOriginal&&detailTile!=null;
            if(showTile&&DetailHasEffect()) {
                var overlay=DetailRect(page,new Rect((double)detailTileRect.X/detailSource.PixelWidth,(double)detailTileRect.Y/detailSource.PixelHeight,
                    (double)detailTileRect.Width/detailSource.PixelWidth,(double)detailTileRect.Height/detailSource.PixelHeight));
                dc.PushClip(new CombinedGeometry(GeometryCombineMode.Exclude,new RectangleGeometry(page),new RectangleGeometry(overlay)));
                dc.DrawImage(photoDisplay.View(detailSource,null),page);dc.Pop();dc.DrawImage(photoDisplay.View(detailTile,null),overlay);
            } else dc.DrawImage(photoDisplay.View(detailSource,null),page);
            if(!detailPickOnly&&!detailOriginal&&detailMeasure==null&&detailAnalysis==null&&detailPaint==null&&!detailDebounce.IsEnabled&&needed.Width>0&&(detailDirty||!showTile||!PixelBounds(detailTileRect).Contains(PixelBounds(needed)))) {
                visible.Inflate(0.15*visible.Width,0.15*visible.Height);visible.Intersect(selected);
                var target=DetailPixels(visible,detailSource);
                if(!DetailHasEffect()) {
                    detailTile=new CroppedBitmap(detailSource,target);detailTile.Freeze();
                    detailDirty=false;detailTileRect=target;
                } else QueueDetailTile(target,DetailPixels(selected,detailSource));
            }
            var pen=new Pen(Brushes.DeepSkyBlue,1.5/Math.Max(0.001,surface.Zoom));
            var outline=detailDragging&&detailGesture!=DetailGesture.Motion?detailDrag:detailRegion;
            if(!outline.IsEmpty) {
                var box=DetailRect(page,outline);dc.DrawRectangle(null,pen,box);
                double r=3*pen.Thickness;
                foreach(var point in new[]{box.TopLeft,box.TopRight,box.BottomLeft,box.BottomRight})
                    dc.DrawRectangle(Brushes.White,pen,new Rect(point.X-r,point.Y-r,2*r,2*r));
            }
            if(detailDragging&&detailGesture==DetailGesture.Motion)
                dc.DrawLine(pen,new Point(page.X+detailStart.X*page.Width,page.Y+detailStart.Y*page.Height),
                    new Point(page.X+detailEnd.X*page.Width,page.Y+detailEnd.Y*page.Height));
            return true;
        }
        async void QueueDetailTile(Int32Rect target,Int32Rect selected) {
            var job=CancellationTokenSource.CreateLinkedTokenSource(detailLife.Token);detailPaint=job;
            var source=detailSource;var levels=DetailRenderSettings();var motion=detailMotion;
            try {
                var render=detailRenderer;
                var tile=await Task.Run(()=>render(source,target,selected,levels,motion.X,motion.Y,job.Token),job.Token);
                if(!job.IsCancellationRequested){detailDirty=false;detailTile=tile;detailTileRect=target;RefreshDetailControls();surface.InvalidateVisual();}
            } catch(OperationCanceledException){}catch(Exception ex){if(!job.IsCancellationRequested){CloseDetailView();Notice(ex.GetBaseException().Message);}}
            finally {if(detailPaint==job)detailPaint=null;job.Dispose();}
        }
        string DetailSaveLabel() {
            if(DetailGray)return I18n.F("另存{0}…",I18n.T("色差分離"));
            bool hasChannel=detailProvider==null && detailLevels[7]>0 && detailLevels[7]<detailChannels.Length;
            return !hasChannel?I18n.T("另存增強副本…"):I18n.F("另存{0}…",I18n.T(detailChannels[detailLevels[7]]));
        }
        async void SaveDetailCopy(bool selectionOnly) {
            if(!DetailHasEffect()||detailAnalysis!=null||detailMeasure!=null||detailDragging||detailDirty||detailTile==null||detailOriginal||detailSelecting||detailExport!=null||(selectionOnly&&detailRegion.IsEmpty))return;
            string sourcePath=detailPathActive;
            bool hasChannel=detailProvider==null && detailLevels[7]>0 && detailLevels[7]<detailChannels.Length;
            var dialog=new SaveFileDialog {Title=selectionOnly?I18n.T("只儲存框選區域…"):DetailSaveLabel(),
                Filter="PNG (*.png)|*.png|JPEG (*.jpg;*.jpeg)|*.jpg;*.jpeg",InitialDirectory=Path.GetDirectoryName(ArchiveSource.Container(sourcePath)),AddExtension=true,
                FileName=Path.GetFileNameWithoutExtension(sourcePath)+"_"+(DetailGray?I18n.T("色差分離"):I18n.T(!hasChannel?"細節檢視":detailChannels[detailLevels[7]]))};
            FileStamp replace;
            if(!ChooseImageCopyPath(dialog,sourcePath,false,out replace)||detailPathActive!=sourcePath)return;
            await SaveDetailResult(dialog.FileName,selectionOnly,replace);
        }
        async Task SaveDetailResult(string destination,bool selectionOnly,FileStamp replace) {
            string sourcePath=detailPathActive;
            var source=detailSource;
            var selected=DetailPixels(detailRegion.IsEmpty?wholeDetailImage:detailRegion,source);
            var output=selectionOnly?selected:DetailPixels(wholeDetailImage,source);
            var levels=DetailRenderSettings();var motion=detailMotion;int angle=surface.Rotation;
            bool flip=surface.FlipHorizontal;
            var job=CancellationTokenSource.CreateLinkedTokenSource(detailLife.Token);detailExport=job;RefreshDetailControls();
            pendingCopies.Enter();
            try {
                var render=detailRenderer;
                await Task.Run(()=>WriteProviderCopy(render,sourcePath,destination,source,output,selected,levels,motion,angle,flip,replace,job.Token),job.Token);
                if(!job.IsCancellationRequested)Notice(I18n.T("已儲存")+" "+destination);
            }catch(OperationCanceledException){}catch(Exception ex){if(!job.IsCancellationRequested)Notice(ex.GetBaseException().Message);}
            finally {if(detailExport==job)detailExport=null;job.Dispose();pendingCopies.Leave();RefreshDetailControls();}
        }
        static void WriteDetailCopy(string original,string destination,BitmapSource source,Int32Rect output,Int32Rect selected,
                                    int[] levels,Vector motion,int angle,bool flip,FileStamp replace,CancellationToken token) {
            WriteProviderCopy(DetailViewPlugin.Apply,original,destination,source,output,selected,levels,motion,angle,flip,replace,token);
        }
        static void WriteProviderCopy(DetailViewPlugin.AdvancedRender render,string original,string destination,BitmapSource source,
                Int32Rect output,Int32Rect selected,int[] levels,Vector motion,int angle,bool flip,FileStamp replace,CancellationToken token) {
            WriteImageCopy(original,destination,replace,false,delegate(Stream stream) {
                BitmapSource bitmap=render(source,output,selected,levels,motion.X,motion.Y,token);
                if(angle%360!=0)bitmap=new TransformedBitmap(bitmap,new RotateTransform(angle));
                if(flip)bitmap=new TransformedBitmap(bitmap,new ScaleTransform(-1,1));
                EncodeImageCopy(bitmap,destination,stream);
            },token);
        }
    }
}
