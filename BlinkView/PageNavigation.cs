using System;
using System.Collections.Generic;
using System.Linq;
namespace BlinkView {
    static class PageNavigation {
        public static int Select(int index,int start,int count,int side,int dx,int dy) {
            int slot=index-start,x=slot%side+dx,y=slot/side+dy;
            if(x<0 || x>=side || y<0 || y>=side) return index;
            int next=start+y*side+x;return next<count?next:index;
        }
        public static IEnumerable<int> Nearby(int start,int count,int size,int direction) {
            for(int i=start;i<Math.Min(count,start+size);i++) yield return i;
            for(int p=1;p<=2;p++) foreach(int sign in new[]{direction,-direction})
                for(int i=Math.Max(0,start+p*size*sign);i<Math.Min(count,start+p*size*sign+size);i++) yield return i;
        }
    }
    sealed class RandomPages {
        readonly Random random;readonly List<int> queue=new List<int>();string[] source;int pageSize;
        public RandomPages() : this(new Random()) {} public RandomPages(Random random) { this.random=random; }
        public int[] Prepare(string[] files,int size,int current) {
            if(source!=files || pageSize!=size) { queue.Clear();source=files;pageSize=size; }
            int count=Math.Max(1,files.Length-size+1);
            if(files.Length==0) { queue.Clear();return queue.ToArray(); }
            queue.RemoveAll(i=>i==current || i>=count);
            int wanted=Math.Min(3,count-(current>=0 && current<count?1:0));
            while(queue.Count<wanted) {
                int n=random.Next(count),tries=0;
                while((n==current || queue.Contains(n)) && tries++<16) n=random.Next(count);
                if(n==current || queue.Contains(n)) { n=0;while(n==current || queue.Contains(n)) n++; }
                queue.Add(n);
            }
            return queue.ToArray();
        }
        public int Take(string[] files,int size,int current) { Prepare(files,size,current);if(queue.Count==0) return -1;int n=queue[0];queue.RemoveAt(0);return n; }
    }
}
