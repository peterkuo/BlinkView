using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace BlinkView {
    sealed partial class Viewer {
        readonly DispatcherTimer animTimer = new DispatcherTimer(DispatcherPriority.Render);
        readonly AnimationPlaybackState animState = new AnimationPlaybackState();
        Border animBar;
        Button animPrevBtn, animPlayBtn, animNextBtn;
        Slider animSlider;
        TextBlock animLabel;
        AnimatedSequence animSequence;
        string animPath;
        int animRequestVersion;
        bool syncingAnimSlider;
        bool animModalSuspended;
        CancellationTokenSource animCts;

        readonly DispatcherTimer gridAnimTimer = new DispatcherTimer(DispatcherPriority.Render);
        readonly GridAnimationScheduler gridAnimScheduler = new GridAnimationScheduler();
        readonly HashSet<string> gridAnimPending = new HashSet<string>(PicturePath.Comparer);
        readonly HashSet<string> gridAnimNonAnimated = new HashSet<string>(PicturePath.Comparer);
        readonly Dictionary<string,long> gridAnimBudgetSkipped = new Dictionary<string,long>(PicturePath.Comparer);
        readonly Queue<string> gridAnimQueue = new Queue<string>();
        CancellationTokenSource gridAnimCts;
        int gridAnimGeneration;
        int gridAnimActiveWorkers;
        const int MaxGridAnimWorkers = 2;

        static long MonotonicMs() {
            return Stopwatch.GetTimestamp() * 1000L / Stopwatch.Frequency;
        }

        bool IsAnimationActive {
            get { return gridSide == 1 && animSequence != null && animSequence.Frames != null && animSequence.Frames.Length > 1; }
        }

        internal static ControlTemplate BuildAnimSliderTemplate() {
            const string xaml =
                "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
                "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='Slider'>" +
                "<Grid VerticalAlignment='Center' Background='Transparent' Height='22'>" +
                "<Border Height='4' CornerRadius='2' Background='#3EFFFFFF' VerticalAlignment='Center'/>" +
                "<Track x:Name='PART_Track' VerticalAlignment='Center'>" +
                "<Track.DecreaseRepeatButton>" +
                "<RepeatButton Command='Slider.DecreaseLarge' Focusable='False'>" +
                "<RepeatButton.Template>" +
                "<ControlTemplate TargetType='RepeatButton'>" +
                "<Grid Background='Transparent' Height='22'>" +
                "<Border Height='4' CornerRadius='2,0,0,2' Background='#FF58A6FF' VerticalAlignment='Center'/>" +
                "</Grid></ControlTemplate></RepeatButton.Template></RepeatButton>" +
                "</Track.DecreaseRepeatButton>" +
                "<Track.IncreaseRepeatButton>" +
                "<RepeatButton Command='Slider.IncreaseLarge' Focusable='False'>" +
                "<RepeatButton.Template>" +
                "<ControlTemplate TargetType='RepeatButton'>" +
                "<Grid Background='Transparent' Height='22'/>" +
                "</ControlTemplate></RepeatButton.Template></RepeatButton>" +
                "</Track.IncreaseRepeatButton>" +
                "<Track.Thumb>" +
                "<Thumb Focusable='False'>" +
                "<Thumb.Template>" +
                "<ControlTemplate TargetType='Thumb'>" +
                "<Grid Background='Transparent' Width='16' Height='22'>" +
                "<Ellipse Width='12' Height='12' Fill='#FFF2F7FF' Stroke='#FF1E293B' StrokeThickness='1.2' HorizontalAlignment='Center' VerticalAlignment='Center'/>" +
                "</Grid></ControlTemplate></Thumb.Template></Thumb>" +
                "</Track.Thumb>" +
                "</Track>" +
                "</Grid></ControlTemplate>";
            try {
                return (ControlTemplate)XamlReader.Parse(xaml);
            } catch {
                return null;
            }
        }

        void InitializeAnimation(Grid stage) {
            AnimatedDecoder.FastWebpFrameDecoder = delegate(byte[] bytes) {
                BitmapSource bmp;
                return FastImageDecoder.TryDecodeWebpBytes(bytes, out bmp) ? bmp : null;
            };

            animTimer.Tick += delegate { OnAnimationTick(); };
            gridAnimTimer.Tick += delegate { OnGridAnimationTick(); };
            StateChanged += delegate {
                if (WindowState == WindowState.Minimized) {
                    animTimer.Stop();
                    gridAnimTimer.Stop();
                } else if (!cropActive && !animModalSuspended) {
                    if (IsAnimationActive && !animState.Paused && !animState.Scrubbing && !animTimer.IsEnabled)
                        ScheduleNextAnimationTick();
                    if (gridSide > 1 && !gridClosed && gridAnimScheduler.Count > 0 && !gridAnimTimer.IsEnabled) {
                        gridAnimScheduler.RescheduleAllFrom(MonotonicMs());
                        ScheduleNextGridAnimationTick(20);
                    }
                }
            };

            var bg = new SolidColorBrush(Color.FromArgb(208, 18, 23, 32)); bg.Freeze();
            var borderBrush = new SolidColorBrush(Color.FromArgb(95, 140, 175, 220)); borderBrush.Freeze();
            var pillHover = new SolidColorBrush(Color.FromArgb(56, 255, 255, 255)); pillHover.Freeze();
            var pillPress = new SolidColorBrush(Color.FromArgb(92, 255, 255, 255)); pillPress.Freeze();
            var btnStyle = BuildHoverButtonStyle(new CornerRadius(12), Brushes.Transparent, pillHover, pillPress, Brushes.Transparent, new Thickness(0));

            Func<string, string, Action, Button> makeBtn = (text, tip, act) => {
                var b = new Button {
                    Content = text, ToolTip = tip, Focusable = false, Cursor = Cursors.Hand, Style = btnStyle,
                    Foreground = Brushes.White, Padding = new Thickness(9, 4, 9, 4), FontSize = 12.5
                };
                b.Click += delegate { act(); };
                return b;
            };

            var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            animPrevBtn = makeBtn("◀", I18n.T("上一幀 (,)"), () => StepAnimationFrame(-1));
            animPlayBtn = makeBtn("⏸", I18n.T("暫停／繼續播放動畫 (/)"), ToggleAnimationPlayPause);
            animNextBtn = makeBtn("▶", I18n.T("下一幀 (.)"), () => StepAnimationFrame(1));
            animSlider = new Slider {
                Minimum = 0,
                Maximum = 1,
                SmallChange = 1,
                LargeChange = 5,
                TickFrequency = 1,
                IsSnapToTickEnabled = true,
                IsMoveToPointEnabled = true,
                Focusable = false,
                Cursor = Cursors.Hand,
                Width = 170,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 6, 0),
                ToolTip = I18n.T("拖曳或點擊跳轉動畫幀")
            };
            var sliderTemplate = BuildAnimSliderTemplate();
            if (sliderTemplate != null) animSlider.Template = sliderTemplate;
            animSlider.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler(OnAnimSliderDragStarted));
            animSlider.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler(OnAnimSliderDragCompleted));
            animSlider.ValueChanged += OnAnimSliderValueChanged;
            animSlider.LostMouseCapture += delegate {
                if (animState.Scrubbing) FinalizeAnimSliderScrub();
            };

            animLabel = new TextBlock {
                Foreground = new SolidColorBrush(Color.FromRgb(210, 224, 242)),
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 8, 0)
            };

            panel.Children.Add(animPrevBtn);
            panel.Children.Add(animPlayBtn);
            panel.Children.Add(animNextBtn);
            panel.Children.Add(animSlider);
            panel.Children.Add(animLabel);

            animBar = new Border {
                Background = bg,
                BorderBrush = borderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(16),
                Padding = new Thickness(5, 3, 5, 3),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(16, 0, 0, 18),
                Visibility = Visibility.Collapsed,
                Child = panel
            };
            Panel.SetZIndex(animBar, 88);
            stage.Children.Add(animBar);
        }

        void RefreshAnimationUiLanguage() {
            if (animPrevBtn != null) animPrevBtn.ToolTip = I18n.T("上一幀 (,)");
            if (animPlayBtn != null) animPlayBtn.ToolTip = I18n.T("暫停／繼續播放動畫 (/)");
            if (animNextBtn != null) animNextBtn.ToolTip = I18n.T("下一幀 (.)");
            if (animSlider != null) animSlider.ToolTip = I18n.T("拖曳或點擊跳轉動畫幀");
            UpdateAnimationHud();
        }

        void OnAnimSliderDragStarted(object sender, DragStartedEventArgs e) {
            if (!IsAnimationActive) return;
            animState.BeginScrub();
            animTimer.Stop();
        }

        void OnAnimSliderValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) {
            if (syncingAnimSlider || !IsAnimationActive) return;
            int target = (int)Math.Round(animSlider.Value);
            if (animState.ScrubTo(target)) {
                ApplyAnimationFrame();
            }
            if (!animState.Scrubbing && !animState.Paused && !cropActive && !animModalSuspended && WindowState != WindowState.Minimized) {
                ScheduleNextAnimationTick();
            }
        }

        void OnAnimSliderDragCompleted(object sender, DragCompletedEventArgs e) {
            FinalizeAnimSliderScrub();
        }

        void FinalizeAnimSliderScrub() {
            if (!animState.Scrubbing) return;
            bool resume = animState.EndScrub();
            if (resume && IsAnimationActive && !cropActive && !animModalSuspended && WindowState != WindowState.Minimized) {
                ScheduleNextAnimationTick();
            }
            UpdateAnimationHud();
        }

        void StopSingleAnimation() {
            singleRetryPath=null;singleRetryBytes=0;
            animRequestVersion++;
            animTimer.Stop();
            if (animCts != null) {
                try { animCts.Cancel(); animCts.Dispose(); } catch { }
                animCts = null;
            }
            if(animSequence!=null)animSequence.Release();
            animSequence = null;
            animPath = null;
            animState.Clear();
            if (surface.AnimationFrame != null) {
                surface.AnimationFrame = null;
                surface.InvalidateVisual();
            }
            if (animBar != null) animBar.Visibility = Visibility.Collapsed;
        }

        void StopGridAnimations() {
            gridAnimGeneration++;
            gridAnimActiveWorkers = 0;
            gridAnimTimer.Stop();
            if (gridAnimCts != null) {
                try { gridAnimCts.Cancel(); gridAnimCts.Dispose(); } catch { }
                gridAnimCts = null;
            }
            gridAnimScheduler.Clear();
            gridAnimPending.Clear();
            gridAnimNonAnimated.Clear();
            gridAnimBudgetSkipped.Clear();
            gridAnimQueue.Clear();
            for (int i = 0; i < cellImages.Length; i++) {
                if (cellImages[i] != null && cellImages[i].AnimationFrame != null) {
                    cellImages[i].AnimationFrame = null;
                    cellImages[i].InvalidateVisual();
                }
            }
            if (surface.AnimationFrame != null) {
                surface.AnimationFrame = null;
                surface.InvalidateVisual();
            }
        }

        void StopAnimation() {
            StopSingleAnimation();
            StopGridAnimations();
        }

        AnimatedSequence DecodeBudgetedAnimation(string path,CancellationToken token,AnimatedDecodeOptions options) {
            long held=0;
            options.ChargeFrame=delegate(long bytes) {
                if(token.IsCancellationRequested||!loader.ChargeAnimation(bytes))return false;
                held+=bytes;
                return true;
            };
            try {
                AnimatedSequence result;
                if(!AnimatedDecoder.TryDecode(path,token,options,out result)||token.IsCancellationRequested)return null;
                long retained=held;
                result.ReleaseBudget=delegate {loader.ChargeAnimation(-retained);};
                held=0;
                return result;
            } finally {if(held>0)loader.ChargeAnimation(-held);}
        }

        bool animationSuspendedForMemory;
        void RefreshAnimationResources() {
            long resident=gridAnimScheduler.TotalBytes+(animSequence!=null?animSequence.TotalBytes:0);
            bool suspend=loader.CriticalMemoryPressure||resident>loader.AnimationCapacity;
            if(suspend) {
                if(!animationSuspendedForMemory)StopAnimation();
                animationSuspendedForMemory=true;
            } else if(animationSuspendedForMemory&&!loader.MemoryPressure) {
                animationSuspendedForMemory=false;
                if(gridSide>1)SyncGridAnimations();
                else if(!stripMode)StartAnimationIfNeeded(current);
            } else if(!animationSuspendedForMemory&&!loader.MemoryPressure&&WindowState!=WindowState.Minimized) {
                if(gridSide>1&&gridAnimBudgetSkipped.Count>0&&gridAnimPending.Count==0) {
                    long free=gridAnimScheduler.RemainingBudget(loader.AnimationCapacity);
                    string retry=gridAnimBudgetSkipped.FirstOrDefault(pair=>pair.Value<=free).Key;
                    if(retry!=null) {
                        gridAnimBudgetSkipped.Remove(retry);
                        SyncGridAnimations();
                    }
                } else if(gridSide==1&&!stripMode&&singleRetryBytes>0&&singleRetryBytes<=loader.AnimationCapacity&&
                    PicturePath.Comparer.Equals(singleRetryPath,current))StartAnimationIfNeeded(current);
            }
        }
        string singleRetryPath;
        long singleRetryBytes;

        void StartAnimationIfNeeded(string path) {
            if(animationSuspendedForMemory)return;
            if (gridSide != 1 || String.IsNullOrEmpty(path) || !AnimatedDecoder.IsPotentiallyAnimated(path)) {
                if (animSequence != null || animPath != null) StopSingleAnimation();
                return;
            }
            if (PicturePath.Comparer.Equals(animPath, path) && animSequence != null) {
                if (animBar != null) animBar.Visibility = Visibility.Visible;
                if (!animState.Paused && !animState.Scrubbing && !animTimer.IsEnabled) ScheduleNextAnimationTick();
                return;
            }

            StopSingleAnimation();
            animPath = path;
            var options=new AnimatedDecodeOptions {MaxBytes=loader.AnimationCapacity,MaxFrames=Int32.MaxValue};
            if(options.MaxBytes==0) {singleRetryPath=path;singleRetryBytes=1;return;}
            int ticket = ++animRequestVersion;
            var cts = new CancellationTokenSource();
            animCts = cts;
            CancellationToken token = cts.Token;

            Task.Run(()=>DecodeBudgetedAnimation(path,token,options)).ContinueWith(delegate(Task<AnimatedSequence> t) {
                var result=t.Status==TaskStatus.RanToCompletion?t.Result:null;
                if (Dispatcher.HasShutdownStarted) {if(result!=null)result.Release();return;}
                Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(delegate {
                    if (ticket != animRequestVersion || gridSide != 1 || !PicturePath.Comparer.Equals(current, path)) {
                        if(result!=null)result.Release();return;
                    }
                    if (t.IsFaulted || t.IsCanceled || t.Result == null || t.Result.Frames == null || t.Result.Frames.Length <= 1) {
                        singleRetryPath=path;
                        singleRetryBytes=options.MinimumRetryBytes;
                        animPath = null;
                        return;
                    }
                    animSequence = t.Result;
                    animState.Reset(animSequence.Frames.Length);
                    ApplyAnimationFrame();
                    if (animBar != null && !animModalSuspended && !cropActive) animBar.Visibility = Visibility.Visible;
                    ScheduleNextAnimationTick();
                }));
            });
        }

        void SuspendAnimationForModal() {
            animModalSuspended = true;
            animTimer.Stop();
            gridAnimTimer.Stop();
            if (animBar != null) animBar.Visibility = Visibility.Collapsed;
        }

        void ResumeAnimationAfterModal() {
            animModalSuspended = false;
            if (IsAnimationActive) {
                UpdateAnimationHud();
                if (!animState.Paused && !animState.Scrubbing && WindowState != WindowState.Minimized && !cropActive)
                    ScheduleNextAnimationTick();
            } else if (gridSide > 1 && !gridClosed && gridAnimScheduler.Count > 0 && WindowState != WindowState.Minimized && !cropActive) {
                gridAnimScheduler.RescheduleAllFrom(MonotonicMs());
                ScheduleNextGridAnimationTick(20);
            }
        }

        void ScheduleNextAnimationTick() {
            animTimer.Stop();
            if (!IsAnimationActive || animState.Paused || animState.Scrubbing || cropActive || animModalSuspended || WindowState == WindowState.Minimized) return;
            int delay = animSequence.Frames[animState.FrameIndex].DelayMs;
            animTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(20, delay));
            animTimer.Start();
        }

        void OnAnimationTick() {
            animTimer.Stop();
            if (!IsAnimationActive || animState.Paused || animState.Scrubbing || cropActive || animModalSuspended || WindowState == WindowState.Minimized) return;
            if (animState.Advance()) {
                ApplyAnimationFrame();
            }
            ScheduleNextAnimationTick();
        }

        void ApplyAnimationFrame() {
            if (!IsAnimationActive) return;
            surface.AnimationFrame = animSequence.Frames[animState.FrameIndex].Bitmap;
            surface.InvalidateVisual();
            UpdateAnimationHud();
        }

        void UpdateAnimationHud() {
            if (animBar == null || !IsAnimationActive || animModalSuspended || cropActive) {
                if (animBar != null) animBar.Visibility = Visibility.Collapsed;
                return;
            }
            animBar.Visibility = Visibility.Visible;
            if (animPlayBtn != null) animPlayBtn.Content = animState.Paused ? "▶" : "⏸";
            if (animSlider != null) {
                syncingAnimSlider = true;
                animSlider.Maximum = Math.Max(0, animSequence.Frames.Length - 1);
                animSlider.Value = animState.FrameIndex;
                syncingAnimSlider = false;
            }
            if (animLabel != null) {
                string capTag = animSequence.TruncatedByCap ? "+" : "";
                animLabel.Text = animSequence.Format + " " + (animState.FrameIndex + 1) + "/" + animSequence.Frames.Length + capTag + (animState.Paused ? " ⏸" : "");
                animLabel.ToolTip = animSequence.TruncatedByCap
                    ? I18n.F("動畫已套用安全記憶體上限（僅載入前 {0} 幀，約 {1} MiB）", animSequence.Frames.Length, Math.Round(animSequence.TotalBytes / 1048576.0, 1))
                    : null;
            }
        }

        void ToggleAnimationPlayPause() {
            if (!IsAnimationActive) return;
            animState.TogglePause();
            if (animState.Paused) animTimer.Stop();
            else ScheduleNextAnimationTick();
            UpdateAnimationHud();
        }

        void StepAnimationFrame(int delta) {
            if (!IsAnimationActive) return;
            animTimer.Stop();
            animState.Step(delta);
            ApplyAnimationFrame();
        }

        bool HandleAnimationKey(KeyEventArgs e) {
            if (!IsAnimationActive || fileBusy || restoringWork || benchmarking || cropActive || FileSearchOpen || menuActive || renameDialogOpen || EditingText())
                return false;
            if (Keyboard.Modifiers == ModifierKeys.None && (e.Key == Key.OemQuestion || e.Key == Key.Divide)) {
                if (!e.IsRepeat) ToggleAnimationPlayPause();
                e.Handled = true;
                return true;
            }
            if (Keyboard.Modifiers == ModifierKeys.None && (e.Key == Key.OemComma || e.Key == Key.OemPeriod)) {
                StepAnimationFrame(e.Key == Key.OemPeriod ? 1 : -1);
                e.Handled = true;
                return true;
            }
            return false;
        }

        // --- Multi-grid animated GIF / WebP playback ---

        bool IsPathOnCurrentGridPage(string path) {
            if (gridSide <= 1 || String.IsNullOrEmpty(path)) return false;
            int count = PageCount(PageStart);
            for (int slot = 0; slot < count; slot++) {
                int mapped = PageIndex(slot);
                if (mapped >= 0 && mapped < files.Length && PicturePath.Comparer.Equals(files[mapped], path))
                    return true;
            }
            return false;
        }

        void SyncGridAnimations() {
            if(animationSuspendedForMemory)return;
            if (gridSide <= 1 || gridClosed || WindowState == WindowState.Minimized) return;

            int count = PageCount(PageStart);
            var visiblePaths = new HashSet<string>(PicturePath.Comparer);
            for (int slot = 0; slot < count; slot++) {
                int mapped = PageIndex(slot);
                string path = mapped >= 0 && mapped < files.Length ? files[mapped] : null;
                if (path != null) {
                    visiblePaths.Add(path);
                }
            }

            var pruned = gridAnimScheduler.PruneExcept(visiblePaths);
            if (pruned.Count > 0) gridAnimBudgetSkipped.Clear();
            else foreach(string key in gridAnimBudgetSkipped.Keys.Where(p=>!visiblePaths.Contains(p)).ToArray())gridAnimBudgetSkipped.Remove(key);
            gridAnimNonAnimated.RemoveWhere(delegate(string p) { return !visiblePaths.Contains(p); });

            bool pendingStale = false;
            foreach (string p in gridAnimPending) {
                if (!visiblePaths.Contains(p)) { pendingStale = true; break; }
            }
            if (pendingStale) {
                gridAnimGeneration++;
                gridAnimActiveWorkers = 0;
                if (gridAnimCts != null) {
                    try { gridAnimCts.Cancel(); gridAnimCts.Dispose(); } catch { }
                    gridAnimCts = null;
                }
                gridAnimPending.Clear();
                gridAnimQueue.Clear();
            }

            for (int slot = 0; slot < count; slot++) {
                int mapped = PageIndex(slot);
                string path = mapped >= 0 && mapped < files.Length ? files[mapped] : null;
                if (path != null && GridFile(slot,path).MayAnimate &&
                    !gridAnimScheduler.Contains(path) &&
                    !gridAnimNonAnimated.Contains(path) &&
                    !gridAnimBudgetSkipped.ContainsKey(path) &&
                    !gridAnimPending.Contains(path)) {
                    gridAnimPending.Add(path);
                    gridAnimQueue.Enqueue(path);
                }
            }

            ApplyGridAnimationFrames();
            PumpGridAnimationQueue(count);

            if (gridAnimScheduler.Count == 0) {
                gridAnimTimer.Stop();
            } else if (!gridAnimTimer.IsEnabled && !cropActive && !animModalSuspended && WindowState != WindowState.Minimized) {
                ScheduleNextGridAnimationTick(20);
            }
        }

        void ApplyGridAnimationFrames() {
            if (gridSide <= 1 || gridClosed) return;
            int count = PageCount(PageStart);
            for (int slot = 0; slot < 36; slot++) {
                if (slot >= count) {
                    if (cellImages[slot].AnimationFrame != null) {
                        cellImages[slot].AnimationFrame = null;
                        cellImages[slot].InvalidateVisual();
                    }
                    continue;
                }
                int mapped = PageIndex(slot);
                string path = mapped >= 0 && mapped < files.Length ? files[mapped] : null;
                bool selected = path != null && mapped == index;
                ImageSurface target = selected ? surface : cellImages[slot];
                if (selected && cellImages[slot].AnimationFrame != null) {
                    cellImages[slot].AnimationFrame = null;
                }
                GridAnimationEntry entry = gridAnimScheduler.Get(path);
                BitmapSource desired = entry != null ? entry.Sequence.Frames[entry.FrameIndex].Bitmap : null;
                if (selected && surface.Picture != null && !PicturePath.Comparer.Equals(presentedPath, path)) {
                    desired = null;
                }
                if (!Object.ReferenceEquals(target.AnimationFrame, desired)) {
                    target.AnimationFrame = desired;
                    target.InvalidateVisual();
                }
            }
        }

        void PumpGridAnimationQueue(int gridCells) {
            if (gridSide <= 1 || gridClosed || gridAnimQueue.Count == 0) return;
            if (gridAnimCts == null) gridAnimCts = new CancellationTokenSource();

            while (gridAnimActiveWorkers < MaxGridAnimWorkers && gridAnimQueue.Count > 0) {
                string path = gridAnimQueue.Dequeue();
                if (!IsPathOnCurrentGridPage(path) || gridAnimScheduler.Contains(path) || gridAnimNonAnimated.Contains(path) || gridAnimBudgetSkipped.ContainsKey(path)) {
                    gridAnimPending.Remove(path);
                    continue;
                }
                long remaining = gridAnimScheduler.RemainingBudget(loader.AnimationCapacity);
                var opts = AnimatedDecodeOptions.ForGridCell(gridCells,gridAnimPending.Count,remaining);
                if (opts.MaxBytes == 0) {
                    gridAnimPending.Remove(path);
                    gridAnimBudgetSkipped[path]=1;
                    continue;
                }

                int gen = gridAnimGeneration;
                CancellationToken token = gridAnimCts.Token;
                gridAnimActiveWorkers++;

                Task.Run(()=>DecodeBudgetedAnimation(path,token,opts)).ContinueWith(delegate(Task<AnimatedSequence> t) {
                    var result=t.Status==TaskStatus.RanToCompletion?t.Result:null;
                    if (Dispatcher.HasShutdownStarted) {if(result!=null)result.Release();return;}
                    Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(delegate {
                        if (gen != gridAnimGeneration || gridClosed || gridSide <= 1) {
                            if(result!=null)result.Release();return;
                        }
                        gridAnimActiveWorkers = Math.Max(0, gridAnimActiveWorkers - 1);
                        gridAnimPending.Remove(path);

                        if (!token.IsCancellationRequested && !t.IsFaulted && !t.IsCanceled) {
                            if (IsPathOnCurrentGridPage(path)) {
                                if (t.Result != null && t.Result.Frames != null && t.Result.Frames.Length > 1) {
                                    if (gridAnimScheduler.TryAdd(path, t.Result, MonotonicMs(), loader.AnimationCapacity)) {
                                        result=null; // resident sequence now owns the reservation
                                        ApplyGridAnimationFrames();
                                        if (!gridAnimTimer.IsEnabled && !cropActive && !animModalSuspended && WindowState != WindowState.Minimized) {
                                            ScheduleNextGridAnimationTick(20);
                                        }
                                    } else {
                                        gridAnimBudgetSkipped[path]=result.TotalBytes;
                                    }
                                } else if(opts.MinimumRetryBytes>0) {
                                    gridAnimBudgetSkipped[path]=opts.MinimumRetryBytes;
                                } else {
                                    gridAnimNonAnimated.Add(path);
                                }
                            }
                        }

                        if(result!=null)result.Release();
                        PumpGridAnimationQueue(PageCount(PageStart));
                    }));
                });
            }
        }

        void ScheduleNextGridAnimationTick(int delayMs) {
            gridAnimTimer.Stop();
            if (gridSide <= 1 || gridClosed || cropActive || animModalSuspended || WindowState == WindowState.Minimized || gridAnimScheduler.Count == 0)
                return;
            gridAnimTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(15, Math.Min(1000, delayMs)));
            gridAnimTimer.Start();
        }

        void OnGridAnimationTick() {
            gridAnimTimer.Stop();
            if (gridSide <= 1 || gridClosed || cropActive || animModalSuspended || WindowState == WindowState.Minimized || gridAnimScheduler.Count == 0)
                return;
            int nextWaitMs;
            var updated = gridAnimScheduler.AdvanceDue(MonotonicMs(), out nextWaitMs);
            if (updated.Count > 0) {
                ApplyGridAnimationFrames();
            }
            if (nextWaitMs > 0 && gridAnimScheduler.Count > 0) {
                ScheduleNextGridAnimationTick(nextWaitMs);
            }
        }
    }
}
