using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;

namespace BlinkView {
    // MOBI6 stores one-based decimal recindex references. A simple KF8 image
    // book has kindle:embed links in its primary flow, including fragments
    // immediately after an empty XHTML skeleton. Never execute markup or
    // treat a resource table (which also contains thumbnails) as a page list.
    internal sealed class MobiBook {
        internal sealed class PictureRecord {
            internal long Start,Length;
            internal string Extension,FirstPath;
        }
        internal readonly List<PictureRecord> Pages=new List<PictureRecord>();

        internal byte[] SpreadSides;
        internal bool SpreadRtl;
        internal bool? ReadingRtl;
        internal bool HasOmittedText;

        static bool Empty(char c) {
            return Char.IsWhiteSpace(c)||c=='\uFEFF'||c=='\u200B'||c=='\0';
        }
        static bool At(string text,int pos,string value) {
            return pos<=text.Length-value.Length&&String.Compare(text,pos,value,0,value.Length,StringComparison.OrdinalIgnoreCase)==0;
        }
        static bool SpaceEntity(string text,ref int pos) {
            int semi=text.IndexOf(';',pos,Math.Min(text.Length-pos,12));
            if(semi<0)return false;
            string decoded=System.Net.WebUtility.HtmlDecode(text.Substring(pos,semi-pos+1));
            if(decoded.Length!=1||!Empty(decoded[0]))return false;
            pos=semi+1;
            return true;
        }
        static int Embed(string value) {
            const string prefix="kindle:embed:";
            if(value==null||!At(value,0,prefix))return 0;
            int id=0;
            for(int i=prefix.Length;i<value.Length&&value[i]!='?'&&value[i]!='#';i++) {
                char c=Char.ToUpperInvariant(value[i]);
                int digit=c>='0'&&c<='9'?c-'0':c>='A'&&c<='V'?c-'A'+10:-1;
                if(digit<0||id>65535/32)return 0;
                id=id*32+digit;
            }
            return id;
        }
        static int Reference(string text,int pos,int end,bool nav,bool body=false) {
            int record=0,embed=0;
            while(pos<end) {
                if(Empty(text[pos])||text[pos]=='/') {pos++;continue;}
                int start=pos++;
                while(pos<end&&!Empty(text[pos])&&text[pos]!='='&&text[pos]!='/')pos++;
                string attr=text.Substring(start,pos-start);
                while(pos<end&&Empty(text[pos]))pos++;
                if(pos==end||text[pos]!='=')continue;
                do {pos++;} while(pos<end&&Empty(text[pos]));
                if(pos==end)break;
                char quote=text[pos];
                bool quoted=quote=='\''||quote=='"';
                if(quoted)pos++;
                start=pos;
                while(pos<end&&(quoted?text[pos]!=quote:!Empty(text[pos])))pos++;
                string value=text.Substring(start,pos-start).TrimEnd('/');
                if(quoted)pos++;
                if(body) {
                    if(attr.Equals("id",StringComparison.OrdinalIgnoreCase)&&value=="calibre_generated_inline_toc")return 3;
                    continue;
                }
                if(nav) {
                    if(attr.Equals("type",StringComparison.OrdinalIgnoreCase)&&value=="toc")return 2;
                    if(attr.Equals("epub:type",StringComparison.OrdinalIgnoreCase)&&
                        (value=="toc"||value=="landmarks"||value=="page-list"))return 1;
                    continue;
                }
                if(attr.Equals("recindex",StringComparison.OrdinalIgnoreCase))
                    Int32.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out record);
                else if(attr.Equals("src",StringComparison.OrdinalIgnoreCase)||attr.Equals("href",StringComparison.OrdinalIgnoreCase)||
                        attr.Equals("xlink:href",StringComparison.OrdinalIgnoreCase))embed=Embed(value);
            }
            return record>0?record:embed;
        }
        static int TagEnd(string text,int pos,CancellationToken token) {
            char quote='\0';
            for(;pos<text.Length;pos++) {
                if((pos&4095)==0)token.ThrowIfCancellationRequested();
                char c=text[pos];
                if(quote!='\0') {if(c==quote)quote='\0';}
                else if(c=='\''||c=='"')quote=c;
                else if(c=='>')return pos;
            }
            throw new InvalidDataException();
        }
        static int SkipSpace(string text,int p) {
            while(p<text.Length&&Empty(text[p]))p++;
            return p;
        }
        // KF8 can put a navigation fragment *after* an empty XHTML skeleton.
        // Do not discard a whole chapter just because it has a matching id.
        static bool TryIndex(string text,int start,bool generated,CancellationToken token,out int next) {
            next=start;
            int p=SkipSpace(text,start);
            if(generated) {
                if(!At(text,p,"</body>"))return false;
                p=SkipSpace(text,p+7);
                if(!At(text,p,"</html>"))return false;
                p=SkipSpace(text,p+7);
                if(!At(text,p,"<h2"))return false;
            }
            int begin=p;
            // At most 2 Mi characters per navigation fragment. Oversized
            // or unrecognized TOCs keep the mixed-content rejection.
            int room=Math.Min(2*1024*1024,text.Length-p);
            string end=generated?"</ul>":"</nav>";
            int stop=text.IndexOf(end,p,room,StringComparison.OrdinalIgnoreCase);
            if(stop<0)return false;
            int after=stop+end.Length;
            if(generated)stop=after;
            bool list=false,heading=false,link=false,any=false,finished=false;
            int depth=0;
            try {
                var options=new System.Xml.XmlReaderSettings { XmlResolver=null,DtdProcessing=System.Xml.DtdProcessing.Prohibit,
                    ConformanceLevel=System.Xml.ConformanceLevel.Fragment };
                using(var reader=System.Xml.XmlReader.Create(new StringReader(text.Substring(begin,stop-begin)),options)) {
                    while(reader.Read()) {
                        token.ThrowIfCancellationRequested();
                        string name=reader.Name;
                        if(reader.NodeType==System.Xml.XmlNodeType.Element) {
                            if(finished||reader.IsEmptyElement||link||heading)return false;
                            if(name=="h2"||name=="h1") {
                                if(list||reader.Depth!=0)return false;
                                heading=true;
                            } else if(name=="ul"||name=="ol") {
                                if(depth==0&&reader.Depth!=0)return false;
                                list=true;depth++;
                            } else if(name=="li") {
                                if(depth==0)return false;
                            } else if(name=="a") {
                                string href=reader.GetAttribute("href");
                                if(depth==0||href==null||!At(href,0,"kindle:pos:fid:"))return false;
                                link=any=true;
                            } else return false;
                        } else if(reader.NodeType==System.Xml.XmlNodeType.EndElement) {
                            if(name=="h1"||name=="h2")heading=false;
                            if(name=="a")link=false;
                            if((name=="ul"||name=="ol")&&--depth==0)finished=true;
                        } else if(reader.NodeType!=System.Xml.XmlNodeType.Whitespace&&
                            !(reader.NodeType==System.Xml.XmlNodeType.Text&&(heading||link)))return false;
                    }
                }
            } catch(System.Xml.XmlException) {return false;}
            if(!any||!finished)return false;
            next=after;
            return true;
        }
        // A KF8 skeleton may close before its image fragment. Use the next
        // <html> as the boundary, retaining the exact run of direct references.
        internal sealed class Section {
            internal int Start,First;
            internal bool Index,Caption;
        }
        internal static List<int> ReadOrder(string text,CancellationToken token,bool kf8=false,List<Section> sections=null,MobiBook book=null) {
            var order=new List<int>();
            int pos=0,captionLength=0;
            string hidden=null,caption=null;
            bool unresolved=false;
            while(pos<text.Length) {
                token.ThrowIfCancellationRequested();
                if(Empty(text[pos])) {pos++;continue;}
                if(text[pos]!='<') {
                    if(hidden!=null){pos++;continue;}
                    if(text[pos]=='&'&&SpaceEntity(text,ref pos))continue;
                    // Bound explicitly marked headings/captions per document.
                    // Even a single ordinary prose character still rejects a novel.
                    if(caption==null || ++captionLength>160)return null;
                    book.HasOmittedText=true;
                    if(sections!=null&&sections.Count!=0)sections[sections.Count-1].Caption=true;
                    pos++;continue;
                }
                if(At(text,pos,"<!--")) {
                    int close=text.IndexOf("-->",pos+4,StringComparison.Ordinal);
                    if(close<0)throw new InvalidDataException();
                    pos=close+3;continue;
                }
                int end=TagEnd(text,pos+1,token);
                int start=++pos;
                bool closing=start<end&&text[start]=='/';
                if(closing)start++;
                int attrs=start;
                while(attrs<end&&!Empty(text[attrs])&&text[attrs]!='/')attrs++;
                pos=end+1;
                if(attrs-start>64)continue;
                string name=text.Substring(start,attrs-start).ToLowerInvariant();
                if(hidden!=null) {
                    if(closing&&name==hidden)hidden=null;
                    continue;
                }
                bool picture=name=="img"||name=="image"||name=="svg:image";
                if(caption!=null&&!picture) {
                    if(closing&&name==caption)caption=null;
                    else if(name!="span"&&name!="em"&&name!="b"&&name!="strong"&&name!="i"&&name!="br"&&name!="svg")return null;
                    continue;
                }
                if(closing)continue;
                if(name=="html" || name=="mbp:pagebreak")captionLength=0;
                if(book!=null && (name=="figcaption" || name.Length==2 && name[0]=='h' && name[1]>='1' && name[1]<='6')) {
                    if(text[end-1]!='/')caption=name;
                    continue;
                }
                if(sections!=null&&name=="html") {
                    if(sections.Count>=ArchiveSource.MaxEntries)throw new InvalidDataException();
                    sections.Add(new Section {Start=start-1,First=order.Count});
                }
                int nav=name=="nav"?Reference(text,attrs,end,true):
                    kf8&&name=="body"?Reference(text,attrs,end,false,true):0;
                if(kf8&&nav>=2) {
                    // Stop at the first ambiguous fragment, never rescan
                    // the remainder for a series of fake or nested markers.
                    if(!TryIndex(text,pos,nav==3,token,out pos))return null;
                    if(sections!=null&&sections.Count!=0)sections[sections.Count-1].Index=true;
                    continue;
                }
                if(name=="head"||name=="title"||name=="style"||name=="script"||name=="guide"||
                    nav==1) {
                    if(text[end-1]!='/')hidden=name;
                    continue;
                }
                if(!picture)continue;
                int image=Reference(text,attrs,end,false);
                if(image<=0)unresolved=true;
                else order.Add(image);
                if(order.Count>ArchiveSource.MaxEntries)throw new InvalidDataException();
            }
            if(caption!=null)return null;
            if(unresolved||hidden!=null)throw new InvalidDataException();
            return order;
        }
        static string Inspect(Stream file,long offset,long length,byte[] b) {
            if(offset<0||length<10||length>ArchiveSource.MaxEntryBytes||offset>file.Length-length)
                throw new InvalidDataException();
            file.Position=offset;
            int need=(int)Math.Min(b.Length,length);
            for(int read=0;read<need;) {
                int n=file.Read(b,read,need-read);
                if(n==0)throw new EndOfStreamException();
                read+=n;
            }
            if(b[0]==255&&b[1]==216&&b[2]==255)return ".jpg";
            if(b[0]==137&&b[1]=='P'&&b[2]=='N'&&b[3]=='G'&&b[4]==13&&b[5]==10&&b[6]==26&&b[7]==10)return ".png";
            if(b[0]=='G'&&b[1]=='I'&&b[2]=='F'&&b[3]=='8'&&(b[4]=='7'||b[4]=='9')&&b[5]=='a')return ".gif";
            if(b[0]=='B'&&b[1]=='M')return ".bmp";
            if(need>=12&&b[0]=='R'&&b[1]=='I'&&b[2]=='F'&&b[3]=='F'&&b[8]=='W'&&b[9]=='E'&&b[10]=='B'&&b[11]=='P')return ".webp";
            throw new InvalidDataException();
        }
        internal static MobiBook Open(Stream file,CancellationToken token) {
            var document=MobiReader.Open(file,token);
            var book=new MobiBook();
            var order=document.Version==8?document.Kf8Order(file,token,book):ReadOrder(document.Html,token,book:book);
            // A text-bearing compatibility edition is not a picture book.
            if(document.Version!=8&&order!=null&&order.Count==0)order=document.Kf8Order(file,token,book);
            if(order==null||order.Count==0)return book;
            var spine=MobiSpine.Read(file,document,order,token);
            book.ReadingRtl=spine!=null&&spine.Direction.HasValue?spine.Direction:document.RightToLeft;
            int last=order[order.Count-1];
            if(spine!=null&&spine.TrailingPad&&order.Count>1&&
                MobiCover.IsWhite(file,document.Offset(last),document.Size(last),token)) {
                spine.Sides.RemoveAt(order.Count-1);
                order.RemoveAt(order.Count-1);
            }
            // The fixed-layout background flow already describes complete pages.
            int cover=document.BackgroundOnly?0:document.Cover;
            if(cover>0&&!order.Contains(cover)&&!MobiCover.Same(file,document.Offset(cover),document.Size(cover),
                document.Offset(order[0]),document.Size(order[0]),token)) {
                order.Insert(0,cover);
                if(spine!=null)spine.Sides.Insert(0,3);
            }
            if(spine!=null&&spine.Sides.Exists(x=>x==1||x==2)) {
                book.SpreadSides=spine.Sides.ToArray();
                book.SpreadRtl=book.ReadingRtl.GetValueOrDefault();
            }
            if(order.Count>ArchiveSource.MaxEntries)throw new InvalidDataException();
            var records=new Dictionary<int,PictureRecord>();
            var signature=new byte[12];
            foreach(int number in order) {
                token.ThrowIfCancellationRequested();
                PictureRecord item;
                if(!records.TryGetValue(number,out item)) {
                    long offset=document.Offset(number),length=document.Size(number);
                    string ext=Inspect(file,offset,length,signature);
                    item=new PictureRecord {Start=offset,Length=length,Extension=ext,
                        FirstPath=(book.Pages.Count+1).ToString("D6",CultureInfo.InvariantCulture)+ext};
                    records.Add(number,item);
                }
                book.Pages.Add(item);
            }
            return book;
        }
    }

    static partial class ArchiveSource {
        static void CheckMobi(FileStream file,string id) {
            var stamp=FileStamp.FromHandle(file.SafeFileHandle);
            if(stamp==null||stamp.SessionIdentity()!=id)throw new IOException("MOBI");
        }
        static IOException UnsupportedMobi(string path,Exception ex) {
            return new IOException(BookFormats.IsAzw3(path)?
                I18n.T("此 AZW3 的格式或壓縮方式不受支援。"):I18n.T("此 MOBI 的格式或壓縮方式不受支援。"),ex);
        }
        static Catalog LoadMobi(VolumeSet vols,string id) {
            var c=new Catalog {VolumeStamp=id,Identity=Guid.NewGuid().ToString("N")};
            try {
                using(var file=Open(vols.Primary)) {
                    CheckMobi(file,id);
                    c.Mobi=MobiBook.Open(file,ArchiveScope.Token);
                }
            } catch(MobiUnsupportedException ex) {
                if(!ex.Encrypted)throw UnsupportedMobi(vols.Primary,ex);
                throw new IOException(BookFormats.IsAzw3(vols.Primary)?
                    I18n.T("此 AZW3 已加密，無法開啟。"):I18n.T("此 MOBI 已加密，無法開啟。"),ex);
            } catch(InvalidDataException ex) {
                throw UnsupportedMobi(vols.Primary,ex);
            } catch(EndOfStreamException ex) {
                throw UnsupportedMobi(vols.Primary,ex);
            }
            c.Partial=c.Mobi.Pages.Count==0;
            for(int i=0;i<c.Mobi.Pages.Count;i++) {
                ArchiveScope.Token.ThrowIfCancellationRequested();
                var item=c.Mobi.Pages[i];
                string name=(i+1).ToString("D6",CultureInfo.InvariantCulture)+item.Extension;
                c.Items.Add(new Meta {Name=name,Frame=i,Virtual=true,Size=item.Length});
            }
            return c;
        }
        static Lease ReadMobiPage(string primary,Catalog c,Meta meta) {
            var item=c.Mobi.Pages[meta.Frame];
            string key=Key(c.Identity,item.FirstPath);
            var ready=Cached(key);
            if(ready!=null)return ready;
            using(var file=Open(primary)) {
                CheckMobi(file,c.VolumeStamp);
                Store(c,item.FirstPath,item.Length,0,()=>new BookRangeStream(file,item.Start,item.Length),false,false,null);
            }
            var loan=Cached(key);
            if(loan==null)throw new IOException("解壓暫存已被回收，請重試。");
            return loan;
        }
    }
}
