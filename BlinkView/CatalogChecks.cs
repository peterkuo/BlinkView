using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
namespace BlinkView {
    static class CatalogChecks {
        public static void Run() {
            string root=Path.Combine(Path.GetTempPath(),"BlinkView-catalog-"+Guid.NewGuid().ToString("N"));
            try {
                Directory.CreateDirectory(Path.Combine(root,"02","Sub")); Directory.CreateDirectory(Path.Combine(root,"10"));
                string[] relative={"0.jpg","1.png",Path.Combine("02","a.JPG"),Path.Combine("02","Sub","b.jpeg"),Path.Combine("10","z.jpg"),Path.Combine("02","c.PNG"),"ignore.gif","2.heic",Path.Combine("02","d.HEIC")};
                foreach(string file in relative) File.WriteAllText(Path.Combine(root,file),"scan fixture");
                var extensions=new HashSet<string>(new [] {".jpg",".jpeg",".png",".heic"},StringComparer.OrdinalIgnoreCase);
                var scan=FolderCatalog.Scan(root,true,extensions,StringComparer.OrdinalIgnoreCase,CancellationToken.None);
                string[] expected={relative[0],relative[1],relative[7],relative[2],relative[5],relative[8],relative[3],relative[4]};
                if(!scan.Files.SequenceEqual(expected.Select(p=>Path.Combine(root,p)))) throw new Exception("Recursive directory grouping/order/extensions");
                if(FolderCatalog.Scan(root,false,extensions,StringComparer.OrdinalIgnoreCase,CancellationToken.None).Files.Length!=3) throw new Exception("Nonrecursive scan isolation");
                var branch=FolderCatalog.Scan(Path.Combine(root,"02"),true,extensions,StringComparer.OrdinalIgnoreCase,CancellationToken.None);
                if(!branch.Files.SequenceEqual(new[]{relative[2],relative[5],relative[8],relative[3]}.Select(p=>Path.Combine(root,p))))
                    throw new Exception("Recursive image scope must stay inside the containing folder");
                using(var cancellation=new CancellationTokenSource()) {
                    cancellation.Cancel(); bool cancelled=false;
                    try { FolderCatalog.Scan(root,true,extensions,StringComparer.OrdinalIgnoreCase,cancellation.Token); }
                    catch(OperationCanceledException) { cancelled=true; }
                    if(!cancelled) throw new Exception("Cancelled scan continued");
                }
                File.WriteAllText(Path.Combine(root,"first.webp"),"webp fixture"); File.WriteAllText(Path.Combine(root,"last.bmp"),"bmp fixture");
                int previews=0; string first=null;
                var limited=new HashSet<string>(new [] {".webp",".bmp"},StringComparer.OrdinalIgnoreCase);
                var filtered=FolderCatalog.Scan(root,true,limited,StringComparer.OrdinalIgnoreCase,CancellationToken.None,p=> { previews++; first=p; File.WriteAllText(Path.Combine(root,"callback-proof"),"early"); },p=>p.EndsWith(".bmp"));
                if(filtered.Files.Length!=2 || previews!=1 || !first.EndsWith(".bmp")) throw new Exception("Format filtering and matching early preview");
                using(var early=new CancellationTokenSource()) {
                    bool interrupted=false;
                    try { FolderCatalog.Scan(root,true,extensions,StringComparer.OrdinalIgnoreCase,early.Token,p=>early.Cancel()); }
                    catch(OperationCanceledException) { interrupted=true; }
                    if(!interrupted) throw new Exception("First preview must happen before scan completion");
                }
                string progressive=Path.Combine(root,"progressive"); Directory.CreateDirectory(progressive);
                for(int i=0;i<350;i++) File.WriteAllText(Path.Combine(progressive,i+".jpg"),"fixture");
                var feed=new ScanFeed(); int batches=0,received=0; bool returned=false;
                var progressiveResult=FolderCatalog.Scan(progressive,false,extensions,StringComparer.OrdinalIgnoreCase,CancellationToken.None,null,null,update=> {
                    if(returned) throw new Exception("Progress arrived only after completion");
                    if(update.Added.Length>128) throw new Exception("Unbounded scan batch");
                    if(update.Added.Length>0) batches++;
                    received+=update.Added.Length; feed.Report(update);
                }); returned=true;
                var published=feed.Take();
                if(batches<3 || received!=350 || published.Added.Distinct().Count()!=350 || published.Found!=350 || progressiveResult.Files.Length!=350) throw new Exception("Progressive batches must expose all files before completion");
                if(feed.Take().Added.Length!=0) throw new Exception("Progress feed delivered duplicate delta");
                using(var stopEarly=new CancellationTokenSource()) {
                    int playable=0; bool stopped=false;
                    try { FolderCatalog.Scan(progressive,false,extensions,StringComparer.OrdinalIgnoreCase,stopEarly.Token,null,null,u=> { playable+=u.Added.Length; if(playable>=129) stopEarly.Cancel(); }); }
                    catch(OperationCanceledException) { stopped=true; }
                    if(!stopped || playable<129 || playable>=350) throw new Exception("Playable multi-image batches must precede full scan");
                }
                string packed=Path.Combine(root,"packed");
                Directory.CreateDirectory(packed);
                string zip=Path.Combine(packed,"pages.zip");File.WriteAllText(zip,"index fixture");
                string page2=Path.Combine(zip,"2.jpg"),page10=Path.Combine(zip,"10.jpg");
                string announced=null;
                int expansions=0;
                Func<string,string[]> expand=z=>{expansions++;return new[]{page10,page2};};
                var packedResult=FolderCatalog.Scan(packed,true,extensions,Comparer<string>.Create(PhotoCatalog.Natural),CancellationToken.None,p=>{
                    announced=p;
                    // A second directory enumeration would now see a different snapshot.
                    File.WriteAllText(Path.Combine(packed,"new.jpg"),"later");
                },expandZip:expand);
                if(expansions!=1 || announced!=page2 || !packedResult.Files.SequenceEqual(new[]{page2,page10}))
                    throw new Exception("First picture and catalog must share one naturally ordered archive snapshot");
                using(var stop=new CancellationTokenSource()) {
                    try {FolderCatalog.Scan(packed,true,extensions,Comparer<string>.Create(PhotoCatalog.Natural),stop.Token,p=>stop.Cancel(),expandZip:expand);}
                    catch(OperationCanceledException) {}
                    if(!stop.IsCancellationRequested || expansions!=1) throw new Exception("Superseded scan opened a neighboring archive");
                }
                var missing=FolderCatalog.Scan(Path.Combine(root,"missing"),true,extensions,StringComparer.OrdinalIgnoreCase,CancellationToken.None);
                if(missing.SkippedDirectories!=1 || missing.Files.Length!=0) throw new Exception("Missing directory handling");
            } finally { if(Directory.Exists(root)) Directory.Delete(root,true); }
        }
    }
}
