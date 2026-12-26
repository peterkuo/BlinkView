using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace BlinkView {
    sealed class PdfRefinement {
        readonly ImageSource image;
        readonly Rect bounds;
        public readonly bool ResizePreview;
        public PdfRefinement(ImageSource image,Rect bounds,bool resizePreview=false) {
            this.image=image;this.bounds=bounds;ResizePreview=resizePreview;
        }
        public ImageSource Image {get {return image;}}
        public Rect Bounds {get {return bounds;}}
        public bool CoversPage {get {return bounds.X==0&&bounds.Y==0&&bounds.Width==1&&bounds.Height==1;}}
        public void Draw(DrawingContext dc,Rect page) {
            dc.DrawImage(image,new Rect(page.X+bounds.X*page.Width,page.Y+bounds.Y*page.Height,
                bounds.Width*page.Width,bounds.Height*page.Height));
        }
    }

    sealed partial class Viewer {
        const string PdfTraditionalOriginalTip="這頁顯示原文：沒有需要轉換的文字，或無法安全保留版面。";
        const string PdfOriginalFontTip="這頁沿用原字體。文字無法獨立替換，或所選字體未安裝。";
        static readonly string[] PdfReadingFontNames={"原始字體","黑體","宋體","圓體","楷書","新細明體"};
        string pdfTraditionalDocument;
        bool pdfTraditionalDocumentHasText,pdfTraditionalClosed;
        string pdfTextOverrideDocument;
        PdfTextRule pdfTextOverrideRule;

        static string PdfTextRuleLabel(PdfTextRule rule) {
            switch(rule) {
                case PdfTextRule.Taiwan:return I18n.T("簡體 → 臺灣正體");
                case PdfTextRule.TaiwanPhrases:return I18n.T("簡體 → 臺灣正體＋臺灣常用詞");
                case PdfTextRule.Simplified:return I18n.T("繁體 → 簡體");
                case PdfTextRule.Japanese:return I18n.T("日文舊字體 → 新字體");
                case PdfTextRule.Portuguese:return I18n.T("葡萄牙語舊拼法 → AO1990");
                default:var entry=PdfTextPlugin.Provider(rule);return entry==null?I18n.T("原文"):entry.Title;
            }
        }

        static string PdfTextRuleExample(PdfTextRule rule) {
            switch(rule) {
                case PdfTextRule.Taiwan:return "数据库 → 數據庫";
                case PdfTextRule.TaiwanPhrases:return "数据库 → 資料庫";
                case PdfTextRule.Simplified:return "學習 → 学习";
                case PdfTextRule.Japanese:return "國 → 国";
                case PdfTextRule.Portuguese:return "acção → ação";
                default:return String.Empty;
            }
        }

        bool HasPdfTextOverride(string document) {
            return document!=null&&String.Equals(pdfTextOverrideDocument,document,StringComparison.OrdinalIgnoreCase);
        }

        void ApplyPdfTextRules() {
            var defaultRule=settings.PdfTraditionalEnabled?PdfTextPlugin.Get(settings.PdfTextDefaultRule):null;
            var overrideRule=PdfTextPlugin.Get(pdfTextOverrideRule);
            loader.SetPdfTextConversion(defaultRule,pdfTextOverrideDocument,overrideRule);
            version=loader.RequestGeneration;
            RefreshPdfPages(true);
            RefreshInspectorIfOpen();
            UpdatePdfTraditional();
        }

        void SetPdfTextRuleForDocument(PdfTextRule? rule) {
            string document=PdfDocumentOf(current);
            if(document==null)return;
            if(!rule.HasValue&&!HasPdfTextOverride(document))return;
            pdfTextOverrideDocument=rule.HasValue?document:null;
            pdfTextOverrideRule=rule.GetValueOrDefault();
            ApplyPdfTextRules();
        }

        void PopulatePdfTextRules(MenuItem menu) {
            string document=PdfDocumentOf(current);
            if(document==null)return;
            bool hasOverride=HasPdfTextOverride(document);
            var preset=Command("沿用偏好",()=>SetPdfTextRuleForDocument(null));
            PdfTextRule defaultRule=settings.PdfTraditionalEnabled&&PdfTextPlugin.Get(settings.PdfTextDefaultRule)!=null
                ?settings.PdfTextDefaultRule:PdfTextRule.Original;
            preset.Header=I18n.T("沿用偏好")+" · "+PdfTextRuleLabel(defaultRule);
            preset.IsCheckable=true;preset.IsChecked=!hasOverride;
            menu.Items.Add(preset);
            foreach(var rule in PdfTextPlugin.Rules) {
                var item=Command("",()=>SetPdfTextRuleForDocument(rule),
                    enabled:rule==PdfTextRule.Original||PdfTextPlugin.Get(rule)!=null);
                item.Header=PdfTextRuleLabel(rule);
                item.IsCheckable=true;
                item.IsChecked=hasOverride&&pdfTextOverrideRule==rule;
                menu.Items.Add(item);
            }
        }

        readonly ReadingMetrics readingMetrics=new ReadingMetrics();
        void InitializePdfTraditional() {
            readingMetrics.Monitor.Report=(path,message)=>{
                AppLog.QueuePdfQuality("pid="+stripLogProcessId+" document="+AppLog.SafeName(Path.GetDirectoryName(path))+
                    " page="+AppLog.SafeName(path)+" "+message+" cacheMiB="+(loader.CacheBytes>>20)+"/"+(loader.CacheBudget>>20)+
                    " budgetMiB="+(loader.ReadingBudget>>20)+" pressure="+loader.MemoryPressure+
                    " runningPage="+(pdfQualityRunning==null?"-":AppLog.SafeName(pdfQualityRunning.Path)));
            };
            Rect view=Rect.Empty;
            surface.PdfDisplayImage=()=>{
                var pic=surface.Picture;
                var latest=PdfPageDisplayImage(presentedPath,pic);
                view=Rect.Empty;
                if(pic==null||!PdfSource.IsEntry(presentedPath)||presentedPath!=current)return latest;
                double width=pic.Width*surface.Zoom*surface.DeviceScale;
                view=PdfVisibleBounds(pic);
                return StripRegionForDisplay(presentedPath,pic,width,view,latest);
            };
            surface.PdfPainted=best=>{
                if(stripMode||view.IsEmpty||gridSide!=1)return;
                var pic=surface.Picture;
                double zoom=surface.Zoom*surface.DeviceScale,width=pic.Width*zoom;
                bool baseReady=pic.PixelWidth+1>=(pic.PdfNativeImagePage?Math.Min(width,pic.Width):width);
                bool moving=surface.FlowFirst&&surface.ScalingMode!=0&&surface.ScalingMode!=3&&
                    RenderOptions.GetBitmapScalingMode(surface)==BitmapScalingMode.Linear;
                var monitor=readingMetrics.Monitor;
                monitor.Begin();
                if(best!=null&&!best.ResizePreview)monitor.Band(best.Bounds);
                monitor.Observe(presentedPath,false,width,surface.DeviceScale,zoom,view,pic.PixelWidth,baseReady,moving);
                monitor.End();
                readingMetrics.Paint(monitor.Sharp);
            };
            pdfZoomRenderTimer.Tick+=delegate {pdfZoomRenderTimer.Stop();StartPdfZoomRender();};
            pdfSkimTimer.Tick+=delegate {EndPdfSkim(true);};
            Activated+=delegate {QueuePdfZoomRender();};
            Closed+=delegate {pdfTraditionalClosed=true;StopPdfPageScroll();ClearPdfZoomRender();};
        }

        int pdfScrollDirection,pdfScrollCrossing;
        Picture pdfScrollPicture;
        double pdfScrollStart,pdfScrollTarget,pdfScrollZoom,pdfScrollRendered;
        long pdfScrollStarted;

        void TurnPdfPageFromScroll(int dir) {
            pdfScrollCrossing=dir;
            try {Browse(dir);}
            finally {pdfScrollCrossing=0;}
        }

        bool ScrollPdfPage(int dir,double step,double edge,bool canTurn,bool smooth) {
            pdfScrollDirection=dir;
            double pan=surface.Pan.Y;
            double from=smooth&&pdfScrollPicture==surface.Picture&&pdfScrollZoom==surface.Zoom?pdfScrollTarget:pan;
            double to=Math.Max(-edge,Math.Min(edge,from-dir*step));
            if(to==from) {
                if(canTurn&&Math.Abs(to-pan)<0.5)TurnPdfPageFromScroll(dir);
                return true;
            }
            loader.BeginReaderInput();readingMetrics.Input();
            StopPdfPageScroll();
            if(surface.FitMode)surface.RetainFitPlacement=true;
            readingPace.Move(ReadingSeconds,Math.Abs(to-from)/Math.Max(1,surface.ActualHeight));
            if(smooth) {
                pdfScrollPicture=surface.Picture;pdfScrollZoom=surface.Zoom;
                pdfScrollStart=pdfScrollRendered=pan;pdfScrollTarget=to;pdfScrollStarted=Stopwatch.GetTimestamp();
                CompositionTarget.Rendering+=OnPdfPageScrollFrame;
                QueuePdfZoomRender(true);
            } else {
                surface.Pan=new Vector(surface.Pan.X,to);
                QueuePdfZoomRender(true);
                surface.Refresh(true);
            }
            return true;
        }

        void StopPdfPageScroll() {
            if(pdfScrollPicture==null)return;
            CompositionTarget.Rendering-=OnPdfPageScrollFrame;
            pdfScrollPicture=null;
        }

        void OnPdfPageScrollFrame(object sender,EventArgs e) {
            if(!HasPresentedView||surface.Picture!=pdfScrollPicture||surface.Zoom!=pdfScrollZoom||Math.Abs(surface.Pan.Y-pdfScrollRendered)>0.5||
                fileBusy||cropActive||stripMode||WindowState==WindowState.Minimized) {
                StopPdfPageScroll();
                return;
            }
            double t=Math.Min(1.0,(Stopwatch.GetTimestamp()-pdfScrollStarted)*1000.0/(Stopwatch.Frequency*135));
            double ease=1.0-(1-t)*(1-t)*(1-t);
            pdfScrollRendered=pdfScrollStart+(pdfScrollTarget-pdfScrollStart)*ease;
            surface.Pan=new Vector(surface.Pan.X,pdfScrollRendered);
            UpdateReadingProgress();
            if(t>=1.0) {
                StopPdfPageScroll();
                QueuePdfZoomRender(true);
                surface.Refresh();
            } else {
                surface.InvalidateVisual();
                QueuePdfZoomRender(true);
            }
        }

        IEnumerable<string> PdfReadingPagesAhead(string path,int at,int readingDirection) {
            if(settings.PdfScreenLimit==0)yield break;
            string document=PdfDocumentOf(path);
            if(document==null)yield break;
            int step=readingDirection<0?-1:1;
            int limit=ReadingScreens(loader.PdfBaseSeconds(path));
            if(stripMode&&stripPlan.Count==files.Length) {
                double vh=StripViewportHeight();
                int end=stripPlan.FindIndexAtY(stripScrollY+(step>0?vh:0)+step*vh*limit);
                limit=Math.Max(ExpectStripPageTurn?limit:1,(end-at)*step);
                // Before the first wheel sample there is no speed estimate yet.
                // Warm a short runway only in automatic mode. The ordinary
                // speed estimate may extend it, while pressure and pacing win.
                if(settings.PdfPreloadScreens<0&&!stripFitWidth&&stripPhysicalZoom>1&&
                    !loader.MemoryPressure&&stripScaleReplan==0&&limit<3) {
                    var pic=loader.GetBestCached(path);
                    if(pic!=null&&pic.PdfDirectOriginal&&!pic.PdfNativeImagePage&&
                        FitsReadingPage(pic,PdfStripWidth(pic)*surface.DeviceScale))
                        // The seam itself already consumes the first page.
                        // Even Economy needs one more decode while it is visible.
                        limit=Math.Max(limit,settings.ResourceMode==ResourcePolicy.Performance?3:2);
                }
            } else limit=SinglePageHorizon(limit,step);
            // In a paged search jump the next hit replaces a speculative page.
            // A continuous viewport must keep all of its seam bases.
            string hit=stripMode||gridSide!=1||pdfScrollDirection!=0?null:nextSearchPage;
            if(hit!=null&&limit>0&&hit!=path&&IsPdfPageOf(hit,document)) {
                yield return hit;
                limit--;
            } else hit=null;
            for(int i=1;i<=limit;i++) {
                int next=at+i*step;
                if(next<0||next>=files.Length||!String.Equals(document,PdfDocumentOf(files[next]),StringComparison.OrdinalIgnoreCase))yield break;
                if(files[next]==hit) {limit++;continue;}
                yield return files[next];
            }
        }

        int SinglePageHorizon(int screens,int step) {
            if(pdfScrollDirection==0||!HasPresentedView||surface.Picture==null)return screens;
            Rect view=PdfVisibleBounds(surface.Picture);
            if(view.IsEmpty||view.Height<=0)return screens;
            int within=(int)Math.Ceiling(Math.Max(0,step>0?1-view.Bottom:view.Top)/view.Height-0.001);
            return Math.Max(0,screens-within);
        }

        void SetPdfReadingFont(int font,string family="") {
            string document=PdfDocumentOf(current);
            if(document==null)return;
            var previous=loader.DocumentFontChoice(document);
            if((font<0&&previous==null)||(previous!=null&&previous.Preset==font&&previous.Family==family))return;
            var choice=font<0?null:new Loader.FontChoice(font,family);
            if(choice!=null&&(font!=0||family.Length!=0)&&choice.Face==null)return;
            loader.SetDocumentFontChoice(document,choice);
            ReloadPdfReadingPages(document);
        }

        static int pdfRuntimePromptShown;
        bool pdfRuntimePromptQueued;

        // Only a displayed page may ask. Recheck after the render and any pending navigation.
        void QueuePdfRuntimePrompt() {
            if(pdfRuntimePromptQueued||Volatile.Read(ref pdfRuntimePromptShown)!=0)return;
            pdfRuntimePromptQueued=true;
            Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{
                pdfRuntimePromptQueued=false;
                if(!IsLoaded||pdfTraditionalClosed||!IsVisible||!PdfSource.IsEntry(current))return;
                if(!IsActive) {
                    Activated-=RetryPdfRuntimePrompt;
                    Activated+=RetryPdfRuntimePrompt;
                    return;
                }
                var picture=stripMode?loader.GetBestCached(current):HasPresentedView?surface.Picture:null;
                var conversion=loader.PdfTextConversionFor(current);
                if(picture==null||!picture.PdfMissingRuntime||conversion==null||conversion.MissingRuntime==null)return;
                if(Interlocked.Exchange(ref pdfRuntimePromptShown,1)!=0)return;
                ShowPreferenceNote(this,"BlinkView",I18n.T("PDF 文字處理"),new[]{PdfRuntimeMessage()},PdfRuntimeDownload,true);
            }));
        }
        void RetryPdfRuntimePrompt(object sender,EventArgs e) {
            Activated-=RetryPdfRuntimePrompt;
            QueuePdfRuntimePrompt();
        }

        void UpdatePdfTraditional() {
            string document=PdfDocumentOf(current);
            if(!String.Equals(pdfTraditionalDocument,document,StringComparison.OrdinalIgnoreCase)) {
                pdfTraditionalDocument=document;
                pdfTraditionalDocumentHasText=false;
            }
            if(document==null) {
                UpdatePdfOptionsVisibility(false,false);
                return;
            }
            var picture=stripMode?loader.GetBestCached(current):HasPresentedView?surface.Picture:null;
            if(picture!=null&&picture.PdfHasVisibleText)pdfTraditionalDocumentHasText=true;
            if(!pdfTraditionalDocumentHasText&&gridSide>1) {
                for(int slot=0;slot<PageCount(PageStart);slot++) {
                    string path=DisplayedGridPath(slot);
                    var image=GridImage(slot);
                    if(path!=null&&image.Picture!=null&&image.Picture.PdfHasVisibleText&&String.Equals(document,PdfDocumentOf(path),StringComparison.OrdinalIgnoreCase)) {
                        pdfTraditionalDocumentHasText=true;break;
                    }
                }
            }
            bool hasOverride=HasPdfTextOverride(document);
            UpdatePdfOptionsVisibility(true,pdfTraditionalDocumentHasText);
            bool hasText=picture!=null&&picture.PdfHasVisibleText;
            var plan=hasText?picture.PdfReadingPlan:null;
            var rule=hasOverride?pdfTextOverrideRule:settings.PdfTextDefaultRule;
            bool conversionActive=(hasOverride||settings.PdfTraditionalEnabled)&&PdfTextPlugin.Get(rule)!=null;
            bool missingRuntime=conversionActive&&hasText&&picture.PdfMissingRuntime&&PdfTextPlugin.Get(rule).MissingRuntime!=null;
            pdfTextOptions.ToolTip=missingRuntime?PdfRuntimeMessage():
                conversionActive&&hasText&&(plan==null||!plan.IsTextConverted)?I18n.T(PdfTraditionalOriginalTip):null;
            if(missingRuntime)QueuePdfRuntimePrompt();
            var choice=loader.DocumentFontChoice(document);
            bool customFont=choice!=null?choice.Face!=null:settings.PdfReadingFont!=0||settings.PdfReadingFamily.Length!=0;
            pdfFontOptions.ToolTip=customFont&&hasText&&(plan==null||plan.Font==null)?I18n.T(PdfOriginalFontTip):null;
        }

        sealed class PdfZoomRequest {
            WeakReference picture;
            public string Path;
            public Picture Picture {
                get {return picture.Target as Picture;}
                set {picture=new WeakReference(value);}
            }
            public int ScreenDirection,ScreenPage=-1,ScreenGeneration;
            public long WantedAt,TraceId;
            public double DisplayWidth;
            public int Width,Height;
            public Int32Rect Region;
            public long Bytes {get {return Region.IsEmpty?(long)Width*Height*4:(long)Region.Width*Region.Height*4;}}
            public bool Matches(string path,Picture image) {
                return image!=null&&Object.ReferenceEquals(Picture,image)&&String.Equals(Path,path,StringComparison.OrdinalIgnoreCase);
            }
            public bool Covers(PdfZoomRequest other) {
                if(other==null||!Matches(other.Path,other.Picture)||Width!=other.Width||Height!=other.Height)return false;
                return Region.IsEmpty||(!other.Region.IsEmpty&&Region.X<=other.Region.X&&Region.Y<=other.Region.Y&&
                    Region.X+Region.Width>=other.Region.X+other.Region.Width&&Region.Y+Region.Height>=other.Region.Y+other.Region.Height);
            }
            public bool Same(PdfZoomRequest other) {
                return other!=null&&Region==other.Region&&Covers(other);
            }
        }

        readonly DispatcherTimer pdfZoomRenderTimer=new DispatcherTimer(DispatcherPriority.Background) {Interval=TimeSpan.FromMilliseconds(160)};
        CancellationTokenSource pdfZoomRenderJob;
        PdfZoomRequest pdfZoomTarget,pdfZoomAttempted;

        PdfRefinement PdfPageDisplayImage(string path,Picture picture,double stripWidth=0) {
            PdfQualityFrame cached;
            if(path==null||!pdfQualityFrames.TryGetValue(path,out cached)||!cached.Request.Matches(path,picture))return null;
            double width=stripMode?stripWidth*surface.DeviceScale:picture.Width*surface.Zoom*surface.DeviceScale;
            if(Math.Abs(cached.Request.DisplayWidth-width)<=1.0)return cached.Frame;
            // Same page and same base bitmap. Keep better pixels at normalized
            // page coordinates during fit-to-window changes, without claiming
            // that this is an exact render for the new width.
            if(cached.Frame==null||!(stripMode?stripFitWidth:surface.FitMode)||
                cached.Request.Width<=picture.PixelWidth||width<=picture.PixelWidth)return null;
            if(cached.ResizePreview==null)
                cached.ResizePreview=new PdfRefinement(cached.Frame.Image,cached.Frame.Bounds,true);
            return cached.ResizePreview;
        }

        void ClearPdfZoomRender() {
            EndPdfSkim(false);
            pdfWheelPace.Reset();
            stripEntryBase=null;
            readingMetrics.Leave();
            evictedBands.Clear();
            pdfZoomRenderTimer.Stop();
            if(pdfZoomRenderJob!=null)pdfZoomRenderJob.Cancel();
            pdfZoomTarget=pdfZoomAttempted=null;
            ResetPdfLookahead();
            foreach(var frame in stripRegionHistory)RetirePdfFrame(frame);
            foreach(var frame in pdfQualityFrames.Values)RetirePdfFrame(frame);
            failedStripScreen=null;stripRegionHistory.Clear();stripQualityWaits.Clear();stripQualityAction="ViewReset";
            if(loader!=null)loader.ReportQualityBytes(0);
            if(pdfQualityFrames.Count!=0) {pdfQualityFrames.Clear();RedrawPdfTraditional();}
        }

        void QueuePdfZoomRender(bool scrolling=false) {
            if(pdfTraditionalClosed||loader==null)return;
            string document=PdfDocumentOf(current);
            if(document==null||(!stripMode&&gridSide!=1))loader.SetPdfReadingScale(null,1);
            else if(stripMode)loader.SetPdfReadingScale(document,stripFitWidth?1:stripPhysicalZoom,stripWidthReference);
            else if(HasPresentedView&&!singleLoupeActive&&!leftLoupeActive)
                loader.SetPdfReadingScale(document,surface.FitMode?1:surface.Zoom*surface.DeviceScale);
            if(loader.QualityNeedsRoom)TrimPdfQualityCache();
            var request=PlanPdfZoomRender();
            bool changed=request==null?pdfZoomTarget!=null:!request.Same(pdfZoomTarget);
            if(request!=null)request.WantedAt=changed||pdfZoomTarget==null?Stopwatch.GetTimestamp():pdfZoomTarget.WantedAt;
            pdfZoomTarget=request;
            UpdatePdfLookahead();
            if(changed)SchedulePdfQuality(!scrolling&&!stripMode&&pdfScrollPicture==null,scrolling);
        }

        PdfZoomRequest PlanPdfZoomRender() {
            if(fileBusy||benchmarking||restoringWork||WindowState==WindowState.Minimized||
                (!stripMode&&(gridSide!=1||!HasPresentedView||singleLoupeActive||leftLoupeActive))||
                !PdfSource.IsEntry(current)||!String.Equals(Path.GetExtension(current),".png",StringComparison.OrdinalIgnoreCase))return null;
            var picture=stripMode?loader.GetBestCached(current):surface.Picture;
            if(picture==null||picture.Width<=0||picture.Height<=0)return null;
            bool manual=stripMode?!stripFitWidth:!surface.FitMode;
            double dpi=surface.DeviceScale;
            double width=stripMode?stripPlan.WidthOf(index)*dpi:picture.Width*surface.Zoom*dpi;
            // Keep the sampling overlap ahead of a slowly scrolling image. For
            // magnified text with a reusable plan, dispatch the next screen separately.
            bool separate=stripMode&&((manual&&stripPhysicalZoom>1&&picture.PdfReadingPlan!=null)||
                (picture.PdfTextReadingPage&&picture.PixelWidth<picture.Width&&picture.PdfDirectOriginal));
            return PlanPdfQuality(current,picture,width,manual,PdfVisibleBounds(picture),
                stripMode?stripDirection<0:pdfScrollDirection<0,screenOnly:separate);
        }

        PdfZoomRequest PlanPdfQuality(string path,Picture picture,double width,bool manual,Rect visible,bool extendBackward,
            long availableBytes=Int64.MaxValue,bool extendReady=false,bool screenOnly=false) {
            bool stripDetail=stripMode&&PdfBaseUndersized(picture,width);
            bool exact=picture.PdfTextReadingPage&&(manual||PdfBaseUndersized(picture,width));
            double ratio=picture.Height/(double)picture.Width;
            double height=width*ratio;
            if(width<128||height<1||width>Int32.MaxValue||height>Int32.MaxValue||Double.IsNaN(width))return null;
            var request=new PdfZoomRequest {Path=path,Picture=picture,DisplayWidth=width,
                ScreenPage=stripMode&&path==current?index:-1,ScreenGeneration=stripScreenGeneration};
            if(picture.PdfDirectOriginal||picture.PdfReadingPlan!=null&&exact||stripDetail&&CanRefineNativePreview(picture)) {
                if(!stripDetail&&!exact&&width<=picture.PixelWidth*1.02&&height<=picture.PixelHeight*1.02)return null;
                if(!stripDetail&&exact&&Math.Abs(width-picture.PixelWidth)<=Math.Max(3,0.004*width))return null;
                if(visible.IsEmpty)return null;
                int w=(int)Math.Round(width),h=(int)Math.Round(height);
                bool magnifiedText=exact&&width>picture.Width*1.001;
                if(manual&&!screenOnly&&(!magnifiedText||FitsReadingPage(picture,width))&&CanCacheReadingPage(path,picture,w,h,availableBytes)) {
                    request.Width=w;request.Height=h;
                    return request;
                }
                long budget=Math.Min(PdfTraditional.MaxRasterBytes,loader.ReadingBudget);
                var region=PdfSource.ViewportRegion(ref w,ref h,visible,budget);
                if(region.IsEmpty||(!exact&&!stripDetail&&w<=picture.PixelWidth*1.02&&h<=picture.PixelHeight*1.02))return null;
                request.Width=w;request.Height=h;request.Region=region;
                if(!screenOnly&&manual&&settings.PdfScreenLimit>0&&UsesPdfReadingLookahead(picture)) {
                    PdfQualityFrame cached;
                    if(!extendReady&&TryGetPdfQuality(request,out cached)&&cached.Frame!=null)return request;
                    if(pdfQualityRunning!=null&&pdfQualityRunning.Covers(request))return request;
                    // Only the optional extension is smaller. The visible region keeps its scale.
                    long bandBudget=Math.Min(availableBytes,Math.Min(budget,PdfQualityBudget));
                    if(stripMode&&stripPhysicalZoom>1) {
                        // Count the extension only after fitting both neighbours.
                        // At a seam the rest of this screen belongs to another page.
                        double rows=StripViewportHeight()*surface.DeviceScale;
                        long screen=4L*region.Width*(long)Math.Ceiling(rows+PdfSource.RegionPadding);
                        long otherPage=4L*region.Width*(long)Math.Max(0,rows-visible.Height*h);
                        bandBudget=Math.Max(0,bandBudget-2*screen-otherPage);
                    }
                    double available=Math.Min(PdfSource.MaxDirectRasterSide,bandBudget/(4L*region.Width))-PdfSource.RegionPadding;
                    double fraction=available/h;
                    if(fraction>visible.Height) {
                        double heightLimit=Math.Min(1,Math.Min(visible.Height*2.05,fraction));
                        if(!magnifiedText&&fraction>=1)heightLimit=1;
                        double y=extendBackward?visible.Bottom-heightLimit:visible.Top;
                        y=Math.Max(0,Math.Min(1-heightLimit,y));
                        int bw=w,bh=h;
                        var band=PdfSource.ViewportRegion(ref bw,ref bh,new Rect(visible.X,y,visible.Width,heightLimit),bandBudget);
                        if(!band.IsEmpty&&bw==w&&bh==h)request.Region=band;
                    }
                }
                return request;
            }
            if(!exact||Math.Max(ratio,1.0/ratio)>=TallImagePolicy.LongImageAspectRatioThreshold)return null;
            long fullBudget=Math.Min(PdfTraditional.MaxRasterBytes,loader.ReadingBudget);
            int fullWidth=(int)Math.Floor(Math.Min(Math.Min(Math.Round(width),PdfSource.MaxPageRenderWidth),
                Math.Min(Math.Sqrt(fullBudget/(4.0*ratio)),PdfSource.MaxDirectRasterSide/ratio)));
            if(fullWidth<128||Math.Abs(fullWidth-picture.PixelWidth)<=Math.Max(3,0.004*fullWidth))return null;
            request.Width=fullWidth;request.Height=Math.Max(1,(int)Math.Round(fullWidth*ratio));request.Region=Int32Rect.Empty;
            return request;
        }

        bool FitsReadingPage(Picture picture,double width) {
            double height=width*picture.Height/picture.Width;
            return Math.Max(width,height)<=PdfSource.MaxDirectRasterSide&&
                Math.Max(width,height)<TallImagePolicy.LongImageAspectRatioThreshold*Math.Min(width,height)&&
                width*height<=PdfSource.MaxReadingRasterPixels&&width*height*4<=loader.ReadingBudget;
        }

        bool CanCacheReadingPage(string path,Picture picture,int width,int height,long availableBytes) {
            if(!picture.PdfTextReadingPage||loader.MemoryPressure||Math.Max(width,height)>PdfSource.MaxDirectRasterSide)return false;
            long pixels=(long)width*height;
            if(pixels>PdfSource.MaxReadingRasterPixels||pixels*4>Math.Min(availableBytes,PdfQualityBudget)||
                (picture.PdfReadingPlan!=null&&pixels*4>PdfTraditional.MaxRasterBytes))return false;
            PdfQualityFrame attempted;
            if(!pdfQualityFrames.TryGetValue(path,out attempted))return true;
            var failed=attempted.Frame==null?attempted.Request:attempted.Failed;
            return failed==null||!failed.Matches(path,picture)||!failed.Region.IsEmpty||
                failed.Width!=width||failed.Height!=height;
        }

        Rect PdfVisibleBounds(Picture picture) {
            if(stripMode) {
                double vw=StripViewportWidth(),vh=StripViewportHeight(),w=stripPlan.WidthOf(index);
                double h=stripPlan.TopOf(index+1)-stripPlan.TopOf(index);
                if(w<=0||h<=0)return Rect.Empty;
                double x=(vw-w)*0.5+StripItemPan(current,w,vw);
                double y=stripPlan.TopOf(index)-stripScrollY;
                return new Rect(-x/w,-y/h,vw/w,vh/h);
            }
            double panX=surface.FlipHorizontal?-surface.Pan.X:surface.Pan.X;
            int[] crop=ViewportPlan.Crop(picture.Width,picture.Height,surface.ActualWidth,surface.ActualHeight,
                surface.Zoom,panX,surface.Pan.Y,surface.Rotation);
            if(crop==null)return Rect.Empty;
            return new Rect(crop[0]/(double)picture.Width,crop[1]/(double)picture.Height,
                crop[2]/(double)picture.Width,crop[3]/(double)picture.Height);
        }

        long pdfSpeculativeOverlap;
        readonly PdfWheelPace pdfWheelPace=new PdfWheelPace();
        readonly PdfSkimPace pdfSkimPace=new PdfSkimPace();
        readonly DispatcherTimer pdfSkimTimer=new DispatcherTimer(DispatcherPriority.Background);
        void ObservePdfSkim(double screens) {
            if(stripQualityAction!="PageDown"&&stripQualityAction!="PageUp"&&stripQualityAction!="Wheel")return;
            double delay=pdfSkimPace.Move(ReadingSeconds,screens,loader.PdfBaseSeconds(current),pdfSkimTimer.IsEnabled);
            if(delay<=0)return;
            if(!pdfSkimTimer.IsEnabled) {
                var pic=StripCurrentPicture();
                if(pic==null||!pic.PdfTextReadingPage||(!pic.PdfDirectOriginal&&pic.PdfReadingPlan==null))return;
                loader.PdfSkimWidth=910;
                pdfZoomRenderTimer.Stop();
                if(pdfZoomRenderJob!=null&&Volatile.Read(ref pdfQualityForeground)==0)pdfZoomRenderJob.Cancel();
            }
            pdfSkimTimer.Stop();
            pdfSkimTimer.Interval=TimeSpan.FromSeconds(delay);
            pdfSkimTimer.Start();
        }
        void EndPdfSkim(bool resume) {
            pdfSkimPace.Reset();
            if(!pdfSkimTimer.IsEnabled)return;
            pdfSkimTimer.Stop();
            try {
                if(!resume||!stripMode||stripClosed||pdfTraditionalClosed||WindowState==WindowState.Minimized)return;
                pdfWheelPace.Reset();
                QueuePdfZoomRender(true);
                // Reserve visible work before background pages can resume full-size renders.
                pdfZoomRenderTimer.Stop();
                StartPdfZoomRender(true);
            } finally {loader.PdfSkimWidth=0;}
        }
        async void StartPdfZoomRender(bool finishSeam=false) {
            if(pdfTraditionalClosed||pdfZoomRenderJob!=null||pdfSkimTimer.IsEnabled)return;
            // Decode completions can also wake the renderer. Recheck the actual
            // input deadline here, without suppressing already cached detail.
            double delay=stripMode&&stripQualityAction=="Wheel"?pdfWheelPace.WakeDelay(ReadingSeconds):0;
            if(delay>0) {
                pdfZoomRenderTimer.Interval=TimeSpan.FromMilliseconds(Math.Max(1,Math.Ceiling(delay*1000)));
                pdfZoomRenderTimer.Start();
                return;
            }
            var request=PdfQualityForeground();
            bool speculative=request==null;
            if(speculative&&stripMode) {
                request=NextStripScreen(true);
                if(request!=null)speculative=false;
            }
            if(request==null)request=NextPdfLookahead();
            if(request==null)return;
            var picture=request.Picture;
            if(picture==null)return;
            long started=Stopwatch.GetTimestamp();
            int generation=stripScreenGeneration;
            var job=new CancellationTokenSource();
            pdfZoomRenderJob=job;
            pdfQualityRunning=request;
            Volatile.Write(ref pdfQualityForeground,speculative?0:1);
            loader.SetPdfSpeculating(speculative);
            loader.SetVisiblePdfQualityPending(!speculative);
            var theme=PdfSource.ThemeForPage(!picture.PdfNativeImagePage);
            var plan=picture.PdfReadingPlan;
            if(loader.ReadingTrace!=null) {
                request.TraceId=loader.NewTraceId();
                var region=request.Region;
                loader.TraceReading(speculative?"ahead":"visible",request.Path,request.TraceId,
                    region.X,region.Y,region.Width,region.Height);
                loader.TraceReading("dispatch",request.Path,request.TraceId,request.WantedAt,request.Width,request.Height,generation);
            }
            try {
                var result=await Task.Run(()=>{
                    var token=job.Token;
                    if(request.TraceId!=0)loader.TraceReading("render-start",request.Path,request.TraceId);
                    try {
                    using(new PdfSource.PriorityScope(speculative?PdfSource.RenderPriority.Preload:PdfSource.RenderPriority.Foreground,
                        ()=>Volatile.Read(ref pdfQualityForeground)!=0)) {
                        if(!request.Region.IsEmpty) {
                            if(plan!=null)return PdfTraditional.RenderPlanRegion(request.Path,plan,request.Width,request.Height,request.Region,theme,token);
                            return PdfTraditional.RenderOriginalRegion(request.Path,request.Width,request.Height,request.Region,theme,token);
                        }
                        if(plan!=null)return PdfTraditional.RenderPlan(request.Path,plan,request.Width,request.Height,theme,token);
                        if(picture.PdfDirectOriginal)return PdfTraditional.RenderOriginalRegion(request.Path,request.Width,request.Height,
                            new Int32Rect(0,0,request.Width,request.Height),theme,token);
                        return PdfSource.RenderForZoom(request.Path,request.Width,token);
                    }
                    } finally {
                        if(request.TraceId!=0)loader.TraceReading("render-end",request.Path,request.TraceId);
                    }
                },job.Token);
                // A scroll can cancel the old target between raster completion and UI
                // delivery. Only the identical page, projection and live view may reuse it.
                bool partial=job.IsCancellationRequested&&!pdfTraditionalClosed&&result!=null&&
                    VisibleStripFragment(request)&&!request.Covers(pdfZoomTarget);
                if(partial||(!job.IsCancellationRequested&&!pdfTraditionalClosed)) {
                    if(request.TraceId!=0)loader.TraceReading("ui",request.Path,request.TraceId);
                    if(result!=null&&generation==stripScreenGeneration&&!request.Region.IsEmpty) {
                        double elapsed=(Stopwatch.GetTimestamp()-(request.WantedAt>0?request.WantedAt:started))/(double)Stopwatch.Frequency;
                        // A slow recent band matters more than a mean that hides occasional stalls.
                        readingPace.Rendered(elapsed);
                    }
                    CompletePdfQuality(request,result);
                    if(request.TraceId!=0)loader.TraceReading(result==null?"failed":partial?"partial":"delivered",request.Path,request.TraceId);
                } else if(result!=null&&!pdfTraditionalClosed)loader.RetirePdfQuality(result,request.Bytes);
            } catch(OperationCanceledException) { }
            catch(Exception ex) {
                if(!job.IsCancellationRequested) {
                    if(request.TraceId!=0)loader.TraceReading("failed",request.Path,request.TraceId);
                    CompletePdfQuality(request,null);
                    AppLog.Write("PDF zoom","Could not refine page",ex);
                }
            } finally {
                if(request.TraceId!=0&&job.IsCancellationRequested)loader.TraceReading("cancelled",request.Path,request.TraceId);
                if(pdfSpeculativeOverlap!=0) {loader.ReportPdfContention(pdfSpeculativeOverlap);pdfSpeculativeOverlap=0;}
                bool seam=finishSeam&&!speculative&&!job.IsCancellationRequested&&!pdfTraditionalClosed&&
                    stripMode&&!stripClosed&&!pdfSkimTimer.IsEnabled&&generation==stripScreenGeneration;
                loader.SetPdfSpeculating(false);
                pdfZoomRenderJob=null;pdfQualityRunning=null;job.Dispose();
                // Do not wake full-page preloads between the two visible pieces at a page break.
                if(seam&&NextStripScreen(true,false)!=null) {
                    pdfZoomRenderTimer.Stop();
                    StartPdfZoomRender();
                }
                if(pdfZoomRenderJob==null) {
                    loader.SetVisiblePdfQualityPending(false);
                    if(!pdfTraditionalClosed&&!pdfZoomRenderTimer.IsEnabled)SchedulePdfQuality(false);
                }
            }
        }

        sealed class PdfQualityFrame {
            public PdfZoomRequest Request;
            public PdfZoomRequest Failed;
            public PdfRefinement Frame,ResizePreview;
            public bool Speculative;
            public long UsedAt;
        }

        // One worker shares the foreground queue and the bounded viewport cache.
        readonly Dictionary<string,PdfQualityFrame> pdfQualityFrames=new Dictionary<string,PdfQualityFrame>(StringComparer.OrdinalIgnoreCase);
        PdfZoomRequest pdfQualityRunning;
        readonly ReadingPace readingPace=new ReadingPace();
        static double ReadingSeconds {get {return Stopwatch.GetTimestamp()/(double)Stopwatch.Frequency;}}
        int ReadingScreens(double preparation) {
            int limit=settings.PdfScreenLimit;
            return ResourcePolicy.ScreenTarget(settings.ResourceMode,readingPace.Screens(ReadingSeconds,limit,preparation),limit);
        }
        int ReadingScreenDepth {get {return ReadingScreens(readingMetrics.DelayAllowance);}}
        int pdfQualityForeground,pdfQualityWake;
        int pdfAheadDepth=1,pdfAheadWaste,pdfAheadIndex=-1,pdfAheadDirection;
        string pdfAheadDocument;
        double pdfAheadScale,pdfAheadReference;
        Point pdfAheadPan;
        Size pdfAheadViewport;
        bool pdfAheadStrip,pdfAheadFromBottom;
        long pdfAheadSettledAt;

        long PdfQualityBudget {get {return loader.QualityCeiling;}}
        int PdfAheadLimit {get {return Math.Min(pdfAheadDepth,ReadingScreenDepth);}}
        bool CanPreloadPdfQuality {
            get {return IsActive&&WindowState!=WindowState.Minimized&&
                PdfAheadLimit>0&&!loader.MemoryPressure&&!fileBusy&&!benchmarking&&!restoringWork;}
        }

        void ResetPdfLookahead() {
            ResetStripPrediction();
            pdfAheadDocument=null;pdfAheadIndex=-1;pdfAheadDepth=1;pdfAheadWaste=0;
        }

        double PdfStripWidth(Picture picture) {
            if(stripFitWidth)return StripContentWidth();
            double width=picture.Width;
            if(stripWidthReference>0&&Math.Abs(width-stripWidthReference)>stripWidthReference*0.1)width=stripWidthReference;
            return width*stripPhysicalZoom/surface.DeviceScale;
        }

        // A full embedded bitmap already contains every original pixel.
        static bool CanRefineNativePreview(Picture picture) {
            return picture.PdfNativeImagePage&&(picture.PixelWidth<picture.Width||picture.PixelHeight<picture.Height)&&PdfTraditional.HasRenderer;
        }

        static bool PdfBaseUndersized(Picture picture,double width) {
            return Math.Round(width)>picture.PixelWidth||
                Math.Round(width*picture.Height/picture.Width)>picture.PixelHeight;
        }

        bool UsesPdfReadingLookahead(Picture picture) {
            return picture!=null&&(picture.PdfTextReadingPage||
                picture.PdfDirectOriginal&&((!stripMode&&!surface.FitMode)||
                    (settings.PdfPageRenderWidth>0&&(picture.PixelWidth<picture.Width||picture.PixelHeight<picture.Height))));
        }

        void UpdatePdfLookahead() {
            var picture=stripMode?StripCurrentPicture():HasPresentedView?surface.Picture:null;
            if(picture==null&&CanPreloadPdfQuality&&pdfAheadDocument!=null&&
                String.Equals(PdfDocumentOf(current),pdfAheadDocument,StringComparison.OrdinalIgnoreCase))return;
            var doc=stripMode||UsesPdfReadingLookahead(picture)?PdfDocumentOf(current):null;
            bool eligible=picture!=null&&doc!=null&&CanPreloadPdfQuality&&
                (stripMode||gridSide==1&&viewLock==null&&!singleLoupeActive&&!leftLoupeActive&&!longImageScrollActive);
            if(!eligible) {
                if(pdfAheadDocument!=null) {
                    pdfAheadDocument=null;ResetStripPrediction();
                    SchedulePdfQuality(false);
                }
                else if(stripMode)SchedulePdfQuality(false,true);
                return;
            }
            double scale=stripMode?stripPhysicalZoom:surface.Zoom*surface.DeviceScale;
            var viewport=stripMode?new Size(StripViewportWidth(),StripViewportHeight()):surface.RenderSize;
            int step=(stripMode?stripDirection:pdfScrollDirection!=0?pdfScrollDirection:direction)<0?-1:1;
            bool fromBottom=step<0&&(stripMode?!stripPdfPageJump:pdfScrollDirection<0);
            bool sameDocument=String.Equals(doc,pdfAheadDocument,StringComparison.OrdinalIgnoreCase);
            if(!stripMode)RememberPdfPan(SingleReadingWidth(),viewport.Width,surface.Pan.X);
            var pan=new Point(pdfHorizontalFraction,stripMode?0:pdfNarrowPan);
            bool sameView=sameDocument&&pdfAheadStrip==stripMode&&Math.Abs(pdfAheadScale-scale)<1e-7&&
                pdfAheadViewport==viewport&&pdfAheadPan==pan&&(!stripMode||pdfAheadReference==stripWidthReference);
            bool samePositionContext=sameView&&pdfAheadIndex==index&&pdfAheadDirection==step;
            bool moved=stripMode&&Math.Abs(stripScrollY-stripScreenLastY)>0.5;
            if(stripMode) {
                bool adjacentTurn=stripPdfPageJump&&index-pdfAheadIndex==step;
                bool jump=Math.Abs(stripScrollY-stripScreenLastY)>viewport.Height*1.6||
                    (index!=pdfAheadIndex&&stripPdfPageJump);
                if(!sameView||jump)reviewUntil=0;
                else if(moved&&step!=pdfAheadDirection)
                    reviewUntil=ReadingSeconds+(settings.ResourceMode==ResourcePolicy.Performance?20:5);
                if(moved||!sameView)lastStripMove=ReadingSeconds;
                if(!sameView||step!=pdfAheadDirection||(jump&&!adjacentTurn))ResetStripPrediction();
                else if(adjacentTurn)readingPace.Move(ReadingSeconds,1);
                else if(moved)UpdateStripSpeed(viewport.Height);
                stripScreenLastY=stripScrollY;
            }
            if(samePositionContext&&pdfAheadFromBottom==fromBottom) {
                if(moved)SchedulePdfQuality(false,true);
                return;
            }
            int delta=index-pdfAheadIndex;
            if(!sameView||step!=pdfAheadDirection||(delta!=0&&delta!=step)) {
                if(!stripMode)readingPace.Reset();
                pdfAheadDepth=1;
                pdfAheadWaste=0;
            } else if(delta==step) {
                if(!stripMode)readingPace.Move(ReadingSeconds,1);
                double dpi=surface.DeviceScale;
                double bytesPerView=(viewport.Width*dpi+144)*(viewport.Height*dpi+144)*4;
                pdfAheadDepth=(int)Math.Max(1,Math.Min(ReadingScreenDepth,PdfQualityBudget/Math.Max(1,bytesPerView)-2));
            }
            pdfAheadDocument=doc;pdfAheadIndex=index;pdfAheadDirection=step;pdfAheadScale=scale;
            pdfAheadViewport=viewport;pdfAheadStrip=stripMode;pdfAheadPan=pan;pdfAheadReference=stripWidthReference;
            pdfAheadFromBottom=fromBottom;
            if(!sameView)pdfAheadSettledAt=Stopwatch.GetTimestamp()+Stopwatch.Frequency*160/1000;
            PdfQualityFrame arrived;
            if(pdfQualityFrames.TryGetValue(current,out arrived)&&arrived.Request.Matches(current,picture)) {
                arrived.Speculative=false;arrived.UsedAt=Stopwatch.GetTimestamp();
            }
            TrimPdfQualityCache();
            SchedulePdfQuality(!sameView);
        }

        PdfZoomRequest PredictPdfQuality(string path,Picture picture,double scale,bool fromBottom,long availableBytes=Int64.MaxValue,
            bool extendReady=false) {
            if(picture==null||picture.Width<=0||picture.Height<=0)return null;
            bool stripDetail=stripMode&&(picture.PdfDirectOriginal||CanRefineNativePreview(picture))&&
                PdfBaseUndersized(picture,PdfStripWidth(picture)*surface.DeviceScale);
            if(!stripDetail&&(!UsesPdfReadingLookahead(picture)||(!picture.PdfDirectOriginal&&picture.PdfReadingPlan==null)))return null;
            double dpi=surface.DeviceScale;
            if(stripMode) {
                double width=PdfStripWidth(picture),height=Math.Max(1,Math.Round(width*picture.Height/picture.Width));
                double vw=StripViewportWidth(),vh=StripViewportHeight();
                double x=(vw-width)*0.5+StripItemPan(path,width,vw);
                var bounds=new Rect(-x/width,fromBottom?Math.Max(0,1-vh/height):0,vw/width,vh/height);
                return PlanPdfQuality(path,picture,width*dpi,true,bounds,fromBottom,availableBytes,extendReady);
            }
            double zoom=scale/dpi;
            double vwSingle=surface.ActualWidth,vhSingle=surface.ActualHeight;
            double top=picture.PdfTextReadingPage?Math.Max(0,(picture.Height*zoom-vhSingle)*0.5):0;
            var crop=ViewportPlan.Crop(picture.Width,picture.Height,vwSingle,vhSingle,zoom,PdfPan(picture.Width*zoom,vwSingle),fromBottom?-top:top,0);
            if(crop==null)return null;
            var visible=new Rect(crop[0]/(double)picture.Width,crop[1]/(double)picture.Height,
                crop[2]/(double)picture.Width,crop[3]/(double)picture.Height);
            return PlanPdfQuality(path,picture,picture.Width*scale,true,visible,fromBottom,availableBytes);
        }

        bool TryGetPdfQuality(PdfZoomRequest request,out PdfQualityFrame frame) {
            if(pdfQualityFrames.TryGetValue(request.Path,out frame)&&frame.Request.Covers(request)&&
                (frame.Frame!=null||frame.Request.Same(request)))return true;
            foreach(var saved in stripRegionHistory) {
                if(saved.Request.Covers(request)) {frame=saved;return true;}
            }
            // A failed extension suppresses repeat work, but cannot replace pixels.
            if(frame!=null&&frame.Failed!=null&&frame.Failed.Same(request)) {
                frame=new PdfQualityFrame {Request=frame.Failed};return true;
            }
            frame=null;return false;
        }

        PdfZoomRequest PdfQualityForeground() {
            var request=pdfZoomTarget;
            if(request==null||!String.Equals(request.Path,current,StringComparison.OrdinalIgnoreCase)||
                request.Same(pdfZoomAttempted)||WindowState==WindowState.Minimized)return null;
            PdfQualityFrame frame;
            return TryGetPdfQuality(request,out frame)?null:request;
        }

        bool InPdfQualityHorizon(string path) {
            if(pdfAheadIndex<0||pdfAheadDocument==null)return false;
            for(int offset=1;offset<=PdfAheadLimit;offset++) {
                int next=pdfAheadIndex+offset*pdfAheadDirection;
                if(next<0||next>=files.Length)break;
                if(String.Equals(path,files[next],StringComparison.OrdinalIgnoreCase))return true;
            }
            return false;
        }

        int stripScreenDepth=1,stripScreenGeneration;
        double lastStripMove,reviewUntil;
        double stripScreenLastY;
        PdfZoomRequest failedStripScreen;

        void ResetStripPrediction() {
            stripScreenDepth=1;stripScreenGeneration++;stripScreenLastY=stripScrollY;
            readingPace.Reset();failedStripScreen=null;
        }

        void UpdateStripSpeed(double viewportHeight) {
            if(viewportHeight<=0)return;
            double distance=Math.Abs(stripScrollY-stripScreenLastY)/viewportHeight;
            readingPace.Move(ReadingSeconds,distance);
            int wanted=ReadingScreenDepth;
            var picture=StripCurrentPicture();
            if(picture!=null) {
                double dpi=surface.DeviceScale;
                double bytes=(Math.Min(StripViewportWidth(),PdfStripWidth(picture))*dpi+144)*(viewportHeight*dpi+144)*4;
                // Leave headroom for the visible screen and a warm reverse step.
                wanted=(int)Math.Min(wanted,Math.Max(1,PdfQualityBudget/Math.Max(1,bytes)-2));
            }
            stripScreenDepth=wanted;
        }

        // Use cached page dimensions even before the visible strip has measured that page.
        double PredictionHeight(int at,Picture pic) {
            return stripPlan.PixelWidthOf(at)>0||pic==null?stripPlan.HeightOf(at):
                Math.Max(1,PdfStripWidth(pic)*pic.Height/pic.Width);
        }

        bool StripBandNearby(PdfZoomRequest r,bool previous) {
            int at=r.ScreenPage;
            if(!stripMode||at<0||at>=files.Length||at>=stripPlan.Count||index<0||index>=stripPlan.Count||
                files[at]!=r.Path)return false;
            var pic=loader.GetBestCached(r.Path);
            if(!r.Matches(r.Path,pic)||Math.Abs(PdfStripWidth(pic)*surface.DeviceScale-r.DisplayWidth)>1)return false;
            double top=stripPlan.TopOf(at);
            double h=PredictionHeight(at,pic),vh=StripViewportHeight(),stride=StripPlan.PageScrollStep(vh);
            double lo=stripScrollY-stride*(stripDirection<0?stripScreenDepth:previous?1:0);
            double hi=stripScrollY+vh+stride*(stripDirection>0?stripScreenDepth:previous?1:0);
            return top+r.Region.Y*h/r.Height<hi&&top+(r.Region.Y+r.Region.Height)*h/r.Height>lo;
        }

        bool StripScreenStillUseful(PdfZoomRequest r) {
            return CanPreloadPdfQuality&&r.ScreenGeneration==stripScreenGeneration&&r.ScreenDirection==stripDirection&&
                StripBandNearby(r,false);
        }

        bool SingleScreenUseful(PdfZoomRequest request) {
            return !stripMode&&CanPreloadPdfQuality&&request.ScreenDirection==pdfScrollDirection&&
                request.Matches(current,surface.Picture)&&Math.Abs(request.DisplayWidth-surface.Zoom*surface.DeviceScale*surface.Picture.Width)<=1;
        }

        PdfZoomRequest NextSingleScreen() {
            var pic=surface.Picture;
            if(pic==null||surface.Rotation!=0)return null;
            var view=PdfVisibleBounds(pic);
            if(view.IsEmpty||view.Height<=0)return null;
            double start=view.Y,width=pic.Width*surface.Zoom*surface.DeviceScale;
            for(int i=1;i<=ReadingScreenDepth;i++) {
                double next=Math.Max(0,Math.Min(1-view.Height,start+i*view.Height*pdfScrollDirection));
                if(Math.Abs(next-view.Y)<1e-7)break;
                view.Y=next;
                var request=PlanPdfQuality(current,pic,width,true,view,pdfScrollDirection<0,PdfQualityBudget,false,true);
                PdfQualityFrame frame;
                if(request==null||TryGetPdfQuality(request,out frame))continue;
                if(request.Same(failedStripScreen)||!ReserveStripBand(request.Bytes))return null;
                request.ScreenDirection=pdfScrollDirection;request.ScreenPage=index;
                return request;
            }
            return null;
        }

        bool ReserveStripBand(long bytes) {
            long available=PdfQualityBudget-bytes;
            foreach(var frame in pdfQualityFrames.Values)if(frame.Frame!=null)available-=frame.Request.Bytes;
            foreach(var frame in stripRegionHistory)if(StripBandNearby(frame.Request,true))available-=frame.Request.Bytes;
            if(available<0)return false;
            for(int i=0;i<stripRegionHistory.Count;) {
                var r=stripRegionHistory[i].Request;
                if(StripBandNearby(r,true)) {i++;continue;}
                if(r.Bytes>available)RemoveStripBand(i);
                else {available-=r.Bytes;i++;}
            }
            return true;
        }

        // Keep visible pixels and anything nearer than this prediction. A frame
        // from an earlier page can live in either cache after crossing a page edge.
        int StripKeepRank(PdfQualityFrame frame,double vh,double stride) {
            var r=frame.Request;
            int at=r.ScreenPage;
            if(at<0||at>=stripPlan.Count||at>=files.Length||files[at]!=r.Path)return Int32.MaxValue;
            var picture=loader.GetBestCached(r.Path);
            if(!r.Matches(r.Path,picture)||Math.Abs(PdfStripWidth(picture)*surface.DeviceScale-r.DisplayWidth)>1)return Int32.MaxValue;
            double top=stripPlan.TopOf(at),h=PredictionHeight(at,picture);
            double lo=top,hi=top+h;
            if(!r.Region.IsEmpty) {
                lo=top+h*r.Region.Y/r.Height;
                hi=top+h*(r.Region.Y+r.Region.Height)/r.Height;
            }
            if(lo<stripScrollY+vh&&hi>stripScrollY) {
                // Consecutive screens overlap. The trailing band can leave if
                // another resident band already supplies every visible pixel of it.
                bool forward=stripDirection>=0;
                if(!r.Region.IsEmpty&&(forward?lo<stripScrollY&&hi<=stripScrollY+vh:hi>stripScrollY+vh&&lo>=stripScrollY)) {
                    double first=Math.Max(r.Region.Y,(stripScrollY-top)*r.Height/h);
                    double last=Math.Min(r.Region.Y+r.Region.Height,(stripScrollY+vh-top)*r.Height/h);
                    foreach(var other in pdfQualityFrames.Values.Concat(stripRegionHistory)) {
                        var cover=other.Request;
                        if(other==frame||other.Frame==null||!cover.Matches(r.Path,picture)||cover.Width!=r.Width||cover.Height!=r.Height)continue;
                        var b=cover.Region;
                        if(b.IsEmpty)return 2;
                        if(b.X<=r.Region.X&&b.X+b.Width>=r.Region.X+r.Region.Width&&b.Y<=first&&b.Y+b.Height>=last&&
                            (forward?b.Y+b.Height>r.Region.Y+r.Region.Height:b.Y<r.Region.Y))return 2;
                    }
                }
                return 0;
            }
            bool below=lo>=stripScrollY+vh;
            if(stripAdjacentPageTurn&&ExpectStripPageTurn&&at==index+pdfAheadDirection&&
                (r.Region.IsEmpty||(pdfAheadFromBottom?r.Region.Y+r.Region.Height==r.Height:r.Region.Y==0)))return 1;
            double gap=below?lo-stripScrollY-vh:stripScrollY-hi;
            if(below!=(stripDirection>=0))return gap<stride?2:Int32.MaxValue;
            if(gap>=stride*stripScreenDepth)return Int32.MaxValue;
            return gap<stride?1:2+(int)(gap/stride);
        }

        bool ReserveUpcomingBand(long bytes,int screens,double vh,double stride,bool reserve) {
            long needed=bytes-PdfQualityBudget;
            foreach(var frame in pdfQualityFrames.Values)if(frame.Frame!=null)needed+=frame.Request.Bytes;
            foreach(var frame in stripRegionHistory)needed+=frame.Request.Bytes;
            if(needed<=0)return true;
            int keep=screens==1?1:screens+1;
            var victims=pdfQualityFrames.Values.Concat(stripRegionHistory)
                .Where(f=>f.Frame!=null).Select(f=>new {Frame=f,Rank=StripKeepRank(f,vh,stride)})
                .Where(x=>x.Rank>keep).OrderByDescending(x=>x.Rank).ThenBy(x=>x.Frame.UsedAt).ToArray();
            if(victims.Sum(x=>x.Frame.Request.Bytes)<needed)return false;
            if(!reserve)return true;
            foreach(var victim in victims) {
                var frame=victim.Frame;
                if(!stripRegionHistory.Remove(frame))pdfQualityFrames.Remove(frame.Request.Path);
                NoteEviction(frame);
                needed-=frame.Request.Bytes;
                if(needed<=0)break;
            }
            return true;
        }

        PdfZoomRequest NextStripScreen(bool visibleOnly=false,bool reserve=true) {
            if(!stripMode||index<0||index>=stripPlan.Count)return null;
            double vh=StripViewportHeight(),vw=StripViewportWidth();
            if(vh<=0||vw<=0)return null;
            double stride=StripPlan.PageScrollStep(vh);
            // Walk the continuous layout from the near edge in reading order, splitting each
            // predicted viewport at real PDF page boundaries. Screen zero covers a visible neighbour.
            int step=stripDirection<0?-1:1;
            int first=stripPlan.FindIndexAtY(stripScrollY+(step<0?vh-0.001:0));
            if(first<0)return null;
            string document=PdfDocumentOf(current);
            if(document==null)return null;
            for(int n=visibleOnly?0:1;n<=(visibleOnly?0:Math.Min(stripScreenDepth,ReadingScreenDepth));n++) {
                int at=first;double top=stripPlan.TopOf(first);
                double y=stripScrollY+n*stride*step;
                while(at>=0&&at<files.Length) {
                    string path=files[at];
                    if(!String.Equals(PdfDocumentOf(path),document,StringComparison.OrdinalIgnoreCase))return null;
                    var picture=loader.GetBestCached(path);
                    if(picture==null) {
                        if(loader.ReadingTrace!=null)loader.TraceReading("need-base",path,0,n);
                        return null;
                    }
                    double h=PredictionHeight(at,picture),bottom=top+h;
                    double start=Math.Max(top,y),end=Math.Min(bottom,y+vh);
                    if(end>start&&(n!=0||at!=index)) {
                        double w=PdfStripWidth(picture),width=w*surface.DeviceScale;
                        if((picture.PdfDirectOriginal||picture.PdfReadingPlan!=null||CanRefineNativePreview(picture))&&
                            PdfBaseUndersized(picture,width)) {
                            double x=(vw-w)*0.5+StripItemPan(path,w,vw);
                            var view=new Rect(-x/w,(start-top)/h,vw/w,(end-start)/h);
                            var request=PlanPdfQuality(path,picture,width,true,view,step<0,PdfQualityBudget,false,true);
                            PdfQualityFrame hit;
                            if(request!=null&&!request.Region.IsEmpty&&!TryGetPdfQuality(request,out hit)) {
                                if(request.Same(failedStripScreen))return null;
                                if(request.Bytes>PdfQualityBudget||(!visibleOnly&&!ReserveUpcomingBand(request.Bytes,n,vh,stride,reserve))) {
                                    if(loader.ReadingTrace!=null)loader.TraceReading("no-room",path,0,n,request.Bytes,PdfQualityBudget,loader.ReadingBudget);
                                    return null;
                                }
                                request.ScreenDirection=step;request.ScreenPage=at;request.ScreenGeneration=stripScreenGeneration;
                                return request;
                            }
                        }
                    }
                    if(step>0?bottom>=y+vh:top<=y)break;
                    at+=step;
                    if(at<0||at>=files.Length)return null;
                    top=step>0?bottom:top-PredictionHeight(at,loader.GetBestCached(files[at]));
                }
            }
            return null;
        }

        bool ExpectStripPageTurn {
            get {return stripMode&&index>=0&&index==stripPageTurnIndex&&index<stripPlan.Count&&
                Math.Abs(stripScrollY-stripPlan.TopOf(index))<=StripViewportHeight()*1.1;}
        }
        PdfZoomRequest NextPdfLookahead(bool reserve=true) {
            if(pdfAheadDocument==null||pdfAheadIndex!=index||!CanPreloadPdfQuality||(!stripMode&&loader.HasVisibleWork)||
               Stopwatch.GetTimestamp()<pdfAheadSettledAt)return null;
            bool turningPages=ExpectStripPageTurn&&stripAdjacentPageTurn;
            if(stripMode&&!turningPages) {
                var upcoming=NextStripScreen(false,reserve);
                if(upcoming!=null||!ExpectStripPageTurn)return upcoming;
            }
            if(!stripMode&&pdfScrollDirection!=0) {
                var local=NextSingleScreen();
                if(local!=null)return local;
            }
            long reserved=stripRegionHistory.Sum(f=>f.Request.Bytes);
            PdfQualityFrame active;
            if(current!=null&&pdfQualityFrames.TryGetValue(current,out active)&&active.Frame!=null)reserved+=active.Request.Bytes;
            int horizon=stripMode?PdfAheadLimit:SinglePageHorizon(PdfAheadLimit,pdfAheadDirection);
            for(int offset=1;offset<=horizon;offset++) {
                int next=pdfAheadIndex+offset*pdfAheadDirection;
                if(next<0||next>=files.Length)break;
                string path=files[next];
                if(!String.Equals(pdfAheadDocument,PdfDocumentOf(path),StringComparison.OrdinalIgnoreCase))break;
                var picture=loader.GetBestCached(path);
                if(picture==null)break;
                bool nextTurn=turningPages&&offset==1;
                long available=nextTurn?PdfQualityBudget:PdfQualityBudget-reserved;
                var request=PredictPdfQuality(path,picture,pdfAheadScale,pdfAheadFromBottom,available,stripMode&&settings.PdfScreenLimit>1);
                if(request==null)continue;
                if(stripMode)request.ScreenPage=next;
                if(request.Bytes>available)break;
                PdfQualityFrame frame;
                if(!TryGetPdfQuality(request,out frame)) {
                    if(nextTurn) {
                        double vh=StripViewportHeight();
                        if(!ReserveUpcomingBand(request.Bytes,1,vh,StripPlan.PageScrollStep(vh),reserve))break;
                    }
                    return request;
                }
                if(frame.Frame!=null)reserved+=frame.Request.Bytes;
            }
            return turningPages?NextStripScreen(false,reserve):null;
        }

        bool VisibleStripFragment(PdfZoomRequest request) {
            if(request.Region.IsEmpty||request.ScreenGeneration!=stripScreenGeneration||!StripBandNearby(request,false))return false;
            double w=PdfStripWidth(request.Picture),vw=StripViewportWidth();
            double x=(vw-w)*0.5+StripItemPan(request.Path,w,vw);
            double top=stripPlan.TopOf(request.ScreenPage),h=PredictionHeight(request.ScreenPage,request.Picture);
            var r=request.Region;
            return x+w*r.X/request.Width<vw&&x+w*(r.X+r.Width)/request.Width>0&&
                top+h*r.Y/request.Height<stripScrollY+StripViewportHeight()&&
                top+h*(r.Y+r.Height)/request.Height>stripScrollY;
        }

        void SchedulePdfQuality(bool settle,bool scrolling=false) {
            if(pdfTraditionalClosed)return;
            var foreground=PdfQualityForeground();
            if(pdfQualityRunning!=null&&!pdfZoomRenderJob.IsCancellationRequested) {
                bool visibleBand=stripMode&&pdfQualityRunning.ScreenDirection!=0&&pdfQualityRunning.ScreenGeneration==stripScreenGeneration&&
                    PdfStripPageVisible(pdfQualityRunning.Path)&&Volatile.Read(ref pdfQualityForeground)!=0;
                bool useful=pdfQualityRunning.ScreenDirection!=0?visibleBand||StripScreenStillUseful(pdfQualityRunning)||SingleScreenUseful(pdfQualityRunning):InPdfQualityHorizon(pdfQualityRunning.Path);
                if(pdfQualityRunning.Covers(foreground)||(stripMode&&foreground==null&&
                    pdfQualityRunning.Covers(NextStripScreen(true,false)))) {
                    Volatile.Write(ref pdfQualityForeground,1);
                    loader.SetPdfSpeculating(false);
                    loader.SetVisiblePdfQualityPending(true);
                }
                else if(foreground!=null||(!CanPreloadPdfQuality&&!visibleBand)||!useful||
                    Stopwatch.GetTimestamp()<pdfAheadSettledAt) {
                    if(foreground!=null&&Volatile.Read(ref pdfQualityForeground)==0&&pdfSpeculativeOverlap==0)
                        pdfSpeculativeOverlap=Stopwatch.GetTimestamp();
                    pdfZoomRenderJob.Cancel();
                }
            }
            if(pdfSkimTimer.IsEnabled)return;
            if(pdfZoomRenderTimer.IsEnabled&&!settle&&(!scrolling||foreground==null||
                pdfZoomRenderTimer.Interval.TotalMilliseconds<=1))return;
            if(foreground==null&&pdfAheadDocument==null&&(!stripMode||PdfDocumentOf(current)==null)) {pdfZoomRenderTimer.Stop();return;}
            long remaining=pdfAheadSettledAt-Stopwatch.GetTimestamp();
            double delay=foreground!=null?1:settle?160:Math.Max(1,Math.Ceiling(1000.0*remaining/Stopwatch.Frequency));
            pdfZoomRenderTimer.Stop();
            pdfZoomRenderTimer.Interval=TimeSpan.FromMilliseconds(delay);
            pdfZoomRenderTimer.Start();
        }

        void QueuePdfQualityAfterDecode() {
            if(pdfTraditionalClosed||Dispatcher.HasShutdownStarted)return;
            if(Interlocked.Exchange(ref pdfQualityWake,1)!=0)return;
            Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{
                Interlocked.Exchange(ref pdfQualityWake,0);
                if(pdfAheadDocument!=null)SchedulePdfQuality(false);
            }));
        }

        PdfQualityFrame PreviousPdfQualityFrame() {
            PdfQualityFrame previous=null;
            foreach(var frame in pdfQualityFrames.Values) {
                if(frame.Speculative||frame.Frame==null||String.Equals(frame.Request.Path,current,StringComparison.OrdinalIgnoreCase))continue;
                if(previous==null||frame.UsedAt>previous.UsedAt)previous=frame;
            }
            return previous;
        }

        int RetentionPriority(PdfQualityFrame frame,PdfQualityFrame previous) {
            int next=index+pdfAheadDirection;
            if(next>=0&&next<files.Length&&String.Equals(frame.Request.Path,files[next],StringComparison.OrdinalIgnoreCase))return 3;
            if(frame==previous)return 2;
            return frame.Speculative&&InPdfQualityHorizon(frame.Request.Path)?1:0;
        }

        // Previously drawn and predicted strip regions share the quality budget across page turns.
        readonly List<PdfQualityFrame> stripRegionHistory=new List<PdfQualityFrame>();
        readonly Queue<KeyValuePair<long,PdfZoomRequest>> evictedBands=new Queue<KeyValuePair<long,PdfZoomRequest>>();
        void RetirePdfFrame(PdfQualityFrame frame) {
            if(loader!=null&&frame.Frame!=null)loader.RetirePdfQuality(frame.Frame.Image,frame.Request.Bytes);
        }
        void NoteEviction(PdfQualityFrame frame) {
            if(frame.Frame==null)return;
            if(frame.Request.Same(pdfZoomAttempted))pdfZoomAttempted=null;
            RetirePdfFrame(frame);
            if(frame.Request.TraceId!=0)loader.TraceReading("evicted",frame.Request.Path,frame.Request.TraceId);
            readingMetrics.Monitor.Work(frame.Request.Path,"evicted");
            if(frame.Speculative)readingMetrics.Unused();
            long now=Stopwatch.GetTimestamp();
            evictedBands.Enqueue(new KeyValuePair<long,PdfZoomRequest>(now,frame.Request));
            while(evictedBands.Count>128||now-evictedBands.Peek().Key>30*Stopwatch.Frequency)evictedBands.Dequeue();
        }
        void RemoveStripBand(int i) {
            NoteEviction(stripRegionHistory[i]);
            stripRegionHistory.RemoveAt(i);
        }
        void TrimStripRegions(long available) {
            for(int i=0;i<stripRegionHistory.Count;) {
                var r=stripRegionHistory[i].Request;
                if(r.Picture==null||(!stripMode&&r.Path!=current)||
                    r.Bytes>available)
                    RemoveStripBand(i);
                else {available-=r.Bytes;i++;}
            }
        }

        // Keep the actual screen window, not the whole page that contains it.
        // Use the same layout coordinates as painting. A frame intersecting
        // the viewport always survives, even while the document is inactive.
        bool OutsideReadingWindow(PdfQualityFrame frame,double lo,double hi,long stale) {
            var r=frame.Request;
            int at=r.ScreenPage;
            if(at<0||at>=stripPlan.Count||files[at]!=r.Path)
                return r.Path!=current&&r.Path!=presentedPath&&!PdfStripPageVisible(r.Path);
            double top=stripPlan.TopOf(at),height=PredictionHeight(at,r.Picture);
            double start=top,end=top+height;
            if(!r.Region.IsEmpty) {
                start+=height*r.Region.Y/r.Height;
                end=top+height*(r.Region.Y+r.Region.Height)/r.Height;
            }
            if(start<hi&&end>lo)return false;
            // A page command predicts the next page's edge even when the
            // intervening page spans many screens. Do not evict and requeue it.
            if(r.ScreenDirection==0&&ExpectStripPageTurn&&InPdfQualityHorizon(r.Path)&&
                (r.Region.IsEmpty||(pdfAheadFromBottom?r.Region.Y+r.Region.Height==r.Height:r.Region.Y==0)))return false;
            return frame.UsedAt<=stale;
        }

        void TrimPdfQualityCache() {
            long bytes=0;
            int unused=0;
            var remove=new List<string>();
            double vh=stripMode&&stripPlan.Count==files.Length?StripViewportHeight():0;
            double stride=vh>0?StripPlan.PageScrollStep(vh):0;
            bool pressure=loader.MemoryPressure;
            double now=ReadingSeconds;
            bool idle=!IsActive||now-lastStripMove>2;
            int ahead=pressure||idle?1:Math.Max(1,stripScreenDepth);
            int trail=ResourcePolicy.HistoryScreens(settings.ResourceMode,ahead,now<reviewUntil,idle,pressure);
            double lo=stripScrollY-stride*(stripDirection<0?ahead:trail);
            double hi=stripScrollY+vh+stride*(stripDirection<0?trail:ahead);
            long ticks=Stopwatch.GetTimestamp();
            long stale=ticks-(pressure?0:ResourcePolicy.HistorySeconds(settings.ResourceMode,IsActive))*Stopwatch.Frequency;
            // Full photos may be expensive to reopen. Cheap bands age sooner:
            // keep a short burst in Performance, longer during comparisons.
            long cutoff=ticks;
            if(settings.ResourceMode==ResourcePolicy.Performance&&!pressure)
                cutoff-=(now<reviewUntil?20:5)*Stopwatch.Frequency;
            if(vh>0) {
                for(int i=stripRegionHistory.Count-1;i>=0;i--)
                    if(OutsideReadingWindow(stripRegionHistory[i],lo,hi,cutoff))RemoveStripBand(i);
            } else if(!stripMode&&stripRegionHistory.Count>0&&HasPresentedView&&surface.Picture!=null) {
                var view=PdfVisibleBounds(surface.Picture);
                if(!view.IsEmpty&&view.Height>0) {
                    view.Inflate(0,view.Height*Math.Max(trail,ReadingScreenDepth));
                    for(int i=stripRegionHistory.Count-1;i>=0;i--) {
                        var saved=stripRegionHistory[i];
                        if(saved.UsedAt<=cutoff&&!saved.Frame.Bounds.IntersectsWith(view))RemoveStripBand(i);
                    }
                }
            }
            foreach(var pair in pdfQualityFrames) {
                var frame=pair.Value;
                bool expired=vh>0?OutsideReadingWindow(frame,lo,hi,cutoff):
                    !stripMode&&!frame.Speculative&&frame.UsedAt<=stale&&pair.Key!=current&&pair.Key!=presentedPath;
                if(expired||frame.Request.Picture==null||frame.Speculative&&(!CanPreloadPdfQuality||!InPdfQualityHorizon(pair.Key)&&
                    !String.Equals(pair.Key,current,StringComparison.OrdinalIgnoreCase)&&
                    !String.Equals(pair.Key,presentedPath,StringComparison.OrdinalIgnoreCase))) {
                    if(vh>0&&frame.Frame!=null&&StripKeepRank(frame,vh,stride)==0) {
                        frame.Speculative=false;bytes+=frame.Request.Bytes;continue;
                    }
                    if(frame.Speculative&&frame.Frame!=null)unused++;
                    remove.Add(pair.Key);
                } else if(frame.Frame!=null)bytes+=frame.Request.Bytes;
            }
            foreach(string path in remove) {NoteEviction(pdfQualityFrames[path]);pdfQualityFrames.Remove(path);}
            if(loader.MemoryPressure) {stripScreenDepth=1;pdfAheadDepth=1;pdfAheadWaste=0;}
            else if(unused>0&&(pdfAheadWaste+=unused)>=4) {
                pdfAheadDepth=Math.Max(1,pdfAheadDepth-1);pdfAheadWaste=0;
            }
            var previous=loader.MemoryPressure?null:PreviousPdfQualityFrame();
            long budget=PdfQualityBudget;
            if(vh>0) {
                long held=bytes+stripRegionHistory.Sum(f=>f.Request.Bytes);
                if(held>budget) {
                    var victims=pdfQualityFrames.Values.Concat(stripRegionHistory)
                        .Where(f=>f.Frame!=null).Select(f=>new {Frame=f,Rank=StripKeepRank(f,vh,stride)})
                        .Where(x=>x.Rank>0).OrderByDescending(x=>x.Rank).ThenBy(x=>x.Frame.UsedAt).ToArray();
                    foreach(var victim in victims) {
                        var frame=victim.Frame;
                        if(!stripRegionHistory.Remove(frame))pdfQualityFrames.Remove(frame.Request.Path);
                        NoteEviction(frame);
                        held-=frame.Request.Bytes;
                        if(held<=budget)break;
                    }
                    // Rank zero is the live display. Charge it in full even when a
                    // smaller grant arrives, and trim again once the view moves.
                    loader.ReportQualityBytes(held);
                    return;
                }
            }
            while(bytes>budget) {
                PdfQualityFrame oldest=null;
                foreach(var frame in pdfQualityFrames.Values) {
                    if(String.Equals(frame.Request.Path,current,StringComparison.OrdinalIgnoreCase)||
                        String.Equals(frame.Request.Path,presentedPath,StringComparison.OrdinalIgnoreCase))continue;
                    int rank=RetentionPriority(frame,previous);
                    if(oldest==null||rank<RetentionPriority(oldest,previous)||
                        rank==RetentionPriority(oldest,previous)&&frame.UsedAt<oldest.UsedAt)oldest=frame;
                }
                if(oldest==null&&previous!=null&&
                    !String.Equals(previous.Request.Path,presentedPath,StringComparison.OrdinalIgnoreCase))oldest=previous;
                if(oldest==null)break;
                if(oldest==previous)previous=null;
                NoteEviction(oldest);
                pdfQualityFrames.Remove(oldest.Request.Path);
                if(oldest.Frame!=null)bytes-=oldest.Request.Bytes;
            }
            TrimStripRegions(budget-bytes);
            loader.ReportQualityBytes(bytes+stripRegionHistory.Sum(f=>f.Request.Bytes));
        }

        void CompletePdfQuality(PdfZoomRequest request,ImageSource result) {
            readingMetrics.Monitor.Work(request.Path,result==null?"failed":
                pdfQualityFrames.ContainsKey(request.Path)?"completed-with-prior":"completed");
            if(result!=null&&evictedBands.Count>0) {
                long cutoff=Stopwatch.GetTimestamp()-30*Stopwatch.Frequency;
                if(evictedBands.Any(e=>e.Key>=cutoff&&e.Value.Same(request)))readingMetrics.Rebuilt();
            }
            bool foreground=request.Covers(pdfZoomTarget);
            if(!foreground&&(request.ScreenDirection!=0||result!=null&&VisibleStripFragment(request))) {
                bool visible=stripMode&&PdfStripPageVisible(request.Path)&&request.ScreenGeneration==stripScreenGeneration;
                if(!visible&&!StripScreenStillUseful(request)&&!SingleScreenUseful(request)) {
                    if(result!=null)loader.RetirePdfQuality(result,request.Bytes);
                    return;
                }
                if(result==null) {failedStripScreen=request;return;}
                var region=request.Region;
                var area=new Rect(region.X/(double)request.Width,region.Y/(double)request.Height,
                    region.Width/(double)request.Width,region.Height/(double)request.Height);
                stripRegionHistory.Insert(0,new PdfQualityFrame {Request=request,Frame=new PdfRefinement(result,area),
                    Speculative=Volatile.Read(ref pdfQualityForeground)==0,UsedAt=Stopwatch.GetTimestamp()});
                TrimPdfQualityCache();
                if(visible||!stripMode)RedrawPdfTraditional();
                return;
            }
            if(foreground)pdfZoomAttempted=request;
            if(foreground||CanPreloadPdfQuality&&InPdfQualityHorizon(request.Path)) {
                Rect bounds=request.Region.IsEmpty?new Rect(0,0,1,1):new Rect(
                    request.Region.X/(double)request.Width,request.Region.Y/(double)request.Height,
                    request.Region.Width/(double)request.Width,request.Region.Height/(double)request.Height);
                PdfQualityFrame old;
                if(result==null&&pdfQualityFrames.TryGetValue(request.Path,out old)&&old.Frame!=null) {
                    if(!old.Request.Covers(request))old.Failed=request;
                    if(request.Region.IsEmpty&&request.Same(pdfZoomTarget)&&request.Picture!=null)
                        QueuePdfZoomRender(true);
                    return;
                }
                if(foreground&&request.Path==current&&result!=null&&!request.Region.IsEmpty&&
                    request.Picture!=null&&pdfQualityFrames.TryGetValue(request.Path,out old)&&
                    old.Frame!=null&&!old.Request.Region.IsEmpty&&old.Request.Matches(request.Path,request.Picture)&&
                    old.Request.Width==request.Width&&old.Request.Height==request.Height&&!request.Covers(old.Request))
                {
                    old.Request.ScreenPage=index;
                    stripRegionHistory.Insert(0,old);
                } else if(pdfQualityFrames.TryGetValue(request.Path,out old))RetirePdfFrame(old);
                pdfQualityFrames[request.Path]=new PdfQualityFrame {Request=request,
                    Frame=result==null?null:new PdfRefinement(result,bounds),
                    Speculative=!foreground,UsedAt=Stopwatch.GetTimestamp()};
                TrimPdfQualityCache();
                if(result!=null&&(foreground||PdfStripPageVisible(request.Path)))RedrawPdfTraditional();
            } else if(result!=null)loader.RetirePdfQuality(result,request.Bytes);
            var picture=request.Picture;
            if(result==null&&request.Region.IsEmpty&&request.Same(pdfZoomTarget)&&picture!=null&&(picture.PdfDirectOriginal||picture.PdfReadingPlan!=null))
                QueuePdfZoomRender(true);
        }

        bool PdfStripPageVisible(string path) {
            int first,last;
            if(!stripMode||!stripPlan.VisibleRange(stripScrollY,StripViewportHeight(),0,out first,out last))return false;
            for(int i=first;i<=last&&i<files.Length;i++)
                if(String.Equals(files[i],path,StringComparison.OrdinalIgnoreCase))return true;
            return false;
        }

        double? PendingPdfQualityScale() {
            if(!resetViewOnLoad||stripMode||gridSide!=1||viewLock!=null||pendingView!=null||restoringBrowse||
                sequentialHeld||randomHeld||slideAdvancing||WindowState==WindowState.Minimized||loader.MemoryPressure)return null;
            return pdfPageZoom.Peek(PdfDocumentOf(current));
        }

        void RefreshPdfQualityResources() {
            if(pdfAheadDocument==null&&pdfQualityFrames.Count==0&&stripRegionHistory.Count==0&&pdfQualityRunning==null)return;
            TrimPdfQualityCache();
            if(!CanPreloadPdfQuality&&pdfQualityRunning!=null&&Volatile.Read(ref pdfQualityForeground)==0)
                pdfZoomRenderJob.Cancel();
            // A larger local budget or an evicted base becoming available can make
            // a formerly unaffordable viewport admissible without any new input.
            if(pdfAheadDocument!=null&&pdfQualityRunning==null&&!pdfZoomRenderTimer.IsEnabled&&CanPreloadPdfQuality&&NextPdfLookahead(false)!=null)
                SchedulePdfQuality(false);
        }

        void RedrawPdfTraditional() {
            surface.InvalidateVisual();
            if(stripMode&&stripSurface!=null)stripSurface.Redraw(false);
            if(gridSide>1)foreach(var cell in cellImages)if(cell!=null&&cell.IsVisible)cell.InvalidateVisual();
        }
    }
}
