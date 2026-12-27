using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace BlinkView {
    static class ComicWindowChecks {
        const BindingFlags PrivateStatic=BindingFlags.NonPublic|BindingFlags.Static;
        static readonly HashSet<string> Formats=new HashSet<string>(StringComparer.OrdinalIgnoreCase){".png"};
        // Three 1x1 PNGs, red / green / blue. Every volume uses the same member name.
        static readonly byte[][] Pixels={
            Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGP4z8AAAAMBAQDJ/pLvAAAAAElFTkSuQmCC"),
            Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGNg+M8AAAICAQB7CYF4AAAAAElFTkSuQmCC"),
            Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGNgYPgPAAEDAQAIicLsAAAAAElFTkSuQmCC")
        };

        static void Add(ZipArchive archive,string name,byte[] bytes) {
            using(var output=archive.CreateEntry(name,CompressionLevel.Optimal).Open())output.Write(bytes,0,bytes.Length);
        }
        static byte[] Collection(bool missing=false,bool emptyTail=false) {
            using(var data=new MemoryStream()) {
                using(var outer=new ZipArchive(data,ZipArchiveMode.Create,true)) {
                    Add(outer,"comics.txt",Encoding.UTF8.GetBytes("c.cbz:First\n"+(missing?"lost.cbz:Missing\n":"")+"b.cbz:Middle\na.cbz:Last\n"));
                    for(int i=0;i<3;i++)using(var bytes=new MemoryStream()) {
                        using(var inner=new ZipArchive(bytes,ZipArchiveMode.Create,true)) {
                            Add(inner,emptyTail&&i!=2?"readme.txt":"1.png",Pixels[2-i]);
                            if(emptyTail&&i==2)Add(inner,"2.png",Pixels[1]);
                        }
                        Add(outer,((char)('a'+i))+".cbz",bytes.ToArray());
                    }
                }
                return data.ToArray();
            }
        }

        // Deliberately disagree with the data, keeping local and central headers consistent.
        static void DamageMiddle(byte[] zip) {
            int record=BitConverter.ToInt32(zip,zip.Length-6);
            for(int i=0;i<4;i++) {
                int len=BitConverter.ToUInt16(zip,record+28);
                if(Encoding.UTF8.GetString(zip,record+46,len)=="b.cbz") {
                    int local=BitConverter.ToInt32(zip,record+42);
                    zip[record+16]^=1;zip[local+14]^=1;return;
                }
                record+=46+len+BitConverter.ToUInt16(zip,record+30)+BitConverter.ToUInt16(zip,record+32);
            }
            throw new InvalidDataException("Missing CRC fixture");
        }

        static object Field(string name) {return typeof(ArchiveSource).GetField(name,PrivateStatic).GetValue(null);}
        static int Spools() {
            string temp=(string)Field("root");
            return temp==null?0:Directory.GetFiles(temp,"*.volume").Length;
        }
        static bool Pressure(long available,long needed) {
            try {
                typeof(ArchiveSource).GetMethod("MakeRoom",PrivateStatic).Invoke(null,
                    new object[]{needed,new Func<long>(()=>available)});
                return true;
            } catch(TargetInvocationException ex) {
                if(!(ex.InnerException is IOException))throw;
                return false;
            }
        }
        static bool Page(string file,int expected) {
            using(var lease=ArchiveSource.Materialize(file))return File.ReadAllBytes(lease.Path).SequenceEqual(Pixels[expected]);
        }

        // Cancel after the first short read, so a partial disk write has to be rolled back.
        // Injecting the stream avoids a timer race and the need for a giant test archive.
        sealed class Interrupting : MemoryStream {
            readonly CancellationTokenSource cancel;
            internal Interrupting(CancellationTokenSource source):base(new byte[32]) {cancel=source;}
            public override int Read(byte[] block,int offset,int count) {
                int n=base.Read(block,offset,Math.Min(16,count));cancel.Cancel();return n;
            }
        }
        static bool InterruptedWrite(string path) {
            var type=typeof(ArchiveSource);
            var catalog=type.GetMethod("GetCatalog",PrivateStatic).Invoke(null,new object[]{path});
            const BindingFlags fields=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
            var index=catalog.GetType().GetField("Volumes",fields).GetValue(catalog);
            var parts=(IList)index.GetType().GetField("Parts",fields).GetValue(index);
            using(var cancel=new CancellationTokenSource())
            using(var stream=new Interrupting(cancel))
            using(new ArchiveScope(false,cancel.Token)) {
                try {
                    type.GetMethod("WriteVolume",PrivateStatic).Invoke(null,new object[]{catalog,parts[1],"test-cancel",stream});
                } catch(TargetInvocationException e) {
                    if(!(e.InnerException is OperationCanceledException))throw;
                    return stream.Position==16;
                }
                return false;
            }
        }

        internal static int Run(string root) {
            int count=0;
            Action<bool,string> check=(ok,label)=>{if(!ok)throw new InvalidDataException("Comic window: "+label);count++;};
            var token=CancellationToken.None;
            string folder=Directory.CreateDirectory(Path.Combine(root,Guid.NewGuid().ToString("N"))).FullName;
            try {
                string path=Path.Combine(folder,"ordered.cbc");
                byte[] data=Collection();
                File.WriteAllBytes(path,data);
                check(!Pressure(0,1)&&Spools()==0,"disk emergency reserve");
                var first=ArchiveSource.OpenComicWindow(path,true,Formats,null,token);
                check(first!=null&&first.Total==3&&first.First==0&&first.Last==0&&first.Files.Length==1&&Spools()==1,"initial demand");
                check(first.Files[0]==Path.Combine(path,"First","1.png")&&Page(first.Files[0],0),"first page");
                check(ArchiveSource.AdvanceComicWindow(first,-1,false,token)==null,"head boundary");
                var last=ArchiveSource.AdvanceComicWindow(first,1,true,token);
                check(last.First==2&&last.Last==2&&last.Files.Length==1&&Page(last.Files[0],2)&&Spools()==2,"jump skips middle");
                check(ArchiveSource.AdvanceComicWindow(last,1,false,token)==null,"tail boundary");
                var saved=ArchiveSource.OpenComicWindow(path,true,Formats,last.Files[0],token);
                check(saved.First==2&&saved.Last==2&&saved.Files.SequenceEqual(last.Files),"resume last");
                check(ArchiveSource.AdvanceComicWindow(last,-1,true,token).Files.SequenceEqual(first.Files),"home");
                check(InterruptedWrite(path)&&Spools()==1&&(long)Field("pendingVolumeBytes")==0,"cancel cleanup");
                try {
                    ArchiveSource.AdvanceComicWindow(first,1,false,new CancellationToken(true));
                    throw new InvalidDataException("Advance ignored cancellation");
                } catch(OperationCanceledException) {check(Spools()==1,"cancelled navigation");}

                // Both readers target b.cbz, from opposite directions.
                ArchiveSource.ComicWindow left=null,right=null;
                using(var start=new Barrier(2)) {
                    Action<Action> race=action=>{if(!start.SignalAndWait(10000))throw new TimeoutException();action();};
                    var a=Task.Factory.StartNew(()=>race(()=>left=ArchiveSource.AdvanceComicWindow(first,1,false,token)),token,TaskCreationOptions.LongRunning,TaskScheduler.Default);
                    var b=Task.Factory.StartNew(()=>race(()=>right=ArchiveSource.AdvanceComicWindow(last,-1,false,token)),token,TaskCreationOptions.LongRunning,TaskScheduler.Default);
                    Task.WaitAll(a,b);
                }
                check(left.First==0&&left.Last==1&&right.First==1&&right.Last==2&&Spools()==2,"shared spool");
                check(left.Files.Length==2&&right.Files.Length==2&&left.Files[1]==right.Files[0]&&Page(left.Files[1],1),"same middle page");
                var all=ArchiveSource.AdvanceComicWindow(right,-1,false,token);
                check(all.Files.SequenceEqual(ArchiveSource.AdvanceComicWindow(left,1,false,token).Files)&&all.Files.Length==3,"reverse order");
                check(first.First==0&&first.Last==0&&first.Files.Length==1&&last.First==2&&last.Files.Length==1,"old windows stable");

                string broken=Path.Combine(folder,"bad-crc.cbc");
                DamageMiddle(data);
                File.WriteAllBytes(broken,data);
                var head=ArchiveSource.OpenComicWindow(broken,true,Formats,null,token);
                var rest=ArchiveSource.AdvanceComicWindow(head,1,false,token);
                check(rest.Last==2&&rest.Files.Length==2&&Page(rest.Files[0],0)&&Page(rest.Files[1],2),"CRC skips damaged middle");
                check(!head.Partial&&rest.Partial&&ArchiveSource.IncompleteBook(broken),"discovered damage reaches both warning paths");
                check(Spools()==2&&(long)Field("pendingVolumeBytes")==0,"no damaged spool");
                using(var loan=(ArchiveSource.Lease)typeof(ArchiveSource).GetMethod("Cached",PrivateStatic)
                    .Invoke(null,new object[]{head.Identity+"|a.cbz"})) {
                    check(loan!=null&&!Pressure(0,100)&&Spools()==1&&File.Exists(loan.Path),"active lease survives pressure");
                }
                check(!Pressure(0,100)&&Spools()==0,"space recovered after lease");
                check(Pressure(8L<<30,5L<<30),"volume over 4 GiB admitted with room");
                string empty=Path.Combine(folder,"empty-tail.cbc");
                File.WriteAllBytes(empty,Collection(emptyTail:true));
                var two=ArchiveSource.OpenComicWindow(empty,true,Formats,null,token);
                var edge=ArchiveSource.AdvanceComicWindow(two,1,true,token);
                check(two.Files.Length==2&&edge.Files==two.Files&&!edge.Has(1)&&!edge.Partial&&Page(edge.Files[1],1),
                    "empty tail leaves a known real last page");
                string missing=Path.Combine(folder,"missing.cbc");
                File.WriteAllBytes(missing,Collection(missing:true));
                var partial=ArchiveSource.OpenComicWindow(missing,true,Formats,null,token);
                var expanded=ArchiveSource.CompleteComicWindow(partial,token);
                check(partial.Partial&&expanded.Partial&&expanded.Files.Length==3&&ArchiveSource.IncompleteBook(missing)&&
                    ArchiveSource.CompleteEntryNames(missing)==null,"missing manifest entry keeps readable order and uncertainty");
                File.WriteAllBytes(missing,Collection());
                ArchiveSource.ComicWindow repaired;
                using(new ArchiveSource.RefreshScope())repaired=ArchiveSource.OpenComicWindow(missing,true,Formats,null,token);
                check(!repaired.Partial&&!ArchiveSource.IncompleteBook(missing),"repair and refresh clear warning");
                // Retire the old cache and abandon the rescan before the UI commits.
                using(new ArchiveSource.RefreshScope())ArchiveSource.OpenComicWindow(missing,true,Formats,null,token);
                var next=ArchiveSource.AdvanceComicWindow(repaired,1,false,token);
                check(next.Identity!=repaired.Identity&&next.Files.Length==2&&Page(next.Files[1],1)&&
                    ArchiveSource.CompleteComicWindow(repaired,token).Files.Length==3,"same physical book can rebind after abandoned refresh");
                var previous=File.GetLastWriteTimeUtc(missing);
                File.Move(missing,missing+".old");
                File.Copy(missing+".old",missing);
                File.SetLastWriteTimeUtc(missing,previous);
                using(new ArchiveSource.RefreshScope())ArchiveSource.OpenComicWindow(missing,true,Formats,null,token);
                bool stale=false;
                try {ArchiveSource.AdvanceComicWindow(next,1,false,token);}
                catch(IOException) {stale=true;}
                check(stale,"do not rebind a same-size same-time replacement");
                return count;
            } finally {Directory.Delete(folder,true);}
        }
    }
}
