using System;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BlinkView {
    // Confine the expensive HEIF pixel decoder to one synchronous copy. Metadata,
    // profile selection and embedded previews stay with CpuDecoder. The returned
    // frozen bitmaps own their pixels; no COM interface escapes this call.
    static class HeicWic {
        // Unused declarations preserve the Windows SDK vtable order.
        [ComImport, Guid("ec5ec8a9-c395-4314-9c77-54d7a935ff70"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface Factory {
            void FromFile();
            void FromStream(Stream stream,IntPtr vendor,uint cache,out Decoder decoder);
            void Handle(); void Component(); void Dec(); void Enc(); void Palette(); void Format();
            void CreateScaler(out Scaler scaler);
            void Clipper();
            void Rotator();
            void CreateStream(out Stream stream);
        }
        [ComImport, Guid("135ff860-22b7-4ddf-b0f6-218f4f299a43"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface Stream {
            void Read(); void Write(); void Seek(); void SetSize(); void CopyTo(); void Commit();
            void Revert(); void LockRegion(); void UnlockRegion(); void Stat(); void Clone();
            void FromStream(); void FromFile();
            void FromMemory(IntPtr bytes,uint length);
        }
        [ComImport, Guid("9edde9e7-8dee-47ea-99df-e6faf2ed44bf"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface Decoder {
            void Query(); void Init(); void Format(); void Info(); void Palette(); void Metadata();
            void Preview(); void Context(); void Thumbnail(); void Count();
            void Frame(uint index,out Source frame);
        }
        [StructLayout(LayoutKind.Sequential)]
        struct Rect { public int X,Y,Width,Height; }
        [ComImport, Guid("00000120-a8f2-4877-ba0a-fd2b6645fb94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface Source {
            void Size(out int w,out int h);
            void Format(); void Resolution(); void Palette();
            void CopyPixels(ref Rect rect,int stride,int size,IntPtr pixels);
        }
        [ComImport, Guid("00000302-a8f2-4877-ba0a-fd2b6645fb94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface Scaler {
            void Size(); void Format(); void Resolution(); void Palette(); void Copy();
            void Initialize(Source source,int width,int height,int interpolation);
        }
        [DllImport("WindowsCodecs.dll",PreserveSig=false)]
        static extern void WICConvertBitmapSource(ref Guid format,Source input,out Source output);

        static readonly Guid Clsid=new Guid("cacaf262-9370-4615-a13b-9f5539da4c0a");
        // A rotating WIC graph can issue many non-sequential HEIF reads, with
        // inconsistent color on some alpha sources. Read in order, rotate BGRA.
        static unsafe void CopyOriented(Source source,int width,int height,int orientation,
            out BitmapSource image,out BitmapSource[] slices,out int sliceHeight) {
            int stride=checked(width*4), size=checked(stride*height);
            byte[] buffer=HeicFastDecoder.RentPixels(size),turned=null;
            int tw,th;
            try {
                var rect=new Rect { Width=width,Height=height };
                fixed(byte* p=buffer)source.CopyPixels(ref rect,stride,size,(IntPtr)p);
                turned=FastImageDecoder.ApplyOrientationUnsafe(buffer,width,height,orientation,out tw,out th);
            } finally { HeicFastDecoder.ReturnPixels(buffer); }
            try {
                TallImagePolicy.CreateBitmapsFromPbgra32(turned,tw,th,out image,out slices,out sliceHeight);
            } finally { HeicFastDecoder.ReturnPixels(turned); }
        }

        static unsafe void Copy(Source source,int width,int height,out BitmapSource image,out BitmapSource[] slices,out int sliceHeight) {
            int stride=checked(width*4);
            int rows=Math.Min(height,TallImagePolicy.MaxSliceHeight);
            int count=1+(height-1)/rows;
            var parts=new BitmapSource[count];
            var buffer=HeicFastDecoder.RentPixels(checked(stride*rows));
            try {
                for(int i=0;i<count;i++) {
                    int top=i*rows;
                    var rect=new Rect { Width=width,Y=top,Height=Math.Min(rows,height-top) };
                    fixed(byte* p=buffer) {
                        source.CopyPixels(ref rect,stride,checked(stride*rect.Height),(IntPtr)p);
                    }
                    parts[i]=BitmapSource.Create(width,rect.Height,96,96,PixelFormats.Pbgra32,null,buffer,stride);
                    parts[i].Freeze();
                }
            } finally { HeicFastDecoder.ReturnPixels(buffer); }
            image=parts[0];
            slices=count>1?parts:null;
            sliceHeight=count>1?rows:0;
        }

        static void Release(object item) {
            if(item!=null)Marshal.ReleaseComObject(item);
        }
        internal static unsafe bool TryRead(byte[] input,int w,int h,int dw,int dh,int orientation,
            out BitmapSource image,out BitmapSource[] slices,out int sliceHeight) {
            image=null; slices=null; sliceHeight=0;
            if(input.Length<12||input[4]!='f'||input[5]!='t'||input[6]!='y'||input[7]!='p'||
               orientation<1||orientation>8||dw<=0||dh<=0)return false;
            Factory factory=null;
            Stream stream=null;
            Decoder decoder=null;
            Source frame=null,converted=null;
            Scaler scaler=null;
            // IWICStream borrows the encoded bytes. Pin through the last Release.
            fixed(byte* bytes=input) {
                try {
                    factory=(Factory)Activator.CreateInstance(Type.GetTypeFromCLSID(Clsid));
                    factory.CreateStream(out stream);
                    stream.FromMemory((IntPtr)bytes,(uint)input.Length);
                    factory.FromStream(stream,IntPtr.Zero,0,out decoder);
                    decoder.Frame(0,out frame);
                    int width,height;
                    frame.Size(out width,out height);
                    if(width!=w||height!=h)return false;
                    Source src=frame;
                    if(dw!=w||dh!=h) {
                        factory.CreateScaler(out scaler);
                        scaler.Initialize(src,dw,dh,3); // WICBitmapInterpolationModeFant
                        src=(Source)scaler;
                    }
                    var format=new Guid("6fddc324-4e03-4bfe-b185-3d77768dc910"); // 32bppPBGRA
                    WICConvertBitmapSource(ref format,src,out converted);
                    converted.Size(out width,out height);
                    if(width!=dw||height!=dh)return false;
                    if(orientation!=1)CopyOriented(converted,width,height,orientation,out image,out slices,out sliceHeight);
                    else Copy(converted,width,height,out image,out slices,out sliceHeight);
                    return true;
                } catch(COMException) { return false; }
                  catch(InvalidCastException) { return false; }
                  catch(EntryPointNotFoundException) { return false; }
                  catch(NotSupportedException) { return false; }
                finally {
                    Release(converted); Release(scaler);
                    Release(frame); Release(decoder); Release(stream); Release(factory);
                }
            }
        }
    }
}
