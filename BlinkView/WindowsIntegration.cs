using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Diagnostics;
using System.Threading;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace BlinkView {
    static class WindowsIntegration {
        [DllImport("shell32.dll")]
        static extern void SHChangeNotify(int wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);
        const int SHCNE_ASSOCCHANGED = 0x08000000;

        static readonly string[] ImageExtensions = {
            ".jpg", ".jpeg", ".jfif", ".jpe", ".png", ".heic", ".heif", ".hif", ".avif", ".webp",
            ".bmp", ".tif", ".tiff", ".gif", ".dng", ".cr3", ".cr2", ".nef", ".arw", ".raf", ".orf", ".rw2"
        };

        static readonly string[] ComicArchiveExtensions = BookFormats.Comics;

        public static string[] GetRegisteredImageExtensions() { return (string[])ImageExtensions.Clone(); }
        public static string[] GetRegisteredArchiveExtensions() { return (string[])ComicArchiveExtensions.Clone(); }
        public static string BuildShellOpenCommand(string exe, string arg) { return "\"" + exe + "\" " + arg; }

        public static string ExePath {
            get { return System.Reflection.Assembly.GetExecutingAssembly().Location; }
        }

        public static string ExplorerShortcutExePath {
            get { return Path.Combine(Path.GetDirectoryName(ExePath) ?? "", "ExplorerShortcut.exe"); }
        }

        static void NotifyShell() {
            try { SHChangeNotify(SHCNE_ASSOCCHANGED, 0, IntPtr.Zero, IntPtr.Zero); } catch { }
        }

        // 1. HKCU Context Menu (Files & Folders)
        const string Classes=@"Software\Classes\";
        const string MenuVerb=Classes+@"Directory\shell\BlinkView";
        const string BackgroundVerb=Classes+@"Directory\Background\shell\BlinkView";
        const string SharedCommand=Classes+@"Applications\BlinkView.exe\shell\open\command";
        const string RegisteredApps=@"Software\RegisteredApplications";
        const string Capabilities=@"Software\BlinkView\Capabilities";
        const string OpenArg="\"%1\"",BackgroundArg="\"%V\\.\"";
        static readonly string[] MenuVerbs=new[]{MenuVerb,BackgroundVerb,Classes+@"SystemFileAssociations\image\shell\BlinkView"}
            .Concat(ComicArchiveExtensions.Select(ext=>Classes+@"SystemFileAssociations\"+ext+@"\shell\BlinkView")).ToArray();
        static string MenuFlag { get { return Path.Combine(PackagePaths.DataRoot,"ExplorerMenu.enabled"); } }
        public static bool IsContextMenuInstalled() {
            if (PackagePaths.IsPackaged) return File.Exists(MenuFlag);
            try {
                using (var k = Registry.CurrentUser.OpenSubKey(MenuVerb+@"\command"))
                    return k != null && k.GetValue("") != null;
            } catch { return false; }
        }

        public static void SetContextMenu(bool install) {
            if (PackagePaths.IsPackaged) {
                // The packaged COM class is registered by the OS. Its GetState checks this per-user opt-in.
                if (install) {
                    Directory.CreateDirectory(PackagePaths.DataRoot);
                    using (File.Open(MenuFlag,FileMode.OpenOrCreate,FileAccess.Write,FileShare.Read)) { }
                } else File.Delete(MenuFlag);
                NotifyShell();
                return;
            }
            string exe = ExePath;
            if (install) {
                foreach(string verb in MenuVerbs)
                    WriteShellVerb(verb,verb==BackgroundVerb?I18n.T("以 閃視 BlinkView 開啟此資料夾"):I18n.T("以 閃視 BlinkView 開啟"),
                        exe,verb==BackgroundVerb?BackgroundArg:OpenArg);
                WriteSharedCommand(exe);
            } else RemoveRegistration(true,exe,ReadValue,RemoveValue,RemoveBranch);
            NotifyShell();
        }

        static void WriteShellVerb(string keyPath, string label, string exe, string arg) {
            using (var key = Registry.CurrentUser.CreateSubKey(keyPath)) {
                if (key == null) return;
                key.SetValue("", label);
                key.SetValue("Icon", "\"" + exe + "\",0");
                using (var cmd = key.CreateSubKey("command"))
                    if (cmd != null) cmd.SetValue("", BuildShellOpenCommand(exe, arg));
            }
        }

        static void WriteSharedCommand(string exe,bool refresh=false) {
            // A path migration is an explicit user action. Enabling a second
            // integration alone must not redirect an existing Open With entry.
            using(var app=Registry.CurrentUser.CreateSubKey(SharedCommand))
                if(app!=null&&(refresh||app.GetValue("")==null))app.SetValue("",BuildShellOpenCommand(exe,OpenArg));
        }
        static string ReadValue(string path,string name) {
            using(var key=Registry.CurrentUser.OpenSubKey(path))
                return key==null?null:key.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        }
        static void RemoveValue(string path,string name) {
            using(var key=Registry.CurrentUser.OpenSubKey(path,true))
                if(key!=null)key.DeleteValue(name,false);
        }
        static void RemoveBranch(string path) {
            Registry.CurrentUser.DeleteSubKeyTree(path,false);
        }
        // The menu and the Default Apps registration both publish the same
        // Open With command. Remove only our own values, never Applications'
        // other verbs or a command redirected to a different portable copy.
        internal static void RemoveRegistration(bool menu,string exe,Func<string,string,string> read,
            Action<string,string> removeValue,Action<string> removeBranch) {
            var same=StringComparer.OrdinalIgnoreCase;
            string command=BuildShellOpenCommand(exe,OpenArg);
            if(menu) {
                string main=read(MenuVerb+@"\command","");
                if(main!=null&&!same.Equals(main,command))
                    throw new IOException(I18n.T("⚠ 偵測到程式位置已搬移，原本註冊的路徑已過期。"));
                foreach(string verb in MenuVerbs) {
                    string expected=verb==BackgroundVerb?BuildShellOpenCommand(exe,BackgroundArg):command;
                    if(same.Equals(read(verb+@"\command",""),expected))removeBranch(verb);
                }
            } else {
                string registration=read(RegisteredApps,RegisteredName);
                if(registration!=null) {
                    if(!same.Equals(registration,Capabilities)||
                       !same.Equals(read(Classes+@"BlinkView.Image\shell\open\command",""),command))
                        throw new IOException(I18n.T("⚠ 偵測到程式位置已搬移，原本註冊的路徑已過期。"));
                    removeValue(RegisteredApps,RegisteredName);
                    removeBranch(Capabilities);
                }
                foreach(string id in DefaultFormats.Select(AssociationId).Distinct()) {
                    string key=Classes+id;
                    if(same.Equals(read(key+@"\shell\open\command",""),command))removeBranch(key);
                }
            }
            if(read(RegisteredApps,RegisteredName)==null&&read(MenuVerb+@"\command","")==null&&
               same.Equals(read(SharedCommand,""),command))removeValue(SharedCommand,"");
        }

        // 2. HKCU Default Photo Viewer Registration (Zero Admin)
        const string RegisteredName = "BlinkView";
        static string AppId { get { return PackagePaths.FamilyName+"!BlinkView"; } }
        internal static string DefaultAppsUri {
            get { return PackagePaths.IsPackaged ? "ms-settings:defaultapps?registeredAUMID="+Uri.EscapeDataString(AppId)
                : "ms-settings:defaultapps?registeredAppUser=" + RegisteredName; }
        }
        const int AssocAppId = 21;
        const int AssocExecutable = 2, AssocNoTruncate = 0x20, AssocVerify = 0x40;

        [DllImport("shlwapi.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
        static extern int AssocQueryStringW(int flags, int key, string association, string verb, StringBuilder result, ref int length);

        static string AssociationValue(string extension,int key) {
            // Let the shell resolve the effective default verb, including Open With
            // choices that use Applications\BlinkView.exe instead of our ProgIDs.
            int length = 512;
            var path = new StringBuilder(length);
            int flags=AssocNoTruncate | (key==AssocExecutable?AssocVerify:0);
            int hr = AssocQueryStringW(flags, key, extension, null, path, ref length);
            if (hr == unchecked((int)0x80004003) && length > path.Capacity && length <= 32768) {
                path = new StringBuilder(length);
                hr = AssocQueryStringW(flags, key, extension, null, path, ref length);
            }
            if (hr == unchecked((int)0x80070483)) return null; // ERROR_NO_ASSOCIATION
            if (key==AssocAppId && !PackagePaths.IsPackaged &&
                (hr==unchecked((int)0x80070057) || hr==unchecked((int)0x80070032))) return null;
            if (key==AssocAppId && (hr==unchecked((int)0x80004005)||hr==unchecked((int)0x80070002))) return null;
            Marshal.ThrowExceptionForHR(hr);
            return path.ToString();
        }

        static string AssociationId(string ext) {
            if (ext == ".pdf") return "BlinkView.PDF";
            if (BookFormats.IsEpub(ext)) return "BlinkView.EPUB";
            if (BookFormats.IsMobi(ext)) return "BlinkView."+ext.Substring(1).ToUpperInvariant();
            return ComicArchiveExtensions.Contains(ext) ? "BlinkView.Archive" : "BlinkView.Image";
        }

        static readonly string[] DefaultFormats = ImageExtensions.Concat(ComicArchiveExtensions)
            .Concat(new[] { ".pdf" }).Concat(BookFormats.Epub).Concat(BookFormats.Kindle).ToArray();

        internal static string[] ResolveDefaults(Func<string,string> resolve) {
            return DefaultFormats.Where(ext => String.Equals(Path.GetFileName(resolve(ext)), "BlinkView.exe",
                StringComparison.OrdinalIgnoreCase)).Select(ext => ext.Substring(1).ToUpperInvariant()).ToArray();
        }

        public static string[] GetDefaultFormats() {
            if(PackagePaths.IsPackaged) return DefaultFormats.Where(ext=>String.Equals(
                AssociationValue(ext,AssocAppId),AppId,StringComparison.OrdinalIgnoreCase))
                .Select(ext=>ext.Substring(1).ToUpperInvariant()).ToArray();
            return ResolveDefaults(ext=>{
                string exe=AssociationValue(ext,AssocExecutable);
                // Do not claim the Store app just because it has the same file name.
                if(String.Equals(Path.GetFileName(exe),"BlinkView.exe",StringComparison.OrdinalIgnoreCase)) {
                    string id=AssociationValue(ext,AssocAppId);
                    if(id!=null&&id.EndsWith("!BlinkView",StringComparison.OrdinalIgnoreCase))return null;
                }
                return exe;
            });
        }

        public static bool IsDefaultAppRegistered() {
            if (PackagePaths.IsPackaged) return true; // Installed and removed with the package.
            try {
                using (var k = Registry.CurrentUser.OpenSubKey(RegisteredApps))
                    return k != null && k.GetValue(RegisteredName) != null;
            } catch { return false; }
        }

        static void RegisterProgId(string progId, string friendlyName, string exe) {
            using (var prog = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + progId)) {
                if (prog == null) return;
                prog.SetValue("", friendlyName);
                using (var icon = prog.CreateSubKey("DefaultIcon"))
                    if (icon != null) icon.SetValue("", "\"" + exe + "\",0");
                using (var cmd = prog.CreateSubKey(@"shell\open\command"))
                    if (cmd != null) cmd.SetValue("", BuildShellOpenCommand(exe, "\"%1\""));
            }
        }

        public static void RegisterDefaultApp() {
            if (PackagePaths.IsPackaged) return;
            string exe = ExePath;
            RegisterProgId("BlinkView.Image", "BlinkView Image", exe);
            RegisterProgId("BlinkView.Archive", "BlinkView Comic Archive", exe);
            RegisterProgId("BlinkView.PDF", "PDF", exe);
            RegisterProgId("BlinkView.EPUB", "EPUB", exe);
            RegisterProgId("BlinkView.MOBI", "MOBI", exe);
            RegisterProgId("BlinkView.AZW3", "AZW3", exe);
            using (var cap = Registry.CurrentUser.CreateSubKey(Capabilities)) {
                if (cap != null) {
                    cap.SetValue("ApplicationName", I18n.AppName);
                    cap.SetValue("ApplicationDescription", "BlinkView GPU-Accelerated Image Viewer");
                    using (var assoc = cap.CreateSubKey("FileAssociations")) {
                        if (assoc != null) {
                            foreach (string ext in DefaultFormats)
                                assoc.SetValue(ext, AssociationId(ext));
                        }
                    }
                }
            }
            using (var reg = Registry.CurrentUser.CreateSubKey(RegisteredApps))
                if (reg != null) reg.SetValue(RegisteredName,Capabilities);
            WriteSharedCommand(exe);
            NotifyShell();
        }

        public static void RegisterDefaultAppAndOpenSettings() {
            RegisterDefaultApp();
            // Older versions of Windows ignore the parameter and show Default apps.
            Process.Start(new ProcessStartInfo(DefaultAppsUri) { UseShellExecute = true });
        }

        static bool CommandContainsPath(string subKey, string valueName, string expectedPath) {
            try {
                using (var k = Registry.CurrentUser.OpenSubKey(subKey)) {
                    if (k == null) return true;
                    string v = k.GetValue(valueName) as string;
                    if (String.IsNullOrEmpty(v)) return true;
                    return v.IndexOf(expectedPath, StringComparison.OrdinalIgnoreCase) >= 0;
                }
            } catch { return true; }
        }

        public static bool IsAnyPathStale() {
            if (PackagePaths.IsPackaged) return false;
            if(IsContextMenuInstalled()||IsDefaultAppRegistered()) {
                try {
                    if(!String.Equals(ReadValue(SharedCommand,""),BuildShellOpenCommand(ExePath,OpenArg),StringComparison.OrdinalIgnoreCase))return true;
                } catch(UnauthorizedAccessException) { } catch(IOException) { } catch(System.Security.SecurityException) { }
            }
            if (IsContextMenuInstalled() && !CommandContainsPath(@"Software\Classes\Directory\shell\BlinkView\command", "", ExePath)) return true;
            if (IsDefaultAppRegistered() && (!CommandContainsPath(@"Software\Classes\BlinkView.Image\shell\open\command", "", ExePath) || !CommandContainsPath(@"Software\Classes\BlinkView.Archive\shell\open\command", "", ExePath))) return true;
            if (IsExplorerShortcutAutoStart() && !CommandContainsPath(@"Software\Microsoft\Windows\CurrentVersion\Run", "BlinkViewExplorerShortcut", ExplorerShortcutExePath)) return true;
            return false;
        }

        public static void RefreshRegisteredPaths() {
            if (PackagePaths.IsPackaged) return;
            if (IsContextMenuInstalled()) SetContextMenu(true);
            if (IsDefaultAppRegistered()) RegisterDefaultApp();
            if (IsContextMenuInstalled()||IsDefaultAppRegistered()) WriteSharedCommand(ExePath,true);
            if (IsExplorerShortcutAutoStart()) SetExplorerShortcutAutoStart(true);
        }

        public static void UnregisterDefaultApp() {
            if (PackagePaths.IsPackaged) return;
            RemoveRegistration(false,ExePath,ReadValue,RemoveValue,RemoveBranch);
            NotifyShell();
        }

        // 3. Explorer Ctrl+Q Shortcut (ExplorerShortcut.exe)
        public static bool IsExplorerShortcutRunning() {
            try {
                Mutex m;
                if (!Mutex.TryOpenExisting("Local\\BlinkViewExplorerShortcut", System.Security.AccessControl.MutexRights.Synchronize, out m))
                    return false;
                m.Dispose();
                return true;
            } catch (UnauthorizedAccessException) {
                // Windows can prevent access to a mutex created by a higher-privilege helper.
                // Treat it as present to avoid launching a second copy.
                return true;
            }
        }

        public static bool OwnsRunningShortcut() {
            using(var self=Process.GetCurrentProcess()) {
                bool match=false;
                foreach(var p in Process.GetProcessesByName("ExplorerShortcut")) {
                    using(p) try {
                        if(p.SessionId==self.SessionId && String.Equals(p.MainModule.FileName,ExplorerShortcutExePath,
                            StringComparison.OrdinalIgnoreCase))match=true;
                    } catch(InvalidOperationException) { } catch(System.ComponentModel.Win32Exception) { }
                }
                return match;
            }
        }
        public static void StartExplorerShortcut() {
            string path = ExplorerShortcutExePath;
            if (!File.Exists(path)) throw new FileNotFoundException(I18n.T("找不到 ExplorerShortcut.exe"), path);
            if (IsExplorerShortcutRunning()) return;
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path) });
        }

        public static void StopExplorerShortcut() {
            foreach (var p in Process.GetProcessesByName("ExplorerShortcut")) {
                try {
                    if (p.SessionId != Process.GetCurrentProcess().SessionId ||
                        !String.Equals(p.MainModule.FileName, ExplorerShortcutExePath, StringComparison.OrdinalIgnoreCase)) continue;
                    using (var stop = EventWaitHandle.OpenExisting(@"Local\BlinkView.Shortcut." + p.Id + ".Stop"))
                        stop.Set();
                    p.WaitForExit(5000);
                } catch (InvalidOperationException) { } // exited while checking the path
                catch (WaitHandleCannotBeOpenedException) { } // legacy helper has only the tray command
                catch (System.ComponentModel.Win32Exception) { }
                finally { p.Dispose(); }
            }
            if (IsExplorerShortcutRunning()) throw new InvalidOperationException(I18n.T("請從通知區結束正在執行的快捷鍵工具。"));
        }

        const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunValueName = "BlinkViewExplorerShortcut";

        public static bool IsExplorerShortcutAutoStart() {
            if (PackagePaths.IsPackaged) return false; // The Store UI delegates this choice to Startup Apps.
            try {
                using (var k = Registry.CurrentUser.OpenSubKey(RunKeyPath))
                    return k != null && k.GetValue(RunValueName) != null;
            } catch { return false; }
        }

        public static void SetExplorerShortcutAutoStart(bool enable) {
            if (PackagePaths.IsPackaged) return;
            using (var k = enable ? Registry.CurrentUser.CreateSubKey(RunKeyPath) : Registry.CurrentUser.OpenSubKey(RunKeyPath, true)) {
                if (k == null) return;
                if (enable) {
                    string path = ExplorerShortcutExePath;
                    if (!File.Exists(path)) throw new FileNotFoundException(I18n.T("找不到 ExplorerShortcut.exe"), path);
                    k.SetValue(RunValueName, "\"" + path + "\"");
                } else {
                    k.DeleteValue(RunValueName, false);
                }
            }
        }

        // 4. Everything Integration
        internal static string EverythingTarget {
            get {
                if(!PackagePaths.IsPackaged)return ExePath;
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Microsoft","WindowsApps","BlinkViewStore.exe");
            }
        }
        internal static string EscapeEverythingExecPath(string path) {
            if (String.IsNullOrEmpty(path)) return "";
            var sb = new StringBuilder(path.Length + 8);
            for (int i = 0; i < path.Length; i++) {
                char ch = path[i];
                if (ch == '$') sb.Append("$$");
                else if (ch == '(') sb.Append("$(");
                else if (ch == ')') sb.Append("$)");
                else if (ch == '%') sb.Append("%%");
                else sb.Append(ch);
            }
            return sb.ToString();
        }
        public static string EverythingCommand() {
            return "$exec(\"" + EscapeEverythingExecPath(EverythingTarget) + "\" \"%1\")";
        }

        public static bool IsEverythingRunning() {
            return Process.GetProcessesByName("Everything").Length > 0 || Process.GetProcessesByName("Everything64").Length > 0;
        }

        public static string FindEverythingIni(out bool is15) {
            is15 = false;
            string appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Everything");
            string ini15 = Path.Combine(appData, "Everything-1.5a.ini");
            if (File.Exists(ini15)) { is15 = true; return ini15; }
            string ini14 = Path.Combine(appData, "Everything.ini");
            if (File.Exists(ini14)) return ini14;
            return null;
        }

        static void UpsertIniLine(System.Collections.Generic.List<string> lines, string key, string value, bool preserveNonEmpty) {
            string prefix = key + "=";
            for (int i = 0; i < lines.Count; i++) {
                if (lines[i].StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) {
                    if (preserveNonEmpty && lines[i].Length > prefix.Length) return;
                    lines[i] = prefix + value;
                    return;
                }
            }
            lines.Add(prefix + value);
        }

        public static string ApplyToEverythingIni() {
            // New backup files can be virtualized separately from the existing external INI.
            // In the Store build offer only the version-stable command and manual setup.
            if (PackagePaths.IsPackaged) throw new NotSupportedException();
            if (IsEverythingRunning())
                throw new InvalidOperationException(I18n.T("偵測到 Everything 正在執行中。因為 Everything 關閉時會覆寫設定檔，請先從系統匣「結束」Everything 後再按一次。"));
            bool is15;
            string ini = FindEverythingIni(out is15);
            if (ini == null)
                throw new FileNotFoundException(I18n.T("在 %APPDATA%\\Everything\\ 找不到 Everything-1.5a.ini（若是免安裝版，請改用「複製指令」手動貼入 Everything 1.5a 進階設定）。"));
            if (!is15)
                throw new NotSupportedException(I18n.T("只偵測到 Everything 1.4 的 Everything.ini；Custom Open 1 與 Ctrl+Q 快速鍵需使用 Everything 1.5a（為避免影響預設雙擊開資料夾，未自動修改 1.4 設定檔）。"));
            string backup = ini + ".blinkview.bak";
            File.Copy(ini, backup, true);
            var list = File.ReadAllLines(ini, Encoding.UTF8).ToList();
            UpsertIniLine(list, "custom_open_command01", EverythingCommand(), false);
            // 8529 = Result List scope (8192) + Ctrl (256) + 'Q' (81)
            UpsertIniLine(list, "file_custom_open_1_keys", "8529", true);
            File.WriteAllLines(ini, list.ToArray(), new UTF8Encoding(false));
            return I18n.F("已寫入 Everything 1.5a（並備份原檔為 .blinkview.bak）：\n• custom_open_command01 = {0}\n• file_custom_open_1_keys = 8529（結果清單 Ctrl+Q；若原先已有設定則保留）\n\n重新啟動 Everything 1.5a 即可使用！", EverythingCommand());
        }
    }
}
