using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Microsoft.Win32;

namespace BlinkView {
    sealed partial class Viewer {

        static string PreferenceOwner(string kind,string official) {
            if(OptionalPlugins.Installed(official)&&OptionalPlugins.Enabled(official))return official;
            var first=PluginCatalog.Extra(kind).FirstOrDefault();
            return first==null?official:first.Package.id;
        }
        static string PluginLocation(PluginEntry entry) {
            switch(entry.kind) {
                case "info":return "I → "+I18n.T("相片資訊");
                case "selection":return I18n.T("目標語言")+" · "+entry.Title;
                case "font":return I18n.T("顯示選項")+" → "+I18n.T("PDF 閱讀字體");
                case "palette":return I18n.T("顯示選項")+" → "+I18n.T("PDF 閱讀配色");
                case "text":return I18n.T("顯示選項")+" → "+I18n.T("PDF 文字處理");
                default:return I18n.T("顯示選項")+" → "+entry.Title;
            }
        }
        Window PluginDialog(string title,double width,double height) {
            return new Window {Owner=this,Title=I18n.T(title),Width=width,Height=height,FlowDirection=UiFlowDirection,
                WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false};
        }

        void ChoosePdfReadingFont() {
            var families=PdfFontPlugin.Families();
            if(families.Length==0)return;
            var window=PluginDialog("選擇系統字體…",560,490);
            var panel=new DockPanel {Margin=new Thickness(14)};
            var search=new TextBox {Margin=new Thickness(0,0,0,6),ToolTip=I18n.T("搜尋字體")};
            var label=new TextBlock {Text=I18n.T("搜尋字體"),Margin=new Thickness(0,0,0,4)};
            var choice=loader.DocumentFontChoice(PdfDocumentOf(current));
            var list=new ListBox {ItemsSource=families,SelectedItem=choice==null?settings.PdfReadingFamily:choice.Family};
            var sample=new TextBlock {FontSize=20,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,7,0,10),MaxHeight=82};
            var sampleText=surface.Picture==null||surface.Picture.PdfReadingPlan==null?null:surface.Picture.PdfReadingPlan.Text;
            sample.Text=String.IsNullOrWhiteSpace(sampleText)?"Aa Bb Cc · 閃視 BlinkView · 日本語":sampleText.Substring(0,Math.Min(120,sampleText.Length));
            var apply=new Button {Content=I18n.T("套用"),IsDefault=true,Padding=new Thickness(16,5,16,5),IsEnabled=list.SelectedItem!=null};
            DockPanel.SetDock(label,Dock.Top);panel.Children.Add(label);
            DockPanel.SetDock(search,Dock.Top);panel.Children.Add(search);
            DockPanel.SetDock(apply,Dock.Bottom);panel.Children.Add(apply);
            DockPanel.SetDock(sample,Dock.Bottom);panel.Children.Add(sample);
            panel.Children.Add(list);window.Content=panel;
            search.TextChanged+=delegate {
                list.ItemsSource=families.Where(n=>n.IndexOf(search.Text,StringComparison.CurrentCultureIgnoreCase)>=0).ToArray();
                if(list.Items.Count>0)list.SelectedIndex=0;
            };
            list.SelectionChanged+=delegate {
                var family=list.SelectedItem as string;
                apply.IsEnabled=family!=null;
                if(family!=null)sample.FontFamily=new FontFamily(family);
            };
            if(list.SelectedItem!=null)sample.FontFamily=new FontFamily((string)list.SelectedItem);
            apply.Click+=delegate {if(list.SelectedItem!=null)window.DialogResult=true;};
            list.MouseDoubleClick+=delegate {if(list.SelectedItem!=null)window.DialogResult=true;};
            var previewJob=new CancellationTokenSource();
            var page=current;
            window.Closed+=delegate {previewJob.Cancel();};
            window.Loaded+=async delegate {
                if(list.SelectedItem!=null)list.ScrollIntoView(list.SelectedItem);
                search.Focus();
                if(!String.IsNullOrWhiteSpace(sampleText)||!PdfSource.IsEntry(page))return;
                var token=previewJob.Token;
                try {
                    var value=await Task.Run(()=>PdfTraditional.ExtractText(page,token),token);
                    if(!token.IsCancellationRequested&&!String.IsNullOrWhiteSpace(value))
                        sample.Text=value.Substring(0,Math.Min(120,value.Length));
                } catch(OperationCanceledException) { }
                catch(Exception ex) {AppLog.Write("PDF font preview","Could not read page sample",ex);}
            };
            using(previewJob)if(window.ShowDialog()==true)SetPdfReadingFont(0,(string)list.SelectedItem);
        }

        static Button PluginButton(string label) {
            return new Button {Content=I18n.T(label),Margin=new Thickness(0,0,5,5),Padding=new Thickness(7,3,7,3)};
        }

        static string TargetName(string code) {
            switch(code.ToLowerInvariant()) {
                case "zh-tw":return I18n.T("繁體中文");
                case "zh-cn":return I18n.T("簡體中文");
                case "en":return I18n.T("英文");
            }
            try {return CultureInfo.GetCultureInfo(code).NativeName;}
            catch(CultureNotFoundException) {return code;}
        }

        static bool ValidTarget(string code) {
            return code.Length<=20 && !code.Equals("auto",StringComparison.OrdinalIgnoreCase) &&
                System.Text.RegularExpressions.Regex.IsMatch(code,@"^[A-Za-z]{2,8}(?:-[A-Za-z0-9]{1,8})*$");
        }

        string[] TranslationTargets() {
            string saved=settings.PdfGoogleTargets??I18n.CurrentCode;
            return ParseTargets(saved);
        }
        string ProviderTargets(PluginEntry entry) {
            string saved;
            return settings.PluginTargets.TryGetValue(entry.Identity,out saved)?saved:entry.target??I18n.CurrentCode;
        }
        static string[] ParseTargets(string saved) {
            return saved.Split(';').Select(s=>s.Trim()).Where(ValidTarget).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        Func<string> AddTranslationPreferences(Panel panel) {return AddTargetEditor(panel,settings.PdfGoogleTargets);}
        Func<string> AddTargetEditor(Panel panel,string saved) {
            // Leave room for the localized language name, locale code and drop-down arrow.
            var choices=new ComboBox {IsEditable=true,MinWidth=232,Margin=new Thickness(0,0,5,5),ToolTip=I18n.T("目標語言")};
            var codes="zh-TW zh-CN en ja ko ar bn bg ca cs da de el es et fa fi fil fr he hi hu id it lt lv ms nl no pl pt pt-PT ro ru sk sr sv ta te th tr uk ur vi".Split(' ');
            foreach(string code in codes) choices.Items.Add(TargetName(code)+" ["+code+"]");
            var list=new ListBox {MaxHeight=150,MinHeight=34,Margin=new Thickness(0,4,0,5)};
            foreach(string code in ParseTargets(saved??I18n.CurrentCode)) list.Items.Add(new LangOption {Code=code,Name=TargetName(code)});
            var row=new WrapPanel();
            var add=PluginButton("新增");var remove=PluginButton("移除");
            var up=PluginButton("上移");var down=PluginButton("下移");
            bool changed=false;
            Func<string> input=()=>{
                string code=choices.Text.Trim();
                int start=code.LastIndexOf('[');
                if(start>=0 && code.EndsWith("]",StringComparison.Ordinal)) code=code.Substring(start+1,code.Length-start-2);
                return codes.FirstOrDefault(c=>String.Equals(c,code,StringComparison.OrdinalIgnoreCase))??code;
            };
            Action refresh=()=>{
                string code=input();
                add.IsEnabled=ValidTarget(code) && !list.Items.Cast<LangOption>().Any(i=>String.Equals(i.Code,code,StringComparison.OrdinalIgnoreCase));
                int at=list.SelectedIndex;
                remove.IsEnabled=at>=0;up.IsEnabled=at>0;down.IsEnabled=at>=0&&at+1<list.Items.Count;
            };
            choices.AddHandler(TextBoxBase.TextChangedEvent,new TextChangedEventHandler(delegate {refresh();}));
            list.SelectionChanged+=delegate {refresh();};
            add.Click+=delegate {
                string code=input();
                if(!ValidTarget(code)||list.Items.Cast<LangOption>().Any(i=>String.Equals(i.Code,code,StringComparison.OrdinalIgnoreCase)))return;
                list.SelectedIndex=list.Items.Add(new LangOption {Code=code,Name=TargetName(code)});
                list.ScrollIntoView(list.SelectedItem);changed=true;refresh();
            };
            remove.Click+=delegate {
                int at=list.SelectedIndex;if(at<0)return;
                list.Items.RemoveAt(at);list.SelectedIndex=Math.Min(at,list.Items.Count-1);changed=true;refresh();
            };
            Action<int> move=offset=>{
                int at=list.SelectedIndex,next=at+offset;
                if(at<0||next<0||next>=list.Items.Count)return;
                var item=list.SelectedItem;list.Items.RemoveAt(at);list.Items.Insert(next,item);
                list.SelectedIndex=next;list.ScrollIntoView(item);changed=true;refresh();
            };
            up.Click+=delegate {move(-1);};down.Click+=delegate {move(1);};
            row.Children.Add(choices);row.Children.Add(add);row.Children.Add(remove);row.Children.Add(up);row.Children.Add(down);
            panel.Children.Add(list);panel.Children.Add(row);refresh();
            return ()=>changed?String.Join(";",list.Items.Cast<LangOption>().Select(i=>i.Code)):saved;
        }
    }
}
