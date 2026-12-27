using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

// Public for the shortcut helper's dynamic Shell calls across assemblies.
public sealed class ExplorerFixture {
    public string Path;
    public string[] Selected;
    public ExplorerFixture Document { get { return this; } }
    public ExplorerFixture SelectedItems() { return this; }
    public int Count { get { return Selected.Length; } }
    public ExplorerFixture Item(int i) { return new ExplorerFixture {Path=Selected[i]}; }
    public ExplorerFixture Folder { get { if(Count!=0)throw new Exception("unexpected folder fallback");return this; } }
    public ExplorerFixture Self { get { return this; } }
}

static class DesktopReleaseProbe {
    const BindingFlags Members = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    static Window viewer;
    static object surface;
    static string phase;

    static object Get(object target, string name) {
        Type type = target as Type ?? target.GetType();
        var field = type.GetField(name, Members);
        return field != null ? field.GetValue(target) : type.GetProperty(name, Members).GetValue(target, null);
    }

    static void Set(object target, string name, object value) {
        (target as Type ?? target.GetType()).GetField(name, Members).SetValue(target, value);
    }

    static object Call(object target, string method, params object[] args) {
        return target.GetType().GetMethod(method, Members).Invoke(target, args);
    }

    static string[] Files { get { return (string[])Get(viewer, "files"); } }
    static HashSet<string> Picks { get { return (HashSet<string>)Get(viewer, "picked"); } }
    static string Current { get { return (string)Get(viewer, "current"); } }

    static void Check(bool passed, string check) {
        if (!passed) throw new InvalidOperationException(phase + ": " + check);
    }

    static void Pump() {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
        Thread.Sleep(5);
    }

    static void Wait(Func<bool> ready, string operation, int timeout = 10000) {
        var time = Stopwatch.StartNew();
        while(!ready() && time.ElapsedMilliseconds < timeout) Pump();
        Check(ready(), "timed out waiting for " + operation);
    }

    static void Open(string file, int count) {
        Call(viewer,"OpenPath",file,null,null,false);
        Wait(() => Files.Length==count && Current==file && (string)Call(viewer,"FocusedPicture")==file &&
            !(bool)Get(viewer,"scanning") && !(bool)Get(viewer,"arranging"),"initial file to display");
    }

    [DllImport("shell32.dll",CharSet=CharSet.Unicode)]
    static extern IntPtr CommandLineToArgvW(string command,out int count);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr ptr);

    static void ExplorerShortcut(Assembly app,string fixtures) {
        phase="Explorer Ctrl+Q";
        string root=Directory.CreateDirectory(Path.Combine(fixtures,"目錄 [Q] & 1")).FullName;
        string sub=Directory.CreateDirectory(Path.Combine(root,"sub")).FullName;
        string first=Path.Combine(root,"001.png"),chosen=Path.Combine(root,"050 拍攝.png");
        string nested=Path.Combine(sub,"100.png"),other=Path.Combine(root,"other.bin");
        Paint(first,Colors.Red); Paint(chosen,Colors.Blue); Paint(nested,Colors.Green);
        File.WriteAllText(other,"unsupported");
        var helper=Assembly.LoadFrom(Path.Combine(Path.GetDirectoryName(app.Location),"ExplorerShortcut.exe"));
        var read=helper.GetType("BlinkViewExplorer.ShortcutContext").GetMethod("SelectionPaths",Members);
        var launch=helper.GetType("BlinkViewExplorer.LaunchArguments");
        var request=app.GetType("BlinkView.LaunchRequest");
        Func<string[],string[]> select=items=>(string[])read.Invoke(null,new object[]{new ExplorerFixture{Path=root,Selected=items}});
        Func<string[],ProcessStartInfo> start=items=>(ProcessStartInfo)launch.GetMethod("StartInfo",Members).Invoke(null,new object[]{app.Location,select(items)});
        Action<string[]> open=items=>{
            var info=start(items);
            int count;
            IntPtr argv=CommandLineToArgvW("view.exe "+info.Arguments,out count);
            try {
                string[] paths=Enumerable.Range(1,count-1).Select(i=>Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv,i*IntPtr.Size))).ToArray();
                var parsed=request.GetMethod("Parse",Members).Invoke(null,new object[]{paths,root});
                Check(((string[])Get(parsed,"Paths")).SequenceEqual(items.Length==0?new[]{root}:items),"selection changed");
                Check(!(bool)Get(parsed,"Recursive")&&(bool)Get(parsed,"FromExplorer"),"forced recursion");
                Call(viewer,"HandleLaunch",parsed);
            } finally {LocalFree(argv);}
        };
        var prefs=Get(viewer,"settings");
        Set(prefs,"RememberFolder",false);
        foreach(bool recursive in new[]{false,true}) {
            Set(prefs,"IncludeSubfolders",!recursive);
            Set(prefs,"SingleImageIncludeSubfolders",recursive);
            open(new[]{chosen});
            Wait(()=>Current==chosen&&Files.Length==(recursive?3:2)&&!(bool)Get(viewer,"scanning")&&
                !(bool)Get(viewer,"arranging")&&(string)Get(viewer,"presentedPath")==chosen&&CurrentHasColor(Colors.Blue),"selected image");
            Check(Files.Contains(nested)==recursive&&Files.Contains(first),"single photo scope");
            open(recursive?new string[0]:new[]{root});
            Wait(()=>Current==first&&Files.Length==(recursive?2:3)&&!(bool)Get(viewer,"scanning")&&!(bool)Get(viewer,"arranging"),"folder preference");
            Check(Files.Contains(nested)!=recursive,"folder scope");
        }
        open(new[]{chosen,sub});
        Wait(()=>!(bool)Get(viewer,"incomingBusy")&&Files.Length==2&&Files.Contains(chosen)&&Files.Contains(nested),"mixed selection");
        string book=Path.Combine(fixtures,"book.cbz");
        WriteScopeArchive(book+".tmp",book,first,"1.png","2.png","3.png");
        open(new[]{book});
        Wait(()=>!(bool)Get(viewer,"incomingBusy")&&Files.Length==3&&Files.All(p=>p.Contains("book.cbz")),"selected CBZ");
        string unsupported=(string)app.GetType("BlinkView.I18n").GetMethod("T",Members).Invoke(null,new object[]{"不支援選取的檔案格式。"});
        open(new[]{other});
        Wait(()=>(string)Get(Get(viewer,"fileNotice"),"Text")==unsupported,"unsupported selection notice");
        Check(Files.Length==3&&Files.All(p=>p.Contains("book.cbz")),"unsupported file changed source");
        string epub=Path.Combine(fixtures,"pictures.epub"),pdf=Path.Combine(fixtures,"read.pdf");
        WriteScopeArchive(epub+".tmp",epub,chosen,"images/1.png","images/2.png");
        open(new[]{epub});
        Wait(()=>!(bool)Get(viewer,"incomingBusy")&&Files.Length==2&&Current.StartsWith(epub+"\\",StringComparison.OrdinalIgnoreCase)
            &&CurrentHasColor(Colors.Blue),"selected picture EPUB");
        WritePdfSearchFixture(pdf,true);
        open(new[]{pdf});
        Wait(()=>!(bool)Get(viewer,"incomingBusy")&&Current.StartsWith(pdf+"\\",StringComparison.OrdinalIgnoreCase)
            &&(string)Get(viewer,"presentedPath")==Current,"selected PDF");
        bool rejected=false;
        try {select(new[]{"::{virtual}"});} catch(TargetInvocationException e){rejected=e.InnerException is InvalidOperationException;}
        Check(rejected,"virtual item opened current folder");
        var many=Enumerable.Range(0,600).Select(i=>Path.Combine(root,i+" 相片.png")).ToArray();
        var large=start(many);
        Check(large.RedirectStandardInput,"large multi-selection");
        using(var stream=new MemoryStream()) {
            using(var writer=new BinaryWriter(stream,Encoding.UTF8,true)) {
                writer.Write(many.Length);
                foreach(string path in many)writer.Write(path);
            }
            stream.Position=0;
            var parsed=request.GetMethod("ReadExplorerSelection",Members).Invoke(null,new object[]{stream,root});
            Check(((string[])Get(parsed,"Paths")).SequenceEqual(many),"lost paths from pipe");
        }
        Console.WriteLine("PASS Ctrl+Q selected pixels, both recursion preferences, no selection, mixed paths, CBZ, image EPUB, PDF, unsupported, virtual, long selection");
    }

    static void Paint(string path, Color color, int width=640, int height=420) {
        var drawing = new DrawingVisual();
        using (var dc = drawing.RenderOpen())
            dc.DrawRectangle(new SolidColorBrush(color), null, new Rect(0,0,width,height));
        var bitmap = new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
        bitmap.Render(drawing);
        BitmapEncoder encoder = Path.GetExtension(path).Equals(".jpg",StringComparison.OrdinalIgnoreCase) ? (BitmapEncoder)new JpegBitmapEncoder() : new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var file = File.Create(path)) encoder.Save(file);
    }

    static bool CurrentHasColor(Color color) {
        if (!(bool)Get(viewer,"HasPresentedView")) return false;
        var bitmap=(BitmapSource)Get(Get(surface,"Picture"),"Bitmap");
        if (bitmap==null) return false;
        var pixels=new byte[4];
        new FormatConvertedBitmap(bitmap,PixelFormats.Bgra32,null,0).CopyPixels(new Int32Rect(0,0,1,1),pixels,4,0);
        return pixels[0]==color.B && pixels[1]==color.G && pixels[2]==color.R;
    }

    static void SendKey(Key key) {
        // OnKey also reads the dispatcher's real modifier state. Never combine
        // a test arrow or Delete with a modifier held on the shared desktop.
        if(Keyboard.Modifiers!=ModifierKeys.None) {
            Console.WriteLine("Waiting for unmodified "+key+" (held "+Keyboard.Modifiers+")");
            Wait(()=>Keyboard.Modifiers==ModifierKeys.None,"unmodified "+key);
        }
        DispatchKey(key);
    }
    static void DispatchKey(Key key) {
        var e=new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(viewer),Environment.TickCount,key);
        e.RoutedEvent=Keyboard.PreviewKeyDownEvent;
        Call(viewer,"OnKey",viewer,e);
    }

    // Deliver the WPF preview and bubble pair, just as mouse input does.
    static void PictureWheel(int delta) {
        var target=(UIElement)surface;
        var wheel=new MouseWheelEventArgs(Mouse.PrimaryDevice,Environment.TickCount,delta);
        wheel.RoutedEvent=Mouse.PreviewMouseWheelEvent;
        target.RaiseEvent(wheel);
        if(!wheel.Handled) {
            wheel.RoutedEvent=Mouse.MouseWheelEvent;
            target.RaiseEvent(wheel);
        }
        Check(wheel.Handled,"unhandled picture wheel");
    }

    static void OpeningWheel(string[] paths) {
        phase="opening wheel";
        var panel=(FrameworkElement)surface;
        var settings=Get(viewer,"settings");
        bool zoom=(bool)Get(settings,"WheelZoom");
        Set(settings,"WheelZoom",false);
        try {
            // Hold only the first paint. The real scan, sort and decode finish
            // normally, so the wheel could actually reach the adjacent photo.
            panel.Visibility=Visibility.Collapsed;
            Call(viewer,"OpenPath",paths[2],null,null,false);
            Wait(()=>Current==paths[2]&&Files.Length==paths.Length&&!(bool)Get(viewer,"scanning")&&!(bool)Get(viewer,"arranging"),"sorted target");
            Wait(()=>(string)Get(viewer,"presentedPath")==paths[2],"first decode");
            Check(Get(surface,"Picture")!=Get(surface,"DrawnPicture"),"frame already drawn");
            PictureWheel(120);
            Check(Current==paths[2],"wheel changed target before first draw");
            PictureWheel(-120);
            Check(Current==paths[2],"reverse wheel changed target before first draw");
            panel.Visibility=Visibility.Visible;
            Wait(()=>(bool)Call(viewer,"PageWasDrawn"),"opening paint");
            Pump();
            Check(Current==paths[2]&&CurrentHasColor(Colors.Red),"early wheel replayed");

            // Consecutive events in one dispatcher turn, without an intervening paint.
            PictureWheel(-120);
            Check(Current==paths[3],"first normal wheel blocked");
            PictureWheel(-120);
            Check(Current==paths[4],"second normal wheel blocked");
            Wait(()=>(bool)Call(viewer,"PageWasDrawn"),"ordinary wheel paint");

            panel.Visibility=Visibility.Collapsed;
            Call(viewer,"OpenPath",paths[2],null,null,false);
            Wait(()=>Current==paths[2]&&Files.Length==paths.Length&&!(bool)Get(viewer,"scanning")&&!(bool)Get(viewer,"arranging"),"sorted target");
            PictureWheel(120);
            Check(Current==paths[2],"new open did not rearm");
            SendKey(Key.Left);
            Check(Current==paths[1],"early keyboard navigation blocked");
            PictureWheel(-120);
            Check(Current==paths[1],"wheel overrode active keyboard navigation");
            panel.Visibility=Visibility.Visible;
            Wait(()=>(bool)Call(viewer,"PageWasDrawn"),"keyboard paint");
            Check(Current==paths[1]&&CurrentHasColor(Colors.Green),"wrong keyboard result");
            PictureWheel(120);
            Wait(()=>Current==paths[0]&&(bool)Call(viewer,"PageWasDrawn"),"wheel after keyboard");

            string broken=Path.Combine(Path.GetDirectoryName(paths[0]),"broken.png");
            File.WriteAllText(broken,"invalid PNG");
            Call(viewer,"OpenPath",broken,null,null,false);
            Wait(()=>Current==broken&&(string)Get(viewer,"pageLoadErrorPath")==broken&&Files.Length==paths.Length+1&&
                !(bool)Get(viewer,"scanning")&&!(bool)Get(viewer,"arranging"),"failed first file");
            PictureWheel(120);
            Wait(()=>Current==paths[9]&&(bool)Call(viewer,"PageWasDrawn"),"wheel after broken first file");
            File.Delete(broken);
        } finally {
            panel.Visibility=Visibility.Visible;
            Set(settings,"WheelZoom",zoom);
        }
        Console.WriteLine("PASS opening wheel, no replay, keyboard before draw, consecutive wheels, reopen, broken file");
        phase="UX review";
    }

    static void UxReview(string folder,string pdf) {
        phase="UX review";
        Call(viewer,"PopulateMenu",2);
        Check(!((MenuItem[])Get(viewer,"topMenus"))[2].Items.OfType<MenuItem>().Single(m=>m.InputGestureText=="Ctrl+F").IsEnabled,"empty search");
        Call(viewer,"OpenSearch");
        Check(!(bool)Get(viewer,"FileSearchOpen"),"empty search shortcut");
        var paths=Enumerable.Range(0,10).Select(i=>Path.Combine(folder,i+".png")).ToArray();
        for(int i=0;i<paths.Length;i++)Paint(paths[i],i%2==0?Colors.Red:Colors.Green);
        OpeningWheel(paths);
        try{Open(paths[2],10);}catch{Console.WriteLine("open: "+Files.Length+" current "+Current+" target "+Call(viewer,"FocusedPicture")+" expected "+paths[2]);throw;}
        Call(viewer,"SetGridSide",2,0,null,null);
        Wait(()=>(bool)Call(viewer,"PageWasDrawn"),"grid");
        Check((int)Call(viewer,"TargetGridSlot")==2&&(string)Call(viewer,"FocusedPicture")==paths[2],"unframed current");
        Call(viewer,"SetGridFocus",3,false,false);
        Call(viewer,"HideGridFocus");
        Check((int)Call(viewer,"TargetGridSlot")==3&&!(bool)Get(viewer,"GridFocusActive"),"hide keeps target");
        Call(viewer,"BrowseGridPage",1);
        Wait(()=>(bool)Call(viewer,"PageWasDrawn"),"second page");
        Check((string)Call(viewer,"FocusedPicture")==paths[7],"paging keeps slot");
        Call(viewer,"OpenFileSearch");
        var filenameQuery=(TextBox)Get(viewer,"fileSearchText");
        filenameQuery.Text="not-present";
        Call(viewer,"AcceptFileSearch");
        Wait(()=>Get(viewer,"fileSearchJob")==null,"no result");
        Check((bool)Get(viewer,"FileSearchOpen")&&(string)Call(viewer,"FocusedPicture")==paths[7],"no stale navigation");
        filenameQuery.Text="1.png";
        Call(viewer,"AcceptFileSearch");
        filenameQuery.Text="2.png";
        Call(viewer,"AcceptFileSearch");
        Wait(()=>(bool)Get(viewer,"GridFocusActive")&&(bool)Get(viewer,"PagePresented")&&(string)Call(viewer,"FocusedPicture")==paths[2],"immediate file search");
        Console.WriteLine("PASS U1 focus, paging and immediate search");
        SendKey(Key.Z);
        Wait(()=>(int)Get(viewer,"gridSide")==1&&Current==paths[2]&&(bool)Get(viewer,"HasPresentedView"),"single 3");
        SendKey(Key.End);
        Wait(()=>Current==paths[9]&&(bool)Get(viewer,"HasPresentedView"),"last single");
        SendKey(Key.Z);
        Wait(()=>(int)Get(viewer,"PageStart")==8&&(string)Call(viewer,"FocusedPicture")==paths[9],"return at 10");
        SendKey(Key.Home);
        Wait(()=>(int)Get(viewer,"PageStart")==0&&(bool)Call(viewer,"PageWasDrawn"),"home");
        SendKey(Key.End);
        Wait(()=>(int)Get(viewer,"PageStart")==8&&(string)Call(viewer,"FocusedPicture")==paths[9],"fixed end");
        SendKey(Key.Home);
        Wait(()=>(bool)Call(viewer,"PageWasDrawn"),"first grid");
        Call(viewer,"SetGridFocus",3,false,false);
        Call(viewer,"ToggleMangaSpread");
        Wait(()=>(string)Call(viewer,"FocusedPicture")==paths[3],"manga retains focus");
        Console.WriteLine("PASS U2 Z and End, manga");
        SendKey(Key.C);
        Wait(()=>(bool)Get(viewer,"cropActive"),"grid crop");
        SendKey(Key.Escape);
        Wait(()=>(int)Get(viewer,"gridSide")>1&&(bool)Call(viewer,"PageWasDrawn")&&Call(viewer,"FocusedPicture")!=null,"return spread");
        SendKey(Key.Z);
        Wait(()=>(bool)Get(viewer,"HasPresentedView")&&(int)Get(viewer,"gridSide")==1&&Call(viewer,"FocusedPicture")!=null,"single");
        SendKey(Key.H);SendKey(Key.C);Wait(()=>(bool)Get(viewer,"cropActive"),"mirror crop");SendKey(Key.Escape);
        Check((bool)Get(surface,"FlipHorizontal"),"crop restored mirror");
        SendKey(Key.H);
        Call(viewer,"EnterStripMode");
        Call(viewer,"StripJumpToIndex",4);
        Wait(()=>Current==paths[4]&&Call(viewer,"StripCurrentPicture")!=null,"red strip");
        var prepare=viewer.GetType().GetMethod("PrepareClipboardPixels",Members);
        foreach(var picture in new object[]{Call(viewer,"StripCurrentPicture"),null}) {
            var prepared=(Tuple<BitmapSource,byte[]>)prepare.Invoke(null,new object[]{Current,Current,picture,0,CancellationToken.None});
            using(var stream=new MemoryStream(prepared.Item2))foreach(var bmp in new[]{prepared.Item1,new PngBitmapDecoder(stream,BitmapCreateOptions.None,BitmapCacheOption.OnLoad).Frames[0]}) {
                var px=new byte[4];
                new FormatConvertedBitmap(bmp,PixelFormats.Bgra32,null,0).CopyPixels(new Int32Rect(0,0,1,1),px,4,0);
                Check(px[2]==255&&px[1]==0,"red copy");
            }
        }
        var location=viewer.GetType().GetMethod("PictureLocation",Members);
        if(String.IsNullOrEmpty(pdf))pdf=Path.Combine(folder,"fixture.pdf");
        Check((string)location.Invoke(null,new object[]{pdf+"\\0002.png",false})==pdf&&((string)location.Invoke(null,new object[]{pdf+"\\0002.png",true})).Contains("2")&&(string)location.Invoke(null,new object[]{"test.cbz\\ch\\p.png",true})=="ch/p.png","container and internal paths");
        SendKey(Key.C);
        Wait(()=>(bool)Get(viewer,"cropActive")&&Current==paths[4],"one C");
        SendKey(Key.Escape);
        Wait(()=>(bool)Get(viewer,"stripMode")&&Current==paths[4],"strip return");
        Console.WriteLine("PASS U3 clipboard, paths, crop and return");
        var prefs=Get(viewer,"settings");
        Set(prefs,"SaveJpegRotation",false);
        Action idle=()=>Wait(()=>!(bool)Get(viewer,"fileBusy"),"rotation idle");
        SendKey(Key.H);
        Check(((HashSet<string>)Get(viewer,"stripMirrors")).Contains(paths[4])&&!(bool)Get(viewer,"CanToggleViewLock"),"strip H L");
        SendKey(Key.H);
        // Returning from crop restores the index before the strip's first paint.
        // A file operation must not target a cached but not yet drawn picture.
        Func<bool> drawn=()=>Current==paths[4]&&Call(viewer,"DisplayedStamp",paths[4])!=null;
        if(!drawn()) {
            SendKey(Key.T);idle();
            Check((int)Call(viewer,"ViewTurns",paths[4])==0,"reject rotation before strip paint");
            Console.WriteLine("PASS strip rotation blocked before first paint");
        }
        Wait(drawn,"strip paint after crop");
        SendKey(Key.T);idle();
        Check((int)Call(viewer,"ViewTurns",paths[4])==1,"strip T");
        Call(viewer,"HistoryAction",false);idle();
        Check((int)Call(viewer,"ViewTurns",paths[4])==0,"view undo");
        Call(viewer,"HistoryAction",true);idle();
        Check((int)Call(viewer,"ViewTurns",paths[4])==1,"view redo");
        Call(viewer,"HistoryAction",false);idle();
        Set(prefs,"SaveJpegRotation",true);
        Wait(drawn,"strip paint before physical rotation");
        string rotated=Current;
        SendKey(Key.T);SendKey(Key.T);SendKey(Key.T);idle();
        Func<int> width=()=>{using(var s=File.OpenRead(rotated))return BitmapFrame.Create(s,BitmapCreateOptions.IgnoreImageCache,BitmapCacheOption.OnLoad).PixelWidth;};
        Check(width()==420,"physical turn");
        for(int i=0;i<3;i++){Call(viewer,"HistoryAction",false);idle();Check(width()==(i==1?420:640),"undo "+i);}
        Call(viewer,"HistoryAction",true);idle();Check(width()==420,"redo physical");
        Paint(rotated,Colors.Blue,280,190);
        Call(viewer,"HistoryAction",false);idle();
        Check(width()==280&&Call(Get(viewer,"journal"),"PendingRotation",false)!=null,"reject replaced file");
        Console.WriteLine("PASS U4 strip rotation, mirror, undo and file guard");
        Call(viewer,"ExitStripMode",false,true,false);
        string another=Directory.CreateDirectory(Path.Combine(folder,"another")).FullName;
        for(int i=0;i<4;i++)Paint(Path.Combine(another,i+".png"),Colors.Green);
        var broken=Path.Combine(another,"3.png");File.WriteAllText(broken,"bad");
        Open(Path.Combine(another,"0.png"),4);
        Call(viewer,"SetGridSide",2,0,null,null);
        Wait(()=>Enumerable.Range(0,3).All(i=>Call(viewer,"DisplayedGridPath",i,true)!=null),"good images");
        Call(viewer,"PickDisplayedPage");
        Check(Picks.Count==3&&!Picks.Contains(broken),"skip broken");
        var allFiles=Files;
        Set(viewer,"files",allFiles.Take(1).ToArray());
        Call(viewer,"ShowPicked");
        var review=(Window)Get(viewer,"pickedReviewWindow");
        var combo=LogicalControls<ComboBox>(review).Single(x=>x.Name=="PickScopeSelector");
        Check(combo.Visibility==Visibility.Visible&&combo.SelectedIndex==0&&LogicalControls<Button>(review).Count(b=>b.Content.ToString().EndsWith("(1)"))>=3,"default filtered");
        combo.SelectedIndex=1;
        Check(LogicalControls<Button>(review).Count(b=>b.Content.ToString().EndsWith("(3)"))>=3,"all picks");
        review.Close();
        Set(viewer,"files",allFiles);
        bool asked=false;
        viewer.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{
            var prompt=viewer.OwnedWindows.Cast<Window>().FirstOrDefault(w=>w.IsVisible);
            if(prompt!=null){asked=LogicalControls<Button>(prompt).Any(b=>b.IsDefault&&b.IsCancel);prompt.DialogResult=false;}
        }));
        viewer.Close();
        Check(asked&&viewer.IsLoaded&&Picks.Count==3,"cancel close keeps picks");
        Call(viewer,"ClearAllPicks");
        Console.WriteLine("PASS U5 broken, filtered and all picks, cancel close");
        phase="U6";
        string book=Path.Combine(folder,"terms.pdf");
        WritePdfSearchFixture(book,true);
        OpenSearchPdf(book);
        var hits=FindPdfText("nee needle｜NEEDLE |  another　\"Late page\" |");
        Check(hits.Length==2&&(int)Get(hits[0],"Count")==3&&(int)Get(hits[1],"Count")==2,"OR and long phrase counts");
        Call(viewer,"StepPdfSearch",1);
        Wait(()=>Get(viewer,"pdfSearchBoxes")!=null&&Current==Files[1],"multi geometry");
        Check(((int[])Get(viewer,"pdfSearchColors")).SequenceEqual(new[]{1,2,1}),"color order");
        SendKey(Key.Escape);
        Check(!(bool)Get(viewer,"PdfSearchOpen")&&Get(viewer,"pdfSearchBoxes")!=null,"keep marks");
        SendKey(Key.F3);
        Wait(()=>Current==Files[12]&&Get(viewer,"pdfSearchBoxes")!=null,"continue after Esc");
        Call(viewer,"OpenSearch");
        ((TextBox)Get(viewer,"pdfSearchBox")).Clear();
        Check(Get(viewer,"pdfSearchBoxes")==null&&((ListBox)Get(viewer,"pdfSearchResults")).Items.Count==0,"clear marks");
        SendKey(Key.Escape);
        TestPdfSearch(viewer.GetType().Assembly,folder,null,File.Exists(pdf)?pdf:null);
        Console.WriteLine("PASS U6 PDF OR and explicit clear");
        phase="U7";
        Call(viewer,"CloseFileSearch",false);Call(viewer,"ClosePdfSearch",true);
        Check(Call(viewer,"OtherFilesTargets")==null,"no V for a standalone PDF");
        Call(viewer,"EnterStripMode");
        Wait(()=>Call(viewer,"StripCurrentPicture")!=null,"strip zoom test");
        Call(viewer,"StripSetPhysicalZoom",2.0);
        var zoom=(Button)Get(viewer,"hoverBarZoom");
        Action clickZoom=()=>zoom.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        clickZoom();
        Check((bool)Get(viewer,"HoverAtActualSize")&&!(bool)((Button)Get(viewer,"hoverBarDelete")).IsEnabled,"strip 100%, no delete");
        clickZoom();
        Check((bool)Get(viewer,"stripFitWidth"),"strip fit width");
        Call(viewer,"ExitStripMode",false,true,false);
        viewer.GetType().Assembly.GetType("BlinkView.I18n").GetMethod("Load",Members).Invoke(null,new object[]{"zh-TW"});
        Call(viewer,"RefreshMenuHeaders");
        viewer.Width=320;viewer.Height=240;viewer.UpdateLayout();Pump();
        var bar=(FrameworkElement)Get(viewer,"hoverBar");
        bar.Visibility=Visibility.Visible;Call(viewer,"UpdateHoverUiState");viewer.UpdateLayout();Pump();
        var menu=(Menu)Get(viewer,"mainMenu");
        Check(((MenuItem)Get(viewer,"compactMenu")).Items.Count==9&&menu.ActualHeight<55,"one-row top");
        Check(((Button)Get(viewer,"hoverMore")).IsVisible&&bar.DesiredSize.Width<=((FrameworkElement)bar.Parent).ActualWidth,"bottom fits");
        viewer.Width=980;viewer.Height=720;viewer.UpdateLayout();Pump();
        Check(menu.Items.Count==9,"expanded menus");
        Call(viewer,"HideHoverUi");
        Open(paths[2],10);
        Call(viewer,"SetGridSide",2,0,null,null);
        Wait(()=>(bool)Call(viewer,"PageWasDrawn")&&Call(viewer,"FocusedPicture")!=null,"no frame grid");
        Call(viewer,"HideGridFocus");
        clickZoom();
        Wait(()=>(int)Get(viewer,"gridSide")==1&&(bool)Get(viewer,"HasPresentedView")&&(bool)Get(viewer,"HoverAtActualSize"),"grid 1:1");
        SendKey(Key.Z);
        Wait(()=>(int)Get(viewer,"gridSide")>1&&(bool)Call(viewer,"PageWasDrawn"),"grid return "+Get(viewer,"gridSide")+" "+Get(viewer,"returnGridSide")+" "+viewer.IsActive+" "+Keyboard.Modifiers);
        Call(viewer,"SetGridFocus",2,false,false);
        clickZoom();
        Wait(()=>(int)Get(viewer,"gridSide")==1&&(bool)Get(viewer,"HasPresentedView")&&(bool)Get(viewer,"HoverAtActualSize"),"framed grid 1:1");
        // Reading direction can only be changed in the two-page layout.
        int pair=(int)viewer.GetType().Assembly.GetType("BlinkView.GridModes").GetField("PairSide",Members).GetValue(null);
        Call(viewer,"SetGridSide",pair,0,null,null);
        Wait(()=>(int)Get(viewer,"gridSide")==pair&&(bool)Call(viewer,"PageWasDrawn"),"direction menu in pair mode");
        var ini=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"BlinkView.ini");
        Check((ini.IndexOf("ux1397",StringComparison.OrdinalIgnoreCase)>=0||Directory.GetParent(AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar)).Name.StartsWith("desktop-release-"))&&!File.Exists(ini),"isolated portable INI");
        var settingsType=prefs.GetType();
        bool rtl=!(bool)Get(prefs,"MangaRtl");
        using(var locked=new FileStream(ini,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
            Set(settingsType,"Temporary",false);
            try {
                Call(viewer,"SetMangaRtl",rtl);
                string failure=(string)Get(Get(viewer,"fileNotice"),"Text");
                Check(failure.Contains("視窗")||failure.Contains("window"),"failure message "+failure);
                Call(viewer,"ToggleStripUniformWidth");
                Check(failure.Equals(Get(Get(viewer,"fileNotice"),"Text")),"uniform width failure");
                Call(viewer,"SetPdfReadingTheme",2);
                Check(failure.Equals(Get(Get(viewer,"fileNotice"),"Text")),"theme failure");
            }finally {Set(settingsType,"Temporary",true);}
        }
        Set(settingsType,"Temporary",false);
        try {Call(viewer,"SaveMenuSettings");}finally{Set(settingsType,"Temporary",true);}
        Check(File.ReadAllLines(ini).Contains("MangaRtl="+(rtl?"1":"0")),"retry");
        File.Move(ini,Path.Combine(folder,"saved.ini"));
        Console.WriteLine("PASS U7 PDF, menus, grid zoom and locked INI recovery");
        phase="U8";
        Call(viewer,"SetGridSide",1,0,null,null);
        Wait(()=>(int)Get(viewer,"gridSide")==1&&Call(viewer,"FocusedPicture")!=null,"single target");
        SendKey(Key.Space);
        Check(Picks.Count==1,"single pick");
        Call(viewer,"ToggleQuickPickedView");
        Wait(()=>Files.Length==1&&(bool)Get(viewer,"inSubset")&&!(bool)Get(viewer,"restoringWork")&&Call(viewer,"FocusedPicture")!=null,"subset");
        SendKey(Key.Space);
        Check(Picks.Count==0,"empty subset");
        Call(viewer,"PopulateMenu",6);
        var restore=((MenuItem[])Get(viewer,"topMenus"))[6].Items.OfType<MenuItem>().Single(m=>m.InputGestureText.StartsWith("Shift+B"));
        Check(restore.IsEnabled,"zero return button");
        restore.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Wait(()=>Files.Length==10&&!(bool)Get(viewer,"restoringWork")&&!(bool)Get(viewer,"inSubset"),"zero menu returns");
        string archive=Path.Combine(folder,"batch.cbz");
        WriteScopeArchive(archive+".tmp",archive,paths[3],"ch/photo.png");
        Call(viewer,"StartIncoming",new[]{paths[1],archive},false,null,false,false,false);
        Wait(()=>Files.Length==2&&!(bool)Get(viewer,"incomingBusy")&&!(bool)Get(viewer,"scanning")&&!(bool)Get(viewer,"arranging"),"mixed source");
        Check(Call(viewer,"OtherFilesTargets")!=null,"mixed V");
        Call(viewer,"SetGridSide",2,0,null,null);
        Wait(()=>Enumerable.Range(0,2).All(i=>Call(viewer,"DisplayedGridPath",i,true)!=null),"two pictures ready");
        Call(viewer,"PickDisplayedPage");Check(Picks.Count==2,"both picks");
        Call(viewer,"ShowPicked");
        var mixed=(Window)Get(viewer,"pickedReviewWindow");
        Check(LogicalControls<Button>(mixed).Count(b=>b.Content.ToString().EndsWith("(1)"))==2,"only one writable");
        mixed.Close();
        int prompts=0;
        var watch=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(15)};
        watch.Tick+=delegate{
            var dialog=viewer.OwnedWindows.Cast<Window>().FirstOrDefault(w=>w.IsVisible);
            if(dialog==null)return;
            prompts++;dialog.DialogResult=false;
        };
        watch.Start();
        Call(viewer,"StartIncoming",new[]{book},false,null,false,false,false);
        Wait(()=>prompts==1&&!(bool)Get(viewer,"incomingBusy"),"cancel replacement");
        Check(Files.Length==2&&Picks.Count==2,"kept picks after replacement canceled");
        Call(viewer,"StartIncoming",new[]{paths[8]},true,null,false,false,false);
        Wait(()=>Files.Length==3&&!(bool)Get(viewer,"incomingBusy")&&!(bool)Get(viewer,"arranging"),"append");
        watch.Stop();
        Check(prompts==1&&Picks.Count==2,"append keeps picks without prompting");
        Call(viewer,"ClearAllPicks");
        Call(viewer,"SetGridSide",1,null,null,null);
        Set(prefs,"OpenOtherPdfsContinuous",true);
        OpenSearchPdf(book);
        Wait(()=>(bool)Get(viewer,"stripMode")&&Call(viewer,"StripCurrentPicture")!=null,"open straight into strip");
        var clipboard=viewer.GetType().GetMethod("PrepareClipboardImage",Members);
        object data=clipboard.Invoke(null,new object[]{Current,null,0,CancellationToken.None});
        using((IDisposable)Get(data,"Item1")) {
            Check(((BitmapSource)Get(data,"Item2")).PixelWidth>0&&((byte[])Get(data,"Item3")).Length>8,"PDF null base Bitmap and PNG");
        }
        string page=Current;
        SendKey(Key.C);
        Wait(()=>(bool)Get(viewer,"cropActive")&&Current==page,"one C, PDF");
        SendKey(Key.Escape);
        Wait(()=>(bool)Get(viewer,"stripMode")&&Current==page,"PDF crop return");
        Call(viewer,"ExitStripMode",false,true,false);
        Console.WriteLine("PASS direct PDF strip copy and crop");
        TestBatchRecycleChange(viewer.GetType().Assembly,folder);
        Call(viewer,"ClearAllPicks");
        Console.WriteLine("PASS U8 zero picks, mixed CBZ, append, cancel and batch");
    }

    static void CheckTitle(string name) {
        Check(viewer.Title.StartsWith(name+" — ",StringComparison.Ordinal),"expected title for "+name+", got "+viewer.Title);
    }

    static void FolderScanBenchmark(string root,string kind) {
        phase="folder scan "+kind;
        string folder=Path.Combine(root,kind);
        Directory.CreateDirectory(folder);
        string png=Path.Combine(root,"seed.png");
        if(!File.Exists(png)) Paint(png,Colors.Orange,96,64);
        int count=kind=="loose"?8000:4000;
        string archive=Path.Combine(folder,"pages.zip");
        if(kind=="loose") {
            for(int i=count;i>0;i--) {
                string dest=Path.Combine(folder,"page"+i+".png");
                if(!File.Exists(dest)) File.Copy(png,dest);
            }
        } else if(!File.Exists(archive)) {
            byte[] bytes=File.ReadAllBytes(png);
            using(var stream=File.Create(archive))
            using(var zip=new ZipArchive(stream,ZipArchiveMode.Create)) {
                for(int i=1;i<=count;i++) using(var entry=zip.CreateEntry("page"+i+".png",CompressionLevel.NoCompression).Open())
                    entry.Write(bytes,0,bytes.Length);
            }
        }
        Set(Get(viewer,"settings"),"RememberFolder",false);
        int frames=0;
        EventHandler warm=delegate {frames++;};
        CompositionTarget.Rendering+=warm;
        try { Wait(()=>frames>=3,"ready window"); } finally { CompositionTarget.Rendering-=warm; }
        var watch=new Stopwatch();
        long first=-1,total=-1;
        string drawn=null;
        EventHandler observe=delegate {
            if(first<0 && Current!=null && Get(surface,"DrawnPicture")!=null && (bool)Get(viewer,"HasPresentedView")) {
                first=watch.ElapsedMilliseconds;drawn=Current;
            }
        };
        CompositionTarget.Rendering+=observe;
        try {
            watch.Start();
            Call(viewer,"OpenPath",folder,true,null,false);
            Wait(delegate {
                if(total<0 && Files.Length==count && !(bool)Get(viewer,"scanning") && !(bool)Get(viewer,"arranging"))
                    total=watch.ElapsedMilliseconds;
                return first>=0 && total>=0;
            },"first drawn frame and final catalog",60000);
        } finally { CompositionTarget.Rendering-=observe; }
        Check(Path.GetFileName(drawn)=="page1.png","first drawn file "+drawn);
        Check(Files.Select(Path.GetFileName).SequenceEqual(Enumerable.Range(1,count).Select(i=>"page"+i+".png")),"natural list");
        Console.WriteLine("FOLDER {0} count={1} first_ms={2} ready_ms={3}",kind,count,first,total);
    }

    static bool DrawsBitmap(Drawing drawing,ImageSource image) {
        var bitmap=drawing as ImageDrawing;
        if(bitmap!=null)return ReferenceEquals(bitmap.ImageSource,image);
        var group=drawing as DrawingGroup;
        return group!=null && group.Children.Any(child=>DrawsBitmap(child,image));
    }

    // Both WPF processes inherit a single allowed logical processor. The cache limit
    // here is local to a test reader; production user preferences stay untouched.
    static void ConstrainReader() {
        using(var p=Process.GetCurrentProcess()) {
            long mask=p.ProcessorAffinity.ToInt64();
            p.ProcessorAffinity=new IntPtr(mask&-mask);
        }
        Call(Get(viewer,"loader"),"Configure",64L<<20,64,7);
    }
    static void LimitedReader(Assembly app,string[] args) {
        ConstrainReader();
        bool peerMode=args[2]=="cbz-peer";
        string name=peerMode?args[3]:"BlinkViewBench"+Guid.NewGuid().ToString("N");
        using(var ready=new EventWaitHandle(false,EventResetMode.ManualReset,name+"ready"))
        using(var stop=new EventWaitHandle(false,EventResetMode.ManualReset,name+"stop")) {
            if(peerMode) {
                Set(Get(viewer,"settings"),"RememberFolder",false);
                Call(viewer,"OpenPath",args.Length>4?args[4]:Path.Combine(args[1],"pages.cbz"),null,null,false);
                Wait(()=>Files.Length>1&&Get(surface,"DrawnPicture")!=null,"peer first frame",20000);
                ready.Set();var since=Stopwatch.StartNew();var sinceTurn=Stopwatch.StartNew();
                while(!stop.WaitOne(0)&&since.ElapsedMilliseconds<60000) {
                    Pump();
                    if(sinceTurn.ElapsedMilliseconds>=150) {Call(viewer,"Browse",1);sinceTurn.Restart();}
                }
                return;
            }
            var start=new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,
                string.Format("\"{0}\" \"{1}\" cbz-peer {2}",args[0],args[1],name)+(args.Length>4?" \""+args[4]+"\"":"")) {UseShellExecute=false};
            using(var peer=Process.Start(start)) {
                try {
                    Wait(()=>ready.WaitOne(0)||peer.HasExited,"second reader ready",25000);
                    Check(!peer.HasExited,"peer startup");
                    viewer.Activate();ReaderLatency(app,args[1],args[2],args.Length>4?args[3]:null);
                    Check(!peer.HasExited,"peer still reading");peer.Refresh();
                    Console.WriteLine("peer_peak_ws="+peer.PeakWorkingSet64);
                } finally {
                    stop.Set();
                    if(!peer.WaitForExit(5000))peer.Kill();
                }
                Check(peer.ExitCode==0,"peer exit");
            }
        }
    }
    static void ReaderLatency(Assembly app,string root,string mode,string sample=null) {
        phase=mode;
        string book=sample??Path.Combine(root,"pages.cbz");
        var clock=new Stopwatch();
        if(mode=="launch-queue") {
            var type=app.GetType("BlinkView.LaunchRequest");
            var first=Activator.CreateInstance(type,true);
            var second=Activator.CreateInstance(type,true);
            var a=Path.Combine(root,"photos","first.jpg");
            var b=Path.Combine(root,"append","second.jpg");
            Directory.CreateDirectory(Path.GetDirectoryName(b));File.Copy(a,b,true);
            Set(first,"Paths",new[]{a});Set(second,"Paths",new[]{b});Set(second,"Append",true);
            Set(viewer,"fileBusy",true);
            Call(viewer,"ReceiveLaunch",first);Call(viewer,"ReceiveLaunch",second);
            var retry=(DispatcherTimer)Get(viewer,"launchTimer");
            Wait(()=>retry.IsEnabled,"deferred while busy");
            Check(Files.Length==0,"busy viewer opened a file");
            Set(viewer,"fileBusy",false);
            Wait(()=>Files.Contains(a)&&Files.Contains(b)&&!(bool)Get(viewer,"incomingBusy"),"open then append");
            Check(!retry.IsEnabled,"idle queue timer is still running");
            Set(viewer,"fileBusy",true);
            Call(viewer,"ReceiveLaunch",first);
            Wait(()=>retry.IsEnabled,"pending retry before close");
            Set(viewer,"fileBusy",false);
            viewer.Close();Pump();
            Check((bool)Get(viewer,"launchClosed")&&!retry.IsEnabled,"closed viewer retried a request");
            Console.WriteLine("Launch queue PASS: busy, open then append, idle, close.");return;
        }
        if(mode=="launch-stages") {
            var path=Path.Combine(root,"photos","first.jpg");
            var request=Activator.CreateInstance(app.GetType("BlinkView.LaunchRequest"),true);
            Set(request,"Paths",new[]{path});
            clock.Start();
            Call(viewer,"ReceiveLaunch",request);
            Wait(()=>Current==path,"open request");
            long currentMs=clock.ElapsedMilliseconds;
            Wait(()=>Get(surface,"DrawnPicture")!=null && (string)Get(viewer,"presentedPath")==path,"first JPEG");
            Console.WriteLine("receive_to_current_ms={0} receive_to_draw_ms={1}",currentMs,clock.ElapsedMilliseconds);
            return;
        }
        if(mode=="archive-cost") {
            var archive=app.GetType("BlinkView.ArchiveSource");
            clock.Start();
            var entries=(string[])archive.GetMethod("Read",Members).Invoke(null,new object[]{book,true,
                new HashSet<string>{".jpg"},CancellationToken.None,false});
            Console.WriteLine("catalog_ms="+clock.ElapsedMilliseconds);
            foreach(int i in new[]{0,1,entries.Length-1,entries.Length-2,entries.Length-1,0}) {
                clock.Restart();
                using((IDisposable)archive.GetMethod("Materialize",Members).Invoke(null,new object[]{entries[i]}))
                    Console.WriteLine("extract_{0}_ms={1}",i+1,clock.ElapsedMilliseconds);
            }
            return;
        }
        Set(Get(viewer,"settings"),"RememberFolder",false);
        bool continuous=mode=="cbz-continuous";
        Set(Get(viewer,"settings"),"OpenImageBooksContinuous",continuous);
        bool compareCache=mode=="cbz-return" || mode=="cbz-forward";
        var loader=Get(viewer,"loader");
        if(compareCache) {
            Set(Get(viewer,"settings"),"CacheMiB",Get(viewer,"settings").GetType().GetField("PdfPreloadScreens",Members)!=null?256:64);
            Call(viewer,"UpdateResourceState");
            Call(loader,"Configure",64L<<20,64,7);
        }
        var indices=mode=="cbz-forward"?Enumerable.Range(0,32).ToArray():new[]{0,1,2,2499,2498,0,2499,0};
        bool limited=mode=="cbz-limited"||mode=="pdf-limited";
        if(limited)indices=Enumerable.Range(0,16).Concat(Enumerable.Range(1,8).Select(n=>15-n))
            .Concat(sample==null?new[]{2499,200,2498,201,2497,202,2496,203}:new[]{47,20,46,21,45,22,44,23}).ToArray();
        var prepared=new List<int>();
        bool probeMemory=compareCache && Environment.GetEnvironmentVariable("BLINK_TEST_MEMORY")=="1";
        var pictures=new List<WeakReference>();
        if(probeMemory)AppDomain.MonitoringIsEnabled=true;
        using(var process=Process.GetCurrentProcess()) {
            Action<string> snapshot=label=>{
                process.Refresh();
                Console.WriteLine("memory={0} private={1} managed={2} allocated={3} gen2={4} cache={5} inflight={6} live={7}",
                    label,process.PrivateMemorySize64,GC.GetTotalMemory(false),AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize,
                    GC.CollectionCount(2),Get(loader,"CacheBytes"),Get(loader,"activeEstimate"),pictures.Count(w=>w.IsAlive));
            };
            for(int i=0;i<indices.Length;i++) {
                if(compareCache && i>0)prepared.Add((bool)Call(loader,"PreviewReady",Files[indices[i]],Get(viewer,"previewEdge"))?1:0);
                clock.Restart();
                if(i==0) Call(viewer,"OpenPath",book,null,null,false);
                else if(Math.Abs(indices[i]-indices[i-1])==1) Call(viewer,"Browse",indices[i]-indices[i-1]);
                else if(continuous) Call(viewer,"StripJumpToIndex",indices[i]);
                else Call(viewer,"JumpTo",indices[i],true,false,true,true);
                int expected=indices[i];
                try { Wait(delegate {
                    if((sample==null?Files.Length!=2500:Files.Length<=expected) || Current!=Files[expected] || (string)Get(viewer,"presentedPath")!=Current)return false;
                    if(!continuous)return Get(surface,"Picture")!=null && ReferenceEquals(Get(surface,"Picture"),Get(surface,"DrawnPicture"));
                    var pic=Call(viewer,"StripCurrentPicture");
                    return pic!=null && DrawsBitmap(VisualTreeHelper.GetDrawing((Visual)Get(viewer,"stripSurface")),(ImageSource)Get(pic,"Bitmap"));
                },"draw page "+(expected+1),15000); }
                catch { Console.Error.WriteLine("current={0} presented={1} strip={2} index={3}",Current,
                    Get(viewer,"presentedPath"),Get(viewer,"stripMode"),Get(viewer,"index"));throw; }
                long elapsed=clock.ElapsedMilliseconds;
                if(probeMemory) {
                    var shown=Get(surface,"Picture");
                    pictures.Add(new WeakReference(Get(shown,"Bitmap")));
                    Console.WriteLine("decoded={0}x{1} engine={2} bytes={3}",Get(shown,"PixelWidth"),Get(shown,"PixelHeight"),Get(shown,"Engine"),Get(shown,"Bytes"));
                    snapshot(i.ToString());
                }
                process.Refresh();
                Console.WriteLine("step={0} page={1} draw_ms={2} private_bytes={3} peak_ws={4}",i,expected+1,
                    elapsed,process.PrivateMemorySize64,process.PeakWorkingSet64);
                if(limited) {
                    Check((long)Get(loader,"CacheBudget")<=64L<<20,"per-window pixel budget");
                    var feedback=loader.GetType().GetField("pacing",Members);
                    Console.WriteLine("reader_step={0} activity={1} worker_limit={2} reductions={3} cache_bytes={4}",i,
                        Get(loader,"activity"),feedback!=null?Get(feedback.GetValue(loader),"Limit"):4,
                        feedback!=null?Get(feedback.GetValue(loader),"Reductions"):0,Get(loader,"CacheBytes"));
                }
                if(compareCache) {
                    var records=(System.Collections.IList)Get(Get(loader,"Diagnostics"),"records");
                    Check(records.Count==i+1,"one displayed navigation record per turn");
                    long budget=(long)Get(loader,"CacheBudget");
                    Check(budget==(64L<<20),"matched pixel budget");
                    Console.WriteLine("cache_step={0} hit={1} pixel_bytes={2} budget={3}",i,
                        (bool)Get(records[i],"CacheHit")?1:0,Get(loader,"CacheBytes"),budget);
                }
            }
            clock.Restart();
            while(clock.ElapsedMilliseconds<3000)Pump();
            process.Refresh();
            Console.WriteLine("after_3s_private_bytes={0} peak_ws={1}",process.PrivateMemorySize64,process.PeakWorkingSet64);
            if(compareCache) {
                Console.WriteLine("peak_commit={0}",process.PeakPagedMemorySize64);
                Console.WriteLine("ready_before="+String.Join(",",prepared));
                if(probeMemory) {
                    snapshot("idle");
                    // Diagnostic only, after the entire timed run.
                    GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
                    clock.Restart();while(clock.ElapsedMilliseconds<300)Pump();
                    snapshot("collected");
                }
            }
        }
    }

    static void TestFolderReplacement(string root) {
        phase="superseded folder";
        string folder=Path.Combine(root,"loose");
        string target=Path.Combine(root,"replacement-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(target);
        string pic=Path.Combine(target,"new.png");Paint(pic,Colors.Blue);
        Call(viewer,"OpenPath",folder,true,null,false);
        var old=(CancellationTokenSource)Get(viewer,"scanCancellation");
        var token=old.Token;
        // A single dispatcher turn at a time, so the first scan can start before replacement.
        Wait(()=>Current!=null && Current.StartsWith(folder+Path.DirectorySeparatorChar) && (bool)Get(viewer,"scanning"),"old scan in progress");
        Call(viewer,"OpenPath",target,false,null,false);
        Check(token.IsCancellationRequested,"old token cancelled on replacement");
        Wait(()=>Files.SequenceEqual(new[]{pic}) && Current==pic && !(bool)Get(viewer,"scanning") && !(bool)Get(viewer,"arranging"),"replacement catalog");
        var settle=Stopwatch.StartNew();while(settle.ElapsedMilliseconds<500) Pump();
        Check(Current==pic && Files.SequenceEqual(new[]{pic}) && CurrentHasColor(Colors.Blue),"old scan must not replace the new pixels or list");
        string empty=Path.Combine(root,"empty");Directory.CreateDirectory(empty);
        Call(viewer,"OpenPath",empty,false,null,false);
        Wait(()=>Get(viewer,"scanCancellation")==null,"empty scan complete");
        Check(Current==pic && Files.SequenceEqual(new[]{pic}),"empty directory preserves work");
        string second=Path.Combine(target,"second.png");Paint(second,Colors.Green);
        Call(viewer,"OpenPath",folder,true,null,false);
        var probing=((CancellationTokenSource)Get(viewer,"scanCancellation")).Token;
        Call(viewer,"OpenPath",target,false,second,false);
        Check(probing.IsCancellationRequested,"cancel before the old first image is available");
        Wait(()=>Files.SequenceEqual(new[]{pic,second}) && Current==second && !(bool)Get(viewer,"scanning") &&
            !(bool)Get(viewer,"arranging") && CurrentHasColor(Colors.Green),"preferred image after replacement");
        Console.WriteLine("PASS replacement before/after first image, retained pixels/list, preferred image and empty directory");
    }

    static readonly ManualResetEventSlim releaseDecode=new ManualResetEventSlim(false);
    static readonly ManualResetEventSlim enteredDecode=new ManualResetEventSlim(false);
    static string pausedPicture;
    static MethodInfo readPicture;
    static FieldInfo archiveToken;
    static int starts,cancellations;

    static T PausableDecode<T>(string path,int edge) {
        if(path==pausedPicture) {
            Interlocked.Increment(ref starts);
            enteredDecode.Set();
            if(!releaseDecode.Wait(15000)) throw new TimeoutException("First-image test decoder");
            if(archiveToken!=null && ((CancellationToken)archiveToken.GetValue(null)).IsCancellationRequested) {
                Interlocked.Increment(ref cancellations);
                throw new OperationCanceledException();
            }
        }
        return (T)readPicture.Invoke(null,new object[]{path,edge});
    }

    // Stop immediately before reading the second member, then navigate to it.
    // Count admissions separately from decodes that actually reached Decoder.Read.
    static void CheckReaderHandoff(Assembly app,string root) {
        phase="CBZ handoff";
        var loader=Get(viewer,"loader");
        var decode=loader.GetType().GetField("decode",Members);
        readPicture=app.GetType("BlinkView.Decoder").GetMethod("Read",Members,null,new[]{typeof(string),typeof(int)},null);
        var pause=typeof(DesktopReleaseProbe).GetMethod("PausableDecode",Members).MakeGenericMethod(readPicture.ReturnType);
        archiveToken=app.GetType("BlinkView.ArchiveScope").GetField("Token",Members);
        string book=Path.Combine(root,"pages.cbz");
        pausedPicture=Path.Combine(book,"p0002.jpg");
        decode.SetValue(loader,Delegate.CreateDelegate(decode.FieldType,pause));
        Set(Get(viewer,"settings"),"RememberFolder",false);
        Call(loader,"Configure",64L<<20,64,7);
        try {
            Call(viewer,"OpenPath",book,null,null,false);
            Wait(()=>Files.Length==2500 && Get(surface,"DrawnPicture")!=null && enteredDecode.IsSet,"paused CBZ prefetch");
            Check(Files[1]==pausedPicture,"second member");
            Call(viewer,"Browse",1);
            Check(Current==pausedPicture,"current changed before decoder resumed");
        } finally {releaseDecode.Set();}
        Wait(()=>(string)Get(viewer,"presentedPath")==pausedPicture && Get(surface,"Picture")!=null &&
            ReferenceEquals(Get(surface,"Picture"),Get(surface,"DrawnPicture")),"second page actually drawn");
        Console.WriteLine("handoff starts={0} cancelled={1} completed={2}",starts,cancellations,starts-cancellations);
        Check(starts-cancellations==1,"single completed read");
        if(loader.GetType().GetField("single",Members)!=null)Check(starts==1,"must inherit active read");
    }

    static void TestFolderFirstDraw(Assembly app,string root) {
        phase="final catalog and first drawn image";
        var loader=Get(viewer,"loader");
        var decode=loader.GetType().GetField("decode",Members);
        var original=decode.GetValue(loader);
        readPicture=app.GetType("BlinkView.Decoder").GetMethod("Read",Members,null,new[]{typeof(string),typeof(int)},null);
        var pausable=typeof(DesktopReleaseProbe).GetMethod("PausableDecode",Members).MakeGenericMethod(readPicture.ReturnType);
        decode.SetValue(loader,Delegate.CreateDelegate(decode.FieldType,pausable));
        Set(Get(viewer,"settings"),"RememberFolder",false);
        try {
            foreach(string scenario in new[]{"draw","corrupt","replace","minimize"}) {
                string dir=Directory.CreateDirectory(Path.Combine(root,"first-draw-"+scenario)).FullName;
                string first=Path.Combine(dir,"1.png"),next=Path.Combine(dir,"2.png");
                if(scenario=="corrupt") File.WriteAllText(first,"not a PNG");
                else Paint(first,Colors.Orange);
                Paint(next,Colors.Green);
                pausedPicture=first;enteredDecode.Reset();releaseDecode.Reset();
                Call(viewer,"OpenPath",dir,false,null,false);
                Wait(()=>enteredDecode.IsSet && Files.SequenceEqual(new[]{first,next}) && !(bool)Get(viewer,"scanning") &&
                    (bool)Get(viewer,"arranging") && (int)Get(viewer,"arrangeDone")==2,"background scan and sort during blocked decode");
                var progressive=Files;
                var settle=Stopwatch.StartNew();while(settle.ElapsedMilliseconds<120) Pump();
                Check(ReferenceEquals(progressive,Files) && (bool)Get(viewer,"arranging"),"final list installed before first draw");
                if(scenario=="replace") {
                    string other=Directory.CreateDirectory(Path.Combine(root,"new-folder")).FullName;
                    string replacement=Path.Combine(other,"new.png");Paint(replacement,Colors.Blue);
                    var old=((CancellationTokenSource)Get(viewer,"scanCancellation")).Token;
                    Call(viewer,"OpenPath",other,false,null,false);
                    Check(old.IsCancellationRequested,"obsolete catalog cancelled during wait");
                    releaseDecode.Set();
                    Wait(()=>Current==replacement && Files.SequenceEqual(new[]{replacement}) &&
                        !(bool)Get(viewer,"arranging") && !(bool)Get(viewer,"scanning") && CurrentHasColor(Colors.Blue),"replacement drawn");
                    settle.Restart();while(settle.ElapsedMilliseconds<300) Pump();
                    Check(Current==replacement && Files.SequenceEqual(new[]{replacement}),"obsolete result applied after replacement");
                } else if(scenario=="minimize") {
                    viewer.WindowState=WindowState.Minimized;
                    Wait(()=>!(bool)Get(viewer,"arranging") && !ReferenceEquals(progressive,Files),"minimized window releases final catalog");
                    releaseDecode.Set();viewer.WindowState=WindowState.Normal;
                    Wait(()=>Current==first && CurrentHasColor(Colors.Orange),"restored first picture");
                } else {
                    bool appliedBeforeDraw=false;
                    DispatcherHookEventHandler observe=delegate {
                        if(!ReferenceEquals(progressive,Files) && (Get(surface,"DrawnPicture")==null ||
                            Get(surface,"DrawnPicture")!=Get(surface,"Picture") || (string)Get(viewer,"presentedPath")!=first))
                            appliedBeforeDraw=true;
                    };
                    if(scenario=="draw") viewer.Dispatcher.Hooks.OperationCompleted+=observe;
                    try {
                        releaseDecode.Set();
                        Wait(()=>!(bool)Get(viewer,"arranging") && !ReferenceEquals(progressive,Files),"final list applied");
                    } finally { if(scenario=="draw") viewer.Dispatcher.Hooks.OperationCompleted-=observe; }
                    Check(!appliedBeforeDraw,"final list appeared before WPF drew the first image");
                    Check(Files.SequenceEqual(new[]{first,next}),"final list membership");
                    if(scenario=="draw") Check(CurrentHasColor(Colors.Orange) && Get(surface,"DrawnPicture")==Get(surface,"Picture"),"initial image drawn before final list");
                    else {
                        Check((string)Get(viewer,"pageLoadErrorPath")==first,"real decoder reported damaged first image");
                        SendKey(Key.Right);
                        Wait(()=>Current==next && CurrentHasColor(Colors.Green),"next image after corrupt first file");
                    }
                }
                Console.WriteLine("PASS final folder catalog: "+scenario);
            }
        } finally {releaseDecode.Set();decode.SetValue(loader,original);}
    }

    static void TestSingleImageScope(string fixtures) {
        phase="Single-image scan scope";
        string parent=Directory.CreateDirectory(Path.Combine(fixtures,"image-scope")).FullName;
        string album=Directory.CreateDirectory(Path.Combine(parent,"Album")).FullName;
        string peer=Directory.CreateDirectory(Path.Combine(parent,"Other")).FullName;
        string morning1=Directory.CreateDirectory(Path.Combine(album,"Day1","Morning")).FullName;
        string morning2=Directory.CreateDirectory(Path.Combine(album,"Day2","Morning")).FullName;
        string cover=Path.Combine(album,"1.png"),selected=Path.Combine(album,"2.png");
        string first=Path.Combine(morning1,"keep1.png"),second=Path.Combine(morning2,"keep2.png");
        Paint(cover,Colors.Red); Paint(selected,Colors.Blue); Paint(first,Colors.Green); Paint(second,Colors.Red);
        Paint(Path.Combine(parent,"outside.png"),Colors.Red); Paint(Path.Combine(peer,"outside.png"),Colors.Red);

        var prefs=Get(viewer,"settings");
        Check(!(bool)Get(prefs,"SingleImageIncludeSubfolders"),"single-image default scope");
        Open(selected,2);
        var original=Files;
        SendKey(Key.OemCloseBrackets);
        Check(Current==selected && Object.ReferenceEquals(Files,original),"bracket expanded a single-folder list");
        Set(prefs,"SingleImageIncludeSubfolders",true);
        Set(prefs,"IncludeSubfolders",false);
        Open(selected,4);
        var recursive=Files;
        var notice=Get(viewer,"fileNotice");
        SendKey(Key.OemCloseBrackets);
        Wait(()=>Current==first&&(string)Get(notice,"Text")=="📁 Album › Day1 › Morning","next folder with relative path");
        SendKey(Key.OemCloseBrackets);
        Wait(()=>Current==second&&(string)Get(notice,"Text")=="📁 Album › Day2 › Morning","same-named folder under a different parent");
        SendKey(Key.OemCloseBrackets);
        Wait(()=>Current==cover&&(string)Get(notice,"Text")=="📁 Album","wrap to root");
        SendKey(Key.OemOpenBrackets);
        Wait(()=>Current==second,"wrap to previous folder");
        Check(Object.ReferenceEquals(recursive,Files),"jump changed the list");
        CheckTitle("2.png");

        string deeper=Directory.CreateDirectory(Path.Combine(morning1,"Portraits")).FullName;
        string newest=Path.Combine(deeper,"new.png"); Paint(newest,Colors.Blue);
        Wait(()=>Files.Length==5&&Files.Contains(newest)&&Current==second,"synchronizing a nested directory");
        SendKey(Key.F5);
        Wait(()=>!(bool)Get(Get(viewer,"folderMonitor"),"overflow")&&Get(viewer,"folderSyncCancel")==null,"refreshing recursive scope");
        Check(Files.Length==5&&Current==second,"refresh changed scope or focus");

        var options=Get(viewer,"catalogOptions");
        Set(options,"Filter","keep");
        var apply=(Task<bool>)viewer.GetType().InvokeMember("ApplyCatalog",Members|BindingFlags.InvokeMethod|BindingFlags.OptionalParamBinding,
            null,viewer,new object[]{second,false,false,options,null,CancellationToken.None,null,false,null,false});
        Wait(()=>apply.IsCompleted,"applying filename filter");
        Check(apply.Result&&Files.Length==2,"expected two matching images");
        var filtered=Files;
        SendKey(Key.OemOpenBrackets);
        Wait(()=>Current==first,"jumping within filtered list");
        SendKey(Key.OemOpenBrackets);
        Wait(()=>Current==second&&(string)Get(notice,"Text")=="📁 Album › Day2 › Morning","wrapping within filtered list");
        Check(Object.ReferenceEquals(filtered,Files),"jump reloaded the filtered list");

        Set(prefs,"SingleImageIncludeSubfolders",false);
        Open(selected,2);
        Console.WriteLine("PASS - direct image recursion, shallow and filtered scope, relative folder prompts, watcher and F5.");
    }

    static void WriteScopeArchive(string stage,string archive,string image,params string[] entries) {
        using(var zip=new ZipArchive(File.Create(stage),ZipArchiveMode.Create)) {
            foreach(string entry in entries)
                using(var output=zip.CreateEntry(entry).Open())
                using(var input=File.OpenRead(image))input.CopyTo(output);
        }
        if(File.Exists(archive))File.Replace(stage,archive,null);
        else File.Move(stage,archive);
    }

    static string[] CheckOtherFilesDialog(string source,params string[] expected) {
        viewer.Activate();((FrameworkElement)surface).Focus();
        Wait(()=>Keyboard.Modifiers==ModifierKeys.None,"unmodified V");
        Exception failure=null;string[] displayed=null;
        viewer.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{
            var dialog=viewer.OwnedWindows.Cast<Window>().SingleOrDefault(w=>w.IsVisible);
            try {
                Check(dialog!=null&&dialog.Title.EndsWith(" — "+source),"V opened the wrong source");
                var list=LogicalControls<ListBox>(dialog).Single();
                Wait(()=>list.ItemsSource!=null&&list.Items.Count==expected.Length,"V source enumeration");
                var names=list.Items.Cast<object>().Select(e=>(string)Get(e,"DisplayName")).ToArray();
                Check(names.Length==expected.Length&&new HashSet<string>(names).SetEquals(expected),
                    "V membership: "+String.Join(", ",names));
                var filter=LogicalControls<TextBox>(dialog).Single();
                filter.Text="notes txt";
                int notes=expected.Count(p=>p.EndsWith("notes.txt"));
                Check(list.Items.Count==notes&&(notes==0||((string)Get(list.Items[0],"Name")).EndsWith("notes.txt")),"V filename filter");
                foreach(var row in list.Items.Cast<object>()) {
                    string archive=(string)Get(row,"ArchivePath"),name=(string)Get(row,"Name"),full=(string)Get(row,"FullPath");
                    if(archive==null)Check(File.Exists(full),"disk action points at a missing file");
                    else Check(File.Exists(archive)&&full==Path.Combine(archive,name.Replace('/','\\')),"archive action lost its original entry");
                }
                displayed=names;
            } catch(Exception ex){failure=ex;}
            finally {if(dialog!=null)dialog.Close();}
        }));
        SendKey(Key.V);
        if(failure!=null)throw failure;
        Check(displayed!=null,"V keyboard did not open "+source+" for "+Current+" (focus "+Keyboard.FocusedElement+")");
        return displayed;
    }

    static void TestOtherFiles(string fixtures) {
        phase="V source and catalog membership";
        string album=Directory.CreateDirectory(Path.Combine(fixtures,"album")).FullName;
        string day=Directory.CreateDirectory(Path.Combine(album,"day")).FullName;
        string cover=Path.Combine(album,"cover.png"),loose=Path.Combine(day,"loose.png");
        Paint(cover,Colors.Red);Paint(loose,Colors.Blue);
        File.WriteAllText(Path.Combine(album,"map.jpg"),"excluded by scan format");
        File.WriteAllText(Path.Combine(day,"notes.txt"),"notes");
        string book=Path.Combine(album,"book.cbz");
        WriteScopeArchive(Path.Combine(fixtures,"staged.tmp"),book,cover,"chapter/page.png","extra.jpg","chapter/notes.txt");
        var prefs=Get(viewer,"settings");Set(prefs,"ScanFormats",".png");Set(prefs,"RememberFolder",false);
        Set(prefs,"IncludeSubfolders",true);
        Call(viewer,"OpenPath",album,true,null,false);
        string page=Path.Combine(book,"chapter","page.png");
        Wait(()=>Files.Contains(page)&&!(bool)Get(viewer,"scanning")&&!(bool)Get(viewer,"arranging"),"recursive catalog");
        Call(viewer,"JumpTo",Array.IndexOf(Files,page),true,false,true,true);
        Wait(()=>Current==page,"reading a CBZ member through its folder");
        CheckOtherFilesDialog("album","map.jpg",@"day\notes.txt","book.cbz");
        var criteria=Activator.CreateInstance(Get(viewer,"catalogOptions").GetType());
        Set(criteria,"Filter","cover");Call(viewer,"ApplyFilterFromUi",criteria);
        Wait(()=>Files.Length==1&&Current==cover,"filtering the viewing list");
        CheckOtherFilesDialog("album","map.jpg",@"day\notes.txt","book.cbz");
        Call(viewer,"OpenPath",cover,false,null,false);
        Wait(()=>Files.Length==1&&!(bool)Get(viewer,"scanning")&&!(bool)Get(viewer,"arranging")&&
            (string)Get(Get(viewer,"openingSource"),"SinglePath")==cover,"opening one image without recursion");
        CheckOtherFilesDialog("album","map.jpg",@"day\notes.txt",@"day\loose.png","book.cbz");
        Call(viewer,"OpenPath",book,null,null,false);
        Wait(()=>Current==page&&!((bool)Get(viewer,"incomingBusy")),"opening the book directly");
        CheckOtherFilesDialog("book.cbz","extra.jpg","chapter/notes.txt");
        Action<string[],bool> receive=(paths,append)=>{
            Call(viewer,"StartIncoming",paths,append,null,false,false,false);
            Wait(()=>!(bool)Get(viewer,"incomingBusy"),"receiving explicit sources");
        };
        Action<string> focus=target=>{
            Check(Files.Contains(target),"missing viewing target "+target);
            Call(viewer,"JumpTo",Array.IndexOf(Files,target),true,false,true,true);
            Wait(()=>Current==target&&(string)Call(viewer,"FocusedPicture")==target,"focusing "+target);
        };
        receive(new[]{album,book,day},false);
        var mixed=new[]{"album › map.jpg",@"album › day\notes.txt","book.cbz › extra.jpg","book.cbz › chapter/notes.txt"};
        focus(cover);
        var reference=CheckOtherFilesDialog("album 等 3 項",mixed);
        focus(page);
        Check(reference.SequenceEqual(CheckOtherFilesDialog("album 等 3 項",mixed)),"focus changed ordered V results");
        focus(loose);
        Check(reference.SequenceEqual(CheckOtherFilesDialog("album 等 3 項",mixed)),"overlapping folder changed V results");

        string extras=Directory.CreateDirectory(Path.Combine(fixtures,"extras")).FullName;
        File.WriteAllText(Path.Combine(extras,"notes.txt"),"extras");
        File.WriteAllText(Path.Combine(extras,"map.jpg"),"filtered image");
        receive(new[]{extras},true);
        var appended=mixed.Concat(new[]{"extras › notes.txt","extras › map.jpg"}).ToArray();
        CheckTitle("album 等 3 項");
        CheckOtherFilesDialog("album 等 4 項",appended);
        receive(new[]{extras,book},true);
        CheckOtherFilesDialog("album 等 4 項",appended);
        string third=Path.Combine(fixtures,"third.cbz");
        WriteScopeArchive(Path.Combine(fixtures,"stage3.tmp"),third,cover,"three.png","chapter/notes.txt");
        receive(new[]{third},true);
        focus(Path.Combine(third,"three.png"));
        var all=appended.Concat(new[]{"third.cbz › chapter/notes.txt"}).ToArray();
        var fromThird=CheckOtherFilesDialog("album 等 5 項",all);
        focus(cover);
        Check(fromThird.SequenceEqual(CheckOtherFilesDialog("album 等 5 項",all)),"appended book changed ordered V results");
        CheckTitle("album 等 3 項");
        var showCover=Activator.CreateInstance(Get(viewer,"catalogOptions").GetType());
        Set(showCover,"Filter","cover");Call(viewer,"ApplyFilterFromUi",showCover);
        Wait(()=>Files.Length==1&&Current==cover,"mixed source filtered catalog");
        CheckOtherFilesDialog("album 等 5 項",all);

        receive(new[]{cover,loose},false);
        CheckOtherFilesDialog("cover.png 等 2 項");
        Console.WriteLine("PASS - folder/CBZ union from three focus positions, overlapping roots, duplicate attachments, zero-image append, appended CBZ, temporary filter and explicit loose files.");
        TestRefreshSources(fixtures,receive,focus);

        string large=Directory.CreateDirectory(Path.Combine(fixtures,"many")).FullName;
        var extra=Enumerable.Range(0,2005).Select(i=>"extra"+i+".txt").ToArray();
        File.Copy(cover,Path.Combine(large,"image.png"));
        foreach(string item in extra)File.WriteAllText(Path.Combine(large,item),"");
        Call(viewer,"OpenPath",large,false,null,false);
        Wait(()=>Current==Path.Combine(large,"image.png")&&!(bool)Get(viewer,"scanning"),"large folder");
        CheckOtherFilesDialog("many",extra);
        string only=Directory.CreateDirectory(Path.Combine(fixtures,"only-images")).FullName;
        File.Copy(cover,Path.Combine(only,"image.png"));
        Call(viewer,"OpenPath",only,false,null,false);
        Wait(()=>Current==Path.Combine(only,"image.png")&&!(bool)Get(viewer,"scanning"),"empty complement");
        CheckOtherFilesDialog("only-images");
        Console.WriteLine("PASS - V source, CBZ inside folder, excluded image formats, hidden catalog members, single-image scope and filename filtering.");
    }

    static void TestRefreshSources(string fixtures,Action<string[],bool> receive,Action<string> focus) {
        phase="F5 per-source scan scope and reading position";
        var prefs=Get(viewer,"settings");
        string album=Directory.CreateDirectory(Path.Combine(fixtures,"photos")).FullName;
        string nested=Directory.CreateDirectory(Path.Combine(album,"nested")).FullName;
        string extras=Directory.CreateDirectory(Path.Combine(fixtures,"added")).FullName;
        string original=Path.Combine(album,"reading.jpg"),added=Path.Combine(extras,"new.jpg");
        string book=Path.Combine(fixtures,"reader.cbz"),stage=Path.Combine(fixtures,"refresh-stage.tmp");
        Paint(original,Colors.Green,1200,2400);
        File.WriteAllText(Path.Combine(extras,"說明.txt"),"說明");
        WriteScopeArchive(stage,book,original,"chapter/one.jpg");
        Set(prefs,"ScanFormats",".jpg");Set(prefs,"IncludeSubfolders",true);
        receive(new[]{album,book},false);
        Set(prefs,"IncludeSubfolders",false);
        receive(new[]{extras},true);
        focus(original);
        Wait(()=>!(bool)Get(viewer,"awaitingPicture"),"decoded reading page");
        Set(surface,"FitMode",false);Set(surface,"Zoom",2.0);Set(surface,"Pan",new Vector(-43,-97));
        Call(surface,"Refresh",false);
        var pan=(Vector)Get(surface,"Pan");double zoom=(double)Get(surface,"Zoom");
        File.Copy(original,added);Paint(Path.Combine(extras,"new.png"),Colors.Red);
        File.Copy(original,Path.Combine(nested,"later.jpg"));
        WriteScopeArchive(stage,book,original,"chapter/one.jpg","chapter/two.jpg");
        Set(prefs,"ScanFormats",".png");
        Action refresh=()=>{
            viewer.Activate();((FrameworkElement)surface).Focus();SendKey(Key.F5);
            Wait(()=>!(bool)Get(viewer,"incomingBusy")&&!(bool)Get(viewer,"awaitingPicture"),"F5 finished");
        };
        refresh();
        var expected=new[]{original,Path.Combine(nested,"later.jpg"),added,Path.Combine(book,"chapter","one.jpg"),Path.Combine(book,"chapter","two.jpg")};
        Check(new HashSet<string>(Files,StringComparer.OrdinalIgnoreCase).SetEquals(expected)&&Files.Length==expected.Length,"F5 catalog "+String.Join(", ",Files));
        Check(Current==original&&zoom==(double)Get(surface,"Zoom")&&pan==(Vector)Get(surface,"Pan"),"F5 changed single-image position");
        CheckOtherFilesDialog("photos 等 3 項","added › new.png","added › 說明.txt");
        // A subsequent source gets its own format. Rebuilding an enlarged continuous view keeps the same top pixel.
        string fourth=Directory.CreateDirectory(Path.Combine(fixtures,"fourth")).FullName;
        File.Copy(Path.Combine(extras,"new.png"),Path.Combine(fourth,"start.png"));receive(new[]{fourth},true);
        focus(original);Call(viewer,"StartStrip",true);
        Wait(()=>Call(viewer,"CaptureStripReadingPosition")!=null,"strip page geometry");
        var plan=Get(viewer,"stripPlan");int at=Array.IndexOf(Files,original);
        double y=(double)Call(plan,"TopOf",at)+0.30*(double)Call(plan,"HeightOf",at);
        Set(viewer,"stripScrollY",y);Set(viewer,"stripTargetScrollY",y);Call(viewer,"SyncStripCurrentIndex",true);
        var before=Call(viewer,"CaptureStripReadingPosition");
        Check((string)Get(before,"Page")==original&&(double)Get(before,"Y")>0.25,"test anchor inside original");
        string sub=Directory.CreateDirectory(Path.Combine(extras,"child")).FullName;
        File.Copy(original,Path.Combine(sub,"outside.jpg"));
        string newPng=Path.Combine(fourth,"later.png");Paint(newPng,Colors.Blue);File.Copy(original,Path.Combine(fourth,"outside.jpg"));
        Set(prefs,"ScanFormats",".jpg");Set(prefs,"IncludeSubfolders",true);
        refresh();var after=Call(viewer,"CaptureStripReadingPosition");
        Check(Files.Contains(newPng)&&!Files.Contains(Path.Combine(fourth,"outside.jpg"))&&!Files.Contains(Path.Combine(sub,"outside.jpg")),"source-specific shallow and format rules");
        Check(after!=null&&(string)Get(after,"Page")==original&&Math.Abs((double)Get(after,"Y")-(double)Get(before,"Y"))<0.001&&
            Math.Abs((double)Get(after,"Width")-(double)Get(before,"Width"))<0.1&&Math.Abs((double)Get(after,"X")-(double)Get(before,"X"))<0.001,"F5 shifted continuous reading anchor");
        // Use the same file records and catalog callback as the B window. The active page survives.
        var journal=Get(viewer,"journal");
        var assembly=viewer.GetType().Assembly;
        var move=Enum.Parse(assembly.GetType("BlinkView.FileAction"),"Move");
        var target=Directory.CreateDirectory(Path.Combine(fixtures,"moved")).FullName;
        var records=(System.Collections.IList)Activator.CreateInstance(
            typeof(List<>).MakeGenericType(assembly.GetType("BlinkView.FileRecord")));
        var snapshots=Call(viewer,"CaptureFileViews");
        foreach(string file in new[]{added,newPng}) {
            var record=Call(journal,"Execute",move,file,target,Get(viewer,"catalogFiles"),-1,false);
            Set(record,"Views",snapshots);records.Add(record);
        }
        Call(journal,"AddBatch",Call(records,"ToArray"));
        var update=(Task)Call(viewer,"ApplyFileChanges",records);
        Wait(()=>update.IsCompleted,"catalog update");update.GetAwaiter().GetResult();
        Action verifyPosition=()=>{
            var point=Call(viewer,"CaptureStripReadingPosition");
            Check(point!=null&&(string)Get(point,"Page")==original&&
                Math.Abs((double)Get(point,"Y")-(double)Get(before,"Y"))<0.001&&
                Math.Abs((double)Get(point,"Width")-(double)Get(before,"Width"))<0.1,"surviving strip catalog/anchor");
            Wait(()=>((HashSet<string>)Get(viewer,"stripDrawnPaths")).Contains(original),"strip redraw after mutation");
        };
        Check(!Files.Contains(added)&&!Files.Contains(newPng),"moved items remained");verifyPosition();
        Call(viewer,"HistoryAction",false);
        Wait(()=>!(bool)Get(viewer,"fileBusy")&&Files.Contains(added)&&Files.Contains(newPng),"undo batch");
        verifyPosition();
        Call(viewer,"ExitStripMode",false,false,false);Set(prefs,"ScanFormats",".png");
        string cases=Path.Combine(fixtures,"append.cbz");
        WriteComic(cases,new[]{"a.png","A.png"},File.ReadAllBytes(newPng),File.ReadAllBytes(newPng));
        int priorCount=Files.Length;
        receive(new[]{cases},true);
        Check(Files.Length==priorCount+2&&Files.Contains(Path.Combine(cases,"a.png"))&&Files.Contains(Path.Combine(cases,"A.png")),"append both cases");
        receive(new[]{cases},true);refresh();
        Check(Files.Length==priorCount+2&&Files.Contains(Path.Combine(cases,"a.png"))&&Files.Contains(Path.Combine(cases,"A.png")),"append twice/F5");
        Console.WriteLine("PASS - strip move/undo preserved reading anchor and repaint. Append/F5 retained both case-only CBZ entries.");
        Console.WriteLine("PASS - one F5 rescanned folder, changed CBZ and initially empty attachment; exact JPG catalog and V complement, independent recursive/format rules, single zoom/pan and continuous page-relative anchor.");
    }

    static void TestArchiveScanScope(string fixtures) {
        phase="Archive scan scope";
        string album=Directory.CreateDirectory(Path.Combine(fixtures,"archive-scope")).FullName;
        string nested=Directory.CreateDirectory(Path.Combine(album,"day")).FullName;
        string cover=Path.Combine(album,"cover.png"),photo=Path.Combine(nested,"photo.png");
        string albumZip=Path.Combine(album,"album.zip"),book=Path.Combine(nested,"book.cbz");
        string staged=Path.Combine(fixtures,"staged-archive.tmp");
        Paint(cover,Colors.Blue);Paint(photo,Colors.Green);
        WriteScopeArchive(staged,albumZip,cover,"root.png","more/inner.png");
        WriteScopeArchive(staged,book,photo,"chapter/page.png");
        var prefs=Get(viewer,"settings");
        foreach(bool folder in new[]{false,true})foreach(bool recursive in new[]{false,true}) {
            Set(prefs,"SingleImageIncludeSubfolders",folder?!recursive:recursive);
            Set(prefs,"IncludeSubfolders",folder?recursive:!recursive);
            var before=Files;
            Call(viewer,"OpenPath",folder?album:cover,null,null,false);
            var expected=new HashSet<string>(StringComparer.OrdinalIgnoreCase){cover};
            if(recursive)expected.UnionWith(new[]{photo,Path.Combine(albumZip,"root.png"),
                Path.Combine(albumZip,"more","inner.png"),Path.Combine(book,"chapter","page.png")});
            Func<bool> matches=()=>Files.Length==expected.Count&&expected.SetEquals(Files);
            Wait(()=>!ReferenceEquals(Files,before)&&!(bool)Get(viewer,"scanning")&&!(bool)Get(viewer,"arranging")&&matches(),"initial scope");
            if(!folder)Check(Current==cover,"selected disk image lost focus");

            // Change defaults after opening. F5 and the watcher must still use the open work's scope.
            Set(prefs,"SingleImageIncludeSubfolders",!recursive);Set(prefs,"IncludeSubfolders",!recursive);
            SendKey(Key.F5);
            Wait(()=>!(bool)Get(Get(viewer,"folderMonitor"),"overflow")&&Get(viewer,"folderSyncCancel")==null&&matches(),"F5 scope");
            string added=Path.Combine(album,"later.cbz"),marker=Path.Combine(album,"sync.png");
            WriteScopeArchive(staged,added,cover,"one.png");Paint(marker,Colors.Blue);expected.Add(marker);
            if(recursive)expected.Add(Path.Combine(added,"one.png"));
            Wait(matches,"watching new image and CBZ");
            WriteScopeArchive(staged,added,cover,"new/two.png");File.Delete(marker);expected.Remove(marker);
            if(recursive) {
                expected.Remove(Path.Combine(added,"one.png"));
                expected.Add(Path.Combine(added,"new","two.png"));
            }
            Wait(matches,"watching changed CBZ membership");
            File.Delete(added);
            expected.Remove(Path.Combine(added,"new","two.png"));
            Wait(matches,"watching removed CBZ");
        }
        Console.WriteLine("PASS - image and folder archive scope, nested members, F5 and archive create/replace/remove synchronization.");
    }

    static IEnumerable<T> LogicalControls<T>(DependencyObject root) where T:DependencyObject {
        foreach(var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>()) {
            var match=child as T;
            if(match!=null)yield return match;
            foreach(var nested in LogicalControls<T>(child))yield return nested;
        }
    }

    static void TestGridFileTargets(Assembly app,string fixtures) {
        phase="Grid context menu and file targets";
        string folder=Directory.CreateDirectory(Path.Combine(fixtures,"grid-files")).FullName;
        string copies=Directory.CreateDirectory(Path.Combine(fixtures,"grid-copy")).FullName;
        string moves=Directory.CreateDirectory(Path.Combine(fixtures,"grid-move")).FullName;
        string a=Path.Combine(folder,"A.png"),b=Path.Combine(folder,"B.png"),c=Path.Combine(folder,"C.png");
        Paint(a,Colors.Red);Paint(b,Colors.Blue);Paint(c,Colors.Green);
        Open(a,3);
        var settings=Get(viewer,"settings");
        Set(settings,"MoveFolder",moves);Set(settings,"CopyFolder",copies);
        Call(viewer,"SetGridSide",2,0,null,null);
        Wait(()=>Enumerable.Range(0,3).All(i=>Call(viewer,"DisplayedGridPath",i,true)!=null),"three drawn grid cells");
        Call(viewer,"TogglePickTarget",a);Call(viewer,"TogglePickTarget",c);
        Call(viewer,"SetGridFocus",0,false,false);
        var cells=(Grid[])Get(viewer,"cellHosts");
        Action<int> rightClick=slot=>cells[slot].RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,
            Environment.TickCount,MouseButton.Right){RoutedEvent=UIElement.PreviewMouseRightButtonUpEvent});
        rightClick(3);
        Check(viewer.ContextMenu==null&&(string)Call(viewer,"FocusedPicture")==a,"empty slot changed focus");
        Set(viewer,"suppressNextRightMenu",true);
        rightClick(1);
        Check(viewer.ContextMenu==null&&(string)Call(viewer,"FocusedPicture")==a,"right-wheel release changed focus");
        var translate=app.GetType("BlinkView.I18n").GetMethod("T",Members);
        Func<string,string> tr=key=>(string)translate.Invoke(null,new object[]{key});
        Action focusB=()=>{
            int slot=(int)Call(viewer,"PageSlot",Array.IndexOf(Files,b));
            Wait(()=>Equals(Call(viewer,"DisplayedGridPath",slot,true),b),"drawing B after navigation");
            rightClick(slot);
            var menu=viewer.ContextMenu;
            Check(menu!=null&&menu.IsOpen&&Equals(Call(viewer,"FocusedPicture"),b),"right-click did not focus B");
            var entries=menu.Items.OfType<MenuItem>().SelectMany(item=>new[]{item}.Concat(item.Items.OfType<MenuItem>())).ToArray();
            foreach(var pair in new[]{new[]{"複製這張","S"},new[]{"移動這張","F"},new[]{"將這張移到資源回收桶","D / Delete"},
                new[]{"勾選這張","Space"},new[]{"加選到這張","Shift+Space"},new[]{"複製圖片到剪貼簿","Ctrl+C"},
                new[]{"複製完整路徑","Ctrl+Shift+C"},new[]{"在檔案總管定位這張","Ctrl+Enter"}})
                Check(entries.Any(item=>Equals(item.Header,tr(pair[0]))&&item.InputGestureText==tr(pair[1])),pair[1]+" shortcut");
            menu.IsOpen=false;Pump();
            Check(Equals(Call(viewer,"FocusedPicture"),b)&&Picks.SetEquals(new[]{a,c}),"closing menu lost focus or picks");
        };
        focusB();
        SendKey(Key.M);
        Check(viewer.ContextMenu==null,"M opened grid menu");
        foreach(Key key in new[]{Key.O,Key.Apps}) {
            SendKey(key);
            var menu=viewer.ContextMenu;
            Check(menu!=null&&menu.IsOpen&&menu.PlacementTarget==cells[1],key+" opened menu on focused B");
            menu.IsOpen=false;Pump();
            Check(Equals(Call(viewer,"FocusedPicture"),b)&&Picks.SetEquals(new[]{a,c}),key+" changed focus or picks");
        }
        SendKey(Key.S);
        Wait(()=>!(bool)Get(viewer,"fileBusy")&&File.Exists(Path.Combine(copies,"B.png")),"copy B");
        Check(Directory.GetFiles(copies).Length==1&&Picks.SetEquals(new[]{a,c}),"S copied picks");
        foreach(Key key in new[]{Key.F,Key.D,Key.Delete}) {
            focusB();
            var shown=Call(viewer,"DisplayedStamp",b);
            var physical=DestinationStamp(b);
            if(shown!=null&&physical!=null&&!Equals(Get(shown,"change"),Get(physical,"change")))
                Check(Call(Get(viewer,"journal"),"RestoredImage",b,shown)!=null,"changed grid target without restore proof");
            SendKey(key);
            Wait(()=>!(bool)Get(viewer,"fileBusy")&&!Files.Contains(b)&&!File.Exists(b),"file operation "+key);
            Check(File.Exists(a)&&File.Exists(c)&&Picks.SetEquals(new[]{a,c}),key+" affected a checked image");
            if(key==Key.F)Check(File.Exists(Path.Combine(moves,"B.png")),"F did not move B to the configured folder");
            Call(viewer,"HistoryAction",false);
            Wait(()=>!(bool)Get(viewer,"fileBusy")&&Files.Contains(b)&&File.Exists(b),"restore B");
        }
        SendKey(Key.B);
        Wait(()=>Get(viewer,"pickedReviewWindow")!=null,"opening picks window");
        var review=(Window)Get(viewer,"pickedReviewWindow");
        var move=LogicalControls<Button>(review).Single(x=>Equals(x.Content,tr("移動圖片…")+" (2)"));
        bool verified=false;
        var movePrompt=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(10)};
        movePrompt.Tick+=delegate {
            var dialog=viewer.OwnedWindows.Cast<Window>().FirstOrDefault(w=>w!=review&&w.IsVisible);
            if(dialog==null)return;
            movePrompt.Stop();
            var list=LogicalControls<ListBox>(dialog).Single();
            verified=new HashSet<string>(list.Items.Cast<string>()).SetEquals(new[]{a,c});
            dialog.DialogResult=verified;
        };
        movePrompt.Start();
        move.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Wait(()=>verified&&!(bool)Get(viewer,"fileBusy")&&File.Exists(Path.Combine(moves,"A.png"))
            &&File.Exists(Path.Combine(moves,"C.png")),"batch buttons act on A and C");
        Check(File.Exists(b),"picks window also moved the focused picture");
        Console.WriteLine("PASS - right-click B retains focus and picks A/C, S/F/D/Delete affect only B, picks window moves only A/C.");
    }

    static void TestBatchRecycleChange(Assembly app,string fixtures) {
        phase="Confirmed batch delete";
        string folder=Directory.CreateDirectory(Path.Combine(fixtures,"changed-recycle")).FullName;
        string kept=Path.Combine(folder,"keep.png"),normal=Path.Combine(folder,"recycle.png"),permanent=Path.Combine(folder,"permanent.png");
        Paint(kept,Colors.Blue);Paint(normal,Colors.Red);Paint(permanent,Colors.Green);
        byte[] original=File.ReadAllBytes(kept),restore=File.ReadAllBytes(normal);
        Open(kept,3);
        var targets=new[]{kept,normal,permanent};
        foreach(string path in targets) {
            if(Current!=path)Call(viewer,"JumpTo",Array.IndexOf(Files,path),true,false,true,true);
            Wait(()=>Current==path&&Call(viewer,"DisplayedStamp",path)!=null,"display fixture before picking");
            Call(viewer,"TogglePickTarget",path);
            Check(Picks.Contains(path),"pick displayed fixture before batch confirmation");
        }
        Check(Picks.SetEquals(targets),"only the three confirmed fixtures are picked");
        bool confirmed=false;
        Func<string,bool> canRecycle=path=>path!=permanent&&(path!=kept||!confirmed);
        var confirmationTimer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(10)};
        confirmationTimer.Tick+=delegate {
            var dialog=viewer.OwnedWindows.Cast<Window>().FirstOrDefault(w=>w.IsVisible);
            if(dialog==null)return;
            confirmationTimer.Stop();
            var rows=LogicalControls<ListBox>(dialog).Single().Items.Cast<string>().ToArray();
            confirmed=rows.Contains(kept)&&rows.Contains(normal)&&rows.Any(row=>row!=permanent&&row.EndsWith(permanent));
            dialog.DialogResult=confirmed;
        };
        confirmationTimer.Start();
        Call(viewer,"OrganizeSelected",Enum.Parse(app.GetType("BlinkView.FileAction"),"Delete"),targets,canRecycle);
        Wait(()=>confirmed,"confirmation distinguishes the three fixtures");
        string skipped=String.Format((string)app.GetType("BlinkView.I18n").GetMethod("T",Members).Invoke(null,
            new object[]{"（其中 {0} 張無法回收，已保留原檔）"}),1);
        Wait(()=>!(bool)Get(viewer,"fileBusy")&&((string)Get(Get(viewer,"fileNotice"),"Text")).Contains(skipped),"report one skipped file");
        Check(File.ReadAllBytes(kept).SequenceEqual(original)&&!File.Exists(normal)&&!File.Exists(permanent)&&Picks.SetEquals(new[]{kept}),
            "retained original, successful removals and picks");
        Call(viewer,"HistoryAction",false);
        Wait(()=>!(bool)Get(viewer,"fileBusy")&&File.Exists(normal),"undo the recycled fixture");
        Check(File.ReadAllBytes(normal).SequenceEqual(restore)&&File.ReadAllBytes(kept).SequenceEqual(original)&&!File.Exists(permanent)&&
            Picks.SetEquals(new[]{kept,normal}),"undo only restores the recycled item and its pick");
        Console.WriteLine("PASS - confirmed recycle lost availability: original and pick retained, remaining batch continued, undo restored only the recycled item.");
    }

    static void TestPreferenceUpgrade(string mode) {
        var settings=Get(viewer,"settings");
        string root=AppDomain.CurrentDomain.BaseDirectory;
        string ini=Path.Combine(root,"BlinkView.ini"),plugins=Path.Combine(root,"BlinkView.plugins.ini");
        bool seed=mode=="upgrade-seed",retry=mode=="upgrade-retry";
        Check(File.ReadAllLines(ini).Contains("FuturePreference=keep"),"unrelated preference lost");
        Check((int)Get(settings,"ResourceMode")== (seed?0:2) && (int)Get(settings,"CacheMiB")== (seed?4096:0)
            && (int)Get(settings,"GridDrawing")== (seed?0:1) && (bool)Get(settings,"KeepGridTextures")== (seed||mode=="upgrade-read"),
            "unexpected resource settings at startup");
        if(retry) {
            var edit=Call(settings,"Clone");
            Set(edit,"ResourceMode",1);
            var diff=new[]{new KeyValuePair<string,bool>("test-plugin",false)};
            var before=File.ReadAllBytes(ini);
            using(File.OpenRead(plugins))Check(!(bool)Call(edit,"TrySavePreferences",(object)diff),"plug-in write failure ignored");
            Check(File.ReadAllBytes(ini).SequenceEqual(before)&&File.ReadAllText(plugins)=="# fixture","partial preferences saved");
            Console.WriteLine("PASS - plug-in write failure restored original settings bytes.");
        }
        Exception failure=null;
        viewer.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{
            var window=viewer.OwnedWindows.Cast<Window>().Single(w=>w.IsVisible);
            try {
                var layout=(Grid)window.Content;
                var body=layout.Children.OfType<Grid>().Single();
                var page=(StackPanel)body.Children.OfType<ScrollViewer>().Single(c=>c.Visibility==Visibility.Visible).Content;
                var choices=page.Children.OfType<ComboBox>().ToArray();
                var history=page.Children.OfType<CheckBox>().Last();
                var save=layout.Children.OfType<WrapPanel>().Single().Children.OfType<Button>().Single(b=>b.IsDefault);
                if(seed) {
                    choices[0].SelectedIndex=2;choices[1].SelectedIndex=0;choices[2].SelectedIndex=1;
                    history.IsChecked=false;
                } else {
                    Check(choices[0].SelectedIndex==2&&choices[1].SelectedIndex==0&&choices[2].SelectedIndex==1&&
                        history.Visibility==Visibility.Visible&&history.IsChecked==(mode=="upgrade-read"),"preferences not reflected in UI");
                    if(!retry)return;
                    history.IsChecked=true;
                    var before=File.ReadAllBytes(ini);
                    using(File.OpenRead(ini))save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    window.UpdateLayout();
                    var error=layout.Children.OfType<TextBlock>().Single(t=>t.Name=="PreferenceSaveError");
                    Check(window.IsVisible&&error.IsVisible&&error.Text.Length>0&&error.ActualHeight>0&&history.IsChecked==true&&
                        !(bool)Get(settings,"KeepGridTextures")&&File.ReadAllBytes(ini).SequenceEqual(before),"save failure did not preserve dialog and settings");
                }
                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(!window.IsVisible&&(int)Get(settings,"ResourceMode")==2&&(bool)Get(settings,"KeepGridTextures")==retry,"save did not apply");
            } catch(Exception ex){failure=ex;}
            finally {if(window.IsVisible)window.Close();}
        }));
        Call(viewer,"Preferences",3);
        if(failure!=null)throw failure;
        Console.WriteLine("PASS - "+mode+" performance, automatic ceiling, GPU, texture retention.");
        if(!retry)return;
        viewer.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{
            var window=viewer.OwnedWindows.Cast<Window>().Single(w=>w.IsVisible);
            try {
                var body=((Grid)window.Content).Children.OfType<Grid>().Single();
                var page=(StackPanel)body.Children.OfType<ScrollViewer>().Single(c=>c.Visibility==Visibility.Visible).Content;
                var links=page.Children.OfType<WrapPanel>().SelectMany(p=>p.Children.OfType<Button>()).ToArray();
                const string url="https://www.voidtools.com/";
                Check((string)links.Single(b=>b.Name=="EverythingWebsite").ToolTip==url,"official Everything URL");
                var recommend=links.Single(b=>b.Name=="EverythingRecommendation");
                recommend.BringIntoView();window.UpdateLayout();
                viewer.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{
                    var note=window.OwnedWindows.Cast<Window>().Single(w=>w.IsVisible);
                    try {
                        var text=(StackPanel)((ScrollViewer)note.Content).Content;
                        Check(text.Children.OfType<TextBlock>().Count()==4&&text.Children.OfType<TextBlock>().Last().Text.Contains("TaiOne"),"author's note");
                        var buttons=text.Children.OfType<WrapPanel>().Single().Children.OfType<Button>();
                        Check(buttons.Any(b=>b.IsCancel)&&buttons.Any(b=>(string)b.ToolTip==url),"recommendation actions");
                    } catch(Exception ex){failure=ex;}
                    finally {note.Close();}
                }));
                recommend.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(window.IsVisible,"recommendation closed preferences");
            } catch(Exception ex){failure=ex;}
            finally {window.Close();}
        }));
        Call(viewer,"Preferences",8);
        if(failure!=null)throw failure;
        Console.WriteLine("PASS - Everything: official URL, author, modal close and return.");
    }
    static void TestResourcePanel() {
        Exception failure=null;
        viewer.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{
            var window=viewer.OwnedWindows.Cast<Window>().FirstOrDefault(w=>w.IsVisible);
            try {
                Check(window!=null,"missing resource panel");
                var body=((Grid)window.Content).Children.OfType<Grid>().Single();
                var page=(StackPanel)body.Children.OfType<ScrollViewer>().Single(c=>c.Visibility==Visibility.Visible).Content;
                var choices=page.Children.OfType<ComboBox>().ToArray();
                Check(choices.Length==3&&choices[0].SelectedIndex==1&&choices[1].SelectedIndex==0,"balanced / auto / drawing controls");
                Check(!page.Children.OfType<TextBox>().Any(),"stale manual preload counts");
                var size=page.Children.OfType<StackPanel>().Single();
                Check(size.Visibility==Visibility.Collapsed,"size visible in auto");
                choices[1].SelectedIndex=1;
                Check(size.Visibility==Visibility.Visible&&size.Children.OfType<TextBox>().Single().Text=="4","manual GiB field");
                if(Get(viewer,"settings").GetType().GetField("KeepGridTextures",Members)!=null) {
                    var history=page.Children.OfType<CheckBox>().Last();
                    Check(history.Visibility==Visibility.Collapsed,"auto doesn't retain history");
                    choices[2].SelectedIndex=1;
                    Check(history.Visibility==Visibility.Visible&&history.IsChecked==true,"prefer GPU history option");
                    choices[0].SelectedIndex=0;
                    Check(history.Visibility==Visibility.Collapsed,"economy never retains history");
                }
            } catch(Exception ex) {failure=ex;}
            finally {if(window!=null)window.Close();}
        }));
        Call(viewer,"Preferences",3);
        if(failure!=null)throw failure;
        Console.WriteLine("PASS - automatic and manual cache panel, no page count input.");
    }
    static void TestDefaultFormats(Assembly app) {
        var query=app.GetType("BlinkView.WindowsIntegration").GetMethod("GetDefaultFormats",Members);
        if(query==null)return; // Allows comparisons against pre-1392 builds.
        var effective=(string[])query.Invoke(null,null);
        string expected=effective.Length>0?String.Join("  ·  ",effective):
            (string)app.GetType("BlinkView.I18n").GetMethod("T",Members,null,new[]{typeof(string)},null)
                .Invoke(null,new object[]{"尚無預設格式"});
        Exception failure=null;
        viewer.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{
            var window=viewer.OwnedWindows.Cast<Window>().FirstOrDefault(w=>w.IsVisible);
            try {
                Check(window!=null,"missing integration panel");
                var layout=(Grid)window.Content;
                var categories=layout.Children.OfType<ListBox>().Single();
                var body=layout.Children.OfType<Grid>().Single();
                var page=(StackPanel)body.Children.OfType<ScrollViewer>().Single(c=>c.Visibility==Visibility.Visible).Content;
                var status=page.Children.OfType<TextBlock>().Single(t=>t.Name=="DefaultFormats");
                Check(page.Children.OfType<WrapPanel>().SelectMany(p=>p.Children.OfType<Button>())
                    .Count(b=>b.Name=="ConfigureDefaults")==1,"default app button");
                Wait(()=>status.Text==expected,"initial effective formats");
                int tab=categories.SelectedIndex;
                categories.SelectedIndex=0;
                status.Text="stale";
                categories.SelectedIndex=tab;
                Wait(()=>status.Text==expected,"default formats on tab return");
                status.Text="stale";
                // No changes to the user's registry or foreground Settings window.
                typeof(Window).GetMethod("OnActivated",BindingFlags.Instance|BindingFlags.NonPublic)
                    .Invoke(window,new object[]{EventArgs.Empty});
                Wait(()=>status.Text==expected,"default formats on window activation");
            } catch(Exception ex) {failure=ex;}
            finally {if(window!=null)window.Close();}
        }));
        Call(viewer,"Preferences",8);
        if(failure!=null)throw failure;
        Console.WriteLine("PASS - effective formats on first show, tab return and reactivation: "+expected);
    }
    static void SetProbePalettes(object settings,params string[] rows) {
        var type=settings.GetType().Assembly.GetType("BlinkView.PdfPalette");
        var values=Array.CreateInstance(type,rows.Length);
        for(int i=0;i<rows.Length;i++)values.SetValue(type.GetMethod("Parse",Members).Invoke(null,new object[]{rows[i]}),i);
        Set(settings,"PdfCustomPalettes",values);
    }
    static void TestOldWindowClose(Assembly app,string[] args) {
        phase="Old window closes after another process saves";
        var settings=Get(viewer,"settings");
        bool autoBudget=settings.GetType().GetField("DisableBackgroundPreload",Members)!=null;
        if(autoBudget)TestResourcePanel();
        TestDefaultFormats(app);
        Check((int)Get(settings,"CacheMiB")== (autoBudget?0:4096)&&(int)Get(settings,"PdfPreloadScreens")==-1,"initial window settings");
        var parentLoader=Get(viewer,"loader");
        Call(parentLoader,"Configure",256L<<20,0,0);
        long parentBudget=(long)Get(parentLoader,"ReadingBudget");
        var start=new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,
            string.Format("\"{0}\" \"{1}\" preferences-writer",args[0],args[1])) {UseShellExecute=false};
        using(var child=Process.Start(start)) {
            var clock=Stopwatch.StartNew();
            while(!child.HasExited&&clock.ElapsedMilliseconds<20000)Pump();
            Check(child.HasExited&&child.ExitCode==0,"second viewer saving preferences");
        }
        Check(parentBudget==256L<<20&&(long)Get(parentLoader,"ReadingBudget")<=256L<<20,"independent parent cache ceiling");
        Check((int)Get(settings,"FullscreenIdleSeconds")==3,"old viewer must still have its own snapshot");
        // Exercise an ordinary save as well as the close handler's placement-only save.
        SetProbePalettes(settings,"#112233 #FFFFFF Comic");
        Set(settings,"WheelZoom",true);Call(settings,"Save");
        Func<object> readSettings=()=>app.GetType("BlinkView.Settings").GetMethod("Read",Members).Invoke(null,null);
        Func<string[]> paletteNames=()=>((Array)Get(readSettings(),"PdfCustomPalettes")).Cast<object>()
            .Select(p=>(string)Get(p,"Name")).OrderBy(x=>x,StringComparer.Ordinal).ToArray();
        Check(paletteNames().SequenceEqual(new[]{"Comic","Night"}),"other window's palette lost");
        var concurrent=readSettings();
        SetProbePalettes(concurrent,"#AAAAAA #111111 Night","#112233 #FFFFFF Comic","#123456 #FEFEFE New palette");
        Check((bool)Call(concurrent,"TrySave",true),"save more palettes");
        SetProbePalettes(settings);
        Check((bool)Call(settings,"TrySave",true)&&paletteNames().SequenceEqual(new[]{"New palette","Night"}),"removed unrelated palette");
        var night=((Array)Get(readSettings(),"PdfCustomPalettes")).Cast<object>().Single(p=>(string)Get(p,"Name")=="Night");
        Check((int)Get(night,"Ink")==0xAAAAAA,"stale delete overwrote updated colors");
        Console.WriteLine("PASS - two processes add different palettes. Removing one keeps external additions and edits.");
        Set(settings,"BufferAhead",99); // Uncommitted in this window.
        viewer.WindowState=WindowState.Normal;viewer.Width=857;viewer.Height=659;
        viewer.UpdateLayout();viewer.Close();
        var fresh=app.GetType("BlinkView.Settings").GetMethod("Read",Members).Invoke(null,null);
        Check((int)Get(fresh,"CacheMiB")==131072&&(int)Get(fresh,"PdfPreloadScreens")==19&&(int)Get(fresh,"FullscreenIdleSeconds")==5&&
            (bool)Get(fresh,"WheelZoom")&&(int)Get(fresh,"BufferAhead")==48,"new preferences survived old window close");
        Check((int)Get(fresh,"WindowWidth")==857&&(int)Get(fresh,"WindowHeight")==659,"window placement saved");
        Check(File.ReadAllLines(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"BlinkView.ini")).Contains("FuturePreference=keep"),
            "unknown INI key dropped");
        Console.WriteLine("PASS - two independent viewer processes merged changed preferences; closing the old window saved its size and retained the other process's settings.");
    }

    static MenuItem[] TopCommands(int slot) {
        Call(viewer,"PopulateMenu",slot);
        return ((MenuItem[])Get(viewer,"topMenus"))[slot].Items.OfType<MenuItem>().ToArray();
    }
    static void TestMenuContext(Assembly app,string root) {
        phase="Context-sensitive menus";
        app.GetType("BlinkView.I18n").GetMethod("Load",Members).Invoke(null,new object[]{"zh-TW"});
        Func<MenuItem> rescan=()=>TopCommands(0).Single(i=>i.InputGestureText=="F5");
        Check(!rescan().IsEnabled,"empty initial window allows F5");
        Action<bool> checkPageKeys=scroll=>{
            var items=TopCommands(2);
            Check(items.Single(i=>Equals(i.Header,"下一張")).InputGestureText.Contains("PageDown")==!scroll &&
                  items.Single(i=>Equals(i.Header,"上一張")).InputGestureText.Contains("PageUp")==!scroll,
                  "navigation at "+Current+" expected scroll="+scroll+" extent="+Get(viewer,"SinglePageScrollExtent")+" fit="+Get(surface,"FitMode")+" gesture="+items.Single(i=>Equals(i.Header,"下一張")).InputGestureText);
            Check(items.Any(i=>Equals(i.Header,"往下捲一屏")&&i.InputGestureText=="PageDown")==scroll &&
                  items.Any(i=>Equals(i.Header,"往上捲一屏")&&i.InputGestureText=="PageUp")==scroll,"screen navigation gestures");
            if(app.GetName().Version>=new Version(0,99,1452,0)) {
                var note=items.Select(i=>i.Header).OfType<TextBlock>().SingleOrDefault();
                Check(scroll ? note==null : note!=null&&note.Text.Contains("逐張看")&&note.Text.Contains("可能跳過幾張")&&
                    note.Text.Contains("滾輪")&&note.Text.Contains("Ctrl")==((bool)Get(Get(viewer,"settings"),"WheelZoom")),
                    "browse advice must follow page movement and wheel setting");
            }
        };
        Action<string> checkInfo=label=>{
            var menu=(ContextMenu)Call(viewer,"ExchangeMenu",Current);
            Check(Equals(TopCommands(1).Single(i=>i.InputGestureText=="I").Header,label) &&
                Equals(menu.Items.OfType<MenuItem>().Single(i=>i.InputGestureText=="I").Header,label),"inspector label "+label);
            SendKey(Key.I);
            Wait(()=>(bool)Get(viewer,"InspectorOpen")&&Equals(Get(viewer,"inspectorCurrentPath"),Current),"inspected target");
            SendKey(Key.I);
        };
        string dir=Directory.CreateDirectory(Path.Combine(root,"menu-images")).FullName;
        string tall=Path.Combine(dir,"1.png"),small=Path.Combine(dir,"2.png");
        Paint(tall,Colors.Red,500,4000);Paint(small,Colors.Green);
        Set(Get(viewer,"settings"),"AutoLongImageScroll",true);
        Open(small,2);checkInfo("圖片資訊");checkPageKeys(false);
        var prefs=Get(viewer,"settings");
        bool previousZoom=(bool)Get(prefs,"WheelZoom");
        try {Set(prefs,"WheelZoom",!previousZoom);checkPageKeys(false);}
        finally {Set(prefs,"WheelZoom",previousZoom);}
        SendKey(Key.PageUp);
        Wait(()=>Current==tall&&CurrentHasColor(Colors.Red),"PageUp from short image changes image");
        checkPageKeys(true);
        var pan=(Vector)Get(surface,"Pan");
        SendKey(Key.PageDown);
        Wait(()=>Current==tall&&((Vector)Get(surface,"Pan")).Y<pan.Y-1,"PageDown within tall image");
        TopCommands(2).Single(i=>i.InputGestureText=="PageUp").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Wait(()=>Current==tall&&Math.Abs(((Vector)Get(surface,"Pan")).Y-pan.Y)<1,"menu scroll back");
        SendKey(Key.Right);
        Wait(()=>Current==small&&CurrentHasColor(Colors.Green),"next image via arrow");
        checkPageKeys(false);
        SendKey(Key.PageUp);Wait(()=>Current==tall&&CurrentHasColor(Colors.Red),"PageUp from short image changes image");
        Call(viewer,"ToggleStripMode");
        Wait(()=>(bool)Get(viewer,"stripMode"),"continuous mode");
        checkPageKeys(true);
        double y=(double)Get(viewer,"stripScrollY");
        SendKey(Key.PageDown);Wait(()=>(double)Get(viewer,"stripScrollY")>y+1&&Current==tall,"scroll within continuous page");
        Call(viewer,"ToggleStripMode");

        string pdf=Path.Combine(root,"menu.pdf");WritePdfSearchFixture(pdf,true);
        OpenSearchPdf(pdf);Wait(()=>Equals(Call(viewer,"FocusedPicture"),Files[0]),"PDF drawn");
        checkInfo("本頁資訊");
        SendKey(Key.A);checkPageKeys(false);
        SendKey(Key.D3);checkPageKeys(true);
        string first=Current;double pdfPan=((Vector)Get(surface,"Pan")).Y;
        SendKey(Key.PageDown);Wait(()=>Current==first&&((Vector)Get(surface,"Pan")).Y<pdfPan-1,"PageDown within text PDF");

        string empty=Directory.CreateDirectory(Path.Combine(root,"menu-empty")).FullName;
        Call(viewer,"StartIncoming",new[]{dir,empty},false,null,false,false,false);
        Wait(()=>!(bool)Get(viewer,"incomingBusy")&&Files.Length==2,"explicit sources");
        File.Move(tall,Path.Combine(root,"parked-tall.png"));File.Move(small,Path.Combine(root,"parked-small.png"));
        SendKey(Key.F5);
        Wait(()=>!(bool)Get(viewer,"incomingBusy")&&Files.Length==0&&((string[])Get(viewer,"catalogFiles")).Length==0,"rescan to zero");
        Check(rescan().IsEnabled,"F5 greyed out on retained sources");
        string added=Path.Combine(empty,"new.png");Paint(added,Colors.Blue);
        rescan().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Wait(()=>Files.Length==1&&Current==added&&CurrentHasColor(Colors.Blue),"menu rescan found new image");
        Console.WriteLine("PASS image/PDF inspector labels, screen scrolling vs image navigation, F5 from zero to one image in retained sources.");
    }

    static void TestUniformWidthKeys(string fixtures) {
        phase="Uniform width fixed zoom";
        string folder=Directory.CreateDirectory(Path.Combine(fixtures,"uniform-width-keys")).FullName;
        int[] widths={2530,1000,1100,1101};
        for(int i=0;i<widths.Length;i++)
            Paint(Path.Combine(folder,i+".png"),Colors.Blue,widths[i],1500);
        Open(Path.Combine(folder,"0.png"),widths.Length);
        Wait(()=>(bool)Get(viewer,"HasPresentedView"),"first image presented");
        Set(Get(viewer,"settings"),"StripUniformWidth",true);
        SendKey(Key.D1);
        Call(viewer,"ToggleStripMode");
        var plan=Get(viewer,"stripPlan");
        Func<double> zoom=()=>(double)Call(viewer,"StripCurrentPhysicalZoom");
        Func<int,double> displayed=i=>(double)Call(plan,"WidthOf",i)*(double)Get(surface,"DeviceScale");
        var i18n=viewer.GetType().Assembly.GetType("BlinkView.I18n").GetMethod("T",Members);
        Func<string,string> tr=s=>(string)i18n.Invoke(null,new object[]{s});
        string mode=tr("連續捲動"),uniform=tr("統一頁寬");
        Func<string> hud=()=>(string)Get(Get(viewer,"infoZoom"),"Text");
        Action<int> checkPreset=percent=>{
            var presets=TopCommands(1).Where(i=>i.Header.ToString().EndsWith("%")&&i.IsChecked).ToArray();
            Check(percent==0?presets.Length==0:presets.Length==1&&Equals(presets[0].Header,percent+"%"),"checked zoom preset at "+hud());
        };
        var menu=(ContextMenu)Get(viewer,"viewOptionsMenu");
        var option=(MenuItem)Get(viewer,"stripUniformWidthOption");
        Wait(()=>Math.Abs(displayed(0)-2530)<0.01,"original reference width");
        Call(viewer,"StripJumpToIndex",1);
        Wait(()=>Math.Abs(zoom()-2.53)<0.0001,"mixed-width page at 253%");
        checkPreset(0);
        SendKey(Key.D3);
        Check(Math.Abs(zoom()-3)<0.0001&&Math.Abs(displayed(1)-3000)<0.01,"253% to 300%");
        checkPreset(300);
        double position=(double)Get(viewer,"stripScrollY");
        SendKey(Key.NumPad3);
        Check(Math.Abs(zoom()-3)<0.0001&&Math.Abs((double)Get(viewer,"stripScrollY")-position)<0.01,"repeated 300% and position");
        for(int i=2;i<widths.Length;i++) {
            Call(viewer,"StripJumpToIndex",i);
            Wait(()=>(double)Call(plan,"PixelWidthOf",i)==widths[i],"next page dimensions");
            Check(Math.Abs(displayed(i)-(i==2?3300:3000))<0.01,"10% boundary on page "+i);
            menu.IsOpen=true;
            Wait(()=>Equals(option.Header,uniform+" · "+String.Format(tr("基準 {0} px"),3000)),"reference stays at 3000 px across the tolerance boundary");
            menu.IsOpen=false;
            Wait(()=>hud()==Math.Round(displayed(i)/widths[i]*100)+"% · "+mode+" · "+uniform,"actual page zoom in HUD");
            checkPreset(i==2?300:0);
        }
        Call(viewer,"StripZoomStep",1.12);
        Check(Math.Abs(displayed(3)-3360)<0.01,"relative zoom kept the previous reference");
        Key[] keys={Key.D1,Key.D2,Key.D3,Key.D4,Key.D5};
        for(int i=0;i<keys.Length;i++) {
            SendKey(keys[i]);
            Check(Math.Abs(displayed(3)-1101*(i+1))<0.01,"current page at "+(i+1)+"x");
        }
        SendKey(Key.A);
        Func<string> fit=()=>String.Format(tr("適合頁寬（{0}）"),Math.Round(zoom()*100)+"%");
        Wait(()=>hud()==fit()+" · "+mode+" · "+uniform,"A shows fit and actual zoom with uniform width on");
        checkPreset(0);
        menu.IsOpen=true;
        Wait(()=>Equals(option.Header,uniform+" · "+String.Format(tr("基準 {0} px"),Math.Round(displayed((int)Get(viewer,"index"))))),"fit-width reference in display options");
        menu.IsOpen=false;
        Call(viewer,"ToggleStripUniformWidth");
        Wait(()=>hud()==fit()+" · "+mode,"unchecking uniform width updates fit-width HUD immediately");
        Call(viewer,"ToggleStripUniformWidth");
        SendKey(Key.D2);
        Wait(()=>hud()=="200% · "+mode+" · "+uniform,"manual zoom clears the fit label");
        Console.WriteLine("PASS - absolute strip zoom, repeated key, relative zoom and the 10% width boundary.");
    }

    static int CountBadgeDrawings(Drawing drawing,Brush badge) {
        var geometry=drawing as GeometryDrawing;
        if(geometry!=null)return geometry.Brush==badge?1:0;
        var group=drawing as DrawingGroup;
        return group==null?0:group.Children.Sum(child=>CountBadgeDrawings(child,badge));
    }

    // Only the trust matrix can report a missing physical mouse on its private
    // ReaderDesktop. All ordinary release runs keep the original strict check.
    static bool BeginProbeRailDrag(Canvas rail,double y,string failure,string untested) {
        bool diagnose=Environment.GetEnvironmentVariable("BV_TRUST_PROBE_CAPTURE")=="1";
        bool idle=diagnose&&Mouse.Captured==null&&!(bool)Get(viewer,"readingDrag");
        Call(viewer,"BeginReadingDrag",y);
        if(rail.IsMouseCaptured)return true;
        Check(diagnose,failure);

        const string prefix="BlinkReader";
        int needed;
        Guid desktopId;
        var name=new StringBuilder(128);
        Check(GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()),2,name,256,out needed)&&
            name.ToString().StartsWith(prefix,StringComparison.Ordinal)&&
            Guid.TryParseExact(name.ToString().Substring(prefix.Length),"N",out desktopId),failure+" outside ReaderDesktop");

        // BeginReadingDrag computes these BEFORE requesting capture. Fail if
        // layout, hit testing or another input operation could explain the miss.
        double travel=(double)Get(viewer,"dragTravel"),extent=(double)Get(viewer,"dragExtent");
        double visible=(double)Get(viewer,"dragVisible"),thumb=((Border)Get(viewer,"readingThumb")).Height;
        bool hit=ReferenceEquals(viewer.InputHitTest(rail.TranslatePoint(new Point(12,y),viewer)),rail);
        Console.WriteLine("Rail diagnostic: desktop={0} idle={1} enabled={2} visible={3} hit={4} height={5} thumb={6} travel={7} extent={8} viewport={9}",
            name,idle,rail.IsEnabled,rail.IsVisible,hit,rail.ActualHeight,thumb,travel,extent,visible);
        Check(idle&&Mouse.Captured==null&&!(bool)Get(viewer,"readingDrag")&&rail.IsVisible&&rail.IsEnabled&&
            rail.IsHitTestVisible&&hit&&thumb>0&&travel>0&&Math.Abs(rail.ActualHeight-thumb-travel)<0.01&&
            extent>visible&&visible>0,failure+" (rail preconditions)");
        // An independently capturable rail means the application's failure is
        // real. Release only our own test element, and do not synthesize a drag.
        bool captured=rail.CaptureMouse();
        if(rail.IsMouseCaptured)rail.ReleaseMouseCapture();
        Check(!captured,failure+" (direct capture succeeded)");
        Console.WriteLine("BLOCKED_PHYSICAL_CAPTURE {0}: direct rail capture also failed. Untested: {1}",phase,untested);
        return false;
    }

    static void TestFullscreenIdle(string fixtures) {
        phase="Fullscreen idle";
        string folder=Directory.CreateDirectory(Path.Combine(fixtures,"fullscreen-idle")).FullName;
        for(int i=0;i<8;i++)Paint(Path.Combine(folder,i+".png"),Colors.SteelBlue);
        Open(Path.Combine(folder,"0.png"),8);
        var settings=Get(viewer,"settings");
        Check((bool)Get(settings,"FullscreenAutoHide")&&(int)Get(settings,"FullscreenIdleSeconds")==3,"default preferences");
        Set(settings,"FullscreenIdleSeconds",2);
        Call(viewer,"SetGridSide",2,0,null,null);
        Wait(()=>(bool)Get(viewer,"PagePresented"),"grid presented");
        Call(viewer,"SetGridFocus",0,false,false);
        Picks.Add(Files[0]);Call(viewer,"UpdatePickMarks");
        var stage=(Grid)Get(viewer,"stageArea");
        var rail=(Canvas)Get(viewer,"readingRail");
        var frames=(Border[])Get(viewer,"cellBorders");
        var active=(Brush)Get(viewer,"activeGridFrame");
        var thumbnail=(UIElement)((Array)Get(viewer,"cellHosts")).GetValue(0);
        var checks=(Button[])Get(viewer,"pickChecks");
        Func<Cursor> cursor=()=>{
            var q=new QueryCursorEventArgs(Mouse.PrimaryDevice,Environment.TickCount){RoutedEvent=Mouse.QueryCursorEvent};
            thumbnail.RaiseEvent(q);return q.Cursor;
        };
        Action<double,double> move=(x,y)=>Call(viewer,"TrackReadingPointer",new Point(x,y));
        Action<int> wheel=delta=>{
            var e=new MouseWheelEventArgs(Mouse.PrimaryDevice,Environment.TickCount,delta){RoutedEvent=Mouse.PreviewMouseWheelEvent};
            thumbnail.RaiseEvent(e);
            Check(e.Handled,"grid wheel not handled");
        };
        viewer.Activate();viewer.Focus();
        move(100,100);
        Call(viewer,"ShowPickCheck",checks[1],Files[1],false,true);
        Check(checks[1].IsVisible,"initial grid hover");
        wheel(-120);
        Wait(()=>(int)Get(viewer,"PageStart")==4&&(bool)Get(viewer,"PagePresented"),"wheel to next page");
        Call(viewer,"ShowPickCheck",checks[1],Files[5],false,true);
        Check(!checks[1].IsVisible&&!checks[1].IsHitTestVisible,"grid hover returned after wheel");
        wheel(120);
        Wait(()=>(int)Get(viewer,"PageStart")==0&&(bool)Get(viewer,"PagePresented"),"wheel to first page");
        Check(checks[0].IsVisible&&Picks.SetEquals(new[]{Files[0]}),"wheel lost the original pick");
        viewer.Activate();viewer.Focus();
        Wait(()=>viewer.IsActive,"foreground for fullscreen idle");
        SendKey(Key.F11);viewer.UpdateLayout();
        Check((bool)Get(viewer,"fullScreen"),"F11 did not enter fullscreen");
        move(stage.ActualWidth/4,stage.ActualHeight/4);
        Check(!rail.IsHitTestVisible&&checks[0].IsVisible,"rail at center and initial grid pick");
        Wait(()=>cursor()==Cursors.None&&frames[0].BorderBrush!=active,"idle cursor and frame");
        Check((string)Get(viewer,"focusPath")==Files[0]&&Picks.Contains(Files[0]),"idle changed the focus or pick");
        Check(checks.Where(b=>b!=null).All(b=>!b.IsVisible),"grid marks visible at idle");
        Call(viewer,"ShowPickCheck",checks[1],Files[1],false,true);
        Check(!checks[1].IsVisible,"hovered empty circle returned during idle");
        SendKey(Key.Right);
        Check(checks.Where(b=>b!=null).All(b=>!b.IsVisible),"keyboard woke pick controls");
        Check(frames[1].BorderBrush==active&&(string)Get(viewer,"focusPath")==Files[1]&&cursor()==Cursors.None,
            "keyboard focus and cursor should wake independently");
        move(stage.ActualWidth/4+15,stage.ActualHeight/4);
        Wait(()=>cursor()!=Cursors.None&&checks[0].IsVisible&&!rail.IsHitTestVisible,"cursor and grid pick at center");
        move(stage.ActualWidth-10,stage.ActualHeight/2);
        Wait(()=>rail.IsHitTestVisible&&rail.Opacity==1,"right edge rail");
        bool captured=BeginProbeRailDrag(rail,rail.ActualHeight/3,"rail did not capture",
            "physical drag, idle suppression during a 2250 ms hold and release");
        move(stage.ActualWidth/2,stage.ActualHeight/2);
        if(captured) {
            var held=Stopwatch.StartNew();
            while(held.ElapsedMilliseconds<2250)Pump();
            Check(rail.IsMouseCaptured&&rail.Opacity==1&&!(bool)Get(viewer,"idleCursorHidden"),"rail vanished during a drag");
            Call(viewer,"EndReadingDrag",false);
        }
        Wait(()=>!rail.IsHitTestVisible,"rail hides away from edge");
        Call(viewer,"SetGridSide",1,null,null,null);Call(viewer,"Move",0);
        var single=(Button)Get(viewer,"singlePickCheck");
        move(90,100);
        Wait(()=>single.IsVisible&&Current==Files[0],"single pick visible");
        Wait(()=>(bool)Get(viewer,"idleCursorHidden")&&!single.IsVisible,"single pick hidden");
        move(105,100);
        Wait(()=>single.IsVisible&&Picks.SetEquals(new[]{Files[0]}),"single pick restored");
        Call(viewer,"ToggleStripMode");
        var strip=(FrameworkElement)Get(viewer,"stripSurface");
        var badge=(Brush)Get(viewer,"StripPickBadgeBg");
        Func<int> stripBadgeCount=()=>CountBadgeDrawings(VisualTreeHelper.GetDrawing(strip),badge);
        Func<bool> stripPicked=()=>stripBadgeCount()>0;
        move(120,100);
        Wait(()=>stripBadgeCount()==1&&!single.IsVisible&&!single.IsHitTestVisible,"one strip badge without single button");
        Wait(()=>(bool)Get(viewer,"idleCursorHidden")&&!stripPicked()&&!single.IsVisible,"strip badge hidden");
        move(135,100);
        Wait(()=>stripBadgeCount()==1&&!single.IsVisible&&!single.IsHitTestVisible&&Picks.SetEquals(new[]{Files[0]}),"strip badge restored");
        Call(viewer,"ToggleStripMode");
        Set(settings,"FullscreenAutoHide",false);Call(viewer,"ResetReadingIdle");
        Check(rail.IsHitTestVisible&&rail.Opacity==1&&!((DispatcherTimer)Get(viewer,"idlePointerTimer")).IsEnabled,"preference off");
        Set(settings,"FullscreenAutoHide",true);Set(settings,"FullscreenIdleSeconds",5);
        Call(viewer,"ResetReadingIdle");
        Check(((DispatcherTimer)Get(viewer,"idlePointerTimer")).Interval==TimeSpan.FromSeconds(5),"five-second preference");
        SendKey(Key.F11);
        Check(rail.IsHitTestVisible&&rail.Opacity==1&&Picks.Contains(Files[0])&&!((DispatcherTimer)Get(viewer,"idleFocusTimer")).IsEnabled,
            "windowed controls and picks");
        phase="Windowed idle";
        Set(settings,"FullscreenAutoHide",false);
        Set(settings,"FullscreenIdleSeconds",2);
        Call(viewer,"ResetReadingIdle");
        Call(viewer,"AddPicks",(object)Files.Take(6).ToArray());Call(viewer,"PicksChanged");
        Call(viewer,"ToggleQuickPickedView");
        Wait(()=>Files.Length==6&&(bool)Get(viewer,"inSubset")&&(bool)Get(viewer,"HasPresentedView"),"pick subset");
        Call(viewer,"Move",0);
        Wait(()=>(string)Call(viewer,"FocusedPicture")==Files[0],"first subset picture");
        move(150,100);SendKey(Key.Space);
        Wait(()=>!Picks.Contains(Files[0])&&single.IsVisible,"unchecked single circle");
        viewer.UpdateLayout();
        Point checkPoint=single.TranslatePoint(new Point(14,14),stage);
        Func<Button,Point,bool> hits=(btn,p)=>{
            var hit=stage.InputHitTest(p) as Visual;
            return hit!=null&&(hit==btn||btn.IsAncestorOf(hit));
        };
        Check(hits(single,checkPoint),"visible single circle should receive input");
        Wait(()=>(bool)Get(viewer,"pointerIdle"),"windowed idle with fullscreen hide disabled");
        Check(!single.IsVisible&&!single.IsHitTestVisible&&!hits(single,checkPoint),"hidden single circle hit test");
        move(150,100);
        Check((bool)Get(viewer,"pointerIdle"),"stationary pointer woke circle");
        SendKey(Key.Space);
        Wait(()=>single.IsVisible&&single.IsHitTestVisible&&Picks.Contains(Files[0]),"idle keyboard check");
        SendKey(Key.Space);
        Check(!single.IsVisible&&!single.IsHitTestVisible,"idle keyboard uncheck");
        move(151,100);Wait(()=>single.IsVisible&&single.IsHitTestVisible,"pointer restored single circle");

        Call(viewer,"SetGridSide",2,0,null,null);Wait(()=>(bool)Get(viewer,"PagePresented"),"windowed grid");
        Call(viewer,"SetGridFocus",0,false,false);move(155,100);viewer.UpdateLayout();
        var gridPoint=checks[0].TranslatePoint(new Point(14,14),stage);
        Check(hits(checks[0],gridPoint),"visible grid circle should receive input");
        long beforeJitter=(long)Get(viewer,"idlePointerDue");
        move(156,100);move(159,100);
        Check(beforeJitter==(long)Get(viewer,"idlePointerDue"),"grid jitter restarted idle timer");
        Wait(()=>(bool)Get(viewer,"pointerIdle"),"windowed grid idle");
        Check(!checks[0].IsVisible&&!checks[0].IsHitTestVisible&&!hits(checks[0],gridPoint)&&checks[1].IsVisible&&checks[1].IsHitTestVisible,
            "windowed grid hides only empty hit targets");
        SendKey(Key.Right);
        Check(frames[1].BorderBrush==active&&!checks[0].IsVisible&&cursor()!=Cursors.None,"windowed keyboard focus and cursor");
        move(160,100);Wait(()=>checks[0].IsVisible&&checks[0].IsHitTestVisible,"pointer restored grid circle");
        phase="Grid paging pick circles";
        Call(viewer,"TogglePick",Files[4]);
        Action<int> verifyPage=start=>{
            Check(!checks[0].IsHitTestVisible,"empty circle active immediately after paging");
            Wait(()=>(int)Get(viewer,"PageStart")==start&&(bool)Get(viewer,"PagePresented"),"grid page "+start);
            Call(viewer,"UpdatePickMarks");viewer.UpdateLayout();
            Check(!checks[0].IsVisible&&!checks[0].IsHitTestVisible&&!hits(checks[0],gridPoint),"empty circle returned after refresh");
            Check(checks[1].IsVisible&&checks[1].IsHitTestVisible&&frames[1].BorderBrush==active&&cursor()!=Cursors.None,
                "paging hid a check, focus or cursor");
        };
        wheel(-120);verifyPage(4);move(162,100);move(164,100);
        Check(!checks[0].IsVisible,"wheel jitter woke grid circle");
        move(165,100);viewer.UpdateLayout();
        Check(hits(checks[0],gridPoint),"small steps past four DIP should restore the circle");
        wheel(120);verifyPage(0);wheel(-120);verifyPage(4);wheel(120);verifyPage(0);
        move(175,100);Check(checks[0].IsVisible,"pointer after wheel paging");
        SendKey(Key.PageDown);verifyPage(4);SendKey(Key.PageUp);verifyPage(0);
        Call(viewer,"TogglePick",Files[4]);
        Console.WriteLine("PASS - grid wheel and key paging, refresh, pointer jitter, hit targets, focus and picks.");
        phase="Windowed idle";
        Call(viewer,"SetGridSide",1,null,null,null);Call(viewer,"Move",1);
        Wait(()=>(string)Call(viewer,"FocusedPicture")==Files[1],"checked picture");
        Call(viewer,"ToggleStripMode");move(165,100);Wait(stripPicked,"windowed strip badge");
        Wait(()=>(bool)Get(viewer,"pointerIdle"),"windowed strip idle");
        Check(stripPicked()&&!(bool)Get(viewer,"idleCursorHidden")&&Picks.SetEquals(Files.Skip(1)),"windowed strip retains checked badges and cursor");
        move(170,100);Check(!(bool)Get(viewer,"pointerIdle")&&stripPicked(),"strip pointer wake");
        // Since 1431 the strip paints page badges only. Reuse the point where
        // the single button actually received input, even while it is collapsed.
        Action<string> noStripButton=why=>Check(!single.IsVisible&&!single.IsHitTestVisible&&
            !hits(single,checkPoint),why+" (single-image button in continuous reading)");
        noStripButton("checked strip");
        string stripTarget=(string)Call(viewer,"FocusedPicture");
        Check(Picks.Contains(stripTarget),"strip target should be checked");
        // Other visible pages may still have their own badges.
        int checkedBadges=stripBadgeCount();
        var otherPicks=Picks.Where(path=>path!=stripTarget).ToArray();
        SendKey(Key.Space);
        Wait(()=>Picks.SetEquals(otherPicks)&&stripBadgeCount()==checkedBadges-1,"Space removes only the focused strip badge");
        noStripButton("unchecked strip");
        Wait(()=>(bool)Get(viewer,"pointerIdle"),"unchecked strip idle");
        noStripButton("idle strip");
        move(175,100);
        Wait(()=>!(bool)Get(viewer,"pointerIdle"),"strip pointer wake after unchecking");
        noStripButton("awake strip");
        Check(Picks.SetEquals(otherPicks)&&stripBadgeCount()==checkedBadges-1&&
            (string)Call(viewer,"FocusedPicture")==stripTarget,"strip wake changed picks, badge count or target");
        SendKey(Key.Space);
        Wait(()=>Picks.SetEquals(Files.Skip(1))&&stripBadgeCount()==checkedBadges,"Space restores the strip badge");
        noStripButton("rechecked strip");
        Console.WriteLine(captured?
            "PASS - single/grid/strip windowed and fullscreen idle, hidden hit targets, retained marks, keyboard, cursor, rail, capture and settings.":
            "PARTIAL - idle, hidden hit targets, marks, keyboard, cursor, rail visibility and settings checked without physical dragging.");
    }

    static void TestReadingProgress(string fixtures) {
        phase="Reading progress";
        string folder=Directory.CreateDirectory(Path.Combine(fixtures,"reading-progress")).FullName;
        string first=Path.Combine(folder,"00.png");
        Paint(first,Colors.Blue);
        Open(first,1);
        var rail=(Canvas)Get(viewer,"readingRail");
        var thumb=(Border)Get(viewer,"readingThumb");
        Wait(()=>(bool)Get(viewer,"HasPresentedView")&&((FrameworkElement)surface).ActualHeight>0,"first image presented");
        Check(rail.Visibility==Visibility.Hidden,"a completely visible image should hide the rail");
        int twiceViewport=(int)Math.Ceiling(200*((FrameworkElement)surface).ActualHeight*(double)Get(surface,"DeviceScale")/420);
        Call(surface,"SetPercent",twiceViewport);
        Wait(()=>rail.IsVisible&&rail.ActualHeight>40,"showing rail for a zoomed single image");
        double h=(double)Call(viewer,"SingleReadingHeight");
        double vh=((FrameworkElement)surface).ActualHeight;
        Check(Math.Abs(thumb.Height-Math.Max(28,rail.ActualHeight*vh/h))<0.1,"single image visible height");
        Point hit=rail.TranslatePoint(new Point(12,Canvas.GetTop(thumb)+thumb.Height/2),viewer);
        Check(ReferenceEquals(viewer.InputHitTest(hit),rail),"reader overlay intercepted the rail");
        Action<double> finishDrag=to=>{
            Call(viewer,"MoveReadingDrag",to);
            Call(viewer,"EndReadingDrag",true);
        };
        Action<double,double> drag=(from,to)=>{
            Call(viewer,"BeginReadingDrag",from);
            Check(rail.IsMouseCaptured,"reading rail capture");
            finishDrag(to);
        };
        // Only the first gesture can establish an environment limitation.
        // Losing capture after a successful drag remains a hard failure.
        bool captured=BeginProbeRailDrag(rail,Canvas.GetTop(thumb)+thumb.Height*0.3,"reading rail capture",
            "single-page pan, track clicks, image/grid seeks, frozen strip drag, strip endpoints and PDF last-page seek");
        if(captured) {
            finishDrag(rail.ActualHeight);
            Check(Math.Abs(((Vector)Get(surface,"Pan")).Y+(h-vh)/2)<1,"single image bottom edge");
            drag(0,0);
            Check(Math.Abs(((Vector)Get(surface,"Pan")).Y-(h-vh)/2)<1,"click track to top of single image");
        }

        for(int i=1;i<12;i++)File.Copy(first,Path.Combine(folder,i.ToString("D2")+".png"));
        Open(first,12);
        Wait(()=>(bool)Get(viewer,"HasPresentedView"),"multi-image source presented");
        if(viewer.GetType().GetField("bookPace",Members)!=null) {
            var slidePrefs=Get(viewer,"settings");
            object savedRandom=Get(slidePrefs,"SlideRandom"),savedAhead=Get(slidePrefs,"BufferAhead");
            try {
                Set(slidePrefs,"SlideRandom",true);Set(slidePrefs,"BufferAhead",1);
                Set(viewer,"slidePlaying",true);Call(viewer,"BuildSlideDeck");
                var deck=(Queue<string[]>)Get(viewer,"slideDeck");
                var next=deck.Peek();
                Check(((IEnumerable<string>)Call(viewer,"Neighbors")).SequenceEqual(next)&&ReferenceEquals(next,deck.Peek()),
                    "random slide prefetch must not change the deck");
                Set(slidePrefs,"BufferAhead",0);
                Check(!((IEnumerable<string>)Call(viewer,"Neighbors")).Any(),"disabled random slide forecast");
            } finally {
                Call(viewer,"EndSlideshow",false);Set(slidePrefs,"SlideRandom",savedRandom);
                Set(slidePrefs,"BufferAhead",savedAhead);
            }
        }
        Call(surface,"SetPercent",twiceViewport*4);
        Check(thumb.Height==28,"minimum 28 DIP");
        if(captured) {
            drag(rail.ActualHeight,rail.ActualHeight);
            Wait(()=>Current==Files[11]&&(bool)Get(viewer,"HasPresentedView"),"reaching last image");
            drag(0,0);
            Wait(()=>Current==first&&(bool)Get(viewer,"HasPresentedView"),"returning to the first grid page");
        }
        Call(viewer,"SetGridSide",2,0,null,null);
        Wait(()=>(int)Get(viewer,"gridSide")==2&&Math.Abs(thumb.Height-rail.ActualHeight*4/12)<0.1,"four visible grid images");
        if(captured) {
            drag(rail.ActualHeight,rail.ActualHeight);
            Wait(()=>(int)Get(viewer,"PageStart")==8,"last four grid images");
        }
        Call(viewer,"SetGridSide",1,null,null,null);
        Call(viewer,"ToggleStripMode");
        Wait(()=>(bool)Get(viewer,"stripMode")&&rail.IsVisible,"strip rail");
        if(captured) {
            var plan=Get(viewer,"stripPlan");
            double height=rail.ActualHeight;
            drag(0,0);
            Call(viewer,"BeginReadingDrag",Canvas.GetTop(thumb)+thumb.Height/2);
            Call(viewer,"MoveReadingDrag",height*0.5);
            Call(viewer,"CommitReadingSeek");
            double frozen=thumb.Height,top=Canvas.GetTop(thumb);
            // A late dimension arrives while the thumb is held. The next pointer movement
            // must still use the boundaries captured at the start of this drag.
            Call(plan,"UpdateAspect",1,640.0,3600.0,(double)Get(viewer,"stripScrollY"),(double)Call(viewer,"StripViewportHeight"));
            Call(viewer,"UpdateReadingProgress");
            Check(rail.IsMouseCaptured&&thumb.Height==frozen&&Canvas.GetTop(thumb)==top,"background layout shifted the held thumb");
            Call(viewer,"MoveReadingDrag",height);
            Call(viewer,"EndReadingDrag",true);
            double end=(double)Call(plan,"MaxScroll",(double)Call(viewer,"StripViewportHeight"));
            Check(Math.Abs((double)Get(viewer,"stripScrollY")-end)<1,"strip end after layout refinement");
            drag(0,0);
            Check(Math.Abs((double)Get(viewer,"stripScrollY"))<1,"strip top");
        }
        Call(viewer,"ToggleStripMode");
        string pdf=Path.Combine(fixtures,"reading-rail.pdf");
        WritePdfSearchFixture(pdf,true);
        OpenSearchPdf(pdf);
        Wait(()=>(bool)Get(viewer,"HasPresentedView"),"PDF to be presented");
        if(captured) {
            drag(rail.ActualHeight,rail.ActualHeight);
            Wait(()=>Current==Files[Files.Length-1]&&(bool)Get(viewer,"HasPresentedView"),"PDF rail seeks the last page");
            Console.WriteLine("PASS - proportional reading rail, single-page pan, track clicks, 28 DIP floor, grid range, frozen strip drag and endpoints.");
        } else {
            Wait(()=>rail.IsVisible&&rail.IsEnabled&&rail.ActualHeight>thumb.Height,"PDF rail ready without dragging");
            Console.WriteLine("PARTIAL - rail proportions, hit test, 28 DIP floor, grid range, strip and PDF visibility checked without physical dragging.");
        }
    }

    static void TestSourceTitles(string root) {
        phase="Source titles in the extracted release";
        viewer.GetType().Assembly.GetType("BlinkView.I18n").GetMethod("Load",Members).Invoke(null,new object[]{"zh-TW"});
        string folder=Directory.CreateDirectory(Path.Combine(root,"相簿")).FullName;
        string nested=Directory.CreateDirectory(Path.Combine(folder,"nested")).FullName;
        string first=Path.Combine(folder,"0001.png"),second=Path.Combine(nested,"0002.png");
        Paint(first,Colors.Red);
        Paint(second,Colors.Green);
        Call(viewer,"OpenPath",folder,true,null,false);
        Wait(()=>Files.Length==2&&Current==first&&CurrentHasColor(Colors.Red)&&!(bool)Get(viewer,"scanning")&&!(bool)Get(viewer,"arranging"),"opening the folder");
        CheckTitle("相簿");
        Check((string)Get(Get(viewer,"filename"),"Text")=="0001.png","folder HUD must identify the picture");
        SendKey(Key.Right);
        Wait(()=>Current==second&&CurrentHasColor(Colors.Green),"viewing an image from the nested folder");
        CheckTitle("相簿");

        string zipPath=Path.Combine(root,"照片集.zip");
        using(var zip=new ZipArchive(File.Create(zipPath),ZipArchiveMode.Create)) {
            foreach(string path in new[]{first,second})
                using(var input=File.OpenRead(path))
                using(var output=zip.CreateEntry("images/"+Path.GetFileName(path)).Open()) input.CopyTo(output);
        }
        Call(viewer,"OpenPath",zipPath,null,null,false);
        Wait(()=>Files.Length==2&&Current==Files[0]&&Current.StartsWith(zipPath+"\\",StringComparison.OrdinalIgnoreCase)&&CurrentHasColor(Colors.Red),"opening the ZIP");
        CheckTitle("照片集.zip");
        SendKey(Key.Right);
        Wait(()=>Current==Files[1]&&CurrentHasColor(Colors.Green),"viewing the second ZIP image");
        CheckTitle("照片集.zip");
        Check((string)Get(Get(viewer,"filename"),"Text")=="0002.png","ZIP HUD must show only the image name");
        foreach(string ext in new[]{".cbz",".epub"}) {
            string book=Path.ChangeExtension(zipPath,ext);
            File.Copy(zipPath,book);
            Call(viewer,"OpenPath",book,null,null,false);
            Wait(()=>Files.Length==2&&Current.StartsWith(book+"\\",StringComparison.OrdinalIgnoreCase)&&CurrentHasColor(Colors.Red),"opening "+ext);
            Check((string)Get(Get(viewer,"filename"),"Text")=="0001.png","image entry in "+ext);
        }

        string pdf=Path.Combine(root,"閱讀文件.pdf");
        WritePdfSearchFixture(pdf,true);
        OpenSearchPdf(pdf);
        Wait(()=>(bool)Get(viewer,"HasPresentedView"),"displaying the PDF");
        CheckTitle("閱讀文件.pdf");
        Check((string)Get(Get(viewer,"filename"),"Text")=="","PDF HUD exposed a synthetic filename");
        Call(viewer,"ToggleStripMode");
        Wait(()=>(bool)Get(viewer,"stripMode"),"entering strip mode");
        Call(viewer,"JumpToPdfPage",pdf,2);
        Wait(()=>Current==Files[1],"jumping to the next PDF page in strip mode");
        CheckTitle("閱讀文件.pdf");
        Check((string)Get(Get(viewer,"filename"),"Text")=="","strip HUD exposed a synthetic filename");

        Open(first,1);
        CheckTitle("0001.png");
        Check((string)Get(Get(viewer,"filename"),"Text")=="","single image HUD repeated the title");
        string direct=Directory.CreateDirectory(Path.Combine(root,"direct-images")).FullName;
        string a=Path.Combine(direct,"one.png"),b=Path.Combine(direct,"two.png");
        File.Copy(first,a);File.Copy(second,b);
        Open(a,2);SendKey(Key.Right);
        Wait(()=>Current==b&&CurrentHasColor(Colors.Green),"browsing single-image siblings");
        CheckTitle("one.png");
        Check((string)Get(Get(viewer,"filename"),"Text")=="two.png","sibling image name missing");
        string list=Path.Combine(root,"精選.lst");
        File.WriteAllLines(list,new[]{first,second},System.Text.Encoding.UTF8);
        Call(viewer,"OpenPath",list,null,null,false);
        Wait(()=>Files.Length==2&&!(bool)Get(viewer,"incomingBusy"),"reading the named list");
        SendKey(Key.Right);
        Wait(()=>Current==second&&CurrentHasColor(Colors.Green),"browsing the named list");
        CheckTitle("精選.lst");

        Action<string[],bool> launch=(paths,append)=>{
            var type=viewer.GetType().Assembly.GetType("BlinkView.LaunchRequest");
            var request=Activator.CreateInstance(type);
            Set(request,"Paths",paths);Set(request,"Append",append);
            Call(viewer,"HandleLaunch",request);
            Wait(()=>!(bool)Get(viewer,"incomingBusy"),"receiving external paths");
        };
        launch(new[]{second,zipPath},false);
        Check(Files.Length==3,"multi-input fixture should expand to three images");
        CheckTitle("0002.png 等 2 項");
        launch(new[]{first},true);
        Check(Files.Length==4,"append should add the disk image");
        Call(viewer,"JumpTo",Array.IndexOf(Files,first),true,false,true,true);
        Wait(()=>Current==first&&CurrentHasColor(Colors.Red),"viewing the appended image");
        CheckTitle("0002.png 等 2 項");
        launch(new[]{Path.Combine(root,"absent.lst")},false);
        CheckTitle("0002.png 等 2 項");

        Set(Get(viewer,"settings"),"MarkListPath",list);
        Call(viewer,"ToggleMarkedView");
        Wait(()=>(bool)Get(viewer,"viewingMarks")&&Files.Length==2,"entering marked view");
        CheckTitle("已標記圖片 — 0002.png 等 2 項");
        Call(viewer,"ToggleMarkedView");
        Wait(()=>!(bool)Get(viewer,"viewingMarks")&&Files.Length==4,"restoring the source work");
        CheckTitle("0002.png 等 2 項");

        // Simulate the staged PNG passed by PasteIncoming without changing the user's clipboard.
        Call(viewer,"StartIncoming",new[]{first},false,null,false,false,true);
        Wait(()=>Files.Length==1&&!(bool)Get(viewer,"incomingBusy"),"opening a staged clipboard bitmap");
        CheckTitle("剪貼簿圖片");
        Console.WriteLine("PASS - retained opening titles across browsing, lists, expanded multi-input, append, failed replacement, marked view and staged clipboard bitmap.");
    }

    static void TestQuickStart(Assembly app,string root) {
        phase="Quick start from the extracted release";
        var i18n=app.GetType("BlinkView.I18n");
        i18n.GetMethod("Load",Members).Invoke(null,new object[]{"en"});
        string start=(string)i18n.GetMethod("T",Members).Invoke(null,new object[]{"快速開始"});
        Check(start=="Quick start","could not load the bundled English strings");
        bool helpStartsWithGuide=false;
        viewer.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{
            var dialog=viewer.OwnedWindows.Cast<Window>().FirstOrDefault(w=>w.IsVisible);
            if(dialog==null)return;
            try {
                var scroll=dialog.Content as ScrollViewer;
                var body=scroll==null?null:scroll.Content as StackPanel;
                var labels=body==null?new string[0]:body.Children.OfType<TextBlock>().Select(block=>block.Text).ToArray();
                if(body!=null&&labels.Length>=3&&labels[2]==start) {
                    var steps=body.Children.OfType<DockPanel>().Take(4)
                        .Select(row=>row.Children.OfType<TextBlock>().Last().Text).ToArray();
                    helpStartsWithGuide=steps.Length==4&&steps[0].StartsWith("Open:")&&steps[1].StartsWith("Browse:")&&
                        steps[2]=="Double-click or press Z for single view and back. The grid keeps its view and follows the last picture viewed."&&steps[3].StartsWith("Pick:");
                }
            } finally {dialog.Close();}
        }));
        SendKey(Key.F1);
        Check(helpStartsWithGuide,"F1 does not show the four localized steps before the shortcuts");

        string folder=Directory.CreateDirectory(Path.Combine(root,"quick-start")).FullName;
        string first=Path.Combine(folder,"01.png"),second=Path.Combine(folder,"02.png");
        Paint(first,Colors.Red);
        Paint(second,Colors.Green);
        Open(first,2);
        SendKey(Key.Right);
        Wait(()=>Current==second&&CurrentHasColor(Colors.Green),"next image from the opened folder");
        SendKey(Key.X);
        Wait(()=> (int)Get(viewer,"gridSide")>1,"X to open the comparison");
        int page=(int)Get(viewer,"PageStart");
        // Before layout, a hovered cell has no pixels and the keyboard falls
        // back to slot zero. Resolve the target on the same UI turn as the key.
        Wait(()=>Enumerable.Range(0,(int)Call(viewer,"PageCount",page)).All(i=>Call(viewer,"DisplayedGridPath",i,true)!=null)
            &&!(bool)Get(viewer,"GridFocusWaiting"),"comparison images to be drawn");
        int target=(int)Call(viewer,"KeyboardGridSingleSlot");
        string focused=(string)Call(viewer,"DisplayedGridPath",target,true);
        Check(focused!=null,"Z target missing after layout");
        SendKey(Key.Z);
        Wait(()=> (int)Get(viewer,"gridSide")==1&&(bool)Get(viewer,"HasPresentedView")&&
            (string)Call(viewer,"FocusedPicture")==focused,"Z to show the focused image");
        SendKey(Key.Z);
        Wait(()=> (int)Get(viewer,"gridSide")>1&&(int)Get(viewer,"PageStart")==page&&
            (string)Call(viewer,"FocusedPicture")==focused&&
            (string)Call(viewer,"DisplayedGridPath",target,true)==focused,"Z to return to the same grid page and focus");
        SendKey(Key.Space);
        Check(Picks.SetEquals(new[]{focused}),"Space picked a different image");
        SendKey(Key.B);
        Wait(()=>Get(viewer,"pickedReviewWindow")!=null,"B to show the picks");
        ((Window)Get(viewer,"pickedReviewWindow")).Close();
        Console.WriteLine("PASS - F1 opens with the guide; open, browse, compare, return and pick work from the extracted release.");
    }

    static byte[] DetailBytes(BitmapSource bmp) {
        if(bmp.Format!=PixelFormats.Bgra32)bmp=new FormatConvertedBitmap(bmp,PixelFormats.Bgra32,null,0);
        byte[] bytes=new byte[bmp.PixelWidth*bmp.PixelHeight*4];bmp.CopyPixels(bytes,bmp.PixelWidth*4,0);return bytes;
    }
    static BitmapSource ReadDetailOutput(string path) {
        using(var stream=File.OpenRead(path))return BitmapDecoder.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];
    }
    static int[] ColorPatches(FrameworkElement host) {
        var group=VisualTreeHelper.GetDrawing(host);
        var images=new List<BitmapSource>();Action<Drawing> collect=null;
        collect=d=>{
            var g=d as DrawingGroup;if(g!=null){foreach(var child in g.Children)collect(child);return;}
            var im=d as ImageDrawing;if(im!=null&&im.ImageSource is BitmapSource)images.Add((BitmapSource)im.ImageSource);
        };
        collect(group);var bitmap=images.OrderByDescending(b=>(long)b.PixelWidth*b.PixelHeight).First();
        if(bitmap.Format!=PixelFormats.Bgra32)bitmap=new FormatConvertedBitmap(bitmap,PixelFormats.Bgra32,null,0);
        var rgb=new List<int>();
        foreach(int x in new[]{540,1380}) {
            byte[] pixel=new byte[4];bitmap.CopyPixels(new Int32Rect(x*bitmap.PixelWidth/1920,bitmap.PixelHeight/2,1,1),pixel,4,0);
            rgb.Add(pixel[2]);rgb.Add(pixel[1]);rgb.Add(pixel[0]);
        }
        return rgb.ToArray();
    }
    static byte[] BgraPixels(BitmapSource image) {
        var bgra=new FormatConvertedBitmap(image,PixelFormats.Bgra32,null,0);
        int stride=bgra.PixelWidth*4;
        var pixels=new byte[stride*bgra.PixelHeight];
        bgra.CopyPixels(pixels,stride,0);
        return pixels;
    }
    static void CheckGpuColorPixels(Assembly app,string file,object display) {
        var jpeg=app.GetType("BlinkView.GpuJpeg");
        foreach(int edge in new[]{0,611}) {
            var pic=jpeg.GetMethod("Read",Members).Invoke(null,new object[]{file,edge,display});
            var original=(BitmapSource)Get(pic,"Bitmap");
            var prepared=(BitmapSource)Get(pic,"PreparedColors");
            Check(prepared!=null,"GPU prepared ICC pixels");
            var cube=Call(display,"CubeFor",Get(pic,"SourceProfile"));
            var cpu=(BitmapSource)Call(cube,"Apply",original);
            Check(BgraPixels(cpu).SequenceEqual(BgraPixels(prepared)),"GPU/CPU ICC pixel equality, edge "+edge);
            Console.WriteLine("ICC pixel match "+prepared.PixelWidth+"x"+prepared.PixelHeight);
        }
    }
    static void CheckPhotoCrop(string file,BitmapSource reference) {
        Call(viewer,"BeginCropMode");Pump();
        try {
            Rect bounds=(Rect)Call(viewer,"CropImageFullScreenRect");
            Set(viewer,"cropRect",new Rect(bounds.X+bounds.Width/4,bounds.Y+bounds.Height/4,bounds.Width/2,bounds.Height/2));
            Set(viewer,"cropHasSelection",true);
            var rect=(Int32Rect)Call(viewer,"ComputeCropPixelRect");
            Check(rect.Width>0&&rect.Width<reference.PixelWidth&&rect.Height<reference.PixelHeight,"partial crop");
            var crop=(Task<BitmapSource>)Call(viewer,"BuildCroppedBitmap");
            Wait(()=>crop.IsCompleted,"original crop");
            var bmp=crop.GetAwaiter().GetResult();
            var expected=new CroppedBitmap(reference,rect);
            string saved=Path.Combine(Path.GetTempPath(),"blinkview-icc-"+Guid.NewGuid().ToString("N")+".png");
            try {
                Call(viewer,"WriteImageCopy",file,saved,null,false,new Action<Stream>(s=>Call(viewer,"EncodeImageCopy",bmp,saved,s)),CancellationToken.None);
                using(var stream=File.OpenRead(saved)) {
                    var restored=BitmapFrame.Create(stream,BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.OnLoad);
                    Check(restored.PixelWidth==rect.Width&&restored.PixelHeight==rect.Height&&
                        BgraPixels(restored).SequenceEqual(BgraPixels(expected)),"saved crop vs source to sRGB");
                }
                Console.WriteLine("sRGB crop PNG pixel match "+rect.Width+"x"+rect.Height);
            } finally { File.Delete(saved); }
        } finally { Call(viewer,"EndCropMode"); }
    }
    static void MakeRows(string path,int w,int h) {
        if(File.Exists(path))return;
        byte[] data=new byte[w*h*3];
        for(int y=0;y<h;y++) {
            int yy=y%1024;
            byte c=(byte)(yy<3 || yy>=1019?32:yy<9?180:yy>=1014?90:235);
            for(int a=y*w*3,b=a+w*3;a<b;a+=3)data[a]=data[a+1]=data[a+2]=c;
        }
        var image=BitmapSource.Create(w,h,96,96,PixelFormats.Bgr24,null,data,w*3);
        BitmapEncoder enc=new PngBitmapEncoder();
        if(path.EndsWith(".jpg"))enc=new JpegBitmapEncoder {QualityLevel=95};
        if(path.EndsWith(".bmp"))enc=new BmpBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(image));
        using(var stream=File.Create(path))enc.Save(stream);
    }
    static void CheckRowSeam(FrameworkElement strip,double dpi,double center,double scale) {
        // Render the actual strip callback. A continuous black stripe spans
        // each 1024-row boundary. Both the alpha and the white field matter.
        int top=(int)Math.Floor(center)-24;
        var visual=new DrawingVisual();
        using(var dc=visual.RenderOpen()) {
            dc.PushTransform(new MatrixTransform(dpi,0,0,dpi,-Math.Floor(strip.ActualWidth*dpi/2),-top));
            ((Action<DrawingContext,double,double>)Get(strip,"RenderCallback"))(dc,strip.ActualWidth,strip.ActualHeight);
            dc.Pop();
        }
        var image=new RenderTargetBitmap(8,48,96,96,PixelFormats.Pbgra32);
        image.Render(visual);
        byte[] data=new byte[48*32];image.CopyPixels(data,32,0);
        for(int i=0;i<48;i++) {
            double y=(i+top+0.5-center)/scale;
            int c=data[i*32+16],alpha=data[i*32+19];
            Check(alpha>=250 && (y<=-3 || y>=1 || c<100) && (Math.Abs(y)<14 || c>205),
                "seam scale="+scale+" row="+y+" gray="+c+" alpha="+alpha);
        }
    }
    static void LongPhotoRun(string root,string ext) {
        phase="long photo";
        string dir=Path.Combine(root,"long-stage7"+(ext==".png"?"":ext)),a=Path.Combine(dir,"01"+ext),b=Path.Combine(dir,"02"+ext);
        Directory.CreateDirectory(dir);
        MakeRows(a,1600,60000);MakeRows(b,1300,60000);
        var loader=Get(viewer,"loader");
        bool enabled=viewer.GetType().GetField("longRows",Members)!=null;
        object rows=enabled?Get(viewer,"longRows"):null;
        Func<bool> sharp=()=>!enabled || ((int)Get(rows,"Visible")>0 && (int)Get(rows,"Missing")==0);
        Action<string> sample=label=> {
            var p=(bool)Get(viewer,"stripMode")?Call(viewer,"StripCurrentPicture"):Get(surface,"Picture");
            Console.WriteLine("{0} base={1} cache={2} grant={3} rows={4} bands={5} opens={6} read={7} bytes={8} missing={9} err={10} private={11}",
                label,p==null?0:Get(p,"PixelWidth"),Get(loader,"CacheBytes"),Get(loader,"ReadingBudget"),
                enabled?Get(rows,"ReadRows"):0,enabled?Get(rows,"Reads"):0,enabled?Get(rows,"Opens"):0,enabled?Get(rows,"ReadBytes"):0,
                enabled?Get(rows,"Bytes"):0,enabled?Get(rows,"Missing"):0,enabled?Get(rows,"Failures"):0,Process.GetCurrentProcess().PrivateMemorySize64);
        };
        var settings=Get(viewer,"settings");
        Set(settings,"RememberFolder",false);Set(settings,"AutoLongImageScroll",true);
        Set(settings,"StripSmoothScroll",false);Set(settings,"StripUniformWidth",false);
        Set(settings,"CacheMiB",4096);Call(viewer,"UpdateResourceState");
        Call(viewer,"ToggleFullscreen");for(int i=0;i<10;i++)Pump();
        var clock=Stopwatch.StartNew();
        Call(viewer,"OpenPath",a,null,null,false);
        Wait(()=>Equals(Get(viewer,"presentedPath"),a)&&Get(surface,"Picture")!=null&&ReferenceEquals(Get(surface,"DrawnPicture"),Get(surface,"Picture")),"single first",30000);
        sample("first-"+clock.ElapsedMilliseconds);
        Wait(()=>Files.Length==2 && !(bool)Get(viewer,"scanning") && !(bool)Get(viewer,"arranging"),"catalog");
        Console.WriteLine("zoom={0} rotation={1} rows={2} size={3}x{4} long={5}",Get(surface,"Zoom"),Get(surface,"Rotation"),
            enabled?Get(Get(surface,"Picture"),"Rows"):null,Get(Get(surface,"Picture"),"Width"),Get(Get(surface,"Picture"),"Height"),Get(viewer,"longImageScrollActive"));
        SendKey(Key.D1);
        try {Wait(()=>enabled?sharp():(int)Get(Get(surface,"Picture"),"PixelWidth")==1600,"single sharp",6000);}
        catch {sample("timeout");Console.WriteLine("zoom="+Get(surface,"Zoom"));throw;}
        sample("single-"+clock.ElapsedMilliseconds);
        Call(viewer,"TryApplyAutoLongImageScroll",false);
        for(int i=0;i<10;i++)Pump();
        Wait(sharp,"fit width");
        SendKey(Key.PageDown);for(int i=0;i<10;i++)Pump();
        Wait(sharp,"single move");sample("single-down");
        Call(viewer,"ToggleStripMode");
        Wait(()=>(bool)Get(viewer,"stripMode"),"continuous mode");
        var strip=Get(viewer,"stripSurface");
        double dpi=(double)Get(surface,"DeviceScale");
        Action<double> scroll=y=>{
            long serial=(long)Get(viewer,"stripPaintSerial");
            Call(viewer,"StripScrollTo",y,false);
            ((FrameworkElement)strip).InvalidateVisual();
            Wait(()=>(long)Get(viewer,"stripPaintSerial")!=serial,"paint after move");
        };
        foreach(int width in new[]{1200,1600,2400}) {
            double scale=width/1600.0;
            Call(viewer,"StripSetPhysicalZoom",scale);scroll(0);
            Wait(sharp,"first strip");sample("top-"+width);
            scroll(29100*scale/dpi);
            Wait(sharp,"middle",20000);
            sample("middle-"+width);
            if(enabled) {
                for(int j=0;j<6;j++) {
                    scroll((29100*scale+j*0.6)/dpi);
                    Wait(sharp,"slow seam");
                    double at=(double)Get(viewer,"stripScrollY");
                    CheckRowSeam((FrameworkElement)strip,dpi,29696*scale-at*dpi,scale);
                }
                for(int j=0;j<10;j++){Pump();Check(sharp(),"stationary detail lost");}
            }
            int misses=0,max=0;
            for(int n=0;n<8;n++) {
                var turn=Stopwatch.StartNew();
                long serial=(long)Get(viewer,"stripPaintSerial");
                double previousY=(double)Get(viewer,"stripScrollY");
                SendKey(n<5?Key.PageDown:Key.PageUp);
                Wait(()=>(long)Get(viewer,"stripPaintSerial")!=serial,"page key");
                double delta=((double)Get(viewer,"stripScrollY")-previousY)*(n<5?1:-1);
                Check(delta>(double)Call(viewer,"StripViewportHeight")*0.5,"page key movement "+delta);
                if(!sharp()){misses++;Console.WriteLine("miss width={0} step={1}",width,n+1);}
                Wait(sharp,"detail",20000);max=Math.Max(max,(int)turn.ElapsedMilliseconds);
                while(turn.ElapsedMilliseconds<400)Pump();
                if(enabled)sample("step-"+width+"-"+(n+1));
            }
            sample("read-"+width+"-miss"+misses+"-max"+max);
            scroll(60000*scale/dpi-(double)Call(viewer,"StripViewportHeight")*0.4);
            Wait(()=>sharp() && (!enabled || (int)Get(rows,"VisiblePages")==2),"cross",20000);
            sample("cross-"+width);
        }
        if(!enabled){Console.WriteLine("PASS long rows baseline");return;}
        Call(viewer,"StripSetPhysicalZoom",1.0);scroll(30000/dpi);
        Wait(sharp,"start pressure");
        foreach(int mb in new[]{64,4096}) {
            Call(loader,"Configure",(long)mb<<20,64,7);
            Call(rows,"Refresh");
            for(int i=0;i<15;i++){Pump();Check(sharp(),"sharp to blur");}
            sample("grant-"+mb);
            for(int i=0;i<5;i++){scroll((30000+800*i)/dpi);Wait(sharp,"pressure move");}
            sample("settled-"+mb);
            Check((long)Get(loader,"CacheBytes")>0 &&
                (long)Get(loader,"CacheBytes")+(long)Get(rows,"Bytes")<=((long)mb<<20),"base + band budget");
            scroll(60000/dpi-(double)Call(viewer,"StripViewportHeight")*0.4);
            try {Wait(()=>sharp() && (int)Get(rows,"VisiblePages")==2,"mixed-width pressure",10000);}
            catch {
                sample("pressure-timeout");
                Console.WriteLine("pages={0} visible={1} a={2} b={3} y={4}",Get(rows,"VisiblePages"),Get(rows,"Visible"),
                    Call(loader,"GetBestCached",a),Call(loader,"GetBestCached",b),Get(viewer,"stripScrollY"));
                throw;
            }
            sample("seam-"+mb);
            scroll(30000/dpi);Wait(sharp,"return",20000);
        }
        Check((int)Get(rows,"Failures")==0,"no fallback");
        Check((long)Get(rows,"ReadBytes")>0,"band stream counted");
        Console.WriteLine("PASS long rows");
    }

    static void FitFixture(string dir) {
        Directory.CreateDirectory(dir);
        if(File.Exists(Path.Combine(dir,"20.jpg")))return;
        var drawing=new DrawingVisual();
        using(var dc=drawing.RenderOpen()) {
            dc.DrawRectangle(Brushes.White,null,new Rect(0,0,6000,4000));
            for(int i=0;i<6000;i+=12)dc.DrawRectangle(Brushes.Black,null,new Rect(i,0,3,4000));
            dc.DrawRectangle(Brushes.Red,null,new Rect(0,0,400,400));
        }
        var image=new RenderTargetBitmap(6000,4000,96,96,PixelFormats.Pbgra32);image.Render(drawing);
        for(int i=1;i<=20;i++) {
            string path=Path.Combine(dir,i.ToString("00")+".jpg");
            if(i>2) {File.Copy(Path.Combine(dir,(i%2==0?"01":"02")+".jpg"),path,true);continue;}
            var meta=new BitmapMetadata("jpg");meta.SetQuery("/app1/ifd/{ushort=274}",(ushort)(i==2?6:1));
            var encoder=new JpegBitmapEncoder {QualityLevel=94};
            encoder.Frames.Add(BitmapFrame.Create(image,null,meta,null));
            using(var output=File.Create(path))encoder.Save(output);
        }
    }
    static void FitContent(string root) {
        phase="CBZ fit content";
        string dir=Path.Combine(root,"fit-24mp"),book=Path.Combine(root,"fit-content.cbz");
        FitFixture(dir);
        if(!File.Exists(book)) {
            using(var zip=new ZipArchive(File.Create(book),ZipArchiveMode.Create)) {
                using(var photo=zip.CreateEntry("01.jpg").Open()) {
                    byte[] jpeg=File.ReadAllBytes(Path.Combine(dir,"02.jpg"));
                    photo.Write(jpeg,0,jpeg.Length);
                }
                var image=new RenderTargetBitmap(2400,1600,96,96,PixelFormats.Pbgra32);
                var drawing=new DrawingVisual();
                using(var dc=drawing.RenderOpen())dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(128,0,255,0)),null,new Rect(0,0,2400,1600));
                image.Render(drawing);
                var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(image));
                using(var buf=new MemoryStream()) {
                    png.Save(buf);buf.Position=0;
                    using(var output=zip.CreateEntry("02.png").Open())buf.CopyTo(output);
                }
            }
        }
        viewer.Width=520;viewer.Height=420;
        Set(Get(viewer,"settings"),"RememberFolder",false);
        for(int i=0;i<10;i++)Pump();
        Call(viewer,"OpenPath",book,null,null,false);
        for(int i=0;i<2;i++) {
            string path=Path.Combine(book,i==0?"01.jpg":"02.png");
            Wait(()=>Equals(Get(viewer,"presentedPath"),path)&&Get(surface,"Picture")!=null&&
                ReferenceEquals(Get(surface,"Picture"),Get(surface,"DrawnPicture")),"CBZ fit");
            var p=Get(surface,"Picture");var bmp=(BitmapSource)Get(p,"Bitmap");
            var sample=new FormatConvertedBitmap(bmp,PixelFormats.Bgra32,null,0);
            byte[] pixel=new byte[4];
            sample.CopyPixels(new Int32Rect(bmp.PixelWidth-12,12,1,1),pixel,4,0);
            Console.WriteLine("CBZ {0}x{1} BGRA={2}",bmp.PixelWidth,bmp.PixelHeight,String.Join(",",pixel));
            Check(bmp.PixelWidth<(int)Get(p,"Width"),"shrink large CBZ");
            if(i==0) {
                Check(bmp.PixelWidth<bmp.PixelHeight && pixel[2]>200 && pixel[1]<40 && pixel[0]<40,"EXIF marker");
                SendKey(Key.Right);
            } else Check(Math.Abs(pixel[3]-128)<=1&&pixel[1]>245,"alpha");
        }
        Console.WriteLine("PASS CBZ marker and transparency");
    }
    // Force input into the gap between the surface's draw and the queued
    // background continuation. Work admitted for the new selection is legal.
    static void FirstNeighbors(Assembly app,string root,string scenario) {
        phase="first neighbors "+scenario;
        string dir=Path.Combine(root,"fit-24mp");
        FitFixture(dir);
        string first=Path.Combine(dir,"01.jpg"),second=Path.Combine(dir,"02.jpg");
        string other=Path.Combine(root,"photos","first.jpg");
        var prefs=Get(viewer,"settings");
        Set(prefs,"ResourceMode",0);Set(prefs,"CacheMiB",4096);Set(prefs,"RememberFolder",false);
        Call(viewer,"UpdateResourceState");
        Set(app.GetType("BlinkView.Decoder"),"UseGpu",false);
        var loader=Get(viewer,"loader");
        bool early=scenario.StartsWith("FirstEarly");
        if(!early && loader.GetType().GetField("FirstPolicy",Members)!=null)
            Set(loader,"FirstPolicy",Enum.Parse(Get(loader,"FirstPolicy").GetType(),"Draw"));
        var jobs=new System.Collections.Concurrent.ConcurrentQueue<Tuple<string,long,long,long>>();
        int turnTicket=-1;
        var release=new ManualResetEventSlim(false);
        bool interrupted=false;
        Action<long,string,string,long,long,long,long,long> sink=(time,key,path,id,plan,b,c,version)=>{
            if(key=="photo-admit")jobs.Enqueue(Tuple.Create(path,version,plan,time));
            if(!early||key!="photo-start"||path!=second||scenario=="FirstEarlyReady")return;
            viewer.Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(delegate {
                try {
                    turnTicket=(int)Get(viewer,"version");
                    interrupted=Current==first && Get(surface,"DrawnPicture")==null;
                    if(scenario=="FirstEarlyTurn")Call(viewer,"Browse",1);
                    else Call(viewer,"OpenPath",other,null,null,false);
                } finally {release.Set();}
            }));
            release.Wait(3000);
        };
        loader.GetType().GetProperty("ReadingTrace",Members).SetValue(loader,sink,null);
        for(int n=0;n<8;n++)Pump();
        var timer=(DispatcherTimer)Get(viewer,"scanTimer");
        timer.Stop(); // Require the draw signal, even on a slow test machine.
        long draw=0,opened=0;
        int ticket=-1;
        bool sent=false;
        Action previous=(Action)Get(surface,"FrameDrawn");
        Set(surface,"FrameDrawn",new Action(delegate {
            previous();
            if(draw!=0||Current!=first||Get(surface,"DrawnPicture")==null)return;
            draw=Stopwatch.GetTimestamp();
            ticket=(int)Get(viewer,"queuedScanNeighbors");
            if(early || scenario=="FirstReady")return;
            viewer.Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(delegate {
                sent=true;
                if(scenario=="FirstTurn")Call(viewer,"Browse",1);
                else Call(viewer,"OpenPath",other,null,null,false);
            }));
        }));
        opened=Stopwatch.GetTimestamp();
        Call(viewer,"OpenPath",first,null,null,false);
        if(early) {
            bool turn=scenario=="FirstEarlyTurn",ready=scenario=="FirstEarlyReady";
            string target=ready?first:turn?second:other;
            Wait(()=>Current==target&&Equals(Get(viewer,"presentedPath"),target)&&
                Get(surface,"Picture")!=null&&ReferenceEquals(Get(surface,"DrawnPicture"),Get(surface,"Picture")),"early target draw");
            if(ready) {
                Check((int)Get(viewer,"version")==ticket && ticket>=0,"replaced foreground request");
                Wait(()=>(bool)Call(loader,"PreviewReady",second,Get(viewer,"previewEdge")),"early ready");
            } else Check(interrupted && (!turn || (int)Get(viewer,"version")==turnTicket+1),"did not interrupt in flight");
            timer.Start();
            var settle=Stopwatch.StartNew();
            while(settle.ElapsedMilliseconds<600)Pump();
            var firstJob=jobs.Single(j=>j.Item1==second);
            Check(ready?firstJob.Item4<draw:firstJob.Item2==turnTicket,"first neighbor admission");
            Check(!jobs.Any(j=>j.Item1!=second && j.Item2==firstJob.Item2 && (!ready || j.Item4<draw)),"extra early admission");
            Check(Current==target && (int)Get(viewer,"pendingScanNeighbors")==-1,"stale catalog");
            if(ready)Check((int)Get(viewer,"version")==ticket && jobs.Any(j=>j.Item1==Path.Combine(dir,"03.jpg")),"missing supplement");
            if(!turn&&!ready)Check(!jobs.Any(j=>j.Item1!=second&&Path.GetDirectoryName(j.Item1)==dir),"stale source");
            Console.WriteLine("PASS {0} ticket={1} admissions={2}",scenario,firstJob.Item2,jobs.Count);
            return;
        }
        Wait(()=>draw!=0,"first draw");
        Check(ticket>=0,"did not exercise deferred catalog");
        if(scenario=="FirstReady") {
            Wait(()=>(bool)Call(loader,"PreviewReady",second,Get(viewer,"previewEdge")),"second ready without scan timer");
            var row=jobs.Single(x=>x.Item1==second);
            Check(row.Item3>=draw&&row.Item4>=row.Item3,"draw before plan before admission");
            Console.WriteLine("DRAW {0:F2} planAfterDraw={1:F2} admitAfterDraw={2:F2}",
                (draw-opened)*1000.0/Stopwatch.Frequency,(row.Item3-draw)*1000.0/Stopwatch.Frequency,(row.Item4-draw)*1000.0/Stopwatch.Frequency);
        } else {
            string target=scenario=="FirstTurn"?second:other;
            Wait(()=>sent&&Current==target&&Equals(Get(viewer,"presentedPath"),target)&&
                Get(surface,"Picture")!=null&&ReferenceEquals(Get(surface,"DrawnPicture"),Get(surface,"Picture")),"replacement draw");
            if(scenario=="FirstTurn")Check((int)Get(viewer,"version")==ticket+1,"unexpected extra request");
        }
        timer.Start();
        var hold=Stopwatch.StartNew();
        while(hold.ElapsedMilliseconds<550)Pump();
        Check((int)Get(viewer,"pendingScanNeighbors")==-1&&(int)Get(viewer,"queuedScanNeighbors")==-1,"queue drained");
        if(scenario=="FirstTurn") {
            Check(Current==second && jobs.Any(x=>x.Item1==Path.Combine(dir,"03.jpg")),"new page's neighbors");
            Check(!jobs.Any(x=>x.Item1==second||x.Item2!=ticket+1),"old plan after turn");
        } else if(scenario=="FirstSwitch") {
            Check(Current==other && !jobs.Any(x=>Path.GetDirectoryName(x.Item1)==dir),"old source admitted after switch");
        } else Check(Current==first && jobs.Count(x=>x.Item1==second)==1,"duplicate second request");
        Console.WriteLine("PASS {0} ticket={1} admissions={2}",scenario,ticket,jobs.Count);
    }

    static bool LowCommit(out long total,out long available,out long commit) {
        total=16L<<30;available=6L<<30;commit=720L<<20;return true;
    }
    static void AdaptiveRun(Assembly app,string root,string kind) {
        phase="adaptive "+kind;
        bool trace=Environment.GetEnvironmentVariable("BV_DECODE_TRACE")=="1";
        var events=new System.Collections.Concurrent.ConcurrentQueue<Tuple<long,string,string,long,long,long,long,Tuple<long>>>();
        long origin=Stopwatch.GetTimestamp();
        if(trace) {
            var owner=Get(viewer,"loader");
            Action<long,string,string,long,long,long,long,long> sink=(time,key,path,id,a,b,c,d)=>{
                if(id>0&&path!=null)events.Enqueue(Tuple.Create(time,key,path,id,a,b,c,d));
            };
            owner.GetType().GetProperty("ReadingTrace",Members).SetValue(owner,sink,null);
        }
        bool book=kind=="Book";
        string dir=Path.Combine(root,"fit-24mp");
        if(!book)FitFixture(dir);
        var prefs=Get(viewer,"settings");
        int mode=Int32.Parse(Environment.GetEnvironmentVariable("BV_TRIAL_MODE")??"0");
        int budget=Int32.Parse(Environment.GetEnvironmentVariable("BV_TRIAL_MIB")??"4096");
        Set(prefs,"ResourceMode",mode);Set(prefs,"CacheMiB",budget);Set(prefs,"RememberFolder",false);
        Call(viewer,"UpdateResourceState");
        Set(app.GetType("BlinkView.Decoder"),"UseGpu",false);
        var loader=Get(viewer,"loader");
        for(int n=0;n<8;n++)Pump();
        var targets=Enumerable.Range(0,book?32:20).Concat(Enumerable.Range(1,8).Select(n=>(book?31:19)-n))
            .Concat(book?new[]{2499,2498,0,2499,0}:new[]{12,11,12,11,12,11}).ToArray();
#if ADAPTIVE_PROBE
        var shadow=new BlinkView.ReadingShadow();
#endif
        if(kind=="Pair")targets=targets.Take(2).ToArray();
        int firstDwell=400;
        if(kind=="Trio") {
            targets=targets.Take(3).ToArray();
            Console.WriteLine("INITIAL {0} {1}",Environment.ProcessorCount,Get(loader,"availableCpus"));
            firstDwell=Int32.Parse(Environment.GetEnvironmentVariable("BV_FIRST_DWELL")??"400");
            string policy=Environment.GetEnvironmentVariable("BV_FIRST_POLICY");
            if(!String.IsNullOrEmpty(policy))Set(loader,"FirstPolicy",Enum.Parse(Get(loader,"FirstPolicy").GetType(),policy));
            if(Environment.GetEnvironmentVariable("BV_FIRST_LOW")=="1") {
                var field=loader.GetType().GetField("readAvailable",Members);
                lock(Get(loader,"memorySampleGate")) {
                    field.SetValue(loader,Delegate.CreateDelegate(field.FieldType,typeof(DesktopReleaseProbe).GetMethod("LowCommit",Members)));
                    Set(loader,"lastPressureCheck",0L);
                }
                Call(loader,"UnderPressure");
            }
        }
        int previous=-1;
        var clock=Stopwatch.StartNew();
        var process=Process.GetCurrentProcess();
        double cpu=process.TotalProcessorTime.TotalMilliseconds;
        Console.WriteLine("TRIAL {0} {1} {2} {3} {4}",app.GetName().Version,kind,mode,budget,Get(surface,"DeviceScale"));
        for(int n=0;n<targets.Length;n++) {
            int i=targets[n],delta=i-previous;
#if ADAPTIVE_PROBE
            shadow.Step(clock.ElapsedMilliseconds,book?BlinkView.ReadingView.Book:BlinkView.ReadingView.Photo,i,delta);
#endif
            string path=n==0?null:Files[i];
            bool ready=n>0&&(bool)Call(loader,"PreviewReady",path,Get(viewer,"previewEdge"));
            string action=n==0?"open":n<(book?32:20)?"forward":n<(book?40:28)?"back":book?"seek":"compare";
            long start=clock.ElapsedTicks;
            if(n==0)Call(viewer,"OpenPath",book?Path.Combine(root,"pages.cbz"):Path.Combine(dir,"01.jpg"),null,null,false);
            else if(Math.Abs(delta)==1)Call(viewer,"Browse",delta);
            else Call(viewer,"JumpTo",i,true,false,true,true);
            // Let WPF pump normally until a dispatched operation has actually
            // drawn this picture. Polling with Sleep can itself block painting.
            Func<bool> painted=()=>Files.Length>i&&Equals(Get(viewer,"presentedPath"),Files[i])&&Get(surface,"Picture")!=null&&
                ReferenceEquals(Get(surface,"Picture"),Get(surface,"DrawnPicture"));
            if(!painted()) {
                var frame=new DispatcherFrame();
                var timeout=new DispatcherTimer {Interval=TimeSpan.FromSeconds(15)};
                timeout.Tick+=delegate {frame.Continue=false;};
                DispatcherHookEventHandler done=delegate {if(painted())frame.Continue=false;};
                viewer.Dispatcher.Hooks.OperationCompleted+=done;
                try {timeout.Start();Dispatcher.PushFrame(frame);}
                finally {viewer.Dispatcher.Hooks.OperationCompleted-=done;timeout.Stop();}
                Check(painted(),"paint timeout step "+n);
            }
            double ms=(clock.ElapsedTicks-start)*1000.0/Stopwatch.Frequency;
            if(trace)Console.WriteLine("INPUT {0} {1:F2} {2:F2}",i,(Stopwatch.GetTimestamp()-origin)*1000.0/Stopwatch.Frequency-ms,ms);
            int dwell=n==0?firstDwell:n==9?1250:245;
            if(kind=="Trio" && n==2)dwell=0;
            while(clock.ElapsedTicks-start<dwell*Stopwatch.Frequency/1000)Pump();
            Check(viewer.IsActive&&Files.Length==(book?2500:20)&&Current==Files[i],"focus/catalog step "+n);
            Console.WriteLine("STEP {0} {1} {2} {3:F2} {4} {5}",n,action,i,ms,ready?1:0,Get(loader,"CacheBytes"));
            previous=i;
        }
        process.Refresh();
#if ADAPTIVE_PROBE
        Console.WriteLine("SHADOW hits={0} naive={1} scored={2} abstained={3}",shadow.Hits,shadow.Naive,shadow.Scored,shadow.Abstained);
#endif
        Console.WriteLine("END {0:F1} {1} {2}",process.TotalProcessorTime.TotalMilliseconds-cpu,process.PeakWorkingSet64,process.PeakPagedMemorySize64);
        if(kind=="Photo") {
            bool prepared=(bool)Call(loader,"PreviewReady",Current,0);
            var t=Stopwatch.StartNew();SendKey(Key.D1);
            Wait(()=>Get(surface,"Picture")!=null&&(int)Get(Get(surface,"Picture"),"PixelWidth")==6000&&
                ReferenceEquals(Get(surface,"Picture"),Get(surface,"DrawnPicture")),"original after comparing");
            Console.WriteLine("ZOOM {0} {1:F2}",prepared?1:0,t.Elapsed.TotalMilliseconds);
        }
        if(kind=="Trio")Console.WriteLine("STATE {0} {1} {2}",Get(loader,"availableCpus"),Get(loader,"pressureLevel"),Get(loader,"readingBudget"));
        if(trace)foreach(var e in events)Console.WriteLine("WORK {0:F2} {1} {2} {3} {4:F2} {5} {6} {7}",
            (e.Item1-origin)*1000.0/Stopwatch.Frequency,e.Item2,Array.IndexOf(Files,e.Item3),e.Item4,
            e.Item2=="photo-admit"?(e.Item5-origin)*1000.0/Stopwatch.Frequency:e.Item5,e.Item6,e.Item7,e.Rest.Item1);
        process.Dispose();
    }

    static void FitRun(Assembly app,string root,string mode) {
        phase="photo fit "+mode;
        string dir=Path.Combine(root,"fit-24mp");
        FitFixture(dir);
        bool frequent=mode=="Frequent";
        var loader=Get(viewer,"loader");
        Set(Get(viewer,"settings"),"CacheMiB",frequent?4096:768);Call(viewer,"UpdateResourceState");
        Set(app.GetType("BlinkView.Decoder"),"UseGpu",mode!="FitCpu");
        bool resize=mode=="Resize";
        if(resize) {viewer.Width=520;viewer.Height=420;}
        else Call(viewer,"ToggleFullscreen");
        for(int n=0;n<10;n++)Pump();
        var element=(FrameworkElement)surface;
        double dpi=(double)Get(surface,"DeviceScale");
        Console.WriteLine("viewport={0:F1}x{1:F1}",element.ActualWidth*dpi,element.ActualHeight*dpi);
        Func<object> pic=()=>Get(surface,"Picture");
        Func<string,bool> drawn=path=>Equals(Get(viewer,"presentedPath"),path)&&pic()!=null&&ReferenceEquals(pic(),Get(surface,"DrawnPicture"));
        var times=new List<double>();var zoom=new List<double>();
        var watch=new Stopwatch();var sizes=new List<long>();
        int warm=0,hits=0;
        for(int i=1;i<=(frequent?6:20);i++) {
            string file=Path.Combine(dir,i.ToString("00")+".jpg");
            if(i>1 && (bool)Call(loader,"PreviewReady",file,Get(viewer,"previewEdge")))hits++;
            watch.Restart();
            if(i==1)Call(viewer,"OpenPath",file,null,null,false);else SendKey(Key.Right);
            Wait(()=>drawn(file),"fit "+i,20000);
            times.Add(watch.Elapsed.TotalMilliseconds);
            bool portrait=i==2 || (i>2 && i%2==1);
            int w=portrait?4000:6000,h=portrait?6000:4000;
            var b=(BitmapSource)Get(pic(),"Bitmap");sizes.Add((long)Get(pic(),"Bytes"));
            Check((int)Get(pic(),"Width")==w && (int)Get(pic(),"Height")==h,"EXIF "+i);
            double s=Math.Min(1,Math.Min(element.ActualWidth*dpi/w,element.ActualHeight*dpi/h));
            Check(b.PixelWidth+0.01>=w*s && b.PixelHeight+0.01>=h*s,"coverage "+i);
            if(i<=2) {
                var gray=new FormatConvertedBitmap(b,PixelFormats.Gray8,null,0);
                byte[] line=new byte[128];
                gray.CopyPixels(new Int32Rect(b.PixelWidth/2,b.PixelHeight/2,portrait?1:128,portrait?128:1),line,portrait?1:128,0);
                Console.WriteLine("fit={0}x{1} engine={2} lines={3}-{4}",b.PixelWidth,b.PixelHeight,Get(pic(),"Engine"),line.Min(),line.Max());
                Check(line.Max()-line.Min()>70,"3px strokes");
            }
            if(resize) {
                int width=b.PixelWidth;
                viewer.Width=920;viewer.Height=680;
                Wait(()=>drawn(file)&&(int)Get(pic(),"PixelWidth")>width,"resize upgrade");
                int larger=(int)Get(pic(),"PixelWidth");
                SendKey(Key.D1);SendKey(Key.A);
                Wait(()=>drawn(file)&&(bool)Get(surface,"FitMode")&&!(bool)Get(viewer,"loadingDetail"),"cancel original");
                SendKey(Key.D1);
                Wait(()=>drawn(file)&&(int)Get(pic(),"PixelWidth")==6000,"second zoom");
                Set(surface,"Pan",new Vector(22,24));Call(surface,"Refresh",false);Pump();
                SendKey(Key.A);SendKey(Key.Right);
                Wait(()=>drawn(Path.Combine(dir,"02.jpg")),"forward after zoom");
                SendKey(Key.Left);Wait(()=>drawn(file),"back to fit");
                Check((int)Get(pic(),"PixelWidth")>=larger && (bool)Get(surface,"FitMode"),"no downgrade after return");
                Console.WriteLine("PASS resize={0}->{1} zoom=6000 return={2}",width,larger,Get(pic(),"PixelWidth"));
                return;
            }
            if(!frequent && i!=20)continue;
            if(frequent) {var pause=Stopwatch.StartNew();while(pause.ElapsedMilliseconds<450)Pump();}
            bool ready=(bool)Call(loader,"PreviewReady",file,0);
            if(frequent)Console.WriteLine("zoom={0} ready={1} budget={2} cache={3} pressure={4} limit={5} expected={6}",
                i,ready,Get(loader,"CacheBudget"),Get(loader,"CacheBytes"),Get(loader,"pressureLevel"),Get(loader,"PreloadLimit"),
                loader.GetType().GetField("expectedZoom",Members)==null?"-":Path.GetFileName((string)Get(loader,"expectedZoom")));
            if(ready)warm++;
            watch.Restart();SendKey(Key.D1);
            Wait(()=>drawn(file)&&(int)Get(pic(),"PixelWidth")==w && (int)Get(pic(),"PixelHeight")==h,"100% "+i,20000);
            zoom.Add(watch.Elapsed.TotalMilliseconds);
            Check(Math.Abs((double)Get(surface,"Zoom")*dpi-1)<0.001,"100% physical zoom");
            SendKey(Key.A);Wait(()=>(bool)Get(surface,"FitMode"),"back to fit");
        }
        using(var p=Process.GetCurrentProcess())Console.WriteLine("FIT {0} first={1:F1} turns={2:F1} ready={3} raster={4} zoom={5} warm={6} cache={7} peak={8}",
            mode,times[0],times.Skip(1).Sum(),hits,sizes.Sum(),String.Join(",",zoom.Select(t=>t.ToString("F1",CultureInfo.InvariantCulture))),warm,
            Get(loader,"CacheBytes"),p.PeakPagedMemorySize64);
    }

    static void PhotoColorRun(Assembly app,string directory,string decoder,bool verify) {
        phase="photo color "+decoder;
        var cube=app.GetType("BlinkView.DisplayCube");
        if(cube!=null)Set(cube,"CacheDirectory",Path.Combine(Directory.GetParent(directory).FullName,"tables-"+app.GetName().Version));
        var gpu=app.GetType("BlinkView.Decoder").GetField("UseGpu",Members);
        gpu.SetValue(null,decoder=="gpu");
        string file=Path.Combine(directory,"01.jpg");
        // Record only scalar observations and the existing GPU timing text.
        // Never retain a Picture or change the cache during the timed walk.
        bool trace=Environment.GetEnvironmentVariable("BLINK_TEST_PHOTO_STAGES")=="1";
        var traceRows=new List<string>();
        var watch=Stopwatch.StartNew();
        Call(viewer,"OpenPath",file,null,null,false);
        double assigned=-1;
        Action<string> drawn=path=>Wait(()=>{
            if(!Equals(Get(viewer,"presentedPath"),path))return false;
            object current=Get(surface,"Picture");
            if(current==null)return false;
            if(trace&&assigned<0)assigned=watch.Elapsed.TotalMilliseconds;
            return ReferenceEquals(Get(surface,"DrawnPicture"),current);
        },"draw "+path,30000);
        Action<int,double> record=(n,ms)=>{
            if(!trace)return;
            var observed=Get(surface,"Picture");
            var metrics=Get(observed,"Metrics");
            traceRows.Add(String.Format(CultureInfo.InvariantCulture,
                "PHOTO_STAGE n={0} assigned={1:F2} drawn={2:F2} decode={3} detail={4}",n,assigned,ms,
                metrics==null?null:Get(metrics,"DecodeMs"),decoder=="gpu"?
                Convert.ToString(Get(observed,"Detail")).Replace('\n',' ').Replace('\r',' '):""));
            assigned=-1;
        };
        drawn(file);double first=watch.Elapsed.TotalMilliseconds;
        record(1,first);
        var times=new List<double>();
        var prepared=new List<int>();
        for(int n=2;n<=12;n++) {
            string nextPhoto=Path.Combine(directory,n.ToString("00")+".jpg");
            prepared.Add((bool)Call(Get(viewer,"loader"),"PreviewReady",nextPhoto,Get(viewer,"previewEdge"))?1:0);
            watch.Restart();SendKey(Key.Right);drawn(nextPhoto);times.Add(watch.Elapsed.TotalMilliseconds);
            record(n,times[times.Count-1]);
        }
        Console.WriteLine("BENCH {0} {1} {2} first={3:F1} pages={4}",app.GetName().Version,decoder,Get(Get(surface,"Picture"),"Engine"),first,
            String.Join(",",times.Select(t=>t.ToString("F1",CultureInfo.InvariantCulture))));
        var log=(System.Collections.IList)Get(Get(Get(viewer,"loader"),"Diagnostics"),"records");
        Console.WriteLine("photo_hits="+String.Join(",",log.Cast<object>().Select(r=>(bool)Get(r,"CacheHit")?"1":"0")));
        Console.WriteLine("ready_before="+String.Join(",",prepared));
        foreach(var row in traceRows)Console.WriteLine(row);
        if(!verify)return;
        gpu.SetValue(null,decoder=="gpu");
        Check((Get(Get(surface,"Picture"),"Engine").ToString().StartsWith("GPU"))==(decoder=="gpu"),"actual decoder");
        Wait(()=>!((bool)Get(viewer,"awaitingPicture")),"settled");
        bool fused=app.GetType("BlinkView.PhotoDisplay").GetMethod("CubeFor",Members)!=null;
        if(fused&&decoder=="gpu")CheckGpuColorPixels(app,file,Get(app.GetType("BlinkView.PhotoDisplay"),"Standard"));
        SendKey(Key.Home);drawn(file);
        string focus=Path.Combine(directory,"02.jpg");SendKey(Key.Right);drawn(focus);
        var displayType=app.GetType("BlinkView.PhotoDisplay");
        string target=Path.Combine(Directory.GetParent(directory).FullName,"p3.icc"),standard=null;
        object systemResolver=Get(viewer,"ReadMonitorProfile");
        Action<string> setTarget=t=>{
            Set(viewer,"ReadMonitorProfile",new Func<string,string>(device=>t));
            var rendered=new Stopwatch();rendered.Start();Call(viewer,"UpdatePhotoDisplay",true);
            while(rendered.ElapsedMilliseconds<160)Pump();
        };
        setTarget(target);
        var full=ColorPatches((FrameworkElement)surface);
        Check(Math.Abs(full[0]-240)<=3&&Math.Abs(full[3]-252)<=3,"two P3 reds "+String.Join(",",full));
        SendKey(Key.Left);drawn(file);
        SendKey(Key.X);Wait(()=>(int)Get(viewer,"gridSide")>1,"grid");
        Wait(()=>!(bool)Get(viewer,"GridFocusWaiting")&&Call(viewer,"DisplayedGridPath",(int)Call(viewer,"KeyboardGridSingleSlot"),true)!=null,"focused grid entry");
        int slot=(int)Call(viewer,"PageSlot",Array.IndexOf(Files,focus));
        Wait(()=>Equals(Call(viewer,"DisplayedGridPath",slot,true),focus),"adjacent tile to draw");
        Call(viewer,"SetGridFocus",slot,false,false);
        Check((int)Call(viewer,"KeyboardGridSingleSlot")==slot,"Z target is the adjacent photo");
        var cell=(FrameworkElement)Call(viewer,"GridImage",slot);
        Wait(()=>Equals(Call(viewer,"DisplayedGridPath",slot,true),focus)&&Get(cell,"DrawnPicture")!=null,"focused grid photo");
        var grid=ColorPatches(cell);Check(grid.Zip(full,(a,b)=>Math.Abs(a-b)).Max()<=3,"grid P3 samples "+String.Join(",",grid));
        SendKey(Key.Z);Wait(()=>(int)Get(viewer,"gridSide")==1,"Z single view");drawn(focus);var single=ColorPatches((FrameworkElement)surface);
        Check(single.Zip(full,(a,b)=>Math.Abs(a-b)).Max()<=3,"Z changed colors");
        var picture=Get(surface,"Picture");var original=(BitmapSource)Get(picture,"Bitmap");
        var embedded=Get(picture,"SourceProfile");
        Console.WriteLine("ICC embedded="+(embedded!=null)+" display="+Get(viewer,"colorProfilePath")+" format="+original.Format);
        var reference=(BitmapSource)displayType.GetMethod("Convert",Members).Invoke(null,new object[]{original,embedded,null});
        if(fused)CheckPhotoCrop(focus,reference);
        byte[] refPixel=new byte[4];reference.CopyPixels(new Int32Rect(original.PixelWidth*540/1920,original.PixelHeight/2,1,1),refPixel,4,0);
        Console.WriteLine("WIC sRGB reference="+String.Join(",",refPixel));
        setTarget(standard);var narrow=ColorPatches((FrameworkElement)surface);
        Check(narrow[0]>=250&&Math.Abs(narrow[0]-narrow[3])<=3,"sRGB transform "+String.Join(",",narrow));
        setTarget(target);var again=ColorPatches((FrameworkElement)surface);
        Check(again.SequenceEqual(single),"profile round trip");
        Set(viewer,"ReadMonitorProfile",systemResolver);Set(viewer,"colorProfilePath","reload");
        var screens=System.Windows.Forms.Screen.AllScreens;
        foreach(var screen in screens) {
            var windowHelper=new System.Windows.Interop.WindowInteropHelper(viewer);
            var source=PresentationSource.FromVisual(viewer);
            double dpi=source.CompositionTarget.TransformToDevice.M11;
            viewer.Width=480;viewer.Height=360;
            viewer.Left=(screen.Bounds.Left+screen.Bounds.Width/2)/dpi-240;
            viewer.Top=(screen.Bounds.Top+screen.Bounds.Height/2)/dpi-180;
            Wait(()=>System.Windows.Forms.Screen.FromHandle(windowHelper.Handle).DeviceName==screen.DeviceName,"move window");
            Call(viewer,"UpdatePhotoDisplay",true);var settle=Stopwatch.StartNew();while(settle.ElapsedMilliseconds<160)Pump();
            string profile=(string)Get(viewer,"colorProfilePath");
            var physical=ColorPatches((FrameworkElement)surface);
            var expected=(BitmapSource)displayType.GetMethod("Convert",Members).Invoke(null,new object[]{original,embedded,profile==null?null:new ColorContext(new Uri(profile))});
            byte[] px=new byte[4];
            for(int n=0;n<2;n++) {
                expected.CopyPixels(new Int32Rect(original.PixelWidth*(n==0?540:1380)/1920,original.PixelHeight/2,1,1),px,4,0);
                for(int c=0;c<3;c++)Check(Math.Abs(physical[n*3+c]-px[2-c])<=3,"monitor reference pixel");
            }
            Console.WriteLine("DISPLAY "+screen.DeviceName+" "+profile+" RGB "+String.Join(",",physical));
        }
        Console.WriteLine("PASS physical monitors={0} simulated P3={1} sRGB={2} grid/Z matched",screens.Length,String.Join(",",single),String.Join(",",narrow));
    }
    static void DetailReady() {
        Wait(()=>Get(viewer,"detailAnalysis")==null&&Get(viewer,"detailMeasure")==null&&
            Get(viewer,"detailPaint")==null&&
            !(bool)Get(viewer,"detailDirty")&&Get(viewer,"detailTile")!=null,"detail preview");
    }
    static void DetailClick(Button button) {
        Check(button.IsEnabled&&button.IsVisible,"available detail action "+button.Content);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    static Button[] DetailButtons() {
        var panel=(Panel)Get(viewer,"detailResults");
        var buttons=panel.Children.OfType<Button>().ToArray();
        Check(panel.IsVisible&&buttons.Length==8&&buttons.All(b=>b.IsVisible),"eight visible detail choices");
        return buttons;
    }
    static ImageSource[] DetailSamples() {
        return DetailButtons().Select(b=>((Panel)b.Content).Children.OfType<Image>().Single().Source).ToArray();
    }
    static void CheckDetailChoices(Type dll,BitmapSource source,Int32Rect region,bool? expectGray=null) {
        var buttons=DetailButtons();
        var presets=(int[][])Get(viewer,"detailPresets");
        var levels=(int[])Get(viewer,"detailLevels");
        bool variants=dll.GetMethod("AnalyzeVariants")!=null,recipes=dll.GetMethod("AnalyzeRecipes")!=null;
        Check(presets!=null&&presets.Length==8&&levels.Length==(recipes?20:variants?16:10),"detail DLL capabilities");
        var args=new object[]{source,region,CancellationToken.None};
        var gallery=dll.GetMethod("AnalyzeGallery");
        var expected=gallery==null?null:(int[][])gallery.Invoke(null,args);
        bool gray=variants&&((int[][])dll.GetMethod("AnalyzeVariants").Invoke(null,args)).Length==3;
        if(expectGray.HasValue)Check(gray==expectGray.Value,"fixture color signal");
        var available=new[]{true,true,recipes,variants,gray,recipes,true,recipes};
        for(int i=0;i<8;i++) {
            Check(buttons[i].IsEnabled==available[i]&&(presets[i]!=null)==available[i],"detail slot availability "+i);
            if(expected!=null)Check(available[i]?presets[i].SequenceEqual(expected[i]):expected[i]==null,"gallery mapping "+i);
        }
        if(variants&&!gray)Check(Convert.ToString(buttons[4].ToolTip).Contains("色差"),"explain unavailable color");
        // Flat or noisy subjects can legitimately receive zero sharpening.
        for(int i=0;i<levels.Length;i++)
            if(i!=2&&i!=19&&(i<11||i>14))Check(presets[6][i]==presets[0][i],"independent sharpening "+i);
    }
    static void ChooseDetail(int index) {
        DetailClick(DetailButtons()[index]);DetailReady();
        Check(!(bool)Get(viewer,"detailOriginal")&&(int)Get(viewer,"detailMode")==index,"selected result "+index);
    }
    static void CancelDetailGesture() {
        // On the isolated desktop Keyboard.Modifiers can retain a stale Shift.
        // The active detail gesture consumes Escape regardless of modifiers.
        Check((bool)Get(viewer,"detailSelecting")&&Get(viewer,"detailPathActive")!=null,"gesture before Escape");
        DispatchKey(Key.Escape);
    }
    static BitmapSource SaveDetailPng(string path,bool selection) {
        Check(((Button)Get(viewer,"detailSaveButton")).IsEnabled,"detail export ready");
        var saved=(Task)Call(viewer,"SaveDetailResult",path,selection,null);
        Wait(()=>saved.IsCompleted,"detail PNG");saved.GetAwaiter().GetResult();
        return ReadDetailOutput(path);
    }
    static void TestDetailView(string fixtures,bool disabled,bool coordinates=false,bool legacy=false) {
        phase="Detail view";
        string dir=Directory.CreateDirectory(Path.Combine(fixtures,disabled?"disabled":"images")).FullName;
        string path=Path.Combine(dir,"detail.png"),other=Path.Combine(dir,"next.png");
        const int w=360,h=300;
        var bytes=new byte[w*h*4];
        for(int y=0;y<h;y++)for(int x=0;x<w;x++) {
            int i=(y*w+x)*4;
            bytes[i]=(byte)(47+x%17);bytes[i+1]=(byte)(70+y%19);bytes[i+2]=(byte)(67+(x/5)%30);
            if(x>=w*9/10)bytes[i]=bytes[i+1]=bytes[i+2]=(byte)(y<h/2?10:245);
            bytes[i+3]=(byte)(x<10?128:255);
        }
        var frame=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,bytes,w*4);
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(frame));using(var s=File.Create(path))png.Save(s);
        Paint(other,Colors.Red);var original=File.ReadAllBytes(path);
        viewer.Left=12;viewer.Top=12;viewer.Topmost=true;viewer.Activate();
        Open(path,2);Wait(()=>(bool)Get(viewer,"HasPresentedView"),"original presentation");
        Check((bool)Get(viewer,"CanOpenDetailView")==!disabled,"availability");
        if(disabled) {
            Call(viewer,"OpenDetailView",false);Pump();
            Check(Get(viewer,"detailPathActive")==null&&Get(viewer,"detailAnalysis")==null,"disabled plug-in cannot start detail work");
            Console.WriteLine("PASS - installed, disabled plug-in has no image action.");return;
        }
        Action<string> click=name=>DetailClick((Button)Get(viewer,name));
        Call(viewer,"OpenDetailView",true);
        Wait(()=>Get(viewer,"detailSource")!=null,"open directly in pick mode");
        Call(viewer,"UseFullDetailImage");DetailReady();
        Check(Get(viewer,"detailPresets")!=null&&DetailButtons()[1].IsEnabled,"pick to full before first drag");
        click("detailCloseButton");Pump();
        var options=(ContextMenu)Get(viewer,"viewOptionsMenu");options.IsOpen=true;Pump();
        var entry=(MenuItem)Get(viewer,"detailOption");Check(entry.Visibility==Visibility.Visible,"display options entry");
        options.IsOpen=false;entry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Func<BitmapSource> tile=()=>(BitmapSource)Get(viewer,"detailTile");
        DetailReady();
        var dll=Assembly.LoadFrom(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"plugins/detail-view/detail-view.dll")).GetType("BlinkViewPlugins.DetailView");
        bool variants=dll.GetMethod("AnalyzeVariants")!=null;
        Check(legacy||dll.GetMethod("AnalyzeGallery")!=null,"official gallery entry");
        var source=(BitmapSource)Get(viewer,"detailSource");
        var sourceBytes=DetailBytes(source);
        var full=new Int32Rect(0,0,w,h);
        CheckDetailChoices(dll,source,full);
        var sliders=(Slider[])Get(viewer,"detailFilterSliders");
        var saveButton=(Button)Get(viewer,"detailSaveButton");
        var compareButton=(Button)Get(viewer,"detailCompareButton");
        Check((int)Get(viewer,"detailMode")==0&&!(bool)Get(viewer,"detailOriginal")&&
            !saveButton.IsEnabled&&!compareButton.IsEnabled&&DetailBytes(tile()).SequenceEqual(sourceBytes),"neutral on open");
        var clear=(Button)Get(viewer,"detailClearMotion");
        var hint=(TextBlock)Get(viewer,"detailNoiseHint");
        Action<bool> noise=active=>Check(sliders[3].IsEnabled==active&&hint.IsVisible&&
            hint.Text.Contains(active?"顆粒":"失焦"),"noise control and hint "+active);
        noise(false);
        Check(!clear.IsEnabled&&clear.Content.ToString().Contains("清除"),"named clear motion action");
        sliders[0].Value=35;DetailReady();
        Check(!DetailBytes(tile()).SequenceEqual(sourceBytes),"whole-image enhancement");
        var adjusted=DetailBytes(tile());
        ChooseDetail(6);ChooseDetail(0);ChooseDetail(0);
        Check(sliders[0].Value==35&&adjusted.SequenceEqual(DetailBytes(tile()))&&saveButton.IsEnabled,"editable original and repeat click");
        Func<byte[]> visiblePixels=()=>{
            var hostView=(FrameworkElement)surface;
            var shot=new RenderTargetBitmap((int)Math.Ceiling(hostView.ActualWidth),(int)Math.Ceiling(hostView.ActualHeight),96,96,PixelFormats.Pbgra32);
            shot.Render(hostView);return DetailBytes(shot);
        };
        var enhanced=visiblePixels();
        double zoom=(double)Get(surface,"Zoom");var pan=(Vector)Get(surface,"Pan");
        click("detailCompareButton");Pump();
        Check(!visiblePixels().SequenceEqual(enhanced),"original and enhanced view must differ");Check((bool)Get(viewer,"detailOriginal")&&!((Button)Get(viewer,"detailSaveButton")).IsEnabled,"original compare/save guard");
        click("detailCompareButton");Check(!(bool)Get(viewer,"detailOriginal")&&zoom==(double)Get(surface,"Zoom")&&pan==(Vector)Get(surface,"Pan"),"in-place compare");
        Pump();Check(visiblePixels().SequenceEqual(enhanced),"comparison failed to restore rendered pixels");
        click("detailMotionButton");
        Check((bool)Get(viewer,"detailDrawingMotion")&&(bool)Get(viewer,"detailSelecting"),"start motion marking");
        click("detailMotionButton");
        Check(!(bool)Get(viewer,"detailDrawingMotion")&&!(bool)Get(viewer,"detailSelecting")&&
            adjusted.SequenceEqual(DetailBytes(tile())),"cancel marking with same button");
        click("detailMotionButton");CancelDetailGesture();
        Check(!(bool)Get(viewer,"detailSelecting")&&Get(viewer,"detailPathActive")!=null,"escape cancels marking");
        click("detailMotionButton");
        var initialPlacement=(Matrix)Get(viewer,"detailPlacement");
        Action<Point> beginDrag=point=>{
            bool captured=(bool)Call(viewer,"StartDetailDrag",point);
            if(!captured&&coordinates) {
                Check(((Point)Get(viewer,"detailStart")-(Point)Call(viewer,"DetailPoint",point)).Length<1e-6,"drag start in source pixels");
                // A non-input desktop cannot own the physical mouse. Preserve the
                // real gesture dispatch and geometry, simulate only capture.
                Set(viewer,"detailDragging",true);
            } else Check(captured,"physical drag capture");
        };
        if(coordinates)Console.WriteLine("Coordinates only: physical mouse capture not verified.");
        beginDrag(initialPlacement.Transform(new Point(.4,.4)));
        var motionDrag=(Rect)Call(viewer,"DetailDragBounds",initialPlacement.Transform(new Point(.4+8.0/w,.4)));
        Call(viewer,"FinishDetailPick",motionDrag);DetailReady();
        Check(((Rect)Get(viewer,"detailRegion")).IsEmpty&&Math.Abs(((Vector)Get(viewer,"detailMotion")).Length-8)<1e-6,"full image motion");
        noise(true);
        click("detailMotionButton");click("detailMotionButton");DetailReady();
        Check(Math.Abs(((Vector)Get(viewer,"detailMotion")).Length-8)<1e-6,"cancel redrawing preserves motion");
        click("detailClearMotion");DetailReady();noise(false);
        Check(!clear.IsEnabled&&adjusted.SequenceEqual(DetailBytes(tile())),"clear only motion");
        var commands=(ContextMenu)Call(viewer,"ExchangeMenu",path);
        var regionItem=commands.Items.OfType<MenuItem>().Single(item=>Equals(item.Header,"框選細節區域…"));
        regionItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));Pump();
        var m=(Matrix)Get(viewer,"detailPlacement");var host=(FrameworkElement)surface;
        Point start=m.Transform(new Point(0.30,0.32)),end=m.Transform(new Point(0.67,0.69));
        var picker=(FrameworkElement)Get(viewer,"detailPicker");
        Check(picker.InputHitTest(host.TranslatePoint(start,picker))==picker,"selection layer hit test");
        beginDrag(start);
        var drag=(Rect)Call(viewer,"DetailDragBounds",end);
        Call(viewer,"FinishDetailPick",drag);
        DetailReady();
        Check(!(bool)Get(viewer,"detailSelecting")&&sliders[0].Value==0,"selection clears prior manual adjustment");
        var region=(Int32Rect)Get(viewer,"detailTileRect");
        Check(Math.Abs(region.X-0.30*w)<2&&Math.Abs(region.Y-0.32*h)<2&&Math.Abs(region.Width-0.37*w)<3,"source-aligned drag");
        regionItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));CancelDetailGesture();
        Check(!(bool)Get(viewer,"detailSelecting")&&region==(Int32Rect)Get(viewer,"detailTileRect"),"escape retained prior selection");
        string copy=Path.Combine(fixtures,"copy.png"),cut=Path.Combine(fixtures,"cut.png");
        // Move and resize the previous region directly, outside it the surface still receives pan.
        Action<Point,Point> gesture=(a,b)=>{
            beginDrag(m.Transform(a));
            Call(viewer,"FinishDetailPick",(Rect)Call(viewer,"DetailDragBounds",m.Transform(b)));
        };
        var beforeMove=(Rect)Get(viewer,"detailRegion");
        sliders[0].Value=41;DetailReady();
        var stablePresets=Get(viewer,"detailPresets");
        gesture(new Point(.50,.50),new Point(.50,.50));
        gesture(beforeMove.TopLeft+new Vector(.001,.001),beforeMove.TopLeft+new Vector(.001,.001));
        Check(beforeMove==(Rect)Get(viewer,"detailRegion")&&Get(viewer,"detailPresets")==stablePresets&&
            sliders[0].Value==41,"click on ROI or resize handle does not discard edits");
        gesture(new Point(.45,.45),new Point(.48,.50));
        var moved=(Rect)Get(viewer,"detailRegion");
        Check(Math.Abs(moved.X-beforeMove.X-.03)<1e-6&&Math.Abs(moved.Y-beforeMove.Y-.05)<1e-6&&moved.Size==beforeMove.Size,"move selected region");
        var stale=(CancellationTokenSource)Get(viewer,"detailAnalysis");
        Check(stale!=null&&!saveButton.IsEnabled,"move starts analysis and blocks stale export");
        gesture(moved.BottomRight,new Point(.75,.78));
        Check(stale.IsCancellationRequested&&Get(viewer,"detailAnalysis")!=stale,"resize supersedes pending analysis");
        var resized=(Rect)Get(viewer,"detailRegion");
        Check((resized.BottomRight-new Point(.75,.78)).Length<1e-6&&resized.TopLeft==moved.TopLeft,"resize via handle");
        Check(picker.Visibility==Visibility.Visible&&!(bool)Call(viewer,"HitDetailRegion",m.Transform(new Point(.1,.1))),"persistent region and outside pan");
        DetailReady();region=(Int32Rect)Get(viewer,"detailTileRect");
        CheckDetailChoices(dll,source,region);
        Check(sliders.Take(4).All(s=>s!=null),"three effect sliders and noise suppression");
        Action<int> tune=mode=>{
            for(int j=0;j<3;j++)sliders[j].Value=(mode==3||mode==j)?51+j*7:0;
            Wait(()=>!(bool)Get(viewer,"detailDirty")&&tile()!=null,"slider preview");
        };
        Action<string,Int32Rect,Int32Rect> export=(dest,area,selected)=>{
            Call(viewer,"WriteDetailCopy",path,dest,source,area,selected,Get(viewer,"detailLevels"),Get(viewer,"detailMotion"),0,false,DestinationStamp(dest),CancellationToken.None);
        };
        var singles=new List<byte[]>();
        for(int mode=0;mode<5;mode++) {
            if(mode<=3)tune(mode);
            if(mode==4) {
                click("detailMotionButton");gesture(new Point(.46,.48),new Point(.46+7.0/w,.48+3.0/h));
                Wait(()=>tile()!=null,"motion preview");
                Check(((Vector)Get(viewer,"detailMotion")-new Vector(7,3)).Length<1e-6,"motion in source pixels");
                var first=DetailBytes(tile());sliders[3].Value=80;
                Wait(()=>!(bool)Get(viewer,"detailDirty")&&tile()!=null,"noise slider");
                Check(!DetailBytes(tile()).SequenceEqual(first),"noise suppression");
                click("detailCompareButton");click("detailCompareButton");
            }
            export(copy,full,region);export(cut,region,region);
            var savedFull=ReadDetailOutput(copy);var savedCrop=ReadDetailOutput(cut);
            Check(savedFull.PixelWidth==w&&savedFull.PixelHeight==h&&savedCrop.PixelWidth==region.Width&&savedCrop.PixelHeight==region.Height,"export dimensions");
            var regionBytes=DetailBytes(savedCrop);Check(regionBytes.SequenceEqual(DetailBytes(tile())),"preview vs saved crop");
            if(mode<3)singles.Add(regionBytes);
            if(mode==3)Check(singles.All(single=>!single.SequenceEqual(regionBytes)),"stack differs from individual effects");
            var complete=DetailBytes(savedFull);var renderedArea=DetailBytes(new CroppedBitmap(savedFull,region));
            Check(regionBytes.SequenceEqual(renderedArea),"whole-copy region vs crop");
            for(int y=0;y<h;y++)for(int x=0;x<w;x++)if(x<region.X||y<region.Y||x>=region.X+region.Width||y>=region.Y+region.Height)
                for(int k=0;k<4;k++)Check(complete[4*(y*w+x)+k]==sourceBytes[4*(y*w+x)+k],"outside selection changed");
            export(copy,full,full);
            Check(regionBytes.SequenceEqual(DetailBytes(new CroppedBitmap(ReadDetailOutput(copy),region))),"selection boundary changed effect");
            Check(!regionBytes.SequenceEqual(DetailBytes(new CroppedBitmap(source,region))),"effect did not change any pixels");
        }
        TestMotionRecovery();
        string throughButton=Path.Combine(fixtures,"button.png"),throughCrop=Path.Combine(fixtures,"region.png");
        var saveWhole=(Task)Call(viewer,"SaveDetailResult",throughButton,false,null);Wait(()=>saveWhole.IsCompleted,"save entire image");saveWhole.GetAwaiter().GetResult();
        var savePart=(Task)Call(viewer,"SaveDetailResult",throughCrop,true,null);Wait(()=>savePart.IsCompleted,"save only selection");savePart.GetAwaiter().GetResult();
        Check(ReadDetailOutput(throughButton).PixelWidth==w&&DetailBytes(ReadDetailOutput(throughCrop)).SequenceEqual(DetailBytes(tile())),"default save scope and crop");
        string jpg=Path.Combine(fixtures,"copy.jpg");export(jpg,full,region);
        Check(ReadDetailOutput(jpg).PixelWidth==w,"JPEG copy");
        bool protectedSource=false;
        try{export(path,full,full);}catch(TargetInvocationException e){protectedSource=e.InnerException is IOException;}
        Check(protectedSource&&original.SequenceEqual(File.ReadAllBytes(path)),"original file protection");
        string detailBook=Path.Combine(fixtures,"detail.cbz");
        WriteComic(detailBook,new[]{"photo.png"},original);
        var bookBefore=File.ReadAllBytes(detailBook);
        string member=Path.Combine(detailBook,"photo.png");
        Action<string> saveMember=to=>Call(viewer,"WriteDetailCopy",member,to,source,full,region,Get(viewer,"detailLevels"),Get(viewer,"detailMotion"),0,false,DestinationStamp(to),CancellationToken.None);
        ExpectFileRefusal(()=>saveMember(detailBook),"detail export accepted source CBZ");
        var previous=File.ReadAllBytes(throughButton);
        using(var held=File.Open(throughButton,FileMode.Open,FileAccess.Read,FileShare.Read))
            ExpectFileRefusal(()=>saveMember(throughButton),"detail export replaced locked destination");
        Check(previous.SequenceEqual(File.ReadAllBytes(throughButton))&&bookBefore.SequenceEqual(File.ReadAllBytes(detailBook))&&
            Directory.GetFiles(fixtures,".blinkview-*.tmp").Length==0,"failed detail export changed a file or left staging");
        Console.WriteLine("PASS detail export preserves source CBZ and locked existing output.");
        var auto=(CheckBox)Get(viewer,"detailAutoLevels");
        var settings=(int[])Get(viewer,"detailLevels");
        Action ready=DetailReady;
        Call(viewer,"SetDetailChannel",3);auto.IsChecked=true;ready();
        Check(settings[8]>=40&&settings[9]<=65&&settings[9]>settings[8],"measured blue channel");
        Call(viewer,"SetDetailChannel",1);ready();
        Check(settings[8]>=67&&settings[9]>settings[8],"changing channel refreshes automatic levels");
        Call(viewer,"SetDetailChannel",3);ready();
        sliders[4].Value=40;sliders[5].Value=30;sliders[6].Value=2;ready();
        Check(((Vector)Get(viewer,"detailMotion")).Length==0,"defocus replaces motion");noise(true);
        sliders[8].Value=32;ready();
        Check(auto.IsChecked==false&&settings[8]==32,"manual black point and auto mode");
        Check(((Button)Get(viewer,"detailSaveButton")).Content.ToString().Contains("藍色版"),"channel export label");
        export(cut,region,region);export(copy,full,region);
        var sample=DetailBytes(ReadDetailOutput(cut));
        Check(sample.SequenceEqual(DetailBytes(tile()))&&sample.SequenceEqual(DetailBytes(new CroppedBitmap(ReadDetailOutput(copy),region))),"advanced preview and both PNG scopes");
        Check(sample[0]==sample[1]&&sample[1]==sample[2]&&DetailBytes(ReadDetailOutput(copy))[0]==sourceBytes[0],"mono region and original exterior");
        click("detailCompareButton");click("detailCompareButton");
        var analyze=dll.GetMethod("AnalyzeDetail");
        Func<Int32Rect,int[]> expected=r=>(int[])analyze.Invoke(null,new object[]{source,r,CancellationToken.None});
        var roiPreset=expected(region);var wholePreset=expected(full);
        Check(!wholePreset.SequenceEqual(roiPreset),"fixture distinguishes selection and whole image");
        ChooseDetail(1);
        Check(settings.Take(10).SequenceEqual(roiPreset)&&!auto.IsChecked.Value&&sliders[6].Value==0,"use original ROI, sync sliders, leave deblur off");
        var initial=(int[])settings.Clone();
        var autoPixels=DetailBytes(tile());
        if(variants) {
            ChooseDetail(3);
            byte[] prior=DetailBytes(tile());
            Check(!prior.SequenceEqual(autoPixels),"local candidate");
            sliders[10].Value=40;ready();
            Check(settings[10]==40&&!prior.SequenceEqual(DetailBytes(tile())),"local strength");
            var tuned=DetailBytes(tile());
            var whole=SaveDetailPng(Path.Combine(fixtures,"local.png"),false);
            var crop=SaveDetailPng(Path.Combine(fixtures,"local-crop.png"),true);
            Check(DetailBytes(new CroppedBitmap(whole,region)).SequenceEqual(tuned)&&DetailBytes(crop).SequenceEqual(tuned),"local PNG scopes equal tile");
            ChooseDetail(0);Check(sample.SequenceEqual(DetailBytes(tile())),"original choice keeps manual channel and defocus");
            ChooseDetail(3);Check(tuned.SequenceEqual(DetailBytes(tile())),"choice keeps local tuning");
            ChooseDetail(1);
            Check(autoPixels.SequenceEqual(DetailBytes(tile())),"return to automatic pixels");
        }
        auto.IsChecked=true;ready();
        var savedRange=(int[])settings.Clone();
        click("detailMotionButton");
        gesture(new Point(.4,.4),new Point(.4+7.0/w,.4));ready();
        var dragged=DetailBytes(tile());
        ChooseDetail(6);Check(!auto.IsChecked.Value&&((Vector)Get(viewer,"detailMotion")).Length==0,"independent stretch and motion");
        ChooseDetail(1);Check(auto.IsChecked.Value&&savedRange.SequenceEqual(settings)&&
            Math.Abs(((Vector)Get(viewer,"detailMotion")).Length-7)<1e-6&&dragged.SequenceEqual(DetailBytes(tile())),"motion and auto levels restored");
        click("detailRestoreButton");ready();
        Check(!auto.IsChecked.Value&&((Vector)Get(viewer,"detailMotion")).Length==0&&settings.SequenceEqual(initial)&&
            autoPixels.SequenceEqual(DetailBytes(tile())),"restore current choice and exact pixels");
        click("detailCompareButton");Check((bool)Get(viewer,"detailOriginal"),"auto result compares in place");click("detailCompareButton");
        sliders[4].Value=75;ready();ChooseDetail(1);Check(settings[4]==75,"repeat click retains edits");
        click("detailResetButton");ready();
        Check((int)Get(viewer,"detailMode")==0&&!saveButton.IsEnabled&&!compareButton.IsEnabled&&
            region==(Int32Rect)Get(viewer,"detailTileRect")&&DetailBytes(tile()).SequenceEqual(DetailBytes(new CroppedBitmap(source,region))),"reset to neutral in place");
        ChooseDetail(1);Check(settings.SequenceEqual(initial)&&autoPixels.SequenceEqual(DetailBytes(tile())),"reset also clears inactive edit");
        Console.WriteLine("PASS eight slots, {0} settings, editable original, motion marking and cancel, independent choices, crop analysis replacement, neutral reset.",settings.Length);
        TestAutoDetail();
        TestAdvancedFilters();
        // The rightmost strip has no chroma. A missing choice cannot shift or reuse other slots.
        if(variants)ChooseDetail(4);
        Call(viewer,"BeginDetailPick");Call(viewer,"FinishDetailPick",new Rect(.92,.2,.07,.6));ready();
        CheckDetailChoices(dll,source,(Int32Rect)Get(viewer,"detailTileRect"),false);
        Check(!variants||settings[15]==0&&!sliders[15].IsEnabled,"no stale color axis");
        if(variants)Check((int)Get(viewer,"detailMode")==0,"missing color returns to original");
        ChooseDetail(1);
        Call(viewer,"BeginDetailPick");Call(viewer,"FinishDetailPick",resized);ready();
        Check((int)Get(viewer,"detailMode")==1&&settings.SequenceEqual(initial)&&autoPixels.SequenceEqual(DetailBytes(tile())),"retain available mode on ROI change");
        Check(DetailButtons()[4].IsEnabled==variants,"color availability recovered with the previous region");
        var priorRegion=(Rect)Get(viewer,"detailRegion");
        Call(surface,"SetPercent",800);Set(surface,"Pan",new Vector(-25,12));Call(surface,"Refresh",false);Pump();ready();
        click("detailCompareButton");click("detailCompareButton");
        Check((Rect)Get(viewer,"detailRegion")==priorRegion&&(Vector)Get(surface,"Pan")==new Vector(-25,12)&&Math.Abs((double)Get(surface,"Zoom")*(double)Get(surface,"DeviceScale")-8)<0.0001,
            "zoomed and panned region comparison");
        Call(viewer,"UseFullDetailImage");ready();
        Check(settings.Take(10).SequenceEqual(wholePreset),"auto uses whole image independent of zoom and pan");
        // Leave another analysis pending while changing files. A retired job cannot re-open its gallery.
        Call(viewer,"BeginDetailPick");Call(viewer,"FinishDetailPick",resized);
        var abandoned=(CancellationTokenSource)Get(viewer,"detailAnalysis");
        Call(viewer,"JumpTo",Array.IndexOf(Files,other),true,false,true,true);
        Wait(()=>Current==other&&Get(viewer,"detailPathActive")==null,"new page restores original");
        Check(abandoned!=null&&abandoned.IsCancellationRequested&&Get(viewer,"detailPresets")==null,"no stale candidates after page change");
        if(coordinates) {
            var photo=Path.Combine(fixtures,"detail-real","sample.png");
            if(File.Exists(photo))TestDetailPhoto(fixtures,photo,dll);
        }
        Console.WriteLine("PASS - display and context actions, selection hit testing, in-place comparison, cancellation, page reset, stacked effects, automatic and manual endpoints, RGB channels, chroma/luma denoise, motion and disk deconvolution, region move/resize, pixel-identical PNG ROI/full output and halo edges, JPEG, alpha, original file protection.");
    }

    static void TestDetailPhoto(string fixtures,string photo,Type dll) {
        phase="Real detail photo";
        var before=File.ReadAllBytes(photo);
        Open(photo,1);Wait(()=>(bool)Get(viewer,"HasPresentedView"),"real photo");
        Call(surface,"SetPercent",300);Call(surface,"Refresh",false);Pump();
        var clock=Stopwatch.StartNew();
        Call(viewer,"OpenDetailView",false);
        DetailReady();
        double ms=clock.Elapsed.TotalMilliseconds;
        var source=(BitmapSource)Get(viewer,"detailSource");
        var sliders=(Slider[])Get(viewer,"detailFilterSliders");
        var levels=(int[])Get(viewer,"detailLevels");
        bool gray=levels.Length>=16;
        CheckDetailChoices(dll,source,new Int32Rect(0,0,source.PixelWidth,source.PixelHeight),gray);
        Check((int)Get(viewer,"detailMode")==0&&!((Button)Get(viewer,"detailSaveButton")).IsEnabled,"new image starts neutral");
        var pan=(Vector)Get(surface,"Pan");double zoom=(double)Get(surface,"Zoom");
        ChooseDetail(gray?4:1);
        var pixels=DetailBytes((BitmapSource)Get(viewer,"detailTile"));
        if(gray) {
            Check(!((Button)Get(viewer,"detailChannelButton")).IsEnabled&&!sliders[1].IsEnabled,"gray disables RGB and saturation");
            for(int i=0;i<pixels.Length;i+=4)Check(pixels[i]==pixels[i+1]&&pixels[i]==pixels[i+2],"gray");
        }
        var rect=(Int32Rect)Get(viewer,"detailTileRect");
        var copy=SaveDetailPng(Path.Combine(fixtures,gray?"real-gray.png":"real-smart.png"),false);
        Check(DetailBytes(new CroppedBitmap(copy,rect)).SequenceEqual(pixels),"real export");
        if(levels.Length==20)TestDetailRecipes(fixtures,source,rect,pixels,dll.GetMethod("AnalyzeGallery")!=null);
        Check(pan==(Vector)Get(surface,"Pan")&&zoom==(double)Get(surface,"Zoom")&&before.SequenceEqual(File.ReadAllBytes(photo)),"real viewport and source preserved");
        var scroll=(ScrollViewer)Get(viewer,"detailShelf");
        var shelf=(FrameworkElement)Get(viewer,"detailDock");
        var panel=(Panel)Get(viewer,"detailResults");
        var close=(Button)Get(viewer,"detailCloseButton");
        var compare=(Button)Get(viewer,"detailCompareButton");
        foreach(int width in new[]{980,560}) {
            viewer.Width=width;viewer.Height=width==980?940:610;scroll.ScrollToTop();viewer.UpdateLayout();Pump();
            var buttons=DetailButtons();
            for(int i=0;i<buttons.Length;i++) {
                var button=buttons[i];
                var point=button.TranslatePoint(new Point(),panel);
                Check(point.X>=0&&point.Y>=0&&point.X+button.ActualWidth<=panel.ActualWidth+1&&
                    point.Y+button.ActualHeight<=panel.ActualHeight+1&&button.ActualWidth>0&&button.ActualHeight>0,"slot in pane "+i);
                Check((int)((point.X+button.ActualWidth/2)*4/panel.ActualWidth)==i%4&&
                    (int)((point.Y+button.ActualHeight/2)*2/panel.ActualHeight)==i/4,"4 by 2 choice layout "+i);
            }
            var position=compare.TranslatePoint(new Point(),shelf);
            var corner=close.TranslatePoint(new Point(),shelf);
            double right=shelf.ActualWidth-corner.X-close.ActualWidth;
            Check(close.IsVisible&&corner.Y>=0&&right>=-1&&right<24,"close on right");
            DetailScreenshot(shelf,Path.Combine(fixtures,"shelf-"+width+".png"));
            DetailScreenshot(panel,Path.Combine(fixtures,"choices-"+width+".png"));
            scroll.ScrollToEnd();viewer.UpdateLayout();Pump();
            var bottom=sliders[3];
            var last=bottom.TranslatePoint(new Point(),shelf);
            Check(last.Y>=0&&last.Y+bottom.ActualHeight<=shelf.ActualHeight+1,"reach last control");
            Check(compare.TranslatePoint(new Point(),shelf)==position&&position.Y>=0&&close.TranslatePoint(new Point(),shelf)==corner,"pinned comparison and close");
            Check(scroll.ScrollableWidth==0&&bottom.ActualWidth>=60,"slider fits pane");
            DetailScreenshot(shelf,Path.Combine(fixtures,"deblur-"+width+".png"));
        }
        var region=new Rect(.1,.15,.7,.7);
        Call(viewer,"BeginDetailPick");Call(viewer,"FinishDetailPick",region);DetailReady();
        CheckDetailChoices(dll,source,(Int32Rect)Call(viewer,"DetailPixels",region,source));
        int selected=gray?(DetailButtons()[4].IsEnabled?4:0):1;
        Check((int)Get(viewer,"detailMode")==selected&&levels.SequenceEqual(((int[][])Get(viewer,"detailPresets"))[selected]),"ROI refreshes active preset");
        Call(viewer,"UseFullDetailImage");
        var pending=(CancellationTokenSource)Get(viewer,"detailAnalysis");
        Check(pending!=null,"analysis started before close");
        DetailClick(close);Pump();
        Check(pending.IsCancellationRequested&&Get(viewer,"detailPresets")==null&&Get(viewer,"detailSource")==null&&!shelf.IsVisible,"close while analyzing");
        Console.WriteLine("PASS real {0}x{1} open to neutral tile and previews {2:F1} ms, 300%, {3} export, 980/560 layout, ROI refresh, close.",source.PixelWidth,source.PixelHeight,ms,gray?"gray":"smart");
    }
    static void DetailScreenshot(FrameworkElement pane,string path) {
        var shot=new RenderTargetBitmap((int)Math.Ceiling(pane.ActualWidth),(int)Math.Ceiling(pane.ActualHeight),96,96,PixelFormats.Pbgra32);
        var preview=new DrawingVisual();
        using(var dc=preview.RenderOpen())
            dc.DrawRectangle(new VisualBrush(pane),null,new Rect(0,0,pane.ActualWidth,pane.ActualHeight));
        shot.Render(preview);
        Check(DetailBytes(shot).Count(x=>x!=0)>shot.PixelWidth*shot.PixelHeight,"visible "+Path.GetFileName(path));
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(shot));
        using(var s=File.Create(path))png.Save(s);
    }

    static void TestDetailRecipes(string fixtures,BitmapSource source,Int32Rect rect,byte[] grayPixels,bool gallery) {
        var levels=(int[])Get(viewer,"detailLevels");
        var sliders=(Slider[])Get(viewer,"detailFilterSliders");
        var invert=(CheckBox)Get(viewer,"detailInvert");
        var rgb=(Button)Get(viewer,"detailChannelButton");
        var stretch=(CheckBox)Get(viewer,"detailAutoLevels");
        Func<byte[]> pixels=()=>DetailBytes((BitmapSource)Get(viewer,"detailTile"));
        Action<string> click=name=>{DetailClick((Button)Get(viewer,name));DetailReady();};
        Action<int[],byte[],string> verify=(expected,image,label)=>{
            Check(levels.SequenceEqual(expected)&&invert.IsChecked==(levels[17]==1),label+" settings");
            for(int i=0;i<sliders.Length;i++)if(sliders[i]!=null)
                Check(sliders[i].Value==levels[i],label+" slider "+i);
            Check(rect==(Int32Rect)Get(viewer,"detailTileRect")&&pixels().SequenceEqual(image),label+" pixels");
        };
        var originals=(int[][])Get(viewer,"detailPresets");
        var samples=DetailSamples();
        Check(samples.All(s=>s!=null),"eight initial thumbnails");
        var gray=(int[])levels.Clone();
        Check(gray[19]==2&&gray[15]>0&&!stretch.IsEnabled&&sliders[10].IsEnabled,"gray allows local contrast");
        foreach(int i in new[]{0,1,2,3,4,5,6,8,9,10,15,16,18})Check(sliders[i].IsVisible,"visible slider "+i);
        sliders[10].Value=34;sliders[15].Value=46;sliders[16].Value=142;sliders[18].Value=-14;
        sliders[2].Value=21;invert.IsChecked=true;DetailReady();
        var tunedGray=(int[])levels.Clone();var tunedGrayPixels=pixels();
        Check(levels[10]==34&&levels[15]==46&&levels[16]==142&&levels[18]==-14&&levels[2]==21&&
            levels[17]==1&&!grayPixels.SequenceEqual(tunedGrayPixels),"gray edits");
        var saved=SaveDetailPng(Path.Combine(fixtures,"real-tuned.png"),false);
        Check(DetailBytes(new CroppedBitmap(saved,rect)).SequenceEqual(tunedGrayPixels),"combined controls in export");

        ChooseDetail(2);
        Check(levels[19]==3&&rgb.IsEnabled&&stretch.IsEnabled&&sliders[1].IsEnabled,"RGB controls on shadows");
        var shadows=(int[])levels.Clone();var shadowPixels=pixels();
        sliders[16].Value=167;sliders[18].Value=16;sliders[5].Value=29;DetailReady();
        var tunedShadows=(int[])levels.Clone();var tunedShadowPixels=pixels();
        Check(levels[16]==167&&levels[18]==16&&levels[5]==29&&levels[17]==0&&!tunedShadowPixels.SequenceEqual(shadowPixels),"shadow edits");
        ChooseDetail(0);Check(!((Button)Get(viewer,"detailSaveButton")).IsEnabled,"original blocks export");
        ChooseDetail(4);verify(tunedGray,tunedGrayPixels,"return to gray");
        ChooseDetail(4);verify(tunedGray,tunedGrayPixels,"repeat current gray");
        click("detailCompareButton");
        Check((bool)Get(viewer,"detailOriginal")&&(int)Get(viewer,"detailMode")==4&&!((Button)Get(viewer,"detailSaveButton")).IsEnabled,"temporary original");
        click("detailCompareButton");verify(tunedGray,tunedGrayPixels,"gray compare");
        click("detailRestoreButton");verify(gray,grayPixels,"restore gray only");
        ChooseDetail(2);verify(tunedShadows,tunedShadowPixels,"preserved shadow edits");
        Check(DetailSamples().SequenceEqual(samples),"edits preserve initial thumbnail sources");
        click("detailResetButton");
        verify(originals[0],DetailBytes(new CroppedBitmap(source,rect)),"reset all");
        Check((int)Get(viewer,"detailMode")==0&&sliders[15].IsEnabled&&Get(viewer,"detailPresets")==originals&&
            DetailSamples().SequenceEqual(samples),"reset retains gallery and measured axis");
        ChooseDetail(2);verify(shadows,shadowPixels,"reset shadow edits");
        int[] ids={0,0,3,1,2,4,gallery?6:0,5};
        for(int i=0;i<originals.Length;i++) {
            ChooseDetail(i);
            Check(originals[i].SequenceEqual(levels)&&levels[19]==ids[i]&&invert.IsChecked==(levels[17]==1),"recipe parameters "+i);
            for(int j=0;j<sliders.Length;j++)if(sliders[j]!=null)
                Check(sliders[j].Value==levels[j],"candidate "+i+" slider "+j);
        }
        Check(levels[4]>0&&levels[5]>0,"denoise result");
        ChooseDetail(0);
        sliders[15].Value=gray[15];DetailReady();
        Check(levels.Skip(11).Take(5).SequenceEqual(gray.Skip(11).Take(5))&&pixels().SequenceEqual(grayPixels)&&
            !rgb.IsEnabled&&!stretch.IsEnabled&&!sliders[1].IsEnabled&&sliders[10].IsEnabled,"manual color axis and controls");
        sliders[15].Value=0;DetailReady();
        Check(rgb.IsEnabled&&stretch.IsEnabled&&sliders[1].IsEnabled,"RGB restored at zero separation");
        ChooseDetail(4);
        Console.WriteLine("PASS eight recipes, independent gray and shadow edits, stable thumbnails, compare, restore, reset, manual axis, texture, sharpening, denoise and combined export.");
    }

    static void TestAutoDetail() {
        var dll=Assembly.LoadFrom(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"plugins/detail-view/detail-view.dll"));
        var type=dll.GetType("BlinkViewPlugins.DetailView");
        var analyze=type.GetMethod("AnalyzeDetail");var render=type.GetMethod("RenderAdvanced");
        const int w=80,h=40;
        var data=new byte[w*h*4];var area=new Int32Rect(0,0,w,h);
        Func<BitmapSource> image=()=>BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,data,w*4);
        Func<Int32Rect,int[]> run=r=>(int[])analyze.Invoke(null,new object[]{image(),r,CancellationToken.None});
        Func<int[],byte[]> draw=s=>DetailBytes((BitmapSource)render.Invoke(null,new object[]{image(),area,area,s,0d,0d,CancellationToken.None}));
        for(int y=0;y<h;y++)for(int x=0;x<w;x++) {
            int i=4*(w*y+x);
            bool ink=x==33||x==36;
            data[i]=(byte)(ink?145:125);data[i+1]=(byte)(ink?98:100);data[i+2]=100;data[i+3]=255;
        }
        var p=run(area);
        Check(p[7]==3&&p[9]-p[8]<255&&p[4]==0&&p[6]==0,"select clean blue strokes");
        var pixels=draw(p);int row=4*w*10;
        Check(pixels[row+4*33]-pixels[row+4*34]>20&&pixels[row+4*36]==pixels[row+4*33],"two strokes stand apart");
        for(int x=0;x<w;x++)Check(pixels[row+4*x]==pixels[row+4*(x==33||x==36?33:34)],"spurious contours");
        var flat=run(new Int32Rect(5,5,12,9));
        Check(flat[7]==0&&flat[8]==0&&flat[9]==255&&flat[4]==0,"flat crop stays neutral");
        for(int i=0;i<data.Length;i+=4) {
            int x=(i/4)%w;
            data[i]=data[i+1]=data[i+2]=(byte)(x>=28&&x<=34?26:21);
        }
        p=run(area);pixels=draw(p);
        Check(p[7]==0&&pixels[row+4*29]-pixels[row+4*15]>5,"dark faint line benefits from luminance stretch");
        var random=new Random(1957);
        for(int i=0;i<data.Length;i+=4) {
            int n=random.Next(-20,21);
            data[i]=(byte)(105+n);data[i+1]=(byte)(105-(int)Math.Round(n*19/183.0));data[i+2]=105;
        }
        p=run(area);
        Check(p[4]>0&&p[4]<=25&&p[5]==0&&p[6]==0&&p[7]==0&&p[8]==0&&p[9]==255,"chroma grain gets light suppression, no aggressive stretch");
        Check(run(area).SequenceEqual(p),"repeatable original-pixel analysis");
        for(int i=0;i<data.Length;i+=4)data[i]=data[i+1]=data[i+2]=(byte)(120+random.Next(-1,2));
        p=run(area);Check(p[8]==0&&p[9]==255&&p[7]==0,"do not stretch nearly flat gray grain");
        Console.WriteLine("PASS - auto detail distinguishes two faint color strokes, lifts dark lines, keeps flat regions neutral and limits chroma denoise.");
    }

    static void TestAdvancedFilters() {
        var dll=Assembly.LoadFrom(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"plugins/detail-view/detail-view.dll"));
        var type=dll.GetType("BlinkViewPlugins.DetailView");
        var render=type.GetMethod("RenderAdvanced");var measure=type.GetMethod("MeasureLevels");
        const int w=72,h=90;
        var full=new Int32Rect(0,0,w,h);var roi=new Int32Rect(8,10,48,65);
        var settings=new[]{0,0,0,50,0,0,0,0,0,255};
        Func<byte[],BitmapSource> bitmap=p=>BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,p,w*4);
        Func<BitmapSource,Int32Rect,Int32Rect,byte[]> run=(src,output,selected)=>DetailBytes((BitmapSource)render.Invoke(null,new object[]{src,output,selected,settings,0d,0d,CancellationToken.None}));
        var data=new byte[w*h*4];
        for(int y=0;y<h;y++)for(int x=0;x<w;x++) {
            int i=4*(y*w+x);
            data[i]=(byte)(x<32?41:47);data[i+1]=99;data[i+2]=145;data[i+3]=255;
        }
        data[4*(w*11+9)]=255;
        var image=bitmap(data);
        for(int ch=1;ch<=3;ch++) {
            settings[7]=ch;
            var mono=run(image,full,full);
            Check(mono[0]==data[3-ch]&&mono[1]==mono[0]&&mono[2]==mono[0],"channel as grayscale");
        }
        var limits=(int[])measure.Invoke(null,new object[]{image,roi,3,CancellationToken.None});
        Check(limits[0]==41&&limits[1]==47,"selection percentile range ignores hot pixel");
        settings[8]=41;settings[9]=47;
        var stretched=run(image,roi,roi);
        Check(stretched[0]==0&&stretched[4*32]==255,"stretch near-equal blues");
        settings[7]=0;settings[8]=0;settings[9]=255;
        for(int i=0;i<data.Length;i+=4) {
            int sign=((i/4)%w+(i/4)/w)%2==0?1:-1;
            data[i]=(byte)(100+sign*30);data[i+1]=(byte)(100-sign*3);data[i+2]=100;
        }
        settings[4]=85;
        var color=run(bitmap(data),full,full);int mid=4*(w*40+20);
        Check(Math.Abs(color[mid]-color[mid+1])<Math.Abs(data[mid]-data[mid+1]),"chroma noise suppression");
        settings[4]=0;settings[5]=95;
        for(int i=0;i<data.Length;i+=4)data[i]=data[i+1]=data[i+2]=(byte)(100+(((i/4)%w+(i/4)/w)%2)*8);
        var luma=run(bitmap(data),full,full);
        Check(Math.Abs(luma[mid]-luma[mid+4])<Math.Abs(data[mid]-data[mid+4]),"luminance grain suppression");
        settings[5]=0;settings[6]=2;settings[3]=20;
        Func<int,int,int> sharp=(x,y)=>x>=24&&x<=34&&y>20&&y<70?175:65;
        for(int y=0;y<h;y++)for(int x=0;x<w;x++) {
            int sum=0,n=0;
            for(int j=-2;j<=2;j++)for(int i=-2;i<=2;i++)if(i*i+j*j<=4){sum+=sharp(x+i,y+j);n++;}
            int offset=4*(w*y+x);data[offset]=data[offset+1]=data[offset+2]=(byte)(sum/n);
        }
        image=bitmap(data);var restored=run(image,full,full);
        Func<byte[],double> error=p=>Enumerable.Range(0,w*h).Sum(i=>Math.Pow(p[4*i]-sharp(i%w,i/w),2));
        double ratio=error(restored)/error(data);
        Console.WriteLine("2 px disk defocus squared error ratio {0:F3}",ratio);
        Check(ratio<0.95,"disk deconvolution did not improve known blurred edge");
        Check(run(image,roi,full).SequenceEqual(DetailBytes(new CroppedBitmap(bitmap(restored),roi))),"tile and full deconvolution disagree");
    }

    static void TestMotionRecovery() {
        const int w=128,h=12,r=3;
        Func<int,int> signal=x=>x>=40&&x<58?180:65;
        var data=new byte[w*h*4];
        for(int y=0;y<h;y++)for(int x=0;x<w;x++) {
            int sum=0;for(int j=-r;j<=r;j++)sum+=signal(x+j);
            int p=(y*w+x)*4;data[p]=data[p+1]=data[p+2]=(byte)(sum/(2*r+1));data[p+3]=255;
        }
        var image=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,data,w*4);
        var area=new Int32Rect(0,0,w,h);
        var dll=Assembly.LoadFrom(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"plugins/detail-view/detail-view.dll"));
        var render=dll.GetType("BlinkViewPlugins.DetailView").GetMethod("RenderStack");
        Func<double,double,byte[]> run=(dx,dy)=>DetailBytes((BitmapSource)render.Invoke(null,new object[]{image,area,area,0,0,0,dx,dy,50,CancellationToken.None}));
        Check(run(0,0).SequenceEqual(data),"zero settings must be identity");
        Func<byte[],double> error=bytes=>Enumerable.Range(0,w).Sum(x=>Math.Pow(bytes[(5*w+x)*4]-signal(x),2));
        double ratio=error(run(7,0))/error(data);Console.WriteLine("7 px synthetic motion: squared error ratio {0:F3}",ratio);
        Check(ratio<.7,"known horizontal motion must recover an edge");
        Check(run(0,7).SequenceEqual(data),"perpendicular correction must preserve a vertical edge uniform along y");
    }

    static void TestPluginHelp(Assembly app,string colorState) {
        phase="Plug-in explanations";
        app.GetType("BlinkView.I18n").GetMethod("Load",Members).Invoke(null,new object[]{"en"});
        Set(Get(viewer,"settings"),"LastPreferenceTab",9);
        bool colorsInstalled=colorState!="missing";
        bool colorsEnabled=colorState=="enabled";
        Set(Get(viewer,"settings"),"PdfReadingTheme",4);
        Call(viewer,"SyncPdfReadingPalette");
        Check((Get(app.GetType("BlinkView.PdfSource"),"ReadingTheme")!=null)==colorsEnabled,
            "stored iPhone theme did not respect the colors plug-in state");
        Call(viewer,"PopulateMenu",3);
        var manga=((MenuItem[])Get(viewer,"topMenus"))[3];
        Check(!manga.Items.OfType<MenuItem>().Any(item=>Equals(item.Header,"PDF Reading Theme")),
            "Manga should contain only comic layout commands");
        var palette=(MenuItem)Get(viewer,"pdfPaletteOptions");
        Check(palette.Visibility==Visibility.Collapsed,"palette should hide outside a PDF");
        Call(viewer,"UpdatePdfOptionsVisibility",true,false);
        Check((palette.Visibility==Visibility.Visible)==colorsEnabled,
            "reading theme menu did not respect the colors plug-in state");
        Call(viewer,"UpdatePdfTraditional");
        var settingsType=app.GetType("BlinkView.Settings");
        Exception failure=null;
        viewer.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{
            var window=viewer.OwnedWindows.Cast<Window>().FirstOrDefault(w=>w.IsVisible);
            try {
                Check(window!=null,"preferences dialog did not open");
                var body=((Grid)window.Content).Children.OfType<Grid>().Single();
                var page=(StackPanel)body.Children.OfType<ScrollViewer>().Single(c=>c.Visibility==Visibility.Visible).Content;
                var cards=page.Children.OfType<Border>().Select(card=>(StackPanel)card.Child).ToArray();
                Check(cards.Length==6,"expected a card for each known plug-in");
                var expected=new[] {
                    new {Name="PDF Reading Theme",Clue="RGB",Installed=colorsInstalled,Enabled=colorsEnabled},
                    new {Name="PDF Text Processing",Clue="OpenCC",Installed=true,Enabled=true},
                    new {Name="PDF Reading Font",Clue="Windows",Installed=true,Enabled=false},
                    new {Name="Google Translate",Clue="source language automatically",Installed=true,Enabled=true},
                    new {Name="Photo information",Clue="reference",Installed=false,Enabled=false},
                    new {Name="Detail view",Clue="contrast",Installed=false,Enabled=false},
                };
                for(int i=0;i<cards.Length;i++) {
                    var details=cards[i].Children.OfType<TextBlock>().Select(t=>t.Text).ToArray();
                    var box=cards[i].Children.OfType<CheckBox>().Single();
                    var item=expected[i];
                    Check(((TextBlock)box.Content).Text==item.Name,"unexpected plug-in card order at "+item.Name);
                    Check(details.Length>=2&&details.Any(t=>t.Contains(item.Clue)),"description or settings path missing for "+item.Name);
                    Check(box.IsEnabled==item.Installed,"incorrect install state for "+item.Name);
                    Check(box.IsChecked==item.Enabled,"incorrect startup preference for "+item.Name);
                    Check(details.Contains("Not installed")==!item.Installed,"missing install label for "+item.Name);
                }
            } catch(Exception ex) {failure=ex;}
            finally {if(window!=null)window.Close();}
        }));
        try {
            Set(settingsType,"Temporary",false);
            Call(viewer,"Preferences",9);
        } finally {Set(settingsType,"Temporary",true);}
        if(failure!=null)throw failure;
        Console.WriteLine("PASS - six plug-in descriptions and PDF colors state: "+colorState+".");
    }

    static void TestPublicCards(Assembly app) {
        Exception failure=null;
        viewer.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{
            var dialog=viewer.OwnedWindows.Cast<Window>().Single();
            try {
                var grid=((Grid)dialog.Content).Children.OfType<Grid>().Single();
                var page=(StackPanel)grid.Children.OfType<ScrollViewer>().Single(c=>c.Visibility==Visibility.Visible).Content;
                var names=page.Children.OfType<Border>().Select(card=>(StackPanel)card.Child)
                    .Select(panel=>panel.Children.OfType<CheckBox>().First()).Where(b=>b.IsChecked==true)
                    .Select(b=>((TextBlock)b.Content).Text).ToArray();
                foreach(var name in new[]{"Dictionary lookup","Spelling example","Photo file stats"})
                    Check(names.Contains(name),"missing public preference card "+name);
            }catch(Exception ex){failure=ex;}finally{dialog.Close();}
        }));
        Call(viewer,"Preferences",9);
        if(failure!=null)throw failure;
        Console.WriteLine("PASS - three discovered preference cards");
    }
    static void CheckPluginSettings(Assembly app,bool legacy) {
        var type=app.GetType("BlinkView.Settings");
        Set(type,"Temporary",false);
        try {
            var stored=type.GetMethod("Read",Members).Invoke(null,null);
            Check((string)Get(stored,"PdfGoogleTargets")=="fr;en"&&(int)Get(stored,"PdfReadingTheme")==3&&
                (int)Get(stored,"PdfReadingFont")==2,"legacy preferences");
            if(legacy) {
                Check(Convert.ToInt32(Get(stored,"PdfTextDefaultRule"))==2,"legacy rule ID");
                foreach(var name in new[]{"PdfFontPlugin","PdfPalettePlugin","PdfTextPlugin","GoogleTranslationPlugin","PhotoInfoPlugin"})
                    Check((bool)Get(app.GetType("BlinkView."+name),"Available"),"legacy provider "+name);
                Check(Get(app.GetType("BlinkView.DetailViewPlugin"),"Render")!=null,"legacy image renderer");
            } else {
                Check((string)Get(stored,"ExternalTextRule")=="sample-spelling/main"&&Convert.ToInt32(Get(stored,"PdfTextDefaultRule"))>=6,"persistent external rule ID");
                var targets=(Dictionary<string,string>)Get(stored,"PluginTargets");
                Check(targets["sample-lookup/main"]=="ja;ko","namespaced target ordering");
            }
        } finally {Set(type,"Temporary",true);}
        Console.WriteLine("PASS - saved settings and "+(legacy?"six official providers":"stable external IDs"));
    }
    static void MakePhoto(string path,bool changed) {
        bool tiff=Path.GetExtension(path)==".tif";
        var meta=new BitmapMetadata(tiff?"tiff":"jpg");
        string tags=tiff?"/ifd/exif/":"/app1/ifd/exif/";
        Action<int,object> tag=(id,value)=>meta.SetQuery(tags+"{ushort="+id+"}",value);
        tag(40961,(ushort)65535);
        tag(37380,((long)3<<32)|(changed?0L:(long)UInt32.MaxValue));
        tag(34850,(ushort)3);
        tag(41986,(ushort)0);
        tag(37383,(ushort)5);
        tag(37385,(ushort)(changed?1:0));
        if(!changed)tag(41987,(ushort)0);
        tag(33434,((ulong)250<<32)|1);
        tag(33437,((ulong)10<<32)|28);
        tag(34855,(ushort)200);
        tag(37386,((ulong)1<<32)|50);
        tag(41989,(ushort)75);
        var bitmap=BitmapSource.Create(16,16,96,96,PixelFormats.Bgr24,null,new byte[768],48);
        BitmapEncoder encoder=tiff?(BitmapEncoder)new TiffBitmapEncoder():new JpegBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap,null,meta,null));
        using(var stream=File.Create(path))encoder.Save(stream);
    }

    static void TestPhotoInfo(Assembly app,string root,string state) {
        phase="Photo information "+state;
        app.GetType("BlinkView.I18n").GetMethod("Load",Members).Invoke(null,new object[]{"en"});
        var dir=Directory.CreateDirectory(Path.Combine(root,"photos-"+state)).FullName;
        var a=Path.Combine(dir,"01.jpg");
        var b=Path.Combine(dir,"02.jpg");
        var c=Path.Combine(dir,"03.jpg");
        var d=Path.Combine(dir,"04.jpg");
        MakePhoto(a,false);MakePhoto(b,true);if(state=="public")using(var append=File.Open(b,FileMode.Append))append.Write(new byte[256],0,256);File.Copy(a,c);Paint(d,Colors.Red);
        Open(a,4);
        SendKey(Key.I);
        Call(viewer,"RefreshInspectorIfOpen");
        var ticket=Get(viewer,"inspectorVersion");
        Call(viewer,"RefreshInspectorIfOpen");
        Check(Equals(ticket,Get(viewer,"inspectorVersion")),"duplicate read for pending inspector target");
        Func<object> info=()=>Get(viewer,"inspectorCurrentInfo");
        Wait(()=>info()!=null,"read basic photo information");
        var body=(StackPanel)Get(viewer,"inspectorBody");
        Func<Expander> section=()=>body.Children.OfType<Expander>().SingleOrDefault(e=>Equals(e.Header,"Photo information"));
        Check((string)Get(info(),"ColorSpace")=="EXIF 未指定色域","uncalibrated EXIF label");
        var card=(StackPanel)body.Children.OfType<Border>().First().Child;
        Check(card.Children.OfType<Grid>().Single().Children.OfType<TextBox>().Any(t=>t.Text=="EXIF color space unspecified"),"uncalibrated color label in panel");
        if(state!="enabled"&&state!="public") {
            Check(section()==null,"plug-in should be hidden");
            Console.WriteLine("PASS - photo information "+state+"; core color label correct.");return;
        }
        Func<Dictionary<string,string>> values=()=>info()==null?null:(Dictionary<string,string>)Get(info(),"ShootingSettings");
        Func<StackPanel> rows=()=>(StackPanel)section().Content;
        Func<TextBox[]> fields=()=>rows().Children.OfType<TextBox>().ToArray();
        Action<int> button=i=>rows().Children.OfType<WrapPanel>().Single().Children.OfType<Button>().ElementAt(i).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Action<Key,string> flip=(key,file)=>{
            SendKey(key);
            try {Wait(()=>info()!=null&&Equals(Get(info(),"DisplayPath"),file),"navigate to "+Path.GetFileName(file));}
            catch {Console.Error.WriteLine("Requested {0}, selected {1}, inspector {2}, focused {3}, order {4}",file,Current,Get(viewer,"inspectorCurrentPath"),Keyboard.FocusedElement,String.Join(", ",Files.Select(Path.GetFileName)));throw;}
        };
        Check(section()!=null&&!section().IsExpanded&&values()==null,"read before expansion");
        section().IsExpanded=true;
        Wait(()=>values()!=null,"read reference EXIF");
        var reference=values();
        if(state=="public") {
            string key="sample-bytes/main\nEncoded bytes";
            Check(reference[key]==new FileInfo(a).Length.ToString(),"sample reader output");
            button(0);flip(Key.Right,b);Wait(()=>values()!=null,"read next public photo");
            Check(fields().Any(t=>t.Text.Contains("Encoded bytes")&&t.Text.Contains(" → ")),"public baseline difference");
            Call(viewer,"CloseInspector");
            var options=(ContextMenu)Get(viewer,"viewOptionsMenu");options.IsOpen=true;Pump();
            var action=options.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,"Inspect red channel"));
            Check(action.Visibility==Visibility.Visible,"declared image entry hidden");options.IsOpen=false;
            action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Wait(()=>Get(viewer,"detailTile")!=null,"public bitmap tile");
            var tile=(BitmapSource)Get(viewer,"detailTile");
            var gains=(Slider[])Get(viewer,"detailFilterSliders");
            gains[0].Value=20;
            Wait(()=>Get(viewer,"detailTile")!=null&&!ReferenceEquals(tile,Get(viewer,"detailTile")),"redraw with declared slider");
            byte[] pixels=DetailBytes((BitmapSource)Get(viewer,"detailTile"));
            Check(pixels[0]==pixels[1]&&pixels[0]==pixels[2]&&pixels[0]>=20,"custom image effect");
            Console.WriteLine("PASS - public photo comparison and image tool with slider");return;
        }
        Check(reference.Count==11&&reference["曝光補償"]=="-0.333 EV"&&reference["曝光模式"]=="自動"&&reference["曝光程式"]=="A / Av"&&reference["測光模式"]=="多區測光"&&reference["白平衡"]=="自動"&&reference["閃光燈"]=="未觸發"&&reference["快門"]=="1/250 s"&&reference["光圈"]=="f/2.8"&&reference["實際焦距"]=="50 mm"&&reference["35 mm 等效焦距"]=="75 mm"&&reference["ISO"]=="200","encoded shooting settings");
        button(0);
        flip(Key.Right,b);Wait(()=>values()!=null,"read second photo");
        var diff=fields();
        Check(diff.Length==3&&diff.Any(t=>t.Text.Contains("-0.333 EV → 0 EV"))&&diff.Any(t=>t.Text.Contains("Did not fire → Fired"))&&diff.Any(t=>t.Text.Contains(" → Not recorded")&&t.Foreground==Brushes.White),"show only changed values, distinguish missing data");
        flip(Key.Right,c);Wait(()=>values()!=null,"read identical photo");
        Check(fields().Length==0&&rows().Children.OfType<TextBlock>().Any(t=>t.Text=="Shooting settings match"),"identical settings");
        section().IsExpanded=false;
        flip(Key.Right,d);
        Check(!section().IsExpanded&&values()==null,"collapsed while navigating");
        section().IsExpanded=true;Wait(()=>values()!=null,"read untagged photo");
        Check(values().Count==0&&fields().Length==11,"all fields missing");
        SendKey(Key.I);SendKey(Key.I);
        Wait(()=>info()!=null,"reopen photo inspector");
        Check(!section().IsExpanded&&values()==null&&Get(viewer,"photoReference")!=null,"retain reference without reading on reopen");
        section().IsExpanded=true;Wait(()=>values()!=null,"read current photo again");
        button(1);
        Check(fields().Length==0&&Get(viewer,"photoReference")==null,"clear reference");
        var tif=Path.Combine(Directory.CreateDirectory(Path.Combine(root,"photo-tiff")).FullName,"sample.tif");
        MakePhoto(tif,false);Open(tif,1);
        Wait(()=>info()!=null&&Equals(Get(info(),"DisplayPath"),tif)&&values()!=null,"TIFF EXIF");
        Check(reference.All(p=>values().ContainsKey(p.Key)&&values()[p.Key]==p.Value),"TIFF and JPEG settings differ");
        Console.WriteLine("PASS - JPEG/TIFF photo EXIF on demand, same/changed/missing fields while paging, reference and core color-space label.");
    }

    static void TestInspector(Assembly app,string root) {
        phase="Info selection and actions";
        app.GetType("BlinkView.I18n").GetMethod("Load",Members).Invoke(null,new object[]{"en"});
        string folder=Directory.CreateDirectory(Path.Combine(root,"inspector")).FullName;
        string path=Path.Combine(folder,"photo.png");
        Paint(path,Colors.Blue);
        Open(path,1);
        Call(viewer,"ShowImageInspector",path);
        Wait(()=>Get(viewer,"inspectorCurrentInfo")!=null,"image info");
        var info=Get(viewer,"inspectorCurrentInfo");
        Set(info,"HasGps",true);
        Set(info,"Latitude",24.999267);
        Set(info,"Longitude",121.318656);
        Call(viewer,"RenderInspectorContent",info,true);
        viewer.UpdateLayout();
        var body=(StackPanel)Get(viewer,"inspectorBody");
        var meta=(StackPanel)body.Children.OfType<Border>().First().Child;
        var fields=meta.Children.OfType<Grid>().Single().Children.OfType<TextBox>().ToArray();
        Check(fields.Length>=3&&fields.All(box=>box.IsReadOnly&&box.Focusable)&&fields.Any(box=>box.Text==path),
            "metadata values are not selectable");
        var gps=fields.Single(box=>box.Text=="24.999267, 121.318656");
        gps.Focus();
        gps.Select(0,gps.Text.Length);
        Check(gps.SelectedText==gps.Text&&ApplicationCommands.Copy.CanExecute(null,gps),"GPS selection cannot be copied");
        var buttons=meta.Children.OfType<System.Windows.Controls.Primitives.UniformGrid>().Single().Children.OfType<Button>().ToArray();
        Check(buttons.Length==2&&(buttons[0].Content as TextBlock).Text=="Copy Full Path"&&
            (buttons[1].Content as TextBlock).Text=="Open in Google Maps...",
            "expected only the path and Google Maps actions");
        Point a=buttons[0].TranslatePoint(new Point(),meta),b=buttons[1].TranslatePoint(new Point(),meta);
        Check(a.Y==b.Y&&buttons[0].ActualHeight>0&&Math.Abs(buttons[0].ActualHeight-buttons[1].ActualHeight)<0.1,
            "the two actions do not share a row and height");

        phase="Clipboard retry policy";
        var busy=new ExternalException("clipboard temporarily held",unchecked((int)0x800401D0));
        int attempts=0;
        Action retry=()=>{if(++attempts<3)throw busy;};
        var job=(Task<Exception>)Call(viewer,"WriteInspectorClipboardAsync",retry,new Func<bool>(()=>true));
        Check(attempts==1&&!job.IsCompleted,"busy clipboard did not release the UI between tries");
        Wait(()=>job.IsCompleted,"clipboard recovery");
        Check(attempts==3&&job.Result==null,"temporary clipboard lock did not recover");
        var denied=new ExternalException("other write failure",unchecked((int)0x80070005));
        attempts=0;
        var failure=(Task<Exception>)Call(viewer,"WriteInspectorClipboardAsync",
            new Action(()=>{attempts++;throw denied;}),new Func<bool>(()=>true));
        Check(failure.IsCompleted&&failure.Result==denied&&attempts==1,"a non-busy error was retried");
        bool current=true;
        attempts=0;
        var cancelled=(Task<Exception>)Call(viewer,"WriteInspectorClipboardAsync",
            new Action(()=>{attempts++;throw busy;}),new Func<bool>(()=>current));
        current=false;
        Wait(()=>cancelled.IsCompleted,"superseded copy");
        Check(attempts==1,"a superseded clipboard write retried");
        Console.WriteLine("PASS - selectable Info fields, aligned path/maps actions, and asynchronous clipboard retry policy.");
    }

    static readonly Color[] corners = { Colors.Red, Colors.Lime, Colors.Blue, Colors.Yellow };

    static void WritePdfSearchFixture(string path,bool withText,bool chinese=false) {
        const int count=16;
        var objects=new List<string> {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Count 16 /Kids ["+String.Join(" ",Enumerable.Range(0,count).Select(i=>(4+i*2)+" 0 R"))+"] >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"
        };
        for(int i=0;i<count;i++) {
            objects.Add("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 360 520] /Resources << /Font << /F1 3 0 R >> >> /Contents "+(5+i*2)+" 0 R >>");
            string text=i==1?"A needle and another Needle.":i==12?"Late page with one NEEDLE.":"Unrelated material.";
            string contents=withText?"BT /F1 14 Tf 30 "+(i==12?40:430)+" Td ("+text+") Tj ET":"0.2 g 30 70 150 300 re f";
            if(withText&&i==1)contents="BT /F1 14 Tf 30 430 Td (A nee) Tj (dle and another Needle.) Tj ET";
            if(withText&&i==0)contents="BT /F1 14 Tf 30 430 Td (Alpha beta) Tj 0 -30 Td (Zulu) Tj ET "+
                "q 25 0 0 25 100 300 cm BI /W 1 /H 1 /BPC 8 /CS /DeviceRGB /F /ASCIIHexDecode ID FF0000> EI Q";
            if(chinese)contents="BT /F1 18 Tf 30 430 Td <"+(i==0?"00410042":"6C498BED")+"> Tj ET";
            objects.Add("<< /Length "+contents.Length+" >>\nstream\n"+contents+"\nendstream");
        }
        if(chinese) {
            objects[2]="<< /Type /Font /Subtype /Type0 /BaseFont /STSong-Light /Encoding /UniGB-UCS2-H /DescendantFonts [36 0 R] >>";
            objects.Add("<< /Type /Font /Subtype /CIDFontType0 /BaseFont /STSong-Light /CIDSystemInfo << /Registry (Adobe) /Ordering (GB1) /Supplement 4 >> >>");
        }
        using(var file=File.Create(path)) {
            Action<string> write=value=>{var bytes=Encoding.ASCII.GetBytes(value);file.Write(bytes,0,bytes.Length);};
            write("%PDF-1.4\n");
            var offsets=new List<long>();
            foreach(string value in objects) {
                offsets.Add(file.Position);
                write(offsets.Count+" 0 obj\n"+value+"\nendobj\n");
            }
            long xref=file.Position;
            write("xref\n0 "+(offsets.Count+1)+"\n0000000000 65535 f \n");
            foreach(long offset in offsets)write(offset.ToString("D10",CultureInfo.InvariantCulture)+" 00000 n \n");
            write("trailer\n<< /Size "+(offsets.Count+1)+" /Root 1 0 R >>\nstartxref\n"+xref+"\n%%EOF\n");
        }
    }

    static void TestPdfRuntime(Assembly app,string root,string scenario) {
        phase="PDF runtime "+scenario;
        bool strip=scenario=="missing-strip";
        bool missing=scenario=="missing"||strip;
        var plugin=Assembly.LoadFrom(Path.Combine(Path.GetDirectoryName(app.Location),"plugins","pdf-text","pdf-text.dll")).GetType("BlinkViewPlugins.Text");
        // Simulate one missing import in this probe process only. Never touch Windows DLLs.
        if(missing)((string[])Get(plugin,"RuntimeImports"))[2]="BlinkView-Missing-"+Guid.NewGuid().ToString("N")+".dll";
        var status=app.GetType("BlinkView.PdfTextPlugin");
        var dependency=Get(status,"missingRuntime");
        Check(!(bool)Get(dependency,"IsValueCreated"),"startup probed runtime");
        var settings=Get(viewer,"settings");
        Set(settings,"PdfTraditionalEnabled",true);
        Set(settings,"PdfTextDefaultRule",Enum.Parse(app.GetType("BlinkView.PdfTextRule"),"Taiwan"));
        Call(viewer,"ApplyPdfTextRules");
        var file=Path.Combine(root,scenario+".pdf");
        WritePdfSearchFixture(file,true,true);
        int prompts=0;
        bool preferences=false,linkOk=true;
        var timer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(25)};
        timer.Tick+=delegate {
            foreach(Window w in viewer.OwnedWindows.Cast<Window>().Where(x=>x.IsVisible).ToArray()) {
                var link=LogicalControls<Button>(w).FirstOrDefault(b=>b.Name=="PdfRuntimeDownload"&&b.IsVisible);
                if(link==null)continue;
                linkOk&=Equals(link.ToolTip,"https://aka.ms/vc14/vc_redist.x64.exe");
                if(LogicalControls<StackPanel>(w).Any(s=>s.Name=="PdfRuntimeStatus"))preferences=true;
                else prompts++;
                w.Close();
            }
        };
        timer.Start();
        try {
            OpenSearchPdf(file);
            Wait(()=>(bool)Get(viewer,"HasPresentedView"),"first page");
            var loader=Get(viewer,"loader");
            Wait(()=>Call(loader,"GetBestCached",Files[1])!=null,"prefetch",15000);
            Check((bool)Get(dependency,"IsValueCreated"),"prefetch did not attempt Chinese conversion");
            Check(prompts==0,"background work showed a prompt");
            if(strip) {
                Call(viewer,"EnterStripMode");
                Wait(()=>Call(viewer,"StripCurrentPicture")!=null,"continuous first page");
            }
            for(int i=1;i<=3;i++) {
                if(strip)Call(viewer,"StripJumpToIndex",i);
                else Call(viewer,"JumpTo",i,true,false,true,true);
                Wait(()=>Current==Files[i]&&(strip?Call(viewer,"StripCurrentPicture")!=null:(bool)Get(viewer,"HasPresentedView")),"page "+i);
                var pic=strip?Call(viewer,"StripCurrentPicture"):Get(surface,"Picture");
                Check((bool)Get(pic,"PdfHasVisibleText")&&(bool)Get(pic,"PdfMissingRuntime")==missing,"incorrect per-page state");
                if(missing)Wait(()=>prompts>0,"prompt");
                for(int n=0;n<8;n++)Pump();
                Check(prompts==(missing?1:0),"prompt count "+prompts);
            }
            Check((bool)Get(dependency,"Value")==missing,"probe result");
            if(missing) {
                Call(viewer,"Preferences",9);
                Check(preferences&&linkOk,"preferences link");
            } else {
                string result=(string)plugin.GetMethod("ConvertPage",Members).Invoke(null,new object[]{1,"汉语",CancellationToken.None});
                Check(scenario=="normal"?result=="漢語":result==null,"unexpected converter result");
            }
            Console.WriteLine("PASS "+phase+" prompts="+prompts+" preference link="+preferences);
        } finally {timer.Stop();}
    }

    static void OpenSearchPdf(string path) {
        Call(viewer,"OpenPath",path,null,null,false);
        Wait(()=>Current!=null&&Current.StartsWith(path+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)&&
            !(bool)Get(viewer,"scanning")&&!(bool)Get(viewer,"arranging"),"opening PDF",20000);
    }

    static object[] FindPdfText(string query,Action firstResult=null) {
        Call(viewer,"OpenSearch");
        ((TextBox)Get(viewer,"pdfSearchBox")).Text=query;
        Call(viewer,"RunPdfSearch");
        var items=((ListBox)Get(viewer,"pdfSearchResults")).Items;
        if(firstResult!=null) {
            Wait(()=>items.Count>0||Get(viewer,"pdfSearchJob")==null,"first hit",40000);
            if(items.Count>0)firstResult();
        }
        Wait(()=>Get(viewer,"pdfSearchJob")==null,"full-text results",40000);
        return items.Cast<object>().Select(item=>Get(item,"Match")).ToArray();
    }

    static bool DrawsPdfKeywordFrame(FrameworkElement element) {
        int width=(int)element.ActualWidth,height=(int)element.ActualHeight;
        if(width<=0||height<=0)return false;
        var target=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
        target.Render(element);
        var pixels=new byte[width*height*4];
        target.CopyPixels(pixels,width*4,0);
        for(int i=0;i<pixels.Length;i+=4)
            if(pixels[i+2]>=150&&pixels[i+1]>=100&&pixels[i+2]-pixels[i+1]>=30&&pixels[i+1]-pixels[i]>=65)return true;
        return false;
    }

    [DllImport("user32.dll")] static extern bool GetKeyboardState(byte[] state);
    [DllImport("user32.dll")] static extern bool SetKeyboardState(byte[] state);
    static void CheckPdfCopyShortcut(string expected) {
        // Exercise dispatch and the clipboard payload without overwriting desktop data.
        var original=Get(viewer,"writeClipboardText");
        string copied=null;
        var keys=new byte[256];
        Check(GetKeyboardState(keys),"could not read test thread keyboard state");
        try {
            Set(viewer,"writeClipboardText",new Action<IntPtr,string>((owner,text)=>copied=text));
            var ctrl=new byte[256];ctrl[0x11]=ctrl[0xa2]=0x80;
            Check(SetKeyboardState(ctrl)&&Keyboard.Modifiers==ModifierKeys.Control,"could not apply test Ctrl modifier");
            DispatchKey(Key.C);
            Check(copied==expected,"Ctrl+C did not copy the exact multiline text");
        } finally {SetKeyboardState(keys);Set(viewer,"writeClipboardText",original);}
    }

    static void EditTranslationTargets(bool apply,Action<ListBox,ComboBox,Button[]> edit) {
        Exception failure=null;
        viewer.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>{
            var window=viewer.OwnedWindows.Cast<Window>().Single(w=>w.IsVisible);
            try {
                var grid=(Grid)window.Content;
                var page=(StackPanel)grid.Children.OfType<Grid>().Single().Children.OfType<ScrollViewer>().Single(c=>c.Visibility==Visibility.Visible).Content;
                var card=page.Children.OfType<Border>().Select(c=>(StackPanel)c.Child).Single(p=>p.Children.OfType<ListBox>().Any());
                var list=card.Children.OfType<ListBox>().Single();
                var row=card.Children.OfType<WrapPanel>().Single();
                edit(list,row.Children.OfType<ComboBox>().Single(),row.Children.OfType<Button>().ToArray());
                if(apply)grid.Children.OfType<WrapPanel>().Single().Children.OfType<Button>().Single(b=>b.IsDefault)
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            } catch(Exception ex) {failure=ex;}
            finally {if(window.IsVisible)window.Close();}
        }));
        Call(viewer,"Preferences",9);
        if(failure!=null)throw failure;
    }

    [StructLayout(LayoutKind.Sequential)] struct ScreenPoint { public int X,Y; }
    [DllImport("user32.dll")] static extern bool GetCursorPos(out ScreenPoint point);
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x,int y);
    [DllImport("user32.dll")] static extern void mouse_event(uint flags,uint dx,uint dy,uint data,UIntPtr extra);

    static void TestPdfGrab(FrameworkElement host,Point start,Point textPoint) {
        var saved=new ScreenPoint();
        Check(GetCursorPos(out saved),"could not read pointer");
        bool down=false;
        try {
            Action<Point> move=p=>{
                Point screen=host.PointToScreen(p);
                var clock=Stopwatch.StartNew();
                do {
                    Check(SetCursorPos((int)Math.Round(screen.X),(int)Math.Round(screen.Y)),"move test pointer");
                    Pump();
                } while(clock.ElapsedMilliseconds<1200&&(Mouse.GetPosition(host)-p).Length>1.5);
                Check((Mouse.GetPosition(host)-p).Length<=1.5,"pointer could not reach PDF in test window");
            };
            Func<Cursor> cursor=()=>{
                var q=new QueryCursorEventArgs(Mouse.PrimaryDevice,Environment.TickCount){RoutedEvent=Mouse.QueryCursorEvent};
                host.RaiseEvent(q);return q.Cursor;
            };
            move(start);
            Wait(()=>Mouse.DirectlyOver==host,"pointer over "+host.GetType().Name+" at "+start+" (screen "+host.PointToScreen(start)+", actual "+Mouse.GetPosition(host)+", over "+Mouse.DirectlyOver+")",1500);
            Wait(()=>cursor()==Cursors.Arrow,"arrow in "+host.GetType().Name+" at "+start+" actual "+Mouse.GetPosition(host)+" cursor "+cursor()+" active "+Call(viewer,"PdfPointerActive",host),1500);
            mouse_event(2,0,0,0,UIntPtr.Zero);down=true;
            Wait(()=>Get(viewer,"grabCapture")==host,"closed hand on mouse down in "+host.GetType().Name);
            var fist=cursor();
            Check(fist!=null&&fist!=Cursors.Arrow&&fist!=Cursors.Hand&&fist!=Cursors.SizeAll,"closed hand on press");
            move(textPoint);
            Wait(()=>(bool)Get(viewer,"grabMoved"),"PDF movement in "+host.GetType().Name+" (left "+Mouse.LeftButton+", captured "+Mouse.Captured+", grab "+Get(viewer,"grabCapture")+", from "+start+", to "+textPoint+", actual "+Mouse.GetPosition(host)+")",1500);
            Check(cursor()==fist&&Get(viewer,"selectionCapture")==null,"grab changed over text in "+host.GetType().Name);
            move(start);
            mouse_event(4,0,0,0,UIntPtr.Zero);down=false;
            Wait(()=>Get(viewer,"grabCapture")==null&&!host.IsMouseCaptured,"mouse up releases grab");
            Check(cursor()==Cursors.Arrow,"arrow after grab");
        } finally {
            if(down)mouse_event(4,0,0,0,UIntPtr.Zero);
            SetCursorPos(saved.X,saved.Y);Pump();
        }
    }

    static void TestPdfSelection(string root,bool google,bool exerciseMouse,bool publicPlugins=false) {
        phase="PDF page text selection";
        var settings=Get(viewer,"settings");
        viewer.GetType().Assembly.GetType("BlinkView.I18n").GetMethod("Load",Members).Invoke(null,new object[]{"en"});
        Check(((string[])Call(viewer,"TranslationTargets")).SequenceEqual(new[]{"en"}),"first-use UI language");
        var codes=new[]{"zh-TW","en","zh-CN","ja","ko","fr"};
        if(google) {
            EditTranslationTargets(false,(list,choices,buttons)=>{
                list.SelectedIndex=0;buttons[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            });
            Check(Get(settings,"PdfGoogleTargets")==null,"cancelled edit changed targets");
            EditTranslationTargets(true,(list,choices,buttons)=>{
                list.SelectedIndex=0;buttons[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                foreach(string code in codes) {
                    choices.SelectedIndex=choices.Items.Cast<string>().ToList().FindIndex(n=>n.EndsWith("["+code+"]"));
                    Pump();Check(buttons[0].IsEnabled,"could not add "+code);
                    buttons[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(!buttons[0].IsEnabled,"duplicate target enabled");
                }
                buttons[2].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check((string)Get(list.Items[4],"Code")=="fr","move up");
                buttons[3].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            });
            Check(((string[])Call(viewer,"TranslationTargets")).SequenceEqual(codes),"saved order");
        }
        string file=Path.Combine(root,"select.pdf");
        WritePdfSearchFixture(file,true);
        OpenSearchPdf(file);
        Wait(()=>(bool)Get(viewer,"HasPresentedView")&&Get(surface,"DrawnPicture")!=null,"drawing first page");
        Call(viewer,"ShowImageInspector",Files[0]);
        var inspector=(StackPanel)Get(viewer,"inspectorBody");
        Wait(()=>inspector.Children.OfType<Expander>().Any(),"PDF Info text section");
        Check(Equals(inspector.Children.OfType<Expander>().Single().Header,"Page text"),"original PDF info heading");
        foreach(var section in inspector.Children.OfType<Expander>()) {
            var area=(StackPanel)section.Content;
            var actions=area.Children.OfType<WrapPanel>().FirstOrDefault();
            bool ok=google
                ? area.Children.Count==3&&area.Children.OfType<TextBox>().Single().IsReadOnly&&actions!=null&&actions.Children.OfType<Button>().Count()>=2
                : area.Children.Count==3&&area.Children.OfType<TextBox>().Single().IsReadOnly&&area.Children.OfType<Button>().Count()==1;
            Check(ok,google?"PDF Info should contain page text, copy, and web translate actions":"PDF Info should contain page text and copy only");
        }
        Call(viewer,"CloseInspector");
        if(publicPlugins) {
            var families=(string[])viewer.GetType().Assembly.GetType("BlinkView.PdfFontPlugin").GetMethod("Families",Members).Invoke(null,null);
            Check(families.SequenceEqual(new[]{"Arial","Georgia"}),"manifest font provider");
            var themes=new MenuItem();Call(viewer,"PopulatePdfPaletteOptions",themes);
            themes.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,"Night paper")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var apply=(Action<byte[]>)Get(viewer.GetType().Assembly.GetType("BlinkView.PdfSource"),"ReadingTheme");
            var pixels=new byte[]{0,0,0,255,255,255,255,255};apply(pixels);
            Check(pixels.SequenceEqual(new byte[]{221,221,221,255,17,17,17,255}),"manifest palette pixels");
            Call(viewer,"SetPdfReadingTheme",0);
            var rules=new MenuItem();Call(viewer,"PopulatePdfTextRules",rules);
            var rule=rules.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,"Alpha to Bravo"));
            Check(rule.IsEnabled,"discovered PDF text option disabled");
            rule.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Wait(()=>{var pic=Get(surface,"DrawnPicture");return pic!=null&&Get(pic,"PdfReadingPlan")!=null&&
                ((string)Get(Get(pic,"PdfReadingPlan"),"Text")).Contains("Bravo beta");},"drawing public PDF rule");
            Call(viewer,"ShowImageInspector",Files[0]);
            Wait(()=>inspector.Children.OfType<Expander>().SelectMany(e=>((StackPanel)e.Content).Children.OfType<TextBox>()).Any(t=>t.Text.Contains("Bravo beta")),"display text in inspector");
            inspector.Children.OfType<Expander>().First().IsExpanded=true;
            Wait(()=>inspector.Children.OfType<Expander>().SelectMany(e=>((StackPanel)e.Content).Children.OfType<TextBox>()).Any(t=>t.Text.Contains("Alpha beta")),"inspector original text");
            Call(viewer,"CloseInspector");
        }
        if(exerciseMouse) {
            viewer.Topmost=true;viewer.Activate();
            var areaBounds=SystemParameters.WorkArea;
            viewer.Left=areaBounds.Left+8;viewer.Top=areaBounds.Top+8;
            viewer.Width=Math.Min(900,areaBounds.Width-16);viewer.Height=Math.Min(680,areaBounds.Height-16);
        }
        Pump();Call(viewer,"SetFitView",false);Pump();
        foreach(bool strip in new[]{false,true}) {
            var host=(FrameworkElement)(strip?Get(viewer,"stripSurface"):surface);
            if(strip) {
                Call(viewer,"EnterStripMode");
                var displayed=(Dictionary<string,Rect>)Get(viewer,"stripTextPages");
                Wait(()=>displayed.ContainsKey(Files[0]),"drawing continuous page");
            }
            Func<double,double,Point> at=(x,y)=>{
                var point=new Point(x/360,(520-y)/520);
                if(!strip)return ((Matrix)Get(surface,"SelectionToView")).Transform(point);
                var page=((Dictionary<string,Rect>)Get(viewer,"stripTextPages"))[Files[0]];
                return new Point(page.Left+page.Width*point.X,page.Top+page.Height*point.Y);
            };
            Func<Point,Cursor> cursor=p=>(Cursor)Call(viewer,"PdfPointerCursor",host,p);
            var blank=at(130,430);var image=at(110,310);var textPoint=at(34,435);
            Wait(()=>cursor(textPoint)==Cursors.IBeam,"selectable text hover");
            Check(cursor(blank)==Cursors.Arrow&&cursor(image)==Cursors.Arrow,"blank/image must show arrow");
            if(exerciseMouse) {
                TestPdfGrab(host,blank,textPoint);
                TestPdfGrab(host,at(110,310),at(34,435));
            }
            foreach(bool reverse in new[]{false,true}) {
                Point a=at(34,435),b=at(34,405);
                if(reverse){Point swap=a;a=b;b=swap;}
                Wait(()=>cursor(a)==Cursors.IBeam,"I-beam over "+host.GetType().Name+" at "+a);
                BeginTestSelection(host,a,exerciseMouse);
                Check(Get(viewer,"selectionCapture")==host&&cursor(blank)==Cursors.IBeam,"text drag changed to grab");
                Call(viewer,"ExtendPdfSelection",host,b);
                Call(viewer,"EndPdfSelection");
                Check((bool)Call(viewer,"HasPdfSelection"),"missing completed selection");
                string text=(string)Call(Get(viewer,"selectionLayout"),"Selected",Get(viewer,"selectionAnchor"),Get(viewer,"selectionEnd"));
                Check(text.Replace("\r","").Trim()==(publicPlugins?"Bravo beta\nZ":"Alpha beta\nZ"),"wrong cross-line selection: "+text);
                CheckPdfCopyShortcut(text);
                Check((bool)Call(viewer,"TryOpenPdfSelectionMenu",host,a),"right click on selected text did not open its menu");
                var menu=viewer.ContextMenu;
                Check(menu.Items.Count==(google?codes.Length+1:publicPlugins?3:1),"incorrect translation action availability");
                if(publicPlugins) {
                    var launch=Get(viewer,"openTranslationPage");string url=null;
                    try {
                        Set(viewer,"openTranslationPage",new Action<string>(address=>url=address));
                        var item=(MenuItem)menu.Items[2];
                        Check(item.Header.ToString().StartsWith("Look up selection"),"public selection label");
                        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                        Check(url=="https://en.wiktionary.org/w/index.php?search="+Uri.EscapeDataString(text)+"&uselang=fr","public selection dispatch");
                    }finally{Set(viewer,"openTranslationPage",launch);}
                }
                if(google) {
                    var launch=Get(viewer,"openTranslationPage");
                    string opened=null;
                    try {
                        Set(viewer,"openTranslationPage",new Action<string>(address=>opened=address));
                        for(int i=0;i<codes.Length;i++) {
                            var item=(MenuItem)menu.Items[i+1];
                            string name=(string)Call(viewer,"TargetName",codes[i]);
                            Check((string)item.Header=="Translate to "+name,"translation menu label or order");
                            opened=null;item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                            Check(opened!=null&&opened.StartsWith("https://translate.google.com/?sl=auto&tl="+codes[i]+"&op=translate&text=")&&
                                Uri.UnescapeDataString(opened.Substring(opened.IndexOf("&text=")+6))==text,
                                "target, source detection or selected text mismatch");
                        }
                    } finally {Set(viewer,"openTranslationPage",launch);}
                }
                menu.IsOpen=false;
                Call(viewer,"ClearPdfSelection");
            }
        }
        if(google) {
            var launch=Get(viewer,"openTranslationPage");var originalCopy=Get(viewer,"writeClipboardText");
            string opened=null,copied=null,longText=new string('文',5001);
            try {
                Set(viewer,"openTranslationPage",new Action<string>(address=>opened=address));
                Set(viewer,"writeClipboardText",new Action<IntPtr,string>((owner,text)=>copied=text));
                Call(viewer,"TranslatePdfSelection","zh-TW","範例 & # ?");
                Check(opened.EndsWith("&text="+Uri.EscapeDataString("範例 & # ?")),"translation URL encoding");
                Call(viewer,"TranslatePdfSelection","ja",longText);
                Wait(()=>copied==longText&&opened=="https://translate.google.com/?sl=auto&tl=ja&op=translate","long selection fallback");
            } finally {Set(viewer,"openTranslationPage",launch);Set(viewer,"writeClipboardText",originalCopy);}
            EditTranslationTargets(true,(list,choices,buttons)=>{
                while(list.Items.Count>0) {list.SelectedIndex=0;buttons[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
            });
            Check((string)Get(settings,"PdfGoogleTargets")==""&&((string[])Call(viewer,"TranslationTargets")).Length==0,"empty targets restored a default");
        }
        if(publicPlugins) {
            Check(FindPdfText("Alpha").Length==1&&FindPdfText("Bravo").Length==0,"search must use original text");
        }
        Console.WriteLine("PASS - forward and reverse multiline selection in both modes, image/blank pan, translation action "+google);
    }

    [DllImport("user32.dll")] static extern IntPtr GetThreadDesktop(uint thread);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    static extern bool GetUserObjectInformation(IntPtr handle,int index,StringBuilder value,int bytes,out int needed);

    static void BeginTestSelection(FrameworkElement host,Point point,bool requireMouse) {
        if((bool)Call(viewer,"BeginPdfPointer",host,point)) {
            Check(Get(viewer,"selectionCapture")==host&&host.IsMouseCaptured,"selection capture");
            return;
        }
        // Only the isolated desktop may lack a physical input device. A failed
        // gesture on a desktop that CAN capture must still fail the test.
        int needed;
        var name=new StringBuilder(128);
        Check(!requireMouse&&GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()),2,name,256,out needed)&&
              name.ToString().StartsWith("BlinkReader",StringComparison.Ordinal)&&!host.CaptureMouse(),
              "selection capture");
        var hit=new object[]{host,point,null,null,null};
        int at=(int)Call(viewer,"PdfTextAt",hit);
        Check(at>=0&&Get(viewer,"textCursorHost")==host&&hit[4]!=null,"selection hit on isolated desktop");
        Set(viewer,"selectionCapture",host);
        Set(viewer,"selectionPath",hit[2]);Set(viewer,"selectionPlan",hit[3]);Set(viewer,"selectionLayout",hit[4]);
        Set(viewer,"selectionAnchor",at);Set(viewer,"selectionEnd",at);Set(viewer,"selectionStart",point);
        Console.WriteLine("Isolated desktop: simulated pointer capture after text hit. Physical capture not tested.");
    }
    static void CheckRefreshSelection(string word) {
        var host=(FrameworkElement)surface;
        Wait(()=>ReferenceEquals(Get(surface,"Picture"),Get(surface,"DrawnPicture"))&&
            (bool)Get(viewer,"HasPresentedView"),"drawn selection page");
        var placement=(Matrix)Get(surface,"SelectionToView");
        var a=placement.Transform(new Point(34.0/360,85.0/520));
        var b=placement.Transform(new Point(34.0/360,115.0/520));
        Wait(()=>Cursors.IBeam==(Cursor)Call(viewer,"PdfPointerCursor",host,a),"text after refresh");
        BeginTestSelection(host,a,false);
        Call(viewer,"ExtendPdfSelection",host,b);
        Call(viewer,"EndPdfSelection");
        Check((bool)Call(viewer,"HasPdfSelection"),"no selection");
        string text=(string)Call(Get(viewer,"selectionLayout"),"Selected",Get(viewer,"selectionAnchor"),Get(viewer,"selectionEnd"));
        Check(text.Replace("\r","").Trim()==word+" beta\nZ","wrong text after refresh: "+text);
        CheckPdfCopyShortcut(text);
    }

    static void TestPdfRefreshAndRotation(string root) {
        phase="PDF refresh, resume and transformed search";
        Call(viewer,"CloseFileSearch",true);
        var prefs=Get(viewer,"settings");
        object convert=Get(prefs,"PdfTraditionalEnabled"),remember=Get(prefs,"RememberFolder");
        string pdf=Path.Combine(root,"pdf-refresh.pdf");
        WritePdfSearchFixture(pdf,true);
        try {
            Set(prefs,"RememberFolder",false);
            Set(prefs,"PdfTraditionalEnabled",false);
            Call(viewer,"ApplyPdfTextRules");
            OpenSearchPdf(pdf);
            Wait(()=>(bool)Get(viewer,"HasPresentedView")&&Current==Files[0],"first refresh page");
            Check(Get(Get(surface,"Picture"),"PdfReadingPlan")==null,"fixture requires original text");
            Check(FindPdfText("Alpha").Length==1,"original text hit");
            Call(viewer,"ClosePdfSearch",true);
            Wait(()=>Get(viewer,"pdfSearchBoxes")!=null,"original hit geometry");
            var search=Get(viewer,"pdfTextSearch");
            var results=(ListBox)Get(viewer,"pdfSearchResults");
            Action reload=()=>{
                int before=(int)Get(viewer,"openVersion");
                SendKey(Key.F5);
                Wait(()=>!(bool)Get(viewer,"incomingBusy")&&(int)Get(viewer,"openVersion")!=before&&
                    (bool)Get(viewer,"HasPresentedView")&&ReferenceEquals(Get(surface,"Picture"),Get(surface,"DrawnPicture")),
                    "F5 commit and presentation");
            };
            reload();
            Check(ReferenceEquals(search,Get(viewer,"pdfTextSearch"))&&results.Items.Count==1&&
                Get(viewer,"pdfSearchBoxes")!=null,"unchanged rescan lost search");
            CheckRefreshSelection("Alpha");
            Call(viewer,"RefreshIncoming",new[]{pdf+".missing"},null,null);
            Wait(()=>!(bool)Get(viewer,"incomingBusy"),"failed refresh");
            Check((bool)Get(viewer,"oldFilterResults")&&(bool)Call(viewer,"HasPdfSelection")&&
                ReferenceEquals(search,Get(viewer,"pdfTextSearch"))&&results.Items.Count==1,"failed rescan lost active text");

            // Keep the byte count and modification time identical, including the PDF xref offsets.
            var stamp=File.GetLastWriteTimeUtc(pdf);
            var oldPixels=BgraPixels((BitmapSource)Get(Get(surface,"Picture"),"Bitmap"));
            string changed=File.ReadAllText(pdf,Encoding.ASCII).Replace("Alpha beta","Bravo beta");
            File.Move(pdf,pdf+".old");
            File.WriteAllText(pdf,changed,Encoding.ASCII);
            File.SetLastWriteTimeUtc(pdf,stamp);
            reload();
            Check(!(bool)Call(viewer,"HasPdfSelection")&&Get(viewer,"selectionLayout")==null&&
                results.Items.Count==0&&Get(viewer,"pdfSearchBoxes")==null&&Get(viewer,"pdfTextSearch")==null,
                "replacement retained stale selection or search");
            var newPixels=BgraPixels((BitmapSource)Get(Get(surface,"Picture"),"Bitmap"));
            Check(!oldPixels.SequenceEqual(newPixels),"same-time PDF replacement still shows old pixels");
            CheckRefreshSelection("Bravo");
            Call(viewer,"ClearPdfSelection");
            Check(FindPdfText("Bravo").Length==1,"replacement text hit");
            Call(viewer,"ClosePdfSearch",true);
            Wait(()=>Get(viewer,"pdfSearchBoxes")!=null,"new hit geometry");

            // Inject the position a fresh process would read, without writing user history.
            var p=Activator.CreateInstance(viewer.GetType().Assembly.GetType("BlinkView.RecentFolders+ReadingPosition"),true);
            Set(p,"Page",Current);Set(p,"Rotation",90);Set(p,"Flip",true);
            Set(p,"X",0.5);Set(p,"Y",0.5);Set(p,"Width",720.0);
            Set(viewer,"pendingResume",p);
            Set(prefs,"RememberFolder",true);
            Check((bool)Call(viewer,"RestoreSingleReadingPosition"),"resume not applied");
            Set(prefs,"RememberFolder",false);
            Check(((HashSet<string>)Get(viewer,"stripMirrors")).Contains(Current),"lost mirror on resume");
            SendKey(Key.T);
            Wait(()=>!(bool)Get(viewer,"fileBusy")&&(int)Get(surface,"Rotation")==180,"next T after 90 degree resume");
            Call(viewer,"ToggleStripMode");
            var strip=(FrameworkElement)Get(viewer,"stripSurface");
            Call(viewer,"StripSetPhysicalZoom",6.0);
            var pages=(Dictionary<string,Rect>)Get(viewer,"stripTextPages");
            foreach(bool mirrored in new[]{true,false}) {
                if(!mirrored)SendKey(Key.H);
                Check(((HashSet<string>)Get(viewer,"stripMirrors")).Contains(Current)==mirrored,"strip mirror state");
                Call(viewer,"StepPdfSearch",1);
                Wait(()=>{
                    Rect page;
                    var hits=(Rect[])Get(viewer,"pdfSearchBoxes");
                    if(Current!=Files[0]||Get(viewer,"pdfSearchRevealPath")!=null||hits==null||hits.Length==0||
                        !pages.TryGetValue(Current,out page)||page.Height<strip.ActualHeight*2)return false;
                    var hit=hits[0];
                    double x=hit.X+hit.Width/2,y=hit.Y+hit.Height/2;
                    var center=new Point(page.Left+page.Width*(mirrored?x:1-x),page.Top+page.Height*(1-y));
                    return new Rect(strip.RenderSize).Contains(center)&&DrawsPdfKeywordFrame(strip);
                },"rotated strip result visible, mirrored="+mirrored);
            }
            Call(viewer,"ToggleStripMode");
            Console.WriteLine("PASS - PDF unchanged/failed/replaced rescan, fresh copy, resume, rotated and mirrored search");
        } finally {
            Set(prefs,"RememberFolder",remember);
            Set(prefs,"PdfTraditionalEnabled",convert);
            Call(viewer,"ApplyPdfTextRules");
        }
    }

    static void TestPdfSearch(Assembly app,string root,string sample,string handbook) {
        phase="PDF text search and jumps";
        app.GetType("BlinkView.I18n").GetMethod("Load",Members).Invoke(null,new object[]{"en"});
        string pdf=Path.Combine(root,"search.pdf"),noText=Path.Combine(root,"no-text.pdf");
        WritePdfSearchFixture(pdf,true);WritePdfSearchFixture(noText,false);
        OpenSearchPdf(pdf);
        var timer=Stopwatch.StartNew();
        var rows=FindPdfText("needle");
        double cold=timer.Elapsed.TotalMilliseconds;
        Check(rows.Length==2&&(int)Get(rows[0],"Page")==2&&(int)Get(rows[0],"Count")==2&&
            (int)Get(rows[1],"Page")==13&&(int)Get(rows[1],"Count")==1,"wrong pages or occurrence counts");
        Check(((string)Get(rows[0],"Snippet")).Contains("another Needle"),"the snippet altered the source text");
        var list=(ListBox)Get(viewer,"pdfSearchResults");
        Check((string)Get(list.Items[0],"Keyword")=="needle","the snippet highlight did not preserve the keyword's source spelling");
        Call(viewer,"StepPdfSearch",1);
        Check(Current==Files[1],"the first result did not jump to page two");
        Wait(()=>Get(viewer,"pdfSearchBoxes")!=null&&(bool)Get(viewer,"HasPresentedView"),"keyword geometry on the current page");
        var boxes=(Rect[])Get(viewer,"pdfSearchBoxes");
        Check(boxes.Length==2&&boxes.All(box=>box.X>0.10&&box.X<0.55&&box.Y>0.13&&box.Y<0.19&&box.Width>0.08),
            "the two keyword rectangles did not align with the text on the PDF page");
        Check(DrawsPdfKeywordFrame((FrameworkElement)surface),"the single-page canvas did not draw an amber frame");
        SendKey(Key.Escape);
        Check(!(bool)Get(viewer,"PdfSearchOpen")&&Current==Files[1],"Esc did not close just the search panel");
        Check(DrawsPdfKeywordFrame((FrameworkElement)surface),"closing the panel hid the page highlight");
        var pause=Stopwatch.StartNew();
        while(pause.ElapsedMilliseconds<600)Pump();
        bool hitReady=(bool)Call(Get(viewer,"loader"),"PreviewReady",Files[12],Get(viewer,"previewEdge"));
        pause.Restart();
        SendKey(Key.F3);
        Check(Current==Files[12],"F3 did not jump to the next matching page");
        Wait(()=>Equals(Get(viewer,"presentedPath"),Files[12])&&Get(surface,"Picture")!=null&&
            ReferenceEquals(Get(surface,"Picture"),Get(surface,"DrawnPicture")),"F3 page drawn");
        Console.WriteLine("SEARCH_RESULT ready={0} observed_ms={1:F1}",hitReady,pause.Elapsed.TotalMilliseconds);
        if(viewer.GetType().GetField("nextSearchPage",Members)!=null) {
            Check(Get(viewer,"nextSearchPage")==null,"search hint leaked into normal browsing");
            var prefs=Get(viewer,"settings");
            var oldLimit=Get(prefs,"PdfPreloadScreens");
            try {
                Set(viewer,"nextSearchPage",Files[1]);
                Set(prefs,"PdfPreloadScreens",1);
                var plan=(IEnumerable<string>)Call(viewer,"PdfReadingPagesAhead",Current,12,-1);
                Check(plan.SequenceEqual(new[]{Files[1]}),"search must reuse a single permitted lookahead");
                Set(prefs,"PdfPreloadScreens",0);
                Check(!((IEnumerable<string>)Call(viewer,"PdfReadingPagesAhead",Current,12,-1)).Any(),"search warm-up disabled");
            } finally {Set(viewer,"nextSearchPage",null);Set(prefs,"PdfPreloadScreens",oldLimit);}
        }
        Check((bool)Call(viewer,"StepPdfJumpHistory",false)&&Current==Files[1],"jump back did not return to the prior page");
        Check((bool)Call(viewer,"StepPdfJumpHistory",true)&&Current==Files[12],"jump forward did not restore the result page");
        Check((int)Call(viewer,"PdfJumpPageNumber","50%",16)==8&&(int)Call(viewer,"PdfJumpPageNumber","2",16)==2&&
            (int)Call(viewer,"PdfJumpPageNumber","101%",16)==0,"page or percentage input was parsed incorrectly");
        Call(viewer,"ToggleStripMode");
        Check((bool)Get(viewer,"stripMode"),"could not enter strip mode");
        Call(viewer,"JumpToPdfPage",pdf,8);
        Check((bool)Get(viewer,"stripMode")&&Current==Files[7],"percentage target did not jump while keeping strip mode");
        Call(viewer,"StepPdfSearch",-1);
        Check((bool)Get(viewer,"stripMode")&&Current==Files[1],"previous result did not jump in strip mode");
        Call(viewer,"StripSetPhysicalZoom",3.0);
        Call(viewer,"StepPdfSearch",1);
        Wait(()=>Current==Files[12]&&Get(viewer,"pdfSearchBoxes")!=null&&Get(viewer,"pdfSearchRevealPath")==null&&
            Call(viewer,"StripCurrentPicture")!=null,"revealing the result near the bottom of a magnified strip page");
        var strip=(FrameworkElement)Get(viewer,"stripSurface");
        Wait(()=>DrawsPdfKeywordFrame(strip),"the amber frame on the magnified strip canvas");
        Call(viewer,"ToggleStripMode");
        Call(viewer,"SetGridSide",2,null,null,null);
        Call(viewer,"JumpToPdfPage",pdf,13);
        Check((int)Get(viewer,"gridSide")==2&&Current==Files[12],"target did not jump while keeping grid mode");
        Call(viewer,"FitWindow");
        Wait(()=>DrawsPdfKeywordFrame((FrameworkElement)surface),"the amber frame in the selected multi-grid cell");
        Call(viewer,"SetGridSide",1,null,null,null);
        var index=Get(viewer,"pdfTextSearch");
        timer.Restart();
        Check(FindPdfText("\"late page\"").Length==1&&ReferenceEquals(index,Get(viewer,"pdfTextSearch")),"second query did not reuse the document cache");
        double warm=timer.Elapsed.TotalMilliseconds;
        var input=(TextBox)Get(viewer,"pdfSearchBox");
        input.Text="needle";
        Call(viewer,"RunPdfSearch");
        input.Text="\"not in this PDF\"";
        Call(viewer,"RunPdfSearch");
        Wait(()=>Get(viewer,"pdfSearchJob")==null,"replacement query");
        Check(list.Items.Count==0&&Get(viewer,"pdfSearchBoxes")==null,"superseded search published stale results or highlight boxes");
        File.SetLastWriteTimeUtc(pdf,File.GetLastWriteTimeUtc(pdf).AddSeconds(5));
        Check(FindPdfText("needle").Length==2&&!ReferenceEquals(index,Get(viewer,"pdfTextSearch")),"changed PDF reused a stale text cache");
        OpenSearchPdf(noText);
        Check(!(bool)Get(viewer,"PdfSearchOpen")&&list.Items.Count==0,"changing documents kept the old results");
        Check(FindPdfText("needle").Length==0&&((TextBlock)Get(viewer,"pdfSearchStatus")).Text=="This PDF has no extractable text.",
            "a PDF without a text layer did not explain the empty results");
        var byName=(Button)Get(viewer,"pdfSearchByName");
        Check(byName.IsVisible,"no-text PDF filename search action");
        byName.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check((bool)Get(viewer,"FileSearchOpen")&&!(bool)Get(viewer,"PdfSearchOpen"),"switch from PDF text to filename search");
        Console.WriteLine("PASS - PDF search counts and snippets, rendered frames in single and zoomed strip views, cancellation, cache refresh and jumps; {0:F0} ms cold, {1:F0} ms warm (16 pages).",cold,warm);

        TestPdfRefreshAndRotation(root);
        if(!String.IsNullOrEmpty(handbook))TestHandbookKeywordFrames(handbook);

        if(String.IsNullOrEmpty(sample))return;
        phase="PDF search with Traditional Chinese display";
        Set(Get(viewer,"settings"),"PdfTraditionalEnabled",true);
        Call(viewer,"ApplyPdfTextRules");
        Call(viewer,"SetPdfReadingTheme",4);
        OpenSearchPdf(sample);
        Call(viewer,"JumpToPdfPage",sample,2);
        Wait(()=>{
            var picture=Get(surface,"Picture");
            var plan=picture==null?null:Get(picture,"PdfReadingPlan");
            return (bool)Get(viewer,"HasPresentedView")&&plan!=null&&(bool)Get(plan,"IsTextConverted");
        },"Traditional Chinese rendering on page two",25000);
        timer.Restart();
        double firstHit=0;
        var simplified=FindPdfText("\u5c81",()=>firstHit=timer.Elapsed.TotalMilliseconds);
        double originalSearch=timer.Elapsed.TotalMilliseconds;
        var pageTwo=simplified.SingleOrDefault(row=>(int)Get(row,"Page")==2);
        Check(pageTwo!=null&&((string)Get(pageTwo,"Snippet")).Contains("\u5c81"),"the original Simplified Chinese did not match page two");
        Wait(()=>Get(viewer,"pdfSearchBoxes")!=null,"keyword geometry with Traditional Chinese display");
        Check(((Rect[])Get(viewer,"pdfSearchBoxes")).Length>0&&DrawsPdfKeywordFrame((FrameworkElement)surface),
            "source keyword did not draw a frame over the Traditional Chinese display");
        timer.Restart();
        Check(!FindPdfText("\u6b72").Any(row=>(int)Get(row,"Page")==2),"converted display text leaked into the search");
        Console.WriteLine("PASS - real Chinese PDF ({0} pages): original Simplified Chinese matched during Traditional Chinese display; {1:F0} ms first hit, {2:F0} ms full scan, {3:F0} ms repeat query.",
            Files.Length,firstHit,originalSearch,timer.Elapsed.TotalMilliseconds);
    }

    static void TestHandbookKeywordFrames(string handbook) {
        phase="Handbook page 48 keyword frames";
        OpenSearchPdf(handbook);
        var matches=FindPdfText("\u8acb\u5047");
        var row=matches.Single(match=>(int)Get(match,"Page")==48);
        var items=((ListBox)Get(viewer,"pdfSearchResults")).Items;
        Call(viewer,"JumpToPdfSearchResult",items.Cast<object>().Single(item=>ReferenceEquals(Get(item,"Match"),row)));
        Wait(()=>Get(viewer,"pdfSearchBoxes")!=null&&(bool)Get(viewer,"HasPresentedView"),"handbook page 48 frames");
        var boxes=(Rect[])Get(viewer,"pdfSearchBoxes");
        int hits=(int)Get(row,"Count");
        Check(hits>10&&boxes.Length==hits,"each same-line handbook match must have exactly one frame");
        for(int i=0;i<boxes.Length;i++)
            for(int j=0;j<i;j++) {
                var overlap=Rect.Intersect(boxes[i],boxes[j]);
                Check(overlap.IsEmpty||overlap.Width<0.00005||overlap.Height<0.00005,"independent matches overlapped");
            }
        // The first body occurrence starts at x=242.64 pt. The old outer box started at x=237.66 pt and covered the preceding character.
        Check(boxes[1].Left>0.405&&boxes[1].Left<0.410&&boxes[1].Width>0.029&&boxes[1].Width<0.036,
            "the body frame strayed outside the two character advances");
        Wait(()=>DrawsPdfKeywordFrame((FrameworkElement)surface),"readable amber frames on the handbook page");
        Console.WriteLine("PASS - handbook page 48: {0} matches, {1} non-overlapping boxes and tight glyph boundaries.",hits,boxes.Length);
    }
    static readonly int[][] orientationCorners = {
        new[]{0,1,2,3}, new[]{1,0,3,2}, new[]{3,2,1,0}, new[]{2,3,0,1},
        new[]{0,2,1,3}, new[]{2,0,3,1}, new[]{3,1,2,0}, new[]{1,3,0,2}
    };

    static byte[] CornerJpeg(int width,int height,int orientation) {
        var visual=new DrawingVisual();
        using(var draw=visual.RenderOpen()) {
            for(int i=0;i<4;i++)draw.DrawRectangle(new SolidColorBrush(corners[orientationCorners[orientation-1][i]]),null,
                new Rect(i%2*width/2,i/2*height/2,width/2,height/2));
        }
        var image=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
        image.Render(visual);
        var jpeg=new JpegBitmapEncoder {QualityLevel=95};
        jpeg.Frames.Add(BitmapFrame.Create(image));
        using(var buffer=new MemoryStream()) {jpeg.Save(buffer);return buffer.ToArray();}
    }

    static void ExifTag(BinaryWriter tiff,ushort tag,ushort type,int value) {
        tiff.Write(tag);
        tiff.Write(type);
        tiff.Write(1);
        tiff.Write(value);
    }

    static void ThumbnailFixture(string path,int mainWidth,int mainHeight,int mainOrientation,int thumbnailTag,bool upright) {
        bool swap=upright&&mainOrientation>=5;
        byte[] main=CornerJpeg(mainWidth,mainHeight,1);
        byte[] thumb=CornerJpeg(swap?mainHeight:mainWidth,swap?mainWidth:mainHeight,upright?mainOrientation:1);
        using(var exif=new MemoryStream())
        using(var tiff=new BinaryWriter(exif,Encoding.ASCII,true)) {
            tiff.Write((ushort)0x4949);
            tiff.Write((ushort)42);
            tiff.Write(8);
            tiff.Write((ushort)1);
            ExifTag(tiff,0x112,3,mainOrientation);
            tiff.Write(26);
            int count=thumbnailTag==0?2:3;
            tiff.Write((ushort)count);
            if(thumbnailTag!=0)ExifTag(tiff,0x112,3,thumbnailTag);
            ExifTag(tiff,0x201,4,26+2+12*count+4);
            ExifTag(tiff,0x202,4,thumb.Length);
            tiff.Write(0);
            tiff.Write(thumb);
            using(var file=File.Create(path)) {
                int length=(int)exif.Length+8;
                file.Write(main,0,2);
                file.WriteByte(0xFF);file.WriteByte(0xE1);
                file.WriteByte((byte)(length>>8));file.WriteByte((byte)length);
                file.Write(new byte[]{69,120,105,102,0,0},0,6);
                exif.WriteTo(file);
                file.Write(main,2,main.Length-2);
                file.SetLength(2L<<20);
            }
        }
    }

    static void CheckThumbnail(Assembly app,string folder,int width,int height,int orientation,int tag,bool upright,bool expectFast) {
        phase=String.Format(CultureInfo.InvariantCulture,"JPEG {0}x{1} EXIF {2}, thumbnail tag {3}, upright={4}",
            width,height,orientation,tag,upright);
        string path=Path.Combine(folder,"thumbnail.jpg");
        ThumbnailFixture(path,width,height,orientation,tag,upright);
        var args=new object[]{path,320,null};
        bool fast=(bool)app.GetType("BlinkView.RawPreviewDecoder").GetMethod("TryReadJpegGridThumbnail",Members).Invoke(null,args);
        Check(fast==expectFast,"expected fast path="+expectFast+", actual="+fast);
        object picture=fast?args[2]:app.GetType("BlinkView.Decoder").GetMethod("Read",Members).Invoke(null,new object[]{path,320});
        CheckCorners(picture,orientation);
    }

    static void CheckCorners(object picture,int orientation) {
        var result=new FormatConvertedBitmap((BitmapSource)Get(picture,"Bitmap"),PixelFormats.Bgra32,null,0);
        for(int i=0;i<4;i++) {
            int x=(2*(i%2)+1)*result.PixelWidth/4,y=(2*(i/2)+1)*result.PixelHeight/4;
            byte[] pixel=new byte[4];
            result.CopyPixels(new Int32Rect(x,y,1,1),pixel,4,0);
            Color expected=corners[orientationCorners[orientation-1][i]];
            Check(Math.Abs(pixel[2]-expected.R)+Math.Abs(pixel[1]-expected.G)+Math.Abs(pixel[0]-expected.B)<70,
                "decoded thumbnail is in the wrong orientation");
        }
    }

    static void TestJpegThumbnails(Assembly app,string folder) {
        for(int orientation=1;orientation<=8;orientation++) {
            CheckThumbnail(app,folder,320,320,orientation,orientation,false,true);
            CheckThumbnail(app,folder,480,320,orientation,1,true,true);
            CheckThumbnail(app,folder,320,320,orientation,0,false,orientation==1);
            CheckThumbnail(app,folder,480,320,orientation,0,false,orientation==1||orientation>=5);
        }
        Console.WriteLine("PASS - 32 JPEG thumbnail fixtures cover all eight EXIF orientations, explicit metadata and ambiguous fallback.");
    }

    [StructLayout(LayoutKind.Sequential)]
    struct IoCounters {
        public ulong ReadOps,WriteOps,OtherOps,ReadBytes,WriteBytes,OtherBytes;
    }
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool GetProcessIoCounters(IntPtr process,out IoCounters counters);

    static string PixelSignature(object picture) {
        var bitmap=new FormatConvertedBitmap((BitmapSource)Get(picture,"Bitmap"),PixelFormats.Bgra32,null,0);
        int stride=bitmap.PixelWidth*4;
        var pixels=new byte[stride*bitmap.PixelHeight];
        bitmap.CopyPixels(pixels,stride,0);
        using(var sha=System.Security.Cryptography.SHA256.Create())
            return bitmap.PixelWidth+"x"+bitmap.PixelHeight+"/"+Get(picture,"Orientation")+"/"+
                BitConverter.ToString(sha.ComputeHash(pixels)).Replace("-","");
    }

    static long GridGpuCounter(string category,string counter) {
        try {
            string prefix="pid_"+Process.GetCurrentProcess().Id+"_";
            var data=new PerformanceCounterCategory(category).ReadCategory()[counter];
            long total=0;
            foreach(string key in data.Keys)
                if(key.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)&&
                    (category!="GPU Engine"||key.EndsWith("engtype_3D",StringComparison.OrdinalIgnoreCase)))
                    total+=data[key].RawValue;
            return total;
        } catch(Exception e){ Console.WriteLine("counter unavailable "+e.Message);return -1; }
    }
    static void GridScaleProbe(Action<int> dwell) {
        long gpu=GridGpuCounter("GPU Engine","Running Time");
        int fast=0;
        for(int i=0;i<12;i++) {
            Call(viewer,"GridZoomStep",i%2==0?1.05:1/1.05);
            fast=Enumerable.Range(0,36).Count(j=>RenderOptions.GetBitmapScalingMode((DependencyObject)Call(viewer,"GridImage",j))==BitmapScalingMode.Linear);
            dwell(16);
        }
        dwell(240);
        int settled=Enumerable.Range(0,36).Count(j=>RenderOptions.GetBitmapScalingMode((DependencyObject)Call(viewer,"GridImage",j))==BitmapScalingMode.Fant);
        long end=GridGpuCounter("GPU Engine","Running Time");
        Console.WriteLine("ZOOM linear={0} settled={1} gpu3Dms={2:F1} dedicatedMiB={3}",fast,settled,
            gpu<0||end<0?-1:(end-gpu)/10000.0,GridGpuCounter("GPU Process Memory","Dedicated Usage")>>20);
        if(viewer.GetType().GetField("gridResize",Members)!=null)Check(fast==36,"synchronized fast sampling");
        Check(settled==36,"all cells restored final sampling");
        Call(viewer,"FitWindow");dwell(150);
    }
    // Compare decoded inputs at identical on-screen sizes. Keep reference decoding
    // out of the timed process. This tests sampling, not the monitor's ICC profile.
    static byte[] SampleGrid(BitmapSource bitmap,int width,int height) {
        var v=new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(v,BitmapScalingMode.Fant);
        using(var dc=v.RenderOpen())dc.DrawImage(bitmap,new Rect(0,0,width,height));
        var target=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
        target.Render(v);
        var bytes=new byte[width*height*4];
        target.CopyPixels(bytes,width*4,0);
        return bytes;
    }
    static void MeasureGridLevels(Assembly app,string folder,string mode) {
        phase="grid-levels";
        var paths=Directory.GetFiles(folder,"*.jpg").OrderBy(p=>p,StringComparer.OrdinalIgnoreCase).ToArray();
        Check(paths.Length==216,"expected 216 numbered photos");
        var settings=Get(viewer,"settings");
        // Keep speculative full-size single previews from masking the actual
        // grid rasters while measuring sampling error. Timings use Balanced.
        int policy=mode=="quality"?1:0;
        Set(settings,"RememberFolder",false);Set(settings,"CacheMiB",4096);Set(settings,"ResourceMode",policy);
        bool software=Environment.GetEnvironmentVariable("BV_GRID_SOFTWARE")=="1";
        Set(app.GetType("BlinkView.Decoder"),"UseGpu",!software);
        var process=Process.GetCurrentProcess();
        Console.WriteLine("LEVELS {0} tier={1} mode={2} software={3}",app.GetName().Version,RenderCapability.Tier>>16,mode,software);
        Action<int> dwell=ms=>{var t=Stopwatch.StartNew();while(t.ElapsedMilliseconds<ms)Pump();};
        Call(viewer,"SetGridSide",6,0,null,null);
        var sw=Stopwatch.StartNew();
        Call(viewer,"OpenPath",folder,false,null,false);
        Wait(()=>!(bool)Get(viewer,"scanning")&&!(bool)Get(viewer,"arranging")&&Files.Length==paths.Length,"scan",30000);
        var loader=Get(viewer,"loader");
        Call(loader,"SetResources",policy,2,4096L<<20);
        Action<string,int,int> measure=(name,start,side)=>{
            int edge=(int)Get(viewer,"GridEdge"),cells=side*side;
            long first=-1,all=-1;
            Wait(()=>{
                if((int)Get(viewer,"PageStart")!=start)return false;
                int visible=0,sharp=0;
                for(int i=0;i<cells;i++) {
                    if((string)Call(viewer,"DisplayedGridPath",i,true)!=paths[start+i])continue;
                    var img=Call(viewer,"GridImage",i);
                    var p=Get(img,"DrawnPicture");
                    if(p==null||p!=Get(img,"Picture"))continue;
                    visible++;
                    if((int)Get(p,"PixelWidth")>=Math.Min(3840,edge)-1)sharp++;
                }
                if(visible>0&&first<0)first=sw.ElapsedMilliseconds;
                if(visible==cells&&all<0)all=sw.ElapsedMilliseconds;
                return sharp==cells;
            },name+" "+side+" edge="+edge,20000);
            Console.WriteLine("{0} {1} {2} {3} {4} {5} {6}",name,side,edge,first,all,sw.ElapsedMilliseconds,(long)Get(loader,"CacheBytes")>>20);
        };
        measure("INIT",0,6);dwell(250);
        if(mode!="quality") {
            foreach(int d in new[]{1,-1})for(int i=1;i<=5;i++){
                sw.Restart();Call(viewer,"BrowseGridPage",d);measure(d==1?"FWD":"BACK",36*(d==1?i:5-i),6);dwell(180);
            }
        }
        var samples=new List<Action>();
        foreach(int side in new[]{6,5,4,3,6}) {
            if((int)Get(viewer,"gridSide")!=side){
                int overlap=Math.Min(side,(int)Get(viewer,"gridSide"));
                var before=Enumerable.Range(0,overlap*overlap).Select(i=>Get(Call(viewer,"GridImage",i),"DrawnPicture")).ToArray();
                sw.Restart();Call(viewer,"SetGridSide",side,0,null,null);
                measure("SWITCH",0,side);
                Console.WriteLine("REUSE {0} {1} {2}",side,before.Where((p,i)=>p==Get(Call(viewer,"GridImage",i),"DrawnPicture")).Count(),before.Length);
                dwell(100);
            }
            if(mode=="quality") {
                for(int i=0;i<3;i++){
                    var img=Call(viewer,"GridImage",i);
                    var p=Get(img,"DrawnPicture");
                    var b=(BitmapSource)Get(p,"Bitmap");
                    int w=(int)Math.Round(3840*(double)Get(img,"Zoom")*(double)Get(img,"DeviceScale"));
                    int h=(int)Math.Round(w*2400.0/3840);
                    int slot=i;
                    samples.Add(delegate {
                        var reference=BitmapFrame.Create(new Uri(paths[slot]),BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.OnLoad);
                        var a=SampleGrid(b,w,h);var r=SampleGrid(reference,w,h);
                        long diff=0;
                        for(int j=0;j<a.Length;j++)if(j%4!=3)diff+=Math.Abs(a[j]-r[j]);
                        Console.WriteLine("MAE {0} {1} {2} {3} {4:F4} {5}",side,slot,w,b.PixelWidth,diff/(3.0*w*h),Get(p,"Engine"));
                    });
                }
            }
        }
        foreach(int slot in new[]{17,35}) {
            Call(viewer,"SetGridFocus",slot,false,false);if(slot==35)dwell(250);
            sw.Restart();SendKey(Key.Z);
            Wait(()=>(int)Get(viewer,"gridSide")==1&&Current==paths[slot]&&Get(surface,"DrawnPicture")!=null&&
                Get(surface,"DrawnPicture")==Get(surface,"Picture")&&!((bool)Get(viewer,"awaitingPicture"))&&
                (int)Get(Get(surface,"Picture"),"PixelWidth")>=Math.Min(3840,Math.Floor(3840*(double)Get(surface,"Zoom")*(double)Get(surface,"DeviceScale")))-1,"single",20000);
            Console.WriteLine("OPEN {0} {1} {2}",slot,sw.ElapsedMilliseconds,Get(Get(surface,"Picture"),"PixelWidth"));
            if(mode=="quality")Console.WriteLine("SIGNATURE {0} {1}",slot,PixelSignature(Get(surface,"Picture")));
            sw.Restart();SendKey(Key.Z);measure("RETURN",0,6);
            Check((string)Call(viewer,"FocusedPicture")==paths[slot],"Z focus");
            dwell(100);
        }
        if(mode=="quality"){
            GridScaleProbe(dwell);
            viewer.WindowState=WindowState.Normal;
            double width=viewer.ActualWidth,height=viewer.ActualHeight;
            int changes=0,prev=(int)Get(viewer,"GridEdge");
            foreach(double factor in new[]{.9,.75,.6,.45,.55,.7,.8,1.0}) {
                viewer.Width=width*factor;viewer.Height=height*factor;
                viewer.UpdateLayout();Pump();
                int edge=(int)Get(viewer,"GridEdge");
                if(edge!=prev)changes++;
                prev=edge;
            }
            dwell(260);sw.Restart();measure("RESIZE",0,6);
            Console.WriteLine("RESIZE liveChanges={0}",changes);
            int normal=(int)Get(viewer,"GridEdge");
            viewer.Width=width*.55;viewer.Height=height*.55;
            Wait(()=>(int)Get(viewer,"GridEdge")<normal,"resize down");
            sw.Restart();measure("SMALL",0,6);
            viewer.Width=width;viewer.Height=height;
            Wait(()=>(int)Get(viewer,"GridEdge")==normal,"resize restore");
            sw.Restart();measure("RESTORED",0,6);
            foreach(var sample in samples)sample();
        }
        process.Refresh();
        Console.WriteLine("PASS LEVELS peakMiB={0} wsMiB={1} cpuMs={2:F0}",process.PeakPagedMemorySize64>>20,process.PeakWorkingSet64>>20,process.TotalProcessorTime.TotalMilliseconds);
    }
    // Probe the real grid on a separate desktop. PreviewReady never touches the LRU.
    static void MeasureGridHistory(Assembly app,string folder) {
        string levels=Environment.GetEnvironmentVariable("BV_GRID_LEVELS");
        if(!String.IsNullOrEmpty(levels)){MeasureGridLevels(app,folder,levels);return;}
        phase="grid-history";
        const int cells=36,pages=28;
        int mib=Int32.Parse(Environment.GetEnvironmentVariable("BV_GRID_TEST_MIB")??"256");
        var paths=Directory.GetFiles(folder,"*.jpg").OrderBy(p=>p,StringComparer.OrdinalIgnoreCase).ToArray();
        Check(paths.Length==cells*pages,"expected 1008 numbered photos");
        var settings=Get(viewer,"settings");
        Set(settings,"RememberFolder",false);Set(settings,"CacheMiB",mib);Set(settings,"ResourceMode",0);
        Set(app.GetType("BlinkView.Decoder"),"UseGpu",false);
        Call(viewer,"SetGridSide",6,0,null,null);
        Call(viewer,"OpenPath",folder,false,null,false);
        Wait(()=>!(bool)Get(viewer,"scanning")&&!(bool)Get(viewer,"arranging")&&
            ((string[])Get(viewer,"files")).Length==paths.Length&&(bool)Get(viewer,"PagePresented"),"initial grid",60000);
        var loader=Get(viewer,"loader");
        Call(loader,"SetResources",0,2,(long)mib<<20);
        int edge=(int)Get(viewer,"GridEdge");
        Action<int> dwell=ms=>{var t=Stopwatch.StartNew();while(t.ElapsedMilliseconds<ms)Pump();};
        Action<int> drawn=page=>Wait(()=>{
            if((int)Get(viewer,"PageStart")!=page*cells)return false;
            for(int i=0;i<cells;i++)
                if((string)Call(viewer,"DisplayedGridPath",i,true)!=paths[page*cells+i])return false;
            return true;
        },"grid page "+page,30000);
        drawn(0);dwell(500);
        Console.WriteLine("GRID version={0} edge={1} budget={2} mode={3}",app.GetName().Version,edge,
            (long)Get(loader,"CacheBudget")>>20,Get(loader,"resourceMode"));
        foreach(int direction in new[]{1,-1}) {
            for(int step=1;step<pages;step++) {
                int page=direction==1?step:pages-1-step,hits=0;
                for(int i=0;i<cells;i++)if((bool)Call(loader,"PreviewReady",paths[cells*page+i],edge))hits++;
                var t=Stopwatch.StartNew();
                Call(viewer,"BrowseGridPage",direction);drawn(page);t.Stop();
                Console.WriteLine("PAGE {0} {1} {2} {3} {4} {5}",direction,page,hits,t.ElapsedMilliseconds,
                    (long)Get(loader,"CacheBytes")>>20,(long)Get(loader,"CacheBudget")>>20);
                dwell(direction==1?450:100);
            }
        }
        Call(viewer,"SetGridFocus",35,false,false);dwell(250);
        bool ready=(bool)Call(loader,"PreviewReady",paths[35],Get(viewer,"previewEdge"));
        var z=Stopwatch.StartNew();SendKey(Key.Z);
        try {
        Wait(()=>(int)Get(viewer,"gridSide")==1&&Current==paths[35]&&Get(surface,"DrawnPicture")!=null&&
            Get(surface,"DrawnPicture")==Get(surface,"Picture")&&(int)Get(Get(surface,"Picture"),"PixelWidth")>edge,"Z detail");
        } catch {Console.WriteLine("Z failure side={0} current={1} ready={2} error={3} focus={4}",Get(viewer,"gridSide"),Current,ready,Get(loader,"LastPreloadError"),Get(viewer,"focusPath"));throw;}
        long open=z.ElapsedMilliseconds;
        z.Restart();SendKey(Key.Z);drawn(0);
        Check((string)Call(viewer,"FocusedPicture")==paths[35],"focus after Z");
        Console.WriteLine("PASS GRID Z ready={0} open={1} return={2} peakMiB={3}",ready,open,z.ElapsedMilliseconds,
            Process.GetCurrentProcess().PeakPagedMemorySize64>>20);
        Call(viewer,"SetGridFocus",17,false,false);
        SendKey(Key.Z);
        Wait(()=>(int)Get(viewer,"gridSide")==1&&Current==paths[17]&&Get(surface,"DrawnPicture")!=null&&
            Get(surface,"DrawnPicture")==Get(surface,"Picture")&&(int)Get(Get(surface,"Picture"),"PixelWidth")>edge,"immediate Z detail");
        SendKey(Key.Z);drawn(0);
        Check((string)Call(viewer,"FocusedPicture")==paths[17],"immediate Z focus");
        Console.WriteLine("PASS immediate Z");
    }

    static void MeasureRawGrid(Assembly app,string folder) {
        phase="RAW grid";
        string[] paths=Directory.GetFiles(folder).OrderBy(p=>p,StringComparer.OrdinalIgnoreCase).ToArray();
        Check(paths.Length==36,"expected 36 numbered RAW files");
        Set(app.GetType("BlinkView.Decoder"),"UseGpu",false);
        Call(viewer,"SetGridSide",6,0,null,null);
        int frames=0;
        EventHandler warm=delegate {frames++;};
        CompositionTarget.Rendering+=warm;
        try {Wait(()=>frames>=3,"ready window");} finally {CompositionTarget.Rendering-=warm;}
        AppDomain.MonitoringIsEnabled=true;
        var domain=AppDomain.CurrentDomain;
        using(var process=Process.GetCurrentProcess()) {
            long first=-1,filled=-1,bytes=0;
            IoCounters before,after;
            Check(GetProcessIoCounters(process.Handle,out before),"initial I/O");
            long initial=domain.MonitoringTotalAllocatedMemorySize;
            var watch=Stopwatch.StartNew();
            Call(viewer,"OpenPath",folder,false,null,false);
            Wait(delegate {
                int drawn=0;
                for(int slot=0;slot<36;slot++)
                    if((string)Call(viewer,"DisplayedGridPath",slot,true)==paths[slot])drawn++;
                if(drawn>0 && first<0)first=watch.ElapsedMilliseconds;
                if(drawn==36 && filled<0) {
                    filled=watch.ElapsedMilliseconds;
                    bytes=domain.MonitoringTotalAllocatedMemorySize-initial;
                }
                return filled>=0;
            },"36 WPF-drawn RAW cells",60000);
            Check(GetProcessIoCounters(process.Handle,out after),"final I/O");
            Console.WriteLine("GRID edge={0} first_ms={1} filled_ms={2} read_bytes={3} managed_bytes={4}",
                Get(viewer,"GridEdge"),first,filled,after.ReadBytes-before.ReadBytes,bytes);
            process.Refresh();
            Console.WriteLine("GRID_MEMORY peak_working_bytes={0} private_bytes={1} cache_bytes={2}",
                process.PeakWorkingSet64,process.PrivateMemorySize64,Get(Get(viewer,"loader"),"CacheBytes"));
        }
        // Fixture alternates copies of the same NEF and CR2. Verify every displayed bitmap.
        var signatures=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        for(int slot=0;slot<36;slot++) {
            string ext=Path.GetExtension(paths[slot]),expected;
            string signature=PixelSignature(Get(Call(viewer,"GridImage",slot),"DrawnPicture"));
            if(signatures.TryGetValue(ext,out expected))Check(expected==signature,"different pixels at "+slot);
            else {signatures.Add(ext,signature);Console.WriteLine("GRID_PIXELS {0} {1}",ext,signature);}
        }
        Wait(()=>!(bool)Get(viewer,"scanning")&&!(bool)Get(viewer,"arranging")&&(bool)Get(viewer,"PagePresented"),
            "ready grid before keyboard navigation");
        int tileEdge=(int)Get(viewer,"GridEdge");
        bool lateSlots=Environment.GetEnvironmentVariable("BV_TEST_GRID_TAIL")=="1";
        foreach(int slot in lateSlots?new[]{34,35}:new[]{4,5}) {
            Wait(()=>Keyboard.Modifiers==ModifierKeys.None,"unmodified Z");
            Call(viewer,"SetGridFocus",slot,false,false);
            if(lateSlots) {
                var dwell=Stopwatch.StartNew();
                while(dwell.ElapsedMilliseconds<250)Pump();
                Console.WriteLine("FOCUS slot={0} ready={1}",slot,
                    Call(Get(viewer,"loader"),"PreviewReady",paths[slot],Get(viewer,"previewEdge")));
            }
            var zoomClock=Stopwatch.StartNew();
            SendKey(Key.Z);
            try {
                Wait(()=>(int)Get(viewer,"gridSide")==1 && Current==paths[slot] && (bool)Get(viewer,"HasPresentedView") &&
                Get(surface,"DrawnPicture")==Get(surface,"Picture") && Get(surface,"Picture")!=null &&
                (int)Get(Get(surface,"Picture"),"PixelWidth")>tileEdge,"single image detail");
            } catch {
                object pic=Get(surface,"DrawnPicture");
                Console.Error.WriteLine("slot={0} side={1} current={2} detailWidth={3} gridEdge={4}",slot,
                    Get(viewer,"gridSide"),Current,pic==null?null:Get(pic,"PixelWidth"),tileEdge);
                throw;
            }
            zoomClock.Stop();
            Console.WriteLine("SINGLE_PIXELS {0} {1}",Path.GetExtension(paths[slot]),PixelSignature(Get(surface,"Picture")));
            if(Environment.GetEnvironmentVariable("BV_TEST_GRID_INSPECT")=="1") {
                var inspect=Stopwatch.StartNew();
                while(inspect.ElapsedMilliseconds<600)Pump();
            }
            Wait(()=>Keyboard.Modifiers==ModifierKeys.None,"unmodified return Z");
            var backClock=Stopwatch.StartNew();
            SendKey(Key.Z);
            try {
                Wait(()=>(int)Get(viewer,"gridSide")==6 && (int)Get(viewer,"PageStart")==0 &&
                    (string)Call(viewer,"FocusedPicture")==paths[slot] &&
                    (string)Call(viewer,"DisplayedGridPath",slot,true)==paths[slot],"return to drawn focused grid cell");
                backClock.Stop();
                Console.WriteLine("GRID_Z {0} open_ms={1} back_ms={2}",Path.GetExtension(paths[slot]),
                    zoomClock.ElapsedMilliseconds,backClock.ElapsedMilliseconds);
            } catch {
                Console.Error.WriteLine("slot={0} side={1} start={2} current={3} focus={4} drawn={5} modifiers={6}",
                    slot,Get(viewer,"gridSide"),Get(viewer,"PageStart"),Current,Get(viewer,"focusPath"),
                    Call(viewer,"DisplayedGridPath",slot,true),Keyboard.Modifiers);
                throw;
            }
        }
    }

    static void MeasureRawPreview(Assembly app,string[] paths) {
        var tryRead=app.GetType("BlinkView.RawPreviewDecoder").GetMethod("TryRead",Members);
        var allocate=typeof(GC).GetMethod("GetAllocatedBytesForCurrentThread",BindingFlags.Public|BindingFlags.Static);
        var allocated=allocate==null?null:(Func<long>)Delegate.CreateDelegate(typeof(Func<long>),allocate);
        using(var process=Process.GetCurrentProcess()) {
            foreach(string path in paths) {
                phase=Path.GetFileName(path);
                var times=new double[15];
                IoCounters before,after;
                var args=new object[]{path,320,false,null,null};
                Array.Resize(ref args,tryRead.GetParameters().Length);
                var first=Stopwatch.StartNew();
                Check((bool)tryRead.Invoke(null,args),"Could not load RAW preview: "+args[4]);
                first.Stop();
                Check(GetProcessIoCounters(process.Handle,out before),"Could not read process I/O counters.");
                long startBytes=allocated==null?0:allocated();
                var clock=new Stopwatch();
                for(int i=0;i<times.Length;i++) {
                    clock.Restart();
                    Check((bool)tryRead.Invoke(null,args),"Could not load RAW preview: "+args[4]);
                    times[i]=clock.Elapsed.TotalMilliseconds;
                }
                long endBytes=allocated==null?0:allocated();
                Check(GetProcessIoCounters(process.Handle,out after),"Could not read process I/O counters.");
                var picture=args[3];
                Console.WriteLine(String.Format(CultureInfo.InvariantCulture,
                    "RAW\t{0}\tfile {1}\tread/preview {2}\tmanaged/preview {3}\tfirst {4:F1} ms\twarm P95 {5:F1} ms\t{6}x{7}",
                    phase,new FileInfo(path).Length,(after.ReadBytes-before.ReadBytes)/(ulong)times.Length,
                    allocated==null?"unavailable":((endBytes-startBytes)/times.Length).ToString(CultureInfo.InvariantCulture),
                    first.Elapsed.TotalMilliseconds,times.Max(),Get(picture,"PixelWidth"),Get(picture,"PixelHeight")));
            }
        }
    }

    static void CheckIndexedRaw(Assembly app,string folder,string[] samples) {
        var decoder=app.GetType("BlinkView.RawPreviewDecoder");
        var indexed=decoder.GetMethod("TryIndexedPreview",Members);
        if(indexed==null)return; // Keep the timing probe usable with 1337.
        var buffered=decoder.GetMethod("ExtractPreview",Members,null,new[]{
            typeof(byte[]),typeof(int),typeof(byte[]).MakeByRefType(),typeof(int).MakeByRefType()},null);
        foreach(string path in samples) {
            if(!new[]{".nef",".cr2"}.Contains(Path.GetExtension(path),StringComparer.OrdinalIgnoreCase))continue;
            foreach(int edge in new[]{320,640,1024,2048}) {
                object[] disk={path,edge,null,0,0L},memory={File.ReadAllBytes(path),edge,null,0};
                Check((bool)buffered.Invoke(null,memory),"reference JPEG");
                if((bool)indexed.Invoke(null,disk))Check((int)disk[3]==(int)memory[3] &&
                    ((byte[])disk[2]).SequenceEqual((byte[])memory[2]),"JPEG or orientation mismatch");
                Console.WriteLine("RAW_INDEX {0} edge={1} indexed={2} JPEG_bytes={3}",Path.GetFileName(path),edge,
                    disk[2]!=null,((byte[])memory[2]).Length);
            }
        }
        // Include a rotated target even when both real camera samples are landscape.
        byte[] jpeg=CornerJpeg(3072,2048,1);
        Check(jpeg.Length>=32768,"fixture must reach indexed selection threshold");
        string fixture=Path.Combine(folder,"index-check.nef");
        foreach(int orientation in Enumerable.Range(1,8)) {
            using(var w=new BinaryWriter(File.Create(fixture))) {
                w.Write((ushort)0x4949);w.Write((ushort)42);w.Write(8);w.Write((ushort)3);
                ExifTag(w,0x112,3,orientation);ExifTag(w,0x201,4,50);ExifTag(w,0x202,4,jpeg.Length);
                w.Write(0);w.Write(jpeg);
            }
            object[] args={fixture,320,null,0,0L};
            Check((bool)indexed.Invoke(null,args)&&(int)args[3]==orientation,"indexed orientation "+orientation);
            object[] read={fixture,320,false,null,null};
            Array.Resize(ref read,decoder.GetMethod("TryRead",Members).GetParameters().Length);
            Check((bool)decoder.GetMethod("TryRead",Members).Invoke(null,read),"rotate RAW preview");
            CheckCorners(read[3],orientation);
        }
        // Break the IFD chain. The old JPEG scan can still recover the intact payload.
        using(var w=new BinaryWriter(File.OpenWrite(fixture))) {w.BaseStream.Position=4;w.Write(UInt32.MaxValue);}
        object[] probe={fixture,320,null,0,0L},fallback={fixture,320,false,null,null};
        Array.Resize(ref fallback,decoder.GetMethod("TryRead",Members).GetParameters().Length);
        Check(!(bool)indexed.Invoke(null,probe)&&(bool)decoder.GetMethod("TryRead",Members).Invoke(null,fallback),"unindexed fallback");
        CheckCorners(fallback[3],1);
        File.WriteAllBytes(fixture,new byte[]{73,73,42,0,8});
        Check(!(bool)decoder.GetMethod("TryRead",Members).Invoke(null,fallback),"truncated RAW");
        Console.WriteLine("PASS - indexed orientation 1..8, fallback and truncated RAW.");
    }

    static byte[] TinyBitmap(Color color) {
        var pixels=new byte[]{color.B,color.G,color.R,255};
        var bitmap=BitmapSource.Create(1,1,96,96,PixelFormats.Bgra32,null,pixels,4);
        var encoder=new BmpBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using(var stream=new MemoryStream()){encoder.Save(stream);return stream.ToArray();}
    }
    static void WriteComic(string book,string[] names,params byte[][] pictures) {
        using(var file=File.Create(book))
        using(var zip=new ZipArchive(file,ZipArchiveMode.Create)) {
            for(int i=0;i<names.Length;i++)
                using(var output=zip.CreateEntry(names[i],CompressionLevel.NoCompression).Open())
                    output.Write(pictures[i],0,pictures[i].Length);
        }
    }
    static void ExpectFileRefusal(Action action,string message) {
        try {action();}
        catch(TargetInvocationException ex){if(ex.InnerException is IOException)return;throw;}
        Check(false,message);
    }

    delegate bool WindowVisitor(IntPtr window,IntPtr unused);
    [DllImport("kernel32")] static extern uint GetCurrentThreadId();
    [DllImport("user32")] static extern bool EnumThreadWindows(uint thread,WindowVisitor visit,IntPtr unused);
    [DllImport("user32")] static extern bool EnumChildWindows(IntPtr parent,WindowVisitor visit,IntPtr unused);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr window,StringBuilder title,int count);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr window,StringBuilder name,int count);
    [DllImport("user32")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32")] static extern bool IsWindowEnabled(IntPtr window);
    [DllImport("user32")] static extern bool PostMessage(IntPtr window,uint msg,IntPtr wParam,IntPtr lParam);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr window,uint msg,IntPtr wParam,IntPtr lParam);

    static IntPtr FindProbeDialog(uint thread,string title,IntPtr except) {
        IntPtr found=IntPtr.Zero;
        EnumThreadWindows(thread,delegate(IntPtr w,IntPtr unused) {
            var name=new StringBuilder(160);GetWindowText(w,name,name.Capacity);
            if(w==except||!IsWindowVisible(w)||name.ToString()!=title)return true;
            var cls=new StringBuilder(64);GetClassName(w,cls,cls.Capacity);
            if(cls.ToString()!="#32770")return true;
            found=w;return false;
        },IntPtr.Zero);
        return found;
    }
    static void TestSaveDialogCorrection(string source,string root,bool allowOriginal) {
        const string title="BlinkView save dialog regression";
        var dialog=new Microsoft.Win32.SaveFileDialog {Title=title,InitialDirectory=root,DefaultExt=".png",
            Filter="PNG (*.png)|*.png|JPEG (*.jpg)|*.jpg",FileName="unsupported.webp"};
        uint thread=GetCurrentThreadId();
        var driver=Task.Run(delegate {
            IntPtr window=IntPtr.Zero,warning=IntPtr.Zero;
            try {
                if(!SpinWait.SpinUntil(()=> (window=FindProbeDialog(thread,title,IntPtr.Zero))!=IntPtr.Zero,5000))
                    throw new Exception("save dialog did not open");
                PostMessage(window,0x111,(IntPtr)1,IntPtr.Zero);
                if(!SpinWait.SpinUntil(()=> (warning=FindProbeDialog(thread,title,window))!=IntPtr.Zero,5000))
                    throw new Exception("explicit .webp accepted without an error");
                PostMessage(warning,0x10,IntPtr.Zero,IntPtr.Zero);
                Check(SpinWait.SpinUntil(()=>!IsWindowVisible(warning)&&IsWindowEnabled(window),5000),"same save dialog did not return; warning visible "+IsWindowVisible(warning)+", original enabled "+IsWindowEnabled(window));
                IntPtr edit=IntPtr.Zero;
                EnumChildWindows(window,delegate(IntPtr w,IntPtr unused) {
                    var cls=new StringBuilder(64);GetClassName(w,cls,cls.Capacity);
                    if(cls.ToString()!="Edit")return true;
                    var name=new StringBuilder(260);GetWindowText(w,name,name.Capacity);
                    if(!name.ToString().Contains("unsupported"))return true;
                    edit=w;return false;
                },IntPtr.Zero);
                Check(edit!=IntPtr.Zero,"filename field lost rejected name");
                SendMessage(edit,0x00B1,IntPtr.Zero,(IntPtr)(-1)); // EM_SETSEL
                foreach(char ch in "corrected.png")SendMessage(edit,0x0102,(IntPtr)ch,IntPtr.Zero); // WM_CHAR
                var typed=new StringBuilder(100);GetWindowText(edit,typed,typed.Capacity);
                Check(typed.ToString()=="corrected.png","typed filename: "+typed);
                PostMessage(window,0x111,(IntPtr)1,IntPtr.Zero);
                Check(SpinWait.SpinUntil(()=>!IsWindowVisible(window),5000),"save dialog did not accept corrected name");
            } catch {
                warning=FindProbeDialog(thread,title,window);
                if(warning!=IntPtr.Zero)PostMessage(warning,0x10,IntPtr.Zero,IntPtr.Zero);
                if(window!=IntPtr.Zero)PostMessage(window,0x10,IntPtr.Zero,IntPtr.Zero);
                throw;
            }
        });
        object[] args={dialog,source,allowOriginal,null};
        bool accepted=(bool)Call(viewer,"ChooseImageCopyPath",args);
        Wait(()=>driver.IsCompleted,"finish save dialog check");
        driver.GetAwaiter().GetResult();
        Check(accepted&&Path.GetFileName(dialog.FileName)=="corrected.png","corrected name was not accepted: "+dialog.FileName);
    }
    // Use the production journal and the same views as an ordinary folder.
    // Replace only the shell call. Count retained variable-sized catalogs,
    // excluding the path strings and the final list, which the caller owns.
    static void MeasureJournal(Assembly app,string fixtures) {
        var viewType=app.GetType("BlinkView.FileView");
        var action=Enum.Parse(app.GetType("BlinkView.FileAction"),"Delete");
        var remove=viewType.GetMethod("Remove",Members);
        var journal=Activator.CreateInstance(app.GetType("BlinkView.FileJournal"),new object[]{
            (Func<string,string>)(p=>p+".bin"),(Action<string,string>)File.Move,(Action<string,string>)File.Move});
        string[] names=Enumerable.Range(0,100000).Select(i=>Path.Combine(fixtures,i+".jpg")).ToArray();
        for(int i=0;i<100;i++)File.WriteAllText(names[i],"test");
        var work=new object();
        string[] current=names.ToArray();
        long before=GC.GetTotalMemory(true);
        var watch=Stopwatch.StartNew();
        for(int i=0;i<100;i++) {
            object view=Activator.CreateInstance(viewType,true);
            Set(view,"WorkId",work);
            var views=Array.CreateInstance(viewType,1);views.SetValue(view,0);
            if(remove==null)Set(view,"Catalog",current);
            object record=Call(journal,"Execute",action,names[i],null,current,0,true);
            Set(record,"Views",views);
            var dropped=new HashSet<string>(new[]{names[i]},StringComparer.OrdinalIgnoreCase);
            current=remove==null?current.Where(p=>!dropped.Contains(p)).ToArray():
                (string[])remove.Invoke(view,new object[]{current,dropped});
        }
        watch.Stop();
        long retained=GC.GetTotalMemory(true)-before;
        Check(current.Length==99900&&current[0]==names[100],"incorrect remaining files");
        Console.WriteLine("100000 paths / 100 removals, sparse={0}, managed retained delta={1} bytes, elapsed={2} ms",
            remove!=null,retained,watch.ElapsedMilliseconds);
        GC.KeepAlive(current);GC.KeepAlive(journal);GC.KeepAlive(names);
        if(remove!=null)Check(retained<4000000,"history still holds full catalogs");
    }
    static void CheckPasteSession(Assembly app,bool second) {
        var t=app.GetType("BlinkView.PastedImages");
        var bitmap=BitmapSource.Create(1,1,96,96,PixelFormats.Bgra32,null,new byte[]{0,0,255,255},4);
        string path;
        using(var session=(IDisposable)Activator.CreateInstance(t,true)) {
            path=(string)Call(session,"Save",bitmap);
            if(second) {
                for(int i=0;i<35;i++)Call(session,"Save",bitmap);
                Check(Directory.GetFiles(Path.GetDirectoryName(path),"*.png").Length==36,"active paste trimmed");
            } else {
                string probe=Assembly.GetExecutingAssembly().Location;
                using(var p=Process.Start(new ProcessStartInfo(probe,"\""+app.Location+"\" \""+Path.GetTempPath().TrimEnd('\\')+"\" paste-second") {
                    UseShellExecute=false,CreateNoWindow=true
                }))Check(p.WaitForExit(20000)&&p.ExitCode==0,"second paste session");
                Check(File.Exists(path)&&File.ReadAllBytes(path)[0]==137,"other window removed live paste");
            }
        }
        Check(!File.Exists(path),"closed session not released");
    }
    static void TestPdfCopy(Assembly app,string fixtures,string book) {
        var pdf=app.GetType("BlinkView.PdfSource");
        var pages=(string[])pdf.GetMethod("Read",Members).Invoke(null,new object[]{book,CancellationToken.None,false});
        Check(pages.Length>512,"expected lazy PDF");
        var journal=Activator.CreateInstance(app.GetType("BlinkView.FileJournal"),new object[]{
            (Func<string,string>)(p=>{throw new Exception("unexpected recycle");}),(Action<string,string>)File.Move,(Action<string,string>)File.Move});
        var action=Enum.Parse(app.GetType("BlinkView.FileAction"),"Copy");
        string[] items={pages[326],pages[327]};
        string output=Directory.CreateDirectory(Path.Combine(fixtures,"copies")).FullName;
        var batch=app.GetType("BlinkView.ExportBatch").GetMethod("Run",Members).Invoke(null,
            new object[]{items,output,CancellationToken.None,null,null});
        Check((int)Get(batch,"Failed")==0,"batch PDF failure");
        foreach(string item in items) {
            Check(item.EndsWith(".png"),"expected virtual PNG");
            var single=Call(journal,"Execute",action,item,output,items,0,true);
            string dest=(string)Get(single,"Destination"),name=Path.GetFileNameWithoutExtension(item);
            var lease=pdf.GetMethod("Materialize",Members).Invoke(null,new object[]{item});
            using((IDisposable)lease) {
                var jpeg=File.ReadAllBytes((string)Get(lease,"Path"));
                Check(jpeg[0]==255&&jpeg[1]==216&&dest.EndsWith(" (1).jpg")&&File.ReadAllBytes(dest).SequenceEqual(jpeg)
                    &&File.ReadAllBytes(Path.Combine(output,name+".jpg")).SequenceEqual(jpeg),"JPEG identity, extension or collision");
            }
        }
        Check(Directory.GetFiles(output).Length==4,"unexpected outputs");
        Console.WriteLine("PASS PDF pages 327/328, S and batch copied native JPEG bytes with .jpg and collision suffix.");
    }
    static object DestinationStamp(string path) {
        return viewer.GetType().Assembly.GetType("BlinkView.FileStamp").GetMethod("ReadPhysical",Members).Invoke(null,new object[]{path});
    }
    static void TestCornerCases(Assembly app,string root) {
        phase="1403 attachment staging and confirmed targets";
        string attachments=Path.Combine(root,"notes.zip"),output=Path.Combine(root,"notes.txt");
        WriteComic(attachments,new[]{"notes.txt"},new byte[]{1,2,3});
        var originalBook=File.ReadAllBytes(attachments);
        File.WriteAllText(output,"keep");
        var extract=app.GetType("BlinkView.ArchiveSource").GetMethod("ExtractOtherToFile",Members);
        Action<string,string> saveOther=(entry,file)=>extract.Invoke(null,new object[]{attachments,entry,file,DestinationStamp(file),CancellationToken.None});
        ExpectFileRefusal(()=>saveOther("missing.txt",output),"missing attachment accepted");
        ExpectFileRefusal(()=>saveOther("notes.txt",attachments),"overwrote archive");
        var publish=app.GetType("BlinkView.AtomicOutput").GetMethod("Write",Members);
        using(var cancel=new CancellationTokenSource()) {
            try {
                publish.Invoke(null,new object[]{new[]{attachments},output,DestinationStamp(output),
                    (Action<Stream>)(s=>{s.WriteByte(99);cancel.Cancel();}),cancel.Token});
                Check(false,"cancelled save committed");
            } catch(TargetInvocationException ex) {if(!(ex.InnerException is OperationCanceledException))throw;}
        }
        Check(File.ReadAllText(output)=="keep"&&File.ReadAllBytes(attachments).SequenceEqual(originalBook)&&
            !Directory.EnumerateFiles(root,".blinkview-*.tmp").Any(),"attachment staging corrupted either side");
        var planSource=Activator.CreateInstance(app.GetType("BlinkView.ConfirmedFiles"),new object[]{new[]{output}});
        Call(planSource,"Verify",output);
        var outputTime=File.GetLastWriteTimeUtc(output);
        File.WriteAllText(output,"swap");File.SetLastWriteTimeUtc(output,outputTime);
        ExpectFileRefusal(()=>Call(planSource,"Verify",output),"same-time replacement allowed");
        saveOther("notes.txt",output);
        Check(File.ReadAllBytes(output).SequenceEqual(new byte[]{1,2,3}),"attachment bytes");
        Console.WriteLine("PASS attachment cancellation, failed extraction, protected source, replacement and move/delete identity.");
        phase="1357 file identity";
        var red=TinyBitmap(Colors.Red);var blue=TinyBitmap(Colors.Blue);var green=TinyBitmap(Colors.Green);
        string a=Path.Combine(root,"red.bmp"),renamed=Path.Combine(root,"renamed.bmp");
        File.WriteAllBytes(a,red);
        var journal=Activator.CreateInstance(app.GetType("BlinkView.FileJournal"),new object[]{
            (Func<string,string>)(p=>{File.Move(p,p+".bin");return p+".bin";}),(Action<string,string>)File.Move,(Action<string,string>)File.Move});
        Func<string,bool> recyclable=p=>true;
        foreach(bool recycle in new[]{true,false}) {
            File.WriteAllBytes(a,red);recyclable=p=>recycle;
            var plan=Activator.CreateInstance(app.GetType("BlinkView.BatchDeletePlan"),new object[]{new[]{a},recyclable});
            var time=File.GetLastWriteTimeUtc(a);
            File.WriteAllBytes(a,blue);File.SetLastWriteTimeUtc(a,time);
            ExpectFileRefusal(()=>Call(plan,"Execute",journal,a,new[]{a}),"deleted replacement file");
            Check(File.ReadAllBytes(a).SequenceEqual(blue)&&!File.Exists(a+".bin"),"retained blue replacement");
        }
        File.WriteAllBytes(a,red);
        Call(journal,"Rename",a,renamed,new[]{a},0);
        var originalTime=File.GetLastWriteTimeUtc(renamed);
        File.WriteAllBytes(renamed,blue);File.SetLastWriteTimeUtc(renamed,originalTime);
        ExpectFileRefusal(()=>Call(journal,"Undo",(object)null),"undo accepted a substituted file");
        Check(!File.Exists(a)&&File.ReadAllBytes(renamed).SequenceEqual(blue),"wrong file renamed");
        // A separate file may even have identical bytes. Retain the original object to rule out file ID reuse.
        string parked=renamed+".parked";
        File.Move(renamed,parked);
        File.WriteAllBytes(renamed,red);File.SetLastWriteTimeUtc(renamed,originalTime);
        ExpectFileRefusal(()=>Call(journal,"Undo",(object)null),"undo accepted a different NTFS file with identical content");
        File.Move(renamed,renamed+".other");File.Move(parked,renamed);
        File.WriteAllBytes(renamed,red);File.SetLastWriteTimeUtc(renamed,originalTime);
        Call(journal,"Undo",(object)null);
        Check(File.ReadAllBytes(a).SequenceEqual(red),"undo retry lost history");
        Console.WriteLine("PASS changed batch recycle/permanent targets and same-size/time edit on undo; exact original can retry.");

        phase="1404 staged save and orientation conflict";
        string changing=Path.Combine(root,"changing.bmp");
        File.WriteAllBytes(changing,red);
        Action<string> swap=path=>{
            var oldDate=File.GetLastWriteTimeUtc(path);
            File.Move(path,path+"."+Guid.NewGuid().ToString("N"));
            File.WriteAllBytes(path,blue);
            File.SetLastWriteTimeUtc(path,oldDate);
        };
        var atomic=app.GetType("BlinkView.ImageDirectionWriter").GetMethod("SaveAtomic",Members);
        ExpectFileRefusal(()=>atomic.Invoke(null,new object[]{changing,DestinationStamp(changing),
            (Action<Stream,Stream>)((input,s)=>{input.CopyTo(s);swap(changing);})}),"rotation published over replacement");
        Check(File.ReadAllBytes(changing).SequenceEqual(blue),"rotation lost replacement");
        File.WriteAllBytes(changing,red);
        ExpectFileRefusal(()=>publish.Invoke(null,new object[]{new[]{attachments},changing,DestinationStamp(changing),
            (Action<Stream>)(s=>{s.WriteByte(3);swap(changing);}),CancellationToken.None}),"saved over replacement");
        Check(File.ReadAllBytes(changing).SequenceEqual(blue)&&!Directory.EnumerateFiles(root,".blinkview-*.tmp").Any(),"save changed destination or left staging file");
        Console.WriteLine("PASS concurrent destination and rotation source replacements survive publication.");
        phase="1404 painted image and rename confirmation";
        string paintedDir=Directory.CreateDirectory(Path.Combine(root,"painted")).FullName;
        string painted=Path.Combine(paintedDir,"photo.bmp");
        string next=Path.Combine(paintedDir,"next.bmp");
        File.WriteAllBytes(painted,red);File.WriteAllBytes(next,green);
        var changeTime=File.GetLastWriteTimeUtc(painted);
        Call(viewer,"StartIncoming",new[]{painted,next},false,null,false,false,false);
        Wait(()=>Current==painted&&!(bool)Get(viewer,"incomingBusy")&&CurrentHasColor(Colors.Red)&&Call(viewer,"DisplayedStamp",painted)!=null,"red photo drawn");
        string moves=Directory.CreateDirectory(Path.Combine(root,"moves")).FullName;
        Set(Get(viewer,"settings"),"MoveFolder",moves);
        var expected=app.GetType("BlinkView.FileFingerprint").GetMethod("ReadDisplayed",Members).Invoke(null,new[]{painted,Call(viewer,"DisplayedStamp",painted),null});
        File.Move(painted,painted+".old");
        File.WriteAllBytes(painted,blue);
        File.SetLastWriteTimeUtc(painted,changeTime);
        ExpectFileRefusal(()=>Call(journal,"RenameVerified",painted,painted+".new",Files,0,expected),"F2 accepted replaced file");
        SendKey(Key.F);
        Wait(()=>!(bool)Get(viewer,"preparingFiles")&&!(bool)Get(viewer,"fileBusy")&&CurrentHasColor(Colors.Blue),"F detects replacement and refreshes");
        Check(File.Exists(painted)&&!File.Exists(painted+".new")&&Directory.GetFiles(moves).Length==0,"F moved the replacement");
        Console.WriteLine("PASS painted identity and F2 confirmation reject same-size/time replacement; F reloads new pixels.");
        phase="1404 explicit source rename and F5";
        string afterRename=Path.Combine(paintedDir,"updated.bmp");
        string initialTitle=viewer.Title;
        Call(viewer,"TogglePickTarget",painted);
        Wait(()=>Picks.Contains(painted)&&Call(viewer,"DisplayedStamp",painted)!=null,"pick updated photo");
        var renameTimer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(20)};
        renameTimer.Tick+=delegate {
            var dialog=viewer.OwnedWindows.Cast<Window>().FirstOrDefault(w=>w.IsVisible&&w.Content is StackPanel);
            if(dialog==null)return;
            renameTimer.Stop();
            var panel=(StackPanel)dialog.Content;
            panel.Children.OfType<TextBox>().Single().Text="updated";
            panel.Children.OfType<StackPanel>().SelectMany(p=>p.Children.OfType<Button>()).Single(b=>b.IsDefault)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };
        renameTimer.Start();SendKey(Key.F2);
        Action<string> rescan=path=>{
            Wait(()=>!(bool)Get(viewer,"fileBusy")&&!(bool)Get(viewer,"renameDialogOpen")&&Current==path&&Picks.Contains(path),"rename and pick");
            SendKey(Key.F5);
            Wait(()=>!(bool)Get(viewer,"incomingBusy")&&Files.Length==2&&Files.Contains(path)&&Files.Contains(next)&&
                Current==path&&CurrentHasColor(Colors.Blue)&&Picks.Contains(path),"F5 keeps renamed explicit source");
            Check(((string[])Get(Get(viewer,"openingSource"),"OtherPaths")).Contains(path)&&viewer.Title==initialTitle,"V source or opening label");
        };
        rescan(afterRename);
        Call(viewer,"HistoryAction",false);rescan(painted);
        Call(viewer,"HistoryAction",true);rescan(afterRename);
        Picks.Clear();
        Console.WriteLine("PASS explicit multi-file F2, F5, undo/redo and V keep the updated path, picks and opening title.");
        phase="crop atomic export";
        var save=viewer.GetType().GetMethod("WriteImageCopy",Members);
        string dest=Path.Combine(root,"copy.png");
        File.WriteAllBytes(dest,green);
        Action<Stream> encode=s=>s.Write(blue,0,blue.Length);
        Action<string,Action<Stream>> write=(d,fn)=>save.Invoke(null,new object[]{a,d,DestinationStamp(d),false,fn,CancellationToken.None});
        ExpectFileRefusal(()=>write(a,encode),"crop allowed original");
        ExpectFileRefusal(()=>write(dest,s=>{s.WriteByte(1);throw new IOException("simulated full disk");}),"incomplete encoding succeeded");
        Check(File.ReadAllBytes(a).SequenceEqual(red)&&File.ReadAllBytes(dest).SequenceEqual(green),"failed save damaged a file");
        write(dest,encode);
        Check(File.ReadAllBytes(dest).SequenceEqual(blue)&&Directory.GetFiles(root,".blinkview-*.tmp").Length==0,"crop replace or staging cleanup");
        Console.WriteLine("PASS crop source protection, successful replacement and failed encoding preserves previous copy.");

        phase="case-sensitive CBZ pages and F5";
        Set(Get(viewer,"settings"),"RememberFolder",true);
        var recentType=app.GetType("BlinkView.RecentFolders");
        var recent=Activator.CreateInstance(recentType,Members,null,new object[]{Path.Combine(root,"reading.txt")},CultureInfo.InvariantCulture);
        Set(viewer,"recentFolders",recent);
        string book=Path.Combine(root,"case.cbz");
        WriteComic(book,new[]{"p.bmp","P.bmp","q.bmp"},red,blue,green);
        Call(viewer,"OpenPath",book,null,null,false);
        Wait(()=>Files.Length==3&&(bool)Get(viewer,"HasPresentedView"),"both case variants present");
        string low=Path.Combine(book,"p.bmp"),upper=Path.Combine(book,"P.bmp");
        Action<string,Color> focus=(path,color)=>{
            int at=Array.IndexOf(Files,path);Check(at>=0,"missing "+path);
            Call(viewer,"JumpTo",at,true,false,true,true);
            Wait(()=>Current==path&&CurrentHasColor(color),"display exact pixels for "+path);
            // A cache hit can bind Picture synchronously. The viewer deliberately
            // rejects a pick until that exact bitmap has been painted by WPF.
            if(!ReferenceEquals(Get(surface,"Picture"),Get(surface,"DrawnPicture")))
                Console.WriteLine("CBZ awaiting paint before pick: "+Path.GetFileName(path));
            Wait(()=>Current==path&&CurrentHasColor(color)&&ReferenceEquals(Get(surface,"Picture"),Get(surface,"DrawnPicture")),
                "draw exact case variant "+path);
            Check((string)Call(viewer,"FocusedPicture")==path,"incorrect target after paint "+path);
        };
        focus(low,Colors.Red);Call(viewer,"TogglePickTarget",low);
        Check(Picks.Contains(low)&&!Picks.Contains(upper),"first case-sensitive pick");
        focus(upper,Colors.Blue);Call(viewer,"TogglePickTarget",upper);
        Check(Picks.Count==2&&Picks.Contains(low)&&Picks.Contains(upper),"case-only selection collision");
        var export=Directory.CreateDirectory(Path.Combine(root,"copied")).FullName;
        var copier=app.GetType("BlinkView.FileJournal").GetMethod("Execute",Members);
        object copy=Enum.Parse(app.GetType("BlinkView.FileAction"),"Copy");
        foreach(string path in new[]{low,upper})copier.Invoke(journal,new object[]{copy,path,export,Files,0,true});
        Check(Directory.GetFiles(export).Length==2&&Directory.GetFiles(export).Any(p=>File.ReadAllBytes(p).SequenceEqual(red))&&
            Directory.GetFiles(export).Any(p=>File.ReadAllBytes(p).SequenceEqual(blue)),"both exported colors and distinct Windows names");
        var stamp=File.GetLastWriteTimeUtc(book);long length=new FileInfo(book).Length;
        WriteComic(book,new[]{"p.bmp","P.bmp","b.bmp"},red,green,blue);File.SetLastWriteTimeUtc(book,stamp);
        Check(new FileInfo(book).Length==length&&File.GetLastWriteTimeUtc(book)==stamp,"same metadata before F5");
        viewer.Activate();((FrameworkElement)surface).Focus();SendKey(Key.F5);
        Wait(()=>!(bool)Get(viewer,"incomingBusy")&&Files.Contains(Path.Combine(book,"b.bmp"))&&Current==upper&&CurrentHasColor(Colors.Green),"F5 refreshed names and current pixels while retaining exact case and position");
        WriteComic(book,new[]{"p.bmp","P.bmp","b.bmp"},red,blue,green);File.SetLastWriteTimeUtc(book,stamp);
        SendKey(Key.F5);
        Wait(()=>!(bool)Get(viewer,"incomingBusy")&&Current==upper&&CurrentHasColor(Colors.Blue),"same member names refreshed pixels");
        Call(viewer,"RememberFolder");
        Picks.Clear(); // The pick assertions above are complete. Avoid the discard prompt on source change.
        Call(viewer,"OpenPath",a,null,null,false);Wait(()=>Current==a&&CurrentHasColor(Colors.Red),"leave comic");
        Call(viewer,"OpenPath",book,null,null,false);
        Wait(()=>Current==upper&&CurrentHasColor(Colors.Blue),"resume exact case variant");
        focus(low,Colors.Red);
        Console.WriteLine("PASS both CBZ names unchanged during second F5; leaving and reopening resumes exact blue page.");
        Console.WriteLine("PASS all three CBZ pages, distinct picks and exported pixels; F5 refreshed current pixels and directory with identical size/time.");
        Call(viewer,"EnterStripMode");
        Wait(()=>((HashSet<string>)Get(viewer,"stripDrawnPaths")).Contains(Current),"visible strip item");
        Check((bool)Call(viewer,"RequireDrawnFile",Current),"drawing denied");
        ((HashSet<string>)Get(viewer,"stripDrawnPaths")).Clear();
        Check(!(bool)Call(viewer,"RequireDrawnFile",Current),"placeholder allowed");
        string unseen=Directory.CreateDirectory(Path.Combine(root,"unseen")).FullName;
        Set(Get(viewer,"settings"),"CopyFolder",unseen);
        SendKey(Key.S);
        Check(!(bool)Get(viewer,"fileBusy")&&Directory.GetFiles(unseen).Length==0,"S copied a placeholder");
        Call(viewer,"ExitStripMode",false,true,false);
        Wait(()=>Current==low&&CurrentHasColor(Colors.Red),"strip target to single");
        Console.WriteLine("PASS strip mutations require actual paint.");
        phase="image copy dialogs and atomic export";
        var bookBytes=File.ReadAllBytes(book);
        TestSaveDialogCorrection(low,root,true);
        TestSaveDialogCorrection(low,root,false);
        Console.WriteLine("PASS real Windows Save dialogs retain unsupported suffix, accept correction in the same window.");
        foreach(string src in new[]{a,low}) {
            string physical=src==a?a:book;
            foreach(bool ordinary in new[]{true,false}) {
                Check(Call(viewer,"ImageCopyDestinationError",src,physical,ordinary)!=null,"dialog accepts source/container");
                Check(Call(viewer,"ImageCopyDestinationError",src,dest+".webp",ordinary)!=null,"dialog accepts unsupported format");
                Check(Call(viewer,"ImageCopyDestinationError",src,dest,ordinary)==null,"dialog rejects corrected PNG name");
                ExpectFileRefusal(()=>save.Invoke(null,new object[]{src,physical,DestinationStamp(physical),ordinary,encode,CancellationToken.None}),"writer accepts source/container");
            }
            string raw=Path.Combine(root,"unchanged.bmp");
            Call(viewer,"WriteOriginalImageCopy",src,raw,DestinationStamp(raw));
            Check(File.ReadAllBytes(raw).SequenceEqual(red),"original format did not retain exact bytes");
            File.WriteAllBytes(dest,green);
            using(var locked=File.Open(dest,FileMode.Open,FileAccess.Read,FileShare.Read))
                ExpectFileRefusal(()=>Call(viewer,"WriteOriginalImageCopy",src,dest,DestinationStamp(dest)),"replaced open destination");
            ExpectFileRefusal(()=>save.Invoke(null,new object[]{src,dest,DestinationStamp(dest),false,(Action<Stream>)(s=>{
                s.WriteByte(1);throw new IOException("injected partial write");}),CancellationToken.None}),"published partial output");
            ExpectFileRefusal(()=>Call(viewer,"WriteOriginalImageCopy",src,dest,null),"replaced unconfirmed existing destination");
            string unsupported=Path.Combine(root,"existing.webp");
            File.WriteAllBytes(unsupported,green);
            ExpectFileRefusal(()=>Call(viewer,"WriteOriginalImageCopy",src,unsupported,DestinationStamp(unsupported)),"copied into an unsupported format");
            Check(File.ReadAllBytes(unsupported).SequenceEqual(green)&&File.ReadAllBytes(dest).SequenceEqual(green),"failed export changed old output");
            Check(File.ReadAllBytes(a).SequenceEqual(red)&&File.ReadAllBytes(book).SequenceEqual(bookBytes),"failed export changed original or archive");
            Call(viewer,"WriteOriginalImageCopy",src,dest,DestinationStamp(dest));
            Check(File.ReadAllBytes(dest).Take(8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10}),"PNG extension vs actual encoding");
            Check(Directory.GetFiles(root,".blinkview-*.tmp").Length==0,"orphaned stage");
        }
        Console.WriteLine("PASS standalone BMP and CBZ exports: original bytes, supported PNG, locked/unconfirmed targets, interrupted writes and unsupported extensions.");
        TestCatalogRecovery(root);

    }

    static void TestCatalogRecovery(string root) {
        phase="1404 activation before a watched rename";
        var folder=Directory.CreateDirectory(Path.Combine(root,"reactivation")).FullName;
        string original=Path.Combine(folder,"01.png"),renamed=Path.Combine(folder,"03.png");
        string neighbor=Path.Combine(folder,"02.png");
        Paint(original,Colors.Red);Paint(neighbor,Colors.Green);
        viewer.Activate();
        SetActiveWindow(new System.Windows.Interop.WindowInteropHelper(viewer).Handle);
        Wait(()=>viewer.IsActive&&!(bool)Get(viewer,"exchangeChecking"),"active viewer before opening folder");
        Open(original,2);
        Wait(()=>Get(viewer,"folderMonitor")!=null&&!(bool)Get(Get(viewer,"folderMonitor"),"NeedsWatcher")&&
            (bool)Call(viewer,"CanSyncFolder"),"folder watcher");
        Call(viewer,"TogglePickTarget",original);
        Call(viewer,"ZoomPercent",200);
        double zoom=(double)Get(surface,"Zoom");
        Check(Picks.SetEquals(new[]{original}),"initial selection");
        // Force the activation callback to finish before the timer can consume
        // the rename. FileSystemWatcher itself remains live throughout.
        var timer=(DispatcherTimer)Get(viewer,"folderSyncTimer");
        timer.Stop();
        try {
            File.Move(original,renamed);
            Call(viewer,"RefreshExternalImages");
            Wait(()=>!(bool)Get(viewer,"exchangeChecking"),"activation refresh");
            Check(Current==original&&Picks.SetEquals(new[]{original}),"activation discarded an unprocessed rename");
        } finally {timer.Start();}
        Wait(()=>Current==renamed&&Picks.SetEquals(new[]{renamed})&&Files.Length==2&&Files.Contains(neighbor)&&
            !Files.Contains(original)&&CurrentHasColor(Colors.Red)&&Math.Abs((double)Get(surface,"Zoom")-zoom)<0.001,
            "watched rename retained the selection, current image and zoom");
        File.Delete(renamed);
        Call(viewer,"RefreshExternalImages");
        Wait(()=>Current==neighbor&&Files.SequenceEqual(new[]{neighbor})&&Picks.Count==0&&CurrentHasColor(Colors.Green),
            "confirmed deletion still reached the next image");
        Console.WriteLine("PASS activating before the rename batch preserves picks and zoom. A later deletion still advances.");

        phase="1404 F5 with selected CBZ members";
        string book=Path.Combine(root,"review.cbz");
        string low=Path.Combine(book,"p.bmp"),upper=Path.Combine(book,"P.bmp");
        var red=TinyBitmap(Colors.Red);var blue=TinyBitmap(Colors.Blue);
        WriteComic(book,new[]{"p.bmp","P.bmp"},red,blue);
        Call(viewer,"StartIncoming",new[]{neighbor,book},false,null,false,false,false);
        Wait(()=>!(bool)Get(viewer,"incomingBusy")&&Files.Length==3&&Current==neighbor&&CurrentHasColor(Colors.Green),
            "open the archive and the independent current image");
        Call(viewer,"AddPicks",(object)Files);Call(viewer,"PicksChanged");
        var round=Get(viewer,"pickRound");
        Check((int)Get(round,"Count")==3,"case-only variants merged in review candidates");
        Call(viewer,"ToggleQuickPickedView");
        Wait(()=>(bool)Get(viewer,"inSubset")&&Files.Length==3&&Current==neighbor&&CurrentHasColor(Colors.Green),
            "enter the selected list");
        Action refresh=()=>{
            var before=Get(viewer,"catalogFiles");
            SendKey(Key.F5);
            Wait(()=>!Object.ReferenceEquals(before,Get(viewer,"catalogFiles"))&&!(bool)Get(viewer,"arranging")&&
                Current==neighbor&&CurrentHasColor(Colors.Green),"selected list refresh");
        };
        var loader=Get(viewer,"loader");
        Wait(()=>(bool)Call(loader,"WaitIdle",0),"readers to finish before exclusive lock");
        using(var locked=new FileStream(book,FileMode.Open,FileAccess.ReadWrite,FileShare.None)) {
            refresh();
            Check(Files.Length==3&&Picks.SetEquals(new[]{neighbor,low,upper})&&(int)Get(round,"Count")==3,
                "unreadable archive was treated as deleted");
        }
        Wait(()=>(bool)Call(loader,"WaitIdle",0),"readers to finish before replacing the archive");
        WriteComic(book,new[]{"P.bmp","q.bmp"},blue,red);
        refresh();
        Check(Files.Length==2&&Files.Contains(upper)&&!Files.Contains(low)&&Picks.SetEquals(new[]{neighbor,upper})&&
            (int)Get(round,"Count")==2&&(bool)Call(round,"Contains",upper)&&!(bool)Call(round,"Contains",low),
            "removed exactly the missing CBZ variant without adding a new candidate");
        Call(viewer,"ReturnToOriginalList");
        Wait(()=>!(bool)Get(viewer,"inSubset")&&Files.Length==2&&Files.Contains(upper)&&!Files.Contains(low),
            "original catalog reconciled");
        Call(viewer,"JumpTo",Array.IndexOf(Files,upper),true,false,true,true);
        Wait(()=>Current==upper&&CurrentHasColor(Colors.Blue),"remaining CBZ member still readable");
        Call(viewer,"ClearAllPicks");
        Console.WriteLine("PASS review F5 keeps inaccessible pages, removes only the missing case-sensitive member and reconciles the original list.");
    }

    static void TestFfmpegHelp() {
        if(viewer.GetType().GetMethod("ShowPreferenceNote",Members)==null)return;
        phase="FFmpeg preference help";
        string dir=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"native","ffmpeg");
        bool installed=new[]{"avcodec-63.dll","avutil-61.dll","swscale-10.dll"}.All(f=>File.Exists(Path.Combine(dir,f)));
        Exception failure=null;
        viewer.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{
            var window=viewer.OwnedWindows.Cast<Window>().Single(w=>w.IsVisible);
            try {
                var body=((Grid)window.Content).Children.OfType<Grid>().Single();
                var page=(StackPanel)body.Children.OfType<ScrollViewer>().Single(c=>c.Visibility==Visibility.Visible).Content;
                var status=page.Children.OfType<TextBlock>().Single(t=>t.Name=="FfmpegStatus");
                var button=page.Children.OfType<DockPanel>().SelectMany(p=>p.Children.OfType<Button>()).Single(b=>b.Name=="FfmpegHelp");
                button.BringIntoView();window.UpdateLayout();
                Check(button.IsVisible&&button.ActualWidth>0,"help button not visible");
                viewer.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{
                    var note=window.OwnedWindows.Cast<Window>().Single(w=>w.IsVisible);
                    try {
                        var panel=(StackPanel)((ScrollViewer)note.Content).Content;
                        var paragraphs=panel.Children.OfType<TextBlock>().Select(t=>t.Text).ToArray();
                        Check(paragraphs[0]==status.Text&&paragraphs.Length==(installed?4:5),"wrong installation guidance");
                        Check(paragraphs[1].Contains("iPhone")&&paragraphs[1].Contains("HEIC")&&paragraphs[2].Contains("ffmpeg.exe"),"missing HEIC or DLL explanation");
                        Check(panel.Children.OfType<WrapPanel>().Single().Children.OfType<Button>().Single().IsCancel,"missing close button");
                    } catch(Exception ex){failure=ex;}
                    finally {note.Close();}
                }));
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(window.IsVisible,"help closed preferences");
            } catch(Exception ex){failure=ex;}
            finally {window.Close();}
        }));
        Call(viewer,"Preferences",6);
        if(failure!=null)throw failure;
        Console.WriteLine("PASS - FFmpeg help, iPhone HEIC, installation guidance, return to preferences. Detected="+installed);
    }
    static void TestFiles(Assembly app,string root) {
        phase="Windows file operations";
        string source=Directory.CreateDirectory(Path.Combine(root,"files")).FullName;
        string destination=Directory.CreateDirectory(Path.Combine(root,"destination")).FullName;
        string a=Path.Combine(source,"01.png"), b=Path.Combine(source,"02.png"), occupied=Path.Combine(destination,"01.png");
        string moved=Path.Combine(destination,"01 (1).png");
        Paint(a,Colors.MediumPurple);Paint(b,Colors.Orange);
        File.WriteAllText(occupied,"pre-existing file");
        byte[] original=File.ReadAllBytes(a);
        File.SetAttributes(a,File.GetAttributes(a)|FileAttributes.Hidden);
        FileAttributes sourceAttributes=File.GetAttributes(a);
        Open(a,2);
        Call(viewer,"TogglePickTarget",a);
        var actions=app.GetType("BlinkView.FileAction");
        string copies=Directory.CreateDirectory(Path.Combine(root,"single-copies")).FullName;
        string copy=Path.Combine(copies,"01.png");
        Set(Get(viewer,"settings"),"CopyFolder",copies);
        SendKey(Key.S);
        Wait(()=>!(bool)Get(viewer,"fileBusy")&&File.Exists(copy),"S on hidden image");
        Check((File.GetAttributes(copy)&FileAttributes.Hidden)==0&&File.GetAttributes(a)==sourceAttributes&&
            File.ReadAllBytes(copy).SequenceEqual(original)&&File.ReadAllBytes(a).SequenceEqual(original),"S must show the copy and leave the hidden source intact");
        Call(viewer,"HistoryAction",false);
        Wait(()=>!(bool)Get(viewer,"fileBusy")&&!File.Exists(copy),"undo S");
        Check(File.GetAttributes(a)==sourceAttributes&&Picks.Contains(a),"undo S changed source or pick");
        Call(viewer,"HistoryAction",true);
        Wait(()=>!(bool)Get(viewer,"fileBusy")&&File.Exists(copy),"redo S");
        Check((File.GetAttributes(copy)&FileAttributes.Hidden)==0&&File.ReadAllBytes(copy).SequenceEqual(original),"redo S restored hidden or changed bytes");
        Console.WriteLine("PASS - S creates a visible copy of a hidden image, including after recycle and restore.");
        Set(Get(viewer,"settings"),"MoveFolder",destination);
        Call(viewer,"Organize",Enum.Parse(actions,"Move"),a);
        Wait(() => !(bool)Get(viewer,"fileBusy") && Current==b && Files.Length==1 &&
            File.Exists(moved) && !File.Exists(a) && !Picks.Contains(a),"move and removal from the list");
        Check(File.ReadAllText(occupied)=="pre-existing file" && File.ReadAllBytes(moved).SequenceEqual(original),"move preserved destination and content");
        Check((File.GetAttributes(moved)&FileAttributes.Hidden)!=0,"move cleared hidden attribute");
        Call(viewer,"HistoryAction",false);
        Wait(() => !(bool)Get(viewer,"fileBusy") && Files.Contains(a) && Picks.Contains(a) &&
            File.Exists(a) && !File.Exists(moved),"move undo to restore file and pick");

        Call(viewer,"JumpTo",Array.IndexOf(Files,a),true,false,true,true);
        Wait(() => (string)Call(viewer,"FocusedPicture")==a,"drawing the restored file before deleting");
        Call(viewer,"Organize",Enum.Parse(actions,"Delete"),a);
        Wait(() => !(bool)Get(viewer,"fileBusy") && !Files.Contains(a) && !File.Exists(a) && !Picks.Contains(a),"recycle and remove pick");
        Call(viewer,"HistoryAction",false);
        Wait(() => !(bool)Get(viewer,"fileBusy") && Files.Contains(a) && Picks.Contains(a) && File.Exists(a),"recycle undo to restore file and pick");
        Call(viewer,"HistoryAction",true);
        Wait(() => !(bool)Get(viewer,"fileBusy") && !Files.Contains(a) && !Picks.Contains(a) && !File.Exists(a),"redo recycle");
        Call(viewer,"HistoryAction",false);
        Wait(() => !(bool)Get(viewer,"fileBusy") && File.Exists(a) && Files.Contains(a) && Picks.Contains(a),"final restore");
        Check(File.ReadAllBytes(a).SequenceEqual(original) && File.Exists(b),"restore kept exact bytes and neighboring file");
        Console.WriteLine("PASS - Viewer move, recycle, undo and redo agree with disk, list and picks.");
    }

    [DllImport("user32.dll")]static extern IntPtr SetActiveWindow(IntPtr handle);
    static void TestFolderRecovery(string root) {
        phase="Folder synchronization";
        string online=Directory.CreateDirectory(Path.Combine(root,"connected")).FullName;
        string offline=Path.Combine(root,"disconnected");
        string a=Path.Combine(online,"01.png"), b=Path.Combine(online,"02.png"), c=Path.Combine(online,"03.png");
        Paint(a,Colors.Red);Paint(b,Colors.Orange);
        Open(a,2);
        Call(viewer,"TogglePickTarget",a);
        Call(viewer,"ZoomPercent",200);
        double zoom=(double)Get(surface,"Zoom");
        Wait(() => Get(viewer,"folderMonitor")!=null && !(bool)Get(Get(viewer,"folderMonitor"),"NeedsWatcher"),"watcher attachment");

        Directory.Move(online,offline);
        Wait(() => {
            Check(viewer.IsActive,"inactive desktop during folder loss");
            return (int)Get(viewer,"folderRetrySeconds")>0;
        },"automatic detection of the unavailable folder");
        Check(Files.SequenceEqual(new[]{a,b})&&Current==a&&Picks.Contains(a)&&CurrentHasColor(Colors.Red),"view and picks survived the outage");
        Paint(Path.Combine(offline,"01.png"),Colors.Blue);
        File.Delete(Path.Combine(offline,"02.png"));
        Paint(Path.Combine(offline,"03.png"),Colors.Green);
        Directory.Move(offline,online);
        try {
            Wait(() => (int)Get(viewer,"folderRetrySeconds")==0 && Files.SequenceEqual(new[]{a,c}) &&
                Current==a && CurrentHasColor(Colors.Blue),"reconnection with creation, deletion and changed pixels");
        } catch {
            Console.Error.WriteLine("Recovery active={0} state={1} canSync={2} retry={3} list={4} current={5} fresh={6}",
                viewer.IsActive,viewer.WindowState,Call(viewer,"CanSyncFolder"),Get(viewer,"folderRetrySeconds"),
                Files.SequenceEqual(new[]{a,c}),Current==a,CurrentHasColor(Colors.Blue));
            throw;
        }
        Check(Picks.Contains(a)&&Math.Abs((double)Get(surface,"Zoom")-zoom)<0.001,"recovery preserved pick and zoom");

        string renamed=Path.Combine(online,"04.png");
        File.Move(a,renamed);
        Wait(() => Current==renamed && Files.Contains(renamed) && !Files.Contains(a) && CurrentHasColor(Colors.Blue),"external rename after watcher restart");
        Check(Picks.Contains(renamed)&&!Picks.Contains(a)&&Math.Abs((double)Get(surface,"Zoom")-zoom)<0.001,"external rename kept pick and zoom");
        Console.WriteLine("PASS - Folder disappeared and recovered automatically. Missed changes and later rename reconciled.");
    }

    static void TestGrid(string root) {
        phase="Grid polling";
        string folder=Directory.CreateDirectory(Path.Combine(root,"grid")).FullName;
        string first=Path.Combine(folder,"01.png"), broken=Path.Combine(folder,"03.png"), animated=Path.Combine(folder,"02.gif");
        Paint(first,Colors.DarkRed);
        for(int i=4;i<=40;i++) File.Copy(first,Path.Combine(folder,i.ToString("D2",CultureInfo.InvariantCulture)+".png"));
        File.WriteAllText(broken,"intentional corrupt preview");
        // 2x2, two colored frames with a looping extension.
        File.WriteAllBytes(animated,Convert.FromBase64String("R0lGODlhAgACAJEAAP8AAAD/AAAA/////yH/C05FVFNDQVBFMi4wAwEAAAAh+QQIBQAAACwAAAAAAgACAAACAwSAAgAh+QQEDAAAACwAAAAAAgACAAACA0ySAgA7"));
        Open(first,40);
        var poll=(DispatcherTimer)Get(viewer,"gridPoll");
        int ticks=0;
        poll.Tick+=delegate { ticks++; };
        Call(viewer,"SetGridSide",6,null,null,null);
        var loader=Get(viewer,"loader");
        var cells=(Array)Get(viewer,"cellImages");
        int gridEdge=(int)Get(viewer,"GridEdge");
        Wait(() => (bool)Get(viewer,"HasPresentedView") &&
            Enumerable.Range(1,35).Where(slot=>slot!=2).All(slot=>Get(cells.GetValue(slot),"Picture")!=null) &&
            ((string)Call(loader,"PreviewError",broken,gridEdge)).Length>0 && !poll.IsEnabled,"loaded and failed cells to settle");
        int settledTicks=ticks;
        var scheduler=Get(viewer,"gridAnimScheduler");
        Wait(() => Call(scheduler,"Get",animated)!=null,"grid animation to start");
        var entry=Call(scheduler,"Get",animated);
        int frame=(int)Get(entry,"FrameIndex");
        Wait(() => (int)Get(entry,"FrameIndex")!=frame,"grid animation to advance while preview poll is stopped");
        Check(!poll.IsEnabled&&ticks==settledTicks,"preview timer ticked after grid settled");
        Call(viewer,"BrowseGridPage",1);
        Wait(() => (int)Get(viewer,"PageStart")==36 && Get(cells.GetValue(3),"Picture")!=null && !poll.IsEnabled,"short next page to settle");
        Call(viewer,"BrowseGridPage",-1);
        Wait(() => (int)Get(viewer,"PageStart")==0 && Get(cells.GetValue(35),"Picture")!=null && !poll.IsEnabled,"first page after returning");
        viewer.Width=1700;
        viewer.UpdateLayout();
        Wait(() => (bool)Get(viewer,"HasPresentedView") && Get(cells.GetValue(35),"Picture")!=null && !poll.IsEnabled,"grid after resizing");
        Console.WriteLine("PASS - 6x6 previews and error settle, animation still advances, paging and resize refresh again.");
        TestGridArchive(root,File.ReadAllBytes(first),File.ReadAllBytes(animated));
    }

    static void TestGridArchive(string root,byte[] png,byte[] gif) {
        phase="Grid archive paging";
        Call(viewer,"SetGridSide",1,null,null,null);
        string book=Path.Combine(root,"grid-pages.cbz");
        string[] names={"chapter/01.png","chapter/02.GIF","chapter/a.png","chapter/A.png",
                        "chapter/b.png","chapter/c.png","chapter/d.png","chapter/e.png"};
        WriteComic(book,names,names.Select(n=>n.EndsWith(".GIF")?gif:png).ToArray());
        Call(viewer,"OpenPath",book,null,null,false);
        Wait(()=>Files.Length==8 && Current!=null && Current.StartsWith(book) &&
            (bool)Get(viewer,"HasPresentedView") && !(bool)Get(viewer,"scanning"),"CBZ open");
        Check(names.All(n=>Files.Any(p=>Path.GetFileName(p)==Path.GetFileName(n))),"case-distinct entries");
        Call(viewer,"SetGridSide",2,0,null,null);
        var labels=(Array)Get(viewer,"cellLabels");
        var scheduler=Get(viewer,"gridAnimScheduler");
        string animated=Files.Single(p=>p.EndsWith(".GIF"));
        Action<int> page=start=>{
            Wait(()=>(int)Get(viewer,"PageStart")==start && Enumerable.Range(0,4).All(i=>
                (string)Call(viewer,"DisplayedGridPath",i,true)==Files[start+i]),"draw CBZ page "+start);
            for(int i=0;i<4;i++)
                Check((string)Get(labels.GetValue(i),"Text")==Path.GetFileName(Files[start+i]),"stale CBZ label");
        };
        Action playing=()=>{
            Wait(()=>Call(scheduler,"Get",animated)!=null,"archived GIF starts");
            var item=Call(scheduler,"Get",animated);
            int frame=(int)Get(item,"FrameIndex");
            Wait(()=>(int)Get(item,"FrameIndex")!=frame,"archived GIF advances");
        };
        page(0);
        playing();
        var marks=(HashSet<string>)Get(viewer,"marked");
        marks.Add(animated);
        Call(viewer,"RefreshGrid");
        Check((string)Get(labels.GetValue(Array.IndexOf(Files,animated)),"Text")=="★ 02.GIF","live mark");
        marks.Remove(animated);
        Call(viewer,"GridZoomStep",1.05);
        Call(viewer,"BrowseGridPage",1);
        page(4);
        Check((bool)Get(viewer,"GridFit"),"unlocked zoom did not reset");
        Check(Call(scheduler,"Get",animated)==null,"old animation retained");
        Call(viewer,"BrowseGridPage",-1);
        page(0);
        playing();
        Console.WriteLine("PASS - CBZ case-sensitive labels, live marks, zoom reset, GIF eviction and restart.");
    }

    [STAThread]
    static int Main(string[] args) {
        Console.OutputEncoding=new System.Text.UTF8Encoding(false);
        if(args.Length==3&&(args[2]=="detail-coordinates"||args[2]=="detail-legacy"||args[2]=="detail-off")) {
            var log=new StreamWriter(Path.Combine(args[1],args[2]+".log"),false,Encoding.UTF8){AutoFlush=true};
            Console.SetOut(log);Console.SetError(log);
        }
        bool upgrade=args.Length==3 && new[]{"upgrade-seed","upgrade-before","upgrade-retry","upgrade-read"}.Contains(args[2]);
        if(args.Length>=3 && (args[2]=="corner-cases"||args[2]=="ux-review"||args[2]=="isolated-desktop"||upgrade)) {
            var log=new StreamWriter(Path.Combine(args[1],"interaction.log"),false,Encoding.UTF8){AutoFlush=true};
            Console.SetOut(log);Console.SetError(log);
        }
        if(args.Length==5 && args[2]=="adaptive" && args[3]=="Trio") {
            var report=new StreamWriter(args[4]) { AutoFlush=true };
            Console.SetOut(report);Console.SetError(report);
            int cores=Int32.Parse(Environment.GetEnvironmentVariable("BV_FIRST_CPUS")??"0");
            if(cores>0)Process.GetCurrentProcess().ProcessorAffinity=(IntPtr)((1L<<cores)-1);
        }
        try {
            var app=Assembly.LoadFrom(args[0]);
            if(args.Length>2&&args[2]=="journal-memory"){MeasureJournal(app,args[1]);return 0;}
            if(args.Length>2&&args[2]=="paste-second"){CheckPasteSession(app,true);return 0;}
            if(args.Length>3&&args[2]=="copy-lifetime"){
                CheckPasteSession(app,false);
                Console.WriteLine("PASS 36 pasted PNGs retained in second process, first process unaffected, both owned sessions reclaimed.");
                TestPdfCopy(app,args[1],args[3]);
                return 0;
            }
            if(args.Length>2&&args[2]=="raw-preview") {
                MeasureRawPreview(app,args.Skip(3).ToArray());
                CheckIndexedRaw(app,args[1],args.Skip(3).ToArray());
                return 0;
            }
            if(args.Length>2&&args[2]=="jpeg-thumbnail") {
                TestJpegThumbnails(app,args[1]);
                return 0;
            }
            string mode=args.Length>2?args[2]:"";
            bool diskSettings=mode=="preferences-close"||mode=="preferences-writer"||upgrade;
            if(diskSettings) {
                string run=Directory.GetParent(Path.GetFullPath(args[1])).FullName;
                Check(Path.GetFileName(run).StartsWith("desktop-release-")&&String.Equals(Path.Combine(run,upgrade?"BlinkView-current":"BlinkView","BlinkView.exe"),
                    Path.GetFullPath(args[0]),StringComparison.OrdinalIgnoreCase),"settings fixture outside the extracted test package");
                if(mode=="preferences-close")File.WriteAllLines(Path.Combine(run,"BlinkView","BlinkView.ini"),new[]{
                    "RememberFolder=0","PdfTraditionalPreloadPages=10","FullscreenIdleSeconds=3","BufferAhead=48","WheelZoom=0","FuturePreference=keep"});
            }
            Set(app.GetType("BlinkView.Settings"),"Temporary",!diskSettings);
            if(mode=="grid-history"&&Environment.GetEnvironmentVariable("BV_GRID_SOFTWARE")=="1")
                RenderOptions.ProcessRenderMode=System.Windows.Interop.RenderMode.SoftwareOnly;
            new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
            viewer=(Window)Activator.CreateInstance(app.GetType("BlinkView.Viewer"),Members,null,new object[]{null,null},CultureInfo.InvariantCulture);
            if(!diskSettings) {
                var prefs=Get(viewer,"settings");
                if(prefs.GetType().GetField("OpenImageBooksContinuous",Members)!=null) {
                    Set(prefs,"OpenImageBooksContinuous",false);Set(prefs,"OpenOtherPdfsContinuous",false);
                }
            }
            viewer.WindowState=WindowState.Normal;
            viewer.Width=980;viewer.Height=720;
            viewer.Show();
            viewer.Activate();
            if(mode=="ux-review"||mode=="pdf-runtime")SetActiveWindow(new System.Windows.Interop.WindowInteropHelper(viewer).Handle);
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(viewer.Dispatcher));
            surface=Get(viewer,"surface");
            if(mode=="pdf-runtime"){TestPdfRuntime(app,args[1],args[3]);return 0;}
            if(mode=="ux-review"){UxReview(args[1],args.Length>3?args[3]:null);return 0;}
            if(upgrade){TestPreferenceUpgrade(mode);return 0;}
            if(mode=="explorer-shortcut"){ExplorerShortcut(app,args[1]);return 0;}
            if(mode=="cbz-handoff"){CheckReaderHandoff(app,args[1]);return 0;}
            if(mode=="photo-fit"){FitRun(app,args[1],args[3]);return 0;}
            if(mode=="first-neighbors"){FirstNeighbors(app,args[1],args[3]);return 0;}
            if(mode=="adaptive"){AdaptiveRun(app,args[1],args[3]);return 0;}
            if(mode=="fit-content"){FitContent(args[1]);return 0;}
            if(mode=="long-photo"){LongPhotoRun(args[1],args.Length>3?args[3]:".png");return 0;}
            if(mode=="cbz-limited"||mode=="pdf-limited"||mode=="cbz-peer"){LimitedReader(app,args);return 0;}
            if(mode=="archive-cost"||mode=="cbz-latency"||mode=="cbz-return"||mode=="cbz-forward"||mode=="cbz-continuous"||mode=="launch-stages"||mode=="launch-queue") {ReaderLatency(app,args[1],mode);return 0;}
            if(mode=="legacy-plugins"){CheckPluginSettings(app,true);return 0;}
            if(mode=="photo-color"){PhotoColorRun(app,args[3],args[4],args.Length>5&&args[5]=="verify");return 0;}
            if(mode=="public-plugins"){TestPublicCards(app);CheckPluginSettings(app,false);TestPdfSelection(args[1],false,false,true);return 0;}
            if(mode=="photo-info") {TestPhotoInfo(app,args[1],args[3]);return 0;}
            if(mode=="grid-history") {MeasureGridHistory(app,args[3]);return 0;}
            if(mode=="raw-grid") {MeasureRawGrid(app,args[3]);return 0;}
            if(mode=="folder-benchmark") {FolderScanBenchmark(args[3],args[4]);return 0;}
            if(mode=="detail-view"||mode=="detail-disabled"){TestDetailView(args[1],mode=="detail-disabled");return 0;}
            if(mode=="detail-coordinates"||mode=="detail-legacy"||mode=="detail-off"){TestDetailView(args[1],mode=="detail-off",true,mode=="detail-legacy");return 0;}
            if(mode=="corner-cases") {TestCornerCases(app,args[1]);return 0;}
            if(mode=="menu-context") {TestMenuContext(app,args[1]);return 0;}
            if(mode=="source-others") {TestOtherFiles(args[1]);return 0;}
            if(mode=="folder-first-draw") {TestFolderFirstDraw(app,args[1]);return 0;}
            if(mode=="folder-replace") {TestFolderReplacement(args[3]);return 0;}
            if(mode=="preferences-writer") {
                var childLoader=Get(viewer,"loader");
                Call(childLoader,"Configure",384L<<20,0,0);
                Check((long)Get(childLoader,"ReadingBudget")<=384L<<20,"independent child cache ceiling");
                var settings=Get(viewer,"settings");var edit=Call(settings,"Clone");
                SetProbePalettes(edit,"#EEEEEE #000000 Night");
                Set(edit,"CacheMiB",131072);Set(edit,"FullscreenIdleSeconds",5);Set(edit,"PdfPreloadScreens",19);
                Check((bool)Call(edit,"TrySave",true),"preference save");
                Call(settings,"CopyFrom",edit);
                return 0;
            }
            if(mode=="preferences-close") {TestOldWindowClose(app,args);return 0;}
            if(mode=="batch-recycle-change") {TestBatchRecycleChange(app,args[1]);return 0;}
            if(args.Length>2&&args[2]=="quick-start") {
                TestQuickStart(app,args[1]);
                return 0;
            }
            if(args.Length>2&&args[2]=="image-scope") {
                TestSingleImageScope(args[1]);
                TestArchiveScanScope(args[1]);
                return 0;
            }
            if(args.Length>2&&args[2]=="grid-file-targets") {
                TestGridFileTargets(app,args[1]);
                return 0;
            }
            if(args.Length>2&&args[2]=="uniform-width-keys") {
                TestUniformWidthKeys(args[1]);
                return 0;
            }
            if(args.Length>2&&args[2]=="fullscreen-idle") {
                TestFullscreenIdle(args[1]);return 0;
            }
            if(args.Length>2&&args[2]=="reading-progress") {
                TestReadingProgress(args[1]);
                return 0;
            }
            if(args.Length>2&&args[2]=="source-titles") {
                TestSourceTitles(args[1]);
                return 0;
            }
            if(args.Length>2&&args[2]=="plugin-help") {
                TestPluginHelp(app,args.Length>3?args[3]:"enabled");
                return 0;
            }
            if(args.Length>2&&args[2]=="inspector") {
                TestInspector(app,args[1]);
                return 0;
            }
            if(args.Length>2&&args[2]=="pdf-selection") {
                TestPdfSelection(args[1],args[3]=="enabled",args.Skip(4).Contains("mouse"));return 0;
            }
            if(args.Length>2&&args[2]=="pdf-search") {
                TestPdfSearch(app,args[1],args.Length>3?args[3]:null,args.Length>4?args[4]:null);
                return 0;
            }
            if(mode=="isolated-desktop") {
                SetActiveWindow(new System.Windows.Interop.WindowInteropHelper(viewer).Handle);
                Wait(()=>viewer.IsActive,"isolated window activation");
            }
            TestFiles(app,args[1]);
            TestFfmpegHelp();
            TestFolderRecovery(args[1]);
            TestGrid(args[1]);
            return 0;
        } catch(Exception ex) {
            Console.Error.WriteLine(ex);
            return 1;
        } finally {
            if(viewer!=null&&viewer.IsLoaded){Picks.Clear();viewer.Close();}
        }
    }
}
