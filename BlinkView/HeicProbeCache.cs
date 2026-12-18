using System;
using System.IO;
using System.Collections.Generic;

namespace BlinkView {
    sealed class HeicAnalysisEntry {
        public FileStamp Stamp;
        public HeicContainerInfo Container;
        public Dictionary<string,object> ProbeJson;
        public bool RequiresWic;
        public string WicReason;
        public long ProbeMs;
    }

    // Caches HEIC container inspection, ffprobe stream topology, and WIC routing decisions
    // keyed by file path + FileStamp (length & LastWriteTimeUtc).
    // Invalidated on file modification or rotation write-back; transient I/O errors are never cached.
    static class HeicProbeCache {
        const int MaxEntries=2048;
        static readonly object gate=new object();
        static readonly Dictionary<string,HeicAnalysisEntry> map=new Dictionary<string,HeicAnalysisEntry>(StringComparer.OrdinalIgnoreCase);
        static readonly LinkedList<string> lru=new LinkedList<string>();
        static readonly Dictionary<string,LinkedListNode<string>> nodes=new Dictionary<string,LinkedListNode<string>>(StringComparer.OrdinalIgnoreCase);

        static string Normalize(string path) {
            try { return Path.GetFullPath(path); } catch { return path??""; }
        }

        public static HeicAnalysisEntry TryGet(string path,FileStamp stamp) {
            if(String.IsNullOrEmpty(path)||stamp==null)return null;
            string key=Normalize(path);
            lock(gate) {
                HeicAnalysisEntry entry;
                if(!map.TryGetValue(key,out entry))return null;
                if(!FileStamp.Same(entry.Stamp,stamp)) {
                    RemoveLocked(key);
                    return null;
                }
                LinkedListNode<string> node;
                if(nodes.TryGetValue(key,out node)) { lru.Remove(node); lru.AddFirst(node); }
                return entry;
            }
        }

        public static void Put(string path,HeicAnalysisEntry entry) {
            if(String.IsNullOrEmpty(path)||entry==null||entry.Stamp==null)return;
            string key=Normalize(path);
            lock(gate) {
                RemoveLocked(key);
                while(map.Count>=MaxEntries&&lru.Last!=null)RemoveLocked(lru.Last.Value);
                map[key]=entry;
                nodes[key]=lru.AddFirst(key);
            }
        }

        public static void MarkRequiresWic(string path,FileStamp stamp,HeicContainerInfo container,string reason) {
            if(String.IsNullOrEmpty(path)||stamp==null)return;
            Put(path,new HeicAnalysisEntry {
                Stamp=stamp,
                Container=container,
                RequiresWic=true,
                WicReason=reason??""
            });
        }

        public static void Invalidate(string path) {
            if(String.IsNullOrEmpty(path))return;
            string key=Normalize(path);
            lock(gate) RemoveLocked(key);
        }

        public static void Clear() {
            lock(gate) { map.Clear(); lru.Clear(); nodes.Clear(); }
        }

        public static int Count { get { lock(gate) return map.Count; } }

        static void RemoveLocked(string key) {
            map.Remove(key);
            LinkedListNode<string> node;
            if(nodes.TryGetValue(key,out node)) { lru.Remove(node); nodes.Remove(key); }
        }
    }
}
