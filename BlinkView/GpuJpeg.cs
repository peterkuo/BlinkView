using System;
using System.Collections.Generic;
using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BlinkView {
    // Fast, bounded EXIF scan over JPEG APP1. Malformed metadata falls back to orientation 1.
    static class JpegOrientation {
        static uint U16(byte[] b,int p,bool le) { return le ? (uint)(b[p]|b[p+1]<<8) : (uint)(b[p]<<8|b[p+1]); }
        static uint U32(byte[] b,int p,bool le) { return le ? (uint)(b[p]|b[p+1]<<8|b[p+2]<<16|b[p+3]<<24) : (uint)(b[p]<<24|b[p+1]<<16|b[p+2]<<8|b[p+3]); }
        public static int Read(byte[] b) {
            if(b.Length<4 || b[0]!=255 || b[1]!=216) return 1;
            int p=2;
            while(p+4<=b.Length) {
                if(b[p++]!=255) return 1;
                while(p<b.Length && b[p]==255) p++;
                if(p>=b.Length) break;
                int marker=b[p++];
                if(marker==218 || marker==217) break;
                if(marker==1 || (marker>=208 && marker<=215)) continue;
                if(p+2>b.Length) break;
                int size=(b[p]<<8)|b[p+1];
                if(size<2 || size>b.Length-p) break;
                int end=p+size, data=p+2;
                if(marker==225 && end-data>=14 && b[data]==69 && b[data+1]==120 && b[data+2]==105 && b[data+3]==102 && b[data+4]==0 && b[data+5]==0) {
                    int t=data+6; bool le=b[t]==73 && b[t+1]==73;
                    if(!le && !(b[t]==77 && b[t+1]==77)) return 1;
                    if(U16(b,t+2,le)!=42) return 1;
                    long ifd=(long)t+U32(b,t+4,le);
                    if(ifd<t || ifd+2>end) return 1;
                    int count=(int)U16(b,(int)ifd,le);
                    for(int i=0;i<count;i++) {
                        long entry=ifd+2+(long)i*12; if(entry+12>end) break;
                        int e=(int)entry;
                        if(U16(b,e,le)==274 && U16(b,e+2,le)==3 && U32(b,e+4,le)==1) {
                            int value=(int)U16(b,e+8,le); return value>=1 && value<=8?value:1;
                        }
                    }
                }
                p=end;
            }
            return 1;
        }
    }
    static class FileBytes {
        [ThreadStatic] internal static Action<byte[]> ObserveLargeInput;
        sealed class InputLimitException : IOException {
            public InputLimitException():base("檔案超過 512 MiB；此版本不載入如此大的單檔。") {}
        }
        internal static int CheckedLength(long length) {
            if(length>512L*1024*1024)throw new InputLimitException();
            return checked((int)length);
        }
        public static byte[] Read(string path) {
            for(int attempt=0;attempt<3;attempt++) {
                try {
                    using(var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,1024*1024,FileOptions.SequentialScan)) {
                        var data=new byte[CheckedLength(file.Length)]; int used=0;
                        if(data.Length>=85000 && ObserveLargeInput!=null)ObserveLargeInput(data);
                        while(used<data.Length) { int n=file.Read(data,used,data.Length-used); if(n==0) throw new EndOfStreamException("讀取時檔案已變更。"); used+=n; }
                        return data;
                    }
                } catch(InputLimitException) { throw; }
                catch(FileNotFoundException) { throw; }
                catch(DirectoryNotFoundException) { throw; }
                catch(IOException) {
                    if(attempt>=2 || !File.Exists(path)) throw;
                    RetryDelay(attempt);
                } catch(UnauthorizedAccessException) {
                    if(attempt>=2 || !File.Exists(path)) throw;
                    RetryDelay(attempt);
                }
            }
            throw new IOException("無法讀取檔案。");
        }
        static void RetryDelay(int attempt) {
            var token=ArchiveScope.Token;
            int ms=80*(attempt+1);
            if(!token.CanBeCanceled)Thread.Sleep(ms);
            else if(token.WaitHandle.WaitOne(ms))token.ThrowIfCancellationRequested();
        }
    }
    static class GpuJpeg {
        [StructLayout(LayoutKind.Sequential)]
        struct Image { public IntPtr C0,C1,C2,C3; public UIntPtr P0,P1,P2,P3; }
        const string Driver="nvcuda.dll", Codec="nvjpeg64_12.dll";
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern IntPtr LoadLibraryEx(string path,IntPtr file,uint flags);
        [DllImport(Driver)] static extern int cuInit(uint flags);
        [DllImport(Driver)] static extern int cuDeviceGetCount(out int count);
        [DllImport(Driver)] static extern int cuDeviceGet(out int device,int ordinal);
        [DllImport(Driver)] static extern int cuDeviceGetAttribute(out int value,int attribute,int device);
        [DllImport(Driver)] static extern int cuDeviceTotalMem_v2(out UIntPtr bytes,int device);
        [DllImport(Driver)] static extern int cuDeviceGetLuid(out long luid,out uint nodes,int device);
        [DllImport(Driver,CharSet=CharSet.Ansi)] static extern int cuDeviceGetName(StringBuilder name,int len,int device);
        [DllImport(Driver)] static extern int cuDevicePrimaryCtxRetain(out IntPtr ctx,int device);
        [DllImport(Driver)] static extern int cuDevicePrimaryCtxRelease_v2(int device);
        [DllImport(Driver)] static extern int cuCtxSetCurrent(IntPtr ctx);
        [DllImport(Driver)] static extern int cuCtxPushCurrent_v2(IntPtr ctx);
        [DllImport(Driver)] static extern int cuCtxPopCurrent_v2(out IntPtr ctx);
        [DllImport(Driver,CharSet=CharSet.Ansi)] static extern int cuDeviceGetPCIBusId(StringBuilder pci,int size,int device);
        // WDDM may offer CUDA more virtual memory than is physically free.
        // NVML is optional. Match the CUDA device by PCI ID, never by ordinal.
        [DllImport("nvml.dll"),DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlInit_v2();
        [DllImport("nvml.dll",CharSet=CharSet.Ansi),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int nvmlDeviceGetHandleByPciBusId_v2(string pci,out IntPtr device);
        [StructLayout(LayoutKind.Sequential)] struct Usage {public uint version;public ulong total,reserved,free,used;}
        [DllImport("nvml.dll"),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int nvmlDeviceGetMemoryInfo_v2(IntPtr device,ref Usage usage);
        [DllImport(Driver)] static extern int cuCtxGetStreamPriorityRange(out int least,out int greatest);
        [DllImport(Driver)] static extern int cuModuleLoadData(out IntPtr module,byte[] data);
        [DllImport(Driver)] static extern int cuModuleUnload(IntPtr module);
        [DllImport(Driver,CharSet=CharSet.Ansi)] static extern int cuModuleGetFunction(out IntPtr function,IntPtr module,string name);
        [DllImport(Driver)] static extern int cuStreamCreateWithPriority(out IntPtr stream,uint flags,int priority);
        [DllImport(Driver)] static extern int cuStreamSynchronize(IntPtr stream);
        [DllImport(Driver)] static extern int cuStreamDestroy_v2(IntPtr stream);
        [DllImport(Driver)] static extern int cuMemGetInfo_v2(out UIntPtr free,out UIntPtr total);
        [DllImport(Driver)] static extern int cuMemAlloc_v2(out ulong pointer,UIntPtr size);
        [DllImport(Driver)] static extern int cuMemFree_v2(ulong pointer);
        [DllImport(Driver)] static extern int cuMemcpyDtoH_v2(IntPtr destination,ulong source,UIntPtr size);
        [DllImport(Driver)] static extern int cuMemcpyHtoD_v2(ulong destination,IntPtr source,UIntPtr size);
        [DllImport(Driver)] static extern int cuGetErrorString(int result,out IntPtr message);
        [DllImport(Driver)] static extern int cuLaunchKernel(IntPtr function,uint gx,uint gy,uint gz,uint bx,uint by,uint bz,uint shared,IntPtr stream,IntPtr parameters,IntPtr extra);
        [DllImport(Codec)] static extern int nvjpegCreateSimple(out IntPtr handle);
        [DllImport(Codec)] static extern int nvjpegDestroy(IntPtr handle);
        [DllImport(Codec)] static extern int nvjpegJpegStateCreate(IntPtr handle,out IntPtr state);
        [DllImport(Codec)] static extern int nvjpegJpegStateDestroy(IntPtr state);
        [DllImport(Codec)] static extern int nvjpegGetImageInfo(IntPtr handle,IntPtr bytes,UIntPtr length,out int components,out int sampling,[Out]int[] widths,[Out]int[] heights);
        [DllImport(Codec)] static extern int nvjpegDecode(IntPtr handle,IntPtr state,IntPtr bytes,UIntPtr length,int output,ref Image image,IntPtr stream);
        static readonly object initGate=new object();
        static volatile bool initialized;
        internal static bool IsReady {get{return initialized;}}
        static volatile string unavailable;
        internal static bool Unavailable {get {return unavailable!=null;}}
        static IntPtr context,module,kernel;
        static int leastPriority,highPriority;
        static volatile string gpuName="尚未初始化";
        [ThreadStatic] static Session session;
        [ThreadStatic] internal static int PreloadSlot;
        [ThreadStatic] internal static bool AggressivePreload;
        [ThreadStatic] internal static bool GridPreview;
        public static bool NeedsSession {get{return (session==null||session.Retired)&&unavailable==null;}}
        internal static long ThreadWorkspaceBytes {get{return session==null||session.Retired?0:session.Footprint;}}
        public static string DeviceName { get { string failure=unavailable; return failure==null?gpuName:"GPU 不可用："+failure; } }
        static void Cuda(int code,string stage) {
            if(code==0) return;
            IntPtr message; string text=cuGetErrorString(code,out message)==0?Marshal.PtrToStringAnsi(message):code.ToString();
            throw new InvalidOperationException(stage+"："+text+" ("+code+")");
        }
        static void Jpeg(int code,string stage) { if(code!=0) throw new InvalidOperationException(stage+"：nvJPEG status "+code); }
        // One primary context per process. The monitor is a preference at
        // first use only. SingleGpuPool.Warm validates each actual output.
        internal sealed class DeviceChoice {
            public int Device=-1;
            long capacity;
            bool matched;
            public void Offer(int device,int major,int minor,long bytes,long luid,long monitorLuid) {
                if(major<7 || (major==7 && minor<5))return; // gpu_preview.ptx targets sm_75
                bool match=monitorLuid!=0 && luid==monitorLuid;
                if(Device>=0 && (match!=matched?matched:bytes<=capacity))return;
                Device=device;capacity=bytes;matched=match;
            }
        }
        static long MonitorLuid(IntPtr monitor) {
            try {
                using(var api=new SharpDX.Direct3D9.Direct3DEx()) {
                    for(int i=0;i<api.AdapterCount;i++)
                        if(api.GetAdapterMonitor(i)==monitor)return api.GetAdapterLuid(i);
                }
            } catch(Exception ex) {AppLog.Write("GPU JPEG","Cannot match monitor to CUDA adapter",ex);}
            return 0;
        }
        static int ChooseDevice(int count,SingleGpuPool direct) {
            const int ComputeMajor=75,ComputeMinor=76; // CUdevice_attribute
            long monitor=count>1&&direct!=null&&direct.MonitorHandle!=IntPtr.Zero?MonitorLuid(direct.MonitorHandle):0;
            var choice=new DeviceChoice();
            for(int i=0;i<count;i++) {
                int d,major,minor;
                if(cuDeviceGet(out d,i)!=0 || cuDeviceGetAttribute(out major,ComputeMajor,d)!=0 ||
                   cuDeviceGetAttribute(out minor,ComputeMinor,d)!=0)continue;
                long luid=0;uint nodes;UIntPtr total;
                if(monitor!=0&&cuDeviceGetLuid(out luid,out nodes,d)!=0)luid=0;
                long bytes=count>1&&cuDeviceTotalMem_v2(out total,d)==0?(long)total.ToUInt64():0;
                choice.Offer(d,major,minor,bytes,luid,monitor);
            }
            if(choice.Device<0)throw new InvalidOperationException("找不到 NVIDIA CUDA 顯卡");
            return choice.Device;
        }
        static void Initialize(SingleGpuPool direct) {
            lock(initGate) {
                if(unavailable!=null) throw new InvalidOperationException(unavailable);
                if(initialized) return;
                try {
                    Cuda(cuInit(0),"CUDA 初始化");
                    int count; Cuda(cuDeviceGetCount(out count),"CUDA 裝置");
                    int device=ChooseDevice(count,direct);
                    var deviceName=new StringBuilder(256);
                    Cuda(cuDeviceGetName(deviceName,deviceName.Capacity,device),"GPU 名稱");
                    gpuName=deviceName.ToString();
                    string folder=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"native");
                    foreach(string name in new [] { "cudart64_12.dll","nvjpeg64_12.dll" }) {
                        if(LoadLibraryEx(Path.Combine(folder,name),IntPtr.Zero,0x1100)==IntPtr.Zero)
                            throw new InvalidOperationException("無法載入 "+name+"，Win32 error "+Marshal.GetLastWin32Error());
                    }
                    using(var resource=Assembly.GetExecutingAssembly().GetManifestResourceStream("BlinkView.gpu_preview.ptx")) {
                        if(resource==null) throw new InvalidOperationException("缺少 GPU 縮圖程式");
                        byte[] ptx=new byte[checked((int)resource.Length+1)]; int offset=0;
                        while(offset<resource.Length) { int n=resource.Read(ptx,offset,(int)resource.Length-offset); if(n==0) throw new EndOfStreamException(); offset+=n; }
                        LoadPreview(device,ptx);
                    }
                    selectedDevice=device;
                    initialized=true;
                } catch(Exception ex) { unavailable=ex.Message; throw; }
            }
        }
        static void LoadPreview(int device,byte[] ptx) {
            IntPtr ctx;
            Cuda(cuDevicePrimaryCtxRetain(out ctx,device),"GPU context");
            try {
                Cuda(cuCtxPushCurrent_v2(ctx),"GPU context");
                try {
                    Cuda(cuCtxGetStreamPriorityRange(out leastPriority,out highPriority),"GPU 優先序");
                    Cuda(cuModuleLoadData(out module,ptx),"GPU 縮圖初始化（需相容 CUDA 12.9 的 NVIDIA 驅動）");
                    try {Cuda(cuModuleGetFunction(out kernel,module,"preview_bgra"),"GPU 縮圖函式");}
                    catch {cuModuleUnload(module);throw;}
                } finally {IntPtr popped;cuCtxPopCurrent_v2(out popped);}
                context=ctx;
            } catch {cuDevicePrimaryCtxRelease_v2(device);throw;}
        }
        static int selectedDevice,probing;
        static IntPtr nvml;
        static long FreeBytes() {
            UIntPtr free,total;
            Cuda(cuMemGetInfo_v2(out free,out total),"顯存資訊");
            long bytes=(long)free.ToUInt64();
            try {
                if(Interlocked.CompareExchange(ref probing,1,0)==0) {
                    var pci=new StringBuilder(32);IntPtr device;
                    if(cuDeviceGetPCIBusId(pci,pci.Capacity,selectedDevice)==0&&nvmlInit_v2()==0&&
                       nvmlDeviceGetHandleByPciBusId_v2(pci.ToString(),out device)==0)
                        Interlocked.Exchange(ref nvml,device);
                }
                var handle=Interlocked.CompareExchange(ref nvml,IntPtr.Zero,IntPtr.Zero);
                if(handle!=IntPtr.Zero) {
                    var u=new Usage {version=(uint)Marshal.SizeOf(typeof(Usage))|(2u<<24)};
                    if(nvmlDeviceGetMemoryInfo_v2(handle,ref u)==0&&u.total>0)bytes=Math.Min(bytes,(long)u.free);
                }
            } catch(DllNotFoundException) {} catch(EntryPointNotFoundException) {Interlocked.Exchange(ref nvml,IntPtr.Zero);}
              catch(BadImageFormatException) {}
            return bytes;
        }
        internal const string BusyReason="GPU 暫存空間使用中";
        // Only grow on demand. A concurrent allocation may already be included
        // in free bytes. Bound by both the latest sample and the previous
        // sample less promised growth, rather than subtracting growth twice.
        internal sealed class GrowthBudget {
            int pending;
            long remaining;
            public int Epoch {get;private set;}
            public bool TryReserve(long free,long growth,long room) {
                long available=pending==0?free:Math.Min(free,remaining);
                if(available<growth || available-growth<room)return false;
                remaining=available-growth;pending++;return true;
            }
            // 0 denied, 1 ordinary, 2 borrowed. Try the unchanged admission
            // first. Both choices debit exactly the same incremental bytes.
            public int Admit(long free,long growth,long room,long outputRoom,bool allowBorrow) {
                if(TryReserve(free,growth,room))return 1;
                return allowBorrow&&outputRoom>0&&outputRoom<room&&TryReserve(free,growth,outputRoom)?2:0;
            }
            public void Finish() {if(--pending==0)Epoch++;}
        }
        static readonly GrowthBudget growthBudget=new GrowthBudget();
        static readonly object workGate=new object();
        static readonly List<Session> idle=new List<Session>();
        static int generation,occupied;
        static long allocated,previousFitCost,previousOutputRoom,previousGridCost;
        internal static int OccupiedSlots {get {return Volatile.Read(ref occupied);}}
        // Process lifetime. Count only the interval from submitting nvJPEG to
        // stream completion, excluding IO, buffer setup, resize and D3D upload.
        // Overlapping host requests do not imply simultaneous hardware execution.
        internal static int InFlightDecodes,PeakDecodes,InFlightPreloads,PeakPreloads;
        static void Enter(ref int active,ref int peak) {
            int n=Interlocked.Increment(ref active),seen=Volatile.Read(ref peak);
            while(seen<n) {
                int before=Interlocked.CompareExchange(ref peak,n,seen);
                if(before==seen)break;
                seen=before;
            }
        }
        static void BeginDecode(bool preload) {
            Enter(ref InFlightDecodes,ref PeakDecodes);
            if(preload)Enter(ref InFlightPreloads,ref PeakPreloads);
        }
        static void EndDecode(bool preload) {
            if(preload)Interlocked.Decrement(ref InFlightPreloads);
            Interlocked.Decrement(ref InFlightDecodes);
        }
        internal static long Forecast(long last,long current) {
            // A single smaller image between two large ones must not open
            // several new lanes. A sustained size change wins on the next fit.
            return Math.Max(last,current);
        }
        // Advisory for the next photo only. Count resident workspace once.
        // Admission for the actual JPEG still uses its own header and free bytes.
        internal static volatile int AheadSlots=Int32.MaxValue;
        internal static volatile int GridSlots=Int32.MaxValue;
        static long gridSampleTime;
        internal static volatile int StreamingSlots;
        internal static volatile int AggressiveSlots;
        internal static int AggressiveAdmissions;
        // A burst may borrow part of the margin for a second nvJPEG
        // workspace. Still protect two full source-sized BGRA outputs
        // (source and ICC view) plus the incoming direct-display texture.
        // A jump requiring a separate full decoder may have to retire an
        // idle session or use the ordinary CPU fallback.
        internal static long OutputRoom(long rgbBytes,long texture) {
            return rgbBytes/3*8+texture;
        }
        // A grid -> fit hand-off can still have several grid decoders
        // resident. Use the actual output forecast across view changes,
        // keeping the larger of the two margins, never charging both.
        internal static long GrowthRoom(int others,long foreground,long speculative) {
            return others>0?Math.Max(foreground,speculative):0;
        }
        internal static int BurstSlots(long free,long reusable,long cost,long outputRoom) {
            int normal=Slots(free,reusable,cost);
            if(cost<=0 || outputRoom<=0 || outputRoom>=cost)return normal;
            return (int)Math.Min(Int32.MaxValue,Math.Max(normal,(free+reusable-outputRoom)/cost));
        }
        internal static int ReuseSlots(long free,long reusable,long cost,int workers) {
            int normal=Slots(free,reusable,cost);
            if(cost<=0 || workers<=normal)return normal;
            return Math.Min(workers,(int)((free+reusable)/cost));
        }
        internal static int Slots(long free,long resident,long cost) {
            if(cost<=0)return Int32.MaxValue;
            return (int)Math.Min(Int32.MaxValue,Math.Max(1,(free+resident)/cost-1));
        }
        // A large thread-local workspace cannot serve several small decodes
        // at once. Free bytes can still fund any number of additional workers.
        internal static long ReusableBytes(long resident,int workers,long cost) {
            return Math.Min(resident,workers*cost);
        }
        // Under workGate. Same physical workspaces, separate histories:
        // small grid thumbnails do not justify a burst of single-view decodes.
        static int PublishSlots(bool grid,long cost,long foreground,long free,long resident) {
            long forecast=Forecast(grid?previousGridCost:previousFitCost,cost);
            long reusable=ReusableBytes(resident,occupied,forecast);
            int slots=Slots(free,reusable,forecast);
            if(grid) {
                previousGridCost=cost;
                GridSlots=slots;
            } else {
                previousFitCost=cost;
                StreamingSlots=ReuseSlots(free,reusable,forecast,occupied);
                AggressiveSlots=BurstSlots(free,reusable,forecast,foreground);
                AheadSlots=slots;
            }
            return slots;
        }
        // Loader keeps the lowest numbered workers active as its limit drops.
        // Prefer retiring a parked worker, then the largest of equal rank.
        internal static bool RetireFirst(int rank,long bytes,int otherRank,long otherBytes) {
            return rank!=otherRank?rank>otherRank:bytes>otherBytes;
        }
        sealed class Session : IDisposable {
            public IntPtr Handle,State,Stream;
            public ulong Full,Small;
            long fullSize,smallSize,previewOutput;
            ulong cubePointer;
            long cubeCapacity;
            long workspace,charged;
            public long FitCost;
            public bool ReturnLoan;
            bool borrowed;
            long outputRoom;
            public void Sample(long cost,bool grid) {
                if(cost<=0)return;
                // Coalesce identical advisory requests from the same frame.
                // Buffers always obtains a fresh measurement for actual growth.
                if(grid) {
                    lock(workGate) {
                        if(Generation!=generation)return;
                        long now=Stopwatch.GetTimestamp();
                        if(previousGridCost==cost&&now-gridSampleTime<Stopwatch.Frequency/60)return;
                        gridSampleTime=now;
                    }
                }
                long ready=Interlocked.Read(ref allocated);
                try {
                    long free=FreeBytes();
                    Session retire=null;
                    lock(workGate) {
                        if(Generation!=generation)return;
                        long foreground=Forecast(previousOutputRoom,outputRoom);
                        if(!grid)previousOutputRoom=outputRoom;
                        long resident=Math.Min(ready,Interlocked.Read(ref allocated));
                        int slots=PublishSlots(grid,cost,foreground,free,resident);
                        // Display textures continue to arrive after the initial
                        // allocations. Return one idle workspace if those
                        // textures have consumed the visible decode margin.
                        if(free<(AggressivePreload?foreground:cost)&&occupied>slots) {
                            foreach(var other in idle)if(other.PreferRelease(retire))retire=other;
                            // When all streams are busy the extra worker can
                            // give its own loan back as soon as it completes.
                            if(borrowed&&PreferRelease(retire)){ReturnLoan=true;retire=null;}
                            if(ReturnLoan||(retire!=null&&retire.borrowed))StreamingSlots=Math.Min(StreamingSlots,occupied-1);
                            if(retire!=null){idle.Remove(retire);retire.Detach();}
                        }
                    }
                    if(retire!=null)ReleaseIdle(new[]{retire});
                } catch(InvalidOperationException) { /* Keep the last valid sample. */ }
            }
            void Charge(long size) {Interlocked.Add(ref allocated,size-charged);charged=size;}
            // Caller holds workGate. From now on no worker can reuse these
            // bytes, even if the driver is still freeing them on another thread.
            public void Detach() {
                Retired=true;
                if(Reserved){growthBudget.Finish();Reserved=false;}
                if(occupiedSlot){occupied--;occupiedSlot=false;}
                Charge(0);
            }
            public volatile bool Retired;
            public int Generation;
            public bool Reserved,DropOutput;
            bool occupiedSlot,speculativeSlot;
            readonly int worker=PreloadSlot;
            int Rank {get{return speculativeSlot?Math.Max(0,worker):-1;}}
            public bool PreferRelease(Session other) {
                return Footprint>0 && (other==null||RetireFirst(Rank,Footprint,other.Rank,other.Footprint));
            }
            public long Footprint {get {return fullSize+smallSize+cubeCapacity+workspace;}}
            DisplayCube uploadedCube;
            public unsafe ulong UploadCube(DisplayCube cube) {
                if(cube==null)return 0;
                if(!Object.ReferenceEquals(cube,uploadedCube)) {
                    var nodes=cube.Nodes;
                    Grow(ref cubePointer,ref cubeCapacity,nodes.Length);
                    uploadedCube=null;
                    fixed(byte* pixels=nodes) Cuda(cuMemcpyHtoD_v2(cubePointer,(IntPtr)pixels,new UIntPtr((uint)nodes.Length)),"ICC LUT upload");
                    uploadedCube=cube;
                }
                return cubePointer;
            }
            public Session() {
                try {
                    Cuda(cuCtxSetCurrent(context),"GPU context");
                    int priority=(Thread.CurrentThread.Name??"").Contains("preload")?leastPriority:highPriority;
                    Cuda(cuStreamCreateWithPriority(out Stream,1,priority),"GPU stream");
                    Jpeg(nvjpegCreateSimple(out Handle),"nvJPEG 初始化");
                    Jpeg(nvjpegJpegStateCreate(Handle,out State),"nvJPEG 狀態");
                } catch { Dispose(); throw; }
            }
            void Grow(ref ulong pointer,ref long capacity,long need) {
                if(capacity>=need) return;
                if(pointer!=0) { Cuda(cuMemFree_v2(pointer),"釋放 GPU 緩衝"); pointer=0; capacity=0; }
                Cuda(cuMemAlloc_v2(out pointer,new UIntPtr((ulong)need)),"配置顯存"); capacity=need;
            }
            public void Buffers(long full,long small,long lut,bool speculative,bool original,long texture) {
                // nvJPEG does not expose the decoder's workspace size. For
                // progressive RGB the measured high water was 878 MiB at
                // 8742x11656, about three bytes per channel per source pixel.
                long scratch=full*3;
                FitCost=full+scratch+small+lut;
                outputRoom=OutputRoom(full,texture);
                long growth=Math.Max(0,full-fullSize)+Math.Max(0,small-smallSize)+
                    Math.Max(0,lut-cubeCapacity)+Math.Max(0,scratch-workspace);
                if(growth>0) {
                    // Keep the foreground margin across retries. Recheck
                    // with the actual header even when the scheduler has
                    // granted a speculative worker an extra slot.
                    bool burst=speculative&&AggressivePreload&&!original;
                    while(true) {
                        int sampled;
                        lock(workGate)sampled=growthBudget.Epoch;
                        long free=FreeBytes();
                        Session old=null;
                        lock(workGate) {
                            // Another allocation completed while probing the
                            // driver. Its reservation can no longer protect us.
                            if(sampled!=growthBudget.Epoch)continue;
                            int others=occupied-(occupiedSlot?1:0);
                            long foreground=Forecast(previousOutputRoom,outputRoom);
                            long room=GrowthRoom(others,foreground,
                                speculative&&(!occupiedSlot||borrowed)?FitCost:0);
                            int admission=growthBudget.Admit(free,growth,room,
                                foreground,burst&&Generation==generation);
                            if(admission!=0) {
                                Reserved=true;
                                if(admission==2&&!occupiedSlot) {
                                    borrowed=true;
                                    Interlocked.Increment(ref AggressiveAdmissions);
                                }
                                if(!occupiedSlot){occupiedSlot=true;occupied++;}
                                break;
                            }
                            // A different worker may have won this turn. Reclaim an
                            // idle background workspace first. An idle foreground
                            // slot can yield only if its replacement reserves room
                            // for foreground work again on the next check.
                            foreach(var s in idle)
                                if(s.PreferRelease(old) && (!speculative||s.speculativeSlot||
                                   room>0&&free+s.Footprint>=growth+room))old=s;
                            if(old==null)throw new InvalidOperationException(others>0?BusyReason:"GPU 暫存空間不足");
                            idle.Remove(old);old.Detach();
                        }
                        old.Dispose();
                    }
                }
                // A preload worker may have lent its slot to a visible grid
                // cell. Retirement follows the latest use, not the first.
                speculativeSlot=speculative;
                Grow(ref Full,ref fullSize,full);Grow(ref Small,ref smallSize,small);
                workspace=Math.Max(workspace,scratch);
                // Keep a reused preview buffer for a small original. An
                // occasional zoom must not pin two full BGRA copies forever.
                if(!original)previewOutput=small;
                DropOutput=original&&smallSize>previewOutput;
            }
            public void CompleteGrowth() {
                if(!Reserved)return;
                Charge(Footprint);
                lock(workGate)growthBudget.Finish();
                Reserved=false;
            }
            public void ReleaseOutput() {
                Cuda(cuMemFree_v2(Small),"釋放 GPU 緩衝");Small=0;smallSize=0;DropOutput=false;
                Charge(Footprint);
            }
            public void Dispose() {
                if(context!=IntPtr.Zero) cuCtxSetCurrent(context);
                if(Stream!=IntPtr.Zero) cuStreamSynchronize(Stream);
                if(State!=IntPtr.Zero) { nvjpegJpegStateDestroy(State); State=IntPtr.Zero; }
                if(Handle!=IntPtr.Zero) { nvjpegDestroy(Handle); Handle=IntPtr.Zero; }
                if(Full!=0) { cuMemFree_v2(Full); Full=0; }
                if(Small!=0) { cuMemFree_v2(Small); Small=0; }
                if(cubePointer!=0) { cuMemFree_v2(cubePointer); cubePointer=0; uploadedCube=null; }
                if(Stream!=IntPtr.Zero) { cuStreamDestroy_v2(Stream); Stream=IntPtr.Zero; }
            }
        }
        public static void ReleaseThread() {
            var old=session;session=null;
            if(old==null)return;
            lock(workGate) {
                if(old.Retired)return;
                idle.Remove(old);old.Detach();
            }
            old.Dispose();
        }
        // Decode states stay on their original workers. Only completed idle
        // sessions may be detached and destroyed by a different worker.
        static void BeginSession(SingleGpuPool direct) {
            Initialize(direct); Cuda(cuCtxSetCurrent(context),"GPU context");
            if(direct!=null)direct.Warm();
            int epoch;
            lock(workGate) {
                epoch=generation;
                if(session!=null) {
                    if(session.Retired)session=null;
                    else idle.Remove(session);
                }
            }
            if(session==null)session=new Session();
            session.Generation=epoch;
        }
        static void EndSession() {
            session.CompleteGrowth();
            if(session.DropOutput)session.ReleaseOutput();
            lock(workGate) {
                if(session.Generation==generation&&!session.ReturnLoan) {idle.Add(session);return;}
            }
            ReleaseThread();
        }
        // Safe on the UI thread. No GPU or driver calls under workGate.
        internal static void TrimIdle() {
            Session[] dispose;
            lock(workGate) {
                generation++;previousFitCost=previousGridCost=0;previousOutputRoom=0;
                AheadSlots=GridSlots=Int32.MaxValue;StreamingSlots=0;AggressiveSlots=0;
                if(idle.Count==0)return;
                dispose=idle.ToArray();idle.Clear();
                foreach(var s in dispose)s.Detach();
            }
            ReleaseIdle(dispose);
        }
        static void ReleaseIdle(Session[] dispose) {
            ThreadPool.QueueUserWorkItem(delegate {
                try {
                    bool pushed=cuCtxPushCurrent_v2(context)==0;
                    try {foreach(var s in dispose)s.Dispose();}
                    finally {if(pushed){IntPtr popped;cuCtxPopCurrent_v2(out popped);}}
                } catch(Exception ex) {AppLog.Write("GPU JPEG","Releasing idle decoder",ex);}
            });
        }
        internal static void PrepareSession(SingleGpuPool direct) {
            BeginSession(direct);EndSession();
        }
        // A failure after reading a large file must not perform the same I/O
        // or allocate a second compressed copy for the CPU fallback.
        internal static bool TryPhoto(string path,int edge,PhotoDisplay display,out Picture picture,
            out string reason,out byte[] bytes,out long readMs) {
            bytes=null;readMs=0;
            if(unavailable!=null){picture=null;reason=unavailable;return false;}
            var clock=Stopwatch.StartNew();
            bytes=FileBytes.Read(path);readMs=clock.ElapsedMilliseconds;
            return TryReadBytes(bytes,edge,0,"GPU","JPEG",readMs,0,out picture,out reason,display);
        }
        public static bool TryRead(string path,int edge,out Picture picture,out string reason,PhotoDisplay display=null) {
            if(unavailable!=null) {picture=null;reason=unavailable;return false;}
            try { picture=Read(path,edge,display); reason=null; return true; }
            catch(Exception ex) { reason=ex.Message; picture=null; try { ReleaseThread(); } catch { } return false; }
        }
        public static bool TryReadBytes(byte[] encoded,int edge,int orientationOverride,string engineLabel,string formatLabel,long readMs,long probeMs,out Picture picture,out string reason,PhotoDisplay display=null) {
            try { picture=ReadBytes(encoded,edge,orientationOverride,engineLabel,formatLabel,readMs,probeMs,display); reason=null; return true; }
            catch(Exception ex) { reason=ex.Message; picture=null; try { ReleaseThread(); } catch { } return false; }
        }
        public static unsafe Picture Read(string path,int edge,PhotoDisplay display=null) {
            var ioClock=Stopwatch.StartNew();
            byte[] encoded=FileBytes.Read(path);
            long io=ioClock.ElapsedMilliseconds;
            return ReadBytes(encoded,edge,0,"GPU","JPEG",io,0,display);
        }
        public static unsafe Picture ReadBytes(byte[] encoded,int edge,int orientationOverride,string engineLabel,string formatLabel,long io,long probeMs,PhotoDisplay display=null) {
            var clock=Stopwatch.StartNew();
            var direct=SingleGpuPool.Current;
            BeginSession(direct);
            try {
                var picture=Decode(encoded,edge,orientationOverride,engineLabel,formatLabel,io,probeMs,display,clock,direct);
                bool grid=GridPreview&&edge>0&&engineLabel=="GPU"&&formatLabel=="JPEG";
                if((grid||(PhotoFit.Current!=null&&edge>640))&&picture.Engine==engineLabel&&session.FitCost>0) {
                    // One newly retained display texture per in-flight lane
                    // must also fit as the WPF display cache fills.
                    long texture=picture.Direct==null?0:4L*picture.PixelWidth*picture.PixelHeight;
                    session.Sample(session.FitCost+texture,grid);
                }
                EndSession();return picture;
            } catch {ReleaseThread();throw;}
        }
        static unsafe Picture Decode(byte[] encoded,int edge,int orientationOverride,string engineLabel,string formatLabel,long io,long probeMs,PhotoDisplay display,Stopwatch clock,SingleGpuPool direct) {
            long init=clock.ElapsedMilliseconds; clock.Restart();
            int orientation=orientationOverride>=1&&orientationOverride<=8?orientationOverride:JpegOrientation.Read(encoded);
            int[] widths=new int[4],heights=new int[4]; int components,sampling,w,h,outw,outh,ow,oh;
            long decoding,resizing,transfer,sourceBitmapMs=0;
            var sourceProfile=PhotoDisplay.JpegProfile(encoded);
            BitmapSource bitmap,prepared=null;
            BitmapSource[] slices=null,preparedSlices=null;
            int sliceHeight=0;
            int pixelBytes;
            fixed(byte* input=encoded) {
                Jpeg(nvjpegGetImageInfo(session.Handle,(IntPtr)input,new UIntPtr((uint)encoded.Length),out components,out sampling,widths,heights),"JPEG 標頭");
                w=widths[0]; h=heights[0];
                if(components!=1 && components!=3) throw new NotSupportedException("此 JPEG 色彩模式交由 CPU 處理");
                if(w<=0 || h<=0 || (long)w*h>TallImagePolicy.MaxFullPixels) throw new NotSupportedException("圖片超過 GPU 路徑的 2.56 億像素上限");
                bool swap=orientation>=5 && orientation<=8; ow=swap?h:w; oh=swap?w:h;
                PhotoFit.Size(ow,oh,1,edge,out outw,out outh);
                // nvJPEG would retain a full-size RGB scratch surface on each
                // decoder thread just to build the small long-photo overview.
                if(PhotoFit.OverviewRows>0 && orientation==1 && oh>ow*TallImagePolicy.TallAspectThreshold &&
                    oh>TallImagePolicy.MaxSliceHeight && outw<ow)
                    return CpuDecoder.ReadMemory(encoded,edge,orientation,"WIC","JPEG",io,probeMs+init);
                var cube=display!=null && (outh<=TallImagePolicy.MaxSliceHeight ||
                    PhotoDisplay.PrepareSlices(outw,outh,PhotoDisplay.SliceBudget))?display.CubeFor(sourceProfile):null;
                bool preload=PdfSource.PriorityScope.Current==PdfSource.RenderPriority.Preload;
                session.Buffers((long)w*h*3,(long)outw*outh*(cube==null?4:8),cube==null?0:cube.Nodes.Length,
                    preload,edge==0,
                    direct!=null&&edge>0?4L*outw*outh:0);
                ulong lut=session.UploadCube(cube);
                var output=new Image { C0=new IntPtr(unchecked((long)session.Full)),P0=new UIntPtr((uint)(w*3)) };
                BeginDecode(preload);
                try {
                    Jpeg(nvjpegDecode(session.Handle,session.State,(IntPtr)input,new UIntPtr((uint)encoded.Length),6,ref output,session.Stream),"JPEG GPU 解碼");
                    Cuda(cuStreamSynchronize(session.Stream),"等待 JPEG 解碼");
                } finally {EndDecode(preload);}
                session.CompleteGrowth();
                decoding=clock.ElapsedMilliseconds; clock.Restart();
                ulong src=session.Full,dst=session.Small;
                IntPtr[] args={ (IntPtr)(&src),(IntPtr)(&dst),(IntPtr)(&w),(IntPtr)(&h),(IntPtr)(&outw),(IntPtr)(&outh),(IntPtr)(&orientation),(IntPtr)(&lut) };
                fixed(IntPtr* pointers=args) Cuda(cuLaunchKernel(kernel,(uint)((outw+15)/16),(uint)((outh+15)/16),1,16,16,1,0,session.Stream,(IntPtr)pointers,IntPtr.Zero),"GPU 縮圖／方向校正");
                Cuda(cuStreamSynchronize(session.Stream),"等待 GPU 縮圖");
                resizing=clock.ElapsedMilliseconds; clock.Restart();
                pixelBytes=checked(outw*outh*4);
                // The second half, when present, contains monitor-corrected pixels.
                // Leave Small intact until delivery succeeds so fallback needs no new decode.
                if(direct!=null && formatLabel=="JPEG" && display==direct.Colors &&
                   (outw<ow || outh<oh) && outh<=TallImagePolicy.MaxSliceHeight &&
                   Math.Max(ow,oh)<TallImagePolicy.LongImageAspectRatioThreshold*Math.Min(ow,oh)) {
                    var texture=direct.Capture(session.Small+(lut==0?0UL:(ulong)pixelBytes),session.Stream,outw,outh);
                    if(texture!=null)return new Picture {
                        Direct=texture,FitRaster=true,SourceProfile=sourceProfile,DecodedWidth=outw,DecodedHeight=outh,
                        Width=ow,Height=oh,Orientation=orientation,Engine=engineLabel,Detail="nvJPEG → D3DImage",
                        Metrics=new DecodeMetrics {ReadWaitMs=io,ProbeMs=probeMs,
                            DecodeMs=init+decoding+resizing+clock.ElapsedMilliseconds,Engine=engineLabel,Format=formatLabel}
                    };
                }
                byte[] pixels=HeicFastDecoder.RentPixels(pixelBytes);
                try {
                    fixed(byte* target=pixels) Cuda(cuMemcpyDtoH_v2((IntPtr)target,session.Small,new UIntPtr((uint)pixelBytes)),"傳回顯示像素");
                    transfer=clock.ElapsedMilliseconds; clock.Restart();
                    TallImagePolicy.CreateBitmapsFromPbgra32(pixels,outw,outh,out bitmap,out slices,out sliceHeight);
                    if(lut!=0) {
                        sourceBitmapMs=clock.ElapsedMilliseconds; clock.Restart();
                        fixed(byte* target=pixels) Cuda(cuMemcpyDtoH_v2((IntPtr)target,session.Small+(uint)pixelBytes,new UIntPtr((uint)pixelBytes)),"ICC display pixels");
                        transfer+=clock.ElapsedMilliseconds; clock.Restart();
                        int step;
                        TallImagePolicy.CreateBitmapsFromPbgra32(pixels,outw,outh,out prepared,out preparedSlices,out step);
                        if(preparedSlices==null)display.RegisterGpuView(bitmap,prepared);
                        else for(int i=0;i<slices.Length;i++)display.RegisterGpuView(slices[i],preparedSlices[i]);
                    }
                } finally {
                    HeicFastDecoder.ReturnPixels(pixels);
                }
            }
            long createMs=sourceBitmapMs+clock.ElapsedMilliseconds;
            return new Picture { SourceProfile=sourceProfile,Bitmap=bitmap,PreparedColors=prepared,PreparedSlices=preparedSlices,Slices=slices,SliceHeight=sliceHeight,DecodedWidth=outw,DecodedHeight=outh,Width=ow,Height=oh,Orientation=orientation,Engine=engineLabel,
                Detail=I18n.F("nvJPEG CPU/GPU + CUDA 縮圖；{0}",gpuName)+"\n"+I18n.F("初始化 {0} ms｜讀檔 {1} ms",init,io)+(probeMs>0?"｜"+I18n.F("抽取預覽 {0} ms",probeMs):"")+"｜"+I18n.F("解碼/配置 {0} ms｜GPU 縮圖 {1} ms｜回傳 {2} ms｜建立畫面 {3} ms",decoding,resizing,transfer,createMs)+"\n"+I18n.F("回傳 {0} MiB（原尺寸 BGR 約 {1} MiB）",(pixelBytes*(prepared==null?1L:2L)/(1024.0*1024)).ToString("0.0"),((long)w*h*3/(1024.0*1024)).ToString("0.0")),
                Metrics=new DecodeMetrics { ReadWaitMs=io,ProbeMs=probeMs,DecodeMs=init+decoding+resizing+transfer+createMs,Engine=engineLabel,Format=formatLabel } };
        }
    }
}
