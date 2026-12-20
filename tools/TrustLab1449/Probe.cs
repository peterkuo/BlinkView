using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Collections.Generic;
using System.Reflection;

public sealed class AppCheck : MarshalByRefObject {
    static string Choices(Type shell) {
        var result=new StringBuilder();
        foreach(string ext in (string[])shell.GetField("DefaultFormats",BindingFlags.NonPublic|BindingFlags.Static).GetValue(null)) {
            var key=@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\"+ext+@"\UserChoice";
            result.Append(ext).Append(Microsoft.Win32.Registry.GetValue(key,"ProgId","")).Append('|');
        }
        return result.ToString();
    }
    // Single uncompressed 16-bit RGGB strip. No embedded preview, no camera or user data.
    static string Raw(string exe) {
        string path=Path.Combine(Path.GetTempPath(),"lab-"+Guid.NewGuid().ToString("N")+".dng");
        using(var b=new BinaryWriter(File.Create(path))) {
            b.Write((ushort)0x4949); b.Write((ushort)42); b.Write(8); b.Write((ushort)20);
            Action<int,int,int,int> tag=(id,type,n,value)=>{b.Write((ushort)id); b.Write((ushort)type); b.Write(n); b.Write(value);};
            tag(254,4,1,0);tag(256,4,1,512);tag(257,4,1,384);tag(258,3,1,16);
            tag(259,3,1,1);tag(262,3,1,32803);tag(271,2,4,0x42414c);tag(272,2,4,0x574152);
            tag(273,4,1,512);tag(277,3,1,1);tag(278,4,1,384);tag(279,4,1,512*384*2);
            tag(284,3,1,1);tag(33421,3,2,0x20002);tag(33422,1,4,0x02010100);
            tag(50706,1,4,0x401);tag(50707,1,4,0x101);tag(50717,4,1,65535);
            tag(50721,10,9,256);tag(50778,3,1,21);b.Write(0);
            b.BaseStream.Position=256;
            for(int i=0;i<9;i++){b.Write(i%4==0?1:0);b.Write(1);}
            b.BaseStream.Position=512;
            for(int y=0;y<384;y++) for(int x=0;x<512;x++) b.Write((ushort)(3000+96*x+12*y));
        }
        // The binary session starts with a little-endian request ID, never a text BOM.
        // Verify actual transmitted bytes on a loopback pipe before running the worker.
        var echo=new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,"header"){
            UseShellExecute=false,RedirectStandardInput=true,RedirectStandardOutput=true,CreateNoWindow=true};
        int header;
        using(var test=Process.Start(echo)) {
            var input=new BinaryWriter(test.StandardInput.BaseStream);
            input.Write(1);input.Flush();
            header=new BinaryReader(test.StandardOutput.BaseStream).ReadInt32();
            test.WaitForExit();
        }
        if(header!=1) {
            Console.WriteLine("P2 binary loopback initial header 0x"+header.ToString("X8"));
            Console.InputEncoding=new UTF8Encoding(false);
        }
        using(var p=Process.Start(new ProcessStartInfo(exe,"--raw-session"){
                WorkingDirectory=Path.GetDirectoryName(exe),WindowStyle=ProcessWindowStyle.Hidden,
                UseShellExecute=false,RedirectStandardInput=true,RedirectStandardOutput=true,CreateNoWindow=true})) {
            using(var input=new BinaryWriter(p.StandardInput.BaseStream))
            using(var output=new BinaryReader(p.StandardOutput.BaseStream)) {
                input.Write(1); input.Write((byte)1); input.Write(path); input.Flush();
                byte[] bytes=output.ReadBytes(512*384*3+8);
                if(bytes.Length!=512*384*3+8 || output.ReadInt32()!=1) {
                    p.WaitForExit(2000);
                    throw new Exception("RAW bytes "+bytes.Length+" exit "+(p.HasExited?p.ExitCode.ToString():"unknown"));
                }
                input.Close();
                if(!p.WaitForExit(5000)||p.ExitCode!=0) throw new Exception("RAW session failed");
                if(bytes.Length!=512*384*3+8||BitConverter.ToInt32(bytes,0)!=512||BitConverter.ToInt32(bytes,4)!=384||
                    bytes[8]==bytes[bytes.Length-3])throw new Exception("Invalid RAW output");
                using(var sha=System.Security.Cryptography.SHA256.Create())return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","");
            }
        }
    }
    public void CheckExtras(string phase) {
        const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Static;
        var a=Assembly.LoadFrom(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"BlinkView.exe"));
        var t=a.GetType("BlinkView.PackageExtras",true);
        Func<string,bool,object> call=(verb,ff)=>t.GetMethod(verb,flags).Invoke(null,new object[]{ff});
        string plugins=(string)call("Folder",false), native=(string)call("Folder",true);
        var catalog=a.GetType("BlinkView.OptionalPlugins",true);
        string manifest=Path.Combine(plugins,"sample49","plugin.json");
        string exe=Path.Combine(native,"ffprobe.exe");
        bool setup=phase=="setup", expected=phase=="confirmed";
        if(setup) {
            Directory.CreateDirectory(Path.GetDirectoryName(manifest));
            Directory.CreateDirectory(Path.Combine(plugins,"photo-info"));
            Directory.CreateDirectory(native);
            const string example=@"{""api"":1,""id"":""sample49"",""name"":""Lab"",""entries"":[{""kind"":""font"",""key"":""choice"",""families"":[""Arial""]}]}";
            File.WriteAllText(manifest,example);
            string module=Directory.CreateDirectory(Path.Combine(plugins,"module49")).FullName;
            File.WriteAllText(Path.Combine(module,"plugin.json"),@"{""api"":1,""id"":""module49"",""name"":""Test"",""entries"":[{""kind"":""text"",""key"":""echo"",""type"":""LabProvider""}]}");
            File.Copy(Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location),"module49.dll"),Path.Combine(module,"module49.dll"));
            File.WriteAllText(Path.Combine(plugins,"photo-info","plugin.json"),example.Replace("sample49","photo-info"));
            // Never execute this text marker. The test checks only directory selection.
            File.WriteAllText(exe,"not-a-binary");
        }
        if(phase=="changed") {
            File.WriteAllText(manifest,File.ReadAllText(manifest).Replace("Arial","Roman"));
            File.WriteAllText(exe,"NOT-A-BINARY");
        }
        var loader=a.GetType("BlinkView.FFmpegPaths",true);
        string selected=(string)loader.GetProperty("Folder",flags).GetValue(null,null);
        if(selected!=(expected?native:Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"native","ffmpeg")))
            throw new Exception("Wrong FFmpeg directory: "+phase);
        if((bool)catalog.GetMethod("Installed").Invoke(null,new object[]{"sample49"})!=expected)
            throw new Exception("Wrong plugin set: "+phase);
        var bind=catalog.GetMethod("LoadMethod",flags).MakeGenericMethod(typeof(Func<string,string>));
        var echo=(Func<string,string>)bind.Invoke(null,new object[]{"module49","LabProvider","Echo"});
        if(expected?(echo==null||echo("49")!="verified:49"):echo!=null)throw new Exception("Wrong DLL approval "+phase);
        string official=(string)catalog.GetMethod("DirectoryFor").Invoke(null,new object[]{"photo-info"});
        if(official!=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"plugins","photo-info"))
            throw new Exception("Official plugin overridden");
        if(expected) {
            call("Revoke",true);
            if((bool)loader.GetMethod("CanLoad",flags).Invoke(null,null))throw new Exception("Revoked FFmpeg still active");
            if(!(bool)call("Approve",true))throw new Exception("Reapproval failed");
        }
        foreach(bool ff in new[]{true,false}) {
            if((bool)call("Allowed",ff)!=expected)throw new Exception("Consent mismatch: "+phase);
            if(setup || phase=="changed") {
                if(!(bool)call("Approve",ff)||!(bool)call("Allowed",ff))throw new Exception("Approval failed");
                if(phase=="changed")call("Revoke",ff);
            }
        }
    }
    public string CheckCodec() {
        const BindingFlags flags=BindingFlags.Static|BindingFlags.NonPublic;
        var a=Assembly.LoadFrom(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"BlinkView.exe"));
        var trust=a.GetType("BlinkView.PackageExtras",true);
        var work=Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
        var ff=new object[]{true};
        var dir=(string)trust.GetMethod("Folder",flags).Invoke(null,ff);
        if((bool)trust.GetMethod("Allowed",flags).Invoke(null,ff))throw new Exception("Should start with no consent");
        // Replace only our synthetic marker in the disposable package-local directory.
        string stub=Path.Combine(dir,"ffprobe.exe");
        if(File.ReadAllText(stub)!="NOT-A-BINARY")throw new Exception("Not the expected lab marker");
        File.Delete(stub);
        var files=Directory.GetFiles(Path.Combine(work,"media-test"),"*.dll");
        if(files.Length!=4)throw new Exception("Expected four codec DLLs");
        foreach(var file in files)File.Copy(file,Path.Combine(dir,Path.GetFileName(file)));
        if(!(bool)trust.GetMethod("Approve",flags).Invoke(null,ff))throw new Exception("Approval");
        var decoder=a.GetType("BlinkView.HeicFastDecoder",true);
        if(!(bool)decoder.GetMethod("EnsureDlls",flags).Invoke(null,null))
            throw new Exception("Cannot initialize FFmpeg: "+decoder.GetField("dllError",flags).GetValue(null));
        object[] args={Path.Combine(work,"media-test.webp"),0,null};
        var fast=a.GetType("BlinkView.FastImageDecoder",true);
        if(!(bool)fast.GetMethod("TryReadWebp").Invoke(null,args))throw new Exception("FFmpeg WebP");
        var bitmap=args[2].GetType().GetField("Bitmap").GetValue(args[2]);
        var bt=bitmap.GetType();
        int w=(int)bt.GetProperty("PixelWidth").GetValue(bitmap,null),h=(int)bt.GetProperty("PixelHeight").GetValue(bitmap,null);
        if(w!=640||h!=480)throw new Exception("Dimensions");
        byte[] pixels=new byte[4*w*h];
        bt.GetMethod("CopyPixels",new[]{typeof(Array),typeof(int),typeof(int)}).Invoke(bitmap,new object[]{pixels,4*w,0});
        int hits=0;
        for(int i=0;i<pixels.Length;i+=4)if(pixels[i]>245&&pixels[i+1]<10&&pixels[i+2]<10)hits++;
        if(hits!=w*h)throw new Exception("Blue pixels "+hits);
        var modules=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using(var process=Process.GetCurrentProcess())foreach(ProcessModule m in process.Modules)modules.Add(m.FileName);
        foreach(var file in files)if(!modules.Contains(Path.Combine(dir,Path.GetFileName(file))))throw new Exception("Module path");
        trust.GetMethod("Revoke",flags).Invoke(null,ff);
        return "PASS approved codec modules=4 webp=640x480 blue="+hits;
    }
    public string CheckPeer() {
        var a=Assembly.LoadFrom(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"BlinkView.exe"));
        var shell=a.GetType("BlinkView.WindowsIntegration",true);
        Func<string,bool> query=method=>(bool)shell.GetMethod(method).Invoke(null,null);
        if(!query("IsExplorerShortcutRunning")||query("OwnsRunningShortcut"))throw new Exception("Portable shortcut ownership");
        shell.GetMethod("StartExplorerShortcut").Invoke(null,null);
        try {
            shell.GetMethod("StopExplorerShortcut").Invoke(null,null);
            throw new Exception("A foreign stop should be refused");
        } catch(TargetInvocationException ex) { if(!(ex.InnerException is InvalidOperationException))throw; }
        if(!query("IsExplorerShortcutRunning")||query("OwnsRunningShortcut"))throw new Exception("Foreign shortcut changed");
        return "PASS foreign helper detected";
    }
    public string Inspect(string phase) {
        string root=AppDomain.CurrentDomain.BaseDirectory;
        var assembly=Assembly.LoadFrom(Path.Combine(root,"BlinkView.exe"));
        var plugs=assembly.GetType("BlinkView.OptionalPlugins",true);
        var shell=assembly.GetType("BlinkView.WindowsIntegration",true);
        var prefs=assembly.GetType("BlinkView.Settings",true);
        object settings=prefs.GetMethod("Read").Invoke(null,null);
        int width=(int)prefs.GetField("WindowWidth").GetValue(settings);
        bool packaged=phase!="portable" && phase!="after";
        if(width!=(packaged?814:788)) throw new Exception("Unexpected settings width "+width);
        foreach(string id in new[]{"pdf-text","photo-info","detail-view","pdf-colors","pdf-fonts","google-translate"})
            if(!(bool)plugs.GetMethod("Installed").Invoke(null,new object[]{id})) throw new Exception("Missing "+id);
        bool enabled=(bool)plugs.GetMethod("Enabled",BindingFlags.NonPublic|BindingFlags.Static).Invoke(null,new object[]{"detail-view"});
        if(enabled!=(phase!="read")) throw new Exception("Unexpected plugin state "+phase+" enabled="+enabled);
        var paths=assembly.GetType("BlinkView.PackagePaths",false);
        if(packaged && paths==null)throw new Exception("Missing path gate");
        if(paths!=null) {
            Func<string,string> get=k=>(string)paths.GetProperty(k,BindingFlags.NonPublic|BindingFlags.Static).GetValue(null,null);
            var family=get("FamilyName");
            if(packaged!=(family.Length!=0))throw new Exception("Identity mismatch");
            if(packaged) {
                string prefix=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Packages",family);
                if(get("Scope")!="."+family||get("SettingsRoot")!=get("DataRoot")||
                   !String.Equals(get("DataRoot"),Path.Combine(prefix,"LocalCache","BlinkView"),StringComparison.OrdinalIgnoreCase)||
                   !String.Equals(get("TempRoot").TrimEnd('\\'),Path.Combine(prefix,"TempState"),StringComparison.OrdinalIgnoreCase))
                    throw new Exception("Path mismatch "+get("DataRoot")+" "+get("TempRoot"));
                string marker=(string)assembly.GetType("BlinkView.WindowPeer",true).GetField("Marker",BindingFlags.NonPublic|BindingFlags.Static).GetValue(null);
                if(!marker.EndsWith("."+family,StringComparison.Ordinal))throw new Exception("Peer namespace");
            } else if(get("Scope")!=""||get("SettingsRoot")!=root)throw new Exception("Portable scope changed");
        }
        var vaultType=assembly.GetType("BlinkView.PasswordVault",true);
        var vault=vaultType.GetMethod("WindowsVault").Invoke(null,null);
        object[] state={false,null};
        string[] entries=(string[])vaultType.GetMethod("EditCommon").Invoke(vault,state);
        string expected=packaged?"synthetic-store":"synthetic-portable";
        if(phase=="set"||phase=="portable"||(!packaged&&entries.Length==0&&Environment.GetEnvironmentVariable("BV_LAB_MODE")=="fresh")) {
            if(entries.Length!=0)throw new Exception("Vault inherited another copy");
            vaultType.GetMethod("SetCommon").Invoke(vault,new object[]{new[]{expected},true,state[1]});
            entries=(string[])vaultType.GetMethod("EditCommon").Invoke(vault,state);
        }
        if(entries.Length!=1||entries[0]!=expected)throw new Exception("Vault crossed package boundary");
        string initialChoices=packaged?Choices(shell):null;
        if(packaged && phase=="set") {
            if((bool)shell.GetMethod("IsContextMenuInstalled").Invoke(null,null) ||
               !(bool)shell.GetMethod("IsDefaultAppRegistered").Invoke(null,null)) throw new Exception("Wrong initial registration");
            // In the disposable VM only. Neither changes UserChoice nor enables login startup.
            shell.GetMethod("SetContextMenu").Invoke(null,new object[]{true});
            shell.GetMethod("RegisterDefaultApp").Invoke(null,null);
        }
        string integration="";
        if(packaged) {
            const BindingFlags internalStatic=BindingFlags.Static|BindingFlags.NonPublic;
            var family=(string)paths.GetProperty("FamilyName",internalStatic).GetValue(null,null);
            var uri=(string)shell.GetProperty("DefaultAppsUri",internalStatic).GetValue(null,null);
            if(Uri.UnescapeDataString(uri)!="ms-settings:defaultapps?registeredAUMID="+family+"!BlinkView")throw new Exception("Wrong default selector "+uri);
            var formats=(string[])shell.GetMethod("GetDefaultFormats").Invoke(null,null);
            // On a clean Windows profile the only registered handler can already win.
            var declared=(string[])shell.GetField("DefaultFormats",internalStatic).GetValue(null);
            var unique=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var format in formats)
                if(!unique.Add(format)||Array.IndexOf(declared,"."+format.ToLowerInvariant())<0)
                    throw new Exception("Invalid association: "+format);
            if(Choices(shell)!=initialChoices)throw new Exception("UserChoice was edited");
            var viewer=assembly.GetType("BlinkView.Viewer",true);
            string notice=(string)viewer.GetMethod("ReadPackageNotices",internalStatic).Invoke(null,null);
            if(notice!=File.ReadAllText(Path.Combine(root,"THIRD-PARTY.md")))throw new Exception("Notice mismatch");
            string workRoot=Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            string export=Path.Combine(workRoot,phase+"-source.zip");
            var save=viewer.GetMethod("SavePackageSource",internalStatic);
            save.Invoke(null,new object[]{export});
            try {save.Invoke(null,new object[]{export});throw new Exception("Unexpected overwrite");}
            catch(TargetInvocationException ex) {if(!(ex.InnerException is IOException))throw;}
            var remaining=new Dictionary<string,string>(StringComparer.Ordinal);
            foreach(string line in File.ReadAllLines(Path.Combine(workRoot,"allsource.sha256")))
                remaining.Add(line.Substring(66),line.Substring(0,64));
            if(remaining.Count!=477)throw new Exception("Incomplete source inventory");
            using(var zip=new ZipArchive(File.OpenRead(export),ZipArchiveMode.Read))
            using(var sha=System.Security.Cryptography.SHA256.Create()) {
                foreach(var entry in zip.Entries) {
                    string name=entry.FullName.Replace('\\','/');
                    string hash;
                    if(!remaining.TryGetValue(name,out hash))throw new Exception("Unexpected source "+name);
                    using(var stream=entry.Open())
                        if(BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","")!=hash)
                            throw new Exception("Mismatched source "+name);
                    remaining.Remove(name);
                }
                if(remaining.Count!=0)throw new Exception("Omitted source files "+remaining.Count);
            }
            integration=" contextMenu="+shell.GetMethod("IsContextMenuInstalled").Invoke(null,null)+
                " registration="+shell.GetMethod("IsDefaultAppRegistered").Invoke(null,null)+
                " stale="+shell.GetMethod("IsAnyPathStale").Invoke(null,null);
            if((bool)shell.GetMethod("IsExplorerShortcutRunning").Invoke(null,null)) throw new Exception("Another shortcut process");
            shell.GetMethod("StartExplorerShortcut").Invoke(null,null);
            Thread.Sleep(1400);
            bool running=(bool)shell.GetMethod("IsExplorerShortcutRunning").Invoke(null,null);
            if(running)shell.GetMethod("StopExplorerShortcut").Invoke(null,null);
            Thread.Sleep(350);
            integration+=" helper="+running+" helperAfterStop="+shell.GetMethod("IsExplorerShortcutRunning").Invoke(null,null)
                +" userChoice=unchanged defaults="+String.Join(",",formats)+" sourceExport=matched477";
        }
        if(phase=="set") {
            var change=new[]{new KeyValuePair<string,bool>("detail-view",false)};
            plugs.GetMethod("SaveEnabledChanges").Invoke(null,new object[]{change});
        }
        string cmd=(string)shell.GetMethod("EverythingCommand").Invoke(null,null);
        if(packaged?!cmd.EndsWith("\\Microsoft\\WindowsApps\\BlinkViewStore.exe\" \"%1\")",StringComparison.OrdinalIgnoreCase):!cmd.Contains(assembly.Location))
            throw new Exception("Unexpected Everything command "+cmd);
        return "PASS context "+phase+" catalog=6 vault=isolated width="+width+" detailEnabled="+enabled+integration+" alias="+packaged+" raw="+Raw(assembly.Location);
    }
}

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
    [DllImport("kernel32", CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool QueryFullProcessImageName(IntPtr h, uint flags, StringBuilder path, ref uint size);
    [DllImport("user32")] static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
    [DllImport("user32")] static extern bool GetClientRect(IntPtr w, out Rectangle r);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr w, out int pid);
    [DllImport("user32")] static extern bool GetWindowRect(IntPtr w, out Rectangle r);
    [DllImport("shcore.dll")] static extern int GetProcessDpiAwareness(IntPtr process, out int awareness);
    [DllImport("user32.dll")] static extern IntPtr GetWindowDpiAwarenessContext(IntPtr window);
    [DllImport("user32.dll")] static extern int GetAwarenessFromDpiAwarenessContext(IntPtr context);
    [DllImport("user32")] static extern bool SetWindowPos(IntPtr w,IntPtr z,int x,int y,int cx,int cy,uint flags);
    [DllImport("user32")] static extern bool ShowWindow(IntPtr w,int state);
    static string TestFile(string kind) {
        string dir=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"input "+kind);
        Directory.CreateDirectory(dir);
        string img=Path.Combine(dir,"image."+kind);
        if(File.Exists(img)) return img;
        if(kind=="pdf") {
            string stream="0.07 0.79 0.21 rg 0 0 400 300 re f\n";
            string[] blocks={ "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
                "<< /Type /Page /Parent 2 0 R /Resources << >> /MediaBox [0 0 400 300] /Contents 4 0 R >>",
                "<< /Length "+stream.Length+" >>\nstream\n"+stream+"endstream" };
            string text="%PDF-1.4\n", table="xref\n0 5\n0000000000 65535 f \n";
            for(int i=0;i<blocks.Length;i++) {
                table+=text.Length.ToString("D10")+" 00000 n \n";
                text+=(i+1)+" 0 obj\n"+blocks[i]+"\nendobj\n";
            }
            File.WriteAllText(img,text+table+"trailer\n<< /Size 5 /Root 1 0 R >>\nstartxref\n"+text.Length+"\n%%EOF\n",Encoding.ASCII);
        } else using (Bitmap b=new Bitmap(400,300)) {
            using (Graphics g=Graphics.FromImage(b)) g.Clear(kind=="png"?Color.Blue:Color.FromArgb(18,202,54));
            if(kind=="cbz") {
                using(var f=File.Create(img)) using(var z=new ZipArchive(f,ZipArchiveMode.Create))
                using(var s=z.CreateEntry("pages/01.jpg").Open()) b.Save(s,ImageFormat.Jpeg);
            } else b.Save(img,kind=="png"?ImageFormat.Png:ImageFormat.Jpeg);
        }
        return img;
    }
    static void WaitImage(Process p,string kind) {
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
                    if(kind=="png"?(c.B>170 && c.R<80 && c.G<80):(c.G>145 && c.R<80 && c.B<105)) hits++;
                }
                best=Math.Max(best,hits);
                if (hits>=40) { Console.WriteLine("PASS rendered {0} {1}/49 samples",kind,hits); return; }
            }
        }
        throw new Exception("No matching pixels, best="+best+" exit="+(p.HasExited?p.ExitCode.ToString():"no"));
    }
    [STAThread]
    static int Main(string[] args) {
        try {
            if(args.Length==1 && args[0]=="header") {
                using(var output=new BinaryWriter(Console.OpenStandardOutput()))
                    output.Write(new BinaryReader(Console.OpenStandardInput()).ReadInt32());
                return 0;
            }
            // A package-context debug process can have a fresh environment block.
            // Authorize only this job's throwaway executable, exact package and path.
            string permit=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"vm-scope.txt");
            if (args.Length==4 && args[0]=="scope") {
                if(!File.Exists(permit) || File.ReadAllText(permit)!=Environment.MachineName+"|"+args[3]+"|"+args[2] ||
                    !args[3].StartsWith("BlinkView.LocalPreflight_1.0.144") ||
                    !args[2].Equals(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                        "WindowsApps",args[3],"BlinkView","BlinkView.exe"),StringComparison.OrdinalIgnoreCase))return 2;
            } else if (Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
                       Environment.GetEnvironmentVariable("GITHUB_REPOSITORY_ID")!="1502487875") return 2;
            if(args[0]=="scope") {
                if (args.Length==3 && args[1]!="portable" && args[1]!="after") return 2;
                if (args.Length==4 && args[1]!="set" && args[1]!="read" && args[1]!="peer") return 2;
                string output=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,args[1]+".result");
                try {
                    uint len=1024;
                    var nameBuf=new StringBuilder((int)len);
                    int status=GetPackageFullName(Process.GetCurrentProcess().Handle,ref len,nameBuf);
                    if(args.Length==3?status!=15700:status!=0 || nameBuf.ToString()!=args[3])
                        throw new Exception("Wrong diagnostic identity "+status);
                    var dom=AppDomain.CreateDomain("check",null,new AppDomainSetup{ApplicationBase=Path.GetDirectoryName(args[2])});
                    var app=(AppCheck)dom.CreateInstanceFromAndUnwrap(Assembly.GetExecutingAssembly().Location,typeof(AppCheck).FullName);
                    string result=args[1]=="peer"?app.CheckPeer():app.Inspect(args[1]);
                    if(args.Length==4&&args[1]=="read") {
                        foreach(string mode in new[]{"setup","confirmed","changed","revoked"}) {
                            var scope=AppDomain.CreateDomain(mode,null,new AppDomainSetup{ApplicationBase=Path.GetDirectoryName(args[2])});
                            try {
                                var check=(AppCheck)scope.CreateInstanceFromAndUnwrap(Assembly.GetExecutingAssembly().Location,typeof(AppCheck).FullName);
                                check.CheckExtras(mode);
                            } finally {AppDomain.Unload(scope);GC.Collect();GC.WaitForPendingFinalizers();}
                        }
                        if(File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"media-test.webp"))) {
                            var scope=AppDomain.CreateDomain("codec",null,new AppDomainSetup{ApplicationBase=Path.GetDirectoryName(args[2])});
                            var check=(AppCheck)scope.CreateInstanceFromAndUnwrap(Assembly.GetExecutingAssembly().Location,typeof(AppCheck).FullName);
                            result=result.Replace(" raw="," "+check.CheckCodec()+" raw=");
                        }
                        result=result.Replace(" raw="," extras=isolated-approved-altered-revoked raw=");
                    }
                    File.WriteAllText(output,result);
                    return 0;
                } catch(Exception ex) { File.WriteAllText(output,"FAIL "+ex.GetBaseException().ToString());return 1; }
            }
            string kind=args[0];
            string img=TestFile(kind);
            string cmd="--new-window \""+img+"\"";
            bool packaged=args.Length>=4;
            Process p;
            if(args.Length==5) {
                p=Process.Start(new ProcessStartInfo(args[4],cmd){ UseShellExecute=false });
            } else if(packaged) {
                uint pid;
                var a=(IActivation)new ActivationManager();
                Marshal.ThrowExceptionForHR(a.ActivateApplication(args[2],cmd,0,out pid));
                p=Process.GetProcessById((int)pid);
            } else p=Process.Start(new ProcessStartInfo(args[1],cmd){ UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(args[1]) });
            using (p) {
                uint size=32768;
                var actualPath=new StringBuilder((int)size);
                if(!QueryFullProcessImageName(p.Handle,0,actualPath,ref size)) throw new System.ComponentModel.Win32Exception();
                if(!String.Equals(actualPath.ToString(),args[1],StringComparison.OrdinalIgnoreCase)) throw new Exception("Wrong image "+actualPath+" expected "+args[1]);
                uint n=1024;
                StringBuilder name=new StringBuilder((int)n);
                int hr=GetPackageFullName(p.Handle,ref n,name);
                if(packaged?(hr!=0 || name.ToString()!=args[3]):hr!=15700) throw new Exception("Unexpected identity "+hr+" "+name);
                Console.WriteLine("PASS process identity "+(packaged?name.ToString():"Portable"));
                WaitImage(p,kind);
                int dpiMode;
                if(GetProcessDpiAwareness(p.Handle,out dpiMode)!=0)throw new Exception("DPI query");
                int windowMode=GetAwarenessFromDpiAwarenessContext(GetWindowDpiAwarenessContext(p.MainWindowHandle));
                Console.WriteLine("DPI observed package="+packaged+" process="+dpiMode+" window="+windowMode);
                if(dpiMode<1||windowMode<1)throw new Exception("Missing DPI awareness");
                int width=packaged?814:788;
                if(kind=="jpg") {
                    ShowWindow(p.MainWindowHandle,9);
                    Thread.Sleep(200);
                    if(!SetWindowPos(p.MainWindowHandle,IntPtr.Zero,44,41,width,557,20)) throw new Exception("resize");
                    Thread.Sleep(300);
                }
                Rectangle pos;
                if(!GetWindowRect(p.MainWindowHandle,out pos)) throw new Exception("position");
                int actual=pos.Width-pos.X;
                Console.WriteLine("P2 {0} window width {1}, expected {2}",kind,actual,width);
                if(Math.Abs(actual-width)>2) throw new Exception("Window width did not persist");
                p.Refresh();
                foreach(ProcessModule m in p.Modules) {
                    if(m.ModuleName.ToLowerInvariant()=="pdfium.dll"||m.ModuleName.ToLowerInvariant()=="sharpcompress.dll")
                        Console.WriteLine("P2 loaded "+m.ModuleName);
                    if(packaged && (m.ModuleName.ToLowerInvariant()=="nvjpeg64_12.dll" || m.ModuleName.ToLowerInvariant()=="cudart64_12.dll"))
                        throw new Exception("CUDA runtime loaded on a CPU-only runner");
                }
                if(packaged)Console.WriteLine("PASS no bundled CUDA DLL mapped at "+kind+" display");
                if(!p.CloseMainWindow() || !p.WaitForExit(13000) || p.ExitCode!=0) throw new Exception("Unclean exit");
                Console.WriteLine("PASS normal close");
            }
            return 0;
        } catch(Exception e) { Console.Error.WriteLine("FAIL probe "+e); return 1; }
    }
}
