using System;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace BlinkView {
    sealed partial class Viewer {
        void Help() {
            var dialog=new Window {
                Owner=this,
                Title=I18n.AppName+" · "+I18n.T("操作說明與快速鍵總表"),
                FlowDirection=UiFlowDirection,
                Width=860,
                Height=680,
                MinWidth=640,
                MinHeight=480,
                MaxHeight=SystemParameters.WorkArea.Height-40,
                WindowStartupLocation=WindowStartupLocation.CenterOwner,
                Background=Background,
                Foreground=Foreground
            };

            var accent=new SolidColorBrush(Color.FromRgb(126,208,255)); accent.Freeze();
            var subtle=new SolidColorBrush(Color.FromRgb(175,188,204)); subtle.Freeze();
            var rowLine=new SolidColorBrush(Color.FromArgb(24,255,255,255)); rowLine.Freeze();
            var badgeBg=new SolidColorBrush(Color.FromArgb(32,126,208,255)); badgeBg.Freeze();
            var badgeBorder=new SolidColorBrush(Color.FromArgb(72,126,208,255)); badgeBorder.Freeze();
            var dividerBrush=new SolidColorBrush(Color.FromArgb(55,255,255,255)); dividerBrush.Freeze();
            var mono=new FontFamily("Consolas");

            var root=new StackPanel { Margin=new Thickness(28,22,28,26) };

            Action<string> sectionTitle=title=>{
                root.Children.Add(new TextBlock {
                    Text=I18n.T(title),FontSize=16.5,FontWeight=FontWeights.SemiBold,Foreground=accent,
                    Margin=new Thickness(0,20,0,8)
                });
                root.Children.Add(new Border { Height=1,Background=dividerBrush,Margin=new Thickness(0,0,0,10) });
            };

            Action<string> subTitle=title=>{
                root.Children.Add(new TextBlock {
                    Text=I18n.T(title),FontSize=13.5,FontWeight=FontWeights.SemiBold,Foreground=Brushes.White,
                    Margin=new Thickness(0,14,0,6)
                });
            };

            Action<string[,]> addTable=rows=>{
                var grid=new Grid { Margin=new Thickness(0,0,0,6) };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(250) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(1,GridUnitType.Star) });
                int n=rows.GetLength(0);
                for(int i=0;i<n;i++) {
                    grid.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });
                    if(i>0) {
                        var line=new Border { Height=1,Background=rowLine,VerticalAlignment=VerticalAlignment.Top };
                        Grid.SetRow(line,i); Grid.SetColumnSpan(line,2);
                        grid.Children.Add(line);
                    }
                    var keyBadge=new Border {
                        Background=badgeBg,BorderBrush=badgeBorder,BorderThickness=new Thickness(1),
                        CornerRadius=new CornerRadius(4),
                        Padding=new Thickness(9,3,9,3),Margin=new Thickness(0,7,14,7),
                        HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Center,
                        Child=new TextBlock { Text=I18n.T(rows[i,0]),TextWrapping=TextWrapping.Wrap,FontFamily=mono,FontSize=12,Foreground=accent,FontWeight=FontWeights.SemiBold }
                    };
                    Grid.SetRow(keyBadge,i); Grid.SetColumn(keyBadge,0);
                    grid.Children.Add(keyBadge);

                    var desc=new TextBlock {
                        Text=I18n.T(rows[i,1]),FontSize=13,Foreground=Foreground,TextWrapping=TextWrapping.Wrap,
                        Margin=new Thickness(0,7,4,7),VerticalAlignment=VerticalAlignment.Center,LineHeight=20
                    };
                    Grid.SetRow(desc,i); Grid.SetColumn(desc,1);
                    grid.Children.Add(desc);
                }
                root.Children.Add(grid);
            };

            Action<string[]> addBullets=items=>{
                foreach(string item in items) {
                    var row=new DockPanel { Margin=new Thickness(6,0,0,7) };
                    var dot=new TextBlock { Text="•",Foreground=accent,FontSize=13,Margin=new Thickness(0,0,8,0),VerticalAlignment=VerticalAlignment.Top };
                    DockPanel.SetDock(dot,Dock.Left);
                    row.Children.Add(dot);
                    row.Children.Add(new TextBlock { Text=I18n.T(item),FontSize=13,Foreground=subtle,TextWrapping=TextWrapping.Wrap,LineHeight=21 });
                    root.Children.Add(row);
                }
            };

            // Header
            root.Children.Add(new TextBlock {
                Text=I18n.AppName+" · "+I18n.T("操作說明與快速鍵總表"),FontSize=20,FontWeight=FontWeights.Bold,Foreground=Brushes.White,
                Margin=new Thickness(0,0,0,4)
            });
            root.Children.Add(new TextBlock {
                Text=I18n.T("按 Esc 關閉本說明視窗。常用操作皆支援單手鍵盤流，滑鼠移至畫面四邊亦會浮出對應工具。"),
                FontSize=13,Foreground=subtle,Margin=new Thickness(0,0,0,6)
            });

            sectionTitle("快速開始");
            addBullets(new[] {
                "開圖：把一張圖片或資料夾拖進視窗，也可按 Ctrl+O 開啟圖片。",
                "單張看圖時，按住 ← 或 → 逐張看。按住 Page Up 或 Page Down 快速找位置，可能跳過幾張。",
                "雙擊或按 Z 進出單張。返回時定位最後看的圖片，保留多圖視角。",
                "挑圖：按空白鍵勾選或取消目前圖片，按 B 查看已勾選的圖片。"
            });

            // 1. Shortcut Table
            sectionTitle("一、快速鍵總表");

            subTitle("瀏覽與跳轉");
            addTable(new[,] {
                { "← / → / ↑ / ↓ / 滑鼠側鍵", "上一張／下一張。單張時按住左右鍵，等圖片顯示後再翻。多圖時左右鍵翻頁或移動焦點，連續捲動時跳到相鄰頁。" },
                { "Page Up / Page Down", "單張換圖，按住可快速找位置，可能跳過幾張。多圖換頁。連續捲動或可在頁內捲動時，約捲一屏。" },
                { "滾輪", "單張預設滾輪翻圖，Ctrl + 滾輪縮放。可在偏好設定對調。快速翻圖時可能跳過幾張。長圖和 PDF 可在頁內捲動時先捲動，連續捲動時直接捲動。" },
                { "Home / End", "直接跳到清單第一張／最後一張" },
                { "[ / ]", "在目前清單內跳到上一個／下一個資料夾，並顯示相對路徑" },
                { "Ctrl + 1 ~ 9", "跳至清單 10% ~ 90% 位置" },
                { "J", "輸入編號跳到第幾張" },
                { "Ctrl + F", "PDF 搜尋原文；圖片清單按檔名搜尋。" },
                { "PDF · OR", "空格或 | 表示「或」，雙引號搜尋完整詞組。" },
                { "PDF · Esc", "關閉搜尋仍保留標示，清空搜尋框才移除。" },
                { "PDF", "Ctrl+F 搜尋 PDF 原文，F3／Shift+F3 跳到下一個／上一個命中頁。J 輸入頁碼或百分比，Alt+←／→ 往返跳頁位置。" },
                { "PDF 標註", I18n.T("實心矩形只會蓋住畫面，底下的文字和圖片仍留在 PDF 中。其他人可能讀取或複製這些內容。請勿用來隱藏敏感資料。")+" "+I18n.T("貼上簽名圖只會加入圖片，不會建立數位簽章。") },
                { "R / Shift + R", "隨機跳圖（或隨機整頁）／ 返回隨機跳轉前的位置（最多記錄 100 次）" },
                { "P", "投影片播放／停止（可於偏好設定間隔、隨機與循環）" }
            });

            subTitle("畫面、縮放與多圖");
            addTable(new[,] {
                { "A", "單張與多圖適合視窗；連續捲動適合頁寬。" },
                { "1 ~ 5", "100%～500%。圖片以原圖像素為基準，文字 PDF 以設定的閱讀頁寬為基準。" },
                { settings.WheelZoom && gridSide==1 && !stripMode ? "滾輪 / + / -" : "Ctrl + 滾輪 / 右鍵 + 滾輪 / + / -", "放大／縮小（單手滑鼠按住右鍵＋滾輪亦可自由縮放；滑鼠左鍵拖曳平移；多圖放大後左鍵拖曳同步平移、Alt + 左鍵只移單格）" },
                { "Shift + ↑ / ↓ / ← / →", "放大狀態下以鍵盤微調平移畫面（單張與多圖皆支援）" },
                { "L", "鎖定縮放與位置" },
                { "T / Shift + T", "順時針 ／ 逆時針旋轉 90°（JPEG／HEIC／HEIF／PNG／WebP／BMP 支援原格式無損寫回）" },
                { "H", "水平鏡像翻轉檢視（純預覽、不改原檔，繪師與人像構圖檢查必備）" },
                { "K", "循環切換畫布底色（深黑預設 ／ 透明棋盤格 ／ 中性灰 ／ 亮白底，方便檢視去背透明 PNG）" },
                { "U", "顯示影像的亮暗警示（紅亮、藍暗），不代表 RAW 感光數據" },
                { "G", "綠色標示影像的高對比邊緣，請放大確認是否合焦" },
                { "X / Shift + X", "循環切換單張、2×1 並排與多圖格數（2×2 ~ 6×6）／ 反向切換（2×1 模式下 Ctrl + ← / → 可單張微調配對）" },
                { "Ctrl + M", I18n.T("雙頁無縫並排模式")+" · "+I18n.T(settings.MangaAutoDirection?"自動（依書內方向）":settings.MangaRtl?"右頁先（日式漫畫：右 → 左）":"左頁先（歐美漫畫／畫冊：左 → 右）") },
                { "Ctrl + W", "切換單張與連續捲動，保留目前頁寬與閱讀位置。" },
                { "Z / 雙擊圖片", "雙擊或按 Z 進出單張。返回時定位最後看的圖片，保留多圖視角。" },
                { "按住左鍵 / 按住中鍵", "單張適合視窗時按住左鍵（150ms）或中鍵：暫時 100% 放大鏡，鬆手回適合視窗；放大時單擊中鍵回適合視窗。多圖使用雙擊／Z 進出單張；Ctrl／Alt + 左鍵拖出檔案。" },
                { "I", "開啟或關閉圖片資訊。閱讀 PDF 時開啟本頁資訊。" },
                { ", / . / /", "單張播放動畫 GIF／動畫 WebP 時：三指並排控制 — 上一幀（,）／ 下一幀（.）／ 暫停或繼續播放（/）" },
                { "Tab", "單張依序為一般、亮眼、隱藏。多圖依序為一般、各格資訊、亮眼、隱藏。" },
                { "Ctrl + T", "釘選／解除視窗最上層（Always on Top，方便邊看參考圖邊作業）" },
                { "Enter / F11", "切換全螢幕" },
                { "Esc", "全螢幕時先退出全螢幕；視窗模式下關閉 BlinkView（有未處理勾選時會先確認）" }
            });

            subTitle("勾選挑圖與檔案操作");
            addTable(new[,] {
                { "Shift + 0–5", "為目前照片評分，0 清除星等。勾選選單可依星等複選。" },
                { "↑", "比較窗按 ↑ 將候選設為基準並前進。" },
                { "Space / Shift + Space", "勾選／取消勾選目前圖片（多圖模式 Shift + Space 範圍加選至目前焦點）" },
                { "B / Shift + B", "B 開啟勾選清單做批次操作。Shift+B 切換只看勾選。主畫面的 F、D／Delete、S 只處理目前這張。" },
                { "單按 Shift", "切換焦點框。開啟時用方向鍵移動焦點。" },
                { "Ctrl + A", "勾選本頁已成功載入的圖片" },
                { "Ctrl + S", "另存目前圖片為…（支援壓縮檔內圖片直接匯出，或轉存為 PNG／JPEG／BMP／TIFF）" },
                { "S", "複製這張" },
                { "F", "移動這張" },
                { "D / Delete", "移到資源回收桶（無回收桶的網路／卸除式磁碟會跳出確認後永久刪除）" },
                { "F2", "重新命名目前圖片" },
                { "Ctrl + Enter", "在檔案總管定位目前圖片（壓縮檔內圖片則定位該壓縮檔）" },
                { "C", "區域截圖／裁切…" },
                { "Ctrl + C", "PDF 有選取文字時優先複製文字，否則複製圖片與檔案。Ctrl+Shift+C 複製路徑。" },
                { "Ctrl + E / Ctrl + Alt + 1 ~ 9", "一鍵以第 1 個（或第 1～9 個）外部程式開啟目前圖片（壓縮檔／PDF 內圖片自動暫存匯出後開啟）" },
                { "Ctrl + Z / Y", I18n.T("復原／重做檔案操作（移動、回收、改名、批次作業）")+" · "+I18n.T("旋轉") },
                { "Backspace", "在勾選檢視模式下返回原完整清單" }
            });

            subTitle("開啟來源、篩選與系統");
            addTable(new[,] {
                { "Ctrl + O / Ctrl + I", "開啟檔案或資料夾（自動辨識圖片／壓縮檔／PDF／清單／資料夾） ／ 附加至目前清單" },
                { "Ctrl + N", "開新視窗（方便雙螢幕並排檢視不同資料夾）" },
                { "Ctrl + V / Ctrl+Shift+V", "從剪貼簿貼上圖片或路徑（取代清單 ／ 追加至清單）" },
                { "V", "列出未加入本次看圖清單的檔案。" },
                { "Ctrl + L", "開啟排序與公式篩選（含自訂範本儲存、最近 20 組條件與暫停／恢復篩選）" },
                { "F5", "重新掃描目前目錄或清單（保留有效進度）" },
                { "M (PDF)", "水平置中" },
                { "O / Shift + F10", "鍵盤開啟圖片右鍵選單（亦支援鍵盤選單鍵 Apps）" },
                { "Ctrl + ,", "開啟偏好設定視窗（含縮放演算法、GPU/CPU 解碼等設定）" },
                { "Alt", "呼叫上方選單列（展開「操作 (O)」按 1~9 可直接啟動對應外部程式）" },
                { "Ctrl + Q（檔案總管）", "Ctrl+Q 開啟選取的檔案與資料夾，未選取時開啟目前資料夾。" },
                { "F1", "開啟本操作說明" }
            });

            // 2. Concise Workflow Guides
            sectionTitle("二、滑鼠與介面操作");
            addBullets(new[] {
                "多圖繪製不影響解碼。畫面異常時可改用相容模式。",
                "滑鼠移到底部顯示操作列，可固定或收起。「更多」提供勾選、全螢幕與放不下的按鈕。移到左右兩側可翻頁，右緣可拖曳進度，全螢幕時移到頂部顯示選單。",
                "單張適合視窗時按住左鍵（150ms）可暫時放大至 100% 並自動依圖幅加速平移，鬆手即恢復適合視窗；手動放大後左鍵拖曳正常平移；按住 Ctrl + 左鍵拖曳（或 Alt + 左鍵拖曳）可將目前圖片拖放至桌面、Discord、LINE、Photoshop 或瀏覽器；單張高寬比 ≥ 2.5 的長圖會自動貼齊寬度並支援滾輪／↑↓ 垂直捲動（到底部／頂部會先停頓提示，再滾一次才換張）。",
                "多圖挑片時單擊定位，雙擊進出單張。拖曳框選，放大後拖曳平移，Alt 拖曳只移一格。",
                "電子書、雙頁及連續捲動只顯示已勾選的標記。按 Space 或用右鍵選單勾選。",
                "圖片右鍵選單可開啟外部程式、重試目前頁載入、複製路徑或執行檔案整理。"
            });

            sectionTitle("三、多圖挑圖與檔案安全");
            addBullets(new[] {
                "勾選流程：瀏覽時按 Space 或點圓圈鈕勾選，按 B 開啟勾選視窗。一般瀏覽下取消勾選會直接移出候選；只有在 B 視窗或「只看候選／只看目前勾選」中取消勾選時，才會保留在候選清單供反悔救回。",
                "無損旋轉寫回：偏好開啟「將旋轉方向存回原檔」時，JPEG／WebP 更新 EXIF、HEIC／HEIF 更新 irot、PNG／BMP 採逐像素無損旋轉並原子替換；APNG 等無法安全保留內容時會保全原檔並提示。",
                "刪除與唯讀保護：本機固定磁碟移到資源回收桶並支援 Ctrl+Z 復原；網路磁碟（NAS／UNC）或卸除式磁碟會先確認再永久刪除。開啟「唯讀檢閱」可完全鎖定不誤刪、不誤寫回。"
            });

            sectionTitle("四、支援格式與高速解碼");
            addBullets(new[] {
                "GPU 硬體加速：HEIC／HEIF 與 AVIF（NVIDIA NVDEC 與 AMD／Intel 通用 D3D11VA 硬解）、JPEG／JFIF（nvJPEG）與相機 RAW 內嵌預覽（DNG／CR3／CR2／NEF／ARW／RAF／ORF／RW2 直通 nvJPEG）；多圖小格並會自動直抽內嵌縮圖提速。",
                "CPU 最佳化與 PDF 雙軌：WebP（程序內常駐解碼）、PNG（libdeflate AVX2＋零分支反濾波）、BMP（純 C# unsafe 直讀）、TIFF／GIF、ZIP／RAR／7z／TAR／CBZ／CBR／CB7／CBT／CBC 唯讀封存，以及 0 KB 雙軌 PDF 高速瀏覽與護眼閱讀配色。",
                "偏好設定已區分為「一般常用」、「系統整合與捷徑」與「進階」分頁：可免管理員權限一鍵加入右鍵選單、註冊預設看圖、設定檔案總管 Ctrl+Q 開機自啟與 Everything 1.5a 一鍵整合；StartSafe.cmd 可用暫時預設啟動而不覆蓋原有 INI。"
            });

            var closeBtn=new Button {
                Content=I18n.T("關閉（Esc）"),IsCancel=true,Padding=new Thickness(20,7,20,7),
                HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,14,0,0)
            };
            closeBtn.Click+=delegate { dialog.Close(); };
            root.Children.Add(closeBtn);

            dialog.Content=new ScrollViewer {
                VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                Content=root
            };
            dialog.PreviewKeyDown+=delegate(object sender,KeyEventArgs e) {
                if(e.Key==Key.Escape) { dialog.Close(); e.Handled=true; }
            };
            dialog.ShowDialog();
        }

        static string ReadLinkSetting(string key) {
            try {
                string path=System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"links.ini");
                if(!System.IO.File.Exists(path)) return "";
                foreach(string raw in System.IO.File.ReadAllLines(path,System.Text.Encoding.UTF8)) {
                    string line=raw.Trim();
                    if(line.Length==0||line.StartsWith("#")||line.StartsWith(";")) continue;
                    int eq=line.IndexOf('=');
                    if(eq<=0) continue;
                    if(String.Equals(line.Substring(0,eq).Trim(),key,StringComparison.OrdinalIgnoreCase)) {
                        string val=line.Substring(eq+1).Trim();
                        if(val.StartsWith("https://",StringComparison.OrdinalIgnoreCase)||val.StartsWith("http://",StringComparison.OrdinalIgnoreCase)) return val;
                    }
                }
            } catch {}
            return "";
        }

        static void OpenExternalUrl(Window owner,string url) {
            if(String.IsNullOrEmpty(url)) return;
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute=true }); }
            catch(Exception ex) { MessageBox.Show(owner,ex.Message,I18n.T("無法開啟網頁")); }
        }

        static string PackageViewerFolder() {
            if(!PackagePaths.IsPackaged)throw new InvalidOperationException();
            // Anchor to the assembly even if the process has a different host or working directory.
            return Path.GetDirectoryName(typeof(Viewer).Assembly.Location);
        }

        internal static string ReadPackageNotices() {
            return File.ReadAllText(Path.Combine(PackageViewerFolder(),"THIRD-PARTY.md"),System.Text.Encoding.UTF8);
        }

        static void ShowPackageNotices(Window owner) {
            string folder=PackageViewerFolder();
            string notices=ReadPackageNotices();
            var dialog=new Window {
                Owner=owner,Title=I18n.T("第三方授權 (THIRD-PARTY.md)"),Width=810,Height=620,
                MaxWidth=SystemParameters.WorkArea.Width,MaxHeight=SystemParameters.WorkArea.Height,
                Background=owner.Background,WindowStartupLocation=WindowStartupLocation.CenterOwner
            };
            var panel=new DockPanel { Margin=new Thickness(14) };
            var files=new ComboBox { Margin=new Thickness(0,0,0,10) };
            files.Items.Add("THIRD-PARTY.md");
            files.Items.Add("LICENSE.txt");
            foreach(string area in new[]{"licenses","native/pdfium"}) {
                string root=Path.Combine(folder,area);
                if(!Directory.Exists(root))continue;
                foreach(string path in Directory.GetFiles(root,"*",SearchOption.AllDirectories)) {
                    string name=Path.GetFileName(path);
                    string ext=Path.GetExtension(path).ToLowerInvariant();
                    if(ext==".txt" || ext==".md" || ext==".ijg" || name=="COPYRIGHT" ||
                       name=="LICENSE" || name.StartsWith("LICENSE.",StringComparison.OrdinalIgnoreCase))
                        files.Items.Add(path.Substring(folder.Length+1));
                }
            }
            files.SelectedIndex=0;
            DockPanel.SetDock(files,Dock.Top);
            panel.Children.Add(files);
            var close=new Button { Content=I18n.T("關閉（Esc）"),IsCancel=true,Padding=new Thickness(16,6,16,6),
                HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,10,0,0) };
            DockPanel.SetDock(close,Dock.Bottom);
            panel.Children.Add(close);
            // Plain text only. Never launch a registered file handler or interpret markup.
            var text=new TextBox { Text=notices,IsReadOnly=true,IsUndoEnabled=false,TextWrapping=TextWrapping.Wrap,
                VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Padding=new Thickness(10),FontSize=14 };
            panel.Children.Add(text);
            files.SelectionChanged+=delegate {
                if(files.SelectedIndex<0)return;
                try {
                    text.Text=files.SelectedIndex==0?notices:File.ReadAllText(Path.Combine(folder,(string)files.SelectedItem),System.Text.Encoding.UTF8);
                    text.Select(0,0);
                    text.ScrollToHome();
                } catch(Exception ex) { text.Text=I18n.T("無法讀取")+Environment.NewLine+ex.Message; }
            };
            int copyRequest=0;
            CommandManager.AddPreviewExecutedHandler(text,async delegate(object sender,ExecutedRoutedEventArgs e) {
                if(e.Command!=ApplicationCommands.Copy)return;
                e.Handled=true;
                string selected=text.SelectedText;
                if(selected.Length==0)return;
                int request=++copyRequest;
                var handle=new System.Windows.Interop.WindowInteropHelper(dialog).Handle;
                var error=await WriteInspectorClipboardAsync(()=>ClipboardText.Write(handle,selected),()=>dialog.IsVisible && request==copyRequest);
                if(error!=null && dialog.IsVisible && request==copyRequest)
                    MessageBox.Show(dialog,error.HResult==ClipboardText.CannotOpen?I18n.T("目前無法開啟剪貼簿，請稍後再試。"):I18n.T("複製失敗"));
            });
            dialog.Content=panel;
            dialog.Loaded+=delegate { text.Focus(); };
            dialog.ShowDialog();
        }

        internal static void SavePackageSource(string destination) {
            string viewer=PackageViewerFolder();
            string parent=Directory.GetParent(viewer).FullName;
            string folder=Path.Combine(parent,"Sources");
            string source=Path.Combine(folder,"BlinkView-source.zip");
            foreach(string path in new[]{parent,viewer,folder,source})
                if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException();
            if(!String.Equals(Path.GetExtension(destination),".zip",StringComparison.OrdinalIgnoreCase))
                throw new IOException(I18n.F("請選擇可儲存的格式：{0}","ZIP"));
            // null means a new destination only. A racing file is never replaced.
            AtomicOutput.Write(new[]{source},destination,null,output=>{
                using(var input=File.OpenRead(source))
                using(var archive=new ZipArchive(input,ZipArchiveMode.Read,true)) {
                    const string index="_msix_shared.sha256";
                    var manifest=archive.GetEntry(index);
                    if(manifest==null) {
                        input.Position=0;
                        input.CopyTo(output);
                        return;
                    }
                    // Store packages share byte-identical files with the installed
                    // program. Never extract the ZIP or resolve names outside it.
                    var names=new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var invalid=Path.GetInvalidFileNameChars();
                    Action<string> validate=name=>{
                        if(!names.Add(name))throw new InvalidDataException();
                        foreach(string part in name.Split('/'))
                            if(part.Length==0 || part.EndsWith(".",StringComparison.Ordinal) ||
                               part.EndsWith(" ",StringComparison.Ordinal) || part.IndexOfAny(invalid)>=0 ||
                               part.IndexOf(':')>=0 || part.IndexOf('\\')>=0)throw new InvalidDataException();
                    };
                    names.Add(index);
                    using(var result=new ZipArchive(output,ZipArchiveMode.Create,true,System.Text.Encoding.UTF8)) {
                        foreach(var entry in archive.Entries) {
                            if(entry==manifest)continue;
                            string name=entry.FullName.Replace('\\','/');
                            validate(name.EndsWith("/",StringComparison.Ordinal)?name.Substring(0,name.Length-1):name);
                            using(var from=entry.Open())
                            using(var to=result.CreateEntry(name).Open())from.CopyTo(to);
                        }
                        const string prefix="BlinkView/";
                        bool found=false;
                        using(var reader=new StreamReader(manifest.Open(),new System.Text.UTF8Encoding(true,true),false)) {
                            string line;
                            while((line=reader.ReadLine())!=null) {
                                if(line.Length<=66 || line[64]!=' ' || line[65]!=' ')throw new InvalidDataException();
                                string name=line.Substring(66);
                                if(!name.StartsWith(prefix,StringComparison.Ordinal))throw new InvalidDataException();
                                validate(name);
                                string path=viewer;
                                foreach(string part in name.Substring(prefix.Length).Split('/')) {
                                    path=Path.Combine(path,part);
                                    if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException();
                                }
                                using(var file=File.OpenRead(path))
                                using(var sha=SHA256.Create())
                                using(var to=result.CreateEntry(name).Open())
                                using(var copy=new CryptoStream(file,sha,CryptoStreamMode.Read)) {
                                    copy.CopyTo(to);
                                    string digest=BitConverter.ToString(sha.Hash).Replace("-","");
                                    if(!String.Equals(digest,line.Substring(0,64),StringComparison.OrdinalIgnoreCase))
                                        throw new InvalidDataException();
                                }
                                found=true;
                            }
                        }
                        if(!found)throw new InvalidDataException();
                    }
                }
            },System.Threading.CancellationToken.None);
        }

        static Button PackageSourceButton(Window owner) {
            string title=I18n.T("另存此版本的原始碼…");
            var button=new Button {Content=title,Padding=new Thickness(12,6,12,6),Margin=new Thickness(0,0,8,6)};
            button.Click+=async delegate {
                var picker=new Microsoft.Win32.SaveFileDialog {
                    Title=title,FileName="BlinkView-v"+AppVersion.Display+"-source.zip",
                    Filter="ZIP (*.zip)|*.zip",DefaultExt=".zip",AddExtension=true,CheckPathExists=true,OverwritePrompt=false
                };
                picker.FileOk+=delegate(object sender,System.ComponentModel.CancelEventArgs e) {
                    if(!String.Equals(Path.GetExtension(picker.FileName),".zip",StringComparison.OrdinalIgnoreCase)) {
                        e.Cancel=true;
                        MessageBox.Show(owner,I18n.F("請選擇可儲存的格式：{0}","ZIP"),title);
                    } else if(File.Exists(picker.FileName) || Directory.Exists(picker.FileName)) {
                        e.Cancel=true;
                        MessageBox.Show(owner,I18n.T("請另選檔名以保留原檔。"),title);
                    }
                };
                if(picker.ShowDialog(owner)!=true)return;
                string path=picker.FileName;
                button.IsEnabled=false;
                button.Content=I18n.T("正在另存檔案…");
                try {
                    await System.Threading.Tasks.Task.Run(()=>SavePackageSource(path));
                    if(owner.IsVisible)MessageBox.Show(owner,I18n.F("已另存至：{0}",path),title);
                } catch(Exception ex) {
                    if(owner.IsVisible)MessageBox.Show(owner,ex.Message,I18n.T("儲存失敗"));
                } finally { button.Content=title;button.IsEnabled=true; }
            };
            return button;
        }

        void ShowAbout() {
            bool packaged=PackagePaths.IsPackaged;
            var bgBrush=new SolidColorBrush(Color.FromRgb(22,25,32));
            var fgBrush=new SolidColorBrush(Color.FromRgb(234,238,245));
            var subBrush=new SolidColorBrush(Color.FromRgb(165,175,190));
            var accentBrush=new SolidColorBrush(Color.FromRgb(101,221,204));
            var dialog=new Window {
                Owner=this,Title=I18n.T("關於 閃視 BlinkView"),FlowDirection=UiFlowDirection,
                Width=520,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize,
                WindowStartupLocation=WindowStartupLocation.CenterOwner,
                Background=bgBrush,Foreground=fgBrush
            };
            var root=new StackPanel { Margin=new Thickness(24,20,24,20) };
            root.Children.Add(new TextBlock { Text=I18n.AppName+" v"+AppVersion.Display,FontSize=22,FontWeight=FontWeights.Bold,Foreground=accentBrush });
            root.Children.Add(new TextBlock { Text="by TaiOne · "+(packaged?
                I18n.T("程式碼採 MIT 授權。品牌和第三方元件各有其授權條款。"):I18n.T("極速 Windows 64-bit 看圖軟體 · 開源免費（MIT）")),
                TextWrapping=TextWrapping.Wrap,FontSize=13,Foreground=subBrush,Margin=new Thickness(0,4,0,14) });
            root.Children.Add(new TextBlock {
                Text=I18n.T("為「快」與順手的看圖、挑圖工作流而生——翻頁秒開、多圖並排、中鍵放大檢視，也歡迎你直接用 AI 魔改成最合你手感的專屬版本。"),
                TextWrapping=TextWrapping.Wrap,FontSize=13,LineHeight=21,Margin=new Thickness(0,0,0,10)
            });
            root.Children.Add(new TextBlock {
                Text=I18n.T("看圖本該是件輕鬆愉快的事。希望 BlinkView 幫你省下那些無謂的等待，把寶貴的時間留給真正值得細細品味的美好。"),
                TextWrapping=TextWrapping.Wrap,FontSize=13,LineHeight=21,Foreground=fgBrush,Margin=new Thickness(0,0,0,12)
            });
            root.Children.Add(new TextBlock {
                Text=I18n.T("Made in Taiwan · 永久免費且不收贊助。如果 BlinkView 幫上了你的忙，希望你能因此喜歡臺灣多那麼一點。"),
                TextWrapping=TextWrapping.Wrap,FontSize=13,LineHeight=21,Foreground=accentBrush,Margin=new Thickness(0,0,0,10)
            });
            root.Children.Add(new TextBlock {
                Text=I18n.T("這是我送給世界的一份小小禮物。如果你真的很喜歡它、就是想付點什麼——那就心存善念，隨心順手讓這個世界更美好吧。"),
                TextWrapping=TextWrapping.Wrap,FontSize=13,LineHeight=21,Foreground=fgBrush,Margin=new Thickness(0,0,0,16)
            });
            var linkRow=new WrapPanel { Margin=new Thickness(0,0,0,14) };
            string homeUrl=ReadLinkSetting("Homepage");
            if(!String.IsNullOrEmpty(homeUrl)) {
                var homeBtn=new Button { Content=I18n.T("專案首頁／檢查更新…"),Padding=new Thickness(12,6,12,6),Margin=new Thickness(0,0,8,6) };
                homeBtn.Click+=delegate { OpenExternalUrl(dialog,homeUrl); };
                linkRow.Children.Add(homeBtn);
            }
            var tpBtn=new Button { Content=I18n.T("第三方授權 (THIRD-PARTY.md)"),Padding=new Thickness(12,6,12,6),Margin=new Thickness(0,0,8,6) };
            tpBtn.Click+=delegate {
                if(packaged) {
                    try { ShowPackageNotices(dialog); }
                    catch(FileNotFoundException) { MessageBox.Show(dialog,I18n.T("找不到 THIRD-PARTY.md。")); }
                    catch(Exception ex) { MessageBox.Show(dialog,ex.Message,I18n.T("無法讀取")); }
                    return;
                }
                string tp=System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"THIRD-PARTY.md");
                if(System.IO.File.Exists(tp)) {
                    try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(tp) { UseShellExecute=true }); }
                    catch(Exception ex) { MessageBox.Show(dialog,ex.Message); }
                } else MessageBox.Show(dialog,I18n.T("找不到 THIRD-PARTY.md。"));
            };
            linkRow.Children.Add(tpBtn);
            if(packaged)linkRow.Children.Add(PackageSourceButton(dialog));
            root.Children.Add(linkRow);
            var closeBtn=new Button { Content=I18n.T("關閉（Esc）"),IsCancel=true,Padding=new Thickness(18,6,18,6),HorizontalAlignment=HorizontalAlignment.Right };
            closeBtn.Click+=delegate { dialog.Close(); };
            root.Children.Add(closeBtn);
            if(packaged) {
                dialog.MaxHeight=SystemParameters.WorkArea.Height;
                dialog.Content=new ScrollViewer {VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Content=root};
            } else dialog.Content=root;
            dialog.PreviewKeyDown+=delegate(object sender,KeyEventArgs e) { if(e.Key==Key.Escape) { dialog.Close(); e.Handled=true; } };
            dialog.ShowDialog();
        }
    }
}
