using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BlinkView {
    static class AvifNativeDecoder {
        const string Dll = "bv_avif.dll";
        const int ExpectedAbi = 1460;
        static readonly object loadGate = new object();
        static int loadState; // 0 = untried, 1 = ready, -1 = unavailable

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr LoadLibraryEx(string name, IntPtr file, uint flags);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        static extern int bv_avif_abi();

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        static extern int bv_avif_decode(byte[] data, UIntPtr len, int threads,
            out int outW, out int outH, out IntPtr outBgra, out UIntPtr outLen,
            out IntPtr outIcc, out UIntPtr outIccLen, out int outOrient);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        static extern void bv_avif_free(IntPtr ptr);

        internal static bool EnsureLoaded() {
            int s = loadState;
            if (s != 0) return s > 0;
            lock (loadGate) {
                if (loadState != 0) return loadState > 0;
                try {
                    if (IntPtr.Size != 8) { loadState = -1; return false; }
                    string dllPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "native", Dll);
                    if (!File.Exists(dllPath)) { loadState = -1; return false; }
                    if (LoadLibraryEx(dllPath, IntPtr.Zero, 0x900) == IntPtr.Zero) { loadState = -1; return false; }
                    if (bv_avif_abi() != ExpectedAbi) { loadState = -1; return false; }
                    loadState = 1;
                    return true;
                } catch {
                    loadState = -1;
                    return false;
                }
            }
        }

        static BitmapSource ApplyOrientation(BitmapSource bmp, int orientation) {
            if (bmp == null || orientation <= 1 || orientation > 8) return bmp;
            Transform t = null;
            switch (orientation) {
                case 2: t = new ScaleTransform(-1, 1); break;
                case 3: t = new RotateTransform(180); break;
                case 4: t = new ScaleTransform(1, -1); break;
                case 5: { var g = new TransformGroup(); g.Children.Add(new RotateTransform(90)); g.Children.Add(new ScaleTransform(-1, 1)); t = g; break; }
                case 6: t = new RotateTransform(90); break;
                case 7: { var g = new TransformGroup(); g.Children.Add(new RotateTransform(270)); g.Children.Add(new ScaleTransform(-1, 1)); t = g; break; }
                case 8: t = new RotateTransform(270); break;
            }
            if (t == null) return bmp;
            var tb = new TransformedBitmap(bmp, t);
            tb.Freeze();
            return tb;
        }

        static ColorContext TryLoadIcc(IntPtr iccPtr, UIntPtr iccLen) {
            if (iccPtr == IntPtr.Zero) return null;
            ulong n = iccLen.ToUInt64();
            if (n == 0 || n > 16UL * 1024 * 1024) return null;
            string tmp = null;
            try {
                byte[] icc = new byte[(int)n];
                Marshal.Copy(iccPtr, icc, 0, (int)n);
                tmp = Path.GetTempFileName();
                File.WriteAllBytes(tmp, icc);
                return new ColorContext(new Uri(tmp));
            } catch {
                return null;
            } finally {
                if (tmp != null) try { File.Delete(tmp); } catch { }
            }
        }

        internal static bool TryDecodeBitmap(byte[] data, int maxEdge, out BitmapSource bitmap, out int orientation, out ColorContext icc) {
            int width,height;
            return TryDecodePreview(data,maxEdge,out bitmap,out orientation,out icc,out width,out height);
        }

        internal static bool TryDecodePreview(byte[] data,int maxEdge,out BitmapSource bitmap,out int orientation,
            out ColorContext icc,out int width,out int height) {
            width=height=0;
            bitmap = null;
            orientation = 1;
            icc = null;
            if (data == null || data.Length < 12 || !EnsureLoaded()) return false;
            IntPtr bgraPtr = IntPtr.Zero, iccPtr = IntPtr.Zero;
            try {
                int w, h, orient;
                UIntPtr outLen, iccLen;
                int threads = Math.Max(1, Math.Min(8, Environment.ProcessorCount));
                int rc = bv_avif_decode(data, new UIntPtr((uint)data.Length), threads,
                    out w, out h, out bgraPtr, out outLen, out iccPtr, out iccLen, out orient);
                if (rc != 0 || w <= 0 || h <= 0 || bgraPtr == IntPtr.Zero) return false;
                int stride = checked(w * 4);
                int byteCount = checked(stride * h);
                if (outLen.ToUInt64() < (ulong)byteCount) return false;
                var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, bgraPtr, byteCount, stride);
                bmp.Freeze();
                orientation = orient;
                bmp = ApplyOrientation(bmp, orient);
                // The native decoder has already applied the clean aperture. Record the oriented size before fitting.
                width=bmp.PixelWidth;
                height=bmp.PixelHeight;
                if (maxEdge > 0 && (bmp.PixelWidth > maxEdge || bmp.PixelHeight > maxEdge)) {
                    double scale = Math.Min((double)maxEdge / bmp.PixelWidth, (double)maxEdge / bmp.PixelHeight);
                    var scaled = new TransformedBitmap(bmp, new ScaleTransform(scale, scale));
                    scaled.Freeze();
                    bmp = scaled;
                }
                bitmap = bmp;
                icc = TryLoadIcc(iccPtr, iccLen);
                return true;
            } catch {
                return false;
            } finally {
                if (bgraPtr != IntPtr.Zero) bv_avif_free(bgraPtr);
                if (iccPtr != IntPtr.Zero) bv_avif_free(iccPtr);
            }
        }
    }
}
