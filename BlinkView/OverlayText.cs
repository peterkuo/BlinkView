using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
namespace BlinkView {
 sealed class OverlayText : Decorator {
  readonly TextBlock inner=new TextBlock {TextWrapping=TextWrapping.Wrap};
  public OverlayText() {Child=inner;System.Windows.Documents.Typography.SetNumeralAlignment(inner,FontNumeralAlignment.Tabular);}
  public Brush Background {get{return inner.Background;}set{inner.Background=value;}}
  public Thickness Padding {get{return inner.Padding;}set{inner.Padding=value;}}
  public string Text {get{return inner.Text;}set{if(inner.Text==value) return;inner.Text=value;glyph=null;InvalidateMeasure();InvalidateVisual();}}
  public Brush Foreground {get{return inner.Foreground;}set{inner.Foreground=value;}}
  public double FontSize {get{return inner.FontSize;}set{inner.FontSize=value;glyph=null;}}
  public FontFamily FontFamily {get{return inner.FontFamily;}set{inner.FontFamily=value;glyph=null;}}
  public FontStyle FontStyle {get{return inner.FontStyle;}set{inner.FontStyle=value;glyph=null;}}
  public FontStretch FontStretch {get{return inner.FontStretch;}set{inner.FontStretch=value;glyph=null;}}
  public FontWeight FontWeight {get{return inner.FontWeight;}set{inner.FontWeight=value;glyph=null;}}
  public TextAlignment TextAlignment {get{return inner.TextAlignment;}set{inner.TextAlignment=value;glyph=null;}}
  public TextWrapping TextWrapping {get{return inner.TextWrapping;}set{inner.TextWrapping=value;}}
  int mode;Geometry glyph;string last;double width;
  public void SetMode(int value) { if(mode==value) return;mode=value;Opacity=value==2?0:1;inner.Opacity=value==1?0:1;inner.FontWeight=value==1?FontWeights.SemiBold:FontWeights.Normal;InvalidateMeasure();glyph=null;InvalidateVisual(); }
  protected override void OnRender(DrawingContext dc) {
   if(mode!=1) {base.OnRender(dc);return;}
   if(String.IsNullOrEmpty(Text) || ActualWidth<=0) return;
   if(glyph==null || last!=Text || width!=ActualWidth) {
    var text=new FormattedText(Text,CultureInfo.CurrentUICulture,FlowDirection,new Typeface(FontFamily,FontStyle,FontWeights.SemiBold,FontStretch),FontSize,Brushes.GreenYellow,VisualTreeHelper.GetDpi(this).PixelsPerDip);
    text.MaxTextWidth=Math.Max(1,ActualWidth-Padding.Left-Padding.Right);text.TextAlignment=TextAlignment;
    glyph=text.BuildGeometry(new Point(Padding.Left,Padding.Top));last=Text;width=ActualWidth;
   }
   var pen=new Pen(Brushes.Black,2) {LineJoin=PenLineJoin.Round};
   dc.DrawGeometry(Brushes.GreenYellow,pen,glyph);dc.DrawGeometry(Brushes.GreenYellow,null,glyph);
  }
 }
 sealed partial class Viewer {
  void StyleOverlays() {
   foreach(var t in new[]{filename,status,overlayInfo,infoZoom,infoCount,scanNotice}) t.SetMode(infoMode);
   foreach(var t in cellLabels) if(t!=null) t.SetMode(infoMode);
  }
 }
}
