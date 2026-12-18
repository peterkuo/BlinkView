using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace BlinkView {
 sealed partial class Viewer {
  const string ImportRating="從 XMP 讀取星等…",ExportRating="將星等寫入 XMP…",CopyPair="複製配對檔案…";
  enum Handoff { Read,Write,Raw,Jpeg,Both }
  sealed class HandoffPlan {
   sealed class Job {
    public CaptureSet Group;
    public string[] Photos,Parts;
    public string Identity;
    public int Stars;
   }
   readonly List<Job> jobs=new List<Job>();
   readonly List<string> skipped=new List<string>();
   readonly Dictionary<string,StarMark> received=new Dictionary<string,StarMark>(PicturePath.Comparer);
   Handoff action;
   string folder;
   internal int Count {get{return jobs.Count;}}
   internal int Done,Total;
   static bool Recoverable(Exception e) {
    return e is IOException||e is UnauthorizedAccessException||e is InvalidDataException||
      e is ArgumentException||e is NotSupportedException||e is System.Xml.XmlException||e is System.Security.SecurityException;
   }
   static void Require(bool ok){if(!ok)throw new InvalidDataException();}
   void Skip(string p) {if(skipped.Count<6)skipped.Add(p);}
   internal string Summary(bool finished) {
    int n=finished?Done:Count;
    return (finished?I18n.F("已完成 {0} 項，略過或失敗 {1} 項。",n,Total-n):
     I18n.F("符合 {0} 項，略過 {1} 項。要繼續嗎？",n,Total-n))+
     (skipped.Count>0?"\n\n"+String.Join("\n",skipped.Select(p=>"×  "+p)):"");
   }
   static bool Vacant(string folder,string source) {
    string target=Path.Combine(folder,Path.GetFileName(source));
    return !File.Exists(target)&&!Directory.Exists(target);
   }
   internal static HandoffPlan Prepare(string[] paths,Handoff mode,string folder,bool side,
     Dictionary<string,StarMark> stars,CancellationToken token) {
    bool copying=mode!=Handoff.Read&&mode!=Handoff.Write;
    if(copying)Require(new PickSession.LocalPaths().Safe(folder,true));
    var plan=new HandoffPlan{action=mode,folder=folder};
    var map=CaptureSet.Discover(paths,token);
    var targets=new Dictionary<string,List<Job>>(StringComparer.OrdinalIgnoreCase);
    foreach(var group in paths.Distinct(PicturePath.Comparer).GroupBy(p=>map.ContainsKey(p)?map[p]:null)) {
     token.ThrowIfCancellationRequested();
     var g=group.Key;
     if(g==null) {foreach(string p in group){plan.Total++;plan.Skip(p);}continue;}
     plan.Total++;
     try {
      Require(!g.Ambiguous);
      var j=new Job{Group=g,Photos=group.ToArray()};
      if(copying) {
       var list=new List<string>();
       if(mode!=Handoff.Jpeg)list.Add(g.Raw);
       if(mode!=Handoff.Raw)list.Add(g.Jpeg);
       if(side&&g.Stamp(g.Sidecar)!=null)list.Add(g.Sidecar);
       Require(list.All(p=>p!=null&&Vacant(folder,p)));
       j.Parts=list.ToArray();
       foreach(var p in list) {
        string key=Path.GetFileNameWithoutExtension(p);
        List<Job> same;
        if(!targets.TryGetValue(key,out same))targets.Add(key,same=new List<Job>());
        if(!same.Contains(j))same.Add(j);
       }
      } else {
       Require(g.PrivateRaw);
       int current=PhotoRatingXmp.ReadChecked(g.Sidecar,out j.Identity);
       Require(current>=0);
       if(mode==Handoff.Read) {
        Require(!String.IsNullOrEmpty(j.Identity));
        j.Stars=current;
       } else {
        // Only a selected photo may supply the value. A conflicting or
        // replaced mate still vetoes writing their shared RAW sidecar.
        string rated=j.Photos.FirstOrDefault(stars.ContainsKey);
        Require(rated!=null);
        j.Stars=stars[rated].Value;
        foreach(string photo in new[]{g.Raw,g.Jpeg}) {
         StarMark mark;
         if(photo!=null&&stars.TryGetValue(photo,out mark))
          Require(mark.Value==j.Stars&&mark.Identity==g.Stamp(photo).SessionIdentity());
        }
       }
      }
      plan.jobs.Add(j);
     } catch(Exception ex){if(!Recoverable(ex))throw;plan.Skip(group.First());}
    }
    if(copying)plan.jobs.RemoveAll(j=>{
     if(targets[Path.GetFileNameWithoutExtension(j.Parts[0])].Count==1)return false;
     plan.Skip(j.Photos[0]);return true;
    });
    return plan;
   }
   void CopyFiles(Job j,CancellationToken token) {
    var ready=new List<KeyValuePair<string,string>>();
    try {
     foreach(var p in j.Parts) {
      var stage=Path.Combine(folder,".blinkview-"+Guid.NewGuid().ToString("N")+".tmp");
      using(var from=new FileStream(p,FileMode.Open,FileAccess.Read,FileShare.Read)) {
       Require(FileStamp.Same(j.Group.Stamp(p),FileStamp.FromHandle(from.SafeFileHandle)));
       using(var to=new FileStream(stage,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
        ready.Add(new KeyValuePair<string,string>(stage,Path.Combine(folder,Path.GetFileName(p))));
        byte[] buffer=new byte[131072];
        int n;
        while((n=from.Read(buffer,0,buffer.Length))>0){token.ThrowIfCancellationRequested();to.Write(buffer,0,n);}
       }
       File.SetLastWriteTimeUtc(stage,File.GetLastWriteTimeUtc(p));
      }
     }
     token.ThrowIfCancellationRequested();
     Require(j.Parts.All(p=>Vacant(folder,p)));
     // No overwrite. A failure publishing a later file must never delete
     // anything already visible to another application.
     while(ready.Count>0){var pair=ready[0];File.Move(pair.Key,pair.Value);ready.RemoveAt(0);}
    } finally {
     foreach(var pair in ready) {
      try {File.Delete(pair.Key);}catch(IOException){}catch(UnauthorizedAccessException){}
     }
    }
   }
   internal void Execute(CancellationToken token) {
    if(folder!=null)Require(new PickSession.LocalPaths().Safe(folder,true));
    var fresh=CaptureSet.Discover(jobs.SelectMany(j=>j.Photos).ToArray(),token);
    foreach(var j in jobs) {
     token.ThrowIfCancellationRequested();
     try {
      CaptureSet g;
      Require(fresh.TryGetValue(j.Photos[0],out g)&&j.Group.Same(g));
      if(j.Parts!=null)CopyFiles(j,token);
      else using(var file=File.Open(g.Raw,FileMode.Open,FileAccess.Read,FileShare.Read)) {
       Require(FileStamp.Same(g.Stamp(g.Raw),FileStamp.FromHandle(file.SafeFileHandle)));
       if(action==Handoff.Write)PhotoRatingXmp.WriteChecked(g.Sidecar,j.Stars,j.Identity);
       else {
        string identity;
        Require(PhotoRatingXmp.ReadChecked(g.Sidecar,out identity)==j.Stars&&j.Identity==identity);
        foreach(var path in j.Photos)received[path]=new StarMark(j.Stars,g.Stamp(path).SessionIdentity());
       }
      }
      Done++;
     }catch(Exception ex){if(!Recoverable(ex))throw;Skip(j.Photos[0]);}
    }
   }
   public void Apply(Viewer viewer) {
    if(received.Count==0)return;
    foreach(var p in received)viewer.photoStars[p.Key]=p.Value;
    viewer.starsDirty=true;viewer.PicksChanged();viewer.UpdateInfo();
   }
  }

  void HandoffFiles(string[] paths,Handoff mode,bool side=false) {
   if(paths.Length==0||!CanOrganize()||(mode==Handoff.Write&&settings.ReadOnlyReview))return;
   var valid=PickSessionGuard();
   bool copying=mode!=Handoff.Read&&mode!=Handoff.Write;
   string title=I18n.T(copying?CopyPair:mode==Handoff.Read?ImportRating:ExportRating);
   string folder=null;
   HandoffPlan plan=null;
   try {
    if(copying)using(var select=new System.Windows.Forms.FolderBrowserDialog {Description=title}) {
     if(select.ShowDialog()!=System.Windows.Forms.DialogResult.OK||!valid())return;
     folder=select.SelectedPath;
    }
    var marks=new Dictionary<string,StarMark>(photoStars,PicturePath.Comparer);
    if(!RunPickSessionJob(this,t=>Task.Run(()=>plan=HandoffPlan.Prepare(paths,mode,folder,side,marks,t),t))||!valid())return;
    if(plan.Count==0) {MessageBox.Show(this,I18n.T("未找到可處理的配對。請檢查缺檔、同名衝突及存取權限。")+"\n"+plan.Summary(true),title);return;}
    string hint=copying?I18n.T("同名檔案不覆寫，配對有歧義時略過。")+"\n"+folder:
     mode==Handoff.Read?I18n.T("從目前清單的 RAW 旁檔讀取，會取代對應的本機星等。"):
     I18n.T("只寫入已評分照片對應的 RAW 旁檔。請先同步後製軟體中的變更。");
    if(MessageBox.Show(this,hint+"\n\n"+plan.Summary(false),title,MessageBoxButton.OKCancel,
         MessageBoxImage.Question,MessageBoxResult.Cancel)!=MessageBoxResult.OK||!valid()||!CanOrganize())return;
    bool completed=RunPickSessionJob(this,t=>Task.Run(()=>plan.Execute(t),t));
    if(mode==Handoff.Read) {
     if(!completed||!valid())return;
     plan.Apply(this);
    }
    if(IsVisible)MessageBox.Show(this,plan.Summary(true),title);
   }catch(Exception ex){
    if(IsVisible)MessageBox.Show(this,ex.Message,title,MessageBoxButton.OK,MessageBoxImage.Warning);
   }
  }
 }
}
