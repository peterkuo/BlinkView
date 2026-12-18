using System;
using System.IO;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BlinkView {
    internal static class MobiCover {
        // Only compare the extra EXTH cover with the first reading-order
        // image. Never deduplicate two pages that the author actually listed.
        internal static bool Same(Stream file,long a,long an,long b,long bn,CancellationToken token) {
            token.ThrowIfCancellationRequested();
            // Only spend up to 16 MiB per resource in this optional probe.
            // A larger candidate keeps its own page and still opens normally.
            if(an<=0||bn<=0||an>16*1024*1024||bn>16*1024*1024)return false;
            long saved=file.Position;
            try {
                using(var x=new BookRangeStream(file,a,an))
                using(var y=new BookRangeStream(file,b,bn)) {
                    if(an==bn&&EqualBytes(x,y,token))return true;
                    int w,h,ww,hh;
                    if(!Header(x,out w,out h)||!Header(y,out ww,out hh)||w!=ww||h!=hh)return false;
                    token.ThrowIfCancellationRequested();
                    var left=Thumbnail(x,w,h);
                    token.ThrowIfCancellationRequested();
                    var right=Thumbnail(y,w,h);
                    token.ThrowIfCancellationRequested();
                    return Compare(left,right);
                }
            } catch(OperationCanceledException) {throw;}
            catch(Exception ex) {
                if(!(ex is IOException || ex is InvalidDataException || ex is FormatException ||
                    ex is OverflowException || ex is ArgumentException || ex is InvalidOperationException || ex is NotSupportedException ||
                    ex is System.Runtime.InteropServices.COMException))throw;
                return false;
            } finally {file.Position=saved;}
        }

        // Require both explicit producer padding metadata and a white image.
        internal static bool IsWhite(Stream file,long offset,long size,CancellationToken token) {
            if(offset<0||size<10||size>16*1024*1024)return false;
            try {
                using(var s=new BookRangeStream(file,offset,size)) {
                    int w,h;
                    if(!Header(s,out w,out h,true))return false;
                    s.Position=0;
                    var frame=BitmapFrame.Create(s,BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.OnLoad);
                    if(frame.PixelWidth!=w||frame.PixelHeight!=h)return false;
                    var rgb=new FormatConvertedBitmap(frame,PixelFormats.Bgr24,null,0);
                    var row=new byte[w*3];
                    for(int y=0;y<h;y++) {
                        token.ThrowIfCancellationRequested();
                        rgb.CopyPixels(new System.Windows.Int32Rect(0,y,w,1),row,row.Length,0);
                        foreach(byte b in row)if(b!=255)return false;
                    }
                    return true;
                }
            } catch(Exception ex) {
                if(!(ex is IOException||ex is InvalidDataException||ex is FormatException||
                   ex is OverflowException||ex is ArgumentException||ex is InvalidOperationException||
                   ex is NotSupportedException||ex is System.Runtime.InteropServices.COMException))throw;
                return false;
            }
        }
        static bool EqualBytes(Stream a,Stream b,CancellationToken token) {
            var x=new byte[16384];
            var y=new byte[x.Length];
            while(a.Position<a.Length) {
                token.ThrowIfCancellationRequested();
                int n=a.Read(x,0,x.Length);
                if(n==0||b.Read(y,0,n)!=n)return false;
                for(int i=0;i<n;i++)if(x[i]!=y[i])return false;
            }
            return true;
        }

        // Accept plain 8-bit baseline JPEG only. APP1 or later can change
        // orientation, ICC interpretation, etc. Preserve uncertain covers.
        static bool Header(Stream s,out int w,out int h,bool padding=false) {
            w=h=0;
            s.Position=0;
            if(s.ReadByte()!=255||s.ReadByte()!=216)return false;
            while(s.Position<4096 && s.Position+10<s.Length && s.ReadByte()==255) {
                int marker=s.ReadByte(),n=s.ReadByte()*256+s.ReadByte();
                if(n<2||n-2>s.Length-s.Position)return false;
                if(marker==192&&n>=11&&s.ReadByte()==8) {
                    h=s.ReadByte()*256+s.ReadByte();
                    w=s.ReadByte()*256+s.ReadByte();
                    return w>0&&h>0&&w<=4096&&h<=4096;
                }
                if(marker!=224&&marker!=219&&marker!=196&&!(padding&&(marker==236||marker==238)))return false;
                s.Position+=n-2;
            }
            return false;
        }

        static byte[] Thumbnail(Stream s,int w,int h) {
            s.Position=0;
            var image=new BitmapImage();
            image.BeginInit();
            image.CreateOptions=BitmapCreateOptions.IgnoreColorProfile;
            image.CacheOption=BitmapCacheOption.OnLoad;
            image.DecodePixelWidth=(w+7)/8;
            image.DecodePixelHeight=(h+7)/8;
            image.StreamSource=s;
            image.EndInit();
            var rgb=new FormatConvertedBitmap(image,PixelFormats.Bgr24,null,0);
            byte[] pixels=new byte[3*rgb.PixelWidth*rgb.PixelHeight];
            rgb.CopyPixels(pixels,rgb.PixelWidth*3,0);
            return pixels;
        }

        static bool Compare(byte[] left,byte[] right) {
            if(left.Length!=right.Length||left.Length==0)return false;
            int total=0,peak=0,low=0,high=0;
            for(int i=0;i<left.Length;i+=3) {
                int lum=left[i]+left[i+1]+left[i+2];
                if(lum<3*96)low++;
                if(lum>3*160)high++;
                for(int j=i;j<i+3;j++) {
                    int delta=Math.Abs(left[j]-right[j]);
                    peak=Math.Max(peak,delta);
                    total+=delta;
                }
            }
            // Avoid matching near-blank pages or a localized change (e.g.
            // one small inscription). Allow widespread JPEG re-encoding noise.
            double mean=(double)total/left.Length;
            return Math.Min(low,high)*300>=left.Length && mean<=2.5 && peak<=Math.Min(48,8+20*mean);
        }
    }
}
