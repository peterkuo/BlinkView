using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Microsoft.Win32;

namespace BlinkView {
    sealed partial class Viewer {
        bool TryGetCurrentPdfPage(out string pdfPath,out int pageIndexZeroBased,out string entry,bool checkExists=true) {
            pdfPath=null;
            pageIndexZeroBased=-1;
            entry=FocusedPicture();
            if(String.IsNullOrEmpty(entry)||!PdfAnnotator.IsAvailable)return false;
            string pageName;
            if(!PdfSource.Split(entry,out pdfPath,out pageName))return false;
            if(String.IsNullOrEmpty(pdfPath)||checkExists&&!File.Exists(pdfPath))return false;
            int ordinal;
            if(!Int32.TryParse(System.IO.Path.GetFileNameWithoutExtension(pageName),NumberStyles.None,CultureInfo.InvariantCulture,out ordinal)||ordinal<1)
                return false;
            pageIndexZeroBased=ordinal-1;
            return true;
        }

        static async Task<T> ReadPdfDetails<T>(string path,FileStamp drawn,CancellationToken token,Func<T> read) {
            try {
                return await Task.Run(()=>{
                    using(new PdfSource.PriorityScope(PdfSource.RenderPriority.Preload)) {
                        if(ArchiveSource.CheckPreload(path,token)!=PreloadDecision.AllowLocal)return default(T);
                        var stamp=FileStamp.ReadPhysical(path);
                        if(stamp==null||drawn!=null&&!FileStamp.Same(drawn,stamp))return default(T);
                        T value=read();
                        token.ThrowIfCancellationRequested();
                        return FileStamp.Same(stamp,FileStamp.ReadPhysical(path))?value:default(T);
                    }
                },token);
            } catch(OperationCanceledException) {}
            catch(Exception ex) {AppLog.Write("PDF","Could not read document metadata",ex);}
            return default(T);
        }

        async void AddPdfUnlockCommand(MenuItem menu,string path,string entry) {
            int position=menu.Items.Count;
            var list=files;
            var drawn=DisplayedStamp(entry);
            using(var owner=new CancellationTokenSource()) {
                RoutedEventHandler close=(sender,e)=>{if(e.OriginalSource==menu)owner.Cancel();};
                EventHandler quit=delegate {owner.Cancel();};
                menu.SubmenuClosed+=close;
                Closed+=quit;
                try {
                    var token=owner.Token;
                    bool encrypted=await ReadPdfDetails(path,drawn,token,()=>PdfAnnotator.ShowUnlockCommand(path,token));
                    if(!encrypted||token.IsCancellationRequested||!IsLoaded||!menu.IsSubmenuOpen||
                        files!=list||entry!=FocusedPicture()||position>menu.Items.Count)return;
                    menu.Items.Insert(position,Command("另存無密碼 PDF 副本…",()=>{
                        if(files==list&&entry==FocusedPicture())SaveUnlockedPdfCopy();
                    }));
                } finally {
                    menu.SubmenuClosed-=close;
                    Closed-=quit;
                }
            }
        }

        FileStamp PdfDeliveryStamp(string pdfPath,string entry) {
            var drawn=DisplayedStamp(entry);
            if(drawn!=null&&FileStamp.Same(drawn,FileStamp.ReadPhysical(pdfPath)))return drawn;
            Notice(I18n.T("檔案已變更或無法核對，已略過。"));
            return null;
        }

        void CopyAllPdfText() {
            string pdfPath,entry;
            int pageIndex;
            if(!TryGetCurrentPdfPage(out pdfPath,out pageIndex,out entry))return;
            var drawn=PdfDeliveryStamp(pdfPath,entry);
            if(drawn==null)return;
            try {
                Mouse.OverrideCursor=Cursors.Wait;
                int totalPages,extractedPages;
                bool truncated;
                CancelClipboardImage();
                int ticket=++inspectorCopyVersion;
                uint sequence=ClipboardPictureData.Sequence();
                string allText;
                IntPtr hwnd=new System.Windows.Interop.WindowInteropHelper(this).Handle;
                bool copied=false;
                string clipError=null;
                using(var input=PdfAnnotator.OpenSource(pdfPath,drawn)) {
                    allText=PdfAnnotator.ExtractOpenedText(input,out totalPages,out extractedPages,out truncated);
                    Mouse.OverrideCursor=null;
                    if(!String.IsNullOrWhiteSpace(allText))for(int attempt=0;attempt<4&&!copied;attempt++) {
                        try {
                            if(!IsLoaded||ticket!=inspectorCopyVersion)return;
                            ClipboardText.WriteIfCurrent(hwnd,allText,sequence);
                            copied=true;
                        } catch(OperationCanceledException){return;}
                        catch(Exception cex) {
                            clipError=cex.Message;
                            Thread.Sleep(35);
                        }
                    }
                }
                if(String.IsNullOrWhiteSpace(allText)) {
                    MessageBox.Show(this,I18n.T("這份 PDF 沒有可複製的文字層（可能是純圖片掃描檔）。"),
                        I18n.T("複製 PDF 全文"),MessageBoxButton.OK,MessageBoxImage.Information);
                    return;
                }
                if(!copied) {
                    MessageBox.Show(this,I18n.F("寫入剪貼簿失敗：{0}",clipError??String.Empty),
                        I18n.T("複製 PDF 全文"),MessageBoxButton.OK,MessageBoxImage.Warning);
                    return;
                }
                string msg=truncated
                    ?I18n.F("已複製前 {0}／{1} 頁文字（共 {2} 字，因超過長度上限而截斷）。",extractedPages,totalPages,allText.Length)
                    :I18n.F("已複製全部 {0} 頁文字（共 {1} 字）。",totalPages,allText.Length);
                MessageBox.Show(this,msg,I18n.T("複製 PDF 全文"),MessageBoxButton.OK,MessageBoxImage.Information);
            } catch(PdfTextRestrictedException) {
                Mouse.OverrideCursor=null;
                MessageBox.Show(this,I18n.T("此 PDF 的權限設定禁止複製文字。"),
                    I18n.T("複製 PDF 全文"),MessageBoxButton.OK,MessageBoxImage.Warning);
            } catch(Exception ex) {
                Mouse.OverrideCursor=null;
                AppLog.Write("PDF copy text","Extract all text failed",ex);
                MessageBox.Show(this,I18n.F("無法擷取 PDF 全文：{0}",ex.Message),
                    I18n.T("複製 PDF 全文"),MessageBoxButton.OK,MessageBoxImage.Error);
            }
        }

        void ExtractPdfPagesDialog() {
            string pdfPath,entry;
            int pageIndex;
            if(!TryGetCurrentPdfPage(out pdfPath,out pageIndex,out entry))return;
            var drawn=PdfDeliveryStamp(pdfPath,entry);
            if(drawn==null)return;
            int totalPages=PdfCatalogPageCount(pdfPath);
            if(totalPages<1)totalPages=PdfTraditional.TryGetPageCount(pdfPath,CancellationToken.None);
            if(totalPages<1)return;

            var dlg=new Window {
                Owner=this,
                Title=I18n.T("擷取 PDF 頁面另存"),
                FlowDirection=UiFlowDirection,
                SizeToContent=SizeToContent.WidthAndHeight,
                WindowStartupLocation=WindowStartupLocation.CenterOwner,
                Background=Background,
                Foreground=Foreground
            };
            var panel=new StackPanel {Margin=new Thickness(18),MinWidth=340};
            dlg.Content=panel;
            panel.Children.Add(new TextBlock {
                Text=I18n.F("輸入要擷取的頁碼或範圍（總共 {0} 頁，例如：3 或 1-5 或 1,3-5,8）",totalPages),
                TextWrapping=TextWrapping.Wrap,
                MaxWidth=420
            });
            var input=new TextBox {Text=(pageIndex+1).ToString(CultureInfo.InvariantCulture),Margin=new Thickness(0,10,0,6)};
            panel.Children.Add(input);
            var errText=new TextBlock {Foreground=new SolidColorBrush(Color.FromRgb(248,113,113)),Margin=new Thickness(0,0,0,8)};
            panel.Children.Add(errText);
            var btns=new WrapPanel {HorizontalAlignment=HorizontalAlignment.Right};
            var okBtn=new Button {Content=I18n.T("另存新檔…"),IsDefault=true,Padding=new Thickness(12,5,12,5),Margin=new Thickness(0,0,8,0)};
            var cancelBtn=new Button {Content=I18n.T("取消"),IsCancel=true,Padding=new Thickness(12,5,12,5)};
            btns.Children.Add(okBtn);
            btns.Children.Add(cancelBtn);
            panel.Children.Add(btns);

            string chosenRange=null;
            okBtn.Click+=delegate {
                string norm;
                int selCount;
                if(!PdfAnnotator.TryNormalizePageRange(input.Text,totalPages,out norm,out selCount)) {
                    errText.Text=I18n.F("頁碼範圍無效，請輸入 1～{0} 之間的頁碼或區間。",totalPages);
                    return;
                }
                chosenRange=norm;
                dlg.DialogResult=true;
            };
            dlg.Loaded+=delegate { input.Focus(); input.SelectAll(); };
            if(dlg.ShowDialog()!=true||String.IsNullOrEmpty(chosenRange))return;

            string dir=System.IO.Path.GetDirectoryName(pdfPath);
            string baseName=System.IO.Path.GetFileNameWithoutExtension(pdfPath);
            string safeSuffix=chosenRange.Replace(',','_');
            var sfd=new SaveFileDialog {
                Title=I18n.T("擷取 PDF 頁面另存"),
                InitialDirectory=dir,
                FileName=baseName+"_p"+safeSuffix+".pdf",
                Filter="PDF (*.pdf)|*.pdf",
                DefaultExt=".pdf",
                OverwritePrompt=true
            };
            FileStamp chosen=null;
            sfd.FileOk+=delegate {chosen=FileStamp.ReadPhysical(sfd.FileName);};
            if(sfd.ShowDialog(this)!=true)return;
            if(String.Equals(System.IO.Path.GetFullPath(sfd.FileName),System.IO.Path.GetFullPath(pdfPath),StringComparison.OrdinalIgnoreCase)) {
                MessageBox.Show(this,I18n.T("請另存為不同檔名，避免覆寫原檔。"),I18n.T("擷取 PDF 頁面另存"),MessageBoxButton.OK,MessageBoxImage.Warning);
                return;
            }
            try {
                Mouse.OverrideCursor=Cursors.Wait;
                PdfAnnotator.ExtractPagesChecked(pdfPath,chosenRange,sfd.FileName,drawn,chosen);
                Mouse.OverrideCursor=null;
                var openNew=MessageBox.Show(this,
                    I18n.F("已擷取頁面並儲存：\n{0}\n\n要立即開啟這份新檔案嗎？",sfd.FileName),
                    I18n.T("擷取 PDF 頁面另存"),MessageBoxButton.YesNo,MessageBoxImage.Information);
                if(openNew==MessageBoxResult.Yes)StartIncoming(new[]{sfd.FileName},false);
            } catch(Exception ex) {
                Mouse.OverrideCursor=null;
                AppLog.Write("PDF extract","Extract pages failed",ex);
                MessageBox.Show(this,I18n.F("擷取頁面失敗：{0}",ex.Message),I18n.T("擷取 PDF 頁面另存"),MessageBoxButton.OK,MessageBoxImage.Error);
            }
        }

        void SaveUnlockedPdfCopy() {
            string pdfPath,entry;
            int pageIndex;
            if(!TryGetCurrentPdfPage(out pdfPath,out pageIndex,out entry))return;
            var drawn=PdfDeliveryStamp(pdfPath,entry);
            if(drawn==null)return;
            var confirm=MessageBox.Show(this,
                I18n.T("即將另存一份「移除開啟密碼」的 PDF 副本，方便本機歸檔或列印。\n請注意妥善保管，避免外流敏感個資。要繼續嗎？"),
                I18n.T("另存無密碼 PDF 副本"),MessageBoxButton.YesNo,MessageBoxImage.Question);
            if(confirm!=MessageBoxResult.Yes)return;

            string dir=System.IO.Path.GetDirectoryName(pdfPath);
            string baseName=System.IO.Path.GetFileNameWithoutExtension(pdfPath);
            var sfd=new SaveFileDialog {
                Title=I18n.T("另存無密碼 PDF 副本"),
                InitialDirectory=dir,
                FileName=baseName+"_unlocked.pdf",
                Filter="PDF (*.pdf)|*.pdf",
                DefaultExt=".pdf",
                OverwritePrompt=true
            };
            FileStamp chosen=null;
            sfd.FileOk+=delegate {chosen=FileStamp.ReadPhysical(sfd.FileName);};
            if(sfd.ShowDialog(this)!=true)return;
            if(String.Equals(System.IO.Path.GetFullPath(sfd.FileName),System.IO.Path.GetFullPath(pdfPath),StringComparison.OrdinalIgnoreCase)) {
                MessageBox.Show(this,I18n.T("請另存為不同檔名，避免覆寫原檔。"),I18n.T("另存無密碼 PDF 副本"),MessageBoxButton.OK,MessageBoxImage.Warning);
                return;
            }
            try {
                Mouse.OverrideCursor=Cursors.Wait;
                PdfAnnotator.SaveUnlockedCopyChecked(pdfPath,sfd.FileName,drawn,chosen);
                Mouse.OverrideCursor=null;
                MessageBox.Show(this,I18n.F("已儲存無密碼副本：\n{0}",sfd.FileName),
                    I18n.T("另存無密碼 PDF 副本"),MessageBoxButton.OK,MessageBoxImage.Information);
            } catch(Exception ex) {
                Mouse.OverrideCursor=null;
                AppLog.Write("PDF unlock","Save unlocked copy failed",ex);
                MessageBox.Show(this,I18n.F("儲存無密碼副本失敗：{0}",ex.Message),
                    I18n.T("另存無密碼 PDF 副本"),MessageBoxButton.OK,MessageBoxImage.Error);
            }
        }

        void OpenPdfAnnotator() {
            string pdfPath,entry;
            int pageIndex;
            if(!TryGetCurrentPdfPage(out pdfPath,out pageIndex,out entry))return;

            StopSequentialHold();StopRandomHold();StopSlideshow();
            var opened=FileStamp.ReadPhysical(pdfPath);
            var drawn=DisplayedStamp(entry);
            if(opened==null||drawn!=null&&!FileStamp.Same(drawn,opened)) {
                Notice(I18n.T("檔案已變更或無法核對，已略過。"));
                return;
            }
            bool hasText;
            Size logicalSize=Size.Empty;
            BitmapSource pageImage=null;
            try {
                pageImage=PdfTraditional.RenderOriginalPage(entry,2400,1819,1819,0,0,false,
                    CancellationToken.None,default(PdfSource.RasterViewport),true,out hasText,out logicalSize);
            } catch(Exception ex) {
                AppLog.Write("PDF annotate","Could not render page for annotation",ex);
            }
            if(pageImage==null) {
                MessageBox.Show(this,I18n.T("無法載入此 PDF 頁面進行標註。"),I18n.T("PDF 標註"),MessageBoxButton.OK,MessageBoxImage.Warning);
                return;
            }

            int totalPages=PdfCatalogPageCount(pdfPath);
            if(totalPages<1)totalPages=PdfTraditional.TryGetPageCount(pdfPath,CancellationToken.None);
            if(totalPages<1)totalPages=pageIndex+1;
            double pageWidthPt=logicalSize.Width>0?logicalSize.Width*72.0/96.0:595.0;
            bool isEncrypted,isReadOnly;
            PdfAnnotator.IsProtectedOrReadOnly(pdfPath,out isEncrypted,out isReadOnly);

            if(!FileStamp.Same(opened,FileStamp.ReadPhysical(pdfPath))) {
                Notice(I18n.T("檔案已變更或無法核對，已略過。"));
                return;
            }
            var dialog=new PdfAnnotateDialog(this,UiFlowDirection,pdfPath,opened,pageIndex,totalPages,pageImage,pageWidthPt,isEncrypted,isReadOnly,
                settings.LastPdfSignaturePath,delegate(string sigPath) {
                    if(!String.IsNullOrEmpty(sigPath) && !String.Equals(settings.LastPdfSignaturePath,sigPath,StringComparison.OrdinalIgnoreCase)) {
                        settings.LastPdfSignaturePath=sigPath;
                        settings.TrySave(false);
                    }
                });
            dialog.ShowDialog();
            if(dialog.OverwroteOriginal) {
                Reopen();
            } else if(!String.IsNullOrEmpty(dialog.SavedNewPath)) {
                var openNew=MessageBox.Show(this,
                    I18n.F("已儲存標註檔案：\n{0}\n\n要立即開啟這份新檔案嗎？",dialog.SavedNewPath),
                    I18n.T("PDF 標註"),MessageBoxButton.YesNo,MessageBoxImage.Information);
                if(openNew==MessageBoxResult.Yes)StartIncoming(new[]{dialog.SavedNewPath},false);
            }
        }
    }

    sealed class PdfAnnotateDialog : Window {
        enum AnnotTool { Pen, Highlighter, Text, Redact }

        sealed class AnnotItem {
            public PdfInkStroke Stroke;
            public PdfTextNote Note;
            public PdfRedactRect Redact;
            public PdfImageStamp ImageStamp;
            public UIElement Visual;
        }

        readonly string sourcePdfPath;
        readonly FileStamp openedSource;
        readonly int totalPages;
        readonly bool isEncrypted;
        readonly bool isReadOnly;
        int pageIndex;
        double pageWidthPt;
        double canvasW,canvasH;

        readonly Grid pageGrid;
        readonly Image bgImage;
        readonly Canvas overlay;
        readonly TextBlock statusText,pageLabel;
        readonly Button prevPageBtn,nextPageBtn,penBtn,hlBtn,textBtn,redactBtn,imgBtn,lastImgBtn,undoBtn,clearBtn,saveAsBtn,overwriteBtn;
        string lastSignaturePath;
        readonly Action<string> onSignaturePathUsed;
        readonly CheckBox backdropCheck;
        readonly ComboBox sizeCombo;
        readonly List<Button> colorButtons=new List<Button>();
        readonly Dictionary<int,List<AnnotItem>> pageItems=new Dictionary<int,List<AnnotItem>>();
        readonly Dictionary<int,Tuple<BitmapSource,double>> pageImageCache=new Dictionary<int,Tuple<BitmapSource,double>>();
        List<AnnotItem> items;

        AnnotTool activeTool=AnnotTool.Pen;
        Color activeColor=Color.FromRgb(220,38,38);
        double activePenWidth=3.0;
        double activeFontSize=18.0;

        PdfInkStroke drawingStroke;
        Polyline drawingLine;
        Rectangle drawingRedactRect;
        Point redactStartCanvas;
        TextBox inlineEditor;
        AnnotItem draggingItem;
        Point dragStartCanvas;
        double dragOrigNormX,dragOrigNormY;

        public bool OverwroteOriginal { get; private set; }
        public string SavedNewPath { get; private set; }

        static readonly Color[] SwatchColors=new[] {
            Color.FromRgb(220,38,38),   // Red
            Color.FromRgb(29,78,216),   // Blue
            Color.FromRgb(17,24,39),    // Black
            Color.FromRgb(21,128,61),   // Green
            Color.FromRgb(234,179,8),   // Yellow
            Color.FromRgb(255,255,255)  // White (for whiteout redact)
        };

        public PdfAnnotateDialog(Window owner,FlowDirection flow,string pdfPath,FileStamp opened,int pageIndexZeroBased,int totalPageCount,
            BitmapSource pageImage,double pageWidthPt,bool encrypted,bool readOnly,string initialSignaturePath=null,Action<string> signatureUsedCallback=null) {
            sourcePdfPath=pdfPath;
            openedSource=opened;
            lastSignaturePath=initialSignaturePath??"";
            onSignaturePathUsed=signatureUsedCallback;
            pageIndex=pageIndexZeroBased;
            totalPages=Math.Max(pageIndexZeroBased+1,totalPageCount);
            this.pageWidthPt=pageWidthPt>10?pageWidthPt:595.0;
            isEncrypted=encrypted;
            isReadOnly=readOnly;
            pageImageCache[pageIndex]=Tuple.Create(pageImage,this.pageWidthPt);
            items=GetOrCreatePageItems(pageIndex);

            Owner=owner;
            FlowDirection=flow;
            WindowStartupLocation=WindowStartupLocation.CenterOwner;
            Width=Math.Min(1360,Math.Max(920,SystemParameters.WorkArea.Width*0.88));
            Height=Math.Min(980,Math.Max(620,SystemParameters.WorkArea.Height*0.88));
            Background=new SolidColorBrush(Color.FromRgb(24,24,27));
            Foreground=Brushes.White;

            var root=new DockPanel();

            var bar=new WrapPanel {
                Orientation=Orientation.Horizontal,
                Background=new SolidColorBrush(Color.FromRgb(39,39,42)),
                Margin=new Thickness(0)
            };
            DockPanel.SetDock(bar,Dock.Top);

            prevPageBtn=MakeToolbarButton(I18n.T("上一頁"),delegate { SwitchPage(pageIndex-1); });
            pageLabel=new TextBlock {
                VerticalAlignment=VerticalAlignment.Center,
                Margin=new Thickness(4,0,4,0),
                Foreground=Brushes.White,
                FontSize=12
            };
            nextPageBtn=MakeToolbarButton(I18n.T("下一頁"),delegate { SwitchPage(pageIndex+1); });
            if(totalPages>1) {
                bar.Children.Add(prevPageBtn);
                bar.Children.Add(pageLabel);
                bar.Children.Add(nextPageBtn);
                bar.Children.Add(MakeSpacer());
            }

            penBtn=MakeToolbarButton(I18n.T("畫筆"),delegate { SelectTool(AnnotTool.Pen); });
            hlBtn=MakeToolbarButton(I18n.T("螢光筆"),delegate { SelectTool(AnnotTool.Highlighter); });
            textBtn=MakeToolbarButton(I18n.T("文字"),delegate { SelectTool(AnnotTool.Text); });
            redactBtn=MakeToolbarButton(I18n.T("實心矩形"),delegate { SelectTool(AnnotTool.Redact); });
            redactBtn.ToolTip=I18n.T("拖曳繪製實心矩形。底下的內容不會被刪除（Ctrl+Z 復原）。");
            imgBtn=MakeToolbarButton(I18n.T("貼上簽名圖…"),InsertSignatureImage);
            lastImgBtn=MakeToolbarButton(I18n.T("上次簽名圖"),InsertLastSignatureImage);
            imgBtn.ToolTip=lastImgBtn.ToolTip=I18n.T("貼上簽名圖只會加入圖片，不會建立數位簽章。");
            lastImgBtn.Visibility=!String.IsNullOrEmpty(lastSignaturePath)&&File.Exists(lastSignaturePath)?Visibility.Visible:Visibility.Collapsed;
            bar.Children.Add(penBtn);
            bar.Children.Add(hlBtn);
            bar.Children.Add(textBtn);
            bar.Children.Add(redactBtn);
            bar.Children.Add(imgBtn);
            bar.Children.Add(lastImgBtn);
            bar.Children.Add(MakeSpacer());

            for(int i=0;i<SwatchColors.Length;i++) {
                Color c=SwatchColors[i];
                var sb=new Button {
                    Width=22,Height=22,Margin=new Thickness(2,6,2,6),
                    Background=new SolidColorBrush(c),
                    BorderThickness=new Thickness(2),
                    BorderBrush=Brushes.Transparent,
                    Tag=c
                };
                sb.Click+=delegate { SelectColor(c); };
                colorButtons.Add(sb);
                bar.Children.Add(sb);
            }
            bar.Children.Add(MakeSpacer());

            sizeCombo=new ComboBox {Width=80,Margin=new Thickness(4,6,4,6),VerticalContentAlignment=VerticalAlignment.Center};
            sizeCombo.SelectionChanged+=OnSizeChanged;
            bar.Children.Add(sizeCombo);
            backdropCheck=new CheckBox {
                Content=I18n.T("白底"),
                IsChecked=true,
                Foreground=Brushes.White,
                VerticalAlignment=VerticalAlignment.Center,
                Margin=new Thickness(4,0,4,0),
                ToolTip=I18n.T("文字標註加半透明白底，在雜亂或深色背景上更清晰")
            };
            bar.Children.Add(backdropCheck);
            bar.Children.Add(MakeSpacer());

            undoBtn=MakeToolbarButton(I18n.T("復原"),UndoLast);
            clearBtn=MakeToolbarButton(I18n.T("全部清除"),ClearAll);
            bar.Children.Add(undoBtn);
            bar.Children.Add(clearBtn);
            bar.Children.Add(MakeSpacer());

            saveAsBtn=MakeToolbarButton(I18n.T("另存新檔…"),delegate { SaveToNewFile(); });
            saveAsBtn.Background=new SolidColorBrush(Color.FromRgb(37,99,235));
            saveAsBtn.Foreground=Brushes.White;
            overwriteBtn=MakeToolbarButton(I18n.T("覆寫原檔"),delegate { OverwriteOriginalFile(); });
            if(isEncrypted||isReadOnly) {
                overwriteBtn.IsEnabled=false;
                overwriteBtn.ToolTip=isEncrypted?I18n.T("加密 PDF 僅支援另存新檔。"):I18n.T("唯讀檔案僅支援另存新檔。");
            }
            var closeBtn=MakeToolbarButton(I18n.T("關閉"),delegate { Close(); });
            bar.Children.Add(saveAsBtn);
            bar.Children.Add(overwriteBtn);
            bar.Children.Add(closeBtn);
            root.Children.Add(bar);

            statusText=new TextBlock {
                Margin=new Thickness(12,6,12,6),
                Foreground=new SolidColorBrush(Color.FromRgb(212,212,216)),
                TextWrapping=TextWrapping.Wrap,
                FontSize=12
            };
            var statusBorder=new Border {
                Background=new SolidColorBrush(Color.FromRgb(32,32,36)),
                Child=statusText
            };
            DockPanel.SetDock(statusBorder,Dock.Bottom);
            root.Children.Add(statusBorder);

            pageGrid=new Grid {
                Background=Brushes.White,
                HorizontalAlignment=HorizontalAlignment.Center,
                VerticalAlignment=VerticalAlignment.Center,
                Margin=new Thickness(16)
            };
            bgImage=new Image {
                Stretch=Stretch.Fill,
                IsHitTestVisible=false
            };
            RenderOptions.SetBitmapScalingMode(bgImage,BitmapScalingMode.HighQuality);
            overlay=new Canvas {
                Background=Brushes.Transparent,
                ClipToBounds=true,
                Cursor=Cursors.Cross
            };
            overlay.MouseLeftButtonDown+=OnCanvasMouseDown;
            overlay.MouseMove+=OnCanvasMouseMove;
            overlay.MouseLeftButtonUp+=OnCanvasMouseUp;

            pageGrid.Children.Add(bgImage);
            pageGrid.Children.Add(overlay);

            var scroller=new ScrollViewer {
                HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                Content=pageGrid
            };
            root.Children.Add(scroller);
            Content=root;

            PreviewKeyDown+=OnDialogKeyDown;
            Closing+=OnDialogClosing;

            ApplyPageVisual(pageImage,this.pageWidthPt);
            SelectColor(SwatchColors[0]);
            SelectTool(AnnotTool.Pen);
            UpdateActionStates();
        }

        List<AnnotItem> GetOrCreatePageItems(int idx) {
            List<AnnotItem> list;
            if(!pageItems.TryGetValue(idx,out list)) {
                list=new List<AnnotItem>();
                pageItems[idx]=list;
            }
            return list;
        }

        int TotalAnnotationCount(out int annotatedPageCount) {
            int total=0;
            annotatedPageCount=0;
            foreach(var kv in pageItems) {
                if(kv.Value!=null&&kv.Value.Count>0) {
                    annotatedPageCount++;
                    total+=kv.Value.Count;
                }
            }
            return total;
        }

        void ApplyPageVisual(BitmapSource pageImage,double widthPt) {
            pageWidthPt=widthPt>10?widthPt:595.0;
            double maxRenderH=Math.Max(480,Height-130);
            double scale=Math.Min(1.0,Math.Min((Width-80)/pageImage.PixelWidth,maxRenderH/pageImage.PixelHeight));
            canvasW=Math.Max(100,Math.Round(pageImage.PixelWidth*scale));
            canvasH=Math.Max(100,Math.Round(pageImage.PixelHeight*scale));
            pageGrid.Width=canvasW;pageGrid.Height=canvasH;
            bgImage.Source=pageImage;bgImage.Width=canvasW;bgImage.Height=canvasH;
            overlay.Width=canvasW;overlay.Height=canvasH;
            overlay.Children.Clear();
            items=GetOrCreatePageItems(pageIndex);
            foreach(var item in items) {
                if(item.Visual!=null)overlay.Children.Add(item.Visual);
            }
            Title=I18n.F("PDF 標註 — 第 {0} 頁（{1}）",pageIndex+1,System.IO.Path.GetFileName(sourcePdfPath));
            pageLabel.Text=I18n.F("{0} / {1}",pageIndex+1,totalPages);
            prevPageBtn.IsEnabled=pageIndex>0;
            nextPageBtn.IsEnabled=pageIndex+1<totalPages;
            UpdateActionStates();
        }

        void SwitchPage(int targetPage) {
            CommitInlineText();
            if(targetPage<0||targetPage>=totalPages||targetPage==pageIndex)return;
            Tuple<BitmapSource,double> cached;
            if(!pageImageCache.TryGetValue(targetPage,out cached)) {
                if(!FileStamp.Same(openedSource,FileStamp.ReadPhysical(sourcePdfPath))) {
                    statusText.Text=I18n.T("檔案已變更或無法核對，已略過。");
                    return;
                }
                string entry=sourcePdfPath+"\\"+(targetPage+1).ToString("D6",CultureInfo.InvariantCulture)+".png";
                bool hasText;
                Size logicalSize=Size.Empty;
                BitmapSource bmp=null;
                try {
                    Mouse.OverrideCursor=Cursors.Wait;
                    bmp=PdfTraditional.RenderOriginalPage(entry,2400,1819,1819,0,0,false,
                        CancellationToken.None,default(PdfSource.RasterViewport),true,out hasText,out logicalSize);
                } catch(Exception ex) {
                    AppLog.Write("PDF annotate","Could not render page "+(targetPage+1),ex);
                } finally {
                    Mouse.OverrideCursor=null;
                }
                if(bmp==null)return;
                if(!FileStamp.Same(openedSource,FileStamp.ReadPhysical(sourcePdfPath))) {
                    statusText.Text=I18n.T("檔案已變更或無法核對，已略過。");
                    return;
                }
                double wPt=logicalSize.Width>0?logicalSize.Width*72.0/96.0:595.0;
                if(pageImageCache.Count>=12)pageImageCache.Clear();
                cached=Tuple.Create(bmp,wPt);
                pageImageCache[targetPage]=cached;
            }
            pageIndex=targetPage;
            ApplyPageVisual(cached.Item1,cached.Item2);
        }

        Button MakeToolbarButton(string text,Action click) {
            var b=new Button {
                Content=text,
                Margin=new Thickness(3,6,3,6),
                Padding=new Thickness(9,4,9,4),
                Background=new SolidColorBrush(Color.FromRgb(63,63,70)),
                Foreground=Brushes.White,
                BorderBrush=new SolidColorBrush(Color.FromRgb(82,82,91))
            };
            b.Click+=delegate { click(); };
            return b;
        }

        static FrameworkElement MakeSpacer() {
            return new Border {Width=1,Height=20,Margin=new Thickness(5,8,5,8),Background=new SolidColorBrush(Color.FromRgb(82,82,91))};
        }

        void SelectTool(AnnotTool tool) {
            CommitInlineText();
            activeTool=tool;
            if(tool==AnnotTool.Highlighter&&activeColor==SwatchColors[0])SelectColor(SwatchColors[4]);
            else if(tool==AnnotTool.Text&&(activeColor==SwatchColors[4]||activeColor==SwatchColors[5]))SelectColor(SwatchColors[1]);
            else if(tool==AnnotTool.Redact)SelectColor(SwatchColors[2]);

            var activeBg=new SolidColorBrush(Color.FromRgb(14,116,144));
            var idleBg=new SolidColorBrush(Color.FromRgb(63,63,70));
            penBtn.Background=tool==AnnotTool.Pen?activeBg:idleBg;
            hlBtn.Background=tool==AnnotTool.Highlighter?activeBg:idleBg;
            textBtn.Background=tool==AnnotTool.Text?activeBg:idleBg;
            redactBtn.Background=tool==AnnotTool.Redact?activeBg:idleBg;
            overlay.Cursor=tool==AnnotTool.Text?Cursors.IBeam:Cursors.Cross;

            PopulateSizeCombo();
            UpdateStatusHint();
        }

        void SelectColor(Color c) {
            activeColor=c;
            foreach(var b in colorButtons) {
                Color bc=(Color)b.Tag;
                b.BorderBrush=bc==c?new SolidColorBrush(Color.FromRgb(56,189,248)):Brushes.Transparent;
            }
        }

        void PopulateSizeCombo() {
            sizeCombo.SelectionChanged-=OnSizeChanged;
            sizeCombo.Items.Clear();
            sizeCombo.IsEnabled=activeTool!=AnnotTool.Redact;
            if(activeTool==AnnotTool.Text) {
                int[] sizes=new[]{12,16,18,24,32};
                int sel=2;
                for(int i=0;i<sizes.Length;i++) {
                    sizeCombo.Items.Add(sizes[i]+" pt");
                    if(Math.Abs(sizes[i]-activeFontSize)<0.5)sel=i;
                }
                sizeCombo.SelectedIndex=sel;
            } else {
                double[] widths=activeTool==AnnotTool.Highlighter?new[]{10.0,16.0,24.0}:new[]{1.5,3.0,6.0};
                string[] labels=new[]{I18n.T("細"),I18n.T("中"),I18n.T("粗")};
                int sel=1;
                for(int i=0;i<widths.Length;i++) {
                    sizeCombo.Items.Add(labels[i]);
                    if(Math.Abs(widths[i]-activePenWidth)<0.5)sel=i;
                }
                sizeCombo.SelectedIndex=sel;
                activePenWidth=widths[sel];
            }
            sizeCombo.SelectionChanged+=OnSizeChanged;
        }

        void OnSizeChanged(object sender,SelectionChangedEventArgs e) {
            int idx=sizeCombo.SelectedIndex;
            if(idx<0)return;
            if(activeTool==AnnotTool.Text) {
                int[] sizes=new[]{12,16,18,24,32};
                if(idx<sizes.Length)activeFontSize=sizes[idx];
            } else {
                double[] widths=activeTool==AnnotTool.Highlighter?new[]{10.0,16.0,24.0}:new[]{1.5,3.0,6.0};
                if(idx<widths.Length)activePenWidth=widths[idx];
            }
        }

        void InsertSignatureImage() {
            CommitInlineText();
            var ofd=new OpenFileDialog {
                Title=I18n.T("選擇簽名或印章圖片"),
                Filter="Images (*.png;*.jpg;*.jpeg;*.bmp;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.webp|All files (*.*)|*.*"
            };
            if(!String.IsNullOrEmpty(lastSignaturePath)) {
                string dir=System.IO.Path.GetDirectoryName(lastSignaturePath);
                if(!String.IsNullOrEmpty(dir)&&Directory.Exists(dir))ofd.InitialDirectory=dir;
            }
            if(ofd.ShowDialog(this)!=true)return;
            PlaceSignatureImageFromFile(ofd.FileName);
        }

        void InsertLastSignatureImage() {
            CommitInlineText();
            if(String.IsNullOrEmpty(lastSignaturePath)||!File.Exists(lastSignaturePath)) {
                lastImgBtn.Visibility=Visibility.Collapsed;
                InsertSignatureImage();
                return;
            }
            PlaceSignatureImageFromFile(lastSignaturePath);
        }

        void PlaceSignatureImageFromFile(string filePath) {
            BitmapSource bmp;
            try {
                using(var fs=File.OpenRead(filePath)) {
                    var dec=BitmapDecoder.Create(fs,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
                    bmp=dec.Frames[0];
                    bmp.Freeze();
                }
            } catch(Exception ex) {
                MessageBox.Show(this,I18n.F("無法讀取圖片：{0}",ex.Message),I18n.T("PDF 標註"),MessageBoxButton.OK,MessageBoxImage.Warning);
                return;
            }
            lastSignaturePath=filePath;
            lastImgBtn.Visibility=Visibility.Visible;
            if(onSignaturePathUsed!=null)onSignaturePathUsed(filePath);
            double targetW=Math.Min(canvasW*0.32,Math.Max(80,bmp.PixelWidth));
            double targetH=targetW*(bmp.PixelHeight/(double)Math.Max(1,bmp.PixelWidth));
            if(targetH>canvasH*0.32) {
                targetH=canvasH*0.32;
                targetW=targetH*(bmp.PixelWidth/(double)Math.Max(1,bmp.PixelHeight));
            }
            var stamp=new PdfImageStamp {
                NormX=0.5-(targetW/canvasW)/2.0,
                NormY=0.5-(targetH/canvasH)/2.0,
                NormW=targetW/canvasW,
                NormH=targetH/canvasH,
                Image=bmp
            };
            var imgVisual=new Image {
                Source=bmp,
                Width=targetW,
                Height=targetH,
                Stretch=Stretch.Fill
            };
            RenderOptions.SetBitmapScalingMode(imgVisual,BitmapScalingMode.HighQuality);
            var border=new Border {
                Child=imgVisual,
                BorderBrush=new SolidColorBrush(Color.FromArgb(140,37,99,235)),
                BorderThickness=new Thickness(1),
                Cursor=Cursors.SizeAll,
                ToolTip=I18n.T("拖曳移動位置、滾輪縮放大小、右鍵刪除")
            };
            Canvas.SetLeft(border,stamp.NormX*canvasW);
            Canvas.SetTop(border,stamp.NormY*canvasH);
            var item=new AnnotItem {ImageStamp=stamp,Visual=border};
            AttachMovableInteraction(item,border,imgVisual);
            overlay.Children.Add(border);
            items.Add(item);
            UpdateActionStates();
        }

        void OnCanvasMouseDown(object sender,MouseButtonEventArgs e) {
            if(draggingItem!=null)return;
            Point pos=e.GetPosition(overlay);
            if(activeTool==AnnotTool.Text) {
                CommitInlineText();
                BeginInlineText(pos);
                e.Handled=true;
                return;
            }
            if(activeTool==AnnotTool.Redact) {
                CommitInlineText();
                redactStartCanvas=pos;
                drawingRedactRect=new Rectangle {
                    Fill=new SolidColorBrush(activeColor),
                    Stroke=new SolidColorBrush(Color.FromArgb(160,56,189,248)),
                    StrokeThickness=1,
                    Width=1,
                    Height=1,
                    IsHitTestVisible=false
                };
                Canvas.SetLeft(drawingRedactRect,pos.X);
                Canvas.SetTop(drawingRedactRect,pos.Y);
                overlay.Children.Add(drawingRedactRect);
                overlay.CaptureMouse();
                e.Handled=true;
                return;
            }
            CommitInlineText();
            double strokeWidthPt=activePenWidth;
            double strokeWidthPx=Math.Max(1.5,strokeWidthPt*(canvasW/pageWidthPt));
            bool hl=activeTool==AnnotTool.Highlighter;
            Color drawColor=hl?Color.FromArgb(96,activeColor.R,activeColor.G,activeColor.B):activeColor;

            drawingStroke=new PdfInkStroke {
                Color=activeColor,
                WidthPt=strokeWidthPt,
                Highlighter=hl
            };
            drawingStroke.Points.Add(new Point(Clamp01(pos.X/canvasW),Clamp01(pos.Y/canvasH)));

            drawingLine=new Polyline {
                Stroke=new SolidColorBrush(drawColor),
                StrokeThickness=strokeWidthPx,
                StrokeStartLineCap=PenLineCap.Round,
                StrokeEndLineCap=PenLineCap.Round,
                StrokeLineJoin=PenLineJoin.Round,
                IsHitTestVisible=false
            };
            drawingLine.Points.Add(pos);
            overlay.Children.Add(drawingLine);
            overlay.CaptureMouse();
            e.Handled=true;
        }

        void OnCanvasMouseMove(object sender,MouseEventArgs e) {
            Point pos=e.GetPosition(overlay);
            if(draggingItem!=null) {
                double dx=(pos.X-dragStartCanvas.X)/canvasW;
                double dy=(pos.Y-dragStartCanvas.Y)/canvasH;
                double nx=Clamp01(dragOrigNormX+dx);
                double ny=Clamp01(dragOrigNormY+dy);
                if(draggingItem.Note!=null) {
                    draggingItem.Note.NormX=nx;draggingItem.Note.NormY=ny;
                } else if(draggingItem.ImageStamp!=null) {
                    draggingItem.ImageStamp.NormX=nx;draggingItem.ImageStamp.NormY=ny;
                }
                Canvas.SetLeft(draggingItem.Visual,nx*canvasW);
                Canvas.SetTop(draggingItem.Visual,ny*canvasH);
                return;
            }
            if(drawingRedactRect!=null) {
                double cx=Math.Max(0,Math.Min(canvasW,pos.X));
                double cy=Math.Max(0,Math.Min(canvasH,pos.Y));
                double rx=Math.Min(redactStartCanvas.X,cx);
                double ry=Math.Min(redactStartCanvas.Y,cy);
                double rw=Math.Abs(cx-redactStartCanvas.X);
                double rh=Math.Abs(cy-redactStartCanvas.Y);
                Canvas.SetLeft(drawingRedactRect,rx);
                Canvas.SetTop(drawingRedactRect,ry);
                drawingRedactRect.Width=Math.Max(1,rw);
                drawingRedactRect.Height=Math.Max(1,rh);
                return;
            }
            if(drawingStroke==null||drawingLine==null)return;
            Point clamped=new Point(Math.Max(0,Math.Min(canvasW,pos.X)),Math.Max(0,Math.Min(canvasH,pos.Y)));
            Point last=drawingLine.Points[drawingLine.Points.Count-1];
            if((clamped-last).Length<1.5)return;
            drawingLine.Points.Add(clamped);
            drawingStroke.Points.Add(new Point(Clamp01(clamped.X/canvasW),Clamp01(clamped.Y/canvasH)));
        }

        void OnCanvasMouseUp(object sender,MouseButtonEventArgs e) {
            if(draggingItem!=null) {
                draggingItem=null;
                overlay.ReleaseMouseCapture();
                return;
            }
            if(drawingRedactRect!=null) {
                overlay.ReleaseMouseCapture();
                double rx=Canvas.GetLeft(drawingRedactRect);
                double ry=Canvas.GetTop(drawingRedactRect);
                double rw=drawingRedactRect.Width;
                double rh=drawingRedactRect.Height;
                if(rw<4||rh<4) {
                    overlay.Children.Remove(drawingRedactRect);
                } else {
                    drawingRedactRect.Stroke=null;
                    var rr=new PdfRedactRect {
                        NormX=Clamp01(rx/canvasW),
                        NormY=Clamp01(ry/canvasH),
                        NormW=Clamp01(rw/canvasW),
                        NormH=Clamp01(rh/canvasH),
                        Color=activeColor
                    };
                    items.Add(new AnnotItem {Redact=rr,Visual=drawingRedactRect});
                }
                drawingRedactRect=null;
                UpdateActionStates();
                return;
            }
            if(drawingStroke==null||drawingLine==null)return;
            overlay.ReleaseMouseCapture();
            items.Add(new AnnotItem {Stroke=drawingStroke,Visual=drawingLine});
            drawingStroke=null;
            drawingLine=null;
            UpdateActionStates();
        }

        void BeginInlineText(Point pos) {
            double fontSizePx=Math.Max(10,activeFontSize*(canvasW/pageWidthPt));
            inlineEditor=new TextBox {
                MinWidth=140,
                MaxWidth=Math.Max(160,canvasW-pos.X-8),
                AcceptsReturn=true,
                TextWrapping=TextWrapping.Wrap,
                FontFamily=new FontFamily("Microsoft JhengHei"),
                FontWeight=FontWeights.Bold,
                FontSize=fontSizePx,
                Foreground=new SolidColorBrush(activeColor),
                Background=new SolidColorBrush(Color.FromArgb(235,255,255,255)),
                BorderBrush=new SolidColorBrush(Color.FromRgb(37,99,235)),
                BorderThickness=new Thickness(1.5),
                Padding=new Thickness(4,2,4,2),
                Tag=pos
            };
            Canvas.SetLeft(inlineEditor,Math.Max(0,Math.Min(canvasW-80,pos.X)));
            Canvas.SetTop(inlineEditor,Math.Max(0,Math.Min(canvasH-30,pos.Y)));
            inlineEditor.PreviewKeyDown+=(s,ke)=>{
                if(ke.Key==Key.Enter&&Keyboard.Modifiers!=ModifierKeys.Shift) {
                    CommitInlineText();
                    ke.Handled=true;
                } else if(ke.Key==Key.Escape) {
                    CancelInlineText();
                    ke.Handled=true;
                }
            };
            inlineEditor.LostFocus+=delegate { CommitInlineText(); };
            overlay.Children.Add(inlineEditor);
            inlineEditor.Focus();
        }

        void CommitInlineText() {
            var tb=inlineEditor;
            if(tb==null)return;
            inlineEditor=null;
            string text=(tb.Text??String.Empty).Trim();
            double left=Canvas.GetLeft(tb);
            double top=Canvas.GetTop(tb);
            overlay.Children.Remove(tb);
            if(String.IsNullOrEmpty(text))return;

            var note=new PdfTextNote {
                NormX=Clamp01(left/canvasW),
                NormY=Clamp01(top/canvasH),
                Text=text,
                FontSizePt=activeFontSize,
                Color=activeColor,
                Bold=true,
                WhiteBackdrop=backdropCheck.IsChecked==true
            };
            var visual=CreateTextVisual(note);
            var item=new AnnotItem {Note=note,Visual=visual};
            AttachMovableInteraction(item,visual,null);
            overlay.Children.Add(visual);
            items.Add(item);
            UpdateActionStates();
        }

        void CancelInlineText() {
            if(inlineEditor==null)return;
            var tb=inlineEditor;
            inlineEditor=null;
            overlay.Children.Remove(tb);
        }

        Border CreateTextVisual(PdfTextNote note) {
            double fontSizePx=Math.Max(10,note.FontSizePt*(canvasW/pageWidthPt));
            var tb=new TextBlock {
                Text=note.Text,
                FontFamily=new FontFamily("Microsoft JhengHei"),
                FontWeight=note.Bold?FontWeights.Bold:FontWeights.Normal,
                FontSize=fontSizePx,
                Foreground=new SolidColorBrush(note.Color)
            };
            var border=new Border {
                Child=tb,
                Background=note.WhiteBackdrop?new SolidColorBrush(Color.FromArgb(230,255,255,255)):Brushes.Transparent,
                BorderBrush=new SolidColorBrush(Color.FromArgb(90,37,99,235)),
                BorderThickness=new Thickness(1),
                Padding=new Thickness(3,1,3,1),
                Cursor=Cursors.SizeAll,
                ToolTip=I18n.T("拖曳移動位置，右鍵刪除此文字")
            };
            Canvas.SetLeft(border,note.NormX*canvasW);
            Canvas.SetTop(border,note.NormY*canvasH);
            return border;
        }

        void AttachMovableInteraction(AnnotItem item,Border visual,Image resizableImage) {
            visual.MouseLeftButtonDown+=(s,e)=>{
                CommitInlineText();
                draggingItem=item;
                dragStartCanvas=e.GetPosition(overlay);
                dragOrigNormX=item.Note!=null?item.Note.NormX:item.ImageStamp.NormX;
                dragOrigNormY=item.Note!=null?item.Note.NormY:item.ImageStamp.NormY;
                overlay.CaptureMouse();
                e.Handled=true;
            };
            visual.MouseRightButtonUp+=(s,e)=>{
                overlay.Children.Remove(visual);
                items.Remove(item);
                UpdateActionStates();
                e.Handled=true;
            };
            if(resizableImage!=null&&item.ImageStamp!=null) {
                visual.MouseWheel+=(s,e)=>{
                    double factor=e.Delta>0?1.1:(1.0/1.1);
                    double nw=Math.Max(0.03,Math.Min(0.95,item.ImageStamp.NormW*factor));
                    double nh=Math.Max(0.03,Math.Min(0.95,item.ImageStamp.NormH*factor));
                    item.ImageStamp.NormW=nw;
                    item.ImageStamp.NormH=nh;
                    resizableImage.Width=nw*canvasW;
                    resizableImage.Height=nh*canvasH;
                    e.Handled=true;
                };
            }
        }

        void UndoLast() {
            CommitInlineText();
            if(items.Count==0)return;
            var last=items[items.Count-1];
            items.RemoveAt(items.Count-1);
            overlay.Children.Remove(last.Visual);
            UpdateActionStates();
        }

        void ClearAll() {
            CancelInlineText();
            if(items.Count==0)return;
            foreach(var item in items)overlay.Children.Remove(item.Visual);
            items.Clear();
            UpdateActionStates();
        }

        Dictionary<int,PdfPageAnnotations> CollectAllPages() {
            var map=new Dictionary<int,PdfPageAnnotations>();
            foreach(var kv in pageItems) {
                if(kv.Value==null||kv.Value.Count==0)continue;
                var pa=new PdfPageAnnotations();
                foreach(var item in kv.Value) {
                    if(item.Stroke!=null)pa.Strokes.Add(item.Stroke);
                    if(item.Note!=null)pa.Notes.Add(item.Note);
                    if(item.Redact!=null)pa.Redacts.Add(item.Redact);
                    if(item.ImageStamp!=null)pa.Images.Add(item.ImageStamp);
                }
                if(!pa.IsEmpty)map[kv.Key]=pa;
            }
            return map;
        }

        void SaveToNewFile() {
            CommitInlineText();
            int pc;
            if(TotalAnnotationCount(out pc)==0)return;
            string dir=System.IO.Path.GetDirectoryName(sourcePdfPath);
            string baseName=System.IO.Path.GetFileNameWithoutExtension(sourcePdfPath);
            var sfd=new SaveFileDialog {
                Title=I18n.T("另存標註後的 PDF"),
                InitialDirectory=dir,
                FileName=baseName+"_annotated.pdf",
                Filter="PDF (*.pdf)|*.pdf",
                DefaultExt=".pdf",
                OverwritePrompt=true
            };
            FileStamp chosen=null;
            sfd.FileOk+=delegate {chosen=FileStamp.ReadPhysical(sfd.FileName);};
            if(sfd.ShowDialog(this)!=true)return;
            bool sameFile=String.Equals(System.IO.Path.GetFullPath(sfd.FileName),System.IO.Path.GetFullPath(sourcePdfPath),StringComparison.OrdinalIgnoreCase);
            if(sameFile&&(isEncrypted||isReadOnly)) {
                MessageBox.Show(this,I18n.T("加密或唯讀 PDF 無法覆寫原檔，請另存為不同檔名。"),I18n.T("PDF 標註"),MessageBoxButton.OK,MessageBoxImage.Warning);
                return;
            }
            ExecuteSave(sfd.FileName,sameFile,sameFile?openedSource:chosen);
        }

        void OverwriteOriginalFile() {
            CommitInlineText();
            int pc;
            if(TotalAnnotationCount(out pc)==0||isEncrypted||isReadOnly)return;
            ExecuteSave(sourcePdfPath,true,openedSource);
        }

        void ExecuteSave(string targetPath,bool overwriteOriginal,FileStamp chosenTarget) {
            var allPages=CollectAllPages();
            bool hasRectangles=false;
            foreach(var page in allPages.Values) {
                if(page.Redacts.Count>0) { hasRectangles=true; break; }
            }
            if(hasRectangles||overwriteOriginal) {
                string prompt=overwriteOriginal
                    ?I18n.T("確定要直接覆寫原始 PDF 檔案嗎？\n（若原檔含數位簽章，覆寫會使簽章失效；建議優先使用「另存新檔」。）")
                    :I18n.T("仍要儲存這份 PDF 嗎？");
                if(hasRectangles)
                    prompt=I18n.T("實心矩形只會蓋住畫面，底下的文字和圖片仍留在 PDF 中。其他人可能讀取或複製這些內容。請勿用來隱藏敏感資料。")+"\n\n"+prompt;
                var confirm=MessageBox.Show(this,prompt,overwriteOriginal?I18n.T("覆寫原檔"):I18n.T("另存標註後的 PDF"),
                    MessageBoxButton.OKCancel,MessageBoxImage.Warning,MessageBoxResult.Cancel);
                if(confirm!=MessageBoxResult.OK)return;
            }
            try {
                Mouse.OverrideCursor=Cursors.Wait;
                PdfAnnotator.SaveAnnotatedPagesChecked(sourcePdfPath,allPages,targetPath,overwriteOriginal,openedSource,chosenTarget,null);
                pageItems.Clear();
                items=GetOrCreatePageItems(pageIndex);
                if(overwriteOriginal)OverwroteOriginal=true;
                else SavedNewPath=targetPath;
                Close();
            } catch(Exception ex) {
                AppLog.Write("PDF annotate","Save failed",ex);
                MessageBox.Show(this,I18n.F("儲存標註失敗：{0}",ex.Message),I18n.T("PDF 標註"),MessageBoxButton.OK,MessageBoxImage.Error);
            } finally {
                Mouse.OverrideCursor=null;
            }
        }

        void OnDialogKeyDown(object sender,KeyEventArgs e) {
            if(inlineEditor!=null)return;
            if(e.Key==Key.Z&&Keyboard.Modifiers==ModifierKeys.Control) {
                UndoLast();
                e.Handled=true;
            } else if(e.Key==Key.PageUp&&totalPages>1) {
                SwitchPage(pageIndex-1);
                e.Handled=true;
            } else if(e.Key==Key.PageDown&&totalPages>1) {
                SwitchPage(pageIndex+1);
                e.Handled=true;
            } else if(e.Key==Key.Escape) {
                Close();
                e.Handled=true;
            }
        }

        void OnDialogClosing(object sender,System.ComponentModel.CancelEventArgs e) {
            CommitInlineText();
            int pc;
            if(TotalAnnotationCount(out pc)==0)return;
            var ans=MessageBox.Show(this,I18n.T("尚有未儲存的標註，確定要放棄並關閉嗎？"),
                I18n.T("PDF 標註"),MessageBoxButton.YesNo,MessageBoxImage.Question);
            if(ans!=MessageBoxResult.Yes)e.Cancel=true;
        }

        void UpdateActionStates() {
            int pc;
            int totalCount=TotalAnnotationCount(out pc);
            bool hasPageItems=items.Count>0;
            bool hasAnyItems=totalCount>0;
            undoBtn.IsEnabled=hasPageItems;
            clearBtn.IsEnabled=hasPageItems;
            saveAsBtn.IsEnabled=hasAnyItems;
            if(!isEncrypted&&!isReadOnly)overwriteBtn.IsEnabled=hasAnyItems;
            UpdateStatusHint();
        }

        void UpdateStatusHint() {
            string modeHint;
            if(activeTool==AnnotTool.Text)
                modeHint=I18n.T("點擊頁面新增文字（Enter 確認、Shift+Enter 換行；可拖曳移動、右鍵刪除）");
            else if(activeTool==AnnotTool.Redact)
                modeHint=I18n.T("拖曳繪製實心矩形。底下的內容不會被刪除（Ctrl+Z 復原）。");
            else
                modeHint=I18n.T("在頁面上按住左鍵拖曳即可塗鴉（Ctrl+Z 復原）");
            int pc;
            int totalCount=TotalAnnotationCount(out pc);
            statusText.Text=pc>1
                ?I18n.F("{0}  ｜  本頁 {1} 筆（共 {2} 頁 {3} 筆）",modeHint,items.Count,pc,totalCount)
                :I18n.F("{0}  ｜  目前標註數：{1}",modeHint,totalCount);
            if(items.Exists(item=>item.ImageStamp!=null))
                statusText.Text+="\n"+I18n.T("貼上簽名圖只會加入圖片，不會建立數位簽章。");
        }

        static double Clamp01(double v) { return v<0?0:(v>1?1:v); }
    }
}
