using System;
using System.IO;
using System.Globalization;
using System.Collections.Generic;
using System.Windows.Media.Imaging;
using System.Threading;
namespace BlinkView {
    static class PhotoMetadata {
        // F5 must invalidate even same-length, same-time replacements. Keep normal cache
        // hits metadata-only and do not open every file on each sort or HUD refresh.
        static int generation;
        public static int Generation {get{return Volatile.Read(ref generation);}}
        public static void Rescan() {Interlocked.Increment(ref generation);}
        public static bool CanRead(string path,CancellationToken token) {
            return ArchiveSource.CheckPreload(path,token)==PreloadDecision.AllowLocal;
        }
    }

    static class PhotoDates {
        sealed class Entry { public int Generation; public long Length,Ticks; public DateTime? Date; }
        static readonly MetadataCache<Entry> cache=new MetadataCache<Entry>(100000,StringComparer.OrdinalIgnoreCase);
        static readonly object gate=new object();
        public static string CachedText(string path) { lock(gate) {
            Entry value; return path!=null && cache.TryGetValue(path,out value)&&value.Generation==PhotoMetadata.Generation?
                value.Date.HasValue?value.Date.Value.ToString("yyyy-MM-dd HH:mm:ss"):"未知":"尚未讀取（選日期排序時讀取）";
        } }
        public static DateTime? Read(string path) {
            try {
                int generation=PhotoMetadata.Generation;
                if(PdfSource.IsEntry(path)||!PhotoMetadata.CanRead(path,ArchiveScope.Token)) return null;
                if(ArchiveSource.IsEntry(path)) {using(var lease=ArchiveSource.Materialize(path)) return Read(lease.Path);}
                var info=new FileInfo(path); long length=info.Length,ticks=info.LastWriteTimeUtc.Ticks; Entry prior;
                lock(gate) if(cache.TryGetValue(path,out prior)&&prior.Generation==generation&&
                    prior.Length==length&&prior.Ticks==ticks) return prior.Date;
                DateTime? result=null;
                using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)) {
                    var decoder=BitmapDecoder.Create(stream,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None);
                    var metadata=decoder.Frames[0].Metadata as BitmapMetadata;
                    if(metadata!=null) {
                        foreach(string query in new [] { "/app1/ifd/exif/{ushort=36867}","/ifd/exif/{ushort=36867}","/xmp/exif:DateTimeOriginal","/xmp/xmp:CreateDate" }) {
                            try { if(metadata.ContainsQuery(query)) result=Parse(Convert.ToString(metadata.GetQuery(query),CultureInfo.InvariantCulture)); } catch { }
                            if(result.HasValue) break;
                        }
                        if(!result.HasValue) { try { result=Parse(metadata.DateTaken); } catch { } }
                    }
                }
                lock(gate) if(generation==PhotoMetadata.Generation)
                    cache[path]=new Entry { Generation=generation,Length=length,Ticks=ticks,Date=result };
                return result;
            } catch { return null; }
        }
        static DateTime? Parse(string text) {
            if(String.IsNullOrWhiteSpace(text)) return null;
            text=text.Trim().Trim('\0'); DateTime result;
            if(DateTime.TryParseExact(text,new [] { "yyyy:MM:dd HH:mm:ss","yyyy-MM-ddTHH:mm:ss","yyyy-MM-ddTHH:mm:ss.FFFFFFF" },CultureInfo.InvariantCulture,DateTimeStyles.None,out result)) return result;
            DateTimeOffset offset;
            if(DateTimeOffset.TryParse(text,CultureInfo.InvariantCulture,DateTimeStyles.None,out offset)) return offset.DateTime;
            if(DateTime.TryParse(text,CultureInfo.CurrentCulture,DateTimeStyles.None,out result)) return DateTime.SpecifyKind(result,DateTimeKind.Unspecified);
            return null;
        }
    }

    static class PhotoExif {
        sealed class Entry { public int Generation; public long Length,Ticks; public string Summary; public string Camera; }
        static readonly MetadataCache<Entry> cache=new MetadataCache<Entry>(50000,StringComparer.OrdinalIgnoreCase);
        static readonly object gate=new object();

        public static string Read(string path) {
            return ReadEntry(path).Summary;
        }

        public static string ReadCamera(string path) {
            return ReadEntry(path).Camera;
        }

        static readonly Entry EmptyEntry=new Entry { Summary="", Camera="" };

        static Entry ReadEntry(string path) {
            try {
                if(String.IsNullOrEmpty(path)) return EmptyEntry;
                int generation=PhotoMetadata.Generation;
                if(PdfSource.IsEntry(path)||!PhotoMetadata.CanRead(path,ArchiveScope.Token)) return EmptyEntry;
                if(ArchiveSource.IsEntry(path)) { using(var lease=ArchiveSource.Materialize(path)) return ReadEntry(lease.Path); }
                var info=new FileInfo(path); if(!info.Exists) return EmptyEntry;
                long length=info.Length,ticks=info.LastWriteTimeUtc.Ticks; Entry prior;
                lock(gate) if(cache.TryGetValue(path,out prior)&&prior.Generation==generation&&
                    prior.Length==length&&prior.Ticks==ticks) return prior;
                string summary="", camera="";
                using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)) {
                    var decoder=BitmapDecoder.Create(stream,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None);
                    var meta=decoder.Frames[0].Metadata as BitmapMetadata;
                    if(meta!=null) { summary=Format(meta); camera=FormatCamera(meta); }
                }
                var entry=new Entry { Generation=generation,Length=length,Ticks=ticks,Summary=summary,Camera=camera };
                lock(gate) if(generation==PhotoMetadata.Generation)cache[path]=entry;
                return entry;
            } catch { return EmptyEntry; }
        }

        static string FormatCamera(BitmapMetadata meta) {
            string make=QueryString(meta,"/app1/ifd/{ushort=271}","/ifd/{ushort=271}");
            string model=QueryString(meta,"/app1/ifd/{ushort=272}","/ifd/{ushort=272}");
            if(model.Length>0) {
                if(make.Length>0 && !model.StartsWith(make,StringComparison.OrdinalIgnoreCase)) {
                    string shortMake=make.Split(' ')[0];
                    if(!model.StartsWith(shortMake,StringComparison.OrdinalIgnoreCase)) model=shortMake+" "+model;
                }
                return model;
            }
            return make;
        }

        static object Query(BitmapMetadata meta,params string[] paths) {
            foreach(string q in paths) {
                try { if(meta.ContainsQuery(q)) { var v=meta.GetQuery(q); if(v!=null) return v; } } catch { }
            }
            return null;
        }

        static string QueryString(BitmapMetadata meta,params string[] paths) {
            var v=Query(meta,paths);
            if(v==null) return "";
            return Convert.ToString(v,CultureInfo.InvariantCulture).Trim().Trim('\0');
        }

        static double? QueryRational(BitmapMetadata meta,params string[] paths) {
            var v=Query(meta,paths);
            if(v==null) return null;
            if(v is ulong) {
                ulong raw=(ulong)v;
                uint num=(uint)(raw&0xFFFFFFFFUL), den=(uint)(raw>>32);
                return den>0 ? (double)num/den : (double?)null;
            }
            if(v is long) {
                long raw=(long)v;
                int num=(int)(raw&0xFFFFFFFFL), den=(int)(raw>>32);
                return den>0 ? (double)num/den : (double?)null;
            }
            double d;
            if(Double.TryParse(Convert.ToString(v,CultureInfo.InvariantCulture),NumberStyles.Float,CultureInfo.InvariantCulture,out d) && d>0) return d;
            return null;
        }

        static int? QueryInt(BitmapMetadata meta,params string[] paths) {
            var v=Query(meta,paths);
            if(v==null) return null;
            if(v is ushort[]) { var arr=(ushort[])v; return arr.Length>0 ? (int)arr[0] : (int?)null; }
            if(v is uint[]) { var arr=(uint[])v; return arr.Length>0 ? (int)arr[0] : (int?)null; }
            int n;
            if(Int32.TryParse(Convert.ToString(v,CultureInfo.InvariantCulture),NumberStyles.Integer,CultureInfo.InvariantCulture,out n) && n>0) return n;
            return null;
        }

        static string Format(BitmapMetadata meta) {
            var parts=new List<string>();
            string make=QueryString(meta,"/app1/ifd/{ushort=271}","/ifd/{ushort=271}");
            string model=QueryString(meta,"/app1/ifd/{ushort=272}","/ifd/{ushort=272}");
            if(model.Length>0) {
                if(make.Length>0 && !model.StartsWith(make,StringComparison.OrdinalIgnoreCase)) {
                    string shortMake=make.Split(' ')[0];
                    if(!model.StartsWith(shortMake,StringComparison.OrdinalIgnoreCase)) model=shortMake+" "+model;
                }
                parts.Add(model);
            } else if(make.Length>0) parts.Add(make);

            string lens=QueryString(meta,"/app1/ifd/exif/{ushort=42036}","/ifd/exif/{ushort=42036}","/xmp/aux:Lens");
            if(lens.Length>0 && !lens.Equals(model,StringComparison.OrdinalIgnoreCase)) parts.Add(lens);

            double? fl=QueryRational(meta,"/app1/ifd/exif/{ushort=37386}","/ifd/exif/{ushort=37386}");
            int? fl35=QueryInt(meta,"/app1/ifd/exif/{ushort=41989}","/ifd/exif/{ushort=41989}");
            if(fl.HasValue && fl.Value>0) {
                string flText=fl.Value.ToString("0.#",CultureInfo.InvariantCulture)+"mm";
                if(fl35.HasValue && fl35.Value>0 && Math.Abs(fl35.Value-fl.Value)>=1.5)
                    flText+=" ("+fl35.Value+"mm)";
                parts.Add(flText);
            } else if(fl35.HasValue && fl35.Value>0) parts.Add(fl35.Value+"mm");

            double? fnum=QueryRational(meta,"/app1/ifd/exif/{ushort=33437}","/ifd/exif/{ushort=33437}");
            if(fnum.HasValue && fnum.Value>0) parts.Add("f/"+fnum.Value.ToString("0.#",CultureInfo.InvariantCulture));

            double? exp=QueryRational(meta,"/app1/ifd/exif/{ushort=33434}","/ifd/exif/{ushort=33434}");
            if(exp.HasValue && exp.Value>0) {
                double reciprocal=1/exp.Value;
                string expText=exp.Value<1&&Math.Abs(reciprocal-Math.Round(reciprocal))<0.0001
                    ? "1/"+Math.Round(reciprocal).ToString(CultureInfo.InvariantCulture)+"s"
                    : exp.Value.ToString("0.######",CultureInfo.InvariantCulture)+"s";
                parts.Add(expText);
            }

            int? iso=QueryInt(meta,"/app1/ifd/exif/{ushort=34855}","/ifd/exif/{ushort=34855}");
            if(!iso.HasValue||iso==0||iso==65535)
                iso=QueryInt(meta,"/app1/ifd/exif/{ushort=34867}","/ifd/exif/{ushort=34867}");
            if(iso.HasValue && iso.Value>0) parts.Add("ISO "+iso.Value);

            return String.Join(" · ",parts);
        }
    }
}
