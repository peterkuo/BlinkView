using System;
using System.Collections.Generic;
using System.Linq;

namespace BlinkView {
    static class RotationFilter {
        public static string[] Retain(string[] prior,string[] matches,string[] source,ISet<string> held) {
            if(held.Count==0)return matches;
            var present=new HashSet<string>(source,StringComparer.OrdinalIgnoreCase);
            var visible=matches.Concat(prior.Where(path=>held.Contains(path)&&present.Contains(path))).ToArray();
            return RenamePolicy.Preserve(prior,visible,matches);
        }

        public static int NextIndex(string[] paths,int target,int direction,ISet<string> excluded) {
            int step=direction<0?-1:1;
            for(int i=target;i>=0&&i<paths.Length;i+=step)
                if(!excluded.Contains(paths[i]))return i;
            for(int i=target-step;i>=0&&i<paths.Length;i-=step)
                if(!excluded.Contains(paths[i]))return i;
            return -1;
        }
    }
}
