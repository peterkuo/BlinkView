using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace BlinkView {
    sealed partial class Viewer {
        readonly Dictionary<string,Rect> stripTextPages=new Dictionary<string,Rect>(StringComparer.OrdinalIgnoreCase);
        string layoutPath,selectionPath;
        PdfTraditional.PagePlan layoutPlan,selectionPlan;
        Task<PdfSelectionLayout> layoutRequest;
        CancellationTokenSource layoutCancel;
        PdfSelectionLayout selectionLayout;
        FrameworkElement selectionCapture;
        int selectionAnchor,selectionEnd;
        bool selectionMoved;
        Point selectionStart;
        Geometry selectionShape;
        static readonly Brush selectionBrush=CreateSelectionBrush();
        static readonly Lazy<Cursor> pdfGrabCursor=new Lazy<Cursor>(delegate {
            using(var stream=typeof(Viewer).Assembly.GetManifestResourceStream("BlinkView.Grab.cur"))
                return new Cursor(stream,true);
        });
        FrameworkElement grabCapture,textCursorHost;
        Point grabLast;
        bool grabMoved;

        static Brush CreateSelectionBrush() {
            var brush=new SolidColorBrush(Color.FromArgb(96,50,145,255));
            brush.Freeze();return brush;
        }

        bool SelectionPlacement(FrameworkElement host,Point p,string fixedPath,out string path,out Picture picture,out Matrix placement) {
            path=null;picture=null;placement=Matrix.Identity;
            if(gridSide!=1||cropActive||fileBusy||restoringWork||singleLoupeActive||leftLoupeActive)return false;
            if(stripMode&&host==stripSurface) {
                Rect rect=Rect.Empty;
                if(fixedPath!=null) {
                    if(!stripTextPages.TryGetValue(fixedPath,out rect))return false;
                    path=fixedPath;
                } else foreach(var item in stripTextPages) {
                    if(item.Value.Contains(p)) {path=item.Key;rect=item.Value;break;}
                }
                if(path==null)return false;
                picture=loader.GetBestCached(path);
                var transform=StripTransform(path,rect);
                if((ViewTurns(path)&1)!=0)rect=new Rect(rect.X+(rect.Width-rect.Height)/2,rect.Y+(rect.Height-rect.Width)/2,rect.Height,rect.Width);
                placement=new Matrix(rect.Width,0,0,rect.Height,rect.Left,rect.Top);
                placement.Append(transform);
            } else if(!stripMode&&host==surface&&surface.AcceptInput&&surface.DrawnPicture==surface.Picture&&
                current==presentedPath&&(fixedPath==null||fixedPath==presentedPath)) {
                picture=surface.Picture;path=presentedPath;placement=surface.SelectionToView;
            }
            return picture!=null&&picture.PdfHasVisibleText&&path!=null&&placement.HasInverse;
        }

        static Point PdfPoint(Matrix placement,Point p) {placement.Invert();return placement.Transform(p);}

        void ClearPdfSelection() {
            var capture=selectionCapture;selectionCapture=null;
            if(capture!=null&&capture.IsMouseCaptured)capture.ReleaseMouseCapture();
            bool redraw=selectionShape!=null;
            selectionShape=null;selectionLayout=null;selectionPath=null;selectionPlan=null;selectionMoved=false;
            if(redraw)InvalidatePdfSearchBoxes();
        }

        void ResetPdfSelection() {
            ClearPdfSelection();
            EndPdfGrab();
            textCursorHost=null;
            if(layoutCancel!=null) {layoutCancel.Cancel();layoutCancel.Dispose();layoutCancel=null;}
            layoutRequest=null;layoutPath=null;layoutPlan=null;
        }

        Task<PdfSelectionLayout> RequestSelectionLayout(string path,PdfTraditional.PagePlan plan) {
            if(layoutRequest!=null&&layoutPath==path&&layoutPlan==plan)return layoutRequest;
            if(layoutCancel!=null){layoutCancel.Cancel();layoutCancel.Dispose();}
            layoutCancel=new CancellationTokenSource();
            var token=layoutCancel.Token;
            layoutPath=path;layoutPlan=plan;
            layoutRequest=Task.Run(()=>{
                try {return PdfTraditional.ReadSelectionLayout(path,plan,token);}
                catch(OperationCanceledException){return null;}
                catch(Exception ex){AppLog.Write("PDF selection","Could not read selectable text",ex);return null;}
            });
            RefreshSelectionCursor(layoutRequest);
            return layoutRequest;
        }

        async void RefreshSelectionCursor(Task<PdfSelectionLayout> request) {
            await request;
            if(layoutRequest==request&&IsLoaded)Mouse.UpdateCursor();
        }

        void HookPdfSelection(FrameworkElement host) {
            host.PreviewMouseDown+=(s,e)=>{
                if(e.ChangedButton!=MouseButton.Left)return;
                ClearPdfSelection();
                if(e.ClickCount!=1||Keyboard.Modifiers!=ModifierKeys.None||!PdfPointerActive(host))return;
                var p=e.GetPosition(host);
                e.Handled=BeginPdfPointer(host,p);
            };
            host.PreviewMouseMove+=(s,e)=>{
                var p=e.GetPosition(host);
                if(selectionCapture==host) {
                    if(e.LeftButton==MouseButtonState.Pressed)ExtendPdfSelection(host,p);
                    else EndPdfSelection();
                    e.Handled=true;return;
                }
                if(grabCapture==host) {
                    if(e.LeftButton==MouseButtonState.Pressed)MovePdfGrab(host,p);
                    else EndPdfGrab();
                    e.Handled=true;
                }
            };
            host.AddHandler(Mouse.QueryCursorEvent,new QueryCursorEventHandler((s,e)=>{
                if(grabCapture!=host&&selectionCapture!=host&&
                    (Keyboard.Modifiers!=ModifierKeys.None||Mouse.LeftButton!=MouseButtonState.Released||
                    Mouse.MiddleButton!=MouseButtonState.Released||!PdfPointerActive(host)))return;
                e.Cursor=PdfPointerCursor(host,Mouse.GetPosition(host));
                e.Handled=true;
            }),true);
            host.PreviewMouseUp+=(s,e)=>{
                if(e.ChangedButton==MouseButton.Left&&selectionCapture==host) {
                    ExtendPdfSelection(host,e.GetPosition(host));EndPdfSelection();e.Handled=true;
                } else if(e.ChangedButton==MouseButton.Left&&grabCapture==host) {
                    bool click=!grabMoved;
                    EndPdfGrab();e.Handled=true;
                    if(click&&host==stripSurface)OnStripClick(e.GetPosition(host));
                }
            };
            host.LostMouseCapture+=(s,e)=>{
                if(selectionCapture==host)EndPdfSelection();
                if(grabCapture==host)EndPdfGrab();
            };
            host.MouseLeave+=(s,e)=>{if(textCursorHost==host)textCursorHost=null;};
            Deactivated+=(s,e)=>{if(grabCapture==host)EndPdfGrab();if(selectionCapture==host)EndPdfSelection();};
        }

        static readonly Rect UnitPage=new Rect(0,0,1,1);

        Cursor PdfPointerCursor(FrameworkElement host,Point p) {
            if(grabCapture==host)return pdfGrabCursor.Value;
            if(selectionCapture==host)return Cursors.IBeam;
            string path;PdfTraditional.PagePlan plan;PdfSelectionLayout layout;
            bool text=PdfTextAt(host,p,out path,out plan,out layout)>=0;
            textCursorHost=text?host:null;
            return text?Cursors.IBeam:Cursors.Arrow;
        }

        bool BeginPdfPointer(FrameworkElement host,Point p) {
            if(textCursorHost==host&&BeginPdfSelection(host,p))return true;
            return BeginPdfGrab(host,p);
        }

        bool PdfPointerActive(FrameworkElement host) {
            return gridSide==1&&!cropActive&&!fileBusy&&!benchmarking&&!restoringWork&&!singleLoupeActive&&!leftLoupeActive&&
                (stripMode?host==stripSurface:host==surface&&surface.AcceptInput&&HasPresentedView)&&HorizontalDocument()!=null;
        }

        int PdfTextAt(FrameworkElement host,Point p,out string path,out PdfTraditional.PagePlan plan,out PdfSelectionLayout layout) {
            Picture pic;Matrix m;plan=null;layout=null;
            if(!SelectionPlacement(host,p,null,out path,out pic,out m))return -1;
            var point=PdfPoint(m,p);
            if(!UnitPage.Contains(point))return -1;
            plan=pic.PdfReadingPlan;
            var request=RequestSelectionLayout(path,plan);
            if(request.Status==TaskStatus.RanToCompletion)layout=request.Result;
            return layout==null?-1:layout.Hit(point,false,1,1);
        }

        bool BeginPdfGrab(FrameworkElement host,Point p) {
            host.Focus();
            if(!host.CaptureMouse())return false;
            CancelLeftHoldPending();StopSlideshow();
            if(stripMode)StopStripAnimation();
            grabLast=p;grabMoved=false;grabCapture=host;Mouse.UpdateCursor();
            return true;
        }

        void MovePdfGrab(FrameworkElement host,Point p) {
            Vector delta=p-grabLast;
            if(!grabMoved&&Math.Abs(delta.X)<SystemParameters.MinimumHorizontalDragDistance&&
                Math.Abs(delta.Y)<SystemParameters.MinimumVerticalDragDistance)return;
            grabMoved=true;grabLast=p;
            if(host==stripSurface)OnStripDragDelta(delta.X,delta.Y);
            else if(surface.CanPan()) {
                surface.FitMode=false;surface.Pan+=delta;surface.Refresh(true);
                if(surface.ViewAdjusted!=null)surface.ViewAdjusted();
            }
        }

        void EndPdfGrab() {
            var host=grabCapture;
            if(host==null)return;
            grabCapture=null;
            if(host.IsMouseCaptured)host.ReleaseMouseCapture();
            Mouse.UpdateCursor();
        }

        bool BeginPdfSelection(FrameworkElement host,Point p) {
            string path;PdfTraditional.PagePlan plan;PdfSelectionLayout layout;
            int at=PdfTextAt(host,p,out path,out plan,out layout);
            if(at<0)return false;
            host.Focus();
            if(!host.CaptureMouse())return false;
            StopSlideshow();CancelLeftHoldPending();
            if(stripMode)StopStripAnimation();
            selectionCapture=host;selectionPath=path;selectionPlan=plan;
            selectionLayout=layout;selectionAnchor=selectionEnd=at;selectionStart=p;
            Mouse.UpdateCursor();
            return true;
        }

        void ExtendPdfSelection(FrameworkElement host,Point p) {
            if(selectionLayout==null||selectionCapture!=host)return;
            if(!selectionMoved&&Math.Abs(p.X-selectionStart.X)<SystemParameters.MinimumHorizontalDragDistance&&
                Math.Abs(p.Y-selectionStart.Y)<SystemParameters.MinimumVerticalDragDistance)return;
            string path;Picture pic;Matrix m;
            if(!SelectionPlacement(host,p,selectionPath,out path,out pic,out m)||pic.PdfReadingPlan!=selectionPlan) {
                ClearPdfSelection();return;
            }
            int at=selectionLayout.Hit(PdfPoint(m,p),true,m.Transform(new Vector(1,0)).Length,m.Transform(new Vector(0,1)).Length);
            if(at<0||(selectionMoved&&at==selectionEnd))return;
            selectionMoved=true;selectionEnd=at;
            var shape=new StreamGeometry {FillRule=FillRule.Nonzero};
            using(var ctx=shape.Open()) {
                foreach(var r in selectionLayout.HighlightLines(selectionAnchor,at)) {
                    ctx.BeginFigure(r.TopLeft,true,true);ctx.LineTo(r.TopRight,true,false);
                    ctx.LineTo(r.BottomRight,true,false);ctx.LineTo(r.BottomLeft,true,false);
                }
            }
            shape.Freeze();selectionShape=shape;InvalidatePdfSearchBoxes();
        }

        void EndPdfSelection() {
            var capture=selectionCapture;selectionCapture=null;
            if(capture!=null&&capture.IsMouseCaptured)capture.ReleaseMouseCapture();
            if(!selectionMoved)ClearPdfSelection();
            Mouse.UpdateCursor();
        }

        bool HasPdfSelection() {
            if(selectionShape==null||gridSide!=1)return false;
            Picture pic=stripMode&&stripTextPages.ContainsKey(selectionPath)?loader.GetBestCached(selectionPath):
                !stripMode&&presentedPath==selectionPath&&current==presentedPath?surface.Picture:null;
            return pic!=null&&pic.PdfHasVisibleText&&pic.PdfReadingPlan==selectionPlan;
        }

        void DrawPdfSelection(DrawingContext dc,Rect page,string path,Picture pic) {
            if(selectionShape==null||path!=selectionPath||pic.PdfReadingPlan!=selectionPlan)return;
            dc.PushTransform(new MatrixTransform(page.Width,0,0,page.Height,page.X,page.Y));
            dc.DrawGeometry(selectionBrush,null,selectionShape);dc.Pop();
        }

        async Task<bool> CopyPageSelectionText(string text) {
            CancelClipboardImage();
            int ticket=++inspectorCopyVersion;
            var owner=new WindowInteropHelper(this).Handle;
            var write=CheckedTextWriter(owner,text,writeClipboardText,ClipboardPictureData.Sequence(),ClipboardPictureData.Sequence);
            var error=await WriteInspectorClipboardAsync(write,()=>IsLoaded&&ticket==inspectorCopyVersion);
            if(!IsLoaded||ticket!=inspectorCopyVersion||error is OperationCanceledException)return false;
            if(error!=null)Notice(I18n.T("複製失敗：")+error.Message);
            return error==null;
        }
        async void CopyPdfSelection() {
            if(HasPdfSelection()&&await CopyPageSelectionText(selectionLayout.Selected(selectionAnchor,selectionEnd)))Notice(I18n.T("已複製"));
        }

        bool TryOpenPdfSelectionMenu(FrameworkElement host,Point p) {
            if(!HasPdfSelection())return false;
            string path;Picture pic;Matrix m;
            if(!SelectionPlacement(host,p,null,out path,out pic,out m)||path!=selectionPath||
                !selectionShape.FillContains(PdfPoint(m,p),0.00001,ToleranceType.Absolute))return false;
            var menu=new ContextMenu {FlowDirection=UiFlowDirection,PlacementTarget=host,Placement=PlacementMode.MousePoint};
            menu.Items.Add(Command("複製選取文字",CopyPdfSelection,"Ctrl+C"));
            if(GoogleTranslationPlugin.Available) {
                var targets=TranslationTargets();
                if(targets.Length>0) {
                    string selected=selectionLayout.Selected(selectionAnchor,selectionEnd);
                    foreach(string target in targets) {
                        menu.Items.Add(Command(I18n.F("翻譯成{0}",TargetName(target)),()=>TranslatePdfSelection(target,selected)));
                    }
                }
            }
            foreach(var entry in PluginCatalog.Extra("selection")) {
                var build=entry.Bind<Func<string,string,string>>("BuildWebUrl");
                if(build==null)continue;
                foreach(string target in ParseTargets(ProviderTargets(entry))) {
                    string selected=selectionLayout.Selected(selectionAnchor,selectionEnd);
                    menu.Items.Add(Command(entry.Title+" · "+TargetName(target),()=>OpenSelectionLink(build,target,selected,entry.Package.id)));
                }
            }
            ContextMenu=menu;
            menu.Closed+=delegate {if(ReferenceEquals(ContextMenu,menu))ContextMenu=null;};
            menu.IsOpen=true;return true;
        }

        Action<string> openTranslationPage=url=>Process.Start(new ProcessStartInfo(url){UseShellExecute=true});

        BrowserTransfer WebTransfer() {
            return new BrowserTransfer {
                Confirm=message=>MessageBox.Show(this,message,"BlinkView",MessageBoxButton.OKCancel,
                    MessageBoxImage.Warning,MessageBoxResult.Cancel)==MessageBoxResult.OK,
                Open=openTranslationPage
            };
        }
        void TranslatePdfSelection(string target,string text){OpenSelectionLink(GoogleTranslationPlugin.WebUrl,target,text,null);}
        async void OpenSelectionLink(Func<string,string,string> build,string target,string text,string provider) {
            try {
                await WebTransfer().OpenSelection(build,target,text,provider,CopyPageSelectionText,Notice);
            } catch(Exception ex){AppLog.Write("PDF translation","Could not launch browser",ex);Notice(ex.Message);}
        }
    }

    sealed class BrowserTransfer {
        internal Func<string,bool> Confirm;
        internal Action<string> Open;

        internal void OpenMap(string coord) {
            if(PackagePaths.IsPackaged&&!Confirm(I18n.T("要透過瀏覽器把這張照片的 GPS 座標傳給 Google Maps，查看拍攝地點嗎？網址可能留在瀏覽紀錄中。")))return;
            Open("https://www.google.com/maps/search/?api=1&query="+coord.Replace(" ",""));
        }

        internal async Task OpenSelection(Func<string,string,string> build,string target,string text,string provider,
            Func<string,Task<bool>> copy,Action<string> notice) {
            bool packaged=PackagePaths.IsPackaged,google=provider==null;
            // An extra provider receives the selection before its destination is known.
            if(packaged&&!google&&!Confirm(I18n.F("允許外掛 {0} 取得 PDF 選取文字與目標語言以建立網址嗎？外掛可能將資料傳到網路。",provider)))return;
            string url=text.Length<=5000?build(target,text):null;
            bool longText=url==null||url.Length>8000;
            if(longText) {
                if(!packaged&&!await copy(text))return;
                url=build(target,null);
            }
            Uri address;
            bool valid=Uri.TryCreate(url,UriKind.Absolute,out address)&&(address.Scheme=="https"||address.Scheme=="http");
            if(packaged) {
                if(!valid)return;
                if(google&&(address.Scheme!="https"||address.IdnHost!="translate.google.com"||!address.IsDefaultPort||address.UserInfo.Length!=0))return;
                string recipient=google?"Google Translate":address.Scheme+"://"+address.IdnHost+(address.IsDefaultPort?"":":"+address.Port);
                string message=longText
                    ?I18n.F("選文過長。要複製到剪貼簿並用瀏覽器開啟 {0} 嗎？網址可包含目標語言，請自行貼上選文。",recipient)
                    :google?I18n.F("要透過瀏覽器將 PDF 選取文字和目標語言傳給 {0} 進行翻譯嗎？網址可能留在瀏覽紀錄中。",recipient)
                    :I18n.F("要透過瀏覽器將 PDF 選取文字與目標語言傳給 {0}，使用外掛指定的網頁服務嗎？網址可能留在瀏覽紀錄中。",recipient);
                if(!Confirm(message))return;
                if(longText&&!await copy(text))return;
            }
            if(longText)notice(google?I18n.T("選取文字較長，已複製。請貼到 Google 翻譯網頁。"):I18n.T("已複製"));
            if(valid)Open(url);
        }
    }
}
