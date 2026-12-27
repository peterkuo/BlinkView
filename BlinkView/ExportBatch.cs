using System;using System.IO;using System.Linq;using System.Collections.Generic;using System.Threading;
namespace BlinkView {
 sealed class ExportResult {public readonly List<FileRecord> Completed=new List<FileRecord>();public readonly List<string> Errors=new List<string>();public int Total,Failed;public bool Cancelled;}
 static class ExportBatch {
  // Hold the verified handle through materialization and publication, even for
  // File.Copy and decoders that open a second handle by name.
  sealed class SourceLease : IDisposable {
   internal readonly List<FileStream> Files=new List<FileStream>();
   public void Dispose(){foreach(var file in Files)file.Dispose();}
  }
  internal static IDisposable GuardSource(string path,FileStamp selected) {
   var parts=ArchiveSource.PictureVolumes(path);
   if(selected==null||(parts==null?1:parts.Length)!=1+(selected.OtherVolumes==null?0:selected.OtherVolumes.Length))
    throw new IOException(I18n.T("檔案已變更或無法核對，已略過。"));
   var lease=new SourceLease();
   try {
    foreach(var name in parts??new[]{ArchiveSource.Container(path)}) {
     int i=lease.Files.Count;
     var file=File.OpenRead(name);
     lease.Files.Add(file);
     if(!FileStamp.SamePhysical(i==0?selected:selected.OtherVolumes[i-1],FileStamp.FromHandle(file.SafeFileHandle)))
      throw new IOException(I18n.T("檔案已變更或無法核對，已略過。"));
    }
    return lease;
   } catch {lease.Dispose();throw;}
  }

  internal static FileRecord CopySingle(FileJournal journal,string path,string folder,string[] catalog,int position,FileStamp displayed) {
   using(var guard=GuardSource(path,displayed))
    return journal.Execute(FileAction.Copy,path,folder,catalog,position);
  }

  public static string Describe(Exception ex){if(ex is ArchivePasswordException)return "密碼未取得或資料損壞。";if(ex is UnauthorizedAccessException)return "沒有讀寫權限。";if(ex is FileNotFoundException)return "來源檔案已遺失。";if(ex is DirectoryNotFoundException)return "來源或目的資料夾不存在。";int code=ex.HResult&65535;if(code==112||code==39||code==28)return "磁碟空間不足。";return ex.Message;}

  public static ExportResult Run(string[] sources,string folder,CancellationToken token,Action<int,int,string> progress,Func<string,Stream> createOutput=null) {
   var selected=new Dictionary<string,FileStamp>(PicturePath.Comparer);
   foreach(string path in sources) {
    if(token.IsCancellationRequested)break;
    if(!selected.ContainsKey(path))selected[path]=FileStamp.ForPicture(path);
   }
   return RunChecked(sources,folder,selected,token,progress,createOutput);
  }

  internal static ExportResult RunChecked(string[] sources,string folder,IDictionary<string,FileStamp> selected,
       CancellationToken token,Action<int,int,string> progress,Func<string,Stream> createOutput=null) {
   var result=new ExportResult();var paths=sources.Distinct(PicturePath.Comparer).ToArray();result.Total=paths.Length;
   using(var scope=new ArchiveScope(true,token))for(int i=0;i<paths.Length;i++) {
    if(token.IsCancellationRequested){result.Cancelled=true;break;}string source=paths[i];if(progress!=null)progress(i,paths.Length,ArchiveSource.Label(source));
    try {
     FileStamp expected;
     selected.TryGetValue(source,out expected);
     using(var guard=GuardSource(source,expected))
     using(var lease=ArchiveSource.Materialize(source)) {
      string destination=FileJournal.CopyDestination(source,lease.Path,folder);
      string temp=Path.Combine(folder,".blinkview-export-"+Guid.NewGuid().ToString("N")+".tmp");
      bool created=false;
      try {
       using(var input=new FileStream(lease.Path,FileMode.Open,FileAccess.Read,FileShare.Read))
       using(var output=createOutput==null?new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None):createOutput(temp)) {
        created=true;
        byte[] buffer=new byte[65536];int n;bool first=true;
        var clock=System.Diagnostics.Stopwatch.StartNew();
        while((n=input.Read(buffer,0,buffer.Length))>0) {
         token.ThrowIfCancellationRequested();output.Write(buffer,0,n);
         if(progress!=null&&(first||clock.ElapsedMilliseconds>=100)) {
          first=false;clock.Restart();progress(i,paths.Length,ArchiveSource.Label(source));
         }
        }
       }
       var record=new FileRecord {Action=FileAction.Copy,Source=source,Destination=destination};
       record.Capture(temp);
       token.ThrowIfCancellationRequested();
       FileJournal.Vacant(destination);File.Move(temp,destination);
       created=false;
       result.Completed.Add(record);
      } finally {if(created)File.Delete(temp);}
     }
    }catch(OperationCanceledException){result.Cancelled=true;break;}catch(Exception ex){result.Failed++;if(result.Errors.Count<200)result.Errors.Add(ArchiveSource.Label(source)+"："+Describe(ex));}
   }if(progress!=null)progress(result.Completed.Count+result.Failed,paths.Length,"");return result;
  }
 }
}
