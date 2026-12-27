using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
namespace BlinkView {
 sealed partial class Viewer {
  static readonly string[] ScaleNames={"快速平滑（雙線性）","細緻平滑（WPF 高品質／Fant）","NIS 縮放＋銳化","像素清晰（最近鄰）"};
  bool SaveScale(int mode,int strength,bool flow) {
   var value=settings.Clone();value.ScalingMode=mode;value.FastEnabled=mode==2;value.FastStrength=strength;value.FlowFirst=flow;
   try {value.Save();} catch(Exception ex) {MessageBox.Show(this,ex.Message,I18n.T("未保存"));return false;}
   settings.ScalingMode=mode;settings.FastEnabled=mode==2;settings.FastStrength=strength;settings.FlowFirst=flow;
   RefreshFastResources();
   surface.ScalingMode=mode;surface.FastEnabled=mode==2;surface.FastStrength=strength;surface.FlowFirst=flow;surface.Refresh();RefreshGrid();UpdateStatus();return true;
  }
  void RefreshFastResources() {
   // Include hidden cells. The last surface to leave the shared pool frees
   // its most recent upload and D3D devices on the worker thread.
   bool pause=settings.ScalingMode!=2||WindowState==WindowState.Minimized||loader.MemoryPressure;
   surface.PauseFast(pause);
   foreach(var image in cellImages)if(image!=null)image.PauseFast(pause);
  }
  void ToggleFastView() {SaveScale((settings.ScalingMode+1)%4,settings.FastStrength,settings.FlowFirst);}
  void FastOptions() { Preferences(0); }

 }
}
