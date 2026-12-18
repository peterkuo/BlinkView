using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace BlinkView {
    sealed partial class Viewer {
        async void RunHeicBatchBenchmark() {
            if(benchmarking||fileBusy||restoringWork)return;
            if(files.Length==0) { Notice(I18n.T("目前清單沒有圖片。")); return; }
            benchmarking=true;
            StopSlideshow();
            loader.Cancel();
            version=-1;

            var cts=new CancellationTokenSource();
            var dialog=new Window {
                Owner=this,
                Title=I18n.T("臨時測試：100 張 HEIC 解碼速度"),
                FlowDirection=UiFlowDirection,
                Width=760,
                Height=520,
                WindowStartupLocation=WindowStartupLocation.CenterOwner,
                Background=Background,
                Foreground=Foreground
            };
            var root=new Grid { Margin=new Thickness(16) };
            root.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition());
            root.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });
            dialog.Content=root;

            var statusLabel=new TextBlock { Text=I18n.T("準備篩選目前清單中的 HEIC（最多 100 張）…"),Margin=new Thickness(0,0,0,10),TextWrapping=TextWrapping.Wrap };
            root.Children.Add(statusLabel);

            var box=new TextBox { IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,FontFamily=new System.Windows.Media.FontFamily("Consolas"),FontSize=12 };
            Grid.SetRow(box,1);
            root.Children.Add(box);

            var buttons=new WrapPanel { HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,12,0,0) };
            Grid.SetRow(buttons,2);
            root.Children.Add(buttons);

            var copyBtn=new Button { Content=I18n.T("複製報告"),Padding=new Thickness(16,6,16,6),Margin=new Thickness(0,0,10,0),IsEnabled=false };
            var stopBtn=new Button { Content=I18n.T("停止測試"),Padding=new Thickness(16,6,16,6),Margin=new Thickness(0,0,10,0) };
            var closeBtn=new Button { Content=I18n.T("關閉"),Padding=new Thickness(16,6,16,6),IsCancel=true };
            buttons.Children.Add(copyBtn);
            buttons.Children.Add(stopBtn);
            buttons.Children.Add(closeBtn);

            stopBtn.Click+=delegate { stopBtn.IsEnabled=false; statusLabel.Text=I18n.T("正在停止測試…"); cts.Cancel(); };
            copyBtn.Click+=delegate { try { Clipboard.SetText(box.Text); statusLabel.Text=I18n.T("已複製報告到剪貼簿。"); } catch(Exception ex) { statusLabel.Text=I18n.T("複製失敗：")+ex.Message; } };
            dialog.Closed+=delegate { cts.Cancel(); };

            string[] snapshot=(string[])files.Clone();
            int targetEdge=GridEdge;
            dialog.Show();

            try {
                string report=await Task.Run(delegate {
                    if(!loader.WaitIdle(10000))return I18n.T("仍有背景圖片載入未完成，請稍後再測。");
                    return HeicBatchBenchmark.Run(snapshot,targetEdge,delegate(string msg) {
                        if(!dialog.Dispatcher.HasShutdownStarted)
                            dialog.Dispatcher.BeginInvoke(new Action(delegate { statusLabel.Text=msg; }));
                    },cts.Token);
                });
                benchmarkReport=report;
                box.Text=report;
                statusLabel.Text=I18n.T("測試完成，可按「複製報告」貼回分析。");
                copyBtn.IsEnabled=true;
                stopBtn.IsEnabled=false;
            } catch(Exception ex) {
                box.Text=I18n.T("測試失敗：")+ex.Message;
                statusLabel.Text=I18n.T("測試發生錯誤。");
                stopBtn.IsEnabled=false;
            } finally {
                benchmarking=false;
                if(IsLoaded&&current!=null)Request(detailPath==current);
            }
        }
    }
}
