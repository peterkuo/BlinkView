using System;
using System.IO;

namespace BlinkView {
    static class ImageDirectionWriter {
        const string TemporaryPrefix=".blinkview-orientation-";

        public static bool Supports(string path) {
            if(String.IsNullOrEmpty(path))return false;
            string ext=Path.GetExtension(path);
            return ext.Equals(".jpg",StringComparison.OrdinalIgnoreCase)
                ||ext.Equals(".jpeg",StringComparison.OrdinalIgnoreCase)
                ||ext.Equals(".jfif",StringComparison.OrdinalIgnoreCase)
                ||ext.Equals(".jpe",StringComparison.OrdinalIgnoreCase)
                ||ext.Equals(".heic",StringComparison.OrdinalIgnoreCase)
                ||ext.Equals(".heif",StringComparison.OrdinalIgnoreCase)
                ||ext.Equals(".hif",StringComparison.OrdinalIgnoreCase)
                ||ext.Equals(".png",StringComparison.OrdinalIgnoreCase)
                ||ext.Equals(".webp",StringComparison.OrdinalIgnoreCase)
                ||ext.Equals(".bmp",StringComparison.OrdinalIgnoreCase);
        }

        public static string FormatLabel(string path) {
            string ext=Path.GetExtension(path)??"";
            if(ext.Equals(".jpg",StringComparison.OrdinalIgnoreCase)||ext.Equals(".jpeg",StringComparison.OrdinalIgnoreCase)||ext.Equals(".jfif",StringComparison.OrdinalIgnoreCase)||ext.Equals(".jpe",StringComparison.OrdinalIgnoreCase))return "JPEG";
            if(ext.Equals(".heic",StringComparison.OrdinalIgnoreCase)||ext.Equals(".heif",StringComparison.OrdinalIgnoreCase)||ext.Equals(".hif",StringComparison.OrdinalIgnoreCase))return "HEIC";
            if(ext.Equals(".png",StringComparison.OrdinalIgnoreCase))return "PNG";
            if(ext.Equals(".webp",StringComparison.OrdinalIgnoreCase))return "WebP";
            if(ext.Equals(".bmp",StringComparison.OrdinalIgnoreCase))return "BMP";
            return ext.TrimStart('.').ToUpperInvariant();
        }

        public static bool IsTemporary(string path) {
            return JpegDirectionWriter.IsTemporary(path);
        }

        public static long Save(string path,int quarterTurns) {
            return SaveChecked(path,quarterTurns,null);
        }
        internal static long SaveChecked(string path,int quarterTurns,FileStamp expected) {
            return SaveRotationChecked(path,quarterTurns,expected).Length;
        }
        internal static FileStamp SaveRotationChecked(string path,int quarterTurns,FileStamp expected) {
            int turns=((quarterTurns%4)+4)%4;
            if(turns==0) {
                var current=FileStamp.ReadPhysical(path);
                if(current==null||expected!=null&&!FileStamp.Same(expected,current))throw new FileChangedException(path);
                return current;
            }
            string ext=Path.GetExtension(path)??"";
            if(ext.Equals(".jpg",StringComparison.OrdinalIgnoreCase)||ext.Equals(".jpeg",StringComparison.OrdinalIgnoreCase)||ext.Equals(".jfif",StringComparison.OrdinalIgnoreCase)||ext.Equals(".jpe",StringComparison.OrdinalIgnoreCase))
                return SaveAtomicVerified(path,expected,(source,output)=>JpegDirectionWriter.Rewrite(source,output,turns));
            if(ext.Equals(".heic",StringComparison.OrdinalIgnoreCase)||ext.Equals(".heif",StringComparison.OrdinalIgnoreCase)||ext.Equals(".hif",StringComparison.OrdinalIgnoreCase))
                return SaveAtomicVerified(path,expected,delegate(Stream source,Stream output) { HeicDirectionWriter.Rewrite(source,output,turns); });
            if(ext.Equals(".png",StringComparison.OrdinalIgnoreCase))
                return SaveAtomicVerified(path,expected,delegate(Stream source,Stream output) { PngDirectionWriter.Rewrite(source,output,turns); });
            if(ext.Equals(".webp",StringComparison.OrdinalIgnoreCase))
                return SaveAtomicVerified(path,expected,delegate(Stream source,Stream output) { WebpDirectionWriter.Rewrite(source,output,turns); });
            if(ext.Equals(".bmp",StringComparison.OrdinalIgnoreCase))
                return SaveAtomicVerified(path,expected,delegate(Stream source,Stream output) { BmpDirectionWriter.Rewrite(source,output,turns); });
            throw new NotSupportedException("此圖片格式不支援無損方向寫回："+ext);
        }

        internal static long SaveAtomic(string path,FileStamp expected,Action<Stream,Stream> rewrite) {
            return SaveAtomicVerified(path,expected,rewrite).Length;
        }
        static FileStamp SaveAtomicVerified(string path,FileStamp expected,Action<Stream,Stream> rewrite) {
            string full=Path.GetFullPath(path);
            string temporary=Path.Combine(Path.GetDirectoryName(full),TemporaryPrefix+Guid.NewGuid().ToString("N")+".tmp");
            bool created=false;
            try {
                if((File.GetAttributes(full)&FileAttributes.ReadOnly)!=0)throw new IOException("原檔為唯讀。");
                using(var source=new FileStream(full,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete,65536)) {
                    var original=FileStamp.FromHandle(source.SafeFileHandle);
                    if(original==null||expected!=null&&!FileStamp.Same(original,expected))throw new FileChangedException(full);
                    using(var output=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536)) {
                        created=true;
                        rewrite(source,output);
                        output.Flush(true);
                    }
                    return ReplaceWithRetry(temporary,full,original);
                }
            } finally {
                if(created)try {File.Delete(temporary);}catch(IOException){}catch(UnauthorizedAccessException){}
            }
        }

        internal static FileStamp ReplaceWithRetry(string sourceTemp,string destination,FileStamp original) {
            var draft=FileStamp.ReadPhysical(sourceTemp);
            if(draft==null)throw new FileChangedException(destination);
            for(int attempt=0;;attempt++) {
                if(!FileStamp.Same(original,FileStamp.ReadPhysical(destination)))throw new FileChangedException(destination);
                try {
                    return FileStamp.ReplaceVerified(sourceTemp,destination,original,draft);
                } catch(IOException) {
                    if(attempt>=2||!FileStamp.Same(draft,FileStamp.ReadPhysical(sourceTemp)))throw;
                    System.Threading.Thread.Sleep(80*(attempt+1));
                } catch(UnauthorizedAccessException) {
                    if(attempt>=2||!FileStamp.Same(draft,FileStamp.ReadPhysical(sourceTemp)))throw;
                    System.Threading.Thread.Sleep(80*(attempt+1));
                }
            }
        }
    }
}
