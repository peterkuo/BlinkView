using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace BlinkView {
    // The MSIX filesystem view can include Portable's existing AppData files.
    // Ask Windows for the package's own folders instead of relying on redirection.
    internal static class PackagePaths {
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
        static extern int GetCurrentPackageFamilyName(ref uint length, StringBuilder family);

        static readonly Lazy<string> family = new Lazy<string>(ReadFamily);
        static readonly Lazy<string> cache = new Lazy<string>(()=>Path.Combine(AppFolder("LocalCacheFolder"),"BlinkView"));
        static readonly Lazy<string> temp = new Lazy<string>(()=>AppFolder("TemporaryFolder"));

        static string ReadFamily() {
            const int NoPackage=15700, InsufficientBuffer=122;
            uint length=0;
            int status;
            try {status=GetCurrentPackageFamilyName(ref length,null);}
            catch(EntryPointNotFoundException) {
                // Package identity is not available before Windows 8.
                if(Environment.OSVersion.Version < new Version(6,2))return "";
                throw;
            }
            if(status==NoPackage)return "";
            if(status!=InsufficientBuffer)throw new System.ComponentModel.Win32Exception(status);
            var value=new StringBuilder(checked((int)length));
            status=GetCurrentPackageFamilyName(ref length,value);
            if(status!=0)throw new System.ComponentModel.Win32Exception(status);
            if(value.Length==0)throw new InvalidDataException();
            return value.ToString();
        }

        // Keep the ordinary .NET Framework build independent of the Windows SDK.
        // Never fall back to Portable on an identity or storage error.
        static string AppFolder(string property) {
            var type=Type.GetType("Windows.Storage.ApplicationData, Windows.Storage, ContentType=WindowsRuntime",true);
            var current=type.GetProperty("Current").GetValue(null,null);
            var info=type.GetProperty(property);
            var folder=info.GetValue(current,null);
            string path=(string)info.PropertyType.GetProperty("Path").GetValue(folder,null);
            if(String.IsNullOrEmpty(path)||!Path.IsPathRooted(path))throw new InvalidDataException();
            return path;
        }

        internal static string FamilyName {get{return family.Value;}}
        internal static bool IsPackaged {get{return FamilyName.Length!=0;}}
        internal static string Scope {get{return IsPackaged?"."+FamilyName:"";}}
        // A hosted persistence probe can bind the portable data root to its own
        // directory before constructing any viewer. No command line or INI override.
        static readonly string portableDataRoot=Array.IndexOf(Environment.GetCommandLineArgs(),"--safe-settings")>=0
            ?Path.Combine(Path.GetTempPath(),"BlinkView-Safe-"+Guid.NewGuid().ToString("N"))
            :Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"BlinkView");
        internal static string DataRoot {
            get {return IsPackaged?cache.Value:portableDataRoot;}
        }
        internal static string TempRoot {get{return IsPackaged?temp.Value:Path.GetTempPath();}}
        internal static string SettingsRoot {get{return IsPackaged?DataRoot:AppDomain.CurrentDomain.BaseDirectory;}}

        internal static void Initialize() {
            if(!IsPackaged)return;
            Directory.CreateDirectory(DataRoot);
            Directory.CreateDirectory(TempRoot);
        }
    }

    // A consent marker covers one package-local tree only. It is a record of
    // the user's choice, not a signature or a sandbox for third-party code.
    internal static class PackageExtras {
        static readonly object gate = new object();

        static void CheckPath(string path) {
            try {
                if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException("Reparse point");
            } catch(FileNotFoundException) {}
            catch(DirectoryNotFoundException) {}
        }

        static string Root() {
            if(!PackagePaths.IsPackaged)throw new InvalidOperationException();
            string root=PackagePaths.DataRoot;
            CheckPath(Path.GetDirectoryName(root));
            CheckPath(root);
            return root;
        }

        internal static string Folder(bool ffmpeg) {
            string path=Root();
            if(ffmpeg)CheckPath(path=Path.Combine(path,"native"));
            CheckPath(path=Path.Combine(path,ffmpeg?"ffmpeg":"plugins"));
            return path;
        }

        static string Marker(bool ffmpeg) {
            return Path.Combine(Root(),ffmpeg?".trusted-ffmpeg.sha256":".trusted-plugins.sha256");
        }

        // Sort each directory and frame every name. Check attributes before
        // descending so a junction cannot make approval cover another tree.
        static string Fingerprint(bool ffmpeg) {
            string root=Folder(ffmpeg);
            if(!Directory.Exists(root))return null;
            var pending=new Stack<string>();
            pending.Push(root);
            bool found=false;
            using(var tree=SHA256.Create())
            using(var file=SHA256.Create())
            using(var stream=new CryptoStream(Stream.Null,tree,CryptoStreamMode.Write))
            using(var writer=new BinaryWriter(stream,new UTF8Encoding(false,true))) {
                writer.Write(ffmpeg);
                while(pending.Count!=0) {
                    var children=Directory.GetFileSystemEntries(pending.Pop());
                    Array.Sort(children,StringComparer.Ordinal);
                    foreach(string path in children) {
                        var attributes=File.GetAttributes(path);
                        if((attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("Reparse point");
                        bool directory=(attributes&FileAttributes.Directory)!=0;
                        writer.Write(directory);
                        writer.Write(path.Substring(root.Length+1));
                        if(directory) {pending.Push(path);continue;}
                        using(var input=File.OpenRead(path)) {
                            writer.Write(input.Length);
                            writer.Write(file.ComputeHash(input));
                            found=true;
                        }
                    }
                }
                writer.Flush();
                stream.FlushFinalBlock();
                return found?BitConverter.ToString(tree.Hash).Replace("-",""):null;
            }
        }

        internal static bool Approve(bool ffmpeg) {
            if(!PackagePaths.IsPackaged)return false;
            lock(gate) {
                string path=Marker(ffmpeg);
                // Remove the previous approval first. Interrupted writes and
                // failed approvals must never leave the old version trusted.
                File.Delete(path);
                string digest=Fingerprint(ffmpeg);
                if(digest==null)return false;
                using(var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                    var bytes=Encoding.ASCII.GetBytes(digest);
                    output.Write(bytes,0,bytes.Length);
                }
                return true;
            }
        }

        internal static void Revoke(bool ffmpeg) {
            if(!PackagePaths.IsPackaged)return;
            lock(gate)File.Delete(Marker(ffmpeg));
        }

        internal static string ApprovedFingerprint(bool ffmpeg) {
            if(!PackagePaths.IsPackaged)return null;
            lock(gate) {
                try {
                    string path=Marker(ffmpeg);
                    CheckPath(path);
                    if(!File.Exists(path))return null;
                    if(new FileInfo(path).Length==64) {
                        string consent=File.ReadAllText(path,Encoding.ASCII);
                        if(consent==Fingerprint(ffmpeg))return consent;
                    }
                } catch(Exception) { /* An unreadable tree is untrusted. */ }
                try {Revoke(ffmpeg);} catch(Exception) {}
                return null;
            }
        }

        // For an approved FFmpeg binary set already held read-only. A revoked
        // or replaced marker must stop new helper launches in this process.
        internal static bool StillApproved(bool ffmpeg,string digest) {
            if(!PackagePaths.IsPackaged || String.IsNullOrEmpty(digest))return false;
            lock(gate) {
                try {
                    string path=Marker(ffmpeg);
                    CheckPath(path);
                    return new FileInfo(path).Length==64 && File.ReadAllText(path,Encoding.ASCII)==digest;
                } catch(Exception) {return false;}
            }
        }
        internal static bool Allowed(bool ffmpeg) {return ApprovedFingerprint(ffmpeg)!=null;}
    }

    static class AppLog {
        internal enum Fault { Ui, Domain, Terminating, Task }
        internal enum ActionKind { Startup, Open, Key, Wheel, Navigate }
        internal static volatile ActionKind LastAction;
        internal static volatile int DisplayTier=-1;
        static readonly object crashGate=new object();
        static string lastFault;
        static long lastFaultTicks;
        // Do not accept arbitrary message text, exception metadata, paths, PDBs or file names.
        // A bounded list of method tokens can be resolved against the matching build offline.
        internal static void WriteCrash(Fault source,Exception ex,string testDirectory=null) {
            if(!System.Threading.Monitor.TryEnter(crashGate))return;
            try {
                var trace=new StringBuilder();
                if(ex!=null) {
                    Type type=ex.GetType();
                    trace.Append(type.Assembly==typeof(Exception).Assembly?type.Name:"OtherException");
                    trace.AppendFormat(" HR={0:X8}",ex.HResult);
                    var frames=new StackTrace(ex,false);
                    for(int i=0,count=0;i<frames.FrameCount&&count<8;i++) {
                        var method=frames.GetFrame(i).GetMethod();
                        if(method==null||method.Module!=typeof(AppLog).Module)continue;
                        trace.AppendFormat(" {0:X8}+{1:X}",method.MetadataToken,frames.GetFrame(i).GetILOffset());
                        count++;
                    }
                }
                var signature=source+" "+LastAction+" tier="+DisplayTier+" "+trace;
                var now=DateTime.UtcNow;
                if(signature==lastFault&&now.Ticks>=lastFaultTicks&&now.Ticks-lastFaultTicks<TimeSpan.TicksPerMinute)return;
                string dir=testDirectory??LogDirectory;
                Directory.CreateDirectory(dir);
                string path=Path.Combine(dir,"crash.log");
                var bytes=Encoding.UTF8.GetBytes(now.ToString("o")+" v"+AppVersion.Display+" "+signature+Environment.NewLine);
                const int maxBytes=256*1024;
                var file=new FileInfo(path);
                if(file.Exists&&file.Length+bytes.Length>maxBytes) {
                    if(File.Exists(path+".1"))File.Replace(path,path+".1",null);
                    else File.Move(path,path+".1");
                }
                using(var stream=new FileStream(path,FileMode.Append,FileAccess.Write,FileShare.Read)) {
                    if(stream.Length+bytes.Length>maxBytes)return;
                    stream.Write(bytes,0,bytes.Length);
                }
                lastFault=signature;
                lastFaultTicks=now.Ticks;
            } catch { /* Reporting must never cause another unhandled exception. */ }
            finally {System.Threading.Monitor.Exit(crashGate);}
        }

        const long MaxBytes = 512L * 1024;
        static readonly object gate = new object();

        public static string LogDirectory {
            get {return PackagePaths.DataRoot;}
        }

        public static string LogPath {
            get { return Path.Combine(LogDirectory, "blinkview.log"); }
        }

        public static string SafeName(string path) {
            if(String.IsNullOrWhiteSpace(path)) return "(empty)";
            try {
                string name = Path.GetFileName(path);
                return String.IsNullOrEmpty(name) ? "(folder)" : name;
            } catch {
                return "(path)";
            }
        }

        static readonly System.Collections.Generic.Queue<string> pdfQualityQueue=new System.Collections.Generic.Queue<string>();
        static bool qualityWriter;
        public static void QueuePdfQuality(string message) {
            lock(pdfQualityQueue) {
                if(pdfQualityQueue.Count>=64)return;
                pdfQualityQueue.Enqueue(message);
                if(qualityWriter)return;
                qualityWriter=true;
            }
            System.Threading.ThreadPool.QueueUserWorkItem(delegate {
                while(true) {
                    string next;
                    lock(pdfQualityQueue) {
                        if(pdfQualityQueue.Count==0) {qualityWriter=false;return;}
                        next=pdfQualityQueue.Dequeue();
                    }
                    Write("PDF strip quality",next);
                }
            });
        }

        public static void Write(string category, string message, Exception ex = null) {
            try {
                lock(gate) {
                    string dir = LogDirectory;
                    if(!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                    string path = LogPath;
                    try {
                        var fi = new FileInfo(path);
                        if(fi.Exists && fi.Length > MaxBytes) {
                            string prev = Path.Combine(dir, "blinkview.prev.log");
                            try { if(File.Exists(prev)) File.Delete(prev); } catch { }
                            try { File.Move(path, prev); } catch { try { File.WriteAllText(path, "", Encoding.UTF8); } catch { } }
                        }
                    } catch { }
                    var sb = new StringBuilder(256);
                    sb.Append('[').Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff")).Append("] ");
                    sb.Append("[v").Append(AppVersion.Display).Append("] ");
                    sb.Append('[').Append(category ?? "General").Append("] ");
                    sb.AppendLine(message ?? "");
                    if(ex != null) {
                        sb.Append("  ").Append(ex.GetType().FullName).Append(": ").AppendLine(ex.Message ?? "");
                        if(ex.InnerException != null) {
                            sb.Append("  Inner: ").Append(ex.InnerException.GetType().FullName).Append(": ").AppendLine(ex.InnerException.Message ?? "");
                        }
                        if(!String.IsNullOrEmpty(ex.StackTrace)) {
                            sb.AppendLine(ex.StackTrace);
                        }
                    }
                    File.AppendAllText(path, sb.ToString(), Encoding.UTF8);
                }
            } catch {
                // Logging must never disturb the user.
            }
        }

        static string QuoteArg(string s) {
            return "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";
        }

        public static bool OpenLogFile() {
            try {
                string dir = LogDirectory;
                if(!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                string path = LogPath;
                if(!File.Exists(path)) {
                    Write("Session", "BlinkView " + AppVersion.Display + " diagnostic log initialized (OS " + Environment.OSVersion.VersionString + ").");
                }
                string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                try {
                    Process.Start(new ProcessStartInfo(explorer, "/select," + QuoteArg(path)) { UseShellExecute = false });
                    return true;
                } catch {
                    Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
                    return true;
                }
            } catch(Exception ex) {
                Write("OpenLog", "Failed to open diagnostic log.", ex);
                return false;
            }
        }
    }
}
