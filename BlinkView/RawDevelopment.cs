using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BlinkView {
    // Reuse the isolated process, never a LibRaw context. Some codecs cannot
    // be interrupted during unpack, so cancellation discards the entire pipe.
    static partial class RawDevelopment {
        // Optional test sink, installed only by the isolated RAW replay probe.
        internal static Action<string,string> DeliveryTrace { get; set; }
        static void TraceStep(string path,string step) {
            var sink=DeliveryTrace;
            if(sink!=null)sink(path,step);
        }
        const string Dll="libraw.dll";
        const CallingConvention C=CallingConvention.Cdecl;
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern IntPtr LoadLibraryEx(string name,IntPtr file,uint flags);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
        static extern IntPtr GetModuleHandle(string name);
        [DllImport("kernel32.dll")] static extern uint SetErrorMode(uint mode);
        [DllImport("kernel32.dll")] static extern IntPtr GetStdHandle(int handle);
        [DllImport("kernel32.dll")] static extern bool WriteFile(IntPtr file,IntPtr data,int size,out int written,IntPtr overlapped);
        [DllImport(Dll,CallingConvention=C)] static extern int libraw_versionNumber();
        [DllImport(Dll,CallingConvention=C)] static extern IntPtr libraw_init(uint flags);
        [DllImport(Dll,CallingConvention=C,CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern int libraw_open_wfile(IntPtr raw,string file);
        [DllImport(Dll,CallingConvention=C)] static extern int libraw_get_raw_width(IntPtr raw);
        [DllImport(Dll,CallingConvention=C)] static extern int libraw_get_raw_height(IntPtr raw);
        [DllImport(Dll,CallingConvention=C)] static extern int libraw_get_iwidth(IntPtr raw);
        [DllImport(Dll,CallingConvention=C)] static extern int libraw_get_iheight(IntPtr raw);
        [DllImport(Dll,CallingConvention=C)] static extern IntPtr libraw_get_iparams(IntPtr raw);
        [DllImport(Dll,CallingConvention=C)] static extern IntPtr libraw_unpack_function_name(IntPtr raw);
        [DllImport("vcomp140.dll",CallingConvention=C)] static extern void omp_set_num_threads(int count);
        [DllImport("vcomp140.dll",CallingConvention=C)] static extern int omp_get_max_threads();
        [DllImport(Dll,CallingConvention=C)] static extern void libraw_set_highlight(IntPtr raw,int value);
        [DllImport(Dll,CallingConvention=C)] static extern void libraw_set_output_color(IntPtr raw,int color);
        [DllImport(Dll,CallingConvention=C)] static extern void libraw_set_output_bps(IntPtr raw,int bits);
        [DllImport(Dll,CallingConvention=C)] static extern void libraw_set_gamma(IntPtr raw,int index,float gamma);
        [DllImport(Dll,CallingConvention=C)] static extern int libraw_unpack(IntPtr raw);
        [DllImport(Dll,CallingConvention=C)] static extern void libraw_recycle_datastream(IntPtr raw);
        [DllImport(Dll,CallingConvention=C)] static extern int libraw_dcraw_process(IntPtr raw);
        [DllImport(Dll,CallingConvention=C)] static extern IntPtr libraw_dcraw_make_mem_image(IntPtr raw,ref int error);
        [DllImport(Dll,CallingConvention=C)] static extern void libraw_dcraw_clear_mem(IntPtr pixels);
        [DllImport(Dll,CallingConvention=C)] static extern void libraw_close(IntPtr raw);

        static string Library {get {return Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"native",Dll);}}
        static string OmpLibrary {get {return Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"native","raf",Dll);}}
        static string XtransLibrary {get {return Path.Combine(BayerFolder,Dll);}}
        [DllImport("libomp.dll",CallingConvention=C,EntryPoint="omp_set_num_threads")] static extern void SetXtransThreads(int count);
        [DllImport("libomp.dll",CallingConvention=C,EntryPoint="omp_get_max_threads")] static extern int GetXtransThreads();
        [DllImport(Dll,CallingConvention=C)] static extern int bv_xt_gpu(byte[] ptx,int length);
        [DllImport(Dll,CallingConvention=C)] static extern int bv_xt_result();
        static byte[] xtCode;
        // Only the isolated X-Trans worker loads this code. An older CPU DLL,
        // missing PTX or a read error must not disable its normal interpolation.
        static bool PrepareXtrans(bool enabled) {
            if(enabled && xtCode==null) {
                try {
                    using(var f=File.OpenRead(Path.Combine(BayerFolder,"xtrans.ptx")))
                    using(var reader=new BinaryReader(f)) {
                        // Bound the one-time file read in this worker. The paired
                        // DLL checks the exact PTX size, terminator and SHA-256
                        // before loading it, including for user-rebuilt pairs.
                        if(f.Length>0 && f.Length<=1024*1024)
                            xtCode=reader.ReadBytes((int)f.Length);
                    }
                } catch(IOException){} catch(UnauthorizedAccessException){}
            }
            try {
                var code=enabled?xtCode:null;
                return bv_xt_gpu(code,code==null?0:code.Length)==1;
            } catch(EntryPointNotFoundException){return false;}
        }
        const int RetryStandard=12;
        const int MissingRuntimeExit=13;
        internal sealed class MissingRuntimeException : IOException {}

        // Only for ERROR_MOD_NOT_FOUND on the final standard worker. The bundled
        // LibRaw imports these three DLLs directly. A replacement may not.
        static bool MissingFile(string path) {
            try {File.GetAttributes(path);return false;}
            catch(FileNotFoundException) {return true;}
            catch(DirectoryNotFoundException) {return true;}
        }
        static bool MissingStandardRuntime(int error) {
            if(error!=126)return false;
            try {
                string folder=Path.GetDirectoryName(Library);
                foreach(string dll in new[]{"MSVCP140.dll","VCRUNTIME140.dll","VCRUNTIME140_1.dll"}) {
                    // Match the worker's search flags. Neither PATH nor the OpenCC
                    // directory can supply a dependency to this isolated worker.
                    if(GetModuleHandle(dll)!=IntPtr.Zero || !MissingFile(Path.Combine(folder,dll)) ||
                       !MissingFile(Path.Combine(Environment.SystemDirectory,dll)))continue;
                    using(var file=File.OpenRead(Library))
                    using(var sha=System.Security.Cryptography.SHA256.Create())
                        return BitConverter.ToString(sha.ComputeHash(file)).Replace("-","")==
                            "2C4DF36D9011267FD3FFD5C23E80D69D5F42C3D503F03AC02448F5C8A7FE0FA2";
                }
            } catch(IOException){} catch(UnauthorizedAccessException){}
              catch(System.Security.SecurityException){} catch(System.Security.Cryptography.CryptographicException){}
            return false;
        }
        // LibRaw 0.22.3 xtrans_demosaic.cpp. Three-pass interpolation allocates
        // one tile per OpenMP maximum thread, even when there are fewer jobs.
        const int RafScratch=512*512*(8*11+6);
        internal static int RafThreads(int height,int processors,long room) {
            const int step=512-16, scratch=RafScratch;
            if(height<=22 || processors<2 || room<2L*scratch)return 1;
            int jobs=1+(height-23)/step; // top=3; top<height-19; top+=496
            return (int)Math.Min(Math.Min(jobs,processors),room/scratch);
        }
        // OpenMP AHD has 506-row work units and the same 6.5 MiB scratch
        // per lane as the other build. CRX decoding also shares this pool.
        internal static int Cr3Threads(int height,int processors,long room) {
            if(height<=7 || processors<2 || room<2L*RawBayer.ScratchBytes)return 1;
            int rows=1+(height-8)/506;
            return (int)Math.Min(Math.Min(rows,processors),room/RawBayer.ScratchBytes);
        }
        static long Area(int w,int h) {
            long n=(long)w*h;
            if(w<1||h<1||n>TallImagePolicy.MaxFullPixels)throw new InvalidDataException();
            return n;
        }
        static long Available() {
            long total,available,commit;
            return MemoryInfo.ReadAvailable(out total,out available,out commit)?
                ResourcePolicy.Headroom(total,available,commit):0;
        }
        static bool Room(long bytes) {return Available()>=bytes;}
        // A geometry offer budgets two 4-byte surfaces. It does not double
        // the number of sensor pixels. Keep the historical estimate for RAF
        // scratch, unknown layouts and a single stored surface. Each child
        // still validates its own sensor geometry and current headroom.
        internal static long PairBytes(long frameBytes,long pixels,bool includesRaf) {
            long scratch=RawBayer.ScratchBytes+(includesRaf?RafScratch:RawBayer.ScratchBytes);
            long working=36*(frameBytes/4);
            if(!includesRaf && pixels>0 && frameBytes==8*pixels)
                working=2*(18*pixels+frameBytes);
            return working+scratch*Environment.ProcessorCount;
        }
        internal static bool RoomForPair(long frameBytes,long pixels,bool includesRaf) {
            return frameBytes>0 && Room(PairBytes(frameBytes,pixels,includesRaf));
        }
        static bool ConfigureCamera(IntPtr ctx) {
            // LibRaw 0.22.3 Win64, libraw_types.h. The C API has no setter for
            // params.use_camera_wb (-w). This flag must precede open_wfile:
            // identification can already choose the camera's matrix then.
            // Check both neighbouring fields using public setters before the
            // only struct write. Reject any other layout, even on a version match.
            if(IntPtr.Size!=8)return false;
            const int parameters=5232; // offsetof(libraw_data_t,params)
            const int camera=parameters+152; // offsetof(libraw_output_params_t,use_camera_wb)
            libraw_set_highlight(ctx,7);
            libraw_set_output_color(ctx,5);
            if(Marshal.ReadInt32(ctx,camera-8)!=7 || Marshal.ReadInt32(ctx,camera+8)!=5 ||
               Marshal.ReadInt32(ctx,camera)!=0 || Marshal.ReadInt32(ctx,camera+4)!=1)return false;
            libraw_set_highlight(ctx,0);
            libraw_set_output_color(ctx,1);
            if(Marshal.ReadInt32(ctx,camera-8)!=0 || Marshal.ReadInt32(ctx,camera+8)!=1)return false;
            Marshal.WriteInt32(ctx,camera,1);
            libraw_set_output_bps(ctx,8);
            libraw_set_gamma(ctx,0,1f/2.4f);
            libraw_set_gamma(ctx,1,12.92f);
            return true;
        }
        // Private child entry. Do not load user preferences or show dialogs.
        internal static int Worker(bool once,bool omp,bool xtrans=false) {
            SetErrorMode(3);
            try {
                if(!Console.IsInputRedirected||!Console.IsOutputRedirected)return 1;
                // LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32
                // One build per child. Never bind RawBayer's C++ callbacks to
                // the alternative DLL. Load Microsoft's runtime from System32.
                if(xtrans) {
                    if(!omp || LoadLibraryEx(Path.Combine(BayerFolder,"libomp.dll"),IntPtr.Zero,0x900)==IntPtr.Zero)return 3;
                } else if(omp && LoadLibraryEx("vcomp140.dll",IntPtr.Zero,0x800)==IntPtr.Zero)return 3;
                if(LoadLibraryEx(xtrans?XtransLibrary:omp?OmpLibrary:Library,IntPtr.Zero,0x900)==IntPtr.Zero)
                    return !omp && MissingStandardRuntime(Marshal.GetLastWin32Error())?MissingRuntimeExit:3;
                if(libraw_versionNumber()!=0x1603)return 3;
                using(var request=new BinaryReader(Console.OpenStandardInput()))
                using(var output=new BinaryWriter(Console.OpenStandardOutput())) {
                    do {
                        int id=once?0:request.ReadInt32();
                        // Preserve the one-byte parallel flag for older peers.
                        // 2 is still true to ReadBoolean, but opts into GPU markers.
                        int mode=once?1:request.ReadByte();
                        bool parallel=mode!=0;
                        bool gpu=xtrans && mode==2;
                        string path=request.ReadString();
                        if(!Path.IsPathRooted(path)||!RawPreviewDecoder.IsRawExtension(Path.GetExtension(path)))return 2;
                        int error=Develop(path,parallel,omp,xtrans,gpu,output);
                        if(error!=0)return error;
                        if(!once){output.Write(id);output.Flush();}
                    } while(!once);
                }
                return 0;
            } catch(EndOfStreamException){return once?10:0;}
            catch(Exception){return omp?RetryStandard:10;}
        }
        static int Develop(string path,bool parallel,bool omp,bool xtrans,bool gpu,BinaryWriter output) {
            IntPtr raw=IntPtr.Zero,image=IntPtr.Zero;
            try {
                raw=libraw_init(2);
                if(raw==IntPtr.Zero||!ConfigureCamera(raw)||libraw_open_wfile(raw,path)!=0)return omp?RetryStandard:4;
                long area=Math.Max(Area(libraw_get_raw_width(raw),libraw_get_raw_height(raw)),
                                   Area(libraw_get_iwidth(raw),libraw_get_iheight(raw)));
                // Estimate peak raw plane and two 4-channel 16-bit working images.
                // During hand-off only RGB24 and the viewer's BGRA copies coexist.
                long room=Available()-18*area;
                if(room<0)return 5;
                if(omp) {
                    // This worker loads the OpenMP DLL only. Check the actual
                    // codec and sensor layout, not just the filename suffix.
                    IntPtr info=libraw_get_iparams(raw);
                    if(!parallel || info!=IntPtr.Add(raw,192))return RetryStandard;
                    int filters=Marshal.ReadInt32(info,344),height=libraw_get_iheight(raw);
                    int count;
                    if(filters==9)count=RafThreads(height,Environment.ProcessorCount,room);
                    else if(!xtrans && (uint)filters>1000 && Marshal.ReadInt32(info,340)==3 &&
                        Marshal.PtrToStringAnsi(libraw_unpack_function_name(raw))=="crxLoadRaw()")
                        count=Cr3Threads(height,Environment.ProcessorCount,room);
                    else return RetryStandard;
                    if(count<2)return RetryStandard;
                    if(xtrans) {
                        SetXtransThreads(count);
                        if(GetXtransThreads()!=count)return RetryStandard;
                        output.Write(libraw_get_iwidth(raw));output.Write(height);output.Flush();
                    } else {
                        omp_set_num_threads(count);
                        if(omp_get_max_threads()!=count)return RetryStandard;
                    }
                }
                if(libraw_unpack(raw)!=0)return omp?RetryStandard:6;
                libraw_recycle_datastream(raw);
                // Staging a full ushort4 result keeps the original available for
                // CPU recovery until all device work and downloads have finished.
                bool armed=xtrans && PrepareXtrans(gpu && room>=8L*area);
                int lanes;
                int result=omp?libraw_dcraw_process(raw):RawBayer.Process(raw,libraw_dcraw_process,parallel?Environment.ProcessorCount:1,
                    room,out lanes);
                if(omp && result!=0)return RetryStandard;
                if(result!=0)return result==RawBayer.Interrupted?11:7;
                int err=0;
                image=libraw_dcraw_make_mem_image(raw,ref err);
                if(err!=0||image==IntPtr.Zero)return omp?RetryStandard:8;
                libraw_close(raw);raw=IntPtr.Zero;
                // A normal bitmap starts with a strictly positive width.
                // Only a client requesting GPU can receive a marker here.
                if(armed) {
                    int state=bv_xt_result();
                    if(state==1)output.Write(0);
                    else if(state<0)output.Write(state);
                }
                return SendImage(output,GetStdHandle(-11),image);
            } finally {
                if(image!=IntPtr.Zero)libraw_dcraw_clear_mem(image);
                if(raw!=IntPtr.Zero)libraw_close(raw);
            }
        }

        static int SendImage(BinaryWriter output,IntPtr pipe,IntPtr image) {
            // libraw_processed_image_t (0.22).
            int w=(ushort)Marshal.ReadInt16(image,6),h=(ushort)Marshal.ReadInt16(image,4);
            int bytes=checked((int)Area(w,h)*3);
            if(Marshal.ReadInt32(image)!=2||Marshal.ReadInt16(image,8)!=3||
                Marshal.ReadInt16(image,10)!=8||Marshal.ReadInt32(image,12)!=bytes)return 9;
            return SendPixels(output,pipe,IntPtr.Add(image,16),w,h);
        }
        static int SendPixels(BinaryWriter output,IntPtr pipe,IntPtr data,int w,int h) {
            int bytes=checked((int)Area(w,h)*3);
            output.Write(w);output.Write(h);output.Flush();
            for(int pos=0;pos<bytes;) {
                int n;
                if(!WriteFile(pipe,IntPtr.Add(data,pos),Math.Min(1<<20,bytes-pos),out n,IntPtr.Zero)||n<=0)return 10;
                pos+=n;
            }
            return 0;
        }
        static void Stop(Process p) {
            try {if(!p.HasExited)p.Kill();}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
        }
        internal static Picture Read(string path,PhotoDisplay colors,CancellationToken token,Loader source) {
            using(var session=new Session())return session.Read(path,colors,token,source);
        }

        // Bound to one speculative request, not the reusable session. A late
        // promotion must never change the priority of a subsequent request.
        internal sealed partial class Demand {
            Process active;
            // Only signalled after a Bayer worker has accepted a view request.
            // Skip obsolete pixel conversion but consume exactly one reply.
            internal volatile bool Reusable,Discard;
            internal volatile Session Spare;
            // Only a live foreground delivery may give up a resident worker.
            // Never interrupt a busy session or reserve memory on speculation.
            internal bool ReleaseSpare(long room,long need) {
                var other=Spare;
                return other!=null && room<need && !Discard && !Background && other.ReleaseForDelivery();
            }
            int foreground;
            internal bool Background {get {return Volatile.Read(ref foreground)==0;}}
            static void Adjust(Process worker,ProcessPriorityClass value) {
                try {worker.PriorityClass=value;}
                catch(InvalidOperationException) {}
                catch(System.ComponentModel.Win32Exception) {}
            }
            internal void Enter(Process worker) {
                lock(this) {
                    if(foreground!=0)return;
                    active=worker;
                    Adjust(active,ProcessPriorityClass.BelowNormal);
                }
            }
            internal void Leave() {
                lock(this) {
                    if(active!=null)Adjust(active,ProcessPriorityClass.Normal);
                    active=null;
                }
            }
            internal void Promote() {
                Interlocked.Exchange(ref foreground,1);
                ThreadPool.QueueUserWorkItem(delegate {Leave();});
            }
        }
        internal sealed partial class Session : IDisposable {
            readonly SemaphoreSlim serial=new SemaphoreSlim(1,1);
            readonly object gate=new object();
            Process child;
            bool ompChild,ompUnavailable,xtransChild,xtransUnavailable;
            BinaryWriter input;
            BinaryReader output;
            int sequence;
            CancellationTokenSource active;
            volatile bool disposed;
            internal int WorkerId {get {var worker=child;try {return worker==null?0:worker.Id;}catch(InvalidOperationException){return 0;}}}

            void Disconnect() {
                var old=child;child=null;
                if(old==null)return;
                Stop(old);
                try {if(input!=null)input.Dispose();}catch(IOException){}
                try {if(output!=null)output.Dispose();}catch(IOException){}
                old.Dispose();
                input=null;output=null;
            }
            internal bool ReleaseForDelivery() {
                if(!serial.Wait(0))return false;
                try {
                    if(child==null || disposed)return false;
                    // This is the receiving thread, not the dispatcher. At
                    // this point the alternative is rejecting a finished frame.
                    // Bound the wait as for draining a superseded RAW response.
                    try {
                        Stop(child);
                        return child.WaitForExit(400);
                    } catch(InvalidOperationException) {return false;}
                    catch(System.ComponentModel.Win32Exception) {return false;}
                    finally {Disconnect();}
                } finally {serial.Release();}
            }
            internal void ReleaseIdle() {
                if(!serial.Wait(0))return;
                try {Disconnect();}finally {serial.Release();}
            }
            public void Dispose() {
                disposed=true;
                // The last window may exit before a queued interrupt runs.
                // Stop the active child here, without waiting for native code.
                lock(gate) {
                    if(active!=null) {
                        active.Cancel();
                        Stop(child);
                    }
                }
                ReleaseIdle();
            }
            void Connect(bool omp,bool xtrans) {
                if(child!=null && !flashRawChild && !bayerChild && ompChild==omp && xtransChild==xtrans && !child.HasExited)return;
                Disconnect();
                flashRawChild=false;
                bayerChild=false;
                ompChild=omp;
                xtransChild=xtrans;
                string mode=xtrans?"--raw-session-xtrans":omp?"--raw-session-raf":"--raw-session";
                var start=new ProcessStartInfo(typeof(RawDevelopment).Assembly.Location,mode) {
                    CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,UseShellExecute=false,
                    WorkingDirectory=AppDomain.CurrentDomain.BaseDirectory,RedirectStandardInput=true,RedirectStandardOutput=true
                };
                if(xtrans)start.EnvironmentVariables["OMP_WAIT_POLICY"]="PASSIVE";
                child=Process.Start(start);
                AssignWorkerJob(child);
                input=new BinaryWriter(child.StandardInput.BaseStream);
                output=new BinaryReader(child.StandardOutput.BaseStream);
            }
            // All blocking work stays off the dispatcher. A queued cancellation
            // of frame N cannot kill a successful session now processing N+1.
            void Interrupt(CancellationTokenSource request) {
                ThreadPool.QueueUserWorkItem(delegate {
                    lock(gate) {if(active==request)Stop(child);}
                });
            }
            internal Picture Read(string path,PhotoDisplay colors,CancellationToken token,Loader source) {
                return ReadAhead(path,colors,token,source,null);
            }
            internal Picture ReadAhead(string path,PhotoDisplay colors,CancellationToken token,Loader source,Demand demand,Action<long> started=null) {
                serial.Wait(token);
                try {
                    if(disposed)throw new ObjectDisposedException("RAW");
                    var stamp=FileStamp.ReadPhysical(path);
                    if(stamp==null)throw new IOException();
                    bool fast=source==null||!source.MemoryPressure;
                    string ext=Path.GetExtension(path);
                    bool flashRaw=fast && Stopwatch.GetTimestamp()>=flashRawRetry && CanFlashRaw(ext);
                    if(!flashRaw && !File.Exists(Library))throw new FileNotFoundException(Dll);
                    bool bayer=fast && source!=null && source.AllowBayer &&
                        Stopwatch.GetTimestamp()>=bayerRetry && CanAccelerate(ext);
                    bool xtrans=fast && !xtransUnavailable && Environment.ProcessorCount>1 &&
                        String.Equals(ext,".raf",StringComparison.OrdinalIgnoreCase) && File.Exists(XtransLibrary) &&
                        File.Exists(Path.Combine(BayerFolder,"libomp.dll"));
                    bool omp=fast && !ompUnavailable && Environment.ProcessorCount>1 &&
                        (String.Equals(ext,".raf",StringComparison.OrdinalIgnoreCase) ||
                         (String.Equals(ext,".cr3",StringComparison.OrdinalIgnoreCase) && source!=null && source.PreferParallelCr3))
                        && File.Exists(OmpLibrary);
                    for(;;) {
                        token.ThrowIfCancellationRequested();
                        if(disposed)throw new ObjectDisposedException("RAW");
                        try {
                            TraceStep(path,flashRaw?"flashraw":bayer?"bayer":"standard");
                            if(flashRaw)ConnectFlashRaw();else if(bayer)ConnectBayer();else Connect(omp || xtrans,xtrans);
                            Picture frame;
                            if(demand!=null)demand.Enter(child);
                            try {frame=Exchange(path,colors,token,source,fast,ref started,demand,stamp);}
                            finally {if(demand!=null)demand.Leave();}
                            token.ThrowIfCancellationRequested();
                            if(demand!=null && demand.Discard)return null;
                            if(!FileStamp.Same(stamp,FileStamp.ReadPhysical(path)))throw new InvalidDataException();
                            frame.SourceStamp=stamp;
                            return frame;
                        } catch(Exception error) {
                            token.ThrowIfCancellationRequested();
                            if(flashRaw && !disposed && !(error is InsufficientMemoryException) && !(error is OutOfMemoryException)) {
                                TraceStep(path,"flashraw-fallback");
                                EndFailedFlashRaw();
                                if(demand!=null && demand.Discard)throw;
                                if(!FileStamp.Same(stamp,FileStamp.ReadPhysical(path)))throw;
                                flashRaw=false;
                                if(!File.Exists(Library))throw new FileNotFoundException(Dll);
                                fast=source==null||!source.MemoryPressure;
                                continue;
                            }
                            if(bayer && !disposed && !(error is InsufficientMemoryException) && !(error is OutOfMemoryException)) {
                                // Never reuse a partially transformed plane, even after a driver crash.
                                TraceStep(path,"fallback");
                                EndFailedBayer();
                                if(demand!=null && demand.Discard)throw;
                                if(!FileStamp.Same(stamp,FileStamp.ReadPhysical(path)))throw;
                                bayer=false;
                                fast=!source.MemoryPressure;
                                omp=fast && omp;
                                continue;
                            }
                            if((demand!=null && demand.Discard) || !(error is IOException))throw;
                            if(disposed || child==null || !child.WaitForExit(1000) ||
                               !FileStamp.Same(stamp,FileStamp.ReadPhysical(path)))throw;
                            if(!omp && !xtrans && child.ExitCode==MissingRuntimeExit)
                                throw new MissingRuntimeException();
                            if(!fast)throw;
                            if(xtrans) {
                                // A missing module or crashed process must not disable the
                                // independent VCOMP path, nor a different sensor.
                                if(child.ExitCode==5)throw;
                                if(child.ExitCode==3 || child.ExitCode<0)xtransUnavailable=true;
                                Disconnect();
                                xtrans=false;
                                fast=source==null||!source.MemoryPressure;
                                omp=fast && omp;
                                continue;
                            }
                            if(omp) {
                                // Retry only this file on the standard build.
                                // A different sensor layout must not disable later files.
                                if(child.ExitCode==5)throw;
                                if(child.ExitCode==3 || child.ExitCode<0)ompUnavailable=true;
                                Disconnect();
                                omp=false;
                                fast=source==null||!source.MemoryPressure;
                                continue;
                            }
                            if((child.ExitCode>=0 && child.ExitCode!=11) || (source!=null && source.MemoryPressure))throw;
                            Disconnect();
                            fast=false;
                        }
                    }
                } catch {
                    Disconnect();
                    token.ThrowIfCancellationRequested();
                    throw;
                } finally {
                    serial.Release();
                    if(disposed)ReleaseIdle();
                }
            }
            Picture Exchange(string path,PhotoDisplay colors,CancellationToken token,Loader source,bool fast,ref Action<long> started,Demand demand,FileStamp stamp) {
                using(var request=CancellationTokenSource.CreateLinkedTokenSource(token,CancellationToken.None))
                using(request.Token.Register(delegate {Interrupt(request);})) {
                    lock(gate) {
                        if(disposed)throw new ObjectDisposedException("RAW");
                        active=request;
                    }
                    try {
                        request.Token.ThrowIfCancellationRequested();
                        request.CancelAfter(TimeSpan.FromMinutes(2));
                        int id=++sequence;
                        input.Write(id);
                        if(flashRawChild) {
                            lastGpu=Decoder.UseGpu;
                            input.Write(lastGpu);
                            input.Write(false);
                            input.Write(0);
                            input.Write(path);input.Flush();
                            TraceStep(path,"sent");
                            int usedGpu=output.ReadInt32();
                            var frFrame=ReceivePixels(output,colors,request.Token,source,started,demand,null,path);
                            if(output.ReadInt32()!=id)throw new InvalidDataException();
                            if(demand!=null && demand.Discard) {
                                TraceStep(path,"drained");
                                return null;
                            }
                            frFrame.RawRoute=usedGpu!=0?"FlashRaw+GPU":"FlashRaw+CPU";
                            TraceStep(path,frFrame.RawRoute);
                            return frFrame;
                        }
                        if(bayerChild) {
                            lastGpu=Decoder.UseGpu;
                            input.Write(lastGpu);
                            input.Write(demand!=null && demand.Background);
                            input.Write(demand!=null);
                        } else {
                            lastGpu=xtransChild && fast && Decoder.UseGpu && source!=null && source.AllowBayer;
                            input.Write((byte)(lastGpu?2:fast?1:0));
                        }
                        input.Write(path);input.Flush();
                        TraceStep(path,"sent");
                        int route=bayerChild?output.ReadInt32():0;
                        bool xtrans=!bayerChild && xtransChild;
                        if(xtrans || (bayerChild && route==Bayer.GeometryOffer && demand!=null)) {
                            int w=output.ReadInt32(),h=output.ReadInt32();
                            if(w>65535 || h>65535)throw new InvalidDataException();
                            long area=Area(w,h);
                            TraceStep(path,"geometry");
                            request.Token.ThrowIfCancellationRequested();
                            if(started!=null){started(area);started=null;}
                            if(bayerChild)route=output.ReadInt32();
                        }
                        if(bayerChild && route==ViewOffer && demand!=null) {
                            TraceStep(path,"offer");
                            AcceptView(demand,stamp,path,colors,request.Token,source,ref started);
                            demand.Reusable=demand.HasFocus;
                            TraceStep(path,"offered");
                            route=output.ReadInt32();
                        }
                        if(bayerChild && (route<1 || route>4))throw new InvalidDataException();
                        if(bayerChild)TraceStep(path,"processed");
                        int? firstWidth=null;
                        bool xtGpu=false;
                        if(xtrans && lastGpu) {
                            int marker=output.ReadInt32();
                            if(marker>0)firstWidth=marker; // CPU or legacy executable
                            xtGpu=marker==0;
                            TraceStep(path,xtGpu?"xt-gpu":marker<0?"xt-recovered":"xt-cpu");
                        }
                        var frame=ReceivePixels(output,colors,request.Token,source,started,demand,firstWidth,path);
                        if(output.ReadInt32()!=id)throw new InvalidDataException();
                        if(demand!=null && demand.Discard) {
                            TraceStep(path,"drained");
                            return null;
                        }
                        if(bayerChild)frame.RawRoute=(route%2==0?"RawSpeed3":"LibRaw")+(route>2?"+GPU":"+CPU");
                        if(xtGpu)frame.RawRoute="XTrans+GPU";
                        TraceStep(path,xtrans?"xtrans":frame.RawRoute??"standard-end");
                        return frame;
                    } finally {
                        if(demand!=null)demand.Reusable=false;
                        lock(gate) {active=null;}
                        request.Token.ThrowIfCancellationRequested();
                    }
                }
            }
        }
        static unsafe BitmapSource ReadSlice(BinaryReader reader,int w,int height,byte[] rgb,CancellationToken token,
            PhotoDisplay display,out BitmapSource view,Demand demand=null) {
            int stride=checked(w*4),size=checked(stride*height);
            IntPtr pixels=Marshal.AllocHGlobal(size);
            try {
                int band=rgb.Length/(w*3);
                for(int y=0;y<height;y+=band) {
                    token.ThrowIfCancellationRequested();
                    int count=Math.Min(band,height-y);
                    int bytes=w*count*3;
                    for(int start=0;start<bytes;) {
                        int n=reader.Read(rgb,start,bytes-start);
                        if(n==0)throw new EndOfStreamException();
                        start+=n;
                    }
                    if(demand!=null && demand.Discard)continue;
                    fixed(byte* first=rgb) {
                        byte* src=first;
                        for(int row=0;row<count;row++) {
                            uint* dst=(uint*)((byte*)pixels+(y+row)*stride);
                            for(int x=0;x<w;x++,src+=3)
                                dst[x]=0xff000000u|(uint)(src[0]<<16|src[1]<<8|src[2]);
                        }
                    }
                }
                if(demand!=null && demand.Discard){view=null;return null;}
                var target=BitmapSource.Create(w,height,96,96,PixelFormats.Pbgra32,null,pixels,size,stride);
                target.Freeze();
                view=display.PrepareRawView(target,pixels,size,token);
                return target;
            } finally {Marshal.FreeHGlobal(pixels);}
        }
        static Picture Receive(BinaryReader reader,PhotoDisplay display,CancellationToken token,Loader source) {
            return ReceivePixels(reader,display,token,source,null);
        }
        static Picture ReceivePixels(BinaryReader reader,PhotoDisplay display,CancellationToken token,Loader source,Action<long> started,Demand demand=null,int? firstWidth=null,string path=null) {
            int w=firstWidth??reader.ReadInt32(),h=reader.ReadInt32();
            if(w>65535||h>65535)throw new InvalidDataException();
            long room=Available(),need=8*Area(w,h);
            bool critical=source!=null && source.CriticalMemoryPressure;
            long budget=source==null?long.MaxValue:source.AuxiliaryRoom;
            if(room<need && !critical && budget>=need/2 && demand!=null && !token.IsCancellationRequested &&
               demand.ReleaseSpare(room,need)) {
                token.ThrowIfCancellationRequested();
                long before=room;
                room=Available();
                critical=source!=null && source.CriticalMemoryPressure;
                budget=source==null?long.MaxValue:source.AuxiliaryRoom;
                if(path!=null && DeliveryTrace!=null)
                    TraceStep(path,"released-idle:"+before+":now:"+room+":need:"+need);
            }
            if(room<need || critical || budget<need/2) {
                if(path!=null && DeliveryTrace!=null)
                    TraceStep(path,"reject-room:"+room+":need:"+need+":critical:"+critical+":aux:"+budget);
                throw new InsufficientMemoryException();
            }
            if(started!=null)started((long)w*h);
            int rows=Math.Min(h,TallImagePolicy.MaxSliceHeight);
            var parts=new BitmapSource[(h+rows-1)/rows];
            var p=new Picture{Width=w,Height=h,DecodedWidth=w,DecodedHeight=h,Engine="LibRaw",SliceHeight=rows};
            // Transfer in small bands. Never allocate a full RGB and BGRA array together.
            int band=Math.Min(rows,128);
            byte[] rgb=new byte[checked(w*band*3)];
            for(int i=0;i<parts.Length;i++) {
                if(demand!=null && demand.Discard) {
                    long remaining=3L*w*(h-i*rows);
                    while(remaining>0) {
                        token.ThrowIfCancellationRequested();
                        int n=reader.Read(rgb,0,(int)Math.Min(remaining,rgb.Length));
                        if(n==0)throw new EndOfStreamException();
                        remaining-=n;
                    }
                    return null;
                }
                int height=Math.Min(rows,h-i*rows);
                BitmapSource view;
                var bitmap=ReadSlice(reader,w,height,rgb,token,display,out view,demand);
                parts[i]=bitmap;
                if(view!=bitmap) {
                    if(parts.Length==1)p.PreparedColors=view;
                    else {
                        if(p.PreparedSlices==null)p.PreparedSlices=new BitmapSource[parts.Length];
                        p.PreparedSlices[i]=view;
                    }
                }
            }
            p.Bitmap=parts[0];
            if(parts.Length>1)p.Slices=parts;
            return p;
        }
    }
}
