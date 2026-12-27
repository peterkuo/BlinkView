using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;

namespace BlinkView {
    enum PhotoSort { Source, NameAscending, NameDescending, DateAscending, DateDescending, SizeAscending, SizeDescending, FormulaAscending, FormulaDescending }
    enum RawPairMode { Separate, Jpeg, Raw }
    sealed class CatalogOptions {
        public PhotoSort Sort=PhotoSort.Source;
        public RawPairMode Pairing=RawPairMode.Separate;
        public bool GroupDirectories=true;
        public string Filter=""; public long? MinBytes,MaxBytes;
        public bool RegexMode,FullPath,CaseSensitive,FilterPaused;
        public string FormulaFilter="",FormulaSort="";
    }
    // A transient projection of the complete, filtered list. No directory enumeration
    // or synthetic paths: the viewer and all file commands still use physical files.
    sealed class RawPairView {
        sealed class Group {
            public string Raw,Jpeg,Visible;
            public int First,Second;
            public bool Ambiguous;
        }
        readonly Dictionary<string,Group> groups;
        public readonly string[] Files;
        static readonly HashSet<string> jpegExtensions=new HashSet<string>(new[]{".jpg",".jpeg",".jfif",".jpe"},StringComparer.OrdinalIgnoreCase);
        internal static string Stem(string path,out bool raw) {
            string ext=Path.GetExtension(path);
            raw=PhotoCatalog.IsRawExtension(ext);
            if(!raw&&!jpegExtensions.Contains(ext))return null;
            return path.Substring(0,path.Length-ext.Length);
        }

        // Owns the sorted array returned by PhotoCatalog.FilterAndSort. Keep the
        // earlier slot even if size/date sorting places the two files far apart.
        internal RawPairView(string[] sorted,RawPairMode mode,CancellationToken token) {
            Files=sorted;
            if(mode==RawPairMode.Separate)return;
            groups=new Dictionary<string,Group>(StringComparer.OrdinalIgnoreCase);
            for(int i=0;i<sorted.Length;i++) {
                token.ThrowIfCancellationRequested();
                string path=sorted[i];bool raw;
                string stem=Stem(path,out raw);
                if(stem==null||ArchiveSource.IsEntry(path)||PdfSource.IsEntry(path))continue;
                Group group;
                if(!groups.TryGetValue(stem,out group))groups.Add(stem,group=new Group {First=i});
                else group.Second=i;
                if(raw?group.Raw!=null:group.Jpeg!=null)group.Ambiguous=true;
                if(raw)group.Raw=path;else group.Jpeg=path;
            }
            int hidden=0;
            foreach(var group in groups.Values) {
                token.ThrowIfCancellationRequested();
                if(group.Ambiguous)continue;
                group.Visible=mode==RawPairMode.Raw?group.Raw??group.Jpeg:group.Jpeg??group.Raw;
                if(group.Raw==null||group.Jpeg==null)continue;
                sorted[group.First]=group.Visible;
                sorted[group.Second]=null;
                hidden++;
            }
            if(hidden!=0)Files=sorted.Where(path=>path!=null).ToArray();
        }

        // Navigation only. Never use this mapping for picks or file operations.
        // A previously visible partner may have been removed or filtered out.
        public string ForDisplay(string path) {
            if(groups==null||path==null)return path;
            bool raw;string stem=Stem(path,out raw);
            Group group;
            if(stem==null||!groups.TryGetValue(stem,out group)||group.Ambiguous)return path;
            string same=raw?group.Raw:group.Jpeg;
            if(same!=null&&!String.Equals(path,same,StringComparison.OrdinalIgnoreCase))return path;
            return group.Visible;
        }
        public string[] PreserveOrder(IEnumerable<string> prior) {
            var visible=new HashSet<string>(Files,PicturePath.Comparer);
            return prior.Select(ForDisplay).Concat(Files).Where(visible.Remove).ToArray();
        }
    }
    sealed class ListImport { public string[] Files; public string[] Errors; }
    static class PhotoCatalog {
        static readonly HashSet<string> rawExtensions=new HashSet<string>(new[]{".dng",".cr3",".cr2",".nef",".arw",".raf",".orf",".rw2"},StringComparer.OrdinalIgnoreCase);
        public static bool IsRawExtension(string ext) {return !String.IsNullOrEmpty(ext)&&rawExtensions.Contains(ext);}
        public static readonly HashSet<string> Extensions=new HashSet<string>(new [] { ".png",".jpg",".jpeg",".jfif",".jpe",".heic",".heif",".hif",".avif",".webp",".bmp",".tif",".tiff",".gif" }.Concat(rawExtensions),StringComparer.OrdinalIgnoreCase);
        public static ListImport Import(IEnumerable<string> lines,string baseDirectory) {
            var paths=new List<string>(); var errors=new List<string>(); var seen=new HashSet<string>(PicturePath.Comparer); int lineNumber=0;
            foreach(string raw in lines) {
                lineNumber++; string line=raw.Trim(); if(line.Length==0 || line.StartsWith("#")) continue;
                if(line.Length>=2 && line[0]=='"' && line[line.Length-1]=='"') line=line.Substring(1,line.Length-2);
                try {
                    string path=Path.GetFullPath(Path.IsPathRooted(line)?line:Path.Combine(baseDirectory,line));
                    if(!Extensions.Contains(Path.GetExtension(path))) { errors.Add(lineNumber+"：不支援的副檔名 — "+line); continue; }
                    if(!File.Exists(path)) { errors.Add(lineNumber+"：找不到檔案 — "+line); continue; }
                    if(seen.Add(path)) paths.Add(path);
                } catch(Exception ex) {
                    if(!(ex is ArgumentException || ex is NotSupportedException || ex is IOException || ex is UnauthorizedAccessException)) throw;
                    errors.Add(lineNumber+"："+ex.Message);
                }
            }
            return new ListImport { Files=paths.ToArray(),Errors=errors.ToArray() };
        }
        public static Func<string,bool> Filter(string expression) {
            return FileFilter.Compile(new CatalogOptions { Filter=expression });
        }
        public static string[] Arrange(string[] source,CatalogOptions options,Func<string,DateTime?> date,CancellationToken token,Action<int,int> progress=null) {
            return ArrangeView(source,options,date,token,progress).Files;
        }
        public static RawPairView ArrangeView(string[] source,CatalogOptions options,Func<string,DateTime?> date,CancellationToken token,Action<int,int> progress=null) {
            return new RawPairView(FilterAndSort(source,options,date,token,progress),options.Pairing,token);
        }
        static string[] FilterAndSort(string[] source,CatalogOptions options,Func<string,DateTime?> date,CancellationToken token,Action<int,int> progress) {
            var match=FileFilter.Compile(options,token); var rows=new List<Row>();
            bool sizes=options.Sort==PhotoSort.SizeAscending || options.Sort==PhotoSort.SizeDescending;
            bool dates=options.Sort==PhotoSort.DateAscending || options.Sort==PhotoSort.DateDescending;
            bool formulaSort=options.Sort==PhotoSort.FormulaAscending || options.Sort==PhotoSort.FormulaDescending;
            FormulaExpr sortExpr=null;
            if(formulaSort) {
                if(String.IsNullOrWhiteSpace(options.FormulaSort)) throw new ArgumentException(I18n.T("選取自訂公式排序時，請輸入排序公式。"));
                sortExpr=FormulaEngine.Compile(options.FormulaSort);
            }
            bool heavyFilter=!options.FilterPaused && !String.IsNullOrWhiteSpace(options.FormulaFilter);
            long filterLimitTicks=(heavyFilter?60L:5L)*System.Diagnostics.Stopwatch.Frequency;
            long filterTicks=0;
            if(progress!=null) progress(0,source.Length);
            for(int i=0;i<source.Length;i++) {
                token.ThrowIfCancellationRequested();
                long at=System.Diagnostics.Stopwatch.GetTimestamp();bool matches=match(source[i]);filterTicks+=System.Diagnostics.Stopwatch.GetTimestamp()-at;
                if(filterTicks>filterLimitTicks) throw new ArgumentException(I18n.T("篩選超過時間上限，請簡化條件。"));
                if(matches) rows.Add(new Row { Path=source[i],Ordinal=i,Date=dates?date(source[i]):null,Size=sizes?ReadSize(source[i]):null,SortKey=formulaSort?FormulaEngine.EvaluateFile(sortExpr,source[i],token):FormulaValue.Null });
                if(progress!=null) progress(i+1,source.Length);
            }
            if(options.Sort==PhotoSort.Source) {if(!options.GroupDirectories) return rows.Select(r=>r.Path).ToArray();return rows.OrderBy(r=>Path.GetDirectoryName(r.Path),Comparer<string>.Create(Natural)).ThenBy(r=>r.Ordinal).Select(r=>r.Path).ToArray();}
            rows.Sort(delegate(Row a,Row b) {
                int c=0;
                if(options.GroupDirectories) c=Natural(Path.GetDirectoryName(a.Path),Path.GetDirectoryName(b.Path));
                if(c!=0) return c;
                if(formulaSort) {
                    c=FormulaValue.CompareSortKey(a.SortKey,b.SortKey,options.Sort==PhotoSort.FormulaDescending);
                } else if(sizes) {
                    if(a.Size.HasValue!=b.Size.HasValue) return a.Size.HasValue?-1:1;
                    if(a.Size.HasValue) c=a.Size.Value.CompareTo(b.Size.Value);
                    if(options.Sort==PhotoSort.SizeDescending) c=-c;
                } else if(dates) {
                    if(a.Date.HasValue!=b.Date.HasValue) return a.Date.HasValue?-1:1; // unknown always last
                    if(a.Date.HasValue) c=DateTime.Compare(a.Date.Value,b.Date.Value);
                    if(options.Sort==PhotoSort.DateDescending) c=-c;
                } else {
                    c=Natural(Path.GetFileName(a.Path),Path.GetFileName(b.Path));
                    if(options.Sort==PhotoSort.NameDescending) c=-c;
                }
                if(c==0) c=Natural(Path.GetFileName(a.Path),Path.GetFileName(b.Path));
                return c!=0?c:a.Ordinal.CompareTo(b.Ordinal);
            });
            token.ThrowIfCancellationRequested(); return rows.Select(r=>r.Path).ToArray();
        }
        public static long? ReadSize(string path) {
            try {
                // Archive size lookup can rebuild an evicted index and open every volume.
                if(ArchiveSource.IsEntry(path)&&!PhotoMetadata.CanRead(path,ArchiveScope.Token))return null;
                return ArchiveSource.Size(path);
            } catch(IOException) {return null;} catch(UnauthorizedAccessException) {return null;}
        }
        sealed class Row { public long? Size; public string Path; public int Ordinal; public DateTime? Date; public FormulaValue SortKey; }
        public static int Natural(string a,string b) {
            int i=0,j=0; a=a??""; b=b??"";
            while(i<a.Length && j<b.Length) {
                if(a[i]>='0' && a[i]<='9' && b[j]>='0' && b[j]<='9') {
                    int ai=i,bj=j; while(i<a.Length && Char.IsDigit(a[i]) && a[i]<128) i++; while(j<b.Length && Char.IsDigit(b[j]) && b[j]<128) j++;
                    int az=ai,bz=bj; while(az<i && a[az]=='0') az++; while(bz<j && b[bz]=='0') bz++;
                    int c=(i-az).CompareTo(j-bz); if(c!=0) return c;
                    for(int k=0;k<i-az;k++) { c=a[az+k].CompareTo(b[bz+k]); if(c!=0) return c; }
                    c=(i-ai).CompareTo(j-bj); if(c!=0) return c;
                } else { int c=Char.ToUpperInvariant(a[i++]).CompareTo(Char.ToUpperInvariant(b[j++])); if(c!=0) return c; }
            }
            return (a.Length-i).CompareTo(b.Length-j);
        }
    }
}
