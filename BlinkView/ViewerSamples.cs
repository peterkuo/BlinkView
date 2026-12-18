using System;
using System.Linq;
using System.Collections.Generic;
namespace BlinkView {
 sealed partial class Viewer {
  string[] samplePage;readonly SamplePages randomSamples=new SamplePages();
  string[] mappedFiles;Dictionary<string,int> pathIndices;
  bool IsSample {get {return gridSide>1 && samplePage!=null && samplePage.Length>0;}}
  int FindPagePath(string path) {
   if(!Object.ReferenceEquals(mappedFiles,files)) {mappedFiles=files;pathIndices=new Dictionary<string,int>(PicturePath.Comparer);for(int i=0;i<files.Length;i++) pathIndices[files[i]]=i;}
   int at;return path!=null && pathIndices.TryGetValue(path,out at)?at:-1;
  }
  int PageIndex(int slot) {return IsSample?(slot>=0 && slot<samplePage.Length?FindPagePath(samplePage[slot]):-1):PageStart+slot;}
  int PageSlot(int at) {if(at<0 || at>=files.Length) return -1;if(IsSample) return Array.FindIndex(samplePage,p=>PicturePath.Comparer.Equals(p,files[at]));int slot=at-PageStart;return slot>=0 && slot<PageCount(PageStart)?slot:-1;}
  IEnumerable<string> VisiblePage() {for(int i=0;i<PageCount(PageStart);i++) {int at=PageIndex(i);if(at>=0 && at<files.Length) yield return files[at];}}
 }
}
