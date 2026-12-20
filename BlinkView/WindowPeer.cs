using System;using System.Linq;using System.Collections.Generic;using System.Runtime.InteropServices;using System.Text;using System.Web.Script.Serialization;using System.Windows;using System.Windows.Interop;
namespace BlinkView {
 static class WindowPeer {
  // Only forward --append inside the same package family or between Portable viewers.
  static readonly string Marker="BlinkView48.Peer"+PackagePaths.Scope,Active="BlinkView48.Active"+PackagePaths.Scope;
  const int CopyData=0x004a,Magic=0x535648;const int Limit=4*1024*1024;
  delegate bool EnumProc(IntPtr window,IntPtr state);
  [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc callback,IntPtr state);
  [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr GetProp(IntPtr hwnd,string name);
  [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern bool SetProp(IntPtr hwnd,string name,IntPtr value);
  [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr RemoveProp(IntPtr hwnd,string name);
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
  [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(uint pid);
  [DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr hwnd,int msg,IntPtr wparam,ref Data data,uint flags,uint timeout,out IntPtr result);
  [StructLayout(LayoutKind.Sequential)] struct Data {public IntPtr Kind;public int Length;public IntPtr Bytes;}
  static JavaScriptSerializer Serializer() {return new JavaScriptSerializer {MaxJsonLength=Limit};}
  public static bool ForwardAppend(LaunchRequest request) {
   if(!request.CanAppendToPeer)return false;
   byte[] bytes=Encoding.UTF8.GetBytes(Serializer().Serialize(request));if(bytes.Length>Limit) throw new ArgumentException("開啟參數過長，請改用 TXT 清單。");
   var peers=new List<IntPtr>();EnumWindows((w,s)=>{if(GetProp(w,Marker)==new IntPtr(Magic)) peers.Add(w);return true;},IntPtr.Zero);
   uint now=unchecked((uint)Environment.TickCount);peers=peers.OrderBy(w=>unchecked(now-(uint)GetProp(w,Active).ToInt64())).ToList();
   IntPtr memory=Marshal.AllocHGlobal(bytes.Length);try {Marshal.Copy(bytes,0,memory,bytes.Length);var data=new Data {Kind=new IntPtr(Magic),Length=bytes.Length,Bytes=memory};
    foreach(var peer in peers) {uint pid;GetWindowThreadProcessId(peer,out pid);AllowSetForegroundWindow(pid);IntPtr answer;if(SendMessageTimeout(peer,CopyData,IntPtr.Zero,ref data,2,1500,out answer)!=IntPtr.Zero && answer==new IntPtr(1)) return true;}
   }finally {Marshal.FreeHGlobal(memory);}return false;
  }
  public static void Attach(Window window,Action<LaunchRequest> receive) {
   var handle=new WindowInteropHelper(window).Handle;var source=HwndSource.FromHwnd(handle);SetProp(handle,Marker,new IntPtr(Magic));Action active=()=>SetProp(handle,Active,new IntPtr(unchecked((long)(uint)Environment.TickCount)));active();window.Activated+=delegate {active();};
   HwndSourceHook hook=delegate(IntPtr h,int msg,IntPtr w,IntPtr l,ref bool handled) {
    if(msg!=CopyData) return IntPtr.Zero;
    try {var data=(Data)Marshal.PtrToStructure(l,typeof(Data));if(data.Kind!=new IntPtr(Magic)||data.Length<=0||data.Length>Limit||data.Bytes==IntPtr.Zero) return IntPtr.Zero;var bytes=new byte[data.Length];Marshal.Copy(data.Bytes,bytes,0,bytes.Length);var request=Serializer().Deserialize<LaunchRequest>(new UTF8Encoding(false,true).GetString(bytes));
     if(request==null||!request.CanAppendToPeer||request.Paths.Length>100000)return IntPtr.Zero;
     window.Dispatcher.BeginInvoke(new Action(()=>receive(request)));handled=true;return new IntPtr(1);
    }catch {return IntPtr.Zero;}
   };source.AddHook(hook);window.Closed+=delegate {RemoveProp(handle,Marker);RemoveProp(handle,Active);source.RemoveHook(hook);};
  }
 }
}
