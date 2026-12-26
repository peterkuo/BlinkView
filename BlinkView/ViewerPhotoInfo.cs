using System;
using System.Collections.Generic;
using System.Threading;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace BlinkView {
    sealed partial class Viewer {
        static readonly string[] photoFields={"曝光補償","曝光模式","曝光程式","測光模式","閃光燈","白平衡",
            "快門","光圈","ISO","實際焦距","35 mm 等效焦距"};
        bool photoInfoExpanded;
        CancellationTokenSource photoInfoRead;
        Dictionary<string,string> photoReference;
        string photoReferencePath;

        void CancelPhotoInfoRead() {
            if(photoInfoRead==null)return;
            photoInfoRead.Cancel();
            photoInfoRead=null;
        }

        void AddPhotoInfoSection(InspectedPhotoInfo info) {
            CancelPhotoInfoRead();
            var panel=new StackPanel {Margin=new Thickness(4,6,4,4)};
            var section=new Expander {Header=I18n.T("相片資訊"),Foreground=Brushes.White,Content=panel,Margin=new Thickness(0,0,0,10)};
            section.Expanded+=delegate {
                photoInfoExpanded=true;
                LoadPhotoInfo(info,panel);
            };
            section.Collapsed+=delegate {photoInfoExpanded=false;CancelPhotoInfoRead();};
            inspectorBody.Children.Add(section);
            section.IsExpanded=photoInfoExpanded;
        }

        async void LoadPhotoInfo(InspectedPhotoInfo info,StackPanel panel) {
            if(info.ShootingSettings==null) {
                CancelPhotoInfoRead();
                var job=new CancellationTokenSource();
                photoInfoRead=job;
                panel.Children.Clear();
                panel.Children.Add(new TextBlock {Text=I18n.T("讀取中…")});
                try {
                    var values=await Task.Run(()=>{
                        using(var scope=new ArchiveScope(false,job.Token))
                        using(var lease=ArchiveSource.Materialize(info.DisplayPath))
                            return PhotoInfoPlugin.ReadAll(lease.Path,job.Token);
                    },job.Token);
                    if(job.IsCancellationRequested||info!=inspectorCurrentInfo)return;
                    info.ShootingSettings=values;
                } catch(OperationCanceledException) {return;}
                catch(Exception ex) {
                    if(!job.IsCancellationRequested&&info==inspectorCurrentInfo) {
                        AppLog.Write("Photo info","Could not read shooting settings",ex);
                        panel.Children.Clear();
                        panel.Children.Add(new TextBlock {Text=I18n.T("讀取失敗")});
                    }
                    return;
                } finally {if(photoInfoRead==job)photoInfoRead=null;job.Dispose();}
            }
            ShowPhotoSettings(info,panel);
        }

        void ShowPhotoSettings(InspectedPhotoInfo info,StackPanel panel) {
            CancelPhotoInfoRead();
            var values=info.ShootingSettings;
            panel.Children.Clear();
            bool comparing=photoReference!=null;
            if(comparing)panel.Children.Add(new TextBlock {Text=I18n.F("比較基準：{0}",ArchiveSource.Label(photoReferencePath)),
                ToolTip=photoReferencePath,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,4)});
            int count=0;
            var fields=values.Keys.AsEnumerable();
            if(comparing)fields=fields.Concat(photoReference.Keys);
            foreach(string key in photoFields.Concat(fields.OrderBy(k=>k,StringComparer.Ordinal)).Distinct()) {
                string current,prior=null;
                values.TryGetValue(key,out current);
                if(comparing)photoReference.TryGetValue(key,out prior);
                if(comparing?String.Equals(current,prior,StringComparison.Ordinal):current==null)continue;
                string value=I18n.T(current??"未記錄");
                if(comparing)value=I18n.T(prior??"未記錄")+" → "+value;
                var row=new TextBox {Text=I18n.T(key.Substring(key.LastIndexOf('\n')+1))+"   "+value,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,
                    BorderThickness=new Thickness(0),Background=Brushes.Transparent,Padding=new Thickness(0,2,0,2),
                    Foreground=comparing&&current!=null&&prior!=null?Brushes.Gold:Brushes.White};
                panel.Children.Add(row);count++;
            }
            if(count==0)panel.Children.Add(new TextBlock {Text=comparing?I18n.T("拍攝設定相同"):I18n.T("未記錄"),Foreground=Brushes.LightGray});
            var buttons=new WrapPanel {Margin=new Thickness(0,5,0,0)};
            var pin=new Button {Content=I18n.T("設為比較基準"),IsEnabled=values.Count>0&&values!=photoReference,Padding=new Thickness(6,3,6,3)};
            pin.Click+=delegate {photoReference=values;photoReferencePath=info.DisplayPath;ShowPhotoSettings(info,panel);};
            buttons.Children.Add(pin);
            if(comparing) {
                var clear=new Button {Content=I18n.T("清除基準"),Padding=pin.Padding,Margin=new Thickness(4,0,0,0)};
                clear.Click+=delegate {photoReference=null;photoReferencePath=null;ShowPhotoSettings(info,panel);};
                buttons.Children.Add(clear);
            }
            panel.Children.Add(buttons);
            if(RawPreviewDecoder.IsRawExtension(System.IO.Path.GetExtension(ArchiveSource.Label(info.DisplayPath)))) {
                var rawManualEntries=PluginCatalog.Extra("info").Where(e=>e.target=="raw-manual").ToArray();
                if(rawManualEntries.Length>0) {
                    var autoCheck=new CheckBox {
                        Content=I18n.T("自動背景讀取 RAW 直方圖"),
                        IsChecked=settings.AutoRawHistogram,
                        Foreground=Brushes.LightGray,
                        Margin=new Thickness(0,6,0,2)
                    };
                    panel.Children.Add(autoCheck);
                    Button firstBtn=null; StackPanel firstResult=null; PluginEntry firstEntry=null;
                    foreach(var entry in rawManualEntries) {
                        var command=new Button {Content=I18n.T(entry.Title),Margin=new Thickness(0,4,0,3),Padding=pin.Padding};
                        var result=new StackPanel();
                        command.Click+=delegate {RunManualInfo(info,entry,command,result);};
                        panel.Children.Add(command);panel.Children.Add(result);
                        if(firstBtn==null) { firstBtn=command; firstResult=result; firstEntry=entry; }
                    }
                    autoCheck.Click+=delegate {
                        settings.AutoRawHistogram=autoCheck.IsChecked==true;
                        settings.TrySave(false);
                        if(settings.AutoRawHistogram && firstBtn!=null && firstBtn.IsEnabled && firstResult.Children.Count==0)
                            RunManualInfo(info,firstEntry,firstBtn,firstResult);
                    };
                    if(settings.AutoRawHistogram && firstBtn!=null)
                        RunManualInfo(info,firstEntry,firstBtn,firstResult);
                }
            }
        }

        async void RunManualInfo(InspectedPhotoInfo info,PluginEntry entry,Button command,StackPanel result) {
            if(info!=inspectorCurrentInfo||!photoInfoExpanded||photoInfoRead!=null)return;
            var job=new CancellationTokenSource();
            photoInfoRead=job;command.IsEnabled=false;
            result.Children.Clear();
            result.Children.Add(new TextBlock {Text=I18n.T("讀取中…")});
            try {
                var fields=await Task.Run(()=>{
                    using(var scope=new ArchiveScope(false,job.Token))
                    using(var lease=ArchiveSource.Materialize(info.DisplayPath)) {
                        var read=entry.Bind<PhotoInfoPlugin.ReadSettings>("ManualRead");
                        return read==null?null:read(lease.Path,job.Token);
                    }
                },job.Token);
                if(job.IsCancellationRequested||info!=inspectorCurrentInfo)return;
                result.Children.Clear();
                if(fields!=null)foreach(var p in fields)result.Children.Add(new TextBox {
                    Text=I18n.T(p.Key)+(String.IsNullOrEmpty(p.Value)?"":"  "+p.Value),IsReadOnly=true,BorderThickness=new Thickness(0),
                    TextWrapping=TextWrapping.Wrap,Background=Brushes.Transparent,Foreground=Brushes.White,Padding=new Thickness(0,2,0,2)
                });
                if(result.Children.Count==0)result.Children.Add(new TextBlock {Text=I18n.T("讀取失敗")});
            } catch(OperationCanceledException) {}
            catch(Exception ex) {
                if(!job.IsCancellationRequested&&info==inspectorCurrentInfo) {
                    AppLog.Write("Manual info",entry.Identity,ex);
                    result.Children.Clear();result.Children.Add(new TextBlock {Text=I18n.T("讀取失敗")});
                }
            } finally {
                if(photoInfoRead==job)photoInfoRead=null;
                command.IsEnabled=true;job.Dispose();
            }
        }
    }
}
