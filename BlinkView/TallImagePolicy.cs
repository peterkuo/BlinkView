using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BlinkView {
    // One synchronous file/CBZ decode on a loader worker. The decoder learns
    // the actual source dimensions and EXIF orientation after opening the file.
    sealed class PhotoFit {
        [ThreadStatic] public static PhotoFit Current;
        [ThreadStatic] public static int OverviewRows;
        public readonly int Width,Height,Edge;
        public PhotoFit(int width,int height,int edge) {
            Width=width;Height=height;Edge=edge;
        }
        public bool Matches(PhotoFit other) {
            return other!=null && Width==other.Width && Height==other.Height && Edge==other.Edge;
        }
        public static void Size(int w,int h,int orientation,int edge,out int x,out int y) {
            var fit=Current;
            if(OverviewRows>0 && edge>0 && orientation==1 && h>(long)w*TallImagePolicy.TallAspectThreshold &&
               h>TallImagePolicy.MaxSliceHeight && w>0 && (long)w*h<=TallImagePolicy.MaxFullPixels) {
                // Keep a whole-page fallback at the cost of one viewport of
                // source rows. Smaller pages keep their existing full raster.
                TallImagePolicy.ComputeTargetSize(w,h,edge,out x,out y);
                if(x<w && h>OverviewRows) {
                    double ratio=Math.Sqrt((double)OverviewRows/h);
                    x=Math.Max(1,(int)Math.Ceiling(w*ratio));
                    y=Math.Max(1,(int)Math.Ceiling(h*ratio));
                    return;
                }
            }
            if(fit==null || edge<=0 || edge!=fit.Edge || w<=0 || h<=0 ||
               Math.Max(w,h)>=TallImagePolicy.LongImageAspectRatioThreshold*Math.Min(w,h)) {
                TallImagePolicy.ComputeTargetSize(w,h,edge,out x,out y);
                return;
            }
            bool swap=orientation>=5 && orientation<=8;
            fit.Target(swap?h:w,swap?w:h,out x,out y);
            if(swap) {int temp=x;x=y;y=temp;}
        }
        public void Target(int w,int h,out int x,out int y) {
            // Round outwards on both axes. A one-pixel shortfall should not
            // trigger a second decode when the window has not changed.
            if(w<=Width && h<=Height) {x=w;y=h;}
            else if((long)Width*h<=(long)Height*w) {
                x=Width;y=(int)(((long)Width*h+w-1)/w);
            } else {
                y=Height;x=(int)(((long)Height*w+h-1)/h);
            }
            if((long)x*y>TallImagePolicy.MaxFullPixels)
                TallImagePolicy.ComputeTargetSize(x,y,0,out x,out y);
        }
    }

    // Aspect-aware decode sizing and vertical tile slicing for ultra-tall webtoon strips & panoramas.
    // Keeps tall strips sharp on first load (no longest-edge crushing to ~60px wide) and keeps every
    // WPF BitmapSource <= MaxSliceHeight so Direct3D texture size limits (8192/16384px) are never hit.
    static class TallImagePolicy {
        public const long MaxFullPixels = 256000000L;
        public const int MaxSliceHeight = 4096;
        public const double TallAspectThreshold = 3.0;
        public const double LongImageAspectRatioThreshold = 2.5;
        public const bool DefaultAutoLongImageScroll = true;
        public const int MaxPoolBufferBytes = 64 * 1024 * 1024;

        public static bool IsLongScrollCandidate(double displayWidth, double displayHeight, double viewportWidth, double viewportHeight) {
            if (displayWidth <= 0.0 || displayHeight <= 0.0 || viewportWidth <= 0.0 || viewportHeight <= 0.0) return false;
            if ((displayHeight / displayWidth) < LongImageAspectRatioThreshold) return false;
            double fitWidthZoom = viewportWidth / displayWidth;
            return (displayHeight * fitWidthZoom) > (viewportHeight + 1.0);
        }

        public static void ComputeFitWidthTopAligned(double displayWidth, double displayHeight, double viewportWidth, double viewportHeight, out double zoom, out double panX, out double panY) {
            if (displayWidth <= 0.0 || displayHeight <= 0.0 || viewportWidth <= 0.0 || viewportHeight <= 0.0) {
                zoom = 1.0; panX = 0.0; panY = 0.0;
                return;
            }
            zoom = viewportWidth / displayWidth;
            panX = 0.0;
            double scaledH = displayHeight * zoom;
            panY = scaledH > viewportHeight ? (scaledH - viewportHeight) * 0.5 : 0.0;
        }

        public static void ComputeFitWidthPreservingProgress(double displayWidth, double displayHeight, double oldZoom, double oldPanY, double oldViewportHeight, double newViewportWidth, double newViewportHeight, out double zoom, out double panX, out double panY) {
            if (displayWidth <= 0.0 || displayHeight <= 0.0 || newViewportWidth <= 0.0 || newViewportHeight <= 0.0) {
                zoom = 1.0; panX = 0.0; panY = 0.0;
                return;
            }
            double progress = 0.0;
            if (oldZoom > 0.0 && oldViewportHeight > 0.0) {
                double oldScaledH = displayHeight * oldZoom;
                double oldMaxPan = (oldScaledH - oldViewportHeight) * 0.5;
                if (oldMaxPan > 0.5) {
                    progress = (oldMaxPan - oldPanY) / (2.0 * oldMaxPan);
                    if (progress < 0.0) progress = 0.0;
                    else if (progress > 1.0) progress = 1.0;
                }
            }
            zoom = newViewportWidth / displayWidth;
            panX = 0.0;
            double newScaledH = displayHeight * zoom;
            double newMaxPan = (newScaledH - newViewportHeight) * 0.5;
            panY = newMaxPan > 0.0 ? newMaxPan * (1.0 - 2.0 * progress) : 0.0;
        }

        public static bool IsExtremeAspect(int width, int height) {
            if (width <= 0 || height <= 0) return false;
            int longSide = Math.Max(width, height);
            int shortSide = Math.Min(width, height);
            return (double)longSide / shortSide > TallAspectThreshold;
        }

        public static void ComputeTargetSize(int width, int height, int edge, out int dstW, out int dstH) {
            if (width <= 0 || height <= 0) {
                dstW = Math.Max(1, width);
                dstH = Math.Max(1, height);
                return;
            }
            long pixels = (long)width * height;
            if (edge <= 0) {
                if (pixels <= MaxFullPixels) {
                    dstW = width;
                    dstH = height;
                    return;
                }
                double fullScale = Math.Sqrt((double)MaxFullPixels / pixels);
                dstW = Math.Max(1, (int)Math.Floor(width * fullScale));
                dstH = Math.Max(1, (int)Math.Floor(height * fullScale));
                return;
            }

            int longSide = Math.Max(width, height);
            int shortSide = Math.Min(width, height);
            if (longSide <= edge && pixels <= MaxFullPixels) {
                dstW = width;
                dstH = height;
                return;
            }

            double scale;
            if (IsExtremeAspect(width, height)) {
                // Preserve readable short-side width (e.g., 800..1600px webtoons) while bounding total pixels.
                scale = Math.Min(1.0, (double)edge / shortSide);
                long previewBudget = edge >= 1024
                    ? Math.Max((long)edge * edge * 4L, 48000000L)
                    : Math.Max((long)edge * edge * 2L, 1000000L);
                if (previewBudget > MaxFullPixels) previewBudget = MaxFullPixels;
                if (pixels > previewBudget) {
                    double budgetScale = Math.Sqrt((double)previewBudget / pixels);
                    if (budgetScale < scale) scale = budgetScale;
                }
                if (scale >= 0.999) {
                    dstW = width;
                    dstH = height;
                    return;
                }
            } else {
                scale = Math.Min(1.0, (double)edge / longSide);
            }

            dstW = Math.Max(1, Math.Min(width, (int)Math.Round(width * scale)));
            dstH = Math.Max(1, Math.Min(height, (int)Math.Round(height * scale)));
            long outPixels = (long)dstW * dstH;
            if (outPixels > MaxFullPixels) {
                double clamp = Math.Sqrt((double)MaxFullPixels / outPixels);
                dstW = Math.Max(1, (int)Math.Floor(dstW * clamp));
                dstH = Math.Max(1, (int)Math.Floor(dstH * clamp));
            }
        }

        public static void CreateBitmapsFromPbgra32(byte[] pixels, int width, int height, out BitmapSource bitmap, out BitmapSource[] slices, out int sliceHeight) {
            int stride = checked(width * 4);
            if (height <= MaxSliceHeight) {
                bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, pixels, stride);
                bitmap.Freeze();
                slices = null;
                sliceHeight = 0;
                return;
            }
            sliceHeight = MaxSliceHeight;
            int count = (height + sliceHeight - 1) / sliceHeight;
            slices = new BitmapSource[count];
            GCHandle handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
            try {
                long baseAddr = handle.AddrOfPinnedObject().ToInt64();
                for (int i = 0; i < count; i++) {
                    int y = i * sliceHeight;
                    int hChunk = Math.Min(sliceHeight, height - y);
                    IntPtr ptr = new IntPtr(baseAddr + (long)y * stride);
                    int chunkBytes = checked(hChunk * stride);
                    var s = BitmapSource.Create(width, hChunk, 96, 96, PixelFormats.Pbgra32, null, ptr, chunkBytes, stride);
                    s.Freeze();
                    slices[i] = s;
                }
            } finally {
                handle.Free();
            }
            bitmap = slices[0];
        }

        public static void CreateBitmapsFromSource(BitmapSource source, Func<int, byte[]> rent, Action<byte[]> ret, out BitmapSource bitmap, out BitmapSource[] slices, out int sliceHeight) {
            int width = source.PixelWidth;
            int height = source.PixelHeight;
            int stride = checked(width * 4);
            if (height <= MaxSliceHeight) {
                int pixelBytes = checked(stride * height);
                byte[] pixels = rent(pixelBytes);
                try {
                    source.CopyPixels(pixels, stride, 0);
                    bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, pixels, stride);
                } finally {
                    ret(pixels);
                }
                bitmap.Freeze();
                slices = null;
                sliceHeight = 0;
                return;
            }
            sliceHeight = MaxSliceHeight;
            int count = (height + sliceHeight - 1) / sliceHeight;
            slices = new BitmapSource[count];
            int maxChunkBytes = checked(stride * sliceHeight);
            byte[] sliceBuf = rent(maxChunkBytes);
            try {
                for (int i = 0; i < count; i++) {
                    int y = i * sliceHeight;
                    int hChunk = Math.Min(sliceHeight, height - y);
                    source.CopyPixels(new Int32Rect(0, y, width, hChunk), sliceBuf, stride, 0);
                    var s = BitmapSource.Create(width, hChunk, 96, 96, PixelFormats.Pbgra32, null, sliceBuf, stride);
                    s.Freeze();
                    slices[i] = s;
                }
            } finally {
                ret(sliceBuf);
            }
            bitmap = slices[0];
        }

        public static bool ComputeVisibleSliceRange(int sliceCount, int sliceHeight, int decodedHeight, double logicalTop, double logicalHeight, double visTop, double visBottom, out int firstSlice, out int lastSlice) {
            firstSlice = 0;
            lastSlice = -1;
            if (sliceCount <= 0 || sliceHeight <= 0 || decodedHeight <= 0 || logicalHeight <= 0.0) return false;
            double logicalBottom = logicalTop + logicalHeight;
            if (logicalBottom < visTop - 1.0 || logicalTop > visBottom + 1.0) return false;
            double pxPerLogical = decodedHeight / logicalHeight;
            int yStart = (int)Math.Floor((visTop - 1.0 - logicalTop) * pxPerLogical);
            int yEnd = (int)Math.Ceiling((visBottom + 1.0 - logicalTop) * pxPerLogical);
            if (yStart < 0) yStart = 0;
            if (yEnd > decodedHeight - 1) yEnd = decodedHeight - 1;
            if (yStart > yEnd) return false;
            firstSlice = Math.Max(0, Math.Min(sliceCount - 1, yStart / sliceHeight));
            lastSlice = Math.Max(firstSlice, Math.Min(sliceCount - 1, yEnd / sliceHeight));
            return true;
        }
    }

    sealed class LongImageScrollEdgeBuffer {
        public const long DefaultWindowMs = 1500;
        int armedDirection;
        long armedAtMs;

        public int ArmedDirection { get { return armedDirection; } }

        public void Reset() {
            armedDirection = 0;
            armedAtMs = 0;
        }

        // direction: +1 = scroll down (toward bottom / next), -1 = scroll up (toward top / prev).
        // allowConfirm: false for keyboard auto-repeat so holding Down/Up stops at the edge instead of immediately skipping.
        // Returns: 0 = scrolled normally (or stayed stopped at edge on repeat), 1 = hit edge and armed (show notice), 2 = confirmed second scroll (advance).
        public int Step(double currentPanY, double minPanY, double maxPanY, double stepPx, int direction, long nowMs, out double nextPanY, bool allowConfirm = true) {
            const double eps = 0.5;
            double step = Math.Abs(stepPx);
            if (direction > 0) {
                if (currentPanY > minPanY + eps) {
                    nextPanY = Math.Max(minPanY, currentPanY - step);
                    Reset();
                    return 0;
                }
                nextPanY = minPanY;
                if (armedDirection == 1 && nowMs >= armedAtMs && (nowMs - armedAtMs) <= DefaultWindowMs) {
                    if (!allowConfirm) {
                        armedAtMs = nowMs;
                        return 0;
                    }
                    Reset();
                    return 2;
                }
                armedDirection = 1;
                armedAtMs = nowMs;
                return 1;
            }
            if (direction < 0) {
                if (currentPanY < maxPanY - eps) {
                    nextPanY = Math.Min(maxPanY, currentPanY + step);
                    Reset();
                    return 0;
                }
                nextPanY = maxPanY;
                if (armedDirection == -1 && nowMs >= armedAtMs && (nowMs - armedAtMs) <= DefaultWindowMs) {
                    if (!allowConfirm) {
                        armedAtMs = nowMs;
                        return 0;
                    }
                    Reset();
                    return 2;
                }
                armedDirection = -1;
                armedAtMs = nowMs;
                return 1;
            }
            nextPanY = currentPanY;
            return 0;
        }
    }
}
