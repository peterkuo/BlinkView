using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BlinkView {
    sealed partial class Viewer {
        readonly SemaphoreSlim clipboardDecode=new SemaphoreSlim(1,1);
        CancellationTokenSource clipboardImageJob;

        MenuItem CopyImageCommand(string path) {
            return Command("複製圖片到剪貼簿",()=>CopyImageToClipboard(path),HasPdfSelection()?"":"Ctrl+C",enabled:path!=null);
        }

        void CancelClipboardImage() {
            if(clipboardImageJob!=null)clipboardImageJob.Cancel();
        }

        async void CopyImageToClipboard(string path) {
            if(!RequirePictureTarget(path))return;
            ImageSurface image=surface;
            if(gridSide>1&&!PicturePath.Comparer.Equals(path,presentedPath)) {
                for(int slot=0;slot<PageCount(PageStart);slot++)
                    if(PicturePath.Comparer.Equals(DisplayedGridPath(slot,true),path)) {
                        image=cellImages[slot];
                        break;
                    }
            }
            var displayed=stripMode?StripCurrentPicture():image.DrawnPicture;
            var stamp=DisplayedStamp(path);
            if(stamp==null){Notice(I18n.T("檔案已變更或無法核對，已略過。"));return;}
            int angle=stripMode?ViewTurns(path)*90:image.Rotation;
            uint sequence=ClipboardPictureData.Sequence();
            CancelClipboardImage();
            ++inspectorCopyVersion;
            var job=new CancellationTokenSource();
            clipboardImageJob=job;
            Notice(I18n.T("正在複製圖片…"));
            try {
                await clipboardDecode.WaitAsync(job.Token);
                Tuple<ClipboardFile,BitmapSource,byte[]> prepared;
                try {
                    prepared=await Task.Run(()=>PrepareCheckedClipboard(path,displayed,stamp,angle,job.Token),job.Token);
                }finally {clipboardDecode.Release();}
                using(var file=prepared.Item1) {
                    if(job.IsCancellationRequested||!IsLoaded)return;
                    var protectedPaths=ClipboardPictureData.Write(prepared.Item2,prepared.Item3,file.Path,sequence,job.Token);
                    file.KeepForPaste();
                    if(protectedPaths!=null) {
                        var trimTask=Task.Run(()=>{try{ClipboardFile.TrimOldStages(protectedPaths);}catch(Exception ex){AppLog.Write("Clipboard",ex.Message,ex);}});
                        if(trimTask==null)return;
                    }
                }
                Notice(I18n.T("已複製，可貼上圖片或檔案"));
            }catch(OperationCanceledException){}catch(Exception ex) {
                if(!job.IsCancellationRequested&&IsLoaded)Notice(I18n.T("無法複製圖片。")+ex.GetBaseException().Message);
            }finally {
                if(ReferenceEquals(clipboardImageJob,job))clipboardImageJob=null;
                job.Dispose();
            }
        }

        static Tuple<ClipboardFile,BitmapSource,byte[]> PrepareClipboardImage(string path,Picture displayed,int angle,CancellationToken token) {
            return PrepareCheckedClipboard(path,displayed,displayed==null?FileStamp.ForPicture(path):displayed.SourceStamp,angle,token);
        }
        static Tuple<ClipboardFile,BitmapSource,byte[]> PrepareCheckedClipboard(string path,Picture displayed,FileStamp stamp,int angle,CancellationToken token) {
            using(var scope=new ArchiveScope(true,token)) {
                if(displayed!=null&&!FileStamp.Same(stamp,displayed.SourceStamp))throw new FileChangedException(path);
                var guard=ExportBatch.GuardSource(path,stamp);
                ClipboardFile file=null;
                try {
                    file=ClipboardFile.Prepare(path,token);
                    file.SourceGuard=guard;
                    var image=PrepareClipboardPixels(path,file.Path,displayed,angle,token);
                    if(!PicturePath.Comparer.Equals(path,file.Path)) {
                        guard.Dispose();file.SourceGuard=null; // isolated copy now owns both forms
                    }
                    return Tuple.Create(file,image.Item1,image.Item2);
                } catch {
                    if(file!=null)file.Dispose();else guard.Dispose();
                    throw;
                }
            }
        }

        static Tuple<BitmapSource,byte[]> PrepareClipboardPixels(string source,string path,Picture displayed,int angle,CancellationToken token) {
            token.ThrowIfCancellationRequested();
            var full=displayed;
            if(displayed==null||displayed.PixelWidth!=displayed.Width||displayed.PixelHeight!=displayed.Height) {
                try {
                    full=displayed!=null&&displayed.PdfDirectOriginal?Decoder.ReadForViewer(source,0,displayed.Width):Decoder.Read(path,0);
                    if(displayed!=null&&displayed.PdfDirectOriginal&&(full.PixelWidth!=full.Width||full.PixelHeight!=full.Height))
                        full=Decoder.Read(path,0);
                }finally {GpuJpeg.ReleaseThread();}
            }
            token.ThrowIfCancellationRequested();
            if(full.PixelWidth!=full.Width||full.PixelHeight!=full.Height)
                throw new IOException("無法取得原尺寸圖片。");
            BitmapSource bitmap=full.ComposeFullBitmap();
            if(displayed!=null)angle=(angle+JpegDirectionWriter.RotationBetween(full.Orientation,displayed.Orientation))%360;
            if(angle!=0) {
                bitmap=new TransformedBitmap(bitmap,new RotateTransform(angle));
                bitmap.Freeze();
            }
            var encoder=new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using(var stream=new MemoryStream()) {
                encoder.Save(stream);
                return Tuple.Create(bitmap,stream.ToArray());
            }
        }
    }
}
