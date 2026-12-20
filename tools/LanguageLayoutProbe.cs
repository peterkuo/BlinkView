// Compile beside the unpacked candidate. Run on a private desktop via test_language_layout.ps1.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

static class LanguageLayoutProbe {
    const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    static Window viewer;
    static Type i18n;
    static string where;
    static int failures, pages, popups, labels;
    static object Field(string name) { return viewer.GetType().GetField(name,Flags).GetValue(viewer); }
    static object Invoke(string name,params object[] args) {
        return viewer.GetType().GetMethod(name,Flags).Invoke(viewer,args);
    }
    static void Check(bool ok,string reason) {
        if(ok)return;
        failures++;
        Console.WriteLine("FAIL "+where+" "+reason);
    }
    static IEnumerable<FrameworkElement> Descendants(DependencyObject parent) {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++) {
            var child=VisualTreeHelper.GetChild(parent,i) as FrameworkElement;
            if(child==null || !child.IsVisible)continue;
            yield return child;
            foreach(var item in Descendants(child))yield return item;
        }
    }
    static void CheckText(FrameworkElement root) {
        foreach(var t in Descendants(root).OfType<TextBlock>()) {
            if(String.IsNullOrWhiteSpace(t.Text))continue;
            labels++;
            var clip=LayoutInformation.GetLayoutClip(t);
            if(clip!=null && t.ActualWidth>clip.Bounds.Width+1)
                Check(false,String.Format("clipped text {0:F0}/{1:F0} {2}",t.ActualWidth,clip.Bounds.Width,t.Text));
            var p=VisualTreeHelper.GetParent(t) as FrameworkElement;
            while(p!=null&&p!=root&&!(p is ScrollContentPresenter)) {
                var c=LayoutInformation.GetLayoutClip(p);
                if(c!=null && p.ActualWidth>c.Bounds.Width+1) {
                    Rect r=t.TransformToAncestor(p).TransformBounds(new Rect(t.RenderSize));
                    if(r.Left<c.Bounds.Left-1||r.Right>c.Bounds.Right+1) {
                        Check(false,String.Format("clipped by {0} {1:F0}/{2:F0} {3}",p.GetType().Name,p.ActualWidth,c.Bounds.Width,t.Text));
                        break;
                    }
                }
                p=VisualTreeHelper.GetParent(p) as FrameworkElement;
            }
        }
    }
    static void Pump() {
        var frame=new DispatcherFrame();
        viewer.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>frame.Continue=false));
        Dispatcher.PushFrame(frame);
    }
    static void Menus(string code) {
        var menu=(Menu)Field("mainMenu");
        var top=(MenuItem[])Field("topMenus");
        var compact=(MenuItem)Field("compactMenu");
        var options=(Button)Field("viewOptionsButton");
        foreach(int width in new[]{320,980,1500}) {
            where=code+" menu "+width;
            viewer.Width=width; viewer.UpdateLayout(); Pump();viewer.UpdateLayout();
            bool folded=menu.Items.Contains(compact);
            Check(top.Length==9 && (folded?compact.Items.Count==9&&menu.Items.Count==1:menu.Items.Count==9),"missing top-level entries");
            Check(width!=320||folded,"did not collapse");
            Console.WriteLine(where+" actual="+viewer.ActualWidth+" bar="+menu.ActualWidth+" folded="+folded);
            Check(menu.ActualHeight<55&&options.ActualWidth>0,"top menu height or options");
            CheckText(menu);CheckText(options);
            if(width!=1500)continue;
            for(int i=0;i<top.Length;i++) {
                where=code+" popup "+i;
                Invoke("PopulateMenu",i);
                var item=top[i];
                if(!item.HasItems)continue; // Preferences opens its dialog directly.
                // A private desktop cannot retain mouse capture for a WPF Menu.
                // Host its real children in a persistent popup for measurement.
                var popup=new ContextMenu {PlacementTarget=menu,StaysOpen=true,FlowDirection=menu.FlowDirection};
                var entries=item.Items.Cast<object>().ToArray();
                item.Items.Clear();
                foreach(var e in entries)popup.Items.Add(e);
                try {
                    popup.IsOpen=true;Pump();popup.UpdateLayout();
                    Check(popup.IsVisible && popup.ActualWidth>0,"no popup");
                    Check(popup.ActualWidth<=SystemParameters.WorkArea.Width+2,"wider than work area");
                    CheckText(popup);popups++;
                } finally {
                    popup.IsOpen=false;popup.Items.Clear();
                    foreach(var e in entries)item.Items.Add(e);
                }
            }
        }
    }
    static void Preferences(string code) {
        Exception failure=null;
        viewer.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{
            var dialog=viewer.OwnedWindows.Cast<Window>().Single(w=>w.IsVisible);
            try {
                var grid=(Grid)dialog.Content;
                var save=grid.Children.OfType<WrapPanel>().Single().Children.OfType<Button>().Single(b=>b.IsDefault);
                save.Content=i18n.GetMethod("T").Invoke(null,new object[]{"套用並儲存"});
                var list=grid.Children.OfType<ListBox>().Single();
                Check(list.Items.Count==10,"category count");
                foreach(int width in new[]{920,760}) {
                    dialog.Width=width;
                    for(int i=0;i<list.Items.Count;i++) {
                        where=code+" prefs "+width+"/"+i;
                        list.SelectedIndex=i;list.ScrollIntoView(list.SelectedItem);
                        dialog.UpdateLayout();Pump();dialog.UpdateLayout();
                        Check(grid.Children.OfType<Grid>().Single().Children.Cast<UIElement>().Count(c=>c.IsVisible)==1,"visible category");
                        CheckText(grid);
                        foreach(var combo in Descendants(grid).OfType<ComboBox>()) {
                            if(!combo.IsEnabled)continue;
                            foreach(object choice in combo.Items) {
                                var item=choice as ComboBoxItem;
                                string value=(item==null?choice:item.Content) as string;
                                if(value==null)continue;
                                var sample=new TextBlock {Text=value,FontSize=combo.FontSize,FontFamily=combo.FontFamily,FontWeight=combo.FontWeight};
                                sample.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
                                Check(sample.DesiredSize.Width<=combo.ActualWidth-22,"wide choice "+sample.DesiredSize.Width+"/"+combo.ActualWidth+" "+value);
                            }
                        }
                        var buttons=grid.Children.OfType<WrapPanel>().Single().Children.OfType<Button>();
                        Check(buttons.Count()==2&&buttons.All(b=>b.IsVisible&&b.ActualWidth>0&&b.TranslatePoint(new Point(b.ActualWidth,0),grid).X<=grid.ActualWidth+1&&b.TranslatePoint(new Point(0,b.ActualHeight),grid).Y<=grid.ActualHeight+1),"footer buttons");
                        pages++;
                    }
                }
            }catch(Exception e){failure=e;}
            finally{dialog.Close();}
        }));
        Invoke("Preferences",7);
        if(failure!=null)throw failure;
    }
    static string T(string key) {return (string)i18n.GetMethod("T").Invoke(null,new object[]{key});}
    static void BrowseHelp(string code) {
        var prefs=Field("settings");
        var wheel=prefs.GetType().GetField("WheelZoom",Flags);
        var files=viewer.GetType().GetField("files",Flags);
        var index=viewer.GetType().GetField("index",Flags);
        object savedWheel=wheel.GetValue(prefs),savedFiles=files.GetValue(viewer),savedIndex=index.GetValue(viewer);
        var browse=((MenuItem[])Field("topMenus"))[2];
        try {
            foreach(bool zoom in new[]{false,true}) {
                where=code+" browse hints, wheel zoom="+zoom;
                wheel.SetValue(prefs,zoom);
                // Only construct the menu with a non-empty list. Restore before pumping WPF.
                try {
                    files.SetValue(viewer,new[]{"a.jpg","b.jpg"});index.SetValue(viewer,0);
                    Invoke("PopulateMenu",2);
                } finally {files.SetValue(viewer,savedFiles);index.SetValue(viewer,savedIndex);}
                var hint=browse.Items.OfType<MenuItem>().Single(i=>i.Header is TextBlock);
                var text=(TextBlock)hint.Header;
                Check(!hint.IsEnabled&&!hint.Focusable&&text.Text.Contains("←")&&text.Text.Contains("→")&&
                    text.Text.Contains("Page Up")&&text.Text.Contains("Page Down")&&text.Text.Contains("Ctrl")==zoom,
                    "navigation hint mismatched to wheel preference");
                var popup=new ContextMenu {PlacementTarget=(Menu)Field("mainMenu"),StaysOpen=true,FlowDirection=browse.FlowDirection};
                var entries=browse.Items.Cast<object>().ToArray();
                browse.Items.Clear();
                foreach(var item in entries)popup.Items.Add(item);
                try {
                    popup.IsOpen=true;Pump();popup.UpdateLayout();
                    Check(text.IsVisible&&text.ActualHeight>0&&popup.ActualWidth<=SystemParameters.WorkArea.Width+2,"hint layout");
                    CheckText(popup);
                } finally {popup.IsOpen=false;popup.Items.Clear();}
                InspectDialog(()=>Invoke("Help"),dialog=>{
                    dialog.Width=dialog.MinWidth;dialog.UpdateLayout();
                    var body=(StackPanel)((ScrollViewer)dialog.Content).Content;
                    var table=body.Children.OfType<Grid>().First();
                    var lines=Descendants(table).OfType<TextBlock>().Select(t=>t.Text).ToArray();
                    Check(lines.Contains("Page Up / Page Down")&&lines.Contains(T("滾輪"))&&
                        lines.Any(t=>t.Contains("Ctrl")),"missing navigation help");
                    string badge=T(zoom?"滾輪 / + / -":"Ctrl + 滾輪 / 右鍵 + 滾輪 / + / -");
                    Check(Descendants(body).OfType<TextBlock>().Any(t=>t.Text==badge),"wrong zoom shortcut in help");
                    CheckText(table);
                });
            }
        } finally {wheel.SetValue(prefs,savedWheel);Invoke("PopulateMenu",2);}
    }
    static void InspectDialog(Action open,Action<Window> inspect) {
        Exception failure=null;
        viewer.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{
            var dialog=viewer.OwnedWindows.Cast<Window>().Single(w=>w.IsVisible);
            try {dialog.UpdateLayout();inspect(dialog);}
            catch(Exception e){failure=e;}
            finally {if(dialog.IsVisible)dialog.Close();}
        }));
        open();
        if(failure!=null)throw failure;
    }
    static void PasswordDialogs(Assembly app,string code,string dir) {
        where=code+" password dialogs";
        var vaultField=app.GetType("BlinkView.ArchivePasswords").GetField("Vault");
        // Only synthetic entries beside the isolated probe. Exercise the old v38 reveal bit.
        string file=Path.Combine(dir,code+"-fixture.dat");
        const string sample="fixture-only";
        using(var writer=new BinaryWriter(File.Open(file,FileMode.CreateNew))) {
            writer.Write(38);writer.Write(true);writer.Write(0);writer.Write(1);
            writer.Write(sample);writer.Write("Fixture label");writer.Write(true);writer.Write(0);
        }
        Func<byte[],byte[]> copy=b=>(byte[])b.Clone();
        vaultField.SetValue(null,Activator.CreateInstance(vaultField.FieldType,file,copy,copy));
        try {
            InspectDialog(()=>Invoke("AskArchivePassword","fixture.pdf",true,false,CancellationToken.None),dialog=>{
                var options=Descendants(dialog).OfType<CheckBox>().ToArray();
                Check(options.Length==2 && options.All(x=>x.IsChecked==false),"save options must start off");
                options[1].IsChecked=true;
                dialog.UpdateLayout();CheckText(dialog);
                Check(Descendants(dialog).OfType<CheckBox>().Count()==2,"persistent reveal option");
                Check(Descendants(dialog).OfType<TextBlock>().Any(t=>t.Text==T("私人或機密檔案請勿勾選。兩項都不勾選時，輸入的密碼只供本次程式使用。")),"missing session advice");
            });
            for(int pass=0;pass<2;pass++) {
                InspectDialog(()=>Invoke("ArchivePasswordSettings"),dialog=>{
                    CheckText(dialog);
                    Check(Descendants(dialog).OfType<TextBlock>().Any(t=>t.Text==T("請勿儲存私人或機密檔案的密碼。密碼由目前 Windows 帳戶加密保護，但同一帳戶下的其他程式仍可能讀取。")),"missing storage advice");
                    var list=Descendants(dialog).OfType<ListBox>().Single();
                    var reveal=Descendants(dialog).OfType<CheckBox>().Single(x=>((TextBlock)x.Content).Text==T("顯示明文密碼（僅限本次開啟的視窗）"));
                    Check(reveal.IsChecked==false && !list.Items[0].ToString().Contains(sample) && list.Items[0].ToString().Contains("Fixture label"),"saved entry not masked");
                    reveal.IsChecked=true;
                    Check(list.Items[0].ToString().Contains(sample),"temporary reveal");
                    if(pass==0)Descendants(dialog).OfType<Button>().Single(b=>Equals(b.Content,T("儲存清單設定"))).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                });
            }
            using(var reader=new BinaryReader(File.OpenRead(file))) {
                Check(reader.ReadInt32()==38 && reader.ReadBoolean() && reader.ReadInt32()==0 && reader.ReadInt32()==1 &&
                    reader.ReadString()==sample && reader.ReadString()=="Fixture label" && !reader.ReadBoolean(),"legacy reveal flag not retired");
            }
            var import=viewer.GetType().GetMethod("ImportPasswordFile",Flags|BindingFlags.Static);
            var entries=(System.Collections.IList)Activator.CreateInstance(import.GetParameters()[1].ParameterType);
            var text=sample+"\tFixture label\n"+sample;
            File.WriteAllText(file+".txt",text);
            var summary=(string)import.Invoke(null,new object[]{file+".txt",entries});
            Check(entries.Count==1 && summary.Contains(T("原始文字檔仍含明文密碼，請妥善保管或自行刪除。")) &&
                !summary.Contains(sample) && File.ReadAllText(file+".txt")==text,"TXT import, notice or original changed");
        } finally {vaultField.SetValue(null,null);}
    }
    [STAThread] static int Main(string[] args) {
        var log=new StreamWriter(args[0],false,System.Text.Encoding.UTF8){AutoFlush=true};
        Console.SetOut(log);
        try {
            var dir=AppDomain.CurrentDomain.BaseDirectory;
            var app=Assembly.LoadFrom(Path.Combine(dir,"BlinkView.exe"));
            i18n=app.GetType("BlinkView.I18n");
            app.GetType("BlinkView.Settings").GetField("Temporary",Flags|BindingFlags.Static).SetValue(null,true);
            var cultures="zh-TW en-US zh-CN ja-JP ko-KR es-ES fr-FR de-DE pt-BR ru-RU id-ID hi-IN ar-SA bn-BD th-TH vi-VN it-IT tr-TR".Split(' ');
            new Application {ShutdownMode=ShutdownMode.OnExplicitShutdown};
            viewer=(Window)Activator.CreateInstance(app.GetType("BlinkView.Viewer"),Flags,null,new object[]{null,null},CultureInfo.InvariantCulture);
            viewer.WindowState=WindowState.Normal;viewer.Height=520;viewer.Show();viewer.Activate();Pump();
            var choices=(Array)i18n.GetMethod("AvailableLanguages").Invoke(null,null);
            Check(choices.Length==cultures.Length+1,"language count");
            Console.WriteLine("Work area (DIP) "+SystemParameters.WorkArea+" DPI "+VisualTreeHelper.GetDpi(viewer).PixelsPerInchX);
            foreach(string name in cultures.Concat(new[]{"zh-HK","it-CH","tr-CY","pl-PL"})) {
                where=name;
                string code=name=="pl-PL"?"en":name=="zh-HK"?"zh-TW":name.StartsWith("zh-")?name:name.Split('-')[0];
                Thread.CurrentThread.CurrentUICulture=CultureInfo.GetCultureInfo(name);
                i18n.GetMethod("Load").Invoke(null,new object[]{"auto"});
                Check((string)i18n.GetProperty("CurrentCode").GetValue(null,null)==code,"auto expected "+code);
                if(!cultures.Contains(name))continue;
                var label=(string)i18n.GetMethod("T").Invoke(null,new object[]{"_name"});
                Check(label!="_name" && (code=="en" || label!="English"),"language file not loaded");
                i18n.GetMethod("Load").Invoke(null,new object[]{code});
                Check((string)i18n.GetMethod("T").Invoke(null,new object[]{"_name"})==label,"manual and auto disagree");
                Check(choices.Cast<object>().Count(x=>x.ToString().EndsWith("("+code+")",StringComparison.Ordinal))==1,"language entry");
                Invoke("RefreshMenuHeaders");
                Menus(code);Preferences(code);
                if(app.GetName().Version>=new Version(0,99,1452,0))BrowseHelp(code);
                if(app.GetName().Version>=new Version(0,99,1450,0))PasswordDialogs(app,code,dir);
                Console.WriteLine("Checked "+name+" -> "+code);
            }
            Check(labels>0 && pages==cultures.Length*20,"missing label or category checks");
            Check(popups==cultures.Length*8,"expected eight popups per locale");
            Console.WriteLine("labels="+labels+" popups="+popups+" preferences="+pages+" failures="+failures);
            return failures==0?0:1;
        }catch(Exception e){Console.WriteLine(where+" "+e);return 2;}
        finally {if(viewer!=null)viewer.Close();log.Dispose();}
    }
}
