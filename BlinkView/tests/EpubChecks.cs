using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SharpCompress.Archives;

namespace BlinkView {
    static class EpubChecks {
        const string PageName="OPS/p.xhtml";
        const string Red="OPS/pics/red.png", Blue="OPS/pics/blue.png";
        const string Opf="<package><manifest><item id='cover' properties='cover-image' href='pics/red.png'/>"+
            "<item id='n' href='nav.xhtml' properties='nav'/><item id='p' href='p.xhtml'/></manifest>"+
            "<spine page-progression-direction='rtl'><itemref idref='n'/><itemref idref='p'/><itemref idref='p'/></spine></package>";
        const string Nav="<html xmlns:epub='http://www.idpf.org/2007/ops'><body><nav epub:type='toc'><ol>"+
            "<li><a href='p.xhtml#page'>  第一章  </a></li></ol></nav></body></html>";
        static int checks;

        static void Check(bool ok,string name) {
            if(!ok)throw new Exception("EPUB check failed - "+name);
            checks++;
        }
        static EpubCatalog.Book Parse(string body,string opf=Opf,string nav=Nav,string head="",int blueWidth=4,string ext=".png",string saveAs=null,int blueHeight=2) {
            var data=new Dictionary<string,string> {
                {"OPS/book.opf",opf},
                {"OPS/nav.xhtml",nav},
                {"OPS/styles/a.css","body.page { background-image: url('../pics/blue.png'); }"},
                {PageName,"<html xmlns:epub='http://www.idpf.org/2007/ops'><head>"+head+"</head>"+body+"</html>"}
            };
            using(var stream=new MemoryStream()) {
                using(var zip=new ZipArchive(stream,ZipArchiveMode.Create,true)) {
                    foreach(var kv in data)
                        using(var writer=new StreamWriter(zip.CreateEntry(kv.Key).Open(),new UTF8Encoding(false)))writer.Write(kv.Value.Replace(".png",ext));
                    using(var tile=zip.CreateEntry(Red.Replace(".png",ext)).Open())Tile(tile,255,0,4,ext);
                    using(var tile=zip.CreateEntry(Blue.Replace(".png",ext)).Open())Tile(tile,0,255,blueWidth,ext,blueHeight);
                }
                if(saveAs!=null)File.WriteAllBytes(saveAs,stream.ToArray());
                stream.Position=0;
                using(var archive=ArchiveFactory.OpenArchive(stream)) {
                    var docs=archive.Entries.ToDictionary(e=>e.Key,e=>e,StringComparer.Ordinal);
                    return EpubCatalog.ReadBook(docs,new HashSet<string>(new[]{Red.Replace(".png",ext),Blue.Replace(".png",ext),"extra.png"}),CancellationToken.None);
                }
            }
        }

        static void Tile(Stream output,byte r,byte b,int width=4,string ext=".png",int height=2) {
            var color=Enumerable.Range(0,width*height).SelectMany(i=>new byte[]{b,0,r,255}).ToArray();
            var pixels=BitmapSource.Create(width,height,96,96,PixelFormats.Bgra32,null,color,width*4);
            BitmapEncoder enc=new PngBitmapEncoder();
            if(ext==".jpg")enc=new JpegBitmapEncoder();
            if(ext==".bmp")enc=new BmpBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(pixels));
            using(var encoded=new MemoryStream()) {
                enc.Save(encoded);
                encoded.WriteTo(output);
            }
        }

        static void CheckSpreads() {
            const string body="<body><img src='pics/blue.png'/></body>";
            const string center="<itemref idref='cover' properties='rendition:page-spread-center'/>";
            const string right="<itemref idref='p' properties='rendition:layout-pre-paginated page-spread-right'/>";
            const string left="<itemref idref='p' properties='page-spread-left'/>";
            const string plain="<itemref idref='p'/>";
            string opf=Opf.Replace("<itemref idref='n'/>"+plain+plain,center+right+left+plain);
            var rtl=Parse(body,opf);
            Check(rtl.DirectionKnown&&rtl.RightToLeft,"explicit RTL orientation");
            Check(rtl.SpreadRtl && rtl.SpreadSides.SequenceEqual(new byte[]{3,2,1,0}) &&
                rtl.Pages.Length==4 && rtl.Pages[0].Image==Red && rtl.Pages[2].Image==Blue,"RTL itemref sides, repeated resource and direct image");
            var ltr=Parse(body,opf.Replace("'rtl'","'ltr'").Replace(right+left,left+left));
            Check(ltr.DirectionKnown&&!ltr.RightToLeft,"explicit LTR orientation");
            Check(!Parse(body,opf.Replace("'rtl'","'default'")).DirectionKnown &&
                !Parse(body,opf.Replace(" page-progression-direction='rtl'","")).DirectionKnown,
                "unspecified direction is not a left-first preference");
            Check(!ltr.SpreadRtl && ltr.SpreadSides.SequenceEqual(new byte[]{3,1,1,0}),"LTR same-side break");
            Check(Parse(body,opf.Replace(center+right+left,"<itemref idref='cover'/>")).SpreadSides==null,"no side hints");
            Check(Parse(body,opf.Replace("page-spread-left","page-spread-left page-spread-right")).SpreadSides==null,"conflicting hints");
            Check(Parse(body,opf.Replace("page-spread-left","page-spread-leftover")).SpreadSides==null,"invalid side token");
            Check(Parse(body,opf.Replace(right,"<itemref idref='n'/>")).SpreadSides==null,"omitted navigation itemref");
            Check(Parse(body,opf.Replace(right,"<itemref idref='p' linear='no'/>")).SpreadSides==null,"non-linear itemref");
            var inserted=Parse(body,opf.Replace(center,""));
            Check(inserted.SpreadSides==null && inserted.RightToLeft && inserted.Pages.Length==4 && inserted.Pages[0].Image==Red,"extra cover preserves order only");
            var multiple=Parse("<body><img src='pics/red.png'/><img src='pics/blue.png'/></body>",opf);
            Check(multiple.SpreadSides==null && multiple.Pages.Length==7,"one itemref produces several pages");
            var empty=Parse("<body/>",opf);
            Check(empty.SpreadSides==null && empty.Pages.Length==1,"itemref produced no page");
            var mosaic=Parse("<body><svg viewBox='0 0 2 2'><image width='2' height='1' href='pics/red.png'/>"+
                "<image y='1' width='2' height='1' href='pics/blue.png'/></svg></body>",opf);
            Check(mosaic.SpreadSides.SequenceEqual(new byte[]{3,2,1,0}) && mosaic.Pages[1].Parts.Length==2,"one composed page per itemref");
        }

        static void CheckReferences() {
            const string plain="<itemref idref='p'/>";
            string opf=Opf.Replace(" properties='cover-image'","").Replace("<itemref idref='n'/>"+plain+plain,plain);
            const string head="<link rel='stylesheet' href='styles/a.css'/>";
            const string icon="<body class='page'><img width='1' height='1' src='pics/red.png'/></body>";
            var mixed=Parse(icon,opf,head:head,blueWidth:24,blueHeight:12);
            Check(mixed.Pages.Length==1&&mixed.Pages[0].Image==Blue,"page background behind icon");
            Check(Parse(icon.Replace(" width='1' height='1'",""),opf,head:head,blueWidth:24,blueHeight:12).Pages.Single().Image==Blue,
                "implicit icon dimensions from header");
            Check(Parse(icon.Replace(" width='1' height='1'",""),opf,head:head).Pages.Single().Image==Red,
                "foreground wins over decorative background");
            const string src="<body><img src='pics/red.png' srcset='pics/red.png 1x, pics/blue.png 2x'/></body>";
            Check(Parse(src,opf,blueWidth:8,blueHeight:4).Pages.Single().Image==Blue,"local high-density replacement");
            Check(Parse(src.Replace("1x","4w").Replace("2x","8w"),opf,blueWidth:8,blueHeight:4).Pages.Single().Image==Blue,
                "local width replacement");
            Check(Parse(src,opf,blueWidth:8).Pages.Single().Image==Red,"invalid replacement aspect preserves original");
            Check(Parse(src.Replace("pics/blue.png","https://example.invalid/blue.png"),opf,blueWidth:8,blueHeight:4).Pages.Single().Image==Red,
                "remote alternative is not a local replacement");
            Check(Parse(src,blueWidth:8,blueHeight:4).Pages.Select(p=>p.Image).SequenceEqual(new[]{Blue,Blue}),
                "replaced cover does not duplicate, intentional repeat remains");
            var broken=Parse("<body><img src='pics/red.png'/><img src='pics/missing.png'/><img src='pics/blue.png'/></body>",opf);
            Check(broken.Partial&&broken.Pages.Select(p=>p.Image).SequenceEqual(new[]{Red,Blue}),"warn on missing image without losing order");
            var gap=Parse("<body><img src='pics/blue.png'/></body>",opf.Replace(plain,plain+"<itemref idref='missing'/>"+plain));
            Check(gap.Partial&&gap.Pages.Select(p=>p.Image).SequenceEqual(new[]{Blue,Blue}),"missing itemref keeps proven pages only");
            Check(Parse("<body style='background:url(pics/missing.png)'><img src='pics/blue.png'/></body>",opf).Partial,
                "broken local CSS reference is reported");
            var missing=Parse("<body><img src='pics/missing.png'/></body>",opf);
            Check(missing.Partial && missing.Pages.Length==0,"no arbitrary fallback for missing page art");
        }

        public static int Run(string folder) {
            checks=0;
            CheckSpreads();
            CheckReferences();
            const string scan="<body><nav>目錄</nav><span epub:type='pagebreak'>20</span><img src='pics/blue.png'/>"+
                "<img src='https://example.invalid/x.png'/><img src='%2e%2e/%2e%2e/extra.png'/></body>";
            var book=Parse(scan);
            Check(Parse("<body><img src='https://example.invalid/x.png'/></body>").Pages.Length==0,"no unrelated artwork for a remote-only book");
            Check(Parse(scan.Replace("<nav>","<div style='display:none'>hidden text</div><nav>")).Pages.Length==3,"hidden non-content");
            Check(book.RightToLeft && book.Pages.Length==3 && book.Pages[0].Image==Red,"RTL and separate manifest cover");
            Check(book.Pages[1].Image==Blue && book.Pages[2].Image==Blue && book.Pages[2].Chapter=="第一章","EPUB3 navigation, repeated spine and withheld external resources");
            Check(!book.Pages[0].ChapterStart&&book.Pages[1].ChapterStart&&!book.Pages[2].ChapterStart,
                "chapter target includes inserted cover but not repeated spine");
            var toc=Parse("<body><img src='pics/blue.png'/><img src='pics/red.png'/></body>",
                Opf.Replace("<itemref idref='n'/>","<itemref idref='cover'/>"),
                Nav.Replace("<ol>","<ol><li><a href='pics/red.png'>第一章</a></li>"));
            Check(toc.Pages.Length==5 && toc.Pages.Count(p=>p.ChapterStart)==2 && toc.Pages[0].ChapterStart && toc.Pages[1].ChapterStart &&
                toc.Pages[0].Chapter==toc.Pages[1].Chapter,"two documents with identical titles retain separate jump targets");
            Check(Parse(scan.Replace("blue.png","red.png")).Pages.Length==2,"declared cover already in spine");
            Check(Parse(scan.Replace("</body>","<p>有正文</p></body>")).Pages.Length==0,"text plus pictures");
            var caption=Parse("<body><h2><span>第一章</span></h2><figure><img src='pics/blue.png'/><figcaption>圖說</figcaption></figure></body>");
            Check(caption.HasOmittedText && !caption.Partial && caption.Pages.Select(p=>p.Image).SequenceEqual(new[]{Red,Blue,Blue}),
                "warn when omitting explicit headings and captions");
            Check(!Parse("<body><h2 hidden='hidden'>隱藏</h2><img src='pics/red.png'/></body>").HasOmittedText,"hidden label is not omitted content");
            Check(Parse("<body><h1>章</h1><img src='pics/red.png'/><p>文</p></body>").Pages.Length==0,"short prose is not a heading");
            Check(Parse("<body><h1>章</h1><img src='pics/red.png'/><figcaption>"+new string('字',160)+"</figcaption></body>").Pages.Length==0,
                "caption limit is shared across the spine document");
            Check(Parse("<body style=\"background:url('pics/blue.png') center\"/>").Pages[1].Image==Blue,"inline background");
            Check(Parse("<body class='page'/>",Opf,Nav,"<link rel='stylesheet' href='styles/a.css'/>").Pages[1].Image==Blue,"stylesheet-relative background");
            Check(Parse("<body><div id='page'/></body>",Opf,Nav,"<style>#page{background:url(pics/blue.png)}</style>").Pages[1].Image==Blue,"embedded stylesheet");
            Check(Parse(scan,Opf,"<broken>").Pages[2].Image==Blue,"invalid optional navigation");
            var ncx=Parse(scan,Opf.Replace(" properties='nav'","").Replace("<spine ","<spine toc='n' ").Replace("<itemref idref='n'/>",""),
                "<ncx><navMap><navPoint><navLabel><text>第一卷</text></navLabel><content src='p.xhtml'/></navPoint></navMap></ncx>");
            Check(ncx.Pages[1].Chapter=="第一卷"&&ncx.Pages[1].ChapterStart&&!ncx.Pages[2].ChapterStart,"EPUB2 NCX");
            const string svg="<body><svg viewBox='0 0 2 2'><image y='1' width='2' height='1' href='pics/blue.png'/>"+
                "<image width='2' height='1' href='pics/red.png'/></svg></body>";
            var composed=Path.Combine(folder,"mosaic.epub");
            var page=Parse(svg,saveAs:composed).Pages[0];
            var paths=ArchiveSource.Read(composed,false,new HashSet<string>{".png"},CancellationToken.None,false);
            Check(paths.Length==2&&paths[0]!=paths[1],"mosaic identities");
            using(var lease=ArchiveSource.Materialize(paths[1]))using(var input=File.OpenRead(lease.Path)) {
                var bitmap=BitmapFrame.Create(input,BitmapCreateOptions.None,BitmapCacheOption.OnLoad);
                Check(bitmap.PixelWidth==4&&bitmap.PixelHeight==4,"archive mosaic");
            }
            Check(Parse(svg,blueWidth:3).Pages.All(p=>p.Image!=null),"inconsistent tile dimensions preserve images");
            Check(Parse(svg,ext:".jpg").Pages[0].Parts.Length==2,"JPEG strip dimensions");
            Check(Parse(svg,ext:".bmp").Pages[0].Parts.Length==2,"BMP strip dimensions");
            Check(page.Width==2 && page.Height==2 && page.Parts.Length==2 && page.Parts[0].Image==Red,"declared SVG stripes, reverse DOM order");
            Check(Parse(svg.Replace("y='1'","y='0'")).Pages.All(p=>p.Image!=null),"overlap preserves separate images");
            Check(Parse(svg.Replace("0 0 2 2","0 0 2 3")).Pages.All(p=>p.Image!=null),"gap preserves separate images");
            Check(Parse(svg.Replace("0 0 2 2","0 0 99999999 99999999")).Pages.All(p=>p.Image!=null),"excess dimensions");
            var html=Parse("<body style='width:4px;height:1px'><img style='position:absolute;left:0;width:2px;height:1px' src='pics/red.png'/>"+
                "<img style='position:absolute;left:2px;width:2px;height:1px' src='pics/blue.png'/></body>").Pages[0];
            Check(html.Parts.Length==2 && html.Parts[1].X==2,"absolute XHTML horizontal strips");

            string red=Path.Combine(folder,"test-epub-r.png"),blue=Path.Combine(folder,"test-epub-b.png");
            using(var tile=File.Create(red))Tile(tile,255,0);
            using(var tile=File.Create(blue))Tile(tile,0,255);
            Func<string,string> getLocal=name=>name==Red?red:blue;
            foreach(var mosaic in new[]{page,html}) {
                using(var stream=new MemoryStream()) {
                    EpubCatalog.Compose(mosaic,getLocal,stream,CancellationToken.None);
                    stream.Position=0;
                    var image=BitmapFrame.Create(stream,BitmapCreateOptions.None,BitmapCacheOption.OnLoad);
                    byte[] pixels=new byte[64];
                    image.CopyPixels(pixels,image.PixelWidth*4,0);
                    int next=mosaic==page?32:16;
                    Check(image.PixelWidth==mosaic.Width*2 && image.PixelHeight==mosaic.Height*2 &&
                        pixels[2]==255 && pixels[next]==255 && pixels[next+2]==0,"original resolution and seam");
                }
            }
            bool cancelled=false;
            using(var cts=new CancellationTokenSource()) {
                try { EpubCatalog.Compose(page,name=>{cts.Cancel();return getLocal(name);},Stream.Null,cts.Token); }
                catch(OperationCanceledException) {cancelled=true;}
            }
            Check(cancelled,"composition cancellation");
            return checks;
        }
    }
}
