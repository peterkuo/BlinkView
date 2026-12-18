using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace BlinkView {
    sealed class PdfPalette {
        public const int LastPreset=4;
        public readonly string Name;
        public readonly int Ink,Paper;

        public PdfPalette(string name,int ink,int paper) {
            Name=name;Ink=ink;Paper=paper;
        }

        public string Serialize() {
            return FormatColor(Ink)+" "+FormatColor(Paper)+" "+Name;
        }

        public static PdfPalette Parse(string value) {
            string[] fields=value.Split(new[]{' '},3);
            int ink,paper;
            if(fields.Length!=3||!TryParseColor(fields[0],out ink)||!TryParseColor(fields[1],out paper))return null;
            string name=fields[2].Trim();
            return ValidName(name)?new PdfPalette(name,ink,paper):null;
        }

        public static bool ValidName(string name) {
            return name.Length>0&&name.Length<=40&&!name.Any(Char.IsControl);
        }

        public static string FormatColor(int rgb) {
            return "#"+rgb.ToString("X6",CultureInfo.InvariantCulture);
        }

        public static bool TryParseColor(string value,out int color) {
            color=0;
            string hex=value.Trim();
            if(hex.StartsWith("#",StringComparison.Ordinal))hex=hex.Substring(1);
            return hex.Length==6&&Int32.TryParse(hex,NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out color);
        }
    }

    sealed class PdfPalettePicker : StackPanel {
        readonly Grid colorField,hueField;
        readonly GradientStop hueTint;
        readonly Action moveColorMarker,moveHueMarker;
        public readonly TextBox Hex;
        double hue,saturation,value;
        bool writingHex;

        public PdfPalettePicker(string title,int initial) {
            var label=new TextBlock {Text=I18n.T(title),FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,0,4)};
            Children.Add(label);
            colorField=new Grid {Height=118,ClipToBounds=true,FlowDirection=FlowDirection.LeftToRight,Cursor=Cursors.Cross};
            hueTint=new GradientStop(Colors.Red,1);
            var saturationRamp=new LinearGradientBrush {StartPoint=new Point(0,0),EndPoint=new Point(1,0)};
            saturationRamp.GradientStops.Add(new GradientStop(Colors.White,0));
            saturationRamp.GradientStops.Add(hueTint);
            colorField.Background=saturationRamp;
            colorField.Children.Add(new Rectangle {IsHitTestVisible=false,Fill=new LinearGradientBrush(
                Color.FromArgb(0,0,0,0),Colors.Black,new Point(0,0),new Point(0,1))});
            Children.Add(colorField);

            var hueRamp=new LinearGradientBrush {StartPoint=new Point(0,0),EndPoint=new Point(1,0)};
            for(int step=0;step<=6;step++)hueRamp.GradientStops.Add(new GradientStop(ToColor(step*60,1,1),step/6.0));
            hueField=new Grid {Background=hueRamp,Height=18,Margin=new Thickness(0,6,0,6),
                ClipToBounds=true,FlowDirection=FlowDirection.LeftToRight,Cursor=Cursors.Hand};
            Children.Add(hueField);

            var colorMarker=new Grid {Width=14,Height=14};
            colorMarker.Children.Add(new Ellipse {Stroke=Brushes.Black,StrokeThickness=3});
            colorMarker.Children.Add(new Ellipse {Stroke=Brushes.White,StrokeThickness=1});
            var hueMarker=new Rectangle {Width=8,Height=18,Fill=Brushes.White,Stroke=Brushes.Black,StrokeThickness=1};
            moveColorMarker=BindField(colorField,colorMarker,label.Text+" · "+I18n.T("飽和度與亮度"),false,
                ()=>new Point(saturation,1-value),point=>{
                    saturation=point.X;value=1-point.Y;WriteHex();
                });
            moveHueMarker=BindField(hueField,hueMarker,label.Text+" · "+I18n.T("色相"),true,
                ()=>new Point(hue/360,0.5),point=>{
                    hue=point.X*360;WriteHex();
                });

            Hex=new TextBox {Text=PdfPalette.FormatColor(initial),MaxLength=7,FlowDirection=FlowDirection.LeftToRight};
            AutomationProperties.SetLabeledBy(Hex,label);
            Hex.TextChanged+=delegate {if(!writingHex)ReadHex();};
            Children.Add(Hex);
            ReadHex();
        }

        static double ClampUnit(double number) {return Math.Max(0,Math.Min(1,number));}

        static Action BindField(Grid field,FrameworkElement marker,string label,bool horizontal,
            Func<Point> position,Action<Point> select) {
            var canvas=new Canvas {IsHitTestVisible=false};
            canvas.Children.Add(marker);
            field.Children.Add(canvas);
            field.Focusable=true;
            AutomationProperties.SetName(field,label);
            Action move=()=>{
                Point point=position();
                Canvas.SetLeft(marker,field.ActualWidth*point.X-marker.Width/2);
                Canvas.SetTop(marker,field.ActualHeight*point.Y-marker.Height/2);
            };
            Action<MouseEventArgs> pick=e=>{
                if(field.ActualWidth<=0||field.ActualHeight<=0)return;
                Point point=e.GetPosition(field);
                select(new Point(ClampUnit(point.X/field.ActualWidth),ClampUnit(point.Y/field.ActualHeight)));
            };
            field.SizeChanged+=delegate {move();};
            field.MouseLeftButtonDown+=delegate(object sender,MouseButtonEventArgs e) {
                field.Focus();
                field.CaptureMouse();
                pick(e);
                e.Handled=true;
            };
            field.MouseMove+=delegate(object sender,MouseEventArgs e) {
                if(field.IsMouseCaptured&&e.LeftButton==MouseButtonState.Pressed)pick(e);
            };
            field.MouseLeftButtonUp+=delegate(object sender,MouseButtonEventArgs e) {
                if(!field.IsMouseCaptured)return;
                pick(e);
                field.ReleaseMouseCapture();
                e.Handled=true;
            };
            field.KeyDown+=delegate(object sender,KeyEventArgs e) {
                Point point=position();
                switch(e.Key) {
                    case Key.Left: point.X-=0.01;break;
                    case Key.Right: point.X+=0.01;break;
                    case Key.Up: if(horizontal)return;point.Y-=0.01;break;
                    case Key.Down: if(horizontal)return;point.Y+=0.01;break;
                    default:return;
                }
                select(new Point(ClampUnit(point.X),ClampUnit(point.Y)));
                e.Handled=true;
            };
            return move;
        }

        void ReadHex() {
            int rgb;
            if(!PdfPalette.TryParseColor(Hex.Text,out rgb))return;
            var color=System.Drawing.Color.FromArgb((rgb>>16)&255,(rgb>>8)&255,rgb&255);
            int max=Math.Max(color.R,Math.Max(color.G,color.B));
            int min=Math.Min(color.R,Math.Min(color.G,color.B));
            if(max!=min)hue=color.GetHue();
            saturation=max==0?0:(max-min)/(double)max;
            value=max/255.0;
            RefreshFields();
        }

        void WriteHex() {
            RefreshFields();
            var color=ToColor(hue,saturation,value);
            writingHex=true;
            Hex.Text=PdfPalette.FormatColor((color.R<<16)|(color.G<<8)|color.B);
            writingHex=false;
        }

        void RefreshFields() {
            hueTint.Color=ToColor(hue,1,1);
            moveColorMarker();
            moveHueMarker();
        }

        static Color ToColor(double hue,double saturation,double value) {
            double phase=hue/60;
            double chroma=value*saturation;
            double x=chroma*(1-Math.Abs(phase%2-1));
            double min=value-chroma;
            switch((int)phase%6) {
                case 0:return Rgb(min+chroma,min+x,min);
                case 1:return Rgb(min+x,min+chroma,min);
                case 2:return Rgb(min,min+chroma,min+x);
                case 3:return Rgb(min,min+x,min+chroma);
                case 4:return Rgb(min+x,min,min+chroma);
                default:return Rgb(min+chroma,min,min+x);
            }
        }

        static Color Rgb(double r,double g,double b) {
            return Color.FromRgb((byte)Math.Round(r*255),(byte)Math.Round(g*255),(byte)Math.Round(b*255));
        }
    }

    sealed partial class Viewer {
        static readonly string[] PdfReadingThemeNames={"原始白底","護眼米黃紙","護眼深色","低眩光淺灰","iPhone 閱讀（黑底）"};

        PdfPalette ActivePdfPalette() {
            return settings.PdfCustomPalettes.FirstOrDefault(p=>String.Equals(p.Name,settings.PdfCustomPaletteName,StringComparison.OrdinalIgnoreCase));
        }

        PluginEntry ExternalPalette() {return PluginCatalog.Extra("palette").FirstOrDefault(e=>e.Identity==settings.ExternalPalette);}
        void SyncPdfReadingPalette() {
            var entry=ExternalPalette();
            if(entry!=null) {
                try {
                    if(entry.Declarative){PdfSource.ReadingTheme=BlinkViewPlugins.PdfPalette.Create(0,entry.Ink,entry.Paper);return;}
                    var create=entry.Bind<Func<int,int,int,Action<byte[]>>>("Create");
                    var apply=create==null?null:create(entry.option,0,0);
                    if(apply!=null){PdfSource.ReadingTheme=apply;return;}
                }catch(Exception ex){AppLog.Write("Plugin",entry.Identity,ex);}
            }
            var custom=ActivePdfPalette();
            PdfSource.ReadingTheme=custom!=null?PdfPalettePlugin.Create(0,custom.Ink,custom.Paper):
                settings.PdfReadingTheme>0?PdfPalettePlugin.Create(settings.PdfReadingTheme):null;
        }

        void SetPdfReadingTheme(int theme) {
            SelectPdfPalette(theme,null);
        }

        void SelectPdfPalette(int preset,PdfPalette custom) {
            settings.ExternalPalette="";
            settings.PdfReadingTheme=preset;
            settings.PdfCustomPaletteName=custom==null?String.Empty:custom.Name;
            ApplyPdfPalette();
            SaveMenuSettings();
        }

        void ApplyPdfPalette() {
            SyncPdfReadingPalette();
            ReloadPdfReadingPages();
            var custom=ActivePdfPalette();
            Notice(I18n.F("PDF 閱讀配色：{0}",ExternalPalette()!=null?ExternalPalette().Title:custom==null?I18n.T(PdfReadingThemeNames[settings.PdfReadingTheme]):custom.Name));
        }

        bool DeleteActivePdfPalette(PdfPalette palette) {
            var palettes=settings.PdfCustomPalettes;
            var activeName=settings.PdfCustomPaletteName;
            int preset=settings.PdfReadingTheme;
            settings.PdfCustomPalettes=palettes.Where(p=>p!=palette).ToArray();
            settings.PdfCustomPaletteName=String.Empty;
            settings.PdfReadingTheme=0;
            if(!settings.TrySave(requireEffectiveWrite:true)) {
                settings.PdfCustomPalettes=palettes;
                settings.PdfCustomPaletteName=activeName;
                settings.PdfReadingTheme=preset;
                return false;
            }
            ApplyPdfPalette();
            return true;
        }

        void EditPdfPalette() {
            var previous=ActivePdfPalette();
            var dialog=PluginDialog("自訂配色…",600,450);
            dialog.SizeToContent=SizeToContent.Height;
            dialog.ResizeMode=ResizeMode.NoResize;
            dialog.MaxWidth=SystemParameters.WorkArea.Width;
            dialog.MaxHeight=SystemParameters.WorkArea.Height;
            var panel=new StackPanel {Margin=new Thickness(16)};
            dialog.Content=new ScrollViewer {Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
            Action<string> addLabel=label=>panel.Children.Add(new TextBlock {Text=I18n.T(label),Margin=new Thickness(0,0,0,4)});

            addLabel("配色名稱");
            var name=new TextBox {Text=previous==null?String.Empty:previous.Name,
                MaxLength=40,Margin=new Thickness(0,0,0,10)};
            panel.Children.Add(name);

            byte[] sample={0,0,0,255,255,255,255,255};
            var transform=PdfSource.ReadingTheme;
            if(transform!=null)transform(sample);
            var pickers=new Grid {Margin=new Thickness(0,4,0,12)};
            pickers.ColumnDefinitions.Add(new ColumnDefinition());
            pickers.ColumnDefinitions.Add(new ColumnDefinition {Width=new GridLength(16)});
            pickers.ColumnDefinitions.Add(new ColumnDefinition());
            var inkPicker=new PdfPalettePicker("文字色",(sample[2]<<16)|(sample[1]<<8)|sample[0]);
            var paperPicker=new PdfPalettePicker("背景色",(sample[6]<<16)|(sample[5]<<8)|sample[4]);
            Grid.SetColumn(paperPicker,2);
            pickers.Children.Add(inkPicker);pickers.Children.Add(paperPicker);
            panel.Children.Add(pickers);
            var ink=inkPicker.Hex;
            var paper=paperPicker.Hex;

            addLabel("預覽");
            var sampleText=new StackPanel();
            sampleText.Children.Add(new TextBlock {Text=I18n.T("一個安靜的午後"),FontSize=19,
                FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,4)});
            sampleText.Children.Add(new TextBlock {Text=I18n.T("陽光落在水面上，遠處傳來幾聲鳥鳴。"),FontSize=15,
                TextWrapping=TextWrapping.Wrap});
            var preview=new Border {Child=sampleText,Padding=new Thickness(14,10,14,10),Margin=new Thickness(0,0,0,8),
                BorderBrush=SystemColors.ControlDarkBrush,BorderThickness=new Thickness(1)};
            panel.Children.Add(preview);
            var status=new TextBlock {TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,8)};
            panel.Children.Add(status);
            var actions=new WrapPanel {HorizontalAlignment=HorizontalAlignment.Right};
            var save=PluginButton("套用並儲存");
            save.IsDefault=true;
            var cancel=PluginButton("取消");
            cancel.IsCancel=true;
            actions.Children.Add(save);actions.Children.Add(cancel);panel.Children.Add(actions);

            PdfPalette draft=null;
            Action refresh=()=>{
                string title=name.Text.Trim();
                int foreground,background;
                bool validInk=PdfPalette.TryParseColor(ink.Text,out foreground);
                bool validPaper=PdfPalette.TryParseColor(paper.Text,out background);
                if(validInk)TextElement.SetForeground(preview,PdfPaletteBrush(foreground));
                if(validPaper)preview.Background=PdfPaletteBrush(background);
                bool duplicate=settings.PdfCustomPalettes.Any(p=>p!=previous&&String.Equals(p.Name,title,StringComparison.OrdinalIgnoreCase));
                status.Text=duplicate?I18n.T("已有同名配色。"):
                    !validInk||!validPaper?I18n.T("請輸入六位 RGB 色碼，例如 #F4ECD8。"):String.Empty;
                draft=PdfPalette.ValidName(title)&&validInk&&validPaper&&!duplicate?new PdfPalette(title,foreground,background):null;
                save.IsEnabled=draft!=null;
            };
            name.TextChanged+=delegate {refresh();};
            ink.TextChanged+=delegate {refresh();};
            paper.TextChanged+=delegate {refresh();};
            save.Click+=delegate {if(draft!=null)dialog.DialogResult=true;};
            if(previous!=null) {
                var remove=PluginButton("刪除配色…");
                var confirm=PluginButton("刪除");
                var back=PluginButton("取消");
                confirm.Visibility=back.Visibility=Visibility.Collapsed;
                actions.Children.Insert(0,remove);
                actions.Children.Add(confirm);
                actions.Children.Add(back);

                Action<bool> confirmRemoval=asking=>{
                    remove.Visibility=save.Visibility=cancel.Visibility=asking?Visibility.Collapsed:Visibility.Visible;
                    confirm.Visibility=back.Visibility=asking?Visibility.Visible:Visibility.Collapsed;
                    save.IsDefault=!asking;
                    name.IsEnabled=pickers.IsEnabled=!asking;
                    if(asking) {
                        status.Text=I18n.F("確定要刪除配色「{0}」？",previous.Name);
                        back.Focus();
                    } else {
                        refresh();
                        remove.Focus();
                    }
                };
                remove.Click+=delegate {confirmRemoval(true);};
                back.Click+=delegate {confirmRemoval(false);};
                dialog.PreviewKeyDown+=delegate(object sender,KeyEventArgs e) {
                    if(e.Key!=Key.Escape||confirm.Visibility!=Visibility.Visible)return;
                    confirmRemoval(false);
                    e.Handled=true;
                };
                confirm.Click+=delegate {
                    if(DeleteActivePdfPalette(previous))dialog.DialogResult=false;
                    else status.Text=I18n.T("儲存失敗");
                };
            }
            dialog.Loaded+=delegate {name.Focus();name.SelectAll();};
            refresh();
            if(dialog.ShowDialog()!=true||draft==null)return;

            bool replace=previous!=null&&String.Equals(previous.Name,draft.Name,StringComparison.OrdinalIgnoreCase);
            settings.PdfCustomPalettes=settings.PdfCustomPalettes.Where(p=>!replace||p!=previous).Concat(new[]{draft}).ToArray();
            SelectPdfPalette(0,draft);
        }

        static Brush PdfPaletteBrush(int rgb) {
            return new SolidColorBrush(Color.FromRgb((byte)(rgb>>16),(byte)(rgb>>8),(byte)rgb));
        }
    }
}
