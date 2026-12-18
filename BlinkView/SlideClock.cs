using System;using System.Linq;using System.Collections.Generic;
namespace BlinkView {
 sealed class SlideClock {
  int page=-1;long since;bool armed;
  public void Reset(){page=-1;armed=false;}
  public bool Due(int current,bool ready,long now,int interval){
   if(!ready){Reset();return false;}
   if(!armed||page!=current){page=current;since=now;armed=true;return false;}
   return now-since>=interval;
  }
 }
}

namespace BlinkView {static class SlidePages {
 public static Queue<string[]> Build(string[] files,int side,bool separate,bool whole,string[] visiblePage,int currentStart,Random rng){
  var deck=new Queue<string[]>();
  int size=GridModes.Cells(side);
  if(whole&&side>1){
   var visible=new HashSet<string>(visiblePage,PicturePath.Comparer);var remaining=files.Where(x=>!visible.Contains(x)).ToArray();
   for(int i=remaining.Length-1;i>0;i--){int j=rng.Next(i+1);string t=remaining[i];remaining[i]=remaining[j];remaining[j]=t;}
   var order=files.Select((x,i)=>new {x,i}).ToDictionary(x=>x.x,x=>x.i,PicturePath.Comparer);
   for(int i=0;i<remaining.Length;i+=size)deck.Enqueue(remaining.Skip(i).Take(size).OrderBy(x=>order[x]).ToArray());
  }else{
   var pages=new List<string[]>();
   for(int i=0;i<files.Length;){int count=side==1?1:FolderPages.Count(files,i,size,separate);if(count<=0)break;if(currentStart<i||currentStart>=i+count)pages.Add(files.Skip(i).Take(count).ToArray());i+=count;}
   for(int i=pages.Count-1;i>0;i--){int j=rng.Next(i+1);var t=pages[i];pages[i]=pages[j];pages[j]=t;}
   foreach(var page in pages)deck.Enqueue(page);
  }
  return deck;
 }
}}
