using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace BlinkView {
    sealed partial class Viewer {
        static string ImageCopyFormat(string path) {
            string ext=Path.GetExtension(path).ToLowerInvariant();
            if(ext==".jpeg")return ".jpg";
            if(ext==".tiff")return ".tif";
            return ext;
        }

        static string ImageCopyDestinationError(string source,string destination,bool allowOriginal) {
            // The paste cache is reclaimed on close, including abandoned sessions.
            // Never accept it as a permanent output, even when bypassing the dialog.
            if(ClipboardFile.IsPaste(destination))return I18n.T("請選擇其他匯出路徑。");
            string original=ArchiveSource.Container(source);
            if(String.Equals(Path.GetFullPath(original),Path.GetFullPath(destination),StringComparison.OrdinalIgnoreCase))
                return I18n.T("請另選檔名以保留原檔。");
            string format=ImageCopyFormat(destination);
            if(format==".png"||format==".jpg")return null;
            string sourceFormat=ImageCopyFormat(source);
            if(allowOriginal && (format==".bmp"||format==".tif"||(format.Length>1&&format==sourceFormat)))return null;
            string choices=allowOriginal ? "PNG, JPEG, BMP, TIFF" : "PNG, JPEG";
            if(allowOriginal && sourceFormat.Length>1 && sourceFormat!=".png" && sourceFormat!=".jpg" && sourceFormat!=".bmp" && sourceFormat!=".tif")
                choices+=", "+Path.GetExtension(source);
            return I18n.F("請選擇可儲存的格式：{0}",choices);
        }

        bool ChooseImageCopyPath(SaveFileDialog dialog,string source,bool allowOriginal,out FileStamp replace) {
            if(!ArchiveSource.IsEntry(source)&&ClipboardFile.IsPaste(source)) {
                dialog.InitialDirectory=Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
                string stem=Path.GetFileNameWithoutExtension(source);
                if(stem.Length>0&&dialog.FileName.StartsWith(stem,StringComparison.OrdinalIgnoreCase))
                    dialog.FileName="Image"+dialog.FileName.Substring(stem.Length);
            }
            FileStamp existing=null;
            dialog.FileOk+=delegate(object sender,System.ComponentModel.CancelEventArgs e) {
                string error=ImageCopyDestinationError(source,dialog.FileName,allowOriginal);
                if(error!=null) {
                    e.Cancel=true;
                    MessageBox.Show(this,error,dialog.Title);
                } else existing=FileStamp.ReadPhysical(dialog.FileName);
            };
            bool accepted=dialog.ShowDialog(this)==true;
            replace=existing;
            return accepted;
        }

        static void EncodeImageCopy(BitmapSource image,string destination,Stream output) {
            BitmapEncoder encoder;
            switch(ImageCopyFormat(destination)) {
                case ".png": encoder=new PngBitmapEncoder(); break;
                case ".jpg": encoder=new JpegBitmapEncoder {QualityLevel=95}; break;
                case ".bmp": encoder=new BmpBitmapEncoder(); break;
                case ".tif": encoder=new TiffBitmapEncoder(); break;
                default: throw new InvalidOperationException();
            }
            encoder.Frames.Add(BitmapFrame.Create(image));
            encoder.Save(output);
        }

        static void WriteOriginalImageCopy(string source,string destination,FileStamp replace) {
            WriteDisplayedImageCopy(source,destination,replace,FileStamp.ForPicture(source));
        }

        static void WriteDisplayedImageCopy(string source,string destination,FileStamp replace,FileStamp displayed) {
            using(var guard=ExportBatch.GuardSource(source,displayed))
            WriteImageCopy(source,destination,replace,true,delegate(Stream output) {
                if(ImageCopyFormat(source)==ImageCopyFormat(destination)) {
                    using(var lease=ArchiveSource.Materialize(source)) {
                        // PDF page names can describe a PNG even when its native cache is JPEG.
                        if(!PdfSource.IsEntry(source)||ImageCopyFormat(lease.Path)==ImageCopyFormat(destination)) {
                            using(var input=File.OpenRead(lease.Path))input.CopyTo(output);
                            return;
                        }
                    }
                }
                EncodeImageCopy(Decoder.Read(source,0).ComposeFullBitmap(),destination,output);
            },CancellationToken.None);
        }

        static void WriteImageCopy(string source,string destination,FileStamp replace,bool allowOriginal,Action<Stream> encode,CancellationToken token) {
            string error=ImageCopyDestinationError(source,destination,allowOriginal);
            if(error!=null)throw new IOException(error);
            AtomicOutput.Write(new[]{ArchiveSource.Container(source)},destination,replace,encode,token);
        }
    }
}
