using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;

namespace BlinkView {
    sealed class PdfSearchMatch {
        public string Entry,Snippet;
        public int Page,Count,SnippetMatchStart,SnippetMatchLength,Term;
    }

    sealed class PdfSearchProgress {
        public int Scanned,Total,HitPages,Unreadable;
        public long Hits;
        public long[] Counts;
        public bool HasText;
        public PdfSearchMatch[] Matches;
    }

    sealed class PdfTextSearch {
        const int BatchSize=8;
        readonly object cacheGate=new object();
        readonly FileStamp stamp;
        readonly Loader loader;
        string[] entries;

        public string Path {get;private set;}
        public PdfTextSearch(string path,Loader loader) {Path=path;stamp=FileStamp.ReadPhysical(path);this.loader=loader;loader.SetSearchDocument(this);}
        public bool IsCurrent {get{return FileStamp.Same(stamp,FileStamp.ReadPhysical(Path));}}

        public static int PageNumber(string entry) {
            int number;
            return Int32.TryParse(System.IO.Path.GetFileNameWithoutExtension(entry),NumberStyles.None,
                CultureInfo.InvariantCulture,out number)?number:0;
        }

        public void Scan(string query,CancellationToken token,Action<PdfSearchProgress> report) {
            if(!IsCurrent)throw new IOException("PDF changed before search.");
            string[] pages;
            lock(cacheGate) {
                token.ThrowIfCancellationRequested();
                if(entries==null)entries=PdfSource.Read(Path,token,interactive:false);
                pages=entries;
            }
            if(pages.Length==0)throw new InvalidDataException("The PDF contains no pages.");
            var terms=new PdfTerms(query);
            long[] counts=new long[terms.Words.Length];
            var pending=new List<PdfSearchMatch>();
            var elapsed=Stopwatch.StartNew();
            int hitPages=0,unreadable=0;
            long hits=0;
            bool hasText=false;
            for(int start=0;start<pages.Length;start+=BatchSize) {
                token.ThrowIfCancellationRequested();
                int count=Math.Min(BatchSize,pages.Length-start);
                string[] texts=ReadBatch(pages,start,count,token);
                for(int i=0;i<count;i++) {
                    token.ThrowIfCancellationRequested();
                    string text=texts[i];
                    if(text==null) {unreadable++;continue;}
                    if(String.IsNullOrWhiteSpace(text))continue;
                    hasText=true;
                    int first=-1,occurrences=0,length=0,term=0;
                    foreach(var hit in terms.Matches(text,token)) {
                        if(first<0){first=hit.Start;length=hit.Length;term=hit.ColorIndex;}
                        counts[hit.ColorIndex]++;occurrences++;
                    }
                    if(first<0)continue;
                    string entry=pages[start+i];
                    int begin=Math.Max(0,first-38),end=Math.Min(text.Length,first+length+52);
                    if(Char.IsLowSurrogate(text[begin]))begin=Math.Max(0,begin-1);
                    if(end<text.Length&&Char.IsLowSurrogate(text[end]))end++;
                    string snippet=(begin>0?"…":String.Empty)+text.Substring(begin,end-begin)+(end<text.Length?"…":String.Empty);
                    pending.Add(new PdfSearchMatch {Entry=entry,Page=PageNumber(entry),Count=occurrences,Snippet=snippet,
                        SnippetMatchStart=first-begin+(begin>0?1:0),SnippetMatchLength=length,Term=term});
                    hitPages++;
                    hits+=occurrences;
                }
                int scanned=start+count;
                if(start==0||scanned==pages.Length||pending.Count>=128||elapsed.ElapsedMilliseconds>=100) {
                    if(!IsCurrent)throw new IOException("PDF changed during search.");
                    report(new PdfSearchProgress {Scanned=scanned,Total=pages.Length,HitPages=hitPages,Hits=hits,
                        Unreadable=unreadable,HasText=hasText,Matches=pending.ToArray(),Counts=(long[])counts.Clone()});
                    pending.Clear();elapsed.Restart();
                }
            }
        }

        string[] ReadBatch(string[] pages,int start,int count,CancellationToken token) {
            lock(cacheGate) {
                token.ThrowIfCancellationRequested();
                var texts=new string[count];
                var missing=new List<int>();
                for(int i=0;i<count;i++) {
                    if(!loader.TryGetSearchText(this,start+i,out texts[i]))missing.Add(i);
                }
                if(missing.Count==0)return texts;
                var numbers=missing.ConvertAll(i=>PageNumber(pages[start+i])-1).ToArray();
                var raw=PdfTraditional.ReadSearchText(Path,numbers,token);
                token.ThrowIfCancellationRequested();
                if(raw==null)throw new InvalidDataException("No PDF text reader is available for this file.");
                for(int i=0;i<raw.Length;i++) {
                    string text=raw[i];
                    int offset=missing[i];
                    texts[offset]=text;
                    if(text!=null)loader.RememberSearchText(this,start+offset,text);
                }
                return texts;
            }
        }
    }
}
