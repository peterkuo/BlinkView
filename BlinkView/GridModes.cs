using System;
namespace BlinkView {
 static class GridModes {
  public const int PairSide=7;
  public const int AllMask=252;
  static readonly int[] Order={1,PairSide,2,3,4,5,6};
  public static int Columns(int side) { return side==PairSide?2:Math.Max(1,side); }
  public static int Rows(int side) { return side==PairSide?1:Math.Max(1,side); }
  public static int Cells(int side) { return side==PairSide?2:Math.Max(1,side)*Math.Max(1,side); }
  public static string Label(int side) { return side==1?I18n.T("單張"):side==PairSide?I18n.T("2 張（2 × 1 左右並排）"):I18n.F("{0} 張（{1} × {1}）",side*side,side); }
  public static string ShortLabel(int side) { return side==1?I18n.T("單張模式"):side==PairSide?I18n.T("2 張並排（2 × 1）"):I18n.F("{0} 張模式",side*side); }
  public static int Cycle(int side,bool reverse,int mask) {
   int at=Array.IndexOf(Order,side);if(at<0)at=0;
   for(int n=1;n<=Order.Length;n++) {
    int next=Order[(at+(reverse?-n:n)+Order.Length*2)%Order.Length];
    if(next==1 || (mask&(1<<next))!=0) return next;
   }
   return 1;
  }
 }
}
