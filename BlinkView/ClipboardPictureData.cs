using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Imaging;

namespace BlinkView {
    static class ClipboardPictureData {
        const string SnapshotFormat="BlinkView.ImageSnapshot.v1";
        internal static DataObject Create(BitmapSource picture,string path,MemoryStream png,MemoryStream effect,MemoryStream marker) {
            var data=new DataObject();
            data.SetImage(picture);
            data.SetData(DataFormats.FileDrop,new[]{path});
            data.SetData("PNG",png);
            data.SetData("Preferred DropEffect",effect);
            data.SetData(SnapshotFormat,marker);
            return data;
        }
        [DllImport("kernel32.dll")] static extern UIntPtr GlobalSize(IntPtr handle);
        [DllImport("kernel32.dll")] static extern IntPtr GlobalLock(IntPtr handle);
        [DllImport("kernel32.dll")] static extern bool GlobalUnlock(IntPtr handle);
        [DllImport("ole32.dll")] static extern void ReleaseStgMedium(ref System.Runtime.InteropServices.ComTypes.STGMEDIUM medium);

        // Accept only the native HGLOBAL stream. Do not deserialize a managed
        // clipboard object or silently open a possibly replaced path on failure.
        internal static unsafe string Snapshot(IDataObject data,PastedImages images) {
            if(data==null||!data.GetDataPresent(SnapshotFormat,false))return null;
            var format=new System.Runtime.InteropServices.ComTypes.FORMATETC {
                cfFormat=unchecked((short)DataFormats.GetDataFormat("PNG").Id),
                dwAspect=System.Runtime.InteropServices.ComTypes.DVASPECT.DVASPECT_CONTENT,
                lindex=-1,tymed=System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL
            };
            System.Runtime.InteropServices.ComTypes.STGMEDIUM medium;
            ((System.Runtime.InteropServices.ComTypes.IDataObject)data).GetData(ref format,out medium);
            try {
                if(medium.tymed!=format.tymed)throw new InvalidDataException();
                long size=checked((long)GlobalSize(medium.unionmember).ToUInt64());
                if(size<33)throw new InvalidDataException();
                var pointer=GlobalLock(medium.unionmember);
                if(pointer==IntPtr.Zero)throw new InvalidDataException();
                try {
                    using(var png=new UnmanagedMemoryStream((byte*)pointer,size))return images.SavePng(png);
                } finally {GlobalUnlock(medium.unionmember);}
            } finally {ReleaseStgMedium(ref medium);}
        }
        [DllImport("user32.dll",EntryPoint="GetClipboardSequenceNumber")]
        internal static extern uint Sequence();
        internal static void CheckSequence(uint expected,uint current,System.Threading.CancellationToken token) {
            if(expected==0||current!=expected||token.IsCancellationRequested)throw new OperationCanceledException();
        }
        public static string[] Write(BitmapSource picture,byte[] png,string path,uint expected,System.Threading.CancellationToken token) {
            CheckSequence(expected,Sequence(),token);
            IDataObject previous=Clipboard.GetDataObject();
            string[] priorPaths=null;
            try {
                priorPaths=previous!=null&&previous.GetDataPresent(DataFormats.FileDrop,false)?
                    previous.GetData(DataFormats.FileDrop,false) as string[]:new string[0];
            } catch(ExternalException){}
            var protectedPaths=priorPaths==null?null:priorPaths.Concat(new[]{path}).ToArray();
            using(var marker=new MemoryStream(new byte[]{1},false))
            using(var pngStream=new MemoryStream(png,false))
            using(var copyEffect=new MemoryStream(new byte[]{1,0,0,0},false)) {
                var data=Create(picture,path,pngStream,copyEffect,marker);
                try {
                    CheckSequence(expected,Sequence(),token);
                    Clipboard.SetDataObject(data,true);
                } catch(ExternalException) {
                    // OLE can acquire the clipboard and then fail while saving it.
                    try {
                        if(Clipboard.IsCurrent(data)) {
                            if(previous==null)Clipboard.Clear();else Clipboard.SetDataObject(previous,true);
                        }
                    } catch(ExternalException){}
                    throw;
                }
            }
            return protectedPaths;
        }
    }
}
