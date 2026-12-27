using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace BlinkView {
    // Minimalist hover-only mouse navigation arrows and bottom action pill.
    // Stays completely hidden during keyboard browsing and auto-hides after 1.6s of inactivity.
    sealed partial class Viewer {
        Button hoverMore;
        StackPanel barPanel;
        Button hoverPrevBtn,hoverNextBtn,hoverPickBtn;
        Button hoverBarPrev,hoverBarZoom,hoverBarRotate,hoverBarGrid,hoverBarFull,hoverBarDelete,hoverBarNext;
        Border hoverBar;
        Button hoverPin;
        readonly DispatcherTimer hoverHideTimer=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(450) };

        readonly DispatcherTimer idlePointerTimer=new DispatcherTimer();
        readonly DispatcherTimer idleFocusTimer=new DispatcherTimer();
        bool pointerIdle,idleFocusHidden;
        bool idleCursorHidden {get {return fullScreen&&pointerIdle;}}
        Point? idlePointer;
        Point? gridPickAnchor;
        bool gridPagingHidesEmptyPicks;
        long idlePointerDue,idleFocusDue;
        bool FullscreenIdleEnabled {get {return fullScreen&&settings.FullscreenAutoHide&&IsActive;}}

        void InitializeReadingIdle() {
            idlePointerTimer.Tick+=delegate {FinishReadingIdle(idlePointerTimer);};
            idleFocusTimer.Tick+=delegate {FinishReadingIdle(idleFocusTimer);};
            QueryCursorEventHandler query=(sender,e)=>{
                if(idleCursorHidden&&FullscreenIdleEnabled) {e.Cursor=Cursors.None;e.Handled=true;}
            };
            foreach(var canvas in new UIElement[]{surface,contactSheet,stripSurface})
                canvas.AddHandler(Mouse.QueryCursorEvent,query,true);
            PreviewMouseMove+=delegate(object sender,MouseEventArgs e) {
                if(fullScreen||stageArea.IsMouseOver)TrackReadingPointer(e.GetPosition(stageArea));
            };
            PreviewMouseDown+=delegate {if(FullscreenIdleEnabled)WakeReadingPointer();};
            AddHandler(Mouse.PreviewMouseUpEvent,new MouseButtonEventHandler((s,e)=>{
                if(FullscreenIdleEnabled)WakeReadingPointer();
            }),true);
            MouseLeave+=delegate {idlePointer=null;gridPickAnchor=null;UpdateFullscreenRail();};
            Loaded+=delegate {ResetReadingIdle();};
            Activated+=delegate {if(fullScreen)ResetReadingIdle();};
            Deactivated+=delegate {if(fullScreen)ResetReadingIdle();};
            Closed+=delegate {idlePointerTimer.Stop();idleFocusTimer.Stop();hoverHideTimer.Stop();};
        }

        void HideEmptyGridPicksForPaging() {
            if(gridSide<=1||gridPagingHidesEmptyPicks)return;
            // The page refresh applies this to every cell, including late previews.
            gridPagingHidesEmptyPicks=true;
            gridPickAnchor=idlePointer??Mouse.GetPosition(stageArea);
        }

        void TrackReadingPointer(Point position) {
            if(gridSide>1) {
                // Keep a fixed anchor so slow, deliberate movement still wakes the buttons.
                if(gridPickAnchor.HasValue&&(position-gridPickAnchor.Value).LengthSquared<=16) {
                    if(!fullScreen)return;
                } else {
                    gridPickAnchor=position;
                    if(gridPagingHidesEmptyPicks) {
                        gridPagingHidesEmptyPicks=false;
                        if(!pointerIdle)UpdatePickMarks();
                    }
                }
            }
            if(idlePointer.HasValue&&idlePointer.Value==position)return;
            idlePointer=position;
            if(!fullScreen||FullscreenIdleEnabled)WakeReadingPointer();
        }

        void RestartIdleTimer(DispatcherTimer timer) {
            long due=System.Diagnostics.Stopwatch.GetTimestamp()+
                System.Diagnostics.Stopwatch.Frequency*settings.FullscreenIdleSeconds;
            if(timer==idlePointerTimer)idlePointerDue=due;else idleFocusDue=due;
            if(timer.IsEnabled)return;
            timer.Interval=TimeSpan.FromSeconds(settings.FullscreenIdleSeconds);
            timer.Start();
        }

        void FinishReadingIdle(DispatcherTimer timer) {
            timer.Stop();
            if((fullScreen||timer==idleFocusTimer)&&!FullscreenIdleEnabled)return;
            long due=timer==idlePointerTimer?idlePointerDue:idleFocusDue;
            long remaining=due-System.Diagnostics.Stopwatch.GetTimestamp();
            if(remaining>0) {
                timer.Interval=TimeSpan.FromMilliseconds(Math.Max(1,Math.Ceiling(remaining*1000.0/System.Diagnostics.Stopwatch.Frequency)));
                timer.Start();return;
            }
            if(Mouse.Captured!=null||Mouse.LeftButton==MouseButtonState.Pressed||
                Mouse.RightButton==MouseButtonState.Pressed||Mouse.MiddleButton==MouseButtonState.Pressed||
                menuActive||AnySubmenuOpen()||viewOptionsMenu.IsOpen||(ContextMenu!=null&&ContextMenu.IsOpen)) {
                RestartIdleTimer(timer);return;
            }
            if(timer==idlePointerTimer) {
                SetPointerIdle(true);
            } else if(!idleFocusHidden) {
                idleFocusHidden=true;
                if(gridSide>1)UpdatePickMarks();
            }
        }

        void WakeFullscreenFocus() {
            if(!FullscreenIdleEnabled)return;
            if(idleFocusHidden) {
                idleFocusHidden=false;
                if(gridSide>1)UpdatePickMarks();
            }
            RestartIdleTimer(idleFocusTimer);
        }

        void SetPointerIdle(bool idle) {
            if(pointerIdle==idle)return;
            pointerIdle=idle;
            UpdatePickMarks();
            Mouse.UpdateCursor();
        }

        void WakeReadingPointer() {
            SetPointerIdle(false);
            RestartIdleTimer(idlePointerTimer);
            if(fullScreen) {
                WakeFullscreenFocus();
                UpdateFullscreenRail();
            }
        }

        void UpdateFullscreenRail() {
            bool near=false;
            if(idlePointer.HasValue) {
                Point p=idlePointer.Value;
                near=p.X>=stageArea.ActualWidth-readingRail.Width-6&&p.X<=stageArea.ActualWidth&&
                    p.Y>=0&&p.Y<=stageArea.ActualHeight;
            }
            bool visible=!fullScreen||!settings.FullscreenAutoHide||readingDrag||near;
            if(readingRail.IsHitTestVisible!=visible) {
                readingRail.Opacity=visible?1:0;
                readingRail.IsHitTestVisible=visible;
            }
        }

        void ResetReadingIdle() {
            idlePointerTimer.Stop();idleFocusTimer.Stop();idlePointer=null;
            gridPickAnchor=null;
            if(gridPagingHidesEmptyPicks) {
                gridPagingHidesEmptyPicks=false;
                if(!pointerIdle)UpdatePickMarks();
            }
            SetPointerIdle(false);
            if(idleFocusHidden) {idleFocusHidden=false;if(gridSide>1)UpdatePickMarks();}
            UpdateFullscreenRail();
            if(!fullScreen||FullscreenIdleEnabled) {
                if(stageArea.IsMouseOver)idlePointer=Mouse.GetPosition(stageArea);
                if(gridSide>1)gridPickAnchor=idlePointer;
                WakeReadingPointer();
            }
        }

        static Style BuildHoverButtonStyle(CornerRadius radius,Brush normalBg,Brush hoverBg,Brush pressBg,Brush borderBrush,Thickness borderThick) {
            var style=new Style(typeof(Button));
            var tmpl=new ControlTemplate(typeof(Button));
            var bd=new FrameworkElementFactory(typeof(Border));
            bd.Name="bd";
            bd.SetValue(Border.CornerRadiusProperty,radius);
            bd.SetValue(Border.BackgroundProperty,normalBg);
            bd.SetValue(Border.BorderBrushProperty,borderBrush);
            bd.SetValue(Border.BorderThicknessProperty,borderThick);
            var cp=new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(ContentPresenter.HorizontalAlignmentProperty,HorizontalAlignment.Center);
            cp.SetValue(ContentPresenter.VerticalAlignmentProperty,VerticalAlignment.Center);
            cp.SetValue(ContentPresenter.MarginProperty,new TemplateBindingExtension(Control.PaddingProperty));
            bd.AppendChild(cp);
            tmpl.VisualTree=bd;

            var tOver=new Trigger { Property=UIElement.IsMouseOverProperty,Value=true };
            tOver.Setters.Add(new Setter(Border.BackgroundProperty,hoverBg,"bd"));
            tmpl.Triggers.Add(tOver);
            var tPress=new Trigger { Property=System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty,Value=true };
            tPress.Setters.Add(new Setter(Border.BackgroundProperty,pressBg,"bd"));
            tmpl.Triggers.Add(tPress);

            style.Setters.Add(new Setter(Control.TemplateProperty,tmpl));
            return style;
        }

        void InitializeHoverUi(Grid stage) {
            var bg=new SolidColorBrush(Color.FromArgb(204,18,23,32)); bg.Freeze();
            var bgHover=new SolidColorBrush(Color.FromArgb(232,42,54,74)); bgHover.Freeze();
            var bgPress=new SolidColorBrush(Color.FromArgb(245,62,80,108)); bgPress.Freeze();
            var pillHover=new SolidColorBrush(Color.FromArgb(52,255,255,255)); pillHover.Freeze();
            var pillPress=new SolidColorBrush(Color.FromArgb(88,255,255,255)); pillPress.Freeze();
            var dangerBg=new SolidColorBrush(Color.FromArgb(26,235,72,72)); dangerBg.Freeze();
            var dangerHover=new SolidColorBrush(Color.FromArgb(128,215,48,48)); dangerHover.Freeze();
            var dangerPress=new SolidColorBrush(Color.FromArgb(185,200,36,36)); dangerPress.Freeze();
            var dangerBorder=new SolidColorBrush(Color.FromArgb(115,240,100,100)); dangerBorder.Freeze();
            var dangerFg=new SolidColorBrush(Color.FromRgb(255,168,168)); dangerFg.Freeze();
            var borderBrush=new SolidColorBrush(Color.FromArgb(92,165,185,215)); borderBrush.Freeze();
            var sepBrush=new SolidColorBrush(Color.FromArgb(46,255,255,255)); sepBrush.Freeze();

            var edgeStyle=BuildHoverButtonStyle(new CornerRadius(10),bg,bgHover,bgPress,borderBrush,new Thickness(1));
            var pillBtnStyle=BuildHoverButtonStyle(new CornerRadius(14),Brushes.Transparent,pillHover,pillPress,Brushes.Transparent,new Thickness(0));
            var dangerBtnStyle=BuildHoverButtonStyle(new CornerRadius(14),dangerBg,dangerHover,dangerPress,dangerBorder,new Thickness(1));

            Func<string,string,Action,Button> makeBtn=(text,tip,act)=>{
                var b=new Button {
                    Content=text,ToolTip=tip,Focusable=false,Cursor=Cursors.Hand,Style=pillBtnStyle,
                    Foreground=Brushes.White,Padding=new Thickness(11,6,11,6),FontSize=13
                };
                b.Click+=delegate { act(); UpdateHoverUiState(); ResetHoverTimer(); };
                return b;
            };
            Func<Border> makeSep=()=>new Border { Width=1,Height=16,Background=sepBrush,Margin=new Thickness(4,0,4,0),VerticalAlignment=VerticalAlignment.Center };

            hoverPrevBtn=new Button {
                Content="‹",ToolTip=I18n.T("上一張 (←)"),Focusable=false,Cursor=Cursors.Hand,Style=edgeStyle,
                Width=44,Height=76,FontSize=28,FontWeight=FontWeights.Light,Foreground=Brushes.White,
                Padding=new Thickness(0,0,2,4),
                HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Center,
                Margin=new Thickness(14,0,0,0),Visibility=Visibility.Collapsed
            };
            hoverPrevBtn.Click+=delegate { Browse(-1); UpdateHoverUiState(); ResetHoverTimer(); };

            hoverNextBtn=new Button {
                Content="›",ToolTip=I18n.T("下一張 (→)"),Focusable=false,Cursor=Cursors.Hand,Style=edgeStyle,
                Width=44,Height=76,FontSize=28,FontWeight=FontWeights.Light,Foreground=Brushes.White,
                Padding=new Thickness(2,0,0,4),
                HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Center,
                Margin=new Thickness(0,0,38,0),Visibility=Visibility.Collapsed
            };
            hoverNextBtn.Click+=delegate { Browse(1); UpdateHoverUiState(); ResetHoverTimer(); };

            barPanel=new StackPanel { Orientation=Orientation.Horizontal };
            hoverBarPrev=makeBtn("‹ "+I18n.T("上一張"),I18n.T("上一張 (←)"),()=>Browse(-1));
            barPanel.Children.Add(hoverBarPrev);
            hoverBarNext=makeBtn(I18n.T("下一張")+" ›",I18n.T("下一張 (→)"),()=>Browse(1));
            barPanel.Children.Add(hoverBarNext);
            barPanel.Children.Add(makeSep());
            hoverBarZoom=makeBtn("1:1","",()=>{
                if(HoverAtActualSize)FitWindow();
                else ZoomPercent(100);
            });
            barPanel.Children.Add(hoverBarZoom);
            hoverBarRotate=makeBtn(I18n.T("旋轉"),I18n.T("旋轉 90° (T)"),Rotate);
            barPanel.Children.Add(hoverBarRotate);
            hoverPickBtn=makeBtn(I18n.T("勾選"),I18n.T("勾選／取消勾選 (Space)"),ToggleCurrentPick);

            hoverBarGrid=makeBtn(I18n.T("多圖"),I18n.T("切換格數 (X)"),()=>CycleGrid(false));
            barPanel.Children.Add(hoverBarGrid);
            hoverBarFull=makeBtn(I18n.T("全螢幕"),I18n.T("切換全螢幕 (F11)"),ToggleFullscreen);
            // Keep secondary commands in the same menu as narrow-window overflow.
            hoverBarDelete=makeBtn(I18n.T("刪除"),I18n.T("刪除圖片 (D / Del)"),()=>PerformFileAction(FileAction.Delete));
            hoverBarDelete.Style=dangerBtnStyle;
            hoverBarDelete.Foreground=dangerFg;
            hoverBarDelete.Margin=new Thickness(10,0,0,0);
            barPanel.Children.Add(hoverBarDelete);
            hoverMore=makeBtn("…",I18n.T("更多"),OpenHoverMore);
            barPanel.Children.Add(hoverPickBtn);
            barPanel.Children.Add(hoverBarFull);
            hoverPin=makeBtn("","",ToggleHoverPin);
            barPanel.Children.Add(hoverPin);
            barPanel.Children.Add(hoverMore);
            stage.SizeChanged+=delegate {if(hoverBar!=null&&hoverBar.IsVisible)UpdateHoverUiState();};

            hoverBar=new Border {
                Background=bg,BorderBrush=borderBrush,BorderThickness=new Thickness(1),
                CornerRadius=new CornerRadius(18),Padding=new Thickness(6,3,6,3),
                HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Bottom,
                Margin=new Thickness(0,0,0,22),Visibility=Visibility.Collapsed,Child=barPanel
            };

            Panel.SetZIndex(hoverPrevBtn,90);
            Panel.SetZIndex(hoverNextBtn,90);
            Panel.SetZIndex(hoverBar,90);
            stage.Children.Add(hoverPrevBtn);
            stage.Children.Add(hoverNextBtn);
            stage.Children.Add(hoverBar);

            Func<bool> overHover=()=>
                (hoverPrevBtn!=null&&(hoverPrevBtn.IsMouseOver||hoverPrevBtn.IsMouseCaptured))||
                (hoverNextBtn!=null&&(hoverNextBtn.IsMouseOver||hoverNextBtn.IsMouseCaptured))||
                (hoverBar!=null&&(hoverBar.IsMouseOver||hoverBar.IsMouseCaptureWithin))||
                (hoverMenuVisible&&(top.IsMouseOver||AnySubmenuOpen()));

            hoverHideTimer.Tick+=delegate {
                if(overHover()) return;
                HideHoverUi();
            };

            stage.PreviewMouseMove+=delegate(object sender,MouseEventArgs e) {
                if(fileBusy||benchmarking||renameDialogOpen||FileSearchOpen) {
                    HideHoverUi(); return;
                }
                if(overHover()) {
                    ResetHoverTimer(); return;
                }
                if(e.LeftButton==MouseButtonState.Pressed||e.MiddleButton==MouseButtonState.Pressed||e.RightButton==MouseButtonState.Pressed) {
                    HideHoverUi(); return;
                }
                Point p=e.GetPosition(stage);
                double w=stage.ActualWidth,h=stage.ActualHeight;
                if(w<200||h<160) return;
                bool nearTop=fullScreen&&p.Y<=20;
                if(nearTop) {
                    if(!hoverMenuVisible) { hoverMenuVisible=true; UpdateMenuVisibility(); }
                    ResetHoverTimer();
                } else if(hoverMenuVisible&&p.Y>44&&!top.IsMouseOver&&!AnySubmenuOpen()) {
                    hoverMenuVisible=false;
                    UpdateMenuVisibility();
                }
                if(files.Length==0) return;
                bool overPick=(singlePickCheck!=null&&singlePickCheck.IsMouseOver)||Array.Exists(pickChecks,b=>b!=null&&b.IsMouseOver);
                bool overSelectionBar=(pickButton!=null&&pickButton.IsMouseOver)||(returnToListButton!=null&&returnToListButton.IsMouseOver);
                if(overPick||overSelectionBar) {
                    if(hoverPrevBtn.Visibility==Visibility.Visible&&!hoverPrevBtn.IsMouseOver) hoverPrevBtn.Visibility=Visibility.Collapsed;
                    if(hoverNextBtn.Visibility==Visibility.Visible&&!hoverNextBtn.IsMouseOver) hoverNextBtn.Visibility=Visibility.Collapsed;
                    if(hoverBar.IsVisible&&!hoverBar.IsMouseOver&&!ActionBarPinned)hoverBar.Visibility=Visibility.Collapsed;
                    return;
                }
                bool hasSelectionBar=(pickButton!=null&&pickButton.Visibility==Visibility.Visible)||(returnToListButton!=null&&returnToListButton.Visibility==Visibility.Visible);
                bool allowSideArrows=gridSide==1&&!stripMode&&!detailSelecting;
                bool nearMidY=Math.Abs(p.Y-h*0.5)<=95;
                bool nearLeft=allowSideArrows&&!InspectorOpen&&p.X<=56&&nearMidY;
                bool nearRight=allowSideArrows&&p.X>=w-96&&p.X<=w-30&&nearMidY;
                bool nearBottom=CanShowActionBar&&p.Y>=h-(hasSelectionBar?96:56)&&Math.Abs(p.X-w*0.5)<=340;
                if(nearLeft||nearRight||nearBottom) {
                    UpdateHoverUiState();
                    hoverPrevBtn.Visibility=nearLeft?Visibility.Visible:Visibility.Collapsed;
                    hoverNextBtn.Visibility=nearRight?Visibility.Visible:Visibility.Collapsed;
                    hoverBar.Visibility=(nearBottom||ActionBarPinned)?Visibility.Visible:Visibility.Collapsed;
                    ResetHoverTimer();
                } else {
                    if(hoverPrevBtn.Visibility==Visibility.Visible&&!hoverPrevBtn.IsMouseOver) hoverPrevBtn.Visibility=Visibility.Collapsed;
                    if(hoverNextBtn.Visibility==Visibility.Visible&&!hoverNextBtn.IsMouseOver) hoverNextBtn.Visibility=Visibility.Collapsed;
                    if(hoverBar.IsVisible&&!hoverBar.IsMouseOver&&!ActionBarPinned)hoverBar.Visibility=Visibility.Collapsed;
                }
            };
            top.MouseLeave+=delegate {
                if(hoverMenuVisible&&!AnySubmenuOpen()) ResetHoverTimer();
            };
            stage.MouseLeave+=delegate { ResetHoverTimer(); };
        }

        void RefreshHoverUiLanguage() {
            if(hoverPrevBtn!=null) hoverPrevBtn.ToolTip=I18n.T("上一張 (←)");
            if(hoverNextBtn!=null) hoverNextBtn.ToolTip=I18n.T("下一張 (→)");
            if(hoverBarPrev!=null) { hoverBarPrev.Content="‹ "+I18n.T("上一張"); hoverBarPrev.ToolTip=I18n.T("上一張 (←)"); }
            if(hoverBarRotate!=null) { hoverBarRotate.Content=I18n.T("旋轉"); hoverBarRotate.ToolTip=I18n.T("旋轉 90° (T)"); }
            if(hoverPickBtn!=null) hoverPickBtn.ToolTip=I18n.T("勾選／取消勾選 (Space)");
            if(hoverBarGrid!=null) { hoverBarGrid.Content=I18n.T("多圖"); hoverBarGrid.ToolTip=I18n.T("切換格數 (X)"); }
            if(hoverBarFull!=null) hoverBarFull.ToolTip=I18n.T("切換全螢幕 (F11)");
            if(hoverBarDelete!=null) { hoverBarDelete.Content=I18n.T("刪除"); hoverBarDelete.ToolTip=I18n.T("刪除圖片 (D / Del)"); }
            if(hoverBarNext!=null) { hoverBarNext.Content=I18n.T("下一張")+" ›"; hoverBarNext.ToolTip=I18n.T("下一張 (→)"); }
            UpdateHoverUiState();
        }

        void PositionHoverBar() {
            if(hoverBar==null) return;
            bool hasSelectionBar=(pickButton!=null&&pickButton.Visibility==Visibility.Visible)||(returnToListButton!=null&&returnToListButton.Visibility==Visibility.Visible);
            hoverBar.Margin=new Thickness(0,0,0,hasSelectionBar?54:22);
        }

        bool HoverAtActualSize {
            get {
                if(stripMode)return !stripFitWidth&&StripDisplayedPercent==100;
                if(gridSide>1)return !GridFit&&Math.Abs(GridViewport.PhysicalZoom-1)<0.0001;
                return !surface.FitMode&&Math.Abs(surface.Zoom*surface.DeviceScale-1)<0.0001;
            }
        }

        void OpenHoverMore() {
            UpdateHoverUiState();
            var menu=new ContextMenu {PlacementTarget=hoverMore,FlowDirection=UiFlowDirection};
            foreach(UIElement child in barPanel.Children) {
                var button=child as Button;
                if(button==null||button==hoverPin||button.Visibility!=Visibility.Collapsed)continue;
                var item=new MenuItem {Header=button.ToolTip,IsEnabled=button.IsEnabled};
                item.Click+=delegate {if(button.IsEnabled)button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));};
                menu.Items.Add(item);
            }
            menu.IsOpen=true;
        }

        bool CanShowActionBar {
            get {return files.Length>0&&current!=null&&detailPathActive==null&&!cropActive&&
                !fileBusy&&!benchmarking&&!renameDialogOpen&&!FileSearchOpen;}
        }
        bool ActionBarPinned {get {return settings.PinActionBar&&!fullScreen&&CanShowActionBar;}}
        void ToggleHoverPin() {
            settings.PinActionBar=!settings.PinActionBar;
            SaveMenuSettings();
            if(!settings.PinActionBar)hoverBar.Visibility=Visibility.Collapsed;
            RefreshPinnedActionBar();
        }
        void RefreshPinnedActionBar() {
            if(hoverBar==null)return;
            if(!CanShowActionBar) {hoverBar.Visibility=Visibility.Collapsed;return;}
            if(ActionBarPinned)hoverBar.Visibility=Visibility.Visible;
            if(hoverBar.Visibility==Visibility.Visible)UpdateHoverUiState();
        }
        void FitHoverBar() {
            var host=hoverBar.Parent as FrameworkElement;
            if(host==null||host.ActualWidth<=0)return;
            double available=host.ActualWidth-32;
            double width=0;
            foreach(UIElement child in barPanel.Children) {
                child.Visibility=(child==hoverPickBtn||child==hoverBarFull||
                    (child==hoverPin&&fullScreen))?Visibility.Collapsed:Visibility.Visible;
                if(child.Visibility==Visibility.Collapsed)continue;
                child.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
                width+=child.DesiredSize.Width;
            }
            // Pin and overflow must stay reachable at the minimum window width.
            for(int i=barPanel.Children.IndexOf(hoverBarDelete);i>=0&&width>available;i--) {
                var item=barPanel.Children[i];
                width-=item.DesiredSize.Width;
                item.Visibility=Visibility.Collapsed;
            }
        }

        void UpdateHoverUiState() {
            if(hoverPickBtn==null) return;
            PositionHoverBar();
            hoverMore.ToolTip=I18n.T("更多");
            hoverPin.Content=I18n.T(settings.PinActionBar?"收起":"固定");
            hoverPin.ToolTip=I18n.T(settings.PinActionBar?"收起操作列，滑鼠移到底部可再次顯示":"固定操作列（全螢幕仍自動隱藏）");
            string p=FocusedPicture();
            hoverPickBtn.Content=(p!=null&&picked.Contains(p))?I18n.T("已勾選 ✓"):I18n.T("勾選");
            if(hoverBarZoom!=null) {
                bool actual=HoverAtActualSize;
                string fit=I18n.T(stripMode?"適合頁寬":"適合視窗");
                hoverBarZoom.Content=actual?I18n.T("適合"):"1:1";
                hoverBarZoom.ToolTip=(actual?fit:"100%")+" (1 / A)";
                hoverBarDelete.IsEnabled=CanUseFileAction(FileAction.Delete,p);
            }
            if(hoverBarFull!=null) hoverBarFull.Content=I18n.T(fullScreen?"視窗":"全螢幕");
            bool grid=gridSide>1;
            string prevLbl=I18n.T(grid?"上一頁":"上一張");
            string nextLbl=I18n.T(grid?"下一頁":"下一張");
            if(hoverBarPrev!=null) { hoverBarPrev.Content="‹ "+prevLbl; hoverBarPrev.ToolTip=prevLbl+(grid?" (PageUp)":" (←)"); }
            if(hoverBarNext!=null) { hoverBarNext.Content=nextLbl+" ›"; hoverBarNext.ToolTip=nextLbl+(grid?" (PageDown)":" (→)"); }
            if(hoverPrevBtn!=null) hoverPrevBtn.ToolTip=prevLbl+(grid?" (PageUp)":" (←)");
            if(hoverNextBtn!=null) hoverNextBtn.ToolTip=nextLbl+(grid?" (PageDown)":" (→)");
            FitHoverBar();
        }

        void ResetHoverTimer() {
            if(!IsLoaded)return;
            hoverHideTimer.Stop();
            hoverHideTimer.Start();
        }

        void HideHoverUi() {
            hoverHideTimer.Stop();
            if(hoverPrevBtn!=null) hoverPrevBtn.Visibility=Visibility.Collapsed;
            if(hoverNextBtn!=null) hoverNextBtn.Visibility=Visibility.Collapsed;
            if(hoverBar!=null&&!ActionBarPinned)hoverBar.Visibility=Visibility.Collapsed;
            if(hoverMenuVisible&&!AnySubmenuOpen()) {
                hoverMenuVisible=false;
                UpdateMenuVisibility();
            }
        }
    }
}
