// Observe the application that Windows activates for the registered AUMID.
// TOKEN_QUERY only. No artificial token, new account or policy changes.
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;

class Limited {
    [ComImport, Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C")]
    class ActivationManager { }
    [ComImport, Guid("2E941141-7F97-4756-BA1D-9DECDE894A3D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IActivation {
        [PreserveSig] int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string id,
            [MarshalAs(UnmanagedType.LPWStr)] string arguments, uint flags, out uint pid);
    }
    [DllImport("kernel32", CharSet=CharSet.Unicode)] static extern int GetPackageFullName(IntPtr h,ref uint n,StringBuilder name);
    [DllImport("kernel32", CharSet=CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h,uint flags,StringBuilder path,ref uint size);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr w,out int pid);
    [DllImport("user32")] static extern bool GetClientRect(IntPtr w,out Rectangle r);
    [DllImport("user32")] static extern bool PrintWindow(IntPtr w,IntPtr dc,uint flags);
    [DllImport("advapi32", SetLastError=true)] static extern bool OpenProcessToken(IntPtr process,uint mask,out IntPtr token);
    [DllImport("advapi32", SetLastError=true)] static extern bool GetTokenInformation(IntPtr token,int kind,IntPtr data,int size,out int used);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr handle);
    const int TokenUser=1,TokenGroups=2,TokenElevationType=18,TokenElevation=20,TokenIntegrityLevel=25;

    static T Read<T>(IntPtr token,int kind,Func<IntPtr,T> parse) {
        // Fixed-size DWORD classes can return ERROR_BAD_LENGTH on a zero-size call.
        int size=4,used;
        if(kind!=TokenElevation && kind!=TokenElevationType) {
            if(GetTokenInformation(token,kind,IntPtr.Zero,0,out size) || Marshal.GetLastWin32Error()!=122 || size<=0)
                throw new Win32Exception(Marshal.GetLastWin32Error(),"Cannot size information class "+kind);
        }
        IntPtr buffer=Marshal.AllocHGlobal(size);
        try {
            if(!GetTokenInformation(token,kind,buffer,size,out used)) throw new Win32Exception();
            return parse(buffer);
        } finally { Marshal.FreeHGlobal(buffer); }
    }
    static string Sid(IntPtr data) { return new SecurityIdentifier(Marshal.ReadIntPtr(data)).Value; }
    static string AdminGroup(IntPtr data) {
        // x64 TOKEN_GROUPS uses eight-byte alignment and 16-byte SID_AND_ATTRIBUTES.
        int count=Marshal.ReadInt32(data);
        for(int i=0;i<count;i++) {
            IntPtr group=IntPtr.Add(data,8+16*i);
            if(Sid(group)!="S-1-5-32-544") continue;
            int flags=Marshal.ReadInt32(group,8);
            return (flags&4)!=0?"enabled":(flags&16)!=0?"deny-only":"disabled";
        }
        return "absent";
    }
    static bool Inspect(Process process,string role,out string user) {
        IntPtr token;
        if(!OpenProcessToken(process.Handle,8,out token)) throw new Win32Exception();
        try {
            user=Read<string>(token,TokenUser,Sid);
            string integrity=Read<string>(token,TokenIntegrityLevel,Sid);
            string admin=Read<string>(token,TokenGroups,AdminGroup);
            int elevation=Read<int>(token,TokenElevation,Marshal.ReadInt32);
            int type=Read<int>(token,TokenElevationType,Marshal.ReadInt32);
            Console.WriteLine("Token {0} integrity={1} administrators={2} elevated={3} elevationType={4}",
                role,integrity,admin,elevation,type);
            return integrity=="S-1-16-8192" && elevation==0 && (type==1 || type==3) &&
                   (admin=="deny-only" || admin=="absent");
        } finally { CloseHandle(token); }
    }
    static bool Owns(Process p,IntPtr h) {
        int owner;
        return !p.HasExited && h!=IntPtr.Zero && GetWindowThreadProcessId(h,out owner)!=0 && owner==p.Id;
    }
    static void CheckBlue(Process p) {
        var clock=Stopwatch.StartNew();
        while(clock.ElapsedMilliseconds<22000 && !p.HasExited) {
            Thread.Sleep(160);
            p.Refresh();
            IntPtr h=p.MainWindowHandle;
            Rectangle size;
            if(!Owns(p,h) || !GetClientRect(h,out size) || size.Width<100 || size.Height<100) continue;
            using(var b=new Bitmap(size.Width,size.Height)) {
                using(var g=Graphics.FromImage(b)) {
                    IntPtr dc=g.GetHdc();
                    try { if(!PrintWindow(h,dc,3)) continue; }
                    finally { g.ReleaseHdc(dc); }
                }
                int hits=0;
                for(int y=-3;y<=3;y++) for(int x=-3;x<=3;x++) {
                    Color c=b.GetPixel(size.Width/2+x*10,size.Height/2+y*10);
                    if(c.B>170 && c.R<80 && c.G<80) hits++;
                }
                if(hits>=40) { Console.WriteLine("Token probe PNG matched {0}/49 samples",hits); return; }
            }
        }
        throw new Exception("No rendered PNG on the activated viewer");
    }
    [STAThread]
    static int Main(string[] args) {
        try {
            if(args.Length!=4 || IntPtr.Size!=8 ||
               Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
               Environment.GetEnvironmentVariable("GITHUB_REPOSITORY_ID")!="1502487875" ||
               Environment.GetEnvironmentVariable("BV_LAB_MODE")!="fresh" ||
               !args[1].StartsWith("BlinkView.LocalPreflight_1.0.1449.0_") ||
               !args[2].StartsWith("BlinkView.LocalPreflight_") || !args[2].EndsWith("!BlinkView")) return 2;
            if(Process.GetProcessesByName("BlinkView").Length!=0) throw new Exception("Existing viewer");
            string parent,user;
            using(var self=Process.GetCurrentProcess()) Inspect(self,"caller",out parent);
            uint pid;
            var a=(IActivation)new ActivationManager();
            Marshal.ThrowExceptionForHR(a.ActivateApplication(args[2],"--new-window \""+args[3]+"\"",0,out pid));
            bool medium;
            using(var p=Process.GetProcessById((int)pid)) {
                uint size=32768,n=1024;
                var path=new StringBuilder((int)size);
                var name=new StringBuilder((int)n);
                if(!QueryFullProcessImageName(p.Handle,0,path,ref size) ||
                    !String.Equals(path.ToString(),args[0],StringComparison.OrdinalIgnoreCase) ||
                    GetPackageFullName(p.Handle,ref n,name)!=0 || name.ToString()!=args[1])
                    throw new Exception("Wrong activation identity");
                try {
                    CheckBlue(p);
                    medium=Inspect(p,"BlinkView",out user);
                    if(user!=parent) throw new Exception("Unexpected user");
                } finally {
                    if(Owns(p,p.MainWindowHandle)) p.CloseMainWindow();
                    if(!p.WaitForExit(13000) || p.ExitCode!=0) throw new Exception("Viewer exit");
                }
            }
            Console.WriteLine("PASS same user, exact MSIX and EXE, PNG, normal close");
            Console.WriteLine(medium?"PASS non-elevated medium integrity viewer on the existing Server account":
                "::warning::INCONCLUSIVE non-elevated display. The activated viewer did not meet the medium integrity test.");
            Console.WriteLine("Windows 11 standard account and Store acquisition remain untested.");
            return 0;
        } catch(Exception e) { Console.Error.WriteLine("FAIL token observation "+e); return 1; }
    }
}
