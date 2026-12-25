using System;
using System.IO;
using System.Text;
using System.Diagnostics;
using System.Threading;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BlinkView {
    // High-speed in-process decoders for BMP (pure C# unsafe) and WebP / large PNG (bundled avcodec-63 + swscale-10).
    // Eliminates double WIC initialization, external ffprobe/ffmpeg process spawning for WebP, and 48 MB LOH allocations.
    static class FastImageDecoder {
        const string AvCodec="avcodec-63.dll";
        const string AvUtil="avutil-61.dll";
        const string SwScale="swscale-10.dll";
        const int SWS_BILINEAR=2;
        const int AVERROR_EAGAIN=-11;

        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern IntPtr LoadLibrary(string lpFileName);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern IntPtr LoadLibraryEx(string lpFileName,IntPtr hFile,uint flags);
        [DllImport("kernel32.dll",CharSet=CharSet.Ansi,SetLastError=true)]
        static extern IntPtr GetProcAddress(IntPtr hModule,string procName);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate IntPtr LibDeflateAllocFn();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate int LibDeflateZlibDecompressFn(IntPtr d,IntPtr input,UIntPtr inBytes,IntPtr output,UIntPtr outBytesAvail,out UIntPtr actualOutBytes);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate void LibDeflateFreeFn(IntPtr d);

        static readonly object deflateGate=new object();
        static volatile bool deflateInit;
        static bool deflateReady;
        static LibDeflateAllocFn fnDeflateAlloc;
        static LibDeflateFreeFn fnDeflateFree;
        static LibDeflateZlibDecompressFn fnDeflateZlib;
        [ThreadStatic]
        static IntPtr threadDeflate;
        [ThreadStatic]
        static byte[] threadIdatScratch;

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate uint Crc32Fn(uint previous,[In] byte[] data,UIntPtr count);
        static Crc32Fn crc32;
        internal static uint VolumeCrc32(uint previous,byte[] data,int count) {
            if(EnsureLibDeflate()&&crc32!=null)return crc32(previous,data,(UIntPtr)(uint)count);
            return ArchiveSource.ManagedVolumeCrc(previous,data,count);
        }

        static bool EnsureLibDeflate() {
            if(deflateInit)return deflateReady;
            lock(deflateGate) {
                if(deflateInit)return deflateReady;
                try {
                    // Archive CRCs as well as PNG use this DLL. Approval to use
                    // external FFmpeg must not also select external libdeflate.
                    string baseDir=AppDomain.CurrentDomain.BaseDirectory;
                    string[] candidates=new[] {
                        Path.Combine(baseDir,"native","libdeflate.dll"),
                        Path.Combine(baseDir,"native","deflate.dll"),
                        Path.Combine(baseDir,"native","ffmpeg","libdeflate.dll"),
                        Path.Combine(baseDir,"libdeflate.dll")
                    };
                    foreach(string p in candidates) {
                        if(!File.Exists(p))continue;
                        IntPtr mod=PackagePaths.IsPackaged?LoadLibraryEx(p,IntPtr.Zero,HeicFastDecoder.PackageLibraryFlags):LoadLibrary(p);
                        if(mod==IntPtr.Zero)continue;
                        IntPtr pAlloc=GetProcAddress(mod,"libdeflate_alloc_decompressor");
                        IntPtr pDecomp=GetProcAddress(mod,"libdeflate_zlib_decompress");
                        IntPtr pFree=GetProcAddress(mod,"libdeflate_free_decompressor");
                        if(pAlloc!=IntPtr.Zero&&pDecomp!=IntPtr.Zero&&pFree!=IntPtr.Zero) {
                            fnDeflateFree=(LibDeflateFreeFn)Marshal.GetDelegateForFunctionPointer(pFree,typeof(LibDeflateFreeFn));
                            fnDeflateAlloc=(LibDeflateAllocFn)Marshal.GetDelegateForFunctionPointer(pAlloc,typeof(LibDeflateAllocFn));
                            fnDeflateZlib=(LibDeflateZlibDecompressFn)Marshal.GetDelegateForFunctionPointer(pDecomp,typeof(LibDeflateZlibDecompressFn));
                            IntPtr pCrc=GetProcAddress(mod,"libdeflate_crc32");
                            if(pCrc!=IntPtr.Zero)crc32=(Crc32Fn)Marshal.GetDelegateForFunctionPointer(pCrc,typeof(Crc32Fn));
                            deflateReady=true;
                            break;
                        }
                    }
                } catch { deflateReady=false; }
                deflateInit=true;
                return deflateReady;
            }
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
        [DllImport(AvUtil,CallingConvention=CallingConvention.Cdecl,CharSet=CharSet.Ansi)]
        static extern int av_get_pix_fmt(string name);
        [DllImport(AvUtil,CallingConvention=CallingConvention.Cdecl,CharSet=CharSet.Ansi)]
        static extern int av_opt_set_int(IntPtr obj,string name,long val,int searchFlags);

        [DllImport(SwScale,CallingConvention=CallingConvention.Cdecl)]
        static extern IntPtr sws_getContext(int srcW,int srcH,int srcFormat,int dstW,int dstH,int dstFormat,int flags,IntPtr srcFilter,IntPtr dstFilter,IntPtr param);
        [DllImport(SwScale,CallingConvention=CallingConvention.Cdecl)]
        static extern int sws_scale(IntPtr c,IntPtr[] srcSlice,int[] srcStride,int srcSliceY,int srcSliceH,IntPtr[] dst,int[] dstStride);
        [DllImport(SwScale,CallingConvention=CallingConvention.Cdecl)]
        static extern void sws_freeContext(IntPtr swsContext);

        static readonly object initGate=new object();
        static bool codecInit,codecReady;
        static IntPtr codecWebp,codecPng,codecJxl;
        static int fmtBgra=-1,fmtRgba=-1,fmtRgb24=-1,fmtYuva420p=-1,fmtArgb=-1,fmtAbgr=-1;

        static bool EnsureCodecs() {
            if(codecInit)return codecReady;
            lock(initGate) {
                if(codecInit)return codecReady;
                if(!HeicFastDecoder.EnsureDlls()) { codecInit=true; codecReady=false; return false; }
                try {
                    codecWebp=avcodec_find_decoder_by_name("webp");
                    codecPng=avcodec_find_decoder_by_name("png");
                    codecJxl=avcodec_find_decoder_by_name("libjxl");
                    fmtBgra=av_get_pix_fmt("bgra");
                    fmtRgba=av_get_pix_fmt("rgba");
                    fmtRgb24=av_get_pix_fmt("rgb24");
                    fmtYuva420p=av_get_pix_fmt("yuva420p");
                    fmtArgb=av_get_pix_fmt("argb");
                    fmtAbgr=av_get_pix_fmt("abgr");
                    codecReady=fmtBgra>=0&&(codecWebp!=IntPtr.Zero||codecPng!=IntPtr.Zero||codecJxl!=IntPtr.Zero);
                } catch {
                    codecReady=false;
                }
                codecInit=true;
                return codecReady;
            }
        }

        sealed class Slot {
            public IntPtr WebpCtx,PngCtx,JxlCtx,Pkt,Frame,Sws;
            public int SwsSrcW,SwsSrcH,SwsDstW,SwsDstH,SwsFmt;

            public IntPtr GetCtx(int kind) {
                IntPtr ctx=kind==1?PngCtx:kind==2?JxlCtx:WebpCtx;
                if(ctx!=IntPtr.Zero)return ctx;
                IntPtr codec=kind==1?codecPng:kind==2?codecJxl:codecWebp;
                if(codec==IntPtr.Zero)return IntPtr.Zero;
                ctx=avcodec_alloc_context3(codec);
                if(ctx==IntPtr.Zero)return IntPtr.Zero;
                int threads=Math.Min(4,Math.Max(2,Environment.ProcessorCount/2));
                av_opt_set_int(ctx,"threads",threads,0);
                if(avcodec_open2(ctx,codec,IntPtr.Zero)<0) {
                    avcodec_free_context(ref ctx);
                    return IntPtr.Zero;
                }
                if(kind==1)PngCtx=ctx; else if(kind==2)JxlCtx=ctx; else WebpCtx=ctx;
                if(Pkt==IntPtr.Zero)Pkt=av_packet_alloc();
                if(Frame==IntPtr.Zero)Frame=av_frame_alloc();
                return ctx;
            }

            public IntPtr GetSws(int srcW,int srcH,int srcFmt,int dstW,int dstH) {
                if(Sws!=IntPtr.Zero&&SwsSrcW==srcW&&SwsSrcH==srcH&&SwsDstW==dstW&&SwsDstH==dstH&&SwsFmt==srcFmt)return Sws;
                if(Sws!=IntPtr.Zero) { sws_freeContext(Sws); Sws=IntPtr.Zero; }
                Sws=sws_getContext(srcW,srcH,srcFmt,dstW,dstH,fmtBgra,SWS_BILINEAR,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero);
                SwsSrcW=srcW; SwsSrcH=srcH; SwsDstW=dstW; SwsDstH=dstH; SwsFmt=srcFmt;
                return Sws;
            }
        }

        [ThreadStatic]
        static Slot threadSlot;

        // Native handles in thread-local storage have no managed finalizer.
        // Return them on the owning worker, including short-lived burst workers.
        internal static void ReleaseThread() {
            var s=threadSlot;threadSlot=null;
            IntPtr deflate=threadDeflate;threadDeflate=IntPtr.Zero;
            if(deflate!=IntPtr.Zero)fnDeflateFree(deflate);
            if(s==null)return;
            if(s.Sws!=IntPtr.Zero)sws_freeContext(s.Sws);
            if(s.Frame!=IntPtr.Zero)av_frame_free(ref s.Frame);
            if(s.Pkt!=IntPtr.Zero)av_packet_free(ref s.Pkt);
            if(s.PngCtx!=IntPtr.Zero)avcodec_free_context(ref s.PngCtx);
            if(s.JxlCtx!=IntPtr.Zero)avcodec_free_context(ref s.JxlCtx);
            if(s.WebpCtx!=IntPtr.Zero)avcodec_free_context(ref s.WebpCtx);
        }

        static ushort ReadU16LE(byte[] b,int o) { return (ushort)(b[o]|(b[o+1]<<8)); }
        static uint ReadU32LE(byte[] b,int o) { return (uint)(b[o]|(b[o+1]<<8)|(b[o+2]<<16)|(b[o+3]<<24)); }
        static uint ReadU32BE(byte[] b,int o) { return (uint)((b[o]<<24)|(b[o+1]<<16)|(b[o+2]<<8)|b[o+3]); }

        // =========================================================================
        // 1. Pure C# Unsafe Fast BMP Decoder (24-bit BI_RGB & 32-bit V3 BI_RGB)
        // =========================================================================
        public static unsafe bool TryReadBmp(string path,int edge,out Picture picture) {
            picture=null;
            try {
                var sw=Stopwatch.StartNew();
                byte[] data=FileBytes.Read(path);
                long readMs=sw.ElapsedMilliseconds; sw.Restart();
                if(data.Length<54||data[0]!='B'||data[1]!='M')return false;
                uint pixelOff=ReadU32LE(data,10);
                uint dibSize=ReadU32LE(data,14);
                if(dibSize!=40||14+dibSize>data.Length||pixelOff<14+dibSize||pixelOff>=data.Length)return false;
                int w=(int)ReadU32LE(data,18);
                int rawH=(int)ReadU32LE(data,22);
                if(rawH==int.MinValue)return false;
                bool topDown=rawH<0;
                int h=topDown?-rawH:rawH;
                ushort planes=ReadU16LE(data,26);
                ushort bpp=ReadU16LE(data,28);
                uint compression=ReadU32LE(data,30);
                if(planes!=1||compression!=0||w<=0||h<=0||(long)w*h>TallImagePolicy.MaxFullPixels)return false;
                // Only handle standard 24-bit BGR and 40-byte BITMAPINFOHEADER 32-bit BGRX (opaque, matching WIC).
                if(!(bpp==24||(bpp==32&&dibSize==40)))return false;

                int srcStride=(int)((((long)w*bpp+31)/32)*4);
                if((long)pixelOff+(long)srcStride*h>data.Length)return false;

                int dstW,dstH;
                PhotoFit.Size(w,h,1,edge,out dstW,out dstH);
                bool downscale=dstW<w||dstH<h;

                int dstStride=checked(dstW*4);
                byte[] pixels=HeicFastDecoder.RentPixels(checked(dstStride*dstH));
                BitmapSource bmp;
                BitmapSource[] slices=null;
                int sliceHeight=0;
                try {
                    fixed(byte* pSrcBase=data)
                    fixed(byte* pDstBase=pixels) {
                        byte* srcStart=pSrcBase+pixelOff;
                        uint* d32=(uint*)pDstBase;
                        if(!downscale) {
                            if(bpp==24) {
                                for(int y=0;y<h;y++) {
                                    byte* s=srcStart+(topDown?y:(h-1-y))*srcStride;
                                    uint* d=d32+y*w;
                                    for(int x=0;x<w;x++,s+=3)
                                        d[x]=0xFF000000u|((uint)s[2]<<16)|((uint)s[1]<<8)|s[0];
                                }
                            } else {
                                for(int y=0;y<h;y++) {
                                    uint* s=(uint*)(srcStart+(topDown?y:(h-1-y))*srcStride);
                                    uint* d=d32+y*w;
                                    for(int x=0;x<w;x++) d[x]=s[x]|0xFF000000u;
                                }
                            }
                        } else {
                            int bppBytes=bpp>>3;
                            double rx=(double)w/dstW,ry=(double)h/dstH;
                            int[] sx0=new int[dstW],sx1=new int[dstW],wx=new int[dstW];
                            for(int x=0;x<dstW;x++) {
                                double fx=(x+0.5)*rx-0.5;
                                int x0=(int)Math.Floor(fx);
                                int f=(int)Math.Round((fx-x0)*256.0);
                                if(x0<0) { x0=0; f=0; } else if(x0>=w) { x0=w-1; f=0; }
                                sx0[x]=x0*bppBytes; sx1[x]=(x0+1<w?x0+1:w-1)*bppBytes;
                                wx[x]=f<0?0:f>256?256:f;
                            }
                            fixed(int* pSx0=sx0) fixed(int* pSx1=sx1) fixed(int* pWx=wx) {
                                for(int y=0;y<dstH;y++) {
                                    double fy=(y+0.5)*ry-0.5;
                                    int y0=(int)Math.Floor(fy);
                                    int wy=(int)Math.Round((fy-y0)*256.0);
                                    if(y0<0) { y0=0; wy=0; } else if(y0>=h) { y0=h-1; wy=0; }
                                    int y1=y0+1<h?y0+1:h-1;
                                    if(wy<0)wy=0; else if(wy>256)wy=256;
                                    int iwy=256-wy;
                                    byte* r0=srcStart+(topDown?y0:(h-1-y0))*srcStride;
                                    byte* r1=srcStart+(topDown?y1:(h-1-y1))*srcStride;
                                    uint* d=d32+y*dstW;
                                    for(int x=0;x<dstW;x++) {
                                        int o0=pSx0[x],o1=pSx1[x],wxi=pWx[x],iwxi=256-wxi;
                                        uint b=(uint)(((r0[o0]*iwxi+r0[o1]*wxi)*iwy+(r1[o0]*iwxi+r1[o1]*wxi)*wy+32768)>>16);
                                        uint g=(uint)(((r0[o0+1]*iwxi+r0[o1+1]*wxi)*iwy+(r1[o0+1]*iwxi+r1[o1+1]*wxi)*wy+32768)>>16);
                                        uint r=(uint)(((r0[o0+2]*iwxi+r0[o1+2]*wxi)*iwy+(r1[o0+2]*iwxi+r1[o1+2]*wxi)*wy+32768)>>16);
                                        d[x]=0xFF000000u|(r<<16)|(g<<8)|b;
                                    }
                                }
                            }
                        }
                    }
                    TallImagePolicy.CreateBitmapsFromPbgra32(pixels,dstW,dstH,out bmp,out slices,out sliceHeight);
                } finally {
                    HeicFastDecoder.ReturnPixels(pixels);
                }
                long decodeMs=sw.ElapsedMilliseconds;
                picture=new Picture {
                    Bitmap=bmp,Slices=slices,SliceHeight=sliceHeight,DecodedWidth=dstW,DecodedHeight=dstH,Width=w,Height=h,Orientation=1,
                    Engine=I18n.T("CPU 快速 / BMP"),
                    Detail=I18n.F("純 C# unsafe BMP 直接解碼（{0}-bit）",bpp)+"\n"+I18n.F("等待讀檔 {0} ms｜解碼 {1} ms",readMs,decodeMs),
                    Metrics=new DecodeMetrics { ReadWaitMs=readMs,DecodeMs=decodeMs,Engine=I18n.T("CPU 快速 / BMP"),Format="BMP" }
                };
                return true;
            } catch {
                return false;
            }
        }

        // =========================================================================
        // 2. In-process Resident FFmpeg WebP Decoder
        // =========================================================================
        public static bool TryReadWebp(string path,int edge,out Picture picture) {
            picture=null;
            if(!EnsureCodecs()||codecWebp==IntPtr.Zero)return false;
            try {
                var sw=Stopwatch.StartNew();
                byte[] data=FileBytes.Read(path);
                long readMs=sw.ElapsedMilliseconds; sw.Restart();
                if(data.Length<16||data[0]!='R'||data[1]!='I'||data[2]!='F'||data[3]!='F'||
                   data[8]!='W'||data[9]!='E'||data[10]!='B'||data[11]!='P')return false;

                // Decode static WebP in its source space and retain the ICCP chunk.
                ColorContext profile=null;
                int pos=12;
                while(pos+8<=data.Length) {
                    uint size=ReadU32LE(data,pos+4);
                    bool isAnim=(data[pos]=='A'&&data[pos+1]=='N'&&data[pos+2]=='I'&&data[pos+3]=='M')||
                                (data[pos]=='A'&&data[pos+1]=='N'&&data[pos+2]=='M'&&data[pos+3]=='F');
                    bool isIccp=(data[pos]=='I'&&data[pos+1]=='C'&&data[pos+2]=='C'&&data[pos+3]=='P');
                    if(isAnim)return false;
                    pos+=8;
                    if((long)pos+size>data.Length)return false;
                    if(isIccp) {
                        byte[] icc=new byte[size];Buffer.BlockCopy(data,pos,icc,0,icc.Length);
                        profile=HeicFastDecoder.GetColorContext(icc);
                    }
                    pos+=(int)size+((size&1)!=0?1:0);
                }
                int orientation=WebpDirectionWriter.ReadExifOrientation(data);
                long probeMs=sw.ElapsedMilliseconds; sw.Restart();

                if(!DecodeWithAvCodec(data,false,edge,orientation,readMs,probeMs,"CPU 常駐 / WebP","WEBP",out picture))return false;
                picture.SourceProfile=profile;return true;
            } catch {
                return false;
            }
        }

        internal static bool TryDecodeWebpBytes(byte[] data,out BitmapSource bitmap) {
            bitmap=null;
            if(data==null||data.Length<16)return false;
            if(EnsureCodecs()&&codecWebp!=IntPtr.Zero) {
                try {
                    Picture pic;
                    if(DecodeWithAvCodec(data,false,0,1,0,0,"CPU 常駐 / WebP","WEBP",out pic)&&pic!=null&&pic.Bitmap!=null) {
                        bitmap=pic.ComposeFullBitmap();
                        return true;
                    }
                } catch { }
            }
            return false;
        }

        // =========================================================================
        // 2b. In-process Resident FFmpeg JPEG XL (libjxl) Decoder
        // =========================================================================
        public static bool TryReadJxl(string path,int edge,out Picture picture) {
            picture=null;
            if(!EnsureCodecs()||codecJxl==IntPtr.Zero)return false;
            try {
                var sw=Stopwatch.StartNew();
                byte[] data=FileBytes.Read(path);
                long readMs=sw.ElapsedMilliseconds; sw.Restart();
                if(data.Length<2)return false;
                bool codestream=data[0]==0xFF&&data[1]==0x0A;
                bool container=data.Length>=12&&data[0]==0x00&&data[1]==0x00&&data[2]==0x00&&data[3]==0x0C&&
                    data[4]==0x4A&&data[5]==0x58&&data[6]==0x4C&&data[7]==0x20;
                if(!codestream&&!container)return false;
                long probeMs=sw.ElapsedMilliseconds; sw.Restart();
                return DecodeWithAvCodec(data,2,edge,1,readMs,probeMs,"CPU 常駐 / JPEG XL","JXL",out picture);
            } catch {
                return false;
            }
        }

        // =========================================================================
        // 3. In-process Resident FFmpeg Large PNG Decoder
        // =========================================================================
        public static bool TryReadPng(string path,int edge,out Picture picture) {
            picture=null;
            if(!EnsureLibDeflate()&&(!EnsureCodecs()||codecPng==IntPtr.Zero))return false;
            try {
                var sw=Stopwatch.StartNew();
                byte[] data=FileBytes.Read(path);
                long readMs=sw.ElapsedMilliseconds; sw.Restart();
                // Verify PNG signature + IHDR
                if(data.Length<33||data[0]!=0x89||data[1]!=0x50||data[2]!=0x4E||data[3]!=0x47||
                   data[4]!=0x0D||data[5]!=0x0A||data[6]!=0x1A||data[7]!=0x0A)return false;
                if(data[12]!='I'||data[13]!='H'||data[14]!='D'||data[15]!='R')return false;
                int w=(int)ReadU32BE(data,16);
                int h=(int)ReadU32BE(data,20);
                byte bitDepth=data[24];
                byte colorType=data[25];
                byte interlace=data[28];
                // Only fast-path large 8-bit non-interlaced RGB (2) or RGBA (6) PNGs.
                if(w<=0||h<=0||(long)w*h<500000L||(long)w*h>TallImagePolicy.MaxFullPixels)return false;
                if(bitDepth!=8||(colorType!=2&&colorType!=6)||interlace!=0)return false;

                // Keep the embedded profile alongside the decoded source pixels.
                bool tagged=false;
                int orientation=1;
                int pos=8;
                while(pos+12<=data.Length) {
                    uint len=ReadU32BE(data,pos);
                    byte c0=data[pos+4],c1=data[pos+5],c2=data[pos+6],c3=data[pos+7];
                    if((long)pos+12+len>data.Length)return false;
                    if(c0=='I'&&c1=='D'&&c2=='A'&&c3=='T')break;
                    if(c0=='i'&&c1=='C'&&c2=='C'&&c3=='P') {
                        tagged=true;
                    } else if(c0=='e'&&c1=='X'&&c2=='I'&&c3=='f'&&len>=8) {
                        byte[] wrapped=new byte[len+6];
                        wrapped[0]=69;wrapped[1]=120;wrapped[2]=105;wrapped[3]=102;wrapped[4]=0;wrapped[5]=0;
                        Buffer.BlockCopy(data,pos+8,wrapped,6,(int)len);
                        orientation=JpegDirectionWriter.ReadOrientationFromExif(wrapped);
                    } else if((c0=='a'&&c1=='c'&&c2=='T'&&c3=='L')||
                              (c0=='g'&&c1=='A'&&c2=='M'&&c3=='A')||
                              (c0=='c'&&c1=='H'&&c2=='R'&&c3=='M')||
                              (c0=='t'&&c1=='R'&&c2=='N'&&c3=='S')) {
                        return false;
                    }
                    pos+=12+(int)len;
                }
                long probeMs=sw.ElapsedMilliseconds; sw.Restart();

                bool plain=colorType==2 && pos==33 && h<=TallImagePolicy.MaxSliceHeight &&
                    w<=TallImagePolicy.MaxSliceHeight && PhotoFit.OverviewRows==0;
                bool dense=data.Length>=3L*w*h;
                bool wicFirst=plain && edge==0 && !dense;
                var owner=HeicFastDecoder.Owner;
                EngineSelector.Choice choice=null;
                if(plain && owner!=null && EnsureLibDeflate()) {
                    int dw,dh;
                    PhotoFit.Size(w,h,orientation,edge,out dw,out dh);
                    // Never alternate resampling kernels or alpha/metadata handling.
                    if(dw==w && dh==h && PlainImageData(data,pos) && HeicFastDecoder.IsLocalWork(path)) {
                        var format=dense?EngineSelector.Format.PngDense:EngineSelector.Format.Png;
                        int group=EngineSelector.Group(format,(long)w*h,(long)dw*dh,owner.GridPreview);
                        int mask=EngineSelector.Bit(EngineSelector.Engine.Wic)|EngineSelector.Bit(EngineSelector.Engine.Deflate);
                        choice=EngineSelector.Local.Pick(group,mask,
                            dense?EngineSelector.Engine.Deflate:EngineSelector.Engine.Wic,HeicFastDecoder.CanExplore);
                        owner.EngineProbe=choice.Probe;
                        wicFirst=choice.First==EngineSelector.Engine.Wic;
                    }
                }
                // Both engines share the same bytes. Only score the first attempt.
                bool firstOk=false;
                try {
                    if(wicFirst && TryPlainWic(path,edge,data,readMs,out picture)) {
                        firstOk=true;
                        return true;
                    }
                    if(EnsureLibDeflate() && TryDecodePngLibDeflate(data,w,h,colorType,edge,orientation,readMs,probeMs,out picture)) {
                        if(tagged)picture.SourceProfile=PhotoDisplay.EncodedProfile(data);
                        firstOk=!wicFirst;
                        return true;
                    }
                    if(choice!=null && !wicFirst && TryPlainWic(path,edge,data,readMs,out picture))return true;
                } finally {
                    if(choice!=null)EngineSelector.Local.Finish(choice,firstOk,
                        ArchiveScope.Token.IsCancellationRequested || HeicFastDecoder.YieldHardware,sw.Elapsed.TotalMilliseconds);
                }

                // Fast path 2: in-process resident avcodec-63.dll PNG decoder (sRGB only).
                if(tagged||!EnsureCodecs()||codecPng==IntPtr.Zero)return false;
                return DecodeWithAvCodec(data,true,edge,orientation,readMs,probeMs,"CPU 常駐 / PNG","PNG",out picture);
            } catch {
                return false;
            }
        }

        // Only IHDR, IDATs, IEND. In particular don't miss EXIF after IDAT.
        static bool PlainImageData(byte[] data,int pos) {
            bool idat=false;
            while(pos<=data.Length-12) {
                uint length=ReadU32BE(data,pos);
                if(length>data.Length-pos-12)return false;
                uint type=ReadU32BE(data,pos+4);
                if(type==0x49454e44)return idat && length==0 && pos==data.Length-12;
                if(type!=0x49444154)return false;
                idat=true;
                pos+=12+(int)length;
            }
            return false;
        }

        static bool TryPlainWic(string path,int edge,byte[] data,long readMs,out Picture picture) {
            try {
                picture=CpuDecoder.ReadWicBytes(path,edge,data,readMs);
                return true;
            } catch(NotSupportedException) {} catch(IOException) {} catch(ArgumentException) {}
              catch(System.Runtime.InteropServices.COMException) {}
            picture=null;
            return false;
        }

        static unsafe bool TryDecodePngLibDeflate(byte[] data,int w,int h,byte colorType,int edge,int orientation,long readMs,long probeMs,out Picture picture) {
            picture=null;
            var sw=Stopwatch.StartNew();
            int bpp=colorType==6?4:3;
            int rowBytes=checked(w*bpp);
            int strideRaw=checked(rowBytes+1);
            int expectedRaw=checked(strideRaw*h);

            // Count total IDAT bytes and locate single or multi-chunk IDAT stream.
            int idatTotal=0,idatChunks=0,singleOffset=0;
            int pos=8;
            while(pos+12<=data.Length) {
                uint len=ReadU32BE(data,pos);
                if((long)pos+12+len>data.Length)return false;
                if(data[pos+4]=='I'&&data[pos+5]=='D'&&data[pos+6]=='A'&&data[pos+7]=='T') {
                    if(idatChunks==0)singleOffset=pos+8;
                    idatChunks++;
                    idatTotal=checked(idatTotal+(int)len);
                } else if(data[pos+4]=='I'&&data[pos+5]=='E'&&data[pos+6]=='N'&&data[pos+7]=='D') break;
                pos+=12+(int)len;
            }
            if(idatTotal<=2)return false;

            byte[] idatBuf;
            int idatOff;
            if(idatChunks==1) {
                idatBuf=data; idatOff=singleOffset;
            } else {
                if(threadIdatScratch==null||threadIdatScratch.Length<idatTotal)
                    threadIdatScratch=new byte[idatTotal];
                idatBuf=threadIdatScratch;
                idatOff=0;
                int dst=0;
                pos=8;
                while(pos+12<=data.Length) {
                    uint len=ReadU32BE(data,pos);
                    if(data[pos+4]=='I'&&data[pos+5]=='D'&&data[pos+6]=='A'&&data[pos+7]=='T') {
                        Buffer.BlockCopy(data,pos+8,idatBuf,dst,(int)len);
                        dst+=(int)len;
                    } else if(data[pos+4]=='I'&&data[pos+5]=='E'&&data[pos+6]=='N'&&data[pos+7]=='D') break;
                    pos+=12+(int)len;
                }
            }

            if(threadDeflate==IntPtr.Zero)threadDeflate=fnDeflateAlloc();
            if(threadDeflate==IntPtr.Zero)return false;

            byte[] raw=HeicFastDecoder.RentPixels(expectedRaw);
            try {
                UIntPtr actualOut;
                int rc;
                fixed(byte* pIn=idatBuf)
                fixed(byte* pOut=raw) {
                    rc=fnDeflateZlib(threadDeflate,(IntPtr)(pIn+idatOff),(UIntPtr)idatTotal,(IntPtr)pOut,(UIntPtr)expectedRaw,out actualOut);
                }
                if(rc!=0||(ulong)actualOut!=(ulong)expectedRaw)return false;

                int dstW,dstH;
                PhotoFit.Size(w,h,orientation,edge,out dstW,out dstH);
                bool downscale=dstW<w||dstH<h;

                byte[] pixels=HeicFastDecoder.RentPixels(checked(dstW*dstH*4));
                BitmapSource bmp;
                BitmapSource[] slices=null;
                int sliceHeight=0;
                int finalOutW=dstW, finalOutH=dstH;
                try {
                    fixed(byte* pRaw=raw)
                    fixed(byte* pDst=pixels) {
                        // Fast branchless in-place PNG scanline unfiltering (filter types 0..4).
                        for(int y=0;y<h;y++) {
                            byte* row=pRaw+y*strideRaw;
                            byte filter=row[0];
                            byte* cur=row+1;
                            byte* prev=y>0?(cur-strideRaw):null;
                            if(filter==0) continue;
                            if(filter==1) {
                                byte* p=cur+bpp,end=cur+rowBytes;
                                if(bpp==3) {
                                    int r0=cur[0],g0=cur[1],b0=cur[2];
                                    while(p<end) {
                                        r0=(r0+p[0])&0xFF; p[0]=(byte)r0;
                                        g0=(g0+p[1])&0xFF; p[1]=(byte)g0;
                                        b0=(b0+p[2])&0xFF; p[2]=(byte)b0;
                                        p+=3;
                                    }
                                } else {
                                    int r0=cur[0],g0=cur[1],b0=cur[2],a0=cur[3];
                                    while(p<end) {
                                        r0=(r0+p[0])&0xFF; p[0]=(byte)r0;
                                        g0=(g0+p[1])&0xFF; p[1]=(byte)g0;
                                        b0=(b0+p[2])&0xFF; p[2]=(byte)b0;
                                        a0=(a0+p[3])&0xFF; p[3]=(byte)a0;
                                        p+=4;
                                    }
                                }
                            } else if(filter==2) {
                                if(prev!=null) {
                                    int i=0;
                                    int n8=rowBytes&~7;
                                    for(;i<n8;i+=8) {
                                        cur[i]=(byte)(cur[i]+prev[i]);
                                        cur[i+1]=(byte)(cur[i+1]+prev[i+1]);
                                        cur[i+2]=(byte)(cur[i+2]+prev[i+2]);
                                        cur[i+3]=(byte)(cur[i+3]+prev[i+3]);
                                        cur[i+4]=(byte)(cur[i+4]+prev[i+4]);
                                        cur[i+5]=(byte)(cur[i+5]+prev[i+5]);
                                        cur[i+6]=(byte)(cur[i+6]+prev[i+6]);
                                        cur[i+7]=(byte)(cur[i+7]+prev[i+7]);
                                    }
                                    for(;i<rowBytes;i++) cur[i]=(byte)(cur[i]+prev[i]);
                                }
                            } else if(filter==3) {
                                if(prev==null) {
                                    for(int i=bpp;i<rowBytes;i++) cur[i]=(byte)(cur[i]+(cur[i-bpp]>>1));
                                } else {
                                    for(int i=0;i<bpp;i++) cur[i]=(byte)(cur[i]+(prev[i]>>1));
                                    for(int i=bpp;i<rowBytes;i++) cur[i]=(byte)(cur[i]+((cur[i-bpp]+prev[i])>>1));
                                }
                            } else if(filter==4) {
                                if(prev==null) {
                                    for(int i=bpp;i<rowBytes;i++) cur[i]=(byte)(cur[i]+cur[i-bpp]);
                                } else if(bpp==3) {
                                    int aR=(cur[0]+prev[0])&0xFF,aG=(cur[1]+prev[1])&0xFF,aB=(cur[2]+prev[2])&0xFF;
                                    cur[0]=(byte)aR; cur[1]=(byte)aG; cur[2]=(byte)aB;
                                    int cR=prev[0],cG=prev[1],cB=prev[2];
                                    byte* pc=cur+3,pbPtr=prev+3,end=cur+rowBytes;
                                    while(pc<end) {
                                        int bR=pbPtr[0],bG=pbPtr[1],bB=pbPtr[2];
                                        int da=bR-cR; da=(da^(da>>31))-(da>>31);
                                        int db=aR-cR; db=(db^(db>>31))-(db>>31);
                                        int dc=aR+bR-(cR<<1); dc=(dc^(dc>>31))-(dc>>31);
                                        int mA=((db-da)|(dc-da))>>31,mB=(dc-db)>>31;
                                        aR=(pc[0]+((aR&~mA)|(((bR&~mB)|(cR&mB))&mA)))&0xFF; pc[0]=(byte)aR; cR=bR;

                                        da=bG-cG; da=(da^(da>>31))-(da>>31);
                                        db=aG-cG; db=(db^(db>>31))-(db>>31);
                                        dc=aG+bG-(cG<<1); dc=(dc^(dc>>31))-(dc>>31);
                                        mA=((db-da)|(dc-da))>>31; mB=(dc-db)>>31;
                                        aG=(pc[1]+((aG&~mA)|(((bG&~mB)|(cG&mB))&mA)))&0xFF; pc[1]=(byte)aG; cG=bG;

                                        da=bB-cB; da=(da^(da>>31))-(da>>31);
                                        db=aB-cB; db=(db^(db>>31))-(db>>31);
                                        dc=aB+bB-(cB<<1); dc=(dc^(dc>>31))-(dc>>31);
                                        mA=((db-da)|(dc-da))>>31; mB=(dc-db)>>31;
                                        aB=(pc[2]+((aB&~mA)|(((bB&~mB)|(cB&mB))&mA)))&0xFF; pc[2]=(byte)aB; cB=bB;
                                        pc+=3; pbPtr+=3;
                                    }
                                } else {
                                    for(int i=0;i<bpp;i++) cur[i]=(byte)(cur[i]+prev[i]);
                                    byte* pc=cur+bpp,paPtr=cur,pbPtr=prev+bpp,pcPtr=prev,end=cur+rowBytes;
                                    while(pc<end) {
                                        int a=*paPtr++,b=*pbPtr++,c=*pcPtr++;
                                        int da=b-c; da=(da^(da>>31))-(da>>31);
                                        int db=a-c; db=(db^(db>>31))-(db>>31);
                                        int dc=a+b-(c<<1); dc=(dc^(dc>>31))-(dc>>31);
                                        int mA=((db-da)|(dc-da))>>31,mB=(dc-db)>>31;
                                        *pc=(byte)(*pc+((a&~mA)|(((b&~mB)|(c&mB))&mA)));
                                        pc++;
                                    }
                                }
                            } else return false;
                        }

                        uint* d32=(uint*)pDst;
                        if(!downscale) {
                            if(bpp==3) {
                                for(int y=0;y<h;y++) {
                                    byte* s=pRaw+y*strideRaw+1;
                                    uint* d=d32+y*w;
                                    for(int x=0;x<w;x++,s+=3)
                                        d[x]=0xFF000000u|((uint)s[0]<<16)|((uint)s[1]<<8)|s[2];
                                }
                            } else {
                                for(int y=0;y<h;y++) {
                                    byte* s=pRaw+y*strideRaw+1;
                                    uint* d=d32+y*w;
                                    for(int x=0;x<w;x++,s+=4) {
                                        uint a=s[3];
                                        if(a==255) d[x]=0xFF000000u|((uint)s[0]<<16)|((uint)s[1]<<8)|s[2];
                                        else if(a==0) d[x]=0u;
                                        else d[x]=(a<<24)|(((s[0]*a+127)/255)<<16)|(((s[1]*a+127)/255)<<8)|((s[2]*a+127)/255);
                                    }
                                }
                            }
                        } else {
                            double rx=(double)w/dstW,ry=(double)h/dstH;
                            int[] sx0=new int[dstW],sx1=new int[dstW],wx=new int[dstW];
                            for(int x=0;x<dstW;x++) {
                                double fx=(x+0.5)*rx-0.5;
                                int x0=(int)Math.Floor(fx);
                                int f=(int)Math.Round((fx-x0)*256.0);
                                if(x0<0) { x0=0; f=0; } else if(x0>=w) { x0=w-1; f=0; }
                                sx0[x]=x0*bpp; sx1[x]=(x0+1<w?x0+1:w-1)*bpp;
                                wx[x]=f<0?0:f>256?256:f;
                            }
                            fixed(int* pSx0=sx0) fixed(int* pSx1=sx1) fixed(int* pWx=wx) {
                                for(int y=0;y<dstH;y++) {
                                    double fy=(y+0.5)*ry-0.5;
                                    int y0=(int)Math.Floor(fy);
                                    int wy=(int)Math.Round((fy-y0)*256.0);
                                    if(y0<0) { y0=0; wy=0; } else if(y0>=h) { y0=h-1; wy=0; }
                                    int y1=y0+1<h?y0+1:h-1;
                                    if(wy<0)wy=0; else if(wy>256)wy=256;
                                    int iwy=256-wy;
                                    byte* r0=pRaw+y0*strideRaw+1;
                                    byte* r1=pRaw+y1*strideRaw+1;
                                    uint* d=d32+y*dstW;
                                    for(int x=0;x<dstW;x++) {
                                        int o0=pSx0[x],o1=pSx1[x],wxi=pWx[x],iwxi=256-wxi;
                                        uint r=(uint)(((r0[o0]*iwxi+r0[o1]*wxi)*iwy+(r1[o0]*iwxi+r1[o1]*wxi)*wy+32768)>>16);
                                        uint g=(uint)(((r0[o0+1]*iwxi+r0[o1+1]*wxi)*iwy+(r1[o0+1]*iwxi+r1[o1+1]*wxi)*wy+32768)>>16);
                                        uint b=(uint)(((r0[o0+2]*iwxi+r0[o1+2]*wxi)*iwy+(r1[o0+2]*iwxi+r1[o1+2]*wxi)*wy+32768)>>16);
                                        if(bpp==3) {
                                            d[x]=0xFF000000u|(r<<16)|(g<<8)|b;
                                        } else {
                                            uint a=(uint)(((r0[o0+3]*iwxi+r0[o1+3]*wxi)*iwy+(r1[o0+3]*iwxi+r1[o1+3]*wxi)*wy+32768)>>16);
                                            if(a==255) d[x]=0xFF000000u|(r<<16)|(g<<8)|b;
                                            else if(a==0) d[x]=0u;
                                            else d[x]=(a<<24)|(((r*a+127)/255)<<16)|(((g*a+127)/255)<<8)|((b*a+127)/255);
                                        }
                                    }
                                }
                            }
                        }
                    }
                    int outW=dstW,outH=dstH;
                    byte[] finalBuf=pixels;
                    bool pixelsReturned=false;
                    if(orientation>=2&&orientation<=8) {
                        finalBuf=ApplyOrientationUnsafe(pixels,dstW,dstH,orientation,out outW,out outH);
                        HeicFastDecoder.ReturnPixels(pixels);
                        pixelsReturned=true;
                    }
                    try {
                        finalOutW=outW; finalOutH=outH;
                        TallImagePolicy.CreateBitmapsFromPbgra32(finalBuf,outW,outH,out bmp,out slices,out sliceHeight);
                    } finally {
                        if(pixelsReturned)HeicFastDecoder.ReturnPixels(finalBuf);
                    }
                } finally {
                    if(orientation<2||orientation>8)HeicFastDecoder.ReturnPixels(pixels);
                }
                int fullW=(orientation>=5&&orientation<=8)?h:w;
                int fullH=(orientation>=5&&orientation<=8)?w:h;
                long decodeMs=sw.ElapsedMilliseconds;
                picture=new Picture {
                    Bitmap=bmp,Slices=slices,SliceHeight=sliceHeight,DecodedWidth=finalOutW,DecodedHeight=finalOutH,Width=fullW,Height=fullH,Orientation=orientation,
                    Engine=I18n.T("CPU 極速 / PNG (libdeflate)"),
                    Detail=I18n.T("libdeflate + unsafe PNG 直接解碼")+"\n"+I18n.F("等待讀檔 {0} ms｜探測 {1} ms｜解碼 {2} ms",readMs,probeMs,decodeMs),
                    Metrics=new DecodeMetrics { ReadWaitMs=readMs,ProbeMs=probeMs,DecodeMs=decodeMs,Engine=I18n.T("CPU 極速 / PNG (libdeflate)"),Format="PNG" }
                };
                return true;
            } finally {
                HeicFastDecoder.ReturnPixels(raw);
            }
        }

        static unsafe bool DecodeWithAvCodec(byte[] data,bool isPng,int edge,int orientation,long readMs,long probeMs,string engineLabel,string formatLabel,out Picture picture) {
            return DecodeWithAvCodec(data,isPng?1:0,edge,orientation,readMs,probeMs,engineLabel,formatLabel,out picture);
        }

        static unsafe bool DecodeWithAvCodec(byte[] data,int codecKind,int edge,int orientation,long readMs,long probeMs,string engineLabel,string formatLabel,out Picture picture) {
            picture=null;
            var sw=Stopwatch.StartNew();
            if(threadSlot==null)threadSlot=new Slot();
            var slot=threadSlot;
            IntPtr ctx=slot.GetCtx(codecKind);
            if(ctx==IntPtr.Zero)return false;

            avcodec_flush_buffers(ctx);
            av_packet_unref(slot.Pkt);
            if(av_new_packet(slot.Pkt,data.Length)<0)return false;
            Marshal.Copy(data,0,Marshal.ReadIntPtr(slot.Pkt,24),data.Length);
            int sendRc=avcodec_send_packet(ctx,slot.Pkt);
            av_packet_unref(slot.Pkt);
            if(sendRc<0&&sendRc!=AVERROR_EAGAIN) { avcodec_flush_buffers(ctx); return false; }

            int recRc=avcodec_receive_frame(ctx,slot.Frame);
            if(recRc==AVERROR_EAGAIN) {
                avcodec_send_packet(ctx,IntPtr.Zero);
                recRc=avcodec_receive_frame(ctx,slot.Frame);
            }
            if(recRc!=0) { av_frame_unref(slot.Frame); avcodec_flush_buffers(ctx); return false; }

            try {
                int w=Marshal.ReadInt32(slot.Frame,104);
                int h=Marshal.ReadInt32(slot.Frame,108);
                int fmt=Marshal.ReadInt32(slot.Frame,116);
                if(w<=0||h<=0||(long)w*h>TallImagePolicy.MaxFullPixels||fmt<0)return false;

                int dstW,dstH;
                PhotoFit.Size(w,h,orientation,edge,out dstW,out dstH);
                bool downscale=dstW<w||dstH<h;

                bool hasAlpha=(fmt==fmtYuva420p||fmt==fmtRgba||fmt==fmtBgra||fmt==fmtArgb||fmt==fmtAbgr);
                int dstStride=checked(dstW*4);
                byte[] bgra=HeicFastDecoder.RentPixels(checked(dstStride*dstH));
                bool bgraReturned=false;
                try {
                    if(!downscale&&(fmt==fmtRgb24||fmt==fmtRgba)) {
                        // Direct unsafe RGB24/RGBA -> Pbgra32 (avoids sws_scale setup & extra pass).
                        byte* srcBase=(byte*)Marshal.ReadIntPtr(slot.Frame,0).ToPointer();
                        int srcStride=Marshal.ReadInt32(slot.Frame,64);
                        fixed(byte* pDst=bgra) {
                            uint* d32=(uint*)pDst;
                            if(fmt==fmtRgb24) {
                                for(int y=0;y<h;y++) {
                                    byte* s=srcBase+y*srcStride;
                                    uint* d=d32+y*w;
                                    for(int x=0;x<w;x++,s+=3)
                                        d[x]=0xFF000000u|((uint)s[0]<<16)|((uint)s[1]<<8)|s[2];
                                }
                            } else {
                                for(int y=0;y<h;y++) {
                                    byte* s=srcBase+y*srcStride;
                                    uint* d=d32+y*w;
                                    for(int x=0;x<w;x++,s+=4) {
                                        uint a=s[3];
                                        if(a==255) d[x]=0xFF000000u|((uint)s[0]<<16)|((uint)s[1]<<8)|s[2];
                                        else if(a==0) d[x]=0u;
                                        else {
                                            uint r=(s[0]*a+127)/255;
                                            uint g=(s[1]*a+127)/255;
                                            uint b=(s[2]*a+127)/255;
                                            d[x]=(a<<24)|(r<<16)|(g<<8)|b;
                                        }
                                    }
                                }
                            }
                        }
                    } else {
                        IntPtr sws=slot.GetSws(w,h,fmt,dstW,dstH);
                        if(sws==IntPtr.Zero)return false;
                        IntPtr[] srcData=new IntPtr[4];
                        int[] srcStride=new int[4];
                        for(int i=0;i<4;i++) {
                            srcData[i]=Marshal.ReadIntPtr(slot.Frame,i*IntPtr.Size);
                            srcStride[i]=Marshal.ReadInt32(slot.Frame,64+i*4);
                        }
                        fixed(byte* pDst=bgra) {
                            sws_scale(sws,srcData,srcStride,0,h,
                                new IntPtr[] { (IntPtr)pDst,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero },
                                new int[] { dstStride,0,0,0 });
                            if(hasAlpha) PremultiplyBgra(pDst,dstW*dstH);
                        }
                    }

                    int outW=dstW,outH=dstH;
                    byte[] finalBuf=bgra;
                    if(orientation>=2&&orientation<=8) {
                        finalBuf=ApplyOrientationUnsafe(bgra,dstW,dstH,orientation,out outW,out outH);
                        HeicFastDecoder.ReturnPixels(bgra);
                        bgraReturned=true;
                    }

                    BitmapSource bmp;
                    BitmapSource[] slices=null;
                    int sliceHeight=0;
                    try {
                        TallImagePolicy.CreateBitmapsFromPbgra32(finalBuf,outW,outH,out bmp,out slices,out sliceHeight);
                    } finally {
                        HeicFastDecoder.ReturnPixels(finalBuf);
                        bgraReturned=true;
                    }

                    int fullW=(orientation>=5&&orientation<=8)?h:w;
                    int fullH=(orientation>=5&&orientation<=8)?w:h;
                    long decodeMs=sw.ElapsedMilliseconds;
                    picture=new Picture {
                        Bitmap=bmp,Slices=slices,SliceHeight=sliceHeight,DecodedWidth=outW,DecodedHeight=outH,Width=fullW,Height=fullH,Orientation=orientation,
                        Engine=engineLabel,
                        Detail=I18n.T("程序內常駐解碼：")+engineLabel+"\n"+I18n.F("等待讀檔 {0} ms｜探測 {1} ms｜解碼 {2} ms",readMs,probeMs,decodeMs),
                        Metrics=new DecodeMetrics { ReadWaitMs=readMs,ProbeMs=probeMs,DecodeMs=decodeMs,Engine=engineLabel,Format=formatLabel }
                    };
                    return true;
                } finally {
                    if(!bgraReturned)HeicFastDecoder.ReturnPixels(bgra);
                }
            } finally {
                av_frame_unref(slot.Frame);
                avcodec_flush_buffers(ctx);
            }
        }

        static unsafe void PremultiplyBgra(byte* p,int count) {
            byte* end=p+count*4;
            while(p<end) {
                uint a=p[3];
                if(a==0) { *(uint*)p=0; }
                else if(a<255) {
                    p[0]=(byte)((p[0]*a+127)/255);
                    p[1]=(byte)((p[1]*a+127)/255);
                    p[2]=(byte)((p[2]*a+127)/255);
                }
                p+=4;
            }
        }

        internal static unsafe byte[] ApplyOrientationUnsafe(byte[] src,int w,int h,int orientation,out int dstW,out int dstH) {
            bool swap=orientation>=5&&orientation<=8;
            dstW=swap?h:w;
            dstH=swap?w:h;
            byte[] dst=HeicFastDecoder.RentPixels(checked(dstW*dstH*4));
            fixed(byte* pSrc=src)
            fixed(byte* pDst=dst) {
                uint* s32=(uint*)pSrc;
                uint* d32=(uint*)pDst;
                for(int y=0;y<h;y++) {
                    uint* sRow=s32+y*w;
                    for(int x=0;x<w;x++) {
                        int dx,dy;
                        switch(orientation) {
                            case 2: dx=w-1-x; dy=y; break;
                            case 3: dx=w-1-x; dy=h-1-y; break;
                            case 4: dx=x; dy=h-1-y; break;
                            case 5: dx=y; dy=x; break;
                            case 6: dx=h-1-y; dy=x; break;
                            case 7: dx=h-1-y; dy=w-1-x; break;
                            case 8: dx=y; dy=w-1-x; break;
                            default: dx=x; dy=y; break;
                        }
                        d32[dy*dstW+dx]=sRow[x];
                    }
                }
            }
            return dst;
        }
    }
}
