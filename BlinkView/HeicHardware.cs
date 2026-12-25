using System;
using System.IO;
using System.Text;
using System.Diagnostics;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BlinkView {
    static class HeicHardware {
        static readonly object gate=new object();
        static readonly HashSet<Process> processes=new HashSet<Process>();
        static bool stopped;
        static bool? hasFastDlls;

        public static bool HasFastDlls() {
            if(hasFastDlls.HasValue) return hasFastDlls.Value;
            try {
                string dir=FFmpegPaths.Folder;
                bool ok=File.Exists(Path.Combine(dir,"avcodec-63.dll"))&&File.Exists(Path.Combine(dir,"avutil-61.dll"))&&File.Exists(Path.Combine(dir,"swscale-10.dll"))&&
                    (!PackagePaths.IsPackaged||File.Exists(Path.Combine(dir,"swresample-7.dll")));
                hasFastDlls=ok;
                return ok;
            } catch {
                hasFastDlls=false;
                return false;
            }
        }

        public static string Quote(string value) {
            var b=new StringBuilder("\""); int slashes=0;
            foreach(char c in value) { if(c=='\\') { slashes++; continue; } b.Append('\\',c=='"'?slashes*2+1:slashes);b.Append(c);slashes=0; }
            b.Append('\\',slashes*2);return b.Append('"').ToString();
        }

        public static void StopAll() { lock(gate) { stopped=true; foreach(var p in processes) try { p.Kill(); } catch { } } }

        static byte[] Run(string executable,string arguments,int maxBytes,int timeout) {
            string path=Path.Combine(FFmpegPaths.Folder,executable);
            if(!File.Exists(path)||!FFmpegPaths.CanLoad()) throw new FileNotFoundException("缺少圖片解碼元件："+executable);
            using(var process=new Process { StartInfo=new ProcessStartInfo(path,arguments) { UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,WorkingDirectory=Path.GetDirectoryName(path) } }) {
                if(PackagePaths.IsPackaged)process.StartInfo.EnvironmentVariables["PATH"]=Environment.SystemDirectory;
                lock(gate) { if(stopped) throw new OperationCanceledException(); process.Start(); processes.Add(process); }
                try {
                    var stdout=Task.Run(()=> { using(var output=new MemoryStream()) { byte[] block=new byte[65536]; int n; while((n=process.StandardOutput.BaseStream.Read(block,0,block.Length))>0) {
                        if(output.Length+n>maxBytes) { try { process.Kill(); } catch { } throw new InvalidDataException("圖片解碼輸出超出限制"); }
                        output.Write(block,0,n);
                    } return output.ToArray(); } });
                    var stderr=Task.Run(()=> { var tail=new StringBuilder(); char[] block=new char[2048]; int n; while((n=process.StandardError.Read(block,0,block.Length))>0) { tail.Append(block,0,n); if(tail.Length>12000) tail.Remove(0,tail.Length-12000); } return tail.ToString(); });
                    if(!process.WaitForExit(timeout)) { try { process.Kill(); } catch { } throw new TimeoutException("圖片解碼逾時"); }
                    if(!Task.WaitAll(new Task[] {stdout,stderr},5000)) throw new TimeoutException("圖片解碼輸出逾時");
                    if(process.ExitCode!=0) throw new InvalidOperationException(stderr.Result.Trim());
                    return stdout.Result;
                } finally { lock(gate) processes.Remove(process); try { if(!process.HasExited) process.Kill(); } catch { } }
            }
        }

        public static Picture ReadWebp(string path,int edge) {
            var clock=Stopwatch.StartNew();
            string input=Quote(Path.GetFullPath(path));
            int orientation=1;
            try { orientation=WebpDirectionWriter.ReadExifOrientation(File.ReadAllBytes(path)); } catch { }
            var probe=Run("ffprobe.exe","-v error -protocol_whitelist file,pipe -select_streams v:0 -show_entries stream=width,height -of json "+input,1048576,20000);
            long probeMs=clock.ElapsedMilliseconds;
            clock.Restart();
            var json=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(Encoding.UTF8.GetString(probe));
            var streams=(System.Collections.IEnumerable)json["streams"]; int width=0,height=0;
            foreach(Dictionary<string,object> stream in streams) { width=Convert.ToInt32(stream["width"]); height=Convert.ToInt32(stream["height"]); break; }
            if(width<1 || height<1 || (long)width*height>TallImagePolicy.MaxFullPixels) throw new InvalidDataException("WebP 尺寸無效或超過 2.56 億像素。");
            int w, h;
            PhotoFit.Size(width,height,orientation,edge,out w,out h);
            byte[] bmp=Run("ffmpeg.exe","-v error -nostdin -threads 1 -protocol_whitelist file,pipe -i "+input+" -frames:v 1 -vf "+Quote("scale="+w+":"+h)+" -an -sn -c:v bmp -pix_fmt bgra -f image2pipe pipe:1",checked(w*h*4+1048576),45000);
            long decodeMs=clock.ElapsedMilliseconds;
            using(var stream=new MemoryStream(bmp,false)) {
                BitmapSource frame=BitmapFrame.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
                Transform transform=OrientationTransform(orientation);
                if(transform!=null) { frame=new TransformedBitmap(frame,transform); frame.Freeze(); }
                frame=new FormatConvertedBitmap(frame,PixelFormats.Pbgra32,null,0); frame.Freeze();
                BitmapSource detached; BitmapSource[] slices; int sliceHeight;
                TallImagePolicy.CreateBitmapsFromSource(frame,HeicFastDecoder.RentPixels,HeicFastDecoder.ReturnPixels,out detached,out slices,out sliceHeight);
                int finalW=orientation>=5&&orientation<=8?height:width;
                int finalH=orientation>=5&&orientation<=8?width:height;
                return new Picture {
                    Bitmap=detached,Slices=slices,SliceHeight=sliceHeight,DecodedWidth=frame.PixelWidth,DecodedHeight=frame.PixelHeight,Width=finalW,Height=finalH,Orientation=orientation,Engine="CPU / WebP",
                    Detail="內附 FFmpeg CPU 解碼；顯示第一個可解碼影格。\n探測 "+probeMs+" ms｜解碼 "+decodeMs+" ms",
                    Metrics=new DecodeMetrics { ProbeMs=probeMs,DecodeMs=decodeMs,Engine="CPU / WebP",Format="WEBP" }
                };
            }
        }

        static Transform OrientationTransform(int orientation) {
            switch(orientation) {
                case 2: return new ScaleTransform(-1,1);
                case 3: return new RotateTransform(180);
                case 4: return new ScaleTransform(1,-1);
                case 5: return new MatrixTransform(0,1,1,0,0,0);
                case 6: return new RotateTransform(90);
                case 7: return new MatrixTransform(0,-1,-1,0,0,0);
                case 8: return new RotateTransform(270);
                default: return null;
            }
        }

        static readonly object recentGate=new object();
        static string recentPath;
        static FileStamp recentStamp;
        static byte[] recentBytes;
        static long recentReadMs;

        static void StashRecent(string path,FileStamp stamp,byte[] bytes,long readMs) {
            lock(recentGate) { recentPath=path; recentStamp=stamp; recentBytes=bytes; recentReadMs=readMs; }
        }

        static byte[] TakeRecent(string path,FileStamp stamp,out long readMs) {
            readMs=0;
            lock(recentGate) {
                if(recentBytes!=null&&String.Equals(recentPath,path,StringComparison.OrdinalIgnoreCase)&&recentStamp!=null&&recentStamp.Equals(stamp)) {
                    byte[] b=recentBytes; readMs=recentReadMs;
                    recentPath=null; recentStamp=null; recentBytes=null; recentReadMs=0;
                    return b;
                }
            }
            return null;
        }

        public static bool TryReadFastThumbnail(string path,out Picture picture) {
            picture=null;
            if(!HasFastDlls())return false;
            try {
                var fi=new FileInfo(path);
                if(!fi.Exists||fi.Length>512L*1024*1024)return false;
                var stamp=FileStamp.Read(path);
                var cached=HeicProbeCache.TryGet(path,stamp);
                HeicContainerInfo info=cached!=null?cached.Container:null;
                byte[] bytes=null;
                long readMs=0;
                if(fi.Length<=64L*1024*1024) {
                    var rsw=Stopwatch.StartNew();
                    bytes=File.ReadAllBytes(path);
                    readMs=rsw.ElapsedMilliseconds;
                    if(info==null) {
                        using(var ms=new MemoryStream(bytes,false))
                            info=HeicContainer.Inspect(ms);
                        HeicProbeCache.Put(path,new HeicAnalysisEntry { Stamp=stamp,Container=info,RequiresWic=info.RequiresWic,WicReason=info.WicReason });
                    }
                    StashRecent(path,stamp,bytes,readMs);
                } else if(info==null) {
                    info=HeicContainer.Inspect(path);
                    HeicProbeCache.Put(path,new HeicAnalysisEntry { Stamp=stamp,Container=info,RequiresWic=info.RequiresWic,WicReason=info.WicReason });
                }
                if(!info.IsAv1&&!info.SupportsHevc)return false;
                return HeicFastDecoder.TryReadThumbnail(path,info,bytes,readMs,out picture);
            } catch {
                return false;
            }
        }

        public static bool TryRead(string path,int edge,out Picture picture,out string reason) {
            long probeMs; bool probeCacheHit;
            return TryRead(path,edge,out picture,out reason,out probeMs,out probeCacheHit);
        }

        public static bool TryRead(string path,int edge,out Picture picture,out string reason,out long probeMs,out bool probeCacheHit) {
            byte[] input; long readMs;
            return TryReadWithInput(path,edge,out picture,out reason,out probeMs,out probeCacheHit,out input,out readMs);
        }

        internal static bool TryReadWithInput(string path,int edge,out Picture picture,out string reason,out long probeMs,
            out bool probeCacheHit,out byte[] preloadedBytes,out long preReadMs) {
            picture=null;reason=null;probeMs=0;probeCacheHit=false;
            FileStamp stamp=null;
            HeicContainerInfo container=null;
            preloadedBytes=null;
            preReadMs=0;
            try {
                var clock=Stopwatch.StartNew();
                var fileInfo=new FileInfo(path);
                if(fileInfo.Length>512L*1024*1024) throw new NotSupportedException("HEIC 檔案超過 512 MiB");
                stamp=FileStamp.Read(path);

                // Reuse the thumbnail read even if a cached decision goes straight to WIC.
                preloadedBytes=TakeRecent(path,stamp,out preReadMs);
                // 1. Check versioned HEIC analysis cache first (reused across grid -> single -> zoom).
                var cached=HeicProbeCache.TryGet(path,stamp);
                Dictionary<string,object> probeRoot=null;
                if(cached!=null) {
                    probeCacheHit=true;
                    container=cached.Container;
                    if(container!=null&&container.IsJpegContent&&Decoder.UseGpu) {
                        string jpegErr;
                        if(GpuJpeg.TryRead(path,edge,out picture,out jpegErr)) {
                            if(picture.Metrics!=null) { picture.Metrics.ProbeMs=clock.ElapsedMilliseconds; picture.Metrics.ProbeCacheHit=true; }
                            probeMs=clock.ElapsedMilliseconds;
                            return true;
                        }
                    }
                    if(cached.RequiresWic) {
                        reason=String.IsNullOrEmpty(cached.WicReason)?"已判定使用 WIC 解碼":cached.WicReason;
                        probeMs=clock.ElapsedMilliseconds;
                        return false;
                    }
                    probeRoot=cached.ProbeJson;
                }

                // 2. Single-open optimization: on cold load, read the file once into memory (for reasonable file sizes <= 64 MiB),
                //    inspect meta in-memory, and reuse the exact same byte[] directly in HeicFastDecoder!
                if(container==null) {
                    if(preloadedBytes!=null) {
                        var probeSw=Stopwatch.StartNew();
                        using(var ms=new MemoryStream(preloadedBytes,false))
                            container=HeicContainer.Inspect(ms);
                        probeMs=probeSw.ElapsedMilliseconds;
                    } else if(fileInfo.Length<=64L*1024*1024) {
                        var readSw=Stopwatch.StartNew();
                        preloadedBytes=File.ReadAllBytes(path);
                        preReadMs=readSw.ElapsedMilliseconds;
                        var probeSw=Stopwatch.StartNew();
                        using(var ms=new MemoryStream(preloadedBytes,false))
                            container=HeicContainer.Inspect(ms);
                        probeMs=probeSw.ElapsedMilliseconds;
                    } else {
                        var probeSw=Stopwatch.StartNew();
                        container=HeicContainer.Inspect(path);
                        probeMs=probeSw.ElapsedMilliseconds;
                    }
                    if(container.RequiresWic) {
                        HeicProbeCache.MarkRequiresWic(path,stamp,container,container.WicReason);
                        if(container.IsJpegContent&&Decoder.UseGpu) {
                            string jpegErr;
                            if(GpuJpeg.TryRead(path,edge,out picture,out jpegErr)) {
                                if(picture.Metrics!=null) { picture.Metrics.ProbeMs=probeMs; picture.Metrics.ProbeCacheHit=false; }
                                return true;
                            }
                        }
                        reason=container.WicReason;
                        return false;
                    }
                    HeicProbeCache.Put(path,new HeicAnalysisEntry {
                        Stamp=stamp,
                        Container=container,
                        RequiresWic=false,
                        ProbeMs=probeMs
                    });
                } else {
                    probeMs=clock.ElapsedMilliseconds;
                }

                if(!container.SupportsAv1&&!container.SupportsHevc) {
                    reason=I18n.T("WIC CPU 路徑");
                    return false;
                }
                // 3. Multi-grid / small edge fast embedded thumbnail path (reuse preloadedBytes, accept >= 65% of cell edge & >= 240px with matching aspect).
                if(edge>0&&edge<=640&&container.ThumbnailExtent!=null&&HeicFastDecoder.TryReadThumbnail(path,container,preloadedBytes,preReadMs,out picture)) {
                    int minThumbEdge=Math.Max(240,(int)Math.Round(edge*0.65));
                    if(picture.Bitmap!=null&&Math.Max(picture.Bitmap.PixelWidth,picture.Bitmap.PixelHeight)>=minThumbEdge) {
                        double mainRatio=(double)Math.Max(1,picture.Width)/Math.Max(1,picture.Height);
                        double thumbRatio=(double)Math.Max(1,picture.Bitmap.PixelWidth)/Math.Max(1,picture.Bitmap.PixelHeight);
                        if(Math.Abs(mainRatio-thumbRatio)/Math.Max(0.01,mainRatio)<=0.08) {
                            if(picture.Metrics!=null) { picture.Metrics.ProbeMs=probeMs; picture.Metrics.ProbeCacheHit=probeCacheHit; }
                            return true;
                        }
                    }
                    picture=null;
                }

                // 4. The resident decoder chooses among qualified backends and owns all retries.
                if(container.CanFastDecode) {
                    string fastErr;
                    if(HeicFastDecoder.TryRead(path,edge,container,preloadedBytes,preReadMs,probeMs,probeCacheHit,Decoder.UseGpu,out picture,out fastErr))
                        return true;
                    if(!Decoder.UseGpu||container.IccProfile!=null||container.IsAv1) {
                        reason="程序內解碼回退 WIC："+fastErr;
                        return false;
                    }
                }

                // 5. Fallback external ffprobe + ffmpeg.exe path (only for non-ICC BT.709 exotic containers).
                if(container.IccProfile!=null) {
                    reason="廣色域 ICC HEIC 改由 WIC 處理";
                    return false;
                }
                string input=Quote(Path.GetFullPath(path));
                if(probeRoot==null) {
                    byte[] probe=Run("ffprobe.exe","-v error -protocol_whitelist file,pipe -show_streams -show_stream_groups -of json "+input,8*1024*1024,20000);
                    var serializer=new JavaScriptSerializer { MaxJsonLength=8*1024*1024,RecursionLimit=100 };
                    probeRoot=serializer.Deserialize<Dictionary<string,object>>(Encoding.UTF8.GetString(probe));
                    HeicProbeCache.Put(path,new HeicAnalysisEntry {
                        Stamp=stamp,
                        Container=container,
                        ProbeJson=probeRoot,
                        RequiresWic=false,
                        ProbeMs=clock.ElapsedMilliseconds
                    });
                }

                HeicPlan plan;
                try {
                    plan=HeicPlan.Build(probeRoot,edge,container.PrimaryItemId);
                } catch(NotSupportedException nse) {
                    HeicProbeCache.MarkRequiresWic(path,stamp,container,nse.Message);
                    reason=nse.Message;
                    probeMs=clock.ElapsedMilliseconds;
                    return false;
                }
                probeMs=clock.ElapsedMilliseconds;

                var decodeClock=Stopwatch.StartNew();
                string args="-hide_banner -v error -nostdin -threads 1 -noautorotate -protocol_whitelist file,pipe -hwaccel cuda -hwaccel_output_format cuda -c:v hevc_cuvid -i "+input+
                    " -filter_complex_threads 1 -filter_complex "+Quote(plan.Filter)+" -map "+Quote("[out]")+" -frames:v 1 -an -sn -dn -c:v bmp -pix_fmt bgra -f image2pipe pipe:1";
                byte[] bmp=Run("ffmpeg.exe",args,checked(plan.OutputWidth*plan.OutputHeight*4+1048576),45000);
                using(var stream=new MemoryStream(bmp,false)) {
                    BitmapSource source=BitmapFrame.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
                    if(source.PixelWidth!=plan.OutputWidth || source.PixelHeight!=plan.OutputHeight) throw new InvalidDataException("HEIC 輸出尺寸不符");
                    source=new FormatConvertedBitmap(source,PixelFormats.Pbgra32,null,0);
                    int stride=checked(source.PixelWidth*4); byte[] pixels=new byte[checked(stride*source.PixelHeight)];source.CopyPixels(pixels,stride,0);
                    var bitmap=BitmapSource.Create(source.PixelWidth,source.PixelHeight,96,96,PixelFormats.Pbgra32,null,pixels,stride);bitmap.Freeze();
                    long decodeMs=decodeClock.ElapsedMilliseconds;
                    picture=new Picture {
                        Bitmap=bitmap,Width=plan.Width,Height=plan.Height,Engine="GPU / NVDEC",
                        Detail="HEIC：強制 hevc_cuvid / NVDEC；"+plan.Tiles+" 分塊\n"+
                            (plan.CudaResize?"CUDA 預縮圖；CPU 色彩轉換／方向／最終尺寸":"CPU 分塊合成、色彩轉換、方向與縮圖")+"\n"+
                            "探測 "+probeMs+" ms"+(probeCacheHit?"（分析快取命中）":"")+"｜解碼 "+decodeMs+" ms｜總計 "+clock.ElapsedMilliseconds+" ms\n像素回傳 RAM 後由 WPF 呈現，非零拷貝。",
                        Metrics=new DecodeMetrics { ProbeMs=probeMs,DecodeMs=decodeMs,ProbeCacheHit=probeCacheHit,Engine="GPU / NVDEC",Format="HEIC" }
                    };
                }
                return true;
            } catch(OperationCanceledException) {throw;}
            catch(Exception ex) {
                reason=ex.GetBaseException().Message;
                return false;
            }
        }
    }
}
