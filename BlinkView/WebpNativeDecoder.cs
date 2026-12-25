using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BlinkView {
    static class WebpNativeDecoder {
        const string Dll = "bv_webp.dll";
        const int ExpectedAbi = 1458;
        static readonly object loadGate = new object();
        static int loadState; // 0 = untried, 1 = ready, -1 = unavailable

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr LoadLibraryEx(string name, IntPtr file, uint flags);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        static extern int bv_webp_abi();

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        static extern int bv_webp_decode_static(byte[] data, UIntPtr len, int maxEdge,
            out int outW, out int outH, out IntPtr outBgra, out UIntPtr outLen);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        static extern void bv_webp_free(IntPtr ptr);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        static extern IntPtr bv_webp_anim_open(byte[] data, UIntPtr len,
            out int outW, out int outH, out int outFrames, out int outLoops);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        static extern int bv_webp_anim_next(IntPtr handle, out IntPtr outBgra, out int outDurationMs);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        static extern void bv_webp_anim_close(IntPtr handle);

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
                    if (bv_webp_abi() != ExpectedAbi) { loadState = -1; return false; }
                    loadState = 1;
                    return true;
                } catch {
                    loadState = -1;
                    return false;
                }
            }
        }

        static ColorContext TryReadIcc(byte[] data) {
            if (data == null || data.Length < 20) return null;
            int pos = 12;
            while (pos + 8 <= data.Length) {
                uint size = (uint)(data[pos + 4] | (data[pos + 5] << 8) | (data[pos + 6] << 16) | (data[pos + 7] << 24));
                int payload = pos + 8;
                if ((long)payload + size > data.Length) break;
                if (data[pos] == 'I' && data[pos + 1] == 'C' && data[pos + 2] == 'C' && data[pos + 3] == 'P' && size > 0 && size <= 16 * 1024 * 1024) {
                    try {
                        byte[] icc = new byte[size];
                        Buffer.BlockCopy(data, payload, icc, 0, (int)size);
                        using (var ms = new MemoryStream(icc, false)) {
                            string tmp = Path.GetTempFileName();
                            try {
                                File.WriteAllBytes(tmp, icc);
                                return new ColorContext(new Uri(tmp));
                            } finally {
                                try { File.Delete(tmp); } catch { }
                            }
                        }
                    } catch { return null; }
                }
                pos = payload + (int)size + ((size & 1) != 0 ? 1 : 0);
            }
            return null;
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

        internal static bool TryDecodeStaticBitmap(byte[] data, int maxEdge, out BitmapSource bitmap, out int orientation, out ColorContext icc) {
            bitmap = null;
            orientation = 1;
            icc = null;
            if (data == null || data.Length < 12 || !EnsureLoaded()) return false;
            orientation = WebpDirectionWriter.ReadExifOrientation(data);
            IntPtr bgraPtr = IntPtr.Zero;
            try {
                int w, h;
                UIntPtr outLen;
                int rc = bv_webp_decode_static(data, new UIntPtr((uint)data.Length), maxEdge > 0 ? maxEdge : 0,
                    out w, out h, out bgraPtr, out outLen);
                if (rc != 0 || w <= 0 || h <= 0 || bgraPtr == IntPtr.Zero) return false;
                int stride = checked(w * 4);
                int byteCount = checked(stride * h);
                if (outLen.ToUInt64() < (ulong)byteCount) return false;
                var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, bgraPtr, byteCount, stride);
                bmp.Freeze();
                bitmap = ApplyOrientation(bmp, orientation);
                icc = TryReadIcc(data);
                return true;
            } catch {
                return false;
            } finally {
                if (bgraPtr != IntPtr.Zero) bv_webp_free(bgraPtr);
            }
        }

        internal static bool TryDecodeAnimated(byte[] data, CancellationToken token, AnimatedDecodeOptions options, out AnimatedSequence sequence) {
            sequence = null;
            if (data == null || data.Length < 12 || !EnsureLoaded() || token.IsCancellationRequested) return false;
            if (options == null) options = AnimatedDecodeOptions.SingleView;
            long maxBytes = Math.Max(0L, options.MaxBytes);
            int maxFrames = Math.Max(0, options.MaxFrames);
            int maxDim = Math.Max(32, options.MaxDimension);
            if (maxBytes <= 0 || maxFrames <= 1) return false;

            int orientation = WebpDirectionWriter.ReadExifOrientation(data);
            IntPtr handle = IntPtr.Zero;
            try {
                int canvasW, canvasH, frameCount, loopCount;
                handle = bv_webp_anim_open(data, new UIntPtr((uint)data.Length),
                    out canvasW, out canvasH, out frameCount, out loopCount);
                if (handle == IntPtr.Zero || canvasW <= 0 || canvasH <= 0 || frameCount <= 1) return false;
                if ((long)canvasW * canvasH > 4096L * 4096L) return false;

                int stride = checked(canvasW * 4);
                int canvasBytes = checked(stride * canvasH);
                var frames = new List<AnimatedFrame>();
                long totalBytes = 0;
                bool truncated = false;

                while (!token.IsCancellationRequested) {
                    if (frames.Count >= maxFrames) { truncated = true; break; }
                    IntPtr bgraPtr;
                    int rawDur;
                    int st = bv_webp_anim_next(handle, out bgraPtr, out rawDur);
                    if (st == 0) break;
                    if (st < 0 || bgraPtr == IntPtr.Zero) return false;

                    BitmapSource snap = BitmapSource.Create(canvasW, canvasH, 96, 96, PixelFormats.Pbgra32, null, bgraPtr, canvasBytes, stride);
                    snap.Freeze();
                    snap = ApplyOrientation(snap, orientation);
                    if (snap.PixelWidth > maxDim || snap.PixelHeight > maxDim) {
                        double scale = Math.Min((double)maxDim / snap.PixelWidth, (double)maxDim / snap.PixelHeight);
                        var scaled = new TransformedBitmap(snap, new ScaleTransform(scale, scale));
                        scaled.Freeze();
                        snap = scaled;
                    }
                    long frameBytes = (long)snap.PixelWidth * snap.PixelHeight * 4L;
                    if (!options.Admit(totalBytes, frameBytes)) { truncated = true; break; }
                    int delay = rawDur <= 10 ? 100 : Math.Max(16, Math.Min(rawDur, 10000));
                    frames.Add(new AnimatedFrame { Bitmap = snap, DelayMs = delay });
                    totalBytes += frameBytes;
                }

                if (token.IsCancellationRequested || frames.Count <= 1) return false;
                sequence = new AnimatedSequence {
                    Width = frames[0].Bitmap.PixelWidth,
                    Height = frames[0].Bitmap.PixelHeight,
                    Frames = frames.ToArray(),
                    TruncatedByCap = truncated,
                    Format = "WEBP",
                    TotalBytes = totalBytes
                };
                return true;
            } catch {
                return false;
            } finally {
                if (handle != IntPtr.Zero) bv_webp_anim_close(handle);
            }
        }
    }
}
