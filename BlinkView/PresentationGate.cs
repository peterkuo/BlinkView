namespace BlinkView {
 sealed class PresentationGate {
  int version=-1;long firstFrame;bool observed,confirmed;
  public void Reset(){version=-1;observed=false;confirmed=false;}
  public void Observe(int current,bool drawn,bool active,long frame,long now){
   if(!drawn||!active){Reset();return;}
   if(version!=current){Reset();version=current;firstFrame=frame;observed=true;}
  }
  public bool CanConfirm(int current,long frame){return observed&&version==current&&!confirmed&&frame>firstFrame;}
  public void Confirm(int current,bool success){if(version==current&&observed)confirmed=success;}
  public bool Ready(int current,long now){return version==current&&confirmed;}
 }
}
