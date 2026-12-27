using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

static class Smoke {
    [DllImport("kernel32")] static extern uint GetCurrentThreadId();
    [DllImport("user32")] static extern IntPtr GetThreadDesktop(uint thread);
    [DllImport("user32", CharSet=CharSet.Unicode)] static extern bool GetUserObjectInformation(IntPtr obj,int id,StringBuilder data,int length,out int needed);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
    [DllImport("user32", CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd,StringBuilder name,int max);
    [DllImport("user32")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32")] static extern IntPtr SendMessageTimeout(IntPtr hwnd,uint msg,IntPtr w,IntPtr l,uint flags,uint ms,out IntPtr result);
    static int Main(string[] args) {
        try {
            var name=new StringBuilder(256);int bytes;
            if(!GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()),2,name,512,out bytes)||
                !name.ToString().StartsWith("BlinkReader",StringComparison.Ordinal))throw new Exception("Isolated desktop required.");
            var start=new ProcessStartInfo(args[0],"--safe-settings") { UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(args[0]) };
            start.EnvironmentVariables["TEMP"]=start.EnvironmentVariables["TMP"]=
                Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(args[1]),"smoke-temp")).FullName;
            using(var p=Process.Start(start)) {
                try {
                    var w=Stopwatch.StartNew(); bool ready=false;
                    while(w.ElapsedMilliseconds<20000 && !p.HasExited) {
                        p.Refresh();IntPtr h=p.MainWindowHandle,r;uint pid;
                        if(h!=IntPtr.Zero&&IsWindowVisible(h)&&GetWindowThreadProcessId(h,out pid)!=0&&pid==p.Id&&
                            GetClassName(h,name,name.Capacity)>0&&name.ToString().StartsWith("HwndWrapper[",StringComparison.Ordinal)&&
                            p.MainWindowTitle.IndexOf("BlinkView",StringComparison.OrdinalIgnoreCase)>=0&&
                            SendMessageTimeout(h,0,IntPtr.Zero,IntPtr.Zero,2,500,out r)!=IntPtr.Zero) {ready=true;break;}
                        Thread.Sleep(80);
                    }
                    if(!ready)throw new Exception("Missing responsive BlinkView window.");
                    if(!p.CloseMainWindow()||!p.WaitForExit(10000)||p.ExitCode!=0)throw new Exception("Unclean shutdown.");
                } finally {if(!p.HasExited)p.Kill();}
            }
            File.WriteAllText(args[1],"SMOKE PASS isolated responsive viewer + clean exit");return 0;
        } catch(Exception e) {File.WriteAllText(args[1],e.Message);return 1;}
    }
}
