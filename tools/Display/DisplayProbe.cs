// Run only through Check-Pmv2.ps1 on its own ReaderDesktop.
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Screen=System.Windows.Forms.Screen;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]
static class DisplayProbe {
    const BindingFlags Members=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance;
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern IntPtr GetThreadDesktop(uint tid);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern bool GetUserObjectInformation(IntPtr handle,int index,StringBuilder value,int size,out int needed);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("user32.dll")] static extern IntPtr GetWindowDpiAwarenessContext(IntPtr window);
    [DllImport("user32.dll")] static extern bool AreDpiAwarenessContextsEqual(IntPtr first,IntPtr second);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window,IntPtr after,int x,int y,int w,int h,uint flags);
    static object Get(object owner,string member) {
        var field=owner.GetType().GetField(member,Members);
        return field!=null?field.GetValue(owner):owner.GetType().GetProperty(member,Members).GetValue(owner,null);
    }
    static void Set(object owner,string field,object value) {
        owner.GetType().GetField(field,Members).SetValue(owner,value);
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
        const int width=2183,height=1763;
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
    static void Test(Window viewer,TextWriter log) {
        viewer.WindowState=WindowState.Normal;
        viewer.Width=510;viewer.Height=370;
        viewer.Show();
        var hwnd=new WindowInteropHelper(viewer).Handle;
        var view=(FrameworkElement)Get(viewer,"surface");
        Check(AreDpiAwarenessContextsEqual(GetWindowDpiAwarenessContext(hwnd),new IntPtr(-4)),"test host is not PMv2");
        var timer=Stopwatch.StartNew();
        while(!(bool)Get(viewer,"HasPresentedView")) {
            Check(timer.ElapsedMilliseconds<12000,"sample load timeout");
            Pump(40);
        }
        Pump(400);
        Call(view,"SetPercent",100);
        Pump(450);
        Call(viewer,"BeginCropMode");
        Pump(400);
        Check((bool)Get(viewer,"cropActive"),"crop unavailable");
        double scale=(double)Get(view,"DeviceScale");
        Set(view,"Pan",new Vector(29/scale,-17/scale));
        Call(view,"Refresh",false);
        var area=(Rect)Call(viewer,"CropImageScreenBounds");
        Check(area.Width>=200&&area.Height>=100,"unexpected crop bounds");
        Set(viewer,"cropHasSelection",true);
        Set(viewer,"cropRect",new Rect(area.Left+47.25,area.Top+28.75,110.5,62.75));
        Call(viewer,"UpdateCropVisuals");
        // Stress the actual capture / projection code even on a single display.
        foreach(int rotation in new[]{0,90}) {
            Set(view,"Rotation",rotation);
            var before=(Int32Rect)Call(viewer,"ComputeCropPixelRect");
            Check(before.Width>1&&before.Height>1,"empty selection");
            var normalized=(Rect)Call(viewer,"CaptureDpiCrop");
            foreach(double simulated in new[]{1.0,1.5,2.0,scale}) {
                Set(view,"Zoom",1.0/simulated);
                Set(view,"Pan",new Vector(29/simulated,-17/simulated));
                Call(viewer,"RestoreDpiCrop",normalized);
                Check(before.Equals(Call(viewer,"ComputeCropPixelRect")),"crop changed after simulated scaling");
            }
            log.WriteLine("PASS simulated crop 96/144/192 DPI, rotation="+rotation+" source pixels="+before);
        }
        var selected=(Int32Rect)Call(viewer,"ComputeCropPixelRect");
        var first=Screen.FromHandle(hwnd);
        var route=new System.Collections.Generic.List<Screen>();
        foreach(var screen in Screen.AllScreens)if(screen.DeviceName!=first.DeviceName)route.Add(screen);
        route.Add(first);
        uint initial=GetDpiForWindow(hwnd);
        bool crossed=false;
        foreach(var screen in route) {
            var rect=screen.WorkingArea;
            Check(SetWindowPos(hwnd,IntPtr.Zero,rect.Left+16,rect.Top+16,0,0,0x0015),"window move failed");
            Pump(750);
            Check(Screen.FromHandle(hwnd).DeviceName==screen.DeviceName,"target display not reached");
            uint dpi=GetDpiForWindow(hwnd);
            crossed|=dpi!=initial;
            scale=(double)Get(view,"DeviceScale");
            var pan=(Vector)Get(view,"Pan");
            log.WriteLine("monitor={0} dpi={1} WPF={2} physicalZoom={3} panPx={4}",screen.DeviceName,dpi,scale,
                (double)Get(view,"Zoom")*scale,pan*scale);
            Check(Math.Abs(96*scale-dpi)<0.01,"WPF and HWND DPI disagree");
            Check(Math.Abs((double)Get(view,"Zoom")*scale-1)<0.00001,"lost physical zoom");
            Check((pan*scale-new Vector(29,-17)).Length<0.5,"lost physical pan");
            Check(selected.Equals(Call(viewer,"ComputeCropPixelRect")),"lost source-pixel selection");
            Check((string)Get(viewer,"colorDevice")==screen.DeviceName,"ICC monitor selection is stale");
        }
        log.WriteLine(crossed?"PASS physical mixed-DPI move and return":"SKIP physical mixed-DPI move (no distinct DPI observed)");
    }
    [STAThread] static int Main(string[] args) {
        if(args.Length!=1)return 2;
        Thread.CurrentThread.CurrentCulture=CultureInfo.InvariantCulture;
        using(var log=new StreamWriter(File.Open(args[0],FileMode.CreateNew))) {
            log.AutoFlush=true;
            try {
                int needed;
                var name=new StringBuilder(128);
                Check(GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()),2,name,256,out needed)&&
                    name.ToString().StartsWith("BlinkReader",StringComparison.Ordinal),"ReaderDesktop required");
                string folder=AppDomain.CurrentDomain.BaseDirectory;
                Check(new DirectoryInfo(folder).Name.StartsWith("display-pmv2-",StringComparison.Ordinal),"private run directory required");
                var assembly=Assembly.LoadFrom(Path.Combine(folder,"BlinkView.exe"));
                assembly.GetType("BlinkView.Settings",true).GetField("Temporary").SetValue(null,true);
                var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
                var viewer=(Window)Activator.CreateInstance(assembly.GetType("BlinkView.Viewer",true),Members,null,
                    new object[]{Sample(log),null},CultureInfo.InvariantCulture);
                try {Test(viewer,log);}
                finally {viewer.Close();app.Shutdown();}
                return 0;
            } catch(Exception ex) {log.WriteLine(ex);return 1;}
        }
    }
}
