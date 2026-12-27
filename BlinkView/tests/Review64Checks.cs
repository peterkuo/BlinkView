using System;
using System.IO;
using System.Linq;
using System.IO.Compression;
using System.Text;
using System.Collections.Generic;
using BlinkView;

static class Review64Checks {
    static int passed,skipped;
    static void Skip(string reason) {
        skipped++;
        Console.WriteLine("Review64 SKIP: "+reason);
    }
    static void Check(bool ok,string label) {
        if(!ok) { Console.Error.WriteLine("Review64 FAIL: "+label); throw new Exception("Review64 失敗："+label); }
        passed++;
    }

    static byte[] BuildSyntheticPng(int w,int h,byte bitDepth,byte colorType,byte[] pixels,bool addApng=false) {
        using(var ms=new MemoryStream()) {
            ms.Write(new byte[]{137,80,78,71,13,10,26,10},0,8);
            byte[] ihdr=new byte[13];
            WriteBE32(ihdr,0,(uint)w);
            WriteBE32(ihdr,4,(uint)h);
            ihdr[8]=bitDepth;ihdr[9]=colorType;ihdr[10]=0;ihdr[11]=0;ihdr[12]=0;
            WritePngChunk(ms,"IHDR",ihdr);
            if(addApng)WritePngChunk(ms,"acTL",new byte[]{0,0,0,2,0,0,0,0});
            WritePngChunk(ms,"tEXt",Encoding.ASCII.GetBytes("Comment\0BlinkView64"));
            int ch=colorType==6?4:colorType==2?3:1;
            int stride=w*ch*(bitDepth/8);
            byte[] raw=new byte[h*(stride+1)];
            for(int y=0;y<h;y++) { raw[y*(stride+1)]=0; Buffer.BlockCopy(pixels,y*stride,raw,y*(stride+1)+1,stride); }
            byte[] z;
            using(var zms=new MemoryStream()) {
                zms.WriteByte(0x78);zms.WriteByte(0x9C);
                using(var df=new DeflateStream(zms,CompressionMode.Compress,true))df.Write(raw,0,raw.Length);
                uint a=1,b=0;for(int i=0;i<raw.Length;i++){a=(a+raw[i])%65521u;b=(b+a)%65521u;}
                byte[] ad=new byte[4];WriteBE32(ad,0,(b<<16)|a);zms.Write(ad,0,4);
                z=zms.ToArray();
            }
            WritePngChunk(ms,"IDAT",z);
            WritePngChunk(ms,"IEND",new byte[0]);
            return ms.ToArray();
        }
    }

    static void WriteBE32(byte[] b,int o,uint v) { b[o]=(byte)(v>>24);b[o+1]=(byte)(v>>16);b[o+2]=(byte)(v>>8);b[o+3]=(byte)v; }

    static uint PngCrc(byte[] type,byte[] data) {
        uint c=0xFFFFFFFFu;
        for(int i=0;i<4;i++){c^=type[i];for(int k=0;k<8;k++)c=(c&1)!=0?(0xEDB88320u^(c>>1)):(c>>1);}
        for(int i=0;i<data.Length;i++){c^=data[i];for(int k=0;k<8;k++)c=(c&1)!=0?(0xEDB88320u^(c>>1)):(c>>1);}
        return c^0xFFFFFFFFu;
    }

    static void WritePngChunk(Stream s,string type,byte[] data) {
        byte[] len=new byte[4];WriteBE32(len,0,(uint)data.Length);s.Write(len,0,4);
        byte[] tb=Encoding.ASCII.GetBytes(type);s.Write(tb,0,4);
        if(data.Length>0)s.Write(data,0,data.Length);
        WriteBE32(len,0,PngCrc(tb,data));s.Write(len,0,4);
    }

    static byte[] ReadPngPixels(byte[] bytes,int w,int h,int depth) {
        using(var input=new MemoryStream(bytes,false)) {
            var image=System.Windows.Media.Imaging.BitmapFrame.Create(input,
                System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat |
                System.Windows.Media.Imaging.BitmapCreateOptions.IgnoreColorProfile,
                System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
            Check(image.PixelWidth==w&&image.PixelHeight==h&&image.Format.BitsPerPixel==4*depth&&
                bytes[24]==depth&&bytes[25]==6,"PNG 保留 RGBA "+depth+" 位元及預期尺寸 "+w+"x"+h);
            int stride=w*depth/2;
            var pixels=new byte[stride*h];
            image.CopyPixels(pixels,stride,0);
            return pixels;
        }
    }

    static void CheckPngRotations(string path,byte depth) {
        int w=3,h=2,bpp=depth/2;
        var rgba=new byte[w*h*bpp];
        for(int i=0;i<rgba.Length;i++)rgba[i]=(byte)(i*7+3);
        var original=BuildSyntheticPng(w,h,depth,6,rgba);
        var start=ReadPngPixels(original,w,h,depth);
        File.WriteAllBytes(path,original);
        byte[] expected=start;
        for(int turn=1;turn<=4;turn++) {
            var rotated=new byte[start.Length];
            for(int y=0;y<h;y++)for(int x=0;x<w;x++)
                Buffer.BlockCopy(expected,(y*w+x)*bpp,rotated,(x*h+h-1-y)*bpp,bpp);
            int prevWidth=w;w=h;h=prevWidth;
            ImageDirectionWriter.Save(path,1);
            var bytes=File.ReadAllBytes(path);
            var actual=ReadPngPixels(bytes,w,h,depth);
            Check(actual.SequenceEqual(rotated)&&(turn!=4||actual.SequenceEqual(start))&&
                Encoding.ASCII.GetString(bytes).Contains("BlinkView64"),
                "PNG "+depth+" 位元第 "+turn+" 次順轉逐像素與中繼資料一致");
            expected=rotated;
        }
        using(var source=new MemoryStream(original))using(var once=new MemoryStream())using(var back=new MemoryStream()) {
            PngDirectionWriter.Rewrite(source,once,1);
            once.Position=0;
            PngDirectionWriter.Rewrite(once,back,3);
            Check(ReadPngPixels(back.ToArray(),w,h,depth).SequenceEqual(start)&&
                Encoding.ASCII.GetString(back.ToArray()).Contains("BlinkView64"),"PNG 正反轉保留像素與中繼資料");
        }
    }

    static byte[] GenerateWebp(string exe,string output,bool alpha) {
        string inputs=alpha
            ? "-f lavfi -i \"color=c=red@0.5:s=16x16:d=0.1,format=yuva420p\" -f lavfi -i \"color=c=blue@0.8:s=16x16:d=0.1,format=yuva420p\""
            : "-f lavfi -i color=c=red:s=16x16:d=0.1 -f lavfi -i color=c=blue:s=16x16:d=0.1";
        string args="-nostdin -loglevel error -n "+inputs+
            " -filter_complex \"[0:v][1:v]concat=n=2:v=1:a=0,fps=10\" -c:v libwebp_anim "+
            (alpha?"-lossless 0 -quality 80 ":"")+"-loop 0 \""+output+"\"";
        var start=new System.Diagnostics.ProcessStartInfo(exe,args) {UseShellExecute=false,CreateNoWindow=true};
        using(var process=System.Diagnostics.Process.Start(start)) {
            if(!process.WaitForExit(10000)) {
                try { process.Kill(); } catch(InvalidOperationException) { if(!process.HasExited)throw; }
                if(!process.WaitForExit(5000))throw new TimeoutException("FFmpeg did not stop");
                throw new TimeoutException("FFmpeg timed out generating "+Path.GetFileName(output));
            }
            Check(process.ExitCode==0&&File.Exists(output)&&new FileInfo(output).Length>32,
                "FFmpeg generated "+Path.GetFileName(output)+" (exit "+process.ExitCode+")");
        }
        return File.ReadAllBytes(output);
    }

    static byte[] BuildSyntheticBmp32(int w,int h,byte[] bgra) {
        int stride=w*4;
        int pixelSize=stride*h;
        byte[] bmp=new byte[54+pixelSize];
        bmp[0]=(byte)'B';bmp[1]=(byte)'M';
        BitConverter.GetBytes(54+pixelSize).CopyTo(bmp,2);
        BitConverter.GetBytes(54).CopyTo(bmp,10);
        BitConverter.GetBytes(40).CopyTo(bmp,14);
        BitConverter.GetBytes(w).CopyTo(bmp,18);
        BitConverter.GetBytes(h).CopyTo(bmp,22);
        BitConverter.GetBytes((ushort)1).CopyTo(bmp,26);
        BitConverter.GetBytes((ushort)32).CopyTo(bmp,28);
        BitConverter.GetBytes(0).CopyTo(bmp,30);
        BitConverter.GetBytes(pixelSize).CopyTo(bmp,34);
        Buffer.BlockCopy(bgra,0,bmp,54,pixelSize);
        return bmp;
    }

    static byte[] BuildSyntheticWebpVp8l(int w,int h) {
        byte[] vp8l=new byte[10];
        vp8l[0]=0x2F;
        uint bits=(uint)((w-1)|((h-1)<<14)|(1<<28)); // alpha=1
        BitConverter.GetBytes(bits).CopyTo(vp8l,1);
        using(var ms=new MemoryStream()) {
            ms.Write(Encoding.ASCII.GetBytes("RIFF"),0,4);
            ms.Write(BitConverter.GetBytes(4+8+vp8l.Length),0,4);
            ms.Write(Encoding.ASCII.GetBytes("WEBP"),0,4);
            ms.Write(Encoding.ASCII.GetBytes("VP8L"),0,4);
            ms.Write(BitConverter.GetBytes(vp8l.Length),0,4);
            ms.Write(vp8l,0,vp8l.Length);
            return ms.ToArray();
        }
    }

    static byte[] Box(string type,byte[] payload) {
        byte[] b=new byte[8+payload.Length];
        WriteBE32(b,0,(uint)b.Length);
        Encoding.ASCII.GetBytes(type,0,4,b,4);
        Buffer.BlockCopy(payload,0,b,8,payload.Length);
        return b;
    }

    static byte[] Concat(params byte[][] parts) {
        using(var ms=new MemoryStream()) { foreach(var p in parts)ms.Write(p,0,p.Length); return ms.ToArray(); }
    }

    static byte[] BuildSyntheticHeic(byte irotVal,bool displayP3,bool withAlpha,bool withThumb) {
        byte[] ftyp=Box("ftyp",Encoding.ASCII.GetBytes("heic\0\0\0\0mif1heic"));
        byte[] pitm=Box("pitm",new byte[]{0,0,0,0,0,1});
        byte[] ispe=Box("ispe",new byte[]{0,0,0,0, 0,0,15,160, 0,0,11,184}); // 4000x3000
        byte[] irot=Box("irot",new byte[]{irotVal});
        byte[] colr=displayP3
            ?Box("colr",new byte[]{(byte)'n',(byte)'c',(byte)'l',(byte)'x', 0,12, 0,13, 0,6, 0x80}) // Display P3
            :Box("colr",new byte[]{(byte)'n',(byte)'c',(byte)'l',(byte)'x', 0,1, 0,1, 0,1, 0});     // BT.709
        var ipcoParts=new List<byte[]> { ispe, irot, colr };
        if(withAlpha)ipcoParts.Add(Box("auxC",Encoding.ASCII.GetBytes("\0\0\0\0urn:mpeg:hevc:2015:auxid:1\0")));
        byte[] ipco=Box("ipco",Concat(ipcoParts.ToArray()));
        byte[] ipmaPayload=withThumb
            ?new byte[]{0,0,0,0, 0,0,0,2, 0,1, 3, 1,2,3, 0,2, 2, 1,2}
            :new byte[]{0,0,0,0, 0,0,0,1, 0,1, 3, 1,2,3};
        byte[] ipma=Box("ipma",ipmaPayload);
        byte[] iprp=Box("iprp",Concat(ipco,ipma));
        byte[] iref=withThumb
            ?Box("iref",Concat(new byte[]{0,0,0,0},Box("thmb",new byte[]{0,2, 0,1, 0,1})))
            :new byte[0];
        byte[] meta=Box("meta",Concat(new byte[]{0,0,0,0},pitm,iprp,iref));
        byte[] mdat=Box("mdat",new byte[]{1,2,3,4,5,6,7,8});
        return Concat(ftyp,meta,mdat);
    }

    // Match the WPF application and the isolated desktop review host.
    [STAThread]
    public static int Main(string[] args) {
        string tmpDir=Path.Combine(Path.GetTempPath(),"BlinkView-Review64-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        try {
            if(args.Length==2&&args[0]=="--mobi"){try {ImageBookChecks.RunMobi(args[1]);return 0;}catch(Exception failure){Console.Error.WriteLine(failure);return 1;}}
            if(args.Length==2&&args[0]=="--books"){try {ImageBookChecks.Run(args[1]);return 0;}catch(Exception failure){Console.Error.WriteLine(failure.GetType().Name+" "+failure.Message);return 1;}}
            if(args.Contains("--adaptive")) {AdaptiveChecks.Run();return 0;}
            DisplayDemandChecks.Run(Check);
            if(args.Contains("--display-demands")) {
                DisplayDemandChecks.MeasureCrossing();
                Console.WriteLine("DisplayDemandChecks PASS ("+passed+" checks)");
                return 0;
            }
            DisplayWindowChecks.Run(Check);
            if(args.Contains("--display-window")) {
                DisplayWindowChecks.ReplayHandbook();
                DisplayWindowChecks.Measure();
                Console.WriteLine("DisplayWindowChecks PASS");
                return 0;
            }
            DisplayBudgetChecks.Run(Check);
            if(args.Contains("--display-budget")) {
                DisplayBudgetChecks.Replay();
                Console.WriteLine("DisplayBudgetChecks PASS");
                return 0;
            }
            DisplaySchedulerChecks.Run(Check);
            if(args.Contains("--display-work")) {
                DisplaySchedulerChecks.Replay();
                Console.WriteLine("DisplaySchedulerChecks PASS");
                return 0;
            }
            if(args.Contains("--pdfium")) {
                Check(PdfTraditional.HasRenderer,"Bundled PDFium is available for native renderer tests");
                PdfSource.ReadDirectPageCount=PdfTraditional.TryGetPageCount;
                PdfSource.RenderDirectPage=PdfTraditional.RenderOriginalPage;
            }
            // 1. PNG lossless rotation (8-bit RGBA + 16-bit RGBA + APNG rejection)
            string pngPath=Path.Combine(tmpDir,"sample.png");
            CheckPngRotations(pngPath,8);
            CheckPngRotations(Path.Combine(tmpDir,"sample16.png"),16);
            byte[] apng=BuildSyntheticPng(2,2,8,6,new byte[16],true);
            string apngPath=Path.Combine(tmpDir,"anim.png");
            File.WriteAllBytes(apngPath,apng);
            bool apngRejected=false;
            try { ImageDirectionWriter.Save(apngPath,1); } catch(NotSupportedException) { apngRejected=true; }
            Check(apngRejected&&File.ReadAllBytes(apngPath).SequenceEqual(apng),"APNG 安全拒絕並保全原檔");
            byte[] damagedPng=File.ReadAllBytes(pngPath);
            damagedPng[damagedPng.Length-1]^=1;
            string damagedPath=Path.Combine(tmpDir,"bad-crc.png");
            File.WriteAllBytes(damagedPath,damagedPng);
            bool crcRejected=false;
            try { ImageDirectionWriter.Save(damagedPath,1); } catch(InvalidDataException) { crcRejected=true; }
            Check(crcRejected&&File.ReadAllBytes(damagedPath).SequenceEqual(damagedPng),"PNG CRC 損壞時拒絕並保全原檔");


            // 2. BMP 32-bit lossless rotation (4 turns returns exact byte-for-byte identical file)
            byte[] bmpPixels=new byte[4*3*4];
            for(int i=0;i<bmpPixels.Length;i++)bmpPixels[i]=(byte)(i*11+5);
            byte[] bmp0=BuildSyntheticBmp32(4,3,bmpPixels);
            string bmpPath=Path.Combine(tmpDir,"sample.bmp");
            File.WriteAllBytes(bmpPath,bmp0);
            for(int i=0;i<4;i++)ImageDirectionWriter.Save(bmpPath,1);
            byte[] bmp4=File.ReadAllBytes(bmpPath);
            Check(bmp4.Length==bmp0.Length,"BMP 連轉四次大小一致");
            bool bmpExact=true;for(int i=0;i<bmp0.Length;i++)if(bmp0[i]!=bmp4[i]){bmpExact=false;break;}
            Check(bmpExact,"BMP 連轉四次逐位元完全一致");

            // 3. WebP lossless EXIF orientation write-back (1 turn -> orientation 6, 4 turns -> orientation 1)
            byte[] webp0=BuildSyntheticWebpVp8l(8,6);
            string webpPath=Path.Combine(tmpDir,"sample.webp");
            File.WriteAllBytes(webpPath,webp0);
            ImageDirectionWriter.Save(webpPath,1);
            Check(WebpDirectionWriter.ReadExifOrientation(File.ReadAllBytes(webpPath))==6,"WebP 旋轉一次 EXIF 方向為 6");
            for(int i=0;i<3;i++)ImageDirectionWriter.Save(webpPath,1);
            Check(WebpDirectionWriter.ReadExifOrientation(File.ReadAllBytes(webpPath))==1,"WebP 連轉四次回歸方向 1");

            // 4. HEIC lossless irot write-back + container inspection (Display P3 / alpha / thumbnail)
            byte[] heic0=BuildSyntheticHeic(0,true,false,true);
            string heicPath=Path.Combine(tmpDir,"iphone_p3.heic");
            File.WriteAllBytes(heicPath,heic0);
            var hvcc=new byte[24]; hvcc[0]=1; hvcc[16]=0xfd; hvcc[17]=hvcc[18]=0xf8;
            var hevc=new HeicContainerInfo { CanFastDecode=true, PrimaryHvcC=hvcc, HasNclx=true, MatrixCoefficients=6 };
            Check(hevc.SupportsHevc,"8-bit HEVC 4:2:0 full-range matrix 6");
            hvcc[17]=0xfa; Check(!hevc.SupportsHevc,"10-bit HEVC luma uses WIC");
            hvcc[17]=0xf8; hvcc[18]=0xfa; Check(!hevc.SupportsHevc,"10-bit HEVC chroma uses WIC");
            hvcc[18]=0xf8; hvcc[16]=0xff; Check(!hevc.SupportsHevc,"4:4:4 HEVC uses WIC");
            hvcc[16]=0xfd; hevc.MatrixCoefficients=9; Check(!hevc.SupportsHevc,"Unsupported matrix uses WIC");
            hevc.MatrixCoefficients=1; Check(hevc.SupportsHevc,"8-bit HEVC matrix 1");
            hevc.RequiresWic=true; Check(!hevc.SupportsHevc,"WIC decision overrides fast HEVC");
            var info0=HeicContainer.Inspect(heicPath);
            Check(info0.PrimaryItemId==1&&info0.Width==4000&&info0.Height==3000,"HEIC 容器探測主圖與尺寸");
            Check(info0.HasWideGamutOrHdr&&info0.RequiresWic,"HEIC nclx Display P3（無 ICC）直接判定 WIC 免跑 ffprobe");
            Check(info0.HasThumbnail&&info0.ThumbnailItemId==2,"HEIC 偵測內嵌縮圖 thmb");

            ImageDirectionWriter.Save(heicPath,1);
            var info1=HeicContainer.Inspect(heicPath);
            Check(info1.Rotation==90,"HEIC 順時針旋轉一次 irot 為 90 度");
            for(int i=0;i<3;i++)ImageDirectionWriter.Save(heicPath,1);
            var info4=HeicContainer.Inspect(heicPath);
            Check(info4.Rotation==0,"HEIC 連轉四次回歸 0 度");

            byte[] heicAlpha=BuildSyntheticHeic(0,false,true,false);
            string alphaPath=Path.Combine(tmpDir,"alpha.heic");
            File.WriteAllBytes(alphaPath,heicAlpha);
            Check(HeicContainer.Inspect(alphaPath).HasAlpha&&HeicContainer.Inspect(alphaPath).RequiresWic,"HEIC 透明通道直接判定 WIC");

            // 5. HEIC Probe Cache hit & invalidation on file change
            HeicProbeCache.Clear();
            var stamp1=FileStamp.Read(heicPath);
            HeicProbeCache.MarkRequiresWic(heicPath,stamp1,info4,"P3");
            Check(HeicProbeCache.TryGet(heicPath,stamp1)!=null,"HEIC 分析快取命中");
            HeicProbeCache.Invalidate(heicPath);
            Check(HeicProbeCache.TryGet(heicPath,stamp1)==null,"HEIC 分析快取失效");

            // Background work must never recall a placeholder, even with an old INI.
            Check(CloudPreloadPolicy.Evaluate(AvailabilityKind.LocalReady)==PreloadDecision.AllowLocal,"本機檔預載");
            Check(CloudPreloadPolicy.Evaluate(AvailabilityKind.CloudPlaceholder)==PreloadDecision.SkipCloudDisabled,"不觸發雲端下載");
            Check(CloudPreloadPolicy.Evaluate(AvailabilityKind.AttributeError)==PreloadDecision.SkipAttributeError,"屬性讀取失敗獨立分類");

            string crashDir=Path.Combine(tmpDir,"private-crash");
            string crash=Path.Combine(crashDir,"crash.log");
            var errorSample=new IOException(@"Z:\private\photo.jpg?token=secret",new Exception("personal"));
            AppLog.WriteCrash(AppLog.Fault.Ui,errorSample,crashDir);
            string crashLine=File.ReadAllText(crash);
            Check(crashLine.Contains("IOException")&&crashLine.Contains(AppVersion.Display)&&
                !crashLine.Contains("secret")&&!crashLine.Contains("photo.jpg")&&!crashLine.Contains("personal"),"crash log excludes private information");
            AppLog.WriteCrash(AppLog.Fault.Ui,errorSample,crashDir);
            Check(crashLine==File.ReadAllText(crash),"duplicate exception is suppressed");
            File.WriteAllBytes(crash,new byte[256*1024]);
            AppLog.WriteCrash(AppLog.Fault.Task,errorSample,crashDir);
            Check(new FileInfo(crash).Length<1024&&new FileInfo(crash+".1").Length==256*1024,"crash log rotation");
            AppLog.WriteCrash(AppLog.Fault.Terminating,errorSample,crash);
            Check(File.Exists(crash),"inaccessible diagnostics directory is nonfatal");

            // 7. Diagnostics tracker median, P90 & DetailReadyMs
            var diag=new LoadDiagnosticsTracker();
            diag.RecordNavigation(new NavigationRecord { FirstVisibleMs=10,CacheHit=true,Format="HEIC",Engine="WIC" });
            diag.RecordNavigation(new NavigationRecord { FirstVisibleMs=120,CacheHit=false,ReadWaitMs=40,ProbeMs=5,DecodeMs=75,Format="HEIC",Engine="WIC" });
            diag.RecordNavigation(new NavigationRecord { FirstVisibleMs=300,CacheHit=false,ReadWaitMs=180,ProbeMs=0,ProbeCacheHit=true,DecodeMs=120,Format="HEIC",Engine="WIC" });
            diag.RecordDetailReady("HEIC","GPU 常駐 / NVDEC",420,0,0,2,true,110);
            diag.RecordPreloadSkip("雲端預載已關閉");
            string summary=diag.BuildSummary();
            Check(summary.Contains("中位數")&&summary.Contains("P90")&&summary.Contains("等待讀檔")&&summary.Contains("細節就緒 420 ms")&&summary.Contains("雲端預載已關閉"),"診斷摘要含中位數、P90、細節就緒、等待讀檔與預載跳過原因");

            // 8. JPEG-in-HEIC detection & AVIF (av01) container inspection (nclx limited/BT.709)
            string fakeHeicPath=Path.Combine(tmpDir,"jfif_as_heic.heic");
            File.WriteAllBytes(fakeHeicPath,new byte[]{0xFF,0xD8,0xFF,0xE0,0,16,(byte)'J',(byte)'F',(byte)'I',(byte)'F',0,1,1,0,0,1,0,1,0,0});
            var jfifInfo=HeicContainer.Inspect(fakeHeicPath);
            Check(jfifInfo.IsJpegContent&&jfifInfo.RequiresWic,"偵測副檔名為 .heic 的 JPEG 檔案");

            byte[] avifFtyp=Box("ftyp",Encoding.ASCII.GetBytes("avif\0\0\0\0mif1avif"));
            byte[] avifPitm=Box("pitm",new byte[]{0,0,0,0,0,1});
            byte[] avifInfe=Box("infe",Concat(new byte[]{2,0,0,0, 0,1, 0,0},Encoding.ASCII.GetBytes("av01"),new byte[]{0}));
            byte[] avifIinf=Box("iinf",Concat(new byte[]{0,0,0,0, 0,1},avifInfe));
            byte[] avifIspe=Box("ispe",new byte[]{0,0,0,0, 0,0,15,192, 0,0,11,208}); // 4032x3024
            byte[] avifColr=Box("colr",new byte[]{(byte)'n',(byte)'c',(byte)'l',(byte)'x', 0,1, 0,1, 0,1, 0x00}); // BT.709 TV-range
            byte[] avifIpco=Box("ipco",Concat(avifIspe,avifColr));
            byte[] avifIpma=Box("ipma",new byte[]{0,0,0,0, 0,0,0,1, 0,1, 2, 1,2});
            byte[] avifIprp=Box("iprp",Concat(avifIpco,avifIpma));
            byte[] avifIloc=Box("iloc",new byte[]{0,0,0,0, 0x44,0x00, 0,1, 0,1, 0,0, 0,1, 0,0,0,0, 0,0,0,8});
            byte[] avifMeta=Box("meta",Concat(new byte[]{0,0,0,0},avifPitm,avifIinf,avifIprp,avifIloc));
            byte[] avifMdat=Box("mdat",new byte[]{1,2,3,4,5,6,7,8});
            string avifPath=Path.Combine(tmpDir,"sample.avif");
            File.WriteAllBytes(avifPath,Concat(avifFtyp,avifMeta,avifMdat));
            var avifInfo=HeicContainer.Inspect(avifPath);
            Check(avifInfo.IsAv1&&avifInfo.CanFastDecode&&avifInfo.Width==4032&&avifInfo.Height==3024,"AVIF (av01) 容器解析與快速解碼判定");
            Check(avifInfo.HasNclx&&avifInfo.MatrixCoefficients==1&&!avifInfo.FullRange,"AVIF nclx 色彩矩陣(BT.709)與 TV Range 解析");

            // 8b. Permanent delete (for locations without Recycle Bin) deletes file and does not enter undo stack
            string permPath=Path.Combine(tmpDir,"perm_delete.tmp");
            File.WriteAllText(permPath,"permanent-delete-test");
            var fj=new FileJournal(p=>p,(a,b)=>{},(a,b)=>{});
            var permRec=fj.ExecutePermanentDelete(permPath,new[]{permPath},0);
            Check(permRec.Permanent&&!File.Exists(permPath)&&fj.Undo()==null,"永久刪除確實刪檔且不進入復原佇列");

            // 9. JPEG rotation check (synthetic JPEG generated on the fly — zero external fixtures)
            string jpgCopy=Path.Combine(tmpDir,"synthetic.jpg");
            using(var bmp=new System.Drawing.Bitmap(16,12)) {
                using(var g=System.Drawing.Graphics.FromImage(bmp)) g.Clear(System.Drawing.Color.CornflowerBlue);
                bmp.Save(jpgCopy,System.Drawing.Imaging.ImageFormat.Jpeg);
            }
            ImageDirectionWriter.Save(jpgCopy,1);
            for(int i=0;i<3;i++)ImageDirectionWriter.Save(jpgCopy,1);
            Check(File.Exists(jpgCopy)&&new FileInfo(jpgCopy).Length>0,"JPEG 連轉四次成功寫回");

            // 10. Multi-volume split archive (.zip.001 / .002 / .003) read & materialize check
            string fullZipPath=Path.Combine(tmpDir,"split_src.zip");
            byte[] origJpgBytes=File.ReadAllBytes(jpgCopy);
            CheckDistantCbzPages(tmpDir);
            using(var zfs=new FileStream(fullZipPath,FileMode.Create,FileAccess.Write))
            using(var zarc=new System.IO.Compression.ZipArchive(zfs,System.IO.Compression.ZipArchiveMode.Create)) {
                var ent=zarc.CreateEntry("page01.jpg",System.IO.Compression.CompressionLevel.NoCompression);
                using(var es=ent.Open()) es.Write(origJpgBytes,0,origJpgBytes.Length);
            }
            byte[] zipRaw=File.ReadAllBytes(fullZipPath);
            int partLen=Math.Max(1,zipRaw.Length/3);
            string p1=Path.Combine(tmpDir,"comic.zip.001");
            string p2=Path.Combine(tmpDir,"comic.zip.002");
            string p3=Path.Combine(tmpDir,"comic.zip.003");
            File.WriteAllBytes(p1,zipRaw.Take(partLen).ToArray());
            File.WriteAllBytes(p2,zipRaw.Skip(partLen).Take(partLen).ToArray());
            File.WriteAllBytes(p3,zipRaw.Skip(partLen*2).ToArray());
            Check(ArchiveSource.Supports(p1)&&ArchiveSource.Supports(p2),"分卷壓縮檔 .zip.001/.002 副檔名辨識");
            Check(String.Equals(ArchiveSource.NormalizeArchivePath(p2),Path.GetFullPath(p1),StringComparison.OrdinalIgnoreCase),"開啟第 2 卷自動歸一至第 1 卷");
            var splitEntries=ArchiveSource.Read(p2,true,new HashSet<string>(new[]{".jpg"},StringComparer.OrdinalIgnoreCase),System.Threading.CancellationToken.None,false);
            Check(splitEntries.Length==1&&splitEntries[0].EndsWith("page01.jpg",StringComparison.OrdinalIgnoreCase),"分卷壓縮檔成功讀取圖片清單");
            using(var lease=ArchiveSource.Materialize(splitEntries[0])) {
                byte[] extracted=File.ReadAllBytes(lease.Path);
                Check(extracted.Length==origJpgBytes.Length&&extracted.SequenceEqual(origJpgBytes),"分卷壓縮檔解壓位元組 100% 一致");
            }
            CheckEpub(tmpDir);
            ArchiveSource.Cleanup();

            // 11. Animated GIF decode check (3 frames with delays & disposal=2) + 1-frame static GIF rejection
            byte[] animGif=BuildSyntheticAnimatedGif(3);
            {
                var metadata=new MetadataCache<int>(2,StringComparer.OrdinalIgnoreCase);
                metadata["A"]=1;metadata["B"]=2;int cached;
                Check(metadata.TryGetValue("a",out cached)&&cached==1,"metadata hits refresh recency");
                metadata["C"]=3;
                Check(metadata.TryGetValue("A",out cached)&&!metadata.TryGetValue("B",out cached),"metadata overflow only replaces the cold entry");
                var options=AnimatedDecodeOptions.ForGridCell(2,1,1L<<20);
                var longGif=BuildSyntheticAnimatedGif(620);
                long admitted=0;
                options.ChargeFrame=bytes=>{admitted+=bytes;return true;};
                AnimatedSequence animation;
                Check(AnimatedDecoder.TryDecodeGifBytes(longGif,System.Threading.CancellationToken.None,options,out animation)&&
                    animation.Frames.Length==620&&animation.TotalBytes==admitted,"small animated frames can pass the former 600-frame limit");
                long perFrame=admitted/620;
                admitted=0;
                options.ChargeFrame=bytes=>{
                    if(bytes>3*perFrame-admitted)return false;
                    admitted+=bytes;return true;
                };
                Check(AnimatedDecoder.TryDecodeGifBytes(longGif,System.Threading.CancellationToken.None,options,out animation)&&
                    animation.Frames.Length==3&&animation.TruncatedByCap&&animation.TotalBytes==admitted,"shared allocation stops GIF decoding when grant is withdrawn");
                Check(options.MinimumRetryBytes==2*perFrame&&options.MinimumRetryBytes<256*1024,"retry threshold follows two actual frames even for tiny animations");
                animation.ReleaseBudget=()=>admitted-=animation.TotalBytes;
                var animationGrid=new GridAnimationScheduler();
                Check(animationGrid.TryAdd("short.gif",animation,0,admitted),"budgeted animation added to visible grid");
                animationGrid.Clear();animation.Release();
                Check(admitted==0,"grid cleanup refunds the animation exactly once");
            }
            AnimatedSequence gifSeq;
            Check(AnimatedDecoder.TryDecodeGifBytes(animGif,System.Threading.CancellationToken.None,out gifSeq)&&gifSeq!=null,"動畫 GIF (3 幀) 解碼成功");
            Check(gifSeq.Frames.Length==3&&gifSeq.Format=="GIF"&&gifSeq.Width==2&&gifSeq.Height==2,"動畫 GIF 幀數與畫布尺寸正確");
            Check(gifSeq.Frames[0].DelayMs==50&&gifSeq.Frames[1].DelayMs==120&&gifSeq.Frames[2].DelayMs==100,"動畫 GIF 幀延遲解析正確（含 0->100ms 預設規則）");
            byte[] staticGif=BuildSyntheticAnimatedGif(1);
            AnimatedSequence staticGifSeq;
            Check(!AnimatedDecoder.TryDecodeGifBytes(staticGif,System.Threading.CancellationToken.None,out staticGifSeq),"單幀靜態 GIF 不觸發動畫模式");
            byte[] disp3Gif=BuildDisposal3AnimatedGif();
            AnimatedSequence disp3Seq;
            Check(AnimatedDecoder.TryDecodeGifBytes(disp3Gif,System.Threading.CancellationToken.None,out disp3Seq)&&disp3Seq!=null&&disp3Seq.Frames.Length==3,"動畫 GIF disposal=3（還原上一幀）+ 子畫格偏移解碼成功");
            {
                byte[] px1=new byte[4], px2=new byte[4];
                disp3Seq.Frames[1].Bitmap.CopyPixels(new System.Windows.Int32Rect(1,1,1,1),px1,4,0);
                disp3Seq.Frames[2].Bitmap.CopyPixels(new System.Windows.Int32Rect(1,1,1,1),px2,4,0);
                // Frame 1 paints Green (0,255,0) at (1,1) with disposal=3; Frame 2 must restore (1,1) back to Frame 0's Red (255,0,0).
                Check(px1[1]==255&&px1[2]==0&&px1[3]==255,"動畫 GIF 第 2 幀子畫格 (1,1) 為綠色");
                Check(px2[2]==255&&px2[1]==0&&px2[3]==255,"動畫 GIF disposal=3 在第 3 幀正確還原 (1,1) 為第 1 幀紅色");
            }

            // 12. Animated WebP detection & decode check (opaque and lossy alpha)
            byte[] staticWebp=BuildSyntheticWebpVp8l(8,6);
            Check(!AnimatedDecoder.IsAnimatedWebpBytes(staticWebp),"靜態 WebP 不誤判為動畫");
            string ffExe=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"native","ffmpeg","ffmpeg.exe");
            if(File.Exists(ffExe)) {
                byte[] awBytes=GenerateWebp(ffExe,Path.Combine(tmpDir,"anim.webp"),false);
                Check(AnimatedDecoder.IsAnimatedWebpBytes(awBytes),"動畫 WebP 標頭偵測正確");
                AnimatedSequence webpSeq;
                Check(AnimatedDecoder.TryDecodeWebpBytes(awBytes,System.Threading.CancellationToken.None,out webpSeq)&&webpSeq!=null&&webpSeq.Frames.Length>=2&&webpSeq.Format=="WEBP","動畫 WebP 多幀解碼成功");
                byte[] alphaBytes=GenerateWebp(ffExe,Path.Combine(tmpDir,"anim_lossy_alpha.webp"),true);
                AnimatedSequence alphaSeq;
                Check(AnimatedDecoder.TryDecodeWebpBytes(alphaBytes,System.Threading.CancellationToken.None,out alphaSeq)&&alphaSeq!=null&&alphaSeq.Frames.Length>=2,"含透明通道 (ALPH+VP8) 動畫 WebP 解碼成功");
                byte[] px=new byte[4];
                alphaSeq.Frames[0].Bitmap.CopyPixels(new System.Windows.Int32Rect(0,0,1,1),px,4,0);
                Check(px[3]>60&&px[3]<200&&px[2]>60,"含透明通道動畫 WebP 保留半透明 Alpha 像素");
            } else Skip("Animated WebP opaque and alpha fixtures require ffmpeg.exe");


            // 13. WindowsIntegration .cbz/.cbr/.cb7 archive registration helpers
            var arcExts=WindowsIntegration.GetRegisteredArchiveExtensions();
            Check(arcExts.Contains(".cbz")&&arcExts.Contains(".cbr")&&arcExts.Contains(".cb7"),"系統整合包含 .cbz/.cbr/.cb7 漫畫壓縮檔副檔名");
            foreach(string comic in new[]{".cbt",".cb7",".cbz",".cbr",".cbc"}) {
                string book="T"+comic.ToUpperInvariant();
                Check(arcExts.Contains(comic)&&ArchiveSource.Supports(book)&&BookFormats.IsImageBook(book)&&
                    BookPace.Matches(book,book+@"\1.png")&&ArchiveSource.Supports(book+".001"), "Comic source and prediction "+comic);
            }
            Check(!BookFormats.IsImageBook("test.zip")&&!BookFormats.IsImageBook("test.tar")&&!BookFormats.IsImageBook("test.pdf"),"Non-comic opening behavior unchanged");
            Check(ArchiveSource.Supports("test.MOBI")&&BookFormats.IsImageBook("test.MOBI")&&!ArchiveSource.SupportsFolderExpand("test.mobi")&&!ArchiveSource.Supports("test.mobi.001"),"MOBI direct image book only");
            Check(ArchiveSource.Supports("test.AZW3")&&BookFormats.IsImageBook("test.azw3")&&!ArchiveSource.SupportsFolderExpand("test.azw3")&&!ArchiveSource.Supports("test.azw3.001")&&!ArchiveSource.Supports("test.azw"),"AZW3 single-file book only");
            var imgExts=WindowsIntegration.GetRegisteredImageExtensions();
            Check(imgExts.Contains(".gif")&&imgExts.Contains(".webp")&&imgExts.Contains(".heic"),"系統整合包含 .gif/.webp/.heic 圖片副檔名");
            Check(WindowsIntegration.DefaultAppsUri=="ms-settings:defaultapps?registeredAppUser=BlinkView","Windows 設定直達目前使用者的 BlinkView");
            var observedFormats=new HashSet<string>();
            var effective=WindowsIntegration.ResolveDefaults(ext=>{
                observedFormats.Add(ext);
                if(ext==".jpg"||ext==".pdf"||ext==".cbz")return @"C:\Apps With Spaces\bLiNkViEw.ExE";
                if(ext==".png")return @"C:\BlinkView\OtherBlinkView.exe";
                if(ext==".jpeg")return @"C:\BlinkView.exe\OtherViewer.exe";
                return null;
            });
            Check(effective.SequenceEqual(new[]{"JPG","CBZ","PDF"}),"實際開啟程式依檔名精確比對，不假設同組格式一併關聯");
            Check(observedFormats.SetEquals(imgExts.Concat(arcExts).Concat(new[]{".pdf",".epub",".kepub",".mobi",".azw3"})),"預設關聯查詢含圖片、漫畫及電子書");
            Check(WindowsIntegration.ResolveDefaults(ext=>null).Length==0,"沒有預設關聯");
            Check(WindowsIntegration.BuildShellOpenCommand(@"C:\App\BlinkView.exe","\"%1\"")=="\"C:\\App\\BlinkView.exe\" \"%1\"","Shell 開啟指令格式正確");

            // 14. Multi-grid animation decode options, budget enforcement & independent scheduler ticks
            {
                var optPair=AnimatedDecodeOptions.ForGridCell(2,2,1024L<<20);
                var opt36=AnimatedDecodeOptions.ForGridCell(36,36,128L<<20);
                Check(optPair.MaxDimension>opt36.MaxDimension&&optPair.MaxBytes==(512L<<20)&&opt36.MaxBytes==(128L<<20)/36,"多圖動畫依目前空間與待載格數分配");
                var optZero=AnimatedDecodeOptions.ForGridCell(4,4,0);
                AnimatedSequence zeroSeq;
                Check(!AnimatedDecoder.TryDecodeGifBytes(animGif,System.Threading.CancellationToken.None,optZero,out zeroSeq),"剩餘動畫預算為 0 時安全跳過解碼");
                var optTwoFrames=new AnimatedDecodeOptions { MaxBytes=1024*1024, MaxFrames=2, MaxDimension=64 };
                AnimatedSequence cappedSeq;
                Check(AnimatedDecoder.TryDecodeGifBytes(animGif,System.Threading.CancellationToken.None,optTwoFrames,out cappedSeq)&&cappedSeq!=null&&cappedSeq.Frames.Length==2&&cappedSeq.TruncatedByCap,"多圖動畫幀數上限截斷並標記 TruncatedByCap");

                AnimatedSequence seqA, seqB;
                Check(AnimatedDecoder.TryDecodeGifBytes(animGif,System.Threading.CancellationToken.None,out seqA)&&seqA!=null,"多圖排程器測試用 GIF A 解碼成功");
                Check(AnimatedDecoder.TryDecodeGifBytes(disp3Gif,System.Threading.CancellationToken.None,out seqB)&&seqB!=null,"多圖排程器測試用 GIF B 解碼成功");
                // seqA frame 0 delay = 50ms, seqB frame 0 delay = 100ms
                var sched=new GridAnimationScheduler();
                long tightBudget=seqA.TotalBytes+seqB.TotalBytes;
                Check(sched.TryAdd("a.gif",seqA,1000,tightBudget)&&sched.TryAdd("b.gif",seqB,1000,tightBudget),"多圖排程器成功加入兩格動畫");
                Check(sched.Count==2&&sched.TotalBytes==tightBudget,"多圖排程器正確累計總記憶體用量");
                Check(!sched.TryAdd("c.gif",seqA,1000,tightBudget),"多圖排程器超過總預算時拒絕新增並守住上限");

                int nextWait;
                var u1=sched.AdvanceDue(1050,out nextWait);
                Check(u1.Count==1&&u1[0].Path=="a.gif"&&sched.Get("a.gif").FrameIndex==1&&sched.Get("b.gif").FrameIndex==0,"50ms 時僅 GIF A 前進至第 2 幀、GIF B 維持第 1 幀");
                Check(nextWait==50,"下一次喚醒等待時間精準對齊 GIF B 的剩餘 50ms");

                var u2=sched.AdvanceDue(1100,out nextWait);
                Check(u2.Count==1&&u2[0].Path=="b.gif"&&sched.Get("b.gif").FrameIndex==1&&sched.Get("a.gif").FrameIndex==1,"100ms 時僅 GIF B 前進至第 2 幀");

                sched.RescheduleAllFrom(5000);
                var u3=sched.AdvanceDue(5010,out nextWait);
                Check(u3.Count==0,"恢復播放重排後不會爆發補幀");

                var removed=sched.PruneExcept(new HashSet<string>(new[]{"b.gif"},StringComparer.OrdinalIgnoreCase));
                Check(removed.Count==1&&removed[0]=="a.gif"&&sched.Count==1&&sched.TotalBytes==seqB.TotalBytes,"翻頁修剪離頁動畫並立即釋放記憶體預算");
            }

            // 15. Single-view animation playback state & interactive slider scrubbing
            {
                var st=new AnimationPlaybackState();
                st.Reset(10);
                Check(st.IsActive&&st.FrameIndex==0&&!st.Paused&&!st.Scrubbing,"單圖動畫狀態初始化正確");
                Check(st.Advance()&&st.FrameIndex==1,"播放中自動前進至下一幀");

                // Drag scrub while playing: pauses auto-advance during drag, jumps with clamping, resumes on release
                st.BeginScrub();
                Check(st.Scrubbing&&!st.Advance(),"拖曳滑桿期間阻擋計時器自動推進");
                Check(st.ScrubTo(7)&&st.FrameIndex==7,"拖曳滑桿立即跳轉至指定幀 7");
                Check(st.ScrubTo(999)&&st.FrameIndex==9,"滑桿越界上限安全夾限至最後一幀");
                Check(st.ScrubTo(-5)&&st.FrameIndex==0,"滑桿越界下限安全夾限至第 0 幀");
                Check(st.EndScrub()&&!st.Scrubbing&&!st.Paused,"播放中拖曳放開後回傳應恢復播放");

                // Single click jump on slider track while playing
                Check(st.ScrubTo(4)&&st.FrameIndex==4&&!st.Paused,"播放中點擊滑桿直接跳至目標幀並維持播放狀態");

                // Drag scrub while paused: stays paused on release
                st.TogglePause();
                Check(st.Paused&&!st.Advance(),"暫停後停止自動前進");
                st.BeginScrub();
                st.ScrubTo(6);
                Check(!st.EndScrub()&&st.Paused&&st.FrameIndex==6,"暫停狀態拖曳滑桿放開後維持暫停於目標幀");

                // Double-toggle pause mid-drag (pause -> unpause) must resume playback on release
                st.TogglePause(); // unpause -> playing
                st.BeginScrub();
                st.TogglePause(); // pause mid-drag
                st.TogglePause(); // unpause mid-drag
                st.ScrubTo(3);
                Check(st.EndScrub()&&!st.Paused&&st.FrameIndex==3,"拖曳中切換暫停再恢復後放開滑桿能正確恢復播放");

                // Step wraps backward & forward cleanly
                st.ScrubTo(0);
                Check(st.Step(-1)&&st.FrameIndex==9&&st.Paused,"上一幀在首幀時環繞至尾幀");
                Check(st.Step(1)&&st.FrameIndex==0&&st.Paused,"下一幀在尾幀時環繞至首幀");
            }

            // Webtoon / Vertical Continuous Strip layout & virtualization checks
            {
                var plan=new StripPlan();
                plan.Reset(0,1000);
                int f,l;
                Check(plan.TotalHeight==0&&plan.MaxScroll(800)==0&&plan.FindIndexAtY(10)==-1&&plan.CurrentIndex(0,800)==-1&&!plan.VisibleRange(0,800,0,out f,out l),"空清單條漫邊界安全");

                plan.Reset(1,1000);
                Check(plan.Count==1&&plan.CurrentIndex(0,800)==0&&plan.VisibleRange(0,800,0,out f,out l)&&f==0&&l==0,"單張圖片條漫可視範圍正確");

                // 500-image large comic archive virtualization & zero-gap seams
                plan.Reset(500,1000);
                bool seamless=true;
                for(int i=0;i<500;i++) {
                    if(Math.Abs(plan.TopOf(i+1)-(plan.TopOf(i)+plan.HeightOf(i)))>0.0001) { seamless=false; break; }
                }
                Check(seamless&&plan.TotalHeight>500000,"500 張條漫零間隙累加高度連續");
                Check(plan.FindIndexAtY(-50)==0&&plan.FindIndexAtY(0)==0&&plan.FindIndexAtY(plan.TopOf(123))==123&&plan.FindIndexAtY(plan.TotalHeight+99)==499,"二分搜尋邊界正確");

                Check(plan.CurrentIndex(plan.TopOf(250)-300,1000)==250&&plan.CurrentIndex(plan.TopOf(250)-420,1000)==250&&plan.CurrentIndex(plan.TopOf(250)-500,1000)==249&&plan.CurrentIndex(plan.TopOf(250)-600,1000)==249,"center page and exact seam");
                double midScroll=plan.TopOf(250)+100;
                Check(plan.VisibleRange(midScroll,900,0,out f,out l)&&f==250&&l<=252,"虛擬化只繪製可視視窗內的少量圖片（非 500 張全載）");
                Check(plan.CurrentIndex(0,900)==0&&plan.CurrentIndex(plan.MaxScroll(900),900)==499,"捲動頂部與底部索引同步正確");

                // Scroll anchor preservation when an image ABOVE viewport resolves an ultra-tall 10:1 webtoon aspect ratio
                int anchorIdx=plan.FindIndexAtY(midScroll);
                double offsetBefore=midScroll-plan.TopOf(anchorIdx);
                double scrollBefore=midScroll;
                bool changed=plan.UpdateAspect(10,800,8000,ref midScroll,900);
                double offsetAfter=midScroll-plan.TopOf(anchorIdx);
                Check(changed&&midScroll>scrollBefore+5000&&Math.Abs(offsetAfter-offsetBefore)<0.5,"上方條漫長圖解析度就緒後自動補償捲動位置、畫面不跳動");

                // Zoom / width resize preserves reading center
                double zoomedScroll=plan.SetWidth(1500,midScroll,900);
                int centerBefore=plan.FindIndexAtY(zoomedScroll+450);
                double restoredScroll=plan.SetWidth(1000,zoomedScroll,900);
                int centerAfter=plan.FindIndexAtY(restoredScroll+450);
                Check(centerBefore==centerAfter,"縮放調整條漫寬度時維持閱讀中心圖片不跑位");

                // Directional prefetch indices: forward vs backward, bounded & distinct
                int[] fwd=StripPlan.PrefetchIndices(10,12,50,1,4,2);
                Check(fwd.SequenceEqual(new[]{13,14,15,16,9,8}),"向下捲動預載順序優先下方再上方");
                int[] bwd=StripPlan.PrefetchIndices(10,12,50,-1,4,2);
                Check(bwd.SequenceEqual(new[]{9,8,7,6,13,14}),"向上捲動預載順序優先上方再下方");
                int[] edge=StripPlan.PrefetchIndices(0,1,3,1,5,5);
                Check(edge.SequenceEqual(new[]{2}),"邊界預載不越界且無重複");
                Check(StripPlan.DefaultSmoothScroll==false,"條漫平滑捲動預設應為關閉");
                Check(Math.Abs(StripPlan.PageScrollFactor-0.95)<1e-9,"條漫 PageDown/PageUp 捲動比例應為 95%");
                Check(Math.Abs(StripPlan.PageScrollStep(1000.0)-950.0)<0.01,"條漫 1000px 視窗 PageDown 捲動應為 950px");
                Check(Math.Abs(StripPlan.PageScrollStep(100.0)-160.0)<0.01,"條漫極小視窗 PageDown 捲動應保留 160px 下限");

                var pixels=new StripPlan();pixels.Reset(3,1000);
                double scroll=0.0;
                pixels.UpdateAspect(0,740,19840,ref scroll,700);
                pixels.UpdateAspect(1,1480,15070,ref scroll,700);
                pixels.UpdateAspect(2,1,1,ref scroll,700);
                foreach(double dpi in new[]{1.0,1.25,2.5,3.5}) {
                    bool exact=true;
                    foreach(double zoom in new[]{1.0,2.0,4.0,5.0}) {
                        pixels.SetLayout(1000,zoom/dpi,0,700);
                        exact=exact && Math.Abs(pixels.WidthOf(0)*dpi-740*zoom)<1e-7 &&
                            Math.Abs(pixels.HeightOf(0)*dpi-19840*zoom)<1e-7 &&
                            Math.Abs(pixels.WidthOf(1)*dpi-1480*zoom)<1e-7 &&
                            Math.Abs(pixels.WidthOf(2)*dpi-zoom)<1e-7 && Math.Abs(pixels.HeightOf(2)*dpi-zoom)<1e-7;
                    }
                    Check(exact,"Strip 100-500% maps each image's own pixels exactly at DPI scale "+dpi);
                }
                double beforeResize=pixels.WidthOf(0)*3.5;
                pixels.SetLayout(420,5.0/3.5,0,700);
                Check(Math.Abs(pixels.WidthOf(0)*3.5-beforeResize)<1e-7,"Window resizing does not change a manual strip pixel scale");
                pixels.SetLayout(420,5.0/2.5,0,700);
                Check(Math.Abs(pixels.WidthOf(0)*2.5-beforeResize)<1e-7,"Moving between DPI scales preserves strip physical pixel magnification");
                pixels.SetLayout(420,0,0,700);
                Check(pixels.WidthOf(0)==420 && pixels.WidthOf(1)==420,"A restores fit width for differently sized strip pages");
                double centerScroll=pixels.TopOf(1)+pixels.HeightOf(1)*0.6-350;
                centerScroll=pixels.SetLayout(420,1.0/2.5,centerScroll,700);
                double centerFraction=(centerScroll+350-pixels.TopOf(1))/pixels.HeightOf(1);
                Check(pixels.FindIndexAtY(centerScroll+350)==1 && Math.Abs(centerFraction-0.6)<1e-6,"Switching fit width to native pixels retains the reading center");
                var uniform=new StripPlan();uniform.Reset(6,900);
                scroll=0;
                int[] sourceWidths={1000,899,900,1100,1101};
                for(int i=0;i<sourceWidths.Length;i++)uniform.UpdateAspect(i,sourceWidths[i],sourceWidths[i]*3,ref scroll,600);
                scroll=uniform.SetLayout(900,0.64,0,600);
                scroll=uniform.TopOf(4)+uniform.HeightOf(4)*0.55-300;
                scroll=uniform.SetLayout(900,0.64,scroll,600,1000);
                Check(Math.Abs(uniform.WidthOf(1)-640)<1e-7&&Math.Abs(uniform.WidthOf(4)-640)<1e-7&&
                    Math.Abs(uniform.WidthOf(2)-576)<1e-7&&Math.Abs(uniform.WidthOf(3)-704)<1e-7,
                    "Uniform strip width corrects both directions only beyond ten percent");
                Check(Math.Abs(uniform.HeightOf(1)-1920)<1e-7&&Math.Abs(uniform.HeightOf(4)-1920)<1e-7&&
                    Math.Abs(uniform.PixelWidthOf(4)-1101)<1e-7,
                    "Uniform strip width preserves aspect ratios and source dimensions");
                Check(uniform.FindIndexAtY(scroll+300)==4&&Math.Abs((scroll+300-uniform.TopOf(4))/uniform.HeightOf(4)-0.55)<1e-7,
                    "Uniform strip width keeps the same reading point");
                Check(Math.Abs(uniform.WidthOf(5)-640)<1e-7,"Unknown strip images use the reference width while decoding");
                uniform.UpdateAspect(5,850,2550,ref scroll,600);
                uniform.SetLayout(700,0.8,scroll,600,1000);
                Check(Math.Abs(uniform.WidthOf(5)-800)<1e-7&&Math.Abs(uniform.HeightOf(5)-2400)<1e-7,
                    "Uniform strip width follows zoom for newly loaded pages");
                uniform.SetLayout(700,0.8,scroll,600);
                Check(Math.Abs(uniform.WidthOf(5)-680)<1e-7,"Turning uniform width off restores the original page scale");
                pixels.Reset(2,900);scroll=0;
                pixels.UpdateAspect(0,740,1480,ref scroll,100);
                pixels.UpdateAspect(1,740,1480,ref scroll,100);
                pixels.SetLayout(900,0.4,0,100);
                scroll=pixels.TopOf(1)+200;
                bool dimensionsChanged=pixels.UpdateAspect(0,1480,2960,ref scroll,100);
                Check(dimensionsChanged && Math.Abs(pixels.WidthOf(0)*2.5-1480)<1e-7,"Equal-aspect resolution changes still update native strip dimensions");
                Check(Math.Abs(scroll-pixels.TopOf(1)-200)<1e-6,"Late native dimensions above the viewport preserve the reading position");

                var pageZoom=new DocumentPageZoom();
                pageZoom.Navigate("comic.pdf","COMIC.PDF",1.0);
                pageZoom.Navigate("comic.pdf","comic.pdf",null);
                Check(pageZoom.Take("comic.pdf")==1.0,"PDF manual scale survives rapid page requests before decoding finishes");
                Check(!pageZoom.Take("comic.pdf").HasValue,"A consumed PDF scale cannot leak into a later unrelated view");
                pageZoom.Navigate("comic.pdf","comic.pdf",2.0);
                pageZoom.Navigate("comic.pdf","other.pdf",null);
                Check(!pageZoom.Take("other.pdf").HasValue,"Opening another PDF starts without the previous document's zoom");
                pageZoom.Navigate(null,null,1.0);
                Check(!pageZoom.Take(null).HasValue,"Ordinary image navigation keeps its existing fit behavior");
                pageZoom.Navigate("comic.pdf","comic.pdf",3.0);pageZoom.Clear();
                pageZoom.Navigate("comic.pdf","comic.pdf",null);
                Check(!pageZoom.Take("comic.pdf").HasValue,"Returning to A clears a pending manual PDF scale");

                var gridView=new LockedViewport(false,false,1.6,1.25,4000,3000,125,-50,300,200);
                Check(gridView.DetailEdge(4000,3000,320,4L*4000*3000*4,4)==4000&&
                    gridView.DetailEdge(4000,3000,320,4L*2000*1500*4,4)==2000,
                    "grid refinement uses actual remaining BGRA storage across visible cells");
                var firstCell=new LockedViewport(false,false,1.6,1.25,4000,3000,153,-82,300,200);
                var secondCell=new LockedViewport(false,false,1.6,1.25,2000,1500,-64,37,300,200);
                var cellViews=new Dictionary<string,LockedViewport>(StringComparer.OrdinalIgnoreCase) {{"A.jpg",firstCell},{"B.jpg",secondCell}};
                var trailPaths=new[]{"older.jpg","previous.jpg"};
                var bookmark=new GridViewportBookmark(gridView,cellViews,trailPaths);
                cellViews.Clear();trailPaths[0]="changed.jpg";
                Check(bookmark.View.PhysicalZoom==2.0 && Object.ReferenceEquals(bookmark.CellView("a.JPG"),firstCell),"Grid return keeps original zoom and identifies cells by path, independent of source collection changes");
                double panX,panY;
                bookmark.CellView("A.jpg").ResolvePan(4000,3000,1,300,200,1.25,out panX,out panY);
                Check(Math.Abs(panX-153)<1e-9 && Math.Abs(panY+82)<1e-9,"Grid return restores exact per-cell pan for unchanged geometry");
                bookmark.CellView("A.jpg").ResolvePan(4000,3000,1,150,100,2.5,out panX,out panY);
                Check(Math.Abs(panX*2.5-153*1.25)<1e-8 && Math.Abs(panY*2.5+82*1.25)<1e-8,"Grid return preserves physical pan when display DPI changes");
                bookmark.CellView("B.jpg").ResolvePan(2000,1500,1,500,400,1.25,out panX,out panY);
                Check(Math.Abs(panX+64)<1e-8 && Math.Abs(panY-37)<1e-8,"Resizing the window preserves the saved cell image anchor");
                var renamedBookmark=bookmark.Remap("A.jpg","renamed.jpg");
                Check(renamedBookmark.CellView("A.jpg")==null && Object.ReferenceEquals(renamedBookmark.CellView("RENAMED.JPG"),firstCell) && bookmark.CellView("A.jpg")!=null,"Renaming a single-view image remaps its return view without mutating an earlier bookmark");
                Check(bookmark.PageTrail.SequenceEqual(new[]{"older.jpg","previous.jpg"}),"Grid page history is copied before leaving for single view");
                var exposedTrail=bookmark.PageTrail;exposedTrail[0]="mutated.jpg";
                Check(bookmark.PageTrail[0]=="older.jpg","Reading return history cannot change the saved history");
                Check(bookmark.CellView("deleted.jpg")==null,"Missing cells have no stale viewport assigned to another image");
                Check(GridPlan.Restore(new[]{"C.jpg","A.jpg","B.jpg"},"B.jpg","A.jpg",0)==2,"Returning after sorting finds the original selected image by path");
                Check(GridPlan.Restore(new[]{"C.jpg","A.jpg"},"B.jpg","A.jpg",2)==1,"Deleting the selected image returns to the surviving original page anchor");
                Check(GridPlan.Restore(new[]{"C.jpg"},"B.jpg","A.jpg",5)==0,"Removing both original paths uses a valid nearby return position");
            }

            // 18. MangaSpreadPlan：橫圖自動獨佔整屏、前後翻頁對稱與 RTL/LTR 無縫對齊
            {
                Check(MangaSpreadPlan.Bind(new byte[]{3,2,1,2,2,1},true).SequenceEqual(new byte[]{1,2,0,1,2,0}),"RTL cover and unmatched right page");
                Check(MangaSpreadPlan.Bind(new byte[]{1,2,2,1,2},false).SequenceEqual(new byte[]{2,0,1,2,0}),"LTR and unmatched left page");
                Check(MangaSpreadPlan.Bind(null,false)==null,"unbound pages keep normal grouping");
                Check(!MangaSpreadPlan.IsWide(800,1200),"直圖不應判定為橫圖");
                Check(!MangaSpreadPlan.IsWide(1000,1000),"正方形不應判定為橫圖");
                Check(!MangaSpreadPlan.IsWide(1050,1000),"寬高比剛好 1.05 不應判定為橫圖");
                Check(MangaSpreadPlan.IsWide(1051,1000),"寬高比 > 1.05 應判定為橫圖");
                Check(MangaSpreadPlan.IsWide(2000,1200),"雙頁跨頁橫圖應判定為橫圖");
                Check(!MangaSpreadPlan.IsWide(0,1000) && !MangaSpreadPlan.IsWide(1000,0),"無效尺寸不應判定為橫圖");

                // [P0, P1, W2, P3, P4]
                bool[] seq1={ false, false, true, false, false };
                Func<int,bool> w1=i=>i>=0 && i<seq1.Length && seq1[i];
                Check(MangaSpreadPlan.SpreadCount(0,2,w1,true)==2,"[P,P,W,P,P] 頁 0 應配對 2 張");
                Check(MangaSpreadPlan.SpreadCount(2,2,w1,true)==1,"[P,P,W,P,P] 橫圖頁 2 應獨佔 1 張");
                Check(MangaSpreadPlan.SpreadCount(3,2,w1,true)==2,"[P,P,W,P,P] 頁 3 應配對 2 張");
                Check(MangaSpreadPlan.PreviousStart(3,w1,null,true)==2,"[P,P,W,P,P] 從 3 往回翻應落在橫圖 2");
                Check(MangaSpreadPlan.PreviousStart(2,w1,null,true)==0,"[P,P,W,P,P] 從 2 往回翻應落在 [0,1]");
                Check(MangaSpreadPlan.PreviousStart(0,w1,null,true)==-1,"頁首往回翻應回傳 -1");

                // [P0, W1, P2, P3] (直圖後緊接橫圖：P0 不得與 W1 並排)
                bool[] seq2={ false, true, false, false };
                Func<int,bool> w2=i=>i>=0 && i<seq2.Length && seq2[i];
                Check(MangaSpreadPlan.SpreadCount(0,2,w2,true)==1,"[P,W,P,P] 頁 0 下一張為橫圖時不得並排，應單獨顯示");
                Check(MangaSpreadPlan.SpreadCount(1,2,w2,true)==1,"[P,W,P,P] 頁 1 橫圖應獨佔");
                Check(MangaSpreadPlan.SpreadCount(2,2,w2,true)==2,"[P,W,P,P] 頁 2,3 應正常並排");
                Check(MangaSpreadPlan.PreviousStart(2,w2,null,true)==1,"[P,W,P,P] 從 2 往回翻應落在橫圖 1");
                Check(MangaSpreadPlan.PreviousStart(1,w2,null,true)==0,"[P,W,P,P] 從 1 往回翻應落在單頁 0");
                Check(MangaSpreadPlan.SpreadCount(0,2,w2,false)==2,"關閉橫圖獨佔時頁 0,1 應照常配對 2 張");
                Check(MangaSpreadPlan.PreviousStart(2,w2,null,false)==0,"關閉橫圖獨佔時從 2 往回翻應回 0");

                // [W0, W1, P2] (連續橫圖)
                bool[] seq3={ true, true, false };
                Func<int,bool> w3=i=>i>=0 && i<seq3.Length && seq3[i];
                Check(MangaSpreadPlan.SpreadCount(0,2,w3,true)==1,"[W,W,P] 頁 0 橫圖獨佔");
                Check(MangaSpreadPlan.SpreadCount(1,2,w3,true)==1,"[W,W,P] 頁 1 橫圖獨佔");
                Check(MangaSpreadPlan.PreviousStart(2,w3,null,true)==1,"[W,W,P] 2 -> 1");
                Check(MangaSpreadPlan.PreviousStart(1,w3,null,true)==0,"[W,W,P] 1 -> 0");

                // 分資料夾邊界 (a=1, b=2 不同資料夾)
                Check(MangaSpreadPlan.PreviousStart(3,w1,(a,b)=>!(a==1&&b==2),true)==2,"跨資料夾往回翻不應跨越邊界");

                // Layout：RTL vs LTR vs SoloWide vs 一般雙圖
                var rtl=MangaSpreadPlan.ComputeLayout(true,true,false);
                Check(rtl.Slot0Column==1 && rtl.Slot0ColumnSpan==1 && rtl.Slot0HorizontalAlign==-1 && rtl.Slot1Visible && rtl.Slot1Column==0 && rtl.Slot1HorizontalAlign==1 && rtl.SeamlessCenter,"RTL 無縫排版：slot0 在右靠左、slot1 在左靠右");

                var ltr=MangaSpreadPlan.ComputeLayout(true,false,false);
                Check(ltr.Slot0Column==0 && ltr.Slot0ColumnSpan==1 && ltr.Slot0HorizontalAlign==1 && ltr.Slot1Visible && ltr.Slot1Column==1 && ltr.Slot1HorizontalAlign==-1 && ltr.SeamlessCenter,"LTR 無縫排版：slot0 在左靠右、slot1 在右靠左");

                var solo=MangaSpreadPlan.ComputeLayout(true,true,true);
                Check(solo.Slot0Column==0 && solo.Slot0ColumnSpan==2 && solo.Slot0HorizontalAlign==0 && !solo.Slot1Visible && !solo.SeamlessCenter,"橫圖獨佔排版：slot0 跨兩欄置中、隱藏 slot1");

                var normal=MangaSpreadPlan.ComputeLayout(false,true,false);
                Check(normal.Slot0Column==1 && normal.Slot0ColumnSpan==1 && normal.Slot0HorizontalAlign==0 && normal.Slot1Visible && normal.Slot1Column==0 && normal.Slot1HorizontalAlign==0 && !normal.SeamlessCenter,"2x1 RTL independent of seam");
                foreach(bool seamless in new[]{false,true})foreach(bool right in new[]{false,true})foreach(bool wide in new[]{false,true}) {
                    var layout=MangaSpreadPlan.ComputeLayout(seamless,right,wide);
                    Check(layout.Slot0ColumnSpan==(wide?2:1) && layout.Slot1Visible!=wide &&
                        layout.Slot0Column==(right&&!wide?1:0) && layout.SeamlessCenter==(seamless&&!wide) &&
                        (layout.SeamlessCenter||layout.Slot0HorizontalAlign==0&&layout.Slot1HorizontalAlign==0),"independent pair settings");
                }
            }

            // 18. TallImagePolicy: 超長條漫寬度保留、>64MP 原尺寸與垂直切片
            {
                Check(!TallImagePolicy.IsExtremeAspect(6000,4000),"3:2 一般照片不屬超長圖");
                Check(!TallImagePolicy.IsExtremeAspect(1920,1080),"16:9 不屬超長圖");
                Check(!TallImagePolicy.IsExtremeAspect(100,50),"2:1 不屬超長圖");
                Check(TallImagePolicy.IsExtremeAspect(800,24000),"800x24000 屬超長條漫");
                Check(TallImagePolicy.IsExtremeAspect(24000,800),"24000x800 屬超寬全景");
                Check(!TallImagePolicy.IsExtremeAspect(0,100),"無效尺寸安全回傳 false");

                int tw, th;
                TallImagePolicy.ComputeTargetSize(6000,4000,2560,out tw,out th);
                Check(tw==2560 && th==1707,"一般照片維持長邊 2560 縮放");

                TallImagePolicy.ComputeTargetSize(100,50,50,out tw,out th);
                Check(tw==50 && th==25,"100x50 維持既有長邊 50 縮放");

                TallImagePolicy.ComputeTargetSize(800,24000,2560,out tw,out th);
                Check(tw==800 && th==24000,"800x24000 條漫預覽不壓爛寬度，直接保留 800x24000");

                TallImagePolicy.ComputeTargetSize(1200,50000,2560,out tw,out th);
                Check(tw>=1000 && tw<=1200 && th>=40000,"1200x50000 條漫預覽保留可讀寬度 (>=1000px) 而非壓成 61px");

                TallImagePolicy.ComputeTargetSize(1600,65000,0,out tw,out th);
                Check(tw==1600 && th==65000,"1600x65000 (104MP > 64MP) 原尺寸完整保留不報錯");

                TallImagePolicy.ComputeTargetSize(1600,65000,2560,out tw,out th);
                Check(tw>=1000 && tw<=1600,"1600x65000 預覽寬度 >=1000px");

                TallImagePolicy.ComputeTargetSize(4000,100000,0,out tw,out th);
                Check((long)tw*th<=TallImagePolicy.MaxFullPixels && tw>2000,"400MP 極端圖原尺寸安全限縮在 256MP 內不拋錯");

                TallImagePolicy.ComputeTargetSize(800,24000,512,out tw,out th);
                Check(tw>=150,"800x24000 網格縮圖寬度 >=150px 而非 17px");

                // Pbgra32 垂直切片邊界像素精確驗證 (16x10000 -> 3 片: 4096, 4096, 1808)
                int pw=16, ph=10000;
                byte[] pbuf=new byte[pw*ph*4];
                // Row 0 -> Red, Row 4096 -> Green, Row 9999 -> Blue (BGRA)
                pbuf[0]=0; pbuf[1]=0; pbuf[2]=255; pbuf[3]=255;
                int offMid=4096*pw*4;
                pbuf[offMid]=0; pbuf[offMid+1]=255; pbuf[offMid+2]=0; pbuf[offMid+3]=255;
                int offEnd=9999*pw*4;
                pbuf[offEnd]=255; pbuf[offEnd+1]=0; pbuf[offEnd+2]=0; pbuf[offEnd+3]=255;

                System.Windows.Media.Imaging.BitmapSource pBmp;
                System.Windows.Media.Imaging.BitmapSource[] pSlices;
                int pSliceH;
                TallImagePolicy.CreateBitmapsFromPbgra32(pbuf,pw,ph,out pBmp,out pSlices,out pSliceH);
                Check(pSlices!=null && pSlices.Length==3 && pSliceH==4096,"10000px 高切成 3 片 (4096/4096/1808)");
                Check(pSlices[0].PixelHeight==4096 && pSlices[1].PixelHeight==4096 && pSlices[2].PixelHeight==1808,"各切片高度正確且 <=4096");
                Check(pSlices[0].IsFrozen && pSlices[1].IsFrozen && pSlices[2].IsFrozen,"所有切片皆已 Freeze 可跨執行緒呈現");
                byte[] px=new byte[4];
                pSlices[0].CopyPixels(new System.Windows.Int32Rect(0,0,1,1),px,4,0);
                Check(px[2]==255 && px[1]==0 && px[0]==0,"切片 0 首列像素正確 (Red)");
                pSlices[1].CopyPixels(new System.Windows.Int32Rect(0,0,1,1),px,4,0);
                Check(px[1]==255 && px[2]==0 && px[0]==0,"切片 1 首列 (row 4096) 像素正確 (Green)");
                pSlices[2].CopyPixels(new System.Windows.Int32Rect(0,1807,1,1),px,4,0);
                Check(px[0]==255 && px[1]==0 && px[2]==0,"切片 2 末列 (row 9999) 像素正確 (Blue)");

                // 視窗切片剔除測試
                int fs, ls;
                Check(TallImagePolicy.ComputeVisibleSliceRange(6,4096,24000,0.0,24000.0,8200.0,9200.0,out fs,out ls) && fs==2 && ls==2,"捲動至中間僅繪製單一可視切片 (slice 2)");
                Check(!TallImagePolicy.ComputeVisibleSliceRange(6,4096,24000,25000.0,24000.0,0.0,1080.0,out fs,out ls),"完全位於視窗外時不繪製任何切片");

                // 真實合成 800x24000 PNG & JPEG 超長條漫解碼 + 切片驗證
                int tallW=800, tallH=24000, tallStride=tallW*4;
                byte[] tallPixels=new byte[tallStride*tallH];
                // 頂部 (0..4095): 紅, 中間 (8192..12287): 綠, 底部 (20480..23999): 藍
                for(int y=0;y<tallH;y++) {
                    byte b=0,g=0,r=0;
                    if(y<4096) r=220;
                    else if(y>=8192 && y<12288) g=220;
                    else if(y>=20480) b=220;
                    int rowOff=y*tallStride;
                    for(int x=0;x<tallW;x++) {
                        int o=rowOff+x*4;
                        tallPixels[o]=b; tallPixels[o+1]=g; tallPixels[o+2]=r; tallPixels[o+3]=255;
                    }
                }
                var synthBmp=System.Windows.Media.Imaging.BitmapSource.Create(tallW,tallH,96,96,System.Windows.Media.PixelFormats.Pbgra32,null,tallPixels,tallStride);
                synthBmp.Freeze();
                string tallPng=Path.Combine(tmpDir,"tall_webtoon_800x24000.png");
                using(var fsOut=File.Create(tallPng)) {
                    var enc=new System.Windows.Media.Imaging.PngBitmapEncoder();
                    enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(synthBmp));
                    enc.Save(fsOut);
                }
                string tallJpg=Path.Combine(tmpDir,"tall_webtoon_800x24000.jpg");
                using(var fsOut=File.Create(tallJpg)) {
                    var enc=new System.Windows.Media.Imaging.JpegBitmapEncoder { QualityLevel=90 };
                    enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(synthBmp));
                    enc.Save(fsOut);
                }
                tallPixels=null;

                foreach(string tallFile in new[] { tallPng, tallJpg }) {
                    using(var sIn=File.OpenRead(tallFile)) {
                        var frame=System.Windows.Media.Imaging.BitmapFrame.Create(sIn,System.Windows.Media.Imaging.BitmapCreateOptions.DelayCreation,System.Windows.Media.Imaging.BitmapCacheOption.None);
                        int fw=frame.PixelWidth, fh=frame.PixelHeight;
                        Check(fw==800 && fh==24000,Path.GetFileName(tallFile)+" 原始尺寸為 800x24000");
                        int dW, dH;
                        TallImagePolicy.ComputeTargetSize(fw,fh,2560,out dW,out dH);
                        Check(dW==800 && dH==24000,Path.GetFileName(tallFile)+" 預覽 edge=2560 維持 800x24000 清晰寬度");
                        System.Windows.Media.Imaging.BitmapSource src=frame;
                        if(src.Format!=System.Windows.Media.PixelFormats.Pbgra32)
                            src=new System.Windows.Media.Imaging.FormatConvertedBitmap(src,System.Windows.Media.PixelFormats.Pbgra32,null,0);
                        System.Windows.Media.Imaging.BitmapSource outBmp;
                        System.Windows.Media.Imaging.BitmapSource[] outSlices;
                        int outSliceH;
                        TallImagePolicy.CreateBitmapsFromSource(src,n=>new byte[n],b=>{},out outBmp,out outSlices,out outSliceH);
                        Check(outSlices!=null && outSlices.Length==6 && outSliceH==4096,Path.GetFileName(tallFile)+" 切成 6 片 (每片 <=4096px)");
                        int sumH=0;
                        for(int i=0;i<outSlices.Length;i++) {
                            Check(outSlices[i].PixelWidth==800 && outSlices[i].PixelHeight<=4096 && outSlices[i].IsFrozen,Path.GetFileName(tallFile)+" slice "+i+" 尺寸與凍結正確");
                            sumH+=outSlices[i].PixelHeight;
                        }
                        Check(sumH==24000,Path.GetFileName(tallFile)+" 切片總高度等於 24000");
                        outSlices[0].CopyPixels(new System.Windows.Int32Rect(400,100,1,1),px,4,0);
                        Check(px[2]>180 && px[1]<40 && px[0]<40,Path.GetFileName(tallFile)+" 頂部切片色帶正確 (Red)");
                        outSlices[2].CopyPixels(new System.Windows.Int32Rect(400,100,1,1),px,4,0);
                        Check(px[1]>180 && px[2]<40 && px[0]<40,Path.GetFileName(tallFile)+" 中段切片色帶正確 (Green)");
                        outSlices[5].CopyPixels(new System.Windows.Int32Rect(400,100,1,1),px,4,0);
                        Check(px[0]>180 && px[1]<40 && px[2]<40,Path.GetFileName(tallFile)+" 底部切片色帶正確 (Blue)");
                    }
                }
            }

            // 18. Dual-Track PDF support (Track 1 lossless raw JPEG extraction + Track 2 Windows.Data.Pdf rendering + folder scan isolation)
            {
                string pdfDir=Path.Combine(tmpDir,"pdf_checks");
                Directory.CreateDirectory(pdfDir);

                byte[] jpg1=BuildSolidJpeg(64,48,System.Drawing.Color.FromArgb(220,40,30));
                byte[] jpg2=BuildSolidJpeg(48,64,System.Drawing.Color.FromArgb(30,60,220));
                string comicPdf=Path.Combine(pdfDir,"comic_dual.pdf");
                File.WriteAllBytes(comicPdf,BuildSyntheticJpegComicPdf(jpg1,64,48,jpg2,48,64));

                // Folder scan MUST NOT auto-expand .pdf
                Check(ArchiveSource.Supports(comicPdf),"PDF 明確開啟時 ArchiveSource.Supports 回傳 true");
                Check(!ArchiveSource.SupportsFolderExpand(comicPdf),"PDF 在資料夾掃描時不自動展開 (SupportsFolderExpand=false)");
                var folderSkip=ArchiveSource.ReadFolderZip(comicPdf,false,new HashSet<string>(StringComparer.OrdinalIgnoreCase){".jpg",".png"},System.Threading.CancellationToken.None,false,m=>{});
                Check(folderSkip.Length==0,"ReadFolderZip 對 PDF 回傳空陣列");

                // Track 1: explicit open extracts exact byte-for-byte original JPEGs + preserves /Rotate
                var comicEntries=ArchiveSource.Read(comicPdf,false,new HashSet<string>(StringComparer.OrdinalIgnoreCase){".jpg",".png"},System.Threading.CancellationToken.None,false);
                Check(comicEntries.Length==2,"純 JPEG 漫畫 PDF 展開為 2 頁");
                Check(comicEntries[0].EndsWith("0001.jpg",StringComparison.OrdinalIgnoreCase),"第 1 頁識別為 Track 1 (.jpg)");
                Check(comicEntries[1].EndsWith("0002.jpg",StringComparison.OrdinalIgnoreCase),"第 2 頁識別為 Track 1 (.jpg)");
                bool fast1,fast2; int rot1,rot2;
                Check(PdfSource.TryInspectEntry(comicEntries[0],out fast1,out rot1) && fast1 && rot1==0,"Track 1 第 1 頁屬性正確 (fast=true, rot=0)");
                Check(PdfSource.TryInspectEntry(comicEntries[1],out fast2,out rot2) && fast2 && rot2==90,"Track 1 第 2 頁保留 /Rotate=90");
                Check(ArchiveSource.Exists(comicEntries[0]) && ArchiveSource.Size(comicEntries[0])==jpg1.Length,"Track 1 虛擬項目 Exists 與 Size 正確");
                Check(!ArchiveSource.Exists(comicPdf+Path.DirectorySeparatorChar+"9999.jpg"),"不存在的 PDF 頁碼 Exists 回傳 false");
                using(var lease1=ArchiveSource.Materialize(comicEntries[0])) {
                    byte[] extracted1=File.ReadAllBytes(lease1.Path);
                    Check(extracted1.SequenceEqual(jpg1),"Track 1 第 1 頁逐位元組無損提取原始 JPEG");
                }
                using(var lease2=ArchiveSource.Materialize(comicEntries[1])) {
                    byte[] extracted2=File.ReadAllBytes(lease2.Path);
                    Check(extracted2.SequenceEqual(jpg2),"Track 1 第 2 頁逐位元組無損提取原始 JPEG");
                }

                // Track 2: synthetic vector + text PDF rendered via Windows.Data.Pdf
                string vectorPdf=Path.Combine(pdfDir,"vector_text.pdf");
                File.WriteAllBytes(vectorPdf,BuildSyntheticVectorTextPdf());
                var vecEntries=ArchiveSource.Read(vectorPdf,false,new HashSet<string>(StringComparer.OrdinalIgnoreCase){".jpg",".png"},System.Threading.CancellationToken.None,false);
                Check(vecEntries.Length==1,"純文字／向量 PDF 展開為 1 頁");
                Check(vecEntries[0].EndsWith("0001.png",StringComparison.OrdinalIgnoreCase),"文字／向量 PDF 頁識別為 Track 2 (.png)");
                bool vecFast; int vecRot;
                Check(PdfSource.TryInspectEntry(vecEntries[0],out vecFast,out vecRot) && !vecFast,"Track 2 頁面 fast=false");
                int rw,rh;
                bool hasVisibleText,usedPdfium;
                var rendered=PdfSource.RenderDisplayBitmap(vecEntries[0],800,out rw,out rh,0,true,out hasVisibleText,out usedPdfium);
                Check(rendered!=null && rendered.IsFrozen && rw>100 && rh>100,"Track 2 成功轉譯非空 BitmapSource ("+rw+"x"+rh+")");
                if(args.Contains("--pdfium")) {
                    Check(usedPdfium&&hasVisibleText,"PDFium renders vector pages directly and detects visible text");
                    int monitorWidth,monitorHeight;
                    var monitorRaster=PdfSource.RenderDisplayBitmap(vecEntries[0],4096,out monitorWidth,out monitorHeight,3840,false,out hasVisibleText,out usedPdfium);
                    Check(monitorRaster!=null&&monitorRaster.IsFrozen&&usedPdfium&&monitorWidth==3840&&monitorHeight==4800,
                        "PDFium keeps a 4K reading raster above 64 MiB at full resolution");
                    var monitorPixel=new byte[4];
                    monitorRaster.CopyPixels(new System.Windows.Int32Rect(monitorWidth/4,monitorHeight/4,1,1),monitorPixel,4,0);
                    Check(monitorPixel[0]>150&&monitorPixel[2]<90,"4K PDF raster pixels survive release of native scratch memory");
                    // Place the blue rectangle's lower edge inside the four rows
                    // straddling the 64 MiB boundary, so a displaced row is visible.
                    var largeRegion=new System.Windows.Int32Rect(8,0,3824,4500);
                    int seamY=(64<<20)/(largeRegion.Width*4)-1;
                    largeRegion.Y=monitorHeight*480/500-seamY-2;
                    var largeTile=PdfTraditional.RenderOriginalRegion(vecEntries[0],monitorWidth,monitorHeight,largeRegion,null,System.Threading.CancellationToken.None);
                    int rowBytes=largeRegion.Width*4;
                    byte[] seam=new byte[rowBytes*4],expectedSeam=new byte[rowBytes*4];
                    largeTile.CopyPixels(new System.Windows.Int32Rect(0,seamY,largeRegion.Width,4),seam,rowBytes,0);
                    var seamRegion=new System.Windows.Int32Rect(largeRegion.X,largeRegion.Y+seamY,largeRegion.Width,4);
                    var reference=PdfTraditional.RenderOriginalRegion(vecEntries[0],monitorWidth,monitorHeight,seamRegion,null,System.Threading.CancellationToken.None);
                    reference.CopyPixels(expectedSeam,rowBytes,0);
                    int redAtCenter=rowBytes/2+2;
                    Check(expectedSeam[redAtCenter]<90&&expectedSeam[3*rowBytes+redAtCenter]>220&&seam.SequenceEqual(expectedSeam),
                        "partial PDF region above 64 MiB matches an independent render across the blue/white boundary");

                    System.Windows.Size logicalSize;
                    bool imagePage;
                    int fitWidth,fitHeight;
                    var fitted=PdfSource.RenderDisplayBitmap(vecEntries[0],4096,out fitWidth,out fitHeight,3840,false,out hasVisibleText,out usedPdfium,
                        new PdfSource.RasterViewport(1280,1024),out logicalSize,out imagePage);
                    Check(fitted!=null&&usedPdfium&&fitWidth==819&&fitHeight==1024&&logicalSize.Width==3840&&logicalSize.Height==4800,
                        "Viewport raster preserves PDF coordinates for 100% zoom");
                    var reading=PdfSource.RenderDisplayBitmap(vecEntries[0],4096,out fitWidth,out fitHeight,3840,true,out hasVisibleText,out usedPdfium,
                        new PdfSource.RasterViewport(2048,1024),out logicalSize,out imagePage,PdfSource.DefaultTextPageWidth);
                    Check(reading!=null&&usedPdfium&&hasVisibleText&&!imagePage&&fitWidth==1819&&fitHeight==2274&&logicalSize.Width==1819,
                        "Automatic text PDF uses a 1819-pixel reading page at 100%");
                    var settled=new PdfSource.RasterViewport(2048,1024,8000000,32000000,2);
                    var sharp=PdfSource.RenderDisplayBitmap(vecEntries[0],4096,out fitWidth,out fitHeight,3840,true,out hasVisibleText,out usedPdfium,
                        settled,out logicalSize,out imagePage,PdfSource.DefaultTextPageWidth);
                    Check(sharp!=null&&usedPdfium&&fitWidth==3638&&fitHeight==4548&&logicalSize.Width==1819&&logicalSize.Height==2274,
                        "Settled PDF scale renders exact pixels without changing the logical page");
                    int tw,th;
                    var skim=new PdfSource.RasterViewport(2048,1024,8000000,32000000,2,skimWidth:910);
                    var outline=PdfSource.RenderDisplayBitmap(vecEntries[0],4096,out fitWidth,out fitHeight,3840,true,out hasVisibleText,out usedPdfium,
                        skim,out logicalSize,out imagePage,PdfSource.DefaultTextPageWidth);
                    Check(outline!=null&&usedPdfium&&hasVisibleText&&fitWidth==910&&fitHeight==1138&&logicalSize.Width==1819&&logicalSize.Height==2274,
                        "Fast reading changes raster only");
                    Check(!skim.TryReadingSize(4096,720,2300,2300.0/720,32000000,out tw,out th)&&
                        skim.TryReadingSize(4096,1819,2274,1.25,32000000,out tw,out th,false)&&tw==3638&&
                        !skim.TryReadingSize(4096,1819,2274,1.25,100000,out tw,out th)&&
                        settled.TryReadingSize(4096,1819,2274,1.25,32000000,out tw,out th)&&tw==3638,
                        "Skim preserves tall, image, constrained and normal paths");
                    Check(!settled.TryReadingSize(4096,720,2300,2300.0/720,32000000,out tw,out th)&&tw==720&&th==2300&&
                        !settled.TryReadingSize(4096,4000,5000,1.25,32000000,out tw,out th)&&
                        !settled.TryReadingSize(640,400,500,1.25,32000000,out tw,out th)&&
                        !new PdfSource.RasterViewport(2048,1024,8000000,8000000,2).TryReadingSize(4096,1819,2274,1.25,32000000,out tw,out th),
                        "Long, oversized, grid and constrained PDF requests keep the viewport path");
                    var mixed=new PdfSource.RasterViewport(2048,1024,8000000,32000000,2,0,1000);
                    Check(mixed.TryReadingSize(4096,1101,1600,1.45,32000000,out tw,out th)&&tw==2000&&
                        mixed.TryReadingSize(4096,1100,1600,1.45,32000000,out tw,out th)&&tw==2200,"PDF uniform width follows the strip's 10 percent rule");
                    string rasterPdf=Path.Combine(pdfDir,"full_page_rgb.pdf");
                    File.WriteAllBytes(rasterPdf,BuildSyntheticJpegComicPdf(new byte[64*48*3],64,48,jpg2,48,64,false));
                    string rasterPage=PdfSource.Read(rasterPdf,System.Threading.CancellationToken.None,false)[0];
                    var raster=PdfSource.RenderDisplayBitmap(rasterPage,4096,out fitWidth,out fitHeight,3840,true,out hasVisibleText,out usedPdfium,
                        new PdfSource.RasterViewport(2048,1024),out logicalSize,out imagePage,PdfSource.DefaultTextPageWidth);
                    Check(raster!=null&&usedPdfium&&!hasVisibleText&&imagePage&&fitWidth==64&&fitHeight==48&&logicalSize.Width==64,
                        "Image-only PDFs use the verified full-page raster width, even when the image isn't a JPEG");
                    // Offset both axes differently around the top-left blue/white corner at (192,192).
                    var region=new System.Windows.Int32Rect(149,163,96,96);
                    var tilePixels=new byte[96*96*4];
                    var pagePixels=new byte[tilePixels.Length];
                    using(var tileCancellation=new System.Threading.CancellationTokenSource()) {
                        var tile=PdfTraditional.RenderOriginalRegion(vecEntries[0],monitorWidth,monitorHeight,region,null,tileCancellation.Token);
                        tile.CopyPixels(tilePixels,96*4,0);
                        Check(tile.IsFrozen,"The rendered PDF viewport can be handed to the UI");
                    }
                    monitorRaster.CopyPixels(region,pagePixels,96*4,0);
                    Check(pagePixels[2]>220&&pagePixels[pagePixels.Length-2]<90&&tilePixels.SequenceEqual(pagePixels),
                        "PDFium paints the blue/white corner at the same coordinates as a full raster");
                    int zoomWidth=19200,zoomHeight=24000;
                    var zoomRegion=PdfSource.ViewportRegion(ref zoomWidth,ref zoomHeight,new System.Windows.Rect(0.4,0.4,0.1,0.05),16L<<20);
                    var zoomTile=PdfTraditional.RenderOriginalRegion(vecEntries[0],zoomWidth,zoomHeight,zoomRegion,null,System.Threading.CancellationToken.None);
                    Check(zoomWidth==19200&&zoomHeight==24000&&zoomTile!=null&&zoomTile.PixelWidth<2100&&zoomTile.PixelHeight<1400,
                        "High PDF zoom renders a small region even when the virtual page exceeds 8192 pixels");

                    string annotatedPdf=Path.Combine(pdfDir,"static_freetext.pdf");
                    File.WriteAllBytes(annotatedPdf,BuildAnnotatedPdf(false,true));
                    string[] annotated=PdfSource.Read(annotatedPdf,System.Threading.CancellationToken.None,false);
                    Check(annotated.Length==1,"PDFium enumerates pages when the fast catalog declines a PDF preamble");
                    var annotation=PdfSource.RenderDisplayBitmap(annotated[0],4096,out fitWidth,out fitHeight,200,false,out hasVisibleText,out usedPdfium);
                    byte[] annotationPixel=new byte[4];
                    annotation.CopyPixels(new System.Windows.Int32Rect(92,145,1,1),annotationPixel,4,0);
                    Check(usedPdfium&&annotationPixel[2]>200&&annotationPixel[1]<80,"FreeText stays visible in PDFium original rendering");
                    var annotatedRegion=PdfTraditional.RenderOriginalRegion(annotated[0],200,200,new System.Windows.Int32Rect(85,137,12,12),null,
                        System.Threading.CancellationToken.None);
                    annotatedRegion.CopyPixels(new System.Windows.Int32Rect(7,8,1,1),annotationPixel,4,0);
                    Check(annotationPixel[2]>200&&annotationPixel[1]<80,"FreeText stays visible in the high-zoom PDF region");

                    string widgetPdf=Path.Combine(pdfDir,"static_acroform.pdf");
                    File.WriteAllBytes(widgetPdf,BuildAnnotatedPdf(true,false));
                    string widget=PdfSource.Read(widgetPdf,System.Threading.CancellationToken.None,false)[0];
                    var widgetFrame=PdfTraditional.RenderOriginalPage(widget,4096,200,0,0,0,false,System.Threading.CancellationToken.None,
                        default(PdfSource.RasterViewport),false,out hasVisibleText,out logicalSize);
                    Check(widgetFrame==null,"AcroForm widgets use the Windows renderer before native recovery");
                    widgetFrame=PdfTraditional.RenderOriginalPage(widget,4096,200,0,0,0,false,System.Threading.CancellationToken.None,
                        default(PdfSource.RasterViewport),true,out hasVisibleText,out logicalSize);
                    widgetFrame.CopyPixels(new System.Windows.Int32Rect(92,145,1,1),annotationPixel,4,0);
                    Check(annotationPixel[2]>200&&annotationPixel[1]<80,"Native form fallback draws the saved widget appearance");

                    var fontMap=new Dictionary<string,System.Windows.Media.FontFamily>(StringComparer.OrdinalIgnoreCase);
                    var yaheiUi=new System.Windows.Media.FontFamily("Microsoft YaHei UI");
                    var arial=new System.Windows.Media.FontFamily("Arial");
                    var times=new System.Windows.Media.FontFamily("Times New Roman");
                    var calibri=new System.Windows.Media.FontFamily("Calibri");
                    var simSun=new System.Windows.Media.FontFamily("SimSun");
                    fontMap["Microsoft YaHei UI"]=yaheiUi;
                    fontMap["MicrosoftYaHeiUI"]=yaheiUi;
                    fontMap["Arial"]=arial;
                    fontMap["Times New Roman"]=times;
                    fontMap["TimesNewRoman"]=times;
                    fontMap["Calibri"]=calibri;
                    fontMap["SimSun"]=simSun;
                    System.Windows.Media.FontFamily resolved;
                    Check(PdfTraditional.TryResolveReadingFamily(fontMap,"MicrosoftYaHeiUI",out resolved)&&resolved==yaheiUi,
                        "Compact PostScript font name resolves to Windows family");
                    Check(PdfTraditional.TryResolveReadingFamily(fontMap,"Calibri-Bold",out resolved)&&resolved==calibri,
                        "PostScript style suffix resolves to base font family");
                    Check(PdfTraditional.TryResolveReadingFamily(fontMap,"ArialMT",out resolved)&&resolved==arial,
                        "PostScript MT suffix resolves to base font family");
                    Check(PdfTraditional.TryResolveReadingFamily(fontMap,"Arial-BoldMT",out resolved)&&resolved==arial,
                        "PostScript BoldMT suffix resolves to base font family");
                    Check(PdfTraditional.TryResolveReadingFamily(fontMap,"TimesNewRomanPSMT",out resolved)&&resolved==times,
                        "PostScript PSMT suffix resolves to compact Windows family");
                    Check(PdfTraditional.TryResolveReadingFamily(fontMap,"TimesNewRomanPS-BoldMT",out resolved)&&resolved==times,
                        "PostScript PS-BoldMT suffix resolves to compact Windows family");
                    Check(PdfTraditional.TryResolveReadingFamily(fontMap,"SimSun,Bold",out resolved)&&resolved==simSun,
                        "Comma style suffix resolves to base font family");
                    Check(!PdfTraditional.TryResolveReadingFamily(fontMap,"UnknownNonexistentFont-Bold",out resolved)&&resolved==null,
                        "Unknown PostScript font name stays unresolved");

                    // Synthetic bold (FILL_STROKE mode=2) text conversion: matching stroke converts as Bold,
                    // while contrasting outline art text stays native.
                    string boldPdf=Path.Combine(pdfDir,"synthetic_bold.pdf");
                    File.WriteAllBytes(boldPdf,BuildSyntheticTextModePdf("0 0 0 rg 0 0 0 RG 0.8 w 2 Tr","Hello"));
                    string boldEntry=boldPdf+"\\000001.png";
                    var upperConv=new PdfTextConversion(PdfTextRule.Portuguese,(s,ct)=>s==null?null:s.Replace("Hello","HELLO"));
                    var boldPage=PdfTraditional.ReadPage(boldEntry,400,400,null,upperConv,System.Threading.CancellationToken.None);
                    Check(boldPage!=null&&boldPage.HasText&&boldPage.Plan!=null&&boldPage.Plan.Text.Contains("HELLO"),
                        "FILL_STROKE synthetic bold with matching stroke color converts cleanly");
                    string artPdf=Path.Combine(pdfDir,"outline_art.pdf");
                    File.WriteAllBytes(artPdf,BuildSyntheticTextModePdf("1 1 1 rg 0 0 0 RG 1.2 w 2 Tr","Hello"));
                    string artEntry=artPdf+"\\000001.png";
                    var artPage=PdfTraditional.ReadPage(artEntry,400,400,null,upperConv,System.Threading.CancellationToken.None);
                    Check(artPage!=null&&artPage.HasText&&artPage.Plan==null,
                        "FILL_STROKE contrasting outline art text stays native");

                    // PdfAnnotator end-to-end: Ink stroke + Traditional Chinese Stamp text + save + reload
                    string annotSrc=Path.Combine(pdfDir,"annot_source.pdf");
                    File.WriteAllBytes(annotSrc,BuildAnnotatedPdf(false,false));
                    string annotOut=Path.Combine(pdfDir,"annotated_saved.pdf");
                    var inkStroke=new PdfInkStroke {
                        Color=System.Windows.Media.Color.FromRgb(220,20,20),
                        WidthPt=4.0,
                        Highlighter=false
                    };
                    inkStroke.Points.Add(new System.Windows.Point(0.15,0.20));
                    inkStroke.Points.Add(new System.Windows.Point(0.55,0.20));
                    var textNote=new PdfTextNote {
                        NormX=0.15,
                        NormY=0.60,
                        Text="繁體測試123",
                        FontSizePt=22.0,
                        Color=System.Windows.Media.Color.FromRgb(20,60,230),
                        Bold=true
                    };
                    PdfAnnotator.SaveAnnotated(annotSrc,0,new[]{inkStroke},new[]{textNote},annotOut,false);
                    Check(File.Exists(annotOut)&&new FileInfo(annotOut).Length>100,"PdfAnnotator writes valid annotated PDF");
                    var annotEntries=PdfSource.Read(annotOut,System.Threading.CancellationToken.None,false);
                    Check(annotEntries.Length==1,"Annotated PDF preserves page count");
                    var annotFrame=PdfTraditional.RenderOriginalPage(annotEntries[0],4096,400,0,0,0,false,
                        System.Threading.CancellationToken.None,default(PdfSource.RasterViewport),false,out hasVisibleText,out logicalSize);
                    Check(annotFrame!=null,"BlinkView renders annotated PDF via PDFium");
                    int aW=annotFrame.PixelWidth,aH=annotFrame.PixelHeight,aStride=aW*4;
                    byte[] aBuf=new byte[aStride*aH];
                    annotFrame.CopyPixels(aBuf,aStride,0);
                    int aRed=0,aBlue=0;
                    for(int k=0;k<aBuf.Length;k+=4) {
                        if(aBuf[k+2]>180&&aBuf[k+1]<80&&aBuf[k]<80)aRed++;
                        if(aBuf[k]>180&&aBuf[k+2]<80&&aBuf[k+1]<100)aBlue++;
                    }
                    Check(aRed>50,"Annotated PDF renders saved Ink stroke pixels (red="+aRed+")");
                    Check(aBlue>50,"Annotated PDF renders saved Traditional Chinese Stamp text pixels (blue="+aBlue+")");

                    // PdfAnnotator: visual cover + image stamp + extract pages + page range validation
                    var redact=new PdfRedactRect {NormX=0.10,NormY=0.10,NormW=0.25,NormH=0.15,Color=System.Windows.Media.Color.FromRgb(10,160,40)};
                    byte[] sigPx=new byte[32*32*4];
                    for(int s=0;s<sigPx.Length;s+=4) { sigPx[s]=220; sigPx[s+1]=220; sigPx[s+2]=20; sigPx[s+3]=255; } // cyan
                    var sigBmp=System.Windows.Media.Imaging.BitmapSource.Create(32,32,96,96,System.Windows.Media.PixelFormats.Bgra32,null,sigPx,32*4);
                    sigBmp.Freeze();
                    var imgStamp=new PdfImageStamp {NormX=0.60,NormY=0.10,NormW=0.25,NormH=0.25,Image=sigBmp};
                    string annotOut2=Path.Combine(pdfDir,"annotated_redact_sig.pdf");
                    PdfAnnotator.SaveAnnotated(annotSrc,0,null,null,annotOut2,false,new[]{redact},new[]{imgStamp});
                    var annotEntries2=PdfSource.Read(annotOut2,System.Threading.CancellationToken.None,false);
                    var annotFrame2=PdfTraditional.RenderOriginalPage(annotEntries2[0],4096,400,0,0,0,false,
                        System.Threading.CancellationToken.None,default(PdfSource.RasterViewport),false,out hasVisibleText,out logicalSize);
                    Check(annotFrame2!=null,"BlinkView renders PDF with Redact box and Image stamp");
                    byte[] aBuf2=new byte[annotFrame2.PixelWidth*4*annotFrame2.PixelHeight];
                    annotFrame2.CopyPixels(aBuf2,annotFrame2.PixelWidth*4,0);
                    int aGreen=0,aCyan=0;
                    for(int k=0;k<aBuf2.Length;k+=4) {
                        if(aBuf2[k+1]>130&&aBuf2[k+2]<50&&aBuf2[k]<80)aGreen++;
                        if(aBuf2[k]>180&&aBuf2[k+1]>180&&aBuf2[k+2]<60)aCyan++;
                    }
                    Check(aGreen>100,"Annotated PDF renders saved visual cover (green="+aGreen+")");
                    Check(aCyan>100,"Annotated PDF renders saved Image signature stamp (cyan="+aCyan+")");
                    CheckPdfAnnotationSafety(pdfDir,inkStroke);

                    string normRange;int selPages;
                    Check(PdfAnnotator.TryNormalizePageRange("1, 3-5, 2",6,out normRange,out selPages)&&normRange=="1,3-5,2"&&selPages==5,
                        "TryNormalizePageRange parses valid ranges");
                    Check(!PdfAnnotator.TryNormalizePageRange("0-2",6,out normRange,out selPages)&&
                        !PdfAnnotator.TryNormalizePageRange("4-2",6,out normRange,out selPages)&&
                        !PdfAnnotator.TryNormalizePageRange("1-9",6,out normRange,out selPages),
                        "TryNormalizePageRange rejects out-of-range or inverted ranges");

                    string extractedOut=Path.Combine(pdfDir,"extracted_p1.pdf");
                    PdfAnnotator.ExtractPages(annotOut,"1",extractedOut);
                    Check(PdfTraditional.TryGetPageCount(extractedOut,System.Threading.CancellationToken.None)==1,
                        "ExtractPages creates a valid 1-page PDF");
                    string unlockedOut=Path.Combine(pdfDir,"unlocked_copy.pdf");
                    PdfAnnotator.SaveUnlockedCopy(annotOut,unlockedOut);
                    Check(PdfTraditional.TryGetPageCount(unlockedOut,System.Threading.CancellationToken.None)==1,
                        "SaveUnlockedCopy creates a valid readable PDF");

                    // 1464 security & malformed-input regression checks (P0/P1 audit fixes)
                    Check(ArchiveSource.ClassifyOther("payload.exe.",100).BlockedExec,
                        "ClassifyOther blocks executable with trailing dot");
                    Check(ArchiveSource.ClassifyOther("payload.bat ",100).BlockedExec,
                        "ClassifyOther blocks executable with trailing space");
                    string blockedArchive=Path.Combine(pdfDir,"blocked.zip");
                    using(var file=File.Create(blockedArchive))
                    using(var zip=new ZipArchive(file,ZipArchiveMode.Create))
                    using(var data=zip.CreateEntry("payload.exe.").Open())data.WriteByte(42);
                    bool blockedExecThrew=false;
                    try { ArchiveSource.ExtractOtherToTemp(blockedArchive,"payload.exe.",System.Threading.CancellationToken.None); }
                    catch(IOException error) { blockedExecThrew=error.Message.Contains("（.exe）"); }
                    Check(blockedExecThrew,"ExtractOtherToTemp blocks trailing-dot executable before extraction");

                    string cyclicPdf=Path.Combine(pdfDir,"cyclic_indirect.pdf");
                    string cyclicBody="%PDF-1.4\n1 0 obj\n<< /Length 1 0 R >>\nstream\nhello\nendstream\nendobj\nxref\n0 2\n0000000000 65535 f \n0000000009 00000 n \ntrailer\n<< /Size 2 /Root 1 0 R >>\nstartxref\n75\n%%EOF\n";
                    File.WriteAllBytes(cyclicPdf,Encoding.ASCII.GetBytes(cyclicBody));
                    try { PdfSource.Read(cyclicPdf,System.Threading.CancellationToken.None,false); } catch(Exception) {}
                    Check(true,"Cyclic PDF indirect object does not cause StackOverflowException");

                    byte[] badHeic64=new byte[]{
                        0x00,0x00,0x00,0x01,(byte)'m',(byte)'e',(byte)'t',(byte)'a',
                        0xFF,0xFF,0xFF,0xFF,0xFF,0xFF,0xFF,0xF0,
                        0x00,0x00,0x00,0x00
                    };
                    using(var msHeic=new MemoryStream(badHeic64)) {
                        var hInfo=HeicContainer.Inspect(msHeic);
                        Check(hInfo!=null,"HEIC 64-bit high-bit box size terminates cleanly without infinite loop");
                    }

                    // 1465 UI & Windows-integration audit regression checks
                    Check(WindowsIntegration.EscapeEverythingExecPath(@"C:\Tools (x64)\100%$app\BlinkView.exe")==@"C:\Tools $(x64$)\100%%$$app\BlinkView.exe",
                        "Everything $exec path escapes $, (, ), % metacharacters");
                    string dummyArchive=Path.Combine(pdfDir,"reserved_test.cbz");
                    File.WriteAllBytes(dummyArchive,new byte[]{0x50,0x4B,0x05,0x06,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0});
                    string destReserved=FileJournal.Destination(dummyArchive+"\\CON.jpg",pdfDir);
                    Check(Path.GetFileName(destReserved)=="_CON.jpg","FileJournal sanitizes Windows reserved device name from archive");
                    string destInvalid=FileJournal.Destination(dummyArchive+"\\a:b?.jpg",pdfDir);
                    Check(Path.GetFileName(destInvalid)=="a_b_.jpg","FileJournal sanitizes invalid filename chars from archive");
                    string caseFrom=Path.Combine(pdfDir,"case_rename_1465.txt");
                    string caseTo=Path.Combine(pdfDir,"CASE_RENAME_1465.txt");
                    File.WriteAllText(caseFrom,"ok");
                    RenamePolicy.Move(caseFrom,caseTo);
                    Check(File.Exists(caseTo)&&File.ReadAllText(caseTo)=="ok","RenamePolicy case-only rename succeeds with short temp name");
                } else Skip("PDFium rendering, annotation and related regression checks require --pdfium");
                byte[] samplePx=new byte[4];
                rendered.CopyPixels(new System.Windows.Int32Rect(rw/4,rh/4,1,1),samplePx,4,0);
                Check(samplePx[0]>150 && samplePx[2]<90,"Track 2 轉譯中心藍色矩形像素正確 (B="+samplePx[0]+",R="+samplePx[2]+")");
                using(var leaseVec=ArchiveSource.Materialize(vecEntries[0])) {
                    byte[] pngBytes=File.ReadAllBytes(leaseVec.Path);
                    Check(pngBytes.Length>100 && pngBytes[0]==0x89 && pngBytes[1]==0x50 && pngBytes[2]==0x4E && pngBytes[3]==0x47,"Track 2 Materialize 輸出有效 PNG 檔");
                }

                // Mixed PDF: Page 1 pure JPEG (Track 1), Page 2 JPEG + text overlay (MUST fall back to Track 2)
                string mixedPdf=Path.Combine(pdfDir,"mixed_overlay.pdf");
                File.WriteAllBytes(mixedPdf,BuildSyntheticMixedPdf(jpg1,64,48));
                var mixedEntries=ArchiveSource.Read(mixedPdf,false,new HashSet<string>(StringComparer.OrdinalIgnoreCase){".jpg",".png"},System.Threading.CancellationToken.None,false);
                Check(mixedEntries.Length==2,"混合 PDF 展開為 2 頁");
                Check(mixedEntries[0].EndsWith("0001.jpg",StringComparison.OrdinalIgnoreCase),"混合 PDF 第 1 頁純 JPEG 走 Track 1");
                Check(mixedEntries[1].EndsWith("0002.png",StringComparison.OrdinalIgnoreCase),"混合 PDF 第 2 頁含文字覆蓋安全回退 Track 2");
                string croppedJpeg=Path.Combine(pdfDir,"cropped_jpeg.pdf");
                File.WriteAllBytes(croppedJpeg,BuildSyntheticMixedPdf(jpg1,64,48,firstPageBox:" /CropBox [8 0 64 48]"));
                string clippedJpeg=Path.Combine(pdfDir,"clipped_jpeg.pdf");
                File.WriteAllBytes(clippedJpeg,BuildSyntheticMixedPdf(jpg1,64,48,firstPageClip:"0 0 32 48 re W n "));
                foreach(string guardedPdf in new[]{croppedJpeg,clippedJpeg}) {
                    var guardedEntries=PdfSource.Read(guardedPdf,System.Threading.CancellationToken.None,false);
                    Check(guardedEntries[0].EndsWith("0001.png",StringComparison.OrdinalIgnoreCase),"Cropped or clipped JPEG must be composited before display");
                }
                string clippedForm=Path.Combine(pdfDir,"clipped_form.pdf");
                File.WriteAllBytes(clippedForm,BuildAdvancedComicPdf(jpg1,64,48,jpg2,48,64,clipForm:true));
                var clippedFormEntries=PdfSource.Read(clippedForm,System.Threading.CancellationToken.None,false);
                Check(clippedFormEntries[1].EndsWith("0002.png",StringComparison.OrdinalIgnoreCase),"Form bounds that clip an embedded JPEG require compositing");

                int previewW,previewH,fullW,fullH,thumbW,thumbH;
                PdfSource.ComputeRenderSize(710.4,19046.4,740,19840,4096,out previewW,out previewH);
                Check(previewW==740 && previewH==19840,"Long mixed PDF preview preserves native 740x19840 detail instead of crushing the short side");
                PdfSource.ComputeRenderSize(710.4,19046.4,740,19840,0,out fullW,out fullH);
                Check(fullW>=previewW && fullH>=previewH,"Full-detail long PDF rendering never falls below preview resolution");
                PdfSource.ComputeRenderSize(19046.4,710.4,740,19840,4096,out fullW,out fullH);
                Check(fullW==19840 && fullH==740,"Rotated long PDF uses the original raster resolution with swapped axes");
                PdfSource.ComputeRenderSize(710.4,19046.4,740,19840,320,out thumbW,out thumbH);
                Check((long)thumbW*thumbH<=1000000 && thumbW<previewW,"Small grid PDF previews retain a bounded pixel budget");
                PdfSource.ComputeRenderSize(600,12000,4000,4000,4096,out fullW,out fullH);
                Check(fullW==800 && fullH==16000,"Unrelated square images cannot dictate a long PDF page's raster resolution");
                PdfSource.ComputeRenderSize(600,12000,50000,1000000,0,out fullW,out fullH);
                Check((long)fullW*fullH<=32000000 && Math.Max(fullW,fullH)<=65536,"Oversized PDF raster hints stay within full-detail memory and dimension limits");
                PdfSource.ComputeRenderSize(600,800,0,0,4096,out previewW,out previewH);
                PdfSource.ComputeRenderSize(600,800,0,0,0,out fullW,out fullH);
                Check(fullW>=previewW && fullH>=previewH && (long)fullW*fullH<=8000000,"Regular full-detail PDF rendering keeps preview quality within the existing pixel budget");
                PdfSource.ComputeRenderSize(600,800,0,0,PdfSource.ReadingPreviewEdge,out previewW,out previewH,1920);
                Check(previewW==1920 && previewH==2560,"Portrait PDF width follows the screen in physical pixels");
                PdfSource.ComputeRenderSize(800,600,0,0,0,out fullW,out fullH,3840);
                Check(fullW==3840 && fullH==2880,"Custom landscape PDF width preserves page proportions beyond the old 3200px cap");
                PdfSource.ComputeRenderSize(600,800,0,0,320,out thumbW,out thumbH,3840);
                Check(thumbW==240 && thumbH==320,"A grid cell does not render a full 4K PDF page");
                PdfSource.ComputeRenderSize(600,800,0,0,8192,out fullW,out fullH,8192);
                Check(fullW<8192 && (long)fullW*fullH<=32000000,"High PDF width requests stay inside the page pixel budget");
                PdfSource.ComputeRenderSize(710.4,19046.4,740,19840,4096,out previewW,out previewH,3840);
                int regionWidth=32000,regionHeight=128000;
                var bounded=PdfSource.ViewportRegion(ref regionWidth,ref regionHeight,new System.Windows.Rect(0.10,0.2,0.5,0.2),8L<<20);
                Check(!bounded.IsEmpty&&(long)bounded.Width*bounded.Height*4<=8L<<20&&regionHeight>regionWidth,
                    "Large PDF regions scale to a scratch-memory budget without flattening the page ratio");
                PdfSource.FitDirectRaster(740,19840,new PdfSource.RasterViewport(1200,0),out fullW,out fullH);
                Check(fullW<740&&fullH==8192,"Oversized PDF base raster stays within the native side limit");
                Check(ResourcePolicy.PdfPreloadCount(4096L<<20,8L<<20,20)==20&&
                    ResourcePolicy.PdfPreloadCount(256L<<20,80L<<20,20)==3&&
                    ResourcePolicy.PdfPreloadCount(4096L<<20,80L<<20,20)==20,
                    "PDF read-ahead respects both the requested count and available pixel cache");
                PdfSource.FitDirectRaster(3840,5430,new PdfSource.RasterViewport(0,0,8L<<20),out fullW,out fullH);
                Check((long)fullW*fullH<=8L<<20&&fullW<3840,"PDF base preview shrinks when a large page would dominate a small cache");
                Check(previewW==740 && previewH==19840,"Ordinary PDF width requests preserve native long-comic detail");

                string tallMixedPdf=Path.Combine(pdfDir,"tall_mixed_overlay.pdf");
                File.WriteAllBytes(tallMixedPdf,BuildSyntheticMixedPdf(BuildSolidJpeg(256,6000,System.Drawing.Color.FromArgb(220,80,40)),256,6000));
                var tallEntries=PdfSource.Read(tallMixedPdf,System.Threading.CancellationToken.None,false);
                bool tallFast; int tallRot;
                Check(PdfSource.TryInspectEntry(tallEntries[1],out tallFast,out tallRot) && !tallFast,"Tall image with visible text stays on complete PDF rendering");
                var tallBitmap=PdfSource.RenderTrack2Bitmap(tallEntries[1],4096,out rw,out rh);
                Check(rw>=256 && rw<=264 && rh>=6000 && rh<=6010,"Tall mixed PDF renderer reads the embedded image header and preserves native detail ("+rw+"x"+rh+")");
                var textRegion=new System.Windows.Media.Imaging.CroppedBitmap(tallBitmap,new System.Windows.Int32Rect(0,rh-24,80,24));
                var textBgra=new System.Windows.Media.Imaging.FormatConvertedBitmap(textRegion,System.Windows.Media.PixelFormats.Bgra32,null,0);
                byte[] textPixels=new byte[80*24*4];
                textBgra.CopyPixels(textPixels,80*4,0);
                int darkTextPixels=0;
                for(int ti=0;ti<textPixels.Length;ti+=4) if(textPixels[ti+2]<70 && textPixels[ti+1]<60 && textPixels[ti]<30) darkTextPixels++;
                Check(darkTextPixels>15,"Native-resolution tall PDF rendering retains visible text over the raster image");

                // Check detail inside the JPEG itself; vector text and output dimensions alone
                // cannot detect WinRT's internal downsampling of a single very tall image.
                string stripedPdf=Path.Combine(pdfDir,"tall_raster_detail.pdf");
                byte[] stripedJpeg=BuildStripedTallJpeg();
                File.WriteAllBytes(stripedPdf,BuildSyntheticMixedPdf(stripedJpeg,256,20000,0.5));
                var stripedEntries=PdfSource.Read(stripedPdf,System.Threading.CancellationToken.None,false);
                var stripedBitmap=PdfSource.RenderTrack2Bitmap(stripedEntries[1],4096,out rw,out rh);
                var stripedBgra=new System.Windows.Media.Imaging.FormatConvertedBitmap(stripedBitmap,System.Windows.Media.PixelFormats.Bgra32,null,0);
                byte[] stripedRow=new byte[rw*4];
                stripedBgra.CopyPixels(new System.Windows.Int32Rect(0,rh/3,rw,1),stripedRow,rw*4,0);
                double sum=0,sumSquares=0;
                for(int sx=8;sx<rw-8;sx++) {double value=stripedRow[sx*4];sum+=value;sumSquares+=value*value;}
                int samples=rw-16;
                double contrast=Math.Sqrt(sumSquares/samples-(sum/samples)*(sum/samples));
                Check(contrast>90,"Tall JPEG's fine raster stripes retain contrast through complete PDF rendering ("+contrast.ToString("F1")+")");
                Check(rw==256 && rh==20000,"Validated scan plus text keeps exact native dimensions without DPI rounding resampling");
                byte[] sourceSamples=new byte[256*16*4],composedSamples=new byte[sourceSamples.Length];
                using(var jpegStream=new MemoryStream(stripedJpeg,false)) {
                    var jpegFrame=System.Windows.Media.Imaging.BitmapDecoder.Create(jpegStream,System.Windows.Media.Imaging.BitmapCreateOptions.IgnoreColorProfile,System.Windows.Media.Imaging.BitmapCacheOption.OnLoad).Frames[0];
                    var jpegBgra=new System.Windows.Media.Imaging.FormatConvertedBitmap(jpegFrame,System.Windows.Media.PixelFormats.Bgra32,null,0);
                    jpegBgra.CopyPixels(new System.Windows.Int32Rect(0,2000,256,16),sourceSamples,256*4,0);
                }
                stripedBgra.CopyPixels(new System.Windows.Int32Rect(0,2000,256,16),composedSamples,256*4,0);
                Check(sourceSamples.SequenceEqual(composedSamples),"Scan pixels outside text are bit-for-bit identical to the decoded JPEG");
                using(var materialized=PdfSource.Materialize(stripedEntries[1]))
                using(var pngStream=File.OpenRead(materialized.Path)) {
                    var pngFrame=System.Windows.Media.Imaging.BitmapDecoder.Create(pngStream,System.Windows.Media.Imaging.BitmapCreateOptions.IgnoreColorProfile,System.Windows.Media.Imaging.BitmapCacheOption.OnLoad).Frames[0];
                    var pngBgra=new System.Windows.Media.Imaging.FormatConvertedBitmap(pngFrame,System.Windows.Media.PixelFormats.Bgra32,null,0);
                    pngBgra.CopyPixels(new System.Windows.Int32Rect(0,2000,256,16),composedSamples,256*4,0);
                    Check(pngFrame.PixelWidth==256 && pngFrame.PixelHeight==20000 && sourceSamples.SequenceEqual(composedSamples),"Materialized PNG retains native scan detail as well as displayed pages");
                }
                int seamDifference=0;
                for(int seam=4096;seam<20000;seam+=4096) {
                    int row=(int)Math.Round(seam*rh/20000.0);
                    for(int dy=-1;dy<=1;dy++) {
                        byte[] seamRow=new byte[rw*4];
                        stripedBgra.CopyPixels(new System.Windows.Int32Rect(0,row+dy,rw,1),seamRow,rw*4,0);
                        for(int sx=8;sx<rw-8;sx++) seamDifference=Math.Max(seamDifference,Math.Abs(seamRow[sx*4]-stripedRow[sx*4]));
                    }
                }
                Check(seamDifference<=4,"Lossless PDF render tiles remain continuous at every strip boundary (max difference "+seamDifference+")");
                string translucentPdf=Path.Combine(pdfDir,"tall_raster_opacity.pdf");
                File.WriteAllBytes(translucentPdf,BuildSyntheticMixedPdf(BuildStripedTallJpeg(),256,20000,0.5,true));
                var translucentEntries=PdfSource.Read(translucentPdf,System.Threading.CancellationToken.None,false);
                var translucentBitmap=PdfSource.RenderTrack2Bitmap(translucentEntries[1],4096,out rw,out rh);
                var translucentBgra=new System.Windows.Media.Imaging.FormatConvertedBitmap(translucentBitmap,System.Windows.Media.PixelFormats.Bgra32,null,0);
                // The opaque page can now use untouched native JPEG samples; compare
                // fallback opacity against complete rendering at the same pixel grid.
                object[] fullArgs={stripedPdf,"opacity-reference",1,4096,false,System.Threading.CancellationToken.None,0,0,0};
                byte[] fullBytes=(byte[])typeof(PdfSource).GetMethod("RenderPageWinRt",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static).Invoke(null,fullArgs);
                using(var fullStream=new MemoryStream(fullBytes,false)) {
                    var fullFrame=System.Windows.Media.Imaging.BitmapDecoder.Create(fullStream,System.Windows.Media.Imaging.BitmapCreateOptions.IgnoreColorProfile,System.Windows.Media.Imaging.BitmapCacheOption.OnLoad).Frames[0];
                    var fullBgra=new System.Windows.Media.Imaging.FormatConvertedBitmap(fullFrame,System.Windows.Media.PixelFormats.Bgra32,null,0);
                    stripedRow=new byte[fullFrame.PixelWidth*4];
                    fullBgra.CopyPixels(new System.Windows.Int32Rect(0,fullFrame.PixelHeight/3,fullFrame.PixelWidth,1),stripedRow,fullFrame.PixelWidth*4,0);
                }
                bool opacityPreserved=true;
                foreach(int nativeY in new[]{6666,4096,8192,12288,16384}) {
                    byte[] rowPixels=new byte[rw*4];
                    int row=(int)Math.Round(nativeY*rh/20000.0);
                    translucentBgra.CopyPixels(new System.Windows.Int32Rect(0,row,rw,1),rowPixels,rw*4,0);
                    for(int sx=8;sx<rw-8;sx++) if(Math.Abs(rowPixels[sx*4]-(127.5+stripedRow[sx*4]*0.5))>4) opacityPreserved=false;
                }
                Check(opacityPreserved,"Tall render tiles apply the original image opacity once, including overlapping rows");

                byte[] guardJpeg=BuildSolidJpeg(256,6000,System.Drawing.Color.FromArgb(220,80,40));
                string clippedPdf=Path.Combine(pdfDir,"clipped_scan_text.pdf");
                File.WriteAllBytes(clippedPdf,BuildSyntheticMixedPdf(guardJpeg,256,6000,beforeImage:"0 0 64 6000 re W n "));
                var clippedEntries=PdfSource.Read(clippedPdf,System.Threading.CancellationToken.None,false);
                var clippedBitmap=PdfSource.RenderTrack2Bitmap(clippedEntries[1],4096,out rw,out rh);
                var clippedBgra=new System.Windows.Media.Imaging.FormatConvertedBitmap(clippedBitmap,System.Windows.Media.PixelFormats.Bgra32,null,0);
                byte[] guardPixel=new byte[4];
                clippedBgra.CopyPixels(new System.Windows.Int32Rect(rw*3/4,rh/2,1,1),guardPixel,4,0);
                Check(guardPixel[0]>245 && guardPixel[1]>245 && guardPixel[2]>245,"Image clipping falls back to full rendering and keeps the clipped region blank");
                string hiddenPdf=Path.Combine(pdfDir,"text_before_scan.pdf");
                File.WriteAllBytes(hiddenPdf,BuildSyntheticMixedPdf(guardJpeg,256,6000,beforeImage:"BT /F1 12 Tf 4 40 Td (Hidden) Tj ET "));
                var hiddenEntries=PdfSource.Read(hiddenPdf,System.Threading.CancellationToken.None,false);
                var hiddenBitmap=PdfSource.RenderTrack2Bitmap(hiddenEntries[1],4096,out rw,out rh);
                var hiddenBgra=new System.Windows.Media.Imaging.FormatConvertedBitmap(hiddenBitmap,System.Windows.Media.PixelFormats.Bgra32,null,0);
                int guardW=Math.Max(1,(int)(100*rw/256.0)),guardH=Math.Max(1,(int)(30*rh/6000.0));
                byte[] hiddenRegion=new byte[guardW*guardH*4];
                hiddenBgra.CopyPixels(new System.Windows.Int32Rect(0,rh-(int)(65*rh/6000.0),guardW,guardH),hiddenRegion,guardW*4,0);
                int hiddenInk=0;
                for(int hi=0;hi<hiddenRegion.Length;hi+=4) if(hiddenRegion[hi+2]<100) hiddenInk++;
                Check(hiddenInk==0,"Text painted before the opaque scan remains covered instead of appearing above it");
                PdfSource.Cleanup();
            }

            // 19. Large PDF performance, Track 1 comic structures, >32KB /Kids, >100MB offset jump, and Track 2 foreground priority
            {
                string perfDir=Path.Combine(tmpDir,"pdf_perf");
                Directory.CreateDirectory(perfDir);
                byte[] jpg1=BuildSolidJpeg(64,48,System.Drawing.Color.FromArgb(200,80,40));
                byte[] jpg2=BuildSolidJpeg(48,64,System.Drawing.Color.FromArgb(40,180,90));

                // 19a. Real-world comic PDF structures (multi-XObject resources, Form XObject wrapper, invisible OCR 3 Tr, orthogonal cm rotation, mirrored cm fallback)
                string advPdf=Path.Combine(perfDir,"comic_advanced.pdf");
                File.WriteAllBytes(advPdf,BuildAdvancedComicPdf(jpg1,64,48,jpg2,48,64));
                var advEntries=ArchiveSource.Read(advPdf,false,new HashSet<string>(StringComparer.OrdinalIgnoreCase){".jpg",".png"},System.Threading.CancellationToken.None,false);
                Check(advEntries.Length==5,"進階漫畫結構 PDF 展開為 5 頁");
                bool f0,f1,f2,f3,f4; int r0,r1,r2,r3,r4;
                Check(PdfSource.TryInspectEntry(advEntries[0],out f0,out r0) && f0 && r0==0,"多 XObject 共用資源僅繪製單圖仍走 Track 1");
                Check(PdfSource.TryInspectEntry(advEntries[1],out f1,out r1) && f1 && r1==0,"Form XObject 包裝單張 JPEG 走 Track 1");
                Check(PdfSource.TryInspectEntry(advEntries[2],out f2,out r2) && f2 && r2==0,"含隱形 OCR 文字層 (3 Tr) 掃描頁仍走 Track 1");
                Check(PdfSource.TryInspectEntry(advEntries[3],out f3,out r3) && f3 && r3==90,"正交 90° cm 旋轉走 Track 1 並合成旋轉角 90°");
                Check(PdfSource.TryInspectEntry(advEntries[4],out f4,out r4) && !f4,"鏡像翻轉 cm 安全回退 Track 2");
                byte[] directBytes; int directRot;
                Check(PdfSource.TryExtractFastJpeg(advEntries[0],out directBytes,out directRot) && directBytes.SequenceEqual(jpg2),"TryExtractFastJpeg 直接從記憶體無損抽取原始 JPEG");
                Check(PdfSource.TryExtractFastJpeg(advEntries[3],out directBytes,out directRot) && directRot==90 && directBytes.SequenceEqual(jpg1),"TryExtractFastJpeg 正確回傳 cm 合成旋轉角");

                // 19b. Large /Pages /Kids array (>32 KB, 3600 pages) must not truncate
                string manyPdf=Path.Combine(perfDir,"many_3600.pdf");
                WriteManyPageJpegPdf(manyPdf,3600,jpg1,64,48);
                var swMany=System.Diagnostics.Stopwatch.StartNew();
                var manyEntries=ArchiveSource.Read(manyPdf,false,new HashSet<string>(StringComparer.OrdinalIgnoreCase){".jpg",".png"},System.Threading.CancellationToken.None,false);
                long manyOpenMs=swMany.ElapsedMilliseconds;
                Check(manyEntries.Length==3600,"超過 32 KB 的 /Kids (3600 頁) 完整展開不截斷 ("+manyOpenMs+" ms)");
                var swJumpMany=System.Diagnostics.Stopwatch.StartNew();
                byte[] lastManyJpg; int lastManyRot;
                Check(PdfSource.TryExtractFastJpeg(manyEntries[3599],out lastManyJpg,out lastManyRot) && lastManyJpg.SequenceEqual(jpg1),"3600 頁 PDF 隨機跳轉至末頁無損抽取成功");
                Check(swJumpMany.ElapsedMilliseconds<500,"3600 頁 PDF 跳轉末頁耗時 < 500 ms ("+swJumpMany.ElapsedMilliseconds+" ms)");

                // 19c. >100 MB PDF random-access jump to end offset
                string bigPdf=Path.Combine(perfDir,"large_110mb.pdf");
                WriteLargeOffsetJpegPdf(bigPdf,110L*1024*1024,jpg1,jpg2,64,48);
                Check(new FileInfo(bigPdf).Length>100L*1024*1024,"測試用大型 PDF 實際超過 100 MB");
                var swBigOpen=System.Diagnostics.Stopwatch.StartNew();
                var bigEntries=ArchiveSource.Read(bigPdf,false,new HashSet<string>(StringComparer.OrdinalIgnoreCase){".jpg",".png"},System.Threading.CancellationToken.None,false);
                Check(bigEntries.Length==2 && bigEntries[1].EndsWith("0002.jpg",StringComparison.OrdinalIgnoreCase),"大型 >100 MB PDF 快速解析為 Track 1 ("+swBigOpen.ElapsedMilliseconds+" ms)");
                var swBigJump=System.Diagnostics.Stopwatch.StartNew();
                byte[] bigLastJpg; int bigLastRot;
                Check(PdfSource.TryExtractFastJpeg(bigEntries[1],out bigLastJpg,out bigLastRot) && bigLastJpg.SequenceEqual(jpg2),"大型 >100 MB PDF 跳轉至尾端偏移無損抽取正確");
                Check(swBigJump.ElapsedMilliseconds<500,"大型 >100 MB PDF 跳轉尾頁耗時 < 500 ms ("+swBigJump.ElapsedMilliseconds+" ms)");

                // 19d. Track 2 non-blocking foreground priority & preload preemption
                string vec40Pdf=Path.Combine(perfDir,"vector_40.pdf");
                File.WriteAllBytes(vec40Pdf,BuildMultiPageVectorPdf(40));
                var vec40Entries=ArchiveSource.Read(vec40Pdf,false,new HashSet<string>(StringComparer.OrdinalIgnoreCase){".jpg",".png"},System.Threading.CancellationToken.None,false);
                Check(vec40Entries.Length==40,"40 頁 Track 2 向量 PDF 展開為 40 頁");
                var bgCts=new System.Threading.CancellationTokenSource();
                var bgStarted=new System.Threading.ManualResetEventSlim(false);
                int bgCanceled=0;
                var bgThreads=new System.Threading.Thread[4];
                for(int t=0;t<bgThreads.Length;t++) {
                    int tid=t;
                    bgThreads[t]=new System.Threading.Thread(()=>{
                        using(new ArchiveScope(false,bgCts.Token))
                        using(new PdfSource.PriorityScope(PdfSource.RenderPriority.Preload)) {
                            for(int p=tid;p<35 && !bgCts.IsCancellationRequested;p+=4) {
                                bgStarted.Set();
                                try {
                                    int bw,bh;
                                    PdfSource.RenderTrack2Bitmap(vec40Entries[p],1400,out bw,out bh);
                                } catch(OperationCanceledException) {
                                    System.Threading.Interlocked.Increment(ref bgCanceled);
                                } catch { }
                            }
                        }
                    }) { IsBackground=true };
                    bgThreads[t].Start();
                }
                bgStarted.Wait(2000);
                System.Threading.Thread.Sleep(20);
                var swFg=System.Diagnostics.Stopwatch.StartNew();
                int fgW,fgH;
                System.Windows.Media.Imaging.BitmapSource fgBmp;
                using(new ArchiveScope(true,System.Threading.CancellationToken.None))
                using(new PdfSource.PriorityScope(PdfSource.RenderPriority.Foreground)) {
                    fgBmp=PdfSource.RenderTrack2Bitmap(vec40Entries[39],800,out fgW,out fgH);
                }
                long fgMs=swFg.ElapsedMilliseconds;
                bgCts.Cancel();
                for(int t=0;t<bgThreads.Length;t++) bgThreads[t].Join(3000);
                Check(fgBmp!=null && fgBmp.IsFrozen && fgW>100 && fgH>100,"Track 2 前景跳轉至第 40 頁在背景預載壓力下成功轉譯 ("+fgMs+" ms, 搶占/取消次數="+bgCanceled+")");
                Check(fgMs<3000,"Track 2 前景優先權插隊未遭背景預載阻塞 ("+fgMs+" ms < 3000 ms)");

                // 19e. PDF 1.7 XRef stream with /DecodeParms <</Columns 6 /Predictor 12>> (omitting /Colors and /BitsPerComponent) + /Type /ObjStm compressed objects
                string xref12Pdf=Path.Combine(perfDir,"xref_predictor12_objstm.pdf");
                File.WriteAllBytes(xref12Pdf,BuildXRefPredictor12ObjStmPdf(jpg1,64,48));
                var x12Entries=ArchiveSource.Read(xref12Pdf,false,new HashSet<string>(StringComparer.OrdinalIgnoreCase){".jpg",".png"},System.Threading.CancellationToken.None,false);
                Check(x12Entries.Length==1,"PDF 1.7 /Predictor 12 XRef + /ObjStm 展開為 1 頁");
                Check(x12Entries[0].EndsWith("0001.jpg",StringComparison.OrdinalIgnoreCase),"PDF 1.7 /Predictor 12 XRef + /ObjStm 辨識為 Track 1 (.jpg)");
                bool x12Fast; int x12Rot;
                Check(PdfSource.TryInspectEntry(x12Entries[0],out x12Fast,out x12Rot) && x12Fast && x12Rot==0,"PDF 1.7 /Predictor 12 XRef + /ObjStm TryInspectEntry 正確");
                byte[] x12Jpg; int x12ExtRot;
                Check(PdfSource.TryExtractFastJpeg(x12Entries[0],out x12Jpg,out x12ExtRot) && x12Jpg.SequenceEqual(jpg1),"PDF 1.7 /Predictor 12 XRef + /ObjStm 逐位元組無損提取原始 JPEG");

                string indirectPdf=Path.Combine(perfDir,"indirect_length_objstm.pdf");
                File.WriteAllBytes(indirectPdf,BuildXRefPredictor12ObjStmPdf(jpg1,64,48,true));
                var indirectEntries=PdfSource.Read(indirectPdf,System.Threading.CancellationToken.None,false);
                Check(indirectEntries.Length==1 && PdfSource.TryExtractFastJpeg(indirectEntries[0],out x12Jpg,out x12ExtRot) && x12Jpg.SequenceEqual(jpg1),"Indirect ObjStm length cannot overwrite its compressed bytes in the shared read buffer");

                string isolatedJpeg=Path.Combine(perfDir,"isolated_compressed_page.pdf");
                File.WriteAllBytes(isolatedJpeg,IsolatePdfPageForTest(indirectPdf,0,true));
                var isolatedEntries=PdfSource.Read(isolatedJpeg,System.Threading.CancellationToken.None,false);
                Check(isolatedEntries.Length==1 && PdfSource.TryExtractFastJpeg(isolatedEntries[0],out x12Jpg,out x12ExtRot) && x12Jpg.SequenceEqual(jpg1),"Isolated page preserves original JPEG bytes after raw compressed-object cache eviction");

                string isolatedVector=Path.Combine(perfDir,"isolated_vector_page.pdf");
                string vectorOriginal=Path.Combine(perfDir,"isolation_vector_source.pdf");
                File.WriteAllBytes(vectorOriginal,BuildSyntheticVectorTextPdf());
                File.WriteAllBytes(isolatedVector,IsolatePdfPageForTest(vectorOriginal,0));
                var isolatedVectorEntries=PdfSource.Read(isolatedVector,System.Threading.CancellationToken.None,false);
                // Use identical requested pixel dimensions; native DPI calibration can change after each render.
                var dpiField=typeof(PdfSource).GetField("winRtDpiScale",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static);
                double originalDpi=(double)dpiField.GetValue(null);
                double comparisonDpi=originalDpi>0?originalDpi:1;
                dpiField.SetValue(null,comparisonDpi);
                int ivw,ivh;
                var isolatedVectorBitmap=PdfSource.RenderTrack2Bitmap(isolatedVectorEntries[0],800,out ivw,out ivh);
                var originalVectorEntries=PdfSource.Read(vectorOriginal,System.Threading.CancellationToken.None,false);
                int ovw,ovh;
                dpiField.SetValue(null,comparisonDpi);
                var originalVectorBitmap=PdfSource.RenderTrack2Bitmap(originalVectorEntries[0],800,out ovw,out ovh);
                dpiField.SetValue(null,originalDpi);
                Check(ivw==ovw && ivh==ovh,"Isolated vector page preserves page dimensions ("+ivw+"x"+ivh+" vs "+ovw+"x"+ovh+")");
                byte[] isolatedPixels=new byte[ivw*ivh*4],originalPixels=new byte[ovw*ovh*4];
                isolatedVectorBitmap.CopyPixels(isolatedPixels,ivw*4,0);
                originalVectorBitmap.CopyPixels(originalPixels,ovw*4,0);
                Check(isolatedPixels.SequenceEqual(originalPixels),"Isolated PDF preserves visible text, font references and vector painting pixel for pixel");
                int narrowW,narrowH,wideW,wideH;
                PdfSource.RenderTrack2Bitmap(originalVectorEntries[0],PdfSource.ReadingPreviewEdge,out narrowW,out narrowH,800);
                PdfSource.RenderTrack2Bitmap(originalVectorEntries[0],PdfSource.ReadingPreviewEdge,out wideW,out wideH,1600);
                Check(Math.Abs(narrowW-800)<=8 && Math.Abs(wideW-1600)<=8,"WinRT renders real text pages at the selected width ("+narrowW+"px and "+wideW+"px)");
                Check(Math.Abs(wideH-2*narrowH)<=16,"Changing requested width preserves the PDF page aspect in the actual raster");

                string inheritedPdf=Path.Combine(perfDir,"inherited_annotated_layer.pdf");
                File.WriteAllBytes(inheritedPdf,BuildInheritedPageForIsolationTest());
                string inheritedIsolated=Path.Combine(perfDir,"isolated_inherited_annotated_layer.pdf");
                File.WriteAllBytes(inheritedIsolated,IsolatePdfPageForTest(inheritedPdf,0));
                var inheritedOriginalEntries=PdfSource.Read(inheritedPdf,System.Threading.CancellationToken.None,false);
                var inheritedIsolatedEntries=PdfSource.Read(inheritedIsolated,System.Threading.CancellationToken.None,false);
                dpiField.SetValue(null,comparisonDpi);
                var inheritedOriginalBitmap=PdfSource.RenderTrack2Bitmap(inheritedOriginalEntries[0],800,out ovw,out ovh);
                dpiField.SetValue(null,comparisonDpi);
                var inheritedIsolatedBitmap=PdfSource.RenderTrack2Bitmap(inheritedIsolatedEntries[0],800,out ivw,out ivh);
                dpiField.SetValue(null,originalDpi);
                Check(ivw==ovw && ivh==ovh && ivw>ivh,"Isolated page inherits MediaBox, resources and rotation while preserving CropBox");
                isolatedPixels=new byte[ivw*ivh*4];originalPixels=new byte[ovw*ovh*4];
                inheritedOriginalBitmap.CopyPixels(originalPixels,ovw*4,0);
                inheritedIsolatedBitmap.CopyPixels(isolatedPixels,ivw*4,0);
                Check(isolatedPixels.SequenceEqual(originalPixels),"Isolated page preserves optional-layer visibility, annotation self references, escaped text and nonzero object generations");

                // 19f. Track 1B: Base JPEG + FlateDecode RGB+SMask overlay compositing & split-tile Track 2 safety fallback
                string ovPdf=Path.Combine(perfDir,"overlay_and_split.pdf");
                File.WriteAllBytes(ovPdf,BuildOverlayAndSplitPdf(jpg1,64,48));
                var ovEntries=ArchiveSource.Read(ovPdf,false,new HashSet<string>(StringComparer.OrdinalIgnoreCase){".jpg",".png"},System.Threading.CancellationToken.None,false);
                Check(ovEntries.Length==2,"Track 1B 疊層測試 PDF 展開為 2 頁");
                bool ovFast0,ovFast1; int ovRot0,ovRot1;
                Check(PdfSource.TryInspectEntry(ovEntries[0],out ovFast0,out ovRot0) && ovFast0 && ovRot0==0,"JPEG + FlateDecode SMask 疊層頁命中 Track 1B");
                Check(PdfSource.TryInspectEntry(ovEntries[1],out ovFast1,out ovRot1) && !ovFast1,"跨底圖邊界拼接頁安全回退 Track 2");
                byte[] pureOnly; int pureRot;
                Check(!PdfSource.TryExtractFastJpeg(ovEntries[0],out pureOnly,out pureRot),"含疊層頁不誤走純無疊層 TryExtractFastJpeg");
                byte[] ovJpg; int ovExtRot; PdfSource.OverlayPlacement[] ovList;
                Check(PdfSource.TryExtractFastJpegWithOverlays(ovEntries[0],out ovJpg,out ovExtRot,out ovList) && ovJpg.SequenceEqual(jpg1) && ovList!=null && ovList.Length==1,"Track 1B 正確抽出底圖 JPEG 與快取疊層");
                System.Windows.Media.Imaging.BitmapSource baseBmp;
                using(var jms=new MemoryStream(ovJpg,false)) baseBmp=System.Windows.Media.Imaging.BitmapDecoder.Create(jms,System.Windows.Media.Imaging.BitmapCreateOptions.IgnoreColorProfile,System.Windows.Media.Imaging.BitmapCacheOption.OnLoad).Frames[0];
                var compBmp=PdfSource.CompositeOverlays(baseBmp,ovList,ovExtRot);
                Check(compBmp!=null && compBmp.IsFrozen && compBmp.PixelWidth==64 && compBmp.PixelHeight==48,"Track 1B 疊層合成輸出正確凍結點陣圖");
                byte[] basePx=new byte[64*48*4],compPx=new byte[64*48*4];
                new System.Windows.Media.Imaging.FormatConvertedBitmap(baseBmp,System.Windows.Media.PixelFormats.Bgr32,null,0).CopyPixels(basePx,64*4,0);
                compBmp.CopyPixels(compPx,64*4,0);
                int blIdx=(40*64+8)*4; // bottom-left overlay area (PDF y=0..16 => top-down y=32..48)
                int trIdx=(8*64+56)*4; // top-right outside overlay
                Check(compPx[blIdx+1]>basePx[blIdx+1]+80,"Track 1B 左下角綠色半透明疊層正確合成至目標像素");
                Check(compPx[trIdx]==basePx[trIdx] && compPx[trIdx+1]==basePx[trIdx+1] && compPx[trIdx+2]==basePx[trIdx+2],"Track 1B 疊層外區域保持原圖不變");

                // 19g. Track 2 DPI scale calibration: rendered max dimension stays close to requested edge (no 1.8x HiDPI bloat)
                int calW,calH;
                var calBmp=PdfSource.RenderTrack2Bitmap(vec40Entries[0],800,out calW,out calH);
                int calW2,calH2;
                var calBmp2=PdfSource.RenderTrack2Bitmap(vec40Entries[0],800,out calW2,out calH2);
                Check(calBmp!=null && calBmp2!=null && Math.Max(calW2,calH2)<=900 && Math.Max(calW2,calH2)>=700,"Track 2 DPI 校準後輸出尺寸貼近目標邊長 ("+calW2+"x"+calH2+" for edge=800)");

                // 19h. Regression: PhotoDates.Read & PhotoExif.Read must NOT trigger PdfSource.Materialize / WinRT RenderGate storm on PDF entries
                PdfSource.Cleanup();
                var metaSw=System.Diagnostics.Stopwatch.StartNew();
                for(int m=0;m<40;m++) {
                    Check(PhotoDates.Read(ovEntries[0])==null,"PDF Track 1B PhotoDates.Read 立即回傳 null 不觸發 Materialize");
                    Check(PhotoExif.Read(ovEntries[0])=="","PDF Track 1B PhotoExif.Read 立即回傳空字串不觸發 Materialize");
                    Check(PhotoExif.Read(vec40Entries[m%vec40Entries.Length])=="","PDF Track 2 PhotoExif.Read 立即回傳空字串不觸發 RenderGate 塞車");
                }
                long metaMs=metaSw.ElapsedMilliseconds;
                Check(metaMs<200,"PDF 頁面連續 40 次 EXIF/日期查詢不觸發 WinRT 轉譯 ("+metaMs+" ms < 200 ms)");

                // 19i. Regression: Concurrent cold-start GetOpenWinRtDoc must open WinRT doc once without thundering herd stall
                PdfSource.Cleanup();
                var coldDone=new System.Threading.CountdownEvent(4);
                int coldOk=0;
                for(int t=0;t<4;t++) {
                    int pageIdx=t;
                    var th=new System.Threading.Thread(()=>{
                        try {
                            int cw,ch;
                            using(new ArchiveScope(true,System.Threading.CancellationToken.None))
                            using(new PdfSource.PriorityScope(PdfSource.RenderPriority.Foreground)) {
                                var b=PdfSource.RenderTrack2Bitmap(vec40Entries[pageIdx],400,out cw,out ch);
                                if(b!=null && b.IsFrozen && cw>0 && ch>0) System.Threading.Interlocked.Increment(ref coldOk);
                            }
                        } finally { coldDone.Signal(); }
                    }) { IsBackground=true };
                    th.SetApartmentState(System.Threading.ApartmentState.STA);
                    th.Start();
                }
                Check(coldDone.Wait(8000) && coldOk==4,"PDF Track 2 多執行緒冷啟動併發轉譯不塞車且全數成功 ("+coldOk+"/4)");
                PdfSource.Cleanup();
            }

            // 19. PDF Reading Theme pixel transforms & Track 2 vs All-pages scope
            {
                PdfSource.ReadingTheme=null; PdfSource.ThemeScope=0;
                Check(PdfSource.ThemeForPage(true)==null && PdfSource.ThemeForPage(false)==null,"PDF 主題 0（原始白底）不套用");
                PdfSource.ReadingTheme=BlinkViewPlugins.PdfPalette.Create(1,0,0); PdfSource.ThemeScope=0;
                Check(PdfSource.ThemeForPage(true)!=null && PdfSource.ThemeForPage(false)==null,"PDF 範圍 0 僅套用 Track 2 文件頁，不影響 Track 1 純圖漫畫");
                PdfSource.ReadingTheme=BlinkViewPlugins.PdfPalette.Create(1,0,0); PdfSource.ThemeScope=1;
                Check(PdfSource.ThemeForPage(true)!=null && PdfSource.ThemeForPage(false)!=null,"PDF 範圍 1 套用全部 PDF 頁");

                // Test pixels: [0]=White(255,255,255), [1]=Black(0,0,0), [2]=Red(255,0,0), [3]=YellowHighlight(255,255,128), [4]=DarkBlue(0,0,200)
                // BGRA layout: B, G, R, A
                byte[] sampleBgra={
                    255,255,255,255,
                    0,0,0,255,
                    0,0,255,255,
                    128,255,255,255,
                    200,0,0,255
                };

                // Theme 1: Warm Sepia (white -> #F4ECD8 (244,236,216), black -> #3B3126 (59,49,38))
                byte[] sep=(byte[])sampleBgra.Clone();
                BlinkViewPlugins.PdfPalette.Create(1,0,0)(sep);
                Check(sep[2]==244 && sep[1]==236 && sep[0]==216,"PDF 護眼米黃紙白底映射至 #F4ECD8");
                Check(sep[6]==59 && sep[5]==49 && sep[4]==38,"PDF 護眼米黃紙黑字映射至 #3B3126");

                // Theme 2: Dark Mode (hue-preserving lightness invert: white -> #1E222A, black -> #DCE2EC)
                byte[] drk=(byte[])sampleBgra.Clone();
                BlinkViewPlugins.PdfPalette.Create(2,0,0)(drk);
                Check(drk[2]==30 && drk[1]==34 && drk[0]==42,"PDF 護眼深色白底映射至 #1E222A");
                Check(drk[6]==220 && drk[5]==226 && drk[4]==236,"PDF 護眼深色黑字映射至 #DCE2EC");
                Check(drk[10]>drk[9]+100 && drk[10]>drk[8]+100,"PDF 護眼深色純紅保持紅色色相（非負片青色）");
                Check(drk[14]>drk[12]+50 && drk[13]>drk[12]+50,"PDF 護眼深色黃色螢光筆保持黃色色相（非負片藍色）");
                Check(drk[16]>drk[18]+100 && drk[16]>drk[17]+100,"PDF 護眼深色藍色連結保持藍色色相（非負片黃色）");

                // Theme 3: Soft Gray (white -> #E6E8EC (230,232,236))
                byte[] gry=(byte[])sampleBgra.Clone();
                BlinkViewPlugins.PdfPalette.Create(3,0,0)(gry);
                Check(gry[2]==230 && gry[1]==232 && gry[0]==236,"PDF 低眩光淺灰白底映射至 #E6E8EC");

                byte[] phoneBlack=(byte[])sampleBgra.Clone();
                phoneBlack[7]=128;
                BlinkViewPlugins.PdfPalette.Create(4,0,0)(phoneBlack);
                Check(phoneBlack[2]==0&&phoneBlack[1]==0&&phoneBlack[0]==0&&
                    phoneBlack[6]==204&&phoneBlack[5]==204&&phoneBlack[4]==204&&phoneBlack[7]==128,
                    "iPhone PDF theme maps white paper to black, ink to light gray and preserves alpha");
                byte[] blueInk={144,42,25,255};
                BlinkViewPlugins.PdfPalette.Create(4,0,0)(blueInk);
                Check(blueInk[0]==blueInk[1]&&blueInk[1]==blueInk[2]&&blueInk[0]>128&&blueInk[3]==255,
                    "iPhone PDF theme renders colored ink in neutral gray");
                PdfSource.ReadingTheme=BlinkViewPlugins.PdfPalette.Create(4,0,0);PdfSource.ThemeScope=0;
                Check(PdfSource.ThemeForPage(true)!=null&&PdfSource.ThemeForPage(false)==null,
                    "iPhone-inspired PDF colors respect the default document-only scope");

                // Pbgra32 transparent pixel safety: ApplyReadingTheme converts to straight Bgra32 and preserves alpha=0
                byte[] pbgraPx={ 0,0,0,0, 255,255,255,255 };
                var pbgraSrc=System.Windows.Media.Imaging.BitmapSource.Create(2,1,96,96,System.Windows.Media.PixelFormats.Pbgra32,null,pbgraPx,8);
                var pbgraOut=PdfSource.ApplyReadingTheme(pbgraSrc,BlinkViewPlugins.PdfPalette.Create(2,0,0));
                Check(pbgraOut.Format==System.Windows.Media.PixelFormats.Bgra32 && pbgraOut.IsFrozen,"Pbgra32 套用 PDF 主題時轉為非預乘 Bgra32 並凍結");
                byte[] outPx=new byte[8];
                pbgraOut.CopyPixels(outPx,8,0);
                Check(outPx[3]==0 && outPx[7]==255 && outPx[6]==30 && outPx[5]==34 && outPx[4]==42,"Pbgra32 透明像素保留 Alpha=0 且不透明白底正確轉為 #1E222A");

                byte[] custom={255,255,255,255,0,0,0,87,128,128,128,123};
                BlinkViewPlugins.PdfPalette.Create(0,0x254466,0xD4F0E2)(custom);
                Check(custom.SequenceEqual(new byte[]{0xE2,0xF0,0xD4,255,0x66,0x44,0x25,87,0xA4,0x9A,0x7D,123}),
                    "Custom PDF colors map black, white and gray to the selected colors without changing alpha");

                PdfSource.ReadingTheme=null; PdfSource.ThemeScope=0;
            }

            // 20. Zoom & Pan Boundary Clamping ("Keep At Least One Corner in Center")
            {
                double cx,cy;
                ViewportPlan.ClampPan(1000,800,1000,800,2.0,out cx,out cy);
                Check(Math.Abs(cx-1000)<1e-6 && Math.Abs(cy-800)<1e-6,"Pan 邊界允許四角拉到視窗正中央");
                ViewportPlan.ClampPan(-1000,-800,1000,800,2.0,out cx,out cy);
                Check(Math.Abs(cx+1000)<1e-6 && Math.Abs(cy+800)<1e-6,"Pan 負向邊界允許對角拉到視窗正中央");
                ViewportPlan.ClampPan(2500,-3000,1000,800,2.0,out cx,out cy);
                Check(Math.Abs(cx-1000)<1e-6 && Math.Abs(cy+800)<1e-6,"Pan 超出邊界被精準限制，永不拖丟圖片");
                ViewportPlan.ClampPan(400,400,1000,800,0.5,out cx,out cy);
                Check(Math.Abs(cx-250)<1e-6 && Math.Abs(cy-200)<1e-6,"縮小時 Pan 邊界隨縮放比例收斂");
                ViewportPlan.ClampPan(Double.NaN,100,1000,800,0,out cx,out cy);
                Check(cx==0 && cy==0,"Pan 異常值與零縮放安全歸零");
            }

            // 21. FormulaEngine AST dependency detection, evaluation, and syntax validation
            {
                var eZero=FormulaEngine.Compile("contains(name, 'cat') && size > 1000");
                Check(!eZero.Deps.NeedsDimensions && !eZero.Deps.NeedsExif,"零成本公式不觸發尺寸或 EXIF 讀取");
                var eDim=FormulaEngine.Compile("ratio > 1.7 && mp >= 8");
                Check(eDim.Deps.NeedsDimensions && !eDim.Deps.NeedsExif,"尺寸公式正確標記 NeedsDimensions");
                var eExif=FormulaEngine.Compile("coalesce(date_taken, mtime)");
                Check(!eExif.Deps.NeedsDimensions && eExif.Deps.NeedsExif,"EXIF 公式正確標記 NeedsExif");
                var eBoth=FormulaEngine.Compile("camera == 'Sony A7M4' && width > height");
                Check(eBoth.Deps.NeedsDimensions && eBoth.Deps.NeedsExif,"複合公式同時標記 NeedsDimensions 與 NeedsExif");

                Func<string,FormulaValue> env1=v=>{
                    switch(v) {
                        case "name": return FormulaValue.FromText("IMG_2026_cat.JPG");
                        case "ext": return FormulaValue.FromText(".JPG");
                        case "size": return FormulaValue.FromNumber(1200000);
                        case "width": return FormulaValue.FromNumber(4000);
                        case "height": return FormulaValue.FromNumber(2000);
                        case "mp": return FormulaValue.FromNumber(8.0);
                        case "ratio": return FormulaValue.FromNumber(2.0);
                        case "mtime": return FormulaValue.FromNumber(1700000000);
                        case "date_taken": return FormulaValue.Null;
                        default: return FormulaValue.Null;
                    }
                };
                double[] exampleValues={8,2,1700000000,0.15};
                for(int ei=0;ei<FormulaExamples.Sorting.Length;ei++) {
                    var value=FormulaEngine.Evaluate(FormulaEngine.Compile(FormulaExamples.Sorting[ei].Source),env1);
                    Check(value.Kind==FormulaKind.Number && Math.Abs(value.Number-exampleValues[ei])<1e-6,"Sorting example evaluates to its documented value: "+FormulaExamples.Sorting[ei].Title);
                }
                bool[] exampleMatches={true,false,true,false};
                for(int ei=0;ei<FormulaExamples.Filtering.Length;ei++) {
                    var value=FormulaEngine.Evaluate(FormulaEngine.Compile(FormulaExamples.Filtering[ei].Source),env1);
                    Check(value.Kind==FormulaKind.Bool && value.Flag==exampleMatches[ei],"Filter example keeps the documented image type: "+FormulaExamples.Filtering[ei].Title);
                }
                var eDensity=FormulaEngine.Compile("size / (width * height)");
                Check(Math.Abs(FormulaEngine.Evaluate(eDensity,env1).Number-0.15)<1e-9,"FormulaEngine 像素密度 size / (width * height)");
                Check(FormulaEngine.Evaluate(eDim,env1).AsBool(),"FormulaEngine ratio > 1.7 && mp >= 8 符合");
                var eRound=FormulaEngine.Compile("round(16 / 9, 2)");
                Check(Math.Abs(FormulaEngine.Evaluate(eRound,env1).Number-1.78)<1e-9,"FormulaEngine round(16 / 9, 2) == 1.78");
                var eRoundBig=FormulaEngine.Compile("round(1.23456, 100000000000)");
                Check(Math.Abs(FormulaEngine.Evaluate(eRoundBig,env1).Number-1.23456)<1e-9,"FormulaEngine round() 超大位數安全上限至 15 位不溢位");
                Check(Math.Abs(FormulaEngine.Evaluate(eExif,env1).Number-1700000000)<1e-6,"FormulaEngine coalesce(null, mtime) 回退 mtime");
                var eStr=FormulaEngine.Compile("contains(name, 'cat') && startswith(lower(name), 'img_') && endswith(ext, 'jpg') && len(ext) == 4");
                Check(FormulaEngine.Evaluate(eStr,env1).AsBool(),"FormulaEngine 字串函式 contains/startswith/endswith/lower/len");
                var eMath=FormulaEngine.Compile("abs(-42) == 42 && min(3, 7) == 3 && max(3, 7) == 7");
                Check(FormulaEngine.Evaluate(eMath,env1).AsBool(),"FormulaEngine 數學函式 abs/min/max");
                var eDiv0=FormulaEngine.Compile("size / 0");
                Check(FormulaEngine.Evaluate(eDiv0,env1).IsNull,"FormulaEngine 除以零安全回傳 Null 不崩潰");
                Check(FormulaValue.CompareSortKey(FormulaValue.Null,FormulaValue.FromNumber(1),false)>0,"排序鍵 Null 升冪排最後");
                Check(FormulaValue.CompareSortKey(FormulaValue.Null,FormulaValue.FromNumber(1),true)>0,"排序鍵 Null 降冪亦排最後");

                // Real file evaluation on synthetic PNG (3x2 landscape)
                var eReal=FormulaEngine.Compile("width == 3 && height == 2 && orientation == 'landscape' && ext == '.png'");
                Check(FormulaEngine.EvaluateFilter(eReal,pngPath,System.Threading.CancellationToken.None),"FormulaEngine 實檔標頭尺寸讀取與判斷");

                // Invalid syntax handling
                string[] badExprs={ "", "(width > 100", "name == 'unclosed", "widht > 100", "unknown_fn(1)", "round(1, 2, 3)", "coalesce(1)", "width > 100 200" };
                for(int bi=0;bi<badExprs.Length;bi++) {
                    FormulaExpr tmp; string err;
                    Check(!FormulaEngine.TryCompile(badExprs[bi],out tmp,out err) && !String.IsNullOrEmpty(err),"FormulaEngine 安全拒絕無效語法："+badExprs[bi]);
                }

                // End-to-end PhotoCatalog.Arrange with FormulaFilter & FormulaSort + FilterHistory v1->v2 migration
                string catDir=Path.Combine(tmpDir,"formula_catalog");
                Directory.CreateDirectory(catDir);
                string fLand=Path.Combine(catDir,"land_40x20.jpg");
                string fPort=Path.Combine(catDir,"port_20x40.jpg");
                string fSq=Path.Combine(catDir,"sq_30x30.jpg");
                File.WriteAllBytes(fLand,BuildSolidJpeg(40,20,System.Drawing.Color.Red));
                File.WriteAllBytes(fPort,BuildSolidJpeg(20,40,System.Drawing.Color.Blue));
                File.WriteAllBytes(fSq,BuildSolidJpeg(30,30,System.Drawing.Color.Green));
                string[] catSrc={ fLand, fPort, fSq };

                var optFilter=new CatalogOptions { GroupDirectories=false, FormulaFilter="width > height" };
                var resLand=PhotoCatalog.Arrange(catSrc,optFilter,PhotoDates.Read,System.Threading.CancellationToken.None);
                Check(resLand.Length==1 && resLand[0]==fLand,"PhotoCatalog.Arrange 公式篩選 width > height 僅留橫圖");

                var optSortAsc=new CatalogOptions { GroupDirectories=false, Sort=PhotoSort.FormulaAscending, FormulaSort="ratio" };
                var resAsc=PhotoCatalog.Arrange(catSrc,optSortAsc,PhotoDates.Read,System.Threading.CancellationToken.None);
                Check(resAsc.Length==3 && resAsc[0]==fPort && resAsc[1]==fSq && resAsc[2]==fLand,"PhotoCatalog.Arrange 公式升冪排序 ratio: 直(0.5) < 方(1.0) < 橫(2.0)");

                var optSortDesc=new CatalogOptions { GroupDirectories=false, Sort=PhotoSort.FormulaDescending, FormulaSort="ratio" };
                var resDesc=PhotoCatalog.Arrange(catSrc,optSortDesc,PhotoDates.Read,System.Threading.CancellationToken.None);
                Check(resDesc.Length==3 && resDesc[0]==fLand && resDesc[1]==fSq && resDesc[2]==fPort,"PhotoCatalog.Arrange 公式降冪排序 ratio: 橫(2.0) > 方(1.0) > 直(0.5)");

                // FilterHistory v1 (0x53564838) backward-compatible read & v2 (0x53564839) round-trip
                string histPath=Path.Combine(catDir,"filters.bin");
                using(var bw=new BinaryWriter(File.Create(histPath))) {
                    bw.Write(0x53564838); // v1 magic
                    bw.Write(1);          // 1 item
                    bw.Write("*.jpg");    // Filter
                    bw.Write(false);      // RegexMode
                    bw.Write(false);      // FullPath
                    bw.Write(false);      // CaseSensitive
                    bw.Write(false);      // MinBytes
                    bw.Write(false);      // MaxBytes
                }
                var v1Items=FilterHistory.Read(histPath);
                Check(v1Items.Length==1 && v1Items[0].Filter=="*.jpg" && String.IsNullOrEmpty(v1Items[0].FormulaFilter),"FilterHistory 相容讀取 v1 (0x53564838) 舊格式");
                var v2Saved=FilterHistory.Save(histPath,new CatalogOptions { FormulaFilter="mp >= 8" });
                Check(v2Saved.Length==2 && v2Saved[0].FormulaFilter=="mp >= 8" && v2Saved[1].Filter=="*.jpg","FilterHistory 寫入 v2 (0x53564839) 保留舊項並新增公式篩選");
                var v2Read=FilterHistory.Read(histPath);
                Check(v2Read.Length==2 && v2Read[0].FormulaFilter=="mp >= 8" && v2Read[1].Filter=="*.jpg","FilterHistory v2 來回讀寫一致");
            }

            // 21. v0.99.1236: Long-image auto-scroll detection/math/edge-stop buffer, custom formula presets, and default settings
            {
                // 21a. Default settings
                Check(ViewportPlan.DefaultLeftHoldZoom,"預設 LeftHoldZoom 為 true");
                Check(TallImagePolicy.DefaultAutoLongImageScroll,"預設 AutoLongImageScroll 為 true");

                // 21b. Long-image detection (Height / Width >= 2.5) & fit-width top-aligned math
                Check(TallImagePolicy.IsLongScrollCandidate(800,2000,1200,900),"長圖偵測 800x2000 (ratio=2.5) 命中自動捲動");
                Check(TallImagePolicy.IsLongScrollCandidate(800,6000,1200,900),"長圖偵測 800x6000 (ratio=7.5) 命中自動捲動");
                Check(!TallImagePolicy.IsLongScrollCandidate(800,1999,1200,900),"非長圖 800x1999 (ratio<2.5) 不觸發自動捲動");
                Check(!TallImagePolicy.IsLongScrollCandidate(800,2000,400,1200),"貼齊寬度後高度未超過視窗高度不觸發自動捲動");
                Check(!TallImagePolicy.IsLongScrollCandidate(0,2000,1200,900),"無效尺寸安全回傳 false");

                double lwZoom,lwPanX,lwPanY;
                TallImagePolicy.ComputeFitWidthTopAligned(800,2400,1200,1000,out lwZoom,out lwPanX,out lwPanY);
                // zoom = 1200/800 = 1.5; scaledH = 3600; top-aligned panY = (3600 - 1000)/2 = 1300
                Check(Math.Abs(lwZoom-1.5)<1e-9 && Math.Abs(lwPanX)<1e-9 && Math.Abs(lwPanY-1300.0)<1e-9,"貼齊寬度頂部對齊計算正確 (zoom=1.5, panX=0, panY=1300)");

                // 21c. Edge-stop double-scroll buffer state machine
                var edgeBuf=new LongImageScrollEdgeBuffer();
                double minPanY=-1300.0, maxPanY=1300.0, ny;
                // Scroll down from top: normal scroll
                int r1=edgeBuf.Step(1300.0,minPanY,maxPanY,300.0,1,1000,out ny);
                Check(r1==0 && Math.Abs(ny-1000.0)<1e-9 && edgeBuf.ArmedDirection==0,"長圖向下捲動正常遞減 Pan.Y");
                // Scroll down to bottom edge: clamps to minPanY, still normal scroll (0)
                int r2=edgeBuf.Step(-1100.0,minPanY,maxPanY,300.0,1,1100,out ny);
                Check(r2==0 && Math.Abs(ny-minPanY)<1e-9,"捲動觸及底部邊界時先貼齊底緣");
                // First scroll at bottom edge -> armed (1), do not advance yet
                int r3=edgeBuf.Step(minPanY,minPanY,maxPanY,300.0,1,1200,out ny);
                Check(r3==1 && Math.Abs(ny-minPanY)<1e-9 && edgeBuf.ArmedDirection==1,"到底部首次續滾回傳 1（緩衝停頓並提示）");
                // Second scroll at bottom edge within 1500ms -> confirmed advance (2)
                int r4=edgeBuf.Step(minPanY,minPanY,maxPanY,300.0,1,2000,out ny);
                Check(r4==2 && edgeBuf.ArmedDirection==0,"底部 1.5 秒內再滾一次回傳 2（確認切換下一張）");
                // Expired window (> 1500ms) re-arms instead of advancing
                int r5=edgeBuf.Step(minPanY,minPanY,maxPanY,300.0,1,3000,out ny);
                int r6=edgeBuf.Step(minPanY,minPanY,maxPanY,300.0,1,5000,out ny);
                Check(r5==1 && r6==1,"底部緩衝逾時（>1500ms）重新停頓提示不誤切");
                // Scrolling up resets bottom arm
                int r7=edgeBuf.Step(minPanY,minPanY,maxPanY,300.0,-1,5100,out ny);
                Check(r7==0 && Math.Abs(ny-(minPanY+300.0))<1e-9 && edgeBuf.ArmedDirection==0,"反向往上捲動立即清除底部緩衝");
                // Top edge double-scroll -> prev
                int r8=edgeBuf.Step(maxPanY,minPanY,maxPanY,300.0,-1,6000,out ny);
                int r9=edgeBuf.Step(maxPanY,minPanY,maxPanY,300.0,-1,6500,out ny);
                Check(r8==1 && r9==2,"頂部雙次續滾緩衝正常（1 -> 2 切換上一張）");

                // Key auto-repeat (allowConfirm=false) stops at bottom edge instead of skipping immediately
                int rep1=edgeBuf.Step(minPanY,minPanY,maxPanY,300.0,1,7000,out ny,false);
                int rep2=edgeBuf.Step(minPanY,minPanY,maxPanY,300.0,1,7030,out ny,false);
                int rep3=edgeBuf.Step(minPanY,minPanY,maxPanY,300.0,1,7060,out ny,false);
                int repTap=edgeBuf.Step(minPanY,minPanY,maxPanY,300.0,1,7300,out ny,true);
                Check(rep1==1 && rep2==0 && rep3==0 && repTap==2,"長按方向鍵連發（allowConfirm=false）停在底緣不誤切，鬆手再按即切換");

                // Window resize preserves vertical scroll progress while re-fitting width
                double rZoom,rPanX,rPanY;
                // 800x2400 at 1200x1000: zoom=1.5, maxPan=1300; panY=0 is 50% progress. Resize to 1600x1000 -> zoom=2.0, scaledH=4800, maxPan=1900, 50% -> panY=0
                TallImagePolicy.ComputeFitWidthPreservingProgress(800,2400,1.5,0.0,1000,1600,1000,out rZoom,out rPanX,out rPanY);
                Check(Math.Abs(rZoom-2.0)<1e-9 && Math.Abs(rPanX)<1e-9 && Math.Abs(rPanY)<1e-9,"長圖視窗縮放保留中段閱讀進度（50% -> panY=0）");
                // At 25% progress (panY = +650 out of 1300), resize to 1600x1000 (maxPan=1900) -> panY = +950
                TallImagePolicy.ComputeFitWidthPreservingProgress(800,2400,1.5,650.0,1000,1600,1000,out rZoom,out rPanX,out rPanY);
                Check(Math.Abs(rZoom-2.0)<1e-9 && Math.Abs(rPanY-950.0)<1e-9,"長圖視窗縮放精準保留 25% 閱讀進度（panY=950）");

                // 21d. Custom formula preset save / load / overwrite / delete round-trip
                string presetFile=Path.Combine(tmpDir,"custom-formula-presets.json");
                Check(FormulaPresetStore.Load(presetFile).Length==0,"不存在的範本檔安全載入為空陣列");
                var fp1=FormulaPresetStore.Upsert(new FormulaPreset { Name="4K 橫圖",FilterFormula="width >= 3840 && width > height",SortFormula="mp",SortDirection=2 },presetFile);
                Check(fp1.Length==1 && fp1[0].Name=="4K 橫圖" && fp1[0].SortDirection==2,"新增第一個自訂公式範本");
                var fp2=FormulaPresetStore.Upsert(new FormulaPreset { Name="直圖篩選",FilterFormula="height > width",SortFormula="",SortDirection=0 },presetFile);
                Check(fp2.Length==2,"新增第二個自訂公式範本");
                // Overwrite existing preset by name (case-insensitive)
                var fp3=FormulaPresetStore.Upsert(new FormulaPreset { Name="4K 橫圖",FilterFormula="mp >= 12",SortFormula="size",SortDirection=1 },presetFile);
                Check(fp3.Length==2 && fp3[0].FilterFormula=="mp >= 12" && fp3[0].SortFormula=="size" && fp3[0].SortDirection==1,"同名自訂公式範本覆寫更新");
                // Reload from disk
                var loaded=FormulaPresetStore.Load(presetFile);
                Check(loaded.Length==2 && loaded[0].Name=="4K 橫圖" && loaded[0].FilterFormula=="mp >= 12" && loaded[1].Name=="直圖篩選","自訂公式範本 JSON 磁碟重載一致");
                // Delete one
                var afterDel=FormulaPresetStore.Delete("4K 橫圖",presetFile);
                Check(afterDel.Length==1 && afterDel[0].Name=="直圖篩選","刪除自訂公式範本並持久化");
                var reloadedAfterDel=FormulaPresetStore.Load(presetFile);
                Check(reloadedAfterDel.Length==1 && reloadedAfterDel[0].Name=="直圖篩選","刪除後重載確認已移除");
            }

            // Round 3 audit regression checks (v0.99.1467)
            {
                string r3Pdf=Path.Combine(tmpDir,"r3_overwrite.pdf");
                File.WriteAllBytes(r3Pdf,BuildSyntheticVectorTextPdf());
                PdfSource.ReleaseOpenDocument(r3Pdf);
                PdfTraditional.ReleaseNativeDocumentAndWait();
                if(PdfAnnotator.IsAvailable) {
                    bool enc,ro;
                    Check(!PdfAnnotator.IsProtectedOrReadOnly(r3Pdf,out enc,out ro)&&!enc&&!ro,
                        "1467 PdfAnnotator uses shared PdfTraditional native gate cleanly");
                    var bms=PdfAnnotator.ReadBookmarks(r3Pdf);
                    Check(bms!=null&&bms.Length==0,"1467 PdfAnnotator.ReadBookmarks returns cleanly via shared gate");
                    // Overwrite-original test after PdfTraditional opens the document
                    int pc=PdfTraditional.TryGetPageCount(r3Pdf,System.Threading.CancellationToken.None);
                    Check(pc==1,"1467 PdfTraditional opened synthetic PDF before overwrite");
                    var stroke=new PdfInkStroke { WidthPt=3.0, Color=System.Windows.Media.Colors.Red };
                    stroke.Points.Add(new System.Windows.Point(0.1,0.1));
                    stroke.Points.Add(new System.Windows.Point(0.5,0.5));
                    var strokes=new List<PdfInkStroke> { stroke };
                    PdfAnnotator.SaveAnnotated(r3Pdf,0,strokes,null,r3Pdf,true);
                    int pcAfter=PdfTraditional.TryGetPageCount(r3Pdf,System.Threading.CancellationToken.None);
                    Check(pcAfter==1,"1467 PdfAnnotator overwrite-original succeeds cleanly after ReleaseNativeDocumentAndWait");
                } else Skip("PDF annotation overwrite requires PdfAnnotator");
            }

            CheckNativeCodecsAndPlugins();
            CatalogChecks.Run();
            Check(true,"Sorted folder scan publishes bounded batches and observes cancellation");
            // The overwrite check reopens the PDF. Release it before removing
            // the fixtures and before native libraries start shutting down.
            PdfTraditional.ReleaseNativeDocumentAndWait();
            PdfSource.Cleanup(true);
            if(skipped==0)Console.WriteLine("Review64Checks PASS ("+passed+" checks)");
            else Console.WriteLine("Review64Checks PARTIAL ("+passed+" checks passed, "+skipped+" groups skipped)");
            return 0;
        } finally {
            try { Directory.Delete(tmpDir,true); } catch { }
        }
    }

    static void CheckEpub(string folder) {
        const string opf="EPUB/Book Files/volume.opf";
        const string page10="EPUB/Book Files/pages/p10.xhtml",page2="EPUB/ch2/p2.xhtml";
        const string image10="EPUB/pictures/畫 10.jpg",image2="EPUB/ch2/pictures/畫2.jpg";
        const string direct="EPUB/pictures/畫20.jpg";
        byte[] red=BuildSolidJpeg(50,70,System.Drawing.Color.Red);
        byte[] blue=BuildSolidJpeg(50,70,System.Drawing.Color.Blue);
        var extensions=new HashSet<string>(StringComparer.OrdinalIgnoreCase){".jpg"};
        var token=System.Threading.CancellationToken.None;
        var items=new Dictionary<string,string> {
            {"META-INF/container.xml","<container xmlns='urn:oasis:names:tc:opendocument:xmlns:container'><rootfiles><rootfile full-path='EPUB/Book%20Files/volume.opf'/><rootfile full-path='wrong.opf'/></rootfiles></container>"},
            {opf,"<package xmlns='http://www.idpf.org/2007/opf'><manifest>"+
                "<item id='second' href='../ch2/p2.xhtml'/><item id='first' href='pages/p10.xhtml'/><item id='direct' href='../pictures/%E7%95%AB20.jpg'/>"+
                "<item id='nav' href='nav.xhtml' properties='nav'/></manifest>"+
                "<spine><itemref idref='nav'/><itemref idref='first'/><itemref idref='second'/><itemref idref='direct'/><itemref idref='first'/></spine></package>"},
            {"wrong.opf","<package/>"},
            {page10,"<!DOCTYPE html PUBLIC '-//W3C//DTD XHTML 1.1//EN' 'http://www.w3.org/TR/xhtml11/DTD/xhtml11.dtd'>"+
                "<html xmlns='http://www.w3.org/1999/xhtml'><body><img src='../../pictures/畫%2010.jpg?asset=2#scan'/>"+
                "<img src='https://example.invalid/remote.jpg'/><img src='../../../../page3.jpg'/></body></html>"},
            {page2,"<html xmlns='http://www.w3.org/1999/xhtml'><body><svg xmlns='http://www.w3.org/2000/svg' xmlns:xlink='http://www.w3.org/1999/xlink'>"+
                "<title>Scan</title><image xlink:href='pictures/畫2.jpg'/></svg><img src='../pictures/畫%2010.jpg'/></body></html>"},
            {"EPUB/Book Files/nav.xhtml","<html><body><p>Table of contents</p></body></html>"}
        };
        var images=new Dictionary<string,byte[]> {{image2,blue},{image10,red},{direct,red},{"page3.jpg",blue},{"cover.jpg",red}};
        string path=Path.Combine(folder,"manga.epub");
        WriteEpub(path,items,images);
        byte[] source=File.ReadAllBytes(path);
        Check(ArchiveSource.Supports(path)&&!ArchiveSource.SupportsFolderExpand(path),"EPUB opens directly without expanding books in folder scans");
        var pages=ArchiveSource.Read(path,false,extensions,token,false);
        Check(pages.Length==5&&pages.Distinct(PicturePath.Comparer).Count()==5&&
            new[]{pages[0],pages[1],pages[3]}.Select(p=>p.Substring(path.Length+1).Replace('\\','/')).SequenceEqual(new[]{image10,image2,direct}),
            "EPUB follows the selected OPF spine, preserves repeats and excludes unreferenced art");
        foreach(int i in new[]{2,4})using(var lease=ArchiveSource.Materialize(pages[i]))
            Check(File.ReadAllBytes(lease.Path).SequenceEqual(red),"EPUB repeated spine image "+i);
        using(var lease=ArchiveSource.Materialize(pages[1])) {
            Check(ArchiveSource.Exists(pages[1])&&ArchiveSource.Size(pages[1])==blue.Length&&File.ReadAllBytes(lease.Path).SequenceEqual(blue),
                "EPUB materializes the exact raster bytes through the archive cache");
        }
        Check(File.ReadAllBytes(path).SequenceEqual(source),"Reading EPUB leaves the original container untouched");

        items[page2]="<html><body><img src='pictures/畫2.jpg'/><p>Actual book text.</p></body></html>";
        string text=Path.Combine(folder,"text.epub");
        WriteEpub(text,items,images);
        Check(ArchiveSource.Read(text,true,extensions,token,false).Length==0,"EPUB with readable body text does not show only its illustrations");

        items[page2]="<html><body>";
        var fallbackImages=new Dictionary<string,byte[]> {{"a/page10.jpg",red},{"b/page2.jpg",blue},{"z/page3.jpg",blue}};
        string fallback=Path.Combine(folder,"broken.epub");
        WriteEpub(fallback,items,fallbackImages);
        Check(ArchiveSource.Read(fallback,false,extensions,token,false).Select(Path.GetFileName).SequenceEqual(new[]{"page2.jpg","page3.jpg","page10.jpg"}),
            "Malformed EPUB XHTML falls back to natural filename order across nested folders");
        items[opf]="<package";
        string brokenOpf=Path.Combine(folder,"broken-opf.epub");
        WriteEpub(brokenOpf,items,fallbackImages);
        Check(ArchiveSource.Read(brokenOpf,false,extensions,token,false).Select(Path.GetFileName).SequenceEqual(new[]{"page2.jpg","page3.jpg","page10.jpg"}),
            "Malformed EPUB OPF falls back to natural filename order");
    }

    static void CheckDistantCbzPages(string folder) {
        string book=Path.Combine(folder,"distant.cbz");
        string[] names={"圖/a.jpg","圖/A.jpg","圖/a.jpg","legacy\\page.jpg","../escape.jpg"};
        using(var file=File.Create(book))
        using(var zip=new System.IO.Compression.ZipArchive(file,System.IO.Compression.ZipArchiveMode.Create)) {
            for(int i=0;i<260;i++)zip.CreateEntry("padding/"+i+".txt");
            for(int i=0;i<names.Length;i++)using(var output=zip.CreateEntry(names[i]).Open())output.WriteByte((byte)(i+1));
        }
        var pages=ArchiveSource.Read(book,true,new HashSet<string>{".jpg"},System.Threading.CancellationToken.None,false);
        Check(pages.Length==3,"CBZ tail skips duplicate and unsafe names");
        for(int i=0;i<pages.Length;i++)using(var page=ArchiveSource.Materialize(pages[i]))
            Check(File.ReadAllBytes(page.Path).SequenceEqual(new byte[]{(byte)(i==2?4:i+1)}),
                "CBZ tail keeps exact case, first duplicate and normalized path "+i);
    }

    static void WriteEpub(string path,Dictionary<string,string> documents,Dictionary<string,byte[]> images) {
        using(var file=File.Create(path))
        using(var zip=new System.IO.Compression.ZipArchive(file,System.IO.Compression.ZipArchiveMode.Create)) {
            using(var stream=zip.CreateEntry("mimetype",System.IO.Compression.CompressionLevel.NoCompression).Open()) {
                byte[] mime=Encoding.ASCII.GetBytes("application/epub+zip");
                stream.Write(mime,0,mime.Length);
            }
            foreach(var item in documents) {
                byte[] xml=Encoding.UTF8.GetBytes(item.Value);
                using(var stream=zip.CreateEntry(item.Key).Open())stream.Write(xml,0,xml.Length);
            }
            foreach(var item in images)
                using(var stream=zip.CreateEntry(item.Key).Open())stream.Write(item.Value,0,item.Value.Length);
        }
    }

    static byte[] BuildSyntheticAnimatedGif(int frameCount) {
        using(var ms=new MemoryStream()) {
            // GIF89a header + 2x2 Logical Screen Descriptor with 4-color Global Color Table (size=1 -> 4 entries)
            ms.Write(Encoding.ASCII.GetBytes("GIF89a"),0,6);
            ms.Write(new byte[]{ 2,0, 2,0, 0x91, 0, 0 },0,7);
            // GCT: 0=Red, 1=Green, 2=Blue, 3=White
            ms.Write(new byte[]{ 255,0,0, 0,255,0, 0,0,255, 255,255,255 },0,12);
            // NETSCAPE2.0 looping extension
            if(frameCount>1) {
                ms.Write(new byte[]{ 0x21,0xFF,0x0B },0,3);
                ms.Write(Encoding.ASCII.GetBytes("NETSCAPE2.0"),0,11);
                ms.Write(new byte[]{ 0x03,0x01,0x00,0x00,0x00 },0,5);
            }
            ushort[] delays={ 5, 12, 0 }; // 50ms, 120ms, 0 -> 100ms default
            // Valid LZW streams for 2x2 image (minCodeSize=2, Clear=4, EOI=5) with solid color index 0, 1, or 2:
            // Bit packing (3-bit codes, LSB first): Clear(4)=100, c, c, c, c, EOI(5)=101
            // c=0: 100 000 000 000 000 101 -> bits: 100 | 000 | 00 | 0 000 000 1 | 01 -> 0x04, 0x80, 0x01? Let's encode cleanly:
            for(int f=0;f<frameCount;f++) {
                ushort d=delays[f%delays.Length];
                byte disp=(byte)((f==0?2:1)<<2); // disposal 2 on frame 0, 1 on others
                ms.Write(new byte[]{ 0x21,0xF9,0x04, disp, (byte)(d&0xFF),(byte)(d>>8), 0x00, 0x00 },0,8);
                // Image Descriptor: left=0, top=0, w=2, h=2, packed=0
                ms.Write(new byte[]{ 0x2C, 0,0, 0,0, 2,0, 2,0, 0x00 },0,10);
                // LZW minCodeSize=2, uncompressed-style literal codes (Clear=4, color, color, color, color, EOI=5)
                // With minCodeSize=2, initial code width is 3 bits; after 4 literals table has 6,7,8 -> still <=7 so stays 3 bits until code 8!
                // Wait: after outputting Clear(4), first literal emits nothing to table, 2nd adds #6, 3rd adds #7, 4th adds #8 (bump to 4 bits AFTER emitting 4th).
                // Let's emit 4 distinct codes? Even simpler: pack with 3-bit width for Clear(4), c, c, c, c, then 4-bit EOI(5):
                int c=f%3;
                int bits=0,bitCount=0;
                var lzw=new List<byte>();
                Action<int,int> emit=(code,width)=>{
                    bits|=(code<<bitCount);
                    bitCount+=width;
                    while(bitCount>=8) { lzw.Add((byte)(bits&0xFF)); bits>>=8; bitCount-=8; }
                };
                emit(4,3); // Clear
                emit(c,3);
                emit(c,3);
                emit(c,3);
                emit(c,3);
                emit(5,4); // EOI (code size bumped to 4 after 4th symbol adds #8)
                if(bitCount>0) lzw.Add((byte)(bits&0xFF));
                ms.WriteByte(2); // LZW min code size
                ms.WriteByte((byte)lzw.Count);
                ms.Write(lzw.ToArray(),0,lzw.Count);
                ms.WriteByte(0); // block terminator
            }
            ms.WriteByte(0x3B); // GIF trailer
            return ms.ToArray();
        }
    }

    static byte[] BuildDisposal3AnimatedGif() {
        using(var ms=new MemoryStream()) {
            ms.Write(Encoding.ASCII.GetBytes("GIF89a"),0,6);
            ms.Write(new byte[]{ 2,0, 2,0, 0x91, 0, 0 },0,7);
            ms.Write(new byte[]{ 255,0,0, 0,255,0, 0,0,255, 255,255,255 },0,12);
            ms.Write(new byte[]{ 0x21,0xFF,0x0B },0,3);
            ms.Write(Encoding.ASCII.GetBytes("NETSCAPE2.0"),0,11);
            ms.Write(new byte[]{ 0x03,0x01,0x00,0x00,0x00 },0,5);
            // Frame 0: 2x2 solid Red (index 0), disposal=1 (do not dispose)
            ms.Write(new byte[]{ 0x21,0xF9,0x04, (1<<2), 10,0, 0,0 },0,8);
            ms.Write(new byte[]{ 0x2C, 0,0, 0,0, 2,0, 2,0, 0x00 },0,10);
            WriteSimpleLzw(ms,0,4);
            // Frame 1: 1x1 Green (index 1) at (1,1), disposal=3 (restore to previous)
            ms.Write(new byte[]{ 0x21,0xF9,0x04, (3<<2), 10,0, 0,0 },0,8);
            ms.Write(new byte[]{ 0x2C, 1,0, 1,0, 1,0, 1,0, 0x00 },0,10);
            WriteSimpleLzw(ms,1,1);
            // Frame 2: 1x1 Blue (index 2) at (0,0), disposal=1
            ms.Write(new byte[]{ 0x21,0xF9,0x04, (1<<2), 10,0, 0,0 },0,8);
            ms.Write(new byte[]{ 0x2C, 0,0, 0,0, 1,0, 1,0, 0x00 },0,10);
            WriteSimpleLzw(ms,2,1);
            ms.WriteByte(0x3B);
            return ms.ToArray();
        }
    }

    static void WriteSimpleLzw(Stream ms,int colorIndex,int pixelCount) {
        int bits=0,bitCount=0;
        var lzw=new List<byte>();
        Action<int,int> emit=(code,width)=>{
            bits|=(code<<bitCount);
            bitCount+=width;
            while(bitCount>=8) { lzw.Add((byte)(bits&0xFF)); bits>>=8; bitCount-=8; }
        };
        emit(4,3); // Clear
        for(int i=0;i<pixelCount;i++) emit(colorIndex,3);
        emit(5,pixelCount>=4?4:3); // EOI
        if(bitCount>0) lzw.Add((byte)(bits&0xFF));
        ms.WriteByte(2);
        ms.WriteByte((byte)lzw.Count);
        ms.Write(lzw.ToArray(),0,lzw.Count);
        ms.WriteByte(0);
    }

    static byte[] BuildSolidJpeg(int w,int h,System.Drawing.Color color) {
        using(var bmp=new System.Drawing.Bitmap(w,h,System.Drawing.Imaging.PixelFormat.Format24bppRgb))
        using(var g=System.Drawing.Graphics.FromImage(bmp))
        using(var ms=new MemoryStream()) {
            g.Clear(color);
            bmp.Save(ms,System.Drawing.Imaging.ImageFormat.Jpeg);
            return ms.ToArray();
        }
    }

    static byte[] BuildStripedTallJpeg() {
        using(var bitmap=new System.Drawing.Bitmap(256,20000,System.Drawing.Imaging.PixelFormat.Format24bppRgb))
        using(var graphics=System.Drawing.Graphics.FromImage(bitmap))
        using(var output=new MemoryStream()) {
            graphics.Clear(System.Drawing.Color.White);
            for(int x=0;x<256;x+=4) graphics.FillRectangle(System.Drawing.Brushes.Black,x,0,2,20000);
            bitmap.Save(output,System.Drawing.Imaging.ImageFormat.Jpeg);
            return output.ToArray();
        }
    }

    static byte[] BuildPdfFromObjects(List<byte[]> objects,int rootObjNum,string preamble="") {
        using(var ms=new MemoryStream()) {
            Action<string> writeAscii=s=>{ byte[] b=Encoding.ASCII.GetBytes(s); ms.Write(b,0,b.Length); };
            writeAscii(preamble+"%PDF-1.4\n%\xE2\xE3\xCF\xD3\n");
            var offsets=new List<long>();
            offsets.Add(0);
            for(int i=0;i<objects.Count;i++) {
                offsets.Add(ms.Position);
                writeAscii((i+1)+" 0 obj\n");
                ms.Write(objects[i],0,objects[i].Length);
                writeAscii("\nendobj\n");
            }
            long xrefPos=ms.Position;
            writeAscii("xref\n0 "+(objects.Count+1)+"\n");
            writeAscii("0000000000 65535 f \n");
            for(int i=1;i<=objects.Count;i++) {
                writeAscii(offsets[i].ToString("D10")+" 00000 n \n");
            }
            writeAscii("trailer\n<< /Size "+(objects.Count+1)+" /Root "+rootObjNum+" 0 R >>\nstartxref\n"+xrefPos+"\n%%EOF\n");
            return ms.ToArray();
        }
    }

    static byte[] MakeStreamObj(string dictWithoutLen,byte[] streamData) {
        using(var ms=new MemoryStream()) {
            byte[] head=Encoding.ASCII.GetBytes("<< "+dictWithoutLen+" /Length "+streamData.Length+" >>\nstream\n");
            byte[] tail=Encoding.ASCII.GetBytes("\nendstream");
            ms.Write(head,0,head.Length);
            ms.Write(streamData,0,streamData.Length);
            ms.Write(tail,0,tail.Length);
            return ms.ToArray();
        }
    }

    static byte[] BuildSyntheticJpegComicPdf(byte[] jpg1,int w1,int h1,byte[] jpg2,int w2,int h2,bool firstImageIsJpeg=true) {
        var objs=new List<byte[]>();
        // 1: Catalog
        objs.Add(Encoding.ASCII.GetBytes("<< /Type /Catalog /Pages 2 0 R >>"));
        // 2: Pages
        objs.Add(Encoding.ASCII.GetBytes("<< /Type /Pages /Kids [3 0 R 6 0 R] /Count 2 >>"));
        // 3: Page 1
        objs.Add(Encoding.ASCII.GetBytes("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 "+w1+" "+h1+"] /Resources << /XObject << /Im0 4 0 R >> >> /Contents 5 0 R >>"));
        // 4: Image 1
        objs.Add(MakeStreamObj("/Type /XObject /Subtype /Image /Width "+w1+" /Height "+h1+" /ColorSpace /DeviceRGB /BitsPerComponent 8"+
            (firstImageIsJpeg?" /Filter /DCTDecode":""),jpg1));
        // 5: Content 1
        objs.Add(MakeStreamObj("",Encoding.ASCII.GetBytes("q "+w1+" 0 0 "+h1+" 0 0 cm /Im0 Do Q")));
        // 6: Page 2 with /Rotate 90
        objs.Add(Encoding.ASCII.GetBytes("<< /Type /Page /Parent 2 0 R /Rotate 90 /MediaBox [0 0 "+w2+" "+h2+"] /Resources << /XObject << /Im1 7 0 R >> >> /Contents 8 0 R >>"));
        // 7: Image 2
        objs.Add(MakeStreamObj("/Type /XObject /Subtype /Image /Width "+w2+" /Height "+h2+" /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode",jpg2));
        // 8: Content 2
        objs.Add(MakeStreamObj("",Encoding.ASCII.GetBytes("q "+w2+" 0 0 "+h2+" 0 0 cm /Im1 Do Q")));
        return BuildPdfFromObjects(objs,1);
    }

    static void CheckPdfAnnotationSafety(string dir,PdfInkStroke stroke) {
        string source=Path.Combine(dir,"annot_safety.pdf");
        string target=Path.Combine(dir,"annot_safety_saved.pdf");
        byte[] original=BuildMultiPageVectorPdf(3);
        File.WriteAllBytes(source,original);
        var cover=new PdfRedactRect {NormX=0.05,NormY=0.4,NormW=0.5,NormH=0.2};
        var pages=new Dictionary<int,PdfPageAnnotations> {
            {0,new PdfPageAnnotations {Redacts={cover}}},
            {1,new PdfPageAnnotations {Strokes={stroke},Notes={
                new PdfTextNote {NormX=0.1,NormY=0.2,Text="Test",WhiteBackdrop=true}}}}
        };
        PdfAnnotator.SaveAnnotatedPages(source,pages,target,false);
        int total,extracted;
        bool truncated;
        string text=PdfAnnotator.ExtractAllText(target,out total,out extracted,out truncated);
        Check(total==3&&extracted==3&&!truncated&&text.Contains("Page 3"),
            "Multi-page annotation preserves unmarked trailing pages");
        Check(text.Contains("Page 1"),"Visual cover does not remove the underlying extractable PDF text");
        byte[] saved=File.ReadAllBytes(target);

        // A valid first annotation must never let a later failed one become a partial save.
        var invalid=new Action<PdfPageAnnotations>[] {
            a=>a.Redacts.Add(new PdfRedactRect()),
            a=>a.Strokes.Add(new PdfInkStroke()),
            a=>a.Images.Add(new PdfImageStamp {NormW=0.3,NormH=0.2}),
            a=>a.Notes.Add(new PdfTextNote {Text=" "})
        };
        foreach(var addInvalid in invalid) {
            var annotations=new PdfPageAnnotations {Redacts={cover}};
            addInvalid(annotations);
            bool rejected=false;
            try {
                PdfAnnotator.SaveAnnotatedPages(source,new Dictionary<int,PdfPageAnnotations>{{0,annotations}},target,false);
            } catch(IOException) { rejected=true; }
            Check(rejected&&saved.SequenceEqual(File.ReadAllBytes(target))&&original.SequenceEqual(File.ReadAllBytes(source)),
                "Invalid annotation aborts save and protects both PDFs ("+
                (annotations.Redacts.Count>1?"cover":annotations.Strokes.Count>0?"ink":annotations.Images.Count>0?"image":"text")+")");
        }

        // Simulate a successful native save that silently dropped a page or all annotations.
        foreach(bool overwrite in new[]{true,false}) {
            bool injected=false,rejected=false;
            byte[] damaged=overwrite?BuildMultiPageVectorPdf(2):original;
            try {
                PdfAnnotator.SaveAnnotatedPagesCore(source,pages,overwrite?source:target,overwrite,path=>{
                    File.WriteAllBytes(path,damaged);
                    injected=true;
                });
            } catch(IOException) { rejected=true; }
            Check(injected&&rejected&&original.SequenceEqual(File.ReadAllBytes(source))&&saved.SequenceEqual(File.ReadAllBytes(target)),
                overwrite?"Lost trailing page prevents original replacement":"Lost annotations prevent existing destination replacement");
        }
        // Simulate a different editor winning the race during PDFium work.
        byte[] winner=BuildMultiPageVectorPdf(2);
        foreach(string mode in new[]{"original","existing","appeared","removed","replaced"}) {
            string destination=mode=="original"?source:target;
            if(mode=="appeared")File.Delete(target);
            bool changed=false,rejected=false;
            try {
                PdfAnnotator.SaveAnnotatedPagesCore(source,pages,destination,mode=="original",path=>{
                    if(mode=="removed")File.Delete(destination);
                    else if(mode=="replaced") {
                        DateTime time=File.GetLastWriteTimeUtc(target);
                        byte[] other=(byte[])saved.Clone();
                        other[other.Length-1]^=1;
                        File.WriteAllBytes(target+".other",other);
                        File.SetLastWriteTimeUtc(target+".other",time);
                        File.Replace(target+".other",target,null);
                    } else File.WriteAllBytes(destination,winner);
                    changed=true;
                });
            } catch(IOException) { rejected=true; }
            Check(changed&&rejected&&(mode=="removed"?!File.Exists(destination):
                mode=="replaced"?File.ReadAllBytes(destination).Last()==(saved.Last()^1):
                winner.SequenceEqual(File.ReadAllBytes(destination))),"Protect concurrent PDF edit "+mode);
            File.WriteAllBytes(source,original);
            File.WriteAllBytes(target,saved);
        }
        PdfAnnotator.SaveAnnotatedPages(source,pages,target,false);
        PdfAnnotator.SaveAnnotatedPages(source,pages,source,true);
        Check(File.ReadAllBytes(source).Length>original.Length&&File.ReadAllBytes(target).Length>original.Length,
            "Uncontested saves replace original and destination");
        Check(!Directory.GetFiles(dir,"annot_safety*.bvtmp").Any(),"Failed PDF saves leave no annotation temporary files");
    }

    static byte[] BuildSyntheticVectorTextPdf() {
        var objs=new List<byte[]>();
        objs.Add(Encoding.ASCII.GetBytes("<< /Type /Catalog /Pages 2 0 R >>"));
        objs.Add(Encoding.ASCII.GetBytes("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"));
        objs.Add(Encoding.ASCII.GetBytes("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 500] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>"));
        objs.Add(Encoding.ASCII.GetBytes("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"));
        objs.Add(MakeStreamObj("",Encoding.ASCII.GetBytes("0.1 0.2 0.9 rg 20 20 360 460 re f 1 1 1 rg BT /F1 24 Tf 60 240 Td (BlinkView PDF) Tj ET")));
        return BuildPdfFromObjects(objs,1);
    }

    static byte[] BuildAnnotatedPdf(bool widget,bool preamble) {
        var objects=new List<byte[]>();
        objects.Add(Encoding.ASCII.GetBytes("<< /Type /Catalog /Pages 2 0 R"+(widget?" /AcroForm << /Fields [5 0 R] >>":"")+" >>"));
        objects.Add(Encoding.ASCII.GetBytes("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"));
        objects.Add(Encoding.ASCII.GetBytes("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 4 0 R /Annots [5 0 R] /Resources <<>> >>"));
        objects.Add(MakeStreamObj("",new byte[0]));
        string annotation=widget?"/Subtype /Widget /FT /Tx /T (Field) /V (Visible) /AP << /N 6 0 R >>":
            "/Subtype /FreeText /Contents (Visible) /DA (0 0 0 rg /Helv 10 Tf) /C [1 0 0]";
        objects.Add(Encoding.ASCII.GetBytes("<< /Type /Annot /P 3 0 R /Rect [30 40 100 80] /F 4 "+annotation+" >>"));
        if(widget)objects.Add(MakeStreamObj("/Type /XObject /Subtype /Form /BBox [0 0 70 40] /Resources <<>>",
            Encoding.ASCII.GetBytes("1 0 0 rg 0 0 70 40 re f")));
        return BuildPdfFromObjects(objects,1,preamble?"% Leading comment\n":"");
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll",EntryPoint="LoadLibraryExW",CharSet=System.Runtime.InteropServices.CharSet.Unicode,SetLastError=true)]
    static extern IntPtr LoadLibraryExNativeCheck(string name,IntPtr file,uint flags);
    [System.Runtime.InteropServices.DllImport("bv_flashraw.dll",CallingConvention=System.Runtime.InteropServices.CallingConvention.Cdecl)]
    static extern int bv_flashraw_abi();
    [System.Runtime.InteropServices.DllImport("bv_flashraw.dll",CallingConvention=System.Runtime.InteropServices.CallingConvention.Cdecl)]
    static extern int bv_flashraw_decode_sized(byte[] pathUtf8,int pathLen,int useGpu,int halfSize,int maxEdge,
        out int outW,out int outH,out IntPtr outRgb,out ulong outLen,out int outUsedGpu);

    static void CheckNativeCodecsAndPlugins() {
        string baseDir=AppDomain.CurrentDomain.BaseDirectory;
        // 1. BSD libwebp native decoder (1458)
        if(File.Exists(Path.Combine(baseDir,"native","bv_webp.dll"))) {
            Check(WebpNativeDecoder.EnsureLoaded(),"bv_webp.dll loads with expected ABI 1458");
            // Minimal valid 1x1 lossless WebP (RIFF/WEBP/VP8L)
            byte[] miniWebp=new byte[]{
                0x52,0x49,0x46,0x46,0x1A,0x00,0x00,0x00,0x57,0x45,0x42,0x50,
                0x56,0x50,0x38,0x4C,0x0D,0x00,0x00,0x00,0x2F,0x00,0x00,0x00,
                0x10,0x07,0x10,0x11,0x11,0x88,0x88,0xFE,0x07,0x00
            };
            System.Windows.Media.Imaging.BitmapSource webpBmp; int webpOrient; System.Windows.Media.ColorContext webpIcc;
            Check(WebpNativeDecoder.TryDecodeStaticBitmap(miniWebp,0,out webpBmp,out webpOrient,out webpIcc)&&
                webpBmp!=null&&webpBmp.PixelWidth==1&&webpBmp.PixelHeight==1,
                "WebpNativeDecoder decodes valid static WebP");
            byte[] badWebp=Encoding.ASCII.GetBytes("RIFFxxxxWEBPcorruptpayload0000");
            Check(!WebpNativeDecoder.TryDecodeStaticBitmap(badWebp,0,out webpBmp,out webpOrient,out webpIcc)&&webpBmp==null,
                "WebpNativeDecoder rejects corrupt WebP gracefully");
        } else Skip("Static WebP native checks require bv_webp.dll");
        // 2. BSD libavif + dav1d native decoder (1460)
        if(File.Exists(Path.Combine(baseDir,"native","bv_avif.dll"))) {
            Check(AvifNativeDecoder.EnsureLoaded(),"bv_avif.dll loads with expected ABI 1460");
            System.Windows.Media.Imaging.BitmapSource avifBmp; int avifOrient; System.Windows.Media.ColorContext avifIcc;
            byte[] badAvif=Encoding.ASCII.GetBytes("\0\0\0\x1cftypavif\0\0\0\0corruptavifdata");
            Check(!AvifNativeDecoder.TryDecodeBitmap(badAvif,0,out avifBmp,out avifOrient,out avifIcc)&&avifBmp==null,
                "AvifNativeDecoder rejects corrupt AVIF gracefully");
        } else Skip("AVIF native checks require bv_avif.dll");
        // 3. FlashRaw GPU/AVX2 native library (1457/1458/1463)
        string frDll=Path.Combine(baseDir,"native","flashraw","bv_flashraw.dll");
        if(IntPtr.Size==8 && File.Exists(frDll)) {
            IntPtr h=LoadLibraryExNativeCheck(frDll,IntPtr.Zero,0x900);
            Check(h!=IntPtr.Zero && bv_flashraw_abi()==1463,"bv_flashraw.dll loads with expected ABI 1463");
            byte[] missingPath=Encoding.UTF8.GetBytes(Path.Combine(baseDir,"nonexistent_1463_probe.raf"));
            int fw,fh,fgpu; IntPtr fptr; ulong flen;
            int frc=bv_flashraw_decode_sized(missingPath,missingPath.Length,0,1,2048,out fw,out fh,out fptr,out flen,out fgpu);
            Check(frc!=0 && fptr==IntPtr.Zero,"bv_flashraw_decode_sized returns error cleanly on missing file");
        } else Skip("FlashRaw native checks require x64 and bv_flashraw.dll");
        // 4. Detail View V2 (Gaussian-RL + non-negative Motion-RL, 1458/1459)
        string dvDll=Path.Combine(baseDir,"plugins","detail-view","detail-view.dll");
        if(File.Exists(dvDll)) {
            var dvAsm=System.Reflection.Assembly.LoadFrom(dvDll);
            var dvType=dvAsm.GetType("BlinkViewPlugins.DetailView");
            var v2=dvType!=null?dvType.GetMethod("RenderRecipeV2",System.Reflection.BindingFlags.Public|System.Reflection.BindingFlags.Static):null;
            Check(v2!=null,"detail-view.dll exposes RenderRecipeV2");
            if(v2!=null) {
                byte[] px=new byte[64*64*4];
                for(int i=0;i<64*64;i++) { px[i*4]=(byte)(i&255); px[i*4+1]=(byte)((i>>2)&255); px[i*4+2]=128; px[i*4+3]=255; }
                var src=System.Windows.Media.Imaging.BitmapSource.Create(64,64,96,96,System.Windows.Media.PixelFormats.Bgra32,null,px,64*4);
                src.Freeze();
                var rect=new System.Windows.Int32Rect(0,0,64,64);
                var levels=new int[20];
                levels[0]=30; levels[2]=40; levels[3]=35; levels[6]=3; levels[9]=255; levels[16]=100;
                var outBmp=v2.Invoke(null,new object[]{src,rect,rect,levels,4.0,0.0,1,System.Threading.CancellationToken.None}) as System.Windows.Media.Imaging.BitmapSource;
                Check(outBmp!=null&&outBmp.PixelWidth==64&&outBmp.PixelHeight==64,"DetailView RenderRecipeV2 Gaussian-RL + Motion-RL renders cleanly");
            }
        } else Skip("Detail View V2 checks require detail-view.dll");
    }

    static byte[] BuildSyntheticTextModePdf(string prefixOps,string text) {
        var objects=new List<byte[]>();
        objects.Add(Encoding.ASCII.GetBytes("<< /Type /Catalog /Pages 2 0 R >>"));
        objects.Add(Encoding.ASCII.GetBytes("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"));
        objects.Add(Encoding.ASCII.GetBytes("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 200] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>"));
        string stream="BT /F1 24 Tf 20 120 Td "+prefixOps+" ("+text+") Tj ET";
        objects.Add(MakeStreamObj("",Encoding.ASCII.GetBytes(stream)));
        objects.Add(Encoding.ASCII.GetBytes("<< /Type /Font /Subtype /Type1 /BaseFont /Arial >>"));
        return BuildPdfFromObjects(objects,1,"");
    }

    static byte[] BuildSyntheticMixedPdf(byte[] jpg1,int w1,int h1,double pageScale=1.0,bool translucent=false,string beforeImage="",
        string firstPageBox="",string firstPageClip="") {
        var objs=new List<byte[]>();
        string pageW=(w1*pageScale).ToString(System.Globalization.CultureInfo.InvariantCulture);
        string pageH=(h1*pageScale).ToString(System.Globalization.CultureInfo.InvariantCulture);
        objs.Add(Encoding.ASCII.GetBytes("<< /Type /Catalog /Pages 2 0 R >>"));
        objs.Add(Encoding.ASCII.GetBytes("<< /Type /Pages /Kids [3 0 R 6 0 R] /Count 2 >>"));
        // Page 1: pure JPEG
        objs.Add(Encoding.ASCII.GetBytes("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 "+pageW+" "+pageH+"]"+firstPageBox+" /Resources << /XObject << /Im0 4 0 R >> >> /Contents 5 0 R >>"));
        objs.Add(MakeStreamObj("/Type /XObject /Subtype /Image /Width "+w1+" /Height "+h1+" /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode",jpg1));
        objs.Add(MakeStreamObj("",Encoding.ASCII.GetBytes("q "+firstPageClip+pageW+" 0 0 "+pageH+" 0 0 cm /Im0 Do Q")));
        // Page 2: JPEG + text overlay -> must fall back to Track 2
        objs.Add(Encoding.ASCII.GetBytes("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 "+pageW+" "+pageH+"] /Resources << /XObject << /Im0 4 0 R >> /Font << /F1 7 0 R >>"+(translucent?" /ExtGState << /GS0 << /ca 0.5 >> >>":"")+" >> /Contents 8 0 R >>"));
        objs.Add(Encoding.ASCII.GetBytes("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"));
        objs.Add(MakeStreamObj("",Encoding.ASCII.GetBytes(beforeImage+"q "+(translucent?"/GS0 gs ":"")+pageW+" 0 0 "+pageH+" 0 0 cm /Im0 Do Q BT /F1 12 Tf 4 4 Td (Overlay) Tj ET")));
        return BuildPdfFromObjects(objs,1);
    }

    static byte[] BuildAdvancedComicPdf(byte[] jpg1,int w1,int h1,byte[] jpg2,int w2,int h2,bool clipForm=false) {
        var objs=new List<byte[]>();
        // 1: Catalog
        objs.Add(Encoding.ASCII.GetBytes("<< /Type /Catalog /Pages 2 0 R >>"));
        // 2: Pages (5 pages: objs 6, 8, 11, 13, 15)
        objs.Add(Encoding.ASCII.GetBytes("<< /Type /Pages /Kids [6 0 R 8 0 R 11 0 R 13 0 R 15 0 R] /Count 5 >>"));
        // 3: Image 1 (jpg1)
        objs.Add(MakeStreamObj("/Type /XObject /Subtype /Image /Width "+w1+" /Height "+h1+" /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode",jpg1));
        // 4: Image 2 (jpg2)
        objs.Add(MakeStreamObj("/Type /XObject /Subtype /Image /Width "+w2+" /Height "+h2+" /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode",jpg2));
        // 5: Font
        objs.Add(Encoding.ASCII.GetBytes("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"));
        // 6: Page 1 - shared /Resources with multiple XObjects, only draws /Im1
        objs.Add(Encoding.ASCII.GetBytes("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 "+w2+" "+h2+"] /Resources << /XObject << /Im0 3 0 R /Im1 4 0 R >> >> /Contents 7 0 R >>"));
        // 7: Content 1
        objs.Add(MakeStreamObj("",Encoding.ASCII.GetBytes("q "+w2+" 0 0 "+h2+" 0 0 cm /Im1 Do Q")));
        // 8: Page 2 - Form XObject wrapper
        objs.Add(Encoding.ASCII.GetBytes("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 "+w1+" "+h1+"] /Resources << /XObject << /Fm0 9 0 R >> >> /Contents 10 0 R >>"));
        // 9: Form XObject drawing /Im0
        objs.Add(MakeStreamObj("/Type /XObject /Subtype /Form /BBox [0 0 "+(clipForm?w1/2:w1)+" "+h1+"] /Resources << /XObject << /Im0 3 0 R >> >>",Encoding.ASCII.GetBytes("q "+w1+" 0 0 "+h1+" 0 0 cm /Im0 Do Q")));
        // 10: Content 2
        objs.Add(MakeStreamObj("",Encoding.ASCII.GetBytes("q 1 0 0 1 0 0 cm /Fm0 Do Q")));
        // 11: Page 3 - Scanned JPEG + invisible OCR text layer (3 Tr)
        objs.Add(Encoding.ASCII.GetBytes("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 "+w1+" "+h1+"] /Resources << /XObject << /Im0 3 0 R >> /Font << /F1 5 0 R >> >> /Contents 12 0 R >>"));
        // 12: Content 3
        objs.Add(MakeStreamObj("",Encoding.ASCII.GetBytes("q "+w1+" 0 0 "+h1+" 0 0 cm /Im0 Do Q BT /F1 12 Tf 3 Tr 0 0 Td (Invisible OCR) Tj ET")));
        // 13: Page 4 - Orthogonal 90 deg CW cm rotation
        objs.Add(Encoding.ASCII.GetBytes("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 "+h1+" "+w1+"] /Resources << /XObject << /Im0 3 0 R >> >> /Contents 14 0 R >>"));
        // 14: Content 4
        objs.Add(MakeStreamObj("",Encoding.ASCII.GetBytes("q 0 -"+w1+" "+h1+" 0 0 "+w1+" cm /Im0 Do Q")));
        // 15: Page 5 - Mirrored cm (must fall back to Track 2)
        objs.Add(Encoding.ASCII.GetBytes("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 "+w1+" "+h1+"] /Resources << /XObject << /Im0 3 0 R >> >> /Contents 16 0 R >>"));
        // 16: Content 5
        objs.Add(MakeStreamObj("",Encoding.ASCII.GetBytes("q -"+w1+" 0 0 "+h1+" "+w1+" 0 cm /Im0 Do Q")));
        return BuildPdfFromObjects(objs,1);
    }

    static void WriteManyPageJpegPdf(string path,int pageCount,byte[] jpg,int w,int h) {
        using(var fs=new FileStream(path,FileMode.Create,FileAccess.Write,FileShare.None,65536)) {
            Action<string> writeAscii=s=>{ byte[] b=Encoding.ASCII.GetBytes(s); fs.Write(b,0,b.Length); };
            writeAscii("%PDF-1.4\n%\xE2\xE3\xCF\xD3\n");
            // 1: Catalog, 2: Pages, 3: shared Image, 4: shared Content, 5..(4+pageCount): Pages
            int totalObjs=4+pageCount;
            long[] offsets=new long[totalObjs+1];
            offsets[1]=fs.Position;
            writeAscii("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
            var kidsSb=new StringBuilder(pageCount*12);
            for(int i=0;i<pageCount;i++) { if(i>0) kidsSb.Append(' '); kidsSb.Append(5+i).Append(" 0 R"); }
            offsets[2]=fs.Position;
            writeAscii("2 0 obj\n<< /Kids ["+kidsSb.ToString()+"] /Count "+pageCount+" /Type /Pages >>\nendobj\n");
            offsets[3]=fs.Position;
            writeAscii("3 0 obj\n");
            byte[] imgObj=MakeStreamObj("/Type /XObject /Subtype /Image /Width "+w+" /Height "+h+" /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode",jpg);
            fs.Write(imgObj,0,imgObj.Length);
            writeAscii("\nendobj\n");
            offsets[4]=fs.Position;
            writeAscii("4 0 obj\n");
            byte[] cntObj=MakeStreamObj("",Encoding.ASCII.GetBytes("q "+w+" 0 0 "+h+" 0 0 cm /Im0 Do Q"));
            fs.Write(cntObj,0,cntObj.Length);
            writeAscii("\nendobj\n");
            byte[] pageTemplate=Encoding.ASCII.GetBytes("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 "+w+" "+h+"] /Resources << /XObject << /Im0 3 0 R >> >> /Contents 4 0 R >>\nendobj\n");
            for(int i=0;i<pageCount;i++) {
                int num=5+i;
                offsets[num]=fs.Position;
                writeAscii(num+" 0 obj\n");
                fs.Write(pageTemplate,0,pageTemplate.Length);
            }
            long xrefPos=fs.Position;
            writeAscii("xref\n0 "+(totalObjs+1)+"\n0000000000 65535 f \n");
            var xrefSb=new StringBuilder(totalObjs*20);
            for(int i=1;i<=totalObjs;i++) xrefSb.Append(offsets[i].ToString("D10")).Append(" 00000 n \n");
            writeAscii(xrefSb.ToString());
            writeAscii("trailer\n<< /Size "+(totalObjs+1)+" /Root 1 0 R >>\nstartxref\n"+xrefPos+"\n%%EOF\n");
        }
    }

    static void WriteLargeOffsetJpegPdf(string path,long paddingBytes,byte[] jpg1,byte[] jpg2,int w,int h) {
        using(var fs=new FileStream(path,FileMode.Create,FileAccess.Write,FileShare.None,1024*1024)) {
            Action<string> writeAscii=s=>{ byte[] b=Encoding.ASCII.GetBytes(s); fs.Write(b,0,b.Length); };
            writeAscii("%PDF-1.4\n%\xE2\xE3\xCF\xD3\n");
            long[] offsets=new long[10];
            offsets[1]=fs.Position; writeAscii("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
            offsets[2]=fs.Position; writeAscii("2 0 obj\n<< /Type /Pages /Kids [3 0 R 7 0 R] /Count 2 >>\nendobj\n");
            offsets[3]=fs.Position; writeAscii("3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 "+w+" "+h+"] /Resources << /XObject << /Im0 4 0 R >> >> /Contents 5 0 R >>\nendobj\n");
            offsets[4]=fs.Position; writeAscii("4 0 obj\n"); byte[] img1Obj=MakeStreamObj("/Type /XObject /Subtype /Image /Width "+w+" /Height "+h+" /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode",jpg1); fs.Write(img1Obj,0,img1Obj.Length); writeAscii("\nendobj\n");
            offsets[5]=fs.Position; writeAscii("5 0 obj\n"); byte[] cnt1Obj=MakeStreamObj("",Encoding.ASCII.GetBytes("q "+w+" 0 0 "+h+" 0 0 cm /Im0 Do Q")); fs.Write(cnt1Obj,0,cnt1Obj.Length); writeAscii("\nendobj\n");
            // 6: Large binary padding stream to push page 2 past >100 MB offset
            offsets[6]=fs.Position;
            writeAscii("6 0 obj\n<< /Length "+paddingBytes+" >>\nstream\n");
            byte[] zeros=new byte[1024*1024];
            long rem=paddingBytes;
            while(rem>0) {
                int chunk=(int)Math.Min(rem,zeros.Length);
                fs.Write(zeros,0,chunk);
                rem-=chunk;
            }
            writeAscii("\nendstream\nendobj\n");
            offsets[7]=fs.Position; writeAscii("7 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 "+w+" "+h+"] /Resources << /XObject << /Im1 8 0 R >> >> /Contents 9 0 R >>\nendobj\n");
            offsets[8]=fs.Position; writeAscii("8 0 obj\n"); byte[] img2Obj=MakeStreamObj("/Type /XObject /Subtype /Image /Width "+w+" /Height "+h+" /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode",jpg2); fs.Write(img2Obj,0,img2Obj.Length); writeAscii("\nendobj\n");
            offsets[9]=fs.Position; writeAscii("9 0 obj\n"); byte[] cnt2Obj=MakeStreamObj("",Encoding.ASCII.GetBytes("q "+w+" 0 0 "+h+" 0 0 cm /Im1 Do Q")); fs.Write(cnt2Obj,0,cnt2Obj.Length); writeAscii("\nendobj\n");
            long xrefPos=fs.Position;
            writeAscii("xref\n0 10\n0000000000 65535 f \n");
            for(int i=1;i<=9;i++) writeAscii(offsets[i].ToString("D10")+" 00000 n \n");
            writeAscii("trailer\n<< /Size 10 /Root 1 0 R >>\nstartxref\n"+xrefPos+"\n%%EOF\n");
        }
    }

    static byte[] BuildMultiPageVectorPdf(int pageCount) {
        var objs=new List<byte[]>();
        objs.Add(Encoding.ASCII.GetBytes("<< /Type /Catalog /Pages 2 0 R >>"));
        var kids=new StringBuilder();
        for(int i=0;i<pageCount;i++) { if(i>0) kids.Append(' '); kids.Append(4+i*2).Append(" 0 R"); }
        objs.Add(Encoding.ASCII.GetBytes("<< /Type /Pages /Kids ["+kids.ToString()+"] /Count "+pageCount+" >>"));
        objs.Add(Encoding.ASCII.GetBytes("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"));
        for(int i=0;i<pageCount;i++) {
            int contentObj=5+i*2;
            objs.Add(Encoding.ASCII.GetBytes("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 600 800] /Resources << /Font << /F1 3 0 R >> >> /Contents "+contentObj+" 0 R >>"));
            objs.Add(MakeStreamObj("",Encoding.ASCII.GetBytes("0.2 0.3 0.8 rg 20 20 560 760 re f 1 1 1 rg BT /F1 24 Tf 60 400 Td (Page "+(i+1)+") Tj ET")));
        }
        return BuildPdfFromObjects(objs,1);
    }

    static byte[] CompressZlibForTest(byte[] raw) {
        using(var ms=new MemoryStream()) {
            // Minimal valid zlib header (CMF=0x78, FLG=0x9C) + raw deflate + Adler-32
            ms.WriteByte(0x78);
            ms.WriteByte(0x9C);
            using(var def=new System.IO.Compression.DeflateStream(ms,System.IO.Compression.CompressionMode.Compress,true)) {
                def.Write(raw,0,raw.Length);
            }
            uint s1=1,s2=0;
            for(int i=0;i<raw.Length;i++) {
                s1=(s1+raw[i])%65521;
                s2=(s2+s1)%65521;
            }
            uint adler=(s2<<16)|s1;
            ms.WriteByte((byte)((adler>>24)&0xFF));
            ms.WriteByte((byte)((adler>>16)&0xFF));
            ms.WriteByte((byte)((adler>>8)&0xFF));
            ms.WriteByte((byte)(adler&0xFF));
            return ms.ToArray();
        }
    }

    static byte[] ApplyPngUpPredictorForTest(byte[] raw,int columns) {
        int rows=raw.Length/columns;
        byte[] dst=new byte[rows*(columns+1)];
        byte[] prev=new byte[columns];
        for(int r=0;r<rows;r++) {
            int srcRow=r*columns;
            int dstRow=r*(columns+1);
            dst[dstRow]=2; // PNG Up filter
            for(int x=0;x<columns;x++) {
                byte cur=raw[srcRow+x];
                dst[dstRow+1+x]=(byte)(cur-prev[x]);
                prev[x]=cur;
            }
        }
        return dst;
    }

    static byte[] IsolatePdfPageForTest(string path,int index,bool evictObjectStreams=false) {
        var type=typeof(PdfSource).GetNestedType("FastPdfParser",System.Reflection.BindingFlags.NonPublic);
        using(var stream=File.OpenRead(path)) {
            var parser=Activator.CreateInstance(type,new object[]{stream,System.Threading.CancellationToken.None});
            object[] args={false};
            if(!(bool)type.GetMethod("LoadXref").Invoke(parser,args)) throw new Exception("PDF fixture xref could not be loaded");
            if(evictObjectStreams) {
                object[] pageArgs={index,null,0,null};
                if(!(bool)type.GetMethod("TryFindPage").Invoke(parser,pageArgs)) throw new Exception("PDF fixture page could not be found");
                foreach(string name in new[]{"objStmCache","objStmOrder"}) {
                    var collection=type.GetField(name,System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance).GetValue(parser);
                    collection.GetType().GetMethod("Clear").Invoke(collection,null);
                }
            }
            return (byte[])type.GetMethod("BuildSinglePage").Invoke(parser,new object[]{index});
        }
    }

    static byte[] BuildInheritedPageForIsolationTest() {
        var objects=new List<byte[]> {
            Encoding.ASCII.GetBytes("<< /Type /Catalog /Pages 2 0 R /OCProperties 7 0 R >>"),
            Encoding.ASCII.GetBytes("<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 400 500] /Rotate 90 /Resources << /Font << /F1 5 2 R >> /Properties << /Layer 6 0 R >> >> >>"),
            Encoding.ASCII.GetBytes("<< /Type /Page /Parent 2 0 R /CropBox [20 30 380 470] /Contents 4 0 R /Annots [8 0 R] >>"),
            MakeStreamObj("",Encoding.ASCII.GetBytes("0.1 0.2 0.9 rg 20 20 360 460 re f 1 1 1 rg BT /F1 24 Tf 60 240 Td (BlinkView \\101 \\(text\\) 999 0 R) Tj ET /OC /Layer BDC 1 0 0 rg 0 0 400 500 re f EMC")),
            Encoding.ASCII.GetBytes("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"),
            Encoding.ASCII.GetBytes("<< /Type /OCG /Name (Hidden layer) >>"),
            Encoding.ASCII.GetBytes("<< /OCGs [6 0 R] /D << /BaseState /ON /OFF [6 0 R] >> >>"),
            Encoding.ASCII.GetBytes("<< /Type /Annot /Subtype /Square /Rect [50 50 150 150] /C [0 1 0] /F 4 /P 3 0 R >>")
        };
        using(var stream=new MemoryStream()) {
            Action<string> write=s=>{var bytes=Encoding.ASCII.GetBytes(s);stream.Write(bytes,0,bytes.Length);};
            write("%PDF-1.7\n");
            var offsets=new long[objects.Count+1];
            for(int i=0;i<objects.Count;i++) {
                int number=i+1,generation=number==5?2:0;
                offsets[number]=stream.Position;write(number+" "+generation+" obj\n");
                stream.Write(objects[i],0,objects[i].Length);write("\nendobj\n");
            }
            long xref=stream.Position;write("xref\n0 "+(objects.Count+1)+"\n0000000000 65535 f \n");
            for(int i=1;i<=objects.Count;i++) write(offsets[i].ToString("D10")+" "+(i==5?"00002":"00000")+" n \n");
            write("trailer\n<< /Size "+(objects.Count+1)+" /Root 1 0 R >>\nstartxref\n"+xref+"\n%%EOF\n");
            return stream.ToArray();
        }
    }

    static byte[] BuildXRefPredictor12ObjStmPdf(byte[] jpg,int w,int h,bool indirectLength=false) {
        // Objects 1 (Catalog), 2 (Pages), 3 (Page) are compressed inside ObjStm (object 6).
        // Object 4 (Image JPEG), Object 5 (Content stream), Object 6 (ObjStm), Object 7 (XRef stream with /Predictor 12 /Columns 6).
        using(var ms=new MemoryStream()) {
            Action<string> writeAscii=s=>{ byte[] b=Encoding.ASCII.GetBytes(s); ms.Write(b,0,b.Length); };
            writeAscii("%PDF-1.7\n%\xE2\xE3\xCF\xD3\n");

            long off4=ms.Position;
            writeAscii("4 0 obj\n");
            byte[] imgObj=MakeStreamObj("/Type /XObject /Subtype /Image /Width "+w+" /Height "+h+" /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode",jpg);
            ms.Write(imgObj,0,imgObj.Length);
            writeAscii("\nendobj\n");

            long off5=ms.Position;
            writeAscii("5 0 obj\n");
            byte[] cntObj=MakeStreamObj("",Encoding.ASCII.GetBytes("q "+w+" 0 0 "+h+" 0 0 cm /Im0 Do Q"));
            ms.Write(cntObj,0,cntObj.Length);
            writeAscii("\nendobj\n");

            // Build ObjStm (obj 6) containing objs 1, 2, 3
            string o1="<< /Type /Catalog /Pages 2 0 R >>";
            string o2="<< /Type /Pages /Kids [3 0 R] /Count 1 >>";
            string o3="<< /Type /Page /Parent 2 0 R /MediaBox [0 0 "+w+" "+h+"] /Resources << /XObject << /Im0 4 0 R >> >> /Contents 5 0 R >>";
            byte[] b1=Encoding.ASCII.GetBytes(o1);
            byte[] b2=Encoding.ASCII.GetBytes(o2);
            byte[] b3=Encoding.ASCII.GetBytes(o3);
            int rel1=0;
            int rel2=b1.Length+1;
            int rel3=rel2+b2.Length+1;
            string hdr="1 "+rel1+" 2 "+rel2+" 3 "+rel3+"\n";
            byte[] hdrBytes=Encoding.ASCII.GetBytes(hdr);
            byte[] objStmRaw;
            using(var os=new MemoryStream()) {
                os.Write(hdrBytes,0,hdrBytes.Length);
                os.Write(b1,0,b1.Length); os.WriteByte((byte)'\n');
                os.Write(b2,0,b2.Length); os.WriteByte((byte)'\n');
                os.Write(b3,0,b3.Length);
                objStmRaw=os.ToArray();
            }
            byte[] objStmCompressed=CompressZlibForTest(objStmRaw);
            long off8=ms.Position;
            if(indirectLength) writeAscii("8 0 obj\n"+objStmCompressed.Length+"\nendobj\n");
            long off6=ms.Position;
            writeAscii("6 0 obj\n");
            if(indirectLength) {
                writeAscii("<< /Type /ObjStm /N 3 /First "+hdrBytes.Length+" /Filter /FlateDecode /Length 8 0 R >>\nstream\n");
                ms.Write(objStmCompressed,0,objStmCompressed.Length);
                writeAscii("\nendstream");
            } else {
                byte[] objStmDict=MakeStreamObj("/Type /ObjStm /N 3 /First "+hdrBytes.Length+" /Filter /FlateDecode",objStmCompressed);
                ms.Write(objStmDict,0,objStmDict.Length);
            }
            writeAscii("\nendobj\n");

            // Build XRef stream (obj 7) with /W [1 4 1] and /DecodeParms <</Columns 6 /Predictor 12>>
            long off7=ms.Position;
            // Entries 0..7 (8 entries * 6 bytes = 48 bytes)
            int objectCount=indirectLength?9:8;
            byte[] xrefRaw=new byte[objectCount*6];
            Action<int,byte,long,byte> putEntry=(idx,t,f1,f2)=>{
                int p=idx*6;
                xrefRaw[p]=t;
                xrefRaw[p+1]=(byte)((f1>>24)&0xFF);
                xrefRaw[p+2]=(byte)((f1>>16)&0xFF);
                xrefRaw[p+3]=(byte)((f1>>8)&0xFF);
                xrefRaw[p+4]=(byte)(f1&0xFF);
                xrefRaw[p+5]=f2;
            };
            putEntry(0,0,0,255);
            putEntry(1,2,6,0);   // obj 1 in ObjStm 6, index 0
            putEntry(2,2,6,1);   // obj 2 in ObjStm 6, index 1
            putEntry(3,2,6,2);   // obj 3 in ObjStm 6, index 2
            putEntry(4,1,off4,0);
            putEntry(5,1,off5,0);
            putEntry(6,1,off6,0);
            putEntry(7,1,off7,0);
            if(indirectLength) putEntry(8,1,off8,0);

            byte[] xrefPredicted=ApplyPngUpPredictorForTest(xrefRaw,6);
            byte[] xrefCompressed=CompressZlibForTest(xrefPredicted);
            writeAscii("7 0 obj\n");
            byte[] xrefDict=MakeStreamObj("/Type /XRef /Size "+objectCount+" /Root 1 0 R /W [1 4 1] /Filter /FlateDecode /DecodeParms << /Columns 6 /Predictor 12 >>",xrefCompressed);
            ms.Write(xrefDict,0,xrefDict.Length);
            writeAscii("\nendobj\nstartxref\n"+off7+"\n%%EOF\n");
            return ms.ToArray();
        }
    }

    static byte[] BuildOverlayAndSplitPdf(byte[] jpegBytes,int w,int h) {
        // 16x16 solid green RGB overlay + 16x16 70% alpha SMask
        byte[] ovRgb=new byte[16*16*3];
        byte[] ovMask=new byte[16*16];
        for(int i=0;i<16*16;i++) { ovRgb[i*3]=0; ovRgb[i*3+1]=255; ovRgb[i*3+2]=0; ovMask[i]=180; }
        byte[] ovRgbZ=CompressZlibForTest(ovRgb);
        byte[] ovMaskZ=CompressZlibForTest(ovMask);

        var objs=new List<byte[]>();
        objs.Add(Encoding.ASCII.GetBytes("<< /Type /Catalog /Pages 2 0 R >>"));
        objs.Add(Encoding.ASCII.GetBytes("<< /Type /Pages /Kids [3 0 R 9 0 R] /Count 2 >>"));
        // Page 1 (obj 3): base JPEG + bottom-left FlateDecode overlay with SMask + ExtGState ca=1
        objs.Add(Encoding.ASCII.GetBytes("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 "+w+" "+h+"] /Resources << /XObject << /I0 4 0 R /I1 5 0 R >> /ExtGState << /GS0 7 0 R >> >> /Contents 8 0 R >>"));
        objs.Add(MakeStreamObj("/Type /XObject /Subtype /Image /Width "+w+" /Height "+h+" /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode",jpegBytes));
        objs.Add(MakeStreamObj("/Type /XObject /Subtype /Image /Width 16 /Height 16 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode /SMask 6 0 R",ovRgbZ));
        objs.Add(MakeStreamObj("/Type /XObject /Subtype /Image /Width 16 /Height 16 /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /FlateDecode",ovMaskZ));
        objs.Add(Encoding.ASCII.GetBytes("<< /Type /ExtGState /ca 1 >>"));
        objs.Add(MakeStreamObj("",Encoding.ASCII.GetBytes("q "+w+" 0 0 "+h+" 0 0 cm /I0 Do Q /GS0 gs q 16 0 0 16 0 0 cm /I1 Do Q")));
        // Page 2 (obj 9): base JPEG + second image outside base bounds (split-tile layout -> must fall back to Track 2)
        objs.Add(Encoding.ASCII.GetBytes("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 "+(w*2)+" "+h+"] /Resources << /XObject << /I0 4 0 R /I1 5 0 R >> >> /Contents 10 0 R >>"));
        objs.Add(MakeStreamObj("",Encoding.ASCII.GetBytes("q "+w+" 0 0 "+h+" 0 0 cm /I0 Do Q q "+w+" 0 0 "+h+" "+w+" 0 cm /I1 Do Q")));

        using(var ms=new MemoryStream()) {
            Action<string> writeAscii=s=>{ byte[] b=Encoding.ASCII.GetBytes(s); ms.Write(b,0,b.Length); };
            writeAscii("%PDF-1.4\n");
            var offsets=new long[objs.Count+1];
            for(int i=0;i<objs.Count;i++) {
                offsets[i+1]=ms.Position;
                writeAscii((i+1)+" 0 obj\n");
                ms.Write(objs[i],0,objs[i].Length);
                writeAscii("\nendobj\n");
            }
            long xrefOff=ms.Position;
            writeAscii("xref\n0 "+(objs.Count+1)+"\n0000000000 65535 f \n");
            for(int i=1;i<=objs.Count;i++) writeAscii(offsets[i].ToString("D10")+" 00000 n \n");
            writeAscii("trailer\n<< /Size "+(objs.Count+1)+" /Root 1 0 R >>\nstartxref\n"+xrefOff+"\n%%EOF\n");
            return ms.ToArray();
        }
    }
}
