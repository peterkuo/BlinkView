using System;using System.IO;using System.Linq;using System.Collections.Generic;using System.Threading;
namespace BlinkView {
 sealed class ExportResult {public readonly List<FileRecord> Completed=new List<FileRecord>();public readonly List<string> Errors=new List<string>();public int Total,Failed;public bool Cancelled;}
 static class ExportBatch {
  public static string Describe(Exception ex){if(ex is ArchivePasswordException)return "密碼未取得或資料損壞。";if(ex is UnauthorizedAccessException)return "沒有讀寫權限。";if(ex is FileNotFoundException)return "來源檔案已遺失。";if(ex is DirectoryNotFoundException)return "來源或目的資料夾不存在。";int code=ex.HResult&65535;if(code==112||code==39||code==28)return "磁碟空間不足。";return ex.Message;}

  public static ExportResult Run(string[] sources,string folder,CancellationToken token,Action<int,int,string> progress,Func<string,Stream> createOutput=null) {
   var result=new ExportResult();var paths=sources.Distinct(PicturePath.Comparer).ToArray();result.Total=paths.Length;
   using(var scope=new ArchiveScope(true,token))for(int i=0;i<paths.Length;i++) {
    if(token.IsCancellationRequested){result.Cancelled=true;break;}string source=paths[i];if(progress!=null)progress(i,paths.Length,ArchiveSource.Label(source));
    try {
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
