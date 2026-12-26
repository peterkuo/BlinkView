using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace BlinkView {
    static partial class RawDevelopment {
        const string BayerDll="bvraw.dll";
        static string BayerFolder {get {return Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"native","bayer");}}
        [DllImport("kernel32.dll")] static extern bool IsProcessorFeaturePresent(uint feature);
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")] static extern bool DuplicateHandle(IntPtr from,SafePipeHandle pipe,
            IntPtr to,out IntPtr copy,uint access,bool inherit,uint options);

        internal static bool BayerExtension(string ext) {
            switch((ext??String.Empty).ToLowerInvariant()) {
                case ".arw":case ".cr3":case ".cr2":case ".nef":
                case ".orf":case ".rw2":case ".dng":return true;
                default:return false;
            }
        }
        static bool CanAccelerate(string ext) {
            return IntPtr.Size==8 && BayerExtension(ext) && IsProcessorFeaturePresent(40) && // PF_AVX2_INSTRUCTIONS_AVAILABLE
                File.Exists(Path.Combine(BayerFolder,BayerDll)) && File.Exists(Path.Combine(BayerFolder,"libomp.dll")) &&
                File.Exists(Path.Combine(BayerFolder,"RawSpeed3.dll"));
        }
        internal sealed partial class Session {
            bool bayerChild,lastGpu;
            long bayerRetry;
            void EndFailedBayer() {
                // A rejected file is not a driver crash. Do not penalize the
                // next camera in a mixed folder. A dead worker gets a break.
                if(child==null || !child.WaitForExit(200) || child.ExitCode!=RetryStandard)
                    bayerRetry=Stopwatch.GetTimestamp()+30L*Stopwatch.Frequency;
                Disconnect();
            }
            internal void TrimBayer(bool keep) {
                if((!bayerChild && !xtransChild && !flashRawChild) || (keep && (!lastGpu || Decoder.UseGpu)) || !serial.Wait(0))return;
                try {if((bayerChild || xtransChild || flashRawChild) && (!keep || (lastGpu && !Decoder.UseGpu)))Disconnect();}
                finally {serial.Release();}
            }
            void ConnectBayer() {
                if(child!=null && bayerChild && !child.HasExited)return;
                Disconnect();
                flashRawChild=false;
                bayerChild=true;
                var start=new ProcessStartInfo(typeof(RawDevelopment).Assembly.Location,"--raw-bayer") {
                    CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,UseShellExecute=false,
                    WorkingDirectory=AppDomain.CurrentDomain.BaseDirectory,RedirectStandardInput=true,RedirectStandardOutput=true
                };
                start.EnvironmentVariables["OMP_WAIT_POLICY"]="PASSIVE";
                child=Process.Start(start);
                AssignWorkerJob(child);
                // RawSpeed may write diagnostics on stdout. The only writer for
                // binary replies is duplicated directly into this specific child.
                Drain(child.StandardOutput.BaseStream);
                input=new BinaryWriter(child.StandardInput.BaseStream);
                var pipe=new AnonymousPipeServerStream(PipeDirection.In,HandleInheritability.None);
                output=new BinaryReader(pipe);
                IntPtr handle;
                if(!DuplicateHandle(GetCurrentProcess(),pipe.ClientSafePipeHandle,child.Handle,out handle,0,false,2))
                    throw new IOException();
                pipe.DisposeLocalCopyOfClientHandle();
                input.Write(handle.ToInt64());
                input.Flush();
            }
            static async void Drain(Stream stream) {
                try {await stream.CopyToAsync(Stream.Null).ConfigureAwait(false);}
                catch(IOException) {}
                catch(ObjectDisposedException) {}
            }
        }

        internal static int BayerWorker() {
            SetErrorMode(3);
            try {
                if(!Console.IsInputRedirected || !Console.IsOutputRedirected || !CanAccelerate(".arw"))return 1;
                if(LoadLibraryEx(Path.Combine(BayerFolder,BayerDll),IntPtr.Zero,0x900)==IntPtr.Zero ||
                    Bayer.bv_abi()!=1438)return 3;
                using(var request=new BinaryReader(Console.OpenStandardInput()))
                using(var handle=new SafePipeHandle(new IntPtr(request.ReadInt64()),true))
                using(var stream=new AnonymousPipeClientStream(PipeDirection.Out,handle))
                using(var writer=new BinaryWriter(stream)) {
                    var speed=new BayerSpeed();
                    for(;;) {
                        int id=request.ReadInt32();
                        bool gpu=request.ReadBoolean(),background=request.ReadBoolean();
                        bool inspect=request.ReadBoolean();
                        string path=request.ReadString();
                        if(!Path.IsPathRooted(path) || !BayerExtension(Path.GetExtension(path)))return 2;
                        int status=Bayer.Develop(path,gpu,background,speed,writer,handle.DangerousGetHandle(),inspect?request:null);
                        if(status==Bayer.RetryCpu) {
                            // A broken device can fail after writing into the plane.
                            // Reopen now. Avoid provoking the same failure on every shot.
                            speed.Recover(Stopwatch.GetTimestamp());
                            status=Bayer.Develop(path,false,false,speed,writer,handle.DangerousGetHandle(),null);
                        }
                        if(status!=0)return status;
                        writer.Write(id);writer.Flush();
                    }
                }
            } catch(EndOfStreamException){return 0;}
            catch(Exception){return RetryStandard;}
            finally {RawGpuAhd.Release();}
        }
        // No benchmarking on demand. If two full develop stages alone exceed
        // the measured 400 ms culling cadence, use a real speculative neighbour
        // of the same shape to compare CPU. Never sleep or develop a file twice
        // to collect a time. Re-probe after the current pressure episode.
        internal sealed class BayerSpeed {
            long retry;
            int previousW,previousH;
            double slow,compare;
            internal void Recover(long now) {
                retry=now+30L*Stopwatch.Frequency;
                slow=compare=0;
            }
            internal bool Gpu(int w,int h,bool background,long now) {
                if(previousW!=w || previousH!=h) {
                    previousW=w;previousH=h;slow=compare=0;
                }
                return now>=retry && (!background || compare==0);
            }
            internal void Record(bool gpu,double ms,long now) {
                if(!gpu) {
                    if(compare!=0 && ms<compare)Recover(now);
                    compare=slow=0;
                } else if(ms<=400)compare=slow=0;
                else {
                    if(slow>0)compare=Math.Min(ms,slow);
                    slow=ms;
                }
            }
        }
        // These imports must never bind to the ordinary or RAF LibRaw build.
        static partial class Bayer {
            internal const int RetryCpu=13;
            [DllImport(BayerDll,CallingConvention=C)] internal static extern int bv_abi();
            [DllImport(BayerDll,CallingConvention=C)] static extern IntPtr bv_region_init();
            [DllImport(BayerDll,CallingConvention=C)] static extern int bv_setup(IntPtr ctx,int threads,int reserved);
            [DllImport(BayerDll,CallingConvention=C)] static extern int bv_lanes(int threads);
            [DllImport(BayerDll,CallingConvention=C)] static extern int bv_select(IntPtr ctx);
            [DllImport(BayerDll,CallingConvention=C)] static extern int bv_used(IntPtr ctx);
            [DllImport(BayerDll,CallingConvention=C,CharSet=CharSet.Unicode,ExactSpelling=true)]
            static extern int libraw_open_wfile(IntPtr ctx,string file);
            [DllImport(BayerDll,CallingConvention=C)] static extern int libraw_get_raw_width(IntPtr ctx);
            [DllImport(BayerDll,CallingConvention=C)] static extern int libraw_get_raw_height(IntPtr ctx);
            [DllImport(BayerDll,CallingConvention=C)] static extern int libraw_get_iwidth(IntPtr ctx);
            [DllImport(BayerDll,CallingConvention=C)] static extern int libraw_get_iheight(IntPtr ctx);
            [DllImport(BayerDll,CallingConvention=C)] static extern int libraw_unpack(IntPtr ctx);
            [DllImport(BayerDll,CallingConvention=C)] static extern void libraw_recycle_datastream(IntPtr ctx);
            [DllImport(BayerDll,CallingConvention=C)] static extern int libraw_dcraw_process(IntPtr ctx);
            [DllImport(BayerDll,CallingConvention=C)] static extern IntPtr libraw_dcraw_make_mem_image(IntPtr ctx,ref int error);
            [DllImport(BayerDll,CallingConvention=C)] static extern void libraw_dcraw_clear_mem(IntPtr pixels);
            [DllImport(BayerDll,CallingConvention=C)] static extern void libraw_close(IntPtr ctx);

            internal const int GeometryOffer=-1442;
            internal static int Develop(string path,bool gpu,bool background,BayerSpeed speed,BinaryWriter writer,IntPtr pipe,BinaryReader request) {
                IntPtr raw=bv_region_init(),image=IntPtr.Zero;
                if(raw==IntPtr.Zero)return RetryStandard;
                try {
                    if(bv_setup(raw,1,0)!=1 || libraw_open_wfile(raw,path)!=0)return RetryStandard;
                    int rs=bv_select(raw);
                    if(rs<0 || rs>2)return RetryStandard;
                    // Policy 2 describes an already three-channel image. Only the
                    // validated CPU decoder may see this buffer, never Bayer AHD.
                    bool linear=rs==2;
                    if(linear) {rs=0;gpu=false;}
                    int w=libraw_get_iwidth(raw),h=libraw_get_iheight(raw);
                    long area=Math.Max(Area(w,h),Area(libraw_get_raw_width(raw),libraw_get_raw_height(raw)));
                    // 256x256 AHD tile per lane, step 250. The pair can overlap
                    // unpack/develop with transfer. Never allocate lanes with no work.
                    const long tile=256*256*26;
                    // Linear: 8 bytes per input pixel plus 8 working, 3 RGB,
                    // and headroom for the padded rows in these two layouts.
                    long room=Available()-(linear?20L:18L)*area;
                    if(room<0)return RetryStandard;
                    int lanes=(int)Math.Min(linear?Environment.ProcessorCount:room/tile,Math.Min(Environment.ProcessorCount,1+(h-8)/250));
                    if(lanes<1 || bv_lanes(lanes)!=lanes)return RetryStandard;
                    // Dimensions and the sensor route are known before GPU startup
                    // and unpack. A foreground request can now give the idle worker
                    // this much more lead time without waiting for the focus tile.
                    if(request!=null && !background) {
                        writer.Write(GeometryOffer);writer.Write(w);writer.Write(h);writer.Flush();
                    }
                    gpu=gpu && speed.Gpu(w,h,background,Stopwatch.GetTimestamp()) && RawGpuAhd.TryPrepare(w,h);
                    if(!gpu)RawGpuAhd.Release();
                    if(libraw_unpack(raw)!=0 || bv_used(raw)!=rs)return RetryStandard;
                    libraw_recycle_datastream(raw);
                    if(!linear && request!=null && !OfferView(raw,w,h,writer,pipe,request))return RetryStandard;
                    var clock=Stopwatch.StartNew();
                    if(gpu) {
                        try {if(RawGpuAhd.Develop(raw)!=0)return RetryCpu;}
                        catch(Exception){return RetryCpu;}
                    } else if(libraw_dcraw_process(raw)!=0)return RetryStandard;
                    if(!linear)speed.Record(gpu,clock.Elapsed.TotalMilliseconds,Stopwatch.GetTimestamp());
                    int error=0;
                    image=libraw_dcraw_make_mem_image(raw,ref error);
                    if(error!=0 || image==IntPtr.Zero)return RetryStandard;
                    libraw_close(raw);raw=IntPtr.Zero;
                    writer.Write(1+rs+(gpu?2:0));
                    return SendImage(writer,pipe,image);
                } finally {
                    if(image!=IntPtr.Zero)libraw_dcraw_clear_mem(image);
                    if(raw!=IntPtr.Zero)libraw_close(raw);
                }
            }
        }
    }
}
