// VM-only. Drive the application's Custom Open 1 action, not an Enter shortcut,
// not a direct alias launch. Only the single generated EFU entry is in scope.
// https://www.voidtools.com/forum/viewtopic.php?t=14491  (command IDs)
// https://www.voidtools.com/forum/viewtopic.php?p=60376  (custom open)
// https://www.voidtools.com/support/everything/command_line_options/
using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

static class EverythingProbe {
    const int Command=0x111, CustomOpen1=41512, FileExit=40013;
    const int ListCount=0x1004, SelectedCount=0x1032;
    delegate bool Visit(IntPtr hwnd,IntPtr state);
    [DllImport("user32.dll")] static extern bool EnumWindows(Visit visit,IntPtr state);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent,Visit visit,IntPtr state);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr h,StringBuilder name,int count);
    [DllImport("user32.dll")] static extern int GetDlgCtrlID(IntPtr h);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h,out int pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h,out Rectangle r);
    [DllImport("user32.dll",SetLastError=true)]
    static extern IntPtr SendMessageTimeout(IntPtr h,int msg,IntPtr w,IntPtr l,uint flags,uint timeout,out IntPtr result);
    [DllImport("user32.dll",EntryPoint="SendMessageTimeoutW",ExactSpelling=true,CharSet=CharSet.Unicode,SetLastError=true)]
    static extern IntPtr ReadTextTimeout(IntPtr h,int msg,IntPtr length,StringBuilder text,uint flags,uint timeout,out IntPtr result);
    [DllImport("user32.dll",SetLastError=true)]
    static extern bool PostMessage(IntPtr h,int msg,IntPtr w,IntPtr l);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int GetPackageFullName(IntPtr handle,ref uint size,StringBuilder name);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool QueryFullProcessImageName(IntPtr handle,uint flags,StringBuilder name,ref uint size);

    static bool Owns(Process p,IntPtr h) {
        int pid;
        return !p.HasExited && h!=IntPtr.Zero && GetWindowThreadProcessId(h,out pid)!=0 && pid==p.Id;
    }
    static string ClassName(IntPtr h) {
        var name=new StringBuilder(256);
        GetClassName(h,name,name.Capacity);
        return name.ToString();
    }
    static int Send(Process p,IntPtr h,int msg,int id) {
        IntPtr result;
        if(!Owns(p,h))throw new IOException("Unexpected window owner");
        if(SendMessageTimeout(h,msg,new IntPtr(id),IntPtr.Zero,2,5000,out result)==IntPtr.Zero)
            throw new IOException("Everything message failed: "+msg+"/"+id+" error="+Marshal.GetLastWin32Error());
        return result.ToInt32();
    }
    static void PostCommand(Process p,IntPtr main,int id) {
        if(!Owns(p,main)||!ClassName(main).StartsWith("EVERYTHING_",StringComparison.OrdinalIgnoreCase))
            throw new IOException("Unexpected Everything command target");
        if(!PostMessage(main,Command,new IntPtr(id),IntPtr.Zero))
            throw new IOException("Cannot queue Everything command "+id+" error="+Marshal.GetLastWin32Error());
        Console.WriteLine("Queued WM_COMMAND {0} on Everything PID={1} HWND={2}",id,p.Id,main);
    }
    // Only inspect the generated lab instance. Cross-process GetWindowText
    // cannot read control text; bound WM_GETTEXT even on a blocked UI thread.
    static string Caption(Process p,IntPtr h) {
        if(!Owns(p,h))return "<gone>";
        var s=new StringBuilder(512);
        IntPtr result;
        if(ReadTextTimeout(h,0x000D,new IntPtr(s.Capacity),s,2,200,out result)==IntPtr.Zero)
            return "<unavailable "+Marshal.GetLastWin32Error()+">";
        return s.ToString().Replace('\r',' ').Replace('\n',' ');
    }
    static void ReportWindows(Process p,IntPtr main) {
        if(p.HasExited){Console.WriteLine("Everything exited with {0}",p.ExitCode);return;}
        int remaining=16;
        EnumWindows(delegate(IntPtr h,IntPtr unused) {
            if(!Owns(p,h)||!IsWindowVisible(h))return true;
            Console.WriteLine("Everything window PID={0} HWND={1} class={2} title={3}",p.Id,h,ClassName(h),Caption(p,h));
            if(h!=main)EnumChildWindows(h,delegate(IntPtr child,IntPtr ignored) {
                if(!Owns(p,child)||!IsWindowVisible(child))return true;
                string cls=ClassName(child);
                if(cls=="Static"||cls=="Button"||cls=="SysLink")
                    Console.WriteLine("Everything dialog {0} id={1} text={2}",cls,GetDlgCtrlID(child),Caption(p,child));
                return --remaining>0;
            },IntPtr.Zero);
            return --remaining>0;
        },IntPtr.Zero);
    }

    static IntPtr SelectResult(Process p) {
        // -select-top-result normally selects the sole item. Some builds process
        // startup switches before the EFU has populated. In that case send Home
        // directly to our one-item list, never to the foreground application.
        var clock=Stopwatch.StartNew();
        string last="No top-level window";
        bool requested=false;
        while(clock.ElapsedMilliseconds<12000 && !p.HasExited) {
            Thread.Sleep(100);
            p.Refresh();
            IntPtr main=p.MainWindowHandle;
            if(!Owns(p,main))continue;
            string cls=ClassName(main);
            last="main="+cls;
            if(!cls.StartsWith("EVERYTHING",StringComparison.OrdinalIgnoreCase))continue;
            IntPtr list=IntPtr.Zero;
            EnumChildWindows(main,delegate(IntPtr h,IntPtr unused) {
                if(!Owns(p,h) || !IsWindowVisible(h) || ClassName(h)!="SysListView32")return true;
                if(GetDlgCtrlID(h)==10020){list=h;return false;}
                if(list==IntPtr.Zero)list=h;
                return true;
            },IntPtr.Zero);
            if(list==IntPtr.Zero)continue;
            int count=Send(p,list,ListCount,0),selected=Send(p,list,SelectedCount,0);
            last+=" listID="+GetDlgCtrlID(list)+" count="+count+" selected="+selected;
            if(count>1)throw new IOException("Unexpected result scope: "+last);
            if(count!=1)continue;
            if(selected==1) {
                Console.WriteLine("Everything PID={0} HWND={1} {2}",p.Id,main,last);
                return main;
            }
            if(!requested && clock.ElapsedMilliseconds>1000) {
                Send(p,list,0x100,0x24);
                Send(p,list,0x101,0x24);
                requested=true;
            }
        }
        throw new IOException("No unique selected EFU item: "+last+" exited="+p.HasExited);
    }

    static Process WaitForViewer(string exe,string full) {
        var clock=Stopwatch.StartNew();
        while(clock.ElapsedMilliseconds<18000) {
            Thread.Sleep(100);
            var opened=Process.GetProcessesByName("BlinkView");
            if(opened.Length>1)throw new IOException("Unexpected additional viewer");
            if(opened.Length==0)continue;
            Process p=opened[0];
            uint n=32768;
            var buffer=new StringBuilder((int)n);
            if(!QueryFullProcessImageName(p.Handle,0,buffer,ref n) ||
               !exe.Equals(buffer.ToString(),StringComparison.OrdinalIgnoreCase))
                throw new IOException("Unexpected viewer path");
            buffer.Clear();
            n=(uint)buffer.Capacity;
            int status=GetPackageFullName(p.Handle,ref n,buffer);
            if(status!=0 || buffer.ToString()!=full)
                throw new IOException("Unexpected MSIX identity: "+status);
            Console.WriteLine("PASS Custom Open 1 process PID={0} package={1}",p.Id,full);
            return p;
        }
        throw new IOException("Custom Open 1 did not launch BlinkView via the execution alias");
    }
    static void WaitForImage(Process p,string file) {
        var clock=Stopwatch.StartNew();
        int best=0;
        bool title=false;
        while(clock.ElapsedMilliseconds<20000 && !p.HasExited) {
            Thread.Sleep(130);
            p.Refresh();
            IntPtr h=p.MainWindowHandle;
            Rectangle r;
            if(!Owns(p,h)||!GetClientRect(h,out r)||r.Width<100||r.Height<100)continue;
            title=p.MainWindowTitle.IndexOf(file,StringComparison.OrdinalIgnoreCase)>=0;
            using(var image=new Bitmap(r.Width,r.Height)) {
                using(var g=Graphics.FromImage(image)) {
                    var dc=g.GetHdc();
                    try {if(!PrintWindow(h,dc,3))continue;} finally {g.ReleaseHdc(dc);}
                }
                int hits=0;
                for(int y=-3;y<=3;y++)for(int x=-3;x<=3;x++) {
                    var c=image.GetPixel(r.Width/2+x*10,r.Height/2+y*10);
                    if(c.R>195 && c.G>=45 && c.G<=145 && c.B<80)hits++;
                }
                best=Math.Max(best,hits);
                if(title&&hits>=40) {
                    Console.WriteLine("PASS exact photo title and {0}/49 orange center samples",hits);
                    return;
                }
            }
        }
        throw new IOException("Image not verified: orange="+best+" title="+title);
    }

    static bool InLab(string[] args,string dir) {
        if(args.Length!=5 || (args[4]!="1448" && args[4]!="1449") ||
           Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
           Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
           Environment.GetEnvironmentVariable("GITHUB_REPOSITORY_ID")!="1502487875" ||
           Environment.GetEnvironmentVariable("GITHUB_REF")!="refs/heads/codex/msix-lab-1449" ||
           Environment.GetEnvironmentVariable("GITHUB_JOB")!="lab" ||
           Environment.GetEnvironmentVariable("BV_LAB_MODE")!="upgrade")return false;
        string alias=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            @"Microsoft\WindowsApps\BlinkViewStore.exe");
        string folder=Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP"),"blink-trust-1449","Everything-"+args[4]);
        string expected=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "WindowsApps",args[3],"BlinkView","BlinkView.exe");
        const string name="BlinkView.LocalPreflight";
        return dir.Equals(folder,StringComparison.OrdinalIgnoreCase) &&
               alias.Equals(args[0],StringComparison.OrdinalIgnoreCase) &&
               expected.Equals(args[1],StringComparison.OrdinalIgnoreCase) &&
               args[2].StartsWith(name+"_",StringComparison.Ordinal) &&
               args[3]==name+"_1.0."+args[4]+".0_x64__"+args[2].Substring(name.Length+1);
    }
    static int Main(string[] args) {
        try {
            string dir=AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
            if(!InLab(args,dir))throw new IOException("Refusing to run outside the disposable upgrade VM");
            string file="Image sample "+args[4]+".png";
            string image=Path.Combine(dir,file);
            using(var sample=new Bitmap(640,480)) {
                using(var g=Graphics.FromImage(sample))g.Clear(Color.FromArgb(241,91,18));
                sample.Save(image,ImageFormat.Png);
            }
            var encoding=new UTF8Encoding(true);
            string ini=Path.Combine(dir,"Everything.ini"),efu=Path.Combine(dir,"one.efu");
            File.WriteAllLines(efu,new[]{"Filename,Size,Date Modified,Date Created,Attributes",
                "\""+image+"\","+new FileInfo(image).Length+",,,32"},encoding);
            File.WriteAllLines(ini,new[]{"[Everything]","run_as_admin=0","run_in_background=0",
                "auto_include_fixed_volumes=0","auto_include_fixed_refs_volumes=0","auto_include_fixed_fat_volumes=0",
                "show_setup_wizard=0","check_for_updates_on_startup=0","file_custom_open_1_keys=8529",
                "custom_open_command01=$exec(\""+args[0]+"\" \"%1\")"},encoding);
            string cmd="-instance BV"+Guid.NewGuid().ToString("N").Substring(0,12)+
                " -config \""+ini+"\" -no-auto-index -read-only -no-db -filelist \""+efu+"\" -select-top-result -focus-results";
            var start=new ProcessStartInfo(Path.Combine(dir,"Everything.exe"),cmd){UseShellExecute=false,WorkingDirectory=dir};
            using(var everything=Process.Start(start)) {
                IntPtr main=IntPtr.Zero;
                bool verified=false;
                try {
                    main=SelectResult(everything);
                    if(Process.GetProcessesByName("BlinkView").Length!=0)throw new IOException("Viewer already running");
                    // The command can enter a nested dialog/message loop. Its
                    // return is not the success signal: verify the actual app.
                    PostCommand(everything,main,CustomOpen1);
                    using(var viewer=WaitForViewer(args[1],args[3])) {
                        try {WaitForImage(viewer,file);}
                        finally {
                            viewer.Refresh();
                            if(Owns(viewer,viewer.MainWindowHandle))viewer.CloseMainWindow();
                            if(!viewer.WaitForExit(13000)||viewer.ExitCode!=0)
                                throw new IOException("Unclean viewer exit");
                        }
                    }
                    verified=true;
                } finally {
                    if(!verified)ReportWindows(everything,main);
                    if(Owns(everything,main))PostCommand(everything,main,FileExit);
                    if(!everything.WaitForExit(5000)) {
                        if(verified)ReportWindows(everything,main);
                        everything.Kill();
                        everything.WaitForExit(5000);
                        if(verified)throw new IOException("Everything did not exit on request");
                        Console.WriteLine("Stopped the failed Everything lab process after timeout");
                    }
                }
            }
            Console.WriteLine("PASS Everything 1.5.0.1404a File > Custom Open 1 via MSIX alias, version "+args[4]);
            return 0;
        } catch(Exception ex) {Console.Error.WriteLine("FAIL Everything integration "+ex);return 1;}
    }
}
