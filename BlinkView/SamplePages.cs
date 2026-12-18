using System;
using System.Collections.Generic;
using System.Linq;
namespace BlinkView {
 // Queue contains exactly the next three pages. Sampling is O(page size), not O(catalog size).
 sealed class SamplePages {
  readonly Random random;readonly Queue<string[]> queue=new Queue<string[]>();string[] source;int size;
  public SamplePages():this(new Random()) {} public SamplePages(Random rng) {random=rng;}
  public void Reset() {source=null;queue.Clear();}
  public IEnumerable<string[]> Prepare(string[] files,int count) {
   count=Math.Max(0,count);if(!Object.ReferenceEquals(source,files) || size!=count) {source=files;size=count;queue.Clear();}
   if(files.Length==0 || count==0) return new string[0][];
   while(queue.Count<3) queue.Enqueue(Draw(files,count,random));return queue.ToArray();
  }
  public string[] Take(string[] files,int count) {Prepare(files,count);return queue.Count==0?new string[0]:queue.Dequeue();}
  public static string[] Draw(string[] files,int count,Random rng) {
   int n=files.Length,k=Math.Min(n,Math.Max(0,count));var swaps=new Dictionary<int,int>();var selected=new int[k];
   for(int i=0;i<k;i++) {int j=rng.Next(i,n),atJ,atI;if(!swaps.TryGetValue(j,out atJ)) atJ=j;if(!swaps.TryGetValue(i,out atI)) atI=i;selected[i]=atJ;swaps[j]=atI;}
   Array.Sort(selected);return selected.Select(i=>files[i]).ToArray();
  }
  public static string[] Surviving(string[] page,string[] files) {
   if(page==null) return null;var present=new HashSet<string>(files,PicturePath.Comparer);var result=page.Where(p=>present.Contains(p)).Distinct(PicturePath.Comparer).ToArray();return result.Length==0?null:result;
  }
 }
}
