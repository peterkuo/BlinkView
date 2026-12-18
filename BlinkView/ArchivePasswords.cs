using System;using System.IO;using System.Linq;using System.Text;using System.Collections.Generic;using System.Security.Cryptography;using System.Threading;using System.Diagnostics;
namespace BlinkView {
 sealed class ArchivePasswordException:IOException {public ArchivePasswordException():base("檔案需要密碼；密碼錯誤或資料損壞。可重新輸入密碼。") {}}
 sealed class PasswordChoice {public string Password;public bool Remember,Common,Deferred,Continue;public string Note;public bool ShowPlain;}
 sealed class CommonPasswordEntry {public string Password;public string Note;public bool ShowPlain;}
 sealed class PasswordCandidate {public string Password,Name;public bool SavedForFile,Common;}
 sealed class ArchiveScope:IDisposable {
  [ThreadStatic] public static bool Interactive;[ThreadStatic] public static CancellationToken Token;
  [ThreadStatic] public static bool CandidatesTimedOut;
  readonly bool old;readonly CancellationToken prior;
  public ArchiveScope(bool interactive,CancellationToken token) {old=Interactive;prior=Token;Interactive=interactive;Token=token;}
  public void Dispose() {Interactive=old;Token=prior;}
 }
 sealed class PasswordVault {
  const int Limit=4*1024*1024;
  public const int CommonLimit=200;
  const int UsageLimit=1024;
  sealed class Usage {
   public string Password,Scope;
   public long Recent;
   public int Count;
  }
  readonly object gate=new object();readonly string path;readonly Func<byte[],byte[]> protect,unprotect;
  Dictionary<string,string> saved=new Dictionary<string,string>(StringComparer.Ordinal);List<string> common=new List<string>();List<string> commonNotes=new List<string>();List<bool> commonPlain=new List<bool>();bool enabled;
  readonly List<Usage> usage=new List<Usage>();
  public string Warning {get;private set;}
  public PasswordVault(string file,Func<byte[],byte[]> enc,Func<byte[],byte[]> dec) {path=Path.GetFullPath(file);protect=enc;unprotect=dec;try{using(LockFile())Load();}catch{Warning="密碼庫忙碌或無法讀取；可使用本次密碼，稍後再開啟密碼管理。";}}
  public static PasswordVault WindowsVault() {return new PasswordVault(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"BlinkView","archive-passwords.dat"),b=>ProtectedData.Protect(b,null,DataProtectionScope.CurrentUser),b=>ProtectedData.Unprotect(b,null,DataProtectionScope.CurrentUser));}
  sealed class MutexLease:IDisposable {readonly Mutex mutex;public MutexLease(string name,int timeout){mutex=new Mutex(false,name);try{if(!mutex.WaitOne(timeout)){mutex.Dispose();throw new IOException("密碼庫正由另一個程序使用，請稍後重試。");}}catch(AbandonedMutexException){}}public void Dispose(){mutex.ReleaseMutex();mutex.Dispose();}}
  IDisposable LockFile(int timeout=15000){using(var h=SHA256.Create())return new MutexLease("BlinkView.PasswordVault."+BitConverter.ToString(h.ComputeHash(Encoding.UTF8.GetBytes(path.ToUpperInvariant()))).Replace("-",""),timeout);}
  string CommonVersion(){using(var m=new MemoryStream()) {using(var w=new BinaryWriter(m,Encoding.UTF8,true)){w.Write(enabled);for(int i=0;i<common.Count;i++){w.Write(common[i]);w.Write(i<commonNotes.Count?(commonNotes[i]??""):"");w.Write(i<commonPlain.Count&&commonPlain[i]);}}using(var h=SHA256.Create())return Convert.ToBase64String(h.ComputeHash(m.ToArray()));}}
  public string Revision {get{lock(gate)return CommonVersion();}}
  void Load() {
   Reset();
   Warning=null;
   try {
    if(!File.Exists(path))return;
    if(new FileInfo(path).Length>Limit)throw new InvalidDataException();
    byte[] bytes=unprotect(File.ReadAllBytes(path));
    try {
     using(var r=new BinaryReader(new MemoryStream(bytes),Encoding.UTF8)) {
      int ver=r.ReadInt32();
      if(ver<36||ver>38)throw new InvalidDataException();
      enabled=r.ReadBoolean();
      int n=r.ReadInt32();
      if(n<0||n>10000)throw new InvalidDataException();
      for(int i=0;i<n;i++)saved.Add(r.ReadString(),r.ReadString());
      n=r.ReadInt32();
      if(n<0||n>CommonLimit)throw new InvalidDataException();
      for(int i=0;i<n;i++) {
       common.Add(r.ReadString());
       commonNotes.Add(ver>=37?r.ReadString():"");
       commonPlain.Add(ver>=38&&r.ReadBoolean());
      }
      if(ver==38&&r.BaseStream.Position<r.BaseStream.Length) {
       n=r.ReadInt32();
       if(n<0||n>UsageLimit)throw new InvalidDataException();
       for(int i=0;i<n;i++) {
        int index=r.ReadInt32();
        if(index<0||index>=common.Count)throw new InvalidDataException();
        usage.Add(new Usage{Password=common[index],Scope=r.ReadString(),Recent=r.ReadInt64(),Count=r.ReadInt32()});
       }
      }
     }
    } finally {Array.Clear(bytes,0,bytes.Length);}
   } catch {
    Reset();
    Warning="已存密碼無法讀取，仍可使用本次密碼；不會自動覆寫原密碼庫。";
   }
  }
  void Reset() {
   saved.Clear();common.Clear();commonNotes.Clear();commonPlain.Clear();usage.Clear();enabled=false;
  }
  void Save() {
   byte[] bytes;
   using(var m=new MemoryStream()) {
    using(var w=new BinaryWriter(m,Encoding.UTF8,true)) {
     // Version 38 readers consume the original rows and ignore the optional history.
     w.Write(38);
     w.Write(enabled);
     w.Write(saved.Count);
     foreach(var p in saved){w.Write(p.Key);w.Write(p.Value);}
     w.Write(common.Count);
     for(int i=0;i<common.Count;i++){w.Write(common[i]);w.Write(commonNotes[i]);w.Write(commonPlain[i]);}
     w.Write(usage.Count);
     foreach(var entry in usage) {
      w.Write(common.IndexOf(entry.Password));w.Write(entry.Scope);w.Write(entry.Recent);w.Write(entry.Count);
     }
    }
    bytes=m.ToArray();
   }
   byte[] encrypted;
   try {encrypted=protect(bytes);}finally {Array.Clear(bytes,0,bytes.Length);}
   if(encrypted.Length>Limit)throw new IOException("密碼庫已達 4 MiB 容量上限；原資料未變更。");
   Directory.CreateDirectory(Path.GetDirectoryName(path));
   string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
   try {
    File.WriteAllBytes(temp,encrypted);
    if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
   } finally {if(File.Exists(temp))File.Delete(temp);}
  }
  public string[] EditCommon(out bool on,out string revision){lock(gate)using(LockFile()){Load();on=enabled;revision=CommonVersion();return common.ToArray();}}
  public CommonPasswordEntry[] EditCommonEntries(out bool on,out string revision){lock(gate)using(LockFile()){Load();on=enabled;revision=CommonVersion();var list=new CommonPasswordEntry[common.Count];for(int i=0;i<common.Count;i++)list[i]=new CommonPasswordEntry{Password=common[i],Note=i<commonNotes.Count?(commonNotes[i]??""):"",ShowPlain=i<commonPlain.Count&&commonPlain[i]};return list;}}
  public void Reload(){lock(gate)using(LockFile())Load();}
  static string FormatOf(string file) {
   string format=Path.GetExtension(file).ToLowerInvariant();
   if(format==".001") {
    string container=Path.GetExtension(Path.GetFileNameWithoutExtension(file)).ToLowerInvariant();
    if(container==".zip"||container==".7z"||container==".rar")return container;
   }
   return format;
  }
  static string FolderScope(string file,string format) {
   using(var h=SHA256.Create()) {
    var folder=Path.GetDirectoryName(Path.GetFullPath(file)).ToUpperInvariant();
    return format+"|"+Convert.ToBase64String(h.ComputeHash(Encoding.UTF8.GetBytes(folder)));
   }
  }
  public PasswordCandidate[] Candidates(string file,string key) {
   lock(gate)using(LockFile(150)) {
    Load();
    var result=new List<PasswordCandidate>();
    string remembered;
    if(saved.TryGetValue(key,out remembered)) {
     int index=common.IndexOf(remembered);
     result.Add(new PasswordCandidate{Password=remembered,SavedForFile=true,Common=index>=0,Name=index<0?null:commonNotes[index]});
    }
    if(!enabled)return result.ToArray();
    string format=FormatOf(file),folder=FolderScope(file,format);
    var byFormat=usage.Where(x=>x.Scope==format).ToDictionary(x=>x.Password,StringComparer.Ordinal);
    var byFolder=usage.Where(x=>x.Scope==folder).ToDictionary(x=>x.Password,StringComparer.Ordinal);
    var latest=byFormat.Values.OrderByDescending(x=>x.Recent).FirstOrDefault();
    var other=usage.Where(x=>x.Scope.IndexOf('|')<0).GroupBy(x=>x.Password,StringComparer.Ordinal)
     .ToDictionary(g=>g.Key,g=>g.Max(x=>x.Recent),StringComparer.Ordinal);
    result.AddRange(common.Select((password,index)=>new PasswordCandidate{Password=password,Name=commonNotes[index],Common=true})
     .Where(x=>x.Password!=remembered)
     .OrderByDescending(x=>byFolder.ContainsKey(x.Password)?byFolder[x.Password].Recent:0)
     .ThenByDescending(x=>latest!=null&&x.Password==latest.Password)
     .ThenByDescending(x=>byFormat.ContainsKey(x.Password)?byFormat[x.Password].Count:0)
     .ThenByDescending(x=>byFormat.ContainsKey(x.Password)?byFormat[x.Password].Recent:0)
     .ThenByDescending(x=>other.ContainsKey(x.Password)?other[x.Password]:0));
    return result.ToArray();
   }
  }
  public void Learn(string file,string password) {
   Change(()=>{
    if(!common.Contains(password))return false;
    string format=FormatOf(file);
    long recent=DateTime.UtcNow.Ticks;
    foreach(string scope in new[]{format,FolderScope(file,format)}) {
     var previous=usage.FirstOrDefault(x=>x.Scope==scope&&x.Password==password);
     if(previous!=null)usage.Remove(previous);
     int count=previous==null?1:Math.Min(previous.Count,1000000)+1;
     usage.Add(new Usage{Password=password,Scope=scope,Recent=recent,Count=count});
    }
    while(usage.Count>UsageLimit)usage.Remove(usage.OrderBy(x=>x.Recent).First());
    return true;
   });
  }
  public bool Enabled {get {lock(gate)return enabled;}}
  public string[] Common {get {lock(gate)return common.ToArray();}}
  public int SavedCount {get {lock(gate)return saved.Count;}}
  void Change(Action change) {Change(()=>{change();return true;});}
  void Change(Func<bool> change) {
   lock(gate)using(LockFile()) {
    Load();
    if(Warning!=null)throw new IOException(Warning);
    var oldSaved=new Dictionary<string,string>(saved);
    var oldCommon=new List<string>(common);
    var oldNotes=new List<string>(commonNotes);
    var oldPlain=new List<bool>(commonPlain);
    var oldUsage=usage.ToArray();
    bool oldEnabled=enabled;
    try {
     if(!change())return;
     usage.RemoveAll(x=>!common.Contains(x.Password));
     Save();
    } catch {
     saved=oldSaved;common=oldCommon;commonNotes=oldNotes;commonPlain=oldPlain;enabled=oldEnabled;
     usage.Clear();usage.AddRange(oldUsage);
     throw;
    }
   }
  }
  public void Remember(string key,string password,bool one,bool all,string note="",bool showPlain=false) {if(!one&&!all)return;if(password==null||password.Length>1024)throw new ArgumentException("密碼最多 1024 字元。");Change(()=> {if(one){if(saved.Count>=10000&&!saved.ContainsKey(key))throw new IOException("已存封存檔密碼達上限。");saved[key]=password;}if(all&&!common.Contains(password)){if(common.Count>=CommonLimit)throw new IOException("常用密碼最多 200 筆。");common.Add(password);string trimmed=(note??"").Trim();if(trimmed.Length>200)trimmed=trimmed.Substring(0,200);commonNotes.Add(trimmed);commonPlain.Add(showPlain);enabled=true;}});}
  public void SetCommon(string[] items,bool on,string expectedRevision=null) {if(items.Length>CommonLimit||items.Any(x=>x==null||x.Length>1024))throw new ArgumentException("常用密碼最多 200 筆，每筆最多 1024 字元。");Change(()=>{if(expectedRevision!=null&&expectedRevision!=CommonVersion())throw new IOException("常用密碼清單已由其他視窗變更；請關閉後重新開啟管理視窗再編輯。");common=items.Distinct().ToList();commonNotes=Enumerable.Repeat("",common.Count).ToList();commonPlain=Enumerable.Repeat(false,common.Count).ToList();enabled=on;});}
  public void SetCommonEntries(CommonPasswordEntry[] items,bool on,string expectedRevision=null) {if(items.Length>CommonLimit||items.Any(x=>x==null||x.Password==null||x.Password.Length>1024||(x.Note!=null&&x.Note.Length>200)))throw new ArgumentException("常用密碼最多 200 筆，每筆密碼最多 1024 字元、備註最多 200 字元。");Change(()=>{if(expectedRevision!=null&&expectedRevision!=CommonVersion())throw new IOException("常用密碼清單已由其他視窗變更；請關閉後重新開啟管理視窗再編輯。");var seen=new HashSet<string>(StringComparer.Ordinal);var nextP=new List<string>();var nextN=new List<string>();var nextPl=new List<bool>();foreach(var e in items){if(seen.Add(e.Password)){nextP.Add(e.Password);nextN.Add((e.Note??"").Trim());nextPl.Add(e.ShowPlain);}}common=nextP;commonNotes=nextN;commonPlain=nextPl;enabled=on;});}
  public void Forget(string key) {Change(()=>saved.Remove(key));}
  public void Clear() {lock(gate)using(LockFile()){if(File.Exists(path))File.Delete(path);Reset();Warning=null;}}
 }
 static class ArchivePasswords {
  const int AutoTryMilliseconds=500;
  sealed class State {
   public readonly object Gate=new object();
   public readonly List<PasswordCandidate> Good=new List<PasswordCandidate>();
   public readonly Dictionary<string,HashSet<string>> Failed=new Dictionary<string,HashSet<string>>();
   public readonly HashSet<string> Learned=new HashSet<string>(StringComparer.Ordinal);
   public volatile PasswordCandidate Unlocked;
   public bool Cancelled;
  }
  static readonly object gate=new object();
  static readonly Dictionary<string,State> states=new Dictionary<string,State>();
  public static PasswordVault Vault;
  public static Func<string,bool,bool,CancellationToken,PasswordChoice> Prompt;
  public static Action<string> Notice;
  public static Action<string,PasswordCandidate> Unlocked;
  public static string Identity(string archive) {var f=new FileInfo(archive);string text=Path.GetFullPath(archive).ToUpperInvariant()+"\n"+f.Length+"\n"+f.LastWriteTimeUtc.Ticks;using(var h=SHA256.Create())return BitConverter.ToString(h.ComputeHash(Encoding.UTF8.GetBytes(text))).Replace("-","");}
  static State Get(string key) {lock(gate){State s;if(!states.TryGetValue(key,out s))states[key]=s=new State();return s;}}
  public static void Retry(string archive) {var s=Get(Identity(archive));lock(s.Gate){s.Cancelled=false;s.Failed.Clear();}}
  public static void ClearSession() {lock(gate)states.Clear();}
  public static PasswordCandidate CurrentUnlock(string file) {
   try {
    string key=Identity(file);
    // PDFium may call this while holding its slot. Never wait for a password dialog here.
    lock(gate) {
     State state;
     return states.TryGetValue(key,out state)?state.Unlocked:null;
    }
   } catch(IOException) {return null;}
   catch(UnauthorizedAccessException) {return null;}
  }
  public static string SessionPassword(string file) {
   var unlocked=CurrentUnlock(file);
   return unlocked==null?null:unlocked.Password;
  }

  static void RecordSuccess(string file,State state,PasswordCandidate candidate) {
   if(candidate.Password==null)return;
   string name=String.IsNullOrWhiteSpace(candidate.Name)?null:candidate.Name.Trim();
   if(name!=null&&(String.Equals(name,candidate.Password,StringComparison.Ordinal)||
      candidate.Password.Length>=4&&name.IndexOf(candidate.Password,StringComparison.Ordinal)>=0))name=null;
   candidate.Name=name;
   var previous=state.Unlocked;
   state.Good.RemoveAll(x=>x.Password==candidate.Password);
   state.Good.Insert(0,candidate);
   state.Unlocked=candidate;
   if(candidate.Common&&ArchiveScope.Interactive&&Vault!=null&&state.Learned.Add(candidate.Password)) {
    try {Vault.Learn(file,candidate.Password);}
    catch(IOException) {state.Learned.Remove(candidate.Password);}
    catch(UnauthorizedAccessException) {state.Learned.Remove(candidate.Password);}
    catch(CryptographicException) {state.Learned.Remove(candidate.Password);}
   }
   var notify=Unlocked;
   if(notify!=null&&(previous==null||previous.Password!=candidate.Password))notify(file,candidate);
  }

  public static T Run<T>(string archive,string operation,Func<string,T> action,bool passwordRequired=false) {
   string key=Identity(archive);
   var state=Get(key);
   var token=ArchiveScope.Token;
   while(!Monitor.TryEnter(state.Gate,100))token.ThrowIfCancellationRequested();
   try {
    token.ThrowIfCancellationRequested();
    HashSet<string> failed;
    if(!state.Failed.TryGetValue(operation,out failed))state.Failed[operation]=failed=new HashSet<string>();
    if(passwordRequired)failed.Add(null);
    T value=default(T);
    Func<PasswordCandidate,bool> attempt=candidate=>{
     token.ThrowIfCancellationRequested();
     try {value=action(candidate.Password);}
     catch(ArchivePasswordException) {failed.Add(candidate.Password);return false;}
     token.ThrowIfCancellationRequested();
     failed.Remove(candidate.Password);
     return true;
    };

    foreach(var candidate in state.Good.ToArray()) {
     if(!failed.Contains(candidate.Password)&&attempt(candidate)) {
      RecordSuccess(archive,state,candidate);
      return value;
     }
    }
    if(!failed.Contains(null)&&attempt(new PasswordCandidate()))return value;
    if(state.Cancelled)throw new ArchivePasswordException();

    var candidates=new PasswordCandidate[0];
    bool vaultUnavailable=false;
    var vault=Vault;
    if(vault!=null) {
     try {candidates=vault.Candidates(archive,key);}
     catch(IOException) {vaultUnavailable=true;}
     catch(UnauthorizedAccessException) {vaultUnavailable=true;}
     vaultUnavailable=vaultUnavailable||vault.Warning!=null;
    }

    bool wrong=false;
    int next=0;
    while(true) {
     var clock=Stopwatch.StartNew();
     ArchiveScope.CandidatesTimedOut=false;
     while(next<candidates.Length) {
      var candidate=candidates[next];
      if(failed.Contains(candidate.Password)) {next++;continue;}
      if(!candidate.SavedForFile&&clock.ElapsedMilliseconds>=AutoTryMilliseconds) {
       ArchiveScope.CandidatesTimedOut=true;
       break;
      }
      next++;
      if(attempt(candidate)) {
       RecordSuccess(archive,state,candidate);
       return value;
      }
     }

     token.ThrowIfCancellationRequested();
     var prompt=Prompt;
     if(prompt==null)throw new ArchivePasswordException();
     var choice=prompt(archive,ArchiveScope.Interactive,wrong,token);
     token.ThrowIfCancellationRequested();
     if(choice==null){state.Cancelled=true;throw new ArchivePasswordException();}
     if(choice.Deferred)throw new ArchivePasswordException();
     if(choice.Continue&&next<candidates.Length) {wrong=false;continue;}

     var prior=candidates.FirstOrDefault(x=>x.Password==choice.Password);
     var entered=new PasswordCandidate {
      Password=choice.Password,Name=choice.Common&&!String.IsNullOrWhiteSpace(choice.Note)?choice.Note:prior==null?null:prior.Name,
      Common=choice.Common||prior!=null&&prior.Common,SavedForFile=choice.Remember||prior!=null&&prior.SavedForFile
     };
     if(attempt(entered)) {
      if(vault!=null&&(choice.Remember||choice.Common)) {
       try {
        if(vaultUnavailable)throw new IOException();
        vault.Remember(key,choice.Password,choice.Remember,choice.Common,choice.Note,choice.ShowPlain);
       } catch {
        entered.Common=prior!=null&&prior.Common;
        entered.SavedForFile=prior!=null&&prior.SavedForFile;
        var notify=Notice;
        if(notify!=null)notify("檔案已解鎖，但密碼未能持久保存；本次仍可使用。");
       }
      }
      RecordSuccess(archive,state,entered);
      return value;
     }
     wrong=true;
    }
   } finally {Monitor.Exit(state.Gate);}
  }
 }
}
