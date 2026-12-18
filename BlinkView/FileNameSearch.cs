using System;
using System.Collections.Generic;
using System.Threading;

namespace BlinkView {
    static class FileNameSearch {
        public static int NameStart(string path) {
            return Math.Max(path.LastIndexOf('/'),path.LastIndexOf('\\'))+1;
        }

        public static string[] Find(string[] paths,string query,CancellationToken token,bool includePath=false) {
            string[] words=query.Split((char[])null,StringSplitOptions.RemoveEmptyEntries);
            if(words.Length==0)return new string[0];
            var matches=new List<string>();
            foreach(string path in paths) {
                token.ThrowIfCancellationRequested();
                int start=includePath?0:NameStart(path);
                int word=0;
                while(word<words.Length&&path.IndexOf(words[word],start,StringComparison.OrdinalIgnoreCase)>=0)word++;
                if(word==words.Length)matches.Add(path);
            }
            return matches.ToArray();
        }
    }
}
