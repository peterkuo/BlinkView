using System;

namespace BlinkView {
    // Owned by the viewer dispatcher. No pixel references, file enumeration or
    // private budget. Track an explicit inspection separately from a zoom value.
    sealed class RawWorkWindow {
        int inspection=-1, pending=-1, lastPage=-1, lastIndex=-1;
        string lastPath;
        int step;
        internal void Clear() {
            inspection=pending=lastPage=lastIndex=-1;
            step=0;
            lastPath=null;
        }
        internal void Explicit(int page) {
            inspection=page;
            pending=-1;
        }
        internal void Advance(int from,int to,bool locked) {
            if(inspection==from && locked)inspection=pending=to;
            else inspection=pending=-1;
        }
        internal bool Take(int page) {
            if(page!=pending || page<0)return false;
            pending=-1;
            return true;
        }

        // Only real, consecutive demands count. A directory rescan or a filter
        // may replace the list between steps, even when the index is unchanged.
        internal void Observe(string[] files,int index,int page) {
            int delta=index-lastIndex;
            step=lastPage>=0 && page==lastPage+1 && lastIndex>=0 && lastIndex<files.Length &&
                index>=0 && index<files.Length && (delta==1 || delta==-1) &&
                String.Equals(lastPath,files[lastIndex],StringComparison.Ordinal)?delta:0;
            lastIndex=index;
            lastPage=page;
            lastPath=index>=0 && index<files.Length?files[index]:null;
        }
        // Distance 1 is the existing neighbour. Only fill past that neighbour
        // after a confirmed step if the foreground already has its worker.
        internal int Target(string[] files,int index,int page,int direction,int distance,
                            int ahead,bool room,bool extend) {
            int d=direction<0?-1:1;
            if(!room || distance<1 || distance>ahead || index<0 || index>=files.Length)return -1;
            if(extend && (step!=d || page!=lastPage || lastIndex!=index ||
                !String.Equals(files[index],lastPath,StringComparison.Ordinal)))return -1;
            long target=(long)index+d*(long)distance;
            return target>=0 && target<files.Length?(int)target:-1;
        }
    }
}
