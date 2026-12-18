using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Imaging;

namespace BlinkView {
    static class ClipboardPictureData {
        public static string[] Write(BitmapSource picture,byte[] png,string path) {
            IDataObject previous=Clipboard.GetDataObject();
            string[] priorPaths=null;
            try {
                priorPaths=previous!=null&&previous.GetDataPresent(DataFormats.FileDrop,false)?
                    previous.GetData(DataFormats.FileDrop,false) as string[]:new string[0];
            } catch(ExternalException){}
            var protectedPaths=priorPaths==null?null:priorPaths.Concat(new[]{path}).ToArray();
            var data=new DataObject();
            data.SetImage(picture);
            data.SetData(DataFormats.FileDrop,new[]{path});
            using(var pngStream=new MemoryStream(png,false))
            using(var copyEffect=new MemoryStream(new byte[]{1,0,0,0},false)) {
                data.SetData("PNG",pngStream);
                data.SetData("Preferred DropEffect",copyEffect);
                try {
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
