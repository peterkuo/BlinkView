using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Threading;

namespace Samples {
    public static class bytes {
        public static BitmapSource RenderAdvanced(BitmapSource source,Int32Rect output,Int32Rect selection,
                int[] levels,double dx,double dy,CancellationToken token) {
            int stride=checked(output.Width*4);
            var pixels=new byte[checked(stride*output.Height)];
            source.CopyPixels(output,pixels,stride,0);
            for(int y=0;y<output.Height;y++) {
                token.ThrowIfCancellationRequested();
                if(y+output.Y<selection.Y||y+output.Y>=selection.Y+selection.Height)continue;
                int left=Math.Max(0,selection.X-output.X);
                int right=Math.Min(output.Width,selection.X+selection.Width-output.X);
                for(int x=left;x<right;x++) {
                    int i=y*stride+x*4;
                    byte red=(byte)Math.Min(255,pixels[i+2]+levels[0]);
                    pixels[i]=pixels[i+1]=pixels[i+2]=red;
                }
            }
            var result=BitmapSource.Create(output.Width,output.Height,source.DpiX,source.DpiY,PixelFormats.Bgra32,null,pixels,stride);
            result.Freeze();return result;
        }
        public static Dictionary<string,string> Read(string path,CancellationToken token) {
            token.ThrowIfCancellationRequested();
            return new Dictionary<string,string>{{"Encoded bytes",new FileInfo(path).Length.ToString(System.Globalization.CultureInfo.InvariantCulture)}};
        }
    }
}
