using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Globalization;
using System.Collections.Generic;
namespace BlinkView {
    sealed class RecentFolders {
        // Coordinates are relative to the image or PDF page. Width is in physical screen pixels.
        internal sealed class ReadingPosition {
            public string Page;
            public double X,Y,Width,PixelWidth,PixelHeight,ReferenceWidth,Scale;
            public bool Fit,Strip,Flip,Fill;
            public int Rotation;
            public bool Same(ReadingPosition other) {
                return other!=null&&Page==other.Page&&Fit==other.Fit&&Strip==other.Strip&&Flip==other.Flip&&Fill==other.Fill&&Rotation==other.Rotation&&
                    Math.Abs(X-other.X)<0.000001&&Math.Abs(Y-other.Y)<0.000001&&
                    Math.Abs(Width-other.Width)<0.01&&PixelWidth==other.PixelWidth&&PixelHeight==other.PixelHeight&&
                    ReferenceWidth==other.ReferenceWidth&&Scale==other.Scale;
            }
            public string Serialize() {
                return String.Join(",",new[]{X,Y,Width,PixelWidth,PixelHeight,ReferenceWidth,Scale}.Select(n=>n.ToString("R",CultureInfo.InvariantCulture)))+
                    ","+(Fit?"1":"0")+","+(Strip?"1":"0")+","+Rotation.ToString(CultureInfo.InvariantCulture)+","+(Flip?"1":"0")+","+(Fill?"1":"0");
            }
            public static ReadingPosition Parse(string page,string text) {
                string[] v=text.Split(','); if(v.Length!=12)return null;
                var n=new double[7];
                for(int i=0;i<n.Length;i++)if(!Double.TryParse(v[i],NumberStyles.Float,CultureInfo.InvariantCulture,out n[i])||
                    Double.IsNaN(n[i])||Double.IsInfinity(n[i])||n[i]<0)return null;
                if(n[0]>1||n[1]>1||n[2]<=0||n[3]<=0||n[4]<=0)return null;
                int rotation;
                if(!Int32.TryParse(v[9],out rotation)||rotation<0||rotation>270||rotation%90!=0)return null;
                return new ReadingPosition{Page=page,X=n[0],Y=n[1],Width=n[2],PixelWidth=n[3],PixelHeight=n[4],
                    ReferenceWidth=n[5],Scale=n[6],Fit=v[7]=="1",Strip=v[8]=="1",Rotation=rotation,Flip=v[10]=="1",Fill=v[11]=="1"};
            }
        }
        public sealed class RecentItem {
            public string TargetPath,LastImagePath;
            public bool Recursive,IsArchive;
        }
        sealed class Entry {
            public string Page;
            public long Stamp;
            public ReadingPosition Position;
        }
        readonly string storage;
        long cleared;
        readonly Dictionary<string,Entry> entries=new Dictionary<string,Entry>(StringComparer.OrdinalIgnoreCase);
        readonly List<string> order=new List<string>();
        static string Encode(string s) {return Convert.ToBase64String(Encoding.UTF8.GetBytes(s));}
        static string Decode(string s) {return Encoding.UTF8.GetString(Convert.FromBase64String(s));}
        static string Key(string folder,bool recursive) {return (recursive?"R|":"F|")+Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);}
        static string ArchiveKey(string archive) {return "A|"+Path.GetFullPath(archive);}
        public RecentFolders(string file) {storage=file;}
        void Load() {
            entries.Clear();order.Clear();cleared=0;
            if(!File.Exists(storage)||new FileInfo(storage).Length>4*1024*1024)return;
            // Readers must allow replacement of the journal by another viewer.
            using(var stream=new FileStream(storage,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
            using(var reader=new StreamReader(stream,Encoding.UTF8)) {
              for(int row=0;entries.Count<200&&row<201;row++) {
                string line=reader.ReadLine();if(line==null)break;
                var p=line.Split('\t');if(p.Length<2)continue;
                if(row==0&&p[0]=="#clear") {
                    long.TryParse(p[1],NumberStyles.Integer,CultureInfo.InvariantCulture,out cleared);
                    continue;
                }
                try {
                    string k=Decode(p[0]);var e=new Entry{Page=Decode(p[1])};
                    if(p.Length>=3)Int64.TryParse(p[2],out e.Stamp);
                    if(p.Length>=4)e.Position=ReadingPosition.Parse(e.Page,p[3]);
                    entries[k]=e;order.RemoveAll(i=>String.Equals(i,k,StringComparison.OrdinalIgnoreCase));order.Add(k);
                } catch(FormatException) {}
              }
            }
        }
        bool Access(Action action,bool write=false) {
            try {
                if(!write){Load();action();return true;}
                using(var mutex=new Mutex(false,@"Local\BlinkView.RecentFolders.Write"+PackagePaths.Scope)) {
                    try {if(!mutex.WaitOne(500))return false;} catch(AbandonedMutexException) {}
                    try {Load();action();return true;} finally {mutex.ReleaseMutex();}
                }
            } catch(IOException) {return false;} catch(UnauthorizedAccessException) {return false;}
        }
        Entry Read(string key) {Entry e=null;Access(()=>entries.TryGetValue(key,out e));return e;}
        public string Get(string folder,bool recursive) {var e=Read(Key(folder,recursive));return e==null?null:e.Page;}
        public string GetArchive(string archive) {var e=Read(ArchiveKey(archive));return e==null?null:e.Page;}
        public string GetReadingPage(string source,bool? recursive,out ReadingPosition position) {
            var e=Read(recursive.HasValue?Key(source,recursive.Value):ArchiveKey(source));
            position=e==null?null:e.Position;return e==null?null:e.Page;
        }
        public void Put(string folder,bool recursive,string path) {Save(Key(folder,recursive),path,null,DateTime.UtcNow.Ticks);}
        public void PutArchive(string archive,string path) {Save(ArchiveKey(archive),path,null,DateTime.UtcNow.Ticks);}
        public void PutFromSingleImage(string folder,bool recursive,string path) {Save(Key(folder,recursive),path,null,DateTime.UtcNow.Ticks,true);}
        public bool PutPosition(string source,bool? recursive,ReadingPosition point,long stamp) {
            return Save(recursive.HasValue?Key(source,recursive.Value):ArchiveKey(source),point.Page,point,stamp);
        }
        public void PutObserved(string source,bool? recursive,string path,long stamp,bool fromSingleImage) {
            Save(recursive.HasValue?Key(source,recursive.Value):ArchiveKey(source),path,null,stamp,fromSingleImage);
        }
        bool Save(string key,string path,ReadingPosition point,long stamp,bool keepFolderPosition=false) {
            return Access(()=>{
                if(stamp<=cleared)return;
                Entry old;if(entries.TryGetValue(key,out old)&&(old.Stamp>stamp||keepFolderPosition&&old.Position!=null))return;
                entries[key]=new Entry{Page=path,Position=point,Stamp=stamp};
                order.RemoveAll(k=>k.Equals(key,StringComparison.OrdinalIgnoreCase));order.Add(key);
                while(order.Count>200){entries.Remove(order[0]);order.RemoveAt(0);}
                Persist();
            },true);
        }
        void Persist() {
            Directory.CreateDirectory(Path.GetDirectoryName(storage));
            string tmp=storage+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {
                var rows=order.Select(k=>{
                    Entry e=entries[k];return Encode(k)+"\t"+Encode(e.Page)+"\t"+e.Stamp.ToString(CultureInfo.InvariantCulture)+
                        (e.Position==null?"":"\t"+e.Position.Serialize());
                });
                File.WriteAllLines(tmp,cleared==0?rows:new[]{"#clear\t"+cleared.ToString(CultureInfo.InvariantCulture)}.Concat(rows));
                if(File.Exists(storage))File.Replace(tmp,storage,null);else File.Move(tmp,storage);
            } finally {if(File.Exists(tmp))File.Delete(tmp);}
        }
        // Reload this marker under the writer mutex before accepting a pending checkpoint.
        public bool Clear() {
            return Access(()=>{
                entries.Clear();order.Clear();
                cleared=DateTime.UtcNow.Ticks;
                Persist();
            },true);
        }
        public RecentItem[] ListRecent(int maxCount) {
            var list=new List<RecentItem>();
            Access(()=>{
                var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for(int i=order.Count-1;i>=0&&list.Count<maxCount;i--) {
                    string k=order[i];if(k.Length<3||k[1]!='|')continue;
                    string target=k.Substring(2);bool arc=k[0]=='A';
                    // Keep the original journal keys compatible, but never open a drive-relative path.
                    if(!arc&&target.Length==2&&target[1]==':')target+=Path.DirectorySeparatorChar;
                    // Do not contact offline shares from the menu or during startup.
                    if(!seen.Add(target))continue;
                    list.Add(new RecentItem{TargetPath=target,LastImagePath=entries[k].Page,Recursive=k[0]=='R',IsArchive=arc});
                }
            });
            return list.ToArray();
        }
    }
}
