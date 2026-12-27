using System;using System.IO;using System.Linq;using System.Text;using System.Collections.Generic;using System.Threading;using System.Diagnostics;
namespace BlinkView {
 sealed class LaunchRequest {
  public LaunchRequest() {}
  public bool FromExplorer;
  internal static LaunchRequest ReadExplorerSelection(Stream stream,string directory) {
   using(var reader=new BinaryReader(stream,Encoding.UTF8)) {
    int count=reader.ReadInt32();
    if(count<1)throw new InvalidDataException(I18n.T("請選取檔案系統中的檔案或資料夾。"));
    var paths=new List<string>();
    for(int i=0;i<count;i++) {
     string path=reader.ReadString();
     if(!Path.IsPathRooted(path))throw new InvalidDataException(I18n.T("請選取檔案系統中的檔案或資料夾。"));
     paths.Add(Path.GetFullPath(path));
    }
    return new LaunchRequest {BaseDirectory=directory,FromExplorer=true,Paths=paths.ToArray()};
   }
  }
  public string[] Paths=new string[0];public bool Append,NewWindow,ListMode,Recursive;public string BaseDirectory;
  internal bool CanAppendToPeer {get{return Append&&!NewWindow&&Paths!=null&&Paths.Length>0;}}
  public static LaunchRequest Parse(string[] args,string directory) {
   var result=new LaunchRequest {BaseDirectory=directory};var paths=new List<string>();bool literal=false;
   if(args.Length==1&&args[0]=="--explorer-stdin")return ReadExplorerSelection(Console.OpenStandardInput(),directory);
   if(args.Length>1&&args[0]=="--explorer"&&args[1]=="--"){result.FromExplorer=true;args=args.Skip(1).ToArray();}
   foreach(string a in args) {if(!literal && a=="--") {literal=true;continue;}if(!literal && a.StartsWith("--")) {switch(a) {case "--append":result.Append=true;break;case "--new-window":result.NewWindow=true;break;case "--list":result.ListMode=true;break;case "--folder":break;case "--recursive-images":case "--recursive-jpg":result.Recursive=true;break;default:throw new ArgumentException("未知參數："+a);}continue;}paths.Add(Path.GetFullPath(Path.IsPathRooted(a)?a:Path.Combine(directory,a)));}
   result.Paths=paths.ToArray();if(result.ListMode && result.Paths.Length!=1) throw new ArgumentException("--list 需要一個清單檔路徑。");return result;
  }
 }
 sealed class SourceScan {
  public readonly string[] Paths;
  public readonly ListReadOptions Options;
  public SourceScan(string[] paths,ListReadOptions options) {Paths=paths;Options=options;}
 }
 static class Incoming {
  public static ListReadResult Rescan(SourceScan[] scans,CancellationToken token) {
   var seen=new HashSet<string>(PicturePath.Comparer);
   var files=new List<string>();var errors=new List<string>();int skipped=0,available=0;bool incomplete=false;
   using(var scope=new ArchiveScope(true,token)) {
    foreach(var scan in scans) {
     var part=Read(scan.Paths,scan.Options,token,null);
     if(part.Failures>0&&part.Sources.Length==0)throw new IOException(part.Errors.FirstOrDefault());
     incomplete|=part.IncompleteBook;available+=part.Sources.Length;skipped+=part.Skipped;
     errors.AddRange(part.Errors.Take(200-errors.Count));
     foreach(string file in part.Files) {
      token.ThrowIfCancellationRequested();
      if(seen.Add(file))files.Add(file);else skipped++;
     }
    }
   }
   if(available==0)throw new IOException(errors.FirstOrDefault()??"沒有可用圖片；保留原工作。");
   return new ListReadResult{IncompleteBook=incomplete,Files=files.ToArray(),Errors=errors.ToArray(),Skipped=skipped};
  }
  public static ListReadResult Stage(string[] paths,ListReadOptions options,CancellationToken token,bool allowEmptySources=false) {
   using(var scope=new ArchiveScope(true,token)) {
    var result=Read(paths,options,token,null);token.ThrowIfCancellationRequested();
    if(result.Files.Length==0&&!(allowEmptySources&&result.Sources.Length>0)) {
     if(result.Errors.Length>0) AppLog.Write("Incoming","No usable images staged: "+result.Errors[0]);
     throw new IOException("沒有可用圖片；保留原工作。"+(result.Errors.Length>0?" "+result.Errors[0]:""));
    }
    if(result.Failures>0) AppLog.Write("Incoming","Staged "+result.Files.Length+" images with "+result.Failures+" skipped failure(s). First: "+(result.Errors.Length>0?result.Errors[0]:""));
    return result;
   }
  }
  public static string ResolveShortcut(string path) {
   if(String.IsNullOrWhiteSpace(path)||!path.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase))return path;
   try {
    string full=Path.GetFullPath(path);
    if(!File.Exists(full))return path;
    Type shellType=Type.GetTypeFromProgID("WScript.Shell");
    if(shellType==null)return path;
    object shell=Activator.CreateInstance(shellType);
    try {
     object shortcut=shellType.InvokeMember("CreateShortcut",System.Reflection.BindingFlags.InvokeMethod,null,shell,new object[]{full});
     if(shortcut!=null) {
      try {
       string target=shortcut.GetType().InvokeMember("TargetPath",System.Reflection.BindingFlags.GetProperty,null,shortcut,null) as string;
       if(!String.IsNullOrWhiteSpace(target)&&(File.Exists(target)||Directory.Exists(target)))return target;
      } finally { try { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shortcut); } catch {} }
     }
    } finally { try { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell); } catch {} }
   } catch {}
   return path;
  }
  public static string[] TextPaths(string text,string directory) {
   var paths=new List<string>();foreach(string line in text.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries)) {string path=line.Trim().Trim('"');if(path.Length==0||path.StartsWith("#")) continue;try {paths.Add(Path.GetFullPath(Path.IsPathRooted(path)?path:Path.Combine(directory,path)));}catch {paths.Add(path);}}return paths.ToArray();
  }
  public static ListReadResult Read(string[] paths,ListReadOptions options,CancellationToken token,Action<ScanUpdate> report,bool? classifyOpeningBook=null) {
   return ReadCore(paths,options,token,report,classifyOpeningBook,false,null);
  }
  internal static ListReadResult ReadForViewer(string[] paths,ListReadOptions options,CancellationToken token,Action<ScanUpdate> report,bool classifyOpeningBook,string savedPage) {
   return ReadCore(paths,options,token,report,classifyOpeningBook,true,savedPage);
  }
  static ListReadResult ReadCore(string[] paths,ListReadOptions options,CancellationToken token,Action<ScanUpdate> report,bool? classifyOpeningBook,bool lazyVolumes,string savedPage) {
   bool incomplete=false;var sources=new List<string>();
   var all=new List<string>();var seen=new HashSet<string>(PicturePath.Comparer);var seenArchives=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var dirs=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var errors=new List<string>();var batch=new List<string>();int skipped=0,examined=0,failures=0;var clock=Stopwatch.StartNew();
   Action<string> skip=s=>{skipped++;if(errors.Count<200) errors.Add(s);};
   Action<bool> publish=force=>{if(report==null || (!force && batch.Count<128 && clock.ElapsedMilliseconds<100)) return;report(new ScanUpdate {Added=batch.ToArray(),Found=all.Count,Examined=examined,Skipped=skipped,Folder="接收圖片",Phase="接收／掃描"});batch.Clear();clock.Restart();};
   Action<string> add=p=>{token.ThrowIfCancellationRequested();if(seen.Add(p)) {all.Add(p);batch.Add(p);publish(all.Count==1);}else skip("重複："+p);publish(false);};
   // A folder may overlap a separately selected TIFF. Keep the read-only pages
   // and avoid adding the writable container to the same pick list.
   var explicitBooks=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   if(paths.Length>1)foreach(string input in paths) {
    token.ThrowIfCancellationRequested();
    if(TiffBook.IsTiff(input)) {
     try {
      string source=Path.GetFullPath(input);
      if(ArchiveSource.IsTiffBook(source,token))explicitBooks.Add(source);
     } catch(IOException) {} catch(UnauthorizedAccessException) {} catch(ArgumentException) {} catch(NotSupportedException) {}
    }
   }
   foreach(string input in paths) {
    token.ThrowIfCancellationRequested();examined++;try {
     string path=Path.GetFullPath(ResolveShortcut(input));
     if(ArchiveSource.IsEntry(path)) {if(ArchiveSource.Exists(path) && PhotoCatalog.Extensions.Contains(Path.GetExtension(path))) {add(path);sources.Add(path);}else skip("封存檔圖片不存在："+path);}
     else if((ArchiveSource.Supports(path)||ArchiveSource.IsTiffBook(path,token)) && File.Exists(path)) {
      string primary=ArchiveSource.NormalizeArchivePath(path);
      if(seenArchives.Add(primary)) {
       string ext=Path.GetExtension(path).ToLowerInvariant();
       bool book=classifyOpeningBook.HasValue&&paths.Length==1&&(ext==".pdf"||BookFormats.IsImageBook(path)||TiffBook.IsTiff(path));
       if(lazyVolumes&&paths.Length==1) {
        var comics=ArchiveSource.OpenComicWindow(primary,options.IncludeSubfolders,options.FolderExtensions,savedPage,token);
        if(comics!=null)return new ListReadResult {Comics=comics,IncompleteBook=comics.Partial,OpeningImageBook=true,Sources=new[]{primary},Files=comics.Files,Errors=new string[0],Examined=examined};
       }
       bool imageBook;
       var entries=BookSources.For(primary).Read(primary,options.IncludeSubfolders,options.FolderExtensions,token,true,book&&classifyOpeningBook.Value,out imageBook);
       sources.Add(primary);
       if(entries.Length!=0)incomplete|=ArchiveSource.IncompleteBook(primary);
       if(entries.Length==0&&ArchiveSource.IsEpub(path)) skip(I18n.T("此 EPUB 沒有可瀏覽的純圖片頁面。"));
       if(entries.Length==0&&BookFormats.IsMobi(path))
        skip(BookFormats.IsAzw3(path)?I18n.T("此 AZW3 沒有可瀏覽的純圖片頁面。"):I18n.T("此 MOBI 沒有可瀏覽的純圖片頁面。"));
       // PDF page names and archive/EPUB catalog entries are already unique and in reading order.
       if(book||(classifyOpeningBook.HasValue&&paths.Length==1&&imageBook)) {
        token.ThrowIfCancellationRequested();
        return new ListReadResult {IncompleteBook=incomplete,OpeningImageBook=imageBook,Sources=sources.ToArray(),Files=entries,Errors=errors.ToArray(),Skipped=skipped,Examined=examined};
       }
       foreach(var p in entries) add(p);
      }
     }
     else if(Directory.Exists(path)) {sources.Add(ArchiveSource.SourcePath(path));foreach(var p in ListFolders.Expand(path,options.IncludeSubfolders,options.FolderExtensions,dirs,token,skip,zip=>ArchiveSource.ReadFolderZip(zip,options.IncludeSubfolders,options.FolderExtensions,token,true,message=>{failures++;skip(message);}))) if(!explicitBooks.Contains(p))add(p);}
     else if(File.Exists(path) && ListReader.Supports(path)) {var r=ListReader.Read(path,options,token,u=> {foreach(var p in u.Added) add(p);publish(false);});foreach(var error in r.Errors) if(errors.Count<200) errors.Add(error);skipped+=r.Skipped;failures+=r.Failures;sources.Add(path);}
     else if(File.Exists(path) && PhotoCatalog.Extensions.Contains(Path.GetExtension(path))) {add(path);sources.Add(path);}
     else skip("不存在、無法存取或不支援："+path);
    }catch(OperationCanceledException) {throw;}catch(ListMappingException) {throw;}catch(DecoderFallbackException) {throw;}
    catch(Exception ex) {if(!(ex is InvalidDataException || ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)) throw;failures++;skip(ex.Message);}
    publish(false);
   }publish(true);return new ListReadResult {IncompleteBook=incomplete,Sources=sources.ToArray(),Files=all.ToArray(),Errors=errors.ToArray(),Skipped=skipped,Examined=examined,Failures=failures};
  }
 }
}
