GUIDES = {
    "photo-culling": {
        "en": (
            "Photo culling on Windows with grids and star ratings",
            "Compare up to 36 photos, check expressions at full size and use keyboard shortcuts to rate a burst and pick the shots you want to edit.",
            "Pick the best frame from a burst",
            "In a group portrait, the best smile can last just one frame. Use the first pass to spot promising expressions and the second to decide which shots to edit.",
            [
                (
                    "See the whole group at a glance",
                    "<p>Open a photo and press <kbd>X</kbd> to cycle through layouts. With the default settings, <kbd>Shift+X</kbd> from single view goes straight to 36 shots. If you can’t see the focus box, tap <kbd>Shift</kbd>. Use the arrow keys to move it to a promising shot.</p>",
                ),
                (
                    "Check the faces",
                    "<p>Press <kbd>Z</kbd> to see that frame on its own. Press <kbd>1</kbd> for actual size and drag across the faces to check for closed eyes. Press <kbd>A</kbd> to fit the photo, then <kbd>Z</kbd> to return to the grid at the same zoom and position.</p>",
                ),
                (
                    "Give the contenders four stars",
                    "<p>Use <kbd>Shift+4</kbd> for a shot worth another look. Under <strong>Picks → Photo rating → Show photos at or above this rating</strong>, choose four stars. Press <kbd>Backspace</kbd> to return to the full list.</p>",
                ),
                (
                    "Choose the shots to edit",
                    "<p>Press <kbd>Space</kbd> to pick a photo. Press it again to remove the pick and keep the rating. Open your picks with <kbd>B</kbd>. Taking a break? Choose <strong>Picks → Save culling session</strong> in the main window to keep your ratings and picks together.</p>",
                ),
            ],
        ),
        "zh-TW": (
            "Windows 連拍挑片教學，並排比較、評星與勾選",
            "一次並排比較最多 36 張照片，用鍵盤放大檢查合照裡的表情，按星等篩選，再把準備送去後製的照片勾起來。",
            "從一組連拍挑出最自然的笑容",
            "拍大合照，常常這張有人眨眼，下一張又有人轉頭。第一輪先找笑得自然的幾張，第二輪再放大看每個人的表情。",
            [
                (
                    "把連拍排在一起看",
                    "<p>開一張照片，按 <kbd>X</kbd> 輪流切換多圖。用預設設定時，從單張按 <kbd>Shift+X</kbd> 就能直達 36 格。看不到焦點框時，單按一下 <kbd>Shift</kbd> 叫出來，再用方向鍵移到想細看的照片。</p>",
                ),
                (
                    "放大檢查每張臉",
                    "<p>按 <kbd>Z</kbd> 單看這張，按 <kbd>1</kbd> 切到原尺寸，拖曳照片，從左到右看看有沒有人閉眼。按 <kbd>A</kbd> 看全圖，再按 <kbd>Z</kbd> 回到多圖，剛才的位置和倍率都還在。</p>",
                ),
                (
                    "想再看一次的，先給四顆星",
                    "<p>遇到表情自然的照片，按 <kbd>Shift+4</kbd> 給四顆星。到「勾選 → 照片星等 → 只看指定星等以上」選四顆星，集中看入圍的照片。按 <kbd>Backspace</kbd> 就能回到完整清單。</p>",
                ),
                (
                    "勾出準備後製的照片",
                    "<p>按 <kbd>Space</kbd> 勾選，再按一次取消勾選，星等照樣保留。按 <kbd>B</kbd> 檢查這一批。想明天再挑，回主視窗選「勾選 → 儲存挑片進度」，把星等和勾選一起存下來。</p>",
                ),
            ],
        ),
    },
    "raw": {
        "en": (
            "How to check RAW focus at 100% on Windows",
            "Pin two local RAW photos side by side, tell a camera preview from a full decode and compare fine detail at 100% before choosing a frame.",
            "Which RAW shot has the sharper eyes?",
            "A camera preview can help you judge a portrait’s expression. For a close call on focus, compare the same eye in two fully decoded RAW files.",
            [
                (
                    "Pin your favorite",
                    "<p>Open a folder with at least two RAW photos on a local drive. Find the expression you like and choose <strong>View → Pin photo for comparison</strong>. Your reference stays on the left. Press <kbd>←</kbd> or <kbd>→</kbd> to change the candidate on the right.</p>",
                ),
                (
                    "Read both labels at 100%",
                    "<p>Press <kbd>1</kbd> for actual size. Check the labels below both photos. Once each says <strong>RAW · Full decode</strong>, compare the individual eyelashes on the nearer eye. Check the labels again each time you switch candidates.</p>",
                ),
                (
                    "Keep the sharper frame in view",
                    "<p>If the candidate wins, press <kbd>↑</kbd> to make it your new reference and advance. <kbd>Space</kbd> toggles the pick on the candidate only. Press <kbd>A</kbd> to check the whole composition or <kbd>Esc</kbd> to close the comparison.</p>",
                ),
                (
                    "If the preview stays on screen",
                    "<p>BlinkView includes <strong>FlashRaw</strong> GPU/AVX2 acceleration (Vulkan/DX12 across NVIDIA, AMD and Intel) with automatic <strong>LibRaw</strong> fallback, and uses FlashRaw HalfSize previews when a RAW file lacks a large embedded JPEG. Press <kbd>I</kbd> to view shooting settings and enable automatic background RAW sensor histograms. If a fallback LibRaw path needs Microsoft Visual C++ x64, BlinkView offers a download.</p>",
                ),
            ],
        ),
        "zh-TW": (
            "Windows RAW 判焦教學，原尺寸並排比較兩張照片",
            "固定一張本機 RAW 照片，逐張更換候選，確認兩邊都已完整解碼再看眼睛是否對焦。也說明只能看到相機預覽時怎麼處理。",
            "兩張 RAW，哪一張對準了眼睛？",
            "拍人像可以先看相機預覽挑表情。兩張笑容都很自然，就等兩邊都完整解碼，再比較同一隻眼睛。",
            [
                (
                    "固定最喜歡的那張",
                    "<p>開啟本機至少有兩張 RAW 的資料夾。找到喜歡的表情後，選「檢視 → 固定照片比較」。左邊這張當基準，按 <kbd>←</kbd> 或 <kbd>→</kbd> 換右邊的候選照片。</p>",
                ),
                (
                    "放到原尺寸，確認兩邊的標示",
                    "<p>按 <kbd>1</kbd> 切到原尺寸。等兩張照片下方都顯示「<strong>RAW · 完整解碼</strong>」，再看靠近鏡頭的那隻眼睛，能不能分辨一根根睫毛。每換一張都要再確認標示。</p>",
                ),
                (
                    "留下較清楚的一張繼續比",
                    "<p>右邊比較清楚，就按 <kbd>↑</kbd> 把它換到左邊，繼續跟下一張比。按 <kbd>Space</kbd> 只會勾選或取消勾選候選照片。按 <kbd>A</kbd> 看整張構圖，按 <kbd>Esc</kbd> 關閉比較視窗。</p>",
                ),
                (
                    "如果一直停在相機預覽",
                    "<p>閃視內建 <strong>FlashRaw</strong> 全顯卡 GPU／AVX2 加速（NVIDIA／AMD／Intel 免 CUDA）並保留 <strong>LibRaw</strong> 自動回退；遇到沒有大尺寸內嵌預覽的 RAW 也會自動以 HalfSize 補位。按 <kbd>I</kbd> 可查看拍攝參數並開啟「自動背景讀取 RAW 直方圖」。若備援 LibRaw 路徑缺少 Microsoft Visual C++ x64 執行階段，閃視會提供下載指引。</p>",
                ),
            ],
        ),
    },
    "comics": {
        "en": (
            "Read CBZ and CBR comics, manga and PDFs on Windows",
            "Open comic archives directly, line up two-page spreads, scroll through long strips and search the original text of a PDF with keyboard shortcuts.",
            "Get a comic spread to line up",
            "When a drawing runs across two pages, a cover can throw the pairing off by one. Here’s how to put the halves back together and switch to scrolling for long strips.",
            [
                (
                    "Open the book and set the reading direction",
                    "<p>Drop a CBZ, CBR or ZIP file directly into BlinkView. Press <kbd>Ctrl+M</kbd> for a seamless spread. In the <strong>Manga</strong> menu, choose <strong>Right Page First</strong> for a book that reads right to left, or <strong>Left Page First</strong> for the opposite direction.</p>",
                ),
                (
                    "Shift the pair by one page",
                    "<p>If the two halves of a drawing appear on different spreads, press <kbd>Ctrl+←</kbd> or <kbd>Ctrl+→</kbd> in the two-page view. If the artist’s whole spread is already one wide image, turn on <strong>Auto-Solo Wide Pages</strong> in the same menu.</p>",
                ),
                (
                    "Follow a long strip & sharpen manga text",
                    "<p>From single-page view, press <kbd>Ctrl+W</kbd> for continuous scrolling and <kbd>A</kbd> to fit the width. Scroll with the wheel or move about one screen with <kbd>Page Down</kbd>. For blurry low-res comic bubbles, try <strong>View options → Comic Text Clarity → Line Rebuild (Ultra Clear)</strong> for zero-typo GPU stroke reconstruction.</p>",
                ),
                (
                    "Search, translate and annotate PDFs",
                    "<p>Press <kbd>Ctrl+F</kbd> to search the original text (even after Simplified-to-Traditional conversion), <kbd>J</kbd> to jump to bookmarks, or <kbd>I</kbd> for keyless Google Translate Web. Customize reading colors (including iPhone Dark or custom RGB palettes) under <strong>View options</strong>, add annotations, extract pages or save unlocked copies. Filled rectangles leave original content recoverable. Never use them to hide sensitive data. Pasted signatures are images without a digital signature.</p>",
                ),
            ],
        ),
        "zh-TW": (
            "Windows 漫畫與 PDF 閱讀教學，跨頁、長條漫畫與搜尋",
            "直接開啟 CBZ、CBR 和 ZIP 漫畫，調整雙頁順序和跨頁配對，用連續捲動讀長條漫畫，再用快捷鍵搜尋 PDF 原文。",
            "漫畫跨頁錯開了，怎麼對齊？",
            "跨頁大圖得翻頁才看得到另一半？多一張封面就可能讓整本書的配對錯開一頁。",
            [
                (
                    "直接開書，選好哪一頁在前",
                    "<p>把 CBZ、CBR 或 ZIP 拖進閃視，按 <kbd>Ctrl+M</kbd> 開啟雙頁無縫並排。從右往左讀的日漫，在「漫畫」選單選「右頁先」。從左往右讀就選「左頁先」。</p>",
                ),
                (
                    "把配對挪一頁",
                    "<p>大圖接不起來，在雙頁畫面按 <kbd>Ctrl+←</kbd> 或 <kbd>Ctrl+→</kbd> 微調一頁。跨頁已合成一張橫圖時，在同一個選單開啟「橫圖自動獨佔整屏」。</p>",
                ),
                (
                    "長條漫畫一路往下讀＋漫畫文字超清",
                    "<p>單張時按 <kbd>Ctrl+W</kbd> 開啟連續捲動，按 <kbd>A</kbd> 讓頁寬貼齊視窗。用滾輪慢慢看，或按 <kbd>Page Down</kbd> 往下捲約一個畫面。遇到低解析度模糊對話框，可在「顯示選項 → 漫畫文字增清」開啟 <strong>線條重建（超清）</strong>，用 GPU 即時重建清晰筆畫且零錯字風險。</p>",
                ),
                (
                    "PDF 搜尋、自訂配色、翻譯與標註",
                    "<p>按 <kbd>Ctrl+F</kbd> 搜尋原文（簡轉繁後照樣搜得到），按 <kbd>J</kbd> 跳書籤目錄，按 <kbd>I</kbd> 一鍵免金鑰網頁翻譯。「顯示選項」內建 iPhone 黑底與自訂 RGB 配色儲存，也能直接標註 PDF、擷取頁面與另存無密碼副本。實心矩形下的文字和影像仍可讀取，請勿用於隱藏敏感資料。貼上的簽名圖沒有數位簽章效力。</p>",
                ),
            ],
        ),
    },
}
