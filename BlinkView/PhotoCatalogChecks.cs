using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
namespace BlinkView {
    static class PhotoCatalogChecks {
        static void Check(bool yes,string what) { if(!yes) throw new Exception("Photo catalog: "+what); }
        static void CheckRawPairs() {
            string raw=@"one\IMG.12.NEF",jpeg=@"one\img.12.JPG",other=@"two\IMG.12.NEF",png=@"one\IMG.12.png";
            var source=new[]{raw,png,other,jpeg};
            var options=new CatalogOptions {GroupDirectories=false};
            Func<string[],RawPairView> arrange=paths=>PhotoCatalog.ArrangeView(paths,options,p=>null,CancellationToken.None);
            Check(arrange(source).Files.SequenceEqual(source),"pairs are opt-in");
            options.Pairing=RawPairMode.Jpeg;
            var shown=arrange(source);
            Check(shown.Files.SequenceEqual(new[]{jpeg,png,other})&&shown.ForDisplay(raw)==jpeg&&shown.ForDisplay(png)==png,
                "JPEG replaces its RAW at the earlier slot, only within a directory");
            Check(source.SequenceEqual(new[]{raw,png,other,jpeg}),"pair projection never mutates the source");
            options.Pairing=RawPairMode.Raw;
            var swapped=arrange(source);
            Check(swapped.Files.SequenceEqual(new[]{raw,png,other})&&swapped.ForDisplay(jpeg)==raw,
                "switching priority keeps the same photo and slot");
            Check(swapped.PreserveOrder(new[]{png,jpeg,other,raw}).SequenceEqual(new[]{png,raw,other}),
                "appending the preferred member keeps the existing slot");
            var removed=arrange(new[]{png,other,jpeg});
            Check(removed.ForDisplay(raw)==jpeg&&removed.PreserveOrder(swapped.Files).SequenceEqual(new[]{jpeg,png,other}),
                "removing one member exposes the remaining file");
            foreach(string extra in new[]{@"one\img.12.dng",@"one\img.12.jpeg"}) {
                var ambiguous=source.Concat(new[]{extra}).ToArray();
                Check(arrange(ambiguous).Files.SequenceEqual(ambiguous),"ambiguous pairs stay separate");
            }
            options.Filter="*.jpg;*.nef";
            Check(arrange(source.Concat(new[]{@"one\img.12.dng"}).ToArray()).Files.SequenceEqual(new[]{raw,other}),
                "pair only the complete filtered set");
            options.Filter="*.jpg";
            var filtered=arrange(source);
            Check(filtered.Files.SequenceEqual(new[]{jpeg})&&filtered.ForDisplay(raw)==jpeg,
                "a hidden preferred file cannot re-enter the filter");
            options.Filter="";
            var virtualPaths=new[]{@"book.cbz\img.jpg",@"book.cbz\img.raf",@"book.pdf\img.jpg",@"book.pdf\img.arw"};
            Check(arrange(virtualPaths).Files.SequenceEqual(virtualPaths),"archive and PDF entries never pair");
            foreach(string ext in new[]{".dng",".cr3",".cr2",".nef",".arw",".raf",".orf",".rw2"}) {
                string item="photo"+ext;
                Check(arrange(new[]{"photo.jpeg",item}).Files.SequenceEqual(new[]{item}),"pair "+ext);
            }
            options.Sort=PhotoSort.DateAscending;
            var sorted=PhotoCatalog.Arrange(source,options,p=>new DateTime(2026,1,p==jpeg?1:p==png?2:p==other?3:4),CancellationToken.None);
            Check(sorted.SequenceEqual(new[]{raw,png,other}),"pair after sorting including nonadjacent members");
        }
        public static void Run() {
            CheckRawPairs();
            Check(PhotoCatalog.Natural("IMG_2.JPG","img_10.jpg")<0,"natural names");
            Check(PhotoCatalog.Natural("a99999999999999999999999999","a100000000000000000000000000")<0,"large numeric names without overflow");
            var filter=PhotoCatalog.Filter("*.jpg;*.heic;!thumb*");
            Check(filter("IMG.JPG") && filter("旅行.HEIC") && !filter("thumb01.jpg") && !filter("a.png"),"include/exclude wildcard case");
            Check(PhotoCatalog.Filter("旅行")("2026旅行.png") && PhotoCatalog.Filter("a?c.*")("abc.jpg"),"substring and question mark");
            string[] source={Path.Combine("b","10.jpg"),Path.Combine("a","2.jpg"),Path.Combine("b","1.heic"),Path.Combine("a","unknown.png")};
            var date=new Dictionary<string,DateTime?> { {source[0],new DateTime(2025,1,1)},{source[1],new DateTime(2024,1,1)},{source[2],new DateTime(2026,1,1)},{source[3],null} };
            var opts=new CatalogOptions { Sort=PhotoSort.DateDescending,GroupDirectories=false };
            Check(PhotoCatalog.Arrange(source,opts,p=>date[p],CancellationToken.None).SequenceEqual(new [] {source[2],source[0],source[1],source[3]}),"global date descending and unknown last");
            int reports=0,last=0;
            PhotoCatalog.Arrange(source,opts,p=>date[p],CancellationToken.None,(done,total)=> { Check(done>=last && total==source.Length,"monotonic sort progress"); last=done; reports++; });
            Check(last==source.Length && reports==source.Length+1,"sort progress reaches all metadata rows");
            opts.Sort=PhotoSort.DateAscending;
            Check(PhotoCatalog.Arrange(source,opts,p=>date[p],CancellationToken.None).SequenceEqual(new [] {source[1],source[0],source[2],source[3]}),"global date ascending");
            opts.GroupDirectories=true;
            Check(PhotoCatalog.Arrange(source,opts,p=>date[p],CancellationToken.None).SequenceEqual(new [] {source[1],source[3],source[0],source[2]}),"directory grouping");
            opts.Sort=PhotoSort.NameAscending;opts.GroupDirectories=false;
            Check(PhotoCatalog.Arrange(source,opts,p=>null,CancellationToken.None).Take(3).SequenceEqual(new [] {source[2],source[1],source[0]}),"global filename natural sort");
            opts.Sort=PhotoSort.Source;opts.Filter="*.jpg";
            Check(PhotoCatalog.Arrange(source,opts,p=>null,CancellationToken.None).SequenceEqual(source.Take(2)),"list order survives filtering");
            using(var cancel=new CancellationTokenSource()) { cancel.Cancel(); bool rejected=false; try { PhotoCatalog.Arrange(source,opts,p=>null,cancel.Token); } catch(OperationCanceledException) { rejected=true; } Check(rejected,"cancelled sorting"); }
            string root=Path.Combine(Path.GetTempPath(),"BlinkView-list-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
            try {
                File.WriteAllText(Path.Combine(root,"相片 1.jpg"),"fixture");File.WriteAllText(Path.Combine(root,"2.heic"),"fixture");
                var result=PhotoCatalog.Import(new [] {"# comment","\"相片 1.jpg\"","2.heic","相片 1.jpg","missing.png","ignore.gif"},root);
                Check(result.Files.Length==2 && result.Files[0]==Path.Combine(root,"相片 1.jpg") && result.Errors.Length==2,"relative Unicode list, deduplication, errors");
            } finally { Directory.Delete(root,true); }
        }
    }
}
