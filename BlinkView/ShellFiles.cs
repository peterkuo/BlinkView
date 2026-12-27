using System;
using System.IO;
using System.Runtime.InteropServices;
namespace BlinkView {
    // Every call runs on an STA worker. Store the Shell parsing name of the exact
    // recycled item, never search the Recycle Bin by its ambiguous display name.
    static class ShellFiles {
        [DllImport("shell32.dll",CharSet=CharSet.Unicode,PreserveSig=false)]
        static extern void SHCreateItemFromParsingName(string name,IntPtr context,ref Guid iid,out IShellItem item);
        static IShellItem Item(string path) { var id=typeof(IShellItem).GUID; IShellItem item; SHCreateItemFromParsingName(path,IntPtr.Zero,ref id,out item); return item; }
        public static void CheckRoundTrip(string folder) {
            string a=Path.Combine(folder,"recycle-test-a.bmp"),b=Path.Combine(folder,"recycle-test-b.bmp");
            string target=Path.Combine(folder,"move-destination");
            Directory.CreateDirectory(target);
            File.WriteAllText(a,"BlinkView recycle test A");
            File.WriteAllText(b,"BlinkView recycle test B");
            string[] paths={a,b};
            var journal=new FileJournal(Recycle,Move,Move) {CheckedMove=MoveChecked,CheckedRecycle=RecycleChecked,CheckedRestore=RestoreChecked};
            var first=journal.Execute(FileAction.Delete,a,null,paths,0,recordHistory:false);
            FileRecord second=null;
            try {
                using(File.Open(b,FileMode.Open,FileAccess.Read,FileShare.None))
                    CheckRejected(()=>journal.Execute(FileAction.Delete,b,null,paths,1,recordHistory:false),"locked file recycle");
                Check(File.Exists(b),"locked source remains in place");
                second=journal.Execute(FileAction.Delete,b,null,paths,1,recordHistory:false);
                journal.AddBatch(new[]{first,second});
                Check(!File.Exists(a)&&!File.Exists(b),"both originals were recycled");

                File.WriteAllText(a,"conflicting file");
                CheckRejected(()=>journal.Undo(),"undo with an occupied original path");
                Check(first.Applied&&!second.Applied&&File.ReadAllText(a)=="conflicting file"&&File.ReadAllText(b)=="BlinkView recycle test B",
                    "partial undo preserves the conflict and restores the other file");
                File.Delete(a);
                journal.Undo();
                Check(!first.Applied&&!second.Applied&&File.ReadAllText(a)=="BlinkView recycle test A","retry completes the partial undo");
                journal.Redo();
                Check(!File.Exists(a)&&!File.Exists(b),"batch redo recycles both originals");
                journal.Undo();
                Check(File.ReadAllText(a)=="BlinkView recycle test A"&&File.ReadAllText(b)=="BlinkView recycle test B","batch restores exact contents");
            } finally {
                // Restore any fixture still in the Recycle Bin if an assertion fails.
                foreach(var record in new[]{first,second}) {
                    if(record==null||!record.Applied||String.IsNullOrEmpty(record.Recycled)) continue;
                    string cleanup=Path.Combine(folder,Guid.NewGuid().ToString("N")+".bmp");
                    try { Move(record.Recycled,cleanup); }
                    catch(IOException) { }
                    catch(COMException) { }
                }
            }
            string occupied=Path.Combine(target,Path.GetFileName(a));
            File.WriteAllText(occupied,"pre-existing destination");
            var moved=journal.Execute(FileAction.Move,a,target,paths,0);
            Check(!File.Exists(a)&&File.ReadAllText(occupied)=="pre-existing destination"&&moved.Destination!=occupied,"move chooses a free name");
            journal.Undo();
            Check(File.ReadAllText(a)=="BlinkView recycle test A"&&!File.Exists(moved.Destination),"move undo restores the exact source");
        }
        static void Check(bool condition,string operation) {
            if(!condition) throw new IOException("Windows file operation check failed: "+operation);
        }
        static void CheckRejected(Action action,string operation) {
            try { action(); }
            catch(IOException) { return; }
            catch(COMException) { return; }
            throw new IOException("Windows file operation should have failed: "+operation);
        }
        public static bool SupportsRecycleBin(string path) {
            try {
                string full=Path.GetFullPath(path);
                string root=Path.GetPathRoot(full);
                if(String.IsNullOrEmpty(root)||root.StartsWith(@"\\",StringComparison.Ordinal)) return false;
                return new DriveInfo(root).DriveType==DriveType.Fixed;
            } catch {
                return false;
            }
        }
        public static string Recycle(string path) {
            // Network / removable destinations may not offer recoverable recycling.
            if(!SupportsRecycleBin(path)) throw new RecycleUnavailableException();
            return Run(path,null,true);
        }
        internal static string RecycleChecked(string path,FileStamp stamp) {
            if(stamp==null)throw new FileChangedException(path);
            if(!SupportsRecycleBin(path))throw new RecycleUnavailableException();
            // IFileOperation accepts a Shell item, not a handle. Claim the verified
            // file once. Shell must never look up the old name after that point.
            string stem=Path.GetFileNameWithoutExtension(path),ext=Path.GetExtension(path);
            string suffix=".bv-"+Guid.NewGuid().ToString("N")+ext;
            if(suffix.Length>=255)throw new PathTooLongException();
            string pending=Path.Combine(Path.GetDirectoryName(path),stem.Substring(0,Math.Min(stem.Length,255-suffix.Length))+suffix);
            var claimed=VerifiedFile.Move(path,pending,stamp,false);
            try {
                var frozen=FileStamp.ReadPhysical(pending);
                if(claimed==null||!claimed.SameFile(frozen))throw new FileChangedException(pending);
                return Run(pending,null,true,frozen);
            } catch(Exception error) {
                var left=FileStamp.ReadPhysical(pending);
                if(left!=null) {
                    try {
                        if(claimed==null||!claimed.SameFile(left))throw new FileChangedException(pending);
                        VerifiedFile.Move(pending,path,left,false);
                    } catch(Exception rollback) {
                        throw new IOException(I18n.T("檔案操作未完成")+Environment.NewLine+pending+Environment.NewLine+rollback.Message,error);
                    }
                }
                throw;
            }
        }
        public static void Move(string source,string destination) { FileJournal.Vacant(destination); Run(source,destination,false); }
        internal static void RestoreChecked(string source,string destination,FileStamp expected) {
            if(expected==null)throw new FileChangedException(source);
            FileJournal.Vacant(destination);
            Run(source,destination,false,expected);
        }
        internal static FileStamp MoveChecked(string source,string destination,FileStamp stamp) {
            FileJournal.Vacant(destination);
            if(stamp==null)throw new FileChangedException(source);
            return VerifiedFile.Move(source,destination,stamp,true);
        }
        static string Run(string source,string destination,bool delete,FileStamp expected=null) {
            IFileOperation operation=null; IShellItem item=null,folder=null;
            try {
                operation=(IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("3AD05575-8857-4850-9277-11B85BDB8E09")));
                // No automatic overwrite, no silent fallback to permanent deletion.
                operation.SetOperationFlags(0x00080000|0x00100000|0x0400|0x0004|0x2000);
                item=Item(source); var sink=new Sink { Destination=destination,Deleting=delete,Source=source,Expected=expected };
                if(delete) operation.DeleteItem(item,sink);
                else { folder=Item(Path.GetDirectoryName(destination)); operation.MoveItem(item,folder,Path.GetFileName(destination),sink); }
                try {operation.PerformOperations();}
                catch(Exception) {if(sink.Changed)throw new FileChangedException(source);if(sink.RecycleRefused)throw new RecycleUnavailableException();throw;}
                if(sink.Changed)throw new FileChangedException(source);
                if(sink.RecycleRefused)throw new RecycleUnavailableException();
                bool aborted; operation.GetAnyOperationsAborted(out aborted);
                if(sink.Error<0) Marshal.ThrowExceptionForHR(sink.Error);
                if(aborted || !sink.Completed) throw new IOException("檔案操作已取消或未完成。");
                if(delete && String.IsNullOrEmpty(sink.Result)) throw new IOException("Windows 未回傳回收項目，請到資源回收桶檢查／還原此檔案。");
                if(!delete && !File.Exists(destination)) throw new IOException("無法確認目的檔案，請檢查目的資料夾。");
                return sink.Result;
            } finally {
                if(folder!=null) Marshal.ReleaseComObject(folder); if(item!=null) Marshal.ReleaseComObject(item); if(operation!=null) Marshal.ReleaseComObject(operation);
            }
        }
        [ComImport,Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IShellItem {
            void BindToHandler(IntPtr bc,ref Guid bhid,ref Guid iid,out IntPtr result);
            void GetParent(out IShellItem parent);
            void GetDisplayName(uint type,out IntPtr name);
            void GetAttributes(uint mask,out uint attributes);
            void Compare(IShellItem other,uint hint,out int order);
        }
        [ComImport,Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFileOperation {
            void Advise(ISink sink,out uint cookie); void Unadvise(uint cookie); void SetOperationFlags(uint flags);
            void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string message); void SetProgressDialog(IntPtr dialog); void SetProperties(IntPtr properties); void SetOwnerWindow(IntPtr owner);
            void ApplyPropertiesToItem(IShellItem item); void ApplyPropertiesToItems(IntPtr items);
            void RenameItem(IShellItem item,[MarshalAs(UnmanagedType.LPWStr)] string name,ISink sink); void RenameItems(IntPtr items,[MarshalAs(UnmanagedType.LPWStr)] string name);
            void MoveItem(IShellItem item,IShellItem folder,[MarshalAs(UnmanagedType.LPWStr)] string name,ISink sink); void MoveItems(IntPtr items,IShellItem folder);
            void CopyItem(IShellItem item,IShellItem folder,[MarshalAs(UnmanagedType.LPWStr)] string name,ISink sink); void CopyItems(IntPtr items,IShellItem folder);
            void DeleteItem(IShellItem item,ISink sink); void DeleteItems(IntPtr items);
            void NewItem(IShellItem folder,uint attributes,[MarshalAs(UnmanagedType.LPWStr)] string name,[MarshalAs(UnmanagedType.LPWStr)] string template,ISink sink);
            void PerformOperations(); void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
        }
        [ComVisible(true),Guid("04B0F1A7-9490-44BC-96E1-4296A31252E2"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface ISink {
            [PreserveSig] int StartOperations(); [PreserveSig] int FinishOperations(int result);
            [PreserveSig] int PreRenameItem(uint flags,IShellItem item,[MarshalAs(UnmanagedType.LPWStr)] string name);
            [PreserveSig] int PostRenameItem(uint flags,IShellItem item,[MarshalAs(UnmanagedType.LPWStr)] string name,int result,IShellItem created);
            [PreserveSig] int PreMoveItem(uint flags,IShellItem item,IShellItem folder,[MarshalAs(UnmanagedType.LPWStr)] string name);
            [PreserveSig] int PostMoveItem(uint flags,IShellItem item,IShellItem folder,[MarshalAs(UnmanagedType.LPWStr)] string name,int result,IShellItem created);
            [PreserveSig] int PreCopyItem(uint flags,IShellItem item,IShellItem folder,[MarshalAs(UnmanagedType.LPWStr)] string name);
            [PreserveSig] int PostCopyItem(uint flags,IShellItem item,IShellItem folder,[MarshalAs(UnmanagedType.LPWStr)] string name,int result,IShellItem created);
            [PreserveSig] int PreDeleteItem(uint flags,IShellItem item);
            [PreserveSig] int PostDeleteItem(uint flags,IShellItem item,int result,IShellItem created);
            [PreserveSig] int PreNewItem(uint flags,IShellItem folder,[MarshalAs(UnmanagedType.LPWStr)] string name);
            [PreserveSig] int PostNewItem(uint flags,IShellItem folder,[MarshalAs(UnmanagedType.LPWStr)] string name,[MarshalAs(UnmanagedType.LPWStr)] string template,uint attributes,int result,IShellItem created);
            [PreserveSig] int UpdateProgress(uint total,uint done); [PreserveSig] int ResetTimer(); [PreserveSig] int PauseTimer(); [PreserveSig] int ResumeTimer();
        }
        [ComVisible(true),ClassInterface(ClassInterfaceType.None)]
        public sealed class Sink : ISink {
            internal string Source;
            internal FileStamp Expected;
            internal bool Changed;
            public string Result,Destination; public bool Deleting,Completed,RecycleRefused; public int Error;
            public int StartOperations() { return 0; } public int FinishOperations(int result) { if(result<0) Error=result; return 0; }
            public int PreRenameItem(uint f,IShellItem i,string n) { return 0; }
            public int PostRenameItem(uint f,IShellItem i,string n,int r,IShellItem c) { return 0; }
            public int PreMoveItem(uint f,IShellItem i,IShellItem d,string n) {
                if(File.Exists(Destination)||Directory.Exists(Destination))return unchecked((int)0x80070050);
                if(Expected!=null&&!FileStamp.Same(Expected,FileStamp.ReadPhysical(Source))) {
                    Changed=true;
                    return unchecked((int)0x80004004);
                }
                return 0;
            }
            public int PostMoveItem(uint f,IShellItem i,IShellItem d,string n,int r,IShellItem c) { Error=r; Completed=r>=0; return 0; }
            public int PreCopyItem(uint f,IShellItem i,IShellItem d,string n) { return 0; }
            public int PostCopyItem(uint f,IShellItem i,IShellItem d,string n,int r,IShellItem c) { return 0; }
            public int PreDeleteItem(uint f,IShellItem i) {
                RecycleRefused=(f&0x80)==0;
                Changed=Expected!=null&&!FileStamp.Same(Expected,FileStamp.ReadPhysical(Source));
                return RecycleRefused||Changed?unchecked((int)0x80004004):0;
            }
            public int PostDeleteItem(uint f,IShellItem i,int r,IShellItem c) {
                Error=r; Completed=r>=0;
                if(r>=0 && c!=null) try { IntPtr name; c.GetDisplayName(0x80028000,out name); try { Result=Marshal.PtrToStringUni(name); } finally { Marshal.FreeCoTaskMem(name); } } catch(Exception ex) { Error=Marshal.GetHRForException(ex); }
                return 0;
            }
            public int PreNewItem(uint f,IShellItem d,string n) { return 0; }
            public int PostNewItem(uint f,IShellItem d,string n,string t,uint a,int r,IShellItem c) { return 0; }
            public int UpdateProgress(uint t,uint d) { return 0; } public int ResetTimer() { return 0; } public int PauseTimer() { return 0; } public int ResumeTimer() { return 0; }
        }
    }
}
