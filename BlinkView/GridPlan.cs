using System;
using System.Collections.Generic;
namespace BlinkView {
    static class GridPlan {
        // Physical long edge of a cell, not the zoom factor. Keep dense grids
        // inexpensive. Only round up and retain the existing preview ceiling.
        static readonly int[] Levels={256,384,512,640,896,1280,1664,2048,2560,3200,4096,5120,6400,8192};
        public static int PreviewEdge(double pixels) {
            foreach(int edge in Levels)if(pixels<=edge)return edge;
            return Levels[Levels.Length-1];
        }
        public static int Cycle(int side,bool reverse) { return reverse?(side==1?4:side-1):(side==4?1:side+1); }
        public static int Start(int index,int side) { int size=GridModes.Cells(side); return index<0?0:index/size*size; }
        public static int Move(int index,int count,int side,int dx,int dy) {
            if(count==0) return -1;
            return Math.Max(0,Math.Min(count-1,index+dx+dy*GridModes.Columns(side)));
        }
        public static int Page(int index,int count,int side,int delta) {
            if(count==0) return -1;
            int size=GridModes.Cells(side),start=Start(index,side),target=start+delta*size;
            if(target<0 || target>=count) return index;
            return Math.Min(count-1,target+index-start);
        }
        public static int Select(int index,int count,int side,int dx,int dy) {
            if(count==0) return -1;
            int cols=GridModes.Columns(side),rows=GridModes.Rows(side);
            int start=Start(index,side),slot=index-start,x=slot%cols+dx,y=slot/cols+dy;
            if(x<0 || x>=cols || y<0 || y>=rows) return index;
            int next=start+y*cols+x;return next<count?next:index;
        }
        public static int Restore(string[] files,string selected,string first,int fallback) {
            int found=Array.FindIndex(files,p=>PicturePath.Comparer.Equals(p,selected));
            if(found<0) found=Array.FindIndex(files,p=>PicturePath.Comparer.Equals(p,first));
            return found>=0?found:files.Length==0?-1:Math.Min(files.Length-1,Math.Max(0,fallback));
        }
        // Current page first, then alternating forward/backward pages.
        public static IEnumerable<int> Nearby(int index,int count,int side,int direction) {
            int size=GridModes.Cells(side),start=Start(index,side);
            for(int i=start;i<Math.Min(count,start+size);i++) if(i!=index) yield return i;
            for(int page=1;page<=2;page++) foreach(int sign in new[]{direction,-direction}) {
                int first=start+page*size*sign;
                for(int i=Math.Max(0,first);i<Math.Min(count,first+size);i++) yield return i;
            }
        }
    }
}
