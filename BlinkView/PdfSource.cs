using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BlinkView {
 static class PdfSource {
  public const long MaxEntryBytes=512L*1024*1024;
  internal const int MinPageRenderWidth=512, MaxPageRenderWidth=8192, ReadingPreviewEdge=2560;
  internal const int DefaultTextPageWidth=1819;
  internal const int MaxReadingRasterPixels=32000000;
  internal const int MaxDirectRasterSide=8192;

  internal struct RasterViewport {
   public readonly int Width,Height;
   public readonly long PixelLimit,FixedTextPagePixelLimit,StripBaseBytes;
   public readonly double ReadingScale,WidthReference;
   public readonly int SkimWidth;
   public RasterViewport(int width,int height,long pixelLimit=0,long fixedTextPagePixelLimit=0,double readingScale=1,long stripBaseBytes=0,double widthReference=0,int skimWidth=0) {
    SkimWidth=skimWidth;
    Width=width;Height=height;PixelLimit=pixelLimit;FixedTextPagePixelLimit=fixedTextPagePixelLimit;
    ReadingScale=readingScale;StripBaseBytes=stripBaseBytes;WidthReference=widthReference;
   }
   public bool TryReadingSize(int edge,int baseWidth,int baseHeight,double aspect,long rendererLimit,out int width,out int height,bool text=true) {
    width=baseWidth;height=baseHeight;
    if(edge<ReadingPreviewEdge||FixedTextPagePixelLimit<=0||ReadingScale<=0||baseWidth<=0||baseHeight<=0)return false;
    double pageWidth=baseWidth;
    if(ReadingScale>1) {
     // Long pages keep the existing overview plus viewport tiles. Match the
     // strip layout's rounded logical page, including the last row.
     if(aspect>=TallImagePolicy.LongImageAspectRatioThreshold||aspect*TallImagePolicy.LongImageAspectRatioThreshold<=1)return false;
     aspect=baseHeight/(double)baseWidth;
     if(WidthReference>0&&Math.Abs(pageWidth-WidthReference)*10>WidthReference)pageWidth=WidthReference;
     rendererLimit=Math.Min(rendererLimit,MaxReadingRasterPixels);
    }
    double w=Math.Round(pageWidth*ReadingScale);
    // Preserve the layout and zoom reference. Only shrink a text raster that
    // can later supply a viewport directly from the same document.
    if(text&&SkimWidth>0&&aspect<TallImagePolicy.LongImageAspectRatioThreshold&&
       aspect*TallImagePolicy.LongImageAspectRatioThreshold>1)w=Math.Min(w,SkimWidth);
    double h=Math.Round(w*aspect);
    if(w<1||h<1||Math.Max(w,h)>MaxDirectRasterSide||w*h>Math.Min(FixedTextPagePixelLimit,rendererLimit))return false;
    width=(int)w;height=(int)h;return true;
   }
  }
  public const long MaxTemporaryBytes=2L*1024*1024*1024;
  public const int MaxPages=100000;
  const int MaxDecompressBytes=16*1024*1024;
  const int MaxOpenDocs=4;
  const long IsolatePageThreshold=512L*1024*1024;
  const int MaxIsolatedPageBytes=128*1024*1024;

  public enum RenderPriority { Preload=0, Visible=1, Foreground=2 }

  public sealed class PriorityScope : IDisposable {
   [ThreadStatic] static int currentPriority;
   [ThreadStatic] static bool hasPriority;
   [ThreadStatic] static Func<bool> promotion;
   readonly int prevPriority;
   readonly bool prevHas;
   readonly Func<bool> prevPromotion;
   public PriorityScope(RenderPriority priority,Func<bool> promoted=null) {
    prevPriority=currentPriority;
    prevHas=hasPriority;
    prevPromotion=promotion;
    currentPriority=(int)priority;
    hasPriority=true;
    promotion=promoted;
   }
   public void Dispose() {
    currentPriority=prevPriority;
    hasPriority=prevHas;
    promotion=prevPromotion;
   }
   public static RenderPriority Current {
    get { return !hasPriority||(promotion!=null&&promotion())?RenderPriority.Foreground:(RenderPriority)currentPriority; }
   }
  }

  public sealed class OverlaySpec {
   public int ImageObjNum;
   public long StreamOffset;
   public long StreamLength;
   public int Width;
   public int Height;
   public int Components; // 1 = Gray, 3 = RGB
   public string Filter;
   public int Predictor,PredCols,PredColors,PredBpc;
   public bool HasSMask;
   public long SMaskOffset;
   public long SMaskLength;
   public int SMaskWidth;
   public int SMaskHeight;
   public string SMaskFilter;
   public int SMaskPredictor,SMaskPredCols,SMaskPredColors,SMaskPredBpc;
   public double NormX0,NormY0,NormX1,NormY1; // top-down normalized coordinates in unrotated base image space
   public double FillAlpha;
  }

  public sealed class DecodedOverlay {
   public int Width;
   public int Height;
   public byte[] Bgra; // straight alpha B,G,R,A
  }

  public sealed class OverlayPlacement {
   public DecodedOverlay Image;
   public double NormX0,NormY0,NormX1,NormY1;
   public double FillAlpha;
  }

  public sealed class PageInfo {
   public int PageIndex;      // 0-based
   public string EntryName;   // e.g. "0001.jpg" (Track 1) or "0001.png" (Track 2)
   public volatile bool Inspected; // true once Track 1 inspection has completed
   public bool IsFastJpeg;    // Track 1: pure lossless embedded JPEG (or JPEG + cached overlays)
   public long JpegOffset;    // byte offset in PDF file
   public long JpegLength;    // byte length in PDF file
   public int Rotation;       // 0, 90, 180, 270
   public int RasterWidth, RasterHeight; // Track 2 sizing hint; never substitutes for rendering page content
   public int NativeImageWidth; // width of an opaque image verified to cover the page, in display orientation
   public int NativeTextImage; // validated opaque, full-page JPEG followed only by normal text
   public OverlaySpec[] Overlays; // null for pure Track 1A, non-empty for Track 1B
  }

  sealed class PdfCatalog {
   public bool NativePageCount;
   public string Identity;
   public long FileLength;
   public long FileTicks;
   public FileStamp Physical;
   public PageInfo[] Pages;
   public Dictionary<string,PageInfo> ByName;
   public bool IsEncrypted;
   public readonly object InspectLock=new object();
   public Dictionary<int,XrefEntry> Xref;
   public PdfDict Trailer;
   public Dictionary<int,object> SharedObjCache;
   public Dictionary<int,Dictionary<int,byte[]>> SharedObjStmCache;
   public Queue<int> SharedObjStmOrder;
  }

  sealed class CachedOverlay {
   public Tuple<string,int> Key;
   public DecodedOverlay Image;
  }

  sealed class CacheEntry {
   public string File;
   public long Size;
   public long Used;
   public int Leases;
  }

  sealed class OpenDocHandle : IDisposable {
   public int Pins;
   public bool Retired;
   public string Key;
   public string Path;
   public object WinRtDoc;
   public object WinRtStream;
   public readonly object RenderGate=new object();
   public bool RenderBusy;
   public int HighWaiters;
   public int MediumWaiters;
   public int ActivePriority;
   public CancellationTokenSource PreemptCts;
   public long Used;
   public void Dispose() {
    var d=WinRtDoc as IDisposable;
    WinRtDoc=null;
    if(d!=null) { try { d.Dispose(); } catch {} }
    var s=WinRtStream as IDisposable;
    WinRtStream=null;
    if(s!=null) { try { s.Dispose(); } catch {} }
   }
  }

  static readonly object gate=new object();
  const long OverlayCacheLimit=128L<<20;
  static readonly object overlayCacheGate=new object();
  static readonly Dictionary<Tuple<string,int>,LinkedListNode<CachedOverlay>> overlayCache=
   new Dictionary<Tuple<string,int>,LinkedListNode<CachedOverlay>>();
  static readonly LinkedList<CachedOverlay> overlayCacheLru=new LinkedList<CachedOverlay>();
  static long overlayCacheBytes,overlayCacheFootprint,overlayCacheBudget=OverlayCacheLimit;
  static int overlayCacheGeneration;
  internal static long OverlayFootprint {get {lock(overlayCacheGate)return overlayCacheFootprint;}}
  static long OverlayCost(Tuple<string,int> key,long pixels) {return pixels+256+2L*key.Item1.Length;}
  internal static long OverlayCacheBytes {get {lock(overlayCacheGate)return overlayCacheBytes;}}
  static readonly MetadataCache<PdfCatalog> catalogs=new MetadataCache<PdfCatalog>(128,StringComparer.OrdinalIgnoreCase);
  sealed class CatalogLock {public int Users;}
  static readonly Dictionary<string,CatalogLock> catalogLocks=new Dictionary<string,CatalogLock>(StringComparer.OrdinalIgnoreCase);
  static readonly Dictionary<string,CacheEntry> cache=new Dictionary<string,CacheEntry>(StringComparer.Ordinal);
  static long openGeneration;
  static bool openClosed;
  static readonly Dictionary<string,OpenDocHandle> openDocs=new Dictionary<string,OpenDocHandle>(StringComparer.Ordinal);
  static string root;
  static FileStream rootLock;
  static long reserved,ticks;
  static long lastForegroundTicks;
  static readonly long PreloadTrack2CooldownTicks=(long)(Stopwatch.Frequency*0.15);

  // The optional plug-in supplies a complete, immutable pixel transform.
  public static volatile Action<byte[]> ReadingTheme;
  public static volatile int ThemeScope;

  public static Action<byte[]> ThemeForPage(bool isDocumentPage) {
   return isDocumentPage||ThemeScope==1?ReadingTheme:null;
  }

  public static BitmapSource ApplyReadingTheme(BitmapSource src,Action<byte[]> theme) {
   if(src==null||theme==null)return src;
   BitmapSource input=src;
   if(input.Format==PixelFormats.Pbgra32) {
    // Convert premultiplied alpha to straight BGRA so RGB LUT/invert never violates R,G,B <= A.
    input=new FormatConvertedBitmap(input,PixelFormats.Bgra32,null,0);
   } else if(input.Format!=PixelFormats.Bgr32 && input.Format!=PixelFormats.Bgra32) {
    input=new FormatConvertedBitmap(input,PixelFormats.Bgr32,null,0);
   }
   int w=input.PixelWidth,h=input.PixelHeight;
   if(w<=0 || h<=0 || (long)w*h*4>Int32.MaxValue) return src;
   int stride=checked(w*4);
   byte[] buf=new byte[checked(stride*h)];
   input.CopyPixels(buf,stride,0);
   theme(buf);
   double dpiX=input.DpiX>0?input.DpiX:96;
   double dpiY=input.DpiY>0?input.DpiY:96;
   BitmapSource result=BitmapSource.Create(w,h,dpiX,dpiY,input.Format,null,buf,stride);
   if(result.CanFreeze && !result.IsFrozen) result.Freeze();
   return result;
  }

  static void MarkForegroundActivity() {
   if(PriorityScope.Current!=RenderPriority.Preload) {
    Interlocked.Exchange(ref lastForegroundTicks,Stopwatch.GetTimestamp());
   }
  }

  public static bool Supports(string path) {
   return !String.IsNullOrEmpty(path) && path.EndsWith(".pdf",StringComparison.OrdinalIgnoreCase);
  }

  public static bool Split(string path,out string pdfPath,out string entry) {
   pdfPath=entry=null;
   if(String.IsNullOrEmpty(path)) return false;
   for(int i=0;i<path.Length;i++) {
    if(path[i]=='\\'||path[i]=='/') {
     string candidate=path.Substring(0,i);
     if(Supports(candidate) && !Directory.Exists(candidate)) {
      pdfPath=candidate;
      entry=path.Substring(i+1).Replace('\\','/');
      return true;
     }
    }
   }
   return false;
  }

  public static bool IsEntry(string path) {
   string p,e;
   return Split(path,out p,out e);
  }

  public static string[] Read(string path,CancellationToken token,bool interactive=true) {
   bool ignored;
   return ReadBook(path,token,interactive,false,out ignored);
  }

  internal static string[] ReadBook(string path,CancellationToken token,bool interactive,bool classify,out bool imageBook) {
   using(var scope=new ArchiveScope(interactive && ArchiveScope.Interactive,token)) {
    token.ThrowIfCancellationRequested();
    string full=Path.GetFullPath(path);
    var cat=GetCatalog(full,token,true);
    imageBook=classify&&cat.Pages.Length>1;
    var result=new string[cat.Pages.Length];
    for(int i=0;i<cat.Pages.Length;i++) {
     var page=cat.Pages[i];
     // Cover-only and page-count-only catalogs have no proof for the rest of the book.
     if(imageBook&&(!page.Inspected||(!page.IsFastJpeg&&page.NativeImageWidth==0)))imageBook=false;
     result[i]=full+Path.DirectorySeparatorChar+page.EntryName;
    }
    return result;
   }
  }

  public static bool Exists(string path) {
   string pdfPath,entry;
   if(!Split(path,out pdfPath,out entry)) return File.Exists(path);
   try {
    var cat=GetCatalog(Path.GetFullPath(pdfPath),ArchiveScope.Token);
    return cat.ByName.ContainsKey(entry);
   } catch(ArchivePasswordException) {
    return File.Exists(pdfPath);
   } catch {
    return false;
   }
  }

  public static long? Size(string path) {
   string pdfPath,entry;
   if(!Split(path,out pdfPath,out entry)) {
    try { return new FileInfo(path).Length; } catch { return null; }
   }
   try {
    string full=Path.GetFullPath(pdfPath);
    var cat=GetCatalog(full,ArchiveScope.Token);
    PageInfo p;
    if(!cat.ByName.TryGetValue(entry,out p)) return null;
    EnsurePageInspected(full,cat,p,ArchiveScope.Token);
    return p.IsFastJpeg?(long?)p.JpegLength:null;
   } catch {
    return null;
   }
  }

  public static bool TryInspectEntry(string path,out bool isFastJpeg,out int rotation) {
   isFastJpeg=false;
   rotation=0;
   string pdfPath,entry;
   if(!Split(path,out pdfPath,out entry)) return false;
   try {
    string full=Path.GetFullPath(pdfPath);
    var cat=GetCatalog(full,ArchiveScope.Token);
    PageInfo p;
    if(!cat.ByName.TryGetValue(entry,out p)) return false;
    EnsurePageInspected(full,cat,p,ArchiveScope.Token);
    isFastJpeg=p.IsFastJpeg;
    rotation=p.Rotation;
    return true;
   } catch {
    return false;
   }
  }

  public static bool TryExtractFastJpeg(string path,out byte[] jpegBytes,out int rotation) {
   OverlayPlacement[] overlays;
   if(!TryExtractFastJpegWithOverlays(path,out jpegBytes,out rotation,out overlays)) return false;
   if(overlays!=null && overlays.Length>0) {
    jpegBytes=null;
    rotation=0;
    return false;
   }
   return true;
  }

  public static bool TryExtractFastJpegWithOverlays(string path,out byte[] jpegBytes,out int rotation,out OverlayPlacement[] overlays) {
   jpegBytes=null;
   rotation=0;
   overlays=null;
   string pdfPath,entry;
   if(!Split(path,out pdfPath,out entry)) return false;
   ArchiveScope.Token.ThrowIfCancellationRequested();
   MarkForegroundActivity();
   string full=Path.GetFullPath(pdfPath);
   var cat=GetCatalog(full,ArchiveScope.Token,true);
   PageInfo page;
   if(!cat.ByName.TryGetValue(entry,out page)) return false;
   EnsurePageInspected(full,cat,page,ArchiveScope.Token);
   if(!page.IsFastJpeg) return false;
   if(page.Overlays!=null && page.Overlays.Length>0) {
    var list=new OverlayPlacement[page.Overlays.Length];
    for(int i=0;i<page.Overlays.Length;i++) {
     var spec=page.Overlays[i];
     var decoded=GetOrDecodeOverlay(full,cat,spec,ArchiveScope.Token);
     if(decoded==null) return false;
     list[i]=new OverlayPlacement {
      Image=decoded,
      NormX0=spec.NormX0, NormY0=spec.NormY0,
      NormX1=spec.NormX1, NormY1=spec.NormY1,
      FillAlpha=spec.FillAlpha
     };
    }
    overlays=list;
   }
   jpegBytes=ExtractRawJpeg(full,page,ArchiveScope.Token);
   rotation=page.Rotation;
   return true;
  }

  static DecodedOverlay GetOrDecodeOverlay(string fullPath,PdfCatalog cat,OverlaySpec spec,CancellationToken token) {
   if(spec==null) return null;
   token.ThrowIfCancellationRequested();
   if(spec.ImageObjNum<=0)return DecodeOverlayFromFile(fullPath,spec,token);
   // The identity changes on every catalog rebuild. Cache entries
   // retain pixels without keeping the document catalog or open handle alive.
   var key=Tuple.Create(cat.Identity,spec.ImageObjNum);
   int generation;
   lock(overlayCacheGate) {
    var cached=TouchOverlay(key);
    if(cached!=null)return cached;
    generation=overlayCacheGeneration;
   }
   DecodedOverlay decoded=DecodeOverlayFromFile(fullPath,spec,token);
   if(decoded==null) return null;
   token.ThrowIfCancellationRequested();
   lock(overlayCacheGate) {
    var cached=TouchOverlay(key);
    if(cached!=null)return cached;
    long bytes=decoded.Bgra.LongLength;
    long cost=OverlayCost(key,bytes);
    if(generation==overlayCacheGeneration&&cost<=overlayCacheBudget) {
     TrimOverlayCache(overlayCacheBudget-cost);
     overlayCache.Add(key,overlayCacheLru.AddLast(new CachedOverlay {Key=key,Image=decoded}));
     overlayCacheBytes+=bytes;overlayCacheFootprint+=cost;
    }
   }
   return decoded;
  }

  // Caller holds overlayCacheGate.
  static DecodedOverlay TouchOverlay(Tuple<string,int> key) {
   LinkedListNode<CachedOverlay> node;
   if(!overlayCache.TryGetValue(key,out node))return null;
   overlayCacheLru.Remove(node);
   overlayCacheLru.AddLast(node);
   return node.Value.Image;
  }

  static void TrimOverlayCache(long bytes) {
   while(overlayCacheFootprint>bytes) {
    var entry=overlayCacheLru.First.Value;
    overlayCacheLru.RemoveFirst();
    overlayCache.Remove(entry.Key);
    overlayCacheBytes-=entry.Image.Bgra.LongLength;
    overlayCacheFootprint-=OverlayCost(entry.Key,entry.Image.Bgra.LongLength);
   }
  }

  static long overlayAllowance=OverlayCacheLimit;
  static int overlayPressure;
  internal static void SetOverlayAllowance(long allowance) {
   lock(overlayCacheGate) {overlayAllowance=allowance;SetOverlayCachePressure(overlayPressure);}
  }
  internal static void SetOverlayCachePressure(int level) {
   lock(overlayCacheGate) {
    overlayPressure=level;
    long budget=level>0?0:overlayAllowance;
    if(budget==overlayCacheBudget)return;
    overlayCacheBudget=budget;
    TrimOverlayCache(budget);
   }
  }

  static DecodedOverlay DecodeOverlayFromFile(string fullPath,OverlaySpec spec,CancellationToken token) {
   try {
    byte[] rawImg=ReadFileSlice(fullPath,spec.StreamOffset,spec.StreamLength,MaxDecompressBytes,token);
    if(rawImg==null) return null;

    byte[] maskPixels=null;
    int mw=spec.Width,mh=spec.Height;
    if(spec.HasSMask) {
     byte[] rawMask=ReadFileSlice(fullPath,spec.SMaskOffset,spec.SMaskLength,MaxDecompressBytes,token);
     if(rawMask==null) return null;
     maskPixels=DecodeSimpleStreamBytes(rawMask,spec.SMaskFilter,spec.SMaskPredictor,spec.SMaskPredCols,spec.SMaskPredColors,spec.SMaskPredBpc);
     mw=spec.SMaskWidth; mh=spec.SMaskHeight;
     if(maskPixels==null || mw<=0 || mh<=0 || maskPixels.Length<(long)mw*mh) return null;
    }

    int w=spec.Width,h=spec.Height;
    byte[] bgra;
    if(spec.Filter=="DCTDecode" || spec.Filter=="DCT") {
     using(var ms=new MemoryStream(rawImg,false)) {
      var dec=BitmapDecoder.Create(ms,BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.OnLoad);
      BitmapSource frame=dec.Frames[0];
      if(frame.Format!=PixelFormats.Bgr32) frame=new FormatConvertedBitmap(frame,PixelFormats.Bgr32,null,0);
      w=frame.PixelWidth; h=frame.PixelHeight;
      if(w<=0 || h<=0 || w>2048 || h>2048) return null;
      bgra=new byte[w*h*4];
      frame.CopyPixels(bgra,w*4,0);
     }
     bool sameMask=maskPixels!=null && mw==w && mh==h;
     for(int y=0;y<h;y++) {
      int my=sameMask?y:(maskPixels!=null?(int)((long)y*mh/h):0);
      for(int x=0;x<w;x++) {
       int dst=(y*w+x)*4;
       if(maskPixels==null) bgra[dst+3]=255;
       else if(sameMask) bgra[dst+3]=maskPixels[y*w+x];
       else bgra[dst+3]=maskPixels[my*mw+(int)((long)x*mw/w)];
      }
     }
     return new DecodedOverlay { Width=w, Height=h, Bgra=bgra };
    }

    byte[] imgPixels=DecodeSimpleStreamBytes(rawImg,spec.Filter,spec.Predictor,spec.PredCols,spec.PredColors,spec.PredBpc);
    if(imgPixels==null) return null;
    int comp=spec.Components;
    long expected=(long)w*h*comp;
    if(w<=0 || h<=0 || imgPixels.Length<expected) return null;

    bgra=new byte[w*h*4];
    bool sameM=maskPixels!=null && mw==w && mh==h;
    for(int y=0;y<h;y++) {
     int my=sameM?y:(maskPixels!=null?(int)((long)y*mh/h):0);
     for(int x=0;x<w;x++) {
      int dst=(y*w+x)*4;
      if(comp==3) {
       int src=(y*w+x)*3;
       bgra[dst]=imgPixels[src+2];     // B
       bgra[dst+1]=imgPixels[src+1];   // G
       bgra[dst+2]=imgPixels[src];     // R
      } else {
       byte g=imgPixels[y*w+x];
       bgra[dst]=g;
       bgra[dst+1]=g;
       bgra[dst+2]=g;
      }
      if(maskPixels==null) {
       bgra[dst+3]=255;
      } else if(sameM) {
       bgra[dst+3]=maskPixels[y*w+x];
      } else {
       int mx=(int)((long)x*mw/w);
       bgra[dst+3]=maskPixels[my*mw+mx];
      }
     }
    }
    return new DecodedOverlay { Width=w, Height=h, Bgra=bgra };
   } catch(OperationCanceledException) {
    throw;
   } catch {
    return null;
   }
  }

  static byte[] ReadFileSlice(string fullPath,long offset,long length,long maxBytes,CancellationToken token) {
   if(offset<0 || length<=0 || length>maxBytes) return null;
   byte[] buf=new byte[length];
   using(var fs=new FileStream(fullPath,FileMode.Open,FileAccess.Read,FileShare.ReadWrite,65536)) {
    if(offset+length>fs.Length) return null;
    fs.Seek(offset,SeekOrigin.Begin);
    int pos=0,rem=buf.Length;
    while(rem>0) {
     token.ThrowIfCancellationRequested();
     int n=fs.Read(buf,pos,rem);
     if(n<=0) return null;
     pos+=n; rem-=n;
    }
   }
   return buf;
  }

  static byte[] DecodeSimpleStreamBytes(byte[] raw,string filter,int predictor,int cols,int colors,int bpc) {
   if(raw==null) return null;
   byte[] data=raw;
   if(filter=="FlateDecode" || filter=="Fl") {
    data=DecompressZlib(raw,MaxDecompressBytes);
    if(data==null) return null;
   } else if(!String.IsNullOrEmpty(filter)) {
    return null;
   }
   if(predictor>=10 && predictor<=15) {
    data=UnpredictPng(data,Math.Max(1,cols),Math.Max(1,colors),Math.Max(1,bpc));
   } else if(predictor>1) {
    return null;
   }
   return data;
  }

  public static BitmapSource CompositeOverlays(BitmapSource baseBmp,OverlayPlacement[] overlays,int rotation) {
   if(baseBmp==null) return null;
   BitmapSource src=baseBmp;
   if(src.Format!=PixelFormats.Bgr32) {
    src=new FormatConvertedBitmap(src,PixelFormats.Bgr32,null,0);
   }
   int w=src.PixelWidth,h=src.PixelHeight;
   if(w<=0 || h<=0 || (long)w*h*4>Int32.MaxValue) return src;
   int stride=checked(w*4);
   byte[] dst=new byte[checked(stride*h)];
   src.CopyPixels(dst,stride,0);

   if(overlays!=null) {
    for(int oi=0;oi<overlays.Length;oi++) {
     var ov=overlays[oi];
     if(ov==null || ov.Image==null || ov.Image.Bgra==null || ov.FillAlpha<=0.001) continue;
     int sw=ov.Image.Width,sh=ov.Image.Height;
     byte[] sb=ov.Image.Bgra;
     double fx0=ov.NormX0*w,fx1=ov.NormX1*w;
     double fy0=ov.NormY0*h,fy1=ov.NormY1*h;
     double fw=fx1-fx0,fh=fy1-fy0;
     if(fw<=0.5 || fh<=0.5) continue;

     int x0=Math.Max(0,(int)Math.Floor(fx0));
     int x1=Math.Min(w,(int)Math.Ceiling(fx1));
     int y0=Math.Max(0,(int)Math.Floor(fy0));
     int y1=Math.Min(h,(int)Math.Ceiling(fy1));
     if(x1<=x0 || y1<=y0) continue;

     double invFw=sw/fw,invFh=sh/fh;
     double fillAlpha=Math.Max(0.0,Math.Min(1.0,ov.FillAlpha));

     for(int y=y0;y<y1;y++) {
      double sy=(y+0.5-fy0)*invFh-0.5;
      if(sy<0) sy=0; else if(sy>sh-1) sy=sh-1;
      int sy0=(int)sy;
      int sy1=sy0+1<sh?sy0+1:sy0;
      int wy=(int)((sy-sy0)*256.0+0.5);
      int iwy=256-wy;
      int row0=sy0*sw,row1=sy1*sw;
      int dstRow=y*stride;

      for(int x=x0;x<x1;x++) {
       double sx=(x+0.5-fx0)*invFw-0.5;
       if(sx<0) sx=0; else if(sx>sw-1) sx=sw-1;
       int sx0=(int)sx;
       int sx1=sx0+1<sw?sx0+1:sx0;
       int wx=(int)((sx-sx0)*256.0+0.5);
       int iwx=256-wx;

       int p00=(row0+sx0)*4,p10=(row0+sx1)*4;
       int p01=(row1+sx0)*4,p11=(row1+sx1)*4;

       int w00=iwx*iwy,w10=wx*iwy,w01=iwx*wy,w11=wx*wy;
       int a=(sb[p00+3]*w00+sb[p10+3]*w10+sb[p01+3]*w01+sb[p11+3]*w11+32768)>>16;
       if(fillAlpha<0.999) a=(int)(a*fillAlpha+0.5);
       if(a<=0) continue;

       int b=(sb[p00]*w00+sb[p10]*w10+sb[p01]*w01+sb[p11]*w11+32768)>>16;
       int g=(sb[p00+1]*w00+sb[p10+1]*w10+sb[p01+1]*w01+sb[p11+1]*w11+32768)>>16;
       int r=(sb[p00+2]*w00+sb[p10+2]*w10+sb[p01+2]*w01+sb[p11+2]*w11+32768)>>16;

       int di=dstRow+x*4;
       if(a>=255) {
        dst[di]=(byte)b;
        dst[di+1]=(byte)g;
        dst[di+2]=(byte)r;
       } else {
        int invA=255-a;
        dst[di]=(byte)((b*a+dst[di]*invA+127)/255);
        dst[di+1]=(byte)((g*a+dst[di+1]*invA+127)/255);
        dst[di+2]=(byte)((r*a+dst[di+2]*invA+127)/255);
       }
      }
     }
    }
   }

   BitmapSource result=BitmapSource.Create(w,h,96,96,PixelFormats.Bgr32,null,dst,stride);
   if(rotation==90 || rotation==180 || rotation==270) {
    result=new TransformedBitmap(result,new RotateTransform(rotation));
   }
   if(result.CanFreeze && !result.IsFrozen) result.Freeze();
   return result;
  }

  public static ArchiveSource.Lease Materialize(string path) {
   string pdfPath,entry;
   if(!Split(path,out pdfPath,out entry)) return new ArchiveSource.Lease { Path=path };
   ArchiveScope.Token.ThrowIfCancellationRequested();
   string full=Path.GetFullPath(pdfPath);
   var cat=GetCatalog(full,ArchiveScope.Token,true);
   PageInfo page;
   if(!cat.ByName.TryGetValue(entry,out page)) throw new FileNotFoundException("PDF 內找不到指定頁面。");
   string key=cat.Identity+"|"+page.EntryName.ToUpperInvariant();
   var existing=GetCachedLease(key);
   if(existing!=null) return existing;

   EnsurePageInspected(full,cat,page,ArchiveScope.Token);
   if(page.IsFastJpeg && (page.Overlays==null || page.Overlays.Length==0)) {
    byte[] jpegBytes=ExtractRawJpeg(full,page,ArchiveScope.Token);
    StoreCacheBytes(key,".jpg",jpegBytes);
   } else {
    int rw,rh;
    byte[] pngBytes;
    BitmapSource native;
    if(RenderDirectPage!=null&&!page.IsFastJpeg) {
     bool hasText,usedDirect,imagePage;
     Size logicalSize;
     native=RenderDisplayBitmap(path,2800,out rw,out rh,0,false,out hasText,out usedDirect,
      default(RasterViewport),out logicalSize,out imagePage,applyReadingTheme:false);
    } else native=TryRenderNativeTextPage(full,cat,page,2800,ArchiveScope.Token);
    if(native!=null) {
     using(var output=new MemoryStream()) {
      var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(native));encoder.Save(output);pngBytes=output.ToArray();
     }
    } else pngBytes=RenderPageWinRt(full,cat.Identity,page.PageIndex,2800,true,ArchiveScope.Token,out rw,out rh);
    StoreCacheBytes(key,".png",pngBytes);
   }
   existing=GetCachedLease(key);
   if(existing==null) throw new IOException("PDF 頁面暫存已被回收，請重試。");
   return existing;
  }

  internal delegate BitmapSource DirectPageRenderer(string entry,int edge,int pageRenderWidth,int textPageRenderWidth,int rasterWidth,int rasterHeight,
      bool inspectText,CancellationToken token,RasterViewport viewport,bool allowWidgets,out bool hasText,out Size logicalSize);
  internal static DirectPageRenderer RenderDirectPage;
  internal static Func<string,CancellationToken,int> ReadDirectPageCount;

  static bool CanRenderDirect(PdfCatalog catalog) {
   return catalog!=null&&(!catalog.IsEncrypted||catalog.NativePageCount)&&catalog.FileLength>0&&catalog.FileLength<=UInt32.MaxValue&&
    (catalog.FileLength<IsolatePageThreshold||catalog.Xref!=null||catalog.NativePageCount);
  }

  internal static bool PreferDirectReading(string entry,bool reuseStripPreload=false) {
   string file,name;
   if(RenderDirectPage==null||!Split(entry,out file,out name))return false;
   lock(gate) {
    PdfCatalog catalog;
    // The isolation threshold controls document decoding, not whether an
    // in-flight native page can follow a changing wheel viewport.
    return catalogs.TryGetValue(file,out catalog)&&CanRenderDirect(catalog)&&
     (reuseStripPreload||catalog.FileLength<IsolatePageThreshold);
   }
  }

  public static BitmapSource RenderTrack2Bitmap(string path,int edge,out int width,out int height,int pageRenderWidth=0) {
   bool hasText,usedDirect;
   return RenderDisplayBitmap(path,edge,out width,out height,pageRenderWidth,false,out hasText,out usedDirect);
  }

  internal static BitmapSource RenderDisplayBitmap(string path,int edge,out int width,out int height,int pageRenderWidth,
      bool inspectText,out bool hasText,out bool usedDirect) {
   Size logicalSize;
   bool imagePage;
   return RenderDisplayBitmap(path,edge,out width,out height,pageRenderWidth,inspectText,out hasText,out usedDirect,
      default(RasterViewport),out logicalSize,out imagePage);
  }

  internal static BitmapSource RenderDisplayBitmap(string path,int edge,out int width,out int height,int pageRenderWidth,
      bool inspectText,out bool hasText,out bool usedDirect,RasterViewport viewport,out Size logicalSize,out bool imagePage,
      int textPageRenderWidth=0,bool applyReadingTheme=true) {
   width=0; height=0;
   hasText=usedDirect=false;
   logicalSize=System.Windows.Size.Empty;
   string pdfPath,entry;
   if(!Split(path,out pdfPath,out entry)) throw new IOException("無效的 PDF 頁面路徑。");
   ArchiveScope.Token.ThrowIfCancellationRequested();
   string full=Path.GetFullPath(pdfPath);
   var cat=GetCatalog(full,ArchiveScope.Token,true);
   PageInfo page;
   if(!cat.ByName.TryGetValue(entry,out page)) throw new FileNotFoundException("PDF 內找不到指定頁面。");
   EnsurePageInspected(full,cat,page,ArchiveScope.Token);
   imagePage=page.NativeImageWidth>0||page.NativeTextImage>0;
   if(textPageRenderWidth>0&&page.NativeImageWidth>0)pageRenderWidth=page.NativeImageWidth;
   if(imagePage) {
    textPageRenderWidth=0;
    viewport=new RasterViewport(viewport.Width,viewport.Height,viewport.PixelLimit);
   }
   BitmapSource frame=TryRenderNativeTextPage(full,cat,page,edge,ArchiveScope.Token);
   hasText=frame!=null&&page.NativeTextImage>0;
   var render=RenderDirectPage;
   if(frame==null&&render!=null&&CanRenderDirect(cat)) {
    frame=render(path,edge,pageRenderWidth,textPageRenderWidth,page.RasterWidth,page.RasterHeight,inspectText,ArchiveScope.Token,viewport,cat.IsEncrypted,out hasText,out logicalSize);
    usedDirect=frame!=null;
   }
   if(frame==null) {
    if(hasText&&textPageRenderWidth>0)pageRenderWidth=textPageRenderWidth;
    try {
     frame=DecodeWinRtPage(full,cat.Identity,page.PageIndex,edge,pageRenderWidth,ArchiveScope.Token,out width,out height);
     // The first render can use the system DPI guess before the actual pixel size has calibrated WinRT.
     if(Math.Abs(frame.PixelWidth-width)>Math.Max(5,width*0.015)||
        Math.Abs(frame.PixelHeight-height)>Math.Max(5,height*0.015))
      frame=DecodeWinRtPage(full,cat.Identity,page.PageIndex,edge,pageRenderWidth,ArchiveScope.Token,out width,out height);
    } catch(ArchivePasswordException) {throw;}
    catch(IOException) {
     if(render==null||!CanRenderDirect(cat))throw;
     frame=render(path,edge,pageRenderWidth,textPageRenderWidth,page.RasterWidth,page.RasterHeight,inspectText,ArchiveScope.Token,viewport,true,out hasText,out logicalSize);
     if(frame==null)throw;
     usedDirect=true;
    }
   }
    if(frame.Format!=PixelFormats.Bgr32 && frame.Format!=PixelFormats.Bgra32 && frame.Format!=PixelFormats.Pbgra32) {
     frame=new FormatConvertedBitmap(frame,PixelFormats.Bgr32,null,0);
    }
    if(applyReadingTheme)frame=ApplyReadingTheme(frame,ThemeForPage(!imagePage));
    if(frame.CanFreeze && !frame.IsFrozen) frame.Freeze();
    width=frame.PixelWidth;
    height=frame.PixelHeight;
    if(!usedDirect||logicalSize.IsEmpty)logicalSize=new Size(width,height);
    return frame;
  }

  static BitmapSource DecodeWinRtPage(string path,string identity,int page,int edge,int pageRenderWidth,CancellationToken token,out int width,out int height) {
   byte[] bytes=RenderPageWinRt(path,identity,page,edge,false,token,out width,out height,pageRenderWidth);
   using(var stream=new MemoryStream(bytes,false))
    return BitmapDecoder.Create(stream,BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.OnLoad).Frames[0];
  }

  internal static BitmapSource RenderForZoom(string path,int targetWidth,CancellationToken token) {
   using(new ArchiveScope(false,token)) {
    int w,h;
    return RenderTrack2Bitmap(path,ReadingPreviewEdge,out w,out h,targetWidth);
   }
  }

  internal static void FitDirectRaster(int logicalWidth,int logicalHeight,RasterViewport viewport,out int width,out int height) {
   double scale=Math.Min(1.0,MaxDirectRasterSide/(double)Math.Max(logicalWidth,logicalHeight));
   if(viewport.Width>0)scale=Math.Min(scale,viewport.Width/(double)logicalWidth);
   if(viewport.Height>0)scale=Math.Min(scale,viewport.Height/(double)logicalHeight);
   if(viewport.PixelLimit>0)scale=Math.Min(scale,Math.Sqrt(viewport.PixelLimit/((double)logicalWidth*logicalHeight)));
   width=Math.Max(1,(int)Math.Floor(logicalWidth*scale));
   height=Math.Max(1,(int)Math.Floor(logicalHeight*scale));
  }

  internal const int RegionStep=64,RegionPadding=2*RegionStep+16;
  internal static Int32Rect ViewportRegion(ref int width,ref int height,Rect visible,long bytes) {
   if(width<1||height<1||visible.IsEmpty||visible.Width<=0||visible.Height<=0||bytes<4)return Int32Rect.Empty;
   visible.Intersect(new Rect(0,0,1,1));
   if(visible.IsEmpty||visible.Width<=0||visible.Height<=0)return Int32Rect.Empty;
   double extentWidth=visible.Width*width,extentHeight=visible.Height*height;
   // Reserve room for the sampling margin and align nearby pans to the same pixels.
   const int step=RegionStep,padding=RegionPadding;
   double available=bytes/4.0-padding*padding;
   if(available<=0)return Int32Rect.Empty;
   // Solve (extentWidth*s+padding)*(extentHeight*s+padding) <= bytes/4.
   double linear=padding*(extentWidth+extentHeight);
   double pixelScale=2*available/(linear+Math.Sqrt(linear*linear+4*extentWidth*extentHeight*available));
   double scale=Math.Min(1.0,Math.Min((MaxDirectRasterSide-padding)/Math.Max(extentWidth,extentHeight),pixelScale));
   width=Math.Max(1,(int)Math.Floor(width*scale));
   height=Math.Max(1,(int)Math.Floor(height*scale));
   int left=Math.Max(0,((int)Math.Floor(visible.Left*width)-8)/step*step);
   int top=Math.Max(0,((int)Math.Floor(visible.Top*height)-8)/step*step);
   int right=Math.Min(width,(int)Math.Ceiling((visible.Right*width+8)/step)*step);
   int bottom=Math.Min(height,(int)Math.Ceiling((visible.Bottom*height+8)/step)*step);
   int w=right-left,h=bottom-top;
   if(w<=0||h<=0||(long)w*h*4>bytes||Math.Max(w,h)>MaxDirectRasterSide)return Int32Rect.Empty;
   return new Int32Rect(left,top,w,h);
  }

  static BitmapSource TryRenderNativeTextPage(string full,PdfCatalog cat,PageInfo page,int edge,CancellationToken token) {
   int imageNumber=page.NativeTextImage;
   if(imageNumber<=0 || cat.Xref==null || (edge>0 && edge<=640)) return null;
   try {
    BitmapSource native;
    using(var jpeg=new MemoryStream(ExtractRawJpeg(full,page,token),false))
     native=BitmapDecoder.Create(jpeg,BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.OnLoad).Frames[0];
    if(native.PixelWidth!=page.RasterWidth || native.PixelHeight!=page.RasterHeight) return null;
    string pdfKey="text-page|"+cat.Identity+"|"+page.PageIndex+"|"+imageNumber;
    string pngKey=pdfKey+"|rgba";
    var pngLease=GetCachedLease(pngKey);
    if(pngLease==null) {
     var pdfLease=GetCachedLease(pdfKey);
     if(pdfLease==null) {
      byte[] bytes;
      while(!Monitor.TryEnter(cat.InspectLock,25)) token.ThrowIfCancellationRequested();
      try {
       using(var stream=new FileStream(full,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,65536)) {
        if(stream.Length!=cat.FileLength) throw new IOException("PDF changed while building its text overlay.");
        var parser=new FastPdfParser(stream,token,cat.Xref,cat.Trailer,cat.SharedObjCache,cat.SharedObjStmCache,cat.SharedObjStmOrder,8192,32);
        bytes=parser.BuildTextOverlayPage(page.PageIndex,imageNumber);
       }
      } finally {Monitor.Exit(cat.InspectLock);}
      StoreCacheBytes(pdfKey,".pdf",bytes);pdfLease=GetCachedLease(pdfKey);
     }
     if(pdfLease==null) throw new IOException("PDF text page could not be cached.");
     byte[] png;int width,height;
     using(pdfLease) {
      png=RenderPageWinRtCore(pdfLease.Path,pdfKey,0,page.RasterWidth,page.RasterHeight,0,true,token,out width,out height,true);
      // This can be the first WinRT render if earlier pages used PDFium.
      // Reuse the measured DPI before compositing text over the original raster.
      if(png.Length>=24) {
       int actualWidth=(png[16]<<24)|(png[17]<<16)|(png[18]<<8)|png[19];
       int actualHeight=(png[20]<<24)|(png[21]<<16)|(png[22]<<8)|png[23];
       if(Math.Abs(actualWidth-width)>Math.Max(5,width*0.015)||Math.Abs(actualHeight-height)>Math.Max(5,height*0.015))
        png=RenderPageWinRtCore(pdfLease.Path,pdfKey,0,page.RasterWidth,page.RasterHeight,0,true,token,out width,out height,true);
      }
     }
     StoreCacheBytes(pngKey,".png",png);pngLease=GetCachedLease(pngKey);
    }
    if(pngLease==null) throw new IOException("PDF text overlay could not be cached.");
    BitmapSource overlay;
    using(pngLease)
    using(var input=File.OpenRead(pngLease.Path))
     overlay=BitmapDecoder.Create(input,BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.OnLoad).Frames[0];
    // A renderer which discarded transparency must fall back to complete page rendering.
    if(!overlay.Format.Equals(PixelFormats.Bgra32) && !overlay.Format.Equals(PixelFormats.Pbgra32))
     throw new IOException("PDF text overlay has no alpha channel.");
    if(overlay.Format!=PixelFormats.Bgra32) overlay=new FormatConvertedBitmap(overlay,PixelFormats.Bgra32,null,0);
    int ow=overlay.PixelWidth,oh=overlay.PixelHeight,stride=checked(ow*4);
    int left=ow,top=oh,right=-1,bottom=-1;
    byte[] scan=new byte[checked(stride*Math.Min(64,oh))];
    long covered=0;
    for(int y=0;y<oh;y+=64) {
     token.ThrowIfCancellationRequested();
     int rows=Math.Min(64,oh-y);
     overlay.CopyPixels(new Int32Rect(0,y,ow,rows),scan,stride,0);
     for(int row=0;row<rows;row++) for(int x=0;x<ow;x++) {
      if(scan[row*stride+x*4+3]==0) continue;
      covered++;if(x<left) left=x;if(x>right) right=x;
      if(y+row<top) top=y+row;if(y+row>bottom) bottom=y+row;
     }
    }
    if(covered>(long)ow*oh*0.95) throw new IOException("PDF text overlay background is opaque.");
    if(right<left) {native.Freeze();return native;}
    // Include transparent neighbors for interpolation at the cropped overlay's edges.
    left=Math.Max(0,left-1);top=Math.Max(0,top-1);right=Math.Min(ow-1,right+1);bottom=Math.Min(oh-1,bottom+1);
    int cw=right-left+1,ch=bottom-top+1;
    byte[] pixels=new byte[checked(cw*ch*4)];
    overlay.CopyPixels(new Int32Rect(left,top,cw,ch),pixels,cw*4,0);
    var placement=new OverlayPlacement {
     Image=new DecodedOverlay {Width=cw,Height=ch,Bgra=pixels},
     NormX0=left/(double)ow,NormY0=top/(double)oh,NormX1=(right+1)/(double)ow,NormY1=(bottom+1)/(double)oh,FillAlpha=1.0
    };
    // Composite copies the JPEG's decoded samples verbatim outside actual text pixels.
    return CompositeOverlays(native,new[]{placement},0);
   } catch(OperationCanceledException) {throw;}
   catch(OutOfMemoryException) {throw;}
   catch(Exception ex) {
    page.NativeTextImage=0;
    AppLog.Write("PDF","Native raster and text composition skipped; complete page rendering retained.",ex);
    return null;
   }
  }

  public static void Cleanup(bool shutdown=false) {
   lock(gate) {
    openGeneration++;openClosed|=shutdown;
    lock(overlayCacheGate) {
     overlayCacheGeneration++;
     TrimOverlayCache(0);
    }
    foreach(var h in openDocs.Values) {h.Retired=true;if(h.Pins==0)h.Dispose();}
    openDocs.Clear();
    foreach(var c in cache.Values) { try { File.Delete(c.File); } catch {} }
    cache.Clear();
    reserved=0;
    catalogs.Clear();
    if(rootLock!=null) { try { rootLock.Dispose(); } catch {} rootLock=null; }
    if(root!=null) { try { Directory.Delete(root,true); } catch {} root=null; }
   }
  }

  static void EnsureRoot() {
   if(root!=null) return;
   string parent=PackagePaths.TempRoot;
   foreach(string old in Directory.GetDirectories(parent,"BlinkView-Pdf-*")) {
    try {
     using(var f=new FileStream(Path.Combine(old,"owner.lock"),FileMode.Open,FileAccess.ReadWrite,FileShare.None)) {}
     Directory.Delete(old,true);
    } catch {}
   }
   string next=Path.Combine(parent,"BlinkView-Pdf-"+Guid.NewGuid().ToString("N"));
   Directory.CreateDirectory(next);
   rootLock=new FileStream(Path.Combine(next,"owner.lock"),FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);
   root=next;
  }

  static void Reserve(long bytes) {
   lock(gate) {
    EnsureRoot();
    while(reserved+bytes>MaxTemporaryBytes) {
     var victim=cache.Where(x=>x.Value.Leases==0).OrderBy(x=>x.Value.Used).FirstOrDefault();
     if(victim.Key==null) throw new IOException("PDF 暫存額度使用中（上限 2 GiB），請稍後重試。");
     try { File.Delete(victim.Value.File); } catch {}
     reserved-=victim.Value.Size;
     cache.Remove(victim.Key);
    }
    reserved+=bytes;
   }
  }

  static ArchiveSource.Lease GetCachedLease(string key) {
   lock(gate) {
    CacheEntry c;
    if(!cache.TryGetValue(key,out c)) return null;
    if(!File.Exists(c.File)) {
     reserved=Math.Max(0,reserved-c.Size);
     cache.Remove(key);
     return null;
    }
    c.Leases++;
    c.Used=++ticks;
    return new ArchiveSource.Lease {
     Path=c.File,
     Key=null,
     OnDispose=delegate {
      lock(gate) {
       CacheEntry cur;
       if(cache.TryGetValue(key,out cur)) {
        cur.Leases=Math.Max(0,cur.Leases-1);
        cur.Used=++ticks;
       }
      }
     }
    };
   }
  }

  static void StoreCacheBytes(string key,string ext,byte[] bytes) {
   if(bytes==null || bytes.Length==0) throw new IOException("PDF 頁面資料為空。");
   if(bytes.Length>MaxEntryBytes) throw new IOException("單頁超過 512 MiB 上限。");
   lock(gate) { if(cache.ContainsKey(key)) return; }
   Reserve(bytes.Length);
   string file=Path.Combine(root,Guid.NewGuid().ToString("N")+ext);
   bool kept=false;
   try {
    using(var fs=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
     fs.Write(bytes,0,bytes.Length);
    }
    lock(gate) {
     if(cache.ContainsKey(key)) {
      try { File.Delete(file); } catch {}
      reserved-=bytes.Length;
      return;
     }
     cache[key]=new CacheEntry { File=file, Size=bytes.Length, Used=++ticks };
     kept=true;
    }
   } finally {
    if(!kept) {
     try { if(File.Exists(file)) File.Delete(file); } catch {}
     lock(gate) { if(!cache.ContainsKey(key)) reserved=Math.Max(0,reserved-bytes.Length); }
    }
   }
  }

  static byte[] ExtractRawJpeg(string pdfPath,PageInfo page,CancellationToken token) {
   token.ThrowIfCancellationRequested();
   if(page.JpegLength<=0 || page.JpegLength>MaxEntryBytes) throw new IOException("PDF 內嵌 JPEG 長度無效。");
   byte[] buf=new byte[page.JpegLength];
   using(var fs=new FileStream(pdfPath,FileMode.Open,FileAccess.Read,FileShare.ReadWrite,65536)) {
    if(page.JpegOffset<0 || page.JpegOffset+page.JpegLength>fs.Length) throw new IOException("PDF 內嵌 JPEG 區段超出檔案範圍。");
    fs.Seek(page.JpegOffset,SeekOrigin.Begin);
    int offset=0,rem=buf.Length;
    while(rem>0) {
     token.ThrowIfCancellationRequested();
     int n=fs.Read(buf,offset,rem);
     if(n<=0) throw new IOException("讀取 PDF 內嵌 JPEG 時遇到檔案結尾。");
     offset+=n; rem-=n;
    }
   }
   if(buf.Length<3 || buf[0]!=0xFF || buf[1]!=0xD8 || buf[2]!=0xFF) throw new IOException("PDF 內嵌影像不是有效的 JPEG 標頭。");
   return buf;
  }

  static CatalogLock GetCatalogLock(string fullPath) {
   lock(gate) {
    CatalogLock l;
    if(!catalogLocks.TryGetValue(fullPath,out l)) {
     l=new CatalogLock();
     catalogLocks[fullPath]=l;
    }
    l.Users++;return l;
   }
  }

  static PdfCatalog GetCatalog(string fullPath,CancellationToken token,bool opening=false) {
   // Recheck at open and pixel acquisition. Size-only UI lookups stay metadata-only.
   var physical=opening?FileStamp.ReadPhysical(fullPath):null;
   var fi=new FileInfo(fullPath);
   long fLen=fi.Exists?fi.Length:-1;
   long fTicks=fi.Exists?fi.LastWriteTimeUtc.Ticks:0;
   lock(gate) {
    PdfCatalog cached;
    if(catalogs.TryGetValue(fullPath,out cached) && cached.FileLength==fLen && cached.FileTicks==fTicks && (!opening||FileStamp.Same(cached.Physical,physical))) return cached;
   }

   var pathLock=GetCatalogLock(fullPath);
   bool entered=false;
   try {
    while(!entered) {token.ThrowIfCancellationRequested();Monitor.TryEnter(pathLock,50,ref entered);}
    token.ThrowIfCancellationRequested();
    physical=FileStamp.ReadPhysical(fullPath);
    fi=new FileInfo(fullPath);
    fLen=fi.Exists?fi.Length:-1;
    fTicks=fi.Exists?fi.LastWriteTimeUtc.Ticks:0;
    lock(gate) {
     PdfCatalog cached;
     if(catalogs.TryGetValue(fullPath,out cached) && cached.FileLength==fLen && cached.FileTicks==fTicks && (!opening||FileStamp.Same(cached.Physical,physical))) return cached;
    }

    // Each rebuilt catalog owns its own WinRT handles, extracted pages and layers.
    // Password lookup remains per physical document in ArchivePasswords.Run.
    string id=Guid.NewGuid().ToString("N");
    PdfCatalog built=null;
    bool encrypted=false;
    try {
     built=TryParseFastCatalog(fullPath,id,fLen,fTicks,token,out encrypted);
    } catch(OperationCanceledException) {
     throw;
    } catch(Exception ex) {
     AppLog.Write("PDF","Fast parser fallback for "+AppLog.SafeName(fullPath)+": "+ex.Message);
     built=null;
    }

    if(built==null) {
     var readPageCount=ReadDirectPageCount;
     int pageCount=readPageCount!=null?readPageCount(fullPath,token):0;
     bool nativeCount=pageCount>0;
     pageCount=nativeCount?Math.Min(pageCount,MaxPages):GetWinRtPageCount(fullPath,id,token);
     if(pageCount<=0) throw new IOException("PDF 檔案不含任何頁面。");
     int digits=pageCount>=10000?5:4;
     var pages=new PageInfo[pageCount];
     var byName=new Dictionary<string,PageInfo>(pageCount,StringComparer.OrdinalIgnoreCase);
     for(int i=0;i<pageCount;i++) {
      string name=(i+1).ToString("D"+digits)+".png";
      var p=new PageInfo { PageIndex=i, EntryName=name, IsFastJpeg=false };
      pages[i]=p;
      byName[name]=p;
     }
     built=new PdfCatalog { Identity=id, FileLength=fLen, FileTicks=fTicks, Pages=pages, ByName=byName, IsEncrypted=encrypted, NativePageCount=nativeCount };
    }

    lock(gate) {
     built.Physical=physical;
     catalogs[fullPath]=built;
    }
    return built;
   } finally {
    if(entered)Monitor.Exit(pathLock);
    lock(gate) {if(--pathLock.Users==0)catalogLocks.Remove(fullPath);}
   }
  }

  // =========================================================================
  // TRACK 1: Lightweight Pure-C# PDF Parser for Lossless Native JPEG Extract
  // =========================================================================

  sealed class XrefEntry {
   public int Type;      // 1 = uncompressed offset, 2 = compressed in ObjStm
   public long Field1;   // byte offset (type 1) or ObjStm objNum (type 2)
   public int Field2;    // generation (type 1) or index in ObjStm (type 2)
  }

  sealed class PdfRef {
   public int ObjNum;
   public int Gen;
  }

  sealed class PdfDict {
   public int ObjectNumber;
   public readonly Dictionary<string,object> Map=new Dictionary<string,object>(StringComparer.Ordinal);
   public long StreamOffset=-1;
   public long StreamLength=-1;
   public bool HasStream;
   public byte StreamHead0,StreamHead1,StreamHead2;
   public int StreamHeadLen;
   public byte[] InlineStream;
   public object Get(string key) { object v; return Map.TryGetValue(key,out v)?v:null; }
  }

  sealed class PdfName {
   public readonly string Value;
   public PdfName(string v) { Value=v; }
  }

   const int LazyPageThreshold=512;

   static PdfCatalog TryParseFastCatalog(string fullPath,string identity,long fileLen,long fileTicks,CancellationToken token,out bool isEncrypted) {
    isEncrypted=false;
    using(var fs=new FileStream(fullPath,FileMode.Open,FileAccess.Read,FileShare.ReadWrite,65536)) {
     if(fs.Length<32) return null;
     byte[] head=new byte[8];
     fs.Read(head,0,8);
     if(head[0]!='%'||head[1]!='P'||head[2]!='D'||head[3]!='F'||head[4]!='-') return null;

     var parser=new FastPdfParser(fs,token);
     if(!parser.LoadXref(out isEncrypted)) return null;
     if(isEncrypted) return null;

     int declaredCount=parser.GetDeclaredPageCount();
     if(declaredCount>LazyPageThreshold) {
      PdfDict firstPageDict;
      int firstRot;
      object firstRes;
      if(parser.TryFindPage(0,out firstPageDict,out firstRot,out firstRes)) {
       var firstInfo=parser.InspectPage(firstPageDict,firstRot,firstRes);
       int lDigits=declaredCount>=10000?5:4;
       var lArr=new PageInfo[declaredCount];
       var lByName=new Dictionary<string,PageInfo>(declaredCount,StringComparer.OrdinalIgnoreCase);
       for(int i=0;i<declaredCount;i++) {
        var p=new PageInfo {
         PageIndex=i,
         EntryName=(i+1).ToString("D"+lDigits)+".png",
         Inspected=false
        };
        if(i==0) {
         p.IsFastJpeg=firstInfo.IsFastJpeg;
         p.JpegOffset=firstInfo.JpegOffset;
         p.JpegLength=firstInfo.JpegLength;
         p.Rotation=firstInfo.Rotation;
         p.RasterWidth=firstInfo.RasterWidth;
         p.RasterHeight=firstInfo.RasterHeight;
         p.NativeImageWidth=firstInfo.NativeImageWidth;
         p.NativeTextImage=firstInfo.NativeTextImage;
         p.Overlays=firstInfo.Overlays;
         p.Inspected=true;
        }
        lArr[i]=p;
        lByName[p.EntryName]=p;
       }
       return new PdfCatalog {
        Identity=identity,
        FileLength=fileLen,
        FileTicks=fileTicks,
        Pages=lArr,
        ByName=lByName,
        IsEncrypted=false,
        Xref=parser.Xref,
        Trailer=parser.Trailer,
        SharedObjCache=new Dictionary<int,object>(),
        SharedObjStmCache=new Dictionary<int,Dictionary<int,byte[]>>(),
        SharedObjStmOrder=new Queue<int>()
       };
      }
     }

     var pages=parser.CollectPages();
     if(pages==null || pages.Count==0) return null;

     int digits=pages.Count>=10000?5:4;
     var arr=new PageInfo[pages.Count];
     var byName=new Dictionary<string,PageInfo>(pages.Count,StringComparer.OrdinalIgnoreCase);
     for(int i=0;i<pages.Count;i++) {
      var p=pages[i];
      p.PageIndex=i;
      p.Inspected=true;
      bool pureJpeg=p.IsFastJpeg && (p.Overlays==null || p.Overlays.Length==0);
      p.EntryName=(i+1).ToString("D"+digits)+(pureJpeg?".jpg":".png");
      arr[i]=p;
      byName[p.EntryName]=p;
     }
     var result=new PdfCatalog { Identity=identity, FileLength=fileLen, FileTicks=fileTicks, Pages=arr, ByName=byName, IsEncrypted=false };
     if(fileLen>=IsolatePageThreshold || arr.Any(p=>!p.IsFastJpeg && p.RasterHeight>TallImagePolicy.MaxSliceHeight)) {
      result.Xref=parser.Xref;result.Trailer=parser.Trailer;
      result.SharedObjCache=new Dictionary<int,object>();
      result.SharedObjStmCache=new Dictionary<int,Dictionary<int,byte[]>>();
      result.SharedObjStmOrder=new Queue<int>();
     }
     return result;
    }
   }

   static void EnsurePageInspected(string fullPath,PdfCatalog cat,PageInfo page,CancellationToken token) {
    if(page.Inspected || cat.Xref==null || cat.Trailer==null) return;
    token.ThrowIfCancellationRequested();
    while(!Monitor.TryEnter(cat.InspectLock,25)) token.ThrowIfCancellationRequested();
    try {
     if(page.Inspected) return;
     try {
      using(var fs=new FileStream(fullPath,FileMode.Open,FileAccess.Read,FileShare.ReadWrite,65536)) {
       if(fs.Length!=cat.FileLength) {
        page.IsFastJpeg=false;
        page.Inspected=true;
        return;
       }
       var parser=new FastPdfParser(fs,token,cat.Xref,cat.Trailer,cat.SharedObjCache,cat.SharedObjStmCache,cat.SharedObjStmOrder,8192,32);
       PdfDict pageDict;
       int rot;
       object resObj;
       if(parser.TryFindPage(page.PageIndex,out pageDict,out rot,out resObj)) {
        var info=parser.InspectPage(pageDict,rot,resObj);
        page.IsFastJpeg=info.IsFastJpeg;
        page.JpegOffset=info.JpegOffset;
        page.JpegLength=info.JpegLength;
        page.Rotation=info.Rotation;
        page.RasterWidth=info.RasterWidth;
        page.RasterHeight=info.RasterHeight;
        page.NativeImageWidth=info.NativeImageWidth;
        page.NativeTextImage=info.NativeTextImage;
        page.Overlays=info.Overlays;
       }
      }
     } catch(OperationCanceledException) {
      throw;
     } catch {
      page.IsFastJpeg=false;
     }
     page.Inspected=true;
    } finally {
     Monitor.Exit(cat.InspectLock);
    }
   }

   sealed class FastPdfParser {
    readonly FileStream fs;
    readonly long fileLen;
    readonly CancellationToken token;
    readonly Dictionary<int,XrefEntry> xref;
    readonly Dictionary<int,object> objCache;
    readonly Dictionary<int,Dictionary<int,byte[]>> objStmCache;
    readonly Queue<int> objStmOrder;
    readonly int objCacheMax;
    readonly int objStmCacheMax;
    readonly byte[] smallReadBuf=new byte[4096];
    PdfDict trailer;

    public Dictionary<int,XrefEntry> Xref { get { return xref; } }
    public PdfDict Trailer { get { return trailer; } }

    public FastPdfParser(FileStream stream,CancellationToken ct) {
     fs=stream;
     fileLen=stream.Length;
     token=ct;
     xref=new Dictionary<int,XrefEntry>();
     objCache=new Dictionary<int,object>();
     objStmCache=new Dictionary<int,Dictionary<int,byte[]>>();
     objStmOrder=new Queue<int>();
     objCacheMax=32768;
     objStmCacheMax=256;
    }

    public FastPdfParser(FileStream stream,CancellationToken ct,Dictionary<int,XrefEntry> existingXref,PdfDict existingTrailer,Dictionary<int,object> sharedObjCache,Dictionary<int,Dictionary<int,byte[]>> sharedObjStmCache,Queue<int> sharedObjStmOrder,int maxObjCache,int maxObjStmCache) {
     fs=stream;
     fileLen=stream.Length;
     token=ct;
     xref=existingXref;
     trailer=existingTrailer;
     objCache=sharedObjCache;
     objStmCache=sharedObjStmCache;
     objStmOrder=sharedObjStmOrder;
     objCacheMax=maxObjCache;
     objStmCacheMax=maxObjStmCache;
    }

   public bool LoadXref(out bool encrypted) {
    encrypted=false;
    long startXref=FindStartXref();
    if(startXref<0 || startXref>=fileLen) return false;

    var visitedOffsets=new HashSet<long>();
    long nextOffset=startXref;
    int chainGuard=0;
    while(nextOffset>=0 && nextOffset<fileLen && chainGuard++<32) {
     token.ThrowIfCancellationRequested();
     if(!visitedOffsets.Add(nextOffset)) break;
     PdfDict curTrailer;
     if(!ReadXrefSection(nextOffset,out curTrailer)) return false;
     if(trailer==null) trailer=curTrailer;
     if(curTrailer.Get("Encrypt")!=null) { encrypted=true; return false; }

     long prev;
     if(TryGetLong(curTrailer.Get("Prev"),out prev) && prev>=0 && prev<fileLen) {
      nextOffset=prev;
     } else {
      break;
     }
    }
    return trailer!=null && xref.Count>0;
   }

   long FindStartXref() {
    int tailLen=(int)Math.Min(fileLen,65536);
    byte[] tail=new byte[tailLen];
    fs.Seek(fileLen-tailLen,SeekOrigin.Begin);
    int got=ReadExact(fs,tail,0,tailLen);
    string s=Encoding.GetEncoding("ISO-8859-1").GetString(tail,0,got);
    int idx=s.LastIndexOf("startxref",StringComparison.Ordinal);
    if(idx<0) return -1;
    int pos=idx+9;
    while(pos<s.Length && IsWsChar(s[pos])) pos++;
    int start=pos;
    while(pos<s.Length && s[pos]>='0' && s[pos]<='9') pos++;
    if(pos==start) return -1;
    long val;
    return Int64.TryParse(s.Substring(start,pos-start),out val)?val:-1;
   }

   bool ReadXrefSection(long offset,out PdfDict outTrailer) {
    outTrailer=null;
    int probeLen=(int)Math.Min(fileLen-offset,4096);
    if(probeLen<=4) return false;
    byte[] probe=new byte[probeLen];
    fs.Seek(offset,SeekOrigin.Begin);
    int got=ReadExact(fs,probe,0,probeLen);
    int p=0;
    SkipWs(probe,ref p,got);
    if(p+4<=got && probe[p]=='x' && probe[p+1]=='r' && probe[p+2]=='e' && probe[p+3]=='f') {
     return ReadClassicXref(offset,out outTrailer);
    }
    return ReadXrefStream(offset,out outTrailer);
   }

   static readonly byte[] TrailerPat=Encoding.ASCII.GetBytes("trailer");

   static int IndexOfAscii(byte[] data,int start,int end,byte[] pat) {
    int last=end-pat.Length;
    for(int i=start;i<=last;i++) {
     int j=0;
     while(j<pat.Length && data[i+j]==pat[j]) j++;
     if(j==pat.Length) return i;
    }
    return -1;
   }

   bool ReadClassicXref(long offset,out PdfDict outTrailer) {
    outTrailer=null;
    // Read xref table in chunks until "trailer" (O(N) byte search, up to 32 MiB)
    long pos=offset;
    var ms=new MemoryStream(16384);
    byte[] buf=new byte[32768];
    long trailerOffset=-1;
    while(pos<fileLen) {
     token.ThrowIfCancellationRequested();
     fs.Seek(pos,SeekOrigin.Begin);
     int n=fs.Read(buf,0,buf.Length);
     if(n<=0) break;
     int prevLen=(int)ms.Length;
     ms.Write(buf,0,n);
     byte[] rawBuf=ms.GetBuffer();
     int curLen=(int)ms.Length;
     int searchStart=Math.Max(0,prevLen-16);
     int tIdx=IndexOfAscii(rawBuf,searchStart,curLen,TrailerPat);
     if(tIdx>=0) {
      trailerOffset=offset+tIdx;
      break;
     }
     pos+=n;
     if(curLen>32*1024*1024) return false;
    }
    if(trailerOffset<0) return false;

    string xrefText=Encoding.GetEncoding("ISO-8859-1").GetString(ms.GetBuffer(),0,(int)(trailerOffset-offset));
    var lines=xrefText.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries);
    int li=0;
    while(li<lines.Length && lines[li].Trim()!="xref") li++;
    if(li>=lines.Length) return false;
    li++;
    while(li<lines.Length) {
     string header=lines[li].Trim();
     li++;
     if(header.Length==0) continue;
     var parts=header.Split(new[]{' ','\t'},StringSplitOptions.RemoveEmptyEntries);
     if(parts.Length<2) continue;
     int first,count;
     if(!Int32.TryParse(parts[0],out first) || !Int32.TryParse(parts[1],out count) || count<0 || count>500000) return false;
     for(int i=0;i<count && li<lines.Length;i++,li++) {
      string row=lines[li].Trim();
      if(row.Length<18) continue;
      var rp=row.Split(new[]{' ','\t'},StringSplitOptions.RemoveEmptyEntries);
      if(rp.Length>=3 && rp[2]=="n") {
       long off; int gen;
       if(Int64.TryParse(rp[0],out off) && Int32.TryParse(rp[1],out gen)) {
        int objNum=first+i;
        if(!xref.ContainsKey(objNum)) xref[objNum]=new XrefEntry { Type=1, Field1=off, Field2=gen };
       }
      }
     }
    }

    // Parse trailer dictionary
    int tLen=(int)Math.Min(fileLen-trailerOffset,65536);
    byte[] tBuf=new byte[tLen];
    fs.Seek(trailerOffset,SeekOrigin.Begin);
    int tGot=ReadExact(fs,tBuf,0,tLen);
    var lex=new PdfLexer(tBuf,0,tGot);
    string kw=lex.ReadWord();
    if(kw!="trailer") return false;
    outTrailer=lex.ReadObject() as PdfDict;
    if(outTrailer==null) return false;

    // Hybrid-reference PDF: trailer may also have /XRefStm
    long xrefStmOff;
    if(TryGetLong(outTrailer.Get("XRefStm"),out xrefStmOff) && xrefStmOff>=0 && xrefStmOff<fileLen) {
     PdfDict ignored;
     ReadXrefStream(xrefStmOff,out ignored);
    }
    return true;
   }

   bool ReadXrefStream(long offset,out PdfDict outTrailer) {
    outTrailer=null;
    object obj=ReadIndirectObjectAt(offset);
    var dict=obj as PdfDict;
    if(dict==null || !dict.HasStream) return false;
    var typeName=dict.Get("Type") as PdfName;
    if(typeName==null || typeName.Value!="XRef") return false;
    outTrailer=dict;
    if(dict.Get("Encrypt")!=null) return true;

    var wArr=dict.Get("W") as List<object>;
    if(wArr==null || wArr.Count<3) return false;
    int w0,w1,w2;
    if(!TryGetInt(wArr[0],out w0) || !TryGetInt(wArr[1],out w1) || !TryGetInt(wArr[2],out w2)) return false;
    int entrySize=w0+w1+w2;
    if(w0<0 || w1<0 || w2<0 || entrySize<=0 || w0>8 || w1>8 || w2>8) return false;

    byte[] raw=ReadDecodedStream(dict);
    if(raw==null) return false;

    int sizeVal;
    if(!TryGetInt(dict.Get("Size"),out sizeVal)) sizeVal=0;
    var indexList=new List<int>();
    var idxArr=dict.Get("Index") as List<object>;
    if(idxArr!=null && idxArr.Count>=2 && (idxArr.Count%2)==0) {
     for(int i=0;i<idxArr.Count;i++) {
      int iv;
      if(!TryGetInt(idxArr[i],out iv)) return false;
      indexList.Add(iv);
     }
    } else {
     indexList.Add(0);
     indexList.Add(sizeVal);
    }

    int pos=0;
    for(int s=0;s<indexList.Count;s+=2) {
     int first=indexList[s];
     int count=indexList[s+1];
     for(int i=0;i<count;i++) {
      if(pos+entrySize>raw.Length) break;
      long t=w0==0?1:ReadBigEndian(raw,pos,w0);
      long f1=w1==0?0:ReadBigEndian(raw,pos+w0,w1);
      long f2=w2==0?0:ReadBigEndian(raw,pos+w0+w1,w2);
      pos+=entrySize;
      int objNum=first+i;
      if((t==1 || t==2) && !xref.ContainsKey(objNum)) {
       xref[objNum]=new XrefEntry { Type=(int)t, Field1=f1, Field2=(int)f2 };
      }
     }
    }
    return true;
   }

   static long ReadBigEndian(byte[] buf,int offset,int len) {
    long v=0;
    for(int i=0;i<len;i++) v=(v<<8)|buf[offset+i];
    return v;
   }

   object Resolve(object val) {
    var r=val as PdfRef;
    if(r==null) return val;
    return ReadIndirectObject(r.ObjNum);
   }

   readonly HashSet<int> resolvingObjects=new HashSet<int>();

   object ReadIndirectObject(int objNum) {
    object cached;
    if(objCache.TryGetValue(objNum,out cached)) return cached;
    XrefEntry entry;
    if(!xref.TryGetValue(objNum,out entry)) return null;
    if(resolvingObjects.Count>=64 || !resolvingObjects.Add(objNum)) return null;
    object result=null;
    try {
     if(entry.Type==1) {
      result=ReadIndirectObjectAt(entry.Field1);
     } else if(entry.Type==2) {
      result=ReadCompressedObject((int)entry.Field1,objNum);
     }
    } finally {
     resolvingObjects.Remove(objNum);
    }
    if(objCache.Count>=objCacheMax) objCache.Clear();
    var dict=result as PdfDict;
    if(dict!=null) dict.ObjectNumber=objNum;
    objCache[objNum]=result;
    return result;
   }

   object ReadCompressedObject(int objStmNum,int targetObjNum) {
    Dictionary<int,byte[]> map;
    if(!objStmCache.TryGetValue(objStmNum,out map)) {
     map=new Dictionary<int,byte[]>();
     var stmDict=ReadIndirectObject(objStmNum) as PdfDict;
     if(stmDict!=null && stmDict.HasStream) {
      int nCount,firstOff;
      if(TryGetInt(Resolve(stmDict.Get("N")),out nCount) && TryGetInt(Resolve(stmDict.Get("First")),out firstOff) && nCount>0 && nCount<100000 && firstOff>=0) {
       byte[] data=ReadDecodedStream(stmDict);
       if(data!=null && firstOff<=data.Length) {
        var hdrLex=new PdfLexer(data,0,firstOff);
        var pairs=new List<int>(nCount*2);
        for(int i=0;i<nCount;i++) {
         object oNum=hdrLex.ReadObject();
         object oOff=hdrLex.ReadObject();
         int num,relOff;
         if(TryGetInt(oNum,out num) && TryGetInt(oOff,out relOff)) {
          pairs.Add(num);
          pairs.Add(relOff);
         } else break;
        }
        for(int i=0;i<pairs.Count;i+=2) {
         int num=pairs[i];
         int start=firstOff+pairs[i+1];
         int end=(i+2<pairs.Count)?firstOff+pairs[i+3]:data.Length;
         if(start>=firstOff && start<end && end<=data.Length) {
          byte[] slice=new byte[end-start];
          Buffer.BlockCopy(data,start,slice,0,slice.Length);
          map[num]=slice;
         }
        }
       }
      }
     }
     if(objStmCache.Count>=objStmCacheMax && objStmOrder.Count>0) {
      int evict=objStmOrder.Dequeue();
      objStmCache.Remove(evict);
     }
     objStmCache[objStmNum]=map;
     objStmOrder.Enqueue(objStmNum);
    }
    byte[] objBytes;
    if(!map.TryGetValue(targetObjNum,out objBytes)) return null;
    var lex=new PdfLexer(objBytes,0,objBytes.Length);
    return lex.ReadObject();
   }

   sealed class ExportObject {
    public byte[] Body;
    public byte[] StreamBytes; // generated render-only image tiles; original streams keep their file offsets
    public object Value;
    public int Generation;
    public long StreamOffset=-1,StreamLength;
   }

   ExportObject ReadExportObject(int number) {
    token.ThrowIfCancellationRequested();
    XrefEntry entry;
    if(!xref.TryGetValue(number,out entry)) throw new InvalidDataException("Missing PDF page dependency.");
    object value=ReadIndirectObject(number);
    byte[] body=null;
    if(entry.Type==2) {
     Dictionary<int,byte[]> objects;
     // Parsed dictionaries can outlive the raw ObjStm LRU entry. Reload its bytes on demand.
     if(!objStmCache.TryGetValue((int)entry.Field1,out objects)) {
      ReadCompressedObject((int)entry.Field1,number);
      objStmCache.TryGetValue((int)entry.Field1,out objects);
     }
     if(objects==null || !objects.TryGetValue(number,out body))
      throw new InvalidDataException("Missing compressed PDF page dependency.");
    } else if(entry.Type==1) {
     for(int attempt=0;attempt<ReadStepSizes.Length;attempt++) {
      int length=(int)Math.Min(fileLen-entry.Field1,ReadStepSizes[attempt]);
      if(length<=0) break;
      // Export buffers must survive resolving indirect stream lengths.
      byte[] buffer=new byte[length];
      fs.Seek(entry.Field1,SeekOrigin.Begin);
      int got=ReadExact(fs,buffer,0,length);
      var lexer=new PdfLexer(buffer,0,got);
      int foundNumber,foundGeneration;
      if(!TryGetInt(lexer.ReadObject(),out foundNumber) || !TryGetInt(lexer.ReadObject(),out foundGeneration) ||
         lexer.ReadWord()!="obj" || foundNumber!=number || foundGeneration!=entry.Field2)
       throw new InvalidDataException("Invalid PDF page dependency header.");
      int start=lexer.Position;
      lexer.ReadObject();
      if(lexer.HitEnd) continue;
      body=new byte[lexer.Position-start];
      Buffer.BlockCopy(buffer,start,body,0,body.Length);
      break;
     }
    }
    if(body==null) throw new InvalidDataException("PDF page dependency is too large or incomplete.");
    var result=new ExportObject {Body=body,Value=value,Generation=entry.Type==1?entry.Field2:0};
    var dictionary=value as PdfDict;
    if(dictionary!=null && dictionary.HasStream) {
     if(dictionary.StreamOffset<0 || dictionary.StreamLength<0 || dictionary.StreamLength>MaxIsolatedPageBytes ||
        dictionary.StreamOffset>fileLen-dictionary.StreamLength)
      throw new InvalidDataException("Invalid PDF page dependency stream.");
     result.StreamOffset=dictionary.StreamOffset;
     result.StreamLength=dictionary.StreamLength;
    }
    return result;
   }

   static Dictionary<string,byte[]> DictionaryMembers(byte[] body) {
    var result=new Dictionary<string,byte[]>(StringComparer.Ordinal);
    var lexer=new PdfLexer(body,0,body.Length);
    lexer.SkipWsAndComments();
    if(lexer.Position+2>body.Length || body[lexer.Position]!='<' || body[lexer.Position+1]!='<')
     throw new InvalidDataException("Invalid PDF page dictionary.");
    lexer.Position+=2;
    while(lexer.Position<body.Length) {
     lexer.SkipWsAndComments();
     if(lexer.Position+1<body.Length && body[lexer.Position]=='>' && body[lexer.Position+1]=='>') return result;
     int start=lexer.Position;
     var key=lexer.ReadObject() as PdfName;
     if(key==null) break;
     int before=lexer.Position;
     lexer.ReadObject();
     if(lexer.HitEnd || lexer.Position<=before) break;
     byte[] bytes=new byte[lexer.Position-start];
     Buffer.BlockCopy(body,start,bytes,0,bytes.Length);
     result[key.Value]=bytes;
    }
    throw new InvalidDataException("Incomplete PDF page dictionary.");
   }

   static void ExportAscii(Stream output,string value) {
    byte[] bytes=Encoding.ASCII.GetBytes(value);
    output.Write(bytes,0,bytes.Length);
   }

   static byte[] ExportDictionary(Dictionary<string,byte[]> members) {
    using(var output=new MemoryStream()) {
     ExportAscii(output,"<<\n");
     foreach(var member in members.Values) {output.Write(member,0,member.Length);output.WriteByte(10);}
     ExportAscii(output,">>");
     return output.ToArray();
    }
   }

   void AddExportReferences(object value,Queue<int> pending,HashSet<int> seen,int depth) {
    if(depth>64) throw new InvalidDataException("PDF page dependency nesting limit exceeded.");
    var reference=value as PdfRef;
    if(reference!=null) {if(seen.Add(reference.ObjNum)) pending.Enqueue(reference.ObjNum);return;}
    var dictionary=value as PdfDict;
    if(dictionary!=null) {foreach(var child in dictionary.Map.Values) AddExportReferences(child,pending,seen,depth+1);return;}
    var list=value as List<object>;
    if(list!=null) foreach(var child in list) AddExportReferences(child,pending,seen,depth+1);
   }

   // Preserve original object bytes, compressed streams, fonts, annotations and optional-content settings.
   // Only the page tree is replaced; image/metadata strings are never decoded and re-encoded.
   public byte[] BuildSinglePage(int pageIndex) {
    return BuildSinglePageCore(pageIndex,false,0);
   }

   public byte[] BuildRenderPage(int pageIndex) {
    return BuildSinglePageCore(pageIndex,true,0);
   }

   public byte[] BuildTextOverlayPage(int pageIndex,int imageNumber) {
    if(imageNumber<=0) throw new InvalidDataException("Invalid PDF overlay image reference.");
    return BuildSinglePageCore(pageIndex,false,imageNumber);
   }

   byte[] BuildSinglePageCore(int pageIndex,bool tileLongImages,int omittedImage) {
    PdfDict page;int rotation;object resources;
    if(!TryFindPage(pageIndex,out page,out rotation,out resources) || page.ObjectNumber<=0)
     throw new InvalidDataException("PDF page was not found for isolation.");
    int maximum=xref.Keys.Max();
    if(maximum>Int32.MaxValue-3) throw new InvalidDataException("PDF object number limit exceeded.");
    int catalogNumber=maximum+1,pagesNumber=maximum+2;
    var pageObject=ReadExportObject(page.ObjectNumber);
    var pageMembers=DictionaryMembers(pageObject.Body);
    pageMembers["Parent"]=Encoding.ASCII.GetBytes("/Parent "+pagesNumber+" 0 R");
    var inherited=new HashSet<string>(new[]{"Resources","MediaBox","CropBox","Rotate"},StringComparer.Ordinal);
    inherited.ExceptWith(pageMembers.Keys);
    PdfDict parent=Resolve(page.Get("Parent")) as PdfDict;
    var parents=new HashSet<int>();
    while(parent!=null && inherited.Count>0 && parents.Count<64 && parents.Add(parent.ObjectNumber)) {
     var parentMembers=DictionaryMembers(ReadExportObject(parent.ObjectNumber).Body);
     foreach(string key in inherited.ToArray()) {
      byte[] bytes;
      if(parentMembers.TryGetValue(key,out bytes)) {pageMembers[key]=bytes;inherited.Remove(key);}
     }
     parent=Resolve(parent.Get("Parent")) as PdfDict;
    }
    if(!pageMembers.ContainsKey("Resources") || !pageMembers.ContainsKey("MediaBox"))
     throw new InvalidDataException("PDF page inherited resources or dimensions are missing.");
    pageObject.Body=ExportDictionary(pageMembers);
    pageObject.Value=new PdfLexer(pageObject.Body,0,pageObject.Body.Length).ReadObject();

    var catalogMembers=new Dictionary<string,byte[]>(StringComparer.Ordinal);
    catalogMembers["Type"]=Encoding.ASCII.GetBytes("/Type /Catalog");
    catalogMembers["Pages"]=Encoding.ASCII.GetBytes("/Pages "+pagesNumber+" 0 R");
    var originalCatalog=Resolve(trailer.Get("Root")) as PdfDict;
    if(originalCatalog!=null) {
     var originalMembers=DictionaryMembers(ReadExportObject(originalCatalog.ObjectNumber).Body);
     foreach(string key in new[]{"OCProperties","OutputIntents"}) {
      byte[] bytes;if(originalMembers.TryGetValue(key,out bytes)) catalogMembers[key]=bytes;
     }
    }
    byte[] catalogBody=ExportDictionary(catalogMembers);
    var objects=new Dictionary<int,ExportObject>();objects[page.ObjectNumber]=pageObject;
    var pending=new Queue<int>();
    var seen=new HashSet<int>(new[]{page.ObjectNumber,catalogNumber,pagesNumber});
    AddExportReferences(pageObject.Value,pending,seen,0);
    AddExportReferences(new PdfLexer(catalogBody,0,catalogBody.Length).ReadObject(),pending,seen,0);
    long estimated=pageObject.Body.Length+catalogBody.Length+1024;
    while(pending.Count>0) {
     token.ThrowIfCancellationRequested();
     if(seen.Count>8192) throw new InvalidDataException("PDF page dependency count limit exceeded.");
     int number=pending.Dequeue();
     var item=ReadExportObject(number);
     var dict=item.Value as PdfDict;
     var type=dict!=null?Resolve(dict.Get("Type")) as PdfName:null;
     if(type!=null && (type.Value=="Page" || type.Value=="Pages"))
      throw new InvalidDataException("PDF page dependency crosses into another page tree.");
     estimated+=item.Body.Length+item.StreamLength+128;
     if(estimated>MaxIsolatedPageBytes) throw new InvalidDataException("PDF page dependency byte limit exceeded.");
     objects[number]=item;
     AddExportReferences(item.Value,pending,seen,0);
    }
    objects[catalogNumber]=new ExportObject {Body=catalogBody};
    objects[pagesNumber]=new ExportObject {Body=Encoding.ASCII.GetBytes("<< /Type /Pages /Count 1 /Kids ["+page.ObjectNumber+" "+pageObject.Generation+" R] >>")};
    if(omittedImage>0) {
     ExportObject image;
     if(!objects.TryGetValue(omittedImage,out image)) throw new InvalidDataException("PDF overlay base image was not found.");
     image.Body=Encoding.ASCII.GetBytes("<< /Type /XObject /Subtype /Form /BBox [0 0 1 1] /Resources << >> /Length 0 >>");
     image.StreamOffset=-1;image.StreamBytes=new byte[0];
    }
    int lastNumber=maximum+2;
    if(tileLongImages) TileLongRenderImages(objects,ref lastNumber,ref estimated);
    using(var output=new MemoryStream()) {
     ExportAscii(output,"%PDF-1.7\n% BlinkView temporary single-page render\n");
     var offsets=new Dictionary<int,long>();
     byte[] buffer=new byte[65536];
     foreach(int number in objects.Keys.OrderBy(n=>n)) {
      token.ThrowIfCancellationRequested();
      var item=objects[number];offsets[number]=output.Position;
      ExportAscii(output,number+" "+item.Generation+" obj\n");
      output.Write(item.Body,0,item.Body.Length);
      if(item.StreamBytes!=null) {
       ExportAscii(output,"\nstream\n");
       output.Write(item.StreamBytes,0,item.StreamBytes.Length);
       ExportAscii(output,"\nendstream");
      } else if(item.StreamOffset>=0) {
       ExportAscii(output,"\nstream\n");fs.Seek(item.StreamOffset,SeekOrigin.Begin);
       long remaining=item.StreamLength;
       while(remaining>0) {
        token.ThrowIfCancellationRequested();
        int n=fs.Read(buffer,0,(int)Math.Min(buffer.Length,remaining));
        if(n<=0) throw new EndOfStreamException();
        output.Write(buffer,0,n);remaining-=n;
       }
       ExportAscii(output,"\nendstream");
      }
      ExportAscii(output,"\nendobj\n");
     }
     long xrefOffset=output.Position;
     ExportAscii(output,"xref\n0 1\n0000000000 65535 f \n");
     int[] numbers=objects.Keys.OrderBy(n=>n).ToArray();
     for(int i=0;i<numbers.Length;) {
      int end=i+1;while(end<numbers.Length && numbers[end]==numbers[end-1]+1) end++;
      ExportAscii(output,numbers[i]+" "+(end-i)+"\n");
      for(;i<end;i++) ExportAscii(output,offsets[numbers[i]].ToString("D10",System.Globalization.CultureInfo.InvariantCulture)+" "+objects[numbers[i]].Generation.ToString("D5",System.Globalization.CultureInfo.InvariantCulture)+" n \n");
     }
     ExportAscii(output,"trailer\n<< /Size "+((long)lastNumber+1)+" /Root "+catalogNumber+" 0 R >>\nstartxref\n"+xrefOffset+"\n%%EOF\n");
     if(output.Length>MaxIsolatedPageBytes) throw new InvalidDataException("PDF isolated page byte limit exceeded.");
     return output.ToArray();
    }
   }

   // Windows.Data.Pdf softens very tall image XObjects even when its final bitmap
   // has enough pixels. Present the same decoded pixels as small, lossless RGB tiles
   // in a unit-square Form, leaving every page drawing operation and overlay intact.
   void TileLongRenderImages(Dictionary<int,ExportObject> objects,ref int lastNumber,ref long estimated) {
    long decodedPixels=0;
    foreach(var entry in objects.ToArray()) {
     token.ThrowIfCancellationRequested();
     var item=entry.Value;
     var image=item.Value as PdfDict;
     var subtype=image!=null?Resolve(image.Get("Subtype")) as PdfName:null;
     if(subtype==null || subtype.Value!="Image" || !IsValidBaseJpeg(image)) continue;
     var color=Resolve(image.Get("ColorSpace")) as PdfName;
     int w,h,bpc;
     if(color==null || color.Value!="DeviceRGB" || image.Get("DecodeParms")!=null || image.Get("Alternates")!=null ||
        image.Get("OPI")!=null || image.Get("SMaskInData")!=null ||
        !TryGetInt(Resolve(image.Get("Width")),out w) || !TryGetInt(Resolve(image.Get("Height")),out h) ||
        !TryGetInt(Resolve(image.Get("BitsPerComponent")),out bpc) || bpc!=8 || w<=0 || w>4096 ||
        h<=TallImagePolicy.MaxSliceHeight || h>65536 || (long)w*h>32000000-decodedPixels) continue;
     try {
      byte[] jpeg=ReadRawStream(image,MaxIsolatedPageBytes);
      if(jpeg==null) continue;
      using(var input=new MemoryStream(jpeg,false)) {
       var decoder=BitmapDecoder.Create(input,BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.OnLoad);
       BitmapSource rgb=decoder.Frames[0];
       if(rgb.PixelWidth!=w || rgb.PixelHeight!=h) continue;
       if(rgb.Format!=PixelFormats.Rgb24) rgb=new FormatConvertedBitmap(rgb,PixelFormats.Rgb24,null,0);
       var added=new Dictionary<int,ExportObject>();
       var resources=new StringBuilder("<< /XObject << ");
       var content=new StringBuilder();
       var originalMembers=DictionaryMembers(item.Body);
       int stride=checked(w*3),nextNumber=lastNumber;
       byte[] pixels=new byte[checked(stride*(TallImagePolicy.MaxSliceHeight+2))];
       long addedBytes=0;
       for(int y=0;y<h;y+=TallImagePolicy.MaxSliceHeight) {
        token.ThrowIfCancellationRequested();
        if(nextNumber>=Int32.MaxValue-1 || objects.Count+added.Count>=8192) throw new InvalidDataException("PDF render tile object limit exceeded.");
        int visibleH=Math.Min(TallImagePolicy.MaxSliceHeight,h-y);
        // Overlap retains interpolation neighbors; the isolated Form group makes
        // external opacity/blending apply once, rather than twice in the overlap.
        int readY=Math.Max(0,y-1),readEnd=Math.Min(h,y+visibleH+1),readH=readEnd-readY;
        rgb.CopyPixels(new Int32Rect(0,readY,w,readH),pixels,stride,0);
        byte[] compressed=CompressRenderTile(pixels,checked(stride*readH));
        addedBytes+=compressed.Length+512;
        if(estimated+addedBytes>MaxIsolatedPageBytes) throw new InvalidDataException("PDF render tile byte limit exceeded.");
        int number=++nextNumber;
        string header="/Type /XObject /Subtype /Image /Width "+w+" /Height "+readH+" /BitsPerComponent 8 /ColorSpace /DeviceRGB /Filter /FlateDecode /Length "+compressed.Length;
        byte[] headerBytes=Encoding.ASCII.GetBytes("<< "+header+" >>");
        var members=DictionaryMembers(headerBytes);
        foreach(string key in new[]{"Interpolate","Intent"}) {byte[] bytes;if(originalMembers.TryGetValue(key,out bytes)) members[key]=bytes;}
        added[number]=new ExportObject {Body=ExportDictionary(members),StreamBytes=compressed};
        string name="Tile"+added.Count;
        resources.Append('/').Append(name).Append(' ').Append(number).Append(" 0 R ");
        content.AppendFormat(System.Globalization.CultureInfo.InvariantCulture,
         "q 1 0 0 {0:0.############} 0 {1:0.############} cm /{2} Do Q\n",readH/(double)h,(h-readEnd)/(double)h,name);
       }
       resources.Append(">> >>");
       byte[] formContent=Encoding.ASCII.GetBytes(content.ToString());
       var form=DictionaryMembers(Encoding.ASCII.GetBytes("<< /Type /XObject /Subtype /Form /BBox [0 0 1 1] /Group << /S /Transparency /I true >> /Resources "+resources+" /Length "+formContent.Length+" >>"));
       foreach(string key in new[]{"OC","Metadata","StructParent"}) {byte[] bytes;if(originalMembers.TryGetValue(key,out bytes)) form[key]=bytes;}
       // Commit only after all tiles have been decoded and compressed successfully.
       item.Body=ExportDictionary(form);item.StreamOffset=-1;item.StreamBytes=formContent;
       foreach(var tile in added) objects[tile.Key]=tile.Value;
       lastNumber=nextNumber;estimated+=addedBytes+formContent.Length;decodedPixels+=(long)w*h;
      }
     } catch(OperationCanceledException) {throw;}
     catch(OutOfMemoryException) {throw;}
     catch(Exception ex) {AppLog.Write("PDF","Long image tiling skipped; original page content retained.",ex);}
    }
   }

   byte[] CompressRenderTile(byte[] pixels,int length) {
    using(var output=new MemoryStream()) {
     output.WriteByte(0x78);output.WriteByte(0x01);
     using(var deflate=new DeflateStream(output,CompressionLevel.Fastest,true)) {
      for(int start=0;start<length;start+=65536) {
       token.ThrowIfCancellationRequested();
       deflate.Write(pixels,start,Math.Min(65536,length-start));
      }
     }
     uint a=1,b=0;
     for(int start=0;start<length;start+=5552) {
      int end=Math.Min(length,start+5552);
      for(int i=start;i<end;i++) {a+=pixels[i];b+=a;}
      a%=65521;b%=65521;
     }
     uint adler=(b<<16)|a;
     for(int shift=24;shift>=0;shift-=8) output.WriteByte((byte)(adler>>shift));
     return output.ToArray();
    }
   }

   static readonly int[] ReadStepSizes=new[]{4096,32768,262144,2097152,8388608};

   object ReadIndirectObjectAt(long offset) {
    if(offset<0 || offset>=fileLen) return null;
    for(int attempt=0;attempt<ReadStepSizes.Length;attempt++) {
     int targetLen=ReadStepSizes[attempt];
     int readLen=(int)Math.Min(fileLen-offset,targetLen);
     byte[] buf=(attempt==0 && readLen<=smallReadBuf.Length)?smallReadBuf:new byte[readLen];
     fs.Seek(offset,SeekOrigin.Begin);
     int got=ReadExact(fs,buf,0,readLen);
     var lex=new PdfLexer(buf,0,got);
     object o1=lex.ReadObject();
     object o2=lex.ReadObject();
     string kw=lex.ReadWord();
     if(o1==null || o2==null || kw!="obj") {
      if(lex.HitEnd && offset+got<fileLen && attempt+1<ReadStepSizes.Length) continue;
      return null;
     }
     object val=lex.ReadObject();
     if(lex.HitEnd && offset+got<fileLen && attempt+1<ReadStepSizes.Length) continue;
     var dict=val as PdfDict;
     if(dict!=null) {
      int saved=lex.Position;
      string maybeStream=lex.ReadWord();
      if(lex.HitEnd && maybeStream!="stream" && offset+got<fileLen && attempt+1<ReadStepSizes.Length) continue;
      if(maybeStream=="stream") {
       int p=lex.Position;
       while(p<got && (buf[p]==' ' || buf[p]=='\t')) p++;
       if(p<got && buf[p]=='\r') {
        p++;
        if(p<got && buf[p]=='\n') p++;
       } else if(p<got && buf[p]=='\n') {
        p++;
       }
       dict.HasStream=true;
       dict.StreamOffset=offset+p;
       if(p<got) {
        int avail=Math.Min(3,got-p);
        dict.StreamHeadLen=avail;
        if(avail>=1) dict.StreamHead0=buf[p];
        if(avail>=2) dict.StreamHead1=buf[p+1];
        if(avail>=3) dict.StreamHead2=buf[p+2];
       }
       long len;
       object lenObj=dict.Get("Length");
       // Resolving an indirect length can reuse smallReadBuf for a different object.
       // The absolute stream offset remains valid, but buf can no longer supply inline bytes.
       bool indirectLength=lenObj is PdfRef;
       if(indirectLength) lenObj=Resolve(lenObj);
       if(TryGetLong(lenObj,out len) && len>=0 && dict.StreamOffset+len<=fileLen) {
        dict.StreamLength=len;
        if(!indirectLength && len<=4096 && p+len<=got) {
         byte[] inlineCopy=new byte[(int)len];
         Buffer.BlockCopy(buf,p,inlineCopy,0,(int)len);
         dict.InlineStream=inlineCopy;
        }
       }
      } else {
       lex.Position=saved;
      }
     }
     return val;
    }
    return null;
   }

   byte[] ReadRawStream(PdfDict dict,long maxBytes) {
    if(dict==null || !dict.HasStream || dict.StreamOffset<0 || dict.StreamLength<0 || dict.StreamLength>maxBytes) return null;
    if(dict.InlineStream!=null && dict.InlineStream.Length==dict.StreamLength) return dict.InlineStream;
    if(dict.StreamOffset+dict.StreamLength>fileLen) return null;
    byte[] raw=new byte[dict.StreamLength];
    fs.Seek(dict.StreamOffset,SeekOrigin.Begin);
    if(ReadExact(fs,raw,0,raw.Length)!=raw.Length) return null;
    return raw;
   }

   byte[] ReadDecodedStream(PdfDict dict) {
    byte[] raw=ReadRawStream(dict,MaxDecompressBytes);
    if(raw==null) return null;
    object filterObj=Resolve(dict.Get("Filter"));
    string filter=null;
    if(filterObj is PdfName) {
     filter=((PdfName)filterObj).Value;
    } else if(filterObj is List<object>) {
     var list=(List<object>)filterObj;
     if(list.Count==0) filter=null;
     else if(list.Count==1 && list[0] is PdfName) filter=((PdfName)list[0]).Value;
     else return null; // chained filters not needed for Track 1
    }
    if(filter==null) return raw;
    if(filter!="FlateDecode" && filter!="Fl") return null;

    byte[] inflated=DecompressZlib(raw,MaxDecompressBytes);
    if(inflated==null) return null;

    object parmsObj=Resolve(dict.Get("DecodeParms"));
    var parms=parmsObj as PdfDict;
    if(parms==null) {
     var parmsList=parmsObj as List<object>;
     if(parmsList!=null && parmsList.Count==1) parms=Resolve(parmsList[0]) as PdfDict;
    }
    if(parms!=null) {
     int predictor;
     if(TryGetInt(Resolve(parms.Get("Predictor")),out predictor) && predictor>=10 && predictor<=15) {
      int columns=1,colors=1,bpc=8,tmp;
      if(TryGetInt(Resolve(parms.Get("Columns")),out tmp) && tmp>0) columns=tmp;
      if(TryGetInt(Resolve(parms.Get("Colors")),out tmp) && tmp>0) colors=tmp;
      if(TryGetInt(Resolve(parms.Get("BitsPerComponent")),out tmp) && tmp>0) bpc=tmp;
      inflated=UnpredictPng(inflated,columns,colors,bpc);
     } else if(predictor>1) {
      return null;
     }
    }
    return inflated;
   }

   public int GetDeclaredPageCount() {
    var rootDict=Resolve(trailer.Get("Root")) as PdfDict;
    if(rootDict==null) return -1;
    var pagesDict=Resolve(rootDict.Get("Pages")) as PdfDict;
    if(pagesDict==null) return -1;
    int count;
    if(TryGetInt(Resolve(pagesDict.Get("Count")),out count) && count>0 && count<=MaxPages) return count;
    return -1;
   }

   public bool TryFindPage(int targetIndex,out PdfDict pageDict,out int rotation,out object resourcesObj) {
    pageDict=null; rotation=0; resourcesObj=null;
    if(targetIndex<0) return false;
    var rootDict=Resolve(trailer.Get("Root")) as PdfDict;
    if(rootDict==null) return false;
    var pagesDict=Resolve(rootDict.Get("Pages")) as PdfDict;
    if(pagesDict==null) return false;
    var visited=new HashSet<object>();
    int rem=targetIndex;
    return FindPageInNode(pagesDict,0,null,0,visited,ref rem,out pageDict,out rotation,out resourcesObj);
   }

   bool FindPageInNode(PdfDict node,int inheritedRotate,object inheritedResources,int depth,HashSet<object> visited,ref int remaining,out PdfDict pageDict,out int outRotate,out object outResources) {
    token.ThrowIfCancellationRequested();
    pageDict=null; outRotate=inheritedRotate; outResources=inheritedResources;
    if(node==null || depth>64 || !visited.Add(node)) return false;

    int rot=inheritedRotate;
    int ownRot;
    if(TryGetInt(Resolve(node.Get("Rotate")),out ownRot)) {
     rot=((ownRot%360)+360)%360;
     if(rot!=0 && rot!=90 && rot!=180 && rot!=270) rot=0;
    }
    object res=node.Get("Resources")??inheritedResources;

    var typeName=Resolve(node.Get("Type")) as PdfName;
    if(typeName!=null && typeName.Value=="Page") {
     if(remaining==0) {
      pageDict=node;
      outRotate=rot;
      outResources=res;
      return true;
     }
     remaining--;
     return false;
    }

    if(typeName!=null && typeName.Value=="Pages") {
     int nodeCount;
     bool hasCount=TryGetInt(Resolve(node.Get("Count")),out nodeCount) && nodeCount>=0;
     if(hasCount && remaining>=nodeCount) {
      remaining-=nodeCount;
      return false;
     }
     var kids=Resolve(node.Get("Kids")) as List<object>;
     if(kids==null) return false;

     if(hasCount && nodeCount==kids.Count && remaining<kids.Count) {
      var direct=Resolve(kids[remaining]) as PdfDict;
      if(direct!=null) {
       var dt=Resolve(direct.Get("Type")) as PdfName;
       if(dt!=null && dt.Value=="Page") {
        int dRot=rot;
        int dOwnRot;
        if(TryGetInt(Resolve(direct.Get("Rotate")),out dOwnRot)) {
         dRot=((dOwnRot%360)+360)%360;
         if(dRot!=0 && dRot!=90 && dRot!=180 && dRot!=270) dRot=0;
        }
        pageDict=direct;
        outRotate=dRot;
        outResources=direct.Get("Resources")??res;
        remaining=0;
        return true;
       }
      }
     }

     for(int i=0;i<kids.Count;i++) {
      var child=Resolve(kids[i]) as PdfDict;
      if(FindPageInNode(child,rot,res,depth+1,visited,ref remaining,out pageDict,out outRotate,out outResources)) return true;
     }
    }
    return false;
   }

   public List<PageInfo> CollectPages() {
    var rootDict=Resolve(trailer.Get("Root")) as PdfDict;
    if(rootDict==null) return null;
    var pagesDict=Resolve(rootDict.Get("Pages")) as PdfDict;
    if(pagesDict==null) return null;

    var result=new List<PageInfo>();
    var visited=new HashSet<object>();
    WalkPageNode(pagesDict,0,null,0,visited,result);
    return result;
   }

   void WalkPageNode(PdfDict node,int inheritedRotate,object inheritedResources,int depth,HashSet<object> visited,List<PageInfo> result) {
    token.ThrowIfCancellationRequested();
    if(node==null || depth>64 || result.Count>=MaxPages || !visited.Add(node)) return;

    int rot=inheritedRotate;
    int ownRot;
    if(TryGetInt(Resolve(node.Get("Rotate")),out ownRot)) {
     rot=((ownRot%360)+360)%360;
     if(rot!=0 && rot!=90 && rot!=180 && rot!=270) rot=0;
    }
    object res=node.Get("Resources")??inheritedResources;

    var typeName=Resolve(node.Get("Type")) as PdfName;
    if(typeName!=null && typeName.Value=="Pages") {
     var kids=Resolve(node.Get("Kids")) as List<object>;
     if(kids==null) return;
     for(int i=0;i<kids.Count;i++) {
      var child=Resolve(kids[i]) as PdfDict;
      WalkPageNode(child,rot,res,depth+1,visited,result);
      if(result.Count>=MaxPages) break;
     }
     return;
    }

    if(typeName!=null && typeName.Value=="Page") {
     result.Add(InspectPage(node,rot,res));
    }
   }

   struct AffineMatrix {
    public double A,B,C,D,E,F;
    public static AffineMatrix Identity { get { return new AffineMatrix { A=1, B=0, C=0, D=1, E=0, F=0 }; } }
    public static AffineMatrix Multiply(AffineMatrix lhs,AffineMatrix rhs) {
     return new AffineMatrix {
      A=lhs.A*rhs.A+lhs.B*rhs.C,
      B=lhs.A*rhs.B+lhs.B*rhs.D,
      C=lhs.C*rhs.A+lhs.D*rhs.C,
      D=lhs.C*rhs.B+lhs.D*rhs.D,
      E=lhs.E*rhs.A+lhs.F*rhs.C+rhs.E,
      F=lhs.E*rhs.B+lhs.F*rhs.D+rhs.F
     };
    }
    public static bool TryInvert(AffineMatrix m,out AffineMatrix inv) {
     inv=Identity;
     double det=m.A*m.D-m.B*m.C;
     if(Math.Abs(det)<=1e-12) return false;
     double id=1.0/det;
     inv=new AffineMatrix {
      A=m.D*id,
      B=-m.B*id,
      C=-m.C*id,
      D=m.A*id,
      E=(m.C*m.F-m.D*m.E)*id,
      F=(m.B*m.E-m.A*m.F)*id
     };
     return true;
    }
   }

   sealed class ResolvedImageDraw {
    public PdfDict Dict;
    public int ObjNum;
    public AffineMatrix Ctm;
    public double FillAlpha;
   }

   struct RawDoOp {
    public string Name;
    public AffineMatrix Ctm;
    public double FillAlpha;
   }

   public PageInfo InspectPage(PdfDict page,int rotation,object resourcesObj) {
    var info=InspectPageCore(page,rotation,resourcesObj);
    if(!info.IsFastJpeg) {
     try {
      int remaining=64;
      CollectRasterHint(Resolve(resourcesObj) as PdfDict,0,new HashSet<PdfDict>(),ref remaining,info);
      InspectNativeTextBase(page,rotation,Resolve(resourcesObj) as PdfDict,info);
     } catch(OperationCanceledException) { throw; } catch { }
    }
    return info;
   }

   object InheritedPageValue(PdfDict page,string key) {
    var seen=new HashSet<PdfDict>();
    while(page!=null && seen.Count<64 && seen.Add(page)) {
     object value=page.Get(key);
     if(value!=null) return Resolve(value);
     page=Resolve(page.Get("Parent")) as PdfDict;
    }
    return null;
   }

   void InspectNativeTextBase(PdfDict page,int rotation,PdfDict resources,PageInfo info) {
    if(rotation!=0 || resources==null || page.Get("Group")!=null) return;
    var annots=Resolve(page.Get("Annots")) as List<object>;
    if(annots!=null && annots.Count>0) return;
    var fonts=Resolve(resources.Get("Font")) as PdfDict;
    if(fonts==null || fonts.Map.Count>64) return;
    foreach(var value in fonts.Map.Values) {
     var font=Resolve(value) as PdfDict;
     var subtype=font!=null?Resolve(font.Get("Subtype")) as PdfName:null;
     if(subtype==null || subtype.Value=="Type3") return;
    }
    var ops=new List<RawDoOp>();bool hasText;
    if(!AnalyzeImageContent(page.Get("Contents"),Resolve(resources.Get("ExtGState")) as PdfDict,AffineMatrix.Identity,1.0,ops,true,out hasText) || !hasText || ops.Count!=1) return;
    var xobjects=Resolve(resources.Get("XObject")) as PdfDict;
    object reference;
    if(xobjects==null || !xobjects.Map.TryGetValue(ops[0].Name,out reference) || !(reference is PdfRef)) return;
    var image=Resolve(reference) as PdfDict;
    var kind=image!=null?Resolve(image.Get("Subtype")) as PdfName:null;
    var color=image!=null?Resolve(image.Get("ColorSpace")) as PdfName:null;
    int w,h,bpc;
    if(kind==null || kind.Value!="Image" || color==null || color.Value!="DeviceRGB" || !IsValidBaseJpeg(image) ||
       image.Get("DecodeParms")!=null || image.Get("OC")!=null || image.Get("Alternates")!=null || image.Get("OPI")!=null || image.Get("SMaskInData")!=null ||
       !TryGetInt(Resolve(image.Get("Width")),out w) || !TryGetInt(Resolve(image.Get("Height")),out h) ||
       !TryGetInt(Resolve(image.Get("BitsPerComponent")),out bpc) || bpc!=8 || w<=0 || w>4096 ||
       h<=4096 || h>65536 || (long)w*h>16000000 || ops[0].FillAlpha<0.999999) return;
    var media=InheritedPageValue(page,"MediaBox") as List<object>;
    var crop=InheritedPageValue(page,"CropBox") as List<object>;
    if(media==null || media.Count!=4) return;
    double x0,y0,x1,y1;
    if(!TryGetDouble(media[0],out x0) || !TryGetDouble(media[1],out y0) || !TryGetDouble(media[2],out x1) || !TryGetDouble(media[3],out y1) ||
       Math.Abs(x0)>1e-6 || Math.Abs(y0)>1e-6 || x1<=0 || y1<=0) return;
    if(crop!=null) {
     if(crop.Count!=4) return;
     for(int i=0;i<4;i++) {double a,b;if(!TryGetDouble(crop[i],out a) || !TryGetDouble(media[i],out b) || Math.Abs(a-b)>1e-6) return;}
    }
    var m=ops[0].Ctm;
    if(Math.Abs(m.A/x1-1)>1e-6 || Math.Abs(m.D/y1-1)>1e-6 || Math.Abs(m.B)>1e-6 || Math.Abs(m.C)>1e-6 || Math.Abs(m.E)>1e-6 || Math.Abs(m.F)>1e-6) return;
    info.NativeTextImage=((PdfRef)reference).ObjNum;
    info.JpegOffset=image.StreamOffset;info.JpegLength=image.StreamLength;
    info.RasterWidth=w;info.RasterHeight=h;
   }

   void CollectRasterHint(PdfDict resources,int depth,HashSet<PdfDict> seen,ref int remaining,PageInfo info) {
    if(resources==null || depth>4 || remaining<=0 || !seen.Add(resources)) return;
    var images=Resolve(resources.Get("XObject")) as PdfDict;
    if(images==null) return;
    foreach(var item in images.Map.Values) {
     if(remaining--<=0) break;
     token.ThrowIfCancellationRequested();
     var image=Resolve(item) as PdfDict;
     if(image==null) continue;
     var subtype=Resolve(image.Get("Subtype")) as PdfName;
     if(subtype==null) continue;
     if(subtype.Value=="Form") {
      CollectRasterHint(Resolve(image.Get("Resources")) as PdfDict,depth+1,seen,ref remaining,info);
     } else if(subtype.Value=="Image") {
      int w,h;
      if(TryGetInt(Resolve(image.Get("Width")),out w) && TryGetInt(Resolve(image.Get("Height")),out h) &&
         w>0 && h>0 && w<=1000000 && h<=1000000 && (long)w*h>(long)info.RasterWidth*info.RasterHeight) {
       info.RasterWidth=w; info.RasterHeight=h;
      }
     }
    }
   }

   PageInfo InspectPageCore(PdfDict page,int rotation,object resourcesObj) {
    var fallback=new PageInfo { IsFastJpeg=false, Rotation=rotation };
    try {
     // If page has non-empty annotations, use Track 2 so annotations remain visible
     var annots=Resolve(page.Get("Annots")) as List<object>;
     if(annots!=null && annots.Count>0) return fallback;

     var resDict=Resolve(resourcesObj) as PdfDict;
     if(resDict==null) return fallback;

     var draws=new List<ResolvedImageDraw>(4);
     if(!CollectImageDraws(page.Get("Contents"),resDict,AffineMatrix.Identity,1.0,0,draws)) return fallback;
     if(draws.Count==0) return fallback;

     var baseDraw=draws[0];
     if(baseDraw.FillAlpha<0.999) return fallback;
     int cmRot;
     if(!TryGetOrthogonalRotation(baseDraw.Ctm,out cmRot)||!BaseImageMatchesPage(page,baseDraw)) return fallback;
     int nativeWidth;
     if(draws.Count==1&&TryGetInt(Resolve(baseDraw.Dict.Get((rotation+cmRot)%180==0?"Width":"Height")),out nativeWidth)&&nativeWidth>0)
      fallback.NativeImageWidth=nativeWidth;
     if(!IsValidBaseJpeg(baseDraw.Dict)) return fallback;

     if(draws.Count==1) {
      return new PageInfo {
       IsFastJpeg=true,
       JpegOffset=baseDraw.Dict.StreamOffset,
       JpegLength=baseDraw.Dict.StreamLength,
       Rotation=(rotation+cmRot)%360
      };
     }

     // Track 1B: 1 base JPEG + 1..4 simple FlateDecode/uncompressed overlays
     AffineMatrix invBase;
     if(!AffineMatrix.TryInvert(baseDraw.Ctm,out invBase)) return fallback;

     var overlays=new OverlaySpec[draws.Count-1];
     for(int i=1;i<draws.Count;i++) {
      var ov=draws[i];
      AffineMatrix rel=AffineMatrix.Multiply(ov.Ctm,invBase);
      double scale=Math.Max(Math.Max(Math.Abs(rel.A),Math.Abs(rel.B)),Math.Max(Math.Abs(rel.C),Math.Abs(rel.D)));
      if(scale<=1e-9) return fallback;
      double eps=scale*1e-3;
      if(Math.Abs(rel.B)>eps || Math.Abs(rel.C)>eps || rel.A<=0 || rel.D<=0) return fallback;

      OverlaySpec spec;
      if(!TryBuildOverlaySpec(ov.Dict,ov.ObjNum,rel,ov.FillAlpha,out spec)) return fallback;
      overlays[i-1]=spec;
     }

     return new PageInfo {
      IsFastJpeg=true,
      JpegOffset=baseDraw.Dict.StreamOffset,
      JpegLength=baseDraw.Dict.StreamLength,
      Rotation=(rotation+cmRot)%360,
      Overlays=overlays
     };
    } catch(OperationCanceledException) {
     throw;
    } catch {
     return fallback;
    }
   }

   bool BaseImageMatchesPage(PdfDict page,ResolvedImageDraw image) {
    var box=(InheritedPageValue(page,"CropBox")??InheritedPageValue(page,"MediaBox")) as List<object>;
    double left,bottom,right,top;
    if(box==null||box.Count!=4||!TryGetDouble(box[0],out left)||!TryGetDouble(box[1],out bottom)||
       !TryGetDouble(box[2],out right)||!TryGetDouble(box[3],out top)||right<=left||top<=bottom)return false;
    double x0,y0,x1,y1;
    UnitImageBounds(image.Ctm,out x0,out y0,out x1,out y1);
    const double boxTolerance=0.25;
    return Math.Abs(x0-left)<=boxTolerance&&Math.Abs(y0-bottom)<=boxTolerance&&
     Math.Abs(x1-right)<=boxTolerance&&Math.Abs(y1-top)<=boxTolerance;
   }

   static void UnitImageBounds(AffineMatrix m,out double left,out double bottom,out double right,out double top) {
    left=m.E+Math.Min(0.0,m.A)+Math.Min(0.0,m.C);
    bottom=m.F+Math.Min(0.0,m.B)+Math.Min(0.0,m.D);
    right=left+Math.Abs(m.A)+Math.Abs(m.C);
    top=bottom+Math.Abs(m.B)+Math.Abs(m.D);
   }

   bool FormContainsImages(PdfDict form,AffineMatrix matrix,List<ResolvedImageDraw> images,int start) {
    var box=Resolve(form.Get("BBox")) as List<object>;
    double left,bottom,right,top;
    AffineMatrix inverse;
    if(box==null||box.Count!=4||!TryGetDouble(box[0],out left)||!TryGetDouble(box[1],out bottom)||
       !TryGetDouble(box[2],out right)||!TryGetDouble(box[3],out top)||!AffineMatrix.TryInvert(matrix,out inverse))return false;
    for(int i=start;i<images.Count;i++) {
     double x0,y0,x1,y1;
     UnitImageBounds(AffineMatrix.Multiply(images[i].Ctm,inverse),out x0,out y0,out x1,out y1);
     const double tolerance=1e-6;
     if(x0<left-tolerance||y0<bottom-tolerance||x1>right+tolerance||y1>top+tolerance)return false;
    }
    return true;
   }

   bool CollectImageDraws(object contentsObj,PdfDict resDict,AffineMatrix baseCtm,double baseAlpha,int depth,List<ResolvedImageDraw> output) {
    if(depth>4 || resDict==null || output.Count>=5) return false;

    var xobjDict=Resolve(resDict.Get("XObject")) as PdfDict;
    if(xobjDict==null || xobjDict.Map.Count==0) return false;

    var extGStateDict=Resolve(resDict.Get("ExtGState")) as PdfDict;
    var ops=new List<RawDoOp>(4);
    if(!AnalyzeImageContent(contentsObj,extGStateDict,baseCtm,baseAlpha,ops)) return false;

    for(int i=0;i<ops.Count;i++) {
     var op=ops[i];
     object targetObj;
     if(!xobjDict.Map.TryGetValue(op.Name,out targetObj)) return false;
     int objNum=targetObj is PdfRef?((PdfRef)targetObj).ObjNum:0;
     var targetDict=Resolve(targetObj) as PdfDict;
     if(targetDict==null || !targetDict.HasStream) return false;

     var subtype=Resolve(targetDict.Get("Subtype")) as PdfName;
     if(subtype==null) return false;

     if(subtype.Value=="Form") {
      if(targetDict.Get("SMask")!=null||targetDict.Get("Group")!=null) return false;
      AffineMatrix formCtm=op.Ctm;
      var matArr=Resolve(targetDict.Get("Matrix")) as List<object>;
      if(matArr!=null && matArr.Count>=6) {
       double ma,mb,mc,md,me,mf;
       if(!TryGetDouble(matArr[0],out ma) || !TryGetDouble(matArr[1],out mb) || !TryGetDouble(matArr[2],out mc) || !TryGetDouble(matArr[3],out md) || !TryGetDouble(matArr[4],out me) || !TryGetDouble(matArr[5],out mf)) return false;
       formCtm=AffineMatrix.Multiply(new AffineMatrix { A=ma, B=mb, C=mc, D=md, E=me, F=mf },op.Ctm);
      } else if(matArr!=null && matArr.Count>=4) {
       double ma,mb,mc,md;
       if(!TryGetDouble(matArr[0],out ma) || !TryGetDouble(matArr[1],out mb) || !TryGetDouble(matArr[2],out mc) || !TryGetDouble(matArr[3],out md)) return false;
       formCtm=AffineMatrix.Multiply(new AffineMatrix { A=ma, B=mb, C=mc, D=md, E=0, F=0 },op.Ctm);
      }
      var formRes=(Resolve(targetDict.Get("Resources")) as PdfDict)??resDict;
      int firstImage=output.Count;
      if(!CollectImageDraws(targetDict,formRes,formCtm,op.FillAlpha,depth+1,output)||
         !FormContainsImages(targetDict,formCtm,output,firstImage)) return false;
      if(output.Count>5) return false;
      continue;
     }

     if(subtype.Value!="Image") return false;
     output.Add(new ResolvedImageDraw { Dict=targetDict, ObjNum=objNum, Ctm=op.Ctm, FillAlpha=op.FillAlpha });
     if(output.Count>5) return false;
    }
    return output.Count>0 && output.Count<=5;
   }

   bool IsValidBaseJpeg(PdfDict targetDict) {
    if(targetDict.StreamOffset<0 || targetDict.StreamLength<=16 || targetDict.StreamLength>MaxEntryBytes) return false;
    if(!IsSingleDctFilter(Resolve(targetDict.Get("Filter")))) return false;
    if(targetDict.Get("SMask")!=null || targetDict.Get("Mask")!=null) return false;
    object imgMask=Resolve(targetDict.Get("ImageMask"));
    if(imgMask is bool && (bool)imgMask) return false;
    if(!IsSafeJpegColorSpace(Resolve(targetDict.Get("ColorSpace")))) return false;
    var decodeArr=Resolve(targetDict.Get("Decode")) as List<object>;
    if(decodeArr!=null && !IsIdentityDecode(decodeArr)) return false;

    if(targetDict.StreamHeadLen>=3) {
     if(targetDict.StreamHead0!=0xFF || targetDict.StreamHead1!=0xD8 || targetDict.StreamHead2!=0xFF) return false;
    } else {
     byte[] magic=new byte[3];
     fs.Seek(targetDict.StreamOffset,SeekOrigin.Begin);
     if(ReadExact(fs,magic,0,3)!=3 || magic[0]!=0xFF || magic[1]!=0xD8 || magic[2]!=0xFF) return false;
    }
    return true;
   }

   bool TryBuildOverlaySpec(PdfDict imgDict,int objNum,AffineMatrix rel,double fillAlpha,out OverlaySpec spec) {
    spec=null;
    if(imgDict==null || !imgDict.HasStream || imgDict.StreamOffset<0 || imgDict.StreamLength<=0 || imgDict.StreamLength>MaxDecompressBytes) return false;
    if(imgDict.Get("Mask")!=null) return false;
    object imgMask=Resolve(imgDict.Get("ImageMask"));
    if(imgMask is bool && (bool)imgMask) return false;

    int w,h,bpc;
    if(!TryGetInt(Resolve(imgDict.Get("Width")),out w) || !TryGetInt(Resolve(imgDict.Get("Height")),out h) || w<=0 || h<=0 || w>2048 || h>2048) return false;
    if(!TryGetInt(Resolve(imgDict.Get("BitsPerComponent")),out bpc) || bpc!=8) return false;

    int comp;
    if(!TryGetOverlayColorComponents(Resolve(imgDict.Get("ColorSpace")),out comp)) return false;

    var decodeArr=Resolve(imgDict.Get("Decode")) as List<object>;
    if(decodeArr!=null && !IsIdentityDecode(decodeArr)) return false;

    double nx0=rel.E,nx1=rel.E+rel.A;
    double ny0=1.0-(rel.F+rel.D),ny1=1.0-rel.F;
    if(nx0<-0.05 || ny0<-0.05 || nx1>1.05 || ny1>1.05) return false;

    string filter;
    int pred,pCols,pColors,pBpc;
    if(!TryParseSimpleFilter(imgDict,true,out filter,out pred,out pCols,out pColors,out pBpc)) return false;

    var s=new OverlaySpec {
     ImageObjNum=objNum,
     StreamOffset=imgDict.StreamOffset,
     StreamLength=imgDict.StreamLength,
     Width=w, Height=h, Components=comp,
     Filter=filter,
     Predictor=pred, PredCols=pCols, PredColors=pColors, PredBpc=pBpc,
     NormX0=nx0,
     NormX1=nx1,
     NormY0=ny0,
     NormY1=ny1,
     FillAlpha=fillAlpha
    };

    object smObj=Resolve(imgDict.Get("SMask"));
    if(smObj!=null) {
     var smDict=smObj as PdfDict;
     if(smDict==null || !smDict.HasStream || smDict.StreamOffset<0 || smDict.StreamLength<=0 || smDict.StreamLength>MaxDecompressBytes) return false;
     int smW,smH,smBpc;
     if(!TryGetInt(Resolve(smDict.Get("Width")),out smW) || !TryGetInt(Resolve(smDict.Get("Height")),out smH) || smW<=0 || smH<=0 || smW>2048 || smH>2048) return false;
     if(!TryGetInt(Resolve(smDict.Get("BitsPerComponent")),out smBpc) || smBpc!=8) return false;
     var smDec=Resolve(smDict.Get("Decode")) as List<object>;
     if(smDec!=null && !IsIdentityDecode(smDec)) return false;
     string smFilter;
     int smPred,smCols,smColors,smPBpc;
     if(!TryParseSimpleFilter(smDict,false,out smFilter,out smPred,out smCols,out smColors,out smPBpc)) return false;
     s.HasSMask=true;
     s.SMaskOffset=smDict.StreamOffset;
     s.SMaskLength=smDict.StreamLength;
     s.SMaskWidth=smW;
     s.SMaskHeight=smH;
     s.SMaskFilter=smFilter;
     s.SMaskPredictor=smPred;
     s.SMaskPredCols=smCols;
     s.SMaskPredColors=smColors;
     s.SMaskPredBpc=smPBpc;
    }

    spec=s;
    return true;
   }

   bool TryParseSimpleFilter(PdfDict dict,bool allowDct,out string filter,out int predictor,out int cols,out int colors,out int bpc) {
    filter=null; predictor=1; cols=1; colors=1; bpc=8;
    object filterObj=Resolve(dict.Get("Filter"));
    if(filterObj is PdfName) {
     filter=((PdfName)filterObj).Value;
    } else if(filterObj is List<object>) {
     var list=(List<object>)filterObj;
     if(list.Count==0) filter=null;
     else if(list.Count==1 && list[0] is PdfName) filter=((PdfName)list[0]).Value;
     else return false;
    } else if(filterObj!=null) {
     return false;
    }
    if(filter!=null && filter!="FlateDecode" && filter!="Fl" && (!allowDct || (filter!="DCTDecode" && filter!="DCT"))) return false;

    object parmsObj=Resolve(dict.Get("DecodeParms"));
    var parms=parmsObj as PdfDict;
    if(parms==null) {
     var parmsList=parmsObj as List<object>;
     if(parmsList!=null && parmsList.Count==1) parms=Resolve(parmsList[0]) as PdfDict;
    }
    if(parms!=null) {
     int p;
     if(TryGetInt(Resolve(parms.Get("Predictor")),out p)) {
      if(p!=1 && (p<10 || p>15)) return false;
      predictor=p;
      int tmp;
      if(TryGetInt(Resolve(parms.Get("Columns")),out tmp) && tmp>0) cols=tmp;
      if(TryGetInt(Resolve(parms.Get("Colors")),out tmp) && tmp>0) colors=tmp;
      if(TryGetInt(Resolve(parms.Get("BitsPerComponent")),out tmp) && tmp>0) bpc=tmp;
     }
    }
    return true;
   }

   bool TryGetOverlayColorComponents(object csObj,out int components) {
    components=0;
    var name=csObj as PdfName;
    if(name!=null) {
     if(name.Value=="DeviceRGB" || name.Value=="RGB") { components=3; return true; }
     if(name.Value=="DeviceGray" || name.Value=="G") { components=1; return true; }
     return false;
    }
    var arr=csObj as List<object>;
    if(arr!=null && arr.Count>=2 && arr[0] is PdfName) {
     string kind=((PdfName)arr[0]).Value;
     if(kind=="ICCBased") {
      var icc=Resolve(arr[1]) as PdfDict;
      int n;
      if(icc!=null && TryGetInt(icc.Get("N"),out n) && (n==1 || n==3)) { components=n; return true; }
     }
     if(kind=="CalRGB") { components=3; return true; }
     if(kind=="CalGray") { components=1; return true; }
    }
    return false;
   }

   static bool TryGetOrthogonalRotation(AffineMatrix m,out int rotation) {
    rotation=0;
    double det=m.A*m.D-m.B*m.C;
    if(det<=0) return false; // reject mirrored / flipped / degenerate
    double scale=Math.Max(Math.Max(Math.Abs(m.A),Math.Abs(m.B)),Math.Max(Math.Abs(m.C),Math.Abs(m.D)));
    if(scale<=1e-9) return false;
    double eps=scale*1e-3;
    if(Math.Abs(m.B)<=eps && Math.Abs(m.C)<=eps && m.A>0 && m.D>0) { rotation=0; return true; }
    if(Math.Abs(m.A)<=eps && Math.Abs(m.D)<=eps && m.B<0 && m.C>0) { rotation=90; return true; }
    if(Math.Abs(m.B)<=eps && Math.Abs(m.C)<=eps && m.A<0 && m.D<0) { rotation=180; return true; }
    if(Math.Abs(m.A)<=eps && Math.Abs(m.D)<=eps && m.B>0 && m.C<0) { rotation=270; return true; }
    return false;
   }

   static bool IsSingleDctFilter(object filterObj) {
    if(filterObj is PdfName) {
     string v=((PdfName)filterObj).Value;
     return v=="DCTDecode" || v=="DCT";
    }
    var list=filterObj as List<object>;
    if(list!=null && list.Count==1 && list[0] is PdfName) {
     string v=((PdfName)list[0]).Value;
     return v=="DCTDecode" || v=="DCT";
    }
    return false;
   }

   bool IsSafeJpegColorSpace(object csObj) {
    if(csObj==null) return true;
    var name=csObj as PdfName;
    if(name!=null) return name.Value=="DeviceRGB" || name.Value=="DeviceGray" || name.Value=="RGB" || name.Value=="G";
    var arr=csObj as List<object>;
    if(arr!=null && arr.Count>=2 && arr[0] is PdfName) {
     string kind=((PdfName)arr[0]).Value;
     if(kind=="ICCBased") {
      var icc=Resolve(arr[1]) as PdfDict;
      int n;
      if(icc!=null && TryGetInt(icc.Get("N"),out n)) return n==1 || n==3;
     }
     if(kind=="CalRGB" || kind=="CalGray") return true;
    }
    return false;
   }

   static bool IsIdentityDecode(List<object> arr) {
    if(arr.Count==0 || (arr.Count%2)!=0) return false;
    for(int i=0;i<arr.Count;i+=2) {
     double a,b;
     if(!TryGetDouble(arr[i],out a) || !TryGetDouble(arr[i+1],out b)) return false;
     if(Math.Abs(a-0.0)>1e-4 || Math.Abs(b-1.0)>1e-4) return false;
    }
    return true;
   }

   bool AnalyzeImageContent(object contentsObj,PdfDict extGStateDict,AffineMatrix baseCtm,double baseAlpha,List<RawDoOp> output) {
    bool text;
    return AnalyzeImageContent(contentsObj,extGStateDict,baseCtm,baseAlpha,output,false,out text);
   }

   bool AnalyzeImageContent(object contentsObj,PdfDict extGStateDict,AffineMatrix baseCtm,double baseAlpha,List<RawDoOp> output,bool allowText,out bool hasText) {
    hasText=false;
    object resolved=Resolve(contentsObj);
    if(resolved==null) return false;

    var streams=new List<PdfDict>();
    if(resolved is PdfDict) {
     streams.Add((PdfDict)resolved);
    } else if(resolved is List<object>) {
     var list=(List<object>)resolved;
     for(int i=0;i<list.Count;i++) {
      var d=Resolve(list[i]) as PdfDict;
      if(d==null) return false;
      streams.Add(d);
     }
    } else {
     return false;
    }

    var ctmStack=new Stack<AffineMatrix>();
    var trStack=new Stack<int>();
    var alphaStack=new Stack<double>();
    AffineMatrix curCtm=baseCtm;
    int textRenderMode=0;
    double curAlpha=baseAlpha;
    var operands=new List<object>();
    for(int s=0;s<streams.Count;s++) {
     byte[] bytes=ReadDecodedStream(streams[s]);
     if(bytes==null) return false;
     var lex=new PdfLexer(bytes,0,bytes.Length);
     while(true) {
      object tok;
      string op;
      if(!lex.ReadContentToken(out tok,out op)) break;
      if(op==null) {
       operands.Add(tok);
       continue;
      }
      if(op=="q") {
       if(allowText && ctmStack.Count>=64) return false;
       if(ctmStack.Count<64) { ctmStack.Push(curCtm); trStack.Push(textRenderMode); alphaStack.Push(curAlpha); }
      } else if(op=="Q") {
       if(allowText && ctmStack.Count==0) return false;
       if(ctmStack.Count>0) { curCtm=ctmStack.Pop(); textRenderMode=trStack.Pop(); curAlpha=alphaStack.Pop(); }
      } else if(op=="Do") {
       if(allowText && (hasText || output.Count>0)) return false;
       if(operands.Count<1) return false;
       var target=operands[operands.Count-1] as PdfName;
       if(target==null) return false;
       if(output.Count>=5) return false;
       output.Add(new RawDoOp { Name=target.Value, Ctm=curCtm, FillAlpha=curAlpha });
      } else if(op=="cm") {
       if(operands.Count<6) return false;
       int k=operands.Count-6;
       double a,b,c,d,e,f;
       if(!TryGetDouble(operands[k],out a) || !TryGetDouble(operands[k+1],out b) || !TryGetDouble(operands[k+2],out c) || !TryGetDouble(operands[k+3],out d) || !TryGetDouble(operands[k+4],out e) || !TryGetDouble(operands[k+5],out f)) return false;
       curCtm=AffineMatrix.Multiply(new AffineMatrix { A=a, B=b, C=c, D=d, E=e, F=f },curCtm);
      } else if(op=="gs") {
       if(allowText && (operands.Count<1 || !(operands[operands.Count-1] is PdfName) || extGStateDict==null ||
          !extGStateDict.Map.ContainsKey(((PdfName)operands[operands.Count-1]).Value))) return false;
       if(operands.Count>=1 && operands[operands.Count-1] is PdfName && extGStateDict!=null) {
        string gsName=((PdfName)operands[operands.Count-1]).Value;
        object gsObj;
        if(extGStateDict.Map.TryGetValue(gsName,out gsObj)) {
         var gsDict=Resolve(gsObj) as PdfDict;
         if(gsDict!=null) {
          if(allowText) {
           foreach(string key in gsDict.Map.Keys) if(key!="Type" && key!="BM" && key!="SMask" && key!="ca" && key!="CA" && key!="AIS" && key!="TK") return false;
           if(gsDict.Get("BM")!=null && !(Resolve(gsDict.Get("BM")) is PdfName)) return false;
          }
          var bm=Resolve(gsDict.Get("BM")) as PdfName;
          if(bm!=null && bm.Value!="Normal" && bm.Value!="Compatible") return false;
          object gsSmask=Resolve(gsDict.Get("SMask"));
          if(gsSmask!=null) {
           var smName=gsSmask as PdfName;
           if(smName==null || smName.Value!="None") return false;
          }
          double ca;
          if(TryGetDouble(Resolve(gsDict.Get("ca")),out ca)) {
           curAlpha=Math.Max(0.0,Math.Min(1.0,ca));
          }
         }
        }
       }
      } else if(op=="Tr") {
       int mode;
       if(operands.Count>=1 && TryGetInt(operands[operands.Count-1],out mode)) textRenderMode=mode;
      } else if(op=="Tj" || op=="TJ" || op=="'" || op=="\"") {
       // Allow invisible OCR text layer (3 Tr), reject any visible text painting
       if(textRenderMode!=3) {
        if(!allowText || textRenderMode<0 || textRenderMode>2 || output.Count!=1) return false;
        hasText=true;
       }
      } else if(IsDisallowedContentOp(op)) {
       return false;
      }
      if(allowText && !IsNativeTextOp(op)) return false;
      if(allowText && (op=="BDC" || op=="BMC") && operands.Count>0 && operands[0] is PdfName && ((PdfName)operands[0]).Value=="OC") return false;
      operands.Clear();
     }
    }
    return output.Count>0 && (!allowText || ctmStack.Count==0);
   }

   static bool IsNativeTextOp(string op) {
    switch(op) {
     case "q":case "Q":case "cm":case "Do":case "gs":
     case "BT":case "ET":case "Tc":case "Tw":case "Tz":case "TL":case "Tf":case "Tr":case "Ts":
     case "Td":case "TD":case "Tm":case "T*":case "Tj":case "TJ":case "'":case "\"":
     case "g":case "G":case "rg":case "RG":case "k":case "K":
     case "w":case "J":case "j":case "M":case "d":
     case "BMC":case "BDC":case "EMC":case "MP":case "DP":return true;
     default:return false;
    }
   }

   static bool IsDisallowedContentOp(string op) {
    // Reconstructing the JPEG cannot reproduce vector clipping or page painting.
    switch(op) {
     case "S": case "s": case "f": case "F": case "f*":
     case "B": case "B*": case "b": case "b*":
     case "sh": case "W": case "W*": case "BI": case "ID": case "EI":
      return true;
     default:
      return false;
    }
   }

   static bool TryGetInt(object o,out int val) {
    val=0;
    if(o is long) { long l=(long)o; if(l>=Int32.MinValue && l<=Int32.MaxValue) { val=(int)l; return true; } }
    if(o is double) { double d=(double)o; if(d>=Int32.MinValue && d<=Int32.MaxValue) { val=(int)d; return true; } }
    return false;
   }

   static bool TryGetLong(object o,out long val) {
    val=0;
    if(o is long) { val=(long)o; return true; }
    if(o is double) { val=(long)(double)o; return true; }
    return false;
   }

   static bool TryGetDouble(object o,out double val) {
    val=0;
    if(o is double) { val=(double)o; return true; }
    if(o is long) { val=(long)o; return true; }
    return false;
   }
  }

  sealed class PdfLexer {
   readonly byte[] data;
   readonly int end;
   public int Position;
   public bool HitEnd;

   public PdfLexer(byte[] buf,int start,int length) {
    data=buf;
    Position=start;
    end=start+length;
   }

   public void SkipWsAndComments() {
    while(Position<end) {
     byte b=data[Position];
     if(IsWs(b)) { Position++; continue; }
     if(b=='%') {
      while(Position<end && data[Position]!='\n' && data[Position]!='\r') Position++;
      continue;
     }
     break;
    }
   }

   public string ReadWord() {
    SkipWsAndComments();
    if(Position>=end) { HitEnd=true; return null; }
    int start=Position;
    while(Position<end && !IsWs(data[Position]) && !IsDelim(data[Position])) Position++;
    if(Position>=end) HitEnd=true;
    if(Position==start) return null;
    return Encoding.ASCII.GetString(data,start,Position-start);
   }

   public bool ReadContentToken(out object value,out string op) {
    value=null; op=null;
    SkipWsAndComments();
    if(Position>=end) return false;
    byte b=data[Position];
    if(b=='/' || b=='[' || b=='(' || b=='<' || b=='+' || b=='-' || b=='.' || (b>='0' && b<='9')) {
     value=ReadObject();
     return true;
    }
    int start=Position;
    while(Position<end && !IsWs(data[Position]) && !IsDelim(data[Position])) Position++;
    if(Position==start) { Position++; return true; }
    string w=Encoding.ASCII.GetString(data,start,Position-start);
    if(w=="true") { value=true; return true; }
    if(w=="false") { value=false; return true; }
    if(w=="null") { value=null; return true; }
    op=w;
    return true;
   }

   public object ReadObject(int depth=0) {
    if(depth>32) return null;
    SkipWsAndComments();
    if(Position>=end) { HitEnd=true; return null; }
    byte b=data[Position];

    if(b=='<') {
     if(Position+1<end && data[Position+1]=='<') {
      Position+=2;
      var dict=new PdfDict();
      bool closed=false;
      while(Position<end) {
       SkipWsAndComments();
       if(Position+1<end && data[Position]=='>' && data[Position+1]=='>') { Position+=2; closed=true; break; }
       if(Position>=end) break;
       int before=Position;
       var keyObj=ReadObject(depth+1) as PdfName;
       if(keyObj==null) {
        if(Position==before) Position++;
        break;
       }
       object val=ReadObject(depth+1);
       dict.Map[keyObj.Value]=val;
      }
      if(!closed) HitEnd=true;
      return dict;
     }
     // Hex string
     Position++;
     int start=Position;
     while(Position<end && data[Position]!='>') Position++;
     string hex=Encoding.ASCII.GetString(data,start,Position-start);
     if(Position<end) Position++;
     else HitEnd=true;
     return hex;
    }

    if(b=='[') {
     Position++;
     var list=new List<object>();
     bool closed=false;
     while(Position<end) {
      SkipWsAndComments();
      if(Position<end && data[Position]==']') { Position++; closed=true; break; }
      if(Position>=end) break;
      int before=Position;
      object item=ReadObject(depth+1);
      if(item==null && Position<end && data[Position]==']') { Position++; closed=true; break; }
      if(Position==before) { Position++; continue; }
      list.Add(item);
     }
     if(!closed) HitEnd=true;
     return list;
    }

    if(b=='(') {
     Position++;
     int parens=1;
     var sb=new StringBuilder();
     while(Position<end && parens>0) {
      byte c=data[Position++];
      if(c=='\\' && Position<end) { sb.Append((char)data[Position++]); continue; }
      if(c=='(') parens++;
      else if(c==')') { parens--; if(parens==0) break; }
      sb.Append((char)c);
     }
     if(parens>0) HitEnd=true;
     return sb.ToString();
    }

    if(b=='/') {
     Position++;
     var sb=new StringBuilder();
     while(Position<end && !IsWs(data[Position]) && !IsDelim(data[Position])) {
      if(data[Position]=='#' && Position+2<end) {
       int hi=HexVal(data[Position+1]),lo=HexVal(data[Position+2]);
       if(hi>=0 && lo>=0) { sb.Append((char)((hi<<4)|lo)); Position+=3; continue; }
      }
      sb.Append((char)data[Position++]);
     }
     return new PdfName(sb.ToString());
    }

    int s=Position;
    while(Position<end && !IsWs(data[Position]) && !IsDelim(data[Position])) Position++;
    if(Position==s) return null;
    string tok=Encoding.ASCII.GetString(data,s,Position-s);
    if(tok=="true") return true;
    if(tok=="false") return false;
    if(tok=="null") return null;

    long lVal;
    if(Int64.TryParse(tok,out lVal)) {
     // Lookahead for indirect ref "N G R"
     int saved=Position;
     SkipWsAndComments();
     int s2=Position;
     while(Position<end && data[Position]>='0' && data[Position]<='9') Position++;
     if(Position>s2) {
      long gVal;
      if(Int64.TryParse(Encoding.ASCII.GetString(data,s2,Position-s2),out gVal)) {
       SkipWsAndComments();
       if(Position<end && data[Position]=='R' && (Position+1>=end || IsWs(data[Position+1]) || IsDelim(data[Position+1]))) {
        Position++;
        return new PdfRef { ObjNum=(int)lVal, Gen=(int)gVal };
       }
      }
     }
     Position=saved;
     return lVal;
    }

    double dVal;
    if(Double.TryParse(tok,System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out dVal)) {
     return dVal;
    }
    return tok;
   }

   static int HexVal(byte b) {
    if(b>='0'&&b<='9') return b-'0';
    if(b>='A'&&b<='F') return b-'A'+10;
    if(b>='a'&&b<='f') return b-'a'+10;
    return -1;
   }
  }

  static bool IsWs(byte b) { return b==0||b==9||b==10||b==12||b==13||b==32; }
  static bool IsWsChar(char c) { return c==' '||c=='\t'||c=='\r'||c=='\n'||c=='\f'||c=='\0'; }
  static bool IsDelim(byte b) { return b=='('||b==')'||b=='<'||b=='>'||b=='['||b==']'||b=='{'||b=='}'||b=='/'||b=='%'; }
  static void SkipWs(byte[] b,ref int p,int len) { while(p<len && IsWs(b[p])) p++; }

  static int ReadExact(Stream s,byte[] buf,int offset,int count) {
   int total=0;
   while(total<count) {
    int n=s.Read(buf,offset+total,count-total);
    if(n<=0) break;
    total+=n;
   }
   return total;
  }

  static byte[] DecompressZlib(byte[] data,int maxBytes) {
   if(data==null || data.Length<2) return null;
   int start=0;
   if((data[0]&0x0F)==8 && (((data[0]<<8)|data[1])%31)==0) {
    start=2;
    if((data[1]&0x20)!=0) start=6;
   }
   if(start>=data.Length) return null;
   try {
    using(var input=new MemoryStream(data,start,data.Length-start,false))
    using(var deflate=new DeflateStream(input,CompressionMode.Decompress))
    using(var output=new MemoryStream()) {
     byte[] buf=new byte[16384];
     int n;
     while((n=deflate.Read(buf,0,buf.Length))>0) {
      if(output.Length+n>maxBytes) return null;
      output.Write(buf,0,n);
     }
     return output.ToArray();
    }
   } catch {
    return null;
   }
  }

  static byte[] UnpredictPng(byte[] data,int columns,int colors,int bpc) {
   if(data==null || columns<=0 || colors<=0 || colors>16 || bpc<=0 || bpc>16) return null;
   int bpp=Math.Max(1,(colors*bpc+7)/8);
   long strideLong=((long)columns*colors*bpc+7)/8;
   if(strideLong<=0 || strideLong>=data.Length || strideLong>Int32.MaxValue-1) return null;
   int stride=(int)strideLong;
   int rowBytes=stride+1;
   if(rowBytes<=1 || data.Length<rowBytes) return data;
   int rows=data.Length/rowBytes;
   byte[] dst=new byte[rows*stride];
   byte[] prev=new byte[stride];
   for(int r=0;r<rows;r++) {
    int srcRow=r*rowBytes;
    int dstRow=r*stride;
    byte filter=data[srcRow];
    for(int x=0;x<stride;x++) {
     byte raw=data[srcRow+1+x];
     byte left=x>=bpp?dst[dstRow+x-bpp]:(byte)0;
     byte up=prev[x];
     byte upLeft=x>=bpp?prev[x-bpp]:(byte)0;
     byte val;
     switch(filter) {
      case 0: val=raw; break;
      case 1: val=(byte)(raw+left); break;
      case 2: val=(byte)(raw+up); break;
      case 3: val=(byte)(raw+((left+up)>>1)); break;
      case 4: val=(byte)(raw+Paeth(left,up,upLeft)); break;
      default: val=raw; break;
     }
     dst[dstRow+x]=val;
    }
    Buffer.BlockCopy(dst,dstRow,prev,0,stride);
   }
   return dst;
  }

  static byte Paeth(byte a,byte b,byte c) {
   int p=a+b-c;
   int pa=Math.Abs(p-a),pb=Math.Abs(p-b),pc=Math.Abs(p-c);
   if(pa<=pb && pa<=pc) return a;
   return pb<=pc?b:c;
  }

  // =========================================================================
  // TRACK 2: Windows Built-in Windows.Data.Pdf Engine (Zero External DLLs)
  // =========================================================================

  static readonly Guid PngEncoderGuid=new Guid("27949969-876a-41d7-9447-568f6a35a4dc");
  static readonly Guid BmpEncoderGuid=new Guid("69be8bb4-d66d-47c8-865a-ed1589433782");
  static readonly Guid IRandomAccessStreamGuid=new Guid("905a0fe1-bc53-11df-8c49-001e4fc686da");

  [DllImport("shcore.dll",CharSet=CharSet.Unicode,ExactSpelling=true,PreserveSig=true)]
  static extern int CreateRandomAccessStreamOnFile(string filePath,uint accessMode,ref Guid riid,[MarshalAs(UnmanagedType.IUnknown)] out object ppv);

  static readonly object winRtInitGate=new object();
  static bool winRtChecked,winRtAvailable;
  static Type tPdfDoc,tPdfPage,tRenderOpts,tInMemStream,tDataReader,tAsyncInfo;
  static MethodInfo mLoadFromStream1,mLoadFromStream2,mGetPage,mRenderToStream2;
  static MethodInfo mLoadFromStream1Results,mLoadFromStream2Results,mDataReaderLoadResults;
  static MethodInfo mGetInputStreamAt,mDataReaderLoadAsync,mDataReaderReadBytes,mAsyncCancel;
  static PropertyInfo pPageCount,pPageSize,pDestWidth,pDestHeight,pBitmapEncoderId,pStreamSize,pAsyncStatus,pAsyncErrorCode;
  static ConstructorInfo cDataReader;

  static void EnsureWinRt() {
   if(winRtChecked) {
    if(!winRtAvailable) throw new IOException("此系統不支援 Windows 內建 PDF 轉譯引擎（Windows.Data.Pdf）。");
    return;
   }
   lock(winRtInitGate) {
    if(!winRtChecked) {
     try {
      tPdfDoc=Type.GetType("Windows.Data.Pdf.PdfDocument, Windows.Data.Pdf, ContentType=WindowsRuntime",false);
      tPdfPage=Type.GetType("Windows.Data.Pdf.PdfPage, Windows.Data.Pdf, ContentType=WindowsRuntime",false);
      tRenderOpts=Type.GetType("Windows.Data.Pdf.PdfPageRenderOptions, Windows.Data.Pdf, ContentType=WindowsRuntime",false);
      tInMemStream=Type.GetType("Windows.Storage.Streams.InMemoryRandomAccessStream, Windows.Storage, ContentType=WindowsRuntime",false);
      tDataReader=Type.GetType("Windows.Storage.Streams.DataReader, Windows.Storage, ContentType=WindowsRuntime",false);
      tAsyncInfo=Type.GetType("Windows.Foundation.IAsyncInfo, Windows.Foundation, ContentType=WindowsRuntime",false);
      if(tPdfDoc!=null && tPdfPage!=null && tRenderOpts!=null && tInMemStream!=null && tDataReader!=null && tAsyncInfo!=null) {
       pAsyncStatus=tAsyncInfo.GetProperty("Status");
       pAsyncErrorCode=tAsyncInfo.GetProperty("ErrorCode");
       mAsyncCancel=tAsyncInfo.GetMethod("Cancel");
       foreach(var m in tPdfDoc.GetMethods(BindingFlags.Public|BindingFlags.Static)) {
        if(m.Name=="LoadFromStreamAsync") {
         var ps=m.GetParameters();
         if(ps.Length==1) { mLoadFromStream1=m; mLoadFromStream1Results=m.ReturnType.GetMethod("GetResults"); }
         else if(ps.Length==2 && ps[1].ParameterType==typeof(string)) { mLoadFromStream2=m; mLoadFromStream2Results=m.ReturnType.GetMethod("GetResults"); }
        }
       }
       pPageCount=tPdfDoc.GetProperty("PageCount");
       mGetPage=tPdfDoc.GetMethod("GetPage",new[]{typeof(uint)});
       pPageSize=tPdfPage.GetProperty("Size");
       foreach(var m in tPdfPage.GetMethods(BindingFlags.Public|BindingFlags.Instance)) {
        if(m.Name=="RenderToStreamAsync" && m.GetParameters().Length==2) { mRenderToStream2=m; break; }
       }
       pDestWidth=tRenderOpts.GetProperty("DestinationWidth");
       pDestHeight=tRenderOpts.GetProperty("DestinationHeight");
       pBitmapEncoderId=tRenderOpts.GetProperty("BitmapEncoderId");
       pStreamSize=tInMemStream.GetProperty("Size");
       mGetInputStreamAt=tInMemStream.GetMethod("GetInputStreamAt",new[]{typeof(ulong)});
       cDataReader=tDataReader.GetConstructors().FirstOrDefault(c=>c.GetParameters().Length==1);
       mDataReaderLoadAsync=tDataReader.GetMethod("LoadAsync",new[]{typeof(uint)});
       mDataReaderLoadResults=mDataReaderLoadAsync!=null?mDataReaderLoadAsync.ReturnType.GetMethod("GetResults"):null;
       mDataReaderReadBytes=tDataReader.GetMethod("ReadBytes",new[]{typeof(byte[])});

       winRtAvailable=(pAsyncStatus!=null && mLoadFromStream1!=null && mLoadFromStream1Results!=null && pPageCount!=null &&
        mGetPage!=null && pPageSize!=null && mRenderToStream2!=null && pDestWidth!=null && pDestHeight!=null &&
        pBitmapEncoderId!=null && pStreamSize!=null && mGetInputStreamAt!=null && cDataReader!=null &&
        mDataReaderLoadAsync!=null && mDataReaderLoadResults!=null && mDataReaderReadBytes!=null);
      }
     } catch(Exception ex) {
      AppLog.Write("PDF","Windows.Data.Pdf initialization failed.",ex);
      winRtAvailable=false;
     }
     winRtChecked=true;
    }
    if(!winRtAvailable) throw new IOException("此系統不支援 Windows 內建 PDF 轉譯引擎（Windows.Data.Pdf）。");
   }
  }

  static object AwaitWinRt(object asyncObj,MethodInfo getResultsMethod,CancellationToken token,CancellationToken preemptToken) {
   if(asyncObj==null) throw new IOException("Windows.Data.Pdf 非同步作業建立失敗。");
   int spins=0;
   while(true) {
    if(token.IsCancellationRequested || preemptToken.IsCancellationRequested) {
     if(mAsyncCancel!=null) try { mAsyncCancel.Invoke(asyncObj,null); } catch {}
     throw new OperationCanceledException();
    }
    int status=Convert.ToInt32(pAsyncStatus.GetValue(asyncObj,null));
    if(status==1) { // Completed
     if(getResultsMethod==null) return null;
     return getResultsMethod.Invoke(asyncObj,null);
    }
    if(status==2) throw new OperationCanceledException();
    if(status==3) { // Error
     Exception err=pAsyncErrorCode!=null?(pAsyncErrorCode.GetValue(asyncObj,null) as Exception):null;
     if(err!=null) ThrowMappedWinRtError(err);
     throw new IOException("Windows.Data.Pdf 處理失敗。");
    }
    spins++;
    Thread.Sleep(spins<10?1:(spins<40?2:5));
   }
  }

  static void AcquireRenderGate(OpenDocHandle handle,RenderPriority priority,CancellationToken token,out CancellationTokenSource ownPreempt) {
   ownPreempt=null;
   lock(handle.RenderGate) {
    if(priority==RenderPriority.Foreground) handle.HighWaiters++;
    else if(priority==RenderPriority.Visible) handle.MediumWaiters++;
    try {
     while(true) {
      token.ThrowIfCancellationRequested();
      if(priority!=RenderPriority.Preload && handle.RenderBusy && handle.ActivePriority==(int)RenderPriority.Preload && handle.PreemptCts!=null) {
       var p=handle.PreemptCts;
       handle.PreemptCts=null;
       try { p.Cancel(); } catch {}
      }
      bool canEnter=!handle.RenderBusy &&
       (priority==RenderPriority.Foreground ||
        (priority==RenderPriority.Visible && handle.HighWaiters==0) ||
        (priority==RenderPriority.Preload && handle.HighWaiters==0 && handle.MediumWaiters==0));
      if(canEnter) {
       handle.RenderBusy=true;
       handle.ActivePriority=(int)priority;
       if(priority==RenderPriority.Preload) {
        ownPreempt=new CancellationTokenSource();
        handle.PreemptCts=ownPreempt;
       } else {
        handle.PreemptCts=null;
       }
       return;
      }
      Monitor.Wait(handle.RenderGate,15);
     }
    } finally {
     if(priority==RenderPriority.Foreground) handle.HighWaiters--;
     else if(priority==RenderPriority.Visible) handle.MediumWaiters--;
     if(!handle.RenderBusy) Monitor.PulseAll(handle.RenderGate);
    }
   }
  }

  static void ReleaseRenderGate(OpenDocHandle handle) {
   lock(handle.RenderGate) {
    handle.RenderBusy=false;
    handle.ActivePriority=0;
    handle.PreemptCts=null;
    Monitor.PulseAll(handle.RenderGate);
   }
  }

  static void ThrowMappedWinRtError(Exception ex) {
   for(var cur=ex;cur!=null;cur=cur.InnerException) {
    int hr=Marshal.GetHRForException(cur);
    uint uhr=(uint)hr;
    string msg=(cur.Message??"").ToLowerInvariant();
    if(uhr==0x80070056u || uhr==0x8007052Bu || uhr==0x80070005u || msg.Contains("password")) {
     throw new ArchivePasswordException();
    }
   }
   throw new IOException("PDF 讀取或轉譯失敗："+ex.Message,ex);
  }

  static OpenDocHandle GetOpenWinRtDoc(string fullPath,string identity,CancellationToken token) {
   long generation;
   lock(gate){if(openClosed)throw new OperationCanceledException();generation=openGeneration;}
   EnsureWinRt();
   string docKey=identity;
   lock(gate) {
    ValidateOpenGeneration(generation,null);
    OpenDocHandle h;
    if(openDocs.TryGetValue(docKey,out h) && h.WinRtDoc!=null) {
     h.Used=++ticks;
     h.Pins++;
     return h;
    }
   }

   return ArchivePasswords.Run(fullPath,"#pdf",pw=>{
    lock(gate) {
     ValidateOpenGeneration(generation,null);
     OpenDocHandle existing;
     if(openDocs.TryGetValue(docKey,out existing) && existing.WinRtDoc!=null) {
      existing.Used=++ticks;
      existing.Pins++;
      return existing;
     }
    }
    Tuple<object,object> opened=OpenWinRtDocCore(fullPath,pw,token);
    lock(gate) {
     ValidateOpenGeneration(generation,opened);
     OpenDocHandle existing;
     if(openDocs.TryGetValue(docKey,out existing) && existing.WinRtDoc!=null) {
      var disp1=opened.Item1 as IDisposable; if(disp1!=null) try { disp1.Dispose(); } catch {}
      var disp2=opened.Item2 as IDisposable; if(disp2!=null) try { disp2.Dispose(); } catch {}
      existing.Used=++ticks;
      existing.Pins++;
      return existing;
     }
     while(openDocs.Count>=MaxOpenDocs) {
      var oldest=openDocs.Where(kv=>kv.Value.Pins==0).OrderBy(kv=>kv.Value.Used).FirstOrDefault();
      if(oldest.Key==null) break;
      oldest.Value.Dispose();
      openDocs.Remove(oldest.Key);
     }
     var handle=new OpenDocHandle { Key=docKey, Path=fullPath, WinRtDoc=opened.Item1, WinRtStream=opened.Item2, Used=++ticks, Pins=1 };
     openDocs[docKey]=handle;
     return handle;
    }
   });
  }

  internal static void ReleaseOpenDocument(string fullPath) {
   if(String.IsNullOrEmpty(fullPath))return;
   string target;
   try { target=Path.GetFullPath(fullPath); } catch { target=fullPath; }
   List<OpenDocHandle> victims=null;
   lock(gate) {
    foreach(var kv in openDocs.ToArray()) {
     if(kv.Value.Pins!=0)continue;
     if(String.Equals(kv.Value.Path,target,StringComparison.OrdinalIgnoreCase) ||
        String.Equals(kv.Value.Path,fullPath,StringComparison.OrdinalIgnoreCase)) {
      if(victims==null)victims=new List<OpenDocHandle>();
      victims.Add(kv.Value);
      openDocs.Remove(kv.Key);
     }
    }
   }
   if(victims!=null) {
    foreach(var h in victims)h.Dispose();
   }
  }

  static void ValidateOpenGeneration(long generation,Tuple<object,object> opened) {
   if(!openClosed&&generation==openGeneration)return;
   if(opened!=null)new OpenDocHandle {WinRtDoc=opened.Item1,WinRtStream=opened.Item2}.Dispose();
   throw new OperationCanceledException();
  }

  static void ReleaseOpenDoc(OpenDocHandle handle) {
   bool retire;
   lock(gate) {retire=handle.Pins>0&&--handle.Pins==0&&handle.Retired;}
   if(retire)handle.Dispose();
  }

  static Tuple<object,object> OpenWinRtDocCore(string fullPath,string password,CancellationToken token) {
   object ras=null;
   try {
    Guid iid=IRandomAccessStreamGuid;
    int hr=CreateRandomAccessStreamOnFile(fullPath,0u,ref iid,out ras);
    if(hr<0 || ras==null) Marshal.ThrowExceptionForHR(hr);
    object loadOp=(password!=null && mLoadFromStream2!=null)
     ?mLoadFromStream2.Invoke(null,new object[]{ras,password})
     :mLoadFromStream1.Invoke(null,new object[]{ras});
    MethodInfo resMethod=(password!=null && mLoadFromStream2Results!=null)?mLoadFromStream2Results:mLoadFromStream1Results;
    object doc=AwaitWinRt(loadOp,resMethod,token,CancellationToken.None);
    return Tuple.Create(doc,ras);
   } catch(TargetInvocationException tie) {
    var d=ras as IDisposable; if(d!=null) try { d.Dispose(); } catch {}
    if(tie.InnerException is ArchivePasswordException) throw tie.InnerException;
    if(tie.InnerException is OperationCanceledException) throw tie.InnerException;
    ThrowMappedWinRtError(tie.InnerException??tie);
    return null;
   } catch {
    var d=ras as IDisposable; if(d!=null) try { d.Dispose(); } catch {}
    throw;
   }
  }

  static int GetWinRtPageCount(string fullPath,string identity,CancellationToken token) {
   var handle=GetOpenWinRtDoc(fullPath,identity,token);
   CancellationTokenSource ownPreempt;
   try {AcquireRenderGate(handle,RenderPriority.Foreground,token,out ownPreempt);}
   catch {ReleaseOpenDoc(handle);throw;}
   try {
    if(handle.WinRtDoc==null) throw new IOException("PDF 文件控制代碼已釋放。");
    uint count=(uint)pPageCount.GetValue(handle.WinRtDoc,null);
    return (int)Math.Min(count,(uint)MaxPages);
   } finally {
    ReleaseRenderGate(handle);
    ReleaseOpenDoc(handle);
   }
  }

  [DllImport("user32.dll")]
  static extern uint GetDpiForSystem();

  [DllImport("shcore.dll")]
  static extern int GetScaleFactorForDevice(int deviceType);

  static readonly object winRtDpiGate=new object();
  static double winRtDpiScale; // 0 = not yet calibrated from an actual WinRT render

  static double GetWinRtDpiScale() {
   lock(winRtDpiGate) {
    if(winRtDpiScale>0) return winRtDpiScale;
   }
   try {
    uint dpi=GetDpiForSystem();
    if(dpi>96 && dpi<=768) return dpi/96.0;
   } catch {}
   // DPI-unaware hosts receive virtualized 96 DPI, while WinRT still uses the
   // desktop scale. Avoid a huge first transparent render before calibration.
   try {
    int percent=GetScaleFactorForDevice(0);
    if(percent>=100 && percent<=800) return percent/100.0;
   } catch {}
   return 1.0;
  }

  static void CalibrateWinRtDpiScale(byte[] imgBytes,int sentW) {
   if(sentW<64 || imgBytes==null || imgBytes.Length<26) return;
   int actualW=0;
   if(imgBytes[0]=='B' && imgBytes[1]=='M') {
    actualW=BitConverter.ToInt32(imgBytes,18);
   } else if(imgBytes[0]==0x89 && imgBytes[1]==0x50 && imgBytes[2]==0x4E && imgBytes[3]==0x47) {
    actualW=(imgBytes[16]<<24)|(imgBytes[17]<<16)|(imgBytes[18]<<8)|imgBytes[19];
   }
   if(actualW<=0) return;
   double observed=actualW/(double)sentW;
   if(observed<0.95 || observed>8.0) return;
   lock(winRtDpiGate) {
    winRtDpiScale=observed>=1.02?observed:1.0;
   }
  }

  static void WaitPreloadTrack2Cooldown(CancellationToken token) {
   while(PriorityScope.Current==RenderPriority.Preload) {
    token.ThrowIfCancellationRequested();
    long last=Interlocked.Read(ref lastForegroundTicks);
    if(last==0) return;
    long elapsed=Stopwatch.GetTimestamp()-last;
    if(elapsed>=PreloadTrack2CooldownTicks) return;
    Thread.Sleep(15);
   }
  }

  static byte[] RenderPageWinRt(string fullPath,string identity,int pageIndex,int edge,bool asPng,CancellationToken token,out int outW,out int outH,int pageRenderWidth=0) {
   var cat=GetCatalog(fullPath,token);
   PageInfo page=cat.Pages[pageIndex];
   EnsurePageInspected(fullPath,cat,page,token);
   if((cat.FileLength<IsolatePageThreshold && page.RasterHeight<=TallImagePolicy.MaxSliceHeight) || cat.Xref==null || cat.IsEncrypted)
    return RenderPageWinRtCore(fullPath,identity,pageIndex,page.RasterWidth,page.RasterHeight,edge,asPng,token,out outW,out outH,pageRenderWidth:pageRenderWidth);
   // Windows.Data.Pdf can stall opening multi-gigabyte documents even for one small page.
   // Feed it only that page's original dependency graph, retaining visible text and overlays.
   string key="page-pdf|"+cat.Identity+"|"+pageIndex;
   var lease=GetCachedLease(key);
   if(lease==null) {
    byte[] bytes;
    while(!Monitor.TryEnter(cat.InspectLock,25)) token.ThrowIfCancellationRequested();
    try {
     token.ThrowIfCancellationRequested();
     using(var stream=new FileStream(fullPath,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,65536)) {
      if(stream.Length!=cat.FileLength) throw new IOException("PDF changed while creating its page preview.");
      var parser=new FastPdfParser(stream,token,cat.Xref,cat.Trailer,cat.SharedObjCache,cat.SharedObjStmCache,cat.SharedObjStmOrder,8192,32);
      bytes=parser.BuildRenderPage(pageIndex);
     }
    } finally {Monitor.Exit(cat.InspectLock);}
    token.ThrowIfCancellationRequested();
    StoreCacheBytes(key,".pdf",bytes);
    lease=GetCachedLease(key);
   }
   if(lease==null) throw new IOException("PDF page preview could not be cached.");
   using(lease) return RenderPageWinRtCore(lease.Path,key,0,page.RasterWidth,page.RasterHeight,edge,asPng,token,out outW,out outH,pageRenderWidth:pageRenderWidth);
  }

  static byte[] RenderPageWinRtCore(string fullPath,string identity,int pageIndex,int rasterW,int rasterH,int edge,bool asPng,CancellationToken token,out int outW,out int outH,bool transparent=false,int pageRenderWidth=0) {
   outW=0; outH=0;
   RenderPriority priority=PriorityScope.Current;
   if(priority==RenderPriority.Preload)WaitPreloadTrack2Cooldown(token);
   priority=PriorityScope.Current;
   if(priority!=RenderPriority.Preload)MarkForegroundActivity();
   var handle=GetOpenWinRtDoc(fullPath,identity,token);
   CancellationTokenSource ownPreempt;
   try {AcquireRenderGate(handle,priority,token,out ownPreempt);}
   catch {ReleaseOpenDoc(handle);throw;}
   CancellationToken preemptToken=ownPreempt!=null?ownPreempt.Token:CancellationToken.None;
   try {
    if(handle.WinRtDoc==null) throw new IOException("PDF 文件控制代碼已釋放。");
    object page=null;
    object memStream=null;
    object inputStream=null;
    object reader=null;
    try {
     page=mGetPage.Invoke(handle.WinRtDoc,new object[]{(uint)pageIndex});
     object sizeObj=pPageSize.GetValue(page,null);
     var sizeType=sizeObj.GetType();
     double pageW=Convert.ToDouble(sizeType.GetProperty("Width").GetValue(sizeObj,null));
     double pageH=Convert.ToDouble(sizeType.GetProperty("Height").GetValue(sizeObj,null));
     if(pageW<=0) pageW=794;
     if(pageH<=0) pageH=1123;

     int targetW,targetH;
     ComputeRenderSize(pageW,pageH,rasterW,rasterH,edge,out targetW,out targetH,pageRenderWidth);
     double dpiScale=GetWinRtDpiScale();
     int reqW=Math.Max(1,(int)Math.Ceiling(targetW/dpiScale));
     int reqH=Math.Max(1,(int)Math.Ceiling(targetH/dpiScale));

     object opts=Activator.CreateInstance(tRenderOpts);
     if(transparent) {
      var background=tRenderOpts.GetProperty("BackgroundColor");
      background.SetValue(opts,Activator.CreateInstance(background.PropertyType),null);
     }
     pDestWidth.SetValue(opts,(uint)reqW,null);
     pDestHeight.SetValue(opts,(uint)reqH,null);
     pBitmapEncoderId.SetValue(opts,asPng?PngEncoderGuid:BmpEncoderGuid,null);

     memStream=Activator.CreateInstance(tInMemStream);
     object renderAction=mRenderToStream2.Invoke(page,new object[]{memStream,opts});
     AwaitWinRt(renderAction,null,token,preemptToken);

     ulong streamLen=Convert.ToUInt64(pStreamSize.GetValue(memStream,null));
     if(streamLen==0 || streamLen>(ulong)MaxEntryBytes) throw new IOException("PDF 頁面轉譯輸出異常。");

     inputStream=mGetInputStreamAt.Invoke(memStream,new object[]{(ulong)0});
     reader=cDataReader.Invoke(new object[]{inputStream});
     object loadOp=mDataReaderLoadAsync.Invoke(reader,new object[]{(uint)streamLen});
     AwaitWinRt(loadOp,mDataReaderLoadResults,token,preemptToken);

     byte[] bytes=new byte[(int)streamLen];
     mDataReaderReadBytes.Invoke(reader,new object[]{bytes});
     CalibrateWinRtDpiScale(bytes,reqW);
     outW=targetW;
     outH=targetH;
     return bytes;
    } catch(TargetInvocationException tie) {
     if(tie.InnerException is OperationCanceledException) throw tie.InnerException;
     if(tie.InnerException is ArchivePasswordException) throw tie.InnerException;
     ThrowMappedWinRtError(tie.InnerException??tie);
     return null;
    } finally {
     var dReader=reader as IDisposable; if(dReader!=null) try { dReader.Dispose(); } catch {}
     var dIn=inputStream as IDisposable; if(dIn!=null) try { dIn.Dispose(); } catch {}
     var dStream=memStream as IDisposable; if(dStream!=null) try { dStream.Dispose(); } catch {}
     var dPage=page as IDisposable; if(dPage!=null) try { dPage.Dispose(); } catch {}
    }
   } finally {
    if(priority!=RenderPriority.Preload) MarkForegroundActivity();
    ReleaseRenderGate(handle);
    ReleaseOpenDoc(handle);
    if(ownPreempt!=null) { try { ownPreempt.Dispose(); } catch {} }
   }
  }

  internal static void ComputeRenderSize(double pageW,double pageH,int rasterW,int rasterH,int edge,out int w,out int h,int pageRenderWidth=0) {
   double maxDim=Math.Max(pageW,pageH),minDim=Math.Max(1.0,Math.Min(pageW,pageH));
   double scale,maxPixels;
   if(maxDim/minDim>=TallImagePolicy.LongImageAspectRatioThreshold) {
    // A longest-edge limit turns a 740x19840 strip into a ~119px-wide blur.
    // Use the original raster's short side when its aspect matches the rendered page,
    // including rotated pages. Text, annotations and overlays still go through WinRT.
    double shortSide=Math.Min(1600.0,Math.Max(800.0,minDim));
    if(rasterW>0 && rasterH>0) {
     double pageAspect=pageW/pageH,rasterAspect=rasterW/(double)rasterH;
     if(Math.Abs(rasterAspect/pageAspect-1.0)<=0.02 || Math.Abs((1.0/rasterAspect)/pageAspect-1.0)<=0.02)
      shortSide=Math.Min(rasterW,rasterH);
    }
    if(edge>0) shortSide=Math.Min(shortSide,Math.Max(64,edge));
    scale=shortSide/minDim;
    maxPixels=edge<=0?MaxReadingRasterPixels:(edge<=640?Math.Max(1000000.0,(double)edge*edge*2.0):16000000.0);
    scale=Math.Min(scale,65536.0/Math.Max(1.0,maxDim));
   } else if(pageRenderWidth>0) {
    scale=Math.Min(MaxPageRenderWidth,pageRenderWidth)/pageW;
    // Reading previews use page width. Small grid requests still fit their decode edge.
    bool smallPreview=edge>0&&edge<ReadingPreviewEdge;
    if(smallPreview)scale=Math.Min(scale,Math.Max(64,edge)/maxDim);
    scale=Math.Min(scale,16384.0/maxDim);
    maxPixels=smallPreview?8000000.0:MaxReadingRasterPixels;
   } else {
    // Full detail must never be smaller than the largest regular preview.
    double targetMax=edge>0?Math.Min(3200,Math.Max(64,edge)):Math.Max(3200,Math.Min(4096,Math.Ceiling(maxDim*1.5)));
    scale=targetMax/Math.Max(1.0,maxDim);
    maxPixels=8000000.0;
   }
   double dw=Math.Max(1.0,Math.Round(pageW*scale));
   double dh=Math.Max(1.0,Math.Round(pageH*scale));
   // Keep long previews bounded at 16 MP, full detail at 32 MP, and small grid cells smaller.
   if(dw*dh>maxPixels) {
    double shrink=Math.Sqrt(maxPixels/(dw*dh));
    dw=Math.Max(1.0,Math.Floor(dw*shrink));
    dh=Math.Max(1.0,Math.Floor(dh*shrink));
   }
   w=(int)dw;
   h=(int)dh;
  }
 }
}
