using System;using System.IO;using System.Linq;using System.Collections.Generic;using System.Threading;
namespace BlinkView {
 static class ListFolders {
  public static IEnumerable<string> Expand(string root,bool recursive,ISet<string> extensions,ISet<string> visited,CancellationToken token,Action<string> error,Func<string,string[]> expandZip=null) {
   var stack=new Stack<string>();stack.Push(root);
   while(stack.Count>0) {
    token.ThrowIfCancellationRequested();string folder=stack.Pop();if(!visited.Add(folder)) continue;var local=new List<string>();var children=new List<string>();var zips=new List<string>();var seenArchives=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    try {foreach(string file in Directory.EnumerateFiles(folder)) {token.ThrowIfCancellationRequested();if(extensions.Contains(Path.GetExtension(file))) local.Add(file);else if(recursive && expandZip!=null && ArchiveSource.SupportsFolderExpand(file)) {string primary=ArchiveSource.NormalizeArchivePath(file);if(seenArchives.Add(primary)) zips.Add(primary);}}}
    catch(UnauthorizedAccessException ex) {error(ex.Message);}catch(IOException ex) {error(ex.Message);}
    local.Sort(Comparer<string>.Create(PhotoCatalog.Natural));foreach(string file in local) {token.ThrowIfCancellationRequested();yield return file;}
    foreach(string zip in zips) foreach(string image in expandZip(zip)) {token.ThrowIfCancellationRequested();yield return image;}
    if(!recursive) continue;
    try {foreach(string child in Directory.EnumerateDirectories(folder)) {token.ThrowIfCancellationRequested();try {if((File.GetAttributes(child)&FileAttributes.ReparsePoint)==0) children.Add(child);else error("略過連結目錄："+child);}catch(IOException ex) {error(ex.Message);}catch(UnauthorizedAccessException ex) {error(ex.Message);}}}
    catch(UnauthorizedAccessException ex) {error(ex.Message);}catch(IOException ex) {error(ex.Message);}
    children.Sort(Comparer<string>.Create(PhotoCatalog.Natural));for(int i=children.Count-1;i>=0;i--) stack.Push(children[i]);
   }
  }
 }
}
