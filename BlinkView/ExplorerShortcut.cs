using System;
using System.IO;
using System.Text;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using BlinkView;

namespace BlinkViewExplorer {
    static class LaunchArguments {
        public static ProcessStartInfo StartInfo(string exe,string[] paths) {
            var args=new StringBuilder("--explorer --");
            // CreateProcess includes the quoted executable, separator and terminating NUL.
            foreach(string path in paths) {
                args.Append(' ').Append(Quote(path));
                if(args.Length+exe.Length+4>32767)
                    return new ProcessStartInfo(exe,"--explorer-stdin") { UseShellExecute=false,RedirectStandardInput=true };
            }
            return new ProcessStartInfo(exe,args.ToString()) { UseShellExecute=false };
        }
        public static void SendSelection(Process process,string[] paths) {
            if(!process.StartInfo.RedirectStandardInput)return;
            using(var input=new BinaryWriter(process.StandardInput.BaseStream,Encoding.UTF8)) {
                input.Write(paths.Length);
                foreach(string path in paths)input.Write(path);
            }
        }
        public static string Quote(string value) {
            var result=new StringBuilder("\""); int slashes=0;
            foreach(char c in value) {
                if(c=='\\') { slashes++; continue; }
                if(c=='"') { result.Append('\\',slashes*2+1); result.Append(c); }
                else { result.Append('\\',slashes); result.Append(c); }
                slashes=0;
            }
            result.Append('\\',slashes*2); result.Append('"'); return result.ToString();
        }
    }
    static class Program {
        [STAThread] static void Main(string[] args) {
            bool paused=args.Length==1 && args[0]=="--resume-paused";
            bool resume=paused || (args.Length==1 && args[0]=="--resume");
            I18n.Load("auto");
            bool created;
            using(var mutex=new Mutex(true,"Local\\BlinkViewExplorerShortcut",out created)) {
                if(!created) { if(!resume)MessageBox.Show(I18n.T("快捷鍵工具已在通知區執行。"),"BlinkView"); return; }
                Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
                using(var context=new ShortcutContext(paused,resume)) Application.Run(context);
            }
        }
    }
    [ComImport,Guid("6D5140C1-7436-11CE-8034-00AA006009FA"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IServiceProvider { [PreserveSig] int QueryService(ref Guid service,ref Guid iid,[MarshalAs(UnmanagedType.Interface)] out object result); }
    [ComImport,Guid("00000114-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IOleWindow { [PreserveSig] int GetWindow(out IntPtr window); [PreserveSig] int ContextSensitiveHelp(bool enter); }
    [ComImport,Guid("000214E2-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellBrowser {
        [PreserveSig] int GetWindow(out IntPtr window);
        [PreserveSig] int ContextSensitiveHelp(bool enter);
        [PreserveSig] int InsertMenusSB(IntPtr menu,IntPtr widths);
        [PreserveSig] int SetMenuSB(IntPtr menu,IntPtr oleMenu,IntPtr window);
        [PreserveSig] int RemoveMenusSB(IntPtr menu);
        [PreserveSig] int SetStatusTextSB([MarshalAs(UnmanagedType.LPWStr)] string text);
        [PreserveSig] int EnableModelessSB(bool enable);
        [PreserveSig] int TranslateAcceleratorSB(IntPtr message,ushort id);
        [PreserveSig] int BrowseObject(IntPtr id,uint flags);
        [PreserveSig] int GetViewStateStream(uint mode,out IntPtr stream);
        [PreserveSig] int GetControlWindow(uint id,out IntPtr window);
        [PreserveSig] int SendControlMsg(uint id,uint message,IntPtr w,IntPtr l,out IntPtr result);
        [PreserveSig] int QueryActiveShellView([MarshalAs(UnmanagedType.Interface)] out object view);
    }
    sealed class HotkeyWindow : NativeWindow, IDisposable {
        readonly Action pressed;
        public HotkeyWindow(Action action) { pressed=action; CreateHandle(new CreateParams { Caption="BlinkView shortcut receiver" }); }
        protected override void WndProc(ref Message message) {
            if(message.Msg==0x312 && message.WParam.ToInt32()==731) { pressed(); return; }
            base.WndProc(ref message);
        }
        public void Dispose() { DestroyHandle(); }
    }
    sealed class ShortcutContext : ApplicationContext {
        delegate IntPtr HookProc(int code,IntPtr w,IntPtr l);
        [DllImport("user32.dll",SetLastError=true)] static extern IntPtr SetWindowsHookEx(int id,HookProc callback,IntPtr module,uint thread);
        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr window,int id,uint modifiers,uint key);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr window,int id);
        [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(uint processId);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook,int code,IntPtr w,IntPtr l);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr window,StringBuilder name,int max);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] static extern bool PostThreadMessage(uint thread,uint message,IntPtr w,IntPtr l);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        readonly NotifyIcon tray;
        readonly Control dispatcher=new Control();
        readonly HookProc callback;
        readonly Thread hookThread;
        readonly ManualResetEvent started=new ManualResetEvent(false);
        IntPtr hook;
        uint hookThreadId;
        volatile bool enabled=true,closing;
        bool lc,rc,ls,rs,la,ra,lw,rw,registered;
        HotkeyWindow receiver;
        int busy;
        // Per-process, session-local handshake. The updater holds the paused
        // event through exit so it sees the final UI state, not a stale sample.
        EventWaitHandle ready,pausedState,stopRequest;
        RegisteredWaitHandle stopListener;
        public ShortcutContext(bool paused,bool resume) {
            enabled=!paused;
            var unused=dispatcher.Handle;
            tray=new NotifyIcon { Icon=SystemIcons.Application,Text=I18n.AppName+" · Explorer Ctrl+Q",Visible=true };
            var menu=new ContextMenuStrip();
            var toggle=new ToolStripMenuItem(I18n.T("啟用 Ctrl+Q（僅檔案總管）")) { Checked=enabled,CheckOnClick=true };
            toggle.CheckedChanged+=delegate {
                enabled=toggle.Checked;
                if(pausedState!=null) {if(enabled)pausedState.Reset();else pausedState.Set();}
            };
            menu.Items.Add(toggle); menu.Items.Add(I18n.T("結束快捷鍵工具"),null,delegate { ExitThread(); }); tray.ContextMenuStrip=menu;
            callback=Keyboard;
            hookThread=new Thread(HookLoop) { IsBackground=true,Name="BlinkView Explorer keyboard hook" };
            hookThread.Start(); started.WaitOne(3000);
            if(hook==IntPtr.Zero) { if(!resume)MessageBox.Show(I18n.T("無法啟用鍵盤捷徑。請改用「傳送到」。"),"BlinkView"); closing=true; }
            else {
                string prefix=@"Local\BlinkView.Shortcut."+Process.GetCurrentProcess().Id+".";
                pausedState=new EventWaitHandle(paused,EventResetMode.ManualReset,prefix+"Paused");
                stopRequest=new EventWaitHandle(false,EventResetMode.AutoReset,prefix+"Stop");
                ready=new EventWaitHandle(false,EventResetMode.ManualReset,prefix+"Ready");
                stopListener=ThreadPool.RegisterWaitForSingleObject(stopRequest,delegate {
                    try {dispatcher.BeginInvoke(new Action(delegate {if(!closing)ExitThread();}));}
                    catch(InvalidOperationException) { } // already exiting from the tray
                },null,Timeout.Infinite,true);
                dispatcher.BeginInvoke(new Action(delegate {if(!closing)ready.Set();}));
                if(!resume)tray.ShowBalloonTip(4000,I18n.AppName,I18n.T("Ctrl+Q 開啟選取的檔案與資料夾，未選取時開啟目前資料夾。"),ToolTipIcon.Info);
            }
            if(closing) dispatcher.BeginInvoke(new Action(ExitThread));
        }
        void HookLoop() {
            hookThreadId=GetCurrentThreadId();
            lc=Down(162);rc=Down(163);ls=Down(160);rs=Down(161);la=Down(164);ra=Down(165);lw=Down(91);rw=Down(92);
            using(receiver=new HotkeyWindow(HotkeyPressed)) {
                hook=SetWindowsHookEx(13,callback,GetModuleHandle(null),0); started.Set();
                if(hook!=IntPtr.Zero) {
                    Application.Run();
                    if(registered) UnregisterHotKey(receiver.Handle,731);
                    UnhookWindowsHookEx(hook); hook=IntPtr.Zero;
                }
            }
        }
        static bool Explorer(IntPtr window) {
            var name=new StringBuilder(64); GetClassName(window,name,64);
            return name.ToString()=="CabinetWClass" || name.ToString()=="ExploreWClass";
        }
        void HotkeyPressed() {
            IntPtr target=GetForegroundWindow();
            if(!enabled || closing || !Explorer(target)) return;
            // WM_HOTKEY grants the receiver a normal user-input activation path.
            if(Interlocked.CompareExchange(ref busy,1,0)==0) {
                try { dispatcher.BeginInvoke(new Action(()=>Open(target))); }
                catch { Interlocked.Exchange(ref busy,0); }
            }
        }
        static bool Down(int key) { return (GetAsyncKeyState(key)&0x8000)!=0; }
        IntPtr Keyboard(int code,IntPtr w,IntPtr l) {
            if(code>=0) {
                int msg=w.ToInt32(),key=Marshal.ReadInt32(l);
                bool down=msg==0x100 || msg==0x104,up=msg==0x101 || msg==0x105;
                if(down||up) {
                    switch(key) {
                        case 162: case 17: lc=down; break; case 163: rc=down; break;
                        case 160: case 16: ls=down; break; case 161: rs=down; break;
                        case 164: case 18: la=down; break; case 165: ra=down; break;
                        case 91: lw=down; break; case 92: rw=down; break;
                    }
                    // Register only while Ctrl is held in Explorer. Check every key before
                    // forwarding it, so Ctrl+Q in a different application remains untouched.
                    bool wanted=enabled && !closing && (lc||rc) && !(ls||rs||la||ra||lw||rw) && Explorer(GetForegroundWindow());
                    if(wanted && !registered) registered=RegisterHotKey(receiver.Handle,731,0x4002,81);
                    else if(!wanted && registered) { UnregisterHotKey(receiver.Handle,731); registered=false; }

                }
            }
            return CallNextHookEx(hook,code,w,l);
        }
        static void Release(object value) { if(value!=null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value); }
        static bool? VisibleView(object window) {
            object browser=null,view=null;
            try {
                var service=(IServiceProvider)window;
                Guid sid=new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837"),iid=typeof(IShellBrowser).GUID;
                if(service.QueryService(ref sid,ref iid,out browser)!=0) return null;
                if(((IShellBrowser)browser).QueryActiveShellView(out view)!=0) return null;
                IntPtr handle; if(((IOleWindow)view).GetWindow(out handle)!=0) return null;
                return IsWindowVisible(handle);
            } catch { return null; }
            finally { Release(view); Release(browser); }
        }
        internal static string[] SelectionPaths(object window) {
            object document=null,selection=null,folder=null,self=null;
            try {
                document=((dynamic)window).Document; selection=((dynamic)document).SelectedItems();
                int count=(int)((dynamic)selection).Count;
                var paths=new string[count];
                for(int i=0;i<count;i++) {
                    object item=((dynamic)selection).Item(i);
                    try {
                        string path=(string)((dynamic)item).Path;
                        // .NET Framework also treats a shell namespace path like ::{GUID} as rooted.
                        if(String.IsNullOrWhiteSpace(path)||path.StartsWith("::",StringComparison.Ordinal)||!Path.IsPathRooted(path))
                            throw new InvalidOperationException(I18n.T("請選取檔案系統中的檔案或資料夾。"));
                        paths[i]=path;
                    } finally { Release(item); }
                }
                if(count!=0) return paths;
                folder=((dynamic)document).Folder; self=((dynamic)folder).Self;
                string current=(string)((dynamic)self).Path;
                if(!Directory.Exists(current)) throw new InvalidOperationException(I18n.T("請選取檔案系統中的檔案或資料夾。"));
                return new[]{current};
            } finally { Release(self);Release(folder);Release(selection);Release(document); }
        }
        void Open(IntPtr target) {
            object shell=null,windows=null; var matches=new List<object>();
            try {
                if(closing || GetForegroundWindow()!=target) return;
                shell=Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")); windows=((dynamic)shell).Windows();
                var visible=new List<object>();
                for(int i=0;i<(int)((dynamic)windows).Count;i++) {
                    object window=((dynamic)windows).Item(i); bool retained=false;
                    try {
                        if(Convert.ToInt64(((dynamic)window).HWND)!=target.ToInt64()) continue;
                        matches.Add(window); retained=true; if(VisibleView(window)==true) visible.Add(window);
                    } finally { if(!retained) Release(window); }
                }
                object active=visible.Count==1?visible[0]:matches.Count==1 && VisibleView(matches[0])!=false?matches[0]:null;
                if(active==null) throw new InvalidOperationException(I18n.T("無法確認目前的檔案總管分頁。"));
                string[] paths=SelectionPaths(active);
                if(GetForegroundWindow()!=target || closing) return;
                string exe=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"BlinkView.exe");
                var info=LaunchArguments.StartInfo(exe,paths);
                info.WorkingDirectory=AppDomain.CurrentDomain.BaseDirectory;
                using(var process=Process.Start(info)) {
                    AllowSetForegroundWindow((uint)process.Id);
                    LaunchArguments.SendSelection(process,paths);
                    try { process.WaitForInputIdle(3000); } catch(InvalidOperationException) { }
                    process.Refresh();
                    // Do not steal focus back if the user has meanwhile selected another app.
                    IntPtr foreground=GetForegroundWindow();
                    if(!process.HasExited && (foreground==target || foreground==process.MainWindowHandle) && process.MainWindowHandle!=IntPtr.Zero)
                        SetForegroundWindow(process.MainWindowHandle);
                }
            } catch(Exception ex) { if(!closing) MessageBox.Show(ex.Message,I18n.AppName+" · Ctrl+Q"); }
            finally { foreach(object item in matches) Release(item); Release(windows); Release(shell); Interlocked.Exchange(ref busy,0); }
        }
        protected override void ExitThreadCore() {
            closing=true; tray.Visible=false;
            if(ready!=null)ready.Reset();
            if(hookThreadId!=0) PostThreadMessage(hookThreadId,0x12,IntPtr.Zero,IntPtr.Zero);
            base.ExitThreadCore();
        }
        protected override void Dispose(bool disposing) {
            if(disposing) {
                closing=true;
                if(stopListener!=null)stopListener.Unregister(null);
                if(hookThreadId!=0) PostThreadMessage(hookThreadId,0x12,IntPtr.Zero,IntPtr.Zero);
                tray.Dispose(); dispatcher.Dispose();
                if(ready!=null)ready.Dispose();
                if(stopRequest!=null)stopRequest.Dispose();
                if(pausedState!=null)pausedState.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
