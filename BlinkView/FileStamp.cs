using System;using System.IO;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
namespace BlinkView {
 // Callers synchronize access with the same lock that protects cache invalidation.
 sealed class MetadataCache<T> {
  readonly Dictionary<string,LinkedListNode<KeyValuePair<string,T>>> entries;
  readonly LinkedList<KeyValuePair<string,T>> order=new LinkedList<KeyValuePair<string,T>>();
  readonly int capacity;
  public MetadataCache(int capacity,StringComparer comparer) {
   this.capacity=capacity;
   entries=new Dictionary<string,LinkedListNode<KeyValuePair<string,T>>>(comparer);
  }
  public bool TryGetValue(string key,out T value) {
   LinkedListNode<KeyValuePair<string,T>> node;
   if(!entries.TryGetValue(key,out node)) {value=default(T);return false;}
   order.Remove(node);order.AddLast(node);value=node.Value.Value;return true;
  }
  public T this[string key] {set {
   Remove(key);
   if(entries.Count>=capacity)Remove(order.First.Value.Key);
   entries.Add(key,order.AddLast(new KeyValuePair<string,T>(key,value)));
  }}
  public void Remove(string key) {
   LinkedListNode<KeyValuePair<string,T>> node;
   if(entries.TryGetValue(key,out node)) {entries.Remove(key);order.Remove(node);}
  }
  public void Clear() {entries.Clear();order.Clear();}
 }
 sealed class FileStamp {
  public long Length,Ticks;
  uint volume;
  ulong id;
  long change;
  internal string SessionIdentity() {
   return String.Format(System.Globalization.CultureInfo.InvariantCulture,
    "{0:X8}-{1:X16}-{2:X16}-{3:X16}-{4:X16}",volume,id,Length,Ticks,change);
  }
  [StructLayout(LayoutKind.Sequential)]
  struct HandleInfo {
   public uint Attributes;
   public System.Runtime.InteropServices.ComTypes.FILETIME Created,Accessed,Written;
   public uint Volume,SizeHigh,SizeLow,Links,IndexHigh,IndexLow;
  }
  [StructLayout(LayoutKind.Sequential)]
  struct BasicInfo {
   public long Creation,Access,Write,Change;
   public uint Attributes;
  }
  [DllImport("kernel32.dll")]
  static extern bool GetFileInformationByHandle(SafeFileHandle handle,out HandleInfo info);
  [DllImport("kernel32.dll")]
  static extern bool GetFileInformationByHandleEx(SafeFileHandle handle,int kind,out BasicInfo info,int size);
  // File identity is cheap enough to capture before/after decoding. No image bytes are read.
  public static FileStamp FromHandle(SafeFileHandle handle) {
   HandleInfo info;
   if(!GetFileInformationByHandle(handle,out info))return null;
   BasicInfo basic;
   var stamp=new FileStamp {
    Length=((long)info.SizeHigh<<32)|info.SizeLow,
    Ticks=DateTime.FromFileTimeUtc(((long)info.Written.dwHighDateTime<<32)|(uint)info.Written.dwLowDateTime).Ticks,
    volume=info.Volume,id=((ulong)info.IndexHigh<<32)|info.IndexLow
   };
   if(GetFileInformationByHandleEx(handle,0,out basic,Marshal.SizeOf(typeof(BasicInfo))))stamp.change=basic.Change;
   return stamp;
  }
  public static FileStamp ReadPhysical(string path) {
   try {
    using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,1))
     return FromHandle(stream.SafeFileHandle);
   }catch(IOException){return null;}catch(UnauthorizedAccessException){return null;}
  }
  internal FileStamp[] OtherVolumes {get; private set;}
  public static FileStamp ForPicture(string path) {
   // A page in a split archive is only as stable as its last part.
   var parts=ArchiveSource.PictureVolumes(path);
   if(parts==null)return ReadPhysical(ArchiveSource.Container(path));
   var first=ReadPhysical(parts[0]);
   if(first==null)return null;
   first.OtherVolumes=new FileStamp[parts.Length-1];
   for(int i=1;i<parts.Length;i++) {
    var stamp=ReadPhysical(parts[i]);
    if(stamp==null)return null;
    first.OtherVolumes[i-1]=stamp;
   }
   return first;
  }
  internal bool SameVolume(FileStamp other) {return other!=null&&volume==other.volume;}
  internal bool SameObject(FileStamp other) {return SameVolume(other)&&id!=0&&id==other.id;}
  public bool SameFile(FileStamp other) {
   return other!=null&&id==other.id&&volume==other.volume&&Length==other.Length&&Ticks==other.Ticks;
  }
  public static FileStamp Read(string path) {try {var f=new FileInfo(ArchiveSource.Container(path));return f.Exists?new FileStamp {Length=f.Length,Ticks=f.LastWriteTimeUtc.Ticks}:null;}catch {return null;}}
  // Both writers hold the destination open with delete sharing. Only the backup
  // tells us which file ReplaceFile actually removed. Never retry after publication.
  internal static FileStamp ReplaceVerified(string stage,string path,FileStamp original,FileStamp draft) {
      string backup=stage+".previous";
      try { File.Replace(stage,path,backup); }
      catch {
          if(!File.Exists(path)&&original.SameFile(ReadPhysical(backup)))File.Move(backup,path);
          throw;
      }
      return VerifyReplacement(path,backup,original,draft);
  }
  // ReplaceFile may have backed up a competing rename. Keep all unverified copies.
  internal static FileStamp VerifyReplacement(string path,string backup,FileStamp original,FileStamp draft) {
      if(original.SameFile(FileStamp.ReadPhysical(backup))) {
          var published=ReadPhysical(path);
          if(!draft.SameFile(published))throw new IOException();
          File.Delete(backup);
          return published;
      }
      // An external editor won the rename between our check and the
      // replace. Restore its version only if our draft is still current.
      // Keep any further competing version for manual recovery.
      if(draft.SameFile(FileStamp.ReadPhysical(path))) {
          string undo=backup+".undo";
          File.Replace(backup,path,undo);
          if(draft.SameFile(FileStamp.ReadPhysical(undo)))File.Delete(undo);
      }
      throw new IOException();
  }
  internal static bool SamePhysical(FileStamp a,FileStamp b) {return a!=null&&a.SameFile(b)&&a.change==b.change;}
  public static bool Same(FileStamp a,FileStamp b) {
   if(!SamePhysical(a,b))return false;
   if(a.OtherVolumes==b.OtherVolumes)return true;
   if(a.OtherVolumes==null||b.OtherVolumes==null||a.OtherVolumes.Length!=b.OtherVolumes.Length)return false;
   for(int i=0;i<a.OtherVolumes.Length;i++)if(!SamePhysical(a.OtherVolumes[i],b.OtherVolumes[i]))return false;
   return true;
  }
 }
}
