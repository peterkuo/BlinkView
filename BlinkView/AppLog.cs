using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace BlinkView {
    static class AppLog {
        const long MaxBytes = 512L * 1024;
        static readonly object gate = new object();

        public static string LogDirectory {
            get {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "BlinkView");
            }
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
