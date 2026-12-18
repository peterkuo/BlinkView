using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Diagnostics;
namespace BlinkView {
 sealed class ListReadOptions {public int CodePage=65001,PathColumn=-1,NameColumn=-1;public bool SkipHeader,IncludeSubfolders=true;public ISet<string> FolderExtensions=PhotoCatalog.Extensions;
  public ListReadOptions Snapshot() {
   var copy=(ListReadOptions)MemberwiseClone();
   copy.FolderExtensions=new HashSet<string>(FolderExtensions,StringComparer.OrdinalIgnoreCase);
   return copy;
  }
  public bool SameScope(ListReadOptions other) {
   return IncludeSubfolders==other.IncludeSubfolders&&FolderExtensions.SetEquals(other.FolderExtensions)&&
    CodePage==other.CodePage&&PathColumn==other.PathColumn&&NameColumn==other.NameColumn&&SkipHeader==other.SkipHeader;
  }
 }
 sealed class ListReadResult {public ArchiveSource.ComicWindow Comics;public bool? OpeningImageBook;public bool IncompleteBook;public string[] Sources,Files,Errors;public int Skipped,Examined,Failures;}
 sealed class ListMappingException : Exception {public ListMappingException(string text):base(text) {}}
 static class ListReader {
  public static bool Supports(string path) {return new[]{".txt",".lst",".csv",".efu",".tsv"}.Contains(Path.GetExtension(path).ToLowerInvariant());}
  static StreamReader Reader(string path,int codePage) {return new StreamReader(path,Encoding.GetEncoding(codePage,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback),true,65536);}
  public static char Delimiter(string path,string first) {
   if(Path.GetExtension(path).Equals(".tsv",StringComparison.OrdinalIgnoreCase) || first.IndexOf('\t')>=0) return '\t';
   if(new[]{".csv",".efu"}.Contains(Path.GetExtension(path).ToLowerInvariant())) return ',';
   return '\0';
  }
  public static IEnumerable<string[]> Rows(TextReader reader,char delimiter) {
   if(delimiter=='\0') {string line;while((line=reader.ReadLine())!=null) yield return new[]{line};yield break;}
   var row=new List<string>();var field=new StringBuilder();bool quoted=false,closed=false,any=false;int total=0;
   while(true) {
    int value=reader.Read();if(value<0) {if(quoted) throw new ListMappingException("清單引號未結束。");if(any || field.Length>0 || row.Count>0) {row.Add(field.ToString());yield return row.ToArray();}yield break;}
    char c=(char)value;any=true;if(++total>1048576) throw new ListMappingException("單筆清單內容超過 1 MiB，請確認格式。");
    if(quoted) {if(c=='"') {if(reader.Peek()=='"') {reader.Read();field.Append('"');}else {quoted=false;closed=true;}}else field.Append(c);continue;}
    if(c=='"' && field.ToString().Trim().Length==0 && !closed) {field.Clear();quoted=true;continue;}
    if(c==delimiter) {row.Add(field.ToString());field.Clear();closed=false;continue;}
    if(c=='\r'||c=='\n') {if(c=='\r' && reader.Peek()=='\n') reader.Read();row.Add(field.ToString());yield return row.ToArray();row.Clear();field.Clear();closed=false;any=false;total=0;continue;}
    if(closed && !Char.IsWhiteSpace(c)) throw new ListMappingException("引號後出現非分隔內容，請確認 CSV／TSV 格式。");
    if(!closed) field.Append(c);
   }
  }
  static string Normalize(string value) {return new string(value.Trim().ToLowerInvariant().Where(c=>!Char.IsWhiteSpace(c)&&c!='_'&&c!='-').ToArray());}
  static bool In(string value,params string[] names) {return names.Contains(Normalize(value));}
  static bool Header(string[] row,out int full,out int name,out int directory) {
   full=name=directory=-1;
   for(int i=0;i<row.Length;i++) {
    if(In(row[i],"fullpath","fullname","fullfilename","完整路徑","完整檔名","完整文件名")) full=i;
    else if(In(row[i],"filename","name","檔名","文件名","名稱","名称")) name=i;
    else if(In(row[i],"path","folder","directory","路徑","路径","目錄","目录","資料夾")) directory=i;
   }
   return full>=0 || name>=0 || directory>=0;
  }
  public static string[] Preview(string path,ListReadOptions options) {
   using(var r=Reader(path,options.CodePage)) {string first;do {first=r.ReadLine();}while(first!=null && String.IsNullOrWhiteSpace(first));first=first??"";using(var text=new StringReader(first)) return Rows(text,Delimiter(path,first)).FirstOrDefault()??new string[0];}
  }
  public static ListReadResult Read(string path,ListReadOptions options,CancellationToken token,Action<ScanUpdate> report=null) {
   var files=new List<string>();var errors=new List<string>();var seen=new HashSet<string>(PicturePath.Comparer);var batch=new List<string>();var visited=new HashSet<string>(StringComparer.OrdinalIgnoreCase);int skipped=0,examined=0,failures=0;var clock=Stopwatch.StartNew();
   Action<string> skip=reason=>{skipped++;if(errors.Count<200) errors.Add("第 "+examined+" 筆："+reason);};
   Action<bool> publish=force=>{if(report==null || (!force && batch.Count<128 && clock.ElapsedMilliseconds<150)) return;report(new ScanUpdate {Added=batch.ToArray(),Examined=examined,Found=files.Count,Skipped=skipped,Folder=Path.GetFileName(path),Phase="匯入清單"});batch.Clear();clock.Restart();};
   char delimiter;using(var head=Reader(path,options.CodePage)) {string first;do {first=head.ReadLine();}while(first!=null && String.IsNullOrWhiteSpace(first));delimiter=Delimiter(path,first??"");}
   using(var reader=Reader(path,options.CodePage)) {
    int full=options.PathColumn,name=options.NameColumn,dir=-1;bool mapped=full>=0;bool first=true;
    foreach(var row in Rows(reader,delimiter)) {
     token.ThrowIfCancellationRequested();examined++;if(row.All(String.IsNullOrWhiteSpace)) {skip("空白列");publish(false);continue;}
     if(delimiter=='\0' && row[0].TrimStart().StartsWith("#")) {skip("註解");continue;}
     if(first) {
      first=false;if(mapped) {if(options.SkipHeader) continue;}
      else if(Header(row,out full,out name,out dir)) {if(full<0) {if(dir>=0 && name>=0) full=dir;else {full=Math.Max(dir,name);name=-1;}}else name=-1;mapped=true;continue;}
      else if(delimiter=='\0') {full=0;name=-1;mapped=true;}
      else {
       var candidates=Enumerable.Range(0,row.Length).Where(i=> {try {string candidate=row[i].Trim().Trim('"');return ArchiveSource.Supports(candidate) || PhotoCatalog.Extensions.Contains(Path.GetExtension(candidate)) || Directory.Exists(Path.IsPathRooted(candidate)?candidate:Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path)),candidate));}catch {return false;}}).ToArray();
       if(candidates.Length!=1) throw new ListMappingException("無法唯一辨識路徑欄，請指定欄位。");full=candidates[0];name=-1;mapped=true;
      }
     }
     if(full<0 || full>=row.Length || name>=row.Length) {skip("缺少路徑欄");publish(false);continue;}
     try {
      string item=row[full].Trim();if(delimiter=='\0' && item.Length>=2 && item[0]=='"' && item[item.Length-1]=='"') item=item.Substring(1,item.Length-2);
      if(name>=0) item=Path.Combine(item,row[name].Trim());if(item.Length==0) {skip("空路徑");continue;}
      string resolved=Path.GetFullPath(Path.IsPathRooted(item)?item:Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path)),item));
      if(Directory.Exists(resolved)) {
       foreach(string image in ListFolders.Expand(resolved,options.IncludeSubfolders,options.FolderExtensions,visited,token,skip,zip=>ArchiveSource.ReadFolderZip(zip,options.IncludeSubfolders,options.FolderExtensions,token,true,message=>{failures++;skip(message);}))) {if(seen.Add(image)) {files.Add(image);batch.Add(image);publish(files.Count==1);publish(false);}else skip("重複："+image);}
       publish(false);continue;
      }
      if((ArchiveSource.Supports(resolved)||ArchiveSource.IsTiffBook(resolved,token)) && File.Exists(resolved)) {bool imageBook;foreach(var image in BookSources.For(resolved).Read(resolved,options.IncludeSubfolders,options.FolderExtensions,token,true,false,out imageBook)) if(seen.Add(image)) {files.Add(image);batch.Add(image);publish(files.Count==1);publish(false);}continue;}
      if(!PhotoCatalog.Extensions.Contains(Path.GetExtension(resolved))) {skip("非圖片或資料夾："+item);publish(false);continue;}
      if(!ArchiveSource.Exists(resolved)) {skip("不存在或無法存取："+item);publish(false);continue;}
      if(!seen.Add(resolved)) {skip("重複："+item);publish(false);continue;}files.Add(resolved);batch.Add(resolved);publish(files.Count==1);publish(false);
     } catch(Exception ex) {if(!(ex is ArgumentException || ex is NotSupportedException || ex is InvalidDataException || ex is IOException || ex is UnauthorizedAccessException)) throw;failures++;skip(ex.Message);}
     publish(false);
    }
   }
   publish(true);return new ListReadResult {Files=files.ToArray(),Errors=errors.ToArray(),Skipped=skipped,Examined=examined,Failures=failures};
  }
 }
}
