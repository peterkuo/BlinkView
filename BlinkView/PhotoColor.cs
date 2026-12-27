using System;
using System.IO;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace BlinkView {
    // Cached Pictures retain source RGB. Only the presentation copy contains monitor RGB.
    sealed class PhotoDisplay {
        internal static readonly PhotoDisplay Standard=new PhotoDisplay(null);
        static readonly ColorContext srgb=new ColorContext(PixelFormats.Bgra32);
        readonly ColorContext destination;
        readonly ConditionalWeakTable<BitmapSource,WeakReference> views=new ConditionalWeakTable<BitmapSource,WeakReference>();
        readonly MetadataCache<DisplayCube> transforms=new MetadataCache<DisplayCube>(4,StringComparer.Ordinal);
        static readonly ConditionalWeakTable<ColorContext,string> fingerprints=new ConditionalWeakTable<ColorContext,string>();
        static string ProfileKey(ColorContext context) {
            if(context==null)context=srgb;
            return fingerprints.GetValue(context,c=>{
                using(var stream=c.OpenProfileStream())
                using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(stream));
            });
        }
        internal PhotoDisplay(ColorContext destination){this.destination=destination;}
        internal static PhotoDisplay ForMonitor(string path) {
            var context=new ColorContext(new Uri(path));
            return ProfileKey(context)==ProfileKey(srgb)?Standard:new PhotoDisplay(context);
        }
        internal DisplayCube CubeFor(ColorContext source) {
            if(source==null&&destination==null)return null;
            string key=ProfileKey(source),target=ProfileKey(destination);
            if(key==target)return null;
            lock(transforms) {
                DisplayCube cube;
                if(!transforms.TryGetValue(key,out cube)) {
                    cube=DisplayCube.Load(source??srgb,destination??srgb,key,target);
                    transforms[key]=cube;
                }
                return cube;
            }
        }
        internal void RegisterGpuView(BitmapSource source,BitmapSource view) {
            views.Add(source,new WeakReference(view));
        }
        // Only for the RAW receiver. Source is already a frozen copy. The
        // caller owns the opaque BGRA scratch buffer until this call returns.
        internal BitmapSource PrepareRawView(BitmapSource source,IntPtr pixels,int size,System.Threading.CancellationToken token) {
            if(destination==null)return source;
            try {
                var cube=CubeFor(null);
                if(cube==null)return source;
                var view=cube.ApplyOpaque(pixels,size,source.PixelWidth,source.PixelHeight,token);
                views.Add(source,new WeakReference(view));
                return view;
            } catch(Exception ex) {
                if(ex is OutOfMemoryException || ex is OperationCanceledException)throw;
                token.ThrowIfCancellationRequested();
                return View(source,null);
            }
        }
        [ThreadStatic] internal static long SliceBudget;
        internal static bool PrepareSlices(int w,int h,long budget) {
            return w>0 && h>0 && Math.Max(w,h)<TallImagePolicy.LongImageAspectRatioThreshold*Math.Min(w,h)
                && (long)w*h<=budget/8; // four source bytes and four display bytes per pixel
        }
        // A long page, low-memory decode, or monitor change can leave only
        // source RGB. Never contend for the conversion lock during OnRender.
        // One outstanding visible slice per surface. Re-evaluate visibility
        // after completion rather than retaining a queue of scrolled-away pages.
        readonly ConditionalWeakTable<UIElement,object> pendingSlices=new ConditionalWeakTable<UIElement,object>();
        internal BitmapSource ReadyView(BitmapSource bitmap,ColorContext source) {
            if(bitmap==null || (source==null && destination==null))return bitmap;
            WeakReference entry;
            return views.TryGetValue(bitmap,out entry)?entry.Target as BitmapSource:null;
        }
        internal BitmapSource ViewSlice(BitmapSource bitmap,ColorContext source,UIElement owner) {
            var ready=ReadyView(bitmap,source);
            if(ready!=null || bitmap==null)return ready;
            object pending;
            if(!pendingSlices.TryGetValue(owner,out pending) && bitmap.IsFrozen && owner.IsVisible) {
                pendingSlices.Add(owner,new object());
                PrepareVisibleSlice(bitmap,source,owner);
            }
            return bitmap;
        }
        async void PrepareVisibleSlice(BitmapSource bitmap,ColorContext source,UIElement owner) {
            BitmapSource ready;
            try {ready=await Task.Run(()=>View(bitmap,source));}
            catch(Exception ex) {AppLog.Write("ICC","Visible slice conversion failed",ex);return;}
            finally {pendingSlices.Remove(owner);}
            if(!owner.IsVisible || owner.Dispatcher.HasShutdownStarted)return;
            owner.InvalidateVisual();
            // Preserve the weak result until WPF has retained the drawing.
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            GC.KeepAlive(ready);
        }
        internal BitmapSource View(BitmapSource bitmap,ColorContext source) {
            if(bitmap==null||(source==null&&destination==null))return bitmap;
            var entry=views.GetValue(bitmap,b=>new WeakReference(null));
            lock(entry) {
                var result=entry.Target as BitmapSource;
                if(result!=null)return result;
                try {
                    var cube=CubeFor(source);
                    if(cube==null){entry.Target=bitmap;return bitmap;}
                    result=cube.Apply(bitmap);
                } catch(Exception ex) {
                    if(ex is OutOfMemoryException)throw;
                    result=Convert(bitmap,source,destination);
                }
                entry.Target=result;return result;
            }
        }
        internal static BitmapSource Convert(BitmapSource bitmap,ColorContext source,ColorContext target) {
            if(source==null&&target==null)return bitmap;
            try {
                // WIC receives straight color channels; premultiply only after color conversion.
                BitmapSource input=bitmap.Format==PixelFormats.Pbgra32?
                    new FormatConvertedBitmap(bitmap,PixelFormats.Bgra32,null,0):bitmap;
                var converted=new ColorConvertedBitmap(input,source??srgb,target??srgb,PixelFormats.Bgra32);
                var result=new FormatConvertedBitmap(converted,PixelFormats.Pbgra32,null,0);
                result.Freeze();return result;
            }catch(Exception ex) {
                if(ex is OutOfMemoryException)throw;
                AppLog.Write("ICC","Could not transform image colors",ex);return bitmap;
            }
        }
        internal static ColorContext FrameProfile(BitmapFrame frame) {
            try {var profiles=frame.ColorContexts;return profiles==null||profiles.Count==0?null:profiles[0];}
            catch(Exception ex){if(ex is OutOfMemoryException)throw;return null;}
        }
        // Examine JPEG headers only. Pixel entropy data is never scanned.
        internal static bool TaggedJpeg(byte[] bytes) {
            if(bytes.Length<4||bytes[0]!=255||bytes[1]!=216)return false;
            for(int at=2;at+3<bytes.Length;) {
                if(bytes[at++]!=255)break;
                while(at<bytes.Length&&bytes[at]==255)at++;
                if(at+2>=bytes.Length)break;
                int marker=bytes[at++];
                if(marker==218||marker==217)break;
                if(marker==1||(marker>=208&&marker<=215))continue;
                int size=(bytes[at]<<8)|bytes[at+1];
                if(size<2||size>bytes.Length-at)break;
                if(marker==226&&size>=16&&Encoding.ASCII.GetString(bytes,at+2,12)=="ICC_PROFILE\0")return true;
                at+=size;
            }
            return false;
        }
        internal static ColorContext JpegProfile(byte[] bytes) {
            if(!TaggedJpeg(bytes))return null;
            return EncodedProfile(bytes);
        }
        internal static ColorContext EncodedProfile(byte[] bytes) {
            using(var stream=new MemoryStream(bytes,false))
                try{return FrameProfile(BitmapFrame.Create(stream,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None));}
                catch(Exception ex){if(ex is OutOfMemoryException)throw;return null;}
        }
    }

    // Sample the Windows color transform at 65 nodes per RGB axis. Tetrahedral
    // interpolation is applied in straight RGB; only the final output is premultiplied.
    sealed class DisplayCube {
        const int Side=65, GreenStep=Side, RedStep=Side*Side;
        readonly byte[] colors=new byte[Side*Side*Side*4];
        internal byte[] Nodes {get{return colors;}}
        struct Weights {public int Second,Third,W0,W1,W2,W3;}
        static readonly Weights[] weights=MakeWeights();
        static Weights[] MakeWeights() {
            var table=new Weights[16*16*16];
            for(int r=0;r<=12;r++)for(int g=0;g<=12;g++)for(int b=0;b<=12;b++) {
                int[] values={r,g,b},steps={RedStep,GreenStep,1};
                Array.Sort(values,steps); // largest fraction selects the second tetrahedron vertex
                table[r*256+g*16+b]=new Weights {Second=4*steps[2],Third=4*(steps[2]+steps[1]),
                    W0=12-values[2],W1=values[2]-values[1],W2=values[1]-values[0],W3=values[0]};
            }
            return table;
        }
        static readonly string engineVersion=Environment.OSVersion.Version.ToString()+"/"+
            File.GetLastWriteTimeUtc(Path.Combine(Environment.SystemDirectory,"mscms.dll")).Ticks;
        internal static string CacheDirectory=Path.Combine(AppLog.LogDirectory,"display-icc");
        internal static DisplayCube Load(ColorContext source,ColorContext target,string sourceKey,string targetKey) {
            var cube=new DisplayCube();
            // Fixed-size slots are shared by windows and processes. Only calibration data goes to disk.
            using(var hash=SHA256.Create()) {
                byte[] key=hash.ComputeHash(Encoding.UTF8.GetBytes("rgb65-v1/"+engineVersion+"/"+sourceKey+"/"+targetKey));
                string path=Path.Combine(CacheDirectory,(key[0]&15).ToString("X")+".bin");
                try {
                    using(var reader=new BinaryReader(new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete))) {
                        if(reader.BaseStream.Length==64+cube.colors.Length&&Equal(key,reader.ReadBytes(32))) {
                            byte[] checksum=reader.ReadBytes(32);
                            int pos=0;
                            while(pos<cube.colors.Length) {
                                int n=reader.Read(cube.colors,pos,cube.colors.Length-pos);
                                if(n==0)break;
                                pos+=n;
                            }
                            if(pos==cube.colors.Length&&Equal(checksum,hash.ComputeHash(cube.colors)))return cube;
                        }
                    }
                } catch(IOException) {} catch(UnauthorizedAccessException) {}
                cube.Build(source,target);
                string temp=path+"."+Guid.NewGuid().ToString("N");
                try {
                    Directory.CreateDirectory(CacheDirectory);
                    using(var writer=new BinaryWriter(new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))) {
                        writer.Write(key);writer.Write(hash.ComputeHash(cube.colors));writer.Write(cube.colors);
                    }
                    if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
                } catch(IOException) {} catch(UnauthorizedAccessException) {}
                finally {try{File.Delete(temp);}catch(IOException){}catch(UnauthorizedAccessException){}}
            }
            return cube;
        }
        static bool Equal(byte[] a,byte[] b) {
            if(a.Length!=b.Length)return false;
            for(int i=0;i<a.Length;i++)if(a[i]!=b[i])return false;
            return true;
        }
        void Build(ColorContext source,ColorContext target) {
            for(int r=0;r<Side;r++)for(int g=0;g<Side;g++)for(int b=0;b<Side;b++) {
                int i=(r*RedStep+g*GreenStep+b)*4;
                colors[i]=(byte)Math.Min(255,b*4);colors[i+1]=(byte)Math.Min(255,g*4);
                colors[i+2]=(byte)Math.Min(255,r*4);colors[i+3]=255;
            }
            var samples=BitmapSource.Create(Side*Side,Side,96,96,PixelFormats.Bgra32,null,colors,Side*Side*4);
            var mapped=new ColorConvertedBitmap(samples,source,target,PixelFormats.Bgra32);
            mapped.CopyPixels(colors,Side*Side*4,0);
        }
        // Use the same tetrahedra and rounding as Apply. Opaque pixels need
        // no unpremultiplication. Each weighted channel is at most 12*255,
        // so blue and red can share a word without carrying between them.
        internal unsafe BitmapSource ApplyOpaque(IntPtr pixels,int size,int width,int height,System.Threading.CancellationToken token) {
            int stride=checked(width*4);
            if(pixels==IntPtr.Zero || width<=0 || height<=0 || size!=checked(stride*height))throw new ArgumentException();
            int bands=Math.Min(Environment.ProcessorCount,1+width*height/750000);
            Parallel.For(0,bands,new ParallelOptions{CancellationToken=token},band=>{
                fixed(byte* table=colors) {
                    int y0=height*band/bands,y1=height*(band+1)/bands;
                    for(int y=y0;y<y1;y++) {
                        token.ThrowIfCancellationRequested();
                        uint* row=(uint*)pixels+width*y;
                        for(int x=0;x<width;x++) {
                            int rgb=(int)row[x],b=rgb&255,g=(rgb>>8)&255,r=(rgb>>16)&255;
                            int rf=(r&3)*(r>=252?4:3),gf=(g&3)*(g>=252?4:3),bf=(b&3)*(b>=252?4:3);
                            Weights w=weights[rf*256+gf*16+bf];
                            byte* v=table+4*((r>>2)*RedStep+(g>>2)*GreenStep+(b>>2));
                            int a=*(int*)v,d=*(int*)(v+w.Second),e=*(int*)(v+w.Third),f=*(int*)(v+4*(RedStep+GreenStep+1));
                            int rb=(a&0xff00ff)*w.W0+(d&0xff00ff)*w.W1+(e&0xff00ff)*w.W2+(f&0xff00ff)*w.W3+0x060006;
                            int green=(a&0xff00)*w.W0+(d&0xff00)*w.W1+(e&0xff00)*w.W2+(f&0xff00)*w.W3;
                            row[x]=0xff000000u|(uint)((rb&65535)/12|(((green>>8)+6)/12<<8)|((rb>>16)/12<<16));
                        }
                    }
                }
            });
            var output=BitmapSource.Create(width,height,96,96,PixelFormats.Pbgra32,null,pixels,size,stride);
            output.Freeze();return output;
        }
        internal unsafe BitmapSource Apply(BitmapSource input) {
            if(input.Format!=PixelFormats.Pbgra32)input=new FormatConvertedBitmap(input,PixelFormats.Pbgra32,null,0);
            int width=input.PixelWidth,height=input.PixelHeight,stride=checked(input.PixelWidth*4);
            byte[] pixels=HeicFastDecoder.RentPixels(checked(stride*height));
            try {
                input.CopyPixels(pixels,stride,0);
                int bands=Math.Min(Environment.ProcessorCount,Math.Min(4,1+(int)((long)width*height/750000)));
                Parallel.For(0,bands,band=>{
                    fixed(byte* table=colors,buffer=pixels) {
                        byte* p=buffer+(long)stride*(height*band/bands),end=buffer+(long)stride*(height*(band+1)/bands);
                        for(;p<end;p+=4) {
                            int b=p[0],g=p[1],r=p[2],a=p[3];
                            if(a==0)continue;
                            if(a<255) {
                                b=Math.Min(255,(b*255+a/2)/a);g=Math.Min(255,(g*255+a/2)/a);r=Math.Min(255,(r*255+a/2)/a);
                            }
                            int rf=(r&3)*(r>=252?4:3),gf=(g&3)*(g>=252?4:3),bf=(b&3)*(b>=252?4:3);
                            Weights w=weights[rf*256+gf*16+bf];
                            byte* v=table+4*((r>>2)*RedStep+(g>>2)*GreenStep+(b>>2));
                            for(int c=0;c<3;c++,v++) {
                                int value=(v[0]*w.W0+v[w.Second]*w.W1+v[w.Third]*w.W2+v[4*(RedStep+GreenStep+1)]*w.W3+6)/12;
                                p[c]=(byte)(a==255?value:(value*a+127)/255);
                            }
                        }
                    }
                });
                var output=BitmapSource.Create(width,height,96,96,PixelFormats.Pbgra32,null,pixels,stride);
                output.Freeze();return output;
            } finally {HeicFastDecoder.ReturnPixels(pixels);}
        }
    }

    sealed partial class Viewer {
        [DllImport("gdi32.dll",CharSet=CharSet.Unicode)] static extern IntPtr CreateDC(string driver,string device,string output,IntPtr init);
        [DllImport("gdi32.dll",CharSet=CharSet.Unicode)] static extern bool GetICMProfile(IntPtr dc,ref uint size,StringBuilder path);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        internal Func<string,string> ReadMonitorProfile=MonitorProfile;
        readonly DispatcherTimer colorTimer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(100)};
        PhotoDisplay photoDisplay=PhotoDisplay.Standard;
        string colorDevice,colorProfilePath;
        long colorProfileStamp;
        static string MonitorProfile(string device) {
            IntPtr dc=CreateDC("DISPLAY",device,null,IntPtr.Zero);
            if(dc==IntPtr.Zero)return null;
            try {
                uint size=1024;
                var path=new StringBuilder((int)size);
                if(!GetICMProfile(dc,ref size,path)) {
                    if(size<=path.Capacity||size>32768)return null;
                    path=new StringBuilder((int)size);
                    if(!GetICMProfile(dc,ref size,path))return null;
                }
                return path.ToString();
            } finally {DeleteDC(dc);}
        }
        void InitializePhotoColor() {
            SourceInitialized+=delegate {
                var source=PresentationSource.FromVisual(this) as HwndSource;
                if(source!=null)source.AddHook(ColorMessage);
                UpdatePhotoDisplay(true);
            };
            LocationChanged+=delegate {colorTimer.Stop();colorTimer.Start();};
            // Resizing across the monitor boundary can change the majority
            // display without moving the window's top left corner.
            SizeChanged+=delegate {colorTimer.Stop();colorTimer.Start();};
            colorTimer.Tick+=delegate {colorTimer.Stop();UpdatePhotoDisplay(false);RefreshSingleMonitor();};
            Activated+=delegate {UpdatePhotoDisplay(true);};
            Closed+=delegate {colorTimer.Stop();};
        }
        IntPtr ColorMessage(IntPtr hwnd,int message,IntPtr wp,IntPtr lp,ref bool handled) {
            if(message==0x7e||message==0x1a)QueueMonitorProfileRefresh();
            return IntPtr.Zero;
        }
        void QueueMonitorProfileRefresh() {
            // Recheck the destination even if DIPs, resolution or device name
            // stay the same. Keep the color transforms if the profile matches.
            colorDevice=null;
            colorTimer.Stop();
            colorTimer.Start();
        }
        void UpdatePhotoDisplay(bool refresh) {
            IntPtr hwnd=new WindowInteropHelper(this).Handle;if(hwnd==IntPtr.Zero)return;
            string device=System.Windows.Forms.Screen.FromHandle(hwnd).DeviceName;
            if(!refresh&&colorDevice==device)return;
            colorDevice=device;
            string path=ReadMonitorProfile(device);
            long stamp=0;
            try{if(!String.IsNullOrEmpty(path))stamp=File.GetLastWriteTimeUtc(path).Ticks;}
            catch(IOException){path=null;}
            catch(UnauthorizedAccessException){path=null;}
            if(String.Equals(path,colorProfilePath,StringComparison.OrdinalIgnoreCase)&&stamp==colorProfileStamp)return;
            var display=PhotoDisplay.Standard;
            if(!String.IsNullOrEmpty(path)) {
                try{display=PhotoDisplay.ForMonitor(path);}
                catch(Exception ex){AppLog.Write("ICC","Using sRGB after monitor profile error ("+ex.GetType().Name+")");}
            }
            colorProfilePath=path;colorProfileStamp=stamp;SetPhotoDisplay(display);
        }
        internal void SetPhotoDisplay(PhotoDisplay display) {
            if(photoDisplay!=display && loader!=null) {
                CancelRawWarm();
                loader.DropRaw();
            }
            if(gridGpu!=null&&photoDisplay!=display)gridGpu.Reset();
            photoDisplay=display;
            if(loader!=null)loader.DisplayColors=display;
            surface.DisplayColors=display;surface.ReleaseFastView();surface.InvalidateVisual();
            foreach(var cell in cellImages)if(cell!=null){cell.DisplayColors=display;cell.ReleaseFastView();cell.InvalidateVisual();}
            if(stripSurface!=null)stripSurface.InvalidateVisual();
            RefreshSingleMonitor();
        }
    }
}
