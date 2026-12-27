using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using D=SharpDX.Direct3D11;
using N=SharpDX.Direct3D9;
using X=SharpDX.DXGI;

namespace BlinkView {
    sealed partial class Viewer {
        GridGpu gridGpu;
        void InitializeGridRenderer() {
            gridGpu=new GridGpu(this);
            Closed+=delegate {gridGpu.Stop();};
            StateChanged+=delegate {gridGpu.CheckResources();};
            Activated+=delegate {gridGpu.Retry();};
        }
        sealed class GridGpu : IGridRenderer {
            readonly Viewer host;
            readonly Dictionary<ImageSurface,Tile> demand=new Dictionary<ImageSurface,Tile>();
            readonly ConditionalWeakTable<BitmapSource,object> ids=new ConditionalWeakTable<BitmapSource,object>();
            sealed class Tile {
                internal object Key;
                internal Picture Source;
                internal BitmapSource Pixels;
                internal int W,H,X,Y;
            }
            sealed class Frame : IDisposable {
                internal readonly Dictionary<object,Int32Rect> Regions=new Dictionary<object,Int32Rect>();
                internal long Bytes {get{return 4L*Width*Height;}}
                internal int Reused;
                internal Loader Account;
                internal int Width,Height;
                internal D.Texture2D Texture;
                internal N.Texture Bridge;
                internal N.Surface Surface;
                internal D3DImage Image;
                internal readonly Dictionary<object,ImageBrush> Brushes=new Dictionary<object,ImageBrush>();
                public void Dispose() {
                    if(Surface!=null)Surface.Dispose();
                    if(Bridge!=null)Bridge.Dispose();
                    if(Texture!=null)Texture.Dispose();
                    if(Account!=null){Account.ChargeAuxiliaryPixels(-Bytes);Account=null;}
                }
            }
            Frame current;
            Worker worker;
            // Keep the rejected request's byte requirements, never its pixels.
            // The same worker can sample DXGI without recreating its devices.
            internal sealed class UploadBudget {
                readonly long texture,required;
                bool probing;
                internal UploadBudget(long bytes,long scratch) {texture=bytes;required=bytes+scratch;}
                internal bool TryProbe(long room) {
                    if(probing||room<required)return false;
                    probing=true;
                    return true;
                }
                internal bool FinishProbe(long room,long videoFree) {
                    if(!probing)return false;
                    probing=false;
                    return room>=required&&videoFree>=texture;
                }
            }
            UploadBudget waiting;
            int waitingPage,waitingEdge;
            IntPtr monitor;
            bool scheduled,closed,failed,building,suspended;
            volatile int epoch;
            internal int Draws,Uploads,Discarded,Reused;
            internal long LastBuild;
            internal int LastCount;
            internal string Error;
            int mode,resources;
            bool keepTextures;
            internal bool Enabled {get{return mode!=2&&(mode==1||resources!=ResourcePolicy.Economy);}}
            int motionPage=-1;
            internal void Motion() {
                if(mode==0&&Enabled&&motionPage!=host.PageStart) {
                    motionPage=host.PageStart;
                    Refresh();
                }
            }
            internal void PageChanged(int page) {
                if(motionPage<0||motionPage==page)return;
                motionPage=-1;
                Reset();
            }
            internal GridGpu(Viewer viewer) {
                host=viewer;
                mode=host.settings.GridDrawing;
                resources=host.settings.ResourceMode;
                keepTextures=host.settings.KeepGridTextures;
            }
            internal void Configure() {
                if(mode==host.settings.GridDrawing&&resources==host.settings.ResourceMode&&keepTextures==host.settings.KeepGridTextures)return;
                mode=host.settings.GridDrawing;
                resources=host.settings.ResourceMode;
                keepTextures=host.settings.KeepGridTextures;
                failed=suspended=false;
                motionPage=-1;
                Error=null;
                Reset();
                Refresh();
            }
            public void Forget(ImageSurface owner) {
                if(demand.Remove(owner)&&!closed)Queue();
            }
            [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd,uint flags);
            bool Eligible {
                get {return Enabled&&(mode==1||motionPage>=0)&&!closed&&!failed&&!suspended&&host.gridSide!=1&&!host.stripMode&&host.WindowState!=WindowState.Minimized
                    &&(RenderCapability.Tier>>16)>=2&&System.Windows.Media.RenderOptions.ProcessRenderMode!=RenderMode.SoftwareOnly;}
            }
            bool Active {get {return waiting==null&&Eligible;}}
            public bool Draw(ImageSurface owner,DrawingContext dc,GridRaster r) {
                if(!Active||!owner.IsVisible||!r.Pixels.IsFrozen)return false;
                Tile entry;
                if(!demand.TryGetValue(owner,out entry)||entry.Pixels!=r.Pixels) {
                    if(Math.Max(r.Width,r.Height)>host.GridEdge&&(current==null||!current.Brushes.ContainsKey(ids.GetOrCreateValue(r.Pixels)))){
                        demand.Remove(owner);return false;
                    }
                    entry=new Tile{Key=ids.GetOrCreateValue(r.Pixels),Source=r.Source,Pixels=r.Pixels,W=r.Width,H=r.Height};
                    demand[owner]=entry;
                    Queue();
                }
                ImageBrush brush;
                if(current==null||!current.Image.IsFrontBufferAvailable||!current.Brushes.TryGetValue(entry.Key,out brush))return false;
                dc.DrawRectangle(brush,null,r.Bounds);
                Draws++;
                return true;
            }
            void Queue() {
                epoch++;
                if(scheduled)return;
                scheduled=true;
                host.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(Submit));
            }
            void Submit() {
                suspended=host.loader.MemoryPressure;
                if(!Active){scheduled=false;Reset();return;}
                foreach(var pair in demand.ToArray())
                    if(!pair.Key.IsVisible||pair.Key.GridRenderer!=this||pair.Key.Picture!=pair.Value.Source)demand.Remove(pair.Key);
                var tiles=demand.Values.Distinct().GroupBy(t=>t.Key).Select(g=>g.First()).ToArray();
                if(tiles.Length==0){scheduled=false;Reset();return;}
                if(current!=null&&tiles.All(t=>current.Brushes.ContainsKey(t.Key))){scheduled=false;return;}
                int ticket=epoch;
                LastCount=tiles.Length;
                IntPtr hwnd=new WindowInteropHelper(host).Handle;
                if(worker==null) {
                    monitor=MonitorFromWindow(hwnd,2);
                    worker=new Worker(hwnd,monitor,host.loader,mode==1);
                }
                building=true;var gpu=worker;
                long available=Available();
                var previous=current;
                gpu.Post(delegate {
                    Frame frame=null;
                    Exception error=null;
                    var elapsed=Stopwatch.StartNew();
                    try {frame=gpu.Build(tiles,previous,available,()=>ticket!=epoch);}
                    catch(Exception ex){error=ex;}
                    LastBuild=elapsed.ElapsedMilliseconds;
                    host.Dispatcher.BeginInvoke(new Action(delegate {Complete(gpu,ticket,tiles,frame,error);}));
                });
            }
            void Complete(Worker gpu,int ticket,Tile[] tiles,Frame frame,Exception error) {
                scheduled=false;
                try {
                    if(worker!=gpu||ticket!=epoch){Discarded++;if(Active&&demand.Count>0)Queue();return;}
                    if(error!=null)throw error;
                    if(!Active||host.loader.MemoryPressure){suspended=true;Reset();return;}
                    if(frame==null) {
                        DropFrame();
                        foreach(var owner in demand.Keys)owner.InvalidateVisual();
                        if(gpu.Rejected==null) {
                            // This layout exceeds the texture limit. Wait for a
                            // different demand instead of retrying the same size.
                            worker=null;
                        } else {
                            waiting=gpu.Rejected;
                            waitingPage=host.PageStart;
                            waitingEdge=host.GridEdge;
                            gpu.Post(gpu.ClearHistory);
                            demand.Clear();
                        }
                        return;
                    }
                    var image=new D3DImage();
                    if(!image.IsFrontBufferAvailable)throw new InvalidOperationException("No front buffer");
                    image.Lock();
                    try {
                        image.SetBackBuffer(D3DResourceType.IDirect3DSurface9,frame.Surface.NativePointer);
                        image.AddDirtyRect(new Int32Rect(0,0,frame.Width,frame.Height));
                    }finally{image.Unlock();}
                    frame.Image=image;
                    foreach(var tile in tiles) {
                        frame.Brushes.Add(tile.Key,new ImageBrush(image){ViewboxUnits=BrushMappingMode.RelativeToBoundingBox,
                            Viewbox=new Rect((double)tile.X/frame.Width,(double)tile.Y/frame.Height,(double)tile.W/frame.Width,(double)tile.H/frame.Height),
                            Stretch=Stretch.Fill});
                    }
                    DropFrame(ResourcePolicy.RetainGridHistory(mode,resources,keepTextures));
                    current=frame;
                    frame=null;
                    image.IsFrontBufferAvailableChanged+=FrontChanged;
                    Uploads+=tiles.Length-current.Reused;
                    Reused+=current.Reused;
                    foreach(var s in demand.Keys)s.InvalidateVisual();
                }catch(Exception ex){Unavailable(ex.GetType().Name);}
                // Reset during completion must not close the queue before
                // returning an unattached frame and its charge to this worker.
                finally {building=false;if(frame!=null)gpu.Post(frame.Dispose);if(gpu!=worker)gpu.Finish();}
            }
            void FrontChanged(object sender,DependencyPropertyChangedEventArgs args) {
                if(!(bool)args.NewValue)Unavailable("FrontBuffer");
            }
            void Unavailable(string reason) {
                failed=true;
                Error=reason;
                Reset();
            }
            internal void Retry() {
                if(!failed||closed||host.loader==null||host.loader.MemoryPressure)return;
                failed=false;
                Error=null;
                Refresh();
            }
            internal void Refresh() {
                host.surface.InvalidateVisual();
                foreach(var cell in host.cellImages)if(cell!=null)cell.InvalidateVisual();
            }
            long Available() {
                return host.loader.AuxiliaryRoom;
            }
            void DropFrame(bool keep=false) {
                if(current==null)return;
                current.Image.IsFrontBufferAvailableChanged-=FrontChanged;
                var old=current;
                var gpu=worker;
                long room=Available();
                gpu.Post(delegate {gpu.Retire(old,keep,room);});
                current=null;
            }
            internal void CheckResources() {
                if(closed||host.loader==null)return;
                if(failed&&MonitorFromWindow(new WindowInteropHelper(host).Handle,2)!=monitor)Retry();
                if(suspended&&!host.loader.MemoryPressure){
                    suspended=false;
                    if(Active)Refresh();
                }
                if(worker==null)return;
                suspended=host.loader.MemoryPressure;
                if(!Eligible||MonitorFromWindow(new WindowInteropHelper(host).Handle,2)!=monitor){Reset();return;}
                var gpu=worker;
                long room=Available();
                if(waiting!=null) {
                    var need=waiting;
                    if(waitingPage!=host.PageStart||waitingEdge!=host.GridEdge) {
                        // A smaller page can fit before the rejected one would.
                        waiting=null;
                        Refresh();
                        return;
                    }
                    if(!need.TryProbe(room))return;
                    gpu.Post(delegate {
                        long free=gpu.VideoRoom();
                        host.Dispatcher.BeginInvoke(new Action(delegate {
                            if(waiting!=need||worker!=gpu)return;
                            if(!need.FinishProbe(Available(),free)||!Eligible||host.loader.MemoryPressure)return;
                            waiting=null;
                            Refresh();
                        }));
                    });
                    return;
                }
                gpu.Post(delegate {gpu.Trim(room,0);});
            }
            internal void Reset() {
                epoch++;
                waiting=null;
                DropFrame();
                foreach(var s in demand.Keys)s.InvalidateVisual();
                demand.Clear();
                if(worker!=null&&!building)worker.Finish();
                worker=null;
            }
            internal void Stop(){closed=true;Reset();}

            // Only this thread touches the immediate context. Never wait for a driver on the dispatcher.
            sealed class Worker {
                // Retired frames retain only the texture and coordinates. No UI,
                // CPU pixels, paths or WPF surfaces are held by the history.
                readonly LinkedList<Frame> history=new LinkedList<Frame>();
                long retained;
                internal void Retire(Frame old,bool keep,long room) {
                    if(keep&&room>=0&&!history.Any(f=>old.Regions.Keys.All(f.Regions.ContainsKey))) {
                        var slot=new Frame{Texture=old.Texture,Width=old.Width,Height=old.Height,Account=old.Account};
                        old.Account=null;
                        old.Texture=null;
                        foreach(var pair in old.Regions)slot.Regions.Add(pair.Key,pair.Value);
                        history.AddFirst(slot);
                        retained+=slot.Bytes;
                    }
                    old.Dispose();
                    Trim(room,0);
                }
                internal long VideoRoom() {
                    try {
                        if(adapter!=null){
                            var usage=adapter.QueryVideoMemoryInfo(0,X.MemorySegmentGroup.Local);
                            if(usage.Budget>0)return usage.Budget-usage.CurrentUsage;
                        }
                    }catch(SharpDX.SharpDXException){}
                    return long.MinValue;
                }
                internal void ClearHistory() {
                    foreach(var frame in history)frame.Dispose();
                    history.Clear();
                    retained=0;
                }
                internal bool Trim(long room,long needed) {
                    long free=VideoRoom();
                    bool known=free!=long.MinValue;
                    // Keep room for another frame of the observed size when idle.
                    // Unknown DXGI budgets cannot justify keeping old textures.
                    long reserve=needed>0||history.Count==0?needed:history.First.Value.Bytes;
                    while(history.Count!=0&&(!known||room<reserve||free<reserve)){
                        var last=history.Last.Value;
                        retained-=last.Bytes;
                        room+=last.Bytes;
                        free+=last.Bytes;
                        history.RemoveLast();
                        last.Dispose();
                    }
                    return known&&needed<=room&&needed<=free;
                }
                bool CopyTile(Frame source,Frame target,Tile t) {
                    Int32Rect rect;
                    if(source==null||!source.Regions.TryGetValue(t.Key,out rect))return false;
                    context.CopySubresourceRegion(source.Texture,0,
                        new D.ResourceRegion(rect.X,rect.Y,0,rect.X+rect.Width,rect.Y+rect.Height,1),
                        target.Texture,0,t.X-1,t.Y-1,0);
                    target.Reused++;
                    return true;
                }
                readonly BlockingCollection<Action> jobs=new BlockingCollection<Action>();
                readonly IntPtr window,screen;
                D.Device device;
                D.DeviceContext context;
                N.Direct3DEx api;
                N.DeviceEx bridge;
                X.Adapter3 adapter;
                readonly Loader account;
                readonly bool prefer;
                internal Worker(IntPtr hwnd,IntPtr monitor,Loader loader,bool preferGpu) {
                    prefer=preferGpu;
                    account=loader;
                    window=hwnd;screen=monitor;
                    new Thread(Run){IsBackground=true,Name="Grid upload"}.Start();
                }
                internal void Post(Action job){jobs.Add(job);}
                internal void Finish(){jobs.CompleteAdding();}
                void Run() {
                    try {foreach(var job in jobs.GetConsumingEnumerable())job();}
                    finally {
                        ClearHistory();
                        foreach(var item in new IDisposable[]{bridge,api,context,device,adapter,jobs})if(item!=null)item.Dispose();
                    }
                }
                void SelectAdapter() {
                    using(var factory=new X.Factory1()) {
                        var adapters=factory.Adapters1;
                        try {
                            foreach(var candidate in adapters) {
                                var outputs=candidate.Outputs;
                                try {if(outputs.Any(o=>o.Description.MonitorHandle==screen)){adapter=candidate.QueryInterface<X.Adapter3>();break;}}
                                finally{foreach(var o in outputs)o.Dispose();}
                            }
                        }finally{foreach(var a in adapters)a.Dispose();}
                    }
                    if(adapter==null)throw new NotSupportedException("No hardware output");
                    if(!prefer&&(long)adapter.Description1.DedicatedVideoMemory==0)throw new NotSupportedException("Shared memory");
                }
                void Init() {
                    device=new D.Device(adapter,D.DeviceCreationFlags.BgraSupport,SharpDX.Direct3D.FeatureLevel.Level_11_0);
                    context=device.ImmediateContext;
                    api=new N.Direct3DEx();
                    int index=-1;
                    for(int n=0;n<api.AdapterCount;n++)if(api.GetAdapterLuid(n)==adapter.Description1.Luid)index=n;
                    if(index<0)throw new NotSupportedException("Adapter mismatch");
                    var pp=new N.PresentParameters {Windowed=true,DeviceWindowHandle=window,BackBufferWidth=1,BackBufferHeight=1,
                        BackBufferFormat=N.Format.Unknown,SwapEffect=N.SwapEffect.Discard,PresentationInterval=N.PresentInterval.Immediate};
                    bridge=new N.DeviceEx(api,index,N.DeviceType.Hardware,window,N.CreateFlags.HardwareVertexProcessing|N.CreateFlags.Multithreaded|N.CreateFlags.FpuPreserve,pp);
                }
                internal string Detail;
                internal UploadBudget Rejected;
                internal unsafe Frame Build(Tile[] tiles,Frame previous,long available,Func<bool> stale) {
                    var clock=Stopwatch.StartNew();
                    Rejected=null;
                    long upload=0,copy=0;
                    Detail="trim";
                    if(stale())return null;
                    int width=(tiles.Max(t=>t.W)+2)*(int)Math.Ceiling(Math.Sqrt(tiles.Length));
                    int x=0,y=0,row=0;
                    foreach(var t in tiles) {
                        if(x+t.W+2>width){x=0;y+=row;row=0;}
                        t.X=x+1;t.Y=y+1;x+=t.W+2;row=Math.Max(row,t.H+2);
                    }
                    int height=y+row;
                    long bytes=4L*width*height;
                    // FL 11 texture limit. Account for the new surface while the old one is on screen.
                    if(width>16384||height>16384)return null;
                    if(adapter==null)SelectAdapter();
                    int scratch=(tiles.Max(t=>t.W)+2)*(tiles.Max(t=>t.H)+2)*4;
                    if(device==null&&Trim(available-scratch,bytes))Init();
                    if(device==null||!Trim(available-scratch,bytes)||!account.ChargeAuxiliaryPixels(bytes+scratch)) {
                        Rejected=new UploadBudget(bytes,scratch);
                        return null;
                    }
                    var frame=new Frame{Width=width,Height=height,Account=account};
                    try {
                        var desc=new D.Texture2DDescription {Width=width,Height=height,ArraySize=1,MipLevels=1,Format=X.Format.B8G8R8A8_UNorm,
                            SampleDescription=new X.SampleDescription(1,0),BindFlags=D.BindFlags.RenderTarget|D.BindFlags.ShaderResource,OptionFlags=D.ResourceOptionFlags.Shared};
                        frame.Texture=new D.Texture2D(device,desc);
                        Detail="texture "+clock.ElapsedMilliseconds;
                        byte[] data=null;
                        foreach(var t in tiles) {
                            if(stale())return null;
                            frame.Regions.Add(t.Key,new Int32Rect(t.X-1,t.Y-1,t.W+2,t.H+2));
                            if(CopyTile(previous,frame,t)||history.Any(old=>CopyTile(old,frame,t)))continue;
                            if(data==null)data=new byte[scratch];
                            var before=clock.ElapsedTicks;
                            BitmapSource src=t.Pixels;
                            if(src.Format!=PixelFormats.Pbgra32)src=new FormatConvertedBitmap(src,PixelFormats.Pbgra32,null,0);
                            int stride=(t.W+2)*4;
                            fixed(byte* ptr=data) {
                                src.CopyPixels(Int32Rect.Empty,(IntPtr)(ptr+stride+4),scratch-stride-4,stride);
                                for(int i=stride;i<=t.H*stride;i+=stride) {
                                    *(int*)(ptr+i)=*(int*)(ptr+i+4);
                                    *(int*)(ptr+i+stride-4)=*(int*)(ptr+i+stride-8);
                                }
                            }
                            Buffer.BlockCopy(data,stride,data,0,stride);
                            Buffer.BlockCopy(data,t.H*stride,data,(t.H+1)*stride,stride);
                            copy+=clock.ElapsedTicks-before;before=clock.ElapsedTicks;
                            context.UpdateSubresource(data,frame.Texture,0,stride,0,new D.ResourceRegion(t.X-1,t.Y-1,0,t.X+t.W+1,t.Y+t.H+1,1));
                            upload+=clock.ElapsedTicks-before;
                        }
                        using(var fence=new D.Query(device,new D.QueryDescription{Type=D.QueryType.Event})){
                            context.End(fence);context.Flush();
                            Detail="copy="+(copy*1000/Stopwatch.Frequency)+" upload="+(upload*1000/Stopwatch.Frequency)+" flush="+clock.ElapsedMilliseconds;
                            var timer=Stopwatch.StartNew();
                            int done;
                            while(!context.GetData(fence,D.AsynchronousFlags.DoNotFlush,out done)||done==0) {
                                if(stale())return null;
                                if(timer.ElapsedMilliseconds>5000)throw new TimeoutException("Grid fence");
                                if(timer.ElapsedMilliseconds<2)Thread.Yield();else Thread.Sleep(1);
                            }
                        }
                        Detail+=" ready="+clock.ElapsedMilliseconds;
                        using(var res=frame.Texture.QueryInterface<X.Resource>()){
                            IntPtr share=res.SharedHandle;
                            frame.Bridge=new N.Texture(bridge,width,height,1,N.Usage.RenderTarget,N.Format.A8R8G8B8,N.Pool.Default,ref share);
                        }
                        frame.Surface=frame.Bridge.GetSurfaceLevel(0);
                        var result=frame;frame=null;return result;
                    }finally{account.ChargeAuxiliaryPixels(-scratch);if(frame!=null)frame.Dispose();}
                }
            }
        }
    }
}
