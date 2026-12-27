using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SharpDX;
using SharpDX.Direct3D;
using SharpDX.D3DCompiler;
using D11=SharpDX.Direct3D11;
using D9=SharpDX.Direct3D9;
using DXGI=SharpDX.DXGI;
namespace BlinkView {
    sealed class NisFrame : IDisposable {
        public D11.Texture2D Shared;
        public D9.Texture Bridge;
        public D9.Surface Surface;
        public int Width,Height;
        public string Detail;
        public double Milliseconds;
        public void Dispose() { if(Surface!=null) Surface.Dispose(); if(Bridge!=null) Bridge.Dispose(); if(Shared!=null) Shared.Dispose(); Surface=null;Bridge=null;Shared=null; }
    }
    // Owned exclusively by one worker. Shared frames are immutable after GPU completion.
    sealed class NisGpu : IDisposable {
        D11.Device device;
        D11.DeviceContext context;
        D9.Direct3DEx direct9;
        D9.DeviceEx device9;
        D11.ComputeShader scaler;
        D11.VertexShader vertex;
        D11.PixelShader pixel;
        D11.SamplerState sampler;
        D11.RasterizerState rasterizer;
        D11.Buffer constants;
        D11.Texture2D input,coeffScale,coeffUsm;
        D11.ShaderResourceView inputView,scaleView,usmView;
        BitmapSource uploaded;
        public string AdapterName;
        static string Root { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"native","nis"); } }
        public NisGpu(IntPtr window) {
            try {
                using(var factory=new DXGI.Factory1()) {
                    // Prefer a hardware NVIDIA adapter when present; never silently use WARP.
                    var adapters=factory.Adapters1;
                    try {
                        var chosen=NisAdapterOrder.Sort(adapters.Where(a=>(a.Description1.Flags&DXGI.AdapterFlags.Software)==0),
                            a=>a.Description1.VendorId==0x10de,a=>a.Description1.DedicatedVideoMemory).FirstOrDefault();
                        if(chosen==null) throw new NotSupportedException("找不到硬體顯示卡。");
                        AdapterName=chosen.Description1.Description.Trim();
                        device=new D11.Device(chosen,D11.DeviceCreationFlags.BgraSupport,FeatureLevel.Level_11_0);
                        context=device.ImmediateContext;
                        direct9=new D9.Direct3DEx(); int adapter9=-1;
                        for(int i=0;i<direct9.AdapterCount;i++) if(direct9.GetAdapterLuid(i)==chosen.Description1.Luid) { adapter9=i; break; }
                        if(adapter9<0) throw new NotSupportedException("顯示卡無法建立 WPF 共用表面。");
                        var present=new D9.PresentParameters { Windowed=true,SwapEffect=D9.SwapEffect.Discard,DeviceWindowHandle=window,BackBufferWidth=1,BackBufferHeight=1,BackBufferFormat=D9.Format.Unknown,PresentationInterval=D9.PresentInterval.Immediate };
                        device9=new D9.DeviceEx(direct9,adapter9,D9.DeviceType.Hardware,window,D9.CreateFlags.HardwareVertexProcessing|D9.CreateFlags.Multithreaded|D9.CreateFlags.FpuPreserve,present);
                    } finally { foreach(var adapter in adapters) adapter.Dispose(); }
                }
                string source=File.ReadAllText(Path.Combine(Root,"NIS_Main.hlsl"));
                source=source.Replace("#include \"NIS_Scaler.h\"",File.ReadAllText(Path.Combine(Root,"NIS_Scaler.h")));
                source="#define NIS_SCALER 1\n#define NIS_HDR_MODE 0\n#define NIS_BLOCK_WIDTH 32\n#define NIS_BLOCK_HEIGHT 24\n#define NIS_THREAD_GROUP_SIZE 128\n#define NIS_VIEWPORT_SUPPORT 1\n#define NIS_CLAMP_OUTPUT 1\n"+source;
                using(var code=ShaderBytecode.Compile(source,"main","cs_5_0",ShaderFlags.OptimizationLevel3)) scaler=new D11.ComputeShader(device,code);
                string presentSource=File.ReadAllText(Path.Combine(Root,"Present.hlsl"));
                using(var code=ShaderBytecode.Compile(presentSource,"VS","vs_5_0",ShaderFlags.OptimizationLevel3)) vertex=new D11.VertexShader(device,code);
                using(var code=ShaderBytecode.Compile(presentSource,"PS","ps_5_0",ShaderFlags.OptimizationLevel3)) pixel=new D11.PixelShader(device,code);
                sampler=new D11.SamplerState(device,new D11.SamplerStateDescription { Filter=D11.Filter.MinMagMipLinear,AddressU=D11.TextureAddressMode.Clamp,AddressV=D11.TextureAddressMode.Clamp,AddressW=D11.TextureAddressMode.Clamp,MinimumLod=0,MaximumLod=float.MaxValue,MaximumAnisotropy=1,ComparisonFunction=D11.Comparison.Never });
                rasterizer=new D11.RasterizerState(device,new D11.RasterizerStateDescription { FillMode=D11.FillMode.Solid,CullMode=D11.CullMode.None,IsDepthClipEnabled=true });
                constants=new D11.Buffer(device,112,D11.ResourceUsage.Default,D11.BindFlags.ConstantBuffer,D11.CpuAccessFlags.None,D11.ResourceOptionFlags.None,0);
                coeffScale=Coefficients("coef_scale.bin"); coeffUsm=Coefficients("coef_usm.bin");
                scaleView=new D11.ShaderResourceView(device,coeffScale); usmView=new D11.ShaderResourceView(device,coeffUsm);
            } catch { Dispose(); throw; }
        }
        static D11.Texture2DDescription Description(int w,int h,DXGI.Format format,D11.BindFlags bind,D11.ResourceOptionFlags flags=D11.ResourceOptionFlags.None) {
            return new D11.Texture2DDescription { Width=w,Height=h,MipLevels=1,ArraySize=1,Format=format,SampleDescription=new DXGI.SampleDescription(1,0),Usage=D11.ResourceUsage.Default,BindFlags=bind,CpuAccessFlags=D11.CpuAccessFlags.None,OptionFlags=flags };
        }
        D11.Texture2D Upload(byte[] bytes,int w,int h,int stride,DXGI.Format format) {
            var pin=GCHandle.Alloc(bytes,GCHandleType.Pinned);
            try { return new D11.Texture2D(device,Description(w,h,format,D11.BindFlags.ShaderResource),new [] {new DataRectangle(pin.AddrOfPinnedObject(),stride)}); }
            finally { pin.Free(); }
        }
        D11.Texture2D Coefficients(string name) {
            byte[] bytes=File.ReadAllBytes(Path.Combine(Root,name)); if(bytes.Length!=2048) throw new InvalidDataException("NIS 係數檔不完整。");
            return Upload(bytes,2,64,32,DXGI.Format.R32G32B32A32_Float);
        }
        void UploadImage(BitmapSource bitmap) {
            if(Object.ReferenceEquals(bitmap,uploaded)) return;
            BitmapSource straight=bitmap;
            if(straight.Format!=PixelFormats.Bgra32) { straight=new FormatConvertedBitmap(bitmap,PixelFormats.Bgra32,null,0); straight.Freeze(); }
            int stride=checked(straight.PixelWidth*4); byte[] bytes=new byte[checked(stride*straight.PixelHeight)]; straight.CopyPixels(bytes,stride,0);
            var next=Upload(bytes,straight.PixelWidth,straight.PixelHeight,stride,DXGI.Format.B8G8R8A8_UNorm);
            if(inputView!=null) inputView.Dispose(); if(input!=null) input.Dispose();
            input=next; inputView=new D11.ShaderResourceView(device,input); uploaded=bitmap;
        }
        public NisFrame Render(BitmapSource bitmap,int width,int height,int strength,Func<bool> stale) {
            var clock=Stopwatch.StartNew(); var owned=new List<IDisposable>(); NisFrame frame=null;
            try {
                if(stale()) return null;
                UploadImage(bitmap); if(stale()) return null;
                D11.ShaderResourceView read=inputView;
                context.ComputeShader.Set(scaler); context.ComputeShader.SetSampler(0,sampler); context.ComputeShader.SetConstantBuffer(0,constants);
                context.ComputeShader.SetShaderResource(1,scaleView); context.ComputeShader.SetShaderResource(2,usmView);
                int passes=0;
                foreach(var size in NisPolicy.Passes(bitmap.PixelWidth,bitmap.PixelHeight,width,height)) {
                    if(stale()) return null;
                    var texture=new D11.Texture2D(device,Description(size[2],size[3],DXGI.Format.R8G8B8A8_UNorm,D11.BindFlags.UnorderedAccess|D11.BindFlags.ShaderResource)); owned.Add(texture);
                    var uav=new D11.UnorderedAccessView(device,texture); owned.Add(uav);
                    var srv=new D11.ShaderResourceView(device,texture); owned.Add(srv);
                    var config=NisConfig.Create(size[0],size[1],size[2],size[3],size[2]==width && size[3]==height?strength:0);
                    context.UpdateSubresource(ref config,constants);
                    context.ComputeShader.SetShaderResource(0,read); context.ComputeShader.SetUnorderedAccessView(0,uav);
                    context.Dispatch((size[2]+31)/32,(size[3]+23)/24,1);
                    context.ComputeShader.SetUnorderedAccessView(0,null); context.ComputeShader.SetShaderResource(0,null); read=srv; passes++;
                }
                if(stale()) return null;
                frame=new NisFrame { Width=width,Height=height };
                frame.Shared=new D11.Texture2D(device,Description(width,height,DXGI.Format.B8G8R8A8_UNorm,D11.BindFlags.RenderTarget|D11.BindFlags.ShaderResource,D11.ResourceOptionFlags.Shared));
                using(var renderTarget=new D11.RenderTargetView(device,frame.Shared)) {
                    context.OutputMerger.SetRenderTargets(renderTarget); context.Rasterizer.State=rasterizer; context.Rasterizer.SetViewport(0,0,width,height);
                    context.InputAssembler.PrimitiveTopology=PrimitiveTopology.TriangleList; context.VertexShader.Set(vertex); context.PixelShader.Set(pixel);
                    context.PixelShader.SetShaderResource(0,read); context.Draw(3,0);
                    context.PixelShader.SetShaderResource(0,null); context.OutputMerger.SetRenderTargets((D11.RenderTargetView)null);
                }
                // Complete GPU writes before the D3D9/WPF consumer sees this immutable surface.
                using(var query=new D11.Query(device,new D11.QueryDescription { Type=D11.QueryType.Event })) {
                    context.End(query); context.Flush(); var wait=Stopwatch.StartNew(); int completed;
                    while(!context.GetData(query,D11.AsynchronousFlags.DoNotFlush,out completed) || completed==0) {
                        if(stale()) { frame.Dispose();frame=null;return null; }
                        if(wait.ElapsedMilliseconds>5000) throw new TimeoutException("GPU 逾時，已切回普通顯示。");
                        Thread.Sleep(1);
                    }
                }
                if(stale()) { frame.Dispose(); frame=null; return null; }
                using(var resource=frame.Shared.QueryInterface<DXGI.Resource>()) {
                    IntPtr handle=resource.SharedHandle;
                    frame.Bridge=new D9.Texture(device9,width,height,1,D9.Usage.RenderTarget,D9.Format.A8R8G8B8,D9.Pool.Default,ref handle);
                }
                frame.Surface=frame.Bridge.GetSurfaceLevel(0);
                frame.Milliseconds=clock.Elapsed.TotalMilliseconds;
                frame.Detail=AdapterName+"\nNIS "+passes+" pass · "+bitmap.PixelWidth+"×"+bitmap.PixelHeight+" → "+width+"×"+height+"\n上傳／處理／同步："+frame.Milliseconds.ToString("0.0")+" ms（非純 GPU 時間）";
                return frame;
            } catch { if(frame!=null) frame.Dispose(); throw; }
            finally { context.ClearState(); for(int i=owned.Count-1;i>=0;i--) owned[i].Dispose(); }
        }
        // Diagnostic only. The normal viewer never maps enhanced pixels back to CPU memory.
        public byte[] ReadTestPixels(NisFrame frame) {
            var desc=frame.Shared.Description;desc.BindFlags=D11.BindFlags.None;desc.OptionFlags=D11.ResourceOptionFlags.None;
            desc.Usage=D11.ResourceUsage.Staging;desc.CpuAccessFlags=D11.CpuAccessFlags.Read;
            using(var copy=new D11.Texture2D(device,desc)) {
                context.CopyResource(frame.Shared,copy);
                var box=context.MapSubresource(copy,0,D11.MapMode.Read,D11.MapFlags.None);
                try {
                    int stride=frame.Width*4;byte[] bytes=new byte[stride*frame.Height];
                    for(int y=0;y<frame.Height;y++) Marshal.Copy(IntPtr.Add(box.DataPointer,y*box.RowPitch),bytes,y*stride,stride);
                    return bytes;
                } finally { context.UnmapSubresource(copy,0); }
            }
        }
        public void Dispose() {
            if(context!=null) { context.ClearState(); context.Flush(); }
            foreach(var item in new IDisposable[] {inputView,input,scaleView,usmView,coeffScale,coeffUsm,constants,sampler,rasterizer,scaler,vertex,pixel,device9,direct9,context,device}) if(item!=null) item.Dispose();
            context=null;device=null; uploaded=null;
        }
    }
}
