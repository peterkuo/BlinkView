using System;
using System.IO;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace BlinkView {
    // The name may be re-used immediately. Never re-open it to rename or
    // dispose a file after the final identity check.
    static class VerifiedFile {
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern SafeFileHandle CreateFile(string path,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool SetFileInformationByHandle(SafeFileHandle file,int kind,byte[] buffer,int length);
        delegate uint Progress(long total,long done,long streamSize,long transferred,uint stream,uint reason,IntPtr source,IntPtr target,IntPtr data);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern bool CopyFileEx(string source,string target,Progress callback,IntPtr data,IntPtr cancel,uint flags);

        static IOException Failure(int error,string path) {
            return FileAccessCheck.Error(error,path,new Win32Exception(error).Message);
        }
        // Metadata only. This handle must never authorize a rename or a delete.
        internal static FileStamp ReadIdentity(string path) {
            using(var h=CreateFile(path,0,7,IntPtr.Zero,3,0x00200000,IntPtr.Zero))
                return h.IsInvalid?null:FileStamp.FromHandle(h);
        }
        static SafeFileHandle Open(string path,FileStamp expected) {
            // GENERIC_READ | DELETE, FILE_SHARE_READ, OPEN_EXISTING, OPEN_REPARSE_POINT.
            var h=CreateFile(path,0x80010000,1,IntPtr.Zero,3,0x00200000,IntPtr.Zero);
            if(h.IsInvalid) {
                int error=Marshal.GetLastWin32Error();
                h.Dispose();
                if(error==2||error==3)throw new FileChangedException(path);
                throw Failure(error,path);
            }
            if(!FileStamp.Same(expected,FileStamp.FromHandle(h))) {
                h.Dispose();
                throw new FileChangedException(path);
            }
            return h;
        }
        static void Remove(SafeFileHandle h,string path) {
            byte[] delete={1};
            if(!SetFileInformationByHandle(h,4,delete,delete.Length))throw Failure(Marshal.GetLastWin32Error(),path);
        }
        internal static void Delete(string path,FileStamp expected) {
            using(var h=Open(path,expected))Remove(h,path);
        }
        static bool Rename(SafeFileHandle h,string path,bool allowCross) {
            // FILE_RENAME_INFO: flags=0 (no replacement), aligned NULL root,
            // DWORD byte length followed by WCHAR[].
            string full=Path.GetFullPath(path);
            int lengthOffset=2*IntPtr.Size, offset=lengthOffset+4;
            var bytes=new byte[offset+full.Length*2+2];
            Buffer.BlockCopy(BitConverter.GetBytes(full.Length*2),0,bytes,lengthOffset,4);
            Buffer.BlockCopy(full.ToCharArray(),0,bytes,offset,full.Length*2);
            if(SetFileInformationByHandle(h,3,bytes,bytes.Length))return true;
            int error=Marshal.GetLastWin32Error();
            if(allowCross&&error==17)return false; // ERROR_NOT_SAME_DEVICE
            throw Failure(error,path);
        }
        internal static FileStamp Move(string source,string target,FileStamp expected,bool allowCross) {
            using(var h=Open(source,expected)) {
                if(Rename(h,target,allowCross))return FileStamp.FromHandle(h);
            }
            return AcrossVolumes(source,target,expected);
        }
        static FileStamp AcrossVolumes(string source,string target,FileStamp expected) {
            // CopyFileEx preserves alternate streams. Bind the stage to the actual
            // copy handle, never to a file found later under the same name.
            string stage=Path.Combine(Path.GetDirectoryName(target),".bv-"+Guid.NewGuid().ToString("N")+".tmp");
            FileStamp written=null;
            FileFingerprint original;
            using(var read=FileAccessCheck.Read(source,FileShare.Read)) {
                if(!FileStamp.Same(expected,FileStamp.FromHandle(read.SafeFileHandle)))throw new FileChangedException(source);
                original=FileFingerprint.ReadStream(read,source);
                Progress progress=(a,b,c,d,n,r,src,dst,data)=>{
                    using(var handle=new SafeFileHandle(dst,false))written=FileStamp.FromHandle(handle);
                    return 3; // PROGRESS_QUIET: only the first callback is needed
                };
                if(!CopyFileEx(source,stage,progress,IntPtr.Zero,IntPtr.Zero,1))throw Failure(Marshal.GetLastWin32Error(),target);
            }
            var copied=FileStamp.ReadPhysical(stage);
            if(written==null||!written.SameObject(copied))throw new FileChangedException(stage);
            using(var dst=Open(stage,copied))
            using(var check=new FileStream(dst,FileAccess.Read)) {
                FileStamp result;
                bool published=false;
                try {
                    if(!original.SameBytes(FileFingerprint.ReadStream(check,stage)))throw new FileChangedException(stage);
                    using(var src=Open(source,expected)) {
                        Rename(dst,target,false);
                        published=true;
                        result=FileStamp.FromHandle(dst);
                        if(result==null)throw new FileChangedException(target);
                        Remove(src,source);
                    }
                } catch(Exception error) {
                    // Only dispose our own uncommitted copy. If already published,
                    // leave both copies for inspection instead of guessing ownership.
                    if(published)throw new IOException(I18n.T("已輸出部分檔案，請核對目的資料夾")+Environment.NewLine+target+
                        Environment.NewLine+error.Message,error);
                    Remove(dst,stage);
                    throw;
                }
                return result;
            }
        }
    }
}
