using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Threading;
namespace BlinkView {
 static class MarkedList {
  static readonly UTF8Encoding Utf8=new UTF8Encoding(false,true);
  public static string[] Read(string path) {if(String.IsNullOrWhiteSpace(path)||!File.Exists(path)) return new string[0];return Parse(File.ReadAllBytes(path));}
  static string[] Parse(byte[] bytes) {
   string text=Utf8.GetString(bytes).TrimStart('\ufeff');var result=new List<string>();var seen=new HashSet<string>(PicturePath.Comparer);
   foreach(string line in text.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries)) {string value=line.Trim().Trim('"');if(value.Length==0) continue;if(!Path.IsPathRooted(value)) throw new InvalidDataException("標記清單須每行一個完整檔案路徑："+value);value=Path.GetFullPath(value);if(seen.Add(value)) result.Add(value);}return result.ToArray();
  }
  // Always re-read on each mutation. Conflicting revisions are retried from their latest contents.
  public static string[] Update(string path,Func<List<string>,bool> change,Action beforeCommit=null) {
   path=Path.GetFullPath(path);if(!Directory.Exists(Path.GetDirectoryName(path))) throw new DirectoryNotFoundException("標記清單的目錄不存在。");
   string key;using(var hash=SHA256.Create()) key=BitConverter.ToString(hash.ComputeHash(Utf8.GetBytes(path.ToUpperInvariant()))).Replace("-","");
   using(var mutex=new Mutex(false,"BlinkViewMarks_"+key)) {
    bool acquired=false;try {try {acquired=mutex.WaitOne(5000);}catch(AbandonedMutexException) {acquired=true;}if(!acquired) throw new IOException("其他 BlinkView 正在保存此清單，請稍後重試。");
     for(int attempt=0;attempt<4;attempt++) {
      bool exists=File.Exists(path);byte[] original=exists?File.ReadAllBytes(path):new byte[0];var rows=Parse(original).ToList();if(!change(rows)) return rows.ToArray();
      var result=rows.Distinct(PicturePath.Comparer).ToArray();string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
      try {
       using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {byte[] bytes=Utf8.GetBytes(String.Join("\r\n",result)+(result.Length>0?"\r\n":""));stream.Write(bytes,0,bytes.Length);stream.Flush(true);}
       if(beforeCommit!=null) beforeCommit();
       if(File.Exists(path)!=exists || (exists && !File.ReadAllBytes(path).SequenceEqual(original))) continue;
       if(exists) File.Replace(temp,path,null);else File.Move(temp,path);return result;
      }finally {if(File.Exists(temp)) File.Delete(temp);}
     }throw new IOException("標記清單持續被其他程式修改，未保存，請稍後重試。");
    }finally {if(acquired) mutex.ReleaseMutex();}
   }
  }
  public static string[] Toggle(string path,string image,out bool added) {
   bool? desired=null;var result=Update(path,rows=> {bool found=rows.Any(p=>PicturePath.Comparer.Equals(p,image));if(!desired.HasValue) desired=!found;if(desired.Value) {if(!found) rows.Add(image);}else rows.RemoveAll(p=>PicturePath.Comparer.Equals(p,image));return true;});added=desired==true;return result;
  }
  public static string[] Rename(string path,string from,string to) {return Update(path,rows=> {bool changed=false;for(int i=0;i<rows.Count;i++) if(PicturePath.Comparer.Equals(rows[i],from)) {rows[i]=to;changed=true;}return changed;});}
 }
}
