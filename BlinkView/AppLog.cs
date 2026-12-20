using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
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
        internal static string DataRoot {
            get {return IsPackaged?cache.Value:Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"BlinkView");}
        }
        internal static string TempRoot {get{return IsPackaged?temp.Value:Path.GetTempPath();}}
        internal static string SettingsRoot {get{return IsPackaged?DataRoot:AppDomain.CurrentDomain.BaseDirectory;}}

        internal static void Initialize() {
            if(!IsPackaged)return;
            Directory.CreateDirectory(DataRoot);
            Directory.CreateDirectory(TempRoot);
        }
    }

    static class AppLog {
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
