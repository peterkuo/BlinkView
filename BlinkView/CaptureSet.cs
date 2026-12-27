using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace BlinkView {
 sealed partial class Viewer {
  // Explicit handoff only. Never remap picks, deletion or the browsing list.
  sealed class CaptureSet {
   public string Stem,Raw,Jpeg,Sidecar;
   public bool Ambiguous;
   readonly Dictionary<string,FileStamp> stamps=new Dictionary<string,FileStamp>(StringComparer.OrdinalIgnoreCase);
   public bool PrivateRaw {get{return Raw!=null&&!Raw.EndsWith(".dng",StringComparison.OrdinalIgnoreCase);}}
   public FileStamp Stamp(string path) {FileStamp f;return stamps.TryGetValue(path,out f)?f:null;}
   public bool Has(string path) {return !Ambiguous&&Stamp(path)!=null;}
   public bool Same(CaptureSet other) {
    return other!=null&&!Ambiguous&&!other.Ambiguous&&Raw==other.Raw&&Jpeg==other.Jpeg&&Sidecar==other.Sidecar&&
     stamps.Count==other.stamps.Count&&stamps.All(p=>FileStamp.Same(p.Value,other.Stamp(p.Key)));
   }
   static string MemberStem(string path,out bool side,out bool raw) {
    side=String.Equals(Path.GetExtension(path),".xmp",StringComparison.OrdinalIgnoreCase);
    raw=false;
    return side?path.Substring(0,path.Length-4):RawPairView.Stem(path,out raw);
   }
   public IEnumerable<string> DestinationMembers(string folder) {
    string leaf=Path.GetFileName(Stem);
    // Ask for this stem only, then filter wildcard/short-name matches using
    // precisely the same RAW, JPEG and XMP rules as source discovery.
    foreach(string p in Directory.EnumerateFileSystemEntries(folder,leaf+".*")) {
     bool side,raw;
     string key=MemberStem(p,out side,out raw);
     if(key!=null&&String.Equals(Path.GetFileName(key),leaf,StringComparison.OrdinalIgnoreCase))yield return p;
    }
   }
   void Add(string path,bool side,bool raw,PickSession.LocalPaths local) {
    if(Ambiguous)return;
    if((side?Sidecar:raw?Raw:Jpeg)!=null||!local.Safe(path,false)) {Ambiguous=true;return;}
    var stamp=FileStamp.ReadPhysical(path);
    if(stamp==null){Ambiguous=true;return;}
    stamps.Add(path,stamp);
    if(side)Sidecar=path;else if(raw)Raw=path;else Jpeg=path;
   }
   public static Dictionary<string,CaptureSet> Discover(string[] paths,CancellationToken token) {
    var local=new PickSession.LocalPaths();
    var byStem=new Dictionary<string,CaptureSet>(StringComparer.OrdinalIgnoreCase);
    var byPath=new Dictionary<string,CaptureSet>(StringComparer.OrdinalIgnoreCase);
    var dirs=new Dictionary<string,List<CaptureSet>>(StringComparer.OrdinalIgnoreCase);
    foreach(var path in paths) {
     token.ThrowIfCancellationRequested();
     try {
      bool raw;
      if(String.IsNullOrEmpty(path)||ArchiveSource.IsEntry(path)||PdfSource.IsEntry(path))continue;
      string key=RawPairView.Stem(path,out raw);
      if(key==null||String.IsNullOrWhiteSpace(Path.GetFileName(key))||!local.IsPhoto(path))continue;
      CaptureSet group;
      if(!byStem.TryGetValue(key,out group)) {
       group=new CaptureSet {Stem=key};
       byStem.Add(key,group);
       var dir=Path.GetDirectoryName(path);
       List<CaptureSet> members;
       if(!dirs.TryGetValue(dir,out members))dirs.Add(dir,members=new List<CaptureSet>());
       members.Add(group);
      }
      byPath[path]=group;
     }catch(IOException){}catch(UnauthorizedAccessException){}catch(ArgumentException){}catch(NotSupportedException){}
    }
    foreach(var dir in dirs) {
     try {
      foreach(var p in Directory.EnumerateFileSystemEntries(dir.Key)) {
       token.ThrowIfCancellationRequested();
       bool side,raw;
       string key=MemberStem(p,out side,out raw);
       CaptureSet group;
       if(key==null||!byStem.TryGetValue(key,out group))continue;
       try {group.Add(p,side,raw,local);}
       catch(IOException){group.Ambiguous=true;}
       catch(UnauthorizedAccessException){group.Ambiguous=true;}
      }
     }catch(IOException){foreach(var group in dir.Value)group.Ambiguous=true;}
     catch(UnauthorizedAccessException){foreach(var group in dir.Value)group.Ambiguous=true;}
    }
    foreach(var pair in byPath) {
     var group=pair.Value;
     if(!group.Has(pair.Key))group.Ambiguous=true;
     if(group.Sidecar==null)group.Sidecar=group.Stem+".xmp";
    }
    return byPath;
   }
  }
 }
}
