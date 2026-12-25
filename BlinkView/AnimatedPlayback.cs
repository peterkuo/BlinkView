using System;
using System.IO;
using System.Collections.Generic;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BlinkView {
    sealed class AnimatedFrame {
        public BitmapSource Bitmap;
        public int DelayMs;
    }

    sealed class AnimatedSequence {
        public int Width;
        public int Height;
        public AnimatedFrame[] Frames;
        public bool TruncatedByCap;
        public string Format;
        public long TotalBytes;
        public Action ReleaseBudget;
        public void Release() {
            var release=Interlocked.Exchange(ref ReleaseBudget,null);
            if(release!=null)release();
        }
    }

    sealed class AnimatedDecodeOptions {
        public Func<long,bool> ChargeFrame;
        public long MinimumRetryBytes;
        public bool Admit(long total,long frameBytes) {
            if(frameBytes<=MaxBytes-total && (ChargeFrame==null||ChargeFrame(frameBytes)))return true;
            MinimumRetryBytes=2*frameBytes;
            return false;
        }
        public long MaxBytes = AnimatedDecoder.MaxAnimationBytes;
        public int MaxFrames = AnimatedDecoder.MaxAnimationFrames;
        public int MaxDimension = AnimatedDecoder.MaxCanvasDimension;

        public static readonly AnimatedDecodeOptions SingleView = new AnimatedDecodeOptions();

        public static AnimatedDecodeOptions ForGridCell(int gridCells, int pendingCells, long remainingBudgetBytes) {
            int maxDim;
            if (gridCells <= 2) {
                maxDim = 768;
            } else if (gridCells <= 4) {
                maxDim = 512;
            } else if (gridCells <= 9) {
                maxDim = 384;
            } else if (gridCells <= 16) {
                maxDim = 288;
            } else {
                maxDim = 224;
            }
            return new AnimatedDecodeOptions {
                MaxBytes = Math.Max(0L,remainingBudgetBytes)/Math.Max(1,pendingCells),
                MaxFrames = Int32.MaxValue,
                MaxDimension = maxDim
            };
        }
    }

    sealed class AnimationPlaybackState {
        public int FrameCount { get; private set; }
        public int FrameIndex { get; private set; }
        public bool Paused { get; private set; }
        public bool Scrubbing { get; private set; }

        public bool IsActive { get { return FrameCount > 1; } }

        public void Reset(int frameCount) {
            FrameCount = Math.Max(0, frameCount);
            FrameIndex = 0;
            Paused = false;
            Scrubbing = false;
        }

        public void Clear() {
            Reset(0);
        }

        public bool Advance() {
            if (!IsActive || Paused || Scrubbing) return false;
            FrameIndex = (FrameIndex + 1) % FrameCount;
            return true;
        }

        public bool TogglePause() {
            if (!IsActive) return false;
            Paused = !Paused;
            return true;
        }

        public bool Step(int delta) {
            if (!IsActive) return false;
            Paused = true;
            FrameIndex = ((FrameIndex + delta) % FrameCount + FrameCount) % FrameCount;
            return true;
        }

        public void BeginScrub() {
            if (!IsActive) return;
            Scrubbing = true;
        }

        public bool ScrubTo(int targetFrame) {
            if (!IsActive) return false;
            int clamped = Math.Max(0, Math.Min(FrameCount - 1, targetFrame));
            bool changed = clamped != FrameIndex;
            FrameIndex = clamped;
            return changed;
        }

        public bool EndScrub() {
            if (!Scrubbing) return false;
            Scrubbing = false;
            return IsActive && !Paused;
        }
    }

    sealed class GridAnimationEntry {
        public string Path;
        public AnimatedSequence Sequence;
        public int FrameIndex;
        public long NextDueMs;
    }

    sealed class GridAnimationScheduler {
        readonly Dictionary<string, GridAnimationEntry> entries = new Dictionary<string, GridAnimationEntry>(StringComparer.OrdinalIgnoreCase);
        long totalBytes;

        public int Count { get { return entries.Count; } }
        public long TotalBytes { get { return totalBytes; } }

        public bool Contains(string path) {
            return !String.IsNullOrEmpty(path) && entries.ContainsKey(path);
        }

        public GridAnimationEntry Get(string path) {
            GridAnimationEntry entry;
            return !String.IsNullOrEmpty(path) && entries.TryGetValue(path, out entry) ? entry : null;
        }

        public long RemainingBudget(long totalBudgetBytes) {
            return Math.Max(0L, totalBudgetBytes - totalBytes);
        }

        public bool TryAdd(string path, AnimatedSequence seq, long nowMs, long totalBudgetBytes) {
            if (String.IsNullOrEmpty(path) || seq == null || seq.Frames == null || seq.Frames.Length <= 1) return false;
            GridAnimationEntry existing;
            entries.TryGetValue(path,out existing);
            long replaced=existing!=null?existing.Sequence.TotalBytes:0;
            if (totalBytes-replaced+seq.TotalBytes > totalBudgetBytes) return false;
            if(existing!=null && existing.Sequence!=seq)existing.Sequence.Release();
            totalBytes-=replaced;
            int delay = Math.Max(20, seq.Frames[0].DelayMs);
            entries[path] = new GridAnimationEntry {
                Path = path,
                Sequence = seq,
                FrameIndex = 0,
                NextDueMs = nowMs + delay
            };
            totalBytes += seq.TotalBytes;
            return true;
        }

        public List<string> PruneExcept(HashSet<string> visiblePaths) {
            var removed = new List<string>();
            foreach (var key in entries.Keys) {
                if (visiblePaths == null || !visiblePaths.Contains(key)) removed.Add(key);
            }
            for (int i = 0; i < removed.Count; i++) {
                GridAnimationEntry e = entries[removed[i]];
                if (e != null && e.Sequence != null) { totalBytes -= e.Sequence.TotalBytes; e.Sequence.Release(); }
                entries.Remove(removed[i]);
            }
            if (totalBytes < 0) totalBytes = 0;
            return removed;
        }

        public void Clear() {
            foreach(var entry in entries.Values)entry.Sequence.Release();
            entries.Clear();
            totalBytes = 0;
        }

        public void RescheduleAllFrom(long nowMs) {
            foreach (var entry in entries.Values) {
                int delay = Math.Max(20, entry.Sequence.Frames[entry.FrameIndex].DelayMs);
                entry.NextDueMs = nowMs + delay;
            }
        }

        public List<GridAnimationEntry> AdvanceDue(long nowMs, out int nextWaitMs) {
            var updated = new List<GridAnimationEntry>();
            long earliest = long.MaxValue;
            foreach (var entry in entries.Values) {
                if (nowMs >= entry.NextDueMs) {
                    entry.FrameIndex = (entry.FrameIndex + 1) % entry.Sequence.Frames.Length;
                    int delay = Math.Max(20, entry.Sequence.Frames[entry.FrameIndex].DelayMs);
                    entry.NextDueMs = nowMs + delay;
                    updated.Add(entry);
                }
                if (entry.NextDueMs < earliest) earliest = entry.NextDueMs;
            }
            if (earliest == long.MaxValue) {
                nextWaitMs = 0;
            } else {
                long diff = earliest - nowMs;
                nextWaitMs = (int)Math.Max(15L, Math.Min(1000L, diff));
            }
            return updated;
        }
    }

    static class AnimatedDecoder {
        public const long MaxAnimationBytes = 192L * 1024 * 1024;
        public const int MaxAnimationFrames = 600;
        public const int MaxCanvasDimension = 2048;

        // Optional fast in-process WebP single-frame decoder hook (wired by Viewer to FastImageDecoder).
        public static Func<byte[], BitmapSource> FastWebpFrameDecoder = null;

        public static bool IsPotentiallyAnimated(string path) {
            if (String.IsNullOrEmpty(path)) return false;
            string archive,entry;
            return IsAnimationName(ArchiveSource.Split(path,out archive,out entry)?entry:path);
        }

        internal static bool IsAnimationName(string name) {
            string ext = Path.GetExtension(name) ?? "";
            return ext.Equals(".gif", StringComparison.OrdinalIgnoreCase) ||
                   ext.Equals(".webp", StringComparison.OrdinalIgnoreCase);
        }

        public static bool TryDecode(string path, CancellationToken token, out AnimatedSequence sequence) {
            return TryDecode(path, token, AnimatedDecodeOptions.SingleView, out sequence);
        }

        public static bool TryDecode(string path, CancellationToken token, AnimatedDecodeOptions options, out AnimatedSequence sequence) {
            sequence = null;
            if (options == null) options = AnimatedDecodeOptions.SingleView;
            if (String.IsNullOrEmpty(path) || token.IsCancellationRequested || options.MaxBytes <= 0 || options.MaxFrames <= 1) return false;
            try {
                if (ArchiveSource.IsEntry(path)) {
                    string ext = Path.GetExtension(ArchiveSource.Label(path)) ?? "";
                    using (var lease = ArchiveSource.Materialize(path)) {
                        return TryDecodeFile(lease.Path, ext, token, options, out sequence);
                    }
                }
                return TryDecodeFile(path, Path.GetExtension(path) ?? "", token, options, out sequence);
            } catch {
                sequence = null;
                return false;
            }
        }

        static bool TryDecodeFile(string realPath, string ext, CancellationToken token, AnimatedDecodeOptions options, out AnimatedSequence sequence) {
            sequence = null;
            if (token.IsCancellationRequested || !File.Exists(realPath)) return false;
            var fi = new FileInfo(realPath);
            if (fi.Length <= 0 || fi.Length > 128L * 1024 * 1024) return false;
            byte[] data = File.ReadAllBytes(realPath);
            if (token.IsCancellationRequested) return false;
            if (ext.Equals(".gif", StringComparison.OrdinalIgnoreCase) || IsGifHeader(data))
                return TryDecodeGifBytes(data, token, options, out sequence);
            if (ext.Equals(".webp", StringComparison.OrdinalIgnoreCase) || IsWebpHeader(data))
                return TryDecodeWebpBytes(data, token, options, out sequence);
            return false;
        }

        static bool IsGifHeader(byte[] d) {
            return d != null && d.Length >= 6 && d[0] == 'G' && d[1] == 'I' && d[2] == 'F' && d[3] == '8';
        }

        static bool IsWebpHeader(byte[] d) {
            return d != null && d.Length >= 16 &&
                   d[0] == 'R' && d[1] == 'I' && d[2] == 'F' && d[3] == 'F' &&
                   d[8] == 'W' && d[9] == 'E' && d[10] == 'B' && d[11] == 'P';
        }

        public static bool TryDecodeGifBytes(byte[] data, CancellationToken token, out AnimatedSequence sequence) {
            return TryDecodeGifBytes(data, token, AnimatedDecodeOptions.SingleView, out sequence);
        }

        public static bool TryDecodeGifBytes(byte[] data, CancellationToken token, AnimatedDecodeOptions options, out AnimatedSequence sequence) {
            sequence = null;
            if (options == null) options = AnimatedDecodeOptions.SingleView;
            long maxBytes = Math.Max(0L, options.MaxBytes);
            int maxFrames = Math.Max(0, options.MaxFrames);
            int maxDim = Math.Max(32, options.MaxDimension);
            if (!IsGifHeader(data) || token.IsCancellationRequested || maxBytes <= 0 || maxFrames <= 1) return false;
            using (var ms = new MemoryStream(data, false)) {
                var decoder = new GifBitmapDecoder(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                if (decoder.Frames == null || decoder.Frames.Count <= 1) return false;

                int canvasW = 0, canvasH = 0;
                try {
                    var gmeta = decoder.Metadata;
                    if (gmeta != null) {
                        canvasW = QueryInt(gmeta, "/logscrdesc/Width", 0);
                        canvasH = QueryInt(gmeta, "/logscrdesc/Height", 0);
                    }
                } catch { }
                if (canvasW <= 0 || canvasH <= 0) {
                    canvasW = decoder.Frames[0].PixelWidth;
                    canvasH = decoder.Frames[0].PixelHeight;
                }
                if (canvasW <= 0 || canvasH <= 0 || (long)canvasW * canvasH > 32000000L) return false;

                int stride = checked(canvasW * 4);
                byte[] canvas = new byte[checked(stride * canvasH)];
                byte[] prevCanvas = null;

                var frames = new List<AnimatedFrame>(Math.Min(decoder.Frames.Count, maxFrames));
                long totalBytes = 0;
                bool truncated = false;

                for (int i = 0; i < decoder.Frames.Count; i++) {
                    if (token.IsCancellationRequested) return false;
                    if (frames.Count >= maxFrames) { truncated = true; break; }

                    var frame = decoder.Frames[i];
                    var meta = frame.Metadata as BitmapMetadata;
                    int delayCs = meta != null ? QueryInt(meta, "/grctlext/Delay", 10) : 10;
                    int delayMs = delayCs <= 1 ? 100 : Math.Max(20, Math.Min(10000, delayCs * 10));
                    int disposal = meta != null ? QueryInt(meta, "/grctlext/Disposal", 0) : 0;
                    int left = meta != null ? QueryInt(meta, "/imgdesc/Left", 0) : 0;
                    int top = meta != null ? QueryInt(meta, "/imgdesc/Top", 0) : 0;

                    if (disposal == 3) {
                        if (prevCanvas == null) prevCanvas = new byte[canvas.Length];
                        Buffer.BlockCopy(canvas, 0, prevCanvas, 0, canvas.Length);
                    }

                    BitmapSource src = frame;
                    if (src.Format != PixelFormats.Pbgra32)
                        src = new FormatConvertedBitmap(src, PixelFormats.Pbgra32, null, 0);
                    int fw = src.PixelWidth, fh = src.PixelHeight;
                    if (fw > 0 && fh > 0) {
                        int fStride = checked(fw * 4);
                        byte[] fPixels = new byte[checked(fStride * fh)];
                        src.CopyPixels(fPixels, fStride, 0);
                        CompositePremul(canvas, canvasW, canvasH, fPixels, fw, fh, left, top, true);
                    }

                    BitmapSource outBmp = SnapshotCanvas(canvas, canvasW, canvasH, maxDim);
                    long frameBytes = 256L + (long)outBmp.PixelWidth * outBmp.PixelHeight * 4;
                    if (!options.Admit(totalBytes,frameBytes)) {
                        truncated = frames.Count > 0;
                        break;
                    }
                    totalBytes += frameBytes;
                    frames.Add(new AnimatedFrame { Bitmap = outBmp, DelayMs = delayMs });

                    if (disposal == 2) {
                        ClearRect(canvas, canvasW, canvasH, left, top, fw, fh);
                    } else if (disposal == 3 && prevCanvas != null) {
                        Buffer.BlockCopy(prevCanvas, 0, canvas, 0, canvas.Length);
                    }
                }

                if (frames.Count <= 1) return false;
                sequence = new AnimatedSequence {
                    Width = canvasW,
                    Height = canvasH,
                    Frames = frames.ToArray(),
                    TruncatedByCap = truncated,
                    Format = "GIF",
                    TotalBytes = totalBytes
                };
                return true;
            }
        }

        sealed class WebpAnmf {
            public int X, Y, W, H, DurationMs;
            public bool DisposeToBg, NoBlend;
            public int PayloadOffset, PayloadLength;
        }

        public static bool IsAnimatedWebpBytes(byte[] data) {
            if (!IsWebpHeader(data)) return false;
            int pos = 12;
            int anmfCount = 0;
            while (pos + 8 <= data.Length) {
                uint size = ReadU32LE(data, pos + 4);
                if (data[pos] == 'V' && data[pos + 1] == 'P' && data[pos + 2] == '8' && data[pos + 3] == 'X') {
                    if (pos + 8 < data.Length && (data[pos + 8] & 0x02) != 0) return true;
                } else if (data[pos] == 'A' && data[pos + 1] == 'N' && data[pos + 2] == 'M' && data[pos + 3] == 'F') {
                    if (++anmfCount >= 2) return true;
                }
                pos += 8;
                if ((long)pos + size > data.Length) break;
                pos += (int)size + ((size & 1) != 0 ? 1 : 0);
            }
            return false;
        }

        public static bool TryDecodeWebpBytes(byte[] data, CancellationToken token, out AnimatedSequence sequence) {
            return TryDecodeWebpBytes(data, token, AnimatedDecodeOptions.SingleView, out sequence);
        }

        public static bool TryDecodeWebpBytes(byte[] data, CancellationToken token, AnimatedDecodeOptions options, out AnimatedSequence sequence) {
            sequence = null;
            if (options == null) options = AnimatedDecodeOptions.SingleView;
            long maxBytes = Math.Max(0L, options.MaxBytes);
            int maxFrames = Math.Max(0, options.MaxFrames);
            int maxDim = Math.Max(32, options.MaxDimension);
            if (!IsWebpHeader(data) || token.IsCancellationRequested || maxBytes <= 0 || maxFrames <= 1) return false;
            if (WebpNativeDecoder.TryDecodeAnimated(data, token, options, out sequence)) return true;

            int canvasW = 0, canvasH = 0;
            bool hasAnimFlag = false;
            var anmfs = new List<WebpAnmf>();

            int pos = 12;
            while (pos + 8 <= data.Length) {
                uint size = ReadU32LE(data, pos + 4);
                int payload = pos + 8;
                if ((long)payload + size > data.Length) break;

                if (data[pos] == 'V' && data[pos + 1] == 'P' && data[pos + 2] == '8' && data[pos + 3] == 'X' && size >= 10) {
                    hasAnimFlag = (data[payload] & 0x02) != 0;
                    canvasW = ReadU24LE(data, payload + 4) + 1;
                    canvasH = ReadU24LE(data, payload + 7) + 1;
                } else if (data[pos] == 'A' && data[pos + 1] == 'N' && data[pos + 2] == 'M' && data[pos + 3] == 'F' && size > 16) {
                    var f = new WebpAnmf {
                        X = ReadU24LE(data, payload) * 2,
                        Y = ReadU24LE(data, payload + 3) * 2,
                        W = ReadU24LE(data, payload + 6) + 1,
                        H = ReadU24LE(data, payload + 9) + 1,
                        DurationMs = ReadU24LE(data, payload + 12),
                        DisposeToBg = (data[payload + 15] & 0x01) != 0,
                        NoBlend = (data[payload + 15] & 0x02) != 0,
                        PayloadOffset = payload + 16,
                        PayloadLength = (int)size - 16
                    };
                    anmfs.Add(f);
                }
                pos = payload + (int)size + ((size & 1) != 0 ? 1 : 0);
            }

            if (!hasAnimFlag && anmfs.Count <= 1) return false;
            if (anmfs.Count <= 1) return false;
            if (canvasW <= 0 || canvasH <= 0) {
                for (int i = 0; i < anmfs.Count; i++) {
                    canvasW = Math.Max(canvasW, anmfs[i].X + anmfs[i].W);
                    canvasH = Math.Max(canvasH, anmfs[i].Y + anmfs[i].H);
                }
            }
            if (canvasW <= 0 || canvasH <= 0 || (long)canvasW * canvasH > 32000000L) return false;

            int stride = checked(canvasW * 4);
            byte[] canvas = new byte[checked(stride * canvasH)];
            var frames = new List<AnimatedFrame>(Math.Min(anmfs.Count, maxFrames));
            long totalBytes = 0;
            bool truncated = false;

            for (int i = 0; i < anmfs.Count; i++) {
                if (token.IsCancellationRequested) return false;
                if (frames.Count >= maxFrames) { truncated = true; break; }

                var anmf = anmfs[i];
                byte[] standalone = WrapStandaloneWebpFrame(data, anmf.PayloadOffset, anmf.PayloadLength, anmf.W, anmf.H);
                BitmapSource decoded = DecodeSingleWebpFrame(standalone);
                if (decoded == null) return false;

                BitmapSource src = decoded;
                if (src.Format != PixelFormats.Pbgra32)
                    src = new FormatConvertedBitmap(src, PixelFormats.Pbgra32, null, 0);
                int fw = src.PixelWidth, fh = src.PixelHeight;
                if (fw > 0 && fh > 0) {
                    int fStride = checked(fw * 4);
                    byte[] fPixels = new byte[checked(fStride * fh)];
                    src.CopyPixels(fPixels, fStride, 0);
                    CompositePremul(canvas, canvasW, canvasH, fPixels, fw, fh, anmf.X, anmf.Y, !anmf.NoBlend);
                }

                BitmapSource outBmp = SnapshotCanvas(canvas, canvasW, canvasH, maxDim);
                long frameBytes = 256L + (long)outBmp.PixelWidth * outBmp.PixelHeight * 4;
                if (!options.Admit(totalBytes,frameBytes)) {
                    truncated = frames.Count > 0;
                    break;
                }
                totalBytes += frameBytes;
                int delayMs = anmf.DurationMs <= 10 ? 100 : Math.Max(20, Math.Min(10000, anmf.DurationMs));
                frames.Add(new AnimatedFrame { Bitmap = outBmp, DelayMs = delayMs });

                if (anmf.DisposeToBg) {
                    ClearRect(canvas, canvasW, canvasH, anmf.X, anmf.Y, anmf.W, anmf.H);
                }
            }

            if (frames.Count <= 1) return false;
            sequence = new AnimatedSequence {
                Width = canvasW,
                Height = canvasH,
                Frames = frames.ToArray(),
                TruncatedByCap = truncated,
                Format = "WEBP",
                TotalBytes = totalBytes
            };
            return true;
        }

        static byte[] WrapStandaloneWebpFrame(byte[] src, int offset, int length, int frameW, int frameH) {
            bool hasAlphaChunk = length >= 4 && src[offset] == 'A' && src[offset + 1] == 'L' && src[offset + 2] == 'P' && src[offset + 3] == 'H';
            int pad = (length & 1) != 0 ? 1 : 0;
            if (!hasAlphaChunk) {
                byte[] outBuf = new byte[12 + length + pad];
                outBuf[0] = (byte)'R'; outBuf[1] = (byte)'I'; outBuf[2] = (byte)'F'; outBuf[3] = (byte)'F';
                WriteU32LE(outBuf, 4, (uint)(4 + length + pad));
                outBuf[8] = (byte)'W'; outBuf[9] = (byte)'E'; outBuf[10] = (byte)'B'; outBuf[11] = (byte)'P';
                Buffer.BlockCopy(src, offset, outBuf, 12, length);
                return outBuf;
            }
            // ALPH + VP8 requires a VP8X extended header with Alpha flag (0x10).
            byte[] extBuf = new byte[12 + 18 + length + pad];
            extBuf[0] = (byte)'R'; extBuf[1] = (byte)'I'; extBuf[2] = (byte)'F'; extBuf[3] = (byte)'F';
            WriteU32LE(extBuf, 4, (uint)(4 + 18 + length + pad));
            extBuf[8] = (byte)'W'; extBuf[9] = (byte)'E'; extBuf[10] = (byte)'B'; extBuf[11] = (byte)'P';
            extBuf[12] = (byte)'V'; extBuf[13] = (byte)'P'; extBuf[14] = (byte)'8'; extBuf[15] = (byte)'X';
            WriteU32LE(extBuf, 16, 10);
            extBuf[20] = 0x10; // Alpha bit
            WriteU24LE(extBuf, 24, Math.Max(0, frameW - 1));
            WriteU24LE(extBuf, 27, Math.Max(0, frameH - 1));
            Buffer.BlockCopy(src, offset, extBuf, 30, length);
            return extBuf;
        }

        static BitmapSource DecodeSingleWebpFrame(byte[] standaloneWebp) {
            var fastHook = FastWebpFrameDecoder;
            if (fastHook != null) {
                try {
                    var fastBmp = fastHook(standaloneWebp);
                    if (fastBmp != null) return fastBmp;
                } catch { }
            }
            try {
                using (var ms = new MemoryStream(standaloneWebp, false)) {
                    var dec = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                    if (dec.Frames != null && dec.Frames.Count > 0) {
                        var bmp = dec.Frames[0];
                        if (bmp.CanFreeze && !bmp.IsFrozen) bmp.Freeze();
                        return bmp;
                    }
                }
            } catch { }
            return null;
        }

        static BitmapSource SnapshotCanvas(byte[] canvas, int w, int h, int maxDim) {
            var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, canvas, w * 4);
            if (Math.Max(w, h) > maxDim) {
                double scale = (double)maxDim / Math.Max(w, h);
                var scaled = new TransformedBitmap(bmp, new ScaleTransform(scale, scale));
                int sw = scaled.PixelWidth, sh = scaled.PixelHeight;
                int sStride = checked(sw * 4);
                byte[] sBuf = new byte[checked(sStride * sh)];
                scaled.CopyPixels(sBuf, sStride, 0);
                bmp = BitmapSource.Create(sw, sh, 96, 96, PixelFormats.Pbgra32, null, sBuf, sStride);
            }
            bmp.Freeze();
            return bmp;
        }

        static void CompositePremul(byte[] dst, int dstW, int dstH, byte[] src, int srcW, int srcH, int ox, int oy, bool alphaBlend) {
            int startX = Math.Max(0, ox);
            int startY = Math.Max(0, oy);
            int endX = Math.Min(dstW, ox + srcW);
            int endY = Math.Min(dstH, oy + srcH);
            if (startX >= endX || startY >= endY) return;

            for (int y = startY; y < endY; y++) {
                int sy = y - oy;
                int dRow = (y * dstW + startX) * 4;
                int sRow = (sy * srcW + (startX - ox)) * 4;
                int count = endX - startX;
                if (!alphaBlend) {
                    Buffer.BlockCopy(src, sRow, dst, dRow, count * 4);
                    continue;
                }
                for (int i = 0; i < count; i++) {
                    int si = sRow + i * 4;
                    int di = dRow + i * 4;
                    int sa = src[si + 3];
                    if (sa == 0) continue;
                    if (sa == 255) {
                        dst[di] = src[si];
                        dst[di + 1] = src[si + 1];
                        dst[di + 2] = src[si + 2];
                        dst[di + 3] = 255;
                    } else {
                        int inv = 255 - sa;
                        dst[di] = (byte)Math.Min(255, src[si] + (dst[di] * inv + 127) / 255);
                        dst[di + 1] = (byte)Math.Min(255, src[si + 1] + (dst[di + 1] * inv + 127) / 255);
                        dst[di + 2] = (byte)Math.Min(255, src[si + 2] + (dst[di + 2] * inv + 127) / 255);
                        dst[di + 3] = (byte)Math.Min(255, sa + (dst[di + 3] * inv + 127) / 255);
                    }
                }
            }
        }

        static void ClearRect(byte[] dst, int dstW, int dstH, int ox, int oy, int w, int h) {
            int startX = Math.Max(0, ox);
            int startY = Math.Max(0, oy);
            int endX = Math.Min(dstW, ox + w);
            int endY = Math.Min(dstH, oy + h);
            if (startX >= endX || startY >= endY) return;
            int rowBytes = (endX - startX) * 4;
            for (int y = startY; y < endY; y++) {
                Array.Clear(dst, (y * dstW + startX) * 4, rowBytes);
            }
        }

        static int QueryInt(BitmapMetadata meta, string query, int fallback) {
            try {
                if (meta != null && meta.ContainsQuery(query)) {
                    object v = meta.GetQuery(query);
                    if (v != null) return Convert.ToInt32(v);
                }
            } catch { }
            return fallback;
        }

        static uint ReadU32LE(byte[] b, int o) {
            return (uint)(b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24));
        }

        static int ReadU24LE(byte[] b, int o) {
            return b[o] | (b[o + 1] << 8) | (b[o + 2] << 16);
        }

        static void WriteU32LE(byte[] b, int o, uint v) {
            b[o] = (byte)(v & 0xFF);
            b[o + 1] = (byte)((v >> 8) & 0xFF);
            b[o + 2] = (byte)((v >> 16) & 0xFF);
            b[o + 3] = (byte)((v >> 24) & 0xFF);
        }

        static void WriteU24LE(byte[] b, int o, int v) {
            b[o] = (byte)(v & 0xFF);
            b[o + 1] = (byte)((v >> 8) & 0xFF);
            b[o + 2] = (byte)((v >> 16) & 0xFF);
        }
    }
}
