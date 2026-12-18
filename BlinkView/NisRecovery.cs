using System;
namespace BlinkView {
 // A bounded session budget: successful frames do not permit an endless failure loop.
 sealed class NisRecovery {
  int attempts;long due;
  public bool Exhausted {get {return attempts>=3;}}
  public void Failed(long now) {due=now+(attempts==0?2000:attempts==1?10000:30000);}
  public bool TryBegin(long now,bool idle) {if(!idle||Exhausted||now<due) return false;attempts++;return true;}
  public void Reset() {attempts=0;due=0;}
  public string Status {get {return Exhausted?"自動重試額度已用完，可手動重新啟用":"等待操作暫停後自動重試（"+attempts+"/3）";}}
 }
}
