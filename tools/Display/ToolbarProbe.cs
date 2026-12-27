// Run only through Check-Toolbar.ps1 on its own ReaderDesktop.
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

static class ToolbarProbe {
    const BindingFlags Members=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance;
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern IntPtr GetThreadDesktop(uint tid);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern bool GetUserObjectInformation(IntPtr handle,int index,StringBuilder value,int size,out int needed);
    static object Get(object owner,string member) {
        var field=owner.GetType().GetField(member,Members);
        return field!=null?field.GetValue(owner):owner.GetType().GetProperty(member,Members).GetValue(owner,null);
    }
    static object Call(object owner,string method,params object[] args) {
        return owner.GetType().GetMethod(method,Members).Invoke(owner,args);
    }
    static void Check(bool ok,string message) { if(!ok)throw new InvalidOperationException(message); }
    static void Pump(int ms) {
        var timer=Stopwatch.StartNew();
        do {
            var frame=new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,new Action(delegate{frame.Continue=false;}));
            Dispatcher.PushFrame(frame);
            Thread.Sleep(5);
        } while(timer.ElapsedMilliseconds<ms);
    }
    static string Sample(TextWriter log) {
        const int width=601,height=423;
        var pixels=new byte[width*height*4];
        for(int y=0;y<height;y++)for(int x=0;x<width;x++) {
            int i=(y*width+x)*4;
            pixels[i]=(byte)x;pixels[i+1]=(byte)y;pixels[i+2]=(byte)(((x^y)&1)*255);
        }
        var encoder=new BmpBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width,height,96,96,PixelFormats.Bgr32,null,pixels,width*4)));
        string file=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"sample.bmp");
        using(var stream=File.Open(file,FileMode.CreateNew))encoder.Save(stream);
        using(var sha=System.Security.Cryptography.SHA256.Create())
        using(var input=File.OpenRead(file))log.WriteLine("sample.bmp SHA256 "+BitConverter.ToString(sha.ComputeHash(input)).Replace("-",""));
        return file;
    }
    static Window viewer;
    static ContextMenu popup;
    static TextWriter report;
    static Border Bar {get{return (Border)Get(viewer,"hoverBar");}}
    static Button Pin {get{return (Button)Get(viewer,"hoverPin");}}
    static Button More {get{return (Button)Get(viewer,"hoverMore");}}
    static bool Pinned {get{return (bool)Get(Get(viewer,"settings"),"PinActionBar");}}
    static void Wait(Func<bool> ready,string error) {
        var timer=Stopwatch.StartNew();
        while(!ready()) {Check(timer.ElapsedMilliseconds<10000,error);Pump(30);}
    }
    static void Click(Button button) {
        Check(button.IsVisible&&button.IsEnabled&&button.IsHitTestVisible,"button unavailable: "+button.ToolTip);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));
        Pump(40);
    }
    static void KeyPress(Key key) {
        Wait(()=>Keyboard.Modifiers==ModifierKeys.None,"modifier active");
        var e=new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(viewer),Environment.TickCount,key);
        e.RoutedEvent=Keyboard.PreviewKeyDownEvent;
        Call(viewer,"OnKey",viewer,e);
        Check(e.Handled,"unhandled local key "+key);
        Pump(180);
    }
    static void VisibilityAfterIdle(bool visible,string phase) {
        Call(viewer,"ResetHoverTimer");
        var timer=(DispatcherTimer)Get(viewer,"hoverHideTimer");
        Pump((int)timer.Interval.TotalMilliseconds+160);
        Check(Bar.IsVisible==visible,phase+" visibility after idle");
        Check(Pinned==((bool)Get(viewer,"fullScreen")||visible),phase+" unexpected pin preference");
        report.WriteLine("PASS "+phase);
    }
    static void ShowForClick() {
        // No real pointer. Simulate only the reveal performed by the lower edge.
        Bar.Visibility=Visibility.Visible;
        Call(viewer,"UpdateHoverUiState");
        viewer.UpdateLayout();
        Check(Bar.IsVisible,"bar not visible before simulated hover");
    }
    static void CheckLayout(string locale,double width) {
        viewer.Width=width;
        viewer.UpdateLayout();
        Pump(55);
        viewer.UpdateLayout();
        Check(Pinned&&Bar.IsVisible&&Pin.IsVisible&&More.IsVisible,locale+" hidden bar, pin or more");
        var stage=(FrameworkElement)Bar.Parent;
        var panel=(StackPanel)Get(viewer,"barPanel");
        Check(Bar.ActualWidth<=stage.ActualWidth+1&&panel.DesiredSize.Width<=Bar.ActualWidth+1,locale+" toolbar exceeds viewport");
        var commands=new[]{"hoverBarPrev","hoverBarNext","hoverBarZoom","hoverBarRotate","hoverPickBtn",
            "hoverBarGrid","hoverBarFull","hoverBarDelete"}.Select(key=>(Button)Get(viewer,key)).ToArray();
        var hidden=commands.Where(b=>b.Visibility==Visibility.Collapsed).ToArray();
        Check(commands.All(b=>panel.Children.Contains(b)),locale+" missing toolbar command");
        Check(hidden.Length>=2,locale+" expected overflow commands");
        if(locale=="zh-TW"&&width==940)Check(hidden.Length==2,"expected six common actions at wide size");
        Check(!((Button)Get(viewer,"hoverBarDelete")).IsEnabled,locale+" read-only delete unexpectedly enabled");
        foreach(Button b in panel.Children.OfType<Button>().Where(item=>item.IsVisible)) {
            var rect=b.TransformToAncestor(stage).TransformBounds(new Rect(b.RenderSize));
            Check(rect.Left>=-1&&rect.Right<=stage.ActualWidth+1&&rect.Top>=-1&&rect.Bottom<=stage.ActualHeight+1&&
                rect.Width>1&&rect.Height>1&&b.ActualWidth+1>=b.DesiredSize.Width-b.Margin.Left-b.Margin.Right,
                locale+" clipped button "+b.ToolTip+" at "+rect);
        }
        if(width==320)Check(hidden.Length>2,locale+" narrow window did not collapse extra commands");
        popup=null;
        Click(More);
        Check(popup!=null&&popup.IsOpen,locale+" more menu failed to open");
        try {
            var items=popup.Items.OfType<MenuItem>().ToArray();
            foreach(var b in hidden) {
                var matches=items.Where(item=>Object.Equals(item.Header,b.ToolTip)).ToArray();
                Check(matches.Length==1&&matches[0].IsEnabled==b.IsEnabled,locale+" missing/duplicate command or state mismatch: "+b.ToolTip);
            }
        } finally {popup.IsOpen=false;popup=null;Pump(30);}
        report.WriteLine("PASS {0} window={1:F0} stage={2:F1} bar={3:F1} hidden menu actions={4}",
            locale,viewer.ActualWidth,stage.ActualWidth,Bar.ActualWidth,hidden.Length);
    }
    static void Test(Assembly assembly,string file,int pass) {
        viewer=(Window)Activator.CreateInstance(assembly.GetType("BlinkView.Viewer",true),Members,null,
            new object[]{file,null},CultureInfo.InvariantCulture);
        try {
            viewer.WindowState=WindowState.Normal;
            viewer.Width=940;viewer.Height=420;
            viewer.Show();
            Wait(()=>(bool)Get(viewer,"HasPresentedView"),"sample not displayed");
            Pump(350);
            Check((bool)Get(Get(viewer,"settings"),"ReadOnlyReview")&&!(bool)Get(Get(viewer,"settings"),"RememberFolder"),
                "unexpected test preferences");
            if(pass==1) {
                Check(Pinned&&Bar.IsVisible,"pin preference did not survive window reopen");
                Click(Pin);
                Check(!Pinned,"unpin click ignored");
                VisibilityAfterIdle(false,"unpin and collapse");
                return;
            }
            Check(!Pinned,"expected unpinned private setting");
            if(pass==2) {
                VisibilityAfterIdle(false,"reopen after unpin");
                return;
            }
            report.WriteLine("DPI="+(96*VisualTreeHelper.GetDpi(viewer).DpiScaleX));
            ShowForClick();
            VisibilityAfterIdle(false,"windowed auto-hide");
            ShowForClick();
            Click(Pin);
            VisibilityAfterIdle(true,"pinned across idle");
            KeyPress(Key.Z);
            Wait(()=>(int)Get(viewer,"gridSide")>1&&Call(viewer,"FocusedPicture")!=null,"Z to grid");
            Check(Pinned&&Bar.IsVisible,"lost pinned bar in grid");
            KeyPress(Key.Z);
            Wait(()=>(int)Get(viewer,"gridSide")==1&&(bool)Get(viewer,"HasPresentedView"),"Z to single");
            Check(String.Equals((string)Get(viewer,"current"),file,StringComparison.OrdinalIgnoreCase)&&Pinned&&Bar.IsVisible,"lost image or pin after Z");
            report.WriteLine("PASS local keyboard Z round trip");
            KeyPress(Key.F11);
            Check((bool)Get(viewer,"fullScreen")&&Pinned,"full screen lost preference");
            ShowForClick();
            VisibilityAfterIdle(false,"full screen suppresses pin");
            KeyPress(Key.F11);
            Check(!(bool)Get(viewer,"fullScreen")&&Pinned&&Bar.IsVisible,"windowed pin not restored");
            report.WriteLine("PASS windowed after F11");
            var i18n=assembly.GetType("BlinkView.I18n",true);
            foreach(string lang in Directory.GetFiles(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"lang"),"*.json")) {
                string code=Path.GetFileNameWithoutExtension(lang);
                i18n.GetMethod("Load").Invoke(null,new object[]{code});
                Check((string)i18n.GetProperty("CurrentCode").GetValue(null,null)==code,"locale fallback "+code);
                Call(viewer,"RefreshMenuHeaders");
                CheckLayout(code,940);
                CheckLayout(code,320);
            }
        } finally {
            if(popup!=null)popup.IsOpen=false;
            viewer.Close();
            Pump(100);
        }
    }
    [STAThread] static int Main(string[] args) {
        if(args.Length!=1)return 2;
        Thread.CurrentThread.CurrentCulture=CultureInfo.InvariantCulture;
        using(var log=new StreamWriter(File.Open(args[0],FileMode.CreateNew))) {
            report=log;log.AutoFlush=true;
            try {
                int needed;
                var name=new StringBuilder(128);
                Check(GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()),2,name,256,out needed)&&
                    name.ToString().StartsWith("BlinkReader",StringComparison.Ordinal),"ReaderDesktop required");
                string folder=AppDomain.CurrentDomain.BaseDirectory;
                Check(new DirectoryInfo(folder).Name.StartsWith("display-toolbar-",StringComparison.Ordinal),"private run directory required");
                var assembly=Assembly.LoadFrom(Path.Combine(folder,"BlinkView.exe"));
                var storage=assembly.GetType("BlinkView.PackagePaths",true);
                var flags=BindingFlags.Static|BindingFlags.NonPublic;
                string isolated=Directory.CreateDirectory(Path.Combine(folder,"profile")).FullName;
                storage.GetField("portableDataRoot",flags).SetValue(null,isolated);
                Check((string)storage.GetProperty("DataRoot",flags).GetValue(null,null)==isolated,
                    "private history and password vault required");
                report.WriteLine("PASS private data root before Viewer construction");
                string ini=(string)assembly.GetType("BlinkView.Settings",true).GetMethod("PortableIniPath",
                    BindingFlags.NonPublic|BindingFlags.Static).Invoke(null,null);
                Check(File.Exists(ini)&&String.Equals(ini,Path.Combine(folder,"BlinkView.ini"),StringComparison.OrdinalIgnoreCase),
                    "expected a private portable INI");
                var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
                EventManager.RegisterClassHandler(typeof(ContextMenu),ContextMenu.OpenedEvent,
                    new RoutedEventHandler(delegate(object sender,RoutedEventArgs e) {
                        var menu=sender as ContextMenu;
                        if(menu!=null&&viewer!=null&&menu.PlacementTarget==More)popup=menu;
                    }),true);
                string sample=Sample(log);
                for(int pass=0;pass<3;pass++)Test(assembly,sample,pass);
                app.Shutdown();
                log.WriteLine("PASS toolbar");
                return 0;
            } catch(Exception ex) {log.WriteLine(ex);return 1;}
        }
    }
}
