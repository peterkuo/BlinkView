using System;using System.IO;using System.Linq;using System.Collections.Generic;using System.Text.RegularExpressions;using System.Threading;
using System.Xml;
using SharpCompress.Archives;using SharpCompress.Readers;using SharpCompress.Common;
using SharpZip=SharpCompress.Archives.Zip.ZipArchive;
namespace BlinkView {
 // Every attempt owns only its staging file. Keep each source open without
 // delete sharing until publication, including aliases and multipart archives.
 static class AtomicOutput {
  public static void Write(string[] sources,string destination,FileStamp replace,Action<Stream> encode,CancellationToken token) {
   token.ThrowIfCancellationRequested();
   destination=Path.GetFullPath(destination);
   string stage=Path.Combine(Path.GetDirectoryName(destination),".blinkview-"+Guid.NewGuid().ToString("N")+".tmp");
   bool created=false;
   var guards=new List<FileStream>();
   try {
    foreach(string path in sources) {
     if(String.Equals(Path.GetFullPath(path),destination,StringComparison.OrdinalIgnoreCase))
      throw new IOException(I18n.T("目標與原始檔案相同，未覆寫原檔。"));
     guards.Add(File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite));
    }
    using(var stream=new FileStream(stage,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
     created=true;
     encode(stream);
    }
    token.ThrowIfCancellationRequested();
    if(replace==null)File.Move(stage,destination);
    else using(var prior=new FileStream(destination,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete,1)) {
     var draft=FileStamp.ReadPhysical(stage);
     if(draft==null||!FileStamp.Same(replace,FileStamp.FromHandle(prior.SafeFileHandle)))throw new FileChangedException(destination);
     token.ThrowIfCancellationRequested();
     FileStamp.ReplaceVerified(stage,destination,replace,draft);
    }
    created=false;
   } finally {
    foreach(var guard in guards)guard.Dispose();
    if(created)File.Delete(stage);
   }
  }
 }
 sealed class ConcatReadStream:Stream {
  readonly FileStream[] parts;
  readonly long[] offsets;
  readonly long totalLength;
  long position;
  public ConcatReadStream(string[] files) {
   parts=new FileStream[files.Length];
   offsets=new long[files.Length];
   long sum=0;
   try {
    for(int i=0;i<files.Length;i++) {
     var fs=new FileStream(files[i],FileMode.Open,FileAccess.Read,FileShare.Read);
     parts[i]=fs;
     offsets[i]=sum;
     sum=checked(sum+fs.Length);
    }
    totalLength=sum;
   } catch {
    Dispose();
    throw;
   }
  }
  public override bool CanRead { get { return true; } }
  public override bool CanSeek { get { return true; } }
  public override bool CanWrite { get { return false; } }
  public override long Length { get { return totalLength; } }
  public override long Position {
   get { return position; }
   set { if(value<0)throw new ArgumentOutOfRangeException("value"); position=value; }
  }
  public override void Flush() {}
  public override long Seek(long offset,SeekOrigin origin) {
   long target=origin==SeekOrigin.Begin?offset:origin==SeekOrigin.Current?position+offset:totalLength+offset;
   if(target<0)throw new IOException("無效的串流位置。");
   position=target;
   return position;
  }
  public override void SetLength(long value) { throw new NotSupportedException(); }
  public override void Write(byte[] buffer,int offset,int count) { throw new NotSupportedException(); }
  int PartIndex(long pos) {
   int lo=0,hi=parts.Length-1;
   while(lo<=hi) {
    int mid=(lo+hi)>>1;
    long start=offsets[mid];
    long end=mid+1<parts.Length?offsets[mid+1]:totalLength;
    if(pos<start) hi=mid-1;
    else if(pos>=end) lo=mid+1;
    else return mid;
   }
   return parts.Length-1;
  }
  public override int Read(byte[] buffer,int offset,int count) {
   if(count<=0||position>=totalLength)return 0;
   int totalRead=0;
   while(count>0&&position<totalLength) {
    int idx=PartIndex(position);
    long localPos=position-offsets[idx];
    var fs=parts[idx];
    if(fs.Position!=localPos)fs.Seek(localPos,SeekOrigin.Begin);
    long rem=fs.Length-localPos;
    int toRead=(int)Math.Min(count,rem);
    if(toRead<=0)break;
    int n=fs.Read(buffer,offset,toRead);
    if(n<=0)break;
    position+=n;offset+=n;count-=n;totalRead+=n;
   }
   return totalRead;
  }
  protected override void Dispose(bool disposing) {
   if(disposing&&parts!=null) {
    for(int i=0;i<parts.Length;i++) {
     if(parts[i]!=null) { try { parts[i].Dispose(); } catch {} parts[i]=null; }
    }
   }
   base.Dispose(disposing);
  }
 }

 // Windows container paths ignore case. Entry names inside a container retain their spelling.
 sealed class PicturePath : StringComparer {
  public static readonly PicturePath Comparer=new PicturePath();
  public override int GetHashCode(string value) {return OrdinalIgnoreCase.GetHashCode(value);}
  public override bool Equals(string left,string right) {return Compare(left,right)==0;}
  public override int Compare(string left,string right) {
   if(String.Equals(left,right,StringComparison.Ordinal))return 0;
   int order=OrdinalIgnoreCase.Compare(left,right);
   if(order!=0)return order;
   // Loader keys may prepend a size and '|'. Split only on the uncommon case-only tie.
   int bar=left.IndexOf('|'),slash=left.IndexOf(Path.DirectorySeparatorChar);
   int prefix=bar>=0 && slash>bar ? bar+1 : 0;
   string archive,entry;
   if(!ArchiveSource.Split(left.Substring(prefix),out archive,out entry))return 0;
   int start=prefix+archive.Length+1;
   return String.CompareOrdinal(left,start,right,start,left.Length-start);
  }
 }
 static partial class ArchiveSource {
  public const long MaxEntryBytes=512L*1024*1024,MaxTemporaryBytes=2L*1024*1024*1024;public const int MaxEntries=100000;
  static readonly string[] SplitBases=new[]{".zip",".rar",".7z",".tar",".tar.gz",".tgz",".tar.bz2",".tbz2",".tar.xz",".txz"}.Concat(BookFormats.Comics).ToArray();
  public static readonly string[] Extensions=SplitBases.Concat(BookFormats.Epub).Concat(BookFormats.Kindle).ToArray();
  static readonly Regex PartRarRx=new Regex(@"^(?<prefix>.+?)\.part(?<num>\d+)\.rar$",RegexOptions.IgnoreCase);
  static readonly Regex NumericSplitRx=new Regex(@"^(?<base>.+)\.(?<num>\d{3})$",RegexOptions.IgnoreCase);
  static readonly Regex LegacyRarPartRx=new Regex(@"^(?<prefix>.+?)\.(?<ext>[rs]\d{2})$",RegexOptions.IgnoreCase);
  static readonly Regex ZipSplitPartRx=new Regex(@"^(?<prefix>.+?)\.z(?<num>\d{2})$",RegexOptions.IgnoreCase);

  static readonly HashSet<string> imageTypes=new HashSet<string>(new[]{".jpg",".jpeg",".jfif",".jpe",".png",".heic",".heif",".hif",".avif",".webp",".bmp",".tif",".tiff",".gif",".dng",".cr3",".cr2",".nef",".arw",".raf",".orf",".rw2"},StringComparer.OrdinalIgnoreCase);
  static readonly HashSet<string> videoTypes=new HashSet<string>(new[]{".mp4",".mov",".mkv",".avi",".wmv",".webm",".m4v",".mpg",".mpeg",".mts",".m2ts",".m2t",".ts",".mxf",".vob",".rmvb",".rm",".asf",".f4v",".divx",".dv",".flv",".3gp",".ogv"},StringComparer.OrdinalIgnoreCase);
  static readonly HashSet<string> audioTypes=new HashSet<string>(new[]{".mp3",".flac",".wav",".m4a",".aac",".ogg",".opus",".wma",".aiff",".alac"},StringComparer.OrdinalIgnoreCase);
  static readonly HashSet<string> docTypes=new HashSet<string>(new[]{".pdf",".txt",".md",".rtf",".doc",".docx",".epub",".kepub",".html",".htm"}.Concat(BookFormats.Kindle),StringComparer.OrdinalIgnoreCase);
  static readonly HashSet<string> nestedArchiveTypes=new HashSet<string>(Extensions,StringComparer.OrdinalIgnoreCase);
  static readonly HashSet<string> junkNames=new HashSet<string>(new[]{"thumbs.db",".ds_store","desktop.ini"},StringComparer.OrdinalIgnoreCase);
  static readonly HashSet<string> blockedExecTypes=new HashSet<string>(new[]{".exe",".bat",".cmd",".com",".msi",".msp",".ps1",".vbs",".vbe",".js",".jse",".wsf",".wsh",".scr",".pif",".hta",".reg",".cpl",".lnk",".jar",".dll"},StringComparer.OrdinalIgnoreCase);
  public sealed class OtherEntry {public string Name;public string FullPath;public string ArchivePath;public string SourceLabel;public long Size;public int Priority;public string Icon;public bool IsVideo;public bool BlockedExec;
   public string DisplayName {get{return SourceLabel==null?Name:SourceLabel+" › "+Name;}}
   public override string ToString() {return Icon+DisplayName+"   ("+FormatFileSize(Size)+")";}
   static string FormatFileSize(long bytes) {
    if(bytes<1024)return bytes+" B";
    if(bytes<1024*1024)return (bytes/1024.0).ToString("0.#")+" KB";
    if(bytes<1024L*1024*1024)return (bytes/1048576.0).ToString("0.#")+" MB";
    return (bytes/1073741824.0).ToString("0.##")+" GB";
   }
  }
  sealed class Meta {public string Volume,Member;public int Frame;public bool Virtual;public EpubCatalog.Page Page;public string Name;public long Size;}
  sealed class ZipPage {public long Size,Crc;}
  sealed class Catalog {public string Identity,VolumeStamp;public volatile bool Retired;public bool Partial;public List<Meta> Items=new List<Meta>();public List<Meta> Others=new List<Meta>();public string[] EpubPages;public EpubCatalog.Book Epub;public TiffBook Tiff;public MobiBook Mobi;public bool HasVolumes;public volatile Collection Volumes;public bool Solid;public Dictionary<string,ZipPage> DistantZipPages;}
  sealed class Cache {public string File;public long Size,Used;public int Leases;public bool Retired,Volume;}
  sealed class VolumeSet {public string Primary;public string[] Files;public bool ConcatSplit;}
  sealed class ArchiveSession:IDisposable {
   public IArchive Archive;
   public IReader Reader;
   public bool IsSequential;
   readonly List<IDisposable> owned=new List<IDisposable>();
   public void Own(IDisposable d) { if(d!=null)owned.Add(d); }
   public void Dispose() {
    if(Reader!=null)try {Reader.Dispose();} catch {}
    if(Archive!=null)try {Archive.Dispose();} catch {}
    for(int i=owned.Count-1;i>=0;i--)try {owned[i].Dispose();} catch {}
    owned.Clear();
   }
  }

  static readonly object gate=new object();static readonly MetadataCache<Catalog> catalogs=new MetadataCache<Catalog>(128,StringComparer.OrdinalIgnoreCase);static readonly Dictionary<string,Cache> cache=new Dictionary<string,Cache>();
  static string root;static FileStream rootLock;static long reserved,ticks;static bool closed;
  public static Action<string,string> Progress;

  static bool IsNumericSplitArchive(string path,out string baseName,out int partNum) {
   baseName=null;partNum=0;
   if(String.IsNullOrEmpty(path))return false;
   var m=NumericSplitRx.Match(path);
   if(!m.Success)return false;
   string b=m.Groups["base"].Value;
   if(!SplitBases.Any(x=>b.EndsWith(x,StringComparison.OrdinalIgnoreCase)))return false;
   baseName=b;
   partNum=Int32.Parse(m.Groups["num"].Value);
   return partNum>=1;
  }

  public static bool Supports(string path) {
   if(String.IsNullOrEmpty(path))return false;
   if(PdfSource.Supports(path))return true;
   if(Extensions.Any(x=>path.EndsWith(x,StringComparison.OrdinalIgnoreCase)))return true;
   string bn;int pn;
   if(IsNumericSplitArchive(path,out bn,out pn))return true;
   if(LegacyRarPartRx.IsMatch(path)||ZipSplitPartRx.IsMatch(path))return true;
   return false;
  }

  public static bool IsEpub(string path) { return BookFormats.IsEpub(path); }

  public static bool SupportsFolderExpand(string path) {
   if(String.IsNullOrEmpty(path))return false;
   if(PdfSource.Supports(path)||IsEpub(path)||BookFormats.IsMobi(path)||path.EndsWith(".cbc",StringComparison.OrdinalIgnoreCase))return false;
   if(Sequential(path))return false;
   return Supports(path);
  }

  public static string NormalizeArchivePath(string path) {
   if(String.IsNullOrEmpty(path))return path;
   try {
    string full=Path.GetFullPath(path);
    string dir=Path.GetDirectoryName(full);
    string name=Path.GetFileName(full);
    if(String.IsNullOrEmpty(dir)||String.IsNullOrEmpty(name))return full;

    var pm=PartRarRx.Match(name);
    if(pm.Success) {
     string prefix=pm.Groups["prefix"].Value;
     int digits=pm.Groups["num"].Value.Length;
     int num;
     if(Int32.TryParse(pm.Groups["num"].Value,out num)&&num>1) {
      string c1=Path.Combine(dir,prefix+".part"+(1).ToString("D"+digits)+".rar");
      if(File.Exists(c1))return c1;
      string c2=Path.Combine(dir,prefix+".part1.rar");
      if(File.Exists(c2))return c2;
     }
     return full;
    }

    string bn;int pn;
    if(IsNumericSplitArchive(name,out bn,out pn)&&pn>1) {
     string first=Path.Combine(dir,bn+".001");
     if(File.Exists(first))return first;
     return full;
    }

    var lm=LegacyRarPartRx.Match(name);
    if(lm.Success) {
     string first=Path.Combine(dir,lm.Groups["prefix"].Value+".rar");
     if(File.Exists(first))return first;
     return full;
    }

    var zm=ZipSplitPartRx.Match(name);
    if(zm.Success) {
     string first=Path.Combine(dir,zm.Groups["prefix"].Value+".zip");
     if(File.Exists(first))return first;
     return full;
    }

    return full;
   } catch { return path; }
  }

  static VolumeSet ResolveVolumes(string path) {
   string full=NormalizeArchivePath(path);
   string dir=Path.GetDirectoryName(full);
   string name=Path.GetFileName(full);

   // 1. Numeric raw byte split: .7z.001 / .zip.001 / .rar.001 / .tar.001 ...
   string bn;int pn;
   if(IsNumericSplitArchive(name,out bn,out pn)) {
    var list=new List<string>();
    for(int i=1;i<=999;i++) {
     string candidate=Path.Combine(dir,bn+"."+i.ToString("D3"));
     if(!File.Exists(candidate))break;
     list.Add(candidate);
    }
    if(list.Count==0)list.Add(full);
    return new VolumeSet {Primary=list[0],Files=list.ToArray(),ConcatSplit=true};
   }

   // 2. Modern RAR multi-volume: .part1.rar, .part2.rar ...
   var pm=PartRarRx.Match(name);
   if(pm.Success) {
    string prefix=pm.Groups["prefix"].Value;
    int digits=pm.Groups["num"].Value.Length;
    var list=new List<string>();
    for(int i=1;i<=999;i++) {
     string c1=Path.Combine(dir,prefix+".part"+i.ToString("D"+digits)+".rar");
     string c2=Path.Combine(dir,prefix+".part"+i+".rar");
     string hit=File.Exists(c1)?c1:(File.Exists(c2)?c2:null);
     if(hit==null)break;
     list.Add(hit);
    }
    if(list.Count==0)list.Add(full);
    return new VolumeSet {Primary=list[0],Files=list.ToArray(),ConcatSplit=false};
   }

   // 3. Legacy RAR multi-volume: .rar + .r00, .r01 ...
   if(name.EndsWith(".rar",StringComparison.OrdinalIgnoreCase)) {
    string stem=name.Substring(0,name.Length-4);
    string r00=Path.Combine(dir,stem+".r00");
    if(File.Exists(r00)) {
     var list=new List<string> {full};
     for(char c='r';c<='z';c++) {
      bool any=false;
      for(int i=0;i<=99;i++) {
       string cand=Path.Combine(dir,stem+"."+c+i.ToString("D2"));
       if(!File.Exists(cand))break;
       list.Add(cand);any=true;
      }
      if(!any)break;
     }
     return new VolumeSet {Primary=full,Files=list.ToArray(),ConcatSplit=false};
    }
   }

   // 4. Split ZIP multi-volume: .zip MUST come first so SharpCompress reads central directory, followed by .z01, .z02 ...
   if(name.EndsWith(".zip",StringComparison.OrdinalIgnoreCase)) {
    string stem=name.Substring(0,name.Length-4);
    string z01=Path.Combine(dir,stem+".z01");
    if(File.Exists(z01)) {
     var list=new List<string> {full};
     for(int i=1;i<=99;i++) {
      string cand=Path.Combine(dir,stem+".z"+i.ToString("D2"));
      if(!File.Exists(cand))break;
      list.Add(cand);
     }
     return new VolumeSet {Primary=full,Files=list.ToArray(),ConcatSplit=false};
    }
   }

   return new VolumeSet {Primary=full,Files=new[]{full},ConcatSplit=false};
  }

  internal static string[] PictureVolumes(string path) {
   string physical=Container(path);
   if(physical==path)return null;
   string ext=Path.GetExtension(physical);
   if(!ext.Equals(".zip",StringComparison.OrdinalIgnoreCase)&&!ext.Equals(".rar",StringComparison.OrdinalIgnoreCase)&&ext!=".001")return null;
   var files=ResolveVolumes(physical).Files;
   return files.Length==1?null:files;
  }
  static string VolumeIdentity(VolumeSet vols) {
   if(TiffBook.IsTiff(vols.Primary)||BookFormats.IsMobi(vols.Primary)) {
    var stamp=FileStamp.ReadPhysical(vols.Primary);
    if(stamp==null)throw new IOException(BookFormats.IsMobi(vols.Primary)?"MOBI":"TIFF");
    return stamp.SessionIdentity();
   }
   // This key is process-local. The password store keeps its separate, stable key.
   // Same-length replacements can preserve LastWriteTime but change the file ID.
   var key=new System.Text.StringBuilder();
   foreach(string file in vols.Files) {
    var stamp=PathAvailability.Placeholder(file)?null:FileStamp.ReadPhysical(file);
    if(stamp==null)return Guid.NewGuid().ToString("N"); // never reuse unverified pixels
    key.Append(stamp.SessionIdentity()).Append('/');
   }
   return key.ToString();
  }

  public static bool Split(string path,out string archive,out string entry) {archive=entry=null;if(path==null)return false;for(int i=0;i<path.Length;i++)if(path[i]=='\\'||path[i]=='/'){string candidate=path.Substring(0,i);if((Supports(candidate)||(TiffBook.IsTiff(candidate)&&IsFrameName(path,i+1)))&&!Directory.Exists(candidate)){archive=candidate;entry=path.Substring(i+1).Replace('\\','/');return true;}}return false;}
  public static bool IsEntry(string path) {string a,e;return Split(path,out a,out e);}
  public static string Container(string path) {string a,e;return Split(path,out a,out e)?a:path;}
  public static string Label(string path) {string sourceName;return Label(path,out sourceName);}
  public static string Label(string path,out string sourceName) {
   string archive,entry;
   bool contained=Split(path,out archive,out entry);
   sourceName=Path.GetFileName(contained?archive:path);
   return contained?sourceName+" / "+entry:sourceName;
  }
  static bool Sequential(string p) {
   string test=p;
   string bn;int pn;
   if(IsNumericSplitArchive(p,out bn,out pn))test=bn;
   return new[]{".tar.gz",".tgz",".tar.bz2",".tbz2",".tar.xz",".txz"}.Any(x=>test.EndsWith(x,StringComparison.OrdinalIgnoreCase));
  }
  static string SafeName(string n) {
   if(n==null)return null;
   n=n.Replace('\\','/');
   if(n.Length==0||n.Length>2048||n.EndsWith("/"))return null;
   foreach(var p in n.Split('/')) {
    if(p.Length==0||p=="."||p=="..")return null;
    if(p.Length>=2&&p[1]==':')return null;
    if(p.Any(c=>c<32))return null;
   }
   return n;
  }
  static string SanitizeDiskFileName(string name) {
   if(String.IsNullOrWhiteSpace(name))return "file";
   var invalid=Path.GetInvalidFileNameChars();
   var chars=name.ToCharArray();
   for(int i=0;i<chars.Length;i++) if(chars[i]<32||Array.IndexOf(invalid,chars[i])>=0) chars[i]='_';
   string cleaned=new string(chars).Trim().TrimEnd('.',' ');
   return String.IsNullOrWhiteSpace(cleaned)?"file":cleaned;
  }
  static FileStream Open(string p) {return new FileStream(p,FileMode.Open,FileAccess.Read,FileShare.Read);}
  static ReaderOptions Options(string password) {return new ReaderOptions {Password=password,LeaveStreamOpen=true};}
  static bool PasswordError(Exception e) {for(var x=e;x!=null;x=x.InnerException) {string m=x.Message.ToLowerInvariant();if(x is System.Security.Cryptography.CryptographicException||m.Contains("password")||m.Contains("encrypted")||m.Contains("decrypt"))return true;}return false;}
  static bool DecryptError(Exception e){return !(e is IOException)&&!(e is OperationCanceledException)&&!(e is OutOfMemoryException)&&!(e is UnauthorizedAccessException);}
  static bool CoreError(Exception e) {return e.GetType().Namespace!=null&&e.GetType().Namespace.StartsWith("SharpCompress");}
  static void CheckType(IArchive a,Catalog catalog) {
   if(a.Type!=ArchiveType.Zip&&a.Type!=ArchiveType.Rar&&a.Type!=ArchiveType.SevenZip&&a.Type!=ArchiveType.Tar)throw new IOException("此容器格式尚未支援。");
   if(!a.IsComplete) {
    if(catalog.Items.Count>0) { catalog.Partial=true; AppLog.Write("Archive","Incomplete archive opened with partial entries: "+catalog.Items.Count); return; }
    throw new IOException("封存檔不完整或缺少其他分卷，請確認所有分卷皆在同一資料夾。");
   }
  }

  // SharpCompress 0.50.12 can swallow the AES password error while detecting
  // ZIP. Only retry the format probe when detection failed with a password.
  // Let the ZIP reader validate the supplied password on the actual entry.
  static IArchive OpenSeekableArchive(Stream input,string password) {
   try {return ArchiveFactory.OpenArchive(input,Options(password));}
   catch(ArchiveOperationException) {
    if(password==null)throw;
    input.Position=0;
    if(!SharpZip.IsZipFile(input,null))throw;
    input.Position=0;
    return SharpZip.OpenArchive(input,Options(password));
   }
  }

  sealed class UnsupportedRarVolumeException:IOException {
   public UnsupportedRarVolumeException(Exception inner)
    :base(I18n.T("目前不支援跨分卷解密此 RAR 檔案。"),inner) {}
  }
  static void CheckEntryError(Exception ex,bool encrypted) {
   if(ex is UnsupportedRarVolumeException||ex is ArchivePasswordException)return;
   // MultiVolumeReadOnlyStream has no distinct error code for this case.
   // Match the upstream error only. Some encrypted RAR entries fit one part.
   for(var e=ex;e!=null;e=e.InnerException)
    if(e is InvalidFormatException&&e.Message=="Sharpcompress currently does not support multi-volume decryption.")
     throw new UnsupportedRarVolumeException(ex);
   if(PasswordError(ex)||(encrypted&&DecryptError(ex)))throw new ArchivePasswordException();
  }

  static ArchiveSession OpenSession(string path,string password,VolumeSet vols) {
   var session=new ArchiveSession();
   try {
    if(vols.ConcatSplit) {
     var concat=new ConcatReadStream(vols.Files);
     session.Own(concat);
     if(Sequential(path)) {
      session.IsSequential=true;
      session.Reader=ReaderFactory.OpenReader(concat,Options(password));
     } else {
      session.Archive=OpenSeekableArchive(concat,password);
     }
     return session;
    }
    if(vols.Files.Length>1) {
     var infos=vols.Files.Select(f=>new FileInfo(f)).ToArray();
     var options=new ReaderOptions {Password=password};
     try {session.Archive=ArchiveFactory.OpenArchive(infos,options);}
     catch(ArchiveOperationException) {
      if(password==null||!SharpZip.IsZipFile(infos[0],null))throw;
      session.Archive=SharpZip.OpenArchive(infos,options);
     }
     return session;
    }
    var fs=Open(vols.Primary);
    session.Own(fs);
    if(Sequential(path)) {
     session.IsSequential=true;
     session.Reader=ReaderFactory.OpenReader(fs,Options(password));
    } else {
     session.Archive=OpenSeekableArchive(fs,password);
    }
    return session;
   } catch {
    session.Dispose();
    throw;
   }
  }

  static bool Add(Catalog c,IEntry e,HashSet<string> names,ref int count,ref long total,Dictionary<string,IArchiveEntry> epubDocuments=null) {
   ArchiveScope.Token.ThrowIfCancellationRequested();
   if(++count>MaxEntries) { c.Partial=true; AppLog.Write("Archive","Entry count exceeded "+MaxEntries+"; remaining entries skipped."); return false; }
   if(e.Size<0) { c.Partial=true; AppLog.Write("Archive","Skipped negative-size entry: "+AppLog.SafeName(e.Key)); return true; }
   if(e.IsDirectory||!String.IsNullOrEmpty(e.LinkTarget))return true;
   string name=SafeName(e.Key);if(name==null)return true;
   if(!imageTypes.Contains(Path.GetExtension(name))) {
    c.Others.Add(new Meta {Name=name,Size=e.Size});
    if(epubDocuments!=null&&!epubDocuments.ContainsKey(name))epubDocuments.Add(name,(IArchiveEntry)e);
    return true;
   }
   if(e.Size>MaxEntryBytes) { c.Others.Add(new Meta {Name=name,Size=e.Size}); AppLog.Write("Archive","Skipped oversized image entry (>512 MiB): "+AppLog.SafeName(name)); return true; }
   if(!names.Add(name)) { AppLog.Write("Archive","Skipped duplicate image entry: "+AppLog.SafeName(name)); return true; }
   if(c.Solid) {
    long nextTotal=total+e.Size;
    if(nextTotal<total||nextTotal>MaxTemporaryBytes) { c.Partial=true; AppLog.Write("Archive","Solid archive exceeded 2 GiB cap; remaining entries skipped."); return false; }
    total=nextTotal;
   }
   if(epubDocuments!=null)epubDocuments.Add(name,(IArchiveEntry)e);
   c.Items.Add(new Meta {Name=name,Size=e.Size});
   return true;
  }
  static string[] ReadEpubOrder(Dictionary<string,IArchiveEntry> documents,Catalog catalog) {
   if(catalog.Items.Count==0)return new string[0];
   try {
    var names=new HashSet<string>(catalog.Items.Select(i=>i.Name),StringComparer.Ordinal);
    var ordered=EpubCatalog.ReadBook(documents,names,ArchiveScope.Token);
    if(ordered!=null) {catalog.Partial|=ordered.Partial;return EpubOrder(catalog,ordered);}
   } catch(Exception ex) {
    if(!(ex is XmlException||ex is IOException||ex is InvalidDataException||ex is NotSupportedException||CoreError(ex)))throw;
    AppLog.Write("Archive","EPUB reading order unavailable. Using natural filename order.",ex);
   }
   var natural=Comparer<string>.Create(PhotoCatalog.Natural);
   return catalog.Items.Select(i=>i.Name).OrderBy(name=>Path.GetFileName(name),natural).ThenBy(name=>name,natural).ToArray();
  }
  static Catalog LoadCatalog(string path,string password) {
   var vols=ResolveVolumes(path);
   var c=new Catalog {VolumeStamp=VolumeIdentity(vols),Identity=Guid.NewGuid().ToString("N")};var names=new HashSet<string>(StringComparer.Ordinal);int count=0;long total=0;
   try {
    if(TiffBook.IsTiff(vols.Primary)) {
     c.Tiff=TiffBook.TryOpen(vols.Primary,ArchiveScope.Token);
     c.Partial=c.Tiff==null;
     if(c.Tiff!=null)for(int i=0;i<c.Tiff.Count;i++) {
      ArchiveScope.Token.ThrowIfCancellationRequested();
      c.Items.Add(new Meta {Name=FrameName(i),Virtual=true,Frame=i});
     }
     return c;
    }
    using(var session=OpenSession(vols.Primary,password,vols)) {
     if(session.IsSequential) {
      c.Solid=true;if(Progress!=null)Progress(vols.Primary,"正在讀取循序封存目錄…");
      try {
       if(session.Reader.Type!=ArchiveType.Tar)throw new IOException("只支援壓縮 TAR 組合，不支援任意巢狀容器。");
       while(session.Reader.MoveToNextEntry()) { if(!Add(c,session.Reader.Entry,names,ref count,ref total)) break; }
      } catch(Exception ex) {
       c.Partial=true;
       if(c.Items.Count>0 && !PasswordError(ex) && !(ex is OperationCanceledException)) AppLog.Write("Archive","Stopped reading sequential archive after partial success ("+c.Items.Count+" items).",ex);
       else throw;
      } finally {session.Reader.Cancel();}
     } else {
      bool epub=IsEpub(vols.Primary);
      if(epub&&session.Archive.Type!=ArchiveType.Zip)throw new IOException("無法讀取封存檔：格式不支援、缺少分卷或檔案損壞。");
      var documents=epub?new Dictionary<string,IArchiveEntry>(StringComparer.Ordinal):null;
      c.Solid=session.Archive.IsSolid;
      try {
       bool plainZip=session.Archive.Type==ArchiveType.Zip && !c.Solid && vols.Files.Length==1 &&
           Path.GetExtension(path).Equals(".cbz",StringComparison.OrdinalIgnoreCase);
       foreach(var e in session.Archive.Entries) {
        int previous=c.Items.Count;
        if(!Add(c,e,names,ref count,ref total,documents)){plainZip=false;break;}
        if(!plainZip)continue;
        if(e.IsEncrypted){plainZip=false;continue;}
        if(count>=256 && c.Items.Count!=previous && c.Items[previous].Name==e.Key) {
         if(c.DistantZipPages==null)c.DistantZipPages=new Dictionary<string,ZipPage>(StringComparer.Ordinal);
         c.DistantZipPages.Add(e.Key,new ZipPage {Size=e.Size,Crc=e.Crc});
        }
       }
       if(!plainZip)c.DistantZipPages=null;
      } catch(Exception ex) {
       c.DistantZipPages=null;
       c.Partial=true;
       if(c.Items.Count>0 && !PasswordError(ex) && !(ex is OperationCanceledException)) AppLog.Write("Archive","Stopped enumerating archive entries after partial success ("+c.Items.Count+" items).",ex);
       else throw;
      }
      CheckType(session.Archive,c);
      if(epub)c.EpubPages=ReadEpubOrder(documents,c);
      else if(session.Archive.Type==ArchiveType.Zip&&CollectionContainer(vols.Primary))
       c.HasVolumes=c.Others.Any(i=>IsVolume(i.Name))||
        (vols.Primary.EndsWith(".cbc",StringComparison.OrdinalIgnoreCase)&&
         c.Others.Any(i=>String.Equals(i.Name,"comics.txt",StringComparison.OrdinalIgnoreCase)));
     }
    }
   }catch(Exception ex){if(PasswordError(ex)||(password!=null&&CoreError(ex)))throw new ArchivePasswordException();if(ex is OperationCanceledException||ex is IOException)throw;AppLog.Write("Archive","Failed to load archive "+AppLog.SafeName(path),ex);throw new IOException("無法讀取封存檔：格式不支援、缺少分卷或檔案損壞。");}
   return c;
  }
  // A rescan forces one fresh catalog per encountered container, including nested folder scans.
  [ThreadStatic] static HashSet<string> refreshPending;
  static long catalogRevision;
  internal sealed class RefreshScope : IDisposable {
   readonly HashSet<string> previous=refreshPending;
   public RefreshScope() {refreshPending=new HashSet<string>(StringComparer.OrdinalIgnoreCase);}
   public void Dispose() {refreshPending=previous;}
  }
  static Catalog GetCatalog(string path) {
   string primary=NormalizeArchivePath(path);
   var vols=ResolveVolumes(primary);
   string id=VolumeIdentity(vols);
   bool force=refreshPending!=null && refreshPending.Add(primary);
   long revision;
   lock(gate) {
    Catalog cached;
    if(force) {
     if(catalogs.TryGetValue(primary,out cached)) {
      cached.Retired=true;
      RetireEntries(cached.Identity);
      catalogs.Remove(primary);
     }
     catalogRevision++;
    }
    if(catalogs.TryGetValue(primary,out cached)&&cached.VolumeStamp==id)return cached;
    revision=catalogRevision;
   }
   var value=BookFormats.IsMobi(primary)?LoadMobi(vols,id):TiffBook.IsTiff(primary)?LoadCatalog(primary,null):ArchivePasswords.Run(primary,"#catalog",pw=>LoadCatalog(primary,pw));
   lock(gate) {
    Catalog existing;
    if(catalogs.TryGetValue(primary,out existing)&&existing.VolumeStamp==value.VolumeStamp)return existing;
    if(revision==catalogRevision) {
     catalogs[primary]=value;
    }
   }
   return value;
  }
  // A cached catalog does not guarantee that all its volumes are still
  // resident. Recheck the physical set on each speculative entry read.
  internal static PreloadDecision CheckPreload(string path,CancellationToken token,Func<string,AvailabilityKind> inspect=null) {
   token.ThrowIfCancellationRequested();
   string physical=Container(path);
   string ignored;
   if(!Supports(physical)||PdfSource.Supports(physical))
    return CloudPreloadPolicy.Evaluate(inspect==null?PathAvailability.Inspect(physical,out ignored):inspect(physical));
   foreach(string volume in ResolveVolumes(physical).Files) {
    token.ThrowIfCancellationRequested();
    var decision=CloudPreloadPolicy.Evaluate(inspect==null?PathAvailability.Inspect(volume,out ignored):inspect(volume));
    if(decision!=PreloadDecision.AllowLocal)return decision;
   }
   return PreloadDecision.AllowLocal;
  }
  public static string[] ReadFolderZip(string path,bool recursive,ISet<string> extensions,CancellationToken token,bool interactive,Action<string> skipped) {
   if(!SupportsFolderExpand(path)) return new string[0];
   try {
    // Automatic indexing must not fetch a neighboring archive or any split
    // volume. Opening a book explicitly still goes directly to Read.
    var decision=CheckPreload(path,token);
    if(decision!=PreloadDecision.AllowLocal) {
     skipped(I18n.T(CloudPreloadPolicy.ReasonLabel(decision)));
     return new string[0];
    }
    using(var scope=new ArchiveScope(interactive,token)) return Read(path,recursive,extensions,token,interactive);
   }
   catch(Exception ex) {
    if(!(ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException || ex is NotSupportedException || ex is ArgumentException)) throw;
    AppLog.Write("Archive","Skipped folder archive "+AppLog.SafeName(path)+": "+ex.Message);
    skipped("略過封存檔："+Path.GetFileName(path)+" · "+ex.Message);
    return new string[0];
   }
  }
  internal static string[] ReadOrdered(string path,bool recursive,ISet<string> extensions,CancellationToken token,bool interactive,out bool collection) {
   collection=false;
   using(var scope=new ArchiveScope(interactive&&ArchiveScope.Interactive,token)) {
    token.ThrowIfCancellationRequested();
    string primary=NormalizeArchivePath(path);
    var catalog=GetCatalog(primary);
    var volumes=GetCollection(primary,catalog);
    var regular=BookFormats.ReadingOrder(primary,ReadPages(primary,catalog,recursive,extensions,token));
    if(volumes==null)return regular;
    var ordered=volumes.Parts.SelectMany(v=>PartFiles(primary,catalog,v,extensions)).ToArray();
    if(ordered.Length==0)return regular;
    collection=true;
    return primary.EndsWith(".cbc",StringComparison.OrdinalIgnoreCase)?ordered:regular.Concat(ordered).ToArray();
   }
  }
  public static string[] Read(string path,bool recursive,ISet<string> extensions,CancellationToken token,bool interactive=true) {
   if(PdfSource.Supports(path))return PdfSource.Read(path,token,interactive);
   if(path.EndsWith(".cbc",StringComparison.OrdinalIgnoreCase)) {
    bool collection;
    return ReadOrdered(path,recursive,extensions,token,interactive,out collection);
   }
   using(var scope=new ArchiveScope(interactive&&ArchiveScope.Interactive,token)) {
    token.ThrowIfCancellationRequested();
    string primary=NormalizeArchivePath(path);
    var catalog=GetCatalog(primary);
    return ReadPages(primary,catalog,recursive,extensions,token);
   }
  }
  static string[] ReadPages(string primary,Catalog catalog,bool recursive,ISet<string> extensions,CancellationToken token) {
    // TIFF and MOBI frames are numbered pages. Their encoding is not a file selection.
    var pages=catalog.EpubPages??catalog.Items.Where(e=>recursive||e.Name.IndexOf('/')<0).Select(e=>e.Name);
    return pages.Where(name=>{token.ThrowIfCancellationRequested();return catalog.Tiff!=null||catalog.Mobi!=null||extensions.Contains(Path.GetExtension(name));})
        .Select(name=>primary+Path.DirectorySeparatorChar+name.Replace('/',Path.DirectorySeparatorChar)).ToArray();
  }
  public static long? Size(string path) {if(PdfSource.IsEntry(path))return PdfSource.Size(path);try {string a,e;if(!Split(path,out a,out e))return new FileInfo(path).Length;var m=FindPage(GetCatalog(a),a,e);return m==null?(long?)null:m.Size;}catch{return null;}}
  // Only a complete directory can prove that a previously selected page is gone.
  internal static HashSet<string> CompleteEntryNames(string path) {
   try {
    var catalog=GetCatalog(path);
    if(catalog.Partial)return null;
    var names=new HashSet<string>(catalog.Items.Concat(catalog.Others).Select(item=>item.Name),StringComparer.Ordinal);
    if(catalog.HasVolumes) {
     if(catalog.Volumes==null||catalog.Volumes.Partial)return null;
     foreach(var part in catalog.Volumes.Parts) {
      if(part.Pages==null)return null;
      names.UnionWith(part.ByName.Keys);
     }
    }
    return names;
   } catch(IOException) {return null;}
   catch(UnauthorizedAccessException) {return null;}
   catch(InvalidDataException) {return null;}
   catch(OperationCanceledException) {return null;}
   catch(NotSupportedException) {return null;}
   catch(ArgumentException) {return null;}
  }
  public static bool Exists(string path) {if(PdfSource.IsEntry(path))return PdfSource.Exists(path);if(!IsEntry(path))return File.Exists(path);try {string a,e;Split(path,out a,out e);return FindPage(GetCatalog(a),a,e)!=null;}catch(ArchivePasswordException){return File.Exists(Container(path));}catch{return false;}}
  static void EnsureRoot() {
   if(closed)throw new OperationCanceledException();if(root!=null)return;
   string parent=PackagePaths.TempRoot;foreach(string old in Directory.GetDirectories(parent,"BlinkView-Archive-*"))try {using(var f=new FileStream(Path.Combine(old,"owner.lock"),FileMode.Open,FileAccess.ReadWrite,FileShare.None)){}Directory.Delete(old,true);}catch{}
   string next=Path.Combine(parent,"BlinkView-Archive-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(next);rootLock=new FileStream(Path.Combine(next,"owner.lock"),FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);root=next;
  }
  static void Reserve(long bytes) {lock(gate){EnsureRoot();while(reserved+bytes>MaxTemporaryBytes){var victim=cache.Where(x=>!x.Value.Volume&&x.Value.Leases==0).OrderBy(x=>x.Value.Used).FirstOrDefault();if(victim.Key==null)throw new IOException("封存暫存額度使用中（上限 2 GiB），請稍後重試。");File.Delete(victim.Value.File);reserved-=victim.Value.Size;cache.Remove(victim.Key);}reserved+=bytes;}}
  public sealed class Lease:IDisposable {public string Path;internal string Key;internal Action OnDispose;public void Dispose(){if(OnDispose!=null){var cb=OnDispose;OnDispose=null;cb();return;}if(Key==null)return;lock(gate){Cache c;if(cache.TryGetValue(Key,out c)){c.Leases--;c.Used=++ticks;if(c.Retired&&c.Leases==0)RemoveRetired(Key,c);}}Key=null;}}
  static void RetireEntries(string id) {
   string prefix=id+"|";
   foreach(var item in cache.Where(k=>k.Key.StartsWith(prefix,StringComparison.Ordinal)).ToArray()) {
    item.Value.Retired=true;
    if(item.Value.Leases==0)RemoveRetired(item.Key,item.Value);
   }
  }
  static void RemoveRetired(string key,Cache item) {
   try {File.Delete(item.File);cache.Remove(key);if(!item.Volume)reserved-=item.Size;}
   catch(IOException) {} catch(UnauthorizedAccessException) {}
  }
  static Lease Cached(string key) {lock(gate){Cache c;if(!cache.TryGetValue(key,out c))return null;c.Leases++;c.Used=++ticks;return new Lease {Path=c.File,Key=key};}}
  static string Key(string id,string name) {return id+"|"+name;}
  static bool Rar4(string path) {using(var s=Open(path)){byte[] h=new byte[8];return s.Read(h,0,h.Length)>=7&&h[0]==0x52&&h[1]==0x61&&h[2]==0x72&&h[3]==0x21&&h[6]==0;}}
  static readonly uint[] crcTable=MakeCrc();static uint[] MakeCrc(){var t=new uint[256];for(uint i=0;i<256;i++){uint v=i;for(int j=0;j<8;j++)v=(v>>1)^((v&1)!=0?0xedb88320u:0);t[i]=v;}return t;}
  static uint Crc(uint crc,byte[] bytes,int n){for(int i=0;i<n;i++)crc=crcTable[(crc^bytes[i])&255]^(crc>>8);return crc;}
  static bool ImageHeader(string path){byte[] b=new byte[16];using(var s=File.OpenRead(path)){if(s.Read(b,0,b.Length)<12)return false;}if(b[0]==255&&b[1]==216&&b[2]==255)return true;if(b[0]==137&&b[1]==80&&b[2]==78&&b[3]==71&&b[4]==13&&b[5]==10&&b[6]==26&&b[7]==10)return true;if(b[0]==66&&b[1]==77)return true;if(b[0]==71&&b[1]==73&&b[2]==70&&b[3]==56)return true;if(System.Text.Encoding.ASCII.GetString(b,0,4)=="RIFF"&&System.Text.Encoding.ASCII.GetString(b,8,4)=="WEBP")return true;if((b[0]==73&&b[1]==73)||(b[0]==77&&b[1]==77))return true;if(System.Text.Encoding.ASCII.GetString(b,0,8)=="FUJIFILM")return true;return System.Text.Encoding.ASCII.GetString(b,4,4)=="ftyp";}
  static void Store(Catalog catalog,IEntry entry,Func<Stream> open,bool encrypted,bool verifyCrc=false,Action cancel=null) {
   string name=SafeName(entry.Key);if(name==null)return;
   Store(catalog,name,entry.Size,verifyCrc?(uint)entry.Crc:0,open,encrypted,verifyCrc,cancel);
  }
  static void Store(Catalog catalog,string name,long size,uint expectedCrc,Func<Stream> open,bool encrypted,bool verifyCrc,Action cancel) {
   string key=Key(catalog.Identity,name);lock(gate)if(cache.ContainsKey(key))return;
   if(size<0||size>MaxEntryBytes)throw new IOException("單張圖片超過 512 MiB 解壓限制。");Reserve(size);string file=Path.Combine(root,Guid.NewGuid().ToString("N")+Path.GetExtension(name));bool kept=false;
   try {uint crc=0xffffffffu;using(var input=open())using(var output=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None)){var buffer=new byte[65536];long total=0;int n;while((n=input.Read(buffer,0,buffer.Length))>0){if(ArchiveScope.Token.IsCancellationRequested){if(cancel!=null)cancel();ArchiveScope.Token.ThrowIfCancellationRequested();}lock(gate)if(closed){if(cancel!=null)cancel();throw new OperationCanceledException();}total+=n;if(total>size||total>MaxEntryBytes){if(cancel!=null)cancel();throw new IOException("實際解壓量超過宣告或安全限制。");}output.Write(buffer,0,n);if(verifyCrc)crc=Crc(crc,buffer,n);}if(total!=size){if(encrypted)throw new ArchivePasswordException();throw new IOException("解壓資料長度不符。");}}
    if(verifyCrc&&~crc!=expectedCrc){if(encrypted)throw new ArchivePasswordException();throw new InvalidDataException();}
    if(encrypted&&!ImageHeader(file))throw new ArchivePasswordException();
    lock(gate){
     if(closed||catalog.Retired)throw new OperationCanceledException();
     if(!cache.ContainsKey(key)){cache.Add(key,new Cache {File=file,Size=size,Used=++ticks});kept=true;}
    }
   }catch(Exception ex){CheckEntryError(ex,encrypted);throw;}
   finally {if(!kept){try{if(File.Exists(file))File.Delete(file);}finally{if(!File.Exists(file)){lock(gate)reserved-=size;}}}}
  }
  // The framework ZIP reader looks up exact central-directory names. Keep the
  // streaming reader for early entries and for ZIP variants it cannot decode.
  static bool TryReadDistantZipPage(string path,string name,Catalog catalog) {
   ZipPage page;
   if(catalog.DistantZipPages==null||!catalog.DistantZipPages.TryGetValue(name,out page))return false;
   try {
    using(var file=Open(path))
    using(var zip=new System.IO.Compression.ZipArchive(file,System.IO.Compression.ZipArchiveMode.Read)) {
     var entry=zip.GetEntry(name);
     if(entry==null||entry.FullName!=name||entry.Length!=page.Size)return false;
     Store(catalog,name,page.Size,(uint)page.Crc,entry.Open,false,true,null);
     return true;
    }
   } catch(InvalidDataException){return false;}catch(NotSupportedException){return false;}
  }
  static Lease Extract(string path,string name,Catalog catalog,string password) {
   string primary=NormalizeArchivePath(path);
   string key=Key(catalog.Identity,name);var ready=Cached(key);if(ready!=null)return ready;bool encrypted=false;
   try {
    if(TryReadDistantZipPage(primary,name,catalog)) {
     ready=Cached(key);if(ready!=null)return ready;
    }
    var vols=ResolveVolumes(primary);
    using(var session=OpenSession(primary,password,vols)) {
     if(session.IsSequential) {ExtractSequence(primary,session.Reader,catalog,name);}
     else {
      var a=session.Archive;
      var entry=a.Entries.FirstOrDefault(e=>String.Equals(SafeName(e.Key),name,StringComparison.Ordinal));if(entry==null)throw new FileNotFoundException("封存檔內找不到圖片。");encrypted=entry.IsEncrypted||a.IsEncrypted;if(encrypted&&password==null)throw new ArchivePasswordException();
      if(a.IsSolid){if(Progress!=null)Progress(primary,"正在解壓固實封存檔…");using(var reader=a.ExtractAllEntries())ExtractSequence(primary,reader,catalog,name);}
      else Store(catalog,entry,()=>entry.OpenEntryStream(),encrypted,encrypted&&Rar4(primary));
     }
    }
   }catch(Exception ex){CheckEntryError(ex,encrypted);if(ex is OperationCanceledException||ex is IOException)throw;throw new IOException("封存圖片解壓失敗：格式不支援、缺少分卷或資料損壞。");}
   ready=Cached(key);if(ready==null)throw new IOException("解壓暫存已被回收，請重試。");return ready;
  }
  static void ExtractSequence(string path,IReader reader,Catalog c,string target) {try {long total=0;int count=0;while(reader.MoveToNextEntry()) {ArchiveScope.Token.ThrowIfCancellationRequested();var e=reader.Entry;total=checked(total+Math.Max(0,e.Size));if(++count>MaxEntries||total>MaxTemporaryBytes)throw new IOException("循序解壓超過 2 GiB 或項目數限制。");string name=SafeName(e.Key);if(name!=null&&!e.IsDirectory&&String.IsNullOrEmpty(e.LinkTarget)&&imageTypes.Contains(Path.GetExtension(name)))Store(c,e,()=>reader.OpenEntryStream(),e.IsEncrypted,e.IsEncrypted&&Rar4(path),()=>reader.Cancel());if(String.Equals(name,target,StringComparison.Ordinal))return;}}finally{reader.Cancel();}}
  public static Lease Materialize(string path) {string a,e;if(!Split(path,out a,out e))return new Lease {Path=path};return BookSources.For(a).OpenPage(path,a,e);}
  internal static Lease MaterializeEntry(string a,string e) {ArchiveScope.Token.ThrowIfCancellationRequested();if(SafeName(e)==null)throw new IOException("無效封存圖片路徑。");string primary=NormalizeArchivePath(a);var c=GetCatalog(primary);
   var meta=FindPage(c,primary,e);
   if(meta==null)throw new FileNotFoundException("封存檔內找不到圖片。");
   if(meta.Page!=null&&meta.Page.Image!=null)e=meta.Page.Image;
   if(c.Mobi!=null)return ReadMobiPage(primary,c,meta);
   var cached=Cached(Key(c.Identity,e));if(cached!=null)return cached;
   if(meta.Volume!=null)return ReadVolumePage(primary,c,meta);
   if(c.Tiff!=null)return GeneratePage(c,e,stream=>c.Tiff.WritePng(meta.Frame,stream,ArchiveScope.Token));
   if(meta.Page!=null&&meta.Page.Parts!=null)return ArchivePasswords.Run(primary,e,pw=>ComposedPage(primary,c,meta,pw));
   return ArchivePasswords.Run(primary,e,pw=>Extract(primary,e,c,pw));
  }
  public static int CachedFileCount(string archivePath) {if(String.IsNullOrEmpty(archivePath)||PdfSource.Supports(archivePath))return 0;string primary=NormalizeArchivePath(archivePath);lock(gate){Catalog c;return catalogs.TryGetValue(primary,out c)?c.Items.Count+c.Others.Count:0;}}
  public static OtherEntry ClassifyOther(string displayName,long size,string fullPath=null) {
   string rawLeaf=Path.GetFileName(displayName.Replace('/','\\'))??"";
   string cleanLeaf=SanitizeDiskFileName(rawLeaf);
   string ext=Path.GetExtension(cleanLeaf.Length>0?cleanLeaf:displayName)??"";
   string leaf=rawLeaf;
   bool isVid=videoTypes.Contains(ext);
   bool isAud=audioTypes.Contains(ext);
   bool isDoc=docTypes.Contains(ext);
   bool isArc=nestedArchiveTypes.Contains(ext)||Supports(displayName);
   bool isBlocked=blockedExecTypes.Contains(ext);
   bool isJunk=junkNames.Contains(leaf)||leaf.StartsWith("._",StringComparison.Ordinal)||leaf.Equals("BlinkView.ini",StringComparison.OrdinalIgnoreCase);
   int prio=isVid?0:isAud?1:isDoc?2:isArc?3:isBlocked?5:isJunk?6:4;
   string icon=isVid?"🎬 ":isAud?"🎵 ":isDoc?"📖 ":isArc?"📦 ":isBlocked?"⚠ ":"📄 ";
   return new OtherEntry {Name=displayName,FullPath=fullPath,Size=size,Priority=prio,Icon=icon,IsVideo=isVid,BlockedExec=isBlocked};
  }
  public static OtherEntry[] ListOtherArchiveFiles(string archivePath,ISet<string> catalog,CancellationToken token) {
   string primary=NormalizeArchivePath(archivePath);
   using(var scope=new ArchiveScope(true,token)) {
    var archive=GetCatalog(primary);
    var result=new List<OtherEntry>();
    foreach(var item in archive.Others.Concat(archive.Items)) {
     if(item.Virtual)continue;
     token.ThrowIfCancellationRequested();
     string path=Path.Combine(primary,item.Name.Replace('/',Path.DirectorySeparatorChar));
     if(catalog.Contains(path))continue;
     var entry=ClassifyOther(item.Name,item.Size,path);
     entry.ArchivePath=primary;
     result.Add(entry);
    }
    return result.ToArray();
   }
  }
  public static OtherEntry[] ListOtherFolderFiles(string folderPath,ISet<string> catalog,CancellationToken token,int maxItems=Int32.MaxValue,Action<OtherEntry[]> firstBatch=null,ISet<string> visited=null) {
   string rootFull=Path.GetFullPath(folderPath);
   string prefix=rootFull.TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)+Path.DirectorySeparatorChar;
   var result=new List<OtherEntry>();
   var dirs=new Stack<string>();
   dirs.Push(rootFull);
   while(dirs.Count>0&&result.Count<maxItems) {
    token.ThrowIfCancellationRequested();
    string dir=dirs.Pop();
    if(visited!=null&&!visited.Add(dir))continue;
    try {
     foreach(string f in Directory.EnumerateFiles(dir)) {
      token.ThrowIfCancellationRequested();
      if(catalog.Contains(f))continue;
      string leaf=Path.GetFileName(f)??"";
      if(leaf.StartsWith(".blinkview-",StringComparison.OrdinalIgnoreCase))continue;
      long sz=0;try{sz=new FileInfo(f).Length;}catch{}
      string rel=f.Substring(prefix.Length);
      result.Add(ClassifyOther(rel,sz,f));
      if(firstBatch!=null&&result.Count==128)firstBatch(result.ToArray());
      if(result.Count>=maxItems)break;
     }
    } catch(OperationCanceledException) {throw;} catch {}
    if(result.Count<maxItems) {
     try {
      var subs=Directory.EnumerateDirectories(dir).Select(d=>{token.ThrowIfCancellationRequested();return d;}).OrderByDescending(d=>d,StringComparer.OrdinalIgnoreCase).ToArray();
      foreach(string sub in subs) {
       token.ThrowIfCancellationRequested();
       try {if((new DirectoryInfo(sub).Attributes&FileAttributes.ReparsePoint)!=0)continue;} catch {continue;}
       dirs.Push(sub);
      }
     } catch(OperationCanceledException) {throw;} catch {}
    }
   }
   return result.ToArray();
  }
  public static string SourcePath(string path) {
   string full=Path.GetFullPath(path);
   return full.Length>Path.GetPathRoot(full).Length?full.TrimEnd(Path.DirectorySeparatorChar):full;
  }
  public static string SourceName(string path) {
   string leaf=Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar));
   return String.IsNullOrEmpty(leaf)||leaf.EndsWith(":")?path:leaf;
  }
  public static OtherEntry[] ListSourceOtherFiles(string[] sources,HashSet<string> catalog,CancellationToken token,
      Action<OtherEntry[]> preview,Action<string> reportError) {
   var comparer=StringComparer.OrdinalIgnoreCase;
   var paths=sources.Distinct(comparer).ToArray();
   var ambiguous=new HashSet<string>(paths.GroupBy(SourceName,comparer).Where(g=>g.Count()>1).Select(g=>g.Key),comparer);
   var archives=new HashSet<string>(comparer);
   foreach(string path in paths) {
    token.ThrowIfCancellationRequested();
    if(!catalog.Contains(path)&&(Supports(path)||TiffBook.IsTiff(path)&&catalog.Any(item=>item.StartsWith(path+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)))&&!Directory.Exists(path))archives.Add(path);
   }
   // A selected container contributes its members; a folder walk must not also emit its shell.
   catalog.UnionWith(archives);
   var visited=new HashSet<string>(comparer);
   var seen=new HashSet<string>(PicturePath.Comparer);
   var result=new List<OtherEntry>();
   foreach(string path in paths) {
    token.ThrowIfCancellationRequested();
    string label=paths.Length==1?null:(ambiguous.Contains(SourceName(path))?path:SourceName(path));
    OtherEntry[] rows;
    try {
     if(archives.Contains(path)) {
      if(PdfSource.Supports(path)||TiffBook.IsTiff(path))continue;
      rows=ListOtherArchiveFiles(path,catalog,token);
     } else if(catalog.Contains(path))continue;
     else if(Directory.Exists(path)) {
      Action<OtherEntry[]> first=null;
      if(result.Count==0&&preview!=null)first=batch=>{
       foreach(var row in batch)row.SourceLabel=label;
       preview(batch);
      };
      rows=ListOtherFolderFiles(path,catalog,token,firstBatch:first,visited:visited);
     } else {
      var f=new FileInfo(path);
      if(!f.Exists)continue;
      rows=new[]{ClassifyOther(f.Name,f.Length,path)};
     }
    } catch(OperationCanceledException){throw;}
    catch(Exception ex) {
     if(!(ex is IOException||ex is UnauthorizedAccessException||ex is NotSupportedException))throw;
     reportError(SourceName(path)+" · "+ex.Message);continue;
    }
    foreach(var row in rows) {
     token.ThrowIfCancellationRequested();
     if(!seen.Add(row.FullPath))continue;
     row.SourceLabel=label;result.Add(row);
    }
   }
   return result.ToArray();
  }
  static void ExtractRawEntry(string archivePath,string entryName,Stream output,string password,CancellationToken token) {
   bool encrypted=false;
   string primary=NormalizeArchivePath(archivePath);
   try {
    var vols=ResolveVolumes(primary);
    using(var session=OpenSession(primary,password,vols)) {
     if(session.IsSequential) {
      var reader=session.Reader;
      try {
       while(reader.MoveToNextEntry()) {
        token.ThrowIfCancellationRequested();
        var e=reader.Entry;
        if(!e.IsDirectory&&String.Equals(SafeName(e.Key),entryName,StringComparison.Ordinal)) {
         encrypted=e.IsEncrypted;
         using(var input=reader.OpenEntryStream())
          CopyStream(input,output,token);
         return;
        }
       }
      } finally {reader.Cancel();}
     } else {
      var a=session.Archive;
      var e=a.Entries.FirstOrDefault(x=>!x.IsDirectory&&String.Equals(SafeName(x.Key),entryName,StringComparison.Ordinal));
      if(e==null)throw new FileNotFoundException("壓縮檔內找不到指定檔案。");
      encrypted=e.IsEncrypted||a.IsEncrypted;
      if(encrypted&&password==null)throw new ArchivePasswordException();
      if(a.IsSolid) {
       using(var reader=a.ExtractAllEntries()) {
        try {
         while(reader.MoveToNextEntry()) {
          token.ThrowIfCancellationRequested();
          if(!reader.Entry.IsDirectory&&String.Equals(SafeName(reader.Entry.Key),entryName,StringComparison.Ordinal)) {
           using(var input=reader.OpenEntryStream())
            CopyStream(input,output,token);
           return;
          }
         }
        } finally {reader.Cancel();}
       }
      } else {
       using(var input=e.OpenEntryStream())
        CopyStream(input,output,token);
       return;
      }
     }
    }
    throw new FileNotFoundException("壓縮檔內找不到指定檔案。");
   } catch(Exception ex) {
    CheckEntryError(ex,encrypted);
    if(ex is OperationCanceledException||ex is IOException)throw;
    throw new IOException("解壓失敗："+ex.Message);
   }
  }
  static void CopyStream(Stream input,Stream output,CancellationToken token) {
   var buf=new byte[65536];long total=0;int n;
   while((n=input.Read(buf,0,buf.Length))>0) {
    token.ThrowIfCancellationRequested();
    total+=n;if(total>MaxTemporaryBytes)throw new IOException("單檔解壓超過 2 GiB 安全上限。");
    output.Write(buf,0,n);
   }
  }
  public static string ExtractOtherToTemp(string archivePath,string entryName,CancellationToken token) {
   string leaf=SanitizeDiskFileName(Path.GetFileName(entryName.Replace('/','\\'))??"");
   string ext=Path.GetExtension(leaf.Length>0?leaf:entryName)??"";
   if(blockedExecTypes.Contains(ext))throw new IOException("基於安全考量，禁止直接從壓縮檔執行程式或腳本檔（"+ext+"）；請改用「另存出來…」自行檢查。");
   string primary=NormalizeArchivePath(archivePath);
   string subDir;
   lock(gate){EnsureRoot();subDir=Path.Combine(root,"ext-"+Guid.NewGuid().ToString("N"));}
   Directory.CreateDirectory(subDir);
   if(String.IsNullOrWhiteSpace(leaf))leaf="file"+ext;
   string dest=Path.Combine(subDir,leaf);
   try {
    using(var scope=new ArchiveScope(true,token))
     ExtractOther(primary,entryName,dest,null,token);
    return dest;
   } catch {
    try {Directory.Delete(subDir,true);} catch {}
    throw;
   }
  }
  public static void ExtractOtherToFile(string archivePath,string entryName,string destPath,FileStamp confirmed,CancellationToken token) {
   string primary=NormalizeArchivePath(archivePath);
   using(var scope=new ArchiveScope(true,token))
    ExtractOther(primary,entryName,destPath,confirmed,token);
  }
  static void ExtractOther(string primary,string entryName,string destination,FileStamp replace,CancellationToken token) {
   var volumes=ResolveVolumes(primary);
   ArchivePasswords.Run(primary,"#other:"+entryName,pw=>{
    AtomicOutput.Write(volumes.Files,destination,replace,output=>ExtractRawEntry(primary,entryName,output,pw,token),token);
    return true;
   });
  }
  public static void Cleanup(bool shutdown=false) {PdfSource.Cleanup(shutdown);lock(gate){closed=true;foreach(var c in cache.Values)try{File.Delete(c.File);}catch{}cache.Clear();catalogs.Clear();if(rootLock!=null){rootLock.Dispose();rootLock=null;}if(root!=null)try{Directory.Delete(root,true);}catch{}root=null;}}
 }
}
