using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace BlinkView {
    internal sealed partial class MobiReader {
        // The offsets used by the second header are relative to that header.
        // Image references in both renditions still use the primary resources.
        int[] flowEnds;
        byte[] flowBytes;
        Encoding codec;

        long ReadFlows(Stream file,int origin,int records,long index,long declared,CancellationToken token) {
            if(index==0 || index==UInt32.MaxValue)return declared;
            long at=origin+index;
            if(index<=records || at>=offsets.Length-1 || offsets[at+1]-offsets[at]<20)
                throw new InvalidDataException();
            var b=new byte[12];
            Read(file,offsets[at],b,b.Length,token);
            long n=U32(b,8);
            if(!Tag(b,0,"FDST") || U32(b,4)!=12 || n==0 || n>(MaxMetadata-12)/8 ||
                n>(offsets[at+1]-offsets[at]-12)/8)throw new InvalidDataException();
            b=new byte[(int)n*8];
            Read(file,offsets[at]+12,b,b.Length,token);
            flowEnds=new int[(int)n];
            int end=0;
            for(int i=0;i<flowEnds.Length;i++) {
                long next=U32(b,i*8+4);
                if(U32(b,i*8)!=end || next<end || next>MaxMarkup)throw new InvalidDataException();
                flowEnds[i]=end=(int)next;
            }
            if(declared!=end && declared!=flowEnds[0])throw new InvalidDataException();
            return end;
        }

        // HUFF codes index a CDIC of literals and nested codes. Decode nested
        // phrases into the current output block and reuse the resulting spans
        // across the book. A busy symbol means a cyclic dictionary.
        sealed class Huff {
            struct Phrase {
                internal byte[] Data;
                internal int Start,Length;
            }
            readonly Phrase[] phrases;
            readonly byte[] table;
            readonly int prefixes,ranges;
            readonly CancellationToken token;

            internal Huff(MobiReader reader,Stream file,int origin,int records,byte[] h,CancellationToken token) {
                this.token=token;
                if(h.Length<120 || U32(h,20)<104)throw new InvalidDataException();
                long first=origin+U32(h,112),n=U32(h,116);
                var off=reader.offsets;
                if(first<=origin+records || n<2 || first+n>off.Length-1 ||
                    off[first+n]-off[first]>MaxMarkup)throw new InvalidDataException();
                long size=off[first+1]-off[first];
                if(size<24 || size>MaxMetadata)throw new InvalidDataException();
                table=new byte[(int)size];
                Read(file,off[first],table,table.Length,token);
                if(!Tag(table,0,"HUFF") || U32(table,4)!=24 ||
                    U32(table,8)<24 || U32(table,12)<24 || U32(table,8)>size-1024 || U32(table,12)>size-256)throw new InvalidDataException();
                prefixes=(int)U32(table,8);ranges=(int)U32(table,12);
                int bits=0,total=0;
                for(long i=first+1;i<first+n;i++) {
                    size=off[i+1]-off[i];
                    if(size<18 || size>MaxMetadata)throw new InvalidDataException();
                    var cd=new byte[(int)size];
                    Read(file,off[i],cd,cd.Length,token);
                    if(!Tag(cd,0,"CDIC") || U32(cd,4)!=16)throw new InvalidDataException();
                    if(phrases==null) {
                        long entries=U32(cd,8);
                        if(entries==0 || entries>MaxMarkup/32 || U32(cd,12)>15)throw new InvalidDataException();
                        bits=(int)U32(cd,12);
                        if(n!=2+((entries-1)>>bits))throw new InvalidDataException();
                        phrases=new Phrase[(int)entries];
                    }
                    if(U32(cd,8)!=phrases.Length || U32(cd,12)!=bits)throw new InvalidDataException();
                    int count=Math.Min(1<<bits,phrases.Length-total),after=16+2*count;
                    if(after>cd.Length)throw new InvalidDataException();
                    for(int p=16;p<16+count*2;p+=2) {
                        int start=16+U16(cd,p);
                        if(start<after || start>cd.Length-2)throw new InvalidDataException();
                        int value=U16(cd,start),len=value&32767;
                        after=start+2+len;
                        if(len==0 || after>cd.Length)throw new InvalidDataException();
                        phrases[total++]=new Phrase {Data=cd,Start=start+2,Length=value<32768?-len:len};
                    }
                }
            }

            internal int Decode(byte[] src,int start,int length,byte[] dest,int at,int stop,int depth) {
                token.ThrowIfCancellationRequested();
                if(depth>64)throw new InvalidDataException();
                int end=start+length,available=0;
                ulong window=0;
                while(start<end || available>0) {
                    while(available<32 && start<end) {
                        window=(window<<8)|src[start++];
                        available+=8;
                    }
                    uint code=available<32?(uint)(window<<(32-available)):(uint)(window>>(available-32));
                    uint prefix=(uint)U32(table,prefixes+(int)(code>>24)*4);
                    int bits=(int)(prefix&31);
                    if(bits==0)throw new InvalidDataException();
                    long last=prefix>>8;
                    if((prefix&128)==0) {
                        while(bits<=32 && (code>>(32-bits))<U32(table,ranges+8*(bits-1)))bits++;
                        if(bits>32)throw new InvalidDataException();
                        last=U32(table,ranges+8*(bits-1)+4);
                    }
                    if(bits>available) {
                        if(available>=8)throw new InvalidDataException();
                        break;
                    }
                    available-=bits;
                    long index=last-(code>>(32-bits));
                    if(index<0 || index>=phrases.Length)throw new InvalidDataException();
                    var phrase=phrases[index];
                    if(phrase.Length<0) {
                        phrases[index].Length=0;
                        int next=Decode(phrase.Data,phrase.Start,-phrase.Length,dest,at,stop,depth+1);
                        if(next==at)throw new InvalidDataException();
                        phrases[index]=new Phrase {Data=dest,Start=at,Length=next-at};
                        at=next;
                    } else {
                        if(phrase.Length==0 || phrase.Length>stop-at)throw new InvalidDataException();
                        Buffer.BlockCopy(phrase.Data,phrase.Start,dest,at,phrase.Length);
                        at+=phrase.Length;
                    }
                }
                return at;
            }
        }

        internal bool BackgroundOnly {get;private set;}

        // Read only linked, local single-background layouts. A stylesheet
        // may also contain arrows, pop-ups or hover states, so never enumerate
        // its embedded resources as pages. No scripts or external lookups.
        internal List<int> Kf8Order(Stream file,CancellationToken token,MobiBook book=null) {
            token.ThrowIfCancellationRequested();
            string markup=Html;
            if(Version!=8) {
                if(Boundary==0 || !IsComic)return null;
                int origin=Boundary;
                long length=offsets[origin+1]-offsets[origin];
                if(length<244 || offsets[origin]-offsets[origin-1]!=8)throw new InvalidDataException();
                var h=new byte[244];
                Read(file,offsets[origin-1],h,8,token);
                if(!Tag(h,0,"BOUNDARY"))throw new InvalidDataException();
                Read(file,offsets[origin],h,h.Length,token);
                if(!Tag(h,16,"MOBI") || U32(h,36)!=8 || U32(h,20)<228 || U32(h,20)>length-16)
                    throw new InvalidDataException();
                if(U16(h,12)!=0 || (U32(h,168)!=UInt32.MaxValue && U32(h,172)!=0 && U32(h,172)!=UInt32.MaxValue))
                    throw new MobiUnsupportedException(true);
                markup=DecodeText(file,origin,h,token);
            }
            try {
                var sections=flowBytes==null?null:new List<MobiBook.Section>();
                var direct=MobiBook.ReadOrder(markup,token,true,sections,book);
                if(direct==null || sections==null || sections.Count==0)return direct;
                BackgroundOnly=direct.Count==0;
                return BackgroundPages(markup,sections,direct,token);
            } catch(RegexMatchTimeoutException ex) {throw new InvalidDataException("KF8 styles",ex);}
            catch(DecoderFallbackException ex) {throw new InvalidDataException("KF8 styles",ex);}
            finally {flowBytes=null;}
        }

        static Regex Pattern(string expression) {
            return new Regex(expression,RegexOptions.CultureInvariant|RegexOptions.IgnoreCase,
                TimeSpan.FromSeconds(1));
        }
        // Some mixed KF8 books insert bare HTML separators. Never discard
        // styled bodies, unresolved resources or fragment placeholders.
        static readonly Regex EmptySection=Pattern(@"\A<html\s*>\s*<body\s*>\s*</body\s*>\s*</html\s*>\s*\z");
        static readonly Regex Tags=Pattern(@"<(html|body|div|link)\b([^<>]*)>");
        static readonly Regex Attributes=Pattern(@"\s(href|class|id)\s*=\s*[""']([^""']+)[""']");
        static readonly Regex Selector=Pattern(@"^(body|html|div)?([.#][\w-]+)?$");
        static readonly Regex Background=Pattern(@"(?:^|;)\s*background(?:-image)?\s*:\s*url\(\s*['""]?(kindle:embed:[0-9a-v]+)[?'"")\s]");
        static readonly Regex Comments=Pattern(@"(?s)/\*.*?\*/");
        static readonly Regex Ignored=Pattern(@"(?s)<!--.*?-->|<(script|style|title|nav)\b[^>]*>.*?</\1\s*>");
        static int Number(string link,string prefix) {
            if(!link.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))return -1;
            int value=0;
            for(int i=prefix.Length;i<link.Length && link[i]!='?';i++) {
                char c=Char.ToUpperInvariant(link[i]);
                int digit=c>='0'&&c<='9'?c-'0':c>='A'&&c<='V'?c-'A'+10:-1;
                if(digit<0 || value>Int32.MaxValue/32)return -1;
                value=value*32+digit;
            }
            return value;
        }

        Dictionary<string,int> ReadStyle(int flow,CancellationToken token) {
            var rules=new Dictionary<string,int>(StringComparer.Ordinal);
            int start=flowEnds[flow-1],length=flowEnds[flow]-start;
            string css=Comments.Replace(codec.GetString(flowBytes,start,length)," ");
            int at=0;
            while(at<css.Length) {
                token.ThrowIfCancellationRequested();
                int open=css.IndexOf('{',at);
                if(open<0)break;
                int close=css.IndexOf('}',open+1);
                if(close<0)throw new InvalidDataException();
                string key=css.Substring(at,open-at).Trim();
                at=close+1;
                if(key.Length==0 || !Selector.IsMatch(key))continue;
                string rule=css.Substring(open+1,close-open-1);
                var image=Background.Match(rule);
                if(!image.Success)continue;
                int id=Number(image.Groups[1].Value,"kindle:embed:");
                if(id<=0 || id>ImageCount || image.NextMatch().Success || rules.ContainsKey(key))
                    throw new InvalidDataException();
                rules.Add(key,id);
            }
            return rules;
        }

        List<int> BackgroundPages(string markup,List<MobiBook.Section> sections,List<int> direct,CancellationToken token) {
            var styles=new Dictionary<int,Dictionary<string,int>>();
            var pages=new List<int>();
            var keys=new HashSet<string>(StringComparer.Ordinal);
            var links=new HashSet<int>();
            long budget=MaxMarkup;
            int consumed=0;
            for(int i=0;i<sections.Count;i++) {
                token.ThrowIfCancellationRequested();
                var part=sections[i];
                var next=i+1<sections.Count?sections[i+1]:null;
                int stop=next==null?direct.Count:next.First;
                // Direct references have precedence within their own skeleton
                // only. Skip validated non-reading TOCs, never their neighbors.
                if(part.Index || stop>part.First)continue;
                while(consumed<part.First)pages.Add(direct[consumed++]);
                int end=next==null?markup.Length:next.Start;
                string section=markup.Substring(part.Start,end-part.Start);
                if(EmptySection.IsMatch(section))continue;
                PageSelectors(section,keys,links,token);
                int image=0;
                foreach(int flow in links) {
                    token.ThrowIfCancellationRequested();
                    Dictionary<string,int> rules;
                    if(!styles.TryGetValue(flow,out rules))styles[flow]=rules=ReadStyle(flow,token);
                    if((budget-=keys.Count)<0)throw new InvalidDataException();
                    foreach(string key in keys) {
                        int id;
                        if(!rules.TryGetValue(key,out id))continue;
                        if(image!=0 && id!=image)throw new InvalidDataException();
                        image=id;
                    }
                }
                if(image!=0) {
                    if(pages.Count>=ArchiveSource.MaxEntries)throw new InvalidDataException();
                    pages.Add(image);
                } else if(!part.Caption)throw new InvalidDataException();
                keys.Clear();links.Clear();
            }
            if(pages.Count==0)return direct;
            if(pages.Count+direct.Count-consumed>ArchiveSource.MaxEntries)throw new InvalidDataException();
            while(consumed<direct.Count)pages.Add(direct[consumed++]);
            return pages;
        }

        void PageSelectors(string markup,HashSet<string> keys,HashSet<int> links,CancellationToken token) {
            bool haveRoot=false;
            markup=Ignored.Replace(markup," ");
            for(Match tag=Tags.Match(markup);tag.Success;tag=tag.NextMatch()) {
                token.ThrowIfCancellationRequested();
                string name=tag.Groups[1].Value.ToLowerInvariant();
                if(name=="div") {
                    if(haveRoot)continue;
                    haveRoot=true;
                }
                if(name!="link")keys.Add(name);
                for(Match attr=Attributes.Match(tag.Groups[2].Value);attr.Success;attr=attr.NextMatch()) {
                    string key=attr.Groups[1].Value.ToLowerInvariant(),value=attr.Groups[2].Value;
                    if(name=="link") {
                        if(key!="href")continue;
                        int flow=Number(value,"kindle:flow:");
                        if(flow<=0 || flow>=flowEnds.Length)throw new InvalidDataException();
                        links.Add(flow);
                    } else if(key=="id" || key=="class") {
                        foreach(string v in value.Split((char[])null,StringSplitOptions.RemoveEmptyEntries)) {
                            string selector=(key=="id"?"#":".")+v;
                            keys.Add(selector);keys.Add(name+selector);
                        }
                    }
                }
            }
        }
    }
}
