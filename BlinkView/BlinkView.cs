// BlinkView 0.64 — Windows desktop, C# 5 / .NET Framework 4.x
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace BlinkView {
    static class Program {
        static int recentUnhandledCount;
        static DateTime recentWindowStart = DateTime.MinValue;
        static void InstallCrashShield(Application app) {
            if(app != null) {
                app.DispatcherUnhandledException += delegate(object sender, DispatcherUnhandledExceptionEventArgs e) {
                    var ex = e.Exception;
                    AppLog.WriteCrash(AppLog.Fault.Ui,ex);
                    if(ex is OutOfMemoryException || ex is StackOverflowException || ex is AccessViolationException) return;
                    DateTime now = DateTime.UtcNow;
                    if((now - recentWindowStart).TotalSeconds > 10) { recentWindowStart = now; recentUnhandledCount = 0; }
                    if(++recentUnhandledCount <= 8) e.Handled = true;
                };
            }
            AppDomain.CurrentDomain.UnhandledException += delegate(object sender, UnhandledExceptionEventArgs e) {
                AppLog.WriteCrash(e.IsTerminating?AppLog.Fault.Terminating:AppLog.Fault.Domain,e.ExceptionObject as Exception);
            };
            TaskScheduler.UnobservedTaskException += delegate(object sender, UnobservedTaskExceptionEventArgs e) {
                AppLog.WriteCrash(AppLog.Fault.Task,e.Exception.InnerException??e.Exception);
                e.SetObserved();
            };
        }
        // Let the CLR learn which methods a new photo window actually uses.
        // Never take over an embedding host's profiler or require a writable cache.
        static void PreparePhotoCode() {
            if(Settings.Temporary || Environment.ProcessorCount<2 ||
               System.Reflection.Assembly.GetEntryAssembly()!=typeof(Program).Assembly)return;
            try {
                var root=AppLog.LogDirectory;
                if(!Path.IsPathRooted(root) || root.StartsWith(@"\\",StringComparison.Ordinal))return;
                Directory.CreateDirectory(root);
                System.Runtime.ProfileOptimization.SetProfileRoot(root);
                System.Runtime.ProfileOptimization.StartProfile("PhotoStartup.profile");
            } catch(Exception) { /* Ordinary on-demand JIT remains available. */ }
        }
        static Settings ReadStartupSettings(string autoLanguage) {
            var settings=Settings.Read();
            I18n.LoadWithDefault(settings.Language,autoLanguage);
            return settings;
        }
        [STAThread] public static int Main(string[] args) {
            if(args.Length==1 && args[0]=="--raw-flashraw")return RawDevelopment.FlashRawWorker();
            if(args.Length==1 && args[0]=="--raw-bayer")return RawDevelopment.BayerWorker();
            if(args.Length==1 && args[0]=="--raw-session-xtrans")return RawDevelopment.Worker(false,true,true);
            if(args.Length==1 && (args[0]=="--raw-rgb" || args[0]=="--raw-session" || args[0]=="--raw-session-raf"))
                return RawDevelopment.Worker(args[0]=="--raw-rgb",args[0]=="--raw-session-raf");

            if (args.Length > 0 && args[0] == "--nis-self-test") return NisSelfTest.Run();


            if (args.Length > 0 && args[0] == "--self-test") return SelfTest.Run();
            if (args.Length > 0 && (args[0] == "--heic-bench" || args[0] == "--heic-compare" || args[0] == "--format-bench")) return HeicBenchCli.Run(args);
            if(args.Length>0 && args[0].StartsWith("--heif-engine=",StringComparison.Ordinal) &&
               HeicFastDecoder.SetDiagnosticEngine(args[0].Substring("--heif-engine=".Length)))
                args=new[]{"--new-window"}.Concat(args.Skip(1)).ToArray();
            Settings.Temporary=args.Contains("--safe-settings");if(Settings.Temporary) args=args.Where(a=>a!="--safe-settings").Concat(new[]{"--new-window"}).ToArray();
            LaunchRequest request;try {request=LaunchRequest.Parse(args,Environment.CurrentDirectory);}catch(Exception ex) {MessageBox.Show(ex.Message,"BlinkView 開啟參數");return 2;}
            try {PackagePaths.Initialize();}
            catch(Exception ex) {
                I18n.Load("auto");
                MessageBox.Show(I18n.T("無法開啟資料夾")+Environment.NewLine+ex.GetBaseException().Message,I18n.AppName);
                return 2;
            }
            using(var startup=new Mutex(false,"Local\\BlinkView48.Start."+Environment.UserName+PackagePaths.Scope)) {
                bool owned=false;try {try {owned=startup.WaitOne(8000);}catch(AbandonedMutexException) {owned=true;}
                    if(WindowPeer.ForwardAppend(request)) return 0;
                    bool photo=!request.Append&&!request.ListMode&&request.Paths.Length==1&&
                        Loader.CatalogRaster(request.Paths[0],true);
                    if(photo)PreparePhotoCode();
                    // .NET Framework hosts do not always flow CurrentUICulture
                    // to pool threads. Keep auto detection on the UI thread.
                    var autoLanguage=photo?I18n.ResolveAuto():null;
                    var preferences=photo?Task.Run(()=>ReadStartupSettings(autoLanguage)):null;
                    var app=new Application();InstallCrashShield(app);
                    // The first Visual otherwise initializes the Dispatcher's
                    // render channel synchronously in ImageSurface. Join before
                    // any Viewer field initializer can read the translations.
                    if(preferences!=null)GC.KeepAlive(RenderCapability.Tier);
                    var viewer=preferences==null?new Viewer(null):new Viewer(null,null,preferences.GetAwaiter().GetResult());
                    viewer.SourceInitialized+=delegate {viewer.PrepareOpening(request);};
                    viewer.Loaded+=delegate {WindowPeer.Attach(viewer,viewer.ReceiveLaunch);if(owned) {startup.ReleaseMutex();owned=false;}viewer.ReceiveLaunch(request);};
                    app.Run(viewer);
                }finally {if(owned) startup.ReleaseMutex();}
            }
            return 0;
        }
    }
    sealed class Picture {
        internal string RawRoute;
        internal RawFocus CachedFocus; // Only on private rawFocus| LRU entries.
        public FileStamp SourceStamp;
        public LongRasterSource Rows,Region;
        public bool FitRaster,FullPhotoPreview,RawPreview;
        public SingleTexture Direct;
        public ColorContext SourceProfile;
        public bool IsPdf,BookImage;
        public double ComicTrim; // normalized inset per side, separate from original geometry
        public BitmapSource PreparedColors;
        public BitmapSource[] PreparedSlices;
        public BitmapSource Bitmap;
        public bool PdfHasVisibleText;
        public bool PdfMissingRuntime;
        public bool PdfNativeImagePage;
        public bool PdfTextReadingPage { get { return PdfHasVisibleText&&!PdfNativeImagePage; } }
        public bool PdfDirectOriginal;
        public PdfTraditional.PagePlan PdfReadingPlan;
        public BitmapSource[] Slices;
        public int SliceHeight;
        public int DecodedWidth, DecodedHeight;
        public DecodeMetrics Metrics;
        public string Engine="CPU", Detail="";
        public int Width, Height,Orientation=1;
        public int PixelWidth { get { return DecodedWidth>0 ? DecodedWidth : (Bitmap!=null ? Bitmap.PixelWidth : 0); } }
        public int PixelHeight { get { return DecodedHeight>0 ? DecodedHeight : (Bitmap!=null ? Bitmap.PixelHeight : 0); } }
        public long Bytes { get {
            if(Direct!=null)return Direct.Bytes;
            if(Slices!=null && Slices.Length>0) {
                long total=0;
                for(int i=0;i<Slices.Length;i++) {
                    if(Slices[i]!=null) total+=(long)Slices[i].PixelWidth*Slices[i].PixelHeight*4;
                    if(PreparedSlices!=null && PreparedSlices[i]!=null && PreparedSlices[i]!=Slices[i])
                        total+=(long)PreparedSlices[i].PixelWidth*PreparedSlices[i].PixelHeight*4;
                }
                return total;
            }
            long pixels=Bitmap!=null?(long)Bitmap.PixelWidth*Bitmap.PixelHeight*4:0;
            return pixels+(PreparedColors==null?0:pixels)+(PdfReadingPlan==null?0:PdfReadingPlan.Text.Length*2L+PdfReadingPlan.ChangedRuns.Length*224L+PdfReadingPlan.BaseGlyphBytes);
        } }
        // Detach the compact pixels. Retaining a TransformedBitmap would keep
        // the original WIC allocation alive, even after the LRU reclaims it.
        public Picture CompactPdfBase(long pixels) {
            double scale=Math.Sqrt(pixels/((double)PixelWidth*PixelHeight));
            if(!(scale>0&&scale<1))return null;
            var copy=(Picture)MemberwiseClone();
            int w=Math.Max(1,(int)(PixelWidth*scale)),h=0;
            var source=Slices??new[]{Bitmap};
            var result=new BitmapSource[source.Length];
            for(int i=0;i<source.Length;i++) {
                var part=source[i];
                int rows=Math.Max(1,(int)(part.PixelHeight*scale));
                var scaled=new TransformedBitmap(part,new ScaleTransform(w/(double)part.PixelWidth,rows/(double)part.PixelHeight));
                int stride=checked(w*4);
                if(scaled.PixelWidth!=w||scaled.PixelHeight!=rows||scaled.Format.BitsPerPixel!=32)return null;
                var data=new byte[checked(stride*rows)];
                scaled.CopyPixels(data,stride,0);
                result[i]=BitmapSource.Create(w,rows,96,96,scaled.Format,null,data,stride);
                result[i].Freeze();
                h+=rows;
            }
            copy.Bitmap=result[0];copy.DecodedWidth=w;copy.DecodedHeight=h;
            copy.Slices=result.Length>1?result:null;copy.SliceHeight=copy.Slices==null?0:result[0].PixelHeight;
            return copy;
        }
        public BitmapSource ComposeFullBitmap() {
            if(Slices==null || Slices.Length==0) return PhotoDisplay.Convert(Bitmap,SourceProfile,null);
            int w=PixelWidth, h=PixelHeight;
            int stride=checked(w*4);
            byte[] all=new byte[checked(stride*h)];
            int y=0;
            for(int i=0;i<Slices.Length;i++) {
                BitmapSource s=Slices[i];
                if(s==null) continue;
                int sh=s.PixelHeight;
                s.CopyPixels(new Int32Rect(0,0,s.PixelWidth,sh),all,stride,checked(y*stride));
                y+=sh;
            }
            var full=BitmapSource.Create(w,h,96,96,PixelFormats.Pbgra32,null,all,stride);
            full.Freeze();
            return PhotoDisplay.Convert(full,SourceProfile,null);
        }
        public BitmapSource CropRegion(Int32Rect rect) {
            if(Slices==null || Slices.Length==0) {
                var c=new CroppedBitmap(Bitmap,rect);
                c.Freeze();
                return PhotoDisplay.Convert(c,SourceProfile,null);
            }
            int cw=rect.Width, ch=rect.Height;
            int dstStride=checked(cw*4);
            byte[] dst=new byte[checked(dstStride*ch)];
            int dstY=0;
            int yEnd=rect.Y+ch;
            int sliceStep=SliceHeight>0?SliceHeight:TallImagePolicy.MaxSliceHeight;
            int first=Math.Max(0,rect.Y/sliceStep);
            int last=Math.Min(Slices.Length-1,(yEnd-1)/sliceStep);
            for(int i=first;i<=last;i++) {
                BitmapSource s=Slices[i];
                if(s==null) continue;
                int sy0=i*sliceStep;
                int sy1=sy0+s.PixelHeight;
                int oy0=Math.Max(rect.Y,sy0);
                int oy1=Math.Min(yEnd,sy1);
                if(oy1<=oy0) continue;
                int copyH=oy1-oy0;
                s.CopyPixels(new Int32Rect(rect.X,oy0-sy0,cw,copyH),dst,dstStride,checked(dstY*dstStride));
                dstY+=copyH;
            }
            var cropped=BitmapSource.Create(cw,ch,96,96,PixelFormats.Pbgra32,null,dst,dstStride);
            cropped.Freeze();
            return PhotoDisplay.Convert(cropped,SourceProfile,null);
        }
    }
    // The nine bits have stable meanings on disk. Existing per-option INI keys
    // remain authoritative, including choices disabled by the current policy.
    [Flags]
    enum PhotoOption {
        SingleGpuDisplay=1, JpegScaledDecode=2, JpegScaleLimited=4, GpuExtraParallel=8,
        HugePhotoRegions=16, PhotoRegionFirst=32, JpegHistory=64,
        PreparePhotoOriginal=128, GridComparisonPreload=256
    }
    static class PhotoProfiles {
        public static readonly PhotoOption[] Options=(PhotoOption[])Enum.GetValues(typeof(PhotoOption));
        public static readonly string[] Keys=Enum.GetNames(typeof(PhotoOption));
        public const int ValidBits=511;
        public const PhotoOption Suggested=PhotoOption.SingleGpuDisplay|PhotoOption.JpegScaleLimited|
            PhotoOption.PreparePhotoOriginal|PhotoOption.GridComparisonPreload;
        const PhotoOption Reduced=PhotoOption.JpegScaledDecode|PhotoOption.JpegScaleLimited|PhotoOption.HugePhotoRegions;
        public const PhotoOption Browsing=Reduced|PhotoOption.SingleGpuDisplay|PhotoOption.JpegHistory;
        public const PhotoOption Inspection=Browsing|PhotoOption.PreparePhotoOriginal|PhotoOption.GridComparisonPreload;
        public const PhotoOption SmallMemory=Reduced|PhotoOption.PhotoRegionFirst;

        public static int ReadMask(IEnumerable<string> lines) {
            PhotoOption mask=Suggested;
            foreach(var line in lines) {
                int split=line.IndexOf('=');
                if(split<0)continue;
                int index=Array.IndexOf(Keys,line.Substring(0,split).Trim()),number;
                if(index<0 || !Int32.TryParse(line.Substring(split+1).Trim(),out number))continue;
                if(number==1)mask|=Options[index];else mask&=~Options[index];
            }
            return (int)mask;
        }
    }
    sealed class Settings {
        public static bool Temporary;
        // Round-trip the legacy INI value only. It used to default to enabled.
        public int ResourceMode=0;public bool ReadOnlyReview=false,SaveJpegRotation=true,PreloadNextCloudPhoto=false;
        public int CacheMiB=0, Workers=4, BufferAhead=48, BufferBehind=16;
        public bool DisableBackgroundPreload;
        public bool LegacyWindow {get {return BufferAhead!=48||BufferBehind!=16;}}
        public int AheadLimit {get {return DisableBackgroundPreload?0:LegacyWindow?BufferAhead:Int32.MaxValue;}}
        public int BehindLimit {get {return DisableBackgroundPreload?0:LegacyWindow?BufferBehind:Int32.MaxValue;}}
        public bool FullscreenAutoHide=true;
        public bool PinActionBar;
        public int FullscreenIdleSeconds=3;
        public bool IncludeSubfolders=true,SingleImageIncludeSubfolders=false,RandomWholePage=false,EscapeClosesViewer=true,WheelZoom=false,StartFullscreen=false;
        public int WindowLeft=0,WindowTop=0,WindowWidth=0,WindowHeight=0;
        public bool WindowMaximized=true;
        public int SlideMilliseconds=3000;public bool SlideRandom=false,SlideLoop=true;
        public string ExternalEditor="";
        public string ExternalEditors=null;
        public string MarkListPath="";public bool MarkAdvance=false,RenameRefresh=false;
        public int GridDrawing;
        // New profiles may try direct display. An explicit INI value always
        // wins. SingleGpuPool still verifies adapter, bridge and memory.
        public bool SingleGpuDisplay=true;
        public bool JpegHistory,PreparePhotoOriginal=true,GridComparisonPreload=true;
        public bool JpegScaledDecode,JpegScaleLimited=true,GpuExtraParallel,HugePhotoRegions,PhotoRegionFirst;
        public int PreviousPhotoChoices=-1;
        public bool KeepGridTextures=true;
        public int GridModes=252,InfoFields=8192,LastPreferenceTab=7,CanvasBgMode=0;
        public void CopyFrom(Settings other) {foreach(var field in typeof(Settings).GetFields()) field.SetValue(this,field.GetValue(other));savedLines=other.savedLines;}
        public int ScalingMode=1; public bool FlowFirst=true,SeparateFolders=false;
        public bool UseGpuJpeg=true;public bool UseFlashRaw=true;public bool AutoRawHistogram=false;public bool RememberFolder=true;
        public bool OpenImageBooksContinuous=true,OpenOtherPdfsContinuous=true;
        public bool StripSmoothScroll=StripPlan.DefaultSmoothScroll,StripUniformWidth=false,MangaRtl=true,MangaAutoDirection=true,MangaSoloWide=true;
        public bool ComicAutoTrim;
        public int ComicClarityStrength=100;
        public int ComicClarityStyle; // 0 natural, 1 darken fine text, 2 strong, 3 line rebuild (super-clarity)
        public int ComicTextClarity; // 0 automatic, 1 force on, 2 off
        public bool LeftHoldZoom=ViewportPlan.DefaultLeftHoldZoom,AutoLongImageScroll=TallImagePolicy.DefaultAutoLongImageScroll;
        public int PdfReadingTheme=0,PdfThemeScope=0,PdfPageRenderWidth=0,PdfReadingFont=0;
        public string PdfCustomPaletteName="";
        public PdfPalette[] PdfCustomPalettes=new PdfPalette[0];
        public bool PdfTraditionalEnabled=true;
        public string ExternalTextRule="",ExternalPalette="";
        public PdfTextRule PdfTextDefaultRule=PdfTextRule.Taiwan;
        public Dictionary<string,string> PluginTargets=new Dictionary<string,string>();
        public string PdfReadingFamily="",PdfGoogleTargets=null,LastPdfSignaturePath="";
        public int PdfPreloadScreens=-1; // -1 automatic, 0 off, otherwise a screen limit
        public int PdfScreenLimit {get {return DisableBackgroundPreload?0:PdfPreloadScreens<0?Int32.MaxValue:PdfPreloadScreens;}}


        public bool FastEnabled=false; public int FastStrength=15;
        public string CopyFolder="", MoveFolder="", ScanFormats=".png;.jpg;.jpeg;.jfif;.jpe;.heic;.heif;.hif;.avif;.webp;.bmp;.tif;.tiff;.gif;.dng;.cr3;.cr2;.nef;.arw;.raf;.orf;.rw2", Language="auto";
        public Settings Clone() { var copy=(Settings)MemberwiseClone();copy.PluginTargets=new Dictionary<string,string>(PluginTargets);return copy; }
        public HashSet<string> ScanExtensions() { return new HashSet<string>(ScanFormats.Split(';').Where(x=>PhotoCatalog.Extensions.Contains(x.Trim())).Select(x=>x.Trim()),StringComparer.OrdinalIgnoreCase); }
        static string PortableIniPath() { return Path.Combine(PackagePaths.SettingsRoot,"BlinkView.ini"); }
        static string LocalAppDataIniPath() { return Path.Combine(AppLog.LogDirectory,"BlinkView.ini"); }
        internal static void WriteIniAtomic(string path,string[] lines,string backup=null) {
            string dir=Path.GetDirectoryName(path);
            if(!String.IsNullOrEmpty(dir)&&!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {
                File.WriteAllLines(temp,lines);
                if(File.Exists(path)) File.Replace(temp,path,backup);
                else {
                    try {File.Move(temp,path);}
                    catch(IOException) {
                        if(!File.Exists(path))throw;
                        File.Replace(temp,path,backup);
                    }
                }
            } finally {try {File.Delete(temp);}catch(IOException) { }catch(UnauthorizedAccessException) { }}
        }
        public void Save() {
            if(!TrySave(true))throw new IOException(I18n.T("無法儲存偏好設定。請確認設定檔可寫入且未被鎖定，再按「套用並儲存」。"));
        }

        // Immutable baseline shared with preference-dialog clones until their next successful save.
        string[] savedLines;
        string[] SerializeLines() {
            var lines=new [] { "# Pixel cache ceiling (MiB), not whole-process RAM.","Language="+Language,"ResourceMode="+ResourceMode,"SlideMilliseconds="+SlideMilliseconds,"SlideRandom="+(SlideRandom?1:0),"SlideLoop="+(SlideLoop?1:0),"ReadOnlyReview="+(ReadOnlyReview?1:0),"SaveRotation="+(SaveJpegRotation?1:0),"SaveJpegRotation="+(SaveJpegRotation?1:0),"PreloadNextCloudPhoto="+(PreloadNextCloudPhoto?1:0),"CacheMiB="+CacheMiB,"BufferAhead="+BufferAhead,"BufferBehind="+BufferBehind,"Workers="+Workers,"UseGpuJpeg="+(UseGpuJpeg?1:0),"RememberFolder="+(RememberFolder?1:0),"OpenImageBooksContinuous="+(OpenImageBooksContinuous?1:0),"OpenOtherPdfsContinuous="+(OpenOtherPdfsContinuous?1:0),"StripSmoothScroll="+(StripSmoothScroll?1:0),"StripUniformWidth="+(StripUniformWidth?1:0),"MangaRtl="+(MangaRtl?1:0),"MangaSoloWide="+(MangaSoloWide?1:0),"LeftHoldZoom="+(LeftHoldZoom?1:0),"AutoLongImageScroll="+(AutoLongImageScroll?1:0),"PdfReadingTheme="+PdfReadingTheme,"PdfReadingFont="+PdfReadingFont,"PdfReadingFamily="+PdfReadingFamily,"PdfThemeScope="+PdfThemeScope,"PdfPageRenderWidth="+PdfPageRenderWidth,"PdfTraditionalEnabled="+(PdfTraditionalEnabled?1:0),"PdfPreloadScreens="+PdfPreloadScreens,"IncludeSubfolders="+(IncludeSubfolders?1:0),"SingleImageIncludeSubfolders="+(SingleImageIncludeSubfolders?1:0),"RandomWholePage="+(RandomWholePage?1:0),"EscapeClosesViewer="+(EscapeClosesViewer?1:0),"WheelZoom="+(WheelZoom?1:0),"StartFullscreen="+(StartFullscreen?1:0),"FullscreenAutoHide="+(FullscreenAutoHide?1:0),"FullscreenIdleSeconds="+FullscreenIdleSeconds,"WindowLeft="+WindowLeft,"WindowTop="+WindowTop,"WindowWidth="+WindowWidth,"WindowHeight="+WindowHeight,"WindowMaximized="+(WindowMaximized?1:0),"ExternalEditors="+(ExternalEditors??""),"ExternalEditor="+ExternalEditor,"MarkListPath="+MarkListPath,"MarkAdvance="+(MarkAdvance?1:0),"RenameRefresh="+(RenameRefresh?1:0),"GridDrawing="+GridDrawing,"GridModes="+GridModes,"InfoFields="+InfoFields,"LastPreferenceTab="+LastPreferenceTab,"CanvasBgMode="+CanvasBgMode,"ScalingMode="+ScalingMode,"FlowFirst="+(FlowFirst?1:0),"SeparateFolders="+(SeparateFolders?1:0),"FastVersion=1","FastEnabled="+(FastEnabled?1:0),"FastStrength="+FastStrength,"CopyFolder="+CopyFolder,"MoveFolder="+MoveFolder,"ScanFormats="+ScanFormats };
            lines=lines.Concat(new[]{"ComicAutoTrim="+(ComicAutoTrim?1:0),"MangaAutoDirection="+(MangaAutoDirection?1:0),"ComicTextClarity="+ComicTextClarity,"ComicClarityStrength="+ComicClarityStrength,
                "PinActionBar="+(PinActionBar?1:0),"ComicClarityStyle="+ComicClarityStyle,
                "DisableBackgroundPreload="+(DisableBackgroundPreload?1:0),"KeepGridTextures="+(KeepGridTextures?1:0),"SingleGpuDisplay="+(SingleGpuDisplay?1:0),
                "JpegHistory="+(JpegHistory?1:0),"PreparePhotoOriginal="+(PreparePhotoOriginal?1:0),"GridComparisonPreload="+(GridComparisonPreload?1:0)})
                .Concat(new[]{"JpegScaledDecode="+(JpegScaledDecode?1:0),"JpegScaleLimited="+(JpegScaleLimited?1:0),
                    "GpuExtraParallel="+(GpuExtraParallel?1:0),"UseFlashRaw="+(UseFlashRaw?1:0),"AutoRawHistogram="+(AutoRawHistogram?1:0),"HugePhotoRegions="+(HugePhotoRegions?1:0),
                    "PhotoRegionFirst="+(PhotoRegionFirst?1:0),"PreviousPhotoChoices="+PreviousPhotoChoices})
                .Concat(PluginTargets.OrderBy(p=>p.Key,StringComparer.Ordinal).Select(p=>"PluginTargets."+p.Key+"="+p.Value)).ToArray();
            if(PdfGoogleTargets!=null) lines=lines.Concat(new[]{"PdfGoogleTargets="+PdfGoogleTargets}).ToArray();
            if(!String.IsNullOrEmpty(LastPdfSignaturePath)) lines=lines.Concat(new[]{"LastPdfSignaturePath="+LastPdfSignaturePath}).ToArray();
            lines=lines.Concat(new[]{"PdfCustomPaletteName="+PdfCustomPaletteName})
                .Concat(PdfCustomPalettes.Select(p=>"PdfCustomPalette="+p.Serialize()))
                .Concat(new[]{"PdfTextDefaultRule="+(ExternalTextRule.Length>0?ExternalTextRule:((int)PdfTextDefaultRule).ToString()),"ExternalPalette="+ExternalPalette}).ToArray();
            return lines;
        }

        static string IniKey(string line) {
            int equals=line.IndexOf('=');
            return equals<0?"":line.Substring(0,equals).Trim();
        }
        const string PaletteKey="PdfCustomPalette";
        static PdfPalette PaletteRow(string line) {
            return IniKey(line)==PaletteKey ? PdfPalette.Parse(line.Substring(line.IndexOf('=')+1)) : null;
        }
        // Each name is one preference. Never treat the stale window's entire list as authoritative.
        static string[] MergePalettes(string[] latest,IEnumerable<string> baseline,IEnumerable<string> current) {
            var names=StringComparer.OrdinalIgnoreCase;
            var before=baseline.Select(PaletteRow).Where(p=>p!=null).ToDictionary(p=>p.Name,p=>p.Serialize(),names);
            var after=current.Select(PaletteRow).Where(p=>p!=null).ToDictionary(p=>p.Name,p=>p.Serialize(),names);
            var changed=new HashSet<string>(before.Keys,names);
            foreach(var pair in after) {
                string previous;
                if(before.TryGetValue(pair.Key,out previous)&&previous==pair.Value)changed.Remove(pair.Key);
                else changed.Add(pair.Key);
            }
            return latest.Where(line=>{
                var p=PaletteRow(line);
                return p==null||!changed.Contains(p.Name);
            }).Concat(after.Where(pair=>changed.Contains(pair.Key)).Select(pair=>PaletteKey+"="+pair.Value)).ToArray();
        }
        static readonly HashSet<string> placementKeys=new HashSet<string> {
            "StartFullscreen","WindowLeft","WindowTop","WindowWidth","WindowHeight","WindowMaximized"
        };
        internal bool TrySave(bool requireEffectiveWrite=false) {
            return SaveChanges(false,requireEffectiveWrite);
        }
        internal bool TrySavePreferences(KeyValuePair<string,bool>[] pluginChanges,bool wholePhotoProfile=false) {
            Action savePlugins=null;
            if(pluginChanges.Length!=0) savePlugins=delegate {OptionalPlugins.SaveEnabledChanges(pluginChanges);};
            return SaveChanges(false,true,savePlugins,wholePhotoProfile);
        }
        bool SaveChanges(bool placementOnly,bool requireEffectiveWrite,Action savePlugins=null,bool wholePhotoProfile=false) {
            if(Temporary)return true;
            string[] current=SerializeLines();
            string[] baseline=savedLines??new Settings().SerializeLines();
            var before=baseline.ToLookup(IniKey);
            var after=current.ToLookup(IniKey);
            var changed=new HashSet<string>(before.Select(g=>g.Key).Union(after.Select(g=>g.Key))
                .Where(k=>k.Length!=0&&(!placementOnly||placementKeys.Contains(k))&&!before[k].SequenceEqual(after[k])));
            string portable=PortableIniPath(),fallback=LocalAppDataIniPath();
            try {
                using(var mutex=new Mutex(false,"BlinkView.Preferences.Ini"+PackagePaths.Scope)) {
                    try {if(!mutex.WaitOne(3000))return false;}
                    catch(AbandonedMutexException) { /* The interrupted writer used atomic replacement. */ }
                    try {
                        string active=File.Exists(portable)?portable:fallback;
                        string[] latest=File.Exists(active)?File.ReadAllLines(active):baseline;
                        bool photoEdit=changed.Overlaps(PhotoProfiles.Keys);
                        // A chosen profile is a single edit. Individual switches
                        // still merge per key with edits from other windows.
                        if(photoEdit && wholePhotoProfile)changed.UnionWith(PhotoProfiles.Keys);
                        if(changed.Remove(PaletteKey))
                            latest=MergePalettes(latest,before[PaletteKey],after[PaletteKey]);
                        string[] merged=latest.Where(l=>!changed.Contains(IniKey(l)))
                            .Concat(current.Where(l=>changed.Contains(IniKey(l)))).ToArray();
                        int priorPhoto=-1;
                        if(photoEdit) {
                            // Use what was actually on disk under the mutex, not
                            // the potentially stale profile of the editing window.
                            int prior=PhotoProfiles.ReadMask(latest);
                            if(prior!=PhotoProfiles.ReadMask(merged)) {
                                priorPhoto=prior;
                                merged=merged.Where(l=>IniKey(l)!="PreviousPhotoChoices")
                                    .Concat(new[]{"PreviousPhotoChoices="+prior}).ToArray();
                            }
                        }
                        // A dialog can change both INIs. Keep the previous main file
                        // until the plug-in switches have committed under the same mutex.
                        string written=portable;
                        string suffix=savePlugins==null?null:"."+Guid.NewGuid().ToString("N")+".bak";
                        try {WriteIniAtomic(portable,merged,suffix==null?null:portable+suffix);}
                        catch(Exception ex) {
                            if(PackagePaths.IsPackaged||(requireEffectiveWrite&&File.Exists(portable)))throw;
                            AppLog.Write("Settings","Portable BlinkView.ini not writable; falling back to LocalAppData.",ex);
                            written=fallback;
                            WriteIniAtomic(fallback,merged,suffix==null?null:fallback+suffix);
                        }
                        if(savePlugins!=null) {
                            string backup=written+suffix;
                            try {savePlugins();}
                            catch {
                                if(File.Exists(backup))File.Replace(backup,written,null);
                                else File.Delete(written);
                                throw;
                            }
                            try {File.Delete(backup);}
                            catch(IOException ex) {AppLog.Write("Settings","Could not remove INI backup.",ex);}
                            catch(UnauthorizedAccessException ex) {AppLog.Write("Settings","Could not remove INI backup.",ex);}
                        }
                        if(priorPhoto>=0) {
                            PreviousPhotoChoices=priorPhoto;
                            current=SerializeLines();
                        }
                        savedLines=placementOnly?baseline.Where(l=>!changed.Contains(IniKey(l)))
                            .Concat(current.Where(l=>changed.Contains(IniKey(l)))).ToArray():current;
                        return true;
                    } finally {mutex.ReleaseMutex();}
                }
            } catch(Exception ex) {
                AppLog.Write("Settings","Could not merge and save BlinkView.ini.",ex);
                return false;
            }
        }
        public void SavePlacement() {SaveChanges(true,false);}
        public static Settings Read() {
            var value=new Settings();if(Temporary) {value.RememberFolder=false;return value;}
            string portable=PortableIniPath();
            string fallback=LocalAppDataIniPath();
            string path=File.Exists(portable)?portable:(File.Exists(fallback)?fallback:null);
            // Preserve the edge-only controls on upgrade, including old INIs with no key.
            value.PinActionBar=path==null;
            string[] lines=null;
            if(path!=null) {
                try { lines=File.ReadAllLines(path); }
                catch(Exception ex) { AppLog.Write("Settings","Failed to read BlinkView.ini; using defaults.",ex); lines=null; }
            }
            var palettes=new Dictionary<string,PdfPalette>(StringComparer.OrdinalIgnoreCase);
            bool hasScalingMode=false,hasScreenSetting=false,hasMangaDirection=false,hasMangaAuto=false;
            if(lines!=null) foreach(string line in lines) {
                if(line==null) continue;
                if(line.TrimStart().StartsWith("ScalingMode=")) hasScalingMode=true;
                var pair=line.Split(new [] {'='},2); int n;
                if(pair.Length!=2) continue;
                if(pair[0].Trim()=="Language") {value.Language=pair[1].Trim();continue;}
                if(pair[0].Trim()=="ExternalEditors") {value.ExternalEditors=pair[1];continue;}
                if(pair[0].Trim()=="ExternalEditor") {value.ExternalEditor=pair[1].Trim();continue;}
                if(pair[0].Trim()=="MarkListPath") { value.MarkListPath=pair[1].Trim();continue; }
                if(pair[0].Trim()=="CopyFolder") { value.CopyFolder=pair[1].Trim(); continue; }
                if(pair[0].Trim()=="MoveFolder") { value.MoveFolder=pair[1].Trim(); continue; }
                if(pair[0].Trim()=="ScanFormats") { value.ScanFormats=pair[1].Trim(); continue; }
                if(pair[0].Trim()=="ExternalPalette"){value.ExternalPalette=pair[1].Trim();continue;}
                if(pair[0].Trim()=="PdfTextDefaultRule"&&pair[1].Contains("/")) {
                    value.ExternalTextRule=pair[1].Trim();
                    value.PdfTextDefaultRule=PdfTextPlugin.Resolve(value.ExternalTextRule);
                    continue;
                }
                if(pair[0].Trim()=="PdfReadingFamily") {value.PdfReadingFamily=pair[1].Trim();continue;}
                if(pair[0].Trim()=="PdfCustomPaletteName") {value.PdfCustomPaletteName=pair[1].Trim();continue;}
                if(pair[0].Trim()=="PdfCustomPalette") {
                    var palette=PdfPalette.Parse(pair[1]);
                    if(palette!=null)palettes[palette.Name]=palette;
                    continue;
                }
                if(pair[0].StartsWith("PluginTargets.",StringComparison.Ordinal)){value.PluginTargets[pair[0].Substring("PluginTargets.".Length)]=pair[1].Trim();continue;}
                if(pair[0].Trim()=="PdfGoogleTargets") {value.PdfGoogleTargets=pair[1].Trim();continue;}
                if(pair[0].Trim()=="LastPdfSignaturePath") {value.LastPdfSignaturePath=pair[1].Trim();continue;}
                if(pair[0].Trim()=="PdfGoogleTo" && value.PdfGoogleTargets==null && !String.IsNullOrWhiteSpace(pair[1])) {
                    value.PdfGoogleTargets=pair[1].Trim();continue;
                }
                if(!Int32.TryParse(pair[1].Trim(),out n)) continue;
                switch(pair[0].Trim()) {

                    case "SlideMilliseconds": value.SlideMilliseconds=Math.Max(100,Math.Min(3600000,n));break;
                    case "SlideRandom": value.SlideRandom=n!=0;break;
                    case "SlideLoop": value.SlideLoop=n!=0;break;
                    case "MarkAdvance": value.MarkAdvance=n!=0;break;
                    case "RenameRefresh": value.RenameRefresh=n!=0;break;
                    case "GridDrawing": value.GridDrawing=n==1||n==2?n:0;break;
                    case "KeepGridTextures": value.KeepGridTextures=n!=0;break;
                    case "JpegHistory": value.JpegHistory=n==1;break;
                    case "PreviousPhotoChoices": value.PreviousPhotoChoices=n>=0 && n<=PhotoProfiles.ValidBits?n:-1;break;
                    case "JpegScaledDecode": value.JpegScaledDecode=n==1;break;
                    case "JpegScaleLimited": value.JpegScaleLimited=n==1;break;
                    case "GpuExtraParallel": value.GpuExtraParallel=n==1;break;
                    case "HugePhotoRegions": value.HugePhotoRegions=n==1;break;
                    case "PhotoRegionFirst": value.PhotoRegionFirst=n==1;break;
                    case "PreparePhotoOriginal": value.PreparePhotoOriginal=n==1;break;
                    case "GridComparisonPreload": value.GridComparisonPreload=n==1;break;
                    case "SingleGpuDisplay": value.SingleGpuDisplay=n==1;break;
                    case "GridModes": value.GridModes=n&252;break;
                    case "ScanSiblingFolders": // v1315 stored the same checkbox under this key.
                    case "SingleImageIncludeSubfolders": value.SingleImageIncludeSubfolders=n!=0;break;
                    case "IncludeSubfolders": value.IncludeSubfolders=n!=0;break;
                    case "RandomWholePage": value.RandomWholePage=n!=0;break;
                    case "EscapeClosesViewer": value.EscapeClosesViewer=n!=0;break;
                    case "WheelZoom": value.WheelZoom=n!=0;break;
                    case "PinActionBar": value.PinActionBar=n!=0;break;
                    case "FullscreenAutoHide": value.FullscreenAutoHide=n!=0;break;
                    case "FullscreenIdleSeconds": value.FullscreenIdleSeconds=n==2||n==5?n:3;break;
                    case "StartFullscreen": value.StartFullscreen=n!=0;break;
                    case "WindowLeft": value.WindowLeft=n;break;
                    case "WindowTop": value.WindowTop=n;break;
                    case "WindowWidth": value.WindowWidth=n;break;
                    case "WindowHeight": value.WindowHeight=n;break;
                    case "WindowMaximized": value.WindowMaximized=n!=0;break;
                    case "InfoFields": value.InfoFields=n&16383;break;
                    case "LastPreferenceTab": value.LastPreferenceTab=Math.Max(0,Math.Min(9,n));break;
                    case "CanvasBgMode": value.CanvasBgMode=Math.Max(0,Math.Min(3,n));break;
                    case "ScalingMode": value.ScalingMode=Math.Max(0,Math.Min(3,n));value.FastEnabled=value.ScalingMode==2;break;
                    case "FlowFirst": value.FlowFirst=n!=0;break;
                    case "SeparateFolders": value.SeparateFolders=n!=0;break;
                    case "RememberFolder": value.RememberFolder=n!=0;break;
                    case "OpenImageBooksContinuous": value.OpenImageBooksContinuous=n!=0;break;
                    case "OpenOtherPdfsContinuous": value.OpenOtherPdfsContinuous=n!=0;break;
                    case "StripSmoothScroll": value.StripSmoothScroll=n!=0;break;
                    case "StripUniformWidth": value.StripUniformWidth=n!=0;break;
                    case "MangaRtl": value.MangaRtl=n!=0;hasMangaDirection=true;break;
                    case "MangaAutoDirection": value.MangaAutoDirection=n!=0;hasMangaAuto=true;break;
                    case "MangaSoloWide": value.MangaSoloWide=n!=0;break;
                    case "ComicAutoTrim": value.ComicAutoTrim=n!=0;break;
                    case "ComicClarityStrength": value.ComicClarityStrength=n>=50&&n<=300?n:100;break;
                    case "ComicClarityStyle": value.ComicClarityStyle=n>=0&&n<=3?n:0;break;
                    case "ComicTextClarity": value.ComicTextClarity=n>=0&&n<=2?n:0;break;
                    case "LeftHoldZoom": value.LeftHoldZoom=n!=0;break;
                    case "AutoLongImageScroll": value.AutoLongImageScroll=n!=0;break;
                    case "PdfReadingTheme": value.PdfReadingTheme=Math.Max(0,Math.Min(PdfPalette.LastPreset,n));break;
                    case "PdfReadingFont": value.PdfReadingFont=Math.Max(0,Math.Min(PdfTraditional.MaxReadingFont,n));break;
                    case "PdfThemeScope": value.PdfThemeScope=Math.Max(0,Math.Min(1,n));break;
                    case "PdfPageRenderWidth": value.PdfPageRenderWidth=n<PdfSource.MinPageRenderWidth?0:Math.Min(PdfSource.MaxPageRenderWidth,n);break;
                    case "PdfTraditionalEnabled": value.PdfTraditionalEnabled=n!=0;break;
                    case "PdfTextDefaultRule": if(n>=0&&n<=(int)PdfTextRule.Portuguese)value.PdfTextDefaultRule=(PdfTextRule)n;break;
                    case "PdfTraditionalPreloadPages": if(!hasScreenSetting)value.PdfPreloadScreens=n==0?0:-1;break;
                    case "PdfPreloadScreens": hasScreenSetting=true;value.PdfPreloadScreens=Math.Max(-1,Math.Min(64,n));break;
                    case "FastVersion": break;
                    case "FastEnabled": value.FastEnabled=n!=0; break;
                    case "FastStrength": value.FastStrength=Math.Max(0,Math.Min(100,n)); break;




                    case "UseGpuJpeg": value.UseGpuJpeg=n!=0; break;
                    case "UseFlashRaw": value.UseFlashRaw=n!=0; break;
                    case "AutoRawHistogram": value.AutoRawHistogram=n!=0; break;
                    case "ResourceMode": value.ResourceMode=Math.Max(0,Math.Min(2,n));break;
                    case "SaveRotation": case "SaveJpegRotation": value.SaveJpegRotation=n!=0;break;
                    case "PreloadNextCloudPhoto": value.PreloadNextCloudPhoto=n!=0;break;
                    case "ReadOnlyReview": value.ReadOnlyReview=n!=0;break;
                    case "CacheMiB": value.CacheMiB=n==0?0:Math.Max(256,n); break;
                    case "BufferAhead": value.BufferAhead=Math.Max(0,Math.Min(512,n)); break;
                    case "BufferBehind": value.BufferBehind=Math.Max(0,Math.Min(512,n)); break;
                    case "DisableBackgroundPreload": value.DisableBackgroundPreload=n!=0; break;
                    case "Workers": value.Workers=Math.Max(1,Math.Min(6,n)); break;
                }
            }


            if(hasMangaDirection&&!hasMangaAuto)value.MangaAutoDirection=false;
            if(lines!=null && !hasScalingMode) value.ScalingMode=value.FastEnabled?2:1;
            value.PdfCustomPalettes=palettes.Values.ToArray();
            value.Workers=Math.Min(value.Workers,Math.Max(1,Environment.ProcessorCount/2));
            value.savedLines=value.SerializeLines();
            return value;
        }
    }
    static class MemoryInfo {
        [StructLayout(LayoutKind.Sequential)]
        sealed class Status {
            public uint Length=(uint)Marshal.SizeOf(typeof(Status)), Load;
            public ulong Total, Available, TotalPage, AvailablePage, TotalVirtual, AvailableVirtual, Extended;
        }
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool GlobalMemoryStatusEx([In,Out] Status data);
        public static bool Read(out long total,out long available) {
            var data=new Status(); bool success=GlobalMemoryStatusEx(data);
            total=(long)data.Total; available=(long)data.Available; return success;
        }
        public static bool ReadAvailable(out long total,out long available,out long commitAvailable) {
            var data=new Status(); bool success=GlobalMemoryStatusEx(data);
            total=(long)data.Total; available=(long)data.Available; commitAvailable=(long)data.AvailablePage; return success;
        }
        public static long ReadPrivateBytes() {
            long working,priv;
            if(ProcessMemory.TryRead(out working,out priv))return priv;
            using(var process=Process.GetCurrentProcess()) return process.PrivateMemorySize64;
        }
        public static long Budget(Settings settings) {
            long requested=ResourcePolicy.PixelCeiling(settings.CacheMiB),total,available,commit;
            return ReadAvailable(out total,out available,out commit)?
                ResourcePolicy.Budget(requested,total,available,commit,0,settings.ResourceMode):Math.Min(requested,256L<<20);
        }
    }
    static class MemoryPolicy {
        const long Soft=1024L<<20;
        // At critical pressure even a partial return that gets us out of
        // the pause is useful. Keep the full OS reserve for admission.
        public static long ReclaimHeadroom(long room,long available,long commit,int measured) {
            return measured==2?Math.Max(room,Math.Min(available,commit)-Soft):room;
        }
        // Soft pressure slows distant work, but preserves the near working set.
        public static int Level(long available,long commit,int previous) {
            long mib=1024L*1024;
            if(available<512*mib || commit<512*mib) return 2;
            if(previous==2 && (available<768*mib || commit<768*mib)) return 2;
            if(available<Soft || commit<Soft) return 1;
            if(previous==1 && (available<1280*mib || commit<1280*mib)) return 1;
            return 0;
        }
    }
    static class ViewScale {
        public static double Calculate(double width,double height,double viewportWidth,double viewportHeight,bool fill) {
            double x=Math.Max(1,viewportWidth)/Math.Max(1,width),y=Math.Max(1,viewportHeight)/Math.Max(1,height);
            return fill?Math.Max(x,y):Math.Min(x,y);
        }
    }
    static class PrefetchPlan {
        public static IEnumerable<string> Enumerate(string[] files,int index,int direction,int ahead=48,int behind=16) {
            ahead=Math.Max(0,Math.Min(512,ahead)); behind=Math.Max(0,Math.Min(512,behind));
            if(index<0 || index>=files.Length) yield break;
            direction=direction<0?-1:1;
            // Prioritize the nearest eight on both sides, then the configured directional window.
            for(int distance=1;distance<=8;distance++) {
                int front=index+direction*distance,back=index-direction*distance;
                if(distance<=ahead && front>=0 && front<files.Length) yield return files[front];
                if(distance<=behind && back>=0 && back<files.Length) yield return files[back];
            }
            for(int distance=9;distance<=ahead;distance++) {
                int front=index+direction*distance;
                if(front<0 || front>=files.Length) break;
                yield return files[front];
            }
            for(int distance=9;distance<=behind;distance++) {
                int back=index-direction*distance;
                if(back<0 || back>=files.Length) break;
                yield return files[back];
            }
        }
    }
    static class ListNavigation {
        public static int AtPercent(int count,int percent) {
            if(count<=0) return -1;
            return (int)Math.Max(0,Math.Min(count-1,((long)count*Math.Max(0,Math.Min(100,percent))+99)/100-1));
        }
        public static int NextBoundary(int count,int index,int direction) {
            if(count<=0) return -1;
            if(direction>0) { for(int p=10;p<=100;p+=10) { int n=AtPercent(count,p); if(n>index) return n; } return count-1; }
            for(int p=90;p>=0;p-=10) { int n=AtPercent(count,p); if(n<index) return n; }
            return 0;
        }
    }
    sealed class RandomTargets {
        readonly Random random;
        readonly List<string> queue=new List<string>();
        string[] source;
        HashSet<string> allowed;
        public RandomTargets() : this(new Random()) { }
        public RandomTargets(Random random) { this.random=random; }
        public string[] Prepare(string[] files,string current) {
            if(!Object.ReferenceEquals(source,files)) { source=files; allowed=new HashSet<string>(files,PicturePath.Comparer); }
            queue.RemoveAll(p=>!allowed.Contains(p) || PicturePath.Comparer.Equals(p,current));
            int wanted=Math.Min(3,Math.Max(0,allowed.Count-(current!=null && allowed.Contains(current)?1:0)));
            while(queue.Count<wanted) {
                string candidate=null;
                for(int attempt=0;attempt<64;attempt++) {
                    string p=files[random.Next(files.Length)];
                    if(!PicturePath.Comparer.Equals(p,current) && !queue.Contains(p,PicturePath.Comparer)) { candidate=p; break; }
                }
                if(candidate==null) candidate=files.First(p=>!PicturePath.Comparer.Equals(p,current) && !queue.Contains(p,PicturePath.Comparer));
                queue.Add(candidate);
            }
            return queue.ToArray();
        }
        public string Take(string[] files,string current) {
            Prepare(files,current); if(queue.Count==0) return null;
            string result=queue[0]; queue.RemoveAt(0); return result;
        }
    }
    static class JumpPreloads {
        public static IEnumerable<string> Pages(string[] files,int index) {
            if(index<0 || index>=files.Length) yield break;
            int forward=index,backward=index; var seen=new HashSet<int> { index };
            for(int step=0;step<2;step++) {
                forward=ListNavigation.NextBoundary(files.Length,forward,1);
                backward=ListNavigation.NextBoundary(files.Length,backward,-1);
                if(seen.Add(forward)) yield return files[forward];
                if(seen.Add(backward)) yield return files[backward];
            }
        }
    }
    sealed partial class LruCache {
        sealed class Entry { public string Key; public Picture Value; public bool Viewed,GridPreview,PresentedFit; public int HistoryGeneration; public long Touched=Stopwatch.GetTimestamp(); }
        readonly object gate=new object();
        long budget;
        public long Budget { get { lock(gate) return budget; } }
        public void SetBudget(long value) {
            lock(gate) {
                if(history!=null && value<budget) {
                    while(history.Order.Last!=null && bytes>value)RemoveHistory(history.Order.Last.Value.Path);
                }
                budget=Math.Max(1,value);
                if(readingRanks==null)TrimDistant(budget);
                Trim(budget);
            }
        }
        long bytes;
        readonly LinkedList<Entry> order=new LinkedList<Entry>();
        readonly Dictionary<string,LinkedListNode<Entry>> map=new Dictionary<string,LinkedListNode<Entry>>(PicturePath.Comparer);
        // Only the keys of live variants. A miss must not walk every photo in grid history.
        readonly Dictionary<string,List<string>> variants=new Dictionary<string,List<string>>(PicturePath.Comparer);
        void IndexVariant(string key,bool add) {
            if(IsRawEntry(key))return; // Only explicit RAW inspection may use this entry.
            int split=key.IndexOf('|');
            if(split<1)return;
            string path=key.Substring(split+1);
            List<string> keys;
            if(!variants.TryGetValue(path,out keys)) {
                if(!add)return;
                variants.Add(path,keys=new List<string>(1));
            }
            if(add)keys.Add(key);
            else if(keys.Remove(key)&&keys.Count==0)variants.Remove(path);
        }
        HashSet<string> gridBases;
        string gridFocus;
        HashSet<string> visibleKeys=new HashSet<string>(PicturePath.Comparer);
        long visibleBytes;
        bool pinVisible;
        HashSet<string> protectedKeys=new HashSet<string>(PicturePath.Comparer);
        readonly List<string> recentPages=new List<string>(5);
        Dictionary<string,int> readingRanks;
        readonly RetiredBitmapPixels retired,retiredPhotos;
        public LruCache(long budgetBytes,RetiredBitmapPixels retired=null,RetiredBitmapPixels photos=null) {
            budget=budgetBytes;this.retired=retired;retiredPhotos=photos;
        }
        void RetirePixels(Picture picture) {
            if(picture.Direct!=null)picture.Direct.Retire();
            var tracker=picture.IsPdf?retired:retiredPhotos;
            if(tracker==null)return;
            if(picture.Slices!=null&&picture.Slices.Length!=0) {
                foreach(var part in picture.Slices)RetireBitmap(tracker,part);
                if(!picture.IsPdf && picture.PreparedSlices!=null)
                    foreach(var part in picture.PreparedSlices)RetireBitmap(tracker,part);
            } else {
                RetireBitmap(tracker,picture.Bitmap);
                if(!picture.IsPdf)RetireBitmap(tracker,picture.PreparedColors);
            }
        }
        static void RetireBitmap(RetiredBitmapPixels tracker,BitmapSource image) {
            if(image!=null)tracker.Retire(image,((long)image.PixelWidth*image.Format.BitsPerPixel+7)/8*image.PixelHeight);
        }
        public long Bytes { get { lock(gate) return bytes; } }
        public int Count { get { lock(gate) return map.Count; } }
        public bool Contains(string key) { lock(gate) return map.ContainsKey(key); }
        public long SizeOf(string key) {lock(gate) {LinkedListNode<Entry> node;return map.TryGetValue(key,out node)?node.Value.Value.Bytes:0;}}
        public bool IsProtected(string key) { lock(gate) return protectedKeys.Contains(key); }
        public void ProtectWorkingSet(IEnumerable<string> keys) {
            lock(gate) {
                if(pinVisible||gridBases!=null)protectedKeys=new HashSet<string>(visibleKeys,PicturePath.Comparer);
                else Protect(keys);
            }
        }
        public void Protect(IEnumerable<string> keys,IEnumerable<string> visible=null,bool pin=false) {
            lock(gate) {
                pinVisible=pin;
                protectedKeys=new HashSet<string>(keys,PicturePath.Comparer);
                visibleKeys=new HashSet<string>(visible??protectedKeys,PicturePath.Comparer);
                visibleBytes=0;
                foreach(string key in visibleKeys) {
                    LinkedListNode<Entry> node;
                    if(map.TryGetValue(key,out node))visibleBytes+=node.Value.Value.Bytes;
                }
                readingRanks=null;gridBases=null;gridFocus=null;
            }
        }
        public void Presented(string path,int edge,Picture picture) {
            lock(gate) {
                string key=PreviewKey(path,edge);
                LinkedListNode<Entry> node;
                if(!map.TryGetValue(key,out node) || node.Value.Value!=picture)return;
                // Only a fitted single photo the viewer actually used qualifies.
                // Exclude predicted originals, grid previews, PDFs and long rasters.
                node.Value.PresentedFit|=edge>0 && (picture.FitRaster||picture.FullPhotoPreview||picture.RawPreview) &&
                    !picture.IsPdf && picture.Rows==null && !node.Value.GridPreview;
                recentPages.RemoveAll(k=>PicturePath.Comparer.Equals(k.Substring(k.IndexOf('|')+1),path));
                if(recentPages.Count==5)recentPages.RemoveAt(0);
                recentPages.Add(key);
            }
        }
        public void RankReadingWindow(string[] visible,string[] neighbors,string[] returnCells=null) {
            lock(gate) {
                // Smaller ranks are more valuable. The first planned neighbor keeps a forward slot.
                var ranks=new Dictionary<string,int>(PicturePath.Comparer);
                for(int i=neighbors.Length-1;i>=0;i--) ranks[neighbors[i]]=i+3;
                foreach(string key in recentPages) ranks[key]=2;
                if(neighbors.Length>0) ranks[neighbors[0]]=1;
                // Z back to the grid is one navigation away. Keep only the real
                // small entries ahead of older originals, never pin a larger substitute.
                if(returnCells!=null) foreach(string key in returnCells) {
                    LinkedListNode<Entry> cell;
                    if(map.TryGetValue(key,out cell)&&cell.Value.GridPreview) ranks[key]=1;
                }
                foreach(string key in visible) {
                    ranks[key]=0;
                    int split=key.IndexOf('|');
                    ranks[PreviewKey(key.Substring(split+1),Int32.Parse(key.Substring(0,split)))]=0;
                }
                readingRanks=ranks;
            }
        }
        // Evict from the highest rank first: 0 visible, 1 adjacent, 2 focus,
        // 3 farther grid pages, 4 history, 5 other predictions, 6 extra single views.
        // All pixels share the same byte budget. No separate copy of a cached image.
        // Only visible, cell-sized entries earn history status. A larger fallback is
        // protected on screen but does not masquerade as a cheap historical preview.
        public void RankGridWindow(string[] bases,string[] nearby,int cells,string focus,IEnumerable<string> details) {
            lock(gate) {
                gridBases=new HashSet<string>(bases,PicturePath.Comparer);
                gridFocus=focus;
                readingRanks=new Dictionary<string,int>(PicturePath.Comparer);
                foreach(string key in details)readingRanks[key]=6;
                for(int i=nearby.Length-1;i>=0;i--)
                    readingRanks[nearby[i]]=i<2*cells?1:i<4*cells?3:5;
                foreach(string key in visibleKeys)readingRanks[key]=0;
                foreach(string key in gridBases) {
                    LinkedListNode<Entry> node;
                    if(map.TryGetValue(key,out node))MarkGridPreview(node);
                }
            }
        }
        // Promote only a successfully cached, visible grid base. A speculative
        // single view or zoom detail must never displace its cheap return image.
        void MarkGridPreview(LinkedListNode<Entry> node) {
            var entry=node.Value;
            if(entry.GridPreview)return;
            entry.GridPreview=true;
            Picture p=entry.Value;
            if(p.IsPdf||p.FitRaster||p.Metrics!=null&&p.Metrics.UsedEmbeddedThumbnail)return;
            int split=entry.Key.IndexOf('|'),edge;
            List<string> keys;
            if(split<1||!Int32.TryParse(entry.Key.Substring(0,split),out edge)||
                !variants.TryGetValue(entry.Key.Substring(split+1),out keys))return;
            for(int i=keys.Count-1;i>=0;i--) {
                string key=keys[i];
                var other=map[key];
                if(other==node||!other.Value.GridPreview||visibleKeys.Contains(key))continue;
                int prior;
                if(!Int32.TryParse(key.Substring(0,key.IndexOf('|')),out prior)||prior<=0||prior>=edge)continue;
                Picture old=other.Value.Value;
                if(old.Width==p.Width&&old.Height==p.Height&&old.Orientation==p.Orientation&&
                    old.PixelWidth<=p.PixelWidth&&old.PixelHeight<=p.PixelHeight)Remove(other);
            }
        }
        public bool FocusGrid(string key) {
            lock(gate) {
                if(gridBases==null||!readingRanks.ContainsKey(key))return false;
                gridFocus=key;return true;
            }
        }
        public void PrioritizeGridDetail(string key) {
            lock(gate)if(gridBases!=null)readingRanks[key]=0;
        }
        int ReadingRank(string key) {
            int rank;
            if(!readingRanks.TryGetValue(key,out rank))rank=Int32.MaxValue;
            if(gridBases!=null&&PicturePath.Comparer.Equals(key,gridFocus))return Math.Min(2,rank);
            LinkedListNode<Entry> node;
            if(rank>4&&map.TryGetValue(key,out node)&&node.Value.GridPreview)
                return Math.Min(rank,gridBases==null?Int32.MaxValue-1:4);
            return rank;
        }
        public bool IsGridSpeculation(string key) {
            lock(gate)return gridBases!=null && ReadingRank(key)>=5;
        }
        // Reserve the focused upgrade at its aspect ratio and ICC buffer count.
        public long GridUpgradeBytes(string path,int smallEdge,int edge) {
            lock(gate) {
                LinkedListNode<Entry> node;
                if(gridBases==null||!map.TryGetValue(PreviewKey(path,smallEdge),out node))return 0;
                var p=node.Value.Value;
                int longest=Math.Max(p.Width,p.Height);
                if(longest<=0||Math.Min(p.Width,p.Height)<=0)return 0;
                double scale=Math.Min(1.0,(double)edge/longest);
                return (long)Math.Ceiling(p.Width*scale)*(long)Math.Ceiling(p.Height*scale)*(p.PreparedColors==null&&p.PreparedSlices==null?4:8);
            }
        }
        public bool IsSpeculativeReadingKey(string key) {
            lock(gate)return readingRanks!=null && gridBases==null && ReadingRank(key)>=3;
        }
        bool MakeReadingRoom(string key,long required,bool foreground,bool bestEffort=false) {
            int incoming=foreground?-1:ReadingRank(key);
            if(history!=null) {
                required=YieldHistory(required,incoming);
                if(required<=0)return true;
            }
            LinkedListNode<Entry> victim=null;
            int worst=incoming;
            long available=0;
            for(var node=order.Last;node!=null;node=node.Previous) {
                string nodeKey=node.Value.Key;
                if(foreground && visibleKeys.Contains(nodeKey) && (pinVisible || LongRasterSource.Active(node.Value.Value)))continue;
                int rank=ReadingRank(nodeKey);
                if(rank<=incoming)continue;
                available+=node.Value.Value.Bytes;
                if(rank>worst) {victim=node;worst=rank;}
                if(worst==Int32.MaxValue && victim.Value.Value.Bytes>=required)break;
            }
            if(available<required && (!bestEffort || available<=0))return false;
            if(victim!=null && victim.Value.Value.Bytes>=required) {Remove(victim);return true;}
            // Mixed page sizes can require several victims. Decide admission before removing any.
            // Reverse gives oldest first, and the stable sort preserves that order within a rank.
            foreach(var entry in order.Reverse().Where(e=>ReadingRank(e.Key)>incoming &&
                (!foreground || !visibleKeys.Contains(e.Key) || (!pinVisible && !LongRasterSource.Active(e.Value))))
                .OrderByDescending(e=>ReadingRank(e.Key)).ToArray()) {
                required-=entry.Value.Bytes;
                Remove(map[entry.Key]);
                if(required<=0)break;
            }
            return true;
        }
        // Speculative presentation must not count a photo as viewed or promote its LRU entry.
        internal Picture PeekPreview(string path,int edge) {
            lock(gate) {
                LinkedListNode<Entry> node;
                return map.TryGetValue(PreviewKey(path,edge),out node)?node.Value.Value:null;
            }
        }
        public Picture Get(string key) {
            lock(gate) {
                LinkedListNode<Entry> node;
                if(!map.TryGetValue(key,out node)) return null;
                node.Value.Viewed=true; node.Value.Touched=Stopwatch.GetTimestamp(); order.Remove(node); order.AddFirst(node); return node.Value.Value;
            }
        }
        public bool CompactVisible(string key,Picture original,Picture replacement) {
            lock(gate) {
                LinkedListNode<Entry> node;
                if(!visibleKeys.Contains(key)||!map.TryGetValue(key,out node)||node.Value.Value!=original)return false;
                long saved=original.Bytes-replacement.Bytes;
                if(saved<=0||original.Width!=replacement.Width||original.Height!=replacement.Height||
                    original.PdfReadingPlan!=replacement.PdfReadingPlan)return false;
                RetirePixels(original);
                node.Value.Value=replacement;
                bytes-=saved;visibleBytes-=saved;
                return true;
            }
        }
        public Picture GetAnyPreview(string path) {return GetBest(path,false);}
        public Picture GetBest(string path,bool touch=true) {
            lock(gate) {
                LinkedListNode<Entry> bestNode=null; long bestBytes=-1;
                List<string> keys;
                if(path==null||!variants.TryGetValue(path,out keys))return null;
                foreach(string key in keys) {
                    var node=map[key];
                    var pic=node.Value.Value;
                    if(pic!=null && pic.Direct==null && pic.Bytes>bestBytes) { bestNode=node; bestBytes=pic.Bytes; }
                }
                if(bestNode==null) return null;
                if(touch) {bestNode.Value.Viewed=true; bestNode.Value.Touched=Stopwatch.GetTimestamp(); order.Remove(bestNode); order.AddFirst(bestNode);}
                return bestNode.Value.Value;
            }
        }
        PhotoFit fit;
        public void ClearDirect() {
            lock(gate) {
                for(var node=order.First;node!=null;) {
                    var item=node;node=node.Next;
                    if(item.Value.Value.Direct!=null)Remove(item);
                }
            }
        }
        public bool ChangeFit(PhotoFit next) {
            lock(gate) {
                if(fit==null?next==null:fit.Matches(next))return false;
                DropHistory();
                if(fit!=null) {
                    for(var node=order.First;node!=null;) {
                        var item=node;node=node.Next;
                        var p=item.Value.Value;
                        if(!p.FitRaster)continue;
                        int w,h;
                        if(next!=null) {
                            next.Target(p.Width,p.Height,out w,out h);
                            if(p.PixelWidth>=w && p.PixelHeight>=h)continue;
                        }
                        Remove(item);
                    }
                }
                fit=next;
                return true;
            }
        }
        public long OriginalCost(string path,int edge,bool allowRegion=false) {
            lock(gate) {
                LinkedListNode<Entry> node;
                if(!map.TryGetValue(PreviewKey(path,edge),out node))return 0;
                Picture p=node.Value.Value;
                long pixels=(long)p.Width*p.Height;
                if(!p.FitRaster || LongRasterSource.Active(p) || (p.Region!=null && !allowRegion) ||
                   pixels>TallImagePolicy.MaxFullPixels || Covers(p,p.Width,p.Height))return 0;
                return pixels*(p.PreparedColors==null && p.PreparedSlices==null?4:8);
            }
        }
        // A cache key describes a decode request, not how many pixels survived
        // orientation, decoder rounding or a previous grid layout. Compare
        // both source axes. Never substitute a thumbnail for native detail.
        internal static bool Covers(Picture p,double w,double h) {
            return p!=null && w>0 && h>0 && p.PixelWidth+0.01>=w && p.PixelHeight+0.01>=h &&
                (p.Metrics==null || !p.Metrics.UsedEmbeddedThumbnail);
        }
        internal Picture ForDisplay(string path,Picture current,double w,double h,SingleGpuPool pool) {
            if(current==null || current.IsPdf || current.Rows!=null || current.Direct!=null ||
               path==null || !(w>0 && h>0) || current.Width<=0 || current.Height<=0)return current;
            lock(gate) {
                List<string> keys;
                if(!variants.TryGetValue(path,out keys))return current;
                long area=Covers(current,w,h)?(long)current.PixelWidth*current.PixelHeight:Int64.MaxValue;
                string best=null;
                foreach(string key in keys) {
                    // Key 0 stays available for editing/zoom. Choosing a display
                    // image must never start or promote an original request.
                    if(key[0]=='0' && key[1]=='|')continue;
                    var p=map[key].Value.Value;
                    if(p==current || p.IsPdf || p.Rows!=null || (p.Direct!=null && p.Direct.Owner!=pool) ||
                       p.Orientation!=current.Orientation || p.Width!=current.Width || p.Height!=current.Height ||
                       !Covers(p,w,h) || (p.SourceStamp!=current.SourceStamp &&
                       !FileStamp.Same(p.SourceStamp,current.SourceStamp)))continue;
                    long size=(long)p.PixelWidth*p.PixelHeight;
                    if(size>=area)continue;
                    best=key;area=size;
                }
                return best==null?current:Get(best);
            }
        }
        public string PreviewKey(string path,int edge) {
            lock(gate) {
                string exact=edge+"|"+path;if(map.ContainsKey(exact))return exact;
                if(edge==0 && fit==null)return exact;
                string best=exact;int bestSize=Int32.MaxValue;
                List<string> keys;
                if(path==null||!variants.TryGetValue(path,out keys))return exact;
                foreach(var key in keys) {
                    if(edge==0) {
                        // Only an actual original from the photo decoder can
                        // satisfy 100%. Never promote a grid thumbnail.
                        if(map[key].Value.Value.FullPhotoPreview)return key;
                        continue;
                    }
                    int split=key.IndexOf('|'),size;
                    if(!Int32.TryParse(key.Substring(0,split),out size))continue;
                    int rank=size==0?Int32.MaxValue-1:size;
                    if(rank>=bestSize)continue;
                    if(size>0 && size<edge) {
                        // A wider display with the same height may have a
                        // higher nominal edge but need exactly the same pixels.
                        if(fit==null || edge!=fit.Edge)continue;
                        var p=map[key].Value.Value;
                        if(!p.FitRaster && !p.FullPhotoPreview)continue;
                        int w,h;fit.Target(p.Width,p.Height,out w,out h);
                        if(p.PixelWidth<w || p.PixelHeight<h)continue;
                    }
                    best=key;bestSize=rank;
                }
                return best;
            }
        }
        void Remove(LinkedListNode<Entry> node,bool retire=true) {
            long size=node.Value.Value.Bytes;
            if(retire)RetirePixels(node.Value.Value);
            if(IsRawEntry(node.Value.Key))rawBytes-=size;
            bytes-=size;
            if(visibleKeys.Contains(node.Value.Key))visibleBytes-=size;
            IndexVariant(node.Value.Key,false);map.Remove(node.Value.Key);order.Remove(node);
            recentPages.RemoveAll(k=>PicturePath.Comparer.Equals(k,node.Value.Key));
        }
        public long VisibleBytes {get {lock(gate)return visibleBytes;}}
        public bool Put(string key,Picture value,bool foreground=true,bool allowEviction=true,long ceiling=0) {
            lock(gate) {
                if(map.ContainsKey(key)) return true;
                long limit=ceiling>0?Math.Min(Budget,ceiling):Budget;
                long size=value.Bytes;
                if(size>limit || (!allowEviction && bytes+size>limit)) return false;
                if(readingRanks!=null && bytes+size>limit && !MakeReadingRoom(key,bytes+size-limit,foreground))return false;
                if(!foreground && bytes+value.Bytes>limit) {
                    long reclaimable=0;
                    foreach(var entry in order) if(!protectedKeys.Contains(entry.Key)) reclaimable+=entry.Value.Bytes;
                    if(bytes+value.Bytes-reclaimable>limit) return false;
                }
                while(bytes+value.Bytes>limit) {
                    var victim=order.Last;
                    while(victim!=null && (protectedKeys.Contains(victim.Value.Key) || victim.Value.Viewed)) victim=victim.Previous;
                    if(victim==null) { victim=order.Last; while(victim!=null && protectedKeys.Contains(victim.Value.Key)) victim=victim.Previous; }
                    if(victim==null) {
                        if(!foreground) return false;
                        victim=order.Last;
                        while(pinVisible && victim!=null && visibleKeys.Contains(victim.Value.Key))victim=victim.Previous;
                    }
                    if(victim==null) return false;
                    Remove(victim);
                }
                var node=order.AddFirst(new Entry { Key=key,Value=value,Viewed=foreground });
                if(value.Direct!=null)value.Direct.Cached=true;
                IndexVariant(key,true);map.Add(key,node);bytes+=size;
                if(IsRawEntry(key))rawBytes+=size;
                if(visibleKeys.Contains(key))visibleBytes+=size;
                if(gridBases!=null&&gridBases.Contains(key))MarkGridPreview(node);
                return true;
            }
        }
        public void Rename(string from,string to) {lock(gate) {
            if(history!=null) {CancelHistoryQueue();RemoveHistory(from);RemoveHistory(to);}
            foreach(var node in map.Values.Where(n=>PicturePath.Comparer.Equals(n.Value.Key.Substring(n.Value.Key.IndexOf('|')+1),from)).ToArray()) {
                string old=node.Value.Key,next=old.Substring(0,old.IndexOf('|')+1)+to;LinkedListNode<Entry> occupied;
                if(map.TryGetValue(next,out occupied) && occupied!=node) Remove(occupied);
                int recent=recentPages.FindIndex(k=>PicturePath.Comparer.Equals(k,old));
                if(recent>=0)recentPages[recent]=next;
                int rank;
                if(readingRanks!=null && readingRanks.TryGetValue(old,out rank)) {readingRanks.Remove(old);readingRanks[next]=rank;}
                if(gridBases!=null&&gridBases.Remove(old))gridBases.Add(next);
                if(PicturePath.Comparer.Equals(gridFocus,old))gridFocus=next;
                IndexVariant(old,false);IndexVariant(next,true);
                map.Remove(old);node.Value.Key=next;map[next]=node;if(protectedKeys.Remove(old)) protectedKeys.Add(next);
                bool wasVisible=visibleKeys.Remove(old);
                if(wasVisible)visibleKeys.Add(next);
                else if(visibleKeys.Contains(next))visibleBytes+=node.Value.Value.Bytes;
            }
        }}
        public void Invalidate(string path) { lock(gate) {
            if(history!=null) {CancelHistoryQueue();RemoveHistory(path);}
            var node=order.First; while(node!=null) { var next=node.Next; if(PicturePath.Comparer.Equals(node.Value.Key.Substring(node.Value.Key.IndexOf('|')+1),path)) Remove(node); node=next; }
        } }
        public void InvalidateMatching(Func<string,bool> match) { lock(gate) {
            if(history!=null) {
                CancelHistoryQueue();
                foreach(var path in history.Index.Keys.Where(match).ToArray())RemoveHistory(path);
            }
            var node=order.First;while(node!=null) { var next=node.Next;int separator=node.Value.Key.IndexOf('|');if(separator>=0 && match(node.Value.Key.Substring(separator+1))) Remove(node);node=next; }
        } }
        public void Expire(long cutoff,bool idle,string next,HashSet<string> stripHistory=null,bool keepGrid=false,bool keepFits=false,long gridReadyAt=0) { lock(gate) {
            // Oldest first. Never expire a visible key or the base needed at a seam.
            if(!keepFits)DropHistory();
            for(var node=order.Last;node!=null;) {
                var prior=node.Previous;
                var key=node.Value.Key;
                if(node.Value.Touched>cutoff) {
                    if(stripHistory==null)break;
                    var pic=node.Value.Value;
                    if(!pic.IsPdf||pic.PixelWidth<=pic.Width||stripHistory.Contains(key)) {node=prior;continue;}
                }
                // Reading time starts after the visible cells arrive. A slow
                // page alone must not exhaust the previous page's idle grace.
                if(keepGrid&&(!idle||gridReadyAt>cutoff)&&node.Value.GridPreview) {node=prior;continue;}
                // Spare memory disables age expiry only. This is not a pin:
                // new admissions, invalidation and shrinking budgets still evict it.
                // One slow X-Trans development can exceed the entire idle
                // grace. Do not age out earlier inspections during that wait.
                if(keepFits && (node.Value.PresentedFit || IsRawEntry(key))) {
                    node=prior;continue;
                }
                if(!visibleKeys.Contains(key) && !PicturePath.Comparer.Equals(key,next) &&
                    (!protectedKeys.Contains(key) || (idle&&!node.Value.Value.IsPdf)))Remove(node);
                node=prior;
            }
        }}
        public void TrimDistant(long target) { lock(gate) {
            var node=order.Last;
            while(bytes>target && node!=null) { var previous=node.Previous;
                if(!protectedKeys.Contains(node.Value.Key) && !node.Value.Viewed) Remove(node);
                node=previous;
            }
        } }
        public void Trim(long target) { lock(gate) {
            target=Math.Max(0,target);
            if(bytes>target && readingRanks!=null)MakeReadingRoom(null,bytes-target,true,true);
            else {
                for(var node=order.Last;bytes>target&&node!=null;) {
                    var prior=node.Previous;
                    if(!protectedKeys.Contains(node.Value.Key))Remove(node);
                    node=prior;
                }
                for(var node=order.Last;bytes>target&&node!=null;) {
                    var prior=node.Previous;
                    // The long-photo worker returns its distant bands on the
                    // next UI tick. Keep its visible overview during that gap.
                    if(!visibleKeys.Contains(node.Value.Key) || (!pinVisible && !LongRasterSource.Active(node.Value.Value)))Remove(node);
                    node=prior;
                }
            }
        } }
        public string[] Paths() {lock(gate) return map.Keys.Select(k=>k.Substring(k.IndexOf('|')+1)).Distinct(PicturePath.Comparer).ToArray();}
        public void Clear() { lock(gate) {
            DropHistory();
            foreach(var entry in order)RetirePixels(entry.Value);
            variants.Clear();gridBases=null;gridFocus=null;rawBytes=0;
            map.Clear(); order.Clear(); visibleKeys.Clear();visibleBytes=0;protectedKeys.Clear(); recentPages.Clear(); readingRanks=null; bytes=0;
        } }
    }
    static class Decoder {
        public static volatile bool UseGpu=true;
        public static volatile bool UseFlashRaw=true;
        static Decoder() {
            PdfSource.ReadDirectPageCount=PdfTraditional.TryGetPageCount;
            PdfSource.RenderDirectPage=PdfTraditional.RenderOriginalPage;
        }
        public static Picture Read(string path,int edge) {
            return ReadForViewer(path,edge,0);
        }
        public static Picture ReadForViewer(string path,int edge,int pdfPageRenderWidth) {
            return ReadForDisplay(path,edge,pdfPageRenderWidth,false,null);
        }
        public static Picture ReadForDisplay(string path,int edge,int pdfPageRenderWidth,bool inspectPdfText,PdfTextConversion conversion,Typeface pdfReadingFont=null,
            PdfSource.RasterViewport pdfViewport=default(PdfSource.RasterViewport),int pdfTextPageWidth=0,PhotoDisplay display=null) {
            if(PdfSource.IsEntry(path)) {
                var timer=Stopwatch.StartNew();
                byte[] jpegBytes; int pdfRot; PdfSource.OverlayPlacement[] overlays;
                if(PdfSource.TryExtractFastJpegWithOverlays(path,out jpegBytes,out pdfRot,out overlays)) {
                    long readMs=timer.ElapsedMilliseconds;
                    bool hasOverlays=overlays!=null && overlays.Length>0;
                    int pdfOrientation=hasOverlays?1:(pdfRot==90?6:(pdfRot==180?3:(pdfRot==270?8:1)));
                    Picture fastPic=null;
                    if(UseGpu&&(GpuJpeg.IsReady||PdfSource.PriorityScope.Current==PdfSource.RenderPriority.Preload)) {
                        Picture gpu; string reason;
                        if(GpuJpeg.TryReadBytes(jpegBytes,edge,pdfOrientation,"GPU [PDF]","JPEG",readMs,0,out gpu,out reason)) fastPic=gpu;
                    }
                    if(fastPic==null) {
                        fastPic=CpuDecoder.ReadMemory(jpegBytes,edge,pdfOrientation,"CPU [PDF]","JPEG",readMs,0);
                    }
                    if(hasOverlays && fastPic.Bitmap!=null) {
                        BitmapSource comp=PdfSource.CompositeOverlays(fastPic.Bitmap,overlays,pdfRot);
                        fastPic.Bitmap=comp;
                        fastPic.DecodedWidth=comp.PixelWidth;
                        fastPic.DecodedHeight=comp.PixelHeight;
                        if(pdfRot==90 || pdfRot==270) {
                            int tmpW=fastPic.Width; fastPic.Width=fastPic.Height; fastPic.Height=tmpW;
                        }
                        fastPic.Detail="PDF 原生 JPEG 直抽＋疊層合成（免暫存檔）\n讀檔 "+readMs+" ms｜解碼 "+(fastPic.Metrics!=null?fastPic.Metrics.DecodeMs:0)+" ms｜疊層 "+overlays.Length+" 層";
                    } else if(fastPic.Engine=="CPU [PDF]") {
                        fastPic.Detail="PDF 原生 JPEG 直抽（免暫存檔）\n讀檔 "+readMs+" ms｜解碼 "+(fastPic.Metrics!=null?fastPic.Metrics.DecodeMs:0)+" ms";
                    }
                    var theme=PdfSource.ThemeForPage(false);
                    if(theme!=null) {
                        if(fastPic.Bitmap!=null) fastPic.Bitmap=PdfSource.ApplyReadingTheme(fastPic.Bitmap,theme);
                        if(fastPic.Slices!=null) {
                            for(int si=0;si<fastPic.Slices.Length;si++) {
                                if(fastPic.Slices[si]!=null) fastPic.Slices[si]=PdfSource.ApplyReadingTheme(fastPic.Slices[si],theme);
                            }
                        }
                    }
                    fastPic.IsPdf=true;fastPic.SourceProfile=null;
                    fastPic.PdfNativeImagePage=true;
                    return fastPic;
                }
                int w,h;
                timer.Restart();
                PdfTraditional.ReadingPage reading=null;
                bool needsReadingPlan=inspectPdfText&&(conversion!=null||pdfReadingFont!=null);
                if(needsReadingPlan) {
                    int readingWidth=pdfTextPageWidth>0?pdfTextPageWidth:pdfPageRenderWidth;
                    try {reading=PdfTraditional.ReadPage(path,edge,readingWidth,PdfSource.ThemeForPage(true),conversion,ArchiveScope.Token,pdfReadingFont,pdfViewport);}
                    catch(OperationCanceledException) {throw;}
                    catch(OutOfMemoryException) {throw;}
                    catch(Exception ex) {AppLog.Write("PDF reading","Could not prepare a reading page",ex);}
                }
                if(reading!=null&&reading.Bitmap!=null) {
                    w=reading.Bitmap.PixelWidth;h=reading.Bitmap.PixelHeight;
                    return new Picture {IsPdf=true,Bitmap=reading.Bitmap,Width=reading.LogicalWidth,Height=reading.LogicalHeight,PdfHasVisibleText=true,PdfReadingPlan=reading.Plan,PdfMissingRuntime=reading.MissingRuntime,
                        Engine=reading.Plan.IsTextConverted&&reading.Plan.Rule<=PdfTextRule.Simplified?"PDF (PDFium + OpenCC)":"PDF (PDFium)",
                        Detail=w+"×"+h+" · "+timer.ElapsedMilliseconds+" ms"};
                }
                bool hasText,usedDirect,imagePage;
                Size logicalSize;
                int pageWidth=reading!=null&&reading.HasText&&pdfTextPageWidth>0?pdfTextPageWidth:pdfPageRenderWidth;
                BitmapSource bmp=PdfSource.RenderDisplayBitmap(path,edge,out w,out h,pageWidth,
                    inspectPdfText,out hasText,out usedDirect,edge>0?pdfViewport:default(PdfSource.RasterViewport),out logicalSize,out imagePage,pdfTextPageWidth);
                // A larger or protected page can bypass the direct renderer.
                // Keep text detection available for zoom and the information pane.
                if(!usedDirect&&!hasText&&inspectPdfText&&!needsReadingPlan) {
                    try {reading=PdfTraditional.ReadPage(path,edge,pdfPageRenderWidth,null,null,ArchiveScope.Token);}
                    catch(OperationCanceledException) {throw;}
                    catch(OutOfMemoryException) {throw;}
                    catch(Exception ex) {AppLog.Write("PDF reading","Could not inspect fallback page text",ex);}
                }
                BitmapSource[] pdfSlices=null;
                int pdfSliceHeight=0;
                // The same bounded PDFium raster is already drawn as a single
                // WPF image by the zoom renderer. Avoid a second full-size
                // Pbgra conversion and slice copy for a magnified reading page.
                bool fullReadingPage=usedDirect&&!imagePage&&w>logicalSize.Width&&
                    Math.Max(w,h)<=PdfSource.MaxDirectRasterSide&&!TallImagePolicy.IsExtremeAspect(w,h);
                if(h>TallImagePolicy.MaxSliceHeight&&!fullReadingPage) {
                    BitmapSource source=bmp;
                    if(source.Format!=PixelFormats.Pbgra32) source=new FormatConvertedBitmap(source,PixelFormats.Pbgra32,null,0);
                    TallImagePolicy.CreateBitmapsFromSource(source,HeicFastDecoder.RentPixels,HeicFastDecoder.ReturnPixels,out bmp,out pdfSlices,out pdfSliceHeight);
                }
                long ms=timer.ElapsedMilliseconds;
                return new Picture {
                    IsPdf=true,Bitmap=bmp, Slices=pdfSlices, SliceHeight=pdfSliceHeight, Width=(int)logicalSize.Width, Height=(int)logicalSize.Height, DecodedWidth=w, DecodedHeight=h,
                    PdfHasVisibleText=hasText||(reading!=null&&reading.HasText),
                    PdfMissingRuntime=reading!=null&&reading.MissingRuntime,
                    PdfNativeImagePage=imagePage,
                    PdfDirectOriginal=usedDirect,
                    Engine=usedDirect?"PDF (PDFium)":"PDF (Windows.Data.Pdf)",
                    Detail=w+"×"+h+" · "+ms+" ms"
                };
            }
            string container,entry;
            if(ArchiveSource.Split(path,out container,out entry)) {
                if(TiffBook.IsTiff(container)) {
                    var page=ArchiveSource.ReadFrame(container,entry,edge,HeicFastDecoder.RentPixels,HeicFastDecoder.ReturnPixels);
                    return new Picture {BookImage=true,Bitmap=page.Bitmap,Slices=page.Slices,SliceHeight=page.SliceHeight,SourceProfile=page.SourceProfile,
                        DecodedWidth=page.DecodedWidth,DecodedHeight=page.DecodedHeight,Width=page.Width,Height=page.Height,
                        Orientation=page.Orientation,Engine="WIC TIFF",Detail=page.Width+"×"+page.Height};
                }
                using(var lease=ArchiveSource.Materialize(path)) {
                    var image=ReadForDisplay(lease.Path,edge,0,false,null,display:display);
                    if(image!=null)image.BookImage=BookFormats.IsImageBook(container);
                    return image;
                }
            }
            string ext=Path.GetExtension(path);
            bool isHeic=ext.Equals(".heic",StringComparison.OrdinalIgnoreCase)||ext.Equals(".heif",StringComparison.OrdinalIgnoreCase)||ext.Equals(".hif",StringComparison.OrdinalIgnoreCase);
            bool isAvif=ext.Equals(".avif",StringComparison.OrdinalIgnoreCase);
            if((isAvif || isHeic) && HeicHardware.HasFastDlls()) {
                Picture hardware; string reason; long probeMs; bool probeHit;
                byte[] input; long readMs;
                if(HeicHardware.TryReadWithInput(path,edge,out hardware,out reason,out probeMs,out probeHit,out input,out readMs)) return hardware;
                try {
                    var fallback=isHeic && input!=null && input.Length>=12 && input[4]=='f' && input[5]=='t' && input[6]=='y' && input[7]=='p'
                        ?CpuDecoder.ReadWicBytes(path,edge,input,readMs):CpuDecoder.Read(path,edge);
                    string tag=isAvif?"AVIF":"HEIC";
                    fallback.Engine=fallback.Metrics!=null&&fallback.Metrics.UsedEmbeddedThumbnail?"WIC 內嵌預覽 / "+tag:"WIC 備援 / "+tag;
                    if(fallback.Metrics!=null) { fallback.Metrics.ProbeMs+=probeMs; fallback.Metrics.ProbeCacheHit=probeHit; if(fallback.Metrics.Engine!="WIC HEIF")fallback.Metrics.Engine=fallback.Engine; fallback.Metrics.Format=tag; }
                    fallback.Detail=tag+" 硬體路徑未使用（探測 "+probeMs+" ms"+(probeHit?"，分析快取命中":"")+"）："+reason+"\n"+fallback.Detail; return fallback;
                } catch(Exception ex) { throw new InvalidDataException((isAvif?"AVIF":"HEIC")+" 硬體解碼："+reason+"\nWIC 備援："+ex.Message,ex); }
            }
            if(RawPreviewDecoder.IsRawExtension(ext)) {
                Picture rawPic; string reason;
                if(RawPreviewDecoder.TryRead(path,edge,UseGpu,out rawPic,out reason,display)) {
                    rawPic.RawPreview=true;
                    return rawPic;
                }
                try {
                    var fallback=CpuDecoder.Read(path,edge);
                    fallback.Engine="WIC / RAW";
                    fallback.Detail="RAW 內嵌預覽未使用（"+reason+"），改由 Windows WIC 解碼。\n"+fallback.Detail;
                    return fallback;
                } catch(Exception ex) { throw new InvalidDataException("RAW 無法解碼（"+reason+"）。若檔案不含內嵌預覽，請確認已安裝 Microsoft Store 的 Raw Image Extension。\n原始錯誤："+ex.Message,ex); }
            }
            if(ext.Equals(".jpg",StringComparison.OrdinalIgnoreCase) || ext.Equals(".jpeg",StringComparison.OrdinalIgnoreCase) || ext.Equals(".jfif",StringComparison.OrdinalIgnoreCase) || ext.Equals(".jpe",StringComparison.OrdinalIgnoreCase)) {
                if(edge>0 && edge<=640) {
                    Picture thumbPic;
                    if(RawPreviewDecoder.TryReadJpegGridThumbnail(path,edge,out thumbPic)) return thumbPic;
                }
                bool useGpu=UseGpu;
                byte[] bytes=null;long io=0,attempt=0;
                string reason=null;
                if(useGpu) {
                    Picture gpu;var timer=Stopwatch.StartNew();
                    if(GpuJpeg.TryPhoto(path,edge,display,out gpu,out reason,out bytes,out io))return gpu;
                    attempt=timer.ElapsedMilliseconds;
                }
                Picture cpu;
                var mode=PhotoJpegScale.Current;
                if(mode==PhotoJpegScale.Mode.Off ||
                   !PhotoJpegScale.TryRead(path,edge,display,mode==PhotoJpegScale.Mode.Quarter,ref bytes,ref io,out cpu)) {
                    ArchiveScope.Token.ThrowIfCancellationRequested();
                    cpu=CpuDecoder.ReadAfterGpu(path,edge,bytes,io);
                    if(useGpu)cpu.Engine="CPU 備援";
                }
                if(useGpu)cpu.Detail="GPU 嘗試 "+attempt+" ms，回退原因："+reason+"\n"+cpu.Detail;
                return cpu;
            }
            return CpuDecoder.Read(path,edge);
        }
    }
    static class CpuDecoder {
        public static Picture Read(string path, int edge) {
            return ReadAfterGpu(path,edge,null,0);
        }
        static bool TryReadAvifNative(string path,byte[] encoded,int edge,out Picture picture) {
            picture=null;
            try {
                var sw=Stopwatch.StartNew();
                byte[] bytes=encoded??FileBytes.Read(path);
                long readMs=sw.ElapsedMilliseconds; sw.Restart();
                BitmapSource bmp; int orient,width,height; ColorContext icc;
                if(!AvifNativeDecoder.TryDecodePreview(bytes,edge,out bmp,out orient,out icc,out width,out height)||bmp==null)return false;
                long decMs=sw.ElapsedMilliseconds;
                picture=new Picture {
                    Bitmap=bmp,Width=width,Height=height,
                    DecodedWidth=bmp.PixelWidth,DecodedHeight=bmp.PixelHeight,
                    Engine="libavif+dav1d",SourceProfile=icc,
                    Detail="libavif + dav1d 原生解碼（BSD），讀檔 "+readMs+" ms，解碼 "+decMs+" ms"
                };
                return true;
            } catch {
                return false;
            }
        }
        static bool TryReadWebpNative(string path,byte[] encoded,int edge,out Picture picture) {
            picture=null;
            try {
                var sw=Stopwatch.StartNew();
                byte[] bytes=encoded??FileBytes.Read(path);
                long readMs=sw.ElapsedMilliseconds; sw.Restart();
                BitmapSource bmp; int orient; ColorContext icc;
                if(!WebpNativeDecoder.TryDecodeStaticBitmap(bytes,edge,out bmp,out orient,out icc)||bmp==null)return false;
                int width=bmp.PixelWidth,height=bmp.PixelHeight;
                if(edge>0 && Math.Max(width,height)==edge) {
                    int w,h;
                    if(!WebpDirectionWriter.TryFrameSize(bytes,out w,out h))return false;
                    // Match the integer scaling of bv_webp_decode_static before accepting the source dimensions.
                    int side=Math.Max(w,h);
                    bool swap=orient>=5 && orient<=8;
                    int originalW=swap?h:w,originalH=swap?w:h;
                    if(side<edge || Math.Max(1,(long)originalW*edge/side)!=width ||
                        Math.Max(1,(long)originalH*edge/side)!=height)return false;
                    width=originalW;height=originalH;
                }
                long decMs=sw.ElapsedMilliseconds;
                picture=new Picture {
                    Bitmap=bmp,Width=width,Height=height,Orientation=orient,
                    DecodedWidth=bmp.PixelWidth,DecodedHeight=bmp.PixelHeight,
                    Engine="libwebp",SourceProfile=icc,
                    Detail="libwebp 原生解碼（BSD），讀檔 "+readMs+" ms，解碼 "+decMs+" ms"
                };
                return true;
            } catch {
                return false;
            }
        }
        internal static Picture ReadAfterGpu(string path,int edge,byte[] encoded,long io) {
            string ext=Path.GetExtension(path)??"";
            bool webp=ext.Equals(".webp",StringComparison.OrdinalIgnoreCase);
            bool jxl=ext.Equals(".jxl",StringComparison.OrdinalIgnoreCase);
            bool heic=ext.Equals(".heic",StringComparison.OrdinalIgnoreCase)||ext.Equals(".heif",StringComparison.OrdinalIgnoreCase)||ext.Equals(".hif",StringComparison.OrdinalIgnoreCase);
            bool avif=ext.Equals(".avif",StringComparison.OrdinalIgnoreCase);
            bool png=ext.Equals(".png",StringComparison.OrdinalIgnoreCase);
            bool bmp=ext.Equals(".bmp",StringComparison.OrdinalIgnoreCase);
            Picture fast;
            if(bmp && FastImageDecoder.TryReadBmp(path,edge,out fast)) return fast;
            if(webp && FastImageDecoder.TryReadWebp(path,edge,out fast)) return fast;
            if(jxl && FastImageDecoder.TryReadJxl(path,edge,out fast)) return fast;
            if(avif && TryReadAvifNative(path,encoded,edge,out fast)) return fast;
            if(png && FastImageDecoder.TryReadPng(path,edge,out fast)) return fast;
            try {
                var picture=encoded==null?ReadCore(path,edge):ReadWicBytes(path,edge,encoded,io);
                if(heic) { picture.Engine="WIC / HEIC"; picture.Detail="HEIC 由 Windows WIC 解碼，不呼叫 nvJPEG/CUDA。\n"+picture.Detail; }
                return picture;
            } catch(Exception ex) {
                bool sniffedAvif=false,sniffedHeic=false;
                if(!(ex is OutOfMemoryException)) {
                    // Sniff real file magic bytes for disguised social-media / iPhone files (e.g. HEIC/AVIF/WebP/PNG named .jpg)
                    try {
                        byte[] hdr=new byte[12];
                        using(var hs=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)) {
                            if(hs.Read(hdr,0,12)>=12) {
                                if(hdr[0]==0x89&&hdr[1]==0x50&&hdr[2]==0x4E&&hdr[3]==0x47&&FastImageDecoder.TryReadPng(path,edge,out fast)) return fast;
                                if(hdr[0]==0x52&&hdr[1]==0x49&&hdr[2]==0x46&&hdr[3]==0x46&&hdr[8]==0x57&&hdr[9]==0x45&&hdr[10]==0x42&&hdr[11]==0x50) {
                                    if(FastImageDecoder.TryReadWebp(path,edge,out fast)) return fast;
                                    if(TryReadWebpNative(path,encoded,edge,out fast)) return fast;
                                    return HeicHardware.ReadWebp(path,edge);
                                }
                                if(hdr[4]==0x66&&hdr[5]==0x74&&hdr[6]==0x79&&hdr[7]==0x70) {
                                    string brand=System.Text.Encoding.ASCII.GetString(hdr,8,4);
                                    if(brand=="avif"||brand=="avis") {
                                        sniffedAvif=true;
                                        if(TryReadAvifNative(path,encoded,edge,out fast)) return fast;
                                    }
                                    else if(brand=="heic"||brand=="heix"||brand=="mif1"||brand=="msf1"||brand=="hevc")sniffedHeic=true;
                                    Picture hw; string hwReason; long pMs; bool pHit;
                                    if(HeicHardware.HasFastDlls()&&HeicHardware.TryRead(path,edge,out hw,out hwReason,out pMs,out pHit)) return hw;
                                }
                            }
                        }
                    } catch { }
                    if(webp) {
                        if(TryReadWebpNative(path,encoded,edge,out fast)) return fast;
                        return HeicHardware.ReadWebp(path,edge);
                    }
                }
                if((avif||sniffedAvif) && (ex is NotSupportedException || ex is FileFormatException || ex is COMException))
                    throw new InvalidDataException("AVIF 無法解碼。請確認已安裝 Microsoft Store 的 AV1 Video Extension，安裝後重新開啟本程式；若元件已齊全，檔案也可能損壞或使用不支援的編碼。\n原始錯誤："+ex.Message,ex);
                if((heic||sniffedHeic) && (ex is NotSupportedException || ex is FileFormatException || ex is COMException))
                    throw new InvalidDataException("HEIC 無法解碼。請確認已安裝 Microsoft Store 的 HEIF Image Extensions 與 HEVC Video Extensions，安裝後重新開啟本程式；若元件已齊全，檔案也可能損壞或使用不支援的編碼。\n原始錯誤："+ex.Message,ex);
                throw;
            }
        }
        internal static Picture ReadMemory(byte[] input,int edge,int orientationOverride,string engineLabel,string formatLabel,long readMs,long probeMs) {
            var timer=Stopwatch.StartNew();
            using(var stream=new MemoryStream(input,false)) {
                var frame=BitmapFrame.Create(stream,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None);
                int w=frame.PixelWidth,h=frame.PixelHeight;
                if(w<=0||h<=0)throw new InvalidDataException("圖片尺寸無效。");
                int orientation=orientationOverride>=1&&orientationOverride<=8?orientationOverride:1;
                int displayW=orientation>=5&&orientation<=8?h:w;
                int displayH=orientation>=5&&orientation<=8?w:h;
                BitmapSource source;
                int dstW, dstH;
                if(PhotoFit.OverviewRows>0)PhotoFit.Size(w,h,orientation,edge,out dstW,out dstH);
                else TallImagePolicy.ComputeTargetSize(w,h,edge,out dstW,out dstH);
                if(dstW<w || dstH<h) {
                    stream.Position=0;
                    var bitmap=new BitmapImage();
                    bitmap.BeginInit(); bitmap.CacheOption=BitmapCacheOption.OnLoad;
                    bitmap.CreateOptions=BitmapCreateOptions.PreservePixelFormat|BitmapCreateOptions.IgnoreColorProfile;
                    bitmap.StreamSource=stream;
                    bitmap.DecodePixelWidth=dstW; bitmap.DecodePixelHeight=dstH;
                    bitmap.EndInit(); bitmap.Freeze();
                    source=bitmap;
                } else source=frame;
                Transform transform=OrientationTransform(orientation);
                if(transform!=null)source=new TransformedBitmap(source,transform);
                if(source.Format!=PixelFormats.Pbgra32)source=new FormatConvertedBitmap(source,PixelFormats.Pbgra32,null,0);
                BitmapSource detached; BitmapSource[] slices; int sliceHeight;
                TallImagePolicy.CreateBitmapsFromSource(source,HeicFastDecoder.RentPixels,HeicFastDecoder.ReturnPixels,out detached,out slices,out sliceHeight);
                long decodeMs=timer.ElapsedMilliseconds;
                return new Picture {
                    SourceProfile=PhotoDisplay.TaggedJpeg(input)?PhotoDisplay.FrameProfile(frame):null,
                    Bitmap=detached,Slices=slices,SliceHeight=sliceHeight,DecodedWidth=source.PixelWidth,DecodedHeight=source.PixelHeight,Width=displayW,Height=displayH,Orientation=orientation,
                    Engine=engineLabel,
                    Detail=engineLabel+"（WIC 內嵌預覽）\n等待讀檔 "+readMs+" ms｜抽取預覽 "+probeMs+" ms｜解碼 "+decodeMs+" ms",
                    Metrics=new DecodeMetrics { ReadWaitMs=readMs,ProbeMs=probeMs,DecodeMs=decodeMs,Engine=engineLabel,Format=formatLabel }
                };
            }
        }
        // Transpose scaled JPEG rows while converting to cache pixels. A full WPF
        // rotation graph otherwise reads the source by columns. The only extra
        // workspace is up to 32 source rows, returned as soon as the copy ends.
        static unsafe BitmapSource TransposeJpeg(BitmapSource source,int orientation) {
            int w=source.PixelWidth,h=source.PixelHeight,stride=checked(w*4);
            int rows=Math.Min(32,h);
            byte[] dst=HeicFastDecoder.RentPixels(checked(stride*h)),band=null;
            try {
                band=HeicFastDecoder.RentPixels(checked(stride*rows));
                bool reverseX=orientation==6||orientation==7;
                bool reverseY=orientation==7||orientation==8;
                int step=reverseX?-1:1;
                fixed(byte* a=band,b=dst) {
                    for(int y=0;y<h;y+=rows) {
                        int count=Math.Min(rows,h-y);
                        source.CopyPixels(new Int32Rect(0,y,w,count),band,stride,0);
                        for(int x=0;x<w;x++) {
                            uint* s=(uint*)a+x;
                            uint* d=(uint*)b+(reverseY?w-1-x:x)*h+(reverseX?h-1-y:y);
                            for(int z=0;z<count;z++,s+=w,d+=step)*d=*s;
                        }
                    }
                }
                var image=BitmapSource.Create(h,w,96,96,PixelFormats.Pbgra32,null,dst,h*4);
                image.Freeze();
                return image;
            } finally {
                HeicFastDecoder.ReturnPixels(band);
                HeicFastDecoder.ReturnPixels(dst);
            }
        }
        [ThreadStatic] internal static Action<int> OpeningStage;
        internal static Picture ReadWicDirect(string path, int edge) { return ReadCore(path, edge); }
        static Picture ReadCore(string path, int edge) {
            var clock=Stopwatch.StartNew();
            byte[] bytes=FileBytes.Read(path);
            return ReadWicBytes(path,edge,bytes,clock.ElapsedMilliseconds);
        }
        internal static Picture ReadWicBytes(string path,int edge,byte[] input,long readMs) {
            string ext=(Path.GetExtension(path)??"").TrimStart('.').ToUpperInvariant();
            bool isHeic=ext=="HEIC"||ext=="HEIF"||ext=="HIF";
            bool isWebp=ext=="WEBP";
            var timer=Stopwatch.StartNew();
            if(OpeningStage!=null)OpeningStage(1);
            using (var stream = new MemoryStream(input,false)) {
                var frame = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                int w=frame.PixelWidth, h=frame.PixelHeight, orientation=1;
                if (w <= 0 || h <= 0) throw new InvalidDataException("圖片尺寸無效。");
                try {
                    var metadata = frame.Metadata as BitmapMetadata;
                    if (metadata != null) {
                        object v=null;
                        foreach (string query in new [] { "/app1/ifd/{ushort=274}", "/ifd/{ushort=274}" }) {
                            if (metadata.ContainsQuery(query)) { v=metadata.GetQuery(query); break; }
                        }
                        if (v != null) orientation=Convert.ToInt32(v, CultureInfo.InvariantCulture);
                    }
                } catch (Exception ex) {
                    if (!(ex is NotSupportedException || ex is ArgumentException || ex is IOException || ex is System.Runtime.InteropServices.COMException)) throw;
                }
                if (isWebp && orientation==1) orientation=WebpDirectionWriter.ReadExifOrientation(input);
                long probeMs=timer.ElapsedMilliseconds; timer.Restart();

                int displayW=orientation>=5 && orientation<=8 ? h : w;
                int displayH=orientation>=5 && orientation<=8 ? w : h;
                BitmapSource source=null;
                bool usedEmbeddedThumb=false,transpose=false;

                // For multi-grid / small preview HEIC or JPEG, prefer embedded thumbnail when resolution and orientation match.
                bool isJpeg=ext=="JPG"||ext=="JPEG"||ext=="JFIF"||ext=="JPE";
                ColorContext profile=isJpeg&&!PhotoDisplay.TaggedJpeg(input)?null:PhotoDisplay.FrameProfile(frame);
                if (profile==null && (isHeic || isJpeg) && edge > 0 && edge <= 640) {
                    try {
                        var thumb=frame.Thumbnail;
                        if (thumb!=null && thumb.PixelWidth>0 && thumb.PixelHeight>0) {
                            int tw=thumb.PixelWidth, th=thumb.PixelHeight;
                            int maxT=Math.Max(tw,th);
                            if (maxT>=edge) {
                                double mainRatio=(double)displayW/Math.Max(1,displayH);
                                double thumbRatio=(double)tw/Math.Max(1,th);
                                double rotRatio=(double)th/Math.Max(1,tw);
                                if (Math.Abs(mainRatio-thumbRatio)/Math.Max(0.01,mainRatio)<=0.08) {
                                    source=thumb;
                                    usedEmbeddedThumb=true;
                                } else if (orientation>1 && Math.Abs(mainRatio-rotRatio)/Math.Max(0.01,mainRatio)<=0.08) {
                                    Transform t=OrientationTransform(orientation);
                                    source=t!=null?(BitmapSource)new TransformedBitmap(thumb,t):thumb;
                                    usedEmbeddedThumb=true;
                                }
                            }
                        }
                    } catch { source=null; usedEmbeddedThumb=false; }
                }

                BitmapSource detached; BitmapSource[] slices; int sliceHeight;
                if (source==null) {
                    int dstW, dstH;
                    PhotoFit.Size(w,h,orientation,edge,out dstW,out dstH);
                    if(isHeic && HeicWic.TryRead(input,w,h,dstW,dstH,orientation,out detached,out slices,out sliceHeight)) {
                        long elapsed=timer.ElapsedMilliseconds;
                        if(OpeningStage!=null)OpeningStage(2);
                        return new Picture {
                            SourceProfile=profile,Bitmap=detached,Slices=slices,SliceHeight=sliceHeight,
                            Width=displayW,Height=displayH,Orientation=orientation,
                            DecodedWidth=orientation>=5?dstH:dstW,DecodedHeight=orientation>=5?dstW:dstH,
                            Engine="WIC / HEIC",
                            Detail=I18n.T("WIC CPU 路徑")+"\n"+I18n.F("等待讀檔 {0} ms｜探測 {1} ms｜WIC 解碼／方向／縮圖／像素快取 {2} ms",readMs,probeMs,elapsed),
                            Metrics=new DecodeMetrics { ReadWaitMs=readMs,ProbeMs=probeMs,DecodeMs=elapsed,Engine="WIC HEIF",Format=ext }
                        };
                    }
                    bool needDownscale=dstW<w || dstH<h;
                    if (!needDownscale) {
                        // Single-pass WIC: reuse already-opened BitmapFrame instead of reopening stream in BitmapImage.
                        source=frame;
                    } else if (isJpeg || isHeic) {
                        stream.Position=0;
                        var bitmap = new BitmapImage();
                        bitmap.BeginInit(); bitmap.CacheOption=BitmapCacheOption.OnLoad;
                        bitmap.CreateOptions=BitmapCreateOptions.PreservePixelFormat|BitmapCreateOptions.IgnoreColorProfile;
                        bitmap.StreamSource=stream;
                        bitmap.DecodePixelWidth=dstW; bitmap.DecodePixelHeight=dstH;
                        bitmap.EndInit(); bitmap.Freeze();
                        source=bitmap;
                    } else {
                        source=new TransformedBitmap(frame,new ScaleTransform((double)dstW/w,(double)dstH/h));
                    }
                    Transform transform=OrientationTransform(orientation);
                    transpose=isJpeg && needDownscale && profile==null && orientation>=5 && orientation<=8 &&
                        frame.Format!=PixelFormats.Cmyk32 && source.PixelWidth<=TallImagePolicy.MaxSliceHeight &&
                        source.PixelHeight<=TallImagePolicy.MaxSliceHeight;
                    if (transform != null && !transpose) { source=new TransformedBitmap(source,transform); }
                }
                if(profile!=null&&frame.Format==PixelFormats.Cmyk32) {
                    source=PhotoDisplay.Convert(source,profile,null);profile=null;
                }
                // Normalize to 32-bit so cache accounting is accurate even for 64-bit TIFF sources.
                if (source.Format != PixelFormats.Pbgra32) {
                    source=new FormatConvertedBitmap(source,PixelFormats.Pbgra32,null,0);
                }
                // Force ALL pixel conversion now and detach from the decoder graph before entering the cache.
                // Ultra-tall bitmaps (> 4096px) are sliced vertically to stay within WPF D3D texture limits.
                if(transpose) {
                    source=detached=TransposeJpeg(source,orientation);
                    slices=null; sliceHeight=0;
                } else {
                    TallImagePolicy.CreateBitmapsFromSource(source,HeicFastDecoder.RentPixels,HeicFastDecoder.ReturnPixels,out detached,out slices,out sliceHeight);
                }
                long decodeMs=timer.ElapsedMilliseconds;
                if(OpeningStage!=null)OpeningStage(2);
                return new Picture {
                    SourceProfile=profile, Bitmap=detached, Slices=slices, SliceHeight=sliceHeight, DecodedWidth=source.PixelWidth, DecodedHeight=source.PixelHeight, Width=displayW, Height=displayH, Orientation=orientation,
                    Engine=usedEmbeddedThumb?I18n.T("WIC 內嵌預覽"):"CPU",
                    Detail=I18n.T(usedEmbeddedThumb?"WIC 內嵌預覽路徑":"WIC CPU 路徑")+"\n"+I18n.F("等待讀檔 {0} ms｜探測 {1} ms｜WIC 解碼／方向／縮圖／像素快取 {2} ms",readMs,probeMs,decodeMs),
                    Metrics=new DecodeMetrics { ReadWaitMs=readMs,ProbeMs=probeMs,DecodeMs=decodeMs,UsedEmbeddedThumbnail=usedEmbeddedThumb,Engine=usedEmbeddedThumb?I18n.T("WIC 內嵌預覽"):"WIC",Format=ext }
                };
            }
        }
        static Transform OrientationTransform(int orientation) {
            switch (orientation) {
                case 2: return new ScaleTransform(-1,1);
                case 3: return new RotateTransform(180);
                case 4: return new ScaleTransform(1,-1);
                case 5: return new MatrixTransform(0,1,1,0,0,0);
                case 6: return new RotateTransform(90);
                case 7: return new MatrixTransform(0,-1,-1,0,0,0);
                case 8: return new RotateTransform(270);
                default: return null;
            }
        }
    }
    struct PdfStripDemand {
        public long ScreenBytes,SeamBytes;
        public bool Predict,ReusePreload;
        public string[] History;
    }
    // One speculative decode per new process. Only the normal foreground
    // ticket can publish it. No Dispatcher work or file I/O on the UI thread.
    sealed class OpeningRaster {
        public readonly string Path;
        public readonly PhotoFit Fit;
        readonly PhotoDisplay display;
        readonly Task<Picture> result;
        public OpeningRaster(string path,PhotoFit fit,PhotoDisplay colors,long budget) {
            Path=path;Fit=fit;display=colors;
            result=Task.Run(()=>TryRead(path,fit,colors,budget));
        }
        public static bool Jpeg(string ext) {
            return ext==".jpg" || ext==".jpeg" || ext==".jpe" || ext==".jfif";
        }
        // Only speculate on ordinary stills. Budget for source and display
        // BGRA plus compressed input. Larger / long images keep normal routing.
        internal static bool Fits(PhotoFit fit,int width,int height,long bytes,long budget) {
            long pixels=(long)width*height;
            return width>0 && height>0 && pixels<=(long)fit.Width*fit.Height &&
                Math.Max(width,height)<TallImagePolicy.LongImageAspectRatioThreshold*Math.Min(width,height) &&
                budget>=bytes && pixels<=(budget-bytes)/8;
        }
        public bool Matches(string path,PhotoFit fit,PhotoDisplay colors) {
            return Path==path && Fit.Matches(fit) && display==colors &&
                (!result.IsCompleted || (result.Status==TaskStatus.RanToCompletion && result.Result!=null));
        }
        public Picture Take(FileStamp stamp,CancellationToken token) {
            result.Wait(token);
            var picture=result.Result;
            return picture!=null && FileStamp.Same(stamp,picture.SourceStamp)?picture:null;
        }
        public static Picture TryRead(string path,PhotoFit fit,PhotoDisplay colors,long budget) {
            try {
                long total,available,commit;
                // The chosen file is foreground work. A soft preload pause
                // must not force it to allocate a cold CUDA context instead.
                // Neighbors still go through normal admission before this call.
                if(fit==null || PathAvailability.Remote(path) || PathAvailability.Placeholder(path) ||
                   !MemoryInfo.ReadAvailable(out total,out available,out commit))return null;
                bool jpeg=Jpeg(System.IO.Path.GetExtension(path).ToLowerInvariant());
                using(var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)) {
                    int width,height;
                    var stamp=FileStamp.FromHandle(file.SafeFileHandle);
                    if(stamp==null || !RawPreviewDecoder.OpeningSize(file,jpeg,out width,out height) ||
                       !Fits(fit,width,height,FileBytes.CheckedLength(file.Length),Math.Min(budget,Math.Min(available,commit))))return null;
                    var previous=PhotoFit.Current;
                    int rows=PhotoFit.OverviewRows;
                    Picture picture;
                    try {
                        PhotoFit.Current=fit;
                        PhotoFit.OverviewRows=fit.Height;
                        picture=CpuDecoder.Read(path,fit.Edge);
                    } finally {PhotoFit.Current=previous;PhotoFit.OverviewRows=rows;}
                    if(picture.Bitmap==null || picture.Slices!=null || !FileStamp.Same(stamp,FileStamp.ReadPhysical(path)))return null;
                    var pixels=colors.View(picture.Bitmap,picture.SourceProfile);
                    if(pixels!=picture.Bitmap)picture.PreparedColors=pixels;
                    picture.SourceStamp=stamp;
                    return picture;
                }
            } catch(Exception) {
                // The authoritative request handles inaccessible, corrupt and
                // unusual files, with its regular retries and error messages.
                return null;
            }
        }
    }
    sealed class LoadRequest {
        public OpeningRaster Opening;
        public bool Startup;
        public int OverviewRows;
        public PhotoFit Fit;
        public long WarmBytes,OutputReserve;
        public DecodeConcurrency Lane;
        public int Cohort;
        public bool Accepted;
        public bool ExtraGpu,ExpectedGpu,GridPreview,HardwarePhoto,HeicCandidate,HeicSample;
        public bool EngineProbe,AllowEngineProbe,AvifSample,AvifCandidate;
        public bool EngineConstrained;
        internal Loader EngineLoader;
        public bool SkipOriginalPrediction,OpeningNeighbor,PrepareJpegSession;
        public DisplayScheduler.Work Dispatch;
        public CancellationTokenSource Cancellation;
        public volatile LoadRequest Subscriber;
        public long TraceId;
        public FileStamp Stamp;public bool Reduced;
        public Picture PrefetchedPicture,DisplayedPreview;
        public long Queued=Stopwatch.GetTimestamp(),Started,WaitActiveMs,ReserveUntil;
        public int Version, Edge, Epoch; public string Path; public bool Urgent,GridDetail;
    }
    // One possible next inspection, never a request to expand an entire grid.
    // Loader.gate owns the slot order for this page and the last adjacent one.
    sealed class GridComparison {
        public static bool Supports(int count) {
            return count==4 || count==9 || count==16 || count==25 || count==36;
        }
        int start=-1,cells;
        double last;
        bool revisit;
        List<int> seen=new List<int>(),prior=new List<int>();
        public bool Recent(double now) {return start>=0 && now-last<=15;}
        public void Reset() {start=-1;cells=0;revisit=false;seen.Clear();prior.Clear();}
        public void Viewed(int first,int slot,double now) {
            if(first!=start||slot<0||slot>=cells)return;
            if(!Recent(now)) {prior.Clear();seen.Clear();}
            revisit=seen.Contains(slot);
            if(!revisit)seen.Add(slot);
            last=now;
        }
        public int Predict(int first,int count,double now) {
            if(first<0 || !Supports(count)) {Reset();return -1;}
            if(count!=cells || !Recent(now))Reset();
            if(first!=start) {
                prior.Clear();
                if(start>=0 && Math.Abs(first-start)==count && seen.Count>=2) {
                    var swap=prior;prior=seen;seen=swap;
                }
                seen.Clear();
                start=first;cells=count;
            }
            // A turn alone, a hover or a moving focus provides no evidence.
            if(revisit || seen.Count==0)return -1;
            int slot=seen[seen.Count-1];
            // Matching one arbitrary cell in a previous random page is weak
            // evidence. Follow only an observed prefix, including its end.
            if(prior.Count!=0 && seen.Count<=prior.Count) {
                for(int i=0;i<seen.Count;i++)if(prior[i]!=seen[i])return -1;
                return seen.Count<prior.Count?prior[seen.Count]:-1;
            }
            if(seen.Count<2)return -1;
            int next=slot+(slot-seen[seen.Count-2]);
            return next>=0 && next<count && !seen.Contains(next)?next:-1;
        }
    }
    // One foreground decoder plus independent, bounded preload workers. No filesystem calls on a hot keypress.
    sealed partial class Loader : IDisposable {
        volatile SingleGpuPool singleGpu;
        internal volatile string SingleNext;
        internal Action OnSingleNextReady;
        internal Picture PeekSingleNext(int ticket) {
            lock(gate) {
                if(ticket!=version || singleGpu==null || SingleNext==null || !SingleCanRetain)return null;
                return cache.PeekPreview(SingleNext,preloadEdge);
            }
        }
        internal bool SingleCanRetain {get {return activity==2&&pressureLevel==0&&!stopped;}}
        internal void SetSingleGpu(SingleGpuPool pool) {
            lock(gate) {
                if(singleGpu==pool)return;
                singleGpu=pool;
                cache.ClearDirect();
            }
        }
        internal volatile PhotoDisplay DisplayColors=PhotoDisplay.Standard;
        readonly object gate=new object();
        readonly object memorySampleGate=new object();
        readonly Func<long> readPrivateBytes;
        internal delegate bool MemorySample(out long total,out long available,out long commit);
        readonly MemorySample readAvailable;
        readonly LruCache cache;
        readonly Action<LoadRequest,Picture,long,bool,string> deliver;
        readonly Func<string,int,Picture> decode;
        readonly bool monitorMemory;readonly Func<string,int,bool> allowPreload;
        readonly HashSet<string> active=new HashSet<string>(PicturePath.Comparer);
        readonly HashSet<string> pdfPreloadPaths=new HashSet<string>(PicturePath.Comparer);
        long pdfPreloadBytes;
        long lastPdfFrameBytes;
        sealed class PdfPreloadWork {
            public readonly LoadRequest Job;
            public readonly CancellationTokenSource Cancellation=new CancellationTokenSource();
            public volatile LoadRequest Foreground;
            public volatile bool Visible;
            public bool Abandoned;
            public PdfPreloadWork(LoadRequest job) {Job=job;}
        }
        PdfPreloadWork activePdfPreload;
        DisplayScheduler single;
        readonly List<LoadRequest> decoding=new List<LoadRequest>();
        bool singleQueued;
        LoadRequest coldJpegRead;
        readonly GridComparison gridComparison=new GridComparison();
        string gridComparisonPath;
        public void InspectedGridPhoto(int first,int slot) {
            lock(gate) {
                if(slot<0)gridComparison.Reset();
                else if(!stopped && activity==2 && pressureLevel==0 && resourceMode!=ResourcePolicy.Economy)
                    gridComparison.Viewed(first,slot,Seconds);
            }
        }
        string gridSinglePath;
        int gridSingleEdge;
        bool focusRetry;
        bool HasPreloads { get { return singleQueued || preloads!=null || focusRetry; } }

        static readonly HashSet<string> singleFormats=new HashSet<string>(new[]{
            ".jpg",".jpeg",".jpe",".jfif",".png",".bmp",".webp",".tif",".tiff",".heic",".heif",".hif",".avif",".jxl"
        },StringComparer.OrdinalIgnoreCase);
        internal static bool CatalogRaster(string path,bool fitOnly=false) {
            if(String.IsNullOrEmpty(path))return false;
            string ext=Path.GetExtension(path);
            if(fitOnly&&path.StartsWith(@"\\",StringComparison.Ordinal))return false;
            if(!singleFormats.Contains(ext)&&(fitOnly||!RawPreviewDecoder.IsRawExtension(ext)))return false;
            // Reject other containers without probing a directory or a network drive.
            for(int i=path.IndexOf('.');i>=0;i=path.IndexOf('.',i+1)) {
                int end=path.IndexOfAny(pathSeparators,i);
                if(end<0)break;
                string suffix=path.Substring(i,end-i);
                if((TiffBook.IsTiff(suffix)&&ArchiveSource.IsFrameName(path,end+1))||suffix.Equals(".pdf",StringComparison.OrdinalIgnoreCase) ||
                   (!suffix.Equals(".cbz",StringComparison.OrdinalIgnoreCase) &&
                    (fitOnly||!suffix.Equals(".zip",StringComparison.OrdinalIgnoreCase)) &&
                    ArchiveSource.Extensions.Contains(suffix,StringComparer.OrdinalIgnoreCase)))return false;
            }
            return true;
        }
        static readonly char[] pathSeparators={'\\','/'};

        PhotoFit singleFit;
        // The display belongs to the reading session. Eligibility belongs to
        // the individual file, independent of which queue claimed the work.
        void AttachPhotoFit(LoadRequest job) {
            if(singleFit!=null && job.Edge==singleFit.Edge && job.Edge>0 && CatalogRaster(job.Path,true))
                job.Fit=singleFit;
        }
        static string ActiveKey(LoadRequest job,string key) {
            // A different aspect ratio can share the same nominal cache edge.
            // Don't let an obsolete in-flight decode block the new one.
            return job.Fit==null?job.Epoch+"|"+key:
                job.Epoch+"|"+job.Fit.Width+"x"+job.Fit.Height+"|"+key;
        }
        bool DecodeInProgress(LoadRequest job,string activeKey) {
            // A grid focus upgrade already in progress at this edge uses
            // the full nominal long side. Z can join it without a second
            // read. A fit job from a different screen has its own key.
            return active.Count!=0 && (active.Contains(activeKey) ||
                (job.Fit!=null && active.Contains(job.Epoch+"|"+Key(job))));
        }
        readonly ReadingPredictor photoPace=new ReadingPredictor();
        ReadingForecast photoForecast;
        string photoPath,previousPhoto;
        int photoIndex;
        void ResetPhotoPace() {
            photoPace.Reset();photoPath=previousPhoto=null;photoForecast=default(ReadingForecast);
        }
        void ObservePhoto(LoadRequest job,int at) {
            if(at<0||singleFit==null||activity!=2) {
                ResetPhotoPace();return;
            }
            long now=(long)(Stopwatch.GetTimestamp()*(1000.0/Stopwatch.Frequency));
            int delta=at-photoIndex;
            bool changed=photoPath!=job.Path;
            ReadingAction action=photoPath==null?ReadingAction.Open:changed?
                (Math.Abs(delta)==1?ReadingAction.Turn:ReadingAction.Jump):
                (job.Edge==0?ReadingAction.Zoom:ReadingAction.Fit);
            if(changed)previousPhoto=photoPath;
            photoIndex=at;photoPath=job.Path;
            photoForecast=photoPace.Observe(new ReadingInput(epoch,version,now,ReadingView.Photo,action,at,delta));
        }
        string idleOriginal;
        string lastZoomPath;
        string expectedZoom;
        long lastZoomAt;
        bool repeatedZoom;
        bool PrepareOriginal(LoadRequest current) {
            if(current.SkipOriginalPrediction) {
                expectedZoom=lastZoomPath=null;repeatedZoom=false;
                return false;
            }
            if(singleFit==null || !CatalogRaster(current.Path,true))return false;
            long now=Stopwatch.GetTimestamp();
            // A single close look is not a browsing pattern. Forget the
            // prediction after 15 seconds without another original request.
            if(now-lastZoomAt>15L*Stopwatch.Frequency) {lastZoomPath=null;repeatedZoom=false;}
            if(current.Edge==0) {
                if(lastZoomPath!=null && !PicturePath.Comparer.Equals(lastZoomPath,current.Path))repeatedZoom=true;
                lastZoomPath=current.Path;lastZoomAt=now;
            }
            // Actual inspection wins over a streak of fit-only navigation.
            bool anticipate=resourceMode==ResourcePolicy.Performance&&
                (current.Edge==0||(compareOriginal&&ReadingDecision.Comparing(photoForecast))||
                 lastZoomPath!=null&&ReadingDecision.CanSpeculate(resourceMode,photoForecast.Inspect,activity==2,pressureLevel>0,pacing.Limit,0,0));
            return (repeatedZoom||anticipate) && activity==2 && resourceMode!=1 && pressureLevel==0 && pacing.Limit>1;
        }
        public void EndPhotoZoom() {
            lock(gate) {expectedZoom=lastZoomPath=null;repeatedZoom=false;}
        }

        // Keep the visible thumbnails separate from the larger Z previews.
        // DisplayPlan coalesces repeated cells, retaining the higher priority.
        DisplayPlan GridPlan(LoadRequest focus,string[] visible,int edge,List<KeyValuePair<string,int>> ahead) {
            var input=new DisplayDemand[1+visible.Length+ahead.Count];
            int i=0;
            input[i++]=new DisplayDemand(planRevision,new DisplayKey(focus.Path,epoch,focus.Edge),DisplayPriority.VisibleBase);
            foreach(string path in visible)
                input[i++]=new DisplayDemand(planRevision,new DisplayKey(path,epoch,edge),DisplayPriority.VisibleBase);
            foreach(var item in ahead)
                input[i++]=new DisplayDemand(planRevision,new DisplayKey(item.Key,epoch,item.Value),DisplayPriority.Ahead);
            return new DisplayPlan(epoch,planRevision,input);
        }
        // Loader.gate owns the subscription, the active key and the actual LRU
        // publication together. No scheduler callback enters Loader.
        bool WarmingOriginal(string path) {
            foreach(var request in decoding)
                if(request.Edge==0 && request.Epoch==epoch && request.WarmBytes>0 &&
                    !request.Dispatch.Cancelled && PicturePath.Comparer.Equals(path,request.Path))return true;
            return false;
        }
        // Decide under the same gate as the idle worker. A region wins if
        // there is no native image in flight. Don't also warm a whole page.
        public bool JoinOriginal(string path,Picture shown) {
            lock(gate) {
                if(PicturePath.Comparer.Equals(idleOriginal,path))idleOriginal=null;
                if(WarmingOriginal(path))return true;
                Picture full=GetExactPreview(path,0);
                return full!=null && full.Width==shown.Width && full.Height==shown.Height &&
                    full.Orientation==shown.Orientation && LruCache.Covers(full,shown.Width,shown.Height) &&
                    FileStamp.Same(full.SourceStamp,shown.SourceStamp);
            }
        }
        List<CancellationTokenSource> PlanSingle(LoadRequest current,string[] window,int edge,string[] stripBases=null,DisplayPlan grid=null) {
            idleOriginal=null;
            if(stripBases!=null||grid!=null) {
                expectedZoom=lastZoomPath=null;repeatedZoom=false;
                if(single==null)single=new DisplayScheduler(new DisplayRing(epoch));
                single.Advance(grid??new DisplayPlan(epoch,planRevision,stripBases.Select(p=>new DisplayDemand(planRevision,
                    new DisplayKey(p,epoch,edge),DisplayPriority.VisibleBase)).ToArray()));
                singleQueued=grid!=null&&remaining>0;
            } else if(current==null) {
                if(single!=null) {single.Close();single=null;}
                ResetPhotoPace();
                expectedZoom=lastZoomPath=null;repeatedZoom=false;
            } else {
                if(single==null)single=new DisplayScheduler(new DisplayRing(epoch));
                // Carry the predicted original through the fit navigation to
                // that photo. Skipping it or a second turn without zoom stops it.
                bool predict=PrepareOriginal(current) && window.Length>0;
                if(compareOriginal && !current.SkipOriginalPrediction && current.Fit!=null && current.Edge>0 &&
                   resourceMode==ResourcePolicy.Performance && maxNeighbors>0 && photoPath==current.Path)
                    idleOriginal=current.Path;
                // Keep both sides of an observed A/B pair eligible through
                // reversals, never invent an item outside the allowed window.
                bool pair=compareOriginal&&predict&&ReadingDecision.Comparing(photoForecast)&&previousPhoto!=null&&
                    Array.IndexOf(window,previousPhoto)>=0;
                if(pair)expectedZoom=previousPhoto;
                else if(current.Edge==0||resourceMode==ResourcePolicy.Performance)expectedZoom=predict?window[0]:null;
                else if(!PicturePath.Comparer.Equals(expectedZoom,current.Path))expectedZoom=null;
                bool warm=predict && expectedZoom!=null;
                bool inspectHere=current.Edge!=0 && resourceMode==ResourcePolicy.Performance &&
                    (pair || (!current.SkipOriginalPrediction && activity==2 && pressureLevel==0 && WarmingOriginal(current.Path)));
                int offset=(warm?2:1)+(inspectHere?1:0);
                var inputs=new DisplayDemand[window.Length+offset];
                inputs[0]=new DisplayDemand(planRevision,new DisplayKey(current.Path,epoch,current.Edge),DisplayPriority.VisibleBase);
                if(warm)inputs[1]=new DisplayDemand(planRevision,new DisplayKey(expectedZoom,epoch,0),DisplayPriority.Ahead);
                if(inspectHere)inputs[offset-1]=new DisplayDemand(planRevision,new DisplayKey(current.Path,epoch,0),DisplayPriority.Ahead);
                for(int i=0;i<window.Length;i++)
                    inputs[i+offset]=new DisplayDemand(planRevision,new DisplayKey(window[i],epoch,edge),
                        i==0?DisplayPriority.UpcomingBase:DisplayPriority.Ahead);
                var plan=new DisplayPlan(epoch,planRevision,inputs);
                single.Advance(plan);
                remaining=plan.Count-1;
                // Match the original empty iterator: let a background worker
                // sample headroom while the folder catalog is still arriving.
                singleQueued=true;
            }
            List<CancellationTokenSource> retired=null;
            foreach(var owner in decoding) {
                var work=owner.Dispatch;
                owner.Subscriber=null;
                if(work.Cancelled) {
                    if(!owner.Cancellation.IsCancellationRequested) {
                        if(retired==null)retired=new List<CancellationTokenSource>();
                        retired.Add(owner.Cancellation);
                    }
                } else if(work.Priority==DisplayPriority.VisibleBase && pending!=null &&
                    pending.Edge==owner.Edge && PicturePath.Comparer.Equals(owner.Path,pending.Path)) {
                    owner.Subscriber=pending;
                    // Once promoted, this fit is the foreground decoder. Its
                    // intrinsic decode time is not evidence of contention.
                    if(owner.OutputReserve>0&&pending.Fit!=null&&owner.Fit!=null&&pending.Fit.Matches(owner.Fit))
                        lock(pacingGate) {if(paintInput!=0){awaitedFit=owner;UpdateOverlap();}}
                }
            }
            return retired;
        }
        static void CancelRetired(List<CancellationTokenSource> retired) {
            if(retired!=null)foreach(var token in retired)SafeCancel(token);
        }
        CancellationToken ClaimSingle(LoadRequest job,DisplayScheduler.Work work) {
            job.Dispatch=work;
            job.Cancellation=new CancellationTokenSource();
            decoding.Add(job);
            single.BeginDecode(work);
            return job.Cancellation.Token;
        }
        CancellationToken ClaimForeground(LoadRequest job) {
            if(single!=null && job.PrefetchedPicture==null) {
                var work=single.ClaimBase(new DisplayKey(job.Path,job.Epoch,job.Edge));
                if(work!=null)return ClaimSingle(job,work);
            }
            return foregroundCts.Token;
        }
        bool ReleaseSingle(LoadRequest job) {
            if(job.Dispatch==null)return true;
            bool valid=single!=null && single.FinishDecode(job.Dispatch);
            decoding.Remove(job);
            if(job.Fit!=null)lock(pacingGate) {
                if(awaitedFit==job) {awaitedFit=null;UpdateOverlap();}
            }
            job.Dispatch=null;
            job.Subscriber=null;
            job.Cancellation.Dispose();
            return valid;
        }
        IEnumerator<KeyValuePair<string,int>> preloads;
        long planTime;
        readonly int poolSize,visibleWorkers;
        int elasticCount, workerNumber;
        readonly HashSet<int> helperSlots=new HashSet<int>();
        int peakAhead,peakGpuAhead,fastProbes,peakMixed,gpuAhead;
        internal int PeakMixed {get {lock(gate)return peakMixed;}}
        internal int PeakAhead {get {lock(gate)return peakAhead;}}
        internal string ParallelSummary {
            get {lock(gate)return "decode peak: ahead="+peakAhead+" visible="+peakVisible+" gpuJobs="+peakGpuAhead+
                " mixed="+peakMixed+" fastProbes="+fastProbes+" nvJPEG="+GpuJpeg.PeakDecodes+" nvJPEGPreload="+GpuJpeg.PeakPreloads+
                " heicHardware="+HeicFastDecoder.PeakHardware+" heicWaiting="+HeicFastDecoder.PeakWaiting+" heicTrials="+HeicFastDecoder.HardwareTrials;}
        }
        // ProcessorCount can include CPUs outside the process affinity mask.
        // Seed the gate before the first speculative worker can wake the sampler.
        int availableCpus=ProcessorSlots();
        long outputReserved;
        long systemSpare=Int64.MaxValue;
        double nextWorkerAttempt;
        internal int ExtraWorkers {get {lock(gate)return elasticCount;}}
        internal long InFlightBytes {get {return Interlocked.Read(ref activeEstimate);}}
        static int ProcessorSlots() {
            try {
                using(var process=Process.GetCurrentProcess()) {
                    ulong mask=unchecked((ulong)process.ProcessorAffinity.ToInt64());
                    int n=0;
                    while(mask!=0) {mask&=mask-1;n++;}
                    if(n>0)return n;
                }
            } catch(System.ComponentModel.Win32Exception) {} catch(InvalidOperationException) {}
            return Environment.ProcessorCount;
        }
        enum Route { None, CpuJpeg, GpuJpeg, Raw, Heic, Avif, Png, Webp, Archive, Network, Raster, Mixed }
        readonly Dictionary<Route,DecodeConcurrency> routes=new Dictionary<Route,DecodeConcurrency>();
        DecodeConcurrency lane;
        Route route;
        int routeEdge;
        PhotoDisplay routeColors;
        int routeDirection;
        bool GridAhead {get {return singleFit==null&&cells!=null&&cellEdge==preloadEdge&&cellEpoch==epoch&&resourceMode!=ResourcePolicy.Economy;}}
        static bool HeicRoute(Route value) {return value==Route.Heic||value==Route.Avif;}
        bool IsHeicRoute {get {return HeicRoute(route);}}
        int heicAhead,avifAhead;
        bool heicHardware,avifHardware;
        // One job can read/parse or hand off a frame while decoders are busy.
        // Embedded JPEG, CPU and WIC paths do not depend on this gate.
        int HardwarePipeline(Route kind) {
            return (kind==Route.Avif?avifHardware:heicHardware)&&Decoder.UseGpu?
                HeicFastDecoder.HardwareLimit+1:Int32.MaxValue;
        }
        bool ElasticRoute {get {return (singleFit!=null||GridAhead) && (route==Route.CpuJpeg ||
            (resourceMode!=ResourcePolicy.Economy && (route==Route.GpuJpeg||route==Route.Mixed||IsHeicRoute)) ||
            ((resourceMode==ResourcePolicy.Performance||GridAhead) && (route==Route.Png || route==Route.Webp)));}}
        DecodeFootprint aheadMemory=new DecodeFootprint();
        static double Seconds {get {return Stopwatch.GetTimestamp()/(double)Stopwatch.Frequency;}}
        // No filesystem or driver query under gate. Grid detail sizes are separate.
        static Route DecodeRoute(string path) {
            if(path.StartsWith(@"\\",StringComparison.Ordinal))return Route.Network;
            if(path.IndexOf(".cbz",StringComparison.OrdinalIgnoreCase)>=0||
               path.IndexOf(".zip",StringComparison.OrdinalIgnoreCase)>=0)return Route.Archive;
            string ext=Path.GetExtension(path).ToLowerInvariant();
            switch(ext) {
                case ".jpg":case ".jpeg":case ".jfif":case ".jpe":
                    return Decoder.UseGpu&&!GpuJpeg.Unavailable?Route.GpuJpeg:Route.CpuJpeg;
                case ".png":return Route.Png;
                case ".webp":return Route.Webp;
                case ".tif":case ".tiff":case ".bmp":return Route.Raster;
                case ".heif":case ".heic":case ".hif":return Route.Heic;
                case ".avif":return Route.Avif;
                default:return RawPreviewDecoder.IsRawExtension(ext)?Route.Raw:Route.None;
            }
        }
        static bool LocalRoute(Route value) {
            return value!=Route.None && value!=Route.Archive && value!=Route.Network;
        }
        static Route Combine(Route current,Route next) {
            if(current==next)return current;
            return LocalRoute(current)&&LocalRoute(next)?Route.Mixed:Route.None;
        }
        static readonly Predicate<DisplayKey> nonGpu=k=>DecodeRoute(k.Source.Path)!=Route.GpuJpeg;
        void ResetDecode() {routes.Clear();lane=null;route=Route.None;routeDirection=0;aheadMemory=new DecodeFootprint();}
        void PlanDecode(bool eligible,string path,string[] window) {
            if(routeEdge!=preloadEdge||routeColors!=DisplayColors)ResetDecode();
            routeEdge=preloadEdge;routeColors=DisplayColors;
            var previous=lane;
            lane=null;route=eligible?DecodeRoute(path):Route.None;
            if(route!=Route.None)foreach(string item in window) {
                route=Combine(route,DecodeRoute(item));
                if(route==Route.None)break;
            }
            if(route!=Route.None&&!routes.TryGetValue(route,out lane)) {
                int seed=resourceMode==1?1:ElasticRoute&&resourceMode==0?3:poolSize;
                routes[route]=lane=new DecodeConcurrency(Math.Max(1,Math.Min(seed,poolSize)));
            }
            int direction=photoForecast.Direction;
            if(previous!=null&&(previous!=lane||routeDirection*direction<0||photoForecast.Comparing))previous.Interrupt(Seconds,false);
            routeDirection=direction;
        }
        // Charge a fitted BGRA result plus one same-size staging surface.
        // This is a forecast, not an upper bound on native codec scratch.
        long FitCost() {
            long area=(long)preloadEdge*preloadEdge;
            if(singleFit!=null)area=Math.Min(area,(long)singleFit.Width*singleFit.Height);
            return 4L*area;
        }
        bool SpareSlot() {
            long cost=FitCost(),inFlight=Interlocked.Read(ref activeEstimate);
            return cost>0 && cost<=cache.Budget-cache.Bytes-outputReserved-searchBytes &&
                cost<= (systemSpare-inFlight)/2;
        }
        bool StreamingPhotos() {
            return resourceMode==ResourcePolicy.Performance && pressureLevel==0 && activity==2 &&
                pacing.Limit==4 && !photoForecast.Comparing && photoForecast.Direction!=0 &&
                photoForecast.Forward>photoForecast.Reverse && photoForecast.Speed>1 &&
                Seconds-(double)planTime/Stopwatch.Frequency<=1.25;
        }
        bool SpareGpu() {
            return extraGpu && Decoder.UseGpu && pending==null && foregroundBusy==0 && visibleBusy==0 && visibleJobs.Count==0 &&
                (route==Route.GpuJpeg||route==Route.Mixed) && singleFit!=null && SpareSlot();
        }
        int PhotoGpuLimit() {
            int slots=GpuJpeg.AheadSlots;
            if(!StreamingPhotos())return slots;
            slots=Math.Max(slots,GpuJpeg.StreamingSlots);
            // An estimate can invite another worker, never authorize an allocation.
            return SpareGpu()?Math.Max(slots,GpuJpeg.AggressiveSlots):slots;
        }
        int DispatchLimit() {
            // Homogeneous UNC plans need only one reader. Mixed plans and mapped
            // drives are classified by the worker, outside the navigation lock.
            int cap=ResourcePolicy.Workers(resourceMode,activity,pressureLevel);
            if(route==Route.Network)return Math.Min(1,pacing.Dispatch(cap,Int32.MaxValue));
            if(lane==null||pressureLevel!=0||activity!=2)return pacing.Dispatch(cap,Int32.MaxValue);
            if(backgroundBusy>0&&!SpareSlot())return 1;
            int allowed=ElasticRoute?availableCpus:Math.Min(cap,availableCpus);
            if(ElasticRoute&&allowed>poolSize) {
                // Forecast one live cohort. activeEstimate already includes
                // the current cohort's output; don't subtract those pixels twice.
                int room=aheadMemory.Capacity(systemSpare,0,2*FitCost(),allowed);
                allowed=Math.Min(allowed,Math.Max(poolSize,room));
            }
            int ceiling=pacing.Dispatch(allowed,Int32.MaxValue);
            lane.Constrain(ceiling);
            int target=Math.Min(ceiling,lane.Target);
            if(IsHeicRoute)return Math.Min(target,HardwarePipeline(route));
            if(route==Route.GpuJpeg&&GridAhead)return Math.Min(target,GpuJpeg.GridSlots);
            return route==Route.GpuJpeg&&singleFit!=null?Math.Min(target,PhotoGpuLimit()):target;
        }
        // Visible cells are demand, including the last page and when predictive
        // reads are disabled. Never treat strip rows or Z upgrades as cells.
        public const int GridVisibleOnly=-1;
        DecodeConcurrency cells;
        Route cellRoute;
        DecodeFootprint cellMemory;
        int cellEdge,cellMode,peakVisible;
        internal int PeakVisible {get {lock(gate)return peakVisible;}}
        int cellPage,cellStep,cellCount,cellVersion;
        bool cellCold,cellGpu,needCellSample;
        long gridReadyAt;
        PhotoDisplay cellColors;
        long cellScratch;
        void PlanCells(LoadRequest focus,string[] page,int edge,int start) {
            gridReadyAt=0;
            var kind=page==null||!CatalogRaster(focus.Path)?Route.None:DecodeRoute(focus.Path);
            if(LocalRoute(kind))foreach(string item in page) {
                if(!CatalogRaster(item)){kind=Route.None;break;}
                kind=Combine(kind,DecodeRoute(item));
                if(!LocalRoute(kind))break;
            }
            if(!LocalRoute(kind)||edge<=0) {cells=null;return;}
            int step=start<0||cellPage<0?0:start-cellPage;
            if(cells==null||cellMode!=resourceMode||cellEdge!=edge||cellRoute!=kind||cellEpoch!=epoch||
               cellVersion!=version-1||cellColors!=DisplayColors) {
                cellMode=resourceMode;cellEdge=edge;cellRoute=kind;cellEpoch=epoch;
                cellColors=DisplayColors;cellStep=0;
                int initial=visibleWorkers+(cellMode==ResourcePolicy.Performance?poolSize:0);
                cells=new DecodeConcurrency(Math.Min(availableCpus,initial));
                cellMemory=new DecodeFootprint();
                // No filesystem calls under gate. On a cold grid the first
                // decoder supplies its file size before allocating pixels.
                FileStamp known;
                needCellSample=monitorMemory;
                if(stamps.TryGetValue(focus.Path,out known)&&known!=null) {
                    cellMemory.SeedFromFileBytes(known.Length);
                    needCellSample=false;
                }
            } else if(step!=0) {
                if(Math.Abs(step)>Math.Max(cellCount,page.Length)||Math.Sign(step)*cellStep<0)
                    cells.Interrupt(Seconds,false);
                cellStep=Math.Sign(step);
            }
            cellPage=start;cellCount=page.Length;cellVersion=version;
            cellGpu=kind==Route.GpuJpeg||kind==Route.Mixed&&
                (DecodeRoute(focus.Path)==Route.GpuJpeg||page.Any(p=>DecodeRoute(p)==Route.GpuJpeg));
            cellCold=cellGpu&&GpuJpeg.GridSlots==Int32.MaxValue;
            focus.GridPreview=true;
        }
        int cellEpoch;
        int CellCeiling() {
            if(pressureLevel>0||activity==0)return 1;
            int threads=Math.Max(1,availableCpus-foregroundBusy-backgroundBusy);
            if(resourceMode==ResourcePolicy.Economy||activity!=2||pacing.Limit<4)
                threads=Math.Min(threads,visibleWorkers);
            long bytes=4L*cellEdge*cellEdge;
            // Reclaimable history may be replaced. Already visible pixels and
            // reserved outputs cannot fund a second dispatch. Keep one reader
            // for demand even when an entire grid will not fit the cache.
            long focus=pending!=null||foregroundBusy!=0?bytes:0;
            long spare=Math.Max(0,cache.Budget-cache.VisibleBytes-outputReserved-searchBytes-focus);
            int pixels=(int)Math.Min(threads,visibleBusy+spare/bytes);
            // Capacity forecasts the entire cell cohort, including current cells.
            long other=Interlocked.Read(ref activeEstimate)-cellScratch+2*focus;
            long transientPool=cellGpu?systemSpare:Math.Min(systemSpare,Math.Max(cache.Budget,512L<<20));
            int room=cellMemory.Capacity(transientPool,other,bytes*2,pixels);
            if(HeicRoute(cellRoute))room=Math.Min(room,HardwarePipeline(cellRoute));
            if(cellRoute==Route.GpuJpeg)room=Math.Min(room,GpuJpeg.GridSlots);
            return Math.Max(1,room);
        }
        int CellLimit() {return needCellSample?1:Math.Min(cells.Target,CellCeiling());}
        bool CanHelpCells() {
            return cells!=null&&visibleJobs.Count>0&&visibleJobs.Peek().GridPreview&&
                activity==2&&pressureLevel==0&&resourceMode!=ResourcePolicy.Economy&&
                !visiblePdfQualityPending&&visibleBusy<CellLimit();
        }
        // Reserve the thread slot under gate. Creating a native thread and its
        // STA must never block input while that lock is held.
        void GrowIfNeeded() {
            if(monitorMemory&&Interlocked.Read(ref lastPressureCheck)==0&&UnderPressure())return;
            int id,slot;
            lock(gate) {
                if(stopped||visiblePdfQualityPending||Seconds<nextWorkerAttempt)return;
                if(CanHelpCells()) {
                    if(visibleWorkers+poolSize+elasticCount>=CellLimit())return;
                } else if(lane==null||!ElasticRoute||pending!=null||foregroundBusy!=0||visibleBusy!=0||
                   visibleJobs.Count>0||!HasPreloads||remaining==0||
                   poolSize+elasticCount>=DispatchLimit()||!SpareSlot())return;
                for(slot=poolSize;helperSlots.Contains(slot);slot++) {}
                helperSlots.Add(slot);elasticCount++;id=++workerNumber;
            }
            try {
                Start(()=>ElasticWorker(slot),"BlinkView elastic preload "+id,ThreadPriority.BelowNormal);
            } catch(Exception ex) {
                lock(gate) {helperSlots.Remove(slot);elasticCount--;nextWorkerAttempt=Seconds+10;}
                if(!(ex is OutOfMemoryException||ex is ThreadStateException||ex is System.ComponentModel.Win32Exception))throw;
            }
        }
        void ElasticWorker(int slot) {
            try {PreloadLoop(true,slot);}
            finally {lock(gate) {helperSlots.Remove(slot);elasticCount--;Monitor.PulseAll(gate);}}
        }
        void EndDecode(LoadRequest job) {
            if(job.Lane==null||job.Lane!=lane)return;
            if(job.EngineProbe) {lane.DiscardInterval();return;}
            bool good=job.Accepted&&pressureLevel==0&&activity==2&&pacing.Limit==4&&job.Epoch==epoch;
            bool demand=remaining>0&&!BlockPreload()&&!capacityReached;
            // Go beyond the resident pool only for sustained demand or an
            // aggressive reader with a full queue. Never create demand here.
            int ceiling=ElasticRoute?availableCpus:Math.Min(poolSize,ResourcePolicy.Workers(resourceMode,activity,pressureLevel));
            if(!SpareSlot()||remaining<lane.Target||
                (resourceMode!=2 && !GridAhead && route!=Route.GpuJpeg && route!=Route.Mixed && !IsHeicRoute &&
                 photoForecast.Speed+photoForecast.Burst<Math.Max(1,lane.Rate)))
                ceiling=Math.Min(ceiling,poolSize);
            bool gpu=route==Route.GpuJpeg && singleFit!=null;
            if(IsHeicRoute)ceiling=Math.Min(ceiling,HardwarePipeline(route));
            if(gpu)ceiling=Math.Min(ceiling,PhotoGpuLimit());
            if(GridAhead&&route==Route.GpuJpeg)ceiling=Math.Min(ceiling,GpuJpeg.GridSlots);
            bool fast=job.ExtraGpu && StreamingPhotos() && (job.HardwarePhoto?SpareSlot():SpareGpu());
            int before=lane.Target;
            lane.Finish(Seconds,job.Cohort,backgroundBusy,good,demand,ceiling,resourceMode,gpu||route==Route.Mixed||IsHeicRoute||GridAhead,fast);
            if(fast&&lane.Target>before)fastProbes++;
            if(ReadingTrace!=null)TraceReading("photo-limit",job.Path,job.TraceId,lane.Target,backgroundBusy,remaining,good?1:0);
        }
        // Elastic threads can retire out of order. A gap in the slot numbers
        // must not leave a dispatch opportunity unused until idle expiry.
        int SlotRank(int slot) {
            if(slot<poolSize)return slot;
            int rank=poolSize;
            foreach(int other in helperSlots)if(other<slot)rank++;
            return rank;
        }
        int preloadVersion,preloadEpoch,preloadEdge,preloadRank,remaining;
        bool capacityReached,gridSpeculationFull;
        int maxNeighbors=64;
        int resourceMode,activity=2,backgroundBusy;long desiredBudget,recoveryAt,lastPlanTime;
        string[] workingKeys=new string[0];string[] nearKeys=new string[0];
        readonly Dictionary<string,FileStamp> stamps=new Dictionary<string,FileStamp>(PicturePath.Comparer);
        readonly Dictionary<string,string> previewErrors=new Dictionary<string,string>(PicturePath.Comparer);
        readonly HashSet<string> retryableErrors=new HashSet<string>(PicturePath.Comparer);
        int preloadErrors; string lastPreloadError="";
        readonly LoadDiagnosticsTracker tracker=new LoadDiagnosticsTracker();
        public LoadDiagnosticsTracker Diagnostics { get { return tracker; } }
        int pdfPageRenderWidth,pdfTextPageRenderWidth;
        string readingScaleDocument;
        double readingScale=1,readingWidthReference;
        long readingScaleChanged;
        public const int PdfSettleMs=160;
        public void SetPdfReadingScale(string document,double scale,double reference=0) {
            lock(gate) {
                if(String.Equals(document,readingScaleDocument,StringComparison.OrdinalIgnoreCase)&&Math.Abs(scale-readingScale)<1e-7&&reference==readingWidthReference)return;
                readingWidthReference=reference;
                readingScaleDocument=document;readingScale=scale;readingScaleChanged=Stopwatch.GetTimestamp();
            }
        }
        PdfSource.RasterViewport pdfPreviewViewport;
        public volatile int PdfSkimWidth;
        readonly bool inspectPdfText;
        sealed class PdfTextPolicy {
            public readonly PdfTextConversion Default,Override;
            public readonly string Document;
            public PdfTextPolicy(PdfTextConversion defaultRule,string document=null,PdfTextConversion overrideRule=null) {
                Default=defaultRule;Document=document;Override=overrideRule;
            }
        }
        volatile PdfTextPolicy pdfText=new PdfTextPolicy(null);
        internal sealed class FontChoice {
            public readonly int Preset;
            public readonly string Family;
            public readonly Typeface Face;
            public FontChoice(int preset,string family) {
                Preset=preset;Family=family;Face=PdfTraditional.GetReadingTypeface(preset,family);
            }
        }
        volatile Dictionary<string,FontChoice> pdfFontChoices=new Dictionary<string,FontChoice>(StringComparer.OrdinalIgnoreCase);
        volatile Typeface pdfReadingFont;

        readonly SemaphoreSlim remotePreload=new SemaphoreSlim(1,1);
        readonly PreloadPacing pacing=new PreloadPacing();
        readonly object pacingGate=new object();
        long paintInput,overlapStart,overlapTicks;
        bool speculatingOnPdf;
        // Only pause the paint-overlap clock while joining this exact fit.
        // Other decodes remain subject to the capacity/throughput controller.
        // The clock resumes on ReleaseSingle, before UI delivery and drawing.
        volatile LoadRequest awaitedFit;
        bool BackgroundRunning {get {return speculatingOnPdf||(awaitedFit==null&&Volatile.Read(ref backgroundBusy)!=0);}}
        public int PreloadLimit {get {return pacing.Limit;}}
        public string NavigationDiagnostic { get { return tracker.BuildSummary(); } }
        public void ReportPdfContention(long from) {
            long now=Stopwatch.GetTimestamp();
            lock(pacingGate)pacing.Blocked(now/(double)Stopwatch.Frequency,(now-from)/(double)Stopwatch.Frequency);
        }
        void UpdateOverlap() {
            long now=Stopwatch.GetTimestamp();
            if(paintInput==0)return;
            if(BackgroundRunning) {if(overlapStart==0)overlapStart=now;}
            else if(overlapStart!=0) {overlapTicks+=now-overlapStart;overlapStart=0;}
        }
        public void SetPdfSpeculating(bool value) {
            lock(pacingGate) {if(speculatingOnPdf!=value) {speculatingOnPdf=value;UpdateOverlap();}}
        }
        void EndPaintSample(long now,bool painted) {
            if(paintInput==0)return;
            double seconds=now/(double)Stopwatch.Frequency;
            long overlap=overlapTicks+(overlapStart==0?0:now-overlapStart);
            pacing.Blocked(seconds,overlap/(double)Stopwatch.Frequency);
            if(painted&&now-paintInput<Stopwatch.Frequency/40)pacing.Prompt(seconds);
            awaitedFit=null;
            paintInput=overlapStart=overlapTicks=0;
        }
        public void BeginReaderInput() {
            lock(pacingGate) {
                long now=Stopwatch.GetTimestamp();
                EndPaintSample(now,false);
                paintInput=now;overlapStart=BackgroundRunning?now:0;
            }
        }
        public void ReaderPainted() {
            if(Interlocked.Read(ref paintInput)==0)return;
            lock(pacingGate)EndPaintSample(Stopwatch.GetTimestamp(),true);
        }
        readonly Queue<LoadRequest> visibleJobs=new Queue<LoadRequest>();
        readonly HashSet<string> gridDetailAttempts=new HashSet<string>(PicturePath.Comparer);
        LoadRequest pending;
        int version, epoch, foregroundBusy,visibleBusy;
        CancellationTokenSource foregroundCts=new CancellationTokenSource();
        CancellationTokenSource preloadCts=new CancellationTokenSource();
        bool stopped, pressure;
        static CancellationTokenSource ReplaceCts(ref CancellationTokenSource field) {
            var old=field;
            field=new CancellationTokenSource();
            return old;
        }
        static void SafeCancel(CancellationTokenSource cts) {
            if(cts!=null) { try { cts.Cancel(); } catch { } }
        }
        bool managesOverlays;
        long readingBudget,qualityHeld,auxiliaryHeld,rowsHeld,mainNeeded,activeEstimate,localPixelLimit=Int64.MaxValue;
        public long RowGrant(long bases) {
            lock(gate)return Math.Max(0,readingBudget-qualityHeld-auxiliaryHeld-Math.Max(bases,Math.Max(cache.VisibleBytes,mainNeeded)));
        }
        public void ReportRows(long bytes) {
            lock(gate) {
                if(rowsHeld==bytes)return;
                rowsHeld=bytes;
                ApplyReadingBudget(readingBudget);
            }
        }
        public long AnimationCapacity {
            get {lock(gate)return Math.Max(0,readingBudget-qualityHeld-rowsHeld-Math.Max(cache.VisibleBytes,mainNeeded));}
        }
        public bool ChargeAnimation(long bytes) {return ChargeAuxiliaryPixels(bytes);}
        public long AuxiliaryRoom {get {lock(gate)return AnimationCapacity-auxiliaryHeld;}}
        public bool ChargeAuxiliaryPixels(long bytes) {
            lock(gate) {
                if(bytes>0 && (pressureLevel==2||bytes>AnimationCapacity-auxiliaryHeld))return false;
                auxiliaryHeld+=bytes;
                ApplyReadingBudget(readingBudget);
                return true;
            }
        }
        public long ReadingBudget {get {return Interlocked.Read(ref readingBudget);}}
        public bool QualityNeedsRoom {get {return Interlocked.Read(ref qualityHeld)>QualityCeiling;}}
        public long QualityCeiling {
            get {return Math.Max(0,ReadingBudget-Interlocked.Read(ref auxiliaryHeld)-Interlocked.Read(ref rowsHeld)-Math.Max(cache.VisibleBytes,Interlocked.Read(ref mainNeeded)));}
        }
        volatile bool visiblePdfQualityPending;
        public void SetVisiblePdfQualityPending(bool pendingQuality) {
            if(visiblePdfQualityPending==pendingQuality)return;
            lock(gate) {visiblePdfQualityPending=pendingQuality;Monitor.PulseAll(gate);}
        }
        public void ReportQualityBytes(long bytes) {
            lock(gate) {
                if(qualityHeld==bytes)return;
                qualityHeld=bytes;
                ApplyReadingBudget(readingBudget);
            }
        }
        int pressureLevel; string memoryDetail="尚未取樣";
        long lastPressureCheck, lastPressureTrim;
        public Loader(Settings settings,Action<LoadRequest,Picture,long,bool,string> deliver)
            : this(1,settings.Workers,deliver,null,true) {
            desiredBudget=ResourcePolicy.PixelCeiling(settings.CacheMiB);
            managesOverlays=true;
            ApplyReadingBudget(MemoryInfo.Budget(settings));
            lastPressureCheck=0;
            PhotoExperiments(settings);
            inspectPdfText=PdfTraditional.HasRenderer;
            if(inspectPdfText&&PdfFontPlugin.Available)
                pdfReadingFont=PdfTraditional.GetReadingTypeface(settings.PdfReadingFont,settings.PdfReadingFamily);
            if(inspectPdfText&&settings.PdfTraditionalEnabled)pdfText=new PdfTextPolicy(PdfTextPlugin.Get(settings.PdfTextDefaultRule));
        }
        // Injection lets the Windows tests exercise ordering without relying on disk timing.
        public Loader(long budget,int workers,Action<LoadRequest,Picture,long,bool,string> deliver,Func<string,int,Picture> decode,bool monitorMemory,Func<string,int,bool> allowPreload=null,Func<long> readPrivateBytes=null,MemorySample readAvailable=null) {
            poolSize=workers;
            this.readAvailable=readAvailable??MemoryInfo.ReadAvailable;
            this.readPrivateBytes=readPrivateBytes??MemoryInfo.ReadPrivateBytes;
            readingBudget=desiredBudget=budget;cache=new LruCache(budget,retiredPdf,retiredPhotos); this.deliver=deliver; this.decode=decode; this.monitorMemory=monitorMemory;this.allowPreload=allowPreload??((p,r)=>true);
            Start(Foreground,"BlinkView foreground",ThreadPriority.Normal);
            visibleWorkers=Math.Min(4,Math.Max(2,workers));
            for(int i=0;i<visibleWorkers;i++) Start(Visible,"BlinkView visible page "+i,ThreadPriority.Normal);
            for(int i=0;i<workers;i++) {
                int slot=i;
                Start(()=>PreloadLoop(false,slot),"BlinkView preload "+i,ThreadPriority.BelowNormal);
            }
        }
        static void Start(ThreadStart body,string name,ThreadPriority priority) {
            var thread=new Thread(()=> { try { body(); } finally {
                try { GpuJpeg.ReleaseThread(); } catch { }
                try { FastImageDecoder.ReleaseThread(); } catch { }
                try { HeicFastDecoder.ReleaseThread(); } catch { }
            } }) { IsBackground=true,Name=name,Priority=priority };
            if(Environment.OSVersion.Platform==PlatformID.Win32NT) thread.SetApartmentState(ApartmentState.STA); thread.Start();
        }
        static string Key(string path,int edge,int e) { return edge+"|"+path; }
        string Key(LoadRequest job) { return Key(job.Path,job.Edge,job.Epoch); }
        public void Invalidate(string path) { HeicProbeCache.Invalidate(path); lock(gate) { displayOnly=null;cache.Invalidate(path); foreach(var k in previewErrors.Keys.Where(k=>PicturePath.Comparer.Equals(k.Substring(k.IndexOf('|')+1),path)).ToArray()) previewErrors.Remove(k); } }
        public void InvalidateMatching(Func<string,bool> match) { lock(gate) {displayOnly=null;cache.InvalidateMatching(match);} }
        public void SetPdfTextConversion(PdfTextConversion defaultRule,string document,PdfTextConversion overrideRule) {
            pdfText=inspectPdfText?new PdfTextPolicy(defaultRule,document,overrideRule):new PdfTextPolicy(null);
            Reset(false);
            InvalidateMatching(PdfSource.IsEntry);
        }
        public PdfTextConversion PdfTextConversionFor(string path) {
            var policy=pdfText;
            string document,entry;
            if(policy.Document!=null&&PdfSource.Split(path,out document,out entry)&&
                String.Equals(document,policy.Document,StringComparison.OrdinalIgnoreCase))return policy.Override;
            return policy.Default;
        }
        public FontChoice DocumentFontChoice(string document) {
            FontChoice choice;
            return document!=null&&pdfFontChoices.TryGetValue(document,out choice)?choice:null;
        }
        public void SetDocumentFontChoice(string document,FontChoice choice) {
            // The viewer writes; render and prefetch workers read immutable snapshots.
            var choices=new Dictionary<string,FontChoice>(pdfFontChoices,StringComparer.OrdinalIgnoreCase);
            if(choice==null)choices.Remove(document);else choices[document]=choice;
            pdfFontChoices=choices;
        }
        Typeface PdfFontFor(string path) {
            string document,entry;
            var choices=pdfFontChoices;
            FontChoice choice;
            if(choices.Count!=0&&PdfSource.Split(path,out document,out entry)&&choices.TryGetValue(document,out choice))return choice.Face;
            return pdfReadingFont;
        }
        public void SetPdfReadingFont(Typeface font) {
            pdfReadingFont=font;
        }
        public bool SetPdfPageRenderWidth(int width,bool automatic) {
            int textWidth=automatic?PdfSource.DefaultTextPageWidth:0;
            lock(gate) {
                if(pdfPageRenderWidth==width&&pdfTextPageRenderWidth==textWidth)return false;
                pdfPageRenderWidth=width;
                pdfTextPageRenderWidth=textWidth;
            }
            Reset(false);
            InvalidateMatching(PdfSource.IsEntry);
            return true;
        }
        public bool SetPdfPreviewViewport(PdfSource.RasterViewport viewport) {
            lock(gate) {
                if(pdfPreviewViewport.Width==viewport.Width&&pdfPreviewViewport.Height==viewport.Height&&
                    pdfPreviewViewport.PixelLimit==viewport.PixelLimit)return false;
                // A resize changes the budget for future decodes, not the identity of a page.
                // Keep the active window, including the pressure-only display frames.
                pdfPreviewViewport=viewport;
                lastPdfFrameBytes=0;
            }
            return true;
        }
        public void Rename(string from,string to) {HeicProbeCache.Invalidate(from);HeicProbeCache.Invalidate(to);lock(gate) {displayOnly=null;cache.Rename(from,to);FileStamp stamp;if(stamps.TryGetValue(from,out stamp)) {stamps.Remove(from);stamps[to]=stamp;}previewErrors.Clear();}}
        // Visible frames may outlive the optional cache during a pressure trim.
        volatile Dictionary<string,KeyValuePair<int,Picture>> displayOnly;
        Picture DisplayFrame(string path,int edge=-1) {
            var frames=displayOnly;
            KeyValuePair<int,Picture> frame;
            return frames!=null&&path!=null&&frames.TryGetValue(path,out frame)&&(edge<0||edge==frame.Key)?frame.Value:null;
        }
        public bool PreviewReady(string path,int edge) { return cache.Contains(cache.PreviewKey(path,edge))||DisplayFrame(path,edge)!=null; }
        public Picture GetPreview(string path,int edge) { return cache.Get(cache.PreviewKey(path,edge))??DisplayFrame(path,edge); }
        public Picture GetExactPreview(string path,int edge) { return cache.Get(edge+"|"+path)??DisplayFrame(path,edge); }
        public Picture PreviewForDisplay(string path,Picture current,double width,double height,SingleGpuPool pool=null) {
            return cache.ForDisplay(path,current,width,height,pool);
        }
        public Picture GetAnyPreview(string path) { return cache.GetAnyPreview(path)??DisplayFrame(path); }
        public Picture GetBestCached(string path) { return cache.GetBest(path)??DisplayFrame(path); }
        public Picture PeekRows(string path) {return cache.GetBest(path,false)??DisplayFrame(path);}
        public string PreviewError(string path,int edge) { lock(gate) { string error;return previewErrors.TryGetValue(edge+"|"+path,out error)?error:""; } }
        // The visible page needs an error state to settle. A later request
        // must still get a fresh attempt after a disconnect or file lock.
        void RecordVisibleError(LoadRequest job,Exception error) {
            string key=Key(job);
            if(PathAvailability.IsReadFailure(error)) {
                if(job.Version!=version)return;
                retryableErrors.Add(key);
            }
            previewErrors[key]=error.Message;
        }
        public bool VisibleWorkPending {
            get { lock(gate) return pending!=null||foregroundBusy>0||visibleBusy>0||visibleJobs.Count>0; }
        }


        bool compareOriginal=true,compareGrid=true,allowHistory;
        volatile PhotoJpegScale.Mode jpegScale;
        volatile bool hugeRegions,ordinaryRegions,trimBooks;
        bool extraGpu;
        public void PhotoExperiments(Settings settings) {
            lock(gate) {
                jpegScale=!settings.JpegScaledDecode?PhotoJpegScale.Mode.Off:
                    settings.JpegScaleLimited?PhotoJpegScale.Mode.Quarter:PhotoJpegScale.Mode.Any;
                compareOriginal=settings.PreparePhotoOriginal;
                hugeRegions=settings.HugePhotoRegions;
                ordinaryRegions=settings.PhotoRegionFirst;
                trimBooks=settings.ComicAutoTrim;
                extraGpu=settings.GpuExtraParallel&&!settings.DisableBackgroundPreload;
                compareGrid=settings.GridComparisonPreload;
                allowHistory=settings.JpegHistory && !settings.DisableBackgroundPreload;
                if(!compareOriginal)idleOriginal=null;
                if(!compareGrid) {gridComparison.Reset();gridComparisonPath=null;}
                if(!allowHistory)cache.DropHistory();
            }
        }
        public void SetResources(int mode,int state,long budget) {
            CancellationTokenSource cancelPdf=null;
            lock(gate) {
                if(resourceMode!=mode)ResetDecode();
                if((state!=2||resourceMode!=mode)&&cells!=null)cells.Interrupt(Seconds,false);
                if(state!=2&&lane!=null)lane.Interrupt(Seconds,false);
                resourceMode=mode;activity=state;desiredBudget=budget;
                if(mode==ResourcePolicy.Economy || state==0)cache.DropHistory();
                if(monitorMemory)HeicFastDecoder.SampleScratch(state==0||pressureLevel!=0,Stopwatch.GetTimestamp(),ResourcePolicy.HistorySeconds(mode,state==2));
                if(state!=2) {ResetPhotoPace();idleOriginal=null;}
                if(state!=2||mode==ResourcePolicy.Economy)gridComparison.Reset();
                if(state==0 && singleGpu!=null)singleGpu.Trim();
                if(state==0)GpuJpeg.TrimIdle();
                ApplyReadingBudget(Math.Min(readingBudget,budget));
                if(state==0) {ClearPlan();cache.ProtectWorkingSet(workingKeys);}
                if(state!=2)cancelPdf=AbandonPdfPreload(keepForeground:true);
                Monitor.PulseAll(gate);
            }
            SafeCancel(cancelPdf);
        }
        // All cache admissions use actual resident bytes. Overlay insertion checks
        // the most recent allowance under its own lock, even after a slow decode.
        void ApplyReadingBudget(long bytes) {
            Interlocked.Exchange(ref readingBudget,Math.Min(localPixelLimit,bytes));
            long main=Math.Max(1,readingBudget-qualityHeld-auxiliaryHeld-rowsHeld);
            if(main!=cache.Budget)cache.SetBudget(main);
            UpdateOverlayRoom(cache.Bytes);
        }
        PdfTextSearch searchDocument;
        Dictionary<int,string> searchPages;
        long searchBytes;
        public void SetSearchDocument(PdfTextSearch document) {
            lock(gate) {
                searchDocument=document;searchPages=null;searchBytes=0;
                UpdateOverlayRoom(cache.Bytes);
            }
        }
        public bool TryGetSearchText(PdfTextSearch document,int page,out string text) {
            lock(gate) {
                text=null;
                return document==searchDocument&&searchPages!=null&&searchPages.TryGetValue(page,out text);
            }
        }
        public void RememberSearchText(PdfTextSearch document,int page,string text) {
            lock(gate) {
                if(document!=searchDocument||pressureLevel!=0)return;
                long bytes=64L+2L*text.Length;
                long room=readingBudget-qualityHeld-auxiliaryHeld-rowsHeld-cache.Bytes-searchBytes;
                if(managesOverlays)room-=PdfSource.OverlayFootprint;
                if(bytes>room)return;
                if(searchPages==null)searchPages=new Dictionary<int,string>();
                if(searchPages.ContainsKey(page))return;
                searchPages.Add(page,text);searchBytes+=bytes;
                UpdateOverlayRoom(cache.Bytes);
            }
        }
        void UpdateOverlayRoom(long mainBytes) {
            long room=Math.Max(0,readingBudget-qualityHeld-auxiliaryHeld-rowsHeld-mainBytes);
            if(searchBytes>room||pressureLevel!=0) {searchPages=null;searchBytes=0;}
            if(managesOverlays)PdfSource.SetOverlayAllowance(room-searchBytes);
        }
        public void SampleResources() {
            UnderPressure();
            lock(gate)PrepareIdleOriginal(Stopwatch.GetTimestamp());
        }
        // Use the existing resource tick, not a new timer. Wait for an entire
        // quiet sample interval AND for all useful fit work to drain. Publish
        // once per navigated photo using normal promotion and cancellation.
        void PrepareIdleOriginal(long now) {
            string path=idleOriginal;
            if(path==null || stopped || activity!=2 || resourceMode!=ResourcePolicy.Performance ||
               maxNeighbors==0 || pressureLevel!=0 || pacing.Limit<2 || beforeFirstDraw ||
               version!=preloadVersion || epoch!=preloadEpoch || photoPath!=path ||
               single==null || singleFit==null || preloadEdge!=singleFit.Edge || HasPreloads ||
               backgroundBusy+foregroundBusy+visibleBusy!=0 || pending!=null || visibleJobs.Count!=0 ||
               now-lastPlanTime<2L*Stopwatch.Frequency)return;
            long cost=cache.OriginalCost(path,preloadEdge,compareOriginal && resourceMode==ResourcePolicy.Performance);
            if(cost<=0 || cache.Contains(cache.PreviewKey(path,0))) {idleOriginal=null;return;}
            if(cost>cache.Budget-cache.Bytes || 2*cost>systemSpare)return;
            idleOriginal=null;
            planRevision++;
            single.Advance(new DisplayPlan(epoch,planRevision,new[]{
                new DisplayDemand(planRevision,new DisplayKey(path,epoch,preloadEdge),DisplayPriority.VisibleBase),
                new DisplayDemand(planRevision,new DisplayKey(path,epoch,0),DisplayPriority.Ahead)}));
            singleQueued=true;remaining=1;planTime=now;
            Monitor.PulseAll(gate);
        }
        public void ConfigureNeighbors(int neighbors,int jumpTargets) {
            lock(gate) {
                maxNeighbors=Math.Max(0,Math.Min(1024,neighbors))+Math.Max(0,Math.Min(252,jumpTargets));
                if(maxNeighbors==0)cache.DropHistory();
            }
        }
        public void Configure(long budget,int neighbors,int jumpTargets=0) {
            ConfigureNeighbors(neighbors,jumpTargets);
            lock(gate) {
                localPixelLimit=budget;
                ApplyReadingBudget(Math.Min(desiredBudget,budget));
            }
        }
        public int RequestGeneration {get {lock(gate) return version;}}
        public bool HasVisibleWork {get {lock(gate) return pending!=null||foregroundBusy>0||visibleBusy>0||visibleJobs.Count>0;}}
        internal bool AllowEngineComparison {
            get {lock(gate)return !stopped && activity==2 && pressureLevel==0 && pacing.Limit==4 &&
                pending==null && foregroundBusy==0 && visibleBusy==0 && visibleJobs.Count==0 &&
                !visiblePdfQualityPending && resourceMode!=ResourcePolicy.Economy;}
        }
        public Action OnVisibleReady;
        public Action OnPdfPreloadReady;
        // Set only by the isolated benchmark. The callback buffers primitive events;
        // it must never wait on the UI or write files while the loader gate is held.
        internal Action<long,string,string,long,long,long,long,long> ReadingTrace {get;set;}
        long nextTraceId;
        public long NewTraceId() {return Interlocked.Increment(ref nextTraceId);}
        public void TraceReading(string kind,string path,long id,long a=0,long b=0,long c=0,long d=0) {
            var sink=ReadingTrace;
            if(sink!=null)sink(Stopwatch.GetTimestamp(),kind,path,id,a,b,c,d);
        }
        public long CacheBytes { get { return cache.Bytes; } }
        public long GridDetailBudget {get {return Math.Max(0,cache.Budget-cache.VisibleBytes);}}
        public long CacheBudget { get { return cache.Budget; } }
        public int CacheCount { get { return cache.Count; } }
        public int PendingPreloads { get { lock(gate) return remaining+active.Count; } }
        public bool MemoryPressure { get { lock(gate) return pressure; } }
        public bool CriticalMemoryPressure {get {lock(gate)return pressureLevel>=2;}}
        public bool CapacityReached { get { lock(gate) return capacityReached; } }
        public string PreloadStatus { get { lock(gate) {
            return I18n.F("附近 {0}/{1}",nearKeys.Count(k=>cache.Contains(k)),nearKeys.Length)+" · "+
                I18n.T(activity==0?"最小化／預載暫停":pressureLevel==2?"記憶體臨界暫停":pressureLevel==1?"記憶體偏高／減少預載":HasPreloads || active.Count>0?"預載中":capacityReached?"附近預載容量限制":"預載完成")+
                (preloadErrors>0?" · "+I18n.F("失敗 {0}",preloadErrors):"");
        } } }
        public string MemoryDetail { get { lock(gate) return memoryDetail; } }
        public string LastPreloadError { get { lock(gate) return lastPreloadError; } }
        void ClearPlan() { SingleNext=null; FinishQueue(); }
        // Running out of decode tickets does not cancel presentation. In
        // particular the entire window may already be in the texture cache.
        void FinishQueue() { if(preloads!=null) preloads.Dispose(); preloads=null; singleQueued=false;focusRetry=false;remaining=0;pdfPreloadPaths.Clear(); }
        // Caller holds gate. Keep the marker until the worker releases its active key.
        CancellationTokenSource AbandonPdfPreload(bool keepForeground=false) {
            var work=activePdfPreload;
            if(work==null||work.Abandoned||(keepForeground&&(work.Foreground!=null||work.Visible)))return null;
            work.Abandoned=true;work.Foreground=null;
            return work.Cancellation;
        }
        void ClearVisibleJobs() {visibleJobs.Clear();gridDetailAttempts.Clear();}

        public void PreferGridFocus(string path,int edge) {
            lock(gate) {
                if(stopped||activity!=2||pressureLevel!=0||resourceMode==1||preloadVersion!=version||preloadEpoch!=epoch)return;
                if(gridSinglePath==null || edge!=gridSingleEdge ||
                   !workingKeys.Contains(Key(path,preloadEdge,epoch),PicturePath.Comparer))return;
                gridSinglePath=path;
                cache.FocusGrid(Key(path,edge,epoch));
                // Keep the scheduler ticket for promotion on Z. If the cursor
                // already passed this cell, retry only the latest focus.
                focusRetry=false;
                if(PreviewReady(path,edge))return;
                if(singleQueued && single!=null && single.PreferAhead(new DisplayKey(path,epoch,edge)))return;
                if(!HasPreloads)preloadRank=0;
                focusRetry=true;
                Monitor.PulseAll(gate);
            }
        }

        public void QueueGridDetails(IEnumerable<KeyValuePair<string,int>> requests) {
            lock(gate) {
                if(stopped||pressureLevel>0||activity==0)return;
                foreach(var item in requests) {
                    if(!gridDetailAttempts.Add(Key(item.Key,item.Value,epoch)))continue;
                    cache.PrioritizeGridDetail(Key(item.Key,item.Value,epoch));
                    visibleJobs.Enqueue(new LoadRequest {Path=item.Key,Edge=item.Value,Epoch=epoch,
                        Version=version,GridDetail=true});
                }
                Monitor.PulseAll(gate);
            }
        }

        public void CancelGridDetails() {
            lock(gate) {
                if(gridDetailAttempts.Count==0)return;
                gridDetailAttempts.Clear();
                int count=visibleJobs.Count;
                for(int i=0;i<count;i++) {
                    var job=visibleJobs.Dequeue();
                    if(!job.GridDetail)visibleJobs.Enqueue(job);
                }
                Monitor.PulseAll(gate);
            }
        }

        public void Presented(LoadRequest job,Picture picture) { cache.Presented(job.Path,job.Edge,picture); }
        int overviewRows;
        long stripBasePixelLimit,stripDetailBytes,stripBaseRoom;
        HashSet<string> stripHistory;
        public bool NeedsStripCompaction {
            get {lock(gate)return stripBasePixelLimit>0&&Math.Max(cache.VisibleBytes,mainNeeded)>stripBaseRoom;}
        }
        public long StripCompactPixels(Picture pic) {
            lock(gate) {
                if(stopped||stripBasePixelLimit==0||Math.Max(cache.VisibleBytes,mainNeeded)<=stripBaseRoom ||
                    pic==null||pic.Bitmap==null||!pic.IsPdf||pic.PreparedColors!=null||
                    (!pic.PdfDirectOriginal&&pic.PdfReadingPlan==null))return 0;
                long current=(long)pic.PixelWidth*pic.PixelHeight;
                long target=stripBasePixelLimit;
                if(pic.PdfReadingPlan!=null) {
                    long minimum=(long)PdfSource.MinPageRenderWidth*PdfSource.MinPageRenderWidth*pic.Height/pic.Width;
                    target=Math.Min(target,Math.Max(minimum,target-pic.PdfReadingPlan.BaseGlyphBytes/4));
                }
                return current>target?target:0;
            }
        }
        public bool PublishCompactBase(string path,int edge,Picture old,Picture next,long target) {
            lock(gate) {
                if(next==null||next.Bytes>=old.Bytes||StripCompactPixels(old)!=target||
                    !workingKeys.Contains(Key(path,edge,epoch),PicturePath.Comparer))return false;
                string key=cache.PreviewKey(path,edge);
                if(key.StartsWith("0|",StringComparison.Ordinal))return false;
                if(!cache.CompactVisible(key,old,next)) {
                    if(DisplayFrame(path,edge)!=old)return false;
                    var frames=new Dictionary<string,KeyValuePair<int,Picture>>(displayOnly,PicturePath.Comparer);
                    frames[path]=new KeyValuePair<int,Picture>(edge,next);displayOnly=frames;
                }
                mainNeeded=Math.Max(0,mainNeeded-(old.Bytes-next.Bytes));
                if(ReadingTrace!=null)TraceReading("compact",path,0,old.Bytes,next.Bytes,mainNeeded,QualityCeiling);
                return true;
            }
        }
        // The first request owns its foreground ticket until navigation. A late
        // catalog can add a fit neighbor without replacing that request or CTS.
        // A catalog update advances the ring even when navigation stays put.
        long planRevision;
        LoadRequest openingPhoto;
        volatile string coldNext;
        volatile int startupEpoch=-1;
        volatile bool preparingJpeg;
        bool beforeFirstDraw;
        int photoStage;
        // Tests can pin A/B/C through reflection. No user setting or environment override.
        internal enum StartPolicy { Auto, Draw, Pixels, Read }
        internal StartPolicy FirstPolicy=StartPolicy.Auto;

        void PhotoMilestone(LoadRequest job,int stage) {
            lock(gate) {
                if(openingPhoto!=job || job.Version!=version || job.Epoch!=epoch)return;
                photoStage=stage;
                if(beforeFirstDraw)Monitor.PulseAll(gate);
            }
        }
        // With four logical processors even waiting for WIC pixels before
        // overlapping slowed first paint. This gate ends at the first draw.
        bool AllowOpeningOverlap {
            get {return FirstPolicy!=StartPolicy.Draw && availableCpus>=(FirstPolicy==StartPolicy.Auto?6:2)
                && pressureLevel==0 && activity==2 && resourceMode!=1 && pacing.Limit==4;}
        }
        bool CanStartAhead() {
            if(openingPhoto==null||photoStage==0||pending!=null||foregroundBusy>1||visibleBusy!=0||
               backgroundBusy!=0||!AllowOpeningOverlap||
               (FirstPolicy==StartPolicy.Pixels && photoStage<2))return false;
            // Account for both fit results and staging. The system sample is
            // obtained by UnderPressure outside gate, before actual admission.
            long cost=FitCost();
            return cost>0 && 2*cost<=cache.Budget-cache.Bytes-outputReserved-searchBytes &&
                4*cost<=systemSpare-Interlocked.Read(ref activeEstimate);
        }
        bool BlockPreload() {
            if(beforeFirstDraw)return !CanStartAhead();
            if(visibleBusy>0)return true;
            if(pending==null&&foregroundBusy==0)return false;
            // A foreground waiter joining a promoted decode consumes no
            // decoder. Keep feeding the other lanes within the same budget.
            var owner=awaitedFit;
            return owner==null||owner.Subscriber==null||!Current(owner.Subscriber)||
                (pending!=null&&pending!=owner.Subscriber)||foregroundBusy+(pending!=null?1:0)>1;
        }
        // Only called immediately after Reset for the single startup path.
        // No catalog yet. Defer building the ring until it has a successor.
        public LoadRequest RequestOpening(OpeningRaster raster,int at,int screenRows,bool preload) {
            lock(gate) {
                singleFit=raster.Fit;
                startupEpoch=epoch;
                overviewRows=screenRows>0?screenRows:singleFit.Height;
                var job=new LoadRequest {Path=raster.Path,Edge=singleFit.Edge,Fit=singleFit,
                    Epoch=epoch,Version=++version,OverviewRows=overviewRows,Opening=raster,Startup=true,
                    SkipOriginalPrediction=!preload};
                lastPlanTime=Stopwatch.GetTimestamp();
                ObservePhoto(job,at);
                cache.ChangeFit(singleFit);
                workingKeys=new[]{Key(job)};
                cache.Protect(workingKeys,workingKeys);
                cache.RankReadingWindow(workingKeys,nearKeys);
                preloadVersion=version;preloadEpoch=epoch;preloadEdge=job.Edge;
                pending=job;
                openingPhoto=job;
                photoStage=0;
                Monitor.PulseAll(gate);
                return job;
            }
        }
        public void OfferNext(int ticket,string path,string next,PhotoFit fit,int at,bool allowEarly) {
            lock(gate) {
                var first=openingPhoto;
                if(first==null||stopped||ticket!=version||first.Version!=ticket||first.Epoch!=epoch||
                   first.Path!=path||next==null||next==path||singleFit==null||!singleFit.Matches(fit))return;
                // Remember the successor even when preloading is disabled.
                // This does not dispatch a read until the user navigates.
                if(first.Startup && Decoder.UseGpu && !GpuJpeg.IsReady &&
                   OpeningRaster.Jpeg(Path.GetExtension(next).ToLowerInvariant()))coldNext=next;
                if(!allowEarly||!AllowOpeningOverlap||beforeFirstDraw||!CatalogRaster(next,true)||pacing.PhotoLead(maxNeighbors)<1)return;
                var nextRoute=DecodeRoute(next);
                if(nextRoute!=Route.CpuJpeg && !(first.Startup && nextRoute==Route.GpuJpeg && !GpuJpeg.IsReady))return;
                if(photoPath==path)photoIndex=at;
                // Only the actual successor. Do not promote originals, jumps
                // or additional neighbors until the first WPF draw completes.
                planRevision++;
                if(single==null)single=new DisplayScheduler(new DisplayRing(epoch));
                single.Advance(new DisplayPlan(epoch,planRevision,new[]{
                    new DisplayDemand(planRevision,new DisplayKey(path,epoch,first.Edge),DisplayPriority.VisibleBase),
                    new DisplayDemand(planRevision,new DisplayKey(next,epoch,preloadEdge),DisplayPriority.UpcomingBase)}));
                planTime=Stopwatch.GetTimestamp();
                beforeFirstDraw=singleQueued=true;remaining=1;preloadRank=0;
                Monitor.PulseAll(gate);
            }
        }
        public void WithdrawNext(int ticket) {
            List<CancellationTokenSource> retired;
            lock(gate) {
                if(ticket!=version||!beforeFirstDraw||stopped)return;
                beforeFirstDraw=false;
                planRevision++;
                retired=PlanSingle(openingPhoto,new string[0],preloadEdge);
                ClearPlan();
                openingPhoto=null;
            }
            CancelRetired(retired);
        }
        public bool Supplement(int ticket,string path,PhotoFit fit,int at,IEnumerable<string> neighbors) {
            List<CancellationTokenSource> retired;
            lock(gate) {
                var first=openingPhoto;
                if(first==null||stopped||ticket!=version||first.Version!=ticket||first.Epoch!=epoch||
                   first.Path!=path||singleFit==null||!singleFit.Matches(fit))return false;
                int limit=pacing.PhotoLead(ResourcePolicy.NeighborLimit(resourceMode,activity,pressureLevel,maxNeighbors));
                var window=neighbors.Take(limit).ToArray();
                if(!window.All(p=>CatalogRaster(p)))return false;
                if(photoPath==path)photoIndex=at;
                beforeFirstDraw=false;openingPhoto=null;
                ClearPlan();capacityReached=false;lastPlanTime=Stopwatch.GetTimestamp();
                retired=PublishWindow(first,window,fit.Edge,null,0,false,true,new string[0],0,default(PdfStripDemand));
            }
            CancelRetired(retired);
            return true;
        }
        public LoadRequest Request(string path,int edge,IEnumerable<string> neighbors,int previewEdge,out Picture ready,int total=-1,IEnumerable<string> visible=null,int singleEdge=0,IEnumerable<string> pdfReadingAhead=null,bool rankReadingWindow=false,bool reserveStripBases=false,PhotoFit fit=null,int screenRows=0,PdfStripDemand stripDemand=default(PdfStripDemand),int readingIndex=-1,bool skipOriginalPrediction=false,string[] returnCells=null) {
            CancellationTokenSource oldFg=null,oldPreload=null,cancelPdf=null;
            List<CancellationTokenSource> retired;
            LoadRequest job;
            lock(gate) {
                // Long rasters keep a viewport-sized overview, not a whole monitor of rows.
                foreach(string failed in retryableErrors)previewErrors.Remove(failed);
                retryableErrors.Clear();
                overviewRows=screenRows>0?screenRows:fit!=null && rankReadingWindow?fit.Height:0;
                job=new LoadRequest { Path=path,Edge=edge,Epoch=epoch,Version=++version,OverviewRows=overviewRows };
                job.SkipOriginalPrediction=skipOriginalPrediction;
                long interval=job.Queued-lastPlanTime;
                lastPlanTime=Stopwatch.GetTimestamp();
                bool hadFit=singleFit!=null;
                singleFit=rankReadingWindow && visible==null && !reserveStripBases?fit:null;
                AttachPhotoFit(job);
                // WIC cannot interrupt a native decode. Under continuous input
                // leave the last helper available for the final target. Use
                // the measured key interval, never delay the foreground worker.
                if(job.Fit!=null && edge>0 && hadFit && activity==2 && readingIndex>=0 && photoIndex>=0 &&
                   photoPath!=null && !PicturePath.Comparer.Equals(photoPath,path) &&
                   photoForecast.Active && !photoForecast.Comparing && photoForecast.Direction!=0 &&
                   readingIndex-photoIndex==photoForecast.Direction && foregroundBusy>0 &&
                   visibleBusy>=visibleWorkers-1 && DecodeRoute(path)==Route.CpuJpeg)
                    job.ReserveUntil=LastHelperDeadline(job.Queued,interval);
                ObservePhoto(job,job.Fit!=null || (edge==0 && CatalogRaster(path,true))?readingIndex:-1);
                if(cache.ChangeFit(singleFit)) {
                    ResetDecode();
                    // The nominal preview edge represents a different physical
                    // viewport now. Retire old tickets before reusing its keys.
                    // Entering fit from a grid can keep its standard preview
                    // at the same edge, just like one already in the LRU.
                    if(hadFit&&single!=null) {single.Close();single=null;}
                    displayOnly=null;
                }
                oldFg=ReplaceCts(ref foregroundCts);
                oldPreload=ReplaceCts(ref preloadCts);
                ready=GetPreview(path,edge); pending=ready==null?job:null;
                ClearPlan(); mainNeeded=0;capacityReached=false;ClearVisibleJobs();
                string[] visibleList=visible!=null?visible.ToArray():null;
                PlanCells(job,singleEdge!=0&&!reserveStripBases&&edge==previewEdge?visibleList:null,previewEdge,readingIndex);
                if(singleEdge==GridVisibleOnly)singleEdge=0;
                if(visibleList!=null) foreach(var item in visibleList) if(!PicturePath.Comparer.Equals(item,path)) visibleJobs.Enqueue(new LoadRequest {Path=item,Edge=previewEdge,Epoch=epoch,Version=version,Urgent=true,OverviewRows=overviewRows,GridPreview=job.GridPreview});
                int neighborLimit=ResourcePolicy.NeighborLimit(resourceMode,activity,pressureLevel,maxNeighbors);
                bool grid=visibleList!=null && singleEdge>0 && !reserveStripBases && edge==previewEdge &&
                    !PdfSource.IsEntry(path) && !visibleList.Any(PdfSource.IsEntry);
                gridComparisonPath=null;
                if(compareGrid && grid && activity==2 && pressureLevel==0 && resourceMode!=ResourcePolicy.Economy &&
                   !skipOriginalPrediction && singleEdge>previewEdge) {
                    // For eligible grids readingIndex identifies the first cell.
                    int slot=gridComparison.Predict(readingIndex,visibleList.Length,Seconds);
                    if(slot>=0)gridComparisonPath=visibleList[slot];
                } else if(visibleList!=null || !rankReadingWindow)gridComparison.Reset();
                if(grid) {
                    // A 36-cell page used to consume all 4..12 throttled slots with
                    // cells already in visibleJobs. Pace distance in pages for grids.
                    var cells=new HashSet<string>(visibleList,PicturePath.Comparer);
                    neighbors=neighbors.Where(p=>!cells.Contains(p));
                    if(pacing.Limit<4)neighborLimit=Math.Min(neighborLimit,cells.Count*pacing.Limit);
                } else neighborLimit=pacing.PhotoLead(neighborLimit);
                string[] pdfWindow=new string[0];
                if(pdfReadingAhead!=null&&PdfSource.IsEntry(path)) {
                    pdfReadingAhead=pdfReadingAhead.ToArray();
                    var allowed=new HashSet<string>(pdfReadingAhead,PicturePath.Comparer);
                    neighbors=neighbors.Where(p=>!PdfSource.IsEntry(p)||allowed.Contains(p));
                }
                bool preparePdfReading=PdfTextConversionFor(path)!=null||PdfFontFor(path)!=null||
                    (pdfReadingAhead!=null&&PdfSource.PreferDirectReading(path,reserveStripBases&&stripDemand.ReusePreload));
                if(preparePdfReading) {
                    // Ordinary picture neighbors and the PDF reading window have separate limits.
                    neighbors=neighbors.Where(p=>!IsPdfDocumentPreview(p));
                    if(pdfReadingAhead!=null&&pressureLevel==0&&activity==2) {
                        long estimate=ready!=null?ready.Bytes:lastPdfFrameBytes;
                        if(estimate<=0&&pdfPreviewViewport.Width>0) {
                            int height=pdfPreviewViewport.Height>0?pdfPreviewViewport.Height:pdfPreviewViewport.Width*2;
                            estimate=4L*Math.Min(PdfSource.MaxReadingRasterPixels,(long)pdfPreviewViewport.Width*height);
                        }
                        if(estimate<=0)estimate=16L<<20;
                        int count=ResourcePolicy.PdfPreloadCount(readingBudget,estimate,pdfReadingAhead.Count());
                        count=pacing.PdfLead(count);
                        pdfPreloadBytes=0;
                        pdfWindow=pdfReadingAhead.Where(p=>IsPdfDocumentPreview(p)&&
                            !PicturePath.Comparer.Equals(p,path)&&
                            (visibleList==null||!visibleList.Contains(p,PicturePath.Comparer)))
                            .Distinct(PicturePath.Comparer).Take(count).ToArray();
                        pdfPreloadPaths.UnionWith(pdfWindow);
                        // Retain the bases needed to composite this viewport and its first predicted page.
                        // Without the next base even an already rendered band cannot be presented.
                        if(!reserveStripBases)
                            ReservePdfBases(path,visibleList,pdfWindow.Take(1),previewEdge,estimate);
                    }
                }
                stripBasePixelLimit=stripDetailBytes=stripBaseRoom=0;
                long stripScreenBytes=stripDemand.ScreenBytes,stripSeamBytes=stripDemand.SeamBytes;
                if(reserveStripBases) {
                    long estimate=Math.Max(ready!=null?ready.Bytes:0,lastPdfFrameBytes);
                    // Plan visible detail first, then the next and previous screen.
                    if(stripScreenBytes>0 && stripScreenBytes<readingBudget) {
                        int count=1+(visibleList==null?0:visibleList.Length);
                        long room=readingBudget-stripScreenBytes;
                        // Never reduce the page to a few pixels just to speculate.
                        long minimum=4L*count*PdfSource.MinPageRenderWidth*PdfSource.MinPageRenderWidth;
                        if(room-stripScreenBytes>=minimum && pressureLevel==0 && stripDemand.Predict) {
                            room-=stripScreenBytes;
                            // Allow a reverse step as well when all three screen
                            // footprints and their overview pages can coexist.
                            if(room-stripScreenBytes>=minimum)room-=stripScreenBytes;
                            if(room-stripSeamBytes>=minimum)room-=stripSeamBytes;
                        }
                        long pixels=room/(4L*count);
                        if(room>=minimum) {
                            stripBaseRoom=room;
                            stripDetailBytes=stripScreenBytes;
                            stripBasePixelLimit=pixels;
                            estimate=Math.Min(estimate>0?estimate:16L<<20,4*pixels);
                        }
                    }
                    ReservePdfBases(path,visibleList,Enumerable.Empty<string>(),previewEdge,estimate>0?estimate:16L<<20);
                }
                var warm=activePdfPreload;
                bool canReuse=warm!=null&&!warm.Abandoned&&warm.Job.Epoch==job.Epoch;
                if(canReuse&&ready==null&&warm.Job.Edge==job.Edge&&PicturePath.Comparer.Equals(warm.Job.Path,job.Path)) {
                    warm.Foreground=job;
                    warm.Job.Version=job.Version;
                } else if(canReuse&&warm.Job.Edge==previewEdge&&((visibleList!=null&&visibleList.Contains(warm.Job.Path,PicturePath.Comparer))||pdfPreloadPaths.Contains(warm.Job.Path))) {
                    // Replanning an already displayed page should not interrupt the same upcoming page.
                    warm.Foreground=null;
                    warm.Visible=visibleList!=null&&visibleList.Contains(warm.Job.Path,PicturePath.Comparer);
                    warm.Job.Version=job.Version;
                } else cancelPdf=AbandonPdfPreload();
                string[] window=pdfWindow.Concat(neighbors.Take(neighborLimit)).ToArray();
                beforeFirstDraw=false;photoStage=0;openingPhoto=null;
                retired=PublishWindow(job,window,previewEdge,visibleList,singleEdge,reserveStripBases,rankReadingWindow,
                    pdfWindow,screenRows,stripDemand,preparePdfReading,returnCells);
                if(ready==null && readingIndex>=0 && window.Length==0 && singleFit!=null && singleQueued && monitorMemory &&
                   route==Route.CpuJpeg && edge==previewEdge && edge>640 && !skipOriginalPrediction)openingPhoto=job;
            }
            CancelRetired(retired);
            SafeCancel(oldFg);
            SafeCancel(oldPreload);
            SafeCancel(cancelPdf);
            return job;
        }
        List<CancellationTokenSource> PublishWindow(LoadRequest job,string[] window,int previewEdge,string[] visibleList,
            int singleEdge,bool reserveStripBases,bool rankReadingWindow,
            string[] pdfWindow,int screenRows,PdfStripDemand stripDemand,bool preparePdfReading=false,string[] returnCells=null) {
            string path=job.Path;
            int edge=job.Edge;
            var protect=new List<string> { Key(job),Key(path,previewEdge,epoch) };
            if(visibleList!=null) foreach(string item in visibleList) protect.Add(Key(item,previewEdge,epoch));
            bool gridHistory=visibleList!=null && visibleList.Length>0 && singleEdge>0 && edge==previewEdge && !PdfSource.IsEntry(path) &&
                !reserveStripBases && pdfWindow.Length==0 && !visibleList.Any(PdfSource.IsEntry) && !window.Any(PdfSource.IsEntry);
            int baseCount=protect.Count;
            var plan=new List<KeyValuePair<string,int>>(window.Length+(visibleList!=null?visibleList.Length:0));
            gridSinglePath=null;gridSingleEdge=0;
            if(singleEdge>previewEdge && visibleList!=null && resourceMode!=1 && pressureLevel==0 && activity>0) {
                gridSinglePath=path;gridSingleEdge=singleEdge;
                int singleCap=visibleList.Length;
                int added=0;
                if(!String.IsNullOrEmpty(path) && added<singleCap && !(preparePdfReading&&IsPdfDocumentPreview(path))) {
                    plan.Add(new KeyValuePair<string,int>(path,singleEdge));
                    protect.Add(Key(path,singleEdge,epoch));
                    added++;
                }
                foreach(string item in visibleList) {
                    if(added>=singleCap) break;
                    if(PicturePath.Comparer.Equals(item,path)||(preparePdfReading&&IsPdfDocumentPreview(item))) continue;
                    plan.Add(new KeyValuePair<string,int>(item,singleEdge));
                    protect.Add(Key(item,singleEdge,epoch));
                    added++;
                }
            }
            workingKeys=gridHistory?protect.Take(baseCount).ToArray():protect.ToArray();
            if(displayOnly!=null) {
                // An edge change can leave the old visible raster as the only drawable
                // copy until the new edge is ready. Never carry it to a different path.
                var keep=displayOnly.Where(p=>workingKeys.Contains(Key(p.Key,p.Value.Key,epoch),PicturePath.Comparer)||
                    ((reserveStripBases||screenRows>0)&&(PicturePath.Comparer.Equals(path,p.Key)||
                     (visibleList!=null&&visibleList.Contains(p.Key,PicturePath.Comparer)))))
                    .ToDictionary(p=>p.Key,p=>p.Value,PicturePath.Comparer);
                displayOnly=keep.Count==0?null:keep;
            }
            foreach(string neighbor in window.Take(pressureLevel>0?2:window.Length)) protect.Add(Key(neighbor,previewEdge,epoch));
            protect.AddRange(protect.Select(k=> { int split=k.IndexOf('|');return cache.PreviewKey(k.Substring(split+1),Int32.Parse(k.Substring(0,split))); }).ToArray());
            var visibleKeys=workingKeys.Select(k=>{int split=k.IndexOf('|');return cache.PreviewKey(k.Substring(split+1),Int32.Parse(k.Substring(0,split)));});
            cache.Protect(protect,workingKeys.Concat(visibleKeys),reserveStripBases || (screenRows>0 && rowsHeld>0));
            stripHistory=stripDemand.History==null?null:new HashSet<string>(
                stripDemand.History.Select(p=>cache.PreviewKey(p,previewEdge)),PicturePath.Comparer);
            nearKeys=window.Select(p=>cache.PreviewKey(p,previewEdge)).ToArray();
            if(gridHistory) {
                int cells=visibleList.Length;
                cache.RankGridWindow(workingKeys,nearKeys,cells,Key(path,singleEdge,epoch),
                    plan.Select(p=>Key(p.Key,p.Value,epoch)));
                // Keep one turn in either direction ready before speculative single views.
                int adjacent=Math.Min(2*cells,window.Length);
                var small=window.Select(p=>new KeyValuePair<string,int>(p,previewEdge)).ToArray();
                if(plan.Count>0)plan.InsertRange(1,small.Skip(adjacent));
                else plan.AddRange(small.Skip(adjacent));
                plan.InsertRange(0,small.Take(adjacent));
            } else if(rankReadingWindow)cache.RankReadingWindow(workingKeys,nearKeys,returnCells);
            if(pdfWindow.Length>0)plan.InsertRange(0,pdfWindow.Select(p=>new KeyValuePair<string,int>(p,previewEdge)));
            if(!gridHistory)foreach(string neighbor in window.Skip(pdfWindow.Length))plan.Add(new KeyValuePair<string,int>(neighbor,previewEdge));
            planTime=Stopwatch.GetTimestamp();
            preloadVersion=version; preloadEpoch=epoch; preloadEdge=previewEdge; preloadRank=0;
            SingleNext=singleGpu!=null && singleFit!=null && edge==previewEdge && rankReadingWindow &&
                visibleList==null && !reserveStripBases && window.Length>0 ? window[0] : null;
            remaining=plan.Count;gridSpeculationFull=false;
            bool useGrid=visibleList!=null && singleEdge>0 && edge==previewEdge && !reserveStripBases &&
                CatalogRaster(path) && visibleList.All(p=>CatalogRaster(p)) && window.All(p=>CatalogRaster(p));
            bool useSingle=rankReadingWindow && visibleList==null && !reserveStripBases &&
                CatalogRaster(path) && window.All(p=>CatalogRaster(p));
            string[] stripBases=reserveStripBases && visibleList!=null && edge==previewEdge?
                new[]{path}.Concat(visibleList).Where(IsPdfDocumentPreview).ToArray():null;
            PlanDecode((useSingle||useGrid)&&edge>0,path,window);
            planRevision++;
            var retired=PlanSingle(useSingle?job:null,window,previewEdge,stripBases,useGrid?GridPlan(job,visibleList,previewEdge,plan):null);
            if(!useSingle&&!useGrid)preloads=((IEnumerable<KeyValuePair<string,int>>)plan).GetEnumerator();
            Monitor.PulseAll(gate);
            return retired;
        }
        void ReservePdfBases(string path,string[] visible,IEnumerable<string> ahead,int edge,long estimate) {
            foreach(string item in new[]{path}.Concat(visible??new string[0]).Concat(ahead).Distinct(PicturePath.Comparer)) {
                long bytes=cache.SizeOf(cache.PreviewKey(item,edge));
                var retained=bytes==0?DisplayFrame(item,edge):null;
                mainNeeded+=bytes>0?bytes:retained!=null?retained.Bytes:estimate;
            }
        }
        static bool IsPdfDocumentPreview(string path) {
            return String.Equals(Path.GetExtension(path),".png",StringComparison.OrdinalIgnoreCase)&&PdfSource.IsEntry(path);
        }
        public void Reset(bool clearCache=true) {
            if(clearCache)GpuJpeg.TrimIdle();
            CancellationTokenSource oldFg=null,oldPreload=null,cancelPdf=null;
            List<CancellationTokenSource> retired;
            lock(gate) { ++version; ++epoch; gridComparison.Reset(); ResetDecode();coldNext=null;openingPhoto=null;beforeFirstDraw=false;displayOnly=null;oldFg=ReplaceCts(ref foregroundCts); oldPreload=ReplaceCts(ref preloadCts);cancelPdf=AbandonPdfPreload(); pending=null; ClearVisibleJobs(); ClearPlan(); retired=PlanSingle(null,null,0); if(clearCache) {cache.Clear();stamps.Clear();} else cache.DropHistory(); nearKeys=new string[0]; preloadErrors=0; previewErrors.Clear(); lastPreloadError=""; pressure=false; Monitor.PulseAll(gate); }
            if(!clearCache)cache.DropRaw();
            CancelRetired(retired);
            SafeCancel(oldFg);
            SafeCancel(oldPreload);
            SafeCancel(cancelPdf);
        }
        public void Cancel() {
            CancellationTokenSource oldFg=null,oldPreload=null,cancelPdf=null;
            List<CancellationTokenSource> retired;
            lock(gate) { ++version; gridComparison.Reset(); openingPhoto=null;beforeFirstDraw=false;oldFg=ReplaceCts(ref foregroundCts); oldPreload=ReplaceCts(ref preloadCts);cancelPdf=AbandonPdfPreload(); pending=null; ClearVisibleJobs(); ClearPlan(); retired=PlanSingle(null,null,0); Monitor.PulseAll(gate); }
            CancelRetired(retired);
            SafeCancel(oldFg);
            SafeCancel(oldPreload);
            SafeCancel(cancelPdf);
        }
        bool Current(LoadRequest job) { lock(gate) return !stopped && job.Version==version && job.Epoch==epoch; }
        sealed class PdfBaseTiming {
            public string Document;
            public long When;
            public double Seconds;
        }
        volatile PdfBaseTiming recentPdfBase;
        public double PdfBaseSeconds(string path) {
            string doc,entry;
            if(!PdfSource.Split(path,out doc,out entry))return 0;
            var sample=recentPdfBase;
            double observed=sample!=null&&String.Equals(sample.Document,doc,StringComparison.OrdinalIgnoreCase)?
                sample.Seconds*Math.Exp(-(Stopwatch.GetTimestamp()-sample.When)/(16.0*Stopwatch.Frequency)):0;
            return Math.Max(observed,PdfFontFor(path)!=null||PdfTextConversionFor(path)!=null?0.65:0);
        }
        Picture ReadTracked(LoadRequest job) {
            if(ReadingTrace!=null&&PdfSource.IsEntry(job.Path)) {
                job.TraceId=NewTraceId();
                TraceReading("base-start",job.Path,job.TraceId,job.Queued,job.Edge,job.Version,job.Epoch);
            }
            long started=Stopwatch.GetTimestamp();
            var before=FileStamp.ForPicture(job.Path);Picture picture;
            if(job.GridPreview&&needCellSample)lock(gate) {
                if(needCellSample&&cells!=null&&job.Version==version) {
                    if(before!=null)cellMemory.SeedFromFileBytes(before.Length);
                    needCellSample=false;
                    Monitor.PulseAll(gate);
                }
            }
            try {
                var prior=PhotoFit.Current;
                int oldRows=PhotoFit.OverviewRows;
                var priorScale=PhotoJpegScale.Current;
                var priorOwner=HeicFastDecoder.Owner;
                int priorCpus=HeicFastDecoder.WorkerCeiling,priorMode=HeicFastDecoder.ResourceMode;
                bool priorYield=HeicFastDecoder.YieldHardware;
                bool priorGrid=GpuJpeg.GridPreview;
                var priorInput=FileBytes.ObserveLargeInput;
                try {
                    HeicFastDecoder.Owner=job;
                    job.EngineLoader=this;
                    HeicFastDecoder.WorkerCeiling=availableCpus;
                    HeicFastDecoder.ResourceMode=resourceMode;
                    HeicFastDecoder.YieldHardware=pressureLevel!=0||activity!=2||pacing.Limit<4;
                    GpuJpeg.GridPreview=job.GridPreview;
                    if(monitorMemory && !ArchiveSource.IsEntry(job.Path) && !PdfSource.IsEntry(job.Path))
                        FileBytes.ObserveLargeInput=ObservePhotoInput;
                    PhotoFit.Current=job.Fit;
                    PhotoJpegScale.Current=PhotoJpegScale.Mode.Off;
                    if(pressureLevel==0 && !ArchiveSource.IsEntry(job.Path) && !PdfSource.IsEntry(job.Path)) {
                        if(job.Edge==0)PhotoJpegScale.Current=PhotoJpegScale.Mode.Original;
                        else if(job.GridPreview)PhotoJpegScale.Current=PhotoJpegScale.Mode.Cell;
                        else if(job.Fit!=null && job.Edge==job.Fit.Edge)PhotoJpegScale.Current=jpegScale;
                    }
                    PhotoFit.OverviewRows=job.OverviewRows>0 && job.Edge>0 && LongRasterSource.Supports(job.Path)?job.OverviewRows:0;
                    if(singleGpu!=null && job.Fit!=null && job.Edge==job.Fit.Edge && job.Edge>640 &&
                       pressureLevel==0 && activity!=0 && SingleGpuPool.Supports(job.Path))
                        SingleGpuPool.Current=singleGpu;
                    var opening=job.Opening;
                    job.Opening=null;
                    picture=opening!=null && opening.Matches(job.Path,job.Fit,DisplayColors)?
                        opening.Take(before,ArchiveScope.Token):null;
                    if(picture==null && hugeRegions && job.Fit!=null && job.Edge==job.Fit.Edge)
                        picture=LongRasterSource.StreamBmp(job.Path,job.Fit);
                    if(picture!=null)PhotoMilestone(job,2);
                    // During a burst, don't wait for CUDA on the next small
                    // JPEG. Keep originals, large files and other sources on
                    // their usual route. Only a real CPU result can request
                    // session setup after delivery.
                    if(picture==null && !job.Startup && job.Epoch==startupEpoch && job.Fit!=null && job.Edge==job.Fit.Edge &&
                       Decoder.UseGpu && (!GpuJpeg.IsReady||preparingJpeg) && !GpuJpeg.Unavailable &&
                       (job.Path==coldNext || preparingJpeg ||
                        (!job.SkipOriginalPrediction && resourceMode!=ResourcePolicy.Economy && maxNeighbors>0)) &&
                       OpeningRaster.Jpeg(Path.GetExtension(job.Path).ToLowerInvariant()) && CatalogRaster(job.Path,true)) {
                        picture=OpeningRaster.TryRead(job.Path,job.Fit,DisplayColors,cache.Budget);
                        job.PrepareJpegSession=picture!=null && !job.OpeningNeighbor && job.Path!=coldNext;
                    }
                    if(picture==null)picture=DecodePicture(job.Path,job.Edge);
                } finally {
                    HeicFastDecoder.Owner=priorOwner;
                    job.EngineLoader=null;
                    HeicFastDecoder.WorkerCeiling=priorCpus;
                    HeicFastDecoder.ResourceMode=priorMode;
                    HeicFastDecoder.YieldHardware=priorYield;
                    FileBytes.ObserveLargeInput=priorInput;SingleGpuPool.Current=null;PhotoFit.Current=prior;
                    PhotoFit.OverviewRows=oldRows;PhotoJpegScale.Current=priorScale;GpuJpeg.GridPreview=priorGrid;
                }
                if(job.Fit!=null && picture!=null && (picture.Metrics==null || !picture.Metrics.UsedEmbeddedThumbnail)) {
                    if(picture.PixelWidth==picture.Width && picture.PixelHeight==picture.Height)
                        picture.FullPhotoPreview=true;
                    else if(Math.Max(picture.Width,picture.Height)<TallImagePolicy.LongImageAspectRatioThreshold*Math.Min(picture.Width,picture.Height))
                        picture.FitRaster=true;
                }
            }catch(OutOfMemoryException) {
                if(job.GridDetail || job.WarmBytes!=0)throw;
                lock(gate) {
                    cache.DropHistory();cache.TrimDistant(0);ClearPlan();pressureLevel=2;pressure=true;recoveryAt=Stopwatch.GetTimestamp();
                    PdfSource.SetOverlayCachePressure(pressureLevel);
                }
                GC.Collect(2,GCCollectionMode.Forced,false);if(!Current(job)) throw new OperationCanceledException();
                job.Reduced=true;
                int reducedEdge=job.Edge==0?1024:Math.Max(256,job.Edge/2);
                if(PdfSource.IsEntry(job.Path)) reducedEdge=Math.Min(1024,reducedEdge);
                HeicFastDecoder.SampleScratch(true,Stopwatch.GetTimestamp(),0);
                bool priorYield=HeicFastDecoder.YieldHardware;
                HeicFastDecoder.YieldHardware=true;
                try {picture=DecodePicture(job.Path,reducedEdge);}
                finally {HeicFastDecoder.YieldHardware=priorYield;}
            }
            job.Stamp=FileStamp.ForPicture(job.Path);if(before!=null && job.Stamp!=null && !FileStamp.Same(before,job.Stamp)) {
                if(picture!=null&&picture.Direct!=null)picture.Direct.Retire();
                throw new IOException("讀取期間圖片已變更，請重試。");
            }
            if(picture!=null&&before!=null)picture.SourceStamp=job.Stamp;
            if(job.OverviewRows>0 && job.Edge>0 && !job.Reduced && job.Stamp!=null && picture!=null &&
               picture.Height>TallImagePolicy.MaxSliceHeight && picture.Height>picture.Width*TallImagePolicy.TallAspectThreshold &&
               picture.PixelWidth<picture.Width && picture.Orientation==1 && !picture.IsPdf && LongRasterSource.Supports(job.Path))
                picture.Rows=new LongRasterSource(job.Path,job.Stamp,picture);
            if(!job.Reduced && picture!=null && (job.Fit!=null && job.Edge==job.Fit.Edge ||
               job.Edge==0 && hugeRegions && (long)picture.Width*picture.Height>TallImagePolicy.MaxFullPixels) &&
               ((long)picture.Width*picture.Height>TallImagePolicy.MaxFullPixels?hugeRegions:ordinaryRegions))
                LongRasterSource.PrepareRegion(job.Path,picture);
            // Only inspect detached page pixels. Keep the first decision when
            // the same image later receives a larger display variant.
            if(trimBooks && picture!=null && (picture.BookImage||picture.PdfNativeImagePage&&!picture.PdfHasVisibleText)
                && picture.Bitmap!=null && picture.Slices==null && picture.Rows==null &&
                picture.Region==null && picture.Direct==null && !job.Path.EndsWith(".gif",StringComparison.OrdinalIgnoreCase)) {
                Picture prior=cache.GetAnyPreview(job.Path);
                picture.ComicTrim=prior!=null&&prior.Width==picture.Width&&prior.Height==picture.Height&&
                    (prior.SourceStamp==picture.SourceStamp||FileStamp.Same(prior.SourceStamp,picture.SourceStamp))
                    ?prior.ComicTrim:ComicTrimDetector.Detect(picture.Bitmap);
            }
            string document,entry;
            if(PdfSource.Split(job.Path,out document,out entry)) {
                if(job.TraceId!=0)TraceReading("base-decoded",job.Path,job.TraceId,picture.PixelWidth,picture.PixelHeight);
                long now=Stopwatch.GetTimestamp();
                var prev=recentPdfBase;
                double elapsed=(now-started)/(double)Stopwatch.Frequency;
                if(prev!=null&&String.Equals(prev.Document,document,StringComparison.OrdinalIgnoreCase))
                    elapsed=Math.Max(elapsed,prev.Seconds*Math.Exp(-(now-prev.When)/(16.0*Stopwatch.Frequency)));
                recentPdfBase=new PdfBaseTiming {Document=document,When=now,Seconds=Math.Min(3,elapsed)};
            }
            return picture;
        }
        Picture DecodePicture(string path,int edge) {
            if(decode!=null)return decode(path,edge);
            PdfSource.RasterViewport viewport;
            int width,textWidth;
            lock(gate) {
                long limit=ReadingBudget/4; // BGRA pixels
                long fixedTextLimit=pdfPreviewViewport.Width>0&&pressureLevel==0?limit:0;
                double scale=1;
                string document,entry;
                if(readingScaleDocument!=null&&Stopwatch.GetTimestamp()-readingScaleChanged>=Stopwatch.Frequency*PdfSettleMs/1000&&
                    PdfSource.Split(path,out document,out entry)&&String.Equals(document,readingScaleDocument,StringComparison.OrdinalIgnoreCase))
                    scale=readingScale;
                if(pdfPreviewViewport.PixelLimit>0) {
                    // The viewport estimate is the economical base for a busy reader.
                    // Borrow idle space when the source can supply a better whole-page base.
                    long pendingBases=Math.Max(0,mainNeeded-cache.VisibleBytes);
                    long spare=Math.Max(0,ReadingBudget-cache.Bytes-qualityHeld-auxiliaryHeld-rowsHeld-pendingBases-activeEstimate);
                    long basePixels=pdfPreviewViewport.PixelLimit;
                    if(pressureLevel==0 && resourceMode!=1)basePixels=Math.Max(basePixels,spare/4);
                    limit=Math.Min(limit,basePixels);
                }
                long stripBaseBytes=0;
                if(stripBasePixelLimit>0 && edge>0 && IsPdfDocumentPreview(path)) {
                    limit=Math.Min(limit,stripBasePixelLimit);
                    // A settled page replaces both the overview and its detail.
                    // Charge the full raster against the space for this page,
                    // not the smaller pixel estimate used for an overview.
                    fixedTextLimit=Math.Min(fixedTextLimit,scale>1?stripBasePixelLimit:limit);
                    if(pressureLevel==0 && resourceMode!=1)
                        stripBaseBytes=Math.Max(0,readingBudget-stripDetailBytes-auxiliaryHeld-rowsHeld-
                            Math.Max(0,mainNeeded-4*stripBasePixelLimit));
                }
                viewport=new PdfSource.RasterViewport(pdfPreviewViewport.Width,pdfPreviewViewport.Height,limit,fixedTextLimit,scale,stripBaseBytes,readingWidthReference,PdfSkimWidth);
                width=pdfPageRenderWidth;textWidth=pdfTextPageRenderWidth;
            }
            var display=DisplayColors;
            Picture picture;
            long previous=PhotoDisplay.SliceBudget;
            long room=MemoryPressure?0:cache.Budget;
            try {
                PhotoDisplay.SliceBudget=room;
                picture=Decoder.ReadForDisplay(path,edge,width,inspectPdfText,PdfTextConversionFor(path),PdfFontFor(path),viewport,textWidth,display);
            } finally {PhotoDisplay.SliceBudget=previous;}
            // Finish color work before delivery. Keep unmodified source slices
            // for crop/copy and charge only the new display pixels to this LRU.
            if(!picture.IsPdf && picture.Slices!=null && picture.PreparedSlices==null &&
               PhotoDisplay.PrepareSlices(picture.PixelWidth,picture.PixelHeight,room)) {
                var parts=picture.Slices;
                for(int i=0;i<parts.Length;i++) {
                    var view=display.View(parts[i],picture.SourceProfile);
                    if(view==parts[i])continue;
                    if(picture.PreparedSlices==null)picture.PreparedSlices=new BitmapSource[parts.Length];
                    picture.PreparedSlices[i]=view;
                }
            }
            if(!picture.IsPdf&&picture.Slices==null&&picture.Bitmap!=null&&picture.PreparedColors==null) {
                var view=display.View(picture.Bitmap,picture.SourceProfile);
                if(!Object.ReferenceEquals(view,picture.Bitmap))picture.PreparedColors=view;
            }
            return picture;
        }
        public string[] ValidateCached(string[] paths=null) {
            KeyValuePair<string,FileStamp>[] snapshot;lock(gate) {var live=new HashSet<string>(paths??cache.Paths(),PicturePath.Comparer);snapshot=stamps.Where(p=>live.Contains(p.Key)).ToArray();}
            var stale=new List<string>();
            foreach(var entry in snapshot) {
                // ReadPhysical opens a handle, which can itself cause recall.
                var now=ArchiveSource.CheckPreload(entry.Key,CancellationToken.None)==PreloadDecision.AllowLocal
                    ?FileStamp.ForPicture(entry.Key):null;
                if((now!=null || PathAvailability.Missing(entry.Key)) && !FileStamp.Same(now,entry.Value)) lock(gate) {
                    FileStamp latest;
                    if(stamps.TryGetValue(entry.Key,out latest) && Object.ReferenceEquals(latest,entry.Value)) {
                        displayOnly=null;cache.Invalidate(entry.Key);stamps.Remove(entry.Key);stale.Add(entry.Key);
                    }
                }
            }
            return stale.ToArray();
        }
        // On an explicit reopen the old folder may have changed while unwatched.
        // Recheck only cached members of this tree. Do not recall remote/placeholder files.
        public void RecheckOpeningFolder(string folder,bool recursive,CancellationToken token) {
            string prefix=folder.TrimEnd('\\')+"\\";
            foreach(var p in cache.Paths()) {
                token.ThrowIfCancellationRequested();
                var container=ArchiveSource.Container(p);
                if(!container.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)||
                   (!recursive&&container.IndexOf('\\',prefix.Length)>=0))continue;
                FileStamp prior;
                lock(gate)stamps.TryGetValue(p,out prior);
                if(prior!=null&&ArchiveSource.CheckPreload(p,token)==PreloadDecision.AllowLocal&&
                   FileStamp.Same(prior,FileStamp.ForPicture(p)))continue;
                lock(gate) {
                    FileStamp latest;
                    stamps.TryGetValue(p,out latest);
                    if(latest==prior){cache.Invalidate(p);stamps.Remove(p);}
                }
            }
        }
        // Under gate. A preload can finish after its page entered the viewport.
        // Notify outside the lock, even when it was never promoted to a visible job.
        bool BackgroundFilledVisible(LoadRequest job) {
            return job.Epoch==epoch&&workingKeys.Contains(Key(job),PicturePath.Comparer)&&cache.Contains(Key(job));
        }
        void Store(LoadRequest job,Picture picture,bool foreground) {
            try {StoreCore(job,picture,foreground);}
            finally {
                if(picture!=null&&picture.Direct!=null&&!picture.Direct.Cached)picture.Direct.Retire();
            }
        }
        void StoreCore(LoadRequest job,Picture picture,bool foreground) {
            lock(gate) {
                bool retained=job.Dispatch!=null;
                LoadRequest promotedTarget=null;
                if(retained) {
                    var target=job.Subscriber;
                    if(!ReleaseSingle(job))return;
                    if(target!=null && Current(target)) {
                        target.Stamp=job.Stamp;
                        target.Reduced=job.Reduced;
                        if(picture.Direct==null)target.PrefetchedPicture=picture;
                        else promotedTarget=target;
                        job=target;foreground=true;
                    }
                }
                // A predicted original can still have a live ring ticket after
                // its fit image becomes current. It is deliberately unprotected.
                bool predicted=retained && job.WarmBytes!=0;
                // A pressure fallback is displayable once. Never let its
                // 1024px substitute satisfy the next request for an original.
                if(job.Reduced && job.Edge==0)return;
                if(job.Fit!=null && !job.Fit.Matches(singleFit))return;
                if(picture.Direct!=null && (singleGpu!=picture.Direct.Owner || singleFit==null ||
                   pressureLevel!=0 || activity==0))return;
                if(stopped || job.Epoch!=epoch || (job.Version!=version && !predicted &&
                   !workingKeys.Contains(Key(job),PicturePath.Comparer) && !cache.IsProtected(Key(job)))) return;
                if(job.GridDetail&&(pressureLevel>0||activity==0))return;
                if(job.WarmBytes!=0 && (pressureLevel>0 || activity!=2 || resourceMode==1))return;
                FileStamp previous;if(stamps.TryGetValue(job.Path,out previous) && !FileStamp.Same(previous,job.Stamp) && previous!=null) cache.Invalidate(job.Path);stamps[job.Path]=job.Stamp;
                string key=Key(job); previewErrors.Remove(key);
                // Only the CURRENT working set may reclaim distant entries. Old jobs cannot churn it.
                bool nearby=cache.IsProtected(key);
                foreground=foreground && (job.Version==version || (retained && workingKeys.Contains(key,PicturePath.Comparer)));
                bool pdfRaster=IsPdfDocumentPreview(job.Path);
                UpdateOverlayRoom(Math.Min(cache.Budget,cache.Bytes+picture.Bytes));
                bool stored=cache.Put(key,picture,foreground,job.WarmBytes==0&&(foreground||nearby||job.GridDetail));
                if(stored && promotedTarget!=null)promotedTarget.PrefetchedPicture=picture;
                // A mixed catalog can retire the opening ring and requeue the
                // same photo. Only a successful fit handoff consumes this hint.
                if(stored && job.Fit!=null && job.Path==coldNext)coldNext=null;
                if(stored&&displayOnly!=null&&displayOnly.ContainsKey(job.Path)) {
                    var remaining=new Dictionary<string,KeyValuePair<int,Picture>>(displayOnly,PicturePath.Comparer);
                    remaining.Remove(job.Path);
                    displayOnly=remaining.Count==0?null:remaining;
                }
                job.Accepted=stored&&!foreground&&!job.Reduced&&(!job.ExpectedGpu||picture.Engine=="GPU");
                if(job.Epoch==epoch && job.HeicSample) {
                    if(job.AvifSample)avifHardware=job.HardwarePhoto;
                    else heicHardware=job.HardwarePhoto;
                }
                if(job.Lane!=null && job.Lane==lane && job.Epoch==epoch)
                    aheadMemory.Record(picture.Width,picture.Height,job.Stamp==null?0:job.Stamp.Length,picture.Engine=="GPU");
                if(job.GridPreview&&cells!=null&&job.Version==version) {
                    if(stored&&foreground)gridReadyAt=Stopwatch.GetTimestamp();
                    cellMemory.Record(picture.Width,picture.Height,job.Stamp==null?0:job.Stamp.Length,picture.Engine=="GPU");
                }
                UpdateOverlayRoom(cache.Bytes);
                if(!stored&&foreground&&(qualityHeld>0 || rowsHeld>0))mainNeeded=Math.Max(mainNeeded,Math.Min(readingBudget,cache.VisibleBytes+picture.Bytes));
                if(!stored&&picture.Direct==null&&managesOverlays&&foreground&&!job.GridDetail&&workingKeys.Contains(key,PicturePath.Comparer)) {
                    var frames=displayOnly==null?new Dictionary<string,KeyValuePair<int,Picture>>(PicturePath.Comparer):
                        new Dictionary<string,KeyValuePair<int,Picture>>(displayOnly,PicturePath.Comparer);
                    frames[job.Path]=new KeyValuePair<int,Picture>(job.Edge,picture);
                    displayOnly=frames;
                }
                if(job.Version==version&&foreground&&job.Edge>0&&pdfRaster)
                    lastPdfFrameBytes=picture.Bytes;
                if(job.TraceId!=0)TraceReading(stored?"base-cached":"base-uncached",job.Path,job.TraceId,cache.Bytes,cache.Budget);
                if(!stored && job.WarmBytes==0 && !job.GridDetail && !foreground && (job.Version==version || retained)) {
                    capacityReached=true;
                    if(cache.IsGridSpeculation(key))gridSpeculationFull=true;
                    // Later speculative jobs are lower priority. Replan on the next navigation.
                    // One oversized page alone says nothing about the other pages.
                    if(picture.Bytes<=cache.Budget && cache.IsSpeculativeReadingKey(key))ClearPlan();
                }

            }
        }
        readonly PdfReleaseTracker pdfRelease=new PdfReleaseTracker();
        readonly RetiredBitmapPixels retiredPdf=new RetiredBitmapPixels();
        readonly RetiredBitmapPixels retiredPhotos=new RetiredBitmapPixels();
        readonly RetiredBitmapPixels photoInputs=new RetiredBitmapPixels();
        void ObservePhotoInput(byte[] data) {photoInputs.Retire(data,data.LongLength);}
        public long PhotoInputBytes {get {return photoInputs.Bytes;}}
        public int PhotoInputRequests {get {return photoInputs.Requests;}}
        public long RetiredPhotoBytes {get {return retiredPhotos.Bytes;}}
        public int PhotoReleaseRequests {get {return retiredPhotos.Requests;}}
        public long RetiredPdfBytes {get {return retiredPdf.Bytes;}}
        public int PdfReleaseRequests {get {return retiredPdf.Requests;}}
        public void RetirePdfQuality(ImageSource image,long bytes) {retiredPdf.Retire(image,bytes);}
        bool UnderPressure() {
            if(!monitorMemory) return false;
            bool collect=false, pause;
            CancellationTokenSource cancelPdf=null;
            // Only background samplers wait for the OS query. Foreground and UI use gate alone.
            lock(memorySampleGate) {
                long now=Stopwatch.GetTimestamp();
                lock(gate) {
                    if(stopped || now-lastPressureCheck<Stopwatch.Frequency) return pressureLevel==2;
                }
                lastPressureCheck=now;
                long total,available,commit;
                bool valid=readAvailable(out total,out available,out commit);
                long privateBytes=readPrivateBytes();
                int cpus=ProcessorSlots();
                double seconds=now/(double)Stopwatch.Frequency;
                retiredPdf.Sample(seconds,Interlocked.Read(ref qualityHeld)+cache.Bytes);
                retiredPhotos.Sample(seconds,cache.Bytes);
                photoInputs.Sample(seconds,0);
                bool busy;
                bool photoActive,checkInputs;
                long reclaimRoom=0;
                lock(gate) {
                    if(stopped) return false;
                    int previousPressure=pressureLevel;int measured=valid?MemoryPolicy.Level(available,commit,pressureLevel):pressureLevel;
                    long scratch=Interlocked.Read(ref activeEstimate);
                    long room=valid?ResourcePolicy.Headroom(total,available,commit):0;
                    systemSpare=Math.Max(0,room);availableCpus=cpus;
                    // Auto has no fixed target. Require room for the visible set twice.
                    long restartBytes=ResourcePolicy.RecoveryFootprint(desiredBudget,cache.VisibleBytes+rowsHeld+qualityHeld,
                        stripDetailBytes>0?qualityHeld:0);
                    bool recovered=pdfRelease.Recovered(valid&&previousPressure>0&&measured==0&&activity==2,
                        room-scratch,restartBytes);
                    if(measured>0 && measured>=pressureLevel) {pressureLevel=measured;recoveryAt=now;}
                    else if(recovered||now-recoveryAt>=10*Stopwatch.Frequency) {pressureLevel=measured;recoveryAt=now;}
                    long occupied=cache.Bytes+qualityHeld+rowsHeld+auxiliaryHeld+searchBytes+(managesOverlays?PdfSource.OverlayFootprint:0);
                    if(valid) {
                        reclaimRoom=MemoryPolicy.ReclaimHeadroom(room,available,commit,measured);
                        collect=pdfRelease.Observe(reclaimRoom,qualityHeld,privateBytes);
                        long target=ResourcePolicy.Budget(desiredBudget,total,Math.Max(0,available-scratch),Math.Max(0,commit-scratch),occupied,resourceMode);
                        // Raising an allowance allocates no pixels. Workers still obey foreground pacing.
                        if(target>readingBudget&&(pressureLevel!=0||activity!=2))target=readingBudget;
                        ApplyReadingBudget(target);
                        if(ReadingTrace!=null)TraceReading("memory",null,0,available,commit,scratch,readingBudget);
                    }
                    if(pressureLevel>previousPressure) {foreach(var policy in routes.Values)policy.Interrupt(seconds,true);ClearPlan();cache.ProtectWorkingSet(workingKeys);cancelPdf=AbandonPdfPreload(keepForeground:true);}
                    pressure=pressureLevel>0;
                    if(pressure || !valid || room<=scratch)cache.DropHistory();
                    if(pressure)gridComparison.Reset();
                    if((pressure||activity==0)&&singleGpu!=null)singleGpu.Trim();
                if(pressureLevel>previousPressure) {
                    if(cells!=null)cells.Interrupt(seconds,true);
                    GpuJpeg.TrimIdle();
                }
                    HeicFastDecoder.SampleScratch(pressure||activity==0,now,ResourcePolicy.HistorySeconds(resourceMode,activity==2));
                    if(pressureLevel<previousPressure)Monitor.PulseAll(gate);
                    PdfSource.SetOverlayCachePressure(pressureLevel);
                    memoryDetail=(valid?I18n.F("系統可用 {0} GiB；提交餘裕 {1} GiB；",(available/(double)(1L<<30)).ToString("0.00"),(commit/(double)(1L<<30)).ToString("0.00")):"")+
                        I18n.F("程式私用提交 {0} GiB",(privateBytes/(double)(1L<<30)).ToString("0.00"));
                    if(pressure && (lastPressureTrim==0 || now-lastPressureTrim>=30*Stopwatch.Frequency)) {
                        long target=Math.Max(0,cache.Bytes-Math.Min(cache.Bytes/10,512L<<20));
                        if(pressureLevel==2) cache.Trim(target); else cache.TrimDistant(target);
                        lastPressureTrim=now; collect|=pressureLevel==2;
                    }
                    busy=pending!=null||foregroundBusy>0||visibleBusy>0||visibleJobs.Count>0||visiblePdfQualityPending;
                    if(!busy) {
                        long grace=ResourcePolicy.HistorySeconds(resourceMode,activity==2)*Stopwatch.Frequency;
                        bool idle=activity!=2||now-lastPlanTime>grace;
                        cache.Expire(now-grace,idle,nearKeys.Length==0?null:nearKeys[0],stripHistory,
                            pressureLevel==0 && resourceMode!=ResourcePolicy.Economy && activity==2,
                            valid && room>scratch && pressureLevel==0 && resourceMode!=ResourcePolicy.Economy,
                            version==cellVersion?gridReadyAt:0);
                    }
                    pause=pressureLevel==2;
                    // Leave fast turns alone while memory is plentiful. This
                    // grace affects only opportunistic collection, not eviction.
                    photoActive=busy || (pressureLevel==0 && now-lastPlanTime<Stopwatch.Frequency/2);
                    // Large encoded input arrays are disposable, not reusable
                    // previews. Only consider a batch after workers drain.
                    checkInputs=!busy && backgroundBusy==0 && (pressureLevel>0 ||
                        (now-lastPlanTime>=2L*Stopwatch.Frequency && photoInputs.Bytes>cache.Bytes));
                }
                collect=retiredPdf.ShouldCollect(seconds,reclaimRoom,busy,collect);
                if(valid)collect|=retiredPhotos.ShouldCollect(seconds,reclaimRoom,photoActive,false);
                if(valid && checkInputs)collect|=photoInputs.ShouldCollect(seconds,reclaimRoom,false,false);
            }
            SafeCancel(cancelPdf);
            // Release detached decoder buffers without collecting on the UI thread or holding its lock.
            if(collect) GC.Collect(2,GCCollectionMode.Forced,false);
            return pause;
        }
        // Called under gate before the worker drops its active ticket.
        // WaitIdle must include setup, but the decoder timings must not.
        bool ClaimJpegSetup(LoadRequest job,out SingleGpuPool pool) {
            pool=null;
            if(stopped || job.Epoch!=epoch || job.Version!=version || job.Epoch!=startupEpoch ||
               singleFit==null || !singleFit.Matches(job.Fit) || !Decoder.UseGpu || preparingJpeg ||
               GpuJpeg.IsReady || GpuJpeg.Unavailable || resourceMode==ResourcePolicy.Economy ||
               maxNeighbors==0 || activity!=2 || pressureLevel!=0 || !cache.Contains(Key(job)))return false;
            preparingJpeg=true;
            pool=singleGpu;
            return true;
        }
        void PrepareJpegAfterDelivery(SingleGpuPool pool) {
            try {GpuJpeg.PrepareSession(pool);}
            catch(Exception) { /* Normal decode handles unavailable hardware. */ }
            finally {lock(gate) {preparingJpeg=false;Monitor.PulseAll(gate);}}
        }
        void Foreground() {
            while(true) {
                LoadRequest job; CancellationToken fgToken;
                lock(gate) {
                    while(!stopped && pending==null) Monitor.Wait(gate);
                    if(stopped) return;
                    job=pending; pending=null; foregroundBusy++;
                    fgToken=foregroundCts.Token;
                }
                var timer=Stopwatch.StartNew();
                string activeKey=ActiveKey(job,Key(job));bool owns=false;
                var waitClock=Stopwatch.StartNew();
                lock(gate) {
                    while(Current(job) && DecodeInProgress(job,activeKey))Monitor.Wait(gate,50);
                    if(Current(job)) {
                        owns=active.Add(activeKey);fgToken=ClaimForeground(job);
                        if(job==openingPhoto && AllowOpeningOverlap)CpuDecoder.OpeningStage=stage=>PhotoMilestone(job,stage);
                    }
                }
                job.WaitActiveMs=waitClock.ElapsedMilliseconds;
                try {
                    if(!Current(job)) continue;job.Started=Stopwatch.GetTimestamp();timer.Restart();var pic=job.PrefetchedPicture??GetPreview(job.Path,job.Edge); bool hit=pic!=null;
                    if(pic==null) {
                        string error=PreviewError(job.Path,job.Edge);if(error.Length>0) throw new IOException(error);
                        string fgExt=Path.GetExtension(job.Path);
                        if(job.Edge>640 && !job.GridDetail && (fgExt.Equals(".heic",StringComparison.OrdinalIgnoreCase) || fgExt.Equals(".heif",StringComparison.OrdinalIgnoreCase) || fgExt.Equals(".hif",StringComparison.OrdinalIgnoreCase) || fgExt.Equals(".avif",StringComparison.OrdinalIgnoreCase)) &&
                           !(Decoder.UseGpu && HeicHardware.HasFastDlls() && !ArchiveSource.IsEntry(job.Path) && !PathAvailability.Remote(job.Path)) && GetAnyPreview(job.Path)==null) {
                            Picture fastThumb;
                            if(HeicHardware.TryReadFastThumbnail(job.Path,out fastThumb) && Current(job)) deliver(job,fastThumb,timer.ElapsedMilliseconds,false,null);
                        }
                        using(new ArchiveScope(true,fgToken))
                        using(new PdfSource.PriorityScope(PdfSource.RenderPriority.Foreground)) {
                            pic=ReadTracked(job);
                        }
                        Store(job,pic,true);
                        if(pic!=null && pic.Direct!=null && !pic.Direct.Cached && Current(job)) {
                            job.Fit=null;
                            using(new ArchiveScope(true,fgToken))
                            using(new PdfSource.PriorityScope(PdfSource.RenderPriority.Foreground)) {
                                pic=ReadTracked(job);
                            }
                            Store(job,pic,true);
                        }
                    }
                    if(Current(job)) deliver(job,pic,timer.ElapsedMilliseconds,hit,null);
                } catch(OperationCanceledException) {
                    if(Current(job) && !fgToken.IsCancellationRequested) deliver(job,null,timer.ElapsedMilliseconds,false,"載入已中斷，請重試。");
                } catch(Exception ex) { lock(gate) { if(job.Epoch==epoch && (job.Fit==null || job.Fit.Matches(singleFit)) && (job.Dispatch==null || Current(job))) RecordVisibleError(job,ex); } if(Current(job)) deliver(job,null,timer.ElapsedMilliseconds,false,ex.Message); }
                finally { CpuDecoder.OpeningStage=null;lock(gate) { ReleaseSingle(job);foregroundBusy--;if(owns) active.Remove(activeKey); Monitor.PulseAll(gate); }
                    if(PdfSource.IsEntry(job.Path)&&OnPdfPreloadReady!=null)OnPdfPreloadReady();
                }
            }
        }
        internal static long LastHelperDeadline(long now,long gap) {
            // A rapid repeat (>=20 keys/s) may replace the pending request.
            // Allow half an interval of jitter, never beyond 50 ms total.
            long limit=Stopwatch.Frequency/20;
            return gap<=0||gap>limit?0:now+Math.Min(limit,gap+gap/2);
        }
        bool ProcessVisible(bool helper=false,bool elastic=false) {
            LoadRequest job;string key;bool selected;CancellationToken visToken;
            DecodeConcurrency group=null;
            long output=0;
            int stamp=0;
            bool completed=false;
            lock(gate) {
                if(stopped) return false;selected=pending!=null && foregroundBusy>0;
                if(helper&&!CanHelpCells()&&(elastic||activity!=2||pressureLevel!=0||resourceMode!=2))return false;
                if(selected && pending.ReserveUntil!=0 && pending.PrefetchedPicture==null &&
                   visibleBusy>=visibleWorkers-1) {
                    long remaining=pending.ReserveUntil-Stopwatch.GetTimestamp();
                    if(remaining>0) {
                        Monitor.Wait(gate,(int)Math.Ceiling(remaining*1000.0/Stopwatch.Frequency));
                        return true;
                    }
                }
                if(!selected&&visibleJobs.Count>0&&visibleJobs.Peek().GridPreview&&cells!=null&&visibleBusy>=CellLimit()) {
                    Monitor.Wait(gate);return true;
                }
                if(selected) {job=pending;pending=null;}else {if(visibleJobs.Count==0) return false;job=visibleJobs.Dequeue();}
                key=ActiveKey(job,Key(job));
                if(!Current(job)) return true;
                if(job.GridDetail&&(pressureLevel>0||activity==0))return true;
                if(DecodeInProgress(job,key)) {if(selected) pending=job;else visibleJobs.Enqueue(job);Monitor.Wait(gate,20);return true;}
                if(!selected && (PreviewError(job.Path,job.Edge).Length>0 || GetPreview(job.Path,job.Edge)!=null)) return true;
                active.Add(key);visibleBusy++;
                peakVisible=Math.Max(peakVisible,visibleBusy);
                if(job.GridPreview) {
                    output=4L*job.Edge*job.Edge;
                    outputReserved+=output;cellScratch+=2*output;
                    Interlocked.Add(ref activeEstimate,2*output);
                }
                if(!selected&&job.GridPreview&&cells!=null&&!cellCold&&pressureLevel==0&&activity==2) {
                    group=cells;stamp=group.Admit(Seconds,visibleBusy);
                }
                visToken=selected?ClaimForeground(job):preloadCts.Token;
                if(!selected && single!=null && !job.GridDetail) {
                    var claim=single.ClaimBase(new DisplayKey(job.Path,job.Epoch,job.Edge));
                    if(claim!=null)visToken=ClaimSingle(job,claim);
                }
            }
            job.Started=Stopwatch.GetTimestamp();var timer=Stopwatch.StartNew();
            try {
                var pic=job.PrefetchedPicture??GetPreview(job.Path,job.Edge);
                bool hit=pic!=null;
                if(!hit) {
                    string error=PreviewError(job.Path,job.Edge);
                    if(error.Length>0)throw new IOException(error);
                    using(new ArchiveScope(selected,visToken))
                    using(new PdfSource.PriorityScope(selected?PdfSource.RenderPriority.Foreground:PdfSource.RenderPriority.Visible)) {
                        pic=ReadTracked(job);
                    }
                    Store(job,pic,!job.GridDetail);
                    completed=!job.Reduced&&pic!=null&&pic.Engine!="CPU 備援";
                }
                if(selected&&Current(job))deliver(job,pic,timer.ElapsedMilliseconds,hit,null);
                else { var cb=OnVisibleReady; if(cb!=null) cb(); }
            } catch(OperationCanceledException) {
                if(selected && Current(job) && !visToken.IsCancellationRequested) deliver(job,null,timer.ElapsedMilliseconds,false,"載入已中斷，請重試。");
            } catch(Exception ex) {
                if(!job.GridDetail) {
                    lock(gate)if(job.Epoch==epoch && (job.Dispatch==null || Current(job)))RecordVisibleError(job,ex);
                    if(selected&&Current(job))deliver(job,null,timer.ElapsedMilliseconds,false,ex.Message);
                    else if(OnVisibleReady!=null)OnVisibleReady();
                }
            }
            finally {
                bool grow=false;
                lock(gate) {
                    if(output!=0) {
                        outputReserved-=output;cellScratch-=2*output;
                        Interlocked.Add(ref activeEstimate,-2*output);
                    }
                    if(group!=null&&cells==group&&Current(job)) {
                        bool good=completed&&pressureLevel==0&&activity==2&&pacing.Limit==4;
                        // A new nvJPEG state is expensive relative to a thumbnail.
                        // Require sustained saturation, with another wave to use it.
                        group.Finish(Seconds,stamp,visibleBusy,good,visibleJobs.Count>=visibleBusy,
                            CellCeiling(),resourceMode,!cellGpu);
                        grow=good&&group.Target>visibleWorkers+poolSize+elasticCount;
                    }
                    ReleaseSingle(job);active.Remove(key);visibleBusy--;Monitor.PulseAll(gate);
                }
                if(grow)GrowIfNeeded();
                if(PdfSource.IsEntry(job.Path)&&OnPdfPreloadReady!=null)OnPdfPreloadReady();
            }
            return true;
        }
        void Visible() {
            while(true) {
                lock(gate) {while(!stopped && visibleJobs.Count==0 && (pending==null || foregroundBusy==0)) Monitor.Wait(gate);if(stopped) return;}
                ProcessVisible();
            }
        }
        void PreloadLoop(bool elastic,int slot) {
            GpuJpeg.PreloadSlot=slot;
            double idle=Seconds;
            while(true) {
                lock(gate) {
                    if(elastic) {
                        if(stopped||pressureLevel!=0||activity!=2||Seconds-idle>=2)return;
                        if(!CanHelpCells()&&(lane==null||!ElasticRoute||!HasPreloads||pending!=null||foregroundBusy>0||visibleBusy>0)) {
                            if(cells==null&&(lane==null||!ElasticRoute))return;
                            Monitor.Wait(gate,2000);continue;
                        }
                    } else {
                        while(!stopped && ((!HasPreloads || BlockPreload()) && visibleJobs.Count==0)) Monitor.Wait(gate);
                        if(stopped)return;
                    }
                }
                if(ProcessVisible(true,elastic)) {if(elastic)idle=Seconds;continue;}
                if(UnderPressure()) { lock(gate) { if(!stopped) Monitor.Wait(gate,1000); } continue; }
                LoadRequest job=null; string key=null; CancellationToken bgToken=CancellationToken.None;
                PdfPreloadWork pdfWork=null;
                long estimate=0;
                lock(gate) {
                    if(stopped||elastic&&(lane==null||!ElasticRoute)) return;
                    if(BlockPreload() || visibleJobs.Count>0) {Monitor.Wait(gate,100);continue;}
                    int limit=DispatchLimit();
                    // Keep the same workers on a homogeneous GPU photo lane.
                    // nvJPEG state is thread-local. Rotating the available
                    // slots between workers needlessly recreates workspaces.
                    bool affinity=route==Route.GpuJpeg&&singleFit!=null&&singleQueued;
                    if(activity!=2||visiblePdfQualityPending||backgroundBusy>=limit||
                        (affinity&&SlotRank(slot)>=limit)) {Monitor.Wait(gate,1000);continue;}
                    if(activePdfPreload!=null) {Monitor.Wait(gate);continue;}
                    // Concurrent nvJPEG session creation delays the very next
                    // image. Warm workers and all visible work can still run.
                    bool cold=singleQueued&&singleFit!=null&&Decoder.UseGpu&&GpuJpeg.NeedsSession&&
                        coldJpegRead!=null&&coldJpegRead.Dispatch!=null&&!coldJpegRead.Dispatch.Cancelled;
                    if(cold&&route!=Route.Mixed) {
                        Monitor.Wait(gate);continue;
                    }
                    // Bounded batches keep a huge warm directory from monopolizing the UI lock.
                    for(int scanned=0;scanned<32 && HasPreloads;scanned++) {
                        DisplayScheduler.Work work=null;
                        string path;int targetEdge;
                        bool retry=focusRetry;
                        if(retry) {
                            focusRetry=false;path=gridSinglePath;targetEdge=gridSingleEdge;
                            if(single!=null)work=single.ClaimAhead(new DisplayKey(path,epoch,targetEdge));
                        } else if(singleQueued) {
                            bool deferred=false;
                            bool blocked=route==Route.Mixed && (cold || (gpuAhead>0 &&
                                gpuAhead>=(singleFit==null?GpuJpeg.GridSlots:PhotoGpuLimit())));
                            int hardwareAhead=(heicHardware?heicAhead:0)+(avifHardware?avifAhead:0);
                            bool full=route==Route.Mixed && Decoder.UseGpu && hardwareAhead>0 &&
                                hardwareAhead>=HeicFastDecoder.HardwareLimit+1;
                            work=full?single.TakeAvailable(k=>{
                                Route type=DecodeRoute(k.Source.Path);
                                return !(blocked&&type==Route.GpuJpeg || heicHardware&&type==Route.Heic || avifHardware&&type==Route.Avif);
                            },out deferred):
                                blocked?single.TakeAvailable(nonGpu,out deferred):single.Take(true,true);
                            if(work==null&&deferred) {
                                // An active GPU worker will pulse gate on exit.
                                Monitor.Wait(gate);break;
                            }
                            if(work==null) {FinishQueue();break;}
                            path=work.Key.Source.Path;targetEdge=work.Key.DecodeEdge;
                        } else {
                            if(!preloads.MoveNext()) { FinishQueue(); break; }
                            path=preloads.Current.Key;targetEdge=preloads.Current.Value;
                        }
                        bool upgradeCell=gridSinglePath!=null && targetEdge==gridSingleEdge;
                        bool comparison=upgradeCell && !PicturePath.Comparer.Equals(path,gridSinglePath);
                        if(comparison && (work==null || !PicturePath.Comparer.Equals(path,gridComparisonPath) ||
                           !gridComparison.Recent(Seconds) || resourceMode==ResourcePolicy.Economy ||
                           pressureLevel!=0 || pacing.Limit<4 || DecodeRoute(path)==Route.Network ||
                           DecodeRoute(path)==Route.Archive)) {
                            if(work!=null)single.FinishDecode(work);
                            remaining=Math.Max(0,remaining-1);continue;
                        }
                        preloadRank++; if(!retry)remaining=Math.Max(0,remaining-1);
                        var next=new LoadRequest { Path=path,Edge=targetEdge,Epoch=preloadEpoch,Version=preloadVersion,Urgent=preloadRank<=64,OverviewRows=overviewRows };
                        AttachPhotoFit(next);
                        string nextKey=Key(next);
                        string activeKey=ActiveKey(next,nextKey);
                        long upgrade=upgradeCell
                            ?cache.GridUpgradeBytes(path,preloadEdge,targetEdge):0;
                        if(previewErrors.ContainsKey(nextKey) || cache.Contains(cache.PreviewKey(path,targetEdge)) || DecodeInProgress(next,activeKey) ||
                           ((gridSpeculationFull || pacing.Limit<4 || outputReserved>=cache.Budget-cache.Bytes) &&
                            cache.IsGridSpeculation(nextKey))) {
                            if(work!=null)single.FinishDecode(work);
                            continue;
                        }
                        if(comparison) {
                            // Neighbor bases and focus keep their priority. An optional
                            // upgrade may neither evict an entry nor use reserved bytes.
                            if(upgrade<=0 || upgrade>cache.Budget-cache.Bytes-outputReserved-searchBytes ||
                               2*upgrade>systemSpare-Interlocked.Read(ref activeEstimate)) {
                                single.FinishDecode(work);continue;
                            }
                            next.WarmBytes=upgrade;
                        }
                        if(work!=null && targetEdge==0) {
                            // Only borrow spare bytes once the upcoming fit is resident.
                            next.WarmBytes=cache.OriginalCost(path,preloadEdge,compareOriginal && resourceMode==ResourcePolicy.Performance);
                            long activeBytes=Interlocked.Read(ref activeEstimate);
                            long spare=cache.Budget-cache.Bytes-activeBytes;
                            // Leave space for decoded output plus one working copy
                            // while the decoder or colour transform is still active.
                            if(next.WarmBytes<=0 || resourceMode==1 || 2*next.WarmBytes>systemSpare-activeBytes ||
                               !ReadingDecision.CanSpeculate(resourceMode,1,activity==2,pressureLevel!=0,pacing.Limit,spare,next.WarmBytes)) {
                                single.FinishDecode(work);continue;
                            }
                        }
                        bool pdfAhead=pdfPreloadPaths.Contains(path);
                        if(pdfAhead&&(activity!=2||pressureLevel>0||
                            pdfPreloadBytes>=cache.Budget))continue;
                        if(ReadingTrace!=null&&!PdfSource.IsEntry(path)) {
                            next.TraceId=NewTraceId();
                            TraceReading("photo-admit",path,next.TraceId,planTime,backgroundBusy+1,next.Edge,next.Version);
                            if(comparison)TraceReading("grid-compare",path,next.TraceId,upgrade);
                        }
                        job=next; key=activeKey; active.Add(key);backgroundBusy++;lock(pacingGate)UpdateOverlap();
                        job.GridPreview=GridAhead&&targetEdge==preloadEdge;
                        peakAhead=Math.Max(peakAhead,backgroundBusy);
                        if(route==Route.Mixed)peakMixed=Math.Max(peakMixed,backgroundBusy);
                        job.ExpectedGpu=route==Route.GpuJpeg || (route==Route.Mixed && DecodeRoute(path)==Route.GpuJpeg);
                        if(job.ExpectedGpu)peakGpuAhead=Math.Max(peakGpuAhead,++gpuAhead);
                        var actualRoute=route==Route.Mixed?DecodeRoute(path):route;
                        job.HeicCandidate=HeicRoute(actualRoute);
                        job.AvifCandidate=actualRoute==Route.Avif;
                        if(job.AvifCandidate)avifAhead++;
                        else if(job.HeicCandidate)heicAhead++;
                        job.AllowEngineProbe=LocalRoute(actualRoute) && !beforeFirstDraw && !comparison &&
                            pending==null && foregroundBusy==0 && visibleBusy==0 && visibleJobs.Count==0 &&
                            !visiblePdfQualityPending && activity==2 && pressureLevel==0 && pacing.Limit==4;
                        if(lane!=null&&targetEdge==preloadEdge&&targetEdge>0&&!pdfAhead&&pressureLevel==0&&pacing.Limit==4) {
                            job.Lane=lane;job.Cohort=lane.Admit(Seconds,backgroundBusy);
                            job.ExtraGpu=job.Fit!=null && job.Fit.Edge==targetEdge && StreamingPhotos() &&
                                ((job.ExpectedGpu && SpareGpu()) || (job.HeicCandidate && Decoder.UseGpu && extraGpu && SpareSlot()));
                        }
                        if(pdfAhead) {
                            pdfWork=new PdfPreloadWork(job);activePdfPreload=pdfWork;bgToken=pdfWork.Cancellation.Token;
                        } else bgToken=work!=null?ClaimSingle(job,work):preloadCts.Token;
                        if(beforeFirstDraw) {
                            // ClaimSingle already attached the viewport. Do not admit
                            // another job until the draw callback publishes the rest.
                            singleQueued=false;job.OpeningNeighbor=true;
                        }
                        if(work!=null&&singleFit!=null&&Decoder.UseGpu&&GpuJpeg.NeedsSession&&
                            (path.EndsWith(".jpg",StringComparison.OrdinalIgnoreCase)||path.EndsWith(".jpeg",StringComparison.OrdinalIgnoreCase))&&
                            CatalogRaster(path,true))coldJpegRead=job;
                        // A comparison can reserve two originals. Charge each
                        // while holding the admission lock, never both against the same spare bytes.
                        estimate=upgrade>0?upgrade:job.WarmBytes;
                        if(estimate==0&&job.Lane!=null)estimate=2*FitCost();
                        if(estimate==0)estimate=pdfAhead||PdfSource.IsEntry(job.Path)?Math.Max(1L<<20,Interlocked.Read(ref lastPdfFrameBytes)):
                            job.Edge<=0?16L<<20:4L*job.Edge*job.Edge;
                        job.OutputReserve=job.Lane!=null?estimate/2:estimate;
                        outputReserved+=job.OutputReserve;
                        Interlocked.Add(ref activeEstimate,estimate);
                        break;
                    }
                }
                if(job==null) { Thread.Yield(); continue; }
                if(elastic)idle=Seconds;
                bool ownsRemote=false,prepareJpeg=false;
                SingleGpuPool jpegPool=null;
                try {
                    if(job.Dispatch!=null?job.Dispatch.Cancelled:!Current(job))continue;
                    if(monitorMemory) {
                        var storage=PathAvailability.Storage(job.Path);
                        if(job.OpeningNeighbor&&PathAvailability.Remote(storage))continue;
                        if(storage==DriveType.Network) {
                            // Serialize speculative SMB reads per viewer, never
                            // foreground requests. Relinquish a promoted ticket
                            // instead of making the user join a queued read.
                            while(!(ownsRemote=remotePreload.Wait(50,bgToken))&&Current(job)) { }
                            if(!ownsRemote||!Current(job))continue;
                        }
                        var decision=ArchiveSource.CheckPreload(job.Path,bgToken);
                        if(decision!=PreloadDecision.AllowLocal) {
                            tracker.RecordPreloadSkip(CloudPreloadPolicy.ReasonLabel(decision));
                            continue;
                        }
                        bgToken.ThrowIfCancellationRequested();
                    } else if(!allowPreload(job.Path,preloadRank)) {
                        continue;
                    }
                    Picture pic;
                    using(new ArchiveScope(false,bgToken))
                    using(new PdfSource.PriorityScope(PdfSource.RenderPriority.Preload,pdfWork==null?(Func<bool>)null:()=>pdfWork.Foreground!=null||pdfWork.Visible)) {
                        if(job.TraceId!=0)TraceReading("photo-start",job.Path,job.TraceId);
                        if(job.ExtraGpu&&job.ExpectedGpu)lock(gate)GpuJpeg.AggressivePreload=job.Epoch==epoch && job.Version==version &&
                            job.Subscriber==null && SpareGpu() && StreamingPhotos();
                        try {pic=ReadTracked(job);}
                        finally {GpuJpeg.AggressivePreload=false;}
                    }
                    if(job.TraceId!=0&&!pic.IsPdf)TraceReading("photo-end",job.Path,job.TraceId,
                        pic.Metrics==null?-1:pic.Metrics.ReadWaitMs,pic.Metrics==null?-1:pic.Metrics.DecodeMs,pic.PixelWidth,pic.PixelHeight);
                    bool notifyVisible=false;
                    if(pdfWork==null) {
                        bool promoted;
                        lock(gate) {
                            promoted=job.Dispatch!=null&&!job.Dispatch.Cancelled&&job.Subscriber==null&&
                                job.Dispatch.Priority==DisplayPriority.VisibleBase;
                            Store(job,pic,promoted);
                            notifyVisible=promoted||BackgroundFilledVisible(job);
                        }
                    }
                    else lock(gate) {
                        if(!pdfWork.Abandoned&&Current(job)) {
                            if(pdfWork.Foreground!=null) {
                                pdfWork.Foreground.PrefetchedPicture=pic;
                                pdfWork.Foreground.Reduced=job.Reduced;
                                pdfWork.Foreground.Stamp=job.Stamp;
                            }
                            if(pdfWork.Foreground!=null||pdfWork.Visible)Store(job,pic,true);
                            else {
                                long limit=cache.Budget;
                                if(pic.Bytes<=limit-pdfPreloadBytes) {
                                    Store(job,pic,false);
                                    pdfPreloadBytes+=pic.Bytes;
                                } else pdfPreloadBytes=limit;
                            }
                            notifyVisible=pdfWork.Visible||BackgroundFilledVisible(job);
                        }
                    }
                    if(notifyVisible&&OnVisibleReady!=null)OnVisibleReady();
                    if(pic!=null && pic.Direct!=null && job.Path==SingleNext && OnSingleNextReady!=null)
                        OnSingleNextReady();
                    if(pic!=null&&(pic.PdfTextReadingPage||pic.PdfDirectOriginal)&&OnPdfPreloadReady!=null)OnPdfPreloadReady();
                    prepareJpeg=job.PrepareJpegSession;
                }
                catch(OperationCanceledException) { }
                catch(Exception ex) {
                    lock(gate) {
                        // A visible worker is waiting for this key. Let it retry a
                        // failed speculative read with its own priority and scope.
                        if(job.WarmBytes==0&&job.Epoch==epoch&&(job.Fit==null||job.Fit.Matches(singleFit))&&
                           (job.Dispatch==null||!job.Dispatch.Cancelled&&job.Dispatch.Priority!=DisplayPriority.VisibleBase)&&
                           (pdfWork==null||!pdfWork.Abandoned&&pdfWork.Foreground==null)) {
                            if(!ownsRemote&&!PathAvailability.IsReadFailure(ex))previewErrors[Key(job)]=ex.Message;
                            preloadErrors++;lastPreloadError=ex.GetBaseException().GetType().Name;
                        }
                    }
                }
                finally {
                    if(ownsRemote)remotePreload.Release();
                    lock(gate) {
                        if(pdfWork!=null)activePdfPreload=null;
                        if(coldJpegRead==job)coldJpegRead=null;
                        if(job.ExpectedGpu)gpuAhead--;
                        if(job.AvifCandidate)avifAhead--;
                        else if(job.HeicCandidate)heicAhead--;
                        ReleaseSingle(job);
                        outputReserved-=job.OutputReserve;
                        EndDecode(job);
                        Interlocked.Add(ref activeEstimate,-estimate);backgroundBusy--;lock(pacingGate)UpdateOverlap();
                        if(prepareJpeg)prepareJpeg=ClaimJpegSetup(job,out jpegPool);
                        active.Remove(key);Monitor.PulseAll(gate);
                    }
                    if(prepareJpeg)PrepareJpegAfterDelivery(jpegPool);
                    if(pdfWork!=null)pdfWork.Cancellation.Dispose();
                    if(job.Lane!=null)GrowIfNeeded();
                }
            }
        }
        public bool WaitIdle(int timeout) {
            var clock=Stopwatch.StartNew();
            lock(gate) {
                while(foregroundBusy>0 || visibleBusy>0 || visibleJobs.Count>0 || active.Count>0 || preparingJpeg) {
                    int remaining=timeout-(int)clock.ElapsedMilliseconds;
                    if(remaining<=0) return false;
                    Monitor.Wait(gate,remaining);
                }
                return true;
            }
        }
        public void Dispose() {
            CancellationTokenSource oldFg=null,oldPreload=null,cancelPdf=null;
            GpuJpeg.TrimIdle();
            List<CancellationTokenSource> retired;
            lock(gate) { stopped=true;displayOnly=null; oldFg=ReplaceCts(ref foregroundCts); oldPreload=ReplaceCts(ref preloadCts);cancelPdf=AbandonPdfPreload(); pending=null; ClearVisibleJobs(); ClearPlan(); retired=PlanSingle(null,null,0); cache.Clear(); Monitor.PulseAll(gate); }
            CancelRetired(retired);
            SafeCancel(oldFg);
            SafeCancel(oldPreload);
            SafeCancel(cancelPdf);
        }
    }
    sealed partial class ImageSurface : ComicSurface {




        Picture picture;public Picture DrawnPicture;
        public Action FrameDrawn;
        public Picture Picture {get{return arriving==null?picture:null;}set{ClearHistory();if(!Object.ReferenceEquals(picture,value)){
            if(GridRenderer!=null)GridRenderer.Forget(this);
            picture=value;DrawnPicture=null;
        }}}
        public BitmapSource AnimationFrame;
        public bool AcceptInput=true;
        public double Zoom=1;
        public Vector Pan;
        public int Rotation;
        public bool FlipHorizontal;
        public int HorizontalAlign;
        public int ScalingMode=1;public bool FlowFirst=true;
        public string SamplingLabel { get {return ScalingMode==3?I18n.T("最近鄰"):qualityTimer.IsEnabled && FlowFirst?I18n.T("快速平滑"):ScalingMode==0?I18n.T("雙線性"):I18n.T("WPF 高品質");} }
        void ApplySampling(bool moving) { RenderOptions.SetBitmapScalingMode(this,ScalingMode==3?BitmapScalingMode.NearestNeighbor:(ScalingMode==0 || moving && FlowFirst)?BitmapScalingMode.Linear:BitmapScalingMode.Fant); }
        public bool FitMode=true;
        public bool FillMode;
        // A continuous-view handoff can place a fit-mode page away from center.
        // Keep that placement through detail upgrades until a resize or explicit fit.
        public bool RetainFitPlacement;
        Point downPos, last;
        bool panning, dragArmed;
        readonly DispatcherTimer qualityTimer=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(50) };
        public Action Changed;
        public Action ViewAdjusted;
        public Action DoubleClicked;
        public Action NeedDetail;
        public Func<PdfRefinement> PdfDisplayImage;
        public Action<PdfRefinement> PdfPainted;
        public Func<Rect[]> PdfSearchHighlights;
        public Func<int[]> PdfSearchColors;
        public Func<DrawingContext,Rect,Matrix,bool> DrawDetails;
        public Func<DrawingContext,Rect,double,bool> DrawRows;
        public Action<DrawingContext,Rect> DrawPdfSelection;
        public Matrix SelectionToView;
        public Action StartFileDrag;
        public Action<MouseWheelEventArgs> WheelInput;
        public double DeviceScale { get { var s=PresentationSource.FromVisual(this); return s==null ? 1 : s.CompositionTarget.TransformToDevice.M11; } }
        public bool CanPan() {
            if(Picture==null) return false;
            if(!FitMode) return true;
            double rw=Rotation%180==0?Picture.Width:Picture.Height;
            double rh=Rotation%180==0?Picture.Height:Picture.Width;
            return rw*Zoom>ActualWidth+0.5 || rh*Zoom>ActualHeight+0.5;
        }
        public ImageSurface() {
            ClipToBounds=true; Focusable=true;
            ApplySampling(false);
            qualityTimer.Tick+=delegate { qualityTimer.Stop(); ApplySampling(false); InvalidateVisual(); };
            SizeChanged += delegate { if(FitMode) Fit(FillMode,true);else { ClampPan(); Refresh(true); } };
            MouseLeftButtonDown += delegate(object sender,MouseButtonEventArgs e) {
                Focus();
                if(e.ClickCount==2) { panning=false; dragArmed=false; ReleaseMouseCapture(); Cursor=Cursors.Arrow; if(DoubleClicked!=null) DoubleClicked(); e.Handled=true; return; }
                if(!AcceptInput || Picture==null) return;
                bool dragMod=(Keyboard.Modifiers&(ModifierKeys.Alt|ModifierKeys.Control))!=0;
                if(dragMod) {
                    downPos=last=e.GetPosition(this); panning=false; dragArmed=true; CaptureMouse();
                    return;
                }
                if(!CanPan()) return;
                downPos=last=e.GetPosition(this); panning=false; dragArmed=false; CaptureMouse();
            };
            MouseMove += delegate(object sender,MouseEventArgs e) {
                if(!AcceptInput || !IsMouseCaptured) return;
                if(e.LeftButton!=MouseButtonState.Pressed) { panning=false; dragArmed=false; ReleaseMouseCapture(); Cursor=Cursors.Arrow; return; }
                var p=e.GetPosition(this);
                if(dragArmed && !panning) {
                    if(Math.Abs(p.X-downPos.X)<SystemParameters.MinimumHorizontalDragDistance && Math.Abs(p.Y-downPos.Y)<SystemParameters.MinimumVerticalDragDistance) return;
                    dragArmed=false; ReleaseMouseCapture(); Cursor=Cursors.Arrow;
                    if(StartFileDrag!=null) StartFileDrag();
                    return;
                }
                if(!panning) {
                    if(Math.Abs(p.X-downPos.X)<SystemParameters.MinimumHorizontalDragDistance && Math.Abs(p.Y-downPos.Y)<SystemParameters.MinimumVerticalDragDistance) return;
                    panning=true; last=downPos; Cursor=Cursors.SizeAll;
                }
                Pan+=p-last; last=p; FitMode=false; ClampPan(); Refresh(true); if(ViewAdjusted!=null)ViewAdjusted();
            };
            MouseLeftButtonUp += delegate { panning=false; dragArmed=false; ReleaseMouseCapture(); Cursor=Cursors.Arrow; };
            LostMouseCapture += delegate { panning=false; dragArmed=false; Cursor=Cursors.Arrow; };
            MouseWheel += delegate(object sender,MouseWheelEventArgs e) { if(WheelInput!=null) WheelInput(e); else { Scale(Math.Pow(1.2,e.Delta/120.0),e.GetPosition(this)); e.Handled=true; } };
        }
        public void ClampPan() {
            if(!FitMode)RetainFitPlacement=false;
            if(FitMode&&!RetainFitPlacement) { Pan=new Vector(); return; }
            if(Picture==null) return;
            double rw=Rotation%180==0?Picture.Width:Picture.Height;
            double rh=Rotation%180==0?Picture.Height:Picture.Width;
            double cx,cy;
            ViewportPlan.ClampPan(Pan.X,Pan.Y,rw,rh,Zoom,out cx,out cy);
            Pan=new Vector(cx,cy);
        }
        public void Refresh(bool moving=false) {
            ClampPan();
            if(moving) {
                ApplySampling(true);
                qualityTimer.Stop(); qualityTimer.Start();
            } else {
                qualityTimer.Stop();
                ApplySampling(false);
            }
            InvalidateVisual(); if(Changed!=null) Changed();
        }
        public bool RefitOnGridExit;
        double FitFraction {
            get {return FitMode&&!FillMode&&Picture!=null&&AnimationFrame==null&&DrawDetails==null?
                1.0-2.0*Picture.ComicTrim:1.0;}
        }
        void CalculateFitZoom() {
            if(Picture!=null) {
                double w=Rotation%180==0 ? Picture.Width:Picture.Height, h=Rotation%180==0 ? Picture.Height:Picture.Width;
                Zoom=ViewScale.Calculate(w,h,RenderSize.Width,RenderSize.Height,FillMode)/FitFraction;
            }
        }
        public void Fit(bool fill=false,bool moving=false) {
            RetainFitPlacement=false; FillMode=fill; FitMode=true; Pan=new Vector();
            CalculateFitZoom();
            Refresh(moving);
        }
        public void Actual() { SetPercent(100); }
        public void SetPercent(int percent) { if(!AcceptInput || Picture==null) return; FillMode=false; FitMode=false; Zoom=percent/100.0/DeviceScale; Pan=new Vector(); Refresh(); if(ViewAdjusted!=null)ViewAdjusted(); if(NeedDetail!=null) NeedDetail(); }
        public void Scale(double factor,Point anchor) {
            if(!AcceptInput || Picture==null) return;
            ZoomAt(factor,anchor);
            Refresh(true);if(ViewAdjusted!=null)ViewAdjusted();
            if(Zoom*DeviceScale>(double)Picture.PixelWidth/Picture.Width&&NeedDetail!=null)NeedDetail();
        }
        public void ZoomAt(double factor,Point anchor) {
            double next=Math.Max(0.0001,Math.Min(32/DeviceScale,Zoom*factor));
            Vector offset=anchor-new Point(ActualWidth/2,ActualHeight/2);
            Pan=(Pan-offset)*(next/Zoom)+offset;
            Zoom=next;
            FillMode=false;
            FitMode=false;
            ClampPan();
        }
        internal PhotoDisplay DisplayColors=PhotoDisplay.Standard;
        internal BitmapSource DisplayPixels(BitmapSource bitmap) {return Picture==null||Picture.IsPdf?bitmap:DisplayColors.View(bitmap,Picture.SourceProfile);}
        protected override void PaintSurface(DrawingContext dc) {
            dc.DrawRectangle(Brushes.Transparent,null,new Rect(RenderSize));
            // A reparented grid cell can render at its new size before
            // SizeChanged. Paint the first preview at the single-view scale.
            if(RefitOnGridExit) {
                RefitOnGridExit=false;
                if(FitMode && !RetainFitPlacement)CalculateFitZoom();
            }
            if(DrawHistory(dc))return;
            if(Picture==null) { DrawnPicture=null;FastSource();return; }
            if(EarlyRaw!=null && PaintRawFocus(dc)) {
                DrawnPicture=Picture;
                if(FrameDrawn!=null)FrameDrawn();
                return;
            }
            if(Picture.Direct!=null && (SingleImage==null||!SingleImage.IsFrontBufferAvailable)) {
                DrawnPicture=null;return;
            }
            ApplySampling(qualityTimer.IsEnabled);
            var refinement=PdfDisplayImage!=null?PdfDisplayImage():null;
            var display=Picture.Direct!=null?DisplaySource(SingleImage,"GPU · D3DImage"):
                refinement!=null?Picture.Bitmap:(ImageSource)AnimationFrame??FastSource();
            double rw=Rotation%180==0?Picture.Width:Picture.Height,rh=Rotation%180==0?Picture.Height:Picture.Width;
            double baseX=ActualWidth/2;
            double fraction=FitFraction;
            double contentWidth=rw*Zoom*fraction;
            if(FitMode && HorizontalAlign!=0 && contentWidth<ActualWidth) {
                baseX=HorizontalAlign<0 ? (contentWidth*0.5) : (ActualWidth-contentWidth*0.5);
            }
            double cx=baseX+Pan.X,cy=ActualHeight/2+Pan.Y;
            double physicalZoom=Zoom*DeviceScale;
            if(Math.Abs(physicalZoom-1)<0.000001||Picture.PdfTextReadingPage) {
                double halfWidth=rw*physicalZoom/2,halfHeight=rh*physicalZoom/2;
                cx=(Math.Round(cx*DeviceScale-halfWidth)+halfWidth)/DeviceScale;
                cy=(Math.Round(cy*DeviceScale-halfHeight)+halfHeight)/DeviceScale;
            }
            if(ComicMode!=null&&DrawDetails==null&&AnimationFrame==null)
                dc=PageLayer(dc,ComicMode(Picture,physicalZoom));
            dc.PushTransform(new TranslateTransform(cx,cy));
            if(FlipHorizontal) dc.PushTransform(new ScaleTransform(-1,1));
            dc.PushTransform(new RotateTransform(Rotation)); dc.PushTransform(new ScaleTransform(Zoom,Zoom));
            var pageRect=new Rect(-Picture.Width/2.0,-Picture.Height/2.0,Picture.Width,Picture.Height);
            if(fraction<1)dc.PushClip(new RectangleGeometry(new Rect(pageRect.X*fraction,pageRect.Y*fraction,
                pageRect.Width*fraction,pageRect.Height*fraction)));
            bool drewDetails=false;
            if(DrawDetails!=null) {
                var placement=Matrix.Identity;
                placement.Translate(-0.5,-0.5);
                placement.Scale(Picture.Width*Zoom,Picture.Height*Zoom);
                placement.Rotate(Rotation);
                if(FlipHorizontal)placement.Scale(-1,1);
                placement.Translate(cx,cy);
                drewDetails=DrawDetails(dc,pageRect,placement);
            }
            if(!drewDetails && (Picture.Rows!=null || Picture.Region!=null) && DrawRows!=null && AnimationFrame==null)
                drewDetails=DrawRows(dc,pageRect,cy);
            if(!drewDetails&&(refinement==null||!refinement.CoversPage)) {
                if(Picture.Direct!=null)DrawSingleGpu(dc,pageRect);
                else if(AnimationFrame==null&&!Object.ReferenceEquals(display,fastImage)&&Picture.Slices!=null&&Picture.Slices.Length>0)
                    DrawPictureSlices(dc,Picture,ActualWidth,ActualHeight,cx,cy,Zoom,Rotation,FlipHorizontal);
                else DrawBaseImage(dc,display,AnimationFrame==null&&Object.ReferenceEquals(display,fastImage)?fastDrawRect:pageRect);
            }
            if(refinement!=null)refinement.Draw(dc,pageRect);
            if(DrawPdfSelection!=null&&Picture.PdfHasVisibleText) {
                var placement=Matrix.Identity;
                placement.Translate(-0.5,-0.5);
                placement.Scale(Picture.Width*Zoom,Picture.Height*Zoom);
                placement.Rotate(Rotation);
                if(FlipHorizontal)placement.Scale(-1,1);
                placement.Translate(cx,cy);
                SelectionToView=placement;
                DrawPdfSelection(dc,pageRect);
            }
            if(PdfSearchHighlights!=null)PdfKeywordOverlay.Draw(dc,pageRect,PdfSearchHighlights(),Zoom,PdfSearchColors());
            if(fraction<1)dc.Pop();
            dc.Pop(); dc.Pop(); if(FlipHorizontal) dc.Pop(); dc.Pop();DrawnPicture=Picture;
            if(Picture.IsPdf&&PdfPainted!=null)PdfPainted(refinement);
            if(FrameDrawn!=null)FrameDrawn();
        }
        void DrawPictureSlices(DrawingContext dc,Picture pic,double vw,double vh,double cx,double cy,double zoom,int rotation,bool flipH) {
            if(pic==null || pic.Slices==null || pic.Slices.Length==0 || zoom<=0) return;
            double logicalTop=-pic.Height/2.0, logicalLeft=-pic.Width/2.0;
            double logicalW=pic.Width, logicalH=pic.Height;
            int totalPxH=pic.PixelHeight;
            int sliceStep=pic.SliceHeight>0?pic.SliceHeight:TallImagePolicy.MaxSliceHeight;
            double minLocalY, maxLocalY;
            int rot=((rotation%360)+360)%360;
            if(rot==0) {
                minLocalY=(0.0-cy)/zoom;
                maxLocalY=(vh-cy)/zoom;
            } else if(rot==180) {
                minLocalY=(cy-vh)/zoom;
                maxLocalY=(cy-0.0)/zoom;
            } else {
                double sx0=(0.0-cx)/zoom, sx1=(vw-cx)/zoom;
                if(flipH) { double t=-sx1; sx1=-sx0; sx0=t; }
                if(rot==90) { minLocalY=-sx1; maxLocalY=-sx0; }
                else { minLocalY=sx0; maxLocalY=sx1; }
            }
            if(minLocalY>maxLocalY) { double t=minLocalY; minLocalY=maxLocalY; maxLocalY=t; }
            int firstSlice, lastSlice;
            if(!TallImagePolicy.ComputeVisibleSliceRange(pic.Slices.Length,sliceStep,totalPxH,logicalTop,logicalH,minLocalY,maxLocalY,out firstSlice,out lastSlice)) return;
            for(int i=firstSlice;i<=lastSlice;i++) {
                BitmapSource slice=pic.Slices[i];
                if(slice==null) continue;
                int py0=i*sliceStep;
                int py1=py0+slice.PixelHeight;
                double sy0=logicalTop+(double)py0*logicalH/totalPxH;
                double sy1=logicalTop+(double)py1*logicalH/totalPxH;
                dc.DrawImage(pic.IsPdf?slice:DisplayColors.ViewSlice(slice,pic.SourceProfile,this),
                    new Rect(logicalLeft,sy0,logicalW,Math.Max(0.5,sy1-sy0)));
            }
        }
    }
    sealed partial class Viewer : Window {
        readonly ImageSurface surface=new ImageSurface();
        readonly OverlayText filename=new OverlayText(), status=new OverlayText(), hint=new OverlayText();
        Panel welcomeButtons, welcomeRoot; Button welcomeOpenBtn, welcomeFolderBtn, welcomeHelpBtn;
        Grid stageArea; int canvasBgMode; Brush checkerBrush;
        static readonly Brush CanvasGrayBrush=MakeFrozenBrush(Color.FromRgb(128,128,128));
        static readonly Brush CanvasWhiteBrush=MakeFrozenBrush(Color.FromRgb(242,244,247));
        readonly Border top=new Border(), bottom=new Border();
        readonly OverlayText overlayInfo=new OverlayText();

        readonly Loader loader;
        readonly Settings settings;
        readonly DispatcherTimer diagnostics=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(750) };
        readonly DispatcherTimer slideshow=new DispatcherTimer { Interval=TimeSpan.FromSeconds(3) };
        string[] files=new string[0]; int index=-1, version, openVersion;
        string current, detailPath;
        int direction=1, previewEdge=2560;
        // Only a newly accepted source arms this. Normal navigation can still
        // run ahead of its decoder, including keyboard input during opening.
        bool waitingForOpeningFrame;
        bool resetViewOnLoad, awaitingPicture, benchmarking,loadingDetail,firstVisibleLogged;
        long requestStarted;
        string cacheSummary="";
        string timing="";
        bool fullScreen; int singleInfoMode,multiInfoMode;
        int infoMode { get { return gridSide==1?singleInfoMode:multiInfoMode==2?1:multiInfoMode==3?2:0; } }
        bool CellInfoVisible { get { return multiInfoMode==1 || multiInfoMode==2; } }
        bool InfoVisible { get { return infoMode!=2; } }
        string recursiveRoot;
        CancellationTokenSource scanCancellation;
        int skippedFolders;
        WindowState oldState;
        WindowStyle oldStyle;
        ResizeMode oldResizeMode;
        static readonly HashSet<string> Extensions=new HashSet<string>(new [] { ".png",".jpg",".jpeg",".jfif",".jpe",".heic",".heif",".hif",".avif",".webp",".jxl",".bmp",".tif",".tiff",".gif",".dng",".cr3",".cr2",".nef",".arw",".raf",".orf",".rw2" },StringComparer.OrdinalIgnoreCase);
        static Brush ColorBrush(byte r,byte g,byte b) { return new SolidColorBrush(Color.FromRgb(r,g,b)); }
        public Viewer(string initial,bool? recursiveInitial=null):this(initial,recursiveInitial,null) {}
        internal Viewer(string initial,bool? recursiveInitial,Settings prepared) {
            ArchiveSource.VolumeChecksum=FastImageDecoder.VolumeCrc32;
            settings=prepared??Settings.Read();
            if(prepared==null)I18n.Load(settings.Language);
            SyncPdfReadingPalette();
            PdfSource.ThemeScope=settings.PdfThemeScope;
            InitializeDisplay();InitializeArchivePasswords();Title=I18n.AppName+" "+AppVersion.Display; Width=1160; Height=780; MinWidth=320; MinHeight=240;
            WindowStartupLocation=WindowStartupLocation.CenterScreen; WindowState=WindowState.Maximized;
            RestoreWindowPlacement();
            Background=ColorBrush(14,17,23); Foreground=Brushes.White;
            FontFamily=new FontFamily("Segoe UI, Microsoft JhengHei UI"); FontSize=13;
            AllowDrop=true;
            var root=new Grid(); root.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto }); root.RowDefinitions.Add(new RowDefinition()); root.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto }); Content=root;
            top.Background=ColorBrush(24,29,39); InitializeViewLock(); root.Children.Add(top);
            var stage=new Grid(); stageArea=stage; canvasBgMode=Math.Max(0,Math.Min(3,settings.CanvasBgMode)); ApplyCanvasBackground(); Grid.SetRow(stage,1); root.Children.Add(stage); stage.Children.Add(surface); HookPdfSelection(surface);
            // Before the wheel handlers for keyboard repeat, zoom, grids and strips.
            PreviewMouseWheel+=delegate(object sender,MouseWheelEventArgs e) {
            AppLog.LastAction=AppLog.ActionKind.Wheel;
                if(!waitingForOpeningFrame)return;
                var target=e.OriginalSource as Visual;
                if(target==stage || (target!=null && stage.IsAncestorOf(target)))e.Handled=true;
            };
            surface.ComicMode=ClarityMode;
            surface.HistoryPainted=()=>photoTimings.Proxy(playbackPageVersion,Stopwatch.GetTimestamp());
            surface.FrameDrawn=delegate {
                ObservePhotoFrame();
                if(waitingForOpeningFrame && !stripMode && !awaitingPicture && current==presentedPath)
                    waitingForOpeningFrame=false;
                if(loader!=null&&current==presentedPath)loader.ReaderPainted();
                if(settings.JpegHistory && loader!=null && SinglePhotoView && !awaitingPicture &&
                   current==presentedPath && surface.FitMode && !surface.FillMode && surface.AnimationFrame==null)
                    loader.HistoryFrame(current,GridEdge,surface.DrawnPicture,files.Length,version);
                if(pendingScanNeighbors>=0)QueueScanNeighbors();
                if(singlePresenter!=null && !awaitingPicture && current==presentedPath &&
                   singlePresenter.Painted!=version) {
                    singlePresenter.Painted=version;
                    if(loader.SingleNext!=null)QueueSingleNext();
                }
            };
            surface.DrawPdfSelection=(dc,r)=>DrawPdfSelection(dc,r,presentedPath,surface.Picture);
            InitializeGrid(stage); InitializeStrip(stage);
            InitializeMenus();
            const string WelcomeHintText="把圖片拖進來\n\n或按 Ctrl + O 開始看圖\n\n← → / 滾輪 切換    ·    Ctrl + 滾輪 縮放    ·    F11 全螢幕    ·    Alt 選單";
            hint.Text=I18n.T(WelcomeHintText);
            hint.TextAlignment=TextAlignment.Center; hint.FontSize=18; hint.Foreground=ColorBrush(158,172,190); hint.VerticalAlignment=VerticalAlignment.Center; hint.IsHitTestVisible=false; hint.TextWrapping=TextWrapping.Wrap; hint.Margin=new Thickness(30,30,30,90); stage.Children.Add(hint);
            welcomeButtons=new WrapPanel {
                HorizontalAlignment=HorizontalAlignment.Center
            };
            welcomeOpenBtn=new Button {
                Content=I18n.T("開啟圖片…"),Padding=new Thickness(20,9,20,9),FontSize=14,
                Margin=new Thickness(6,0,6,6),Cursor=Cursors.Hand,Focusable=false,
                Background=ColorBrush(30,38,52),Foreground=Brushes.White,BorderBrush=ColorBrush(82,112,150),BorderThickness=new Thickness(1)
            };
            welcomeOpenBtn.Click+=delegate { if(EmptyFilteredList)LibraryOptions();else OpenDialog(); };
            welcomeFolderBtn=new Button {
                Content=I18n.T("開啟資料夾…"),Padding=new Thickness(20,9,20,9),FontSize=14,
                Margin=new Thickness(6,0,6,6),Cursor=Cursors.Hand,Focusable=false,
                Background=ColorBrush(30,38,52),Foreground=Brushes.White,BorderBrush=ColorBrush(82,112,150),BorderThickness=new Thickness(1)
            };
            welcomeFolderBtn.Click+=delegate { if(EmptyFilteredList)ToggleFilter();else OpenFolderDialog(); };
            welcomeHelpBtn=new Button {
                Content=I18n.T("快速鍵與說明 (F1)"),Padding=new Thickness(16,9,16,9),FontSize=14,
                Margin=new Thickness(6,0,6,6),Cursor=Cursors.Hand,Focusable=false,
                Background=ColorBrush(22,27,36),Foreground=ColorBrush(190,204,220),BorderBrush=ColorBrush(60,74,96),BorderThickness=new Thickness(1)
            };
            welcomeHelpBtn.Click+=delegate { Help(); };
            welcomeButtons.Children.Add(welcomeOpenBtn);
            welcomeButtons.Children.Add(welcomeFolderBtn);
            welcomeButtons.Children.Add(welcomeHelpBtn);
            var wRoot=new StackPanel {
                HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,
                Margin=new Thickness(0,136,0,0)
            };
            wRoot.Children.Add(welcomeButtons);
            welcomeRoot=wRoot;
            stage.Children.Add(welcomeRoot); Panel.SetZIndex(welcomeRoot,15);
            InitializeFileUi(stage); InitializeRetryActions(stage);
            InitializePhotoColor();
            InitializeInfo(stage);
            InitializeHoverUi(stage);
            InitializeCrop(stage);
            InitializeDetailView(stage);
            InitializeReadingProgress(stage);
            readingCheckpoint.Tick+=CheckpointIfDue;
            Closed+=delegate {ReleaseRawInspection();loader.DropRaw();rawSession.Dispose();rawPartner.Dispose();readingCheckpoint.Stop();};
            Closing+=delegate {if(TrackingReadingPosition){ObserveReadingPosition();FlushReadingPosition();}};
            InitializeReadingIdle();
            InitializeFileSearch(stage);
            pdfSearchHost=stage;
            stage.SizeChanged+=delegate {SizePdfSearchPanel();};
            surface.PdfSearchColors=()=>pdfSearchColors;
            surface.PdfSearchHighlights=()=>PdfSearchBoxesFor(presentedPath);
            Closed+=delegate {ResetPdfSelection();CancelPdfSearch();ClearPdfSearchBoxes();PdfTraditional.ReleaseNativeDocument();};
            InitializeAnimation(stage);
            InitializeInspector(stage);
            Closed+=delegate {CancelClipboardImage();};
            Decoder.UseGpu=settings.UseGpuJpeg;
            Decoder.UseFlashRaw=settings.UseFlashRaw;
            loader=new Loader(settings,delegate(LoadRequest req,Picture pic,long ms,bool hit,string error) {
                if(Dispatcher.HasShutdownStarted) return;
                Dispatcher.BeginInvoke(DispatcherPriority.Render,new Action(delegate { LoadedPicture(req,pic,ms,hit,error); }));
            });
            loader.OnVisibleReady=delegate { QueueGridRefresh(); QueueStripRefresh(); };
            InitializeLongRows();
            loader.OnPdfPreloadReady=QueuePdfQualityAfterDecode;
            loader.OnSingleNextReady=QueueSingleNext;
            surface.ScalingMode=settings.ScalingMode;surface.FlowFirst=settings.FlowFirst;surface.FastEnabled=settings.ScalingMode==2;surface.FastStrength=settings.FastStrength;surface.DoubleClicked=ToggleKeyboardDetail;surface.StartFileDrag=BeginDragOutCurrentFile;
            surface.WheelInput=delegate(MouseWheelEventArgs e) {
                e.Handled=true;
                if(e.Delta==0) return;
                bool rightHeld=e.RightButton==MouseButtonState.Pressed;
                bool ctrl=(Keyboard.Modifiers&ModifierKeys.Control)!=0;
                bool doZoom=rightHeld||(settings.WheelZoom?!ctrl:ctrl);
                if(rightHeld) suppressNextRightMenu=true;
                if(doZoom) { longImageScrollActive=false; longImageEdgeBuffer.Reset(); surface.Scale(Math.Pow(1.2,e.Delta/120.0),e.GetPosition(surface)); }
                else if(!fileBusy&&!benchmarking&&!restoringWork&&!cropActive) {
                    int dir=e.Delta>0?-1:1;
                    double wheelStep=Math.Max(90.0,surface.ActualHeight*0.16)*(Math.Abs(e.Delta)/120.0);
                    if(ScrollLongImage(dir,wheelStep)) return;
                    // A short page may be followed by a taller one at the same zoom.
                    if(gridSide==1&&HasPresentedView&&surface.Picture.IsPdf)TurnPdfPageFromScroll(dir);
                    else Browse(dir);
                }
            };
            PreviewMouseDown+=delegate(object sender,MouseButtonEventArgs e) {
                if(e.ChangedButton!=MouseButton.XButton1&&e.ChangedButton!=MouseButton.XButton2) return;
                if(EditingText()||fileBusy||benchmarking||restoringWork||cropActive||FileSearchOpen||menuActive) return;
                e.Handled=true;
                int delta=e.ChangedButton==MouseButton.XButton1?-1:1;
                if(gridSide>1) BrowseGridPage(delta); else Browse(delta);
            };

            loadingHint.Tick+=delegate { loadingHint.Stop();if(awaitingPicture && gridSide==1) hint.Visibility=Visibility.Visible; };
            InitializeIncoming();InitializeResources();InitializePresentation();InitializeRandomPlayback();InitializeNisRecovery();InitializeExchange();InitializeFolderSync();surface.Changed=UpdateStatus; surface.NeedDetail=Detail;
            diagnostics.Tick+=delegate { UpdateDiagnostics(); }; diagnostics.Start();
            AppLog.DisplayTier=RenderCapability.Tier>>16;
            RenderCapability.TierChanged+=OnTierChanged;
            ComicClarityEffect.DetailUnavailable+=OnDetailUnavailable;
            Closed+=delegate {ComicClarityEffect.DetailUnavailable-=OnDetailUnavailable;};
            InitializeSlideshow();
            InitializeGridFocus();
            ApplyUiDirection();
            PreviewKeyDown+=OnKey;
            PreviewKeyUp+=delegate(object sender,KeyEventArgs e) {
                if(e.Key==Key.PageDown||e.Key==Key.PageUp)EndPdfSkim(true);
            };
            PreviewKeyUp+=delegate(object sender,KeyEventArgs e) { if(e.Key==Key.R) StopRandomHold();if(e.Key==repeatKey) repeatGeneration++; };
            Deactivated+=delegate {StopRandomHold();repeatGeneration++;StopSlideshow();UpdateResourceState();};StateChanged+=delegate {UpdateResourceState();};
            Deactivated+=delegate { repeatGeneration++;bookPace.Reset(); };
            DragOver+=delegate(object sender,DragEventArgs e) {if(draggingOutFile){e.Effects=DragDropEffects.None;e.Handled=true;return;}if(EditingText()) return;e.Effects=e.Data.GetDataPresent(DataFormats.FileDrop)||e.Data.GetDataPresent(DataFormats.UnicodeText)?DragDropEffects.Copy:DragDropEffects.None;e.Handled=true;};
            Drop+=delegate(object sender,DragEventArgs e) {if(draggingOutFile){e.Handled=true;return;}DropIncoming(e);};
            Closing+=async delegate(object sender,System.ComponentModel.CancelEventArgs e) {
                if(!batchExportBusy&&!pendingCopies.Busy&&historySave.IsCompleted&&!closingAfterExport)return;
                e.Cancel=true;
                if(closingAfterExport)return;
                closingAfterExport=true;
                try {
                    // Let the canceled arrangement clear its own busy flag if
                    // the user subsequently cancels the close confirmation.
                    if(viewCancellation!=null)viewCancellation.Cancel();
                    StopSequentialHold();StopRandomHold();
                    if(batchExportCancel!=null)batchExportCancel.Cancel();
                    if(detailExport!=null)detailExport.Cancel();
                    Notice(I18n.T("正在完成複製與清理，完成後關閉。"));
                    if(batchExportBusy)await batchExportFinished.Task;
                    if(pendingCopies.Busy)await pendingCopies.Completion;
                    try{await historySave;}catch{}
                }catch(Exception ex){AppLog.Write("Closing",ex.Message,ex);}
                // Do not reenter Closing synchronously from a completion or cancellation.
                await Task.Yield();
                closingAfterExport=false;
                if(IsLoaded)Close();
            };
            Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e) { if(fileBusy) { e.Cancel=true; Notice(I18n.T("檔案操作進行中，完成後即可退出。")); } };
            Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e) {
                if(!e.Cancel&&(picked.Count>0||starsDirty||autoPending)&&!ConfirmExitWithPicks(picked.Count))e.Cancel=true;
                if(!e.Cancel)StopPickSave();
            };
            Closed+=delegate {version=-1;FlushSingleTrace();StopSingleGpu();StopAnimation();SaveWindowPlacementOnExit();if(batchExportCancel!=null)batchExportCancel.Cancel();ArchivePasswords.Prompt=null;ArchivePasswords.Unlocked=null;StopRandomHold();resourceTimer.Stop();++workVersion;CancelIncoming();CloseIncomingQueue();exchangeTimer.Stop();RememberFolder();StopFolderSync();folderSyncTimer.Stop(); CloseGrid(); CloseStrip(); surface.ClearHistory();surface.CloseFast();  ++openVersion; ++viewRevision; if(viewCancellation!=null) viewCancellation.Cancel(); if(scanCancellation!=null) scanCancellation.Cancel(); loadingHint.Stop();diagnostics.Stop(); noticeTimer.Stop(); scanTimer.Stop(); seekTimer.Stop(); RenderCapability.TierChanged-=OnTierChanged; loader.Dispose(); HeicHardware.StopAll(); slideshow.Stop();ArchiveSource.Cleanup(true);ArchivePasswords.ClearSession(); };
            Activated+=delegate {UpdateResourceState();if(!fileBusy)RefreshExternalImages();};
            Loaded+=delegate { surface.InitializeFast(new System.Windows.Interop.WindowInteropHelper(this).Handle); if(settings.StartFullscreen) ToggleFullscreen(); Activate(); surface.Focus(); ChoosePreviewEdge(); UpdateDiagnostics(); if(!String.IsNullOrWhiteSpace(initial)) OpenPath(initial,recursiveInitial); };
        }
        void RestoreWindowPlacement() {
            if(settings.WindowWidth<320||settings.WindowHeight<240) return;
            try {
                double dpiScale=1.0;
                try {
                    using(var g=System.Drawing.Graphics.FromHwnd(IntPtr.Zero)) {
                        if(g.DpiX>0) dpiScale=g.DpiX/96.0;
                    }
                } catch {}
                double left=settings.WindowLeft, top=settings.WindowTop, width=settings.WindowWidth, height=settings.WindowHeight;
                double grabX=left+Math.Min(width/2.0,160.0);
                double grabY=top+16.0;
                System.Drawing.Rectangle? matched=null;
                foreach(var sc in System.Windows.Forms.Screen.AllScreens) {
                    var wa=sc.WorkingArea;
                    double waLeft=wa.Left/dpiScale, waTop=wa.Top/dpiScale, waRight=wa.Right/dpiScale, waBottom=wa.Bottom/dpiScale;
                    if(grabX>=waLeft+20&&grabX<=waRight-20&&grabY>=waTop-8&&grabY<=waBottom-40) {
                        matched=wa; break;
                    }
                }
                if(!matched.HasValue) {
                    WindowStartupLocation=WindowStartupLocation.CenterScreen;
                    WindowState=settings.WindowMaximized?WindowState.Maximized:WindowState.Normal;
                    return;
                }
                var m=matched.Value;
                double maxW=Math.Max(320,m.Width/dpiScale), maxH=Math.Max(240,m.Height/dpiScale);
                if(width>maxW) width=maxW;
                if(height>maxH) height=maxH;
                double minL=m.Left/dpiScale, minT=m.Top/dpiScale;
                if(top<minT) top=minT;
                if(left+width<minL+80) left=minL;
                WindowStartupLocation=WindowStartupLocation.Manual;
                Left=left; Top=top;
                Width=width; Height=height;
                WindowState=settings.WindowMaximized?WindowState.Maximized:WindowState.Normal;
            } catch(Exception ex) {
                AppLog.Write("Window","Failed to restore window placement; centering on primary screen.",ex);
                WindowStartupLocation=WindowStartupLocation.CenterScreen;
            }
        }
        void SaveWindowPlacementOnExit() {
            if(Settings.Temporary) return;
            try {
                Rect r=fullScreen?(!savedWindowBounds.IsEmpty?savedWindowBounds:new Rect(Left,Top,Width,Height)):(WindowState==WindowState.Normal?new Rect(Left,Top,Width,Height):RestoreBounds);
                bool max=fullScreen?(oldState==WindowState.Maximized):(WindowState==WindowState.Maximized);
                bool changed=settings.StartFullscreen!=fullScreen||settings.WindowMaximized!=max;
                if(!r.IsEmpty&&r.Width>=320&&r.Height>=240&&!Double.IsNaN(r.Left)&&!Double.IsNaN(r.Top)) {
                    int nl=(int)Math.Round(r.Left),nt=(int)Math.Round(r.Top),nw=(int)Math.Round(r.Width),nh=(int)Math.Round(r.Height);
                    if(settings.WindowLeft!=nl||settings.WindowTop!=nt||settings.WindowWidth!=nw||settings.WindowHeight!=nh) {
                        settings.WindowLeft=nl;settings.WindowTop=nt;settings.WindowWidth=nw;settings.WindowHeight=nh;
                        changed=true;
                    }
                }
                settings.StartFullscreen=fullScreen;
                settings.WindowMaximized=max;
                if(changed) settings.SavePlacement();
            } catch {}
        }
        void OpenDialog() { OpenDialog(false); }
        void OpenDialog(bool append) {
            const string images="*.png;*.jpg;*.jpeg;*.jfif;*.jpe;*.heic;*.heif;*.hif;*.avif;*.webp;*.bmp;*.tif;*.tiff;*.gif;*.dng;*.cr3;*.cr2;*.nef;*.arw;*.raf;*.orf;*.rw2";
            string archives=String.Join(";",ArchiveSource.Extensions.Select(ext=>"*"+ext))+";*.001";
            const string pdfs="*.pdf";
            const string lists="*.txt;*.lst;*.efu;*.csv;*.tsv";
            string folderSentinel=I18n.T("選擇此資料夾");
            var dialog=new OpenFileDialog {Title=I18n.T(append?"附加到目前清單":"開啟檔案或資料夾"),Filter=
                I18n.T("所有支援的檔案")+"|"+images+";"+archives+";"+pdfs+";"+lists+"|"+I18n.T("圖片")+"|"+images+"|"+I18n.T("壓縮檔")+"|"+archives+"|"+I18n.T("PDF 文件")+"|"+pdfs+"|"+I18n.T("清單")+"|"+lists,
                Multiselect=true,CheckFileExists=append,ValidateNames=append};
            if(!append) dialog.FileName=folderSentinel;
            if(dialog.ShowDialog(this)==true) {
                if(!append && dialog.FileNames.Length==1) {
                    string chosen=dialog.FileNames[0];
                    if(Directory.Exists(chosen)) { OpenPath(chosen); return; }
                    if(!File.Exists(chosen)) {
                        string dir=Path.GetDirectoryName(chosen);
                        if(!String.IsNullOrEmpty(dir) && Directory.Exists(dir)) { OpenPath(dir); return; }
                    }
                    if(!ListReader.Supports(chosen) && !ArchiveSource.Supports(chosen)) { OpenPath(chosen); return; }
                }
                StartIncoming(dialog.FileNames,append,preserveAppendOrder:true);
            }
        }
        sealed class Win32WindowOwner : System.Windows.Forms.IWin32Window {
            readonly IntPtr handle;
            public Win32WindowOwner(Window owner) { handle=new System.Windows.Interop.WindowInteropHelper(owner).Handle; }
            public IntPtr Handle { get { return handle; } }
        }
        void OpenFolderDialog() {
            if(fileBusy || restoringWork || benchmarking) return;
            using(var picker=new System.Windows.Forms.FolderBrowserDialog {
                Description=I18n.T("選擇要開啟的圖片資料夾"),
                ShowNewFolderButton=false
            }) {
                if(!String.IsNullOrEmpty(openedFolder) && Directory.Exists(openedFolder)) picker.SelectedPath=openedFolder;
                if(picker.ShowDialog(new Win32WindowOwner(this))==System.Windows.Forms.DialogResult.OK && !String.IsNullOrWhiteSpace(picker.SelectedPath)) {
                    OpenPath(picker.SelectedPath);
                }
            }
        }
        int pathProbeVersion;
        void OpenPath(string path,bool? recursive=null,string preferred=null,bool clearCache=false) {
            OpenPathCore(path,recursive,preferred,clearCache,false);
        }
        OpeningRaster openingRaster,startingPhoto;
        internal void PrepareOpening(LaunchRequest request) {
            if(request.Append || request.ListMode || request.Paths.Length!=1 || photoScreen==null || gridSide!=1)return;
            string path=request.Paths[0];
            if(!Loader.CatalogRaster(path,true))return;
            string ext=Path.GetExtension(path).ToLowerInvariant();
            if(ext!=".png" && (!OpeningRaster.Jpeg(ext) || (Decoder.UseGpu && GpuJpeg.IsReady)))return;
            openingRaster=new OpeningRaster(path,photoScreen,photoDisplay,loader.CacheBudget);
        }
        async void OpenPathCore(string path,bool? recursive,string preferred,bool clearCache,bool fromExplorer) {
            AppLog.LastAction=AppLog.ActionKind.Open;
            var opening=openingRaster;openingRaster=null;
            if(fileBusy || restoringWork) return;
            CancelRawInspection();
            path=Incoming.ResolveShortcut(path);
            if(ArchiveSource.Supports(path)||ArchiveSource.IsEntry(path)) {StartIncoming(new[]{path},false);return;}
            if(ListReader.Supports(path)) {OpenList(path,clearCache);return;}
            CancelIncoming();
            int probe=pathProbeVersion, ticket=-1;
            var request=new CancellationTokenSource();
            scanCancellation=request;
            CancellationToken token=request.Token;
            Task<ScanResult> scanTask=null;
            FolderChanges pendingMonitor=null;
            try {
                Notice(I18n.T("正在確認開啟位置…"));
                var access=await Task.Run(()=> {try {return Tuple.Create(PathState.Present,(File.GetAttributes(path)&FileAttributes.Directory)!=0);}catch {return Tuple.Create(PathAvailability.Probe(path),false);}});
                if(probe!=pathProbeVersion || !IsLoaded || fileBusy || restoringWork) return;
                if(access.Item1!=PathState.Present) {Notice(I18n.T("路徑暫時無法存取或不存在，保留原工作。"));return;}
                path=Path.GetFullPath(path);
                bool isFolder=access.Item2;
                if(!isFolder&&TiffBook.IsTiff(path)) {
                    bool multi=await Task.Run(()=>ArchiveSource.IsTiffBook(path,token),token);
                    if(probe!=pathProbeVersion||token.IsCancellationRequested||!IsLoaded||fileBusy||restoringWork)return;
                    if(multi) {StartIncoming(new[]{path},false);return;}
                }
                string folder=isFolder?path:Path.GetDirectoryName(path);
                if(!isFolder && !Extensions.Contains(Path.GetExtension(path))) {
                    if(fromExplorer) {Notice(I18n.T("不支援選取的檔案格式。"));return;}
                    if(!String.IsNullOrEmpty(folder)&&Directory.Exists(folder)) {
                        lastOtherTargets=new[]{folder};
                        ShowOtherFiles(lastOtherTargets,path,false);
                    } else Notice(I18n.T("沒有可用圖片，保留原清單。"));
                    return;
                }
                bool effRecursive=recursive??(isFolder?settings.IncludeSubfolders:settings.SingleImageIncludeSubfolders);
                var included=settings.ScanExtensions();
                var feed=new ScanFeed();
                int skippedZips=0;
                var first=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                var decodeQueued=new TaskCompletionSource<bool>();
                Action<string> announce=isFolder?(Action<string>)(p=>{
                    first.SetResult(p);
                    // Let Navigate queue the foreground decode before the large directory sort starts.
                    decodeQueued.Task.Wait(token);
                }):null;
                Func<string,string[]> expandZip=zip=>ArchiveSource.ReadFolderZip(zip,effRecursive,included,token,true,message=>skippedZips++);
                var monitor=pendingMonitor=new FolderChanges(folder,effRecursive);
                scanTask=Task.Run(delegate {
                    try { monitor.CheckWatcher(); }
                    catch(Exception ex) {
                        monitor.WatcherLost();
                        AppLog.Write("FolderSync","Initial folder watcher will retry.",ex);
                    }
                    return FolderCatalog.Scan(folder,effRecursive,included,new NaturalOrder(),token,announce,null,feed.Report,expandZip);
                },token);
                string firstPicture=null;
                if(isFolder) {
                    await Task.WhenAny(first.Task,scanTask);
                    token.ThrowIfCancellationRequested();
                    if(probe!=pathProbeVersion || !IsLoaded || fileBusy || restoringWork) return;
                    if(first.Task.IsCompleted) firstPicture=first.Task.Result;
                    else {
                        await scanTask; // Empty folder, or propagate the scan error before switching work.
                        var others=await Task.Run(()=>ArchiveSource.ListOtherFolderFiles(path,new HashSet<string>(PicturePath.Comparer),token,1));
                        if(probe!=pathProbeVersion||!IsLoaded||fileBusy||restoringWork)return;
                        if(others.Length>0) {
                            lastOtherTargets=new[]{path};
                            Notice(I18n.T("列出未加入本次看圖清單的檔案。"));
                            ShowOtherFiles(lastOtherTargets,null,false);
                        } else Notice(I18n.T("資料夾沒有可用且符合篩選的圖片，保留原工作。"));
                        return;
                    }
                }
                RememberFolder();
                RecentFolders.ReadingPosition folderPosition=null;
                string resume=path;
                if(isFolder) {
                    string saved=settings.RememberFolder?recentFolders.GetReadingPage(folder,effRecursive,out folderPosition):null;
                    resume=preferred??saved;
                    if(resume!=null&&!InReadingFolder(resume,folder,effRecursive))resume=null;
                    if(!PicturePath.Comparer.Equals(saved,resume))folderPosition=null;
                }
                bool openFolderStrip=folderPosition!=null&&folderPosition.Strip&&refreshOrder==null;
                bool previewStrip=openFolderStrip&&FitsRemainingStripPage(folderPosition)&&await Task.Run(()=>File.Exists(resume));
                ScanResult completedScan=null;
                if(openFolderStrip&&!previewStrip) {
                    // The saved viewport may include a neighbor or a virtual archive entry.
                    decodeQueued.TrySetResult(true);
                    completedScan=await scanTask;
                }
                if(probe!=pathProbeVersion||token.IsCancellationRequested||!IsLoaded)return;
                if(refreshOrder==null&&(picked.Count>0||starsDirty||autoPending)&&(!ConfirmExitWithPicks(picked.Count)||probe!=pathProbeVersion||token.IsCancellationRequested))return;
                if(refreshOrder==null) {ForgetSelectionWork();LeaveMarksContext();catalogOptions=new CatalogOptions();catalogFiles=new string[0];}
                holdRenamedOrder=false;StopFolderSync();
                ClearBrowseHistory();ClearGridReturn();if(stripMode)ExitStripMode(false,false);
                ResetPdfSelection();
                if(viewCancellation!=null) viewCancellation.Cancel(); ++viewRevision; arranging=false; activeScan=null; listSource=null;
                StopSlideshow(); seekTimer.Stop(); ticket=++openVersion; scanning=true;
                recursiveRoot=effRecursive?folder:null; openedFolder=folder; skippedFolders=0;
                folderMonitor=monitor; pendingMonitor=null;
                if(gridGpu!=null)gridGpu.Reset();
                loader.Reset(clearCache); direction=1; ChoosePreviewEdge();
                if(!clearCache&&openingSource!=null) {
                    await Task.Run(()=>loader.RecheckOpeningFolder(folder,effRecursive,token),token);
                    if(ticket!=openVersion||probe!=pathProbeVersion||token.IsCancellationRequested||!IsLoaded)return;
                }
                bool resumeReady=previewStrip||resume!=null && (completedScan!=null?completedScan.Files.Contains(resume,PicturePath.Comparer):
                    await Task.Run(()=>ArchiveSource.Exists(resume) && (!isFolder || included.Contains(Path.GetExtension(resume)) && FileFilter.Compile(catalogOptions)(resume))));
                if(ticket!=openVersion || token.IsCancellationRequested || !IsLoaded) return;
                string initialPicture=resumeReady?resume:firstPicture;
                if(openingSource!=null&&openingSource.Comics!=null)ArchiveSource.ReleaseComicVolumes(openingSource.Comics.Identity);
                openingSource=new OpeningSource(new[]{path},folder:folder);
                waitingForOpeningFrame=refreshOrder==null;
                lastListOptions=new ListReadOptions {IncludeSubfolders=effRecursive,FolderExtensions=included};
                openingSource.RememberScan(isFolder||included.Contains(Path.GetExtension(path))?new[]{folder}:new[]{folder,path},lastListOptions);
                if(isFolder)BeginReadingResume(folder,resumeReady?folderPosition:null,effRecursive);
                files=initialPicture==null?new string[0]:new[]{initialPicture};
                catalogFiles=files;index=files.Length-1;gridStart=0;
                if(previewStrip) {
                    if(gridSide!=1)SetGridSide(1);
                    StartStrip(true);
                } else if(!openFolderStrip) {
                    startingPhoto=opening;opening=null;
                    try {if(index>=0)Navigate();else EmptyWork();}
                    finally {startingPhoto=null;}
                }
                decodeQueued.TrySetResult(true);
                if(!openFolderStrip)BeginScan(feed);
                var scan=await scanTask;
                if(ticket!=openVersion || token.IsCancellationRequested) return;
                PumpScan(); activeScan=null; scanning=false;
                var found=scan.Files; skippedFolders=scan.SkippedDirectories;
                if(!isFolder && !found.Contains(path,PicturePath.Comparer)) {
                    var extra=found.ToList(); extra.Add(path); extra.Sort(new NaturalOrder()); found=extra.ToArray();
                }
                catalogFiles=found;
                bool stayedAtInitial=isFolder&&!resumeReady&&PicturePath.Comparer.Equals(current,initialPicture);
                string targetAfterScan=openFolderStrip?initialPicture:stayedAtInitial&&(found.Length>0)?found[0]:(current??preferred);
                await ApplyCatalog(targetAfterScan,false,callerToken:token,firstDrawPath:isFolder&&!openFolderStrip?initialPicture:null,openFolderStrip:openFolderStrip&&!previewStrip);
                if(ticket==openVersion && !token.IsCancellationRequested) Notice(I18n.F("掃描完成 · {0} 張圖片",files.Length.ToString("N0"))+(skippedFolders>0?I18n.F(" · 略過 {0} 個目錄",skippedFolders):"")+(skippedZips>0?I18n.F(" · 略過 {0} 個壓縮檔",skippedZips):""));
            } catch(OperationCanceledException) { }
            catch(Exception ex) {
                if(probe==pathProbeVersion && !token.IsCancellationRequested) {
                    AppLog.Write("OpenPath","Failed to open "+AppLog.SafeName(path),ex);
                    if(ticket==openVersion) {PumpScan(); catalogFiles=files;}
                    Notice(I18n.T("無法開啟指定位置，請確認檔案是否存在或權限足夠（細節已記入紀錄檔）。"));
                }
            }
            finally {
                if(ticket==openVersion) { scanning=false; activeScan=null; PumpScan(); UpdateStatus(); }
                if(pendingMonitor!=null) pendingMonitor.Dispose();
                if(scanCancellation==request) scanCancellation=null;
                if(scanTask==null) request.Dispose();
                else FinishFolderScan(request,scanTask);
            }
        }
        static async void FinishFolderScan(CancellationTokenSource request,Task<ScanResult> scan) {
            if(!scan.IsCompleted) request.Cancel();
            try { await scan.ConfigureAwait(false); }
            catch(Exception) { /* The active OpenPath handles errors. Abandoned scans only need cleanup. */ }
            finally { request.Dispose(); }
        }
        static int PreviewEdgeFor(double needed) {
            return needed<=PdfSource.ReadingPreviewEdge ? PdfSource.ReadingPreviewEdge : needed<=4096 ? 4096 : 8192;
        }
        void ChoosePreviewEdge() {
            double needed=Math.Max(Math.Max(surface.ActualWidth,surface.ActualHeight),Math.Max(SystemParameters.PrimaryScreenWidth,SystemParameters.PrimaryScreenHeight))*surface.DeviceScale;
            previewEdge=PreviewEdgeFor(needed);
        }
        readonly RandomPages randomPages=new RandomPages();
        readonly BookPace bookPace=new BookPace();
        bool SingleBook {
            get {return gridSide==1&&!stripMode&&openingSource!=null&&BookPace.Matches(openingSource.SinglePath,current);}
        }
        int scanLead=1;
        IEnumerable<string> Neighbors() {
            int size=GridModes.Cells(gridSide);
            scanLead=settings.DisableBackgroundPreload?0:1;
            if(settings.DisableBackgroundPreload)return Enumerable.Empty<string>();
            int ahead=Math.Min(files.Length,settings.AheadLimit),behind=Math.Min(files.Length,settings.BehindLimit);
            // Opening a cell is evidence of inspection, not of a 48-photo
            // reading run. Cover the two possible arrow keys. Navigation
            // immediately restores the normal predictor, even on reversal.
            if(inspectingGridPhoto) {
                inspectingGridPhoto=gridSide==1 && returnGridSide>1 && !stripMode && !slidePlaying &&
                    PicturePath.Comparer.Equals(current,returnGridSelected);
                if(inspectingGridPhoto) {
                    bookPace.Reset();
                    return PrefetchPlan.Enumerate(files,index,direction,Math.Min(1,ahead),Math.Min(1,behind));
                }
            }
            // The slide deck owns randomness. It has already chosen the next
            // page, so do not ask a second random generator to guess it.
            if(slidePlaying&&settings.SlideRandom&&ReferenceEquals(slideSource,files)&&
               slideSide==gridSide&&slideWhole==settings.RandomWholePage&&slideDeck.Count>0) {
                bookPace.Reset();
                return slideDeck.Peek().Where(p=>!PicturePath.Comparer.Equals(p,current)).Take(ahead);
            }
            if(gridSide==1&&!stripMode&&!PdfSource.IsEntry(current)&&!randomPriority&&IsActive&&!readingDrag&&!slidePlaying) {
                var m=surface.Picture==null?null:surface.Picture.Metrics;
                bookPace.Window((object)openingSource??files,index,(long)(ReadingSeconds*1000),m==null?0:m.DecodeMs+m.ReadWaitMs,
                    settings.ResourceMode,ref ahead,ref behind);
            } else {
                bookPace.Reset();
                // Grids predict whole adjacent pages. The slide deck and random sampler
                // have their own destinations; don't walk the entire catalog as well.
                int lead=ResourcePolicy.PageLead(settings.ResourceMode);
                ahead=Math.Min(ahead,size*lead);
                behind=Math.Min(behind,size);
            }
            scanLead=Math.Max(1,Math.Max(ahead,behind));
            var nearby=PrefetchPlan.Enumerate(files,index,direction,ahead,behind);
            var random=settings.RandomWholePage && gridSide>1?randomSamples.Prepare(files,size).SelectMany(x=>x):randomPages.Prepare(files,SeparatePages?1:size,gridSide>1?PageStart:index).SelectMany(start=>Enumerable.Range(start,PageCount(start))).Select(i=>files[i]);
            var page=gridSide>1?PageNeighbors(ResourcePolicy.PageLead(settings.ResourceMode)):Enumerable.Empty<string>();
            var jumps=JumpPreloads.Pages(files,index).SelectMany(p=> { int n=Array.IndexOf(files,p);return Enumerable.Range(n,Math.Min(size,files.Length-n)).Select(i=>files[i]); });
            return PreloadOrder.Build(randomPriority,random,page,ReturnPreloads(),nearby,jumps)
                .Where(p=>!PicturePath.Comparer.Equals(p,current)).Distinct(PicturePath.Comparer);
        }
        void RandomJump() {if(files.Length==0)return;randomPriority=true; ActivateDeferredOrder();if(viewingMarks && pendingUnmarks.Count>0) {int at=LeaveMarkedPage(index);if(at<0) return;index=at;}
            if(settings.RandomWholePage && gridSide>1) {
                var sample=randomSamples.Take(files,GridModes.Cells(gridSide));if(sample.Length==0) return;
                RememberRandom();ClearGridReturn();pageTrail.Clear();samplePage=sample;gridStart=Array.IndexOf(files,sample[0]);index=gridStart;Navigate(applyRotationFilter:true);return;
            }
            int next=randomPages.Take(files,SeparatePages?1:GridModes.Cells(gridSide),gridSide>1?PageStart:index);
            if(next<0) { Notice(I18n.T("沒有其他完整頁面可隨機跳轉。"));return; }
            RememberRandom();JumpTo(next);
        }
        void Browse(int delta) {if(files.Length==0)return;StopRandomHold();randomPriority=false; ActivateDeferredOrder(); if(stripMode){StripJumpToIndex(index+delta);return;} if(gridSide>1) BrowseGridPage(delta);else Move(delta); }
        void RevealCurrent() { RevealPicture(FocusedPicture()); }
        async void RevealPicture(string path) {
            if(!RequirePictureTarget(path))return;
            try {
                string reveal=ArchiveSource.Container(path);
                string explorer=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe");
                bool exists=await Task.Run(()=>File.Exists(reveal));
                if(exists) {
                    Process.Start(new ProcessStartInfo(explorer,"/select,"+HeicHardware.Quote(Path.GetFullPath(reveal))) { UseShellExecute=false });
                    return;
                }
                string parent=Path.GetDirectoryName(reveal);
                if(!String.IsNullOrEmpty(parent)&&await Task.Run(()=>Directory.Exists(parent))) {
                    Process.Start(new ProcessStartInfo(explorer,HeicHardware.Quote(Path.GetFullPath(parent))) { UseShellExecute=false });
                    Notice(I18n.T("原檔已不存在，已為您開啟所屬資料夾。"));
                    return;
                }
                Notice(I18n.T("找不到檔案或其所屬資料夾。"));
            } catch(Exception ex) {
                AppLog.Write("Reveal","Failed to reveal "+AppLog.SafeName(path),ex);
                Notice(I18n.T("無法開啟檔案總管（細節已記入紀錄檔）。"));
            }
        }
        void Request(bool full) { RequestPicture(full,false); }
        void RequestForDisplay() {
            // A display change is not a reload. Keep the same image on screen
            // while a larger raster or a new color-managed texture is pending.
            RequestPicture(detailPath==current,SinglePhotoView && current==presentedPath &&
                surface.Picture!=null && !awaitingPicture && !resetViewOnLoad);
        }
        void RequestPicture(bool full,bool keepDisplayed) {
            // Finalizing the folder scan can reissue a preview for the same page.
            // Only navigation or a changed file invalidates RAW inspection.
            if(rawOwner!=null && ShowingDevelopedRaw && HasPresentedView)keepDisplayed=true;
            if(surface.ShowingHistory)surface.HoldHistory(SinglePhotoView ? current : null,full && awaitingPicture);
            if(current==null) return;
            // A single-page request would cancel the other visible pages at a seam.
            if(stripMode) {RequestStripWindow(true);QueuePdfZoomRender();return;}
            UpdatePdfPreviewViewport(current);
            requestStarted=Stopwatch.GetTimestamp();loadingDetail=full;
            if(!full&&current!=presentedPath)loader.BeginReaderInput();
            if(!full&&current!=presentedPath&&PdfSource.IsEntry(current))readingMetrics.Input();
            Picture ready;
            bool preload=!settings.DisableBackgroundPreload;
            loader.ConfigureNeighbors(preload?files.Length:0,0);
            if(SinglePhotoView)SyncPhotoMonitor();
            ConfigureSingleGpu();
            LoadRequest job;
            if(startingPhoto!=null && !full && files.Length==1 && !slidePlaying && !randomPriority && !readingDrag &&
               startingPhoto.Matches(current,CurrentPhotoFit(),photoDisplay)) {
                ready=null;
                job=loader.RequestOpening(startingPhoto,index,(int)Math.Ceiling(imageHost.ActualHeight*surface.DeviceScale),preload);
                startingPhoto=null;
            } else job=loader.Request(current,full?0:GridEdge,Neighbors(),GridEdge,out ready,Math.Max(0,files.Length-1),gridSide>1?VisiblePage():null,gridSide>1?(preload?previewEdge:Loader.GridVisibleOnly):0,
                PdfReadingPagesAhead(current,index,direction),SinglePhotoView,fit:CurrentPhotoFit(),
                screenRows:SinglePhotoView?(int)Math.Ceiling(imageHost.ActualHeight*surface.DeviceScale):0,
                readingIndex:gridSide>1?GridComparisonStart:!stripMode&&!SingleBook&&!slidePlaying&&!randomPriority&&!readingDrag?index:-1,
                skipOriginalPrediction:!preload||slidePlaying||readingDrag,
                returnCells:SinglePhotoView && inspectingGridPhoto && returnGridSide>1 && !slidePlaying &&
                    PicturePath.Comparer.Equals(current,returnGridSelected)?returnGridBases:null);
            version=job.Version;
            if(SinglePhotoView) {
                if(!photoTimings.Current(playbackPageVersion))photoTimings.Begin(playbackPageVersion,requestStarted,full);
                photoTimings.Lookup(playbackPageVersion,ready!=null);
            }
            if(ready==null&&pdfQualityRunning!=null&&!PicturePath.Comparer.Equals(pdfQualityRunning.Path,current))
                pdfZoomRenderJob.Cancel();
            if(ready!=null) LoadedPicture(job,ready,0,true,null);
            else if(!full && !keepDisplayed) {
                // If a non-thumbnail preview (e.g. from grid) is already cached, show it immediately while loading target detail.
                var small=job.Startup?null:loader.GetAnyPreview(current);
                if(small!=null && stripReturnPath==null && !(small.Metrics!=null && small.Metrics.UsedEmbeddedThumbnail) &&
                    (!small.PdfTextReadingPage||!PendingPdfQualityScale().HasValue&&(gridSide>1||settings.PdfPageRenderWidth==0))) {
                    if(gridSide==1 && !small.IsPdf)job.DisplayedPreview=small;
                    surface.Picture=small;presentedPath=current;presentedPosition=(index+1)+"/"+files.Length;
                    bool freshLoad=resetViewOnLoad;
                    if(resetViewOnLoad) { surface.RetainFitPlacement=false; surface.Rotation=ViewTurns(current)*90; if(viewLock==null)surface.FlipHorizontal=stripMirrors.Contains(current); surface.FitMode=true; surface.FillMode=false; resetViewOnLoad=false; }
                    bool restoredPdfZoom=false;
                    if(gridSide>1) ApplyCellViewport(PageSlot(index),surface,GridViewport);
                    else if(viewLock!=null) ApplyViewport(surface,viewLock);
                    else if(freshLoad && (restoredPdfZoom=ApplyPendingPdfZoom())) { }
                    else if(freshLoad && ApplyInitialPdfReadingZoom()) { }
                    else if(freshLoad && TryApplyAutoLongImageScroll(false)) { }
                    else if(surface.FitMode) surface.Fit(surface.FillMode); else surface.Refresh();
                    awaitingPicture=false; surface.AcceptInput=true;
                    ApplyReadingSeekPosition();
                    RestoreSingleReadingPosition();
                    MatchPhotoPixels();
                    hint.Visibility=Visibility.Collapsed;
                    if(!ResumeRawReview() && restoredPdfZoom) Detail();
                } else {
                    awaitingPicture=true; surface.AcceptInput=false;
                    hint.Text=HoldingOldPicture?I18n.T("正在載入… · 暫留上一張圖片"):I18n.T("正在載入…");
                    hint.Visibility=Visibility.Collapsed;
                    loadingHint.Stop();loadingHint.Start();
                    if(settings.JpegHistory)ShowHistory(job);
                }
            }
            RefreshGrid();UpdateRetryActions();
        }
        void Navigate(bool applyRotationFilter=false) {
            AppLog.LastAction=AppLog.ActionKind.Navigate;
            hiddenGridTarget=null;pendingCrop=null;
            if(switchingWork) return;
            ReleaseRawInspection(!stripMode && gridSide==1 && index>=0 && index<files.Length?files[index]:null);
            StopPdfPageScroll();
            pdfScrollDirection=pdfScrollCrossing;
            playbackPageVersion++;ResetSlideTimer();if(!slideAdvancing){slideSource=null;slideDeck.Clear();}
            seekTimer.Stop();
            if(applyRotationFilter&&rotationFilterHold.Count>0) {
                ApplyRotatedSizeFilter();
                if(files.Length==0){loader.Cancel();version=-1;EmptyWork();return;}
            }
            if(index<0 || index>=files.Length) return;
            if(stripMode||gridSide!=1||files[index]!=readingSeekPath)readingSeekPath=null;
            if(pendingResume!=null&&(openingSource!=resumeOwner||files[index]!=pendingResume.Page))pendingResume=null;
            if(stripMode) { StripSyncAfterNavigate(); return; }
            if(gridSide!=1||!PicturePath.Comparer.Equals(stripReturnPath,files[index]))
                stripReturnPath=null;
            bool changesPicture=!PicturePath.Comparer.Equals(current,files[index]);
            if(stripReturnPath==null)RememberPdfZoomForNavigation(files[index]);
            if(!restoringBrowse||(fitAfterUnlock&&changesPicture))pendingView=null;
            if(changesPicture||gridSide!=1)ResetPdfSelection();
            if(changesPicture)fitAfterUnlock=false;
            longImageScrollActive=false; pendingLongImageAutoScroll=false; longImageEdgeBuffer.Reset();
            surface.CancelFastPending();if(gridSide==1) StopAnimation(); else surface.AnimationFrame=null;infoDynamicAt=0;current=files[index];if(pendingRotationPath!=current)pendingRotationPath=null; detailPath=null;loadingDetail=false;firstVisibleLogged=false; timing=""; resetViewOnLoad=true;
            // Keep the current pixels until the next frame is ready; RAM hits swap in this same UI event.
            // Filename is committed with the presented picture, not the requested target.
            photoTimings.End();
            if(SinglePhotoView)photoTimings.Begin(playbackPageVersion,Stopwatch.GetTimestamp());
            rawWindow.Advance(playbackPageVersion-1,playbackPageVersion,RawReviewLocked());
            PrepareGridSelection();Request(false); UpdateStatus();
        }
        void Move(int delta) {
            if(files.Length==0) return;
            CancelOppositeComicJump(delta);
            if((index+delta<0||index+delta>=files.Length)&&TryComicJump(Math.Sign(delta)))return;
            int next=Math.Max(0,Math.Min(files.Length-1,index+delta));if(next!=index) next=LeaveMarkedPage(next);if(next<0) return;
            if(next!=index||rotationFilterHold.Count>0) { direction=delta>=0?1:-1; index=next; Navigate(applyRotationFilter:true);
                if(index==(direction>0?files.Length-1:0))TryComicJump(direction,warm:true);
            }
            else if(scanning && delta>0) Notice(I18n.T("已到目前最後一張，仍在掃描。"));
        }
        bool zoomingPreparedRaw;
        void Detail() {
            if(zoomingPreparedRaw || awaitingPicture || current==null || detailPath==current || surface.Picture==null) return;
            if(surface.Picture.PdfDirectOriginal) {QueuePdfZoomRender();return;}
            if(RegionEnabled()) {
                var shown=surface.Picture;
                bool ready=loader.JoinOriginal(current,shown);
                if(!ready && (!shown.Region.Failed || (long)shown.Width*shown.Height>TallImagePolicy.MaxFullPixels))return;
            }
            if(CanUsePhotoPreview && PhotoPreviewEnough(surface.Picture))return;
            if(gridSide==1 && !stripMode && surface.Rotation%360==0 && LongRasterSource.Active(surface.Picture))return;
            if(surface.Picture.PixelWidth>=surface.Picture.Width && surface.Picture.PixelHeight>=surface.Picture.Height) return;
            detailPath=current; Request(true);
            if(loadingDetail && SinglePhotoView)UpdateInfo();
        }
        void LoadedPicture(LoadRequest req,Picture pic,long ms,bool hit,string error) {
            if(!IsLoaded)return;
            if(pic!=null && pic.Direct!=null) {
                PresentSingleGpu(req,pic,ms,hit);
                return;
            }
            CommitLoadedPicture(req,pic,ms,hit,error);
            if(surface.Picture==null || surface.Picture.Direct==null) {surface.SingleImage=null;ReleaseRetained();}
        }
        internal static bool PreferDisplayedPreview(Picture shown,Picture incoming) {
            return shown!=null && incoming!=null && incoming.FitRaster && !shown.IsPdf && !incoming.IsPdf &&
                shown.Width==incoming.Width && shown.Height==incoming.Height && shown.Orientation==incoming.Orientation &&
                (shown.Metrics==null || !shown.Metrics.UsedEmbeddedThumbnail) &&
                shown.PixelWidth>=incoming.PixelWidth && shown.PixelHeight>=incoming.PixelHeight &&
                (shown.PixelWidth>incoming.PixelWidth || shown.PixelHeight>incoming.PixelHeight);
        }
        void CommitLoadedPicture(LoadRequest req,Picture pic,long ms,bool hit,string error) {
            if(stripMode) {
                if(req.Version!=version) return;
                SyncStripVisibleAspects(true);
                stripSurface.Redraw(stripAnimating);
                UpdatePdfTraditional();
                QueuePdfZoomRender();
                UpdateInfo();
                UpdateRetryActions();
                RefreshInspectorIfOpen();
                return;
            }
            if(req.Version!=version || req.Path!=current) return;
            if(rawOwner!=null && ShowingDevelopedRaw && HasPresentedView) {
                loadingDetail=false;
                if(pic==null || pic.SourceStamp==null || FileStamp.Same(pic.SourceStamp,surface.Picture.SourceStamp))return;
                ReleaseRawInspection();
            }
            pageLoadErrorPath=error!=null?current:null;
            if(error!=null) {
                pendingCrop=null;
                waitingForOpeningFrame=false; // A broken first file must not trap the reader.
                AppLog.Write("Decode",AppLog.SafeName(current)+" (edge="+req.Edge+") -> "+error);
                if(req.Edge==0 && awaitingPicture && SinglePhotoView) {
                    // Early inspection may still be holding a different photo.
                    // Do not enable commands on it. Obtain this target's fit
                    // before allowing a retry of the failed original.
                    pendingZoomPage=-1;
                    detailPath=null;
                    Request(false);
                    Notice(I18n.T("原尺寸載入失敗；已保留預覽畫面。"));
                    return;
                }
                pendingRotationPath=null;
                loadingDetail=false;loadingHint.Stop();awaitingPicture=false;surface.AcceptInput=true;if(req.Edge==0) detailPath=current;else {surface.Picture=null;presentedPath=presentedPosition=null;surface.ReleaseFastView();surface.Refresh();}
                if(gridSide>1 && req.Edge==0) Notice(I18n.T("原尺寸載入失敗；已保留預覽畫面。"));
                hint.Text=req.Edge==0?I18n.T("原尺寸載入失敗；已保留預覽畫面。"):I18n.F("無法顯示 {0}。\n可按 ←／→ 瀏覽其他圖片，或重試載入。",Path.GetFileName(current));
                hint.Visibility=gridSide>1?Visibility.Collapsed:Visibility.Visible; UpdateRetryActions();
                if(req.Edge!=0 && TrySkipBrokenSlide()) { UpdateStatus(); return; }
                StopSlideshow();UpdateStatus();return;
            }
            slideConsecutiveErrors=0;
            if(error==null && pic!=null && pic.Metrics!=null && pic.Metrics.UsedEmbeddedThumbnail &&
               PicturePath.Comparer.Equals(presentedPath,current) && surface.Picture!=null && pic.Bytes<=surface.Picture.Bytes) return;
            // Never reuse pixels from a prior request (F5, ICC change, replacement).
            if(gridSide==1 && req.DisplayedPreview==surface.Picture && presentedPath==current &&
               PreferDisplayedPreview(req.DisplayedPreview,pic))pic=req.DisplayedPreview;
            if(rawInspectPending && gridSide==1 && HasPresentedView && pic!=null && pic!=surface.Picture &&
               FileStamp.Same(pic.SourceStamp,surface.Picture.SourceStamp)) {
                // A larger embedded JPEG may arrive between request and full RAW.
                // Keep the selected point, including a focus layer already on screen.
                bool swap=surface.Rotation%180!=0;
                double x=pic.Width/(double)surface.Picture.Width,y=pic.Height/(double)surface.Picture.Height;
                surface.Pan=new Vector(surface.Pan.X*(swap?y:x),surface.Pan.Y*(swap?x:y));
                if(surface.EarlyRaw!=null)surface.FocusSource=pic;
            }
            loadingDetail=false;loadingHint.Stop();awaitingPicture=false; surface.AcceptInput=true;
            TraceSinglePicture(pic,hit);
            surface.Picture=pic;presentedPath=current;presentedPosition=(index+1)+"/"+files.Length;if(req.Reduced) pageLoadErrorPath=current;if(req.Reduced) Notice(I18n.T("記憶體不足，暫用較低解析度。可從載入提示重試。"));
            if(gridSide==1 && !PdfSource.IsEntry(current))loader.Presented(req,pic);
            if(gridSide==GridModes.PairSide) ApplyPairSpreadLayout();
            bool freshLoad=resetViewOnLoad;
            bool useLockedView=resetViewOnLoad&&gridSide==1&&viewLock!=null;
            bool restoredPdfZoom=false;
            if(resetViewOnLoad) {
                surface.RetainFitPlacement=false; surface.Rotation=ViewTurns(current)*90; if(viewLock==null) surface.FlipHorizontal=stripMirrors.Contains(current); surface.FitMode=true; surface.FillMode=false;resetViewOnLoad=false;
            }
            if(freshLoad&&gridSide==1&&ApplyStripReturnView())restoredPdfZoom=true;
            else if(gridSide>1||useLockedView) {
                var view=gridSide>1?GridViewport:viewLock;
                if(pendingView!=null&&pendingView.Path==current&&HasPresentedView) {
                    surface.Rotation=pendingView.Rotation;
                    pendingView=null;
                }
                if(gridSide>1)ApplyCellViewport(PageSlot(index),surface,view);
                else ApplyViewport(surface,view);
            } else if(freshLoad && (restoredPdfZoom=ApplyPendingPdfZoom())) { }
            else if(freshLoad && ApplyInitialPdfReadingZoom()) { }
            else if(freshLoad && TryApplyAutoLongImageScroll(sequentialHeld||randomHeld)) { }
            else if(surface.FitMode&&!surface.RetainFitPlacement)surface.Fit(surface.FillMode,sequentialHeld||randomHeld);else surface.Refresh(sequentialHeld||randomHeld);
            UpdateRetryActions();
            ApplyDetailZoom();
            if(singleLoupeActive||leftLoupeActive) ApplyMiddleLoupeToCurrent();
            RestorePendingView();
            RotateWhenReady(req.Path);
            ApplyReadingSeekPosition();
            RestoreSingleReadingPosition();
            ResumePendingCrop();
            hint.Visibility=Visibility.Collapsed;
            double elapsed=(Stopwatch.GetTimestamp()-requestStarted)*1000.0/Stopwatch.Frequency;
            long elapsedMs=(long)Math.Round(elapsed);
            var m=pic.Metrics;
            string fmt=m!=null&&!String.IsNullOrEmpty(m.Format)?m.Format:(Path.GetExtension(req.Path)??"").TrimStart('.').ToUpperInvariant();
            bool isUpgrade=req.Edge==0||(firstVisibleLogged&&!(m!=null&&m.UsedEmbeddedThumbnail));
            if(isUpgrade) {
                loader.Diagnostics.RecordDetailReady(fmt,pic.Engine,elapsedMs,req.WaitActiveMs,m!=null?m.ReadWaitMs:0,m!=null?m.ProbeMs:0,m!=null&&m.ProbeCacheHit,m!=null?m.DecodeMs:0);
                timing=I18n.T("細節")+" "+elapsed.ToString("0.0",CultureInfo.InvariantCulture)+" ms";
            } else {
                firstVisibleLogged=true;
                loader.Diagnostics.RecordNavigation(new NavigationRecord {
                    FirstVisibleMs=elapsedMs,
                    WaitActiveMs=req.WaitActiveMs,
                    ReadWaitMs=m!=null?m.ReadWaitMs:0,
                    ProbeMs=m!=null?m.ProbeMs:0,
                    DecodeMs=m!=null?m.DecodeMs:0,
                    CacheHit=hit,
                    ProbeCacheHit=m!=null&&m.ProbeCacheHit,
                    EmbeddedPreview=m!=null&&m.UsedEmbeddedThumbnail,
                    Engine=pic.Engine,
                    Format=fmt
                });
                timing=(hit?(pic.Direct!=null?"VRAM ":"RAM "):m!=null&&m.UsedEmbeddedThumbnail?I18n.T("預覽")+" ":I18n.T("就緒")+" ")+elapsed.ToString("0.0",CultureInfo.InvariantCulture)+" ms";
            }




            UpdateStatus();
            if(gridSide==GridModes.PairSide) QueueGridRefresh();
            if(gridSide==1) StartAnimationIfNeeded(current);
            else ApplyGridAnimationFrames();
            RefreshInspectorIfOpen();
            SchedulePhotoResize();
            if(!ResumeRawReview() && (useLockedView||restoredPdfZoom)&&!surface.FitMode)Detail();



        }
        void OnTierChanged(object sender,EventArgs e) {
            AppLog.DisplayTier=RenderCapability.Tier>>16;
            if(settings.ComicClarityStyle!=0)RefreshComicClarity();
            UpdateDiagnostics();
        }
        void UpdateDiagnostics() {
            TrimRawCache();
            int tier=RenderCapability.Tier>>16;
            cacheSummary="   "+(loader.CacheBytes/(1024.0*1024*1024)).ToString("0.00")+" GiB · "+I18n.F("快取 {0} 份",loader.CacheCount)+" · "+loader.PreloadStatus;
            status.ToolTip=I18n.F("已快取 {0} 個影像版本；像素預算 {1} GiB",loader.CacheCount,(loader.CacheBudget/(1024.0*1024*1024)).ToString("0.0"))+"\n"+
                "WPF Tier "+tier+I18n.T(tier==0?"：軟體呈現":"：具硬體加速能力（不代表每幀均由 GPU 處理）")+"\n"+
                I18n.T("JPEG / HEIC 路徑：")+I18n.T(Decoder.UseGpu?"GPU 優先":"CPU")+"；"+GpuJpeg.DeviceName+"\n"+
                (surface.Picture==null?"":surface.Picture.Detail+"\n")+
                (recursiveRoot==null?"":I18n.F("遞迴根目錄：{0}；略過目錄：{1}",recursiveRoot,skippedFolders)+"\n")+
                I18n.F("排序：{0}；目錄分組：{1}；篩選：{2}",catalogOptions.Sort,catalogOptions.GroupDirectories,catalogOptions.Filter)+"\n"+
                I18n.T("拍攝日期：")+(surface.Picture==null?"":PhotoDates.CachedText(current))+"\n"+
                I18n.T("最近預載錯誤：")+loader.LastPreloadError+"\n"+
                I18n.F("預載工作數：{0}；等待／執行：{1}",settings.Workers,loader.PendingPreloads)+"\n"+
                loader.MemoryDetail+"\n"+
                I18n.F("圖片區實體像素：{0} × {1}",Math.Round(surface.ActualWidth*surface.DeviceScale),Math.Round(surface.ActualHeight*surface.DeviceScale))+"\n"+
                I18n.T("時間為請求到 UI 取得像素，含前景排隊，不含實際螢幕呈現。");
            UpdateStatus();
        }
        void UpdateStatus() {
            UpdateRawViewport();
            NoteRecentPage();
            RefreshPinnedActionBar();
            if(!stripMode && longRows!=null && !RegionEnabled() && (gridSide!=1 || !LongRasterSource.Active(surface.Picture) ||
                surface.Rotation%360!=0 || surface.Zoom*surface.DeviceScale*surface.Picture.Width<=surface.Picture.PixelWidth))
                longRows.Reset();
            if(detailPathActive!=null&&(detailPathActive!=current||!DetailSingleImage))CloseDetailView();
            UpdateSelectionButtons();
            QueueFileSearch();
            if(pdfSearchDocument!=null&&!IsPdfPageOf(current,pdfSearchDocument))ResetPdfSearch();
            UpdatePdfSearchBoxes();
            UpdateViewLockControl();
            UpdatePdfTraditional();
            QueuePdfZoomRender();

            RefreshGrid();
            if((gridSide>1 || stripMode) && files.Length>0) hint.Visibility=Visibility.Collapsed;
            if(welcomeRoot!=null) {
                bool showWelcome=files.Length==0&&!benchmarking&&!scanning&&!incomingBusy;
                welcomeRoot.Visibility=showWelcome?Visibility.Visible:Visibility.Collapsed;
                welcomeOpenBtn.Content=I18n.T(EmptyFilteredList?"修改排序／篩選…":"開啟圖片…");
                welcomeFolderBtn.Content=I18n.T(EmptyFilteredList?"暫停篩選":"開啟資料夾…");
            }
            UpdateReadingProgress();
            if(files.Length==0) StopAnimation();
            UpdateInfo();
            RefreshInspectorIfOpen();
        }
        bool longImageScrollActive,pendingLongImageAutoScroll;
        double longImageLastViewportHeight;
        readonly LongImageScrollEdgeBuffer longImageEdgeBuffer=new LongImageScrollEdgeBuffer();
        bool TryApplyAutoLongImageScroll(bool moving) {
            if(gridSide!=1 || stripMode || viewLock!=null || !settings.AutoLongImageScroll || surface.Picture==null) {
                longImageScrollActive=false; pendingLongImageAutoScroll=false; longImageEdgeBuffer.Reset(); return false;
            }
            if(surface.ActualWidth<=1 || surface.ActualHeight<=1) {
                longImageScrollActive=false; pendingLongImageAutoScroll=true; longImageEdgeBuffer.Reset(); return false;
            }
            pendingLongImageAutoScroll=false;
            double rw=surface.Rotation%180==0?surface.Picture.Width:surface.Picture.Height;
            double rh=surface.Rotation%180==0?surface.Picture.Height:surface.Picture.Width;
            if(!TallImagePolicy.IsLongScrollCandidate(rw,rh,surface.ActualWidth,surface.ActualHeight)) {
                longImageScrollActive=false; longImageEdgeBuffer.Reset(); return false;
            }
            double z,px,py;
            TallImagePolicy.ComputeFitWidthTopAligned(rw,rh,surface.ActualWidth,surface.ActualHeight,out z,out px,out py);
            if(surface.Picture.IsPdf&&pdfScrollDirection<0)py=-py;
            surface.FillMode=false; surface.FitMode=false;
            surface.Zoom=z; surface.Pan=new Vector(px,py);
            longImageScrollActive=true; longImageLastViewportHeight=surface.ActualHeight; longImageEdgeBuffer.Reset();
            surface.Refresh(moving);
            if(surface.Zoom*surface.DeviceScale>(double)surface.Picture.PixelWidth/surface.Picture.Width) Detail();
            return true;
        }
        void RefitLongImageOnResize() {
            if(gridSide!=1 || stripMode || viewLock!=null || !HasPresentedView || surface.ActualWidth<=1 || surface.ActualHeight<=1) return;
            if(pendingLongImageAutoScroll) {
                pendingLongImageAutoScroll=false;
                if(surface.FitMode && TryApplyAutoLongImageScroll(true)) return;
            }
            if(!longImageScrollActive || surface.FitMode) return;
            double rw=surface.Rotation%180==0?surface.Picture.Width:surface.Picture.Height;
            double rh=surface.Rotation%180==0?surface.Picture.Height:surface.Picture.Width;
            if(!settings.AutoLongImageScroll || !TallImagePolicy.IsLongScrollCandidate(rw,rh,surface.ActualWidth,surface.ActualHeight)) {
                longImageScrollActive=false; longImageEdgeBuffer.Reset();
                surface.Fit(false,true);
                return;
            }
            double z,px,py;
            double prevVh=longImageLastViewportHeight>1?longImageLastViewportHeight:surface.ActualHeight;
            TallImagePolicy.ComputeFitWidthPreservingProgress(rw,rh,surface.Zoom,surface.Pan.Y,prevVh,surface.ActualWidth,surface.ActualHeight,out z,out px,out py);
            surface.Zoom=z; surface.Pan=new Vector(px,py);
            longImageLastViewportHeight=surface.ActualHeight;
            surface.Refresh(true);
            if(surface.Zoom*surface.DeviceScale>(double)surface.Picture.PixelWidth/surface.Picture.Width) Detail();
        }
        bool ScrollsCurrentPage {
            get {return longImageScrollActive||(HasPresentedView||WaitingForPdfScrollPage)&&
                surface.Picture.IsPdf&&!singleLoupeActive&&!leftLoupeActive;}
        }
        bool WaitingForPdfScrollPage {
            get {return awaitingPicture&&surface.Picture!=null&&surface.Picture.IsPdf&&
                presentedPath!=null&&String.Equals(PdfDocumentOf(presentedPath),PdfDocumentOf(current),StringComparison.OrdinalIgnoreCase);}
        }
        double SinglePageScrollExtent {
            get {
                if(gridSide!=1||stripMode||!surface.AcceptInput||surface.Picture==null||!ScrollsCurrentPage)return 0;
                // A filled PDF can extend past the viewport even in automatic fit mode.
                if(surface.FitMode&&!surface.Picture.IsPdf)return 0;
                double overflow=SingleReadingHeight()-surface.ActualHeight;
                // Ignore roundoff at exact fit, preserving the old long-photo tolerance.
                return overflow>(surface.Picture.IsPdf?0.001:1.0)?overflow*0.5:0;
            }
        }
        bool ScrollOneScreen(int dir,bool allowTurn) {
            if(stripMode) {
                if(!allowTurn&&comicJump!=null&&!readingWholeComic&&comicDirection==dir&&comicScroll!=0)return true;
                stripQualityAction=dir>0?"PageDown":"PageUp";
                StripScrollBy(dir*StripPlan.PageScrollStep(StripViewportHeight()),settings.StripSmoothScroll);
                return true;
            }
            return ScrollLongImage(dir,StripPlan.PageScrollStep(surface.ActualHeight),allowTurn,true);
        }
        bool ScrollLongImage(int dir,double stepPx,bool allowConfirm=true,bool screenStep=false) {
            CancelOppositeComicJump(dir);
            pdfSearchRevealPath=null;
            if(gridSide==1&&!stripMode&&WaitingForPdfScrollPage)return true;
            double maxPanY=SinglePageScrollExtent;
            if(maxPanY<=0)return false;
            double minPanY=-maxPanY;
            if(surface.Picture.IsPdf)return ScrollPdfPage(dir,stepPx,maxPanY,allowConfirm,screenStep);
            long nowMs=Stopwatch.GetTimestamp()*1000L/Stopwatch.Frequency;
            double nextPanY;
            int action=longImageEdgeBuffer.Step(surface.Pan.Y,minPanY,maxPanY,stepPx,dir,nowMs,out nextPanY,allowConfirm);
            if(action==0) {
                if(Math.Abs(nextPanY-surface.Pan.Y)>0.01) {
                    surface.Pan=new Vector(surface.Pan.X,nextPanY);
                    surface.Refresh(true);
                }
                return true;
            }
            if(action==1) {
                surface.Pan=new Vector(surface.Pan.X,nextPanY);
                surface.Refresh(false);
                Notice(I18n.T(dir>0?"已到底部，再滾一次切下一張":"已到頂部，再滾一次切上一張"));
                return true;
            }
            Browse(dir);
            return true;
        }
        void ZoomPercent(int percent) {ZoomRequested(percent,false);}
        void ZoomRequested(int percent,bool alreadyTimed) {
            if(stripMode) {
                if(settings.StripUniformWidth)CaptureStripWidthReference();
                StripSetPhysicalZoom(percent/100.0);
                return;
            }
            if(gridSide>1){OpenGridPercent(percent);return;}
            if(!alreadyTimed && SinglePhotoView && percent>=100 && (awaitingPicture || surface.AcceptInput) && !singleLoupeActive && !leftLoupeActive) {
                photoTimings.Begin(playbackPageVersion,Stopwatch.GetTimestamp(),true);
                if(!awaitingPicture && current==presentedPath && surface.Picture!=null && PhotoPixelsCover(surface.Picture,1))
                    photoTimings.Lookup(playbackPageVersion,true);
            }
            if(awaitingPicture && SinglePhotoView && percent>=100) {
                pendingZoomPage=playbackPageVersion;pendingPercent=percent;
                pendingZoomTimed=true;
                pendingFactor=0;pendingAnchor=new Point();
                // The overview worker probes the header and supplies the
                // region identity. ApplyDetailZoom will fall back if ineligible.
                if(percent==100 && (settings.HugePhotoRegions || settings.PhotoRegionFirst) &&
                   !ArchiveSource.IsEntry(current) && LongRasterSource.Supports(current))return;
                // Replace a queued fit with the actual foreground demand. A
                // running native decode may finish, but its ticket is stale.
                // Keep the overview path for formats requiring a probe first.
                if(!loadingDetail && Loader.CatalogRaster(current,true) && !ArchiveSource.IsEntry(current)) {
                    detailPath=current;
                    Request(true);
                }
                return;
            }
            if(!surface.AcceptInput || surface.Picture==null) return;
            longImageScrollActive=false;pendingLongImageAutoScroll=false;longImageEdgeBuffer.Reset();pendingView=null;resetViewOnLoad=false;
            if(singleLoupeActive||leftLoupeActive) { ZoomSingleLoupePercent(percent); return; }
            // For RAW inspection keep the subject already under the centre.
            // Starting a new fit or opening a non-RAW picture is unchanged.
            // SetPercent/Scale normally request a full-size JPEG synchronously.
            // When inspecting a prepared RAW, keep its fit preview until delivery.
            zoomingPreparedRaw=percent>=100 && CanSkipRawJpeg();
            try {
                if(percent>=100 && SinglePhotoView && !surface.FitMode && surface.Zoom>0 &&
                   surface.Pan.LengthSquared>0 && !ArchiveSource.IsEntry(current) &&
                   RawDevelopment.BayerExtension(Path.GetExtension(current)))
                    surface.Scale(percent/(100.0*surface.DeviceScale*surface.Zoom),
                        new Point(surface.ActualWidth/2,surface.ActualHeight/2));
                else surface.SetPercent(percent);
            } finally {zoomingPreparedRaw=false;}
            if(percent==100 && RawSingleFile())rawWindow.Explicit(playbackPageVersion);
            else rawWindow.Clear();
            if(percent>=100)InspectRaw();
        }
        void StopSlideshow() { ResetSlideTimer();if(!slideAdvancing){slideSource=null;slideDeck.Clear();} }
        void UpdateChrome() {
            StyleOverlays();
            UpdateStripUniformWidthControl();
            UpdateMenuVisibility();
            bottom.Visibility=Visibility.Collapsed;
            overlayInfo.Foreground=infoMode==1?Brushes.Lime:new SolidColorBrush(Color.FromArgb(190,195,200,208));
            filename.Foreground=new SolidColorBrush(Color.FromArgb(190,195,200,208));status.Foreground=infoMode==1?Brushes.Lime:ColorBrush(158,172,190);
            filename.Visibility=status.Visibility=InfoVisible?Visibility.Visible:Visibility.Hidden;
            infoPanel.Visibility=InfoVisible?Visibility.Visible:Visibility.Collapsed;PositionSinglePickCheck();RefreshGrid();
        }
        Rect savedWindowBounds;
        void ToggleFullscreen() {
            double physicalZoom=surface.Zoom*surface.DeviceScale;
            if(!fullScreen) { savedWindowBounds=RestoreBounds;MinWidth=MinHeight=0;oldState=WindowState; oldStyle=WindowStyle; oldResizeMode=ResizeMode; WindowState=WindowState.Normal; WindowStyle=WindowStyle.None; ResizeMode=ResizeMode.CanMinimize;FillCurrentMonitor(); }
            else { WindowState=WindowState.Normal; WindowStyle=oldStyle; ResizeMode=oldResizeMode;MinWidth=320;MinHeight=240;if(!savedWindowBounds.IsEmpty) {Left=savedWindowBounds.Left;Top=savedWindowBounds.Top;Width=savedWindowBounds.Width;Height=savedWindowBounds.Height;}WindowState=oldState; }
            fullScreen=!fullScreen; UpdateChrome(); ResetReadingIdle();
            HideHoverUi();RefreshPinnedActionBar();
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(delegate {
                RefreshDisplayView(physicalZoom,false);
                ChoosePreviewEdge();ChooseGridEdge();
                // F11 on the same display only changes presentation. Keep the
                // live preload plan and avoid copying a direct texture again.
                if(CanKeepPhotoPlan())return;
                if(current!=null)RequestForDisplay();
            }));
        }
        bool HasRescanSource {
            get {return viewingMarks||listSource!=null||openedFolder!=null||inSubset||openingSource!=null||recursiveRoot!=null||catalogFiles.Length>0;}
        }
        void Reopen() {
            if(!HasRescanSource)return;
            PhotoMetadata.Rescan();
            infoDataPath=sizePath=null;
            CancelRawInspection();
            if(viewingMarks) RefreshIncoming(new[]{settings.MarkListPath});
            else if(listSource!=null) RefreshIncoming(new[]{listSource},lastListOptions);
            else if(openedFolder!=null && folderMonitor!=null) RequestFolderRefresh();
            else if(inSubset) RefreshSubset();
            else if(openingSource!=null) RefreshIncoming(openingSource.OtherPaths,scans:openingSource.Scans);
            else if(recursiveRoot!=null||openedFolder!=null) RefreshIncoming(new[]{recursiveRoot??openedFolder},lastListOptions);
            else RefreshIncoming(catalogFiles.Select(p=>ArchiveSource.IsEntry(p)?ArchiveSource.Container(p):p).Distinct(PicturePath.Comparer).ToArray());
        }
        bool ConfirmExitWithPicks(int count) {
            // A modal dialog pumps timers. Let a started publication finish
            // before describing unsaved work, and hold queued writes meanwhile.
            pausePickSave++;
            try {
                var current=PickSessionGuard();
                if(autoWriting!=null&&!RunPickSessionJob(this,t=>pickWriteTask))return false;
                if(!current())return false;
                if(!starsDirty&&!autoPending&&count==0)return true;
                return ShowPickExitPrompt(count)&&current();
            }finally {pausePickSave--;}
        }
        bool ShowPickExitPrompt(int count) {
            var dlg=new Window {
                Owner=this,Title=I18n.T("勾選視窗"),FlowDirection=UiFlowDirection,
                Width=440,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize,
                WindowStartupLocation=WindowStartupLocation.CenterOwner,
                Background=new SolidColorBrush(Color.FromRgb(28,32,40)),Foreground=Brushes.White
            };
            var root=new StackPanel { Margin=new Thickness(20) };
            root.Children.Add(new TextBlock {
                Text=starsDirty||autoPending?I18n.T("挑片進度尚未儲存，繼續將捨棄未儲存的變更。"):I18n.F("繼續將清除目前的 {0} 張勾選。",count),
                TextWrapping=TextWrapping.Wrap,FontSize=14,Margin=new Thickness(0,0,0,18)
            });
            var row=new WrapPanel { Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right };
            var yesBtn=new Button { Content=starsDirty||autoPending?I18n.T("捨棄並繼續"):I18n.T("捨棄勾選並繼續"),MinWidth=84,Padding=new Thickness(14,6,14,6),Margin=new Thickness(0,0,8,0) };
            var noBtn=new Button { Content=I18n.T("取消"),MinWidth=84,Padding=new Thickness(14,6,14,6),IsDefault=true,IsCancel=true };
            yesBtn.Click+=delegate { dlg.DialogResult=true; };
            OfferPickSessionSave(row,dlg);
            row.Children.Add(yesBtn);row.Children.Add(noBtn);
            root.Children.Add(row);
            dlg.Content=root;
            dlg.Loaded+=delegate { noBtn.Focus(); };
            return dlg.ShowDialog()==true;
        }
        bool draggingOutFile;
        void OpenNewWindow() {
            try {
                string exe=WindowsIntegration.ExePath;
                Process.Start(new ProcessStartInfo(exe,"--new-window") {
                    UseShellExecute=false,
                    WorkingDirectory=Path.GetDirectoryName(exe)??""
                });
            } catch(Exception ex) {
                AppLog.Write("NewWindow","Failed to launch new BlinkView window.",ex);
                Notice(I18n.T("無法開啟新視窗：")+ex.Message);
            }
        }
        static void WithDragSource(string target,FileStamp stamp,Action<string> deliver) {
            using(var guard=ExportBatch.GuardSource(target,stamp))
            using(var prepared=ClipboardFile.Prepare(target,CancellationToken.None)) {
                prepared.KeepForPaste();
                deliver(prepared.Path);
            }
        }
        void BeginDragOutCurrentFile() {
            if(draggingOutFile || gridSide!=1 || cropActive || fileBusy || benchmarking || restoringWork || FileSearchOpen || menuActive) return;
            string target=DisplayedSinglePath??current;
            if(String.IsNullOrEmpty(target)) return;
            try {
                var stamp=DisplayedStamp(target);
                WithDragSource(target,stamp,path=>{
                    var data=new DataObject(DataFormats.FileDrop,new[] { path });
                    altPressed=false;
                    draggingOutFile=true;
                    try {
                        DragDrop.DoDragDrop(surface,data,DragDropEffects.Copy|DragDropEffects.Link);
                    } finally {
                        draggingOutFile=false;
                    }
                });
            } catch(Exception ex) {
                draggingOutFile=false;
                AppLog.Write("DragOut","Failed to drag out "+AppLog.SafeName(target),ex);
                Notice(I18n.T("無法拖出檔案：")+ex.Message);
            }
        }
        void ToggleTopmost() {
            Topmost=!Topmost;
            UpdateInfo();
            Notice(I18n.T(Topmost?"📌 已釘選視窗最上層（再按 Ctrl+T 解除）":"已解除視窗最上層"));
        }
        void ToggleFlipHorizontal() {
            if(stripMode&&current!=null) {
                if(!stripMirrors.Add(current))stripMirrors.Remove(current);
                stripSurface.Redraw(false);UpdateInfo();return;
            }
            if(gridSide!=1||!surface.AcceptInput||surface.Picture==null) return;
            surface.FlipHorizontal=!surface.FlipHorizontal;
            if(surface.FlipHorizontal)stripMirrors.Add(current);else stripMirrors.Remove(current);
            surface.Refresh();
            UpdateInfo();
            Notice(I18n.T(surface.FlipHorizontal?"已開啟水平鏡像檢視（不改原檔，再按 H 恢復）":"已關閉水平鏡像檢視"));
        }
        WeakReference jumpList;
        string jumpListRoot;
        string FolderJumpLabel(string destination) {
            string root=openedFolder;
            if(root==null) {
                // Imported lists can span folders, archives and drives. Use only the listed paths.
                if(jumpList==null || !Object.ReferenceEquals(jumpList.Target,files)) {
                    root=Path.GetDirectoryName(files[0]);
                    foreach(string file in files) {
                        while(root!=null && !FolderChanges.Within(file,root)) root=Path.GetDirectoryName(root);
                        if(root==null) break;
                    }
                    jumpListRoot=root;
                    jumpList=new WeakReference(files);
                } else root=jumpListRoot;
            }
            if(String.IsNullOrEmpty(root)) return destination;
            root=root.TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);
            if(!FolderChanges.Within(destination,root)) return destination;
            string suffix=destination.Substring(root.Length).TrimStart(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);
            string name=Path.GetFileName(root);
            if(String.IsNullOrEmpty(name)) return destination;
            return suffix.Length==0?name:name+" › "+suffix.Replace(Path.DirectorySeparatorChar.ToString()," › ");
        }
        void JumpFolder(int dir) {
            if(index<0 || index>=files.Length) return;
            if(ComicFolderBoundary(dir))return;
            string currentFolder=Path.GetDirectoryName(files[index]);
            int target=index;
            for(int count=1;count<files.Length;count++) {
                target+=dir;
                if(target<0) target=files.Length-1;
                else if(target>=files.Length) target=0;
                string folder=Path.GetDirectoryName(files[target]);
                if(PicturePath.Comparer.Equals(folder,currentFolder)) continue;
                if(dir<0) {
                    while(target>0 && PicturePath.Comparer.Equals(Path.GetDirectoryName(files[target-1]),folder)) target--;
                }
                string label=FolderJumpLabel(folder);
                JumpTo(target,alignPage:true,activateOrder:false);
                Notice("📁 "+label);
                return;
            }
            Notice(I18n.T("目前清單只有單一資料夾。"));
        }
        void ApplyCanvasBackground() {
            if(stageArea==null) return;
            if(canvasBgMode==0) stageArea.Background=Brushes.Transparent;
            else if(canvasBgMode==1) {
                if(checkerBrush==null) {
                    var grp=new DrawingGroup();
                    grp.Children.Add(new GeometryDrawing(ColorBrush(46,50,58),null,new RectangleGeometry(new Rect(0,0,24,24))));
                    var tiles=new GeometryGroup();
                    tiles.Children.Add(new RectangleGeometry(new Rect(0,0,12,12)));
                    tiles.Children.Add(new RectangleGeometry(new Rect(12,12,12,12)));
                    grp.Children.Add(new GeometryDrawing(ColorBrush(74,80,92),null,tiles));
                    var db=new DrawingBrush(grp) { TileMode=TileMode.Tile,Viewport=new Rect(0,0,24,24),ViewportUnits=BrushMappingMode.Absolute };
                    db.Freeze();
                    checkerBrush=db;
                }
                stageArea.Background=checkerBrush;
            }
            else if(canvasBgMode==2) stageArea.Background=CanvasGrayBrush;
            else stageArea.Background=CanvasWhiteBrush;
        }
        void CycleCanvasBackground() {
            canvasBgMode=(canvasBgMode+1)%4;
            settings.CanvasBgMode=canvasBgMode;
            ApplyCanvasBackground();
            string[] names={"深黑（預設）","透明棋盤格","中性灰","亮白"};
            Notice(I18n.F("畫布底色：{0}（按 K 切換）",I18n.T(names[canvasBgMode])));
            SaveMenuSettings();
        }
        void ToggleGpu() {
            bool old=settings.UseGpuJpeg;settings.UseGpuJpeg=!Decoder.UseGpu;
            SaveMenuSettings();
            Decoder.UseGpu=settings.UseGpuJpeg;
            Decoder.UseFlashRaw=settings.UseFlashRaw;Reopen();UpdateDiagnostics();
        }
        string benchmarkReport="尚未執行解碼測試。";
        async Task Benchmark() {
            if(benchmarking || current==null) return;
            string path=current; benchmarking=true; StopSlideshow(); loader.Cancel(); version=-1;
            hint.Text=I18n.T("比較 CPU／GPU 圖片路徑…\n第一次會包含 GPU 初始化；請稍候。"); hint.Visibility=Visibility.Visible;
            surface.AcceptInput=false;
            string report;
            try { report=await Task.Run(delegate { return loader.WaitIdle(15000)?JpegBenchmark.Run(path,previewEdge):I18n.T("仍有大型圖片載入未完成；請稍後再測。"); }); }
            catch(Exception ex) { report=I18n.T("測試失敗：")+ex.Message; }
            finally { benchmarking=false; if(IsLoaded) { surface.AcceptInput=true; } }
            if(!IsLoaded) return;
            benchmarkReport=report;
            hint.Visibility=Visibility.Collapsed;
            if(current!=null) Request(detailPath==current);
        }
        void JumpTo(int next,bool newPage=true,bool alignPage=false,bool activateOrder=true,bool applyRotationFilter=true) {
            if(newPage&&comicJump!=null&&!readingWholeComic)CancelComicJump();
            if(newPage){hiddenGridTarget=null;focusPath=null;gridSelectionVisible=false;preferredFocusColumn=-1;waitingFocusPage=-1;ForgetClick();}
            if(newPage) {if(activateOrder)ActivateDeferredOrder();next=LeaveMarkedPage(next);}
            bool leavingSample=newPage && IsSample;
            if(next<0 || next>=files.Length) return;
            StopSlideshow(); seekTimer.Stop();
            if(!leavingSample && next==index && (!newPage || gridSide==1 || PageStart==next)) return;
            if(newPage) samplePage=null;
            if(newPage) { if(!pageStepping) pageTrail.Clear();RememberBrowse();gridStart=alignPage&&gridSide>1?FolderPages.Containing(files,next,GridModes.Cells(gridSide),SeparatePages):next;
                if(!pageStepping)gridStart=BookStart(next,gridStart);
                if(alignPage&&SoloWideActive&&gridStart<next&&(IsWideAt(gridStart)||IsWideAt(next)))gridStart=next;
                gridSelectionVisible=false;
            }
            direction=next>index?1:-1; index=next; Navigate(applyRotationFilter:newPage&&applyRotationFilter);
        }
        void OnKey(object sender,KeyEventArgs e) {
            AppLog.LastAction=AppLog.ActionKind.Key;
            if(singleTrace && (e.Key==Key.Left||e.Key==Key.Right))
                singleEvents.Append("# nav,").Append(index).Append(',').Append(e.Key).Append(',')
                    .Append(Keyboard.Modifiers).Append(',').AppendLine(e.IsRepeat?"repeat":"press");
            if(viewOptionsMenu.IsOpen)return;
            if(viewOptionsButton.IsKeyboardFocused&&Keyboard.Modifiers==ModifierKeys.None&&
                (e.Key==Key.Enter||e.Key==Key.Space))return;
            HideHoverUi();
            if(e.Key==Key.Escape&&e.IsRepeat){e.Handled=true;return;}
            if(SuppressExternalDigitRepeat(e))return;
            if(ContextMenu!=null&&ContextMenu.IsOpen)return;
            if(HandleCropKey(e)||HandleDetailKey(e))return;
            if(HandlePdfSearchKey(e))return;
            if(HandleFileSearchKey(e))return;
            if(HandleInspectorKey(e))return;
            TrackShiftTap(e);
            if(HandleMenuKey(e))return;
            if(!EditingText()&&!fileBusy&&!restoringWork&&!benchmarking&&e.Key!=Key.Escape)ForgetClick();
            if(e.Key!=Key.R || Keyboard.Modifiers!=ModifierKeys.None) StopRandomHold();
            if((e.Key!=Key.Left&&e.Key!=Key.Right&&e.Key!=Key.Up&&e.Key!=Key.Down)||Keyboard.Modifiers!=ModifierKeys.None)StopSequentialHold();
            if(renameDialogOpen || EditingText()) return;
            if(!fileBusy&&!restoringWork&&!benchmarking&&HasPdfSelection()) {
                if(e.Key==Key.C&&Keyboard.Modifiers==ModifierKeys.Control) {
                    if(!e.IsRepeat)CopyPdfSelection();
                    e.Handled=true;return;
                }
                if(e.Key==Key.Escape&&Keyboard.Modifiers==ModifierKeys.None) {
                    ClearPdfSelection();e.Handled=true;return;
                }
            }
            if(e.Key==Key.Escape&&Keyboard.Modifiers==ModifierKeys.None) {
                e.Handled=true;
                if(!fileBusy&&!restoringWork&&downSlot>=0) { CancelSelectionGesture(); UpdatePickMarks(); return; }
                if(fullScreen) { ToggleFullscreen(); return; }
                if(settings.EscapeClosesViewer) {
                    Close();
                } else if(!fileBusy&&!restoringWork) {
                    if(GridFocusActive)HideGridFocus();
                }
                return;
            }
            if(restoringWork) {e.Handled=true;return;}
            if(fileBusy) {
                if(savingRotation&&e.Key==Key.T&&(Keyboard.Modifiers==ModifierKeys.None||Keyboard.Modifiers==ModifierKeys.Shift)&&!e.IsRepeat)
                    Rotate(Keyboard.Modifiers==ModifierKeys.Shift?3:1);
                e.Handled=true;return;
            }
            if(benchmarking) { e.Handled=true; return; }
            if(Keyboard.Modifiers==ModifierKeys.None&&(e.Key==Key.Up||e.Key==Key.Down||e.Key==Key.Left||e.Key==Key.Right)) {
                if(GridFocusActive) {
                    MoveGridFocus(e.Key==Key.Left?-1:e.Key==Key.Right?1:0,e.Key==Key.Up?-1:e.Key==Key.Down?1:0,e.IsRepeat);
                    e.Handled=true;return;
                }
                if(gridSide>1&&(e.Key==Key.Up||e.Key==Key.Down)){e.Handled=true;return;}
            }
            if(stripMode && Keyboard.Modifiers==ModifierKeys.None) {
                if(e.Key==Key.Up || e.Key==Key.Down) {
                    stripQualityAction=e.Key==Key.Down?"Down":"Up";
                    double step=Math.Max(90.0,StripViewportHeight()*0.18);
                    StripScrollBy(e.Key==Key.Down?step:-step,settings.StripSmoothScroll && !e.IsRepeat);
                    e.Handled=true;return;
                }
                if(e.Key==Key.PageUp || e.Key==Key.PageDown) {
                    ScrollOneScreen(e.Key==Key.PageDown?1:-1,!e.IsRepeat);
                    e.Handled=true;return;
                }
                if(e.Key==Key.Home) { stripQualityAction="Home";if(!TryComicJump(-1,true))StripScrollTo(0.0,false); e.Handled=true; return; }
                if(e.Key==Key.End) { stripQualityAction="End";if(!TryComicJump(1,true))StripScrollTo(stripPlan.MaxScroll(StripViewportHeight()),false); e.Handled=true; return; }
                if(e.Key==Key.Left || e.Key==Key.Right) { StripJumpToIndex(index+(e.Key==Key.Right?1:-1)); e.Handled=true; return; }
                if(e.Key==Key.Add || e.Key==Key.OemPlus) { StripZoomStep(1.15); e.Handled=true; return; }
                if(e.Key==Key.Subtract || e.Key==Key.OemMinus) { StripZoomStep(1.0/1.15); e.Handled=true; return; }
                if(e.Key==Key.A) { if(!e.IsRepeat)StripResetWidth(); e.Handled=true; return; }
            }
            if(gridSide==1 && !stripMode && ScrollsCurrentPage && Keyboard.Modifiers==ModifierKeys.None) {
                if(e.Key==Key.Up || e.Key==Key.Down) {
                    double step=Math.Max(90.0,surface.ActualHeight*0.18);
                    if(ScrollLongImage(e.Key==Key.Down?1:-1,step,!e.IsRepeat)) { e.Handled=true; return; }
                }
                if(e.Key==Key.PageUp || e.Key==Key.PageDown) {
                    if(ScrollOneScreen(e.Key==Key.PageDown?1:-1,!e.IsRepeat)) { e.Handled=true; return; }
                }
            }
            if(e.IsRepeat && Keyboard.Modifiers==ModifierKeys.None && (e.Key==Key.Left || e.Key==Key.Right || (gridSide==1 && (e.Key==Key.Up || e.Key==Key.Down)) || e.Key==Key.R)) { QueueRepeat(e.Key);e.Handled=true;return; }

            if((Keyboard.Modifiers==ModifierKeys.Control || Keyboard.Modifiers==(ModifierKeys.Control|ModifierKeys.Shift)) && (e.Key==Key.C || e.Key==Key.V)) {
                if(!e.IsRepeat) {
                    bool shift=(Keyboard.Modifiers&ModifierKeys.Shift)!=0;
                    if(e.Key==Key.V)PasteIncoming(shift);
                    else if(shift)CopyPicturePath(FocusedPicture());
                    else CopyImageToClipboard(FocusedPicture());
                }
                e.Handled=true;return;
            }
            if(Keyboard.Modifiers==ModifierKeys.Control) {
                if(e.Key==Key.N) {if(!e.IsRepeat)OpenNewWindow();e.Handled=true;return;}
                if(e.Key==Key.E) {if(!e.IsRepeat)LaunchExternalProgramByIndex(0);e.Handled=true;return;}
                if(e.Key==Key.OemComma) {if(!e.IsRepeat)Preferences();e.Handled=true;return;}
                if(e.Key==Key.S) {if(!e.IsRepeat)SaveCurrentImageAs();e.Handled=true;return;}
                if(e.Key==Key.T) {if(!e.IsRepeat)ToggleTopmost();e.Handled=true;return;}
                if(e.Key==Key.M) {if(!e.IsRepeat)ToggleMangaSpread();e.Handled=true;return;}
                if(e.Key==Key.W) {if(!e.IsRepeat)ToggleStripMode();e.Handled=true;return;}
                if(e.Key==Key.F) {if(!e.IsRepeat)OpenSearch();e.Handled=true;return;}
                if(e.Key==Key.Home||e.Key==Key.End) {
                    string document=CurrentPdfDocument();
                    if(document!=null) {
                        if(!e.IsRepeat)JumpToPdfPage(document,e.Key==Key.Home?1:PdfCatalogPageCount(document));
                        e.Handled=true;return;
                    }
                }
                if(e.Key==Key.Enter) { if(!e.IsRepeat) RevealCurrent(); e.Handled=true; return; }
                if(e.Key==Key.Z || e.Key==Key.Y) { if(!e.IsRepeat) HistoryAction(e.Key==Key.Y); e.Handled=true; return; }
                if((e.Key==Key.Left || e.Key==Key.Right) && gridSide==GridModes.PairSide) { SlideGridPair(e.Key==Key.Right?1:-1); e.Handled=true; return; }
                int digit=e.Key>=Key.D1 && e.Key<=Key.D9?(int)e.Key-(int)Key.D0:e.Key>=Key.NumPad1 && e.Key<=Key.NumPad9?(int)e.Key-(int)Key.NumPad0:0;
                if(digit>0) {
                    string document=CurrentPdfDocument();
                    if(document!=null)JumpToPdfPage(document,ListNavigation.AtPercent(PdfCatalogPageCount(document),digit*10)+1);
                    else JumpTo(ListNavigation.AtPercent(files.Length,digit*10));
                    e.Handled=true;return;
                }
            }
            if(Keyboard.Modifiers==(ModifierKeys.Control|ModifierKeys.Alt)) {
                Key extKey=EventKey(e);
                int extSlot=extKey>=Key.D1 && extKey<=Key.D9?(int)extKey-(int)Key.D1:extKey>=Key.NumPad1 && extKey<=Key.NumPad9?(int)extKey-(int)Key.NumPad1:-1;
                if(extSlot>=0) { if(!e.IsRepeat) LaunchExternalProgramByIndex(extSlot); e.Handled=true; return; }
            }
            if(e.Key==Key.X && (Keyboard.Modifiers==ModifierKeys.None || Keyboard.Modifiers==ModifierKeys.Shift)) { if(!e.IsRepeat) CycleGrid(Keyboard.Modifiers==ModifierKeys.Shift);e.Handled=true;return; }
            if(e.Key==Key.M && Keyboard.Modifiers==ModifierKeys.None && CanCenterPdfHorizontally) {
                if(!e.IsRepeat)SetPdfHorizontalPosition(0.5);
                e.Handled=true;return;
            }
            if(((e.Key==Key.O || e.Key==Key.Apps) && Keyboard.Modifiers==ModifierKeys.None) ||
               ((e.Key==Key.F10 || (e.Key==Key.System && e.SystemKey==Key.F10)) && Keyboard.Modifiers==ModifierKeys.Shift)) {
                e.Handled=true;if(!e.IsRepeat)ShowPictureMenu();return;
            }
            if(e.Key==Key.Z&&Keyboard.Modifiers==ModifierKeys.None) {
                e.Handled=true;if(!e.IsRepeat)ToggleKeyboardDetail();return;
            }
            if(e.Key==Key.V&&Keyboard.Modifiers==ModifierKeys.None) {
                e.Handled=true;
                if(!e.IsRepeat)ShowSourceOtherFiles();
                return;
            }
            if(Keyboard.Modifiers==ModifierKeys.Shift && e.Key>=Key.D0 && e.Key<=Key.D5 && Ratable(FocusedPicture())) {
                if(!e.IsRepeat)RatePhoto(FocusedPicture(),(int)e.Key-(int)Key.D0);
                e.Handled=true;return;
            }
            if(HandleAnimationKey(e))return;
            if(e.Key==Key.Space&&Keyboard.Modifiers==ModifierKeys.Shift) {
                if(!e.IsRepeat&&gridSide>1)PickRange();
                e.Handled=true;return;
            }
            if(Keyboard.Modifiers==ModifierKeys.Shift && (e.Key==Key.Up || e.Key==Key.Down || e.Key==Key.Left || e.Key==Key.Right)) {
                int dx=e.Key==Key.Left?-1:e.Key==Key.Right?1:0;
                int dy=e.Key==Key.Up?-1:e.Key==Key.Down?1:0;
                if(gridSide==1&&surface.AcceptInput&&surface.Picture!=null&&!surface.FitMode){surface.Pan+=new Vector(dx*36,dy*36);surface.Refresh(true);RememberLockedView();}
                else if(gridSide>1&&!GridFit) GridPanDelta(dx*36,dy*36);
                e.Handled=true;return;
            }
            if(e.Key==Key.R && Keyboard.Modifiers==ModifierKeys.Shift) { if(!e.IsRepeat) BrowseHistory(false);e.Handled=true;return; }
            bool handled=true;
            switch(e.Key) {
                case Key.O: if(Keyboard.Modifiers==ModifierKeys.Control) OpenDialog(); else handled=false; break;
                case Key.Right: case Key.Down: Browse(1); break;
                case Key.PageDown: if(Keyboard.Modifiers==ModifierKeys.None)BrowsePageKey(1,e.IsRepeat);else handled=false; break;
                case Key.J: if(Keyboard.Modifiers==ModifierKeys.None&&!e.IsRepeat)GotoPicture();else handled=false;break;
                case Key.B: if(Keyboard.Modifiers==ModifierKeys.Shift&&!e.IsRepeat)ToggleQuickPickedView();else if(Keyboard.Modifiers==ModifierKeys.None&&!e.IsRepeat)TogglePickedWindow();else handled=false;break;
                case Key.P: if(Keyboard.Modifiers==ModifierKeys.None&&!e.IsRepeat)ToggleSlideshow();break;
                case Key.F2: if(Keyboard.Modifiers==ModifierKeys.None && !e.IsRepeat) RenameCurrent(); break;
                case Key.Left: case Key.Up: Browse(-1); break;
                case Key.PageUp: if(Keyboard.Modifiers==ModifierKeys.None)BrowsePageKey(-1,e.IsRepeat);else handled=false; break;
                case Key.L: if((Keyboard.Modifiers&ModifierKeys.Control)!=0) LibraryOptions(); else if(Keyboard.Modifiers==ModifierKeys.None&&!e.IsRepeat) ToggleViewLock(); else handled=false; break;
                case Key.I: if(Keyboard.Modifiers==ModifierKeys.Control) OpenDialog(true); else if(Keyboard.Modifiers==ModifierKeys.None&&!e.IsRepeat) ShowImageInspector(); else handled=false; break;
                case Key.H: if(Keyboard.Modifiers==ModifierKeys.None&&!e.IsRepeat) ToggleFlipHorizontal(); else handled=false; break;
                case Key.OemOpenBrackets: if(Keyboard.Modifiers==ModifierKeys.None&&!e.IsRepeat) JumpFolder(-1); else handled=false; break;
                case Key.OemCloseBrackets: if(Keyboard.Modifiers==ModifierKeys.None&&!e.IsRepeat) JumpFolder(1); else handled=false; break;
                case Key.Home: case Key.End:
                    if(TryComicJump(e.Key==Key.Home?-1:1,true))break;
                    bool framed=GridFocusActive;
                    int targetPage=e.Key==Key.Home?0:Math.Max(0,files.Length-1);
                    if(gridSide>1&&targetPage!=PageStart)HideEmptyGridPicksForPaging();
                    JumpTo(targetPage,alignPage:true);
                    if(framed&&gridSide>1)SetGridFocus(PageSlot(index));break;
                case Key.S: if(Keyboard.Modifiers==ModifierKeys.None&&!e.IsRepeat)PerformFileAction(FileAction.Copy);break;
                case Key.D: case Key.Delete: if(Keyboard.Modifiers==ModifierKeys.None&&!e.IsRepeat)PerformFileAction(FileAction.Delete);break;
                case Key.C: if(Keyboard.Modifiers==ModifierKeys.None&&!e.IsRepeat)BeginCropMode();else handled=false;break;
                case Key.F: if(Keyboard.Modifiers==ModifierKeys.None&&!e.IsRepeat)PerformFileAction(FileAction.Move);break;


                case Key.T: if((Keyboard.Modifiers==ModifierKeys.None || Keyboard.Modifiers==ModifierKeys.Shift) && !e.IsRepeat) Rotate(Keyboard.Modifiers==ModifierKeys.Shift?3:1); else handled=false; break;
                case Key.A: if(gridSide>1&&Keyboard.Modifiers==ModifierKeys.Control){PickDisplayedPage();break;} if(Keyboard.Modifiers==ModifierKeys.None){if(!e.IsRepeat)FitWindow();} else handled=false; break;
                case Key.D1: case Key.NumPad1: ZoomPercent(100); break;
                case Key.D2: case Key.NumPad2: ZoomPercent(200); break;
                case Key.D3: case Key.NumPad3: ZoomPercent(300); break;
                case Key.D4: case Key.NumPad4: ZoomPercent(400); break;
                case Key.D5: case Key.NumPad5: ZoomPercent(500); break;
                case Key.Tab: ToggleInfo();break;
                case Key.R: if(Keyboard.Modifiers==ModifierKeys.None) {StopRandomHold();RandomJump();} break;
                case Key.F11: case Key.Enter: if(Keyboard.Modifiers==ModifierKeys.None&&!e.IsRepeat) ToggleFullscreen(); else handled=false; break;
                case Key.Space: if(!e.IsRepeat&&Keyboard.Modifiers==ModifierKeys.None)ToggleCurrentPick();break;
                case Key.Back: if(inSubset&&Keyboard.Modifiers==ModifierKeys.None){if(!e.IsRepeat)ReturnToOriginalList();}else handled=false;break;
                case Key.F5: if(Keyboard.Modifiers==ModifierKeys.None&&!e.IsRepeat) Reopen(); else handled=false; break;
                case Key.Add: case Key.OemPlus: if(gridSide==1){longImageScrollActive=false;pendingLongImageAutoScroll=false;longImageEdgeBuffer.Reset();surface.Scale(1.2,new Point(surface.ActualWidth/2,surface.ActualHeight/2));} else GridZoomStep(1.2); break;
                case Key.Subtract: case Key.OemMinus: if(gridSide==1){longImageScrollActive=false;pendingLongImageAutoScroll=false;longImageEdgeBuffer.Reset();surface.Scale(1/1.2,new Point(surface.ActualWidth/2,surface.ActualHeight/2));} else GridZoomStep(1/1.2); break;
                case Key.K: if(Keyboard.Modifiers==ModifierKeys.None&&!e.IsRepeat) CycleCanvasBackground(); else handled=false; break;
                case Key.U: if(Keyboard.Modifiers==ModifierKeys.None&&!e.IsRepeat) TogglePhotoClipping(); else handled=false; break;
                case Key.G: if(Keyboard.Modifiers==ModifierKeys.None&&!e.IsRepeat) TogglePhotoPeaking(); else handled=false; break;
                case Key.F1: if(Keyboard.Modifiers==ModifierKeys.None&&!e.IsRepeat) Help(); else handled=false; break;
                default: handled=false; break;
            }
            e.Handled=handled;
        }
    }
    static class CoreChecks {
        static void Check(bool yes,string label) { if(!yes) throw new Exception("Core: "+label); }
        static void CheckStripCompaction(Func<int,Picture> sample) {
            var retired=new RetiredBitmapPixels();
            var cache=new LruCache(1024,retired);
            var original=sample(8);
            original.IsPdf=true;original.PdfDirectOriginal=true;
            original.Slices=new[]{original.Bitmap,sample(8).Bitmap};
            original.SliceHeight=8;original.DecodedHeight=16;original.Height=32;
            var smaller=original.CompactPdfBase(32);
            Check(smaller!=null&&smaller.PixelWidth==4&&smaller.PixelHeight==8&&smaller.SliceHeight==4&&
                smaller.Height==32&&smaller.Slices.All(b=>b.IsFrozen)&&original.PixelHeight==16,"independent PDF slices and logical size");
            const string key="4096|strip";
            cache.Put(key,original);
            Check(!cache.CompactVisible(key,original,smaller),"departed PDF cannot publish a late reduction");
            cache.Protect(new[]{key},new[]{key},true);
            Check(cache.CompactVisible(key,original,smaller)&&cache.VisibleBytes==128&&cache.Bytes==128,
                "compact PDF returns actual bytes to the shared budget");
            Check(!cache.CompactVisible(key,original,smaller)&&cache.Bytes==128,"stale compact PDF cannot double credit");
            cache.Invalidate("strip");
            Check(cache.Bytes==0&&cache.VisibleBytes==0,"release compact PDF on invalidation");
            retired.Sample(0,0);
            Check(retired.Bytes==640,"each retired PDF slice counted once");
            GC.KeepAlive(original);GC.KeepAlive(smaller);
        }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void RetireTemporary(RetiredBitmapPixels retired) {
            retired.Retire(new object(),1L<<28);
        }
        static void CheckRetiredBitmapPixels() {
            const long mb=1L<<20;
            var track=new RetiredBitmapPixels();
            var images=new[]{new object(),new object(),new object()};
            track.Sample(0,500*mb);
            track.Retire(images[0],80*mb);track.Retire(images[0],80*mb);
            track.Sample(1,900*mb);
            Check(track.Bytes==80*mb&&!track.ShouldCollect(1,4096*mb,false,false),"batch rapid replacement without double charge");
            Check(!track.ShouldCollect(1,40*mb,true,false)&&track.ShouldCollect(1,40*mb,false,false),
                "tight headroom advances release after foreground");
            track.Retire(images[1],500*mb);
            track.Sample(2,400*mb);
            Check(!track.ShouldCollect(2,4096*mb,false,false),"pace background requests");
            track.Sample(4,400*mb);
            Check(track.ShouldCollect(4,4096*mb,false,false),"retired pixels drained after quiet interval");
            track.Sample(7,400*mb);
            Check(track.Bytes==580*mb&&!track.ShouldCollect(7,4096*mb,false,false)&&track.Requests==2,
                "live reference cannot cause a collection loop");
            RetireTemporary(track);
            GC.Collect(2,GCCollectionMode.Forced,true);
            track.Sample(9,400*mb);
            Check(track.Bytes==580*mb&&!track.ShouldCollect(9,4096*mb,false,false),"do not retain or bill naturally reclaimed pixels");
            GC.KeepAlive(images);
        }
        public static void Run(Func<int,Picture> sample) {
            CheckStripCompaction(sample);
            var photoRetired=new RetiredBitmapPixels();
            var photoCache=new LruCache(8192,null,photoRetired);
            var single=sample(8);single.PreparedColors=sample(8).Bitmap;
            photoCache.Put("0|sample",single);
            photoCache.Invalidate("sample");
            photoRetired.Sample(0,0);
            Check(photoRetired.Bytes==512 && photoCache.Bytes==0,"retired photo includes separate display pixels");
            photoRetired.Retire(single.Bitmap,256);photoRetired.Sample(1,0);
            Check(photoRetired.Bytes==512,"retired photo cannot be billed twice");
            GC.KeepAlive(single);
            var variants=new LruCache(1024*1024);
            variants.Put("4096|folder|photo.jpg",sample(8));variants.Put("2048|folder|photo.jpg",sample(4));
            variants.Put("other-variant|other.jpg",sample(4));
            Check(variants.PreviewKey("folder|photo.jpg",1024)=="2048|folder|photo.jpg","reuse smallest adequate preview, paths may contain separators");
            Check(variants.PreviewKey("folder|photo.jpg",8192)=="8192|folder|photo.jpg","never upscale cache for larger decode request");
            Check(variants.PreviewKey("other.jpg",1024)=="1024|other.jpg","non-preview cache cannot masquerade as original");
            var peek=new LruCache(2*sample(4).Bytes);
            var firstFit=sample(4);
            peek.Put("2048|first.jpg",firstFit);peek.Put("2048|second.jpg",sample(4));
            Check(peek.PeekPreview("first.jpg",1024)==firstFit && peek.PeekPreview("first.jpg",4096)==null,
                "GPU preparation follows the normal preview size rule");
            peek.Put("2048|third.jpg",sample(4));
            Check(!peek.Contains("2048|first.jpg") && peek.Contains("2048|second.jpg"),
                "GPU preparation does not mark a speculative frame as viewed");
            variants.Put("0|folder|photo.jpg",sample(8));
            Check(variants.PreviewKey("folder|photo.jpg",8192)=="0|folder|photo.jpg","reuse original-size decode");
            variants.Invalidate("folder|photo.jpg");Check(variants.Count==1,"invalidate every grid size");
            var samplePage=sample(4);
            var pdfHistory=new LruCache(6*samplePage.Bytes);
            pdfHistory.Protect(new[]{"visible"});
            pdfHistory.Put("ordinary",samplePage);
            pdfHistory.Put("old",samplePage);
            pdfHistory.Put("visible",samplePage);
            pdfHistory.Put("adjacent",samplePage);
            pdfHistory.Put("new",samplePage);
            Check(pdfHistory.Contains("old")&&pdfHistory.Contains("visible")&&pdfHistory.Contains("ordinary")&&
                pdfHistory.Contains("new"),"unused capacity retains both PDF rasters and photos");
            int gridDecodes=0;using(var done=new ManualResetEvent(false)) using(var reuse=new Loader(1024*1024,1,(r,p,m,h,e)=>done.Set(),(path,edge)=> { Interlocked.Increment(ref gridDecodes);return sample(8); },false)) {
                Picture ready;reuse.Request("grid-reuse",4096,new string[0],4096,out ready);Check(done.WaitOne(3000),"seed preview");
                reuse.Request("grid-reuse",1024,new string[0],1024,out ready);
                Check(ready!=null && gridDecodes==1,"switch grid sizes without redecoding cached larger image");
            }
            bool degraded=false;
            int attempts=0;
            using(var arrived=new ManualResetEvent(false))
            using(var inspect=new Loader(1024*1024,1,(r,p,m,h,e)=>{degraded=r.Reduced;arrived.Set();},
                (path,edge)=>{if(edge==0&&++attempts==1)throw new OutOfMemoryException();return sample(8);},false)) {
                Picture ready;
                inspect.Request("memory.jpg",0,new string[0],4096,out ready);
                Check(arrived.WaitOne(3000)&&degraded&&inspect.GetExactPreview("memory.jpg",0)==null,
                    "memory fallback is never a cached original");
                arrived.Reset();
                inspect.Request("memory.jpg",0,new string[0],4096,out ready);
                Check(arrived.WaitOne(3000)&&!degraded&&attempts==2,"retry requests real original after pressure");
            }
            Check(ListNavigation.AtPercent(100,10)==9 && ListNavigation.AtPercent(103,90)==92,"one-based percentage rounding");
            Check(ListNavigation.NextBoundary(100,36,1)==39 && ListNavigation.NextBoundary(100,36,-1)==29,"relative tenth boundaries");
            Check(ListNavigation.NextBoundary(100,39,1)==49 && ListNavigation.NextBoundary(100,39,-1)==29,"exact boundary advances");
            Check(ListNavigation.AtPercent(0,50)==-1 && ListNavigation.NextBoundary(1,0,1)==0,"empty and singleton jumps");
            Check(ListNavigation.NextBoundary(3,0,1)==1 && ListNavigation.NextBoundary(3,2,-1)==1,"skip duplicate small-list boundaries");
            string[] jumpFiles=Enumerable.Range(0,100).Select(n=>n+".jpg").ToArray();
            var targets=new RandomTargets(new Random(123));
            var prepared=targets.Prepare(jumpFiles,jumpFiles[36]);
            Check(prepared.Length==3 && prepared.Distinct().Count()==3 && !prepared.Contains(jumpFiles[36]),"three distinct prepared random targets");
            Check(targets.Prepare(jumpFiles,jumpFiles[36]).SequenceEqual(prepared),"requests preserve prepared random order");
            string first=targets.Take(jumpFiles,jumpFiles[36]);
            var replenished=targets.Prepare(jumpFiles,first);
            Check(first==prepared[0] && replenished.Length==3 && replenished[0]==prepared[1] && replenished[1]==prepared[2],"random consumes prepared head and refills tail");
            string[] reduced={prepared[2],"replacement.jpg"};
            Check(targets.Prepare(reduced,reduced[1]).SequenceEqual(new [] {reduced[0]}),"filter/removal discards invalid random targets");
            Check(targets.Prepare(new [] {"alone"},"alone").Length==0 && targets.Prepare(new string[0],null).Length==0,"small/empty random lists");
            Check(JumpPreloads.Pages(jumpFiles,36).SequenceEqual(new [] {jumpFiles[39],jumpFiles[29],jumpFiles[49],jumpFiles[19]}),"two actual PageDown and PageUp targets");
            Check(JumpPreloads.Pages(jumpFiles,0).SequenceEqual(new [] {jumpFiles[9],jumpFiles[19]}),"page preload at start skips current");
            Check(!JumpPreloads.Pages(new string[0],-1).Any(),"empty page preload");
            long mib=1024L*1024;
            Check(ResourcePolicy.Budget(128L<<30,128L<<30,40L<<30,60L<<30,80L<<30,0)>64L<<30,"live headroom permits more than half installed RAM");
            Check(MemoryPolicy.Level(1800*mib,8000*mib,0)==0,"less than 2 GiB available no longer stops all preload");
            Check(MemoryPolicy.Level(400*mib,8000*mib,0)==2,"critical RAM pause");
            Check(MemoryPolicy.Level(900*mib,8000*mib,2)==1,"hard pressure recovers to nearby-only preload");
            Check(MemoryPolicy.Level(1500*mib,8000*mib,1)==0,"pressure recovers normally");
            Check(MemoryPolicy.Level(8000*mib,300*mib,0)==2,"commit shortage pause");
            CheckRetiredBitmapPixels();
            PhotoTimings.Check(Check);
            var releaseTracker=new PdfReleaseTracker();
            Check(!releaseTracker.Recovered(true,500*mib,100*mib)&&!releaseTracker.Recovered(true,50*mib,100*mib)&&
                !releaseTracker.Recovered(true,500*mib,100*mib)&&!releaseTracker.Recovered(false,500*mib,100*mib)&&
                !releaseTracker.Recovered(true,500*mib,100*mib)&&releaseTracker.Recovered(true,500*mib,100*mib),
                "only sustained active PDF headroom may shorten pressure recovery");
            Check(!releaseTracker.Observe(200*mib,1000*mib,2600*mib)&&!releaseTracker.Observe(20*mib,800*mib,2600*mib),
                "ample headroom leaves bitmap cleanup to the runtime");
            Check(!releaseTracker.Observe(-200*mib,700*mib,2700*mib)&&!releaseTracker.Observe(-200*mib,500*mib,2300*mib),
                "wait for enough detached pixels and discount private bytes already returned");
            Check(releaseTracker.Observe(-200*mib,250*mib,2500*mib)&&!releaseTracker.Observe(-200*mib,50*mib,2400*mib),
                "one collection request per shortage");
            Check(!releaseTracker.Observe(100*mib,500*mib,2200*mib)&&releaseTracker.Observe(-150*mib,300*mib,2300*mib),
                "a distinct shortage may reclaim new detached frames");
            var critical=new PdfReleaseTracker();
            long criticalRoom=MemoryPolicy.ReclaimHeadroom(-1882*mib,8000*mib,166*mib,2);
            Check(!critical.Observe(200*mib,2006*mib,4831*mib)&&critical.Observe(criticalRoom,17*mib,4442*mib)&&
                !critical.Observe(criticalRoom,0,4442*mib)&&MemoryPolicy.ReclaimHeadroom(-1882*mib,8000*mib,166*mib,1)==-1882*mib,
                "critical PDF pressure permits one partial reclaim after the UI drops old details");
            Check(ViewScale.Calculate(3840,2160,3840,2160,false)==1,"4K exact fit without artificial margins");
            Check(ViewScale.Calculate(1920,1080,3840,2160,false)==2,"small 16:9 image enlarges to full 4K");
            Check(ViewScale.Calculate(4000,2000,3840,2160,false)==0.96,"wide image preserves aspect ratio");
            Check(ViewScale.Calculate(4000,2000,3840,2160,true)==1.08,"fill covers viewport with cropping");
            var tiny=sample(2);
            var cache=new LruCache(32);
            cache.Put("a",tiny); cache.Put("b",tiny); cache.Get("a"); cache.Put("c",tiny);
            Check(cache.Get("b")==null && cache.Get("a")!=null,"LRU recency");
            cache.Protect(new [] { "a","c" });
            Check(!cache.Put("d",tiny,false),"far preload cannot evict protected neighbors");
            cache.Protect(new [] { "a" }); Check(cache.Put("d",tiny,false),"old unprotected entry evicted");
            Check(cache.Contains("a") && cache.Contains("d"),"nearby frame retained");
            cache.Trim(16); Check(cache.Bytes==16,"pressure trim");
            cache.Clear(); Check(cache.Bytes==0 && cache.Count==0,"clear");
            Parallel.For(0,2000,delegate(int i) { string key=(i%37).ToString(); cache.Put(key,tiny); cache.Get(key); });
            Check(cache.Bytes<=32,"concurrent cache budget");
            string[] names=Enumerable.Range(0,200).Select(i=>i.ToString()).ToArray();
            Check(!PrefetchPlan.Enumerate(names,100,1,0,0).Any(),"disable preloading");
            Check(PrefetchPlan.Enumerate(names,100,1,80,20).Count()==100,"custom window exceeds old 64 cap");
            Check(PrefetchPlan.Enumerate(names,100,-1,12,0).SequenceEqual(Enumerable.Range(1,12).Select(i=>names[100-i])),"single-sided reverse window");
            cache.SetBudget(16); Check(cache.Bytes<=16 && cache.Budget==16,"live cache shrink");
            cache.SetBudget(64); Check(cache.Budget==64,"live cache increase");
            string[] plan=PrefetchPlan.Enumerate(names,100,1).ToArray();
            Check(plan[0]=="101" && plan[1]=="99" && plan.Length==64 && plan.Contains("148") && !plan.Contains("149") && plan.Contains("84") && !plan.Contains("83"),"48 ahead 16 behind");
            Check(plan.Distinct().Count()==plan.Length && !plan.Contains("100"),"no duplicate/current");
            plan=PrefetchPlan.Enumerate(names,100,-1).ToArray();
            Check(plan[0]=="99" && plan[1]=="101" && plan.Length==64 && plan.Contains("52") && !plan.Contains("51") && plan.Contains("116") && !plan.Contains("117"),"reverse 48 ahead 16 behind");
            Check(PrefetchPlan.Enumerate(names,0,-1).Count()==16,"boundary does not expand the fixed window");
            Check(!PrefetchPlan.Enumerate(names,-1,1).Any(),"empty selection");
            var fill=new LruCache(32); fill.Put("a",tiny); fill.Put("b",tiny);
            Check(!fill.Put("c",tiny,false,false) && fill.Contains("a") && fill.Contains("b"),"distant preloads stop instead of churn");
            var oversizedLoader=new Loader(256,1,delegate(LoadRequest j,Picture p,long ms,bool hit,string error) { },
                (path,edge)=>path=="huge"?sample(100):tiny,false);
            try {
                Picture ready; oversizedLoader.Request("first",100,new [] { "huge","small" },100,out ready);
                Check(SpinWait.SpinUntil(()=>oversizedLoader.PendingPreloads==0,5000) && oversizedLoader.WaitIdle(5000),"oversized job settles");
                oversizedLoader.Request("small",100,new string[0],100,out ready);
                Check(ready!=null,"oversized image does not abort later nearby preloads");
            } finally { oversizedLoader.Dispose(); }
            CheckPhotoRetention(tiny);
            CheckPhotoHistory();
            RetainViewed(tiny);
            CheckSingleDispatch(tiny);
            CheckGridHistory(tiny);
            CheckGridDispatch(tiny);
            CheckPhotoFit(sample);
            CheckHardwareAdmission();
            CheckDecodeLane(sample);
            CheckReadingResources();
            PressureSampleDuringNavigation(tiny);
            using(var entered=new ManualResetEventSlim())
            using(var release=new ManualResetEventSlim())
            using(var delivered=new ManualResetEventSlim())
            using(var loader=new Loader(64L<<20,2,delegate(LoadRequest j,Picture p,long ms,bool hit,string err) {
                if(j.Path=="ahead.jpg"&&err==null)delivered.Set();
            },delegate(string path,int edge) {
                if(path=="ahead.jpg"){entered.Set();release.Wait(5000);}
                return tiny;
            },false)) {
                Picture ready;
                var fit=new PhotoFit(640,640,640);
                loader.Request("now.jpg",640,new[]{"ahead.jpg"},640,out ready,rankReadingWindow:true,fit:fit);
                Check(entered.Wait(5000),"ahead decode started");
                loader.BeginReaderInput();
                loader.Request("ahead.jpg",640,new[]{"after.jpg"},640,out ready,rankReadingWindow:true,fit:fit);
                Thread.Sleep(105);release.Set();
                Check(delivered.Wait(5000),"promoted fit delivered");
                loader.ReaderPainted();
                Check(loader.PreloadLimit==4,"promoted fit is not competing background work");
            }
            using(var concurrent=new ManualResetEventSlim())
            using(var release=new ManualResetEventSlim())
            using(var loader=new Loader(256L<<20,1,delegate {},delegate(string path,int edge) {
                if(path=="next.jpg") {concurrent.Set();release.Wait(5000);}
                return tiny;
            },false)) {
                Picture ready;
                loader.Request("first.jpg",640,new[]{"next.jpg"},640,out ready);
                Check(concurrent.Wait(5000),"speculative decoder started");
                try {
                    loader.BeginReaderInput();Thread.Sleep(100);loader.ReaderPainted();
                    Check(loader.PreloadLimit==2,"slow paint overlapping background decoder reduces concurrency");
                } finally {release.Set();}
            }
            using(var loader=new Loader(256L<<20,0,delegate {},(path,edge)=>tiny,true,null,()=>24L<<30,
                delegate(out long total,out long available,out long commit) {
                    total=64L<<30;available=32L<<30;commit=40L<<30;return true;
                })) {
                loader.SampleResources();Check(!loader.MemoryPressure,"large private usage with ample system headroom");
            }
            long resident,privateUsage;
            Check(ProcessMemory.TryRead(out resident,out privateUsage)&&resident>0&&privateUsage>0,
                "query local working set and private commit");
            BoundedPrefetch(tiny);
            ForegroundDoesNotWait(tiny);
            LatestWins(tiny);
            ResetDiscardsOldEpoch(tiny);
        }
        static void PressureSampleDuringNavigation(Picture image) {
            using(var sampling=new ManualResetEventSlim())
            using(var release=new ManualResetEventSlim())
            using(var loader=new Loader(256L<<20,0,delegate {},(path,edge)=>image,true,null,delegate {return 20L<<30;},delegate(out long total,out long available,out long commit) {
                sampling.Set();release.Wait();total=4L<<30;available=400L<<20;commit=2L<<30;return true;
            })) {
                Picture ready;
                for(int i=0;i<10;i++) {
                    loader.Request(i+".nef",640,new string[0],640,out ready);
                    Check(SpinWait.SpinUntil(()=>loader.CacheCount==i+1,5000),"cache populated before pressure sample");
                }
                long before=loader.CacheBytes;
                var sample=Task.Run(()=>loader.SampleResources());
                try {
                    Check(sampling.Wait(5000),"pressure query entered");
                    var ui=Task.Run(()=>loader.SetPdfReadingScale(null,1));
                    Check(ui.Wait(2000),"navigation lock remains available during pressure query");
                } finally {release.Set();sample.Wait();}
                Check(before>0 && loader.MemoryPressure && loader.CacheBytes<before,"critical sample trims populated cache");
                Check(loader.GetExactPreview("9.nef",640)!=null,"visible preview survives pressure trim");
                loader.Request("next.nef",640,new string[0],640,out ready);
                Check(SpinWait.SpinUntil(()=>loader.GetExactPreview("next.nef",640)!=null,5000),"foreground continues under critical pressure");
            }
        }
        static void CheckReadingResources() {
            const long mib=1L<<20;
            long budget=ResourcePolicy.Budget(4096*mib,64L<<30,25L<<30,3920*mib,0,0);
            Check(ResourcePolicy.Budget(4L<<30,256L<<30,12L<<30,30L<<30,0,0)==4L<<30,"large hosts grant usable physical headroom");
            Check(ResourcePolicy.NeighborLimit(0,2,0,200)==200&&ResourcePolicy.NeighborLimit(0,2,1,200)==4&&ResourcePolicy.NeighborLimit(0,2,2,200)==0,"neighbors follow demand, then back off under pressure");
            Check(budget>256*mib&&budget<4096*mib,"physical and commit reserves are independent");
            using(var loader=new Loader(1024*mib,0,delegate {},null,false)) {
                Check(loader.QualityCeiling==1024*mib&&loader.CacheBudget==1024*mib,"idle capacity available to either reader");
                loader.ReportQualityBytes(600*mib);
                Check(loader.CacheBudget==424*mib,"actual quality bytes counted against local limit");
                Check(loader.ChargeAnimation(300*mib)&&loader.CacheBudget==124*mib&&!loader.ChargeAnimation(125*mib),"animation borrows shared space and cannot overbook");
                loader.ChargeAnimation(-300*mib);
                Check(loader.CacheBudget==424*mib,"detached animation returns its allowance");
                loader.ReportQualityBytes(0);
                Check(loader.CacheBudget==1024*mib,"photos regain unused quality bytes");
                var source=new PdfTextSearch("test-search-source.pdf",loader);
                string pageText=new string('x',1024*1024),cachedText;
                for(int i=0;i<10;i++)loader.RememberSearchText(source,i,pageText);
                Check(loader.TryGetSearchText(source,9,out cachedText),"text cache borrows beyond the old 16 MiB ceiling");
                loader.ReportQualityBytes(1020*mib);
                Check(!loader.TryGetSearchText(source,9,out cachedText),"visible raster reclaims search storage");
            }
            var loadPace=new PreloadPacing();
            for(int brake=1;brake<=4;brake++) {
                loadPace.Limit=brake;
                for(int room=0;room<=4;room++) {
                    Check(loadPace.Dispatch(room,Int32.MaxValue)==Math.Min(room,brake),"legacy dispatch");
                    Check(loadPace.Dispatch(room,1)==Math.Min(room,1),"local decode target");
                    Check(loadPace.PhotoLead(48)==(brake==4?48:brake*4)&&loadPace.PdfLead(10)==(brake==4?10:Math.Max(2,brake)),"lead independent of concurrency");
                }
            }
            loadPace.Blocked(0,.03);Check(loadPace.Limit==4,"one short overlap does not throttle");
            loadPace.Blocked(1,.03);loadPace.Blocked(2,.09);Check(loadPace.Limit==1,"foreground contention throttles background");
            for(int i=0;i<3;i++)loadPace.Prompt(3);
            Check(loadPace.Limit==1,"recovery waits for a quiet interval");
            for(int i=0;i<3;i++)loadPace.Prompt(5+i*.01);
            Check(loadPace.Limit==2,"recovery increases one worker at a time");
            var pace=new ReadingPace();
            pace.Rendered(2);
            for(int i=0;i<10;i++)pace.Move(i/3.0,1);
            Check(pace.Screens(3,Int32.MaxValue)>6&&pace.Screens(3,3)==3,"automatic lead can exceed six, manual cap is respected");
            pace.Reset();
            pace.Rendered(0.85);
            Check(pace.Screens(0,6)==1,"one screen at rest");
            for(int i=0;i<6;i++)pace.Move(i/3.0,1);
            int fast=pace.Screens(1.7,6);
            Check(fast>=4&&pace.Screens(1.7,2)==2,"sustained motion and explicit screen cap");
            Check(pace.Screens(5,6)==1,"idle reader stops expanding");
            pace.Move(5.1,1);pace.Move(5.4,1);
            Check(pace.Screens(5.4,6)>=3,"second burst restores lead");
            pace.Reset();
            Check(pace.Screens(6,6)==1&&pace.Screens(6,0)==0,"jump reset and preload disabled");
        }
        static void CheckHardwareAdmission() {
            long tick=Stopwatch.Frequency;
            Check(Loader.LastHelperDeadline(tick,0)==0&&Loader.LastHelperDeadline(tick,tick/10)==0,
                "isolated turns never reserve a helper");
            Check(Loader.LastHelperDeadline(tick,tick/20)==tick+tick/20&&
                Loader.LastHelperDeadline(tick,tick/100)==tick+tick/100+tick/100/2,
                "last helper uses recent cadence with bounded jitter");
            // No GPU or driver is needed for the contention and recovery cases.
            double now=100;
            var hw=new HeicAdmission(0,()=>now);
            var trial=hw.Enter(0,null,2,12,false,-1,1024,CancellationToken.None,true);
            hw.Leave(trial,false,true);
            Check(hw.Active==0 && hw.Limit==3,"engine probe failure must not shrink hardware parallelism");
            Func<int,HeicAdmission.Request> enter=p=>hw.Enter(p,null,2,12,false,-1,1024,CancellationToken.None);
            var first=hw.Enter(0,null,2,12,false,500,1024,CancellationToken.None);
            Check(hw.Limit==1&&first.Tight,"low device room serializes");
            var order=new List<int>();
            int promote=0;
            using(var cancel=new CancellationTokenSource()) {
                Func<int,Task> start=i=>Task.Factory.StartNew(delegate {
                    try {
                        var item=hw.Enter(i==1?1:0,()=>i==2&&Volatile.Read(ref promote)!=0,
                            2,12,false,-1,1024,i==3?cancel.Token:CancellationToken.None);
                        try {lock(order)order.Add(i);}
                        finally {hw.Leave(item,true);}
                    } catch(OperationCanceledException) {if(i!=3)throw;}
                },TaskCreationOptions.LongRunning);
                var jobs=new List<Task>();
                for(int i=0;i<4;i++) {
                    jobs.Add(start(i));
                    Check(SpinWait.SpinUntil(()=>hw.Waiting==jobs.Count,3000),"hardware FIFO queue");
                }
                cancel.Cancel();
                Check(jobs[3].Wait(3000)&&hw.Waiting==3,"hardware cancellation removes only its own request");
                Volatile.Write(ref promote,1);
                hw.Leave(first,true);
                Check(Task.WaitAll(jobs.ToArray(),3000)&&order.SequenceEqual(new[]{2,1,0})&&hw.Active==0,
                    "promoted foreground before visible cells before prefetch");
            }
            now+=3;
            var current=enter(0);
            for(int i=0;i<3;i++) {
                var next=Task.Factory.StartNew(()=>enter(0),TaskCreationOptions.LongRunning);
                Check(SpinWait.SpinUntil(()=>hw.Waiting==1,3000),"demand while recovering");
                now+=0.05;
                hw.Leave(current,true);
                Check(next.Wait(3000),"hardware progress after pressure");
                current=next.Result;
            }
            Check(hw.Limit>1,"hardware probes after recovery");
            hw.Leave(current,false,true);
            Check(hw.Limit==1&&hw.Waiting==0&&hw.Active==0,"failed hardware repays its permit");
            now+=65;
            var economy=hw.Enter(1,null,1,12,false,-1,1024,CancellationToken.None);
            Check(hw.Limit==1,"economy survives cold start");
            hw.Leave(economy,true);
            now+=65;
            var cpu=hw.Enter(1,null,2,1,false,-1,1024,CancellationToken.None);
            Check(hw.Limit==1,"processor affinity after idle");
            hw.Leave(cpu,true);
        }
        static void CheckDecodeLane(Func<int,Picture> sample) {
            bool gpu=Decoder.UseGpu;
            try {
                Decoder.UseGpu=false;
                int peak=0,completed=0;
                var paths=Enumerable.Range(1,42).Select(i=>"decode"+i+".jpg").ToArray();
                using(var test=new Loader(256L<<20,4,delegate {},(path,edge)=>{
                    Thread.Sleep(40);return sample(4);
                },false)) {
                    test.ReadingTrace=(time,key,path,id,a,b,c,d)=>{
                        if(key=="photo-limit"&&d==1) {peak=Math.Max(peak,(int)b);completed++;}
                    };
                    Picture ready;
                    test.Request("head.jpg",640,paths,640,out ready,rankReadingWindow:true,fit:new PhotoFit(4,4,640));
                    Check(SpinWait.SpinUntil(()=>test.PendingPreloads==0,8000)&&test.WaitIdle(5000),"JPEG queue drains");
                    Check(peak==Math.Min(4,Environment.ProcessorCount)&&completed==paths.Length,"JPEG cohort scales up in existing pool");
                    test.Reset();
                    test.Request("other.jpg",640,new string[0],640,out ready,rankReadingWindow:true,fit:new PhotoFit(4,4,640));
                    Check(test.WaitIdle(5000)&&test.PendingPreloads==0,"no invented demand");
                    test.SetResources(2,2,256L<<20);
                    peak=completed=0;
                    test.Request("burst.jpg",640,paths,640,out ready,rankReadingWindow:true,fit:new PhotoFit(4,4,640));
                    Check(SpinWait.SpinUntil(()=>test.PendingPreloads==0,8000)&&test.WaitIdle(5000),"elastic drain");
                    Check(peak>=Math.Min(5,Environment.ProcessorCount)&&completed==paths.Length&&test.InFlightBytes==0,"elastic growth and repayment");
                    Check(SpinWait.SpinUntil(()=>test.ExtraWorkers==0,5000),"idle workers released");
                    foreach(string suffix in new[]{".png",".webp",".heic",".avif"}) {
                        test.Reset();peak=completed=0;
                        var burst=paths.Select(p=>Path.ChangeExtension(p,suffix)).ToArray();
                        test.Request("burst"+suffix,640,burst,640,out ready,rankReadingWindow:true,fit:new PhotoFit(4,4,640));
                        Check(SpinWait.SpinUntil(()=>test.PendingPreloads==0,8000)&&test.WaitIdle(5000)&&
                            peak>=Math.Min(5,Environment.ProcessorCount)&&completed==burst.Length&&test.InFlightBytes==0,
                            "sustained burst and repayment "+suffix);
                        test.SetResources(1,2,256L<<20);
                        Check(SpinWait.SpinUntil(()=>test.ExtraWorkers==0,5000),"release after switching to economy "+suffix);
                        test.SetResources(2,2,256L<<20);
                    }
                    test.Reset();peak=completed=0;
                    test.Configure(65536,64);
                    test.Request("tight.jpg",640,paths,640,out ready,rankReadingWindow:true,fit:new PhotoFit(640,640,640));
                    Check(SpinWait.SpinUntil(()=>test.PendingPreloads==0,8000)&&test.WaitIdle(5000)&&peak==1&&test.InFlightBytes==0,"tight budget serializes");
                    var mixed=paths.Select((p,i)=>i%2==0?p:Path.ChangeExtension(p,".png")).ToArray();
                    foreach(long budget in new[]{65536L,256L<<20}) {
                        test.Reset();test.Configure(budget,0);
                        int delivered=0;
                        test.OnVisibleReady=()=>Interlocked.Increment(ref delivered);
                        var page=mixed.Take(36).ToArray();
                        test.Request(page[0],640,new string[0],640,out ready,visible:page,singleEdge:Loader.GridVisibleOnly);
                        Check(SpinWait.SpinUntil(()=>Volatile.Read(ref delivered)==35,8000)&&test.WaitIdle(5000)&&
                              test.PendingPreloads==0&&test.InFlightBytes==0,"mixed last grid without speculation "+budget);
                        Check(budget==65536?test.PeakVisible==1:test.PeakVisible>=Math.Min(4,Environment.ProcessorCount),
                              "visible workers respect budget and recover "+budget);
                    }
                    test.Reset();test.Configure(256L<<20,64);peak=completed=0;
                    test.Request("mixed.jpg",640,mixed,640,out ready,rankReadingWindow:true,fit:new PhotoFit(4,4,640));
                    Check(SpinWait.SpinUntil(()=>test.PendingPreloads==0,8000)&&test.WaitIdle(5000)&&
                          peak>=Math.Min(5,Environment.ProcessorCount)&&completed==mixed.Length&&test.InFlightBytes==0,
                          "mixed burst and repayment");
                }
            } finally {Decoder.UseGpu=gpu;}
        }
        static void CheckPhotoFit(Func<int,Picture> sample) {
            var large=new PhotoFit(3840,2160,4096);
            int x,y;
            Check(OpeningRaster.Fits(large,1920,1080,100000,32L<<20),"startup ordinary photo");
            Check(!OpeningRaster.Fits(large,1920,1080,100000,1L<<20),"startup low budget");
            Check(!OpeningRaster.Fits(large,6000,4000,100000,512L<<20),"startup larger than one screen");
            Check(!OpeningRaster.Fits(large,720,10500,100000,512L<<20),"startup long photo keeps viewport plan");
            large.Target(6000,4000,out x,out y);
            Check(x==3240 && y==2160,"landscape physical fit");
            large.Target(4000,6000,out x,out y);
            Check(x==1440 && y==2160,"oriented physical fit");
            var small=new PhotoFit(4,4,4096);
            foreach(int budget in new[]{512,4096,8192})
            using(var decoded=new ManualResetEventSlim())
            using(var started=new ManualResetEventSlim())
            using(var release=new ManualResetEventSlim()) {
                int warms=0;
                using(var loader=new Loader(4096,1,(j,p,m,h,e)=>{},(path,edge)=>{
                    if(edge==0 && path=="c.jpg") {
                        Interlocked.Increment(ref warms);started.Set();release.Wait(5000);
                    }
                    int w,h;PhotoFit.Size(8,8,1,edge,out w,out h);
                    Picture p=sample(w);p.Width=p.Height=8;
                    if(budget==8192 && path=="c.jpg" && edge>0)p.Region=new LongRasterSource(path,null,p);
                    if(path=="c.jpg" && edge>0)decoded.Set();
                    return p;
                },false)) {
                    Picture ready;
                    loader.Request("a.jpg",4096,new[]{"b.jpg","c.jpg"},4096,out ready,rankReadingWindow:true,fit:small);
                    Check(decoded.Wait(5000)&&loader.WaitIdle(5000),"fit neighbors available");
                    Check(loader.GetPreview("c.jpg",4096).PixelWidth==4&&!loader.PreviewReady("c.jpg",0),"preview is not original");
                    loader.Request("a.jpg",0,new[]{"b.jpg","c.jpg"},4096,out ready,rankReadingWindow:true,fit:small);
                    Check(SpinWait.SpinUntil(()=>loader.PreviewReady("a.jpg",0),5000)&&loader.WaitIdle(5000)&&!loader.PreviewReady("b.jpg",0),"one zoom only");
                    loader.Configure(budget,8);
                    if(budget==8192) {
                        loader.PhotoExperiments(new Settings{PreparePhotoOriginal=true,PhotoRegionFirst=true});
                        loader.SetResources(ResourcePolicy.Performance,2,budget);
                    }
                    loader.Request("b.jpg",0,new[]{"c.jpg"},4096,out ready,rankReadingWindow:true,fit:small);
                    Check(SpinWait.SpinUntil(()=>loader.PreviewReady("b.jpg",0),5000),"foreground original");
                    if(budget==512) {
                        Check(loader.WaitIdle(5000)&&warms==0&&loader.CacheBytes<=512,"no speculative eviction");
                        loader.Configure(4096,8);
                        loader.Request("b.jpg",0,new[]{"c.jpg"},4096,out ready,rankReadingWindow:true,fit:small);
                    }
                    Check(started.Wait(5000),"next original on spare bytes");
                    loader.Request("c.jpg",4096,new[]{"d.jpg"},4096,out ready,rankReadingWindow:true,fit:small);
                    if(budget==8192) {
                        Check(ready!=null && ready.Region!=null && loader.JoinOriginal("c.jpg",ready),"region joins warming original");
                        loader.Request("c.jpg",0,new string[0],4096,out ready,rankReadingWindow:true,fit:small);
                    }
                    release.Set();
                    Check(SpinWait.SpinUntil(()=>loader.PreviewReady("c.jpg",0),5000)&&warms==1,"original survives fit handoff");
                    loader.Request("c.jpg",0,new string[0],4096,out ready,rankReadingWindow:true,fit:small);
                    Check(ready!=null&&ready.PixelWidth==8,"100% ready");
                    loader.Request("d.jpg",4096,new string[0],4096,out ready,rankReadingWindow:true,fit:small);
                    Check(SpinWait.SpinUntil(()=>loader.PreviewReady("d.jpg",4096),5000),"small viewport");
                    loader.Request("d.jpg",4096,new string[0],4096,out ready,rankReadingWindow:true,fit:large);
                    Check(ready==null&&SpinWait.SpinUntil(()=>loader.PreviewReady("d.jpg",0),5000),"resize upgrades, native fit reused");
                }
            }
        }
        static void CheckPhotoHistory() {
            const string path=@"C:\test\sample.jpg";
            byte[] pixels=new byte[80*64*4];
            for(int i=0;i<pixels.Length;i+=4) {pixels[i]=23;pixels[i+1]=79;pixels[i+2]=175;pixels[i+3]=255;}
            var p=new Picture{SourceStamp=new FileStamp{Length=2048,Ticks=12},Width=160,Height=128,
                FitRaster=true,Orientation=6,Bitmap=BitmapSource.Create(80,64,96,96,PixelFormats.Bgra32,null,pixels,80*4)};
            p.Bitmap.Freeze();
            var history=PhotoHistory.Encode(path,p);
            Check(history!=null&&history.Bytes<p.Bytes&&history.Covers(new PhotoFit(80,64,80))&&
                !history.Covers(new PhotoFit(81,64+1,81)),"history fits original viewport only");
            var bitmap=history.Read(PhotoDisplay.Standard);
            var pixel=new byte[4];bitmap.CopyPixels(new Int32Rect(0,0,1,1),pixel,4,0);
            Check(bitmap.IsFrozen&&bitmap.PixelWidth==80&&bitmap.PixelHeight==64&&
                Math.Abs(pixel[0]-23)<4&&Math.Abs(pixel[1]-79)<4&&Math.Abs(pixel[2]-175)<4,
                "opaque canonical JPEG displays without rotating a second time");
            pixels[3]=0;
            p.Bitmap=BitmapSource.Create(80,64,96,96,PixelFormats.Bgra32,null,pixels,80*4);p.Bitmap.Freeze();
            Check(PhotoHistory.Encode(path,p)==null,"transparency bypasses JPEG history");
            pixels[3]=255;
            p.Bitmap=BitmapSource.Create(80,64,96,96,PixelFormats.Bgra32,null,pixels,80*4);p.Bitmap.Freeze();
            p.FullPhotoPreview=true;Check(!PhotoHistory.Eligible(p),"no original in JPEG history");p.FullPhotoPreview=false;
            var cache=new LruCache(p.Bytes+history.Bytes);
            string key="80|"+path;
            cache.ChangeFit(new PhotoFit(80,64,80));
            cache.Put(key,p);cache.Protect(new[]{key});cache.RankReadingWindow(new[]{key},new string[0]);
            Check(!cache.QueueHistory(path,80,p,20,0),"no history from unseen speculation");
            cache.Presented(path,80,p);
            Check(cache.QueueHistory(path,80,p,20,0)&&!cache.QueueHistory(path,80,p,20,0)&&
                cache.HistoryCandidates==1,"queue once after presentation");
            var item=cache.TakeHistory();
            Check(item!=null&&item.Source==p&&item.Path==path&&
                !cache.PutHistory(item,history,1)&&cache.PutHistory(item,history,0)&&cache.Bytes==cache.Budget,
                "shared budget includes history and respects immediate output reservations");
            string next="80|another.jpg";
            cache.Protect(new[]{next});
            Check(cache.Put(next,p,true)&&cache.Bytes==cache.Budget,"evict old hot raster on real admission");
            Check(cache.History(path)==history&&cache.GetAnyPreview(path)==null&&cache.GetBest(path)==null&&
                !cache.Contains(cache.PreviewKey(path,0))&&!cache.Contains(cache.PreviewKey(path,80)),
                "lossy history cannot appear in a full, fit or export request");
            Check(!cache.PutHistory(item,history,0)&&cache.HistoryUnusedCount==1,"no duplicate history");
            cache.Invalidate(path);
            Check(cache.History(path)==null&&!cache.PutHistory(item,history,0)&&
                cache.HistoryUnusedCount==0&&cache.HistoryUnusedEvicted==1,"unused eviction and stale JPEG invalidation");
            cache.Clear();
            Check(!cache.PutHistory(item,history,0)&&cache.Bytes==0,"stale compression cannot survive a reset");
            cache.Put(key,p);cache.Protect(new[]{key});cache.RankReadingWindow(new[]{key},new string[0]);
            cache.Presented(path,80,p);
            Check(cache.QueueHistory(path,80,p,20,0)&&cache.PutHistory(cache.TakeHistory(),history,0),
                "second history generation");
            cache.MarkHistoryDrawn(history);cache.MarkHistoryDrawn(history);
            Check(cache.HistoryUnusedCount==0,"redraw counts only once");
            cache.SetBudget(p.Bytes);
            Check(cache.HistoryCount==0 && cache.Contains(key) && cache.Bytes==p.Bytes,
                "cutting the budget reclaims compressed bytes before visible pixels");
            Check(cache.HistoryUnusedEvicted==1&&cache.HistoryCandidates==2,"used JPEG excluded from unused evictions");
            p.Metrics=new DecodeMetrics{DecodeMs=1};
            Check(Loader.WorthHistory(p,11)&&!Loader.WorthHistory(p,250),
                "skip redundant work when recent proxy cost exceeds decode time");
            string scratch=Path.GetTempFileName();
            try {
                File.WriteAllBytes(scratch,new byte[]{1,2,3});
                var original=FileStamp.ReadPhysical(scratch);
                Check(PhotoHistory.MatchesLocal(scratch,original),"same local history file");
                var date=File.GetLastWriteTimeUtc(scratch);
                File.WriteAllBytes(scratch,new byte[]{3,2,1});
                File.SetLastWriteTimeUtc(scratch,date);
                Check(!PhotoHistory.MatchesLocal(scratch,original),"reject changed bytes despite restored size and timestamp");
            } finally { File.Delete(scratch); }
        }
        static void CheckPhotoRetention(Picture tiny) {
            var cache=new LruCache(8*tiny.Bytes);
            var fitted=new Picture{Bitmap=tiny.Bitmap,FitRaster=true};
            var native=new Picture{Bitmap=tiny.Bitmap,FullPhotoPreview=true};
            var page=new Picture{Bitmap=tiny.Bitmap,FitRaster=true,IsPdf=true};
            cache.Put("4|shown.jpg",fitted,false);
            cache.Presented("shown.jpg",4,fitted);
            cache.Put("4|small.jpg",native);
            cache.Presented("small.jpg",4,native);
            cache.Put("4|prefetch.jpg",fitted,false);
            cache.Put("0|zoom.jpg",native);
            cache.Presented("zoom.jpg",0,native);
            cache.Put("4|page",page);
            cache.Presented("page",4,page);
            cache.Expire(Int64.MaxValue,true,null,keepFits:true);
            Check(cache.Count==2&&cache.Contains("4|shown.jpg")&&cache.Contains("4|small.jpg"),
                "idle with headroom keeps only presented fit photos");
            cache.SetBudget(tiny.Bytes);
            Check(cache.Count==1&&cache.Bytes==tiny.Bytes,"idle retention never pins an old fit against the pixel budget");
            cache.Expire(Int64.MaxValue,true,null,keepFits:false);
            Check(cache.Count==0,"economy or pressure still expires idle photos");
            cache.Put("4|shown.jpg",fitted);cache.Presented("shown.jpg",4,fitted);
            cache.Expire(Int64.MaxValue,true,null,keepFits:true);
            cache.Invalidate("shown.jpg");
            Check(cache.Count==0,"invalidation removes retained photos after recovery");
            var raw=new Picture{Bitmap=tiny.Bitmap,Engine="LibRaw"};
            cache.SetBudget(tiny.Bytes*2);
            cache.Put("raw|a.nef",raw);
            cache.Put("raw|b.nef",raw,false);
            cache.Expire(Int64.MaxValue,true,null,keepFits:true);
            Check(cache.Count==2 && cache.RawBytes==tiny.Bytes*2 && cache.PreviewKey("a.nef",4)!="raw|a.nef",
                "idle with room keeps RAW separate from previews");
            cache.SetBudget(tiny.Bytes);
            Check(cache.Count==1 && cache.TakeRaw("a.nef")==raw && cache.RawBytes==0 && cache.Bytes==0,
                "drop unviewed first, then transfer RAW to the visible owner");
            cache.Put("raw|a.nef",raw);
            cache.Expire(Int64.MaxValue,true,null,keepFits:false);
            Check(cache.RawBytes==0 && cache.Count==0,"pressure still expires RAW");
        }
        static void CheckGridHistory(Picture image) {
            var inspection=new LruCache(image.Bytes*3);
            var cells=new[]{"640|a.jpg","640|b.jpg"};
            inspection.Protect(cells);
            inspection.RankGridWindow(cells,new string[0],2,null,new string[0]);
            foreach(string key in cells)inspection.Put(key,image);
            inspection.Put("0|old.jpg",image);
            inspection.Presented("old.jpg",0,image);
            var actual=new[]{"0|a.jpg"};
            inspection.Protect(actual);
            inspection.RankReadingWindow(actual,new string[0],cells);
            Check(inspection.Put(actual[0],image)&&cells.All(inspection.Contains)&&!inspection.Contains("0|old.jpg"),
                "one inspection retains return cells before older originals");
            Check(!inspection.Put("0|far.jpg",image,false),"speculation cannot displace return cells");
            inspection.Trim(image.Bytes);
            Check(inspection.Count==1&&inspection.Contains(actual[0]),"return cells yield to visible original under pressure");
            var compare=new GridComparison();
            Check(compare.Predict(0,9,100)==-1,"fresh grid has no comparison hint");
            compare.Viewed(0,1,101);compare.Viewed(0,1,102);
            Check(compare.Predict(0,9,102)==-1,"revisiting one cell is not a sequence");
            compare.Viewed(0,3,103);
            Check(compare.Predict(0,9,103)==5,"two inspections suggest one next cell");
            Check(compare.Predict(9,9,104)==-1,"page turn alone never upgrades another cell");
            compare.Viewed(9,1,105);
            Check(compare.Predict(9,9,105)==3,"adjacent inspection repeats the observed transition");
            compare.Viewed(9,3,106);
            Check(compare.Predict(9,9,106)==-1,"respect the previous stopping point");
            compare.Viewed(9,1,107);
            Check(compare.Predict(9,9,107)==-1,"a return to a known cell does not extend the sequence");
            compare.Viewed(9,5,108);
            Check(compare.Predict(18,9,109)==-1,"next page waits for an inspection");
            compare.Viewed(18,3,110);
            Check(compare.Predict(18,9,110)==-1,"mismatched first slot suppresses the previous pattern");
            Check(compare.Predict(18,9,126)==-1 && compare.Predict(18,36,127)==-1,"idle and layout changes clear comparison");
            foreach(int count in new[]{4,9,16,25,36}) {
                compare.Reset();
                Check(compare.Predict(0,count,0)==-1 && compare.Predict(count,count,1)==-1,"turning alone does not predict");
                compare.Viewed(count,count-1,2);
                Check(compare.Predict(count,count,3)==-1,"one new inspection is insufficient");
                compare.Viewed(count,count-2,4);
                Check(compare.Predict(count,count,5)==count-3,"reverse inspection in full grid");
                Check(compare.Predict(0,count,6)==-1,"new page waits for user");
                compare.Viewed(0,count-1,7);
                Check(compare.Predict(0,count,8)==count-2 && compare.Predict(0,count,24)==-1,"adjacent pattern expires");
                compare.Viewed(0,0,25);compare.Viewed(0,1,26);
                Check(compare.Predict(-1,count,27)==-1 && compare.Predict(0,count,28)==-1,"ineligible view clears earlier inspections");
            }
            Check(!GridComparison.Supports(2)&&!GridComparison.Supports(15)&&!GridComparison.Supports(35),"exclude pairs and non-square grids");
            var fitCache=new LruCache(64L<<20);
            var full=new Picture{Width=4000,Height=6000,DecodedWidth=4000,DecodedHeight=6000,Orientation=6};
            var fit=new Picture{Width=4000,Height=6000,DecodedWidth=1440,DecodedHeight=2160,Orientation=6,FitRaster=true};
            var grid=new Picture{Width=4000,Height=6000,DecodedWidth=1707,DecodedHeight=2560,Orientation=6};
            var tiny=new Picture{Width=4000,Height=6000,DecodedWidth=500,DecodedHeight=750,Orientation=6,
                Metrics=new DecodeMetrics{UsedEmbeddedThumbnail=true}};
            fitCache.Put("0|p.jpg",full);fitCache.Put("4096|p.jpg",fit);fitCache.Put("2560|p.jpg",grid);fitCache.Put("750|p.jpg",tiny);
            Check(fitCache.ForDisplay("p.jpg",full,400,600,null)==fit,"smallest sufficient non-thumbnail, not nominal edge");
            Check(fitCache.ForDisplay("p.jpg",fit,1440,2161,null)==grid,"one missing row needs a larger raster");
            Check(fitCache.ForDisplay("p.jpg",full,1441,2160,null)==grid,"one missing column needs a larger raster");
            Check(fitCache.ForDisplay("p.jpg",full,4000,6000,null)==full,"100% retains original");
            fit.Orientation=1;
            Check(fitCache.ForDisplay("p.jpg",full,1440,2160,null)==grid,"skip a differently oriented raster");
            var slices=new Picture{Slices=new[]{image.Bitmap,image.Bitmap}};
            long sourceBytes=slices.Bytes;
            slices.PreparedSlices=new[]{image.Bitmap,image.Bitmap.Clone()};
            Check(slices.Bytes==sourceBytes+sourceBytes/2,"charge actual additional color slices only");
            Check(PhotoDisplay.PrepareSlices(4000,6000,192000000)&&!PhotoDisplay.PrepareSlices(4000,6000,191999999)&&
                !PhotoDisplay.PrepareSlices(800,30000,192000000),"slice color admission fits both copies and excludes long pages");
            var bigger=new Picture{Width=3840,Height=2400,DecodedWidth=640,DecodedHeight=400};
            var smaller=new Picture{Width=3840,Height=2400,DecodedWidth=508,DecodedHeight=317,FitRaster=true};
            Check(Viewer.PreferDisplayedPreview(bigger,smaller)&&!Viewer.PreferDisplayedPreview(smaller,bigger),"fit result cannot lower displayed detail");
            smaller.Orientation=6;
            Check(!Viewer.PreferDisplayedPreview(bigger,smaller),"different orientation replaces preview");
            var upgrade=new LruCache(4096L<<20);
            var cell=new Picture{Width=3840,Height=2400,Bitmap=image.Bitmap,PreparedColors=image.Bitmap};
            upgrade.Protect(new[]{"640|wide.jpg"});
            upgrade.RankGridWindow(new[]{"640|wide.jpg"},new string[0],1,"4096|focus.jpg",new[]{"4096|wide.jpg","4096|focus.jpg"});
            upgrade.Put("640|wide.jpg",cell);
            Check(upgrade.GridUpgradeBytes("wide.jpg",640,4096)==3840L*2400*8 &&
                upgrade.GridUpgradeBytes("wide.jpg",640,1920)==1920L*1200*8,"grid upgrade accounts for ICC and aspect ratio");
            Check(upgrade.IsGridSpeculation("4096|wide.jpg")&&!upgrade.IsGridSpeculation("4096|focus.jpg") &&
                upgrade.FocusGrid("4096|wide.jpg")&&!upgrade.IsGridSpeculation("4096|wide.jpg"),"explicit focus bypasses spare-space test");
            // Same loader, tiny stand-in bitmap with the dimensions and color
            // cost of a large photo. Test the reservation before it is decoded.
            using(var inspect=new Loader(128L<<20,1,delegate {},(p,s)=>cell,false)) {
                string[] page={"a.jpg","b.jpg","c.jpg","d.jpg"};
                Action<int> view=delegate(int slot) {
                    Picture ready;
                    inspect.Request(page[slot],640,new string[0],640,out ready,visible:page,singleEdge:4096,readingIndex:0);
                    Check(SpinWait.SpinUntil(()=>inspect.PendingPreloads==0,5000)&&inspect.WaitIdle(5000),"grid comparison settles");
                };
                view(0);inspect.InspectedGridPhoto(0,0);
                view(0);
                Check(!inspect.PreviewReady(page[1],4096),"one inspection remains focus only");
                inspect.InspectedGridPhoto(0,1);
                inspect.Configure(1L<<20,4);view(1);
                Check(!inspect.PreviewReady(page[2],4096),"no speculative grid read beyond the spare budget");
                inspect.Configure(128L<<20,4);
                inspect.PhotoExperiments(new Settings{GridComparisonPreload=false});
                view(0);inspect.InspectedGridPhoto(0,0);view(1);inspect.InspectedGridPhoto(0,1);view(1);
                Check(!inspect.PreviewReady(page[2],4096),"disabled grid experiment never adds another cell");
                inspect.PhotoExperiments(new Settings());
                view(0);inspect.InspectedGridPhoto(0,0);view(1);inspect.InspectedGridPhoto(0,1);view(1);
                Check(inspect.PreviewReady(page[2],4096)&&!inspect.PreviewReady(page[3],4096),"headroom permits the predicted cell alone");
                inspect.Reset(true);view(1);
                Check(!inspect.PreviewReady(page[2],4096),"new source drops grid comparison");
            }
            var levels=new LruCache(4*image.Bytes);
            string[] small={"640|book|a.jpg"},large={"896|book|a.jpg"};
            levels.Protect(small);levels.RankGridWindow(small,new string[0],1,null,new string[0]);
            levels.Put(small[0],image);
            levels.Put("4096|book|a.jpg",image,false);
            Check(levels.Contains(small[0]),"speculative single leaves grid intact");
            levels.Protect(large);levels.RankGridWindow(large,new string[0],1,null,new string[0]);
            levels.Put(large[0],image);
            Check(levels.Count==2&&levels.Bytes==2*image.Bytes&&levels.PreviewKey("book|a.jpg",640)==large[0],"promote grid base once and reuse it");
            const string old="320|old.jpg",now="320|now.jpg",next="320|next.jpg",
                big="2048|now.jpg",focus="2048|focus.jpg",far="320|far.jpg";
            long cost=image.Bytes;
            var c=new LruCache(4*cost);
            c.Protect(new[]{old});
            c.RankGridWindow(new[]{old},new string[0],1,null,new string[0]);
            c.Put(old,image);
            c.Protect(new[]{now,next,big,focus},new[]{now});
            c.RankGridWindow(new[]{now},new[]{next},1,focus,new[]{big,focus});
            c.Expire(long.MaxValue-1,true,null,keepGrid:true,gridReadyAt:long.MaxValue);
            Check(c.Contains(old),"decoding the visible grid is not reader idle time");
            c.Put(now,image);c.Put(big,image,false);c.Put(focus,image,false);
            Check(c.Put(next,image,false)&&!c.Contains(big)&&c.Contains(old)&&c.Contains(focus),
                "adjacent grid preview evicts speculative detail before history");
            Check(!c.Put(big,image,false)&&c.Count==4&&c.Contains(old),"do not trade history for a speculative detail");
            c.Expire(long.MaxValue,false,next,keepGrid:true);
            Check(c.Contains(old),"active grid history outlives ordinary expiry");
            c.SetBudget(3*cost);
            Check(!c.Contains(old)&&c.Contains(now)&&c.Contains(next)&&c.Contains(focus),"history yields to narrower budget");
            c.SetBudget(cost);Check(c.Count==1&&c.Contains(now),"pressure keeps current grid cell");
            c.SetBudget(4*cost);Check(c.Put(next,image,false)&&c.Put(big,image,false),"grid recovers");
            c.Rename("now.jpg","renamed.jpg");
            Check(c.PreviewKey("renamed.jpg",500)=="2048|renamed.jpg"&&c.PreviewKey("now.jpg",500)=="500|now.jpg","variant rename");
            c.Protect(new[]{far});c.Put(far,image);
            c.Expire(long.MaxValue,true,null,keepGrid:true);
            Check(c.Count==1&&c.Contains(far)&&c.PreviewKey("renamed.jpg",500)=="500|renamed.jpg","idle releases history and variant keys");
            c.Clear();
            Check(c.PreviewKey("far.jpg",100)=="100|far.jpg","variant index clears on source change");
            // In economy mode only 12 neighbors are allowed. Already requested cells
            // must not consume that allowance. No single-image speculation in this mode.
            using(var loader=new Loader(100*cost,1,delegate {},(path,size)=>image,false)) {
                loader.SetResources(ResourcePolicy.Economy,2,100*cost);
                string[] names=Enumerable.Range(0,72).Select(i=>i+".jpg").ToArray();
                Picture ready;
                loader.Request(names[0],320,names.Skip(1),320,out ready,visible:names.Take(36),singleEdge:2048);
                Check(SpinWait.SpinUntil(()=>loader.PreviewReady(names[47],320),5000)&&loader.WaitIdle(5000)
                    &&!loader.PreviewReady(names[48],320)&&!loader.PreviewReady(names[0],2048),"economy page excludes visible cells before limiting");
            }
        }
        static void CheckGridDispatch(Picture image) {
            // A completed speculative failure must not poison the next explicit
            // request. Keep the visible error for that request only, then retry.
            int attempts=0;
            using(var loader=new Loader(4096,1,delegate {},(path,size)=>{
                if(path=="retry.jpg"&&Interlocked.Increment(ref attempts)<3)throw new IOException("disconnected");
                return image;
            },false)) {
                Picture ready;
                loader.Request("local.jpg",320,new[]{"retry.jpg"},320,out ready);
                Check(SpinWait.SpinUntil(()=>attempts==1,5000)&&loader.WaitIdle(5000)&&
                    loader.PreviewError("retry.jpg",320).Length==0,"transient preload failure is not cached");
                loader.Request("retry.jpg",320,new string[0],320,out ready);
                Check(SpinWait.SpinUntil(()=>loader.PreviewError("retry.jpg",320).Length>0,5000)&&
                    loader.WaitIdle(5000)&&attempts==2,"visible failure settles the current page");
                loader.Request("retry.jpg",320,new string[0],320,out ready);
                Check(SpinWait.SpinUntil(()=>loader.PreviewReady("retry.jpg",320),5000)&&
                    loader.WaitIdle(5000)&&attempts==3,"explicit request recovers after reconnect");
            }
            Check(Loader.CatalogRaster(@"\\server\share\photo.cr2")&&Loader.CatalogRaster(@"\\server\photos.cbz\A.jpg")&&
                !Loader.CatalogRaster(@"\\server\share\photo.jpg",true)&&!Loader.CatalogRaster(@"book.pdf\0001.png")&&
                !Loader.CatalogRaster(@"book.rar\0001.jpg"),"path-only dispatch without probing the network");
            // Hold an actual Loader worker across navigation instead of relying
            // on a disk or network read happening to finish at the right time.
            foreach(string b in new[]{"2.NEF","2.CR2",@"book.cbz\2.jpg",@"book.zip\2.jpg"})
            foreach(bool zoom in new[]{false,true})
            using(var started=new ManualResetEventSlim())
            using(var release=new ManualResetEventSlim())
            using(var shown=new ManualResetEventSlim()) {
                int reads=0,edge=zoom?2048:320;
                const string a="1.NEF",c="3.CR2";
                using(var loader=new Loader(4096,1,(job,p,ms,hit,error)=>{
                    if(zoom&&job.Path==b&&job.Edge==edge&&p==image&&error==null)shown.Set();
                },(path,size)=>{
                    if(path==b&&size==edge&&Interlocked.Increment(ref reads)==1) {
                        started.Set();release.Wait(5000);
                        ArchiveScope.Token.ThrowIfCancellationRequested();
                    }
                    return image;
                },false)) {
                    Picture ready;
                    loader.OnVisibleReady=delegate {
                        if(!zoom&&loader.GetExactPreview(b,edge)==image)shown.Set();
                    };
                    loader.Request(a,320,zoom?new string[0]:new[]{b},320,out ready,
                        visible:zoom?new[]{a,b}:new[]{a},singleEdge:2048);
                    if(zoom) {
                        Check(SpinWait.SpinUntil(()=>loader.PreviewReady(a,edge)&&loader.PendingPreloads==0,5000)&&
                            !loader.PreviewReady(b,edge)&&reads==0,"only focus preloads a single image "+b);
                        loader.PreferGridFocus(b,edge);
                    }
                    Check(started.Wait(5000),"grid preload entered "+b);
                    if(zoom)loader.Request(b,edge,new[]{a},edge,out ready,rankReadingWindow:true,fit:new PhotoFit(1920,1080,edge));
                    else loader.Request(c,320,new string[0],320,out ready,visible:new[]{c,b,b},singleEdge:2048);
                    release.Set();
                    Check(shown.Wait(5000)&&loader.WaitIdle(5000)&&reads==1&&loader.GetExactPreview(b,edge)==image,
                        "single read across grid "+(zoom?"zoom ":"page ")+b+" reads="+reads);
                }
            }
            foreach(string action in new[]{"retry","reset","close","jump"})
            using(var started=new ManualResetEventSlim())
            using(var release=new ManualResetEventSlim()) {
                const string b=@"book.cbz\photo.jpg",a=@"book.cbz\Photo.jpg";
                int reads=0;
                CancellationToken token=CancellationToken.None;
                using(var loader=new Loader(4096,1,delegate {},(path,size)=>{
                    if(path==b&&size==320&&Interlocked.Increment(ref reads)==1) {
                        token=ArchiveScope.Token;
                        started.Set();release.Wait(5000);
                        if(action=="retry")throw new IOException("offline");
                        return new Picture(); // Even a decoder that ignores cancellation must be harmless.
                    }
                    return image;
                },false)) {
                    Picture ready;
                    loader.Request(a,320,new[]{b},320,out ready,visible:new[]{a},singleEdge:2048);
                    Check(started.Wait(5000),"grid delayed read "+action);
                    if(action=="reset")loader.Reset();
                    if(action=="close")loader.Dispose();
                    else {
                        if(action=="jump")loader.Request("other.nef",320,new string[0],320,out ready,visible:new[]{"other.nef"},singleEdge:2048);
                        loader.Request(a,320,new string[0],320,out ready,visible:new[]{a,b},singleEdge:2048);
                    }
                    Check(token.IsCancellationRequested==(action!="retry"),"grid subscription lifetime "+action);
                    release.Set();
                    Check(loader.WaitIdle(5000),"retire grid work "+action);
                    if(action=="close")Check(loader.CacheBytes==0&&reads==1,"late grid result after closing");
                    else Check(reads==2&&loader.GetExactPreview(b,320)==image&&loader.PreviewError(b,320).Length==0,
                        "grid recovers without stale pixels or errors "+action);
                }
            }
        }
        static void CheckSingleDispatch(Picture image) {
            foreach(string prefix in new[]{"",@"book.cbz\"})
            using(var started=new ManualResetEventSlim())
            using(var release=new ManualResetEventSlim())
            using(var shown=new ManualResetEventSlim()) {
                int reads=0,deliveries=0,shownVersion=-1;
                string a=prefix+"1.jpg",b=prefix+"2.jpg",c=prefix+"3.jpg";
                using(var loader=new Loader(image.Bytes,1,(j,p,ms,hit,error)=>{
                    if(j.Path==b && p==image && error==null) {
                        Interlocked.Increment(ref deliveries);shownVersion=j.Version;shown.Set();
                    }
                },(path,edge)=>{
                    if(path==b) {
                        Interlocked.Increment(ref reads);started.Set();release.Wait(5000);
                        ArchiveScope.Token.ThrowIfCancellationRequested();
                    }
                    return image;
                },false)) {
                    Picture ready;
                    loader.Request(a,640,new[]{b,b},640,out ready,rankReadingWindow:true);
                    Check(started.Wait(5000),"single preload entered");
                    loader.Request(b,640,new[]{a},640,out ready,rankReadingWindow:true);
                    loader.Request(a,640,new[]{b},640,out ready,rankReadingWindow:true);
                    var last=loader.Request(b,640,new[]{a},640,out ready,rankReadingWindow:true);
                    release.Set();
                    Check(shown.Wait(5000)&&loader.WaitIdle(5000)&&shownVersion==last.Version&&
                        reads==1&&deliveries==1,"promote, reverse and stop without duplicate decode");
                    Check(loader.CacheBytes==image.Bytes&&loader.GetBestCached(b)==image,"one LRU charge");
                }
                started.Reset();release.Reset();shown.Reset();reads=0;
                using(var loader=new Loader(1024,1,(j,p,ms,hit,error)=>{
                    if(j.Path==b && p==image)shown.Set();
                },(path,edge)=>{
                    if(path==b && Interlocked.Increment(ref reads)==1) {
                        started.Set();release.Wait(5000);
                        return new Picture(); // decoder ignored cancellation
                    }
                    return image;
                },false)) {
                    Picture ready;
                    loader.Request(a,640,new[]{b},640,out ready,rankReadingWindow:true);
                    Check(started.Wait(5000),"late single preload entered");
                    loader.Request(c,640,new string[0],640,out ready,rankReadingWindow:true);
                    loader.Request(b,640,new string[0],640,out ready,rankReadingWindow:true);
                    release.Set();
                    Check(shown.Wait(5000)&&reads==2&&loader.WaitIdle(5000),"retired A-B-A cannot satisfy new request");
                }
            }
        }
        static void RetainViewed(Picture image) {
            var noAhead=new Settings {DisableBackgroundPreload=true,PdfPreloadScreens=12};
            Check(noAhead.AheadLimit==0&&noAhead.BehindLimit==0&&noAhead.PdfScreenLimit==0,"off includes both directions and PDF");
            noAhead.DisableBackgroundPreload=false;
            Check(noAhead.AheadLimit>48&&noAhead.BehindLimit>16&&noAhead.PdfScreenLimit==12,"auto window and legacy PDF cap");
            noAhead.BufferAhead=2;noAhead.BufferBehind=0;
            Check(noAhead.AheadLimit==2&&noAhead.BehindLimit==0,"legacy directional limits");
            Check(ResourcePolicy.ScreenTarget(1,5,0)==0&&ResourcePolicy.ScreenTarget(1,5,6)==1&&
                ResourcePolicy.ScreenTarget(0,3,5)==3&&ResourcePolicy.ScreenTarget(2,3,5)==4&&
                ResourcePolicy.ScreenTarget(2,3,3)==3,"resource strategies honor screen limits");
            Check(ResourcePolicy.HistoryScreens(0,2,true,false,false)>ResourcePolicy.HistoryScreens(0,2,false,false,false)&&
                ResourcePolicy.HistoryScreens(2,4,true,false,true)==1,"reverse reading and memory pressure");
            var expiry=new LruCache(4*image.Bytes);
            foreach(string key in new[]{"100|old","100|now","100|next","100|far"})expiry.Put(key,image,true);
            expiry.Protect(new[]{"100|now","100|next","100|far"},new[]{"100|now"});
            expiry.Expire(long.MaxValue,false,"100|next");
            Check(!expiry.Contains("100|old")&&expiry.Count==3,"retire history outside plan");
            expiry.Expire(long.MaxValue,true,"100|next");
            Check(expiry.Contains("100|now")&&expiry.Contains("100|next")&&expiry.Count==2,"idle preserves display and next");
            var pages=new LruCache(1024);
            var zoomed=new Picture {IsPdf=true,Width=1,DecodedWidth=2,Bitmap=image.Bitmap};
            foreach(string key in new[]{"100|old","100|now","100|next","100|back"})pages.Put(key,zoomed);
            pages.Protect(new[]{"100|now","100|next"},new[]{"100|now"},true);
            pages.Expire(long.MinValue,false,"100|next",new HashSet<string>{"100|back"});
            Check(pages.Count==3&&!pages.Contains("100|old"),"magnified PDF retains visible, upcoming and reverse pages");
            var ranked=new LruCache(3*image.Bytes);
            ranked.Put("100|previous",image,true);
            ranked.Presented("previous",100,image);
            ranked.Put("100|current",image,true);
            ranked.Put("100|far",image,false);
            ranked.RankReadingWindow(new[]{"100|current"},new[]{"100|next","100|far","100|farther"});
            Check(!ranked.Put("100|farther",image,false) && ranked.Contains("100|previous"),"distant preload cannot evict recent page");
            Check(ranked.Put("100|next",image,false) && ranked.Contains("100|previous") && !ranked.Contains("100|far"),"next page replaces a distant preload");
            ranked.Rename("previous","renamed");
            ranked.SetBudget(image.Bytes*2);
            Check(ranked.Contains("100|current") && ranked.Contains("100|next"),"smaller budget keeps current and next");
            ranked.SetBudget(image.Bytes);
            Check(ranked.Count==1 && ranked.Contains("100|current"),"one-page budget retains current");
            ranked.Clear();
            var cache=new LruCache(image.Bytes*3);
            cache.Put("seen",image,true); cache.Put("cold1",image,false); cache.Put("cold2",image,false);
            cache.Protect(new [] { "next" }); cache.Put("next",image,false,true);
            Check(cache.Contains("seen") && cache.Contains("next") && !cache.Contains("cold1"),"nearby admission evicts unseen distant pixels before viewed history");
            var loaded=new ManualResetEvent(false);
            var loader=new Loader(image.Bytes*70,1,delegate(LoadRequest j,Picture p,long ms,bool hit,string error) { loaded.Set(); },(path,edge)=>image,false);
            try {
                Picture ready; loader.Request("seen",100,new string[0],100,out ready);
                Check(loaded.WaitOne(5000),"view initial image");
                string[] distant=Enumerable.Range(0,200).Select(i=>"old/"+i).ToArray();
                loader.Request("seen",100,distant,100,out ready);
                Check(SpinWait.SpinUntil(()=>loader.PendingPreloads==0,5000) && loader.WaitIdle(5000) && loader.CacheCount==65,"loader clamps oversized caller list to 64 neighbors");
                string[] next=Enumerable.Range(0,48).Select(i=>"new/subfolder/"+i).ToArray();
                loader.Request("seen",100,next,100,out ready);
                Check(SpinWait.SpinUntil(()=>loader.PendingPreloads==0,5000) && loader.WaitIdle(5000),"working set replenished across subdirectories");
                foreach(string path in next) {
                    loader.Request(path,100,new string[0],100,out ready);
                    Check(ready!=null,"next 48 pictures ready without foreground decoding");
                }
                loader.Request("seen",100,new string[0],100,out ready);
                Check(ready!=null,"viewed history retained while cold entries exist");
                loader.Reset(false); loader.Request("seen",100,new string[0],100,out ready);
                Check(ready!=null,"folder switch retains cache");
                loader.Reset(); loader.Request("seen",100,new string[0],100,out ready);
                Check(ready==null,"refresh invalidates cache");
            } finally { loader.Dispose(); }
        }
        static void BoundedPrefetch(Picture image) {
            string[] names=Enumerable.Range(0,300).Select(i=>i.ToString()).ToArray();
            int reads=0; var done=new ManualResetEvent(false);
            var loader=new Loader(8192,2,delegate(LoadRequest j,Picture p,long ms,bool hit,string error) { },delegate(string path,int edge) {
                if(Interlocked.Increment(ref reads)==49) done.Set(); return image;
            },false);
            try {
                Picture ready; loader.Request(names[0],100,PrefetchPlan.Enumerate(names,0,1),100,out ready,names.Length-1);
                Check(done.WaitOne(5000) && loader.WaitIdle(5000) && loader.CacheCount==49 && reads==49,"300-file folder only decodes current plus next 48");
            } finally { loader.Dispose(); }
            loader=new Loader(8192,2,delegate(LoadRequest j,Picture p,long ms,bool hit,string error) { },delegate(string path,int edge) { return image; },false);
            try {
                loader.SetResources(2,2,8192);loader.Configure(8192,100);
                Picture ready; loader.Request(names[100],100,PrefetchPlan.Enumerate(names,100,1,80,20),100,out ready);
                Check(SpinWait.SpinUntil(()=>loader.CacheCount==101,5000) && loader.WaitIdle(5000) && loader.CacheCount==101,"configured 100-neighbor window is fully decoded");
                loader.Reset(); loader.Configure(8192,0,7);
                loader.Request(names[0],100,names.Skip(1).Take(7),100,out ready);
                Check(SpinWait.SpinUntil(()=>loader.CacheCount==8,5000) && loader.WaitIdle(5000),"seven jump targets preload independently of zero sequential buffer");
                loader.Configure(8192,0);
                loader.Reset(); loader.Request(names[0],100,PrefetchPlan.Enumerate(names,0,1),100,out ready);
                Check(SpinWait.SpinUntil(()=>loader.CacheCount==1,5000) && loader.WaitIdle(5000) && loader.CacheCount==1,"zero buffer only decodes foreground");
            } finally { loader.Dispose(); }
            int boundedReads=0;
            loader=new Loader(256,1,delegate(LoadRequest j,Picture p,long ms,bool hit,string error) { },delegate(string path,int edge) { Interlocked.Increment(ref boundedReads); return image; },false);
            try {
                Picture ready; loader.Request(names[0],100,PrefetchPlan.Enumerate(names,0,1),100,out ready,names.Length-1);
                Check(SpinWait.SpinUntil(()=>loader.CapacityReached,5000),"stop at memory budget");
                Check(loader.WaitIdle(5000) && loader.CacheBytes<=256 && boundedReads<=58,"no repeated full-directory eviction churn");
            } finally { loader.Dispose(); }
        }
        static void ForegroundDoesNotWait(Picture image) {
            var entered=new ManualResetEvent(false); var release=new ManualResetEvent(false);
            var first=new ManualResetEvent(false); var next=new ManualResetEvent(false);
            var loader=new Loader(1024,1,delegate(LoadRequest job,Picture pic,long ms,bool hit,string error) {
                if(job.Path=="first") first.Set(); if(job.Path=="next" && error==null) next.Set();
            },delegate(string path,int edge) {
                if(path=="warm") { entered.Set(); if(!release.WaitOne(5000)) throw new Exception("test preload timeout"); }
                return image;
            },false);
            try {
                Picture ready; loader.Request("first",100,new [] { "warm" },100,out ready);
                Check(first.WaitOne(5000) && entered.WaitOne(5000),"preload entered");
                loader.Request("next",100,new string[0],100,out ready);
                Check(next.WaitOne(5000),"foreground bypasses blocked preload");
                loader.Request("next",100,new string[0],100,out ready);
                Check(Object.ReferenceEquals(ready,image),"hot image returned synchronously");
                loader.Cancel(); Check(!loader.WaitIdle(1),"busy preload detected");
                release.Set(); Check(loader.WaitIdle(5000),"drain before benchmark");
            } finally { release.Set(); loader.Dispose(); }
        }
        static void LatestWins(Picture image) {
            var entered=new ManualResetEvent(false); var release=new ManualResetEvent(false); var final=new ManualResetEvent(false);
            int skipped=0, stale=0;
            var loader=new Loader(1024,1,delegate(LoadRequest job,Picture pic,long ms,bool hit,string error) {
                if(job.Path=="blocked") Interlocked.Increment(ref stale);
                if(job.Path=="final" && error==null) final.Set();
            },delegate(string path,int edge) {
                if(path=="blocked") { entered.Set(); if(!release.WaitOne(5000)) throw new Exception("test foreground timeout"); }
                if(path=="skip") Interlocked.Increment(ref skipped);
                return image;
            },false);
            try {
                Picture ready; loader.Request("blocked",100,new string[0],100,out ready);
                Check(entered.WaitOne(5000),"foreground entered");
                // This check replaces a pending request. If the visible
                // worker claims "skip" first it is no longer pending.
                lock(typeof(Loader).GetField("gate",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(loader)) {
                    loader.Request("skip",100,new string[0],100,out ready);
                    loader.Request("final",100,new string[0],100,out ready);
                }
                release.Set();
                Check(final.WaitOne(5000) && skipped==0 && stale==0,"replace pending request and suppress stale delivery");
            } finally { release.Set(); loader.Dispose(); }
        }
        static void ResetDiscardsOldEpoch(Picture image) {
            var entered=new ManualResetEvent(false); var release=new ManualResetEvent(false); var done=new ManualResetEvent(false);
            int oldDelivered=0, reads=0;
            var loader=new Loader(1024,1,delegate(LoadRequest job,Picture pic,long ms,bool hit,string error) {
                if(job.Epoch==0) Interlocked.Increment(ref oldDelivered);
                else if(error==null) done.Set();
            },delegate(string path,int edge) {
                int n=Interlocked.Increment(ref reads);
                if(n==1) { entered.Set(); if(!release.WaitOne(5000)) throw new Exception("test reset timeout"); }
                return image;
            },false);
            try {
                Picture ready; loader.Request("same-path",100,new string[0],100,out ready);
                Check(entered.WaitOne(5000),"reset test entered");
                loader.Reset(); loader.Request("same-path",100,new string[0],100,out ready);
                Check(ready==null,"reset invalidates hot lookup"); release.Set();
                Check(done.WaitOne(5000) && reads==2 && oldDelivered==0,"old decode cannot repopulate new epoch");
            } finally { release.Set(); loader.Dispose(); }
        }
    }
    static class SelfTest {
        static void Assert(bool condition,string label) { if(!condition) throw new Exception(label); }
        static Picture Sample(int n) {
            var bitmap=BitmapSource.Create(n,n,96,96,PixelFormats.Bgra32,null,new byte[n*n*4],n*4); bitmap.Freeze();
            return new Picture { Bitmap=bitmap,Width=n,Height=n };
        }
        public static int Run() {
            string folder=Path.Combine(Path.GetTempPath(),"BlinkView-test-"+Guid.NewGuid().ToString("N"));
            string result=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"self-test-result.txt");
            try {
                Directory.CreateDirectory(folder);
                GridChecks.Run(); CoreChecks.Run(Sample); NisChecks.Run(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"native","nis","config-reference.bin"));
                JpegMetadataChecks.Run();
                CatalogChecks.Run(); FileJournalChecks.Run(); PhotoCatalogChecks.Run(); HeicPlanChecks.Run();
                File.WriteAllText(result,"RUNNING: Windows recycle, restore, locked source, partial batch undo, copy/move conflicts.");
                ShellFiles.CheckRoundTrip(folder);
                var cache=new LruCache(32); cache.Put("a",Sample(2)); cache.Put("b",Sample(2));
                Assert(cache.Get("a")!=null,"cache hit"); cache.Put("c",Sample(2));
                Assert(cache.Get("b")==null && cache.Get("a")!=null,"LRU eviction");
                Assert(cache.Bytes<=32,"cache budget"); cache.Put("large",Sample(10)); Assert(cache.Bytes<=32,"oversized cache entry");
                string[] order={"10.jpg","2.jpg","1.jpg"}; Array.Sort(order,new NaturalOrder()); Assert(order[1]=="2.jpg","natural order");
                string path=Path.Combine(folder,"sample.png");
                using(var stream=File.Create(path)) { var encoder=new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(Sample(100).Bitmap)); encoder.Save(stream); }
                var preview=Decoder.Read(path,50); Assert(preview.Width==100 && preview.Bitmap.PixelWidth==50,"downsample");
                Assert(preview.Bitmap.IsFrozen,"cross-thread frozen");
                var original=Decoder.Read(path,0); Assert(original.Bitmap.PixelWidth==100,"full decode");
                int width,height;
                using(var input=File.OpenRead(path)) {
                    Assert(RawPreviewDecoder.OpeningSize(input,false,out width,out height) && width==100 && height==100,"PNG opening probe");
                    Assert(!RawPreviewDecoder.OpeningSize(input,true,out width,out height),"PNG disguised as JPEG");
                }
                var fit=new PhotoFit(1920,1080,2048);
                var opening=new OpeningRaster(path,fit,PhotoDisplay.Standard,16L<<20);
                var prepared=opening.Take(FileStamp.ReadPhysical(path),CancellationToken.None);
                if(prepared!=null) {
                    Assert(prepared.Bitmap.IsFrozen && prepared.PixelWidth==100,"opening image thread handoff");
                    Assert(!opening.Matches(path,new PhotoFit(1080,1920,2048),PhotoDisplay.Standard),"changed monitor size");
                    File.SetLastWriteTimeUtc(path,File.GetLastWriteTimeUtc(path).AddMinutes(-1));
                    Assert(opening.Take(FileStamp.ReadPhysical(path),CancellationToken.None)==null,"changed startup file");
                }
                string bmpPath=Path.Combine(folder,"sample.bmp");
                using(var stream=File.Create(bmpPath)) { var encoder=new BmpBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(Sample(100).Bitmap)); encoder.Save(stream); }
                Assert(Decoder.Read(bmpPath,50).Bitmap.PixelWidth==50,"BMP preview");
                string webpPath=Path.Combine(folder,"sample.webp"); File.WriteAllBytes(webpPath,Convert.FromBase64String("UklGRh4AAABXRUJQVlA4TBEAAAAvAkAAEAdQsiJXpoCBiOh/AAA="));
                var webp=Decoder.Read(webpPath,2); Assert(webp.Width==3 && webp.Height==2 && webp.Bitmap.IsFrozen && webp.Bitmap.PixelWidth<=2,"WebP first frame and preview");
                File.Delete(path); Assert(!File.Exists(path),"file handle released");
                File.WriteAllText(path,"invalid image"); bool rejected=false;
                try { Decoder.Read(path,50); } catch(Exception) { rejected=true; } Assert(rejected,"corrupt file");
                var sliderTpl=Viewer.BuildAnimSliderTemplate(); Assert(sliderTpl!=null,"animSlider template parse");
                var testSlider=new Slider { Minimum=0, Maximum=9, Value=3, IsSnapToTickEnabled=true, IsMoveToPointEnabled=true, Template=sliderTpl };
                testSlider.ApplyTemplate(); testSlider.Measure(new Size(170,22)); testSlider.Arrange(new Rect(0,0,170,22));
                var testTrack=testSlider.Template.FindName("PART_Track",testSlider) as System.Windows.Controls.Primitives.Track;
                Assert(testTrack!=null && testTrack.Thumb!=null,"animSlider PART_Track and Thumb");
                File.WriteAllText(result,"PASS: file journal, Windows recycle/restore round trip, early preview, format selection, concurrent cache, protected neighbors, directional plans, foreground isolation, synchronous hot hit, latest request wins, reset epoch, cache hit, eviction, budget, oversized entry, natural sort, preview, freeze, full decode, unlocked file, corrupt image, animSlider template.\r\n"); return 0;
            } catch(Exception ex) { File.WriteAllText(result,"FAIL: "+ex); return 1; }
            finally { if(Directory.Exists(folder)) Directory.Delete(folder,true); }
        }
    }
}
