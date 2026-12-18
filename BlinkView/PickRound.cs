using System;
using System.Collections.Generic;
using System.Linq;

namespace BlinkView {
    enum PickBrowseMode { Source, Candidates, Current, Rated, Burst }

    sealed class PickRound {
        static readonly StringComparer PathComparer=PicturePath.Comparer;
        readonly List<string> candidates=new List<string>();
        readonly HashSet<string> recorded=new HashSet<string>(PathComparer);

        public IEnumerable<string> Candidates {get{return candidates;}}
        public int Count {get{return candidates.Count;}}
        public bool Contains(string path) {return recorded.Contains(path);}

        public void Record(string path) {
            if(recorded.Add(path))candidates.Add(path);
        }

        public void Record(IEnumerable<string> selected) {
            foreach(string path in selected)Record(path);
        }

        public void Remove(string path) {
            if(recorded.Remove(path))candidates.RemoveAll(candidate=>PathComparer.Equals(candidate,path));
        }

        public void Keep(IEnumerable<string> selected) {
            // Preserve the review order and the position of rows that survive trimming.
            var kept=new HashSet<string>(selected,PathComparer);
            candidates.RemoveAll(path=>!kept.Contains(path));
            recorded.IntersectWith(kept);
        }

        public void Remap(string from,string to) {
            if(!recorded.Contains(from))return;
            Remap(path=>RenamePolicy.Replace(path,from,to));
        }

        public void Remap(Func<string,string> map) {
            var paths=candidates.Select(map).ToArray();
            Reset();Record(paths);
        }

        public void Reset() {
            candidates.Clear();
            recorded.Clear();
        }
    }
}
