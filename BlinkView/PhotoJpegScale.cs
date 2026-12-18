using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BlinkView {
    // Fit scaling is opt-in. Cell and Original never share a resolution key.
    internal static class PhotoJpegScale {
        internal enum Mode { Off, Quarter, Any, Cell, Original }
        [ThreadStatic] internal static Mode Current;
        // turbojpeg.h, 3.2 API. Each request owns a decompressor. No codec
        // state or coefficient storage survives success, failure or cancellation.
        const int StopOnWarning=0,Subsampling=4,Width=5,Height=6,Precision=7,ColorSpace=8;
        const int Progressive=12,ScanLimit=13,Arithmetic=14,Lossless=15,MaxMemory=23,MaxPixels=24;
        const int Decompress=1,ApiVersion=3002000,Bgr=1,Bgra=8,YCbCr=1,S444=0,S422=1,S420=2;
        [StructLayout(LayoutKind.Sequential)]
        struct Factor {
            public int Numerator,Denominator;
            public Factor(int eighths) {
                Numerator=eighths;Denominator=8;
                while((Numerator&1)==0) {Numerator/=2;Denominator/=2;}
            }
            public override string ToString() {return Numerator+"/"+Denominator;}
        }
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
        static extern IntPtr LoadLibraryEx(string file,IntPtr reserved,uint flags);
        [DllImport("kernel32.dll",ExactSpelling=true)]
        static extern IntPtr GetProcAddress(IntPtr module,string name);
        [DllImport("kernel32.dll")]
        static extern bool FreeLibrary(IntPtr module);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr InitFn(int mode,int version);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int GetFn(IntPtr handle,int key);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int SetFn(IntPtr handle,int key,int value);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int HeaderFn(IntPtr handle,[In] byte[] data,UIntPtr length);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int ScaleFn(IntPtr handle,Factor scale);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int DecodeFn(IntPtr handle,[In] byte[] data,UIntPtr length,[Out] byte[] dst,int pitch,int format);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void DestroyFn(IntPtr handle);
        sealed class Api {
            public readonly InitFn Init;
            public readonly GetFn Get;
            public readonly SetFn Set;
            public readonly HeaderFn Header;
            public readonly ScaleFn Scale;
            public readonly DecodeFn Decode;
            public readonly DestroyFn Destroy;
            public static readonly Api Shared=Load();
            static T Bind<T>(IntPtr module,string name) where T:class {
                var p=GetProcAddress(module,name);
                if(p==IntPtr.Zero)throw new EntryPointNotFoundException(name);
                return (T)(object)Marshal.GetDelegateForFunctionPointer(p,typeof(T));
            }
            Api(IntPtr module) {
                Init=Bind<InitFn>(module,"tj3InitVersion");
                Get=Bind<GetFn>(module,"tj3Get");
                Set=Bind<SetFn>(module,"tj3Set");
                Header=Bind<HeaderFn>(module,"tj3DecompressHeader");
                Scale=Bind<ScaleFn>(module,"tj3SetScalingFactor");
                Decode=Bind<DecodeFn>(module,"tj3Decompress8");
                Destroy=Bind<DestroyFn>(module,"tj3Destroy");
            }
            static Api Load() {
                string file=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"native","libturbojpeg.dll");
                // Search only the shipped library's directory and System32.
                IntPtr module=LoadLibraryEx(file,IntPtr.Zero,0x100|0x800);
                if(module==IntPtr.Zero)return null;
                try {return new Api(module);}
                catch(EntryPointNotFoundException) { FreeLibrary(module);return null; }
            }
        }
        static bool SingleJpeg(byte[] bytes) {
            // A decoder can accept only the first stream in an MPO / gain-map
            // image. Leave these and JPEG XT boxes to the normal photo path.
            if(bytes.Length<4 || bytes[0]!=255 || bytes[1]!=216)return false;
            for(int at=2;at<bytes.Length-3;) {
                if(bytes[at++]!=255)return false;
                while(at<bytes.Length&&bytes[at]==255)at++;
                if(at>bytes.Length-3)return false;
                int marker=bytes[at++];
                if(marker==218)return true;
                int length=(bytes[at]<<8)|bytes[at+1];
                if(length<2||length>bytes.Length-at)return false;
                if(marker==226&&length>=6&&bytes[at+2]=='M'&&bytes[at+3]=='P'&&bytes[at+4]=='F'&&bytes[at+5]==0)return false;
                if(marker==235&&length>=4&&bytes[at+2]=='J'&&bytes[at+3]=='P')return false;
                at+=length;
            }
            return false;
        }
        internal static bool TryRead(string path,int edge,PhotoDisplay display,bool limited,out Picture pic) {
            byte[] bytes=null;long readMs=0;
            return TryRead(path,edge,display,limited,ref bytes,ref readMs,out pic);
        }
        internal static bool TryRead(string path,int edge,PhotoDisplay display,bool limited,ref byte[] bytes,ref long readMs,out Picture pic) {
            pic=null;
            var fit=PhotoFit.Current;
            bool original=Current==Mode.Original && edge==0;
            bool cell=Current==Mode.Cell && edge>0;
            if(!original && !cell && (edge<=0 || fit==null || edge!=fit.Edge || fit.Width<=0 || fit.Height<=0))return false;
            var api=Api.Shared;
            if(api==null)return false;
            if(bytes==null) {
                var io=Stopwatch.StartNew();
                bytes=FileBytes.Read(path);
                readMs=io.ElapsedMilliseconds;
            }
            ArchiveScope.Token.ThrowIfCancellationRequested();
            if(!SingleJpeg(bytes) || JpegOrientation.Read(bytes)!=1)return false;
            var timer=Stopwatch.StartNew();
            IntPtr handle=api.Init(Decompress,ApiVersion);
            if(handle==IntPtr.Zero)return false;
            try {
                var size=(UIntPtr)(uint)bytes.Length;
                // Limit input work on this native path. Rejected files
                // stay eligible for the existing WIC decoder.
                if(api.Set(handle,StopOnWarning,1)!=0 || api.Set(handle,ScanLimit,100)!=0 ||
                   api.Set(handle,MaxPixels,(int)TallImagePolicy.MaxFullPixels)!=0 ||
                   api.Header(handle,bytes,size)!=0 || api.Get(handle,Precision)!=8 ||
                   api.Get(handle,ColorSpace)!=YCbCr || api.Get(handle,Lossless)!=0 ||
                   api.Get(handle,Arithmetic)!=0)return false;
                int w=api.Get(handle,Width),h=api.Get(handle,Height),sub=api.Get(handle,Subsampling);
                if(w<1 || h<1 || (long)w*h>TallImagePolicy.MaxFullPixels ||
                   Math.Max(w,h)>=TallImagePolicy.LongImageAspectRatioThreshold*Math.Min(w,h) ||
                   (sub!=S444 && sub!=S422 && sub!=S420))return false;
                int dw,dh;
                if(original||cell) {
                    if(h<=TallImagePolicy.MaxSliceHeight || sub!=S444 || api.Get(handle,Progressive)!=1)return false;
                    TallImagePolicy.ComputeTargetSize(w,h,edge,out dw,out dh);
                } else fit.Target(w,h,out dw,out dh);
                int eighths=Math.Max((dw*8+w-1)/w,(dh*8+h-1)/h);
                if(eighths<1 || (original ? eighths!=8 : eighths>=8) || (cell && eighths!=1) ||
                   (limited && (eighths!=2 || sub!=S444 || api.Get(handle,Progressive)!=1)))return false;
                var factor=new Factor(eighths);
                int iw=(w*eighths+7)/8,ih=(h*eighths+7)/8;
                // Leave room for both copies of the intermediate BGR and
                // detached Pbgra32 pixels. Limit native scratch to real headroom.
                long total,available,commit;
                if(!MemoryInfo.ReadAvailable(out total,out available,out commit))return false;
                long room=ResourcePolicy.Headroom(total,available,commit)-6L*iw*ih-8L*dw*dh;
                // libjpeg's Windows long max_memory_to_use is a signed
                // 32-bit byte count, even on x64. tj3Set takes whole MiB.
                if(room<(1L<<20) || api.Set(handle,MaxMemory,(int)(Math.Min(Int32.MaxValue,room)>>20))!=0 ||
                   api.Scale(handle,factor)!=0)return false;
                ColorContext profile=null;
                using(var stream=new MemoryStream(bytes,false)) {
                    var frame=BitmapFrame.Create(stream,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None);
                    if(frame.PixelWidth!=w || frame.PixelHeight!=h || frame.Format==PixelFormats.Cmyk32)return false;
                    var metadata=frame.Metadata as BitmapMetadata;
                    if(metadata!=null) {
                        const string primary="/app1/ifd/{ushort=274}";
                        string key=metadata.ContainsQuery(primary)?primary:"/ifd/{ushort=274}";
                        if(metadata.ContainsQuery(key)&&Convert.ToInt32(metadata.GetQuery(key))!=1)return false;
                    }
                    if(PhotoDisplay.TaggedJpeg(bytes)) {
                        profile=PhotoDisplay.FrameProfile(frame);
                        if(profile==null)return false;
                    }
                }
                long probeMs=timer.ElapsedMilliseconds;
                timer.Restart();
                ArchiveScope.Token.ThrowIfCancellationRequested();
                int stride=checked(iw*(original?4:3));
                var data=HeicFastDecoder.RentPixels(checked(stride*ih));
                BitmapSource detached;BitmapSource[] slices;int sliceHeight;
                try {
                    if(api.Decode(handle,bytes,size,data,stride,original?Bgra:Bgr)!=0)return false;
                    ArchiveScope.Token.ThrowIfCancellationRequested();
                    if(original) {
                        // TJPF_BGRA writes an opaque alpha channel. No scale or color conversion here.
                        TallImagePolicy.CreateBitmapsFromPbgra32(data,w,h,out detached,out slices,out sliceHeight);
                    } else {
                        BitmapSource source=BitmapSource.Create(iw,ih,96,96,PixelFormats.Bgr24,null,data,stride);
                        if(iw!=dw || ih!=dh)source=new TransformedBitmap(source,new ScaleTransform((double)dw/iw,(double)dh/ih));
                        if(source.PixelWidth!=dw || source.PixelHeight!=dh)return false;
                        source=new FormatConvertedBitmap(source,PixelFormats.Pbgra32,null,0);
                        TallImagePolicy.CreateBitmapsFromSource(source,HeicFastDecoder.RentPixels,HeicFastDecoder.ReturnPixels,
                            out detached,out slices,out sliceHeight);
                    }
                } finally {HeicFastDecoder.ReturnPixels(data);}
                string engine="CPU / TurboJPEG "+factor;
                pic=new Picture {
                    Bitmap=detached,Slices=slices,SliceHeight=sliceHeight,SourceProfile=profile,Width=w,Height=h,
                    DecodedWidth=dw,DecodedHeight=dh,FitRaster=!original&&!cell,Engine=engine,
                    Detail=engine+" · "+w+"×"+h+" → "+iw+"×"+ih+" → "+dw+"×"+dh,
                    Metrics=new DecodeMetrics {ReadWaitMs=readMs,ProbeMs=probeMs,DecodeMs=timer.ElapsedMilliseconds,
                        Engine="TurboJPEG",Format="JPEG"}
                };
                return true;
            } catch(Exception ex) {
                if(ex is OperationCanceledException || ex is OutOfMemoryException)throw;
                return false;
            } finally {api.Destroy(handle);}
        }
    }
}
