using System;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace BlinkView {
    static class ClipboardText {
        public const int CannotOpen=unchecked((int)0x800401D0);
        const uint Moveable=0x0002,UnicodeText=13;

        public static void Write(IntPtr owner,string text) {
            WriteIfCurrent(owner,text,null);
        }
        internal static void WriteIfCurrent(IntPtr owner,string text,uint? expected) {
            if(owner==IntPtr.Zero)throw new ArgumentException("A clipboard owner window is required.","owner");
            int size=checked((text.Length+1)*sizeof(char));
            IntPtr memory=GlobalAlloc(Moveable,new UIntPtr((uint)size));
            if(memory==IntPtr.Zero)throw new Win32Exception();
            try {
                var pointer=GlobalLock(memory);
                if(pointer==IntPtr.Zero)throw new Win32Exception();
                try {
                    Marshal.Copy(text.ToCharArray(),0,pointer,text.Length);
                    Marshal.WriteInt16(pointer,size-sizeof(char),0);
                } finally { GlobalUnlock(memory); }

                // Publish the complete text while we hold the clipboard. There is no later OLE flush.
                if(!OpenClipboard(owner))
                    throw new ExternalException("OpenClipboard failed (Win32 "+Marshal.GetLastWin32Error()+").",CannotOpen);
                try {
                    // Test while we own the clipboard, before replacing any newer copy.
                    if(expected.HasValue)ClipboardPictureData.CheckSequence(expected.Value,ClipboardPictureData.Sequence(),System.Threading.CancellationToken.None);
                    if(!EmptyClipboard()||SetClipboardData(UnicodeText,memory)==IntPtr.Zero)throw new Win32Exception();
                    memory=IntPtr.Zero; // Windows owns the buffer from here.
                } finally { CloseClipboard(); }
            } finally { if(memory!=IntPtr.Zero)GlobalFree(memory); }
        }

        [DllImport("user32.dll",SetLastError=true)] static extern bool OpenClipboard(IntPtr owner);
        [DllImport("user32.dll",SetLastError=true)] static extern bool EmptyClipboard();
        [DllImport("user32.dll",SetLastError=true)] static extern IntPtr SetClipboardData(uint format,IntPtr memory);
        [DllImport("user32.dll")] static extern bool CloseClipboard();
        [DllImport("kernel32.dll",SetLastError=true)] static extern IntPtr GlobalAlloc(uint flags,UIntPtr size);
        [DllImport("kernel32.dll",SetLastError=true)] static extern IntPtr GlobalLock(IntPtr memory);
        [DllImport("kernel32.dll")] static extern bool GlobalUnlock(IntPtr memory);
        [DllImport("kernel32.dll")] static extern IntPtr GlobalFree(IntPtr memory);
    }
}
