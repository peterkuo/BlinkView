using System;using System.IO;using System.Linq;using System.Collections.Generic;using System.Threading;
namespace BlinkView {
 static class FolderDelta {
  // File-only batches require no recursive scan. Directory events use the conservative full scan.
  public static ScanResult TryApply(string[] before,FolderChangeBatch batch,ISet<string> formats,CancellationToken token) {
   if(batch.Overflow) return null;var set=new HashSet<string>(before,PicturePath.Comparer);
   foreach(string path in batch.Paths) {
    token.ThrowIfCancellationRequested();var state=PathAvailability.Probe(path);
    if(state==PathState.Unavailable) continue;
    if(state==PathState.Present) {var attrs=File.GetAttributes(path);if((attrs&FileAttributes.Directory)!=0) return null;if(formats.Contains(Path.GetExtension(path))) set.Add(path);}
    else {set.RemoveWhere(p=>FolderChanges.Within(p,path));}
   }
   return new ScanResult {Files=before.Where(set.Contains).Concat(set.Where(p=>!before.Contains(p,PicturePath.Comparer)).OrderBy(p=>p,PicturePath.Comparer)).ToArray()};
  }
 }
}
