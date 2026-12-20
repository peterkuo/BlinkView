using System;
using System.IO;
using System.Diagnostics;
using System.Threading;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DecodeBackend=BlinkView.EngineSelector.Engine;

namespace BlinkView {
    // High-speed in-process HEIC decoder powered by bundled FFmpeg DLLs (avcodec-63 / avutil-61 / swscale-10).
    // - Zero ffprobe.exe / ffmpeg.exe process spawning.
    // - Reuses single-read file bytes from HeicHardware (1 file open for both probe & decode).
    // - Resident hevc_cuvid (NVDEC GPU, bounded concurrency) with automatic in-process CPU hevc fallback.
    // - Fused single-pass unsafe NV12/YUV420P -> RGB -> Display P3 -> sRGB -> Rotated Pbgra32 direct write:
    //   eliminates 48x sws_scale calls and intermediate 48MB canvas allocations on 1:1 / 4096px previews!
    // - Thread-local reusable canvas buffer for downscaled (>edge) images to eliminate LOH GC stalls.
    static class HeicFastDecoder {
        const string AvCodec="avcodec-63.dll";
        const string AvUtil="avutil-61.dll";
        const string SwResample="swresample-7.dll";
        const string SwScale="swscale-10.dll";
        const uint LOAD_WITH_ALTERED_SEARCH_PATH=0x00000008;
        // LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32.
        // Never add the approved user folder to the process-wide DLL search path.
        internal const uint PackageLibraryFlags=0x900;
        const int SWS_BILINEAR=2;
        const int AVERROR_EAGAIN=-11;
        const int AVERROR_EOF=-541478725; // MKTAG('E','O','F',' ')

        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern bool SetDllDirectory(string lpPathName);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern IntPtr LoadLibraryEx(string lpFileName,IntPtr hFile,uint dwFlags);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
        static extern IntPtr GetModuleHandle(string file);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
        static extern int GetModuleFileName(IntPtr handle,System.Text.StringBuilder file,int size);
        static bool MatchesModule(string name,string expected,IntPtr loaded) {
            var module=GetModuleHandle(name);
            if(module==IntPtr.Zero)return loaded==IntPtr.Zero;
            if(loaded!=IntPtr.Zero&&loaded!=module)return false;
            var file=new System.Text.StringBuilder(32768);
            int n=GetModuleFileName(module,file,file.Capacity);
            return n>0 && n<file.Capacity && String.Equals(file.ToString(),expected,StringComparison.OrdinalIgnoreCase);
        }

        [DllImport(AvCodec,CallingConvention=CallingConvention.Cdecl,CharSet=CharSet.Ansi)]
        static extern IntPtr avcodec_find_decoder_by_name(string name);
        [DllImport(AvCodec,CallingConvention=CallingConvention.Cdecl)]
        static extern IntPtr avcodec_alloc_context3(IntPtr codec);
        [DllImport(AvCodec,CallingConvention=CallingConvention.Cdecl)]
        static extern int avcodec_open2(IntPtr avctx,IntPtr codec,IntPtr options);
        [DllImport(AvCodec,CallingConvention=CallingConvention.Cdecl)]
        static extern void avcodec_free_context(ref IntPtr avctx);
        [DllImport(AvCodec,CallingConvention=CallingConvention.Cdecl)]
        static extern void avcodec_flush_buffers(IntPtr avctx);
        [DllImport(AvCodec,CallingConvention=CallingConvention.Cdecl)]
        static extern int avcodec_send_packet(IntPtr avctx,IntPtr avpkt);
        [DllImport(AvCodec,CallingConvention=CallingConvention.Cdecl)]
        static extern int avcodec_receive_frame(IntPtr avctx,IntPtr frame);
        [DllImport(AvCodec,CallingConvention=CallingConvention.Cdecl)]
        static extern IntPtr av_packet_alloc();
        [DllImport(AvCodec,CallingConvention=CallingConvention.Cdecl)]
        static extern void av_packet_free(ref IntPtr pkt);
        [DllImport(AvCodec,CallingConvention=CallingConvention.Cdecl)]
        static extern void av_packet_unref(IntPtr pkt);
        [DllImport(AvCodec,CallingConvention=CallingConvention.Cdecl)]
        static extern int av_new_packet(IntPtr pkt,int size);

        [DllImport(AvUtil,CallingConvention=CallingConvention.Cdecl)]
        static extern IntPtr av_frame_alloc();
        [DllImport(AvUtil,CallingConvention=CallingConvention.Cdecl)]
        static extern void av_frame_free(ref IntPtr frame);
        [DllImport(AvUtil,CallingConvention=CallingConvention.Cdecl)]
        static extern void av_frame_unref(IntPtr frame);
        [DllImport(AvUtil,CallingConvention=CallingConvention.Cdecl)]
        static extern void av_frame_move_ref(IntPtr dst,IntPtr src);
        [DllImport(AvUtil,CallingConvention=CallingConvention.Cdecl,CharSet=CharSet.Ansi)]
        static extern int av_get_pix_fmt(string name);
        [DllImport(AvUtil,CallingConvention=CallingConvention.Cdecl,CharSet=CharSet.Ansi)]
        static extern int av_opt_set_int(IntPtr obj,string name,long val,int searchFlags);
        [DllImport(AvUtil,CallingConvention=CallingConvention.Cdecl)]
        static extern IntPtr av_opt_next(IntPtr obj,IntPtr prev);
        [DllImport(AvUtil,CallingConvention=CallingConvention.Cdecl,CharSet=CharSet.Ansi)]
        static extern int av_hwdevice_find_type_by_name(string name);
        [DllImport(AvUtil,CallingConvention=CallingConvention.Cdecl,CharSet=CharSet.Ansi)]
        static extern int av_hwdevice_ctx_create(out IntPtr deviceCtx,int type,string device,IntPtr opts,int flags);
        [DllImport(AvUtil,CallingConvention=CallingConvention.Cdecl)]
        static extern IntPtr av_buffer_ref(IntPtr buf);
        [DllImport(AvUtil,CallingConvention=CallingConvention.Cdecl)]
        static extern void av_buffer_unref(ref IntPtr buf);
        [DllImport(AvUtil,CallingConvention=CallingConvention.Cdecl)]
        static extern int av_hwframe_transfer_data(IntPtr dst,IntPtr src,int flags);

        [DllImport(SwScale,CallingConvention=CallingConvention.Cdecl)]
        static extern IntPtr sws_getContext(int srcW,int srcH,int srcFormat,int dstW,int dstH,int dstFormat,int flags,IntPtr srcFilter,IntPtr dstFilter,IntPtr param);
        [DllImport(SwScale,CallingConvention=CallingConvention.Cdecl)]
        static extern int sws_scale(IntPtr c,IntPtr[] srcSlice,int[] srcStride,int srcSliceY,int srcSliceH,IntPtr[] dst,int[] dstStride);
        [DllImport(SwScale,CallingConvention=CallingConvention.Cdecl)]
        static extern void sws_freeContext(IntPtr swsContext);

        // Precomputed 12-bit linear LUTs for exact Display P3 (D65) -> sRGB (D65) fixed-point conversion.
        internal static readonly int[] LinearLut=BuildLinearLut();
        internal static readonly byte[] EncodeLut=BuildEncodeLut();
        static readonly int[] YFullLut=BuildYLut(false);
        static readonly int[] YLimitedLut=BuildYLut(true);

        static int[] BuildYLut(bool limited) {
            var lut=new int[256];
            for(int i=0;i<256;i++) {
                if(!limited) { lut[i]=i; continue; }
                int v=(int)Math.Round((i-16)*255.0/219.0);
                lut[i]=v<0?0:v>255?255:v;
            }
            return lut;
        }

        static int[] BuildLinearLut() {
            var lut=new int[256];
            for(int i=0;i<256;i++) {
                double c=i/255.0;
                double lin=c<=0.04045?(c/12.92):Math.Pow((c+0.055)/1.055,2.4);
                lut[i]=(int)Math.Round(lin*4096.0);
            }
            return lut;
        }

        static byte[] BuildEncodeLut() {
            var lut=new byte[4097];
            for(int i=0;i<=4096;i++) {
                double lin=i/4096.0;
                double s=lin<=0.0031308?(lin*12.92):(1.055*Math.Pow(lin,1.0/2.4)-0.055);
                int v=(int)Math.Round(s*255.0);
                lut[i]=(byte)(v<0?0:v>255?255:v);
            }
            return lut;
        }

        static readonly object iccGate=new object();
        static readonly MetadataCache<ColorContext> iccCache=new MetadataCache<ColorContext>(16,StringComparer.Ordinal);
        internal static ColorContext GetColorContext(byte[] iccBytes) {
            if(iccBytes==null||iccBytes.Length==0)return null;
            string key;
            using(var sha=SHA256.Create()) {
                byte[] h=sha.ComputeHash(iccBytes);
                key=BitConverter.ToString(h).Replace("-","");
            }
            lock(iccGate) {
                ColorContext ctx;
                if(iccCache.TryGetValue(key,out ctx))return ctx;
                string path=Path.Combine(PackagePaths.TempRoot,"BlinkView-icc-"+key+".icc");
                if(!File.Exists(path))File.WriteAllBytes(path,iccBytes);
                ctx=new ColorContext(new Uri(path));
                iccCache[key]=ctx;
                return ctx;
            }
        }

        internal static bool FixedOrder=false; // Isolated calibration harness only.
        static DecodeBackend? diagnostic;
        internal static bool SetDiagnosticEngine(string name) {
            switch(name) {
                case "cpu":diagnostic=DecodeBackend.Cpu;break;
                case "cuvid":diagnostic=DecodeBackend.Cuvid;break;
                case "d3d11va":diagnostic=DecodeBackend.D3d11va;break;
                default:return false;
            }
            return true;
        }
        static int servedColdAvif;
        internal static bool IsLocalWork(string path) {
            return Owner!=null && !String.IsNullOrEmpty(path) &&
                String.Equals(Owner.Path,path,StringComparison.OrdinalIgnoreCase) &&
                !ArchiveSource.IsEntry(path) && !PathAvailability.Remote(path);
        }
        internal static bool CanExplore {get {return Owner!=null && Owner.AllowEngineProbe && !YieldHardware &&
            (Owner.EngineLoader==null || Owner.EngineLoader.AllowEngineComparison) &&
            ResourceMode!=ResourcePolicy.Economy && Owner.Subscriber==null &&
            PdfSource.PriorityScope.Current==PdfSource.RenderPriority.Preload;}}

        static DecodeBackend LegacyFirst(int mask) {
            if((mask&EngineSelector.Bit(DecodeBackend.Cuvid))!=0)return DecodeBackend.Cuvid;
            return (mask&EngineSelector.Bit(DecodeBackend.D3d11va))!=0?DecodeBackend.D3d11va:DecodeBackend.Cpu;
        }

        static void RecordLegacyFailure(DecodeBackend backend,bool av1,string error) {
            if(backend==DecodeBackend.Cuvid && error!=null && error.Contains("解碼器失敗")) {
                if(av1 && !av1CuvidEverSucceeded && Interlocked.Increment(ref av1CuvidInitFailures)>=2)av1CuvidDisabled=true;
                if(!av1 && !cuvidEverSucceeded && Interlocked.Increment(ref cuvidInitFailures)>=2)cuvidDisabled=true;
            } else if(backend==DecodeBackend.D3d11va) {
                if(av1 && !av1D3d11EverSucceeded && Interlocked.Increment(ref av1D3d11InitFailures)>=2)av1D3d11Disabled=true;
                if(!av1 && !d3d11EverSucceeded && Interlocked.Increment(ref d3d11InitFailures)>=2)d3d11Disabled=true;
            }
        }

        static readonly object initGate=new object();
        static volatile bool initialized;
        static bool dllReady,cuvidDisabled,cuvidEverSucceeded,av1CuvidDisabled,av1CuvidEverSucceeded;
        static bool d3d11Disabled,d3d11EverSucceeded,av1D3d11Disabled,av1D3d11EverSucceeded,d3d11InitAttempted;
        static int cuvidInitFailures,av1CuvidInitFailures,d3d11InitFailures,av1D3d11InitFailures;
        static readonly HeicAdmission hardwareGate=new HeicAdmission(0);
        internal static int PeakHardware,PeakWaiting,HardwareTrials,HardwareCompleted;
        internal static int HardwareLimit {get {return hardwareGate.Limit;}}
        [ThreadStatic] internal static int WorkerCeiling,ResourceMode;
        [ThreadStatic] internal static bool YieldHardware;
        [ThreadStatic] internal static LoadRequest Owner;
        internal static void ReleaseThread() {
            var old=threadSlot;
            threadSlot=null;
            if(old!=null)old.Dispose();
        }

        // A hardware decoder belongs to one request at a time, not to the
        // (potentially much larger) set of rotating Loader threads.
        static readonly List<DecoderSlot> idleHardware=new List<DecoderSlot>();
        static long lastHardware;
        static DecoderSlot Borrow(DecodeBackend backend,bool av1) {
            lock(idleHardware) {
                int index=idleHardware.Count-1;
                if(index>=0) {
                    for(int i=index;i>=0;i--) {
                        var candidate=idleHardware[i];
                        if(candidate.Backend==backend && candidate.IsAv1==av1) {index=i;break;}
                    }
                    var slot=idleHardware[index];
                    idleHardware.RemoveAt(index);
                    return slot;
                }
            }
            return new DecoderSlot();
        }
        static void PutBack(DecoderSlot slot,bool success,int limit) {
            DecoderSlot[] excess=null;
            lock(idleHardware) {
                if(idleHardware.Count>limit) {
                    excess=idleHardware.GetRange(limit,idleHardware.Count-limit).ToArray();
                    idleHardware.RemoveRange(limit,excess.Length);
                }
                if(success && !suspendScratch && idleHardware.Count<limit) {
                    idleHardware.Add(slot);
                    lastHardware=Stopwatch.GetTimestamp();
                    slot=null;
                }
            }
            if(slot!=null)slot.Dispose();
            if(excess!=null)foreach(var old in excess)old.Dispose();
        }
        static void TrimHardware(bool suspend,long now,long grace) {
            DecoderSlot[] old;
            lock(idleHardware) {
                if(idleHardware.Count==0 || (!suspend&&now-lastHardware<grace))return;
                old=idleHardware.ToArray();
                idleHardware.Clear();
            }
            // SampleScratch can run inside Loader.gate. Never call a driver there.
            WaitCallback dispose=delegate {foreach(var item in old)item.Dispose();};
            try {if(ThreadPool.QueueUserWorkItem(dispose))return;}
            catch(NotSupportedException) {}
            lock(idleHardware)idleHardware.AddRange(old);
        }
        static string dllError="";
        static int pixFmtBgra=-1,pixFmtNv12=-1,pixFmtYuv420p=-1,pixFmtYuvj420p=-1,pixFmtD3d11=-1;
        static int d3d11DevType=-1,hwDeviceCtxOffset=-1;
        static IntPtr d3d11DevCtx=IntPtr.Zero;
        static IntPtr codecCuvid=IntPtr.Zero,codecCpu=IntPtr.Zero,codecAv1Cuvid=IntPtr.Zero,codecAv1Cpu=IntPtr.Zero,codecAv1Native=IntPtr.Zero;

        sealed class DecoderSlot : IDisposable {
            public IntPtr Ctx;
            public DecodeBackend Backend;
            public bool IsAv1;
            public int LastAv1W,LastAv1H;
            public IntPtr Pkt;
            public IntPtr Frame;
            public IntPtr SwFrame;
            public IntPtr Sws;
            public int SwsW,SwsH,SwsFmt;
            public byte[] PktScratch=new byte[262144];
            public byte[] TileScratch;
            public byte[] ReusableCanvas;
            readonly object framePoolGate=new object();
            readonly Stack<IntPtr> framePool=new Stack<IntPtr>();

            public IntPtr RentFrame() {
                lock(framePoolGate) { if(framePool.Count>0)return framePool.Pop(); }
                IntPtr frame=av_frame_alloc();
                if(frame==IntPtr.Zero)throw new OutOfMemoryException();
                return frame;
            }

            public void ReturnFrame(IntPtr f) {
                if(f==IntPtr.Zero)return;
                lock(framePoolGate) {
                    if(framePool.Count<64) { framePool.Push(f); return; }
                }
                av_frame_free(ref f);
            }

            public byte[] EnsureCanvas(int neededBytes) {
                // A decode owns the returned array locally even if the sampler
                // drops the slot's idle reference before the decode finishes.
                lock(poolGate) {
                    if(ReusableCanvas!=null&&ReusableCanvas.Length>=neededBytes) {
                        lastScratch=Stopwatch.GetTimestamp();
                        return ReusableCanvas;
                    }
                }
                var canvas=new byte[neededBytes];
                lock(poolGate) {
                    if(!suspendScratch) {
                        if(ReusableCanvas==null) {
                            for(int i=canvases.Count-1;i>=0;i--)if(!canvases[i].IsAlive)canvases.RemoveAt(i);
                            canvases.Add(new WeakReference(this));
                        }
                        ReusableCanvas=canvas;
                        lastScratch=Stopwatch.GetTimestamp();
                    }
                }
                return canvas;
            }

            public byte[] EnsureTileScratch(int neededBytes) {
                if(TileScratch==null||TileScratch.Length<neededBytes)
                    TileScratch=new byte[neededBytes];
                return TileScratch;
            }

            public void EnsureCodec(DecodeBackend backend,bool isAv1,int hintW,int hintH) {
                if(Ctx!=IntPtr.Zero&&Backend==backend&&IsAv1==isAv1&&(!isAv1||backend==DecodeBackend.Cpu||(LastAv1W==hintW&&LastAv1H==hintH)))return;
                ReleaseCodec();
                IntPtr codec=IntPtr.Zero;
                if(backend==DecodeBackend.Cuvid) codec=isAv1?codecAv1Cuvid:codecCuvid;
                else if(backend==DecodeBackend.D3d11va) codec=isAv1?codecAv1Native:codecCpu;
                else codec=isAv1?codecAv1Cpu:codecCpu;
                if(codec==IntPtr.Zero)throw new InvalidOperationException(isAv1?"找不到 AV1 解碼器":"找不到 HEVC 解碼器");
                Ctx=avcodec_alloc_context3(codec);
                if(Ctx==IntPtr.Zero)throw new OutOfMemoryException("無法配置視訊解碼器內容");
                if(backend==DecodeBackend.D3d11va) {
                    if(!EnsureD3d11Device()||hwDeviceCtxOffset<=0) {
                        ReleaseCodec();
                        throw new InvalidOperationException("無法初始化 D3D11VA 硬體裝置");
                    }
                    IntPtr devRef=av_buffer_ref(d3d11DevCtx);
                    if(devRef==IntPtr.Zero) {
                        ReleaseCodec();
                        throw new OutOfMemoryException("無法參考 D3D11VA 裝置內容");
                    }
                    Marshal.WriteIntPtr(Ctx,hwDeviceCtxOffset,devRef);
                } else if(backend==DecodeBackend.Cpu) {
                    av_opt_set_int(Ctx,"threads",Math.Min(4,Math.Max(2,Environment.ProcessorCount/2)),0);
                }
                int rc=avcodec_open2(Ctx,codec,IntPtr.Zero);
                if(rc<0) {
                    ReleaseCodec();
                    throw new InvalidOperationException("開啟 "+(isAv1?"AV1":"HEVC")+" 解碼器失敗 (rc="+rc+")");
                }
                Backend=backend;
                IsAv1=isAv1;
                LastAv1W=hintW; LastAv1H=hintH;
                if(Pkt==IntPtr.Zero)Pkt=av_packet_alloc();
                if(Frame==IntPtr.Zero)Frame=av_frame_alloc();
                if(backend==DecodeBackend.D3d11va&&SwFrame==IntPtr.Zero)SwFrame=av_frame_alloc();
                if(Pkt==IntPtr.Zero || Frame==IntPtr.Zero || (backend==DecodeBackend.D3d11va&&SwFrame==IntPtr.Zero)) {
                    ReleaseCodec();
                    throw new OutOfMemoryException();
                }
            }

            public IntPtr GetSws(int w,int h,int srcFmt) {
                if(Sws!=IntPtr.Zero&&SwsW==w&&SwsH==h&&SwsFmt==srcFmt)return Sws;
                if(Sws!=IntPtr.Zero) { sws_freeContext(Sws); Sws=IntPtr.Zero; }
                Sws=sws_getContext(w,h,srcFmt,w,h,pixFmtBgra,SWS_BILINEAR,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero);
                SwsW=w; SwsH=h; SwsFmt=srcFmt;
                return Sws;
            }

            public void ReleaseCodec() {
                if(Ctx!=IntPtr.Zero) { avcodec_free_context(ref Ctx); Ctx=IntPtr.Zero; }
            }

            public void Dispose() {
                ReleaseCodec();
                if(Sws!=IntPtr.Zero) { sws_freeContext(Sws); Sws=IntPtr.Zero; }
                if(Pkt!=IntPtr.Zero) { av_packet_free(ref Pkt); Pkt=IntPtr.Zero; }
                if(Frame!=IntPtr.Zero) { av_frame_free(ref Frame); Frame=IntPtr.Zero; }
                if(SwFrame!=IntPtr.Zero) { av_frame_free(ref SwFrame); SwFrame=IntPtr.Zero; }
                lock(framePoolGate) {
                    while(framePool.Count>0) {
                        IntPtr f=framePool.Pop();
                        av_frame_free(ref f);
                    }
                }
            }
        }

        [ThreadStatic]
        static DecoderSlot threadSlot;

        // Development profiling counters (Stopwatch ticks, summed across threads).
        static long profPacket,profSend,profRecv,profBlit,profTail,profGateWait,profCreate,profFrames,profImages,profTotal;
        static long profOpen,profDrain,profTransfer,profFlush,profDevice;
        public static void ProfileReset() {
            profOpen=profDrain=profTransfer=profFlush=profDevice=0;
            profPacket=profSend=profRecv=profBlit=profTail=profGateWait=profCreate=profFrames=profImages=profTotal=0;
        }
        public static string ProfileReport() {
            long n=Math.Max(1,Interlocked.Read(ref profImages));
            Func<long,string> ms=t=>(t*1000.0/Stopwatch.Frequency/n).ToString("0.0",System.Globalization.CultureInfo.InvariantCulture);
            return "【程序內解碼分段（每張平均，跨執行緒加總）】\n"+
                "張數 "+profImages+"｜分塊影格 "+profFrames+"\n"+
                "等待 NVDEC 名額 "+ms(profGateWait)+" ms｜封包組裝 "+ms(profPacket)+" ms｜send_packet "+ms(profSend)+" ms｜receive_frame "+ms(profRecv)+" ms｜YUV 直寫(CPU總量) "+ms(profBlit)+" ms｜等待收尾 "+ms(profTail)+" ms｜BitmapSource "+ms(profCreate)+" ms｜TryRead 總計 "+ms(profTotal)+" ms\n";
        }

        internal static bool EnsureDlls() {
            if(initialized)return dllReady;
            lock(initGate) {
                if(initialized)return dllReady;
                try {
                    string dir=FFmpegPaths.Folder;
                    if(!Directory.Exists(dir) || !FFmpegPaths.CanLoad()) { dllError="找不到目錄 "+dir; initialized=true; return false; }
                    bool packaged=PackagePaths.IsPackaged;
                    if(!packaged)SetDllDirectory(dir);
                    var libraries=new[] { AvUtil,SwResample,SwScale,AvCodec };
                    if(packaged)foreach(string name in libraries)
                        if(!MatchesModule(name,Path.Combine(dir,name),IntPtr.Zero))throw new FileLoadException(name);
                    foreach(string name in libraries) {
                        string full=Path.Combine(dir,name);
                        IntPtr loaded=LoadLibraryEx(full,IntPtr.Zero,packaged?PackageLibraryFlags:LOAD_WITH_ALTERED_SEARCH_PATH);
                        if(loaded==IntPtr.Zero) {
                            dllError="載入 "+name+" 失敗 (Win32="+Marshal.GetLastWin32Error()+")";
                            initialized=true; return false;
                        }
                        if(packaged&&!MatchesModule(name,full,loaded))throw new FileLoadException(name);
                    }
                    pixFmtBgra=av_get_pix_fmt("bgra");
                    pixFmtNv12=av_get_pix_fmt("nv12");
                    pixFmtYuv420p=av_get_pix_fmt("yuv420p");
                    pixFmtYuvj420p=av_get_pix_fmt("yuvj420p");
                    pixFmtD3d11=av_get_pix_fmt("d3d11");
                    d3d11DevType=av_hwdevice_find_type_by_name("d3d11va");
                    codecCuvid=avcodec_find_decoder_by_name("hevc_cuvid");
                    codecCpu=avcodec_find_decoder_by_name("hevc");
                    codecAv1Cuvid=avcodec_find_decoder_by_name("av1_cuvid");
                    codecAv1Native=avcodec_find_decoder_by_name("av1");
                    codecAv1Cpu=avcodec_find_decoder_by_name("libdav1d");
                    if(codecAv1Cpu==IntPtr.Zero)codecAv1Cpu=codecAv1Native;
                    hwDeviceCtxOffset=ResolveHwDeviceCtxOffset(codecCpu!=IntPtr.Zero?codecCpu:codecAv1Native);
                    dllReady=pixFmtBgra>=0&&(codecCuvid!=IntPtr.Zero||codecCpu!=IntPtr.Zero||codecAv1Cuvid!=IntPtr.Zero||codecAv1Cpu!=IntPtr.Zero);
                    if(!dllReady)dllError="找不到 HEVC 解碼器或像素格式 (bgra="+pixFmtBgra+")";
                } catch(Exception ex) {
                    dllError=ex.GetBaseException().Message;
                    dllReady=false;
                }
                initialized=true;
                return dllReady;
            }
        }

        static int ResolveHwDeviceCtxOffset(IntPtr sampleCodec) {
            if(sampleCodec==IntPtr.Zero)return -1;
            IntPtr ctx=IntPtr.Zero;
            try {
                ctx=avcodec_alloc_context3(sampleCodec);
                if(ctx==IntPtr.Zero)return -1;
                IntPtr opt=IntPtr.Zero;
                while((opt=av_opt_next(ctx,opt))!=IntPtr.Zero) {
                    IntPtr namePtr=Marshal.ReadIntPtr(opt,0);
                    if(namePtr==IntPtr.Zero)continue;
                    string name=Marshal.PtrToStringAnsi(namePtr);
                    if(name=="hwaccel_flags") {
                        int flagsOffset=Marshal.ReadInt32(opt,16);
                        if(flagsOffset>=IntPtr.Size)return flagsOffset-IntPtr.Size;
                    }
                }
            } catch { }
            finally { if(ctx!=IntPtr.Zero)avcodec_free_context(ref ctx); }
            return -1;
        }

        static bool EnsureD3d11Device() {
            lock(initGate) {
                if(d3d11DevCtx!=IntPtr.Zero)return true;
                if(d3d11InitAttempted)return false;
                d3d11InitAttempted=true;
                if(d3d11DevType<=0||pixFmtD3d11<0||hwDeviceCtxOffset<=0)return false;
                try {
                    IntPtr dev;
                    long start=Stopwatch.GetTimestamp();
                    int rc=av_hwdevice_ctx_create(out dev,d3d11DevType,null,IntPtr.Zero,0);
                    Interlocked.Add(ref profDevice,Stopwatch.GetTimestamp()-start);
                    if(rc==0&&dev!=IntPtr.Zero) {
                        d3d11DevCtx=dev;
                        return true;
                    }
                    AppLog.Write("HeicFastDecoder","D3D11VA device init returned rc="+rc+"; using CPU fallback.");
                } catch(Exception ex) {
                    AppLog.Write("HeicFastDecoder","D3D11VA device init failed; using CPU fallback.",ex);
                }
                return false;
            }
        }

        public static bool TryRead(string path,int edge,HeicContainerInfo info,long probeMs,bool probeCacheHit,bool preferGpu,out Picture picture,out string reason) {
            return TryRead(path,edge,info,null,0,probeMs,probeCacheHit,preferGpu,out picture,out reason);
        }

        public static bool TryRead(string path,int edge,HeicContainerInfo info,byte[] preloadedBytes,long preReadMs,long probeMs,bool probeCacheHit,bool preferGpu,out Picture picture,out string reason) {
            picture=null; reason=null;
            if(info==null||!info.CanFastDecode||info.TileExtents==null||info.TileExtents.Count==0||(!info.IsAv1&&info.PrimaryHvcC==null)) {
                reason="容器結構不適用程序內快速解碼";
                return false;
            }
            if(!EnsureDlls()) {
                reason="內附 FFmpeg DLL 無法載入（"+dllError+"）";
                return false;
            }

            long readWaitMs=preReadMs;
            byte[] fileBytes=preloadedBytes;
            if(fileBytes==null) {
                var readClock=Stopwatch.StartNew();
                try { fileBytes=File.ReadAllBytes(path); }
                catch(Exception ex) { reason="讀檔失敗："+ex.GetBaseException().Message; return false; }
                readWaitMs=readClock.ElapsedMilliseconds;
            }

            var decodeClock=Stopwatch.StartNew();
            bool isAv1=info.IsAv1;
            int nalLenSize=4;
            byte[] psAnnexB=null;
            if(!isAv1) {
                psAnnexB=BuildParameterSetsAnnexB(info.PrimaryHvcC,out nalLenSize);
                if(psAnnexB==null||nalLenSize<1||nalLenSize>4) {
                    reason="hvcC 參數集無效";
                    return false;
                }
            }

            int outW=info.GridOutW>0?info.GridOutW:info.Width;
            int outH=info.GridOutH>0?info.GridOutH:info.Height;
            int finalW=info.Rotation==90||info.Rotation==270?outH:outW;
            int finalH=info.Rotation==90||info.Rotation==270?outW:outH;
            bool needDownscale=edge>0&&Math.Max(outW,outH)>edge;
            int scaledW=outW,scaledH=outH;
            if(PhotoFit.Current!=null && edge>0 && edge==PhotoFit.Current.Edge &&
               Math.Max(outW,outH)<TallImagePolicy.LongImageAspectRatioThreshold*Math.Min(outW,outH)) {
                PhotoFit.Size(outW,outH,info.Rotation==90||info.Rotation==270?6:1,edge,out scaledW,out scaledH);
                needDownscale=scaledW<outW || scaledH<outH;
            } else if(needDownscale) {
                double scale=(double)edge/Math.Max(outW,outH);
                scaledW=Math.Max(1,(int)Math.Round(outW*scale));
                scaledH=Math.Max(1,(int)Math.Round(outH*scale));
            }
            int scaledFinalW=info.Rotation==90||info.Rotation==270?scaledH:scaledW;
            int scaledFinalH=info.Rotation==90||info.Rotation==270?scaledW:scaledH;
            var sourceProfile=GetColorContext(info.IccProfile);
            // Direct-to-final fused mode: write NV12/YUV420P tiles (1:1 or bilinear downscaled)
            // directly into the rotated source-space Pbgra32 buffer.
            bool directFused=true;
            bool limitedRange=info.HasNclx?!info.FullRange:isAv1;
            bool bt709=info.HasNclx&&info.MatrixCoefficients==1;

            bool tryCuvid=preferGpu&&(isAv1?(!av1CuvidDisabled&&codecAv1Cuvid!=IntPtr.Zero):(!cuvidDisabled&&codecCuvid!=IntPtr.Zero));
            bool tryD3d11=preferGpu&&(isAv1?(!av1D3d11Disabled&&codecAv1Native!=IntPtr.Zero):(!d3d11Disabled&&codecCpu!=IntPtr.Zero));
            byte[] decodedPixels=null;
            DecodeBackend usedBackend=DecodeBackend.Cpu;
            bool usedDirectFused=false;

            bool cpu=(isAv1?codecAv1Cpu:codecCpu)!=IntPtr.Zero;
            int mask=(tryCuvid?EngineSelector.Bit(DecodeBackend.Cuvid):0) |
                (tryD3d11?EngineSelector.Bit(DecodeBackend.D3d11va):0) | (cpu?EngineSelector.Bit(DecodeBackend.Cpu):0);
            bool adaptive=preferGpu && !FixedOrder && info.OrdinaryStill && (mask&(mask-1))!=0 && IsLocalWork(path);
            var first=LegacyFirst(mask);
            EngineSelector.Choice choice=null;
            bool cold=false;
            if(adaptive && diagnostic.HasValue) {
                if((mask&EngineSelector.Bit(diagnostic.Value))!=0)first=diagnostic.Value;
                adaptive=false;
            } else if(adaptive) {
                // A single foreground AVIF should not pay for a cold D3D device.
                // A later demand or the actual prefetch can initialize it.
                cold=isAv1 && cpu && codecAv1Cpu!=codecAv1Native && d3d11DevCtx==IntPtr.Zero &&
                    PdfSource.PriorityScope.Current==PdfSource.RenderPriority.Foreground &&
                    Interlocked.CompareExchange(ref servedColdAvif,1,0)==0;
                if(cold)first=DecodeBackend.Cpu;
                else {
                    if(isAv1 && tryD3d11)first=DecodeBackend.D3d11va;
                    int group=EngineSelector.Group(isAv1?EngineSelector.Format.Avif:EngineSelector.Format.Heic,
                        (long)outW*outH,(long)scaledW*scaledH,Owner.GridPreview);
                    // Avoid starting a second hardware stack for a short visit.
                    int expensive=EngineSelector.Bit(isAv1?DecodeBackend.Cuvid:DecodeBackend.D3d11va);
                    choice=EngineSelector.Local.Pick(group,mask,first,CanExplore,expensive);
                    first=choice.First;
                    Owner.EngineProbe=choice.Probe;
                }
            }
            bool coldDevice=first==DecodeBackend.D3d11va && d3d11DevCtx==IntPtr.Zero;
            bool completedFirst=false,softwareD3d=false;
            try {
                string lastError=null;
                for(int attempt=0;mask!=0;attempt++) {
                    ArchiveScope.Token.ThrowIfCancellationRequested();
                    var requested=attempt==0?first:LegacyFirst(mask);
                    mask&=~EngineSelector.Bit(requested);
                    if(requested==DecodeBackend.D3d11va && !EnsureD3d11Device())continue;
                    bool hwActive;
                    if(DecodeAllTiles(requested,isAv1,psAnnexB,nalLenSize,fileBytes,info.TileExtents,info.GridRows,
                        info.GridCols,outW,outH,scaledW,scaledH,info.Rotation,false,limitedRange,bt709,directFused,
                        out decodedPixels,out usedDirectFused,out hwActive,out lastError)) {
                        usedBackend=hwActive?requested:DecodeBackend.Cpu;
                        softwareD3d=requested==DecodeBackend.D3d11va && !hwActive;
                        completedFirst=attempt==0 && !softwareD3d;
                        if(usedBackend==DecodeBackend.Cuvid) {
                            if(isAv1)av1CuvidEverSucceeded=true; else cuvidEverSucceeded=true;
                        } else if(usedBackend==DecodeBackend.D3d11va) {
                            if(isAv1)av1D3d11EverSucceeded=true; else d3d11EverSucceeded=true;
                        }
                        break;
                    }
                    if(!adaptive)RecordLegacyFailure(requested,isAv1,lastError);
                }
                if(decodedPixels==null) {
                    reason="程序內 "+(isAv1?"AV1":"HEVC")+" 解碼失敗："+lastError;
                    return false;
                }
                long nvdecMs=decodeClock.ElapsedMilliseconds;

                int dispW,dispH;
                byte[] finalPixels;
                long scaleMs=0,postMs=0;

                if(usedDirectFused) {
                    // Source RGB is retained for the current display profile.
                    dispW=scaledFinalW;
                    dispH=scaledFinalH;
                    finalPixels=decodedPixels;
                } else {
                    var scaleClock=Stopwatch.StartNew();
                    int curW=outW,curH=outH;
                    byte[] curPixels=decodedPixels;
                    bool ownsBuffer=false;
                    if(needDownscale) {
                        int dstW=scaledW,dstH=scaledH;
                        curPixels=ScaleBgra(curPixels,curW,curH,dstW,dstH);
                        curW=dstW;
                        curH=dstH;
                        ownsBuffer=true;
                    }
                    scaleMs=scaleClock.ElapsedMilliseconds;

                    var colorClock=Stopwatch.StartNew();
                    dispW=curW; dispH=curH;
                    if(info.Rotation!=0) {
                        finalPixels=RotateAndConvertP3Unsafe(curPixels,curW,curH,info.Rotation,false,!ownsBuffer,out dispW,out dispH);
                    } else if(ownsBuffer) {
                        finalPixels=curPixels;
                    } else {
                        int exactBytes=checked(curW*curH*4);
                        finalPixels=new byte[exactBytes];
                        Buffer.BlockCopy(curPixels,0,finalPixels,0,exactBytes);
                    }
                    postMs=colorClock.ElapsedMilliseconds;
                }

                BitmapSource bmp; BitmapSource[] slices; int sliceHeight;
                try {
                    long cT0=Stopwatch.GetTimestamp();
                    TallImagePolicy.CreateBitmapsFromPbgra32(finalPixels,dispW,dispH,out bmp,out slices,out sliceHeight);
                    Interlocked.Add(ref profCreate,Stopwatch.GetTimestamp()-cT0);
                } finally {
                    if(usedDirectFused)ReturnPixels(finalPixels);
                }
                long decodeMs=decodeClock.ElapsedMilliseconds;
                Interlocked.Increment(ref profImages);
                Interlocked.Add(ref profTotal,decodeClock.ElapsedTicks);
                string engineLabel=isAv1 && usedBackend==DecodeBackend.Cpu && (softwareD3d || codecAv1Cpu==codecAv1Native)
                    ?"CPU / AV1":isAv1
                    ?(usedBackend==DecodeBackend.Cuvid?"GPU 常駐 / AV1 NVDEC":usedBackend==DecodeBackend.D3d11va?"GPU 常駐 / AV1 D3D11VA":"CPU 常駐 / dav1d")
                    :(usedBackend==DecodeBackend.Cuvid?"GPU 常駐 / NVDEC":usedBackend==DecodeBackend.D3d11va?"GPU 常駐 / D3D11VA":"FFmpeg 常駐 / HEVC");
                string fmtTag=isAv1?"AVIF":"HEIC";
                picture=new Picture {
                    Bitmap=bmp,Slices=slices,SliceHeight=sliceHeight,DecodedWidth=dispW,DecodedHeight=dispH,
                    SourceProfile=sourceProfile,
                    Width=finalW,
                    Height=finalH,
                    Orientation=1,
                    Engine=engineLabel,
                    Detail=I18n.F("{0} 程序內常駐解碼：{1}；{2} 分塊",fmtTag,engineLabel,info.TileExtents.Count)+(usedDirectFused?I18n.T("；單趟直寫"):"")+"\n"+
                        I18n.F("等待讀檔 {0} ms｜探測 {1} ms{2}｜解碼 {3} ms（NVDEC+直寫 {4}｜縮圖 {5}｜後處理 {6} ms）",readWaitMs,probeMs,probeCacheHit?I18n.T("（分析快取命中）"):"",decodeMs,nvdecMs,scaleMs,postMs),
                    Metrics=new DecodeMetrics {
                        ReadWaitMs=readWaitMs,
                        ProbeMs=probeMs,
                        DecodeMs=decodeMs,
                        ProbeCacheHit=probeCacheHit,
                        Engine=engineLabel,
                        Format=fmtTag
                    }
                };
                if(Owner!=null) {
                    Owner.HardwarePhoto=usedBackend!=DecodeBackend.Cpu;
                    Owner.HeicSample=!cold && !Owner.EngineProbe;
                    Owner.AvifSample=isAv1;
                }
                return true;
            } finally {
                if(choice!=null) {
                    bool abandoned=ArchiveScope.Token.IsCancellationRequested || YieldHardware || Owner.EngineConstrained ||
                        (completedFirst && (picture==null || coldDevice));
                    EngineSelector.Local.Finish(choice,completedFirst,abandoned,decodeClock.Elapsed.TotalMilliseconds);
                }
            }
        }

        public static bool TryReadThumbnail(string path,HeicContainerInfo info,out Picture picture) {
            return TryReadThumbnail(path,info,null,0,out picture);
        }

        public static bool TryReadThumbnail(string path,HeicContainerInfo info,byte[] preloadedBytes,long preReadMs,out Picture picture) {
            picture=null;
            if(info==null||info.ThumbnailExtent==null||(!info.ThumbnailIsAv1&&info.ThumbnailHvcC==null)||info.RequiresWic||info.IccProfile!=null)return false;
            if(!EnsureDlls())return false;
            var sw=Stopwatch.StartNew();
            byte[] rawTile;
            long readMs=preReadMs;
            try {
                var e=info.ThumbnailExtent;
                if(preloadedBytes!=null) {
                    if(e.Offset<0||e.Length<=0||e.Length>16*1024*1024||e.Offset+e.Length>preloadedBytes.Length)return false;
                    rawTile=new byte[e.Length];
                    Buffer.BlockCopy(preloadedBytes,(int)e.Offset,rawTile,0,(int)e.Length);
                } else {
                    using(var fs=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete,32768)) {
                        if(e.Offset<0||e.Length<=0||e.Length>16*1024*1024||e.Offset+e.Length>fs.Length)return false;
                        fs.Position=e.Offset;
                        rawTile=new byte[e.Length];
                        int pos=0;
                        while(pos<rawTile.Length) {
                            int n=fs.Read(rawTile,pos,rawTile.Length-pos);
                            if(n<=0)return false;
                            pos+=n;
                        }
                    }
                    readMs=sw.ElapsedMilliseconds;
                }
            } catch { return false; }
            sw.Restart();
            int nalLenSize=4;
            byte[] ps=null;
            if(!info.ThumbnailIsAv1) {
                ps=BuildParameterSetsAnnexB(info.ThumbnailHvcC,out nalLenSize);
                if(ps==null)return false;
            }

            byte[] bgra; string err;
            int tw=0,th=0;
            if(!DecodeSingleTile(false,info.ThumbnailIsAv1,ps,nalLenSize,rawTile,out bgra,out tw,out th,out err))return false;
            int rw=tw,rh=th;
            if(info.ThumbnailRotation!=0)
                bgra=RotateAndConvertP3Unsafe(bgra,tw,th,info.ThumbnailRotation,false,false,out rw,out rh);

            BitmapSource bmp=BitmapSource.Create(rw,rh,96,96,PixelFormats.Pbgra32,null,bgra,rw*4);
            bmp.Freeze();
            int mainW=info.Rotation==90||info.Rotation==270?info.Height:info.Width;
            int mainH=info.Rotation==90||info.Rotation==270?info.Width:info.Height;
            picture=new Picture {
                Bitmap=bmp,
                Width=mainW>0?mainW:rw,
                Height=mainH>0?mainH:rh,
                Orientation=1,
                Engine="HEIC 內嵌預覽",
                Detail="HEIC 內嵌縮圖快速預覽\n等待讀檔 "+readMs+" ms｜解碼 "+sw.ElapsedMilliseconds+" ms",
                Metrics=new DecodeMetrics { ReadWaitMs=readMs,DecodeMs=sw.ElapsedMilliseconds,UsedEmbeddedThumbnail=true,Engine="HEIC 內嵌預覽",Format="HEIC" }
            };
            return true;
        }

        static byte[] BuildParameterSetsAnnexB(byte[] hvcc,out int nalLengthSize) {
            nalLengthSize=4;
            if(hvcc==null||hvcc.Length<23)return null;
            nalLengthSize=(hvcc[21]&3)+1;
            int numArrays=hvcc[22];
            int p=23;
            using(var ms=new MemoryStream()) {
                for(int a=0;a<numArrays;a++) {
                    if(p+3>hvcc.Length)return null;
                    p++;
                    int numNalus=(hvcc[p]<<8)|hvcc[p+1];
                    p+=2;
                    for(int n=0;n<numNalus;n++) {
                        if(p+2>hvcc.Length)return null;
                        int len=(hvcc[p]<<8)|hvcc[p+1];
                        p+=2;
                        if(p+len>hvcc.Length)return null;
                        ms.WriteByte(0);ms.WriteByte(0);ms.WriteByte(0);ms.WriteByte(1);
                        ms.Write(hvcc,p,len);
                        p+=len;
                    }
                }
                return ms.ToArray();
            }
        }

        static int WriteTilePacketToBuffer(byte[] psAnnexB,int nalLenSize,byte[] fileBytes,long offset,long length,ref byte[] scratch) {
            int maxNeeded=psAnnexB.Length+(int)length+64;
            if(scratch.Length<maxNeeded)scratch=new byte[Math.Max(maxNeeded,scratch.Length*2)];
            Buffer.BlockCopy(psAnnexB,0,scratch,0,psAnnexB.Length);
            int dst=psAnnexB.Length;
            int p=(int)offset;
            int end=(int)(offset+length);
            while(p+nalLenSize<=end) {
                int naluLen=0;
                for(int k=0;k<nalLenSize;k++)naluLen=(naluLen<<8)|fileBytes[p+k];
                p+=nalLenSize;
                if(naluLen<=0||p+naluLen>end)break;
                if(dst+4+naluLen>scratch.Length) {
                    byte[] grown=new byte[Math.Max(dst+4+naluLen,scratch.Length*2)];
                    Buffer.BlockCopy(scratch,0,grown,0,dst);
                    scratch=grown;
                }
                scratch[dst]=0;scratch[dst+1]=0;scratch[dst+2]=0;scratch[dst+3]=1;
                dst+=4;
                Buffer.BlockCopy(fileBytes,p,scratch,dst,naluLen);
                dst+=naluLen;
                p+=naluLen;
            }
            return dst;
        }

        static bool DecodeAllTiles(DecodeBackend backend,bool isAv1,byte[] psAnnexB,int nalLenSize,byte[] fileBytes,List<HeicExtent> extents,int rows,int cols,int outW,int outH,int scaledW,int scaledH,int rotation,bool convertP3,bool limitedRange,bool bt709,bool allowDirectFused,out byte[] resultPixels,out bool usedDirectFused,out bool hwFrameObserved,out string error) {
            resultPixels=null; usedDirectFused=false; hwFrameObserved=false; error=null;
            var tracker=new TileWork();
            byte[] outputBuf=null;
            bool directActive=false;
            HeicAdmission.Request admission=null;
            DecoderSlot slot=null;
            bool success=false,complete=false;
            bool wantGpu=backend!=DecodeBackend.Cpu;
            bool sawD3d11=false;
            try {
                if(wantGpu) {
                    long room=HeicDeviceRoom.Free(backend==DecodeBackend.Cuvid);
                    long pixels=(long)outW*outH/Math.Max(1,extents.Count);
                    // One untiled 3840x2400 frame costs about 210 MiB per
                    // extra CUVID session here. Estimate from the coded tile,
                    // not the final thumbnail size or the entire tiled canvas.
                    long workspace=pixels>long.MaxValue/24?long.MaxValue:pixels*24;
                    var owner=Owner;
                    Func<bool> promoted=owner==null?null:(Func<bool>)(()=>owner.Subscriber!=null);
                    long gT0=Stopwatch.GetTimestamp();
                    admission=hardwareGate.Enter((int)PdfSource.PriorityScope.Current,promoted,ResourceMode,
                        WorkerCeiling>0?WorkerCeiling:Environment.ProcessorCount,YieldHardware,room,workspace,ArchiveScope.Token,
                        owner!=null && owner.EngineProbe);
                    if(admission.Waiting)Interlocked.Add(ref profGateWait,Stopwatch.GetTimestamp()-gT0);
                    if(admission.Tight && owner!=null)owner.EngineConstrained=true;
                    slot=Borrow(backend,isAv1);
                    admission.Aggressive=owner!=null&&owner.ExtraGpu;
                } else {
                    if(threadSlot==null)threadSlot=new DecoderSlot();
                    slot=threadSlot;
                }
                int hintW=(rows==1&&cols==1)?outW:0;
                int hintH=(rows==1&&cols==1)?outH:0;
                long openStart=Stopwatch.GetTimestamp();
                slot.EnsureCodec(backend,isAv1,hintW,hintH);
                Interlocked.Add(ref profOpen,Stopwatch.GetTimestamp()-openStart);
                // A borrowed hardware slot is either new or was already drained
                // and flushed on return. CPU slots also serve the thumbnail path.
                if(!wantGpu)FlushMeasured(slot.Ctx);

                int turns=((rotation/90)%4+4)%4;
                int finalW=(turns%2==1)?scaledH:scaledW;
                int finalH=(turns%2==1)?scaledW:scaledH;
                int totalTiles=extents.Count;
                int received=0;
                int tileW=0,tileH=0;

                Action<IntPtr> consumeFrame=delegate(IntPtr framePtr) {
                    if(received>=totalTiles)return;
                    int fw=Marshal.ReadInt32(framePtr,104);
                    int fh=Marshal.ReadInt32(framePtr,108);
                    int fmt=Marshal.ReadInt32(framePtr,116);
                    if(fw<=0||fh<=0||fw>16384||fh>16384||fmt<0)throw new InvalidDataException("解碼影格尺寸或格式無效");

                    bool isNv12=(fmt==pixFmtNv12);
                    bool isYuv420=(fmt==pixFmtYuv420p||fmt==pixFmtYuvj420p);

                    if(tileW==0) {
                        tileW=fw; tileH=fh;
                        directActive=allowDirectFused&&(isNv12||isYuv420);
                        outputBuf=directActive?RentPixels(checked(finalW*finalH*4)):slot.EnsureCanvas(checked(outW*outH*4));
                    }

                    int r=received/cols;
                    int c=received%cols;
                    int tx=c*tileW;
                    int ty=r*tileH;
                    int copyW=Math.Min(fw,outW-tx);
                    int copyH=Math.Min(fh,outH-ty);
                    received++;
                    Interlocked.Increment(ref profFrames);
                    if(copyW<=0||copyH<=0)return;

                    if(directActive) {
                        if(!(isNv12||isYuv420))throw new InvalidDataException("HEIC 分塊像素格式不一致");
                        IntPtr holder=slot.RentFrame();
                        av_frame_move_ref(holder,framePtr);
                        IntPtr yPtr=Marshal.ReadIntPtr(holder,0);
                        IntPtr uPtr=Marshal.ReadIntPtr(holder,IntPtr.Size);
                        IntPtr vPtr=isNv12?IntPtr.Zero:Marshal.ReadIntPtr(holder,2*IntPtr.Size);
                        int yS=Marshal.ReadInt32(holder,64),uS=Marshal.ReadInt32(holder,68),vS=isNv12?0:Marshal.ReadInt32(holder,72);
                        bool tileLimited=limitedRange&&(fmt!=pixFmtYuvj420p);
                        // For single-frame high-res images (e.g. non-tiled 4K AVIF), split YUV blit across 4 parallel bands!
                        if(totalTiles==1&&scaledW==outW&&scaledH==outH&&copyH>=512) {
                            int bands=4;
                            int bandH=((copyH/bands)+1)&~1;
                            var sharedRef=new SharedFrameRef { Holder=holder,Slot=slot,Remaining=bands };
                            for(int b=0;b<bands;b++) {
                                int yStart=b*bandH;
                                int yCount=(b==bands-1)?(copyH-yStart):Math.Min(bandH,copyH-yStart);
                                if(yCount<=0) {
                                    if(Interlocked.Decrement(ref sharedRef.Remaining)==0) { av_frame_unref(holder); slot.ReturnFrame(holder); }
                                    continue;
                                }
                                var job=new TileJob {
                                    Shared=sharedRef,Tracker=tracker,Dst=outputBuf,
                                    Y=IntPtr.Add(yPtr,yStart*yS),U=IntPtr.Add(uPtr,(yStart>>1)*uS),
                                    V=isNv12?IntPtr.Zero:IntPtr.Add(vPtr,(yStart>>1)*vS),
                                    YS=yS,US=uS,VS=vS,Nv12=isNv12,CopyW=copyW,CopyH=yCount,Tx=tx,Ty=ty+yStart,
                                    OutW=outW,OutH=outH,ScaledW=scaledW,ScaledH=scaledH,FinalW=finalW,Turns=turns,P3=convertP3,Limited=tileLimited,Bt709=bt709
                                };
                                Interlocked.Increment(ref tracker.Outstanding);
                                QueueTile(job);
                            }
                            return;
                        }
                        var singleJob=new TileJob {
                            Holder=holder,Slot=slot,Tracker=tracker,Dst=outputBuf,
                            Y=yPtr,U=uPtr,V=vPtr,YS=yS,US=uS,VS=vS,
                            Nv12=isNv12,CopyW=copyW,CopyH=copyH,Tx=tx,Ty=ty,OutW=outW,OutH=outH,ScaledW=scaledW,ScaledH=scaledH,FinalW=finalW,Turns=turns,P3=convertP3,Limited=tileLimited,Bt709=bt709
                        };
                        Interlocked.Increment(ref tracker.Outstanding);
                        QueueTile(singleJob);
                        return;
                    }

                    // Fallback sws_scale path (e.g. 10-bit P010LE or downscale mode using reusable canvas).
                    IntPtr[] srcData=new IntPtr[4];
                    int[] srcStride=new int[4];
                    for(int i=0;i<4;i++) {
                        srcData[i]=Marshal.ReadIntPtr(framePtr,i*IntPtr.Size);
                        srcStride[i]=Marshal.ReadInt32(framePtr,64+i*4);
                    }
                    IntPtr sws=slot.GetSws(fw,fh,fmt);
                    if(sws==IntPtr.Zero)throw new InvalidOperationException("無法建立色彩轉換器 (fmt="+fmt+")");
                    byte[] scratch=slot.EnsureTileScratch(checked(fw*fh*4));
                    GCHandle pin=GCHandle.Alloc(scratch,GCHandleType.Pinned);
                    try {
                        sws_scale(sws,srcData,srcStride,0,fh,
                            new IntPtr[]{pin.AddrOfPinnedObject(),IntPtr.Zero,IntPtr.Zero,IntPtr.Zero},
                            new int[]{fw*4,0,0,0});
                    } finally { pin.Free(); }
                    int copyBytes=copyW*4,tStride=fw*4,outStride=outW*4;
                    for(int y=0;y<copyH;y++)
                        Buffer.BlockCopy(scratch,y*tStride,outputBuf,(ty+y)*outStride+tx*4,copyBytes);
                };

                for(int i=0;i<totalTiles;i++) {
                    var ext=extents[i];
                    if(ext.Offset<0||ext.Length<=0||ext.Offset+ext.Length>fileBytes.Length)
                        throw new InvalidDataException("HEIC 分塊範圍無效");
                    long pT0=Stopwatch.GetTimestamp();
                    av_packet_unref(slot.Pkt);
                    if(isAv1) {
                        int pktLen=(int)ext.Length;
                        if(av_new_packet(slot.Pkt,pktLen)<0)throw new OutOfMemoryException("無法配置封包記憶體");
                        Marshal.Copy(fileBytes,(int)ext.Offset,Marshal.ReadIntPtr(slot.Pkt,24),pktLen);
                    } else {
                        int pktLen=WriteTilePacketToBuffer(psAnnexB,nalLenSize,fileBytes,ext.Offset,ext.Length,ref slot.PktScratch);
                        if(av_new_packet(slot.Pkt,pktLen)<0)throw new OutOfMemoryException("無法配置封包記憶體");
                        IntPtr dataPtr=Marshal.ReadIntPtr(slot.Pkt,24);
                        Marshal.Copy(slot.PktScratch,0,dataPtr,pktLen);
                    }
                    long sT0=Stopwatch.GetTimestamp();
                    int sendRc=avcodec_send_packet(slot.Ctx,slot.Pkt);
                    av_packet_unref(slot.Pkt);
                    long sT1=Stopwatch.GetTimestamp();
                    Interlocked.Add(ref profPacket,sT0-pT0);
                    Interlocked.Add(ref profSend,sT1-sT0);
                    if(sendRc<0&&sendRc!=AVERROR_EAGAIN)throw new InvalidOperationException("送出封包失敗 (rc="+sendRc+")");

                    while(true) {
                        long rT0=Stopwatch.GetTimestamp();
                        int recRc=avcodec_receive_frame(slot.Ctx,slot.Frame);
                        Interlocked.Add(ref profRecv,Stopwatch.GetTimestamp()-rT0);
                        if(recRc==0) {
                            IntPtr srcFrame=slot.Frame;
                            if(backend==DecodeBackend.D3d11va&&Marshal.ReadInt32(slot.Frame,116)==pixFmtD3d11) {
                                av_frame_unref(slot.SwFrame);
                                int tr=TransferMeasured(slot);
                                if(tr<0)throw new InvalidOperationException("D3D11VA 影格回傳失敗 (rc="+tr+")");
                                sawD3d11=true;
                                srcFrame=slot.SwFrame;
                            }
                            consumeFrame(srcFrame);
                            av_frame_unref(slot.Frame);
                            if(srcFrame==slot.SwFrame)av_frame_unref(slot.SwFrame);
                        } else if(recRc==AVERROR_EAGAIN||recRc==AVERROR_EOF) {
                            break;
                        } else {
                            throw new InvalidOperationException("接收影格失敗 (rc="+recRc+")");
                        }
                    }
                }

                // Drain remaining pipelined frames
                long drainStart=Stopwatch.GetTimestamp();
                avcodec_send_packet(slot.Ctx,IntPtr.Zero);
                Interlocked.Add(ref profDrain,Stopwatch.GetTimestamp()-drainStart);
                while(true) {
                    long rT0=Stopwatch.GetTimestamp();
                    int recRc=avcodec_receive_frame(slot.Ctx,slot.Frame);
                    Interlocked.Add(ref profRecv,Stopwatch.GetTimestamp()-rT0);
                    if(recRc==0) {
                        IntPtr srcFrame=slot.Frame;
                        if(backend==DecodeBackend.D3d11va&&Marshal.ReadInt32(slot.Frame,116)==pixFmtD3d11) {
                            av_frame_unref(slot.SwFrame);
                            int tr=TransferMeasured(slot);
                            if(tr<0)throw new InvalidOperationException("D3D11VA 影格回傳失敗 (rc="+tr+")");
                            sawD3d11=true;
                            srcFrame=slot.SwFrame;
                        }
                        consumeFrame(srcFrame);
                        av_frame_unref(slot.Frame);
                        if(srcFrame==slot.SwFrame)av_frame_unref(slot.SwFrame);
                    } else break;
                }
                FlushMeasured(slot.Ctx);

                long wT0=Stopwatch.GetTimestamp();
                tracker.WaitAll();
                Interlocked.Add(ref profTail,Stopwatch.GetTimestamp()-wT0);
                if(tracker.Error!=null)throw new InvalidOperationException("分塊色彩轉換失敗："+tracker.Error.Message,tracker.Error);
                if(received!=totalTiles) {
                    error="分塊數量不足 ("+received+"/"+totalTiles+")";
                    if(directActive)ReturnPixels(outputBuf);
                    return false;
                }
                resultPixels=outputBuf;
                usedDirectFused=directActive;
                hwFrameObserved=(backend==DecodeBackend.Cuvid)||sawD3d11;
                complete=true;
                success=hwFrameObserved;
                if(wantGpu&&!directActive)slot.ReusableCanvas=null;
                return true;
            } catch(Exception ex) {
                tracker.WaitAll();
                if(directActive)ReturnPixels(outputBuf);
                if(ex is OperationCanceledException)throw;
                error=ex.GetBaseException().Message;
                return false;
            } finally {
                if(admission!=null) {
                    // A D3D11 decoder may supply software frames. Reuse a
                    // healthy decoder, but never train GPU throughput on them.
                    try {if(slot!=null)PutBack(slot,complete&&!admission.Tight,admission.Tight?0:HardwareLimit);}
                    finally {hardwareGate.Leave(admission,success,!complete);}
                }
            }
        }

        static int TransferMeasured(DecoderSlot slot) {
            long start=Stopwatch.GetTimestamp();
            int rc=av_hwframe_transfer_data(slot.SwFrame,slot.Frame,0);
            Interlocked.Add(ref profTransfer,Stopwatch.GetTimestamp()-start);
            return rc;
        }
        static void FlushMeasured(IntPtr ctx) {
            long start=Stopwatch.GetTimestamp();
            avcodec_flush_buffers(ctx);
            Interlocked.Add(ref profFlush,Stopwatch.GetTimestamp()-start);
        }

        sealed class TileWork {
            public int Outstanding=1;
            public Exception Error;
            readonly ManualResetEventSlim done=new ManualResetEventSlim(false);
            bool producerDone;
            public void Finish() { if(Interlocked.Decrement(ref Outstanding)==0)done.Set(); }
            public void WaitAll() {
                if(!producerDone) { producerDone=true; Finish(); }
                done.Wait();
            }
        }

        sealed class SharedFrameRef {
            public IntPtr Holder;
            public DecoderSlot Slot;
            public int Remaining;
        }

        sealed class TileJob {
            public IntPtr Holder,Y,U,V;
            public DecoderSlot Slot;
            public SharedFrameRef Shared;
            public TileWork Tracker;
            public byte[] Dst;
            public int YS,US,VS,CopyW,CopyH,Tx,Ty,OutW,OutH,ScaledW,ScaledH,FinalW,Turns;
            public bool Nv12,P3,Limited,Bt709;
        }

        static void QueueTile(TileJob job) {
            try {if(ThreadPool.UnsafeQueueUserWorkItem(RunTileJob,job))return;}
            catch(Exception) { /* Complete the job here or WaitAll could block forever. */ }
            RunTileJob(job);
        }

        static readonly WaitCallback RunTileJob=delegate(object state) {
            var job=(TileJob)state;
            long t0=Stopwatch.GetTimestamp();
            try {
                if(job.Tracker.Error==null) {
                    if(job.ScaledW==job.OutW&&job.ScaledH==job.OutH)
                        BlitYuvTile(job.Y,job.YS,job.U,job.US,job.V,job.VS,job.Nv12,job.CopyW,job.CopyH,job.Tx,job.Ty,job.OutW,job.OutH,job.FinalW,job.Turns,job.P3,job.Limited,job.Bt709,job.Dst);
                    else
                        BlitYuvTileScaled(job.Y,job.YS,job.U,job.US,job.V,job.VS,job.Nv12,job.CopyW,job.CopyH,job.Tx,job.Ty,job.OutW,job.OutH,job.ScaledW,job.ScaledH,job.FinalW,job.Turns,job.P3,job.Limited,job.Bt709,job.Dst);
                }
            } catch(Exception ex) {
                job.Tracker.Error=ex;
            } finally {
                if(job.Shared!=null) {
                    if(Interlocked.Decrement(ref job.Shared.Remaining)==0) {
                        av_frame_unref(job.Shared.Holder);
                        job.Shared.Slot.ReturnFrame(job.Shared.Holder);
                    }
                } else {
                    av_frame_unref(job.Holder);
                    job.Slot.ReturnFrame(job.Holder);
                }
                Interlocked.Add(ref profBlit,Stopwatch.GetTimestamp()-t0);
                job.Tracker.Finish();
            }
        };

        // Pooled final pixel buffers: BitmapSource.Create copies the pixels, so the managed buffer can be reused
        // instead of allocating a fresh 48 MB LOH array per photo.
        const int PoolMax=4;
        static readonly object poolGate=new object();
        static readonly List<byte[]> pixelPool=new List<byte[]>();
        static readonly List<WeakReference> canvases=new List<WeakReference>();
        static volatile bool suspendScratch;
        static long lastScratch;
        // Existing resource sampler only. No additional timer or forced GC.
        internal static void SampleScratch(bool suspend,long now,int graceSeconds) {
            suspendScratch=suspend;
            TrimHardware(suspend,now,graceSeconds*Stopwatch.Frequency);
            lock(poolGate) {
                if(!suspend && now-lastScratch<graceSeconds*Stopwatch.Frequency)return;
                pixelPool.Clear();
                foreach(var weak in canvases) {
                    var slot=weak.Target as DecoderSlot;
                    if(slot!=null)slot.ReusableCanvas=null;
                }
                canvases.Clear();
            }
        }
        internal static byte[] RentPixels(int bytes) {
            lock(poolGate) {
                for(int i=pixelPool.Count-1;i>=0;i--) {
                    byte[] b=pixelPool[i];
                    if(b.Length>=bytes&&b.Length<=bytes+bytes/4) { pixelPool.RemoveAt(i);lastScratch=Stopwatch.GetTimestamp();return b; }
                }
            }
            return new byte[bytes];
        }
        internal static void ReturnPixels(byte[] buffer) {
            if(buffer==null || buffer.Length>TallImagePolicy.MaxPoolBufferBytes)return;
            lock(poolGate) {
                if(suspendScratch)return;
                lastScratch=Stopwatch.GetTimestamp();
                if(pixelPool.Count>=PoolMax)pixelPool.RemoveAt(0);
                pixelPool.Add(buffer);
            }
        }

        const int RawBias=512;
        const int EncBias=1024;
        static readonly byte[] Clamp8=BuildClamp8();
        static readonly int[] LinFromRaw=BuildLinFromRaw();
        static readonly byte[] EncClamp=BuildEncClamp();
        static byte[] BuildClamp8() {
            var t=new byte[1280];
            for(int i=0;i<t.Length;i++) { int v=i-RawBias; t[i]=(byte)(v<0?0:v>255?255:v); }
            return t;
        }
        static int[] BuildLinFromRaw() {
            var t=new int[1280];
            for(int i=0;i<t.Length;i++) { int v=i-RawBias; t[i]=LinearLut[v<0?0:v>255?255:v]; }
            return t;
        }
        static byte[] BuildEncClamp() {
            var t=new byte[EncBias+6144];
            for(int i=0;i<t.Length;i++) { int v=i-EncBias; t[i]=EncodeLut[v<0?0:v>4096?4096:v]; }
            return t;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static unsafe uint YuvP3Pixel(int yy,int rOff,int gOff,int bOff,int* lin,byte* enc) {
            int lr=lin[yy+rOff+RawBias],lg=lin[yy-gOff+RawBias],lb=lin[yy+bOff+RawBias];
            uint nr=enc[((20069*lr-3685*lg+8192)>>14)+EncBias];
            uint ng=enc[((-689*lr+17073*lg+8192)>>14)+EncBias];
            uint nb=enc[((-322*lr-1288*lg+17994*lb+8192)>>14)+EncBias];
            return 0xFF000000u|(nr<<16)|(ng<<8)|nb;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static unsafe uint YuvSrgbPixel(int yy,int rOff,int gOff,int bOff,byte* clamp) {
            return 0xFF000000u|((uint)clamp[yy+rOff+RawBias]<<16)|((uint)clamp[yy-gOff+RawBias]<<8)|clamp[yy+bOff+RawBias];
        }

        // Fused single-pass NV12/YUV420P -> (Full/Limited, BT.601/BT.709) RGB -> Display P3->sRGB -> rotated Pbgra32.
        // For 90/270 degree rotations the source is walked column-pair-major so destination writes stay sequential.
        static unsafe void BlitYuvTile(
            IntPtr yPlanePtr,int yStride,IntPtr uPlanePtr,int uStride,IntPtr vPlanePtr,int vStride,bool isNv12,
            int copyW,int copyH,int tx,int ty,int outW,int outH,int finalW,int turns,bool convertP3,bool limitedRange,bool bt709,byte[] dst) {
            byte* yBase=(byte*)yPlanePtr.ToPointer();
            byte* uBase=(byte*)uPlanePtr.ToPointer();
            byte* vBase=isNv12?null:(byte*)vPlanePtr.ToPointer();
            int cRV,cGU,cGV,cBU;
            if(bt709) {
                if(limitedRange) { cRV=29372; cGU=3493; cGV=8732; cBU=34610; }
                else { cRV=25802; cGU=3069; cGV=7670; cBU=30402; }
            } else {
                if(limitedRange) { cRV=26149; cGU=6419; cGV=13320; cBU=33050; }
                else { cRV=22970; cGU=5638; cGV=11700; cBU=29032; }
            }
            int[] yLutArr=limitedRange?YLimitedLut:YFullLut;

            int stepX,stepY,origin;
            if(turns==0) { stepX=1; stepY=finalW; origin=0; }
            else if(turns==1) { stepX=finalW; stepY=-1; origin=outH-1; }
            else if(turns==2) { stepX=-1; stepY=-finalW; origin=(outH-1)*finalW+outW-1; }
            else { stepX=-finalW; stepY=1; origin=(outW-1)*finalW; }
            bool columnMajor=(turns&1)==1;
            int fullX=copyW>>1,fullY=copyH>>1;
            int blocksX=(copyW+1)>>1,blocksY=(copyH+1)>>1;
            int outerFull=columnMajor?fullX:fullY,innerFull=columnMajor?fullY:fullX;

            fixed(byte* dstBytes=dst)
            fixed(int* yLut=yLutArr)
            fixed(int* lin=LinFromRaw)
            fixed(byte* clamp=Clamp8)
            fixed(byte* enc=EncClamp) {
                uint* d=(uint*)dstBytes;
                int baseOff=origin+tx*stepX+ty*stepY;
                int outerStep=columnMajor?(stepX<<1):(stepY<<1);
                int innerStep=columnMajor?(stepY<<1):(stepX<<1);
                int stepXY=stepX+stepY;

                // Fast path: full 2x2 blocks (zero boundary checks in the hot loop).
                if(convertP3) {
                    for(int o=0;o<outerFull;o++) {
                        uint* p=d+baseOff+o*outerStep;
                        for(int n=0;n<innerFull;n++,p+=innerStep) {
                            int bx=columnMajor?o:n,by=columnMajor?n:o;
                            int cU,cV;
                            if(isNv12) {
                                byte* uv=uBase+by*uStride+(bx<<1);
                                cU=uv[0]-128; cV=uv[1]-128;
                            } else {
                                cU=uBase[by*uStride+bx]-128;
                                cV=vBase[by*vStride+bx]-128;
                            }
                            int rOff=(cRV*cV+8192)>>14;
                            int gOff=(cGU*cU+cGV*cV+8192)>>14;
                            int bOff=(cBU*cU+8192)>>14;
                            byte* y0=yBase+(by<<1)*yStride+(bx<<1);
                            byte* y1=y0+yStride;
                            p[0]=YuvP3Pixel(yLut[y0[0]],rOff,gOff,bOff,lin,enc);
                            p[stepX]=YuvP3Pixel(yLut[y0[1]],rOff,gOff,bOff,lin,enc);
                            p[stepY]=YuvP3Pixel(yLut[y1[0]],rOff,gOff,bOff,lin,enc);
                            p[stepXY]=YuvP3Pixel(yLut[y1[1]],rOff,gOff,bOff,lin,enc);
                        }
                    }
                } else {
                    for(int o=0;o<outerFull;o++) {
                        uint* p=d+baseOff+o*outerStep;
                        for(int n=0;n<innerFull;n++,p+=innerStep) {
                            int bx=columnMajor?o:n,by=columnMajor?n:o;
                            int cU,cV;
                            if(isNv12) {
                                byte* uv=uBase+by*uStride+(bx<<1);
                                cU=uv[0]-128; cV=uv[1]-128;
                            } else {
                                cU=uBase[by*uStride+bx]-128;
                                cV=vBase[by*vStride+bx]-128;
                            }
                            int rOff=(cRV*cV+8192)>>14;
                            int gOff=(cGU*cU+cGV*cV+8192)>>14;
                            int bOff=(cBU*cU+8192)>>14;
                            byte* y0=yBase+(by<<1)*yStride+(bx<<1);
                            byte* y1=y0+yStride;
                            p[0]=YuvSrgbPixel(yLut[y0[0]],rOff,gOff,bOff,clamp);
                            p[stepX]=YuvSrgbPixel(yLut[y0[1]],rOff,gOff,bOff,clamp);
                            p[stepY]=YuvSrgbPixel(yLut[y1[0]],rOff,gOff,bOff,clamp);
                            p[stepXY]=YuvSrgbPixel(yLut[y1[1]],rOff,gOff,bOff,clamp);
                        }
                    }
                }

                // Odd-dimension remainder edges (rare: only if copyW or copyH is odd).
                if((copyW&1)!=0||(copyH&1)!=0) {
                    for(int by=0;by<blocksY;by++) {
                        int bxStart=(by<fullY)?fullX:0;
                        int y=by<<1;
                        bool hasDown=y+1<copyH;
                        for(int bx=bxStart;bx<blocksX;bx++) {
                            int x=bx<<1;
                            bool hasRight=x+1<copyW;
                            int cU,cV;
                            if(isNv12) {
                                byte* uv=uBase+by*uStride+(bx<<1);
                                cU=uv[0]-128; cV=uv[1]-128;
                            } else {
                                cU=uBase[by*uStride+bx]-128;
                                cV=vBase[by*vStride+bx]-128;
                            }
                            int rOff=(cRV*cV+8192)>>14;
                            int gOff=(cGU*cU+cGV*cV+8192)>>14;
                            int bOff=(cBU*cU+8192)>>14;
                            byte* y0=yBase+y*yStride+x;
                            uint* p=d+baseOff+x*stepX+y*stepY;
                            p[0]=convertP3?YuvP3Pixel(yLut[y0[0]],rOff,gOff,bOff,lin,enc):YuvSrgbPixel(yLut[y0[0]],rOff,gOff,bOff,clamp);
                            if(hasRight)p[stepX]=convertP3?YuvP3Pixel(yLut[y0[1]],rOff,gOff,bOff,lin,enc):YuvSrgbPixel(yLut[y0[1]],rOff,gOff,bOff,clamp);
                            if(hasDown) {
                                byte* y1=y0+yStride;
                                p[stepY]=convertP3?YuvP3Pixel(yLut[y1[0]],rOff,gOff,bOff,lin,enc):YuvSrgbPixel(yLut[y1[0]],rOff,gOff,bOff,clamp);
                                if(hasRight)p[stepXY]=convertP3?YuvP3Pixel(yLut[y1[1]],rOff,gOff,bOff,lin,enc):YuvSrgbPixel(yLut[y1[1]],rOff,gOff,bOff,clamp);
                            }
                        }
                    }
                }
            }
        }

        // Direct parallel downscale (box/area filter for ratio > 1.5x, bilinear otherwise)
        // from NV12/YUV420P tile -> rotated & P3-converted Pbgra32.
        static unsafe void BlitYuvTileScaled(
            IntPtr yPlanePtr,int yStride,IntPtr uPlanePtr,int uStride,IntPtr vPlanePtr,int vStride,bool isNv12,
            int copyW,int copyH,int tx,int ty,int outW,int outH,int scaledW,int scaledH,int finalW,int turns,bool convertP3,bool limitedRange,bool bt709,byte[] dst) {
            long denX=2L*scaledW,denY=2L*scaledH;
            int dxStart=(int)((long)tx*scaledW/outW);
            while(dxStart>0&&(((long)(2*(dxStart-1)+1)*outW)/denX)>=tx)dxStart--;
            while(dxStart<scaledW&&(((long)(2*dxStart+1)*outW)/denX)<tx)dxStart++;
            int dxEnd=Math.Min(scaledW,(int)((long)(tx+copyW)*scaledW/outW)+1);
            while(dxEnd>dxStart&&(((long)(2*(dxEnd-1)+1)*outW)/denX)>=tx+copyW)dxEnd--;
            while(dxEnd<scaledW&&(((long)(2*dxEnd+1)*outW)/denX)<tx+copyW)dxEnd++;

            int dyStart=(int)((long)ty*scaledH/outH);
            while(dyStart>0&&(((long)(2*(dyStart-1)+1)*outH)/denY)>=ty)dyStart--;
            while(dyStart<scaledH&&(((long)(2*dyStart+1)*outH)/denY)<ty)dyStart++;
            int dyEnd=Math.Min(scaledH,(int)((long)(ty+copyH)*scaledH/outH)+1);
            while(dyEnd>dyStart&&(((long)(2*(dyEnd-1)+1)*outH)/denY)>=ty+copyH)dyEnd--;
            while(dyEnd<scaledH&&(((long)(2*dyEnd+1)*outH)/denY)<ty+copyH)dyEnd++;

            int nx=dxEnd-dxStart,ny=dyEnd-dyStart;
            if(nx<=0||ny<=0)return;

            int cRV,cGU,cGV,cBU;
            if(bt709) {
                if(limitedRange) { cRV=29372; cGU=3493; cGV=8732; cBU=34610; }
                else { cRV=25802; cGU=3069; cGV=7670; cBU=30402; }
            } else {
                if(limitedRange) { cRV=26149; cGU=6419; cGV=13320; cBU=33050; }
                else { cRV=22970; cGU=5638; cGV=11700; cBU=29032; }
            }
            int[] yLutArr=limitedRange?YLimitedLut:YFullLut;

            double ratioX=(double)outW/scaledW,ratioY=(double)outH/scaledH;
            bool useBox=ratioX>=2.0||ratioY>=2.0;

            byte* yBase=(byte*)yPlanePtr.ToPointer();
            byte* uBase=(byte*)uPlanePtr.ToPointer();
            byte* vBase=isNv12?null:(byte*)vPlanePtr.ToPointer();
            int stepX,stepY,origin;
            if(turns==0) { stepX=1; stepY=finalW; origin=0; }
            else if(turns==1) { stepX=finalW; stepY=-1; origin=scaledH-1; }
            else if(turns==2) { stepX=-1; stepY=-finalW; origin=(scaledH-1)*finalW+scaledW-1; }
            else { stepX=-finalW; stepY=1; origin=(scaledW-1)*finalW; }
            bool columnMajor=(turns&1)==1;
            int maxX=copyW-1,maxY=copyH-1;

            if(useBox) {
                int[] bx0=new int[nx],bx1=new int[nx],bcx=new int[nx];
                int[] by0=new int[ny],by1=new int[ny],bcy=new int[ny];
                for(int i=0;i<nx;i++) {
                    int s0=(int)Math.Floor((dxStart+i)*ratioX)-tx;
                    int s1=(int)Math.Ceiling((dxStart+i+1)*ratioX)-tx;
                    if(s0<0)s0=0; if(s0>maxX)s0=maxX;
                    if(s1<=s0)s1=s0+1; if(s1>copyW)s1=copyW;
                    bx0[i]=s0; bx1[i]=s1; bcx[i]=((s0+s1)>>1)>>1;
                }
                for(int j=0;j<ny;j++) {
                    int s0=(int)Math.Floor((dyStart+j)*ratioY)-ty;
                    int s1=(int)Math.Ceiling((dyStart+j+1)*ratioY)-ty;
                    if(s0<0)s0=0; if(s0>maxY)s0=maxY;
                    if(s1<=s0)s1=s0+1; if(s1>copyH)s1=copyH;
                    by0[j]=s0; by1[j]=s1; bcy[j]=((s0+s1)>>1)>>1;
                }
                fixed(byte* dstBytes=dst)
                fixed(int* yLut=yLutArr)
                fixed(int* lin=LinFromRaw)
                fixed(byte* clamp=Clamp8)
                fixed(byte* enc=EncClamp)
                fixed(int* pX0=bx0) fixed(int* pX1=bx1) fixed(int* pCx=bcx)
                fixed(int* pY0=by0) fixed(int* pY1=by1) fixed(int* pCy=bcy) {
                    uint* d=(uint*)dstBytes;
                    int baseOff=origin+dxStart*stepX+dyStart*stepY;
                    if(columnMajor) {
                        for(int i=0;i<nx;i++) {
                            int x0=pX0[i],x1=pX1[i],cx=pCx[i],wCount=x1-x0;
                            uint* p=d+baseOff+i*stepX;
                            for(int j=0;j<ny;j++,p+=stepY) {
                                int y0=pY0[j],y1=pY1[j],cy=pCy[j];
                                int sum=0;
                                for(int sy=y0;sy<y1;sy++) {
                                    byte* yr=yBase+sy*yStride;
                                    for(int sx=x0;sx<x1;sx++) sum+=yr[sx];
                                }
                                int yy=yLut[(sum+((wCount*(y1-y0))>>1))/(wCount*(y1-y0))];
                                int cU,cV;
                                if(isNv12) { byte* uv=uBase+cy*uStride+(cx<<1); cU=uv[0]-128; cV=uv[1]-128; }
                                else { cU=uBase[cy*uStride+cx]-128; cV=vBase[cy*vStride+cx]-128; }
                                int rOff=(cRV*cV+8192)>>14,gOff=(cGU*cU+cGV*cV+8192)>>14,bOff=(cBU*cU+8192)>>14;
                                *p=convertP3?YuvP3Pixel(yy,rOff,gOff,bOff,lin,enc):YuvSrgbPixel(yy,rOff,gOff,bOff,clamp);
                            }
                        }
                    } else {
                        for(int j=0;j<ny;j++) {
                            int y0=pY0[j],y1=pY1[j],cy=pCy[j],hCount=y1-y0;
                            byte* uRow=uBase+cy*uStride;
                            byte* vRow=isNv12?null:(vBase+cy*vStride);
                            uint* p=d+baseOff+j*stepY;
                            for(int i=0;i<nx;i++,p+=stepX) {
                                int x0=pX0[i],x1=pX1[i],cx=pCx[i];
                                int sum=0;
                                for(int sy=y0;sy<y1;sy++) {
                                    byte* yr=yBase+sy*yStride;
                                    for(int sx=x0;sx<x1;sx++) sum+=yr[sx];
                                }
                                int cnt=hCount*(x1-x0);
                                int yy=yLut[(sum+(cnt>>1))/cnt];
                                int cU,cV;
                                if(isNv12) { cU=uRow[cx<<1]-128; cV=uRow[(cx<<1)+1]-128; }
                                else { cU=uRow[cx]-128; cV=vRow[cx]-128; }
                                int rOff=(cRV*cV+8192)>>14,gOff=(cGU*cU+cGV*cV+8192)>>14,bOff=(cBU*cU+8192)>>14;
                                *p=convertP3?YuvP3Pixel(yy,rOff,gOff,bOff,lin,enc):YuvSrgbPixel(yy,rOff,gOff,bOff,clamp);
                            }
                        }
                    }
                }
                return;
            }

            int[] lx0=new int[nx],lx1=new int[nx],wx=new int[nx];
            int[] ly0=new int[ny],ly1=new int[ny],wy=new int[ny];
            for(int i=0;i<nx;i++) {
                double fx=(dxStart+i+0.5)*ratioX-0.5-tx;
                int x0=(int)Math.Floor(fx);
                int w=(int)Math.Round((fx-x0)*256.0);
                if(x0<0) { x0=0; w=0; } else if(x0>maxX) { x0=maxX; w=0; }
                int x1=x0<maxX?x0+1:maxX;
                if(w<0)w=0; else if(w>256)w=256;
                lx0[i]=x0; lx1[i]=x1; wx[i]=w;
            }
            for(int j=0;j<ny;j++) {
                double fy=(dyStart+j+0.5)*ratioY-0.5-ty;
                int y0=(int)Math.Floor(fy);
                int w=(int)Math.Round((fy-y0)*256.0);
                if(y0<0) { y0=0; w=0; } else if(y0>maxY) { y0=maxY; w=0; }
                int y1=y0<maxY?y0+1:maxY;
                if(w<0)w=0; else if(w>256)w=256;
                ly0[j]=y0; ly1[j]=y1; wy[j]=w;
            }

            fixed(byte* dstBytes=dst)
            fixed(int* yLut=yLutArr)
            fixed(int* lin=LinFromRaw)
            fixed(byte* clamp=Clamp8)
            fixed(byte* enc=EncClamp)
            fixed(int* pLx0=lx0) fixed(int* pLx1=lx1) fixed(int* pWx=wx)
            fixed(int* pLy0=ly0) fixed(int* pLy1=ly1) fixed(int* pWy=wy) {
                uint* d=(uint*)dstBytes;
                int baseOff=origin+dxStart*stepX+dyStart*stepY;
                if(columnMajor) {
                    for(int i=0;i<nx;i++) {
                        int x0=pLx0[i],x1=pLx1[i],wxi=pWx[i],iwxi=256-wxi,cx=x0>>1;
                        uint* p=d+baseOff+i*stepX;
                        if(convertP3) {
                            for(int j=0;j<ny;j++,p+=stepY) {
                                int y0=pLy0[j],y1=pLy1[j],wyj=pWy[j];
                                byte* yr0=yBase+y0*yStride,yr1=yBase+y1*yStride;
                                int top=yr0[x0]*iwxi+yr0[x1]*wxi;
                                int bot=yr1[x0]*iwxi+yr1[x1]*wxi;
                                int yy=yLut[(top*(256-wyj)+bot*wyj+32768)>>16];
                                int cy=y0>>1,cU,cV;
                                if(isNv12) { byte* uv=uBase+cy*uStride+(cx<<1); cU=uv[0]-128; cV=uv[1]-128; }
                                else { cU=uBase[cy*uStride+cx]-128; cV=vBase[cy*vStride+cx]-128; }
                                *p=YuvP3Pixel(yy,(cRV*cV+8192)>>14,(cGU*cU+cGV*cV+8192)>>14,(cBU*cU+8192)>>14,lin,enc);
                            }
                        } else {
                            for(int j=0;j<ny;j++,p+=stepY) {
                                int y0=pLy0[j],y1=pLy1[j],wyj=pWy[j];
                                byte* yr0=yBase+y0*yStride,yr1=yBase+y1*yStride;
                                int top=yr0[x0]*iwxi+yr0[x1]*wxi;
                                int bot=yr1[x0]*iwxi+yr1[x1]*wxi;
                                int yy=yLut[(top*(256-wyj)+bot*wyj+32768)>>16];
                                int cy=y0>>1,cU,cV;
                                if(isNv12) { byte* uv=uBase+cy*uStride+(cx<<1); cU=uv[0]-128; cV=uv[1]-128; }
                                else { cU=uBase[cy*uStride+cx]-128; cV=vBase[cy*vStride+cx]-128; }
                                *p=YuvSrgbPixel(yy,(cRV*cV+8192)>>14,(cGU*cU+cGV*cV+8192)>>14,(cBU*cU+8192)>>14,clamp);
                            }
                        }
                    }
                } else {
                    for(int j=0;j<ny;j++) {
                        int y0=pLy0[j],y1=pLy1[j],wyj=pWy[j],iwyj=256-wyj,cy=y0>>1;
                        byte* yr0=yBase+y0*yStride,yr1=yBase+y1*yStride;
                        byte* uRow=uBase+cy*uStride;
                        byte* vRow=isNv12?null:(vBase+cy*vStride);
                        uint* p=d+baseOff+j*stepY;
                        if(convertP3) {
                            for(int i=0;i<nx;i++,p+=stepX) {
                                int x0=pLx0[i],x1=pLx1[i],wxi=pWx[i],iwxi=256-wxi,cx=x0>>1;
                                int top=yr0[x0]*iwxi+yr0[x1]*wxi;
                                int bot=yr1[x0]*iwxi+yr1[x1]*wxi;
                                int yy=yLut[(top*iwyj+bot*wyj+32768)>>16];
                                int cU,cV;
                                if(isNv12) { cU=uRow[cx<<1]-128; cV=uRow[(cx<<1)+1]-128; }
                                else { cU=uRow[cx]-128; cV=vRow[cx]-128; }
                                *p=YuvP3Pixel(yy,(cRV*cV+8192)>>14,(cGU*cU+cGV*cV+8192)>>14,(cBU*cU+8192)>>14,lin,enc);
                            }
                        } else {
                            for(int i=0;i<nx;i++,p+=stepX) {
                                int x0=pLx0[i],x1=pLx1[i],wxi=pWx[i],iwxi=256-wxi,cx=x0>>1;
                                int top=yr0[x0]*iwxi+yr0[x1]*wxi;
                                int bot=yr1[x0]*iwxi+yr1[x1]*wxi;
                                int yy=yLut[(top*iwyj+bot*wyj+32768)>>16];
                                int cU,cV;
                                if(isNv12) { cU=uRow[cx<<1]-128; cV=uRow[(cx<<1)+1]-128; }
                                else { cU=uRow[cx]-128; cV=vRow[cx]-128; }
                                *p=YuvSrgbPixel(yy,(cRV*cV+8192)>>14,(cGU*cU+cGV*cV+8192)>>14,(cBU*cU+8192)>>14,clamp);
                            }
                        }
                    }
                }
            }
        }

        static bool DecodeSingleTile(bool wantGpu,bool isAv1,byte[] psAnnexB,int nalLenSize,byte[] rawTile,out byte[] bgra,out int w,out int h,out string error) {
            bgra=null; w=0; h=0; error=null;
            try {
                if(threadSlot==null)threadSlot=new DecoderSlot();
                var slot=threadSlot;
                slot.EnsureCodec(wantGpu?DecodeBackend.Cuvid:DecodeBackend.Cpu,isAv1,0,0);
                avcodec_flush_buffers(slot.Ctx);

                av_packet_unref(slot.Pkt);
                if(isAv1) {
                    if(av_new_packet(slot.Pkt,rawTile.Length)<0)return false;
                    Marshal.Copy(rawTile,0,Marshal.ReadIntPtr(slot.Pkt,24),rawTile.Length);
                } else {
                    int pktLen=WriteTilePacketToBuffer(psAnnexB,nalLenSize,rawTile,0,rawTile.Length,ref slot.PktScratch);
                    if(av_new_packet(slot.Pkt,pktLen)<0)return false;
                    Marshal.Copy(slot.PktScratch,0,Marshal.ReadIntPtr(slot.Pkt,24),pktLen);
                }
                avcodec_send_packet(slot.Ctx,slot.Pkt);
                av_packet_unref(slot.Pkt);
                avcodec_send_packet(slot.Ctx,IntPtr.Zero);

                int recRc=avcodec_receive_frame(slot.Ctx,slot.Frame);
                if(recRc!=0) { avcodec_flush_buffers(slot.Ctx); return false; }
                w=Marshal.ReadInt32(slot.Frame,104);
                h=Marshal.ReadInt32(slot.Frame,108);
                int fmt=Marshal.ReadInt32(slot.Frame,116);
                if(w<=0||h<=0||w>4096||h>4096||fmt<0) { av_frame_unref(slot.Frame); avcodec_flush_buffers(slot.Ctx); return false; }

                IntPtr[] srcData=new IntPtr[4];
                int[] srcStride=new int[4];
                for(int i=0;i<4;i++) {
                    srcData[i]=Marshal.ReadIntPtr(slot.Frame,i*IntPtr.Size);
                    srcStride[i]=Marshal.ReadInt32(slot.Frame,64+i*4);
                }
                IntPtr sws=slot.GetSws(w,h,fmt);
                byte[] outBuf=new byte[checked(w*h*4)];
                GCHandle pin=GCHandle.Alloc(outBuf,GCHandleType.Pinned);
                try {
                    sws_scale(sws,srcData,srcStride,0,h,new IntPtr[]{pin.AddrOfPinnedObject(),IntPtr.Zero,IntPtr.Zero,IntPtr.Zero},new int[]{w*4,0,0,0});
                } finally { pin.Free(); }
                av_frame_unref(slot.Frame);
                avcodec_flush_buffers(slot.Ctx);
                bgra=outBuf;
                return true;
            } catch(Exception ex) {
                error=ex.GetBaseException().Message;
                return false;
            }
        }

        static byte[] ScaleBgra(byte[] src,int srcW,int srcH,int dstW,int dstH) {
            IntPtr sws=sws_getContext(srcW,srcH,pixFmtBgra,dstW,dstH,pixFmtBgra,SWS_BILINEAR,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero);
            if(sws==IntPtr.Zero)throw new OutOfMemoryException();
            byte[] dst=new byte[checked(dstW*dstH*4)];
            GCHandle pinSrc=GCHandle.Alloc(src,GCHandleType.Pinned);
            GCHandle pinDst=GCHandle.Alloc(dst,GCHandleType.Pinned);
            try {
                sws_scale(sws,
                    new IntPtr[]{pinSrc.AddrOfPinnedObject(),IntPtr.Zero,IntPtr.Zero,IntPtr.Zero},new int[]{srcW*4,0,0,0},
                    0,srcH,
                    new IntPtr[]{pinDst.AddrOfPinnedObject(),IntPtr.Zero,IntPtr.Zero,IntPtr.Zero},new int[]{dstW*4,0,0,0});
            } finally {
                pinSrc.Free();
                pinDst.Free();
                sws_freeContext(sws);
            }
            return dst;
        }

        static unsafe byte[] RotateAndConvertP3Unsafe(byte[] src,int w,int h,int cwDegrees,bool convertP3,bool mustAllocate,out int dstW,out int dstH) {
            int turns=((cwDegrees/90)%4+4)%4;
            dstW=(turns%2==1)?h:w;
            dstH=(turns%2==1)?w:h;

            if(turns==0&&convertP3) {
                int count=w*h;
                byte[] dst0=mustAllocate?new byte[checked(count*4)]:src;
                fixed(byte* pSrcBase=src)
                fixed(byte* pDstBase=dst0)
                fixed(int* lin=LinearLut)
                fixed(byte* enc=EncodeLut) {
                    byte* sp=pSrcBase,dp=pDstBase,end=pSrcBase+count*4;
                    while(sp<end) {
                        int b=lin[sp[0]],g=lin[sp[1]],r=lin[sp[2]];
                        int nr=(20069*r-3685*g+8192)>>14;
                        int ng=(-689*r+17073*g+8192)>>14;
                        int nb=(-322*r-1288*g+17994*b+8192)>>14;
                        dp[0]=enc[nb<0?0:nb>4096?4096:nb];
                        dp[1]=enc[ng<0?0:ng>4096?4096:ng];
                        dp[2]=enc[nr<0?0:nr>4096?4096:nr];
                        dp[3]=255;
                        sp+=4; dp+=4;
                    }
                }
                return dst0;
            }

            if(turns==0) {
                if(!mustAllocate)return src;
                byte[] copy=new byte[checked(w*h*4)];
                Buffer.BlockCopy(src,0,copy,0,copy.Length);
                return copy;
            }

            byte[] dst=new byte[checked(dstW*dstH*4)];
            fixed(byte* pSrcBase=src)
            fixed(byte* pDstBase=dst)
            fixed(int* lin=LinearLut)
            fixed(byte* enc=EncodeLut) {
                if(!convertP3) {
                    uint* s32=(uint*)pSrcBase;
                    uint* d32=(uint*)pDstBase;
                    if(turns==1) {
                        for(int y=0;y<h;y++) {
                            uint* sRow=s32+y*w;
                            int dx=h-1-y;
                            for(int x=0;x<w;x++)d32[x*dstW+dx]=sRow[x];
                        }
                    } else if(turns==2) {
                        for(int y=0;y<h;y++) {
                            uint* sRow=s32+y*w;
                            uint* dRow=d32+(h-1-y)*dstW;
                            for(int x=0;x<w;x++)dRow[w-1-x]=sRow[x];
                        }
                    } else {
                        for(int y=0;y<h;y++) {
                            uint* sRow=s32+y*w;
                            int dx=y;
                            for(int x=0;x<w;x++)d32[(w-1-x)*dstW+dx]=sRow[x];
                        }
                    }
                } else {
                    int sStride=w*4,dStride=dstW*4;
                    if(turns==1) {
                        for(int y=0;y<h;y++) {
                            byte* sRow=pSrcBase+y*sStride;
                            int dxOff=(h-1-y)*4;
                            for(int x=0;x<w;x++) {
                                byte* sp=sRow+x*4;
                                byte* dp=pDstBase+x*dStride+dxOff;
                                int b=lin[sp[0]],g=lin[sp[1]],r=lin[sp[2]];
                                int nr=(20069*r-3685*g+8192)>>14;
                                int ng=(-689*r+17073*g+8192)>>14;
                                int nb=(-322*r-1288*g+17994*b+8192)>>14;
                                dp[0]=enc[nb<0?0:nb>4096?4096:nb];
                                dp[1]=enc[ng<0?0:ng>4096?4096:ng];
                                dp[2]=enc[nr<0?0:nr>4096?4096:nr];
                                dp[3]=255;
                            }
                        }
                    } else if(turns==2) {
                        for(int y=0;y<h;y++) {
                            byte* sRow=pSrcBase+y*sStride;
                            byte* dRow=pDstBase+(h-1-y)*dStride;
                            for(int x=0;x<w;x++) {
                                byte* sp=sRow+x*4;
                                byte* dp=dRow+(w-1-x)*4;
                                int b=lin[sp[0]],g=lin[sp[1]],r=lin[sp[2]];
                                int nr=(20069*r-3685*g+8192)>>14;
                                int ng=(-689*r+17073*g+8192)>>14;
                                int nb=(-322*r-1288*g+17994*b+8192)>>14;
                                dp[0]=enc[nb<0?0:nb>4096?4096:nb];
                                dp[1]=enc[ng<0?0:ng>4096?4096:ng];
                                dp[2]=enc[nr<0?0:nr>4096?4096:nr];
                                dp[3]=255;
                            }
                        }
                    } else {
                        for(int y=0;y<h;y++) {
                            byte* sRow=pSrcBase+y*sStride;
                            int dxOff=y*4;
                            for(int x=0;x<w;x++) {
                                byte* sp=sRow+x*4;
                                byte* dp=pDstBase+(w-1-x)*dStride+dxOff;
                                int b=lin[sp[0]],g=lin[sp[1]],r=lin[sp[2]];
                                int nr=(20069*r-3685*g+8192)>>14;
                                int ng=(-689*r+17073*g+8192)>>14;
                                int nb=(-322*r-1288*g+17994*b+8192)>>14;
                                dp[0]=enc[nb<0?0:nb>4096?4096:nb];
                                dp[1]=enc[ng<0?0:ng>4096?4096:ng];
                                dp[2]=enc[nr<0?0:nr>4096?4096:nr];
                                dp[3]=255;
                            }
                        }
                    }
                }
            }
            return dst;
        }
    }
}
