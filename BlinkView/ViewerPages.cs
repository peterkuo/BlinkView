using System;
using System.Linq;
using System.Collections.Generic;
namespace BlinkView {
 sealed partial class Viewer {
  IEnumerable<string> PageNeighbors(int pages) {
   int first=PageStart;foreach(var path in VisiblePage()) yield return path;
   int ahead=first,behind=first;
   for(int step=0;step<pages;step++) {
    int stepCount=PageCount(ahead);
    ahead=stepCount>0?ahead+stepCount:files.Length;
    behind=PreviousPageStart(behind);
    foreach(int start in direction>0?new[]{ahead,behind}:new[]{behind,ahead})
     if(start>=0 && start<files.Length) for(int i=0;i<PageCount(start);i++) yield return files[start+i];
   }
  }
  IEnumerable<string> ReturnPreloads() {
   if(browseBack.Count==0) yield break;var p=browseBack[browseBack.Count-1];
   if(p.Sample!=null) {foreach(var path in p.Sample) if(Array.IndexOf(files,path)>=0) yield return path;yield break;}
   int start=Array.FindIndex(files,f=>PicturePath.Comparer.Equals(f,p.First));
   for(int i=0;i<FolderPages.Count(files,start,GridModes.Cells(p.Side),SeparatePages);i++) yield return files[start+i];
  }
  string PageReadyLabel() {
   if(gridSide==1) return "";int count=PageCount(PageStart),ready=0;
   for(int i=0;i<count;i++) if(PageIndex(i)>=0 && loader.PreviewReady(files[PageIndex(i)],GridEdge)) ready++;
   string error="";for(int i=0;i<count;i++) {if(PageIndex(i)<0) continue;var e=loader.PreviewError(files[PageIndex(i)],GridEdge);if(e.Length>0) {error+=" · "+I18n.T("無法讀取")+" "+System.IO.Path.GetFileName(files[PageIndex(i)])+"："+e;}}
   return " · "+I18n.F("本頁已就緒 {0}／{1}",ready,count)+error;
  }
 }
}
