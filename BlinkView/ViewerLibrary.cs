using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
namespace BlinkView {
    sealed partial class Viewer {
        string[] catalogFiles=new string[0];
        string listSource;
        CatalogOptions catalogOptions=new CatalogOptions();
        CancellationTokenSource viewCancellation;
        int viewRevision,unknownDates;
        BrowsePoint emptyFilterView;bool oldFilterResults;
        bool CanChooseRawPairMode {
            get {
                if(stripMode||viewingMarks||inSubset||IsSample||mangaSpread&&gridSide==GridModes.PairSide||catalogFiles.Length==0)return false;
                string target=current??catalogFiles[0];
                return !ArchiveSource.IsEntry(target)&&!PdfSource.IsEntry(target);
            }
        }
        async void SetRawPairMode(RawPairMode mode) {
            if(!CanChangeFilter()||!CanChooseRawPairMode||mode==catalogOptions.Pairing)return;
            var options=CopyOptions(catalogOptions);
            options.Pairing=mode;
            await ApplyCatalog(current,preserve:mode!=RawPairMode.Separate,candidate:options);
        }
        // A keyboard focus frame may be on a different cell than the loader's
        // primary picture. Follow that cell, including on the return from Z.
        string PairTarget(string fallback) {
            int slot=TargetGridSlot();
            return slot<0?fallback:files[PageIndex(slot)];
        }
        void MapPairFocus(RawPairView view,string selected) {
            if(focusPath!=null)focusPath=selected;
            if(returnGridSide<=1)return;
            returnGridFirst=view.ForDisplay(returnGridFirst);
            returnGridSelected=view.ForDisplay(returnGridSelected);
            returnGridFocus=view.ForDisplay(returnGridFocus);
            returnGridBases=null;
        }
        async Task<bool> ApplyCatalog(string preferred,bool defer=false,bool preserve=false,CatalogOptions candidate=null,string[] newSource=null,CancellationToken callerToken=default(CancellationToken),string[] appendTail=null,bool fileOperation=false,Action<string> reportError=null,bool releaseRotationHold=false,string firstDrawPath=null,bool openFolderStrip=false,FolderChangeBatch watchedChanges=null) {
            bool finishingFolderScan=scanCancellation!=null && callerToken==scanCancellation.Token;
            bool manualRefresh=refreshOrder!=null;string[] prior=refreshOrder??files;string priorSelected=refreshOrder!=null?refreshSelected:preferred;refreshOrder=null;refreshSelected=null;
            arranging=true;arrangeDone=0;arrangeTotal=(appendTail??newSource??catalogFiles).Length;if(activeScan==null)scanClock.Restart();
            if(viewCancellation!=null){viewCancellation.Cancel();viewCancellation.Dispose();}viewCancellation=CancellationTokenSource.CreateLinkedTokenSource(callerToken);var token=viewCancellation.Token;
            int revision=++viewRevision;var snapshot=catalogFiles;var options=CopyOptions(candidate??catalogOptions);string startingCurrent=current;
            bool pairing=options.Pairing!=RawPairMode.Separate;
            bool trackPairs=pairing||catalogOptions.Pairing!=RawPairMode.Separate;
            // A tail can complete a pair or make an existing pair ambiguous.
            var input=pairing?newSource??snapshot:appendTail??newSource??snapshot;
            StopSequentialHold();StopRandomHold();StopSlideshow();seekTimer.Stop();PumpScan();int missing=0;
            try {
                var view=await Task.Run(()=>PhotoCatalog.ArrangeView(input,options,path=>{var d=PhotoDates.Read(path);if(!d.HasValue)missing++;return d;},token,(done,total)=>{arrangeDone=done;arrangeTotal=total;}));
                string[] arranged=view.Files;
                if(firstDrawPath!=null && !token.IsCancellationRequested && WaitingForFolderPicture(firstDrawPath))
                    await WaitForFolderPicture(firstDrawPath,token);
                if(token.IsCancellationRequested||revision!=viewRevision||!IsLoaded)return false;
                if(snapshot!=catalogFiles||fileBusy&&!fileOperation){(reportError??Notice)(I18n.T("來源或檔案作業已變更，未套用篩選。請重試。"));return false;}
                if(current!=startingCurrent)priorSelected=current;
                if(candidate!=null||newSource!=null){prior=files;priorSelected=current;}
                var saved=current==null?ClonePoint(emptyFilterView):CaptureBrowse();if(awaitingPicture&&saved!=null){saved.Fit=true;saved.Fill=false;saved.Rotation=0;}
                string first=files.Length>0?files[PageStart]:null;bool selection=gridSelectionVisible;
                string remembered=HiddenTargetOnPage(hiddenGridTarget);
                if(watchedChanges!=null)remembered=watchedChanges.Renamed(remembered);
                if(trackPairs)remembered=view.ForDisplay(remembered);
                if(trackPairs) {
                    priorSelected=PairTarget(priorSelected??(saved==null?null:saved.Path));
                    if(watchedChanges!=null)priorSelected=watchedChanges.Renamed(priorSelected);
                    priorSelected=view.ForDisplay(priorSelected);
                    first=view.ForDisplay(first);
                }
                if(pairing&&(appendTail!=null||preserve)) {
                    arranged=view.PreserveOrder(appendTail==null?prior:prior.Concat(appendTail));
                } else if(appendTail!=null) {
                    var matching=new System.Collections.Generic.HashSet<string>(arranged,PicturePath.Comparer);
                    arranged=prior.Concat(appendTail.Where(matching.Contains)).ToArray();
                }
                if(candidate==null&&!releaseRotationHold&&rotationFilterHold.Count>0) {
                    if(appendTail==null) {
                        var stillMatches=new System.Collections.Generic.HashSet<string>(arranged,PicturePath.Comparer);
                        rotationFilterHold.ExceptWith(stillMatches);
                    }
                    arranged=RotationFilter.Retain(prior,arranged,newSource??snapshot,rotationFilterHold);
                }
                if(preserve&&!pairing)arranged=RenamePolicy.Preserve(prior,arranged,arranged);
                preferred=RenamePolicy.NextSurvivor(prior,priorSelected??(saved==null?null:saved.Path),arranged);
                if(defer&&files.Length>0&&current!=null&&!manualRefresh){deferredFiles=arranged;return true;}
                var stripAnchor=CaptureStripReadingPosition();
                if(stripAnchor!=null&&watchedChanges!=null)stripAnchor.Page=watchedChanges.Renamed(stripAnchor.Page);
                StopSequentialHold();presentation.Reset();playbackPageVersion++;StopRandomHold();randomSamples.Reset();lastRenderedBrowse=null;recordedRandomVersion=-1;
                bool wasSample=IsSample;deferredFiles=null;pageTrail.Clear();files=arranged;
                if(newSource!=null){catalogFiles=newSource;oldFilterResults=false;}
                if(candidate!=null){catalogOptions=options;holdRenamedOrder=false;}
                if(candidate!=null||releaseRotationHold)rotationFilterHold.Clear();
                unknownDates=options.Sort==PhotoSort.DateAscending||options.Sort==PhotoSort.DateDescending?missing+(appendTail==null||pairing?0:unknownDates):0;
                samplePage=SamplePages.Surviving(samplePage,files);
                if(IsSample&&!samplePage.Contains(preferred,PicturePath.Comparer))preferred=samplePage[0];
                if(trackPairs)MapPairFocus(view,preferred);
                index=Array.FindIndex(files,p=>PicturePath.Comparer.Equals(p,preferred));if(index<0&&files.Length>0)index=0;
                int anchor=Array.FindIndex(files,p=>PicturePath.Comparer.Equals(p,first));
                gridStart=IsSample?PageIndex(0):anchor>=0&&index>=anchor&&index<anchor+GridModes.Cells(gridSide)?anchor:Math.Max(0,index);gridSelectionVisible=selection;gridSelectionPage=PageStart;
                if(files.Length==0){emptyFilterView=saved;loader.Cancel();version=-1;EmptyWork();}
                else if(openFolderStrip) {
                    if(pendingResume!=null&&pendingResume.Page!=files[index])pendingResume=null;
                    if(gridSide!=1)SetGridSide(1);
                    StartStrip(true);
                } else if(stripMode) {
                    RestoreStripCatalog(index,stripAnchor);
                } else {
                    if(current==files[index]){
                        PrepareGridSelection();
                        if(finishingFolderScan && gridSide==1 && !stripMode) {
                            bool drawing=awaitingPicture || surface.Picture!=surface.DrawnPicture;
                            int next=index+(direction>=0?1:-1);
                            if(next>=0 && next<files.Length && !randomPriority && !slidePlaying)
                                loader.OfferNext(version,current,files[next],CurrentPhotoFit(),index,drawing && settings.AheadLimit>0);
                            if(drawing)pendingScanNeighbors=version;
                            else SupplementScanNeighbors();
                        } else Request(detailPath==current);
                        UpdateStatus();
                    }else Navigate();
                    if(saved!=null&&PicturePath.Comparer.Equals(saved.Path,current)){pendingView=saved;if(!awaitingPicture)RestorePendingView();}emptyFilterView=null;
                }
                arranging=false;
                hiddenGridTarget=HiddenTargetOnPage(remembered);
                if(candidate!=null){Notice(FilterSummary()+(wasSample&&!IsSample&&files.Length>0?" · "+I18n.T("抽樣頁已無符合圖片，回到連續瀏覽。"):""));RememberFilter(options);}
                return true;
            }catch(OperationCanceledException){return false;}catch(Exception ex){
                if(revision==viewRevision) {
                    string error=ex.GetBaseException().Message;
                    if(reportError!=null)reportError(error);
                    else Notice(I18n.T("清單未更新，保留原條件與結果。")+" "+error);
                }
                return false;
            }
            finally{if(revision==viewRevision){arranging=false;PumpScan();UpdateStatus();}}
        }
        void BufferOptions() { Preferences(3); }
        static long? ParseSize(string text,int unit) {
            if(String.IsNullOrWhiteSpace(text)) return null;decimal n;
            if(!Decimal.TryParse(text,out n) || n<0) throw new ArgumentException(I18n.T("大小請輸入非負數，或留空。"));
            decimal bytes=n*(unit==0?1024m:unit==2?1073741824m:1048576m);
            if(bytes>Int64.MaxValue) throw new ArgumentException(I18n.T("大小超出範圍。"));return (long)Decimal.Ceiling(bytes);
        }
        void AddFormulaExamples(Panel panel,TextBox input,ComboBox sort,bool sorting) {
            var examples=sorting?FormulaExamples.Sorting:FormulaExamples.Filtering;
            string name=I18n.T(sorting?"排序公式範例":"篩選公式範例");
            System.Windows.Automation.AutomationProperties.SetName(input,I18n.T(sorting?"排序公式":"篩選公式"));
            panel.Children.Add(new TextBlock {Text=name,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,4)});
            var choices=new ComboBox {
                ItemsSource=new[]{I18n.T("選擇範例以填入上方欄位…")}.Concat(examples.Select(e=>I18n.T(e.Title))).ToArray(),
                SelectedIndex=0,Margin=new Thickness(0,0,0,5)
            };
            System.Windows.Automation.AutomationProperties.SetName(choices,name);
            panel.Children.Add(choices);
            var hint=new TextBlock {TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,12)};
            panel.Children.Add(hint);
            bool fillingExample=false;
            Action refresh=delegate {
                var example=examples.FirstOrDefault(e=>PicturePath.Comparer.Equals(e.Source,input.Text.Trim()));
                if(!fillingExample && choices.SelectedIndex>0) {
                    var selected=examples[choices.SelectedIndex-1];
                    if(!PicturePath.Comparer.Equals(selected.Source,input.Text.Trim()) ||
                        sorting&&sort.SelectedIndex!=(int)(selected.Descending?PhotoSort.FormulaDescending:PhotoSort.FormulaAscending)) choices.SelectedIndex=0;
                }
                bool enabled=sort.SelectedIndex==(int)PhotoSort.FormulaAscending || sort.SelectedIndex==(int)PhotoSort.FormulaDescending;
                if(sorting&&!enabled) hint.Text=I18n.T("目前未啟用公式排序；選擇上方自訂公式排序或此處範例即可啟用。");
                else hint.Text=example==null?I18n.T(sorting?"公式計算排序值；小到大／大到小由上方排序方式決定。":"公式決定保留哪些圖片；所有篩選條件需同時符合，留空不限制。"):I18n.T(example.Description);
            };
            choices.SelectionChanged+=delegate {
                int at=choices.SelectedIndex-1;
                if(at<0 || at>=examples.Length)return;
                fillingExample=true;
                try {
                    input.Text=examples[at].Source;
                    if(sorting)sort.SelectedIndex=(int)(examples[at].Descending?PhotoSort.FormulaDescending:PhotoSort.FormulaAscending);
                } finally {fillingExample=false;}
                refresh();
            };
            input.TextChanged+=delegate {refresh();};
            if(sorting)sort.SelectionChanged+=delegate {refresh();};
            refresh();
        }
        async void LibraryOptions() {
            if(ActiveComics!=null&&!await CompleteComicList())return;
            if(fileBusy || scanning || incomingBusy || restoringWork) { Notice(I18n.T("掃描中可繼續瀏覽；完成後可調整排序／篩選。")); return; }
            if(benchmarking) return;
            StopSlideshow();
            var dialog=new Window { Owner=this,Title=I18n.T("排序與篩選"),FlowDirection=UiFlowDirection,
                Width=Math.Min(760,SystemParameters.WorkArea.Width-40),Height=Math.Min(780,SystemParameters.WorkArea.Height-40),
                MinWidth=Math.Min(600,SystemParameters.WorkArea.Width-40),MinHeight=Math.Min(420,SystemParameters.WorkArea.Height-40),
                WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=Background,Foreground=Foreground };
            var layout=new Grid {Margin=new Thickness(18)};
            layout.RowDefinitions.Add(new RowDefinition());layout.RowDefinitions.Add(new RowDefinition {Height=GridLength.Auto});
            dialog.Content=layout;
            var panel=new StackPanel { Margin=new Thickness(0,0,14,0) };
            layout.Children.Add(new ScrollViewer {Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
            var footer=new StackPanel {Margin=new Thickness(0,8,0,0)};Grid.SetRow(footer,1);layout.Children.Add(footer);
            panel.Children.Add(new TextBlock { Text=I18n.T("排序方式"),Margin=new Thickness(0,0,0,7) });
            var sort=new ComboBox { ItemsSource=new [] {I18n.T("原始目錄／清單順序"),I18n.T("檔名：小到大"),I18n.T("檔名：大到小"),I18n.T("拍照日期：舊到新"),I18n.T("拍照日期：新到舊"),I18n.T("檔案大小：小到大"),I18n.T("檔案大小：大到小"),I18n.T("自訂公式：小到大"),I18n.T("自訂公式：大到小")},SelectedIndex=(int)catalogOptions.Sort,Margin=new Thickness(0,0,0,8) };panel.Children.Add(sort);
            panel.Children.Add(new TextBlock { Text=I18n.T("自訂公式排序（選取自訂公式排序時生效）"),Margin=new Thickness(0,0,0,5) });
            var formulaSort=new TextBox { Text=catalogOptions.FormulaSort??"",Margin=new Thickness(0,0,0,6) };panel.Children.Add(formulaSort);
            AddFormulaExamples(panel,formulaSort,sort,true);
            var group=new CheckBox { Content=I18n.T("按目錄分組（取消＝整份列表一起排序）"),IsChecked=catalogOptions.GroupDirectories,Foreground=Foreground,Margin=new Thickness(0,0,0,12) };panel.Children.Add(group);
            Func<string> sepText=()=>I18n.F("目錄分頁偏好：{0}（僅按目錄分組時生效） · 設定…",I18n.T(settings.SeparateFolders?"開啟":"關閉"));
            var separate=new Button {Content=sepText(),Margin=new Thickness(0,0,0,12)};panel.Children.Add(separate);
            separate.Click+=delegate {Preferences(1);separate.Content=sepText();};
            panel.Children.Add(new TextBlock {Text=I18n.T("檔案大小：最小／最大（留空不限，含上下限；KB=1024 bytes）")});
            var sizeRow=new StackPanel {Orientation=Orientation.Horizontal,Margin=new Thickness(0,6,0,12)};panel.Children.Add(sizeRow);
            var minSize=new TextBox {Width=140,Text=catalogOptions.MinBytes.HasValue?(catalogOptions.MinBytes.Value/1048576m).ToString():""};sizeRow.Children.Add(minSize);
            sizeRow.Children.Add(new TextBlock {Text=" ～ ",VerticalAlignment=VerticalAlignment.Center});
            var maxSize=new TextBox {Width=140,Text=catalogOptions.MaxBytes.HasValue?(catalogOptions.MaxBytes.Value/1048576m).ToString():""};sizeRow.Children.Add(maxSize);
            var unit=new ComboBox {Width=80,ItemsSource=new[]{"KB","MB","GB"},SelectedIndex=1,Margin=new Thickness(8,0,0,0)};sizeRow.Children.Add(unit);
            panel.Children.Add(new TextBlock { Text=I18n.T("檔名／路徑篩選（留空不限）"),TextWrapping=TextWrapping.Wrap });
            var filter=new TextBox { Text=catalogOptions.Filter,Margin=new Thickness(0,7,0,10) };panel.Children.Add(filter);
            var regex=new CheckBox { Content=I18n.T("正規表示式（Regex）"),IsChecked=catalogOptions.RegexMode,Foreground=Foreground,Margin=new Thickness(0,0,0,8) };panel.Children.Add(regex);
            var scope=new ComboBox { ItemsSource=new[]{I18n.T("只比對檔名（含副檔名）"),I18n.T("比對完整路徑（含檔名）")},SelectedIndex=catalogOptions.FullPath?1:0,Margin=new Thickness(0,0,0,8) };panel.Children.Add(scope);
            var sensitive=new CheckBox { Content=I18n.T("區分大小寫"),IsChecked=catalogOptions.CaseSensitive,Foreground=Foreground,Margin=new Thickness(0,0,0,10) };panel.Children.Add(sensitive);
            panel.Children.Add(new TextBlock { Text=I18n.T("篩選公式（決定保留哪些圖片，留空不限）"),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,2,0,5) });
            var formulaFilter=new TextBox { Text=catalogOptions.FormulaFilter??"",Margin=new Thickness(0,0,0,8) };panel.Children.Add(formulaFilter);
            AddFormulaExamples(panel,formulaFilter,sort,false);
            var presetsPanel=new StackPanel();
            presetsPanel.Children.Add(new TextBlock {Text=I18n.T("組合範本會同時填入排序與篩選公式；按套用才生效。"),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,8)});
            panel.Children.Add(new Expander {Header=I18n.T("自訂組合範本（排序＋篩選）"),Content=presetsPanel,Foreground=Foreground,Margin=new Thickness(0,0,0,10)});
            var presetRow=new WrapPanel { Margin=new Thickness(0,0,0,10) };presetsPanel.Children.Add(presetRow);
            var presetCombo=new ComboBox { Width=280,Margin=new Thickness(0,0,8,4) };
            var savePresetBtn=new Button { Content=I18n.T("儲存範本…"),Padding=new Thickness(10,3,10,3),Margin=new Thickness(0,0,6,4) };
            var deletePresetBtn=new Button { Content=I18n.T("刪除範本"),Padding=new Thickness(10,3,10,3),Margin=new Thickness(0,0,0,4),IsEnabled=false };
            presetRow.Children.Add(presetCombo);
            presetRow.Children.Add(savePresetBtn);
            presetRow.Children.Add(deletePresetBtn);
            FormulaPreset[] userPresets=FormulaPresetStore.Load();
            bool rebuildingPresets=false;
            Action<string> rebuildPresetCombo=selectCustomName=>{
                rebuildingPresets=true;
                var items=new System.Collections.Generic.List<string> { I18n.T("選擇範本以填入公式…") };
                int targetIdx=0;
                for(int ui=0;ui<userPresets.Length;ui++) {
                    items.Add("★ "+userPresets[ui].Name);
                    if(selectCustomName!=null && PicturePath.Comparer.Equals(userPresets[ui].Name,selectCustomName))
                        targetIdx=1+ui;
                }
                presetCombo.ItemsSource=items.ToArray();
                presetCombo.SelectedIndex=targetIdx;
                deletePresetBtn.IsEnabled=targetIdx>0;
                rebuildingPresets=false;
            };
            rebuildPresetCombo(null);
            presetCombo.SelectionChanged+=delegate {
                if(rebuildingPresets) return;
                int pi=presetCombo.SelectedIndex;
                if(pi<=0) { deletePresetBtn.IsEnabled=false; return; }
                int uIdx=pi-1;
                if(uIdx>=0 && uIdx<userPresets.Length) {
                    var up=userPresets[uIdx];
                    formulaFilter.Text=up.FilterFormula??"";
                    formulaSort.Text=up.SortFormula??"";
                    if(up.SortDirection==1) sort.SelectedIndex=(int)PhotoSort.FormulaAscending;
                    else if(up.SortDirection==2) sort.SelectedIndex=(int)PhotoSort.FormulaDescending;
                    else if(sort.SelectedIndex==(int)PhotoSort.FormulaAscending || sort.SelectedIndex==(int)PhotoSort.FormulaDescending) sort.SelectedIndex=0;
                    deletePresetBtn.IsEnabled=true;
                }
            };
            savePresetBtn.Click+=delegate {
                string ff=(formulaFilter.Text??"").Trim();
                string sf=(formulaSort.Text??"").Trim();
                if(ff.Length==0 && sf.Length==0) {
                    MessageBox.Show(dialog,I18n.T("請先輸入篩選公式或排序公式，再儲存範本。"),I18n.T("儲存自訂公式範本"),MessageBoxButton.OK,MessageBoxImage.Information);
                    return;
                }
                FormulaExpr tmpExpr; string errMsg;
                if(ff.Length>0 && !FormulaEngine.TryCompile(ff,out tmpExpr,out errMsg)) {
                    MessageBox.Show(dialog,I18n.T("篩選公式語法錯誤：")+errMsg,I18n.T("儲存自訂公式範本"),MessageBoxButton.OK,MessageBoxImage.Warning);
                    return;
                }
                if(sf.Length>0 && !FormulaEngine.TryCompile(sf,out tmpExpr,out errMsg)) {
                    MessageBox.Show(dialog,I18n.T("排序公式語法錯誤：")+errMsg,I18n.T("儲存自訂公式範本"),MessageBoxButton.OK,MessageBoxImage.Warning);
                    return;
                }
                string defaultName="";
                int curIdx=presetCombo.SelectedIndex;
                if(curIdx>0 && (curIdx-1)<userPresets.Length)
                    defaultName=userPresets[curIdx-1].Name;
                var nameDlg=new Window {
                    Owner=dialog,Title=I18n.T("儲存自訂公式範本"),FlowDirection=UiFlowDirection,
                    Width=400,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize,
                    WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=Background,Foreground=Foreground
                };
                var np=new StackPanel { Margin=new Thickness(18) };
                np.Children.Add(new TextBlock { Text=I18n.T("請輸入範本名稱（若與現有自訂範本同名將覆寫）："),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,8) });
                var nameBox=new TextBox { Text=defaultName,Margin=new Thickness(0,0,0,12) };
                np.Children.Add(nameBox);
                var btnBar=new StackPanel { Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right };
                var okBtn=new Button { Content=I18n.T("儲存"),IsDefault=true,Padding=new Thickness(16,5,16,5),Margin=new Thickness(0,0,8,0) };
                var cancelBtn=new Button { Content=I18n.T("取消"),IsCancel=true,Padding=new Thickness(14,5,14,5) };
                okBtn.Click+=delegate {
                    if(String.IsNullOrWhiteSpace(nameBox.Text)) { nameBox.Focus(); return; }
                    nameDlg.DialogResult=true;
                };
                btnBar.Children.Add(okBtn); btnBar.Children.Add(cancelBtn);
                np.Children.Add(btnBar);
                nameDlg.Content=np;
                nameDlg.Loaded+=delegate { nameBox.Focus(); nameBox.SelectAll(); };
                if(nameDlg.ShowDialog()!=true) return;
                int sortDir=0;
                if(sf.Length>0) sortDir=sort.SelectedIndex==(int)PhotoSort.FormulaAscending?1:sort.SelectedIndex==(int)PhotoSort.FormulaDescending?2:0;
                try {
                    string savedName=nameBox.Text.Trim();
                    userPresets=FormulaPresetStore.Upsert(new FormulaPreset {
                        Name=savedName,FilterFormula=ff,SortFormula=sf,SortDirection=sortDir
                    });
                    rebuildPresetCombo(savedName);
                } catch(Exception ex) {
                    MessageBox.Show(dialog,I18n.T("儲存範本失敗：")+ex.Message,I18n.T("儲存自訂公式範本"),MessageBoxButton.OK,MessageBoxImage.Warning);
                }
            };
            deletePresetBtn.Click+=delegate {
                int curIdx=presetCombo.SelectedIndex;
                int uIdx=curIdx-1;
                if(uIdx<0 || uIdx>=userPresets.Length) return;
                string targetName=userPresets[uIdx].Name;
                try {
                    userPresets=FormulaPresetStore.Delete(targetName);
                    rebuildPresetCombo(null);
                } catch(Exception ex) {
                    MessageBox.Show(dialog,I18n.T("刪除範本失敗：")+ex.Message,I18n.T("刪除範本"),MessageBoxButton.OK,MessageBoxImage.Warning);
                }
            };
            panel.Children.Add(new TextBlock { Text=I18n.T("一般模式支援文字包含、*、?、AND／OR／NOT 與括號。\nRegex 模式將整個條件視為正規表示式，不另解析 AND／OR／NOT。"),TextWrapping=TextWrapping.Wrap });
            var help=new Expander { Header=I18n.T("詳細語法說明"),Margin=new Thickness(0,8,0,6),Foreground=Foreground,Content=new TextBlock { Text=I18n.T("abc：包含 abc；*.jpg：符合整個名稱的萬用字元\n*：任意長度文字；?：單一字元\nabc AND def：兩者皆符合；abc OR def：任一符合\nNOT abc：排除；(abc OR def) AND NOT *copy*：組合條件\n含空白文字或運算子本身請加雙引號。\n優先順序：括號 → NOT → AND → OR。運算子不分大小寫。\n相鄰條件必須有 AND 或 OR。完整路徑含資料夾與檔名。\n拍照日期／檔案大小無法取得者排在最後。"),TextWrapping=TextWrapping.Wrap } };panel.Children.Add(help);
            var formulaHelp=new Expander { Header=I18n.T("自訂公式變數與函式說明"),Margin=new Thickness(0,0,0,8),Foreground=Foreground,Content=new TextBlock { Text=I18n.T("零成本變數（不讀檔頭）：name, ext, size, mtime, ctime, path\n尺寸變數（快速讀標頭）：width, height, mp, ratio, orientation（\"landscape\"/\"portrait\"/\"square\"）\nEXIF 變數：date_taken, camera\n運算子：+ - * / % == != < <= > >= && || ! ( )\n函式：round(x, n), abs(x), min(a, b), max(a, b), coalesce(a, b), contains(s, sub), startswith(s, sub), endswith(s, sub), lower(s), len(s)"),TextWrapping=TextWrapping.Wrap } };panel.Children.Add(formulaHelp);
            var feedback=new TextBlock { Text=I18n.T("正在驗證…"),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,8) };footer.Children.Add(feedback);
            var buttons=new StackPanel {Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};footer.Children.Add(buttons);
            var cancel=new Button {Content=I18n.T("取消"),IsCancel=true,Padding=new Thickness(18,7,18,7),Margin=new Thickness(0,0,8,0)};buttons.Children.Add(cancel);
            var apply=new Button { Content=I18n.T("套用"),IsDefault=true,IsEnabled=false,Padding=new Thickness(18,7,18,7) };buttons.Children.Add(apply);
            Func<CatalogOptions> read=()=>new CatalogOptions { Pairing=catalogOptions.Pairing,Sort=(PhotoSort)Math.Max(0,sort.SelectedIndex),GroupDirectories=group.IsChecked==true,Filter=filter.Text,FormulaFilter=formulaFilter.Text,FormulaSort=formulaSort.Text,RegexMode=regex.IsChecked==true,FullPath=scope.SelectedIndex==1,CaseSensitive=sensitive.IsChecked==true,MinBytes=ParseSize(minSize.Text,unit.SelectedIndex),MaxBytes=ParseSize(maxSize.Text,unit.SelectedIndex) };
            AddRecentFilters(panel,filter,formulaFilter,regex,scope,sensitive,minSize,maxSize,unit);
            var timer=new System.Windows.Threading.DispatcherTimer { Interval=TimeSpan.FromMilliseconds(300) };
            CancellationTokenSource check=null;int revision=0;bool closed=false;CatalogOptions validated=null;
            CatalogOptions counted=null;string[] countedSource=null;int countedMatches=0;bool countedPartial=false;
            Action<CatalogOptions,int,bool> showCount=(candidate,count,partial)=> {
                validated=candidate;
                feedback.Text=I18n.F("符合 {0} / {1} 張。按套用更新列表。",partial?(count.ToString("N0")+"+"):count.ToString("N0"),catalogFiles.Length.ToString("N0"));
                apply.IsEnabled=true;
            };
            Action schedule=()=> { revision++;if(check!=null) check.Cancel();validated=null;apply.IsEnabled=false;feedback.Text=I18n.T("正在驗證…");timer.Stop();timer.Start(); };
            timer.Tick+=async delegate {
                timer.Stop();int ticket=revision;CatalogOptions candidate;try {candidate=read();} catch(Exception ex) {feedback.Text=ex.Message;return;}
                if(candidate.Sort==PhotoSort.FormulaAscending || candidate.Sort==PhotoSort.FormulaDescending) {
                    if(String.IsNullOrWhiteSpace(candidate.FormulaSort)) { feedback.Text=I18n.T("選取自訂公式排序時，請輸入排序公式。"); return; }
                    FormulaExpr tmpSort; string sortErr;
                    if(!FormulaEngine.TryCompile(candidate.FormulaSort,out tmpSort,out sortErr)) { feedback.Text=I18n.T("排序公式語法錯誤：")+sortErr; return; }
                }
                if(!String.IsNullOrWhiteSpace(candidate.FormulaFilter)) {
                    FormulaExpr tmpFilter; string filterErr;
                    if(!FormulaEngine.TryCompile(candidate.FormulaFilter,out tmpFilter,out filterErr)) { feedback.Text=I18n.T("篩選公式語法錯誤：")+filterErr; return; }
                }
                var snapshot=catalogFiles;
                // Sorting changes do not change membership. Reuse this dialog's last count instead of rereading every file.
                if(counted!=null && ReferenceEquals(countedSource,snapshot) && FilterHistory.Equal(counted,candidate)) {showCount(candidate,countedMatches,countedPartial);return;}
                if(!FilterHistory.HasCriteria(candidate)) {counted=candidate;countedSource=snapshot;countedMatches=snapshot.Length;countedPartial=false;showCount(candidate,countedMatches,false);return;}
                var validation=new CancellationTokenSource();check=validation;var token=validation.Token;
                bool heavyFormula=!String.IsNullOrWhiteSpace(candidate.FormulaFilter);
                int timeoutMs=heavyFormula?15000:5000;
                try {
                    bool partial=false;
                    int count=await Task.Run(()=> { var match=FileFilter.Compile(candidate,token);int n=0;var clock=System.Diagnostics.Stopwatch.StartNew();foreach(var path in snapshot) { token.ThrowIfCancellationRequested();if(clock.ElapsedMilliseconds>timeoutMs) { if(heavyFormula) { partial=true; break; } throw new ArgumentException(I18n.T("篩選超過時間上限，請簡化條件。")); }if(match(path)) n++; }return n; },token);
                    if(closed || ticket!=revision) return;
                    counted=candidate;countedSource=snapshot;countedMatches=count;countedPartial=partial;showCount(candidate,count,partial);
                } catch(OperationCanceledException) {} catch(Exception ex) { if(!closed && ticket==revision) feedback.Text=I18n.T("條件無效或耗時過長：")+ex.GetBaseException().Message; }
                finally {if(ReferenceEquals(check,validation))check=null;validation.Dispose();}
            };
            minSize.TextChanged+=delegate {schedule();};maxSize.TextChanged+=delegate {schedule();};unit.SelectionChanged+=delegate {schedule();};
            filter.TextChanged+=delegate { schedule(); };formulaFilter.TextChanged+=delegate { schedule(); };formulaSort.TextChanged+=delegate { schedule(); };regex.Checked+=delegate { schedule(); };regex.Unchecked+=delegate { schedule(); };sensitive.Checked+=delegate { schedule(); };sensitive.Unchecked+=delegate { schedule(); };scope.SelectionChanged+=delegate { schedule(); };sort.SelectionChanged+=delegate { schedule(); };group.Checked+=delegate { schedule(); };group.Unchecked+=delegate { schedule(); };
            CatalogOptions submitted=null;apply.Click+=delegate { if(validated==null) return;submitted=CopyOptions(validated);dialog.DialogResult=true; };
            dialog.Closed+=delegate { closed=true;timer.Stop();if(check!=null) check.Cancel(); };
            dialog.PreviewKeyDown+=delegate(object sender,KeyEventArgs e) { if(e.Key==Key.Escape) { dialog.Close();e.Handled=true; } };
            schedule();if(dialog.ShowDialog()==true && submitted!=null) ApplyFilterFromUi(submitted);
        }
        async void ApplyCatalogFromUi() { holdRenamedOrder=false;deferredFiles=null;await ApplyCatalog(current); }
    }
}
