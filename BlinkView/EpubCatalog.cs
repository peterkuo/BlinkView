using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml;
using System.Xml.Linq;
using SharpCompress.Archives;

namespace BlinkView {
    static class EpubCatalog {
        const int MaxXmlBytes = 2 * 1024 * 1024;
        const int MaxBookXmlBytes = 64 * 1024 * 1024;
        static readonly XName XlinkHref = XName.Get("href", "http://www.w3.org/1999/xlink");
        static readonly XName EpubType = XName.Get("type", "http://www.idpf.org/2007/ops");

        public sealed class Book {
            public bool RightToLeft;
            public bool Partial,HasOmittedText,DirectionKnown;
            public Page[] Pages;
            internal byte[] SpreadSides; // null or one per page: 0 unspecified, 1 left, 2 right, 3 center
            internal bool SpreadRtl;
        }
        public sealed class Page {
            public string Image,Document,Chapter;
            public bool ChapterStart;
            public int Width,Height;
            public Part[] Parts;
        }
        public sealed class Part {
            public string Image;
            public int X,Y,Width,Height;
        }

        // Bound untrusted metadata separately from pixels. A bad optional
        // stylesheet or TOC must not replace a valid spine with filename order.
        sealed class Reader {
            public Dictionary<string,IArchiveEntry> Documents;
            public CancellationToken Token;
            public bool Partial,ReplacedCover,HasOmittedText;
            public string Cover;
            int remaining=MaxBookXmlBytes;
            readonly Dictionary<string,Dictionary<string,string>> sheets=new Dictionary<string,Dictionary<string,string>>(StringComparer.Ordinal);

            // Peek only for tiles, density alternatives or ambiguous backgrounds.
            // Header reads share the book metadata allowance, never a page decode.
            readonly Dictionary<string,Int32Rect> sizes=new Dictionary<string,Int32Rect>(StringComparer.Ordinal);
            byte[] header;
            public Int32Rect Size(string name) {
                Int32Rect size;
                if(!sizes.TryGetValue(name,out size)) {
                    size=Dimensions(name);
                    sizes.Add(name,size);
                }
                return size;
            }
            public bool CheckTiles(Page page) {
                int cw=0,ch=0;
                foreach(var part in page.Parts) {
                    Token.ThrowIfCancellationRequested();
                    Int32Rect size=Size(part.Image);
                    if(!CheckScale(page,part,size.Width,size.Height,ref cw,ref ch))return false;
                }
                return true;
            }
            Int32Rect Dimensions(string image) {
                IArchiveEntry entry;
                if(!Documents.TryGetValue(image,out entry) || entry.IsEncrypted || entry.Size<=0 || remaining<=0)return new Int32Rect();
                if(header==null)header=new byte[128*1024];
                try {
                    using(var stream=entry.OpenEntryStream()) {
                        int limit=(int)Math.Min(entry.Size,Math.Min(header.Length,remaining));
                        int n=0;
                        Func<int,bool> ensure=end=>{
                            if(end>limit)return false;
                            while(n<end) {
                                Token.ThrowIfCancellationRequested();
                                int got=stream.Read(header,n,end-n);
                                if(got<=0)return false;
                                remaining-=got;
                                n+=got;
                            }
                            return true;
                        };
                        if(!ensure(26))return new Int32Rect();
                        if(header[0]==0x89 && header[1]=='P' && header[2]=='N' && header[3]=='G') {
                            int w=Big32(16),h=Big32(20);
                            if(FitsCanvas(w,h))return new Int32Rect(0,0,w,h);
                        } else if(header[0]=='B' && header[1]=='M' && BitConverter.ToInt32(header,14)>=40) {
                            int w=BitConverter.ToInt32(header,18),h=BitConverter.ToInt32(header,22);
                            if(FitsCanvas(w,h))return new Int32Rect(0,0,w,h);
                        } else if(header[0]==255 && header[1]==216) {
                            for(int p=2;ensure(p+4) && header[p]==255;) {
                                int marker=header[p+1],length=Big16(p+2);
                                if(marker==218 || marker==217 || length<2)break;
                                if(marker>=192 && marker<=194 && length>=8 && ensure(p+9))
                                    return new Int32Rect(0,0,Big16(p+7),Big16(p+5));
                                p+=length+2;
                            }
                        }
                    }
                } catch(IOException) {} catch(InvalidDataException) {} catch(NotSupportedException) {}
                return new Int32Rect();
            }
            int Big16(int p) {return (header[p]<<8)|header[p+1];}
            int Big32(int p) {return (Big16(p)<<16)|Big16(p+2);}

            sealed class BoundedReadStream : Stream {
                readonly Stream inner;
                long left;
                public BoundedReadStream(Stream inner,long limit) {this.inner=inner;this.left=limit;}
                public override bool CanRead {get{return true;}}
                public override bool CanSeek {get{return false;}}
                public override bool CanWrite {get{return false;}}
                public override long Length {get{throw new NotSupportedException();}}
                public override long Position {get{throw new NotSupportedException();}set{throw new NotSupportedException();}}
                public override void Flush() {}
                public override int Read(byte[] buffer,int offset,int count) {
                    if(count<=0)return 0;
                    int ask=(int)Math.Min((long)count,left+1);
                    int n=inner.Read(buffer,offset,ask);
                    if(n>left)throw new InvalidDataException("EPUB entry exceeded declared size.");
                    left-=n;
                    return n;
                }
                public override long Seek(long offset,SeekOrigin origin) {throw new NotSupportedException();}
                public override void SetLength(long value) {throw new NotSupportedException();}
                public override void Write(byte[] buffer,int offset,int count) {throw new NotSupportedException();}
                protected override void Dispose(bool disposing) {
                    if(disposing)inner.Dispose();
                    base.Dispose(disposing);
                }
            }

            Stream Open(string name) {
                Token.ThrowIfCancellationRequested();
                IArchiveEntry entry;
                if(name==null || !Documents.TryGetValue(name,out entry) || entry.IsEncrypted ||
                    entry.Size<=0 || entry.Size>MaxXmlBytes || entry.Size>remaining)
                    throw new InvalidDataException("Missing or unreadable EPUB document.");
                remaining-=(int)entry.Size;
                return new BoundedReadStream(entry.OpenEntryStream(),entry.Size);
            }
            public XElement Xml(string path) {
                var settings=new XmlReaderSettings {DtdProcessing=DtdProcessing.Ignore, XmlResolver=null, MaxCharactersInDocument=MaxXmlBytes};
                using(var stream=Open(path))
                using(var reader=XmlReader.Create(stream,settings))
                    return XDocument.Load(reader).Root;
            }
            public XElement OptionalXml(string path) {
                try { return Xml(path); }
                catch(XmlException) { return null; }
                catch(IOException) { return null; }
                catch(InvalidDataException) { return null; }
            }
            public Dictionary<string,string> Sheet(string path) {
                Dictionary<string,string> sheet;
                if(!sheets.TryGetValue(path,out sheet)) {
                    sheet=new Dictionary<string,string>(StringComparer.Ordinal);
                    sheets.Add(path,sheet);
                    try {
                        using(var stream=Open(path))
                        using(var reader=new StreamReader(stream)) {
                            int n=(int)Documents[path].Size;
                            char[] css=new char[n+1];
                            int length=reader.ReadBlock(css,0,css.Length);
                            if(length<=n)AddRules(sheet,path,new string(css,0,length));
                        }
                    } catch(IOException) {} catch(InvalidDataException) {}
                }
                return sheet;
            }
        }

        // Null selects natural archive order. A valid book with body text
        // or no readable local pages stays empty, hiding unrelated artwork.
        public static Book ReadBook(Dictionary<string,IArchiveEntry> documents,ISet<string> images,CancellationToken token) {
            token.ThrowIfCancellationRequested();
            var read=new Reader {Documents=documents,Token=token};
            string opf;
            if(documents.ContainsKey("META-INF/container.xml")) {
                var rootfile=read.Xml("META-INF/container.xml").Descendants().FirstOrDefault(x=>x.Name.LocalName=="rootfile");
                opf=rootfile==null ? null : Resolve(null,(string)rootfile.Attribute("full-path"));
            } else {
                var candidates=documents.Keys.Where(p=>p.EndsWith(".opf",StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
                opf=candidates.Length==1 ? candidates[0] : null;
            }
            if(opf==null)return null;
            var package=read.Xml(opf);
            XNamespace ns=package.Name.Namespace;
            var manifest=package.Element(ns+"manifest");
            var spine=package.Element(ns+"spine");
            if(manifest==null || spine==null)return null;
            string direction=(string)spine.Attribute("page-progression-direction");
            bool mapped=direction==null || direction=="default" || direction=="ltr" || direction=="rtl";
            var sides=new List<byte>();
            var resources=new Dictionary<string,XElement>(StringComparer.Ordinal);
            string cover=null,nav=null;
            string oldCover=package.Elements(ns+"metadata").Elements(ns+"meta")
                .Where(e=>(string)e.Attribute("name")=="cover").Select(e=>(string)e.Attribute("content")).FirstOrDefault();
            foreach(var item in manifest.Elements(ns+"item")) {
                string id=(string)item.Attribute("id");
                if(String.IsNullOrEmpty(id) || resources.ContainsKey(id)) {mapped=false; continue;}
                resources.Add(id,item);
                if(Has(item,"properties","nav"))nav=Resolve(opf,(string)item.Attribute("href"));
                if(Has(item,"properties","cover-image") || (cover==null && id==oldCover))cover=Resolve(opf,(string)item.Attribute("href"));
            }

            read.Cover=cover;
            var pages=new List<Page>();
            foreach(var itemref in spine.Elements(ns+"itemref")) {
                token.ThrowIfCancellationRequested();
                if((string)itemref.Attribute("linear")=="no") {mapped=false; continue;}
                XElement item;
                if(!resources.TryGetValue((string)itemref.Attribute("idref")??"",out item)) {read.Partial=true; continue;}
                if(Has(item,"properties","nav")) {mapped=false; continue;}
                string path=Resolve(opf,(string)item.Attribute("href"));
                if(path==null || !documents.ContainsKey(path)) {read.Partial=true; continue;}
                int start=pages.Count;
                if(images.Contains(path)) {
                    pages.Add(new Page {Document=path,Image=path});
                } else {
                    var document=read.Xml(path);
                    var body=document.Name.LocalName=="svg" ? document :
                        document.Elements().FirstOrDefault(x=>x.Name.LocalName=="body");
                    if(body==null)return null;
                    var found=Scan(read,document,body,path,images);
                    if(found==null)return new Book {Pages=new Page[0]};
                    pages.AddRange(found);
                }
                if(pages.Count>ArchiveSource.MaxEntries)return null;
                // Check each itemref separately. An empty page plus a two-image
                // page can leave the total count unchanged but shift the hints.
                if(mapped) {
                    int side=SpreadSide((string)itemref.Attribute("properties"));
                    if(pages.Count!=start+1 || side<0)mapped=false;
                    else sides.Add((byte)side);
                }
            }
            if(pages.Count==0)return new Book {Pages=new Page[0],Partial=read.Partial};
            if(cover!=null && !images.Contains(cover) && !documents.ContainsKey(cover))read.Partial=true;
            if(cover!=null && !read.ReplacedCover && images.Contains(cover) && !pages.Any(p=>p.Image==cover ||
                (p.Parts!=null && p.Parts.Any(t=>t.Image==cover))))
                pages.Insert(0,new Page {Document=cover,Image=cover});

            XElement toc;
            if(nav==null && resources.TryGetValue((string)spine.Attribute("toc")??"",out toc))
                nav=Resolve(opf,(string)toc.Attribute("href"));
            if(nav!=null)ApplyChapters(read,nav,pages);
            var book=new Book {RightToLeft=direction=="rtl",DirectionKnown=direction=="rtl" || direction=="ltr",
                Pages=pages.ToArray(),Partial=read.Partial,HasOmittedText=read.HasOmittedText};
            // An out-of-spine cover was inserted above if the counts differ.
            if(!read.Partial && mapped && sides.Count==pages.Count && sides.Any(s=>s!=0)) {
                book.SpreadSides=sides.ToArray();
                book.SpreadRtl=book.RightToLeft;
            }
            return book;
        }

        static int SpreadSide(string properties) {
            if(String.IsNullOrEmpty(properties))return 0;
            int side=0;
            foreach(string property in properties.Split((char[])null,StringSplitOptions.RemoveEmptyEntries)) {
                int next;
                switch(property) {
                    case "page-spread-left": case "rendition:page-spread-left": next=1; break;
                    case "page-spread-right": case "rendition:page-spread-right": next=2; break;
                    case "page-spread-center": case "rendition:page-spread-center": next=3; break;
                    default:
                        if(property.StartsWith("page-spread-",StringComparison.Ordinal) ||
                            property.StartsWith("rendition:page-spread-",StringComparison.Ordinal))return -1;
                        continue;
                }
                if(side!=0 && side!=next)return -1;
                side=next;
            }
            return side;
        }

        static bool Has(XElement element,XName name,string value) {
            string s=(string)element.Attribute(name);
            return s!=null && s.Split((char[])null,StringSplitOptions.RemoveEmptyEntries).Contains(value);
        }

        static void ApplyChapters(Reader reader,string nav,List<Page> pages) {
            var toc=reader.OptionalXml(nav);
            if(toc==null)return;
            var titles=new Dictionary<string,string>(StringComparer.Ordinal);
            foreach(var node in toc.Descendants()) {
                reader.Token.ThrowIfCancellationRequested();
                string href,title;
                if(node.Name.LocalName=="a") {
                    if(!node.Ancestors().Any(a=>a.Name.LocalName=="nav" && (Has(a,EpubType,"toc") || Has(a,"role","doc-toc"))))continue;
                    href=(string)node.Attribute("href");
                    title=node.Value;
                } else if(node.Name.LocalName=="navPoint") {
                    var src=node.Element(node.Name.Namespace+"content");
                    var label=node.Element(node.Name.Namespace+"navLabel");
                    if(src==null || label==null)continue;
                    href=(string)src.Attribute("src");
                    title=label.Value;
                } else continue;
                string doc=Resolve(nav,href);
                if(doc==null || titles.ContainsKey(doc))continue;
                string safe=new string(title.Where(c=>!Char.IsControl(c)).Take(256).ToArray()).Trim();
                if(safe.Length!=0)titles.Add(doc,safe);
            }
            string current=null;
            foreach(var page in pages) {
                string next;
                // Navigation is document-based. A repeated spine item and the
                // remaining pictures in one XHTML section are not new chapters.
                if(titles.TryGetValue(page.Document,out next)) {
                    titles.Remove(page.Document);
                    current=next;
                    page.ChapterStart=true;
                }
                page.Chapter=current;
            }
        }

        // A local srcset explicitly associates another rendition with this
        // image. Never guess a replacement from resource names or file sizes.
        static string HigherDensity(Reader reader,string path,string srcset,string source,ISet<string> images) {
            if(String.IsNullOrWhiteSpace(srcset) || srcset.IndexOf("data:",StringComparison.OrdinalIgnoreCase)>=0)return source;
            Int32Rect original=reader.Size(source);
            if(original.IsEmpty)return source;
            int width=original.Width;
            string best=source;
            foreach(string candidate in srcset.Split(',')) {
                reader.Token.ThrowIfCancellationRequested();
                string[] fields=candidate.Split((char[])null,StringSplitOptions.RemoveEmptyEntries);
                if(fields.Length!=2)continue;
                string unit=fields[1];
                char kind=unit[unit.Length-1];
                double value;
                if((kind!='x' && kind!='w') || !Double.TryParse(unit.Substring(0,unit.Length-1),
                    NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out value) ||
                    value<=(kind=='x'?1:width))continue;
                string image=Resolve(path,fields[0]);
                if(image==null || !images.Contains(image))continue;
                Int32Rect next=reader.Size(image);
                if(next.Width<=width || !FitsCanvas(next.Width,next.Height) || (kind=='w' && value!=next.Width)
                    || (long)next.Width*original.Height!=(long)next.Height*original.Width)continue;
                width=next.Width;
                best=image;
            }
            if(best!=source && source==reader.Cover)reader.ReplacedCover=true;
            return best;
        }

        // A lone large background may be the whole page with an overlaid
        // navigation icon. Keep normal foreground precedence unless every
        // foreground element fits within a quarter of both page dimensions.
        static bool IsArtwork(Reader reader,KeyValuePair<XElement,string> background,
            List<KeyValuePair<XElement,string>> foreground) {
            switch(background.Key.Name.LocalName) {
                case "body":case "div":case "section":case "main":case "article":break;
                default:return false;
            }
            Int32Rect page=reader.Size(background.Value);
            if(page.IsEmpty)return false;
            foreach(var pair in foreground) {
                reader.Token.ThrowIfCancellationRequested();
                if(pair.Value==background.Value)return false;
                int w=Units(Prop(pair.Key,"width")),h=Units(Prop(pair.Key,"height"));
                if(w<=0||h<=0) {
                    var size=reader.Size(pair.Value);
                    w=size.Width;
                    h=size.Height;
                }
                if(w<=0 || h<=0 || w>page.Width/4 || h>page.Height/4)return false;
            }
            return true;
        }

        // Limit omitted content to explicitly labelled short headings and
        // captions per spine document. Unknown prose still rejects the book.
        static bool IsCaption(XText text) {
            foreach(var parent in text.Ancestors()) {
                switch(parent.Name.LocalName) {
                    case "h1":case "h2":case "h3":case "h4":case "h5":case "h6":
                    case "figcaption":return true;
                }
            }
            return false;
        }

        static Page[] Scan(Reader reader,XElement document,XElement body,string path,ISet<string> images) {
            var found=new List<KeyValuePair<XElement,string>>();
            int remainingCaption=160;
            foreach(var node in ContentNodes(body)) {
                reader.Token.ThrowIfCancellationRequested();
                var text=node as XText;
                if(text!=null && !String.IsNullOrWhiteSpace(text.Value)) {
                    remainingCaption-=text.Value.Trim().Length;
                    if(remainingCaption<0 || !IsCaption(text))return null;
                    reader.HasOmittedText=true;
                    continue;
                }
                var element=node as XElement;
                if(element==null)continue;
                string link;
                if(element.Name.LocalName=="img")link=(string)element.Attribute("src");
                else if(element.Name.LocalName=="image")link=(string)(element.Attribute("href")??element.Attribute(XlinkHref));
                else continue;
                string image=Resolve(path,link);
                if(image==null || !images.Contains(image)) {reader.Partial=true; continue;}
                if(element.Name.LocalName=="img")image=HigherDensity(reader,path,(string)element.Attribute("srcset"),image,images);
                found.Add(new KeyValuePair<XElement,string>(element,image));
            }
            var backgrounds=new List<KeyValuePair<XElement,string>>();
            FindBackgrounds(reader,document,body,path,images,backgrounds);
            if(found.Count==0)found=backgrounds;
            if(found.Count>1) {
                Page mosaic=TryLayout(found);
                if(mosaic!=null && reader.CheckTiles(mosaic)) {
                    mosaic.Document=path;
                    return new[]{mosaic};
                }
            }
            if(found!=backgrounds && backgrounds.Count==1 && IsArtwork(reader,backgrounds[0],found))found=backgrounds;
            return found.Select(pair=>new Page {Document=path,Image=pair.Value}).ToArray();
        }
        static IEnumerable<XNode> ContentNodes(XElement root) {
            XNode node=root.FirstNode;
            while(node!=null) {
                var element=node as XElement;
                if(element!=null) {
                    string name=element.Name.LocalName;
                    if(name!="style" && name!="script" && name!="title" && name!="desc" && name!="metadata" && name!="nav" &&
                       name!="defs" && element.Attribute("hidden")==null && Prop(element,"display")!="none" &&
                       !Has(element,EpubType,"pagebreak") &&
                       !Has(element,"role","doc-pagebreak") && !Has(element,EpubType,"toc")) {
                        yield return node;
                        if(element.FirstNode!=null) {
                            node=element.FirstNode;
                            continue;
                        }
                    }
                } else yield return node;
                while(node!=root && node.NextNode==null)node=node.Parent;
                node=node==root ? null : node.NextNode;
            }
        }

        // Simple background-image pages only. No imports or URLs outside the book.
        static readonly Regex Background=new Regex(@"(?:^|;)\s*background(?:-image)?\s*:[^;]*?\burl\(\s*(?:'([^']*)'|""([^""]*)""|([^)]*))\s*\)",
            RegexOptions.CultureInvariant|RegexOptions.IgnoreCase,TimeSpan.FromMilliseconds(100));
        static string BackgroundPath(string path,string style) {
            if(String.IsNullOrEmpty(style))return null;
            try {
                Match match=Background.Match(style);
                if(match.Success)for(int i=1;i<match.Groups.Count;i++)
                    if(match.Groups[i].Success)return Resolve(path,match.Groups[i].Value);
            } catch(RegexMatchTimeoutException) {}
            return null;
        }
        static void AddRules(Dictionary<string,string> rules,string path,string css) {
            int offset=0;
            while(offset<css.Length) {
                int open=css.IndexOf('{',offset);
                if(open<0)return;
                int end=css.IndexOf('}',open+1);
                if(end<0)return;
                string image=BackgroundPath(path,css.Substring(open+1,end-open-1));
                if(image!=null) {
                    foreach(string raw in css.Substring(offset,open-offset).Split(',')) {
                        string name=raw.Trim();
                        if(name.Length>0 && name.Length<=256 && name.All(c=>Char.IsLetterOrDigit(c) || c=='.' || c=='#' || c=='_' || c=='-'))
                            rules[name]=image;
                    }
                }
                offset=end+1;
            }
        }
        static void FindBackgrounds(Reader reader,XElement document,XElement body,string path,ISet<string> images,List<KeyValuePair<XElement,string>> found) {
            var rules=new Dictionary<string,string>(StringComparer.Ordinal);
            foreach(var e in document.Descendants()) {
                reader.Token.ThrowIfCancellationRequested();
                if(e.Name.LocalName=="style")AddRules(rules,path,e.Value);
                if(e.Name.LocalName!="link" || !Has(e,"rel","stylesheet"))continue;
                string sheet=Resolve(path,(string)e.Attribute("href"));
                if(sheet!=null)foreach(var pair in reader.Sheet(sheet))rules[pair.Key]=pair.Value;
            }
            foreach(var e in new[]{body}.Concat(ContentNodes(body).OfType<XElement>())) {
                reader.Token.ThrowIfCancellationRequested();
                string image=BackgroundPath(path,(string)e.Attribute("style"))??Resolve(path,(string)e.Attribute("background"));
                if(image==null && rules.Count>0) {
                    string name=e.Name.LocalName;
                    string id=(string)e.Attribute("id");
                    if(id!=null && !rules.TryGetValue("#"+id,out image))rules.TryGetValue(name+"#"+id,out image);
                    string cls=(string)e.Attribute("class");
                    if(image==null && cls!=null)
                        foreach(string key in cls.Split((char[])null,StringSplitOptions.RemoveEmptyEntries))
                            if(rules.TryGetValue("."+key,out image) || rules.TryGetValue(name+"."+key,out image))break;
                    if(image==null)rules.TryGetValue(name,out image);
                }
                if(image==null)continue;
                if(images.Contains(image))found.Add(new KeyValuePair<XElement,string>(e,image));
                else reader.Partial=true;
            }
        }

        static int Units(string value) {
            if(String.IsNullOrWhiteSpace(value))return -1;
            value=value.Trim();
            if(value.EndsWith("px",StringComparison.OrdinalIgnoreCase))value=value.Substring(0,value.Length-2);
            double n;
            return Double.TryParse(value,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out n) &&
                n>=0 && n<=Int32.MaxValue && n==Math.Floor(n) ? (int)n : -1;
        }
        static string Prop(XElement e,string name) {
            var style=(string)e.Attribute("style");
            if(style!=null) {
                foreach(string entry in style.Split(';')) {
                    int sep=entry.IndexOf(':');
                    if(sep>0 && String.Equals(entry.Substring(0,sep).Trim(),name,StringComparison.OrdinalIgnoreCase))
                        return entry.Substring(sep+1).Trim();
                }
            }
            return (string)e.Attribute(name);
        }
        static bool FitsCanvas(int w,int h) {
            return w>0 && h>0 && (long)w*h<=ArchiveSource.MaxEntryBytes/4;
        }
        static Page TryLayout(List<KeyValuePair<XElement,string>> pieces) {
            // Accept a single untransformed horizontal or vertical stack
            // covering the declared page exactly. Otherwise keep each image.
            XElement root=pieces[0].Key.Parent;
            if(root==null || Prop(root,"transform")!=null)return null;
            bool svg=root.Name.LocalName=="svg";
            int w=Units(Prop(root,"width")),h=Units(Prop(root,"height"));
            if(svg && root.Attribute("viewBox")!=null) {
                var box=root.Attribute("viewBox").Value.Replace(',',' ').Split((char[])null,StringSplitOptions.RemoveEmptyEntries);
                if(box.Length!=4 || Units(box[0])!=0 || Units(box[1])!=0)return null;
                w=Units(box[2]);h=Units(box[3]);
            }
            if(!FitsCanvas(w,h))return null;
            var parts=new List<Part>();
            foreach(var source in pieces) {
                XElement e=source.Key;
                if(e.Parent!=root || Prop(e,"transform")!=null || Prop(e,"clip-path")!=null ||
                    (!svg && Prop(e,"position")!="absolute"))return null;
                switch(Path.GetExtension(source.Value).ToLowerInvariant()) {
                    case ".png":case ".bmp":case ".jpg":case ".jpeg":case ".jpe":case ".jfif":break;
                    default:return null;
                }
                var part=new Part {Image=source.Value,Width=Units(Prop(e,"width")),Height=Units(Prop(e,"height")),
                    X=Units(Prop(e,svg?"x":"left")??"0"),Y=Units(Prop(e,svg?"y":"top")??"0")};
                if(part.Width<=0 || part.Height<=0 || part.X<0 || part.Y<0 || part.X>w-part.Width || part.Y>h-part.Height)return null;
                parts.Add(part);
            }
            bool vertical=parts[0].Width==w;
            var ordered=parts.OrderBy(t=>vertical?t.Y:t.X).ToArray();
            int edge=0;
            foreach(var t in ordered) {
                if(vertical ? (t.Width!=w || t.Y!=edge) : (t.Height!=h || t.X!=edge))return null;
                edge+=vertical?t.Height:t.Width;
            }
            if(edge!=(vertical?h:w))return null;
            return new Page {Width=w,Height=h,Parts=ordered};
        }

        static bool CheckScale(Page page,Part part,int w,int h,ref int cw,ref int ch) {
            if(!FitsCanvas(w,h) || part.Width<=0 || part.Height<=0 || (long)w*part.Height!=(long)h*part.Width)return false;
            if(cw==0) {
                long width=(long)w*page.Width/part.Width,height=(long)h*page.Height/part.Height;
                if(width>Int32.MaxValue || height>Int32.MaxValue || !FitsCanvas((int)width,(int)height))return false;
                cw=(int)width;ch=(int)height;
            }
            return (long)w*page.Width==(long)part.Width*cw && (long)h*page.Height==(long)part.Height*ch;
        }

        // Use native pixel dimensions. The original images may all have a
        // higher density than the authoring grid, but no stretching is safe.
        public static void Compose(Page page,Func<string,string> getLocalPath,Stream output,CancellationToken token) {
            token.ThrowIfCancellationRequested();
            if(!FitsCanvas(page.Width,page.Height) || page.Parts==null || page.Parts.Length==0)
                throw new InvalidDataException("Invalid EPUB canvas.");
            WriteableBitmap canvas=null;
            int cw=0,ch=0;
            byte[] pixels=null;
            foreach(var part in page.Parts) {
                token.ThrowIfCancellationRequested();
                using(var input=File.OpenRead(getLocalPath(part.Image))) {
                    var frame=BitmapFrame.Create(input,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None);
                    int w=frame.PixelWidth,h=frame.PixelHeight;
                    if(!CheckScale(page,part,w,h,ref cw,ref ch))
                        throw new InvalidDataException("Inconsistent EPUB tile density.");
                    if(canvas==null)canvas=new WriteableBitmap(cw,ch,96,96,PixelFormats.Bgra32,null);
                    int left=(int)((long)part.X*canvas.PixelWidth/page.Width),top=(int)((long)part.Y*canvas.PixelHeight/page.Height);
                    var bitmap=new FormatConvertedBitmap(frame,PixelFormats.Bgra32,null,0);
                    int stride=w*4,rows=Math.Min(h,Math.Max(1,1048576/stride));
                    if(pixels==null || pixels.Length<stride*rows)pixels=new byte[stride*rows];
                    for(int y=0;y<h;y+=rows) {
                        token.ThrowIfCancellationRequested();
                        int count=Math.Min(rows,h-y);
                        bitmap.CopyPixels(new Int32Rect(0,y,w,count),pixels,stride,0);
                        canvas.WritePixels(new Int32Rect(left,top+y,w,count),pixels,stride,0);
                    }
                }
            }
            token.ThrowIfCancellationRequested();
            var encoder=new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(canvas));
            encoder.Save(output);
            token.ThrowIfCancellationRequested();
        }

        static string Resolve(string document,string href) {
            if(String.IsNullOrWhiteSpace(href))return null;
            href=href.Trim();
            int delimiter=href.IndexOfAny(new[]{'#','?'});
            if(delimiter>=0)href=href.Substring(0,delimiter);
            int slash=document==null ? -1 : document.LastIndexOf('/');
            var parts=slash<0 ? new List<string>() : document.Substring(0,slash).Split('/').ToList();
            foreach(string component in href.Split('/')) {
                string part;
                try {part=Uri.UnescapeDataString(component);} catch(UriFormatException) {return null;}
                if(part.Length==0 || part.Any(c=>c=='/' || c=='\\' || c==':' || c<32))return null;
                if(part=="..") {
                    if(parts.Count==0)return null;
                    parts.RemoveAt(parts.Count-1);
                } else if(part!=".")parts.Add(part);
            }
            return parts.Count==0 ? null : String.Join("/",parts);
        }
    }
}
