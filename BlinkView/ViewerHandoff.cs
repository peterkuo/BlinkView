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
   const int MaxExamples=6;
   readonly List<string> examples=new List<string>();
   readonly Dictionary<string,StarMark> received=new Dictionary<string,StarMark>(PicturePath.Comparer);
   Handoff action;
   string folder;
   internal int Count {get{return jobs.Count;}}
   internal int Done,Total,Failed,Copied,Verified;
   internal int Skipped {get{return Total-Count;}}
   internal int Pending {get{return Count-Done-Failed;}}
   bool cancelled;
   static bool Recoverable(Exception e) {
    return e is IOException||e is UnauthorizedAccessException||e is InvalidDataException||
      e is ArgumentException||e is NotSupportedException||e is System.Xml.XmlException||e is System.Security.SecurityException;
   }
   sealed class Problem:IOException {
    public Problem(string reason):base(reason){}
   }
   static void Require(bool ok) {
    if(!ok)throw new Problem(I18n.T("檔案已變更或無法核對"));
   }
   static string Reason(Exception ex) {
    if(ex is Problem)return ex.Message;
    if(ex is UnauthorizedAccessException||ex is System.Security.SecurityException)
     return I18n.T("檔案唯讀或權限不足");
    if(ex is InvalidDataException||ex is System.Xml.XmlException||ex is System.Text.DecoderFallbackException)
     return I18n.T("XMP 格式或星等不支援");
    return I18n.T("無法讀寫檔案");
   }
   void Example(string path,string reason,bool failure=false) {
    // Keep the preflight sample bounded, but always show runtime failures first.
    if(!failure&&examples.Count>=MaxExamples)return;
    string line="×  "+reason+" — "+path;
    if(failure)examples.Insert(0,line);else examples.Add(line);
    if(examples.Count>MaxExamples)examples.RemoveAt(MaxExamples);
   }
   internal void Finish(bool completed) {
    cancelled=!completed;
    // A cancelled or stale import must never apply even the already read groups.
    if(cancelled&&action==Handoff.Read){received.Clear();Done=0;}
   }
   internal string Summary(bool finished) {
    string s=finished?I18n.F("已完成 {0} 項，略過 {1} 項，失敗 {2} 項，未處理 {3} 項。",Done,Skipped,Failed,Pending):
     I18n.F("符合 {0} 項，略過 {1} 項。要繼續嗎？",Count,Skipped);
    if(finished&&cancelled) {
     if(action==Handoff.Read)s=I18n.T("未套用本次讀取的星等。")+"\n"+s;
     else if(Pending>0)s=I18n.T("已取消剩餘項目")+"\n"+s;
    }
    if(finished&&folder!=null)s+="\n"+I18n.F("已複製 {0} 個檔案，核對通過 {1} 個。",Copied,Verified)+"\n"+folder;
    if(examples.Count>0)s+="\n\n"+String.Join("\n",examples);
    int omitted=Skipped+Failed-examples.Count;
    if(omitted>0)s+="\n"+I18n.F("另有 {0} 項未列出。",omitted);
    return s;
   }
   // A foreign mate can change the meaning of a copy even if its own
   // extension was not requested. Only accept members this job published.
   static void CheckDestination(string folder,CaptureSet group,Dictionary<string,FileStamp> published=null) {
    int count=0;
    foreach(string path in group.DestinationMembers(folder)) {
     FileStamp own;
     if(published==null||!published.TryGetValue(path,out own))
      throw new Problem(I18n.T("目的地已有同名檔案或資料夾"));
     Require(FileStamp.Same(own,FileStamp.ReadPhysical(path)));
     count++;
    }
    if(published!=null)Require(count==published.Count);
   }
   static bool UsableFolder(string path) {
    try {return new PickSession.LocalPaths().Safe(path,true);}
    catch(Exception ex){if(!Recoverable(ex))throw;return false;}
   }
   internal static HandoffPlan Prepare(string[] paths,Handoff mode,string folder,bool side,
     Dictionary<string,StarMark> stars,CancellationToken token) {
    bool copying=mode!=Handoff.Read&&mode!=Handoff.Write;
    if(copying&&!UsableFolder(folder))throw new Problem(I18n.T("目的資料夾無法使用"));
    var plan=new HandoffPlan{action=mode,folder=folder};
    var map=CaptureSet.Discover(paths,token);
    var targets=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
    foreach(var group in paths.Distinct(PicturePath.Comparer).GroupBy(p=>map.ContainsKey(p)?map[p]:null)) {
     token.ThrowIfCancellationRequested();
     var g=group.Key;
     if(g==null) {foreach(string p in group){plan.Total++;plan.Example(p,I18n.T("來源不支援或無法存取"));}continue;}
     plan.Total++;
     try {
      if(g.Ambiguous)throw new Problem(I18n.T("同名配對不明或無法核對"));
      var j=new Job{Group=g,Photos=group.ToArray()};
      if(copying) {
       var list=new List<string>();
       if(mode!=Handoff.Jpeg) {
        if(g.Raw==null)throw new Problem(I18n.T("缺少 RAW"));
        list.Add(g.Raw);
       }
       if(mode!=Handoff.Raw) {
        if(g.Jpeg==null)throw new Problem(I18n.T("缺少 JPEG"));
        list.Add(g.Jpeg);
       }
       if(side&&g.Stamp(g.Sidecar)!=null)list.Add(g.Sidecar);
       CheckDestination(folder,g);
       j.Parts=list.ToArray();
       string key=Path.GetFileName(g.Stem);
       int count;
       targets.TryGetValue(key,out count);
       targets[key]=count+1;
      } else {
       if(g.Raw==null)throw new Problem(I18n.T("缺少 RAW"));
       if(!g.PrivateRaw)throw new Problem(I18n.T("不支援 DNG 旁檔"));
       int current=PhotoRatingXmp.ReadChecked(g.Sidecar,out j.Identity);
       if(current<0)throw new Problem(I18n.T("XMP 格式或星等不支援"));
       if(mode==Handoff.Read) {
        if(String.IsNullOrEmpty(j.Identity))throw new Problem(I18n.T("缺少 XMP 旁檔"));
        j.Stars=current;
       } else {
        // Only a selected photo may supply the value. A conflicting or
        // replaced mate still vetoes writing their shared RAW sidecar.
        string rated=j.Photos.FirstOrDefault(stars.ContainsKey);
        if(rated==null)throw new Problem(I18n.T("所選照片尚未評分"));
        j.Stars=stars[rated].Value;
        foreach(string photo in new[]{g.Raw,g.Jpeg}) {
         StarMark mark;
         if(photo!=null&&stars.TryGetValue(photo,out mark)) {
          if(mark.Value!=j.Stars)throw new Problem(I18n.T("配對照片的星等不一致"));
          Require(mark.Identity==g.Stamp(photo).SessionIdentity());
         }
        }
       }
      }
      plan.jobs.Add(j);
     } catch(Exception ex){if(!Recoverable(ex))throw;plan.Example(group.First(),Reason(ex));}
    }
    if(copying)plan.jobs.RemoveAll(j=>{
     if(targets[Path.GetFileName(j.Group.Stem)]==1)return false;
     plan.Example(j.Photos[0],I18n.T("多組照片的目的檔名衝突"));return true;
    });
    return plan;
   }
   internal void CheckSelection(Dictionary<string,FileStamp> selected) {
    jobs.RemoveAll(j=>{
     foreach(string path in j.Photos) {
      FileStamp stamp;
      if(selected.TryGetValue(path,out stamp)&&FileStamp.Same(stamp,j.Group.Stamp(path)))continue;
      Example(path,I18n.T("檔案已變更或無法核對"));
      return true;
     }
     return false;
    });
   }
   void CopyFiles(Job j,CancellationToken token) {
    var ready=new List<KeyValuePair<string,string>>();
    var published=new Dictionary<string,FileStamp>(StringComparer.OrdinalIgnoreCase);
    CheckDestination(folder,j.Group);
    try {
     foreach(var p in j.Parts) {
      token.ThrowIfCancellationRequested();
      var stage=Path.Combine(folder,".blinkview-"+Guid.NewGuid().ToString("N")+".tmp");
      using(var from=new FileStream(p,FileMode.Open,FileAccess.Read,FileShare.Read)) {
       Require(FileStamp.Same(j.Group.Stamp(p),FileStamp.FromHandle(from.SafeFileHandle)));
       using(var to=new FileStream(stage,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
        ready.Add(new KeyValuePair<string,string>(stage,Path.Combine(folder,Path.GetFileName(p))));
        byte[] buffer=new byte[131072];
        int n;
        while((n=from.Read(buffer,0,buffer.Length))>0){token.ThrowIfCancellationRequested();to.Write(buffer,0,n);}
        Require(to.Length==j.Group.Stamp(p).Length);
       }
       File.SetLastWriteTimeUtc(stage,File.GetLastWriteTimeUtc(p));
      }
     }
     token.ThrowIfCancellationRequested();
     // No overwrite. A failure publishing a later file must never delete
     // anything already visible to another application.
     while(ready.Count>0) {
      var pair=ready[0];
      var staged=FileStamp.ReadPhysical(pair.Key);
      Require(staged!=null);
      CheckDestination(folder,j.Group,published);
      File.Move(pair.Key,pair.Value);
      ready.RemoveAt(0);
      Copied++;
      // Rename changes NTFS change time. Verify file ID, length and last-write time.
      var stamp=FileStamp.ReadPhysical(pair.Value);
      Require(staged.SameFile(stamp));
      published.Add(pair.Value,stamp);
      Verified++;
     }
     CheckDestination(folder,j.Group,published);
    } finally {
     foreach(var pair in ready) {
      try {File.Delete(pair.Key);}catch(IOException){}catch(UnauthorizedAccessException){}
     }
    }
   }
   internal void Execute(CancellationToken token) {
    token.ThrowIfCancellationRequested();
    if(folder!=null&&!UsableFolder(folder)) {
     Failed=Count;
     Example(folder,I18n.T("目的資料夾無法使用"),true);
     return;
    }
    var fresh=CaptureSet.Discover(jobs.SelectMany(j=>j.Photos).ToArray(),token);
    ExecuteMatched(token,fresh);
   }
   internal void ExecuteMatched(CancellationToken token,Dictionary<string,CaptureSet> fresh) {
    foreach(var j in jobs) {
     token.ThrowIfCancellationRequested();
     int before=Copied;
     var leases=new List<IDisposable>();
     try {
      CaptureSet g;
      Require(fresh.TryGetValue(j.Photos[0],out g)&&j.Group.Same(g));
      // Keep the selected representative stable even when delivering only its mate.
      foreach(var photo in j.Photos)leases.Add(ExportBatch.GuardSource(photo,g.Stamp(photo)));
      if(j.Parts!=null)CopyFiles(j,token);
      else using(var file=File.Open(g.Raw,FileMode.Open,FileAccess.Read,FileShare.Read)) {
       Require(FileStamp.Same(g.Stamp(g.Raw),FileStamp.FromHandle(file.SafeFileHandle)));
       if(action==Handoff.Write) {
        PhotoRatingXmp.WriteChecked(g.Sidecar,j.Stars,j.Identity);
        string identity;
        int saved=PhotoRatingXmp.ReadChecked(g.Sidecar,out identity);
        // Explicitly clearing an absent rating does not create an empty sidecar.
        Require(saved==j.Stars&&(identity.Length!=0||(j.Stars==0&&j.Identity.Length==0)));
       }
       else {
        string identity;
        Require(PhotoRatingXmp.ReadChecked(g.Sidecar,out identity)==j.Stars&&j.Identity==identity);
        foreach(var path in j.Photos)received[path]=new StarMark(j.Stars,g.Stamp(path).SessionIdentity());
       }
      }
      Done++;
     } catch(Exception ex) {
      if(!Recoverable(ex))throw;
      Failed++;
      string reason=Reason(ex);
      if(Copied>before)reason=I18n.T("已輸出部分檔案，請核對目的資料夾")+" · "+reason;
      Example(j.Photos[0],reason,true);
     } finally {foreach(var lease in leases)lease.Dispose();}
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
    var selected=mode==Handoff.Read?null:CapturePickStamps(paths);
    if(!RunPickSessionJob(this,t=>Task.Run(()=>{
     plan=HandoffPlan.Prepare(paths,mode,folder,side,marks,t);
     if(selected!=null)plan.CheckSelection(selected);
    },t))||!valid())return;
    if(plan.Count==0) {MessageBox.Show(this,I18n.T("未找到可處理的配對。請檢查缺檔、同名衝突及存取權限。")+"\n"+plan.Summary(true),title);return;}
    string hint=copying?I18n.T("同名檔案不覆寫，配對有歧義時略過。")+"\n"+folder:
     mode==Handoff.Read?I18n.T("從目前清單的 RAW 旁檔讀取，會取代對應的本機星等。"):
     I18n.T("只寫入已評分照片對應的 RAW 旁檔。請先同步後製軟體中的變更。");
    if(MessageBox.Show(this,hint+"\n\n"+plan.Summary(false),title,MessageBoxButton.OKCancel,
         MessageBoxImage.Question,MessageBoxResult.Cancel)!=MessageBoxResult.OK||!valid()||!CanOrganize())return;
    bool completed=RunPickSessionJob(this,t=>Task.Run(()=>plan.Execute(t),t));
    plan.Finish(completed&&(mode!=Handoff.Read||valid()));
    if(mode==Handoff.Read)plan.Apply(this);
    if(IsVisible)MessageBox.Show(this,plan.Summary(true),title);
   }catch(Exception ex){
    if(IsVisible)MessageBox.Show(this,ex.Message,title,MessageBoxButton.OK,MessageBoxImage.Warning);
   }
  }
 }
}
