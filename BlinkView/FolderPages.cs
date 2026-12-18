using System;
using System.IO;
namespace BlinkView {
 static class FolderPages {
  public static int Count(string[] files,int start,int size,bool separate) {
   if(start<0 || start>=files.Length) return 0;
   int end=Math.Min(files.Length,start+size);
   if(separate) { string folder=Path.GetDirectoryName(files[start]);for(int i=start+1;i<end;i++) if(!PicturePath.Comparer.Equals(folder,Path.GetDirectoryName(files[i]))) {end=i;break;} }
   return end-start;
  }
  public static int Containing(string[] files,int index,int size,bool separate) {
   if(index<0||files.Length==0)return 0;
   return separate?Previous(files,index+1,size,true):index/size*size;
  }
  public static int Previous(string[] files,int start,int size,bool separate) {
   if(start<=0) return -1;if(!separate) return Math.Max(0,start-size);
   int first=start-1;string dir=Path.GetDirectoryName(files[first]);
   while(first>0 && PicturePath.Comparer.Equals(Path.GetDirectoryName(files[first-1]),dir)) first--;
   return first+((start-first-1)/size)*size;
  }
 }
}
