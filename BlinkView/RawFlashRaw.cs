using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace BlinkView {
    static partial class RawDevelopment {
        const string FlashRawDll="bv_flashraw.dll";
        const int FlashRawAbi=1463;
        static string FlashRawFolder {get {return Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"native","flashraw");}}

        internal static bool FlashRawExtension(string ext) {
            switch((ext??String.Empty).ToLowerInvariant()) {
                case ".arw":case ".cr2":case ".cr3":case ".nef":case ".nrw":
                case ".orf":case ".rw2":case ".raf":case ".dng":case ".pef":
                case ".srw":case ".x3f":case ".3fr":case ".fff":case ".iiq":
                case ".rwl":case ".erf":case ".kdc":case ".dcr":case ".mos":
                case ".mrw":return true;
                default:return false;
            }
        }

        internal static bool CanFlashRaw(string ext) {
            return IntPtr.Size==8 && Decoder.UseFlashRaw && FlashRawExtension(ext) &&
                File.Exists(Path.Combine(FlashRawFolder,FlashRawDll));
        }

        static readonly Session flashRawPreview=CreatePreviewSession();
        static readonly object workerJobGate=new object();
        static IntPtr workerJob;
        static bool workerJobTried;

        static Session CreatePreviewSession() {
            var session=new Session();
            AppDomain.CurrentDomain.ProcessExit+=delegate { try { session.Dispose(); } catch {} };
            return session;
        }

        internal static void AssignWorkerJob(Process p) {
            if(p==null)return;
            try {
                IntPtr job=EnsureWorkerJob();
                if(job!=IntPtr.Zero)AssignProcessToJobObject(job,p.Handle);
            } catch {}
        }

        static IntPtr EnsureWorkerJob() {
            if(workerJobTried)return workerJob;
            lock(workerJobGate) {
                if(workerJobTried)return workerJob;
                workerJobTried=true;
                IntPtr h=CreateJobObject(IntPtr.Zero,null);
                if(h==IntPtr.Zero)return IntPtr.Zero;
                var info=new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
                info.BasicLimitInformation.LimitFlags=0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                int sz=Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION));
                IntPtr mem=Marshal.AllocHGlobal(sz);
                try {
                    Marshal.StructureToPtr(info,mem,false);
                    if(!SetInformationJobObject(h,9,mem,(uint)sz)) {
                        CloseHandle(h);
                        return IntPtr.Zero;
                    }
                    workerJob=h;
                    return h;
                } finally {
                    Marshal.FreeHGlobal(mem);
                }
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct JOBOBJECT_BASIC_LIMIT_INFORMATION {
            public long PerProcessUserTimeLimit,PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize,MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass,SchedulingClass;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct IO_COUNTERS {
            public ulong ReadOperationCount,WriteOperationCount,OtherOperationCount;
            public ulong ReadTransferCount,WriteTransferCount,OtherTransferCount;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public UIntPtr ProcessMemoryLimit,JobMemoryLimit,PeakProcessMemoryUsed,PeakJobMemoryUsed;
        }
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern IntPtr CreateJobObject(IntPtr lpJobAttributes,string lpName);
        [DllImport("kernel32.dll")] static extern bool SetInformationJobObject(IntPtr hJob,int infoType,IntPtr lpJobObjectInfo,uint cbJobObjectInfoLength);
        [DllImport("kernel32.dll")] static extern bool AssignProcessToJobObject(IntPtr job,IntPtr process);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr hObject);

        internal static bool TryFlashRawHalfPreview(string path,bool useGpu,PhotoDisplay display,int maxEdge,out Picture picture) {
            picture=null;
            if(String.IsNullOrEmpty(path) || !CanFlashRaw(Path.GetExtension(path)))return false;
            try {
                picture=flashRawPreview.ReadFlashRawHalf(path,useGpu,display??PhotoDisplay.Standard,maxEdge);
                return picture!=null;
            } catch {
                return false;
            }
        }

        internal sealed partial class Session {
            bool flashRawChild;
            long flashRawRetry;

            internal Picture ReadFlashRawHalf(string path,bool useGpu,PhotoDisplay colors,int maxEdge) {
                if(!serial.Wait(30000))return null;
                try {
                    if(disposed || Stopwatch.GetTimestamp()<flashRawRetry)return null;
                    if(!CanFlashRaw(Path.GetExtension(path)))return null;
                    var stamp=FileStamp.ReadPhysical(path);
                    if(stamp==null)return null;
                    ConnectFlashRaw();
                    int id=++sequence;
                    lastGpu=useGpu;
                    using(var timeout=new System.Threading.CancellationTokenSource(30000))
                    using(timeout.Token.Register(delegate { try { if(child!=null && !child.HasExited) child.Kill(); } catch {} })) {
                        input.Write(id);
                        input.Write(useGpu);
                        input.Write(true);
                        input.Write(Math.Max(0,maxEdge));
                        input.Write(path);input.Flush();
                        int usedGpu=output.ReadInt32();
                        var frame=ReceivePixels(output,colors,timeout.Token,null,null,null,null,path);
                        if(output.ReadInt32()!=id)throw new InvalidDataException();
                        frame.SourceStamp=stamp;
                        frame.RawRoute=usedGpu!=0?"FlashRaw+GPU":"FlashRaw+CPU";
                        frame.Engine=usedGpu!=0?"FlashRaw GPU 預覽":"FlashRaw CPU 預覽";
                        return frame;
                    }
                } catch {
                    EndFailedFlashRaw();
                    return null;
                } finally {
                    serial.Release();
                }
            }

            void EndFailedFlashRaw() {
                if(child==null || !child.WaitForExit(200) || child.ExitCode!=RetryStandard)
                    flashRawRetry=Stopwatch.GetTimestamp()+30L*Stopwatch.Frequency;
                Disconnect();
            }

            void ConnectFlashRaw() {
                if(child!=null && flashRawChild && !child.HasExited)return;
                Disconnect();
                flashRawChild=true;
                bayerChild=false;
                ompChild=false;
                xtransChild=false;
                var start=new ProcessStartInfo(typeof(RawDevelopment).Assembly.Location,"--raw-flashraw") {
                    CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,UseShellExecute=false,
                    WorkingDirectory=AppDomain.CurrentDomain.BaseDirectory,RedirectStandardInput=true,RedirectStandardOutput=true
                };
                child=Process.Start(start);
                AssignWorkerJob(child);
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
        }

        internal static int FlashRawWorker() {
            SetErrorMode(3);
            try {
                if(!Console.IsInputRedirected || !Console.IsOutputRedirected)return 1;
                string dllPath=Path.Combine(FlashRawFolder,FlashRawDll);
                if(!File.Exists(dllPath) || LoadLibraryEx(dllPath,IntPtr.Zero,0x900)==IntPtr.Zero)return 3;
                if(FlashRawNative.bv_flashraw_abi()!=FlashRawAbi)return 3;
                using(var request=new BinaryReader(Console.OpenStandardInput()))
                using(var handle=new SafePipeHandle(new IntPtr(request.ReadInt64()),true))
                using(var stream=new AnonymousPipeClientStream(PipeDirection.Out,handle))
                using(var writer=new BinaryWriter(stream)) {
                    IntPtr rawHandle=handle.DangerousGetHandle();
                    for(;;) {
                        int id=request.ReadInt32();
                        bool gpu=request.ReadBoolean();
                        bool halfSize=request.ReadBoolean();
                        int maxEdge=request.ReadInt32();
                        string path=request.ReadString();
                        if(!Path.IsPathRooted(path) || !FlashRawExtension(Path.GetExtension(path)))return 2;
                        byte[] utf8=Encoding.UTF8.GetBytes(path);
                        int w,h,usedGpu;
                        IntPtr rgbPtr=IntPtr.Zero;
                        ulong rgbLen=0;
                        int rc=FlashRawNative.bv_flashraw_decode_sized(utf8,utf8.Length,gpu?1:0,halfSize?1:0,maxEdge,out w,out h,out rgbPtr,out rgbLen,out usedGpu);
                        try {
                            if(rc!=0 || w<=0 || h<=0 || rgbPtr==IntPtr.Zero)return RetryStandard;
                            long area=Area(w,h);
                            ulong expected=(ulong)area*3UL;
                            if(rgbLen<expected)return RetryStandard;
                            writer.Write(usedGpu);
                            writer.Write(w);
                            writer.Write(h);
                            writer.Flush();
                            if(!WriteNativeBuffer(rawHandle,rgbPtr,expected))return RetryStandard;
                            writer.Write(id);
                            writer.Flush();
                        } finally {
                            if(rgbPtr!=IntPtr.Zero)FlashRawNative.bv_flashraw_free(rgbPtr,rgbLen);
                        }
                    }
                }
            } catch(EndOfStreamException) {return 0;}
            catch(Exception) {return RetryStandard;}
        }

        static bool WriteNativeBuffer(IntPtr pipe,IntPtr data,ulong totalBytes) {
            const int chunkMax=4*1024*1024;
            ulong offset=0;
            while(offset<totalBytes) {
                int want=(int)Math.Min((ulong)chunkMax,totalBytes-offset);
                int written;
                IntPtr ptr=new IntPtr(data.ToInt64()+(long)offset);
                if(!WriteFile(pipe,ptr,want,out written,IntPtr.Zero) || written<=0)return false;
                offset+=(ulong)written;
            }
            return true;
        }

        static class FlashRawNative {
            [DllImport(FlashRawDll,CallingConvention=CallingConvention.Cdecl)]
            internal static extern int bv_flashraw_abi();
            [DllImport(FlashRawDll,CallingConvention=CallingConvention.Cdecl)]
            internal static extern int bv_flashraw_has_gpu();
            [DllImport(FlashRawDll,CallingConvention=CallingConvention.Cdecl)]
            internal static extern int bv_flashraw_decode_sized(byte[] pathUtf8,int pathLen,int useGpu,int halfSize,int maxEdge,
                out int outW,out int outH,out IntPtr outRgb,out ulong outLen,out int outUsedGpu);
            [DllImport(FlashRawDll,CallingConvention=CallingConvention.Cdecl)]
            internal static extern void bv_flashraw_free(IntPtr ptr,ulong len);
        }
    }
}
