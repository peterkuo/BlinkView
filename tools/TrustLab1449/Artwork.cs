// Runs only on the dedicated fresh VM. PrintWindow captures the real WPF client,
// including its menu. No desktop capture, postprocessing or global input.
using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

class Artwork {
    const int Width=1600, Height=900;
    [ComImport, Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C")]
    class ActivationManager { }
    [ComImport, Guid("2E941141-7F97-4756-BA1D-9DECDE894A3D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IActivation {
        [PreserveSig] int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string id,
            [MarshalAs(UnmanagedType.LPWStr)] string arguments, uint flags, out uint pid);
    }
    [DllImport("kernel32", CharSet=CharSet.Unicode)] static extern int GetPackageFullName(IntPtr h, ref uint n, StringBuilder name);
    [DllImport("kernel32", CharSet=CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, uint flags, StringBuilder path, ref uint size);
    [DllImport("user32")] static extern bool SetProcessDPIAware();
    [DllImport("user32")] static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
    [DllImport("user32")] static extern bool GetClientRect(IntPtr w, out Rectangle r);
    [DllImport("user32")] static extern bool GetWindowRect(IntPtr w, out Rectangle r);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr w, out int pid);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr w,StringBuilder title,int count);
    [DllImport("user32")] static extern bool SetWindowPos(IntPtr w,IntPtr z,int x,int y,int cx,int cy,uint flags);
    [DllImport("user32")] static extern bool PostMessage(IntPtr w, uint msg, int key, int flags);
    [DllImport("user32")] static extern uint MapVirtualKey(uint key, uint mode);

    static bool Owned(Process p,IntPtr h) {
        int pid;
        return !p.HasExited && h!=IntPtr.Zero && GetWindowThreadProcessId(h,out pid)!=0 && pid==p.Id;
    }
    static void CheckChineseFont() {
        // Require actual glyph mappings, not just a font name in the registry.
        foreach(var face in System.Windows.Media.Fonts.SystemTypefaces) {
            System.Windows.Media.GlyphTypeface glyphs;
            if(!face.TryGetGlyphTypeface(out glyphs)) continue;
            bool complete=true;
            foreach(char code in "\u9583\u8996\u6a94\u6848\u6aa2\u9078\u8a2d\u5b9a") {
                ushort index;
                if(!glyphs.CharacterToGlyphMap.TryGetValue(code,out index) || index==0) {complete=false;break;}
            }
            if(complete) {
                Console.WriteLine("PASS Traditional Chinese menu glyphs in "+face.FontFamily.Source);
                return;
            }
        }
        throw new Exception("VM has no installed WPF font covering the Traditional Chinese menu sample");
    }
    static void CheckLanguage(IntPtr h,string locale) {
        var title=new StringBuilder(512);
        if(GetWindowText(h,title,title.Capacity)==0 || !title.ToString().Contains("BlinkView") ||
            title.ToString().Contains("\u9583\u8996 BlinkView")!=(locale=="zh-TW"))
            throw new Exception("Unexpected BlinkView title language for "+locale);
        Console.WriteLine("PASS viewer title language "+locale);
    }
    static void Press(Process p,IntPtr h,int vk) {
        int flags=1|((int)MapVirtualKey((uint)vk,0)<<16);
        if(!Owned(p,h) || !PostMessage(h,0x100,vk,flags) || !PostMessage(h,0x101,vk,flags|unchecked((int)0xc0000000)))
            throw new Exception("Window key rejected");
        Thread.Sleep(480);
    }
    // Sample each image separately. The four sky gradients distinguish a
    // complete grid from the single, pair, partially loaded and blank states.
    static string samples;
    static bool Matches(Bitmap b,bool grid) {
        if(b.Width!=Width || b.Height!=Height) return false;
        int side=grid?2:1;
        samples="";
        int seen=0;
        for(int i=0;i<side*side;i++) {
            int[] sky=new int[4];
            int shade=0, black=0;
            for(int y=12;y<=90;y+=3) for(int x=10;x<=90;x+=4) {
                var pixel=b.GetPixel((i%side*Width+x*Width/100)/side,(i/side*Height+y*Height/100)/side);
                for(int c=0;c<4 && y<=35;c++) {
                    Color target=ArtworkSamples.Sky(c);
                    if(Math.Abs(pixel.R-target.R)+Math.Abs(pixel.G-target.G)+Math.Abs(pixel.B-target.B)<62) sky[c]++;
                }
                if(y>=55 && pixel.R+pixel.G+pixel.B<365) shade++;
                if(pixel.R+pixel.G+pixel.B==0) black++;
            }
            samples+=" cell"+i+"="+String.Join(",",sky)+"/dark="+shade+"/black="+black;
            // The display order may depend on the current sort. Require
            // a different scene in each cell, not just four nonblank areas.
            int best=0;
            for(int c=1;c<4;c++) if(sky[c]>sky[best])best=c;
            if(sky[best]>=26 && shade>=30 && black<60)seen|=1<<best;
        }
        return seen==(grid?15:1);
    }
    static void Capture(Process p,IntPtr h,string file,bool grid) {
        Thread.Sleep(1750);
        var clock=Stopwatch.StartNew();
        while(clock.ElapsedMilliseconds<16000 && Owned(p,h)) {
            Rectangle client;
            if(!GetClientRect(h,out client) || client.Width!=Width || client.Height!=Height)
                throw new Exception("Unexpected client size "+client);
            using(var frame=new Bitmap(Width,Height,PixelFormat.Format24bppRgb)) {
                using(var g=Graphics.FromImage(frame)) {
                    IntPtr dc=g.GetHdc();
                    try { if(!PrintWindow(h,dc,3)) throw new Exception("PrintWindow failed"); }
                    finally { g.ReleaseHdc(dc); }
                }
                if(Matches(frame,grid)) {
                    using(var f=new FileStream(file,FileMode.CreateNew)) frame.Save(f,ImageFormat.Png);
                    using(var reopened=new Bitmap(file))
                        if(!Matches(reopened,grid)) throw new Exception("PNG verification failed");
                    Console.WriteLine("PASS actual 1600x900 client, matched "+(grid?4:1)+" images"+samples);
                    return;
                }
            }
            Thread.Sleep(300);
        }
        throw new Exception("Missing rendered samples for "+Path.GetFileName(file)+samples);
    }
    [STAThread]
    static int Main(string[] args) {
        try {
            if(args.Length!=5 || (args[4]!="en-US" && args[4]!="zh-TW") ||
               Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
               Environment.GetEnvironmentVariable("GITHUB_REPOSITORY_ID")!="1502487875" ||
               Environment.GetEnvironmentVariable("BV_LAB_MODE")!="fresh" ||
               !args[1].StartsWith("BlinkView.LocalPreflight_1.0.1449.0_") ||
               !args[2].StartsWith("BlinkView.LocalPreflight_") || !args[2].EndsWith("!BlinkView")) return 2;
            SetProcessDPIAware();
            if(args[4]=="zh-TW")CheckChineseFont();
            string album=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Alpine Light");
            Directory.CreateDirectory(album);
            string first=args[4]=="en-US"?ArtworkSamples.Make(album):Path.Combine(album,"01 Ember.png");
            if(!File.Exists(first))throw new Exception("Missing artwork input");
            if(Process.GetProcessesByName("BlinkView").Length!=0) throw new Exception("Existing viewer");
            uint pid;
            var a=(IActivation)new ActivationManager();
            Marshal.ThrowExceptionForHR(a.ActivateApplication(args[2],"--new-window \""+first+"\"",0,out pid));
            using(var p=Process.GetProcessById((int)pid)) {
                uint n=1024, size=32768;
                var name=new StringBuilder((int)n);
                var path=new StringBuilder((int)size);
                if(!QueryFullProcessImageName(p.Handle,0,path,ref size) ||
                   !String.Equals(path.ToString(),args[0],StringComparison.OrdinalIgnoreCase) ||
                   GetPackageFullName(p.Handle,ref n,name)!=0 || name.ToString()!=args[1])
                    throw new Exception("Unexpected viewer identity");
                IntPtr h=IntPtr.Zero;
                Rectangle original=Rectangle.Empty;
                try {
                    for(int i=0;i<120 && !Owned(p,h);i++) {
                        Thread.Sleep(150);
                        p.Refresh();
                        h=p.MainWindowHandle;
                    }
                    Thread.Sleep(900);
                    Rectangle client;
                    // GetWindowRect returns right/bottom in the last two fields.
                    if(!Owned(p,h) || !GetWindowRect(h,out original) || !GetClientRect(h,out client))
                        throw new Exception("No viewer window");
                    // The wrapper already checked the temporary desktop geometry.
                    const uint SWP_NOSENDCHANGING=0x0400;
                    if(!SetWindowPos(h,IntPtr.Zero,0,0,Width+original.Width-original.X-client.Width,
                        Height+original.Height-original.Y-client.Height,20|SWP_NOSENDCHANGING)) throw new Exception("Cannot resize");
                    Thread.Sleep(700);
                    CheckLanguage(h,args[4]);
                    Press(p,h,9); // Tab for file information
                    Capture(p,h,Path.Combine(args[3],"02-single.png"),false);
                    Press(p,h,'X'); // pair
                    Press(p,h,'X'); // 2 x 2
                    Capture(p,h,Path.Combine(args[3],"01-grid.png"),true);
                } finally {
                    if(Owned(p,h) && !original.IsEmpty) {
                        SetWindowPos(h,IntPtr.Zero,original.X,original.Y,original.Width-original.X,original.Height-original.Y,20);
                        Thread.Sleep(400);
                    }
                    if(Owned(p,h)) p.CloseMainWindow();
                    if(!p.WaitForExit(13000) || p.ExitCode!=0) throw new Exception("Viewer did not close normally");
                }
            }
            return 0;
        } catch(Exception e) { Console.Error.WriteLine("FAIL artwork "+e); return 1; }
    }
}
