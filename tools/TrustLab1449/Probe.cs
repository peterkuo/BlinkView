using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

class Probe {
    [ComImport, Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C")]
    class ActivationManager { }
    [ComImport, Guid("2E941141-7F97-4756-BA1D-9DECDE894A3D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IActivation {
        [PreserveSig] int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string id,
            [MarshalAs(UnmanagedType.LPWStr)] string arguments, uint flags, out uint pid);
    }
    [DllImport("kernel32", CharSet=CharSet.Unicode)]
    static extern int GetPackageFullName(IntPtr h, ref uint n, StringBuilder name);
    [DllImport("user32")] static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
    [DllImport("user32")] static extern bool GetClientRect(IntPtr w, out Rectangle r);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr w, out int pid);
    static void WaitImage(Process p) {
        Stopwatch sw=Stopwatch.StartNew();
        int best=0;
        while (sw.ElapsedMilliseconds<22000 && !p.HasExited) {
            Thread.Sleep(160);
            p.Refresh();
            IntPtr h=p.MainWindowHandle;
            int pid; Rectangle r;
            if(h==IntPtr.Zero || GetWindowThreadProcessId(h,out pid)==0 || pid!=p.Id ||
                !GetClientRect(h,out r) || r.Width<100 || r.Height<100) continue;
            using (Bitmap b=new Bitmap(r.Width,r.Height)) {
                using (Graphics g=Graphics.FromImage(b)) {
                    IntPtr dc=g.GetHdc();
                    try { if(!PrintWindow(h,dc,3)) continue; } finally { g.ReleaseHdc(dc); }
                }
                int hits=0;
                for(int j=-3;j<=3;j++) for(int i=-3;i<=3;i++) {
                    Color c=b.GetPixel(r.Width/2+i*10,r.Height/2+j*10);
                    if(c.G>145 && c.R<80 && c.B<105) hits++;
                }
                best=Math.Max(best,hits);
                if (hits>=40) { Console.WriteLine("PASS rendered green JPEG {0}/49 samples",hits); return; }
            }
        }
        throw new Exception("No matching pixels, best="+best+" exit="+(p.HasExited?p.ExitCode.ToString():"no"));
    }
    [STAThread]
    static int Main(string[] args) {
        try {
            if (Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
                Environment.GetEnvironmentVariable("GITHUB_REPOSITORY_ID")!="1502487875") return 2;
            string img=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"green image.jpg");
            using (Bitmap b=new Bitmap(400,300)) {
                using (Graphics g=Graphics.FromImage(b)) g.Clear(Color.FromArgb(18,202,54));
                b.Save(img,ImageFormat.Jpeg);
            }
            string cmd="--new-window \""+img+"\"";
            bool packaged=args.Length==3;
            Process p;
            if(packaged) {
                uint pid;
                var a=(IActivation)new ActivationManager();
                Marshal.ThrowExceptionForHR(a.ActivateApplication(args[1],cmd,0,out pid));
                p=Process.GetProcessById((int)pid);
            } else p=Process.Start(new ProcessStartInfo(args[0],cmd){ UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(args[0]) });
            using (p) {
                if(!String.Equals(p.MainModule.FileName,args[0],StringComparison.OrdinalIgnoreCase)) throw new Exception("Wrong process");
                uint n=1024;
                StringBuilder name=new StringBuilder((int)n);
                int hr=GetPackageFullName(p.Handle,ref n,name);
                if(packaged?(hr!=0 || name.ToString()!=args[2]):hr!=15700) throw new Exception("Unexpected identity "+hr+" "+name);
                Console.WriteLine("PASS process identity "+(packaged?name.ToString():"Portable"));
                WaitImage(p);
                if(!p.CloseMainWindow() || !p.WaitForExit(13000) || p.ExitCode!=0) throw new Exception("Unclean exit");
                Console.WriteLine("PASS normal close");
            }
            return 0;
        } catch(Exception e) { Console.Error.WriteLine("FAIL probe "+e); return 1; }
    }
}
