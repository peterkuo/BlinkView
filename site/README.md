# BlinkView product site

[English](https://peterkuo.github.io/BlinkView/) · [繁體中文](https://peterkuo.github.io/BlinkView/zh-TW/) · [Sitemap](https://peterkuo.github.io/BlinkView/sitemap.xml)

These pages document the Windows desktop viewer. The four-photo illustration runs locally in the browser, with no image uploads or analytics. It demonstrates choices, magnification and marking with sample photos. It measures no application performance.

The primary download opens BlinkView by TaiOne on Microsoft Store. The link sets the page language and leaves the market to the Store. Keep the secondary portable ZIP, version, size, signing notice and checksum together. Those details refer to the GitHub release and can differ from the Store package. Check both links on each homepage and guide. The Store link must work without JavaScript.

## Preview from the repository root

Use Python 3.10+ with an unused destination. Only serve the generated files.

```sh
python -B site/build.py tmp/preview/BlinkView
python -B site/check.py tmp/preview/BlinkView
node --check site/assets/viewer.js
python -m http.server 8000 --bind 127.0.0.1 --directory tmp/preview
```

Open [the English page](http://127.0.0.1:8000/BlinkView/) or [the Traditional Chinese page](http://127.0.0.1:8000/BlinkView/zh-TW/). Pick a shot, switch thumbnails, inspect detail and return. Check each guide at large and small viewport widths.

On a normal first visit, only the short homepage recording `demos/flip.mp4` may play automatically. Its WebP cover reserves the space. Check the network timeline for the MP4 after page load and first paint. The muted loop pauses offscreen, in a hidden tab and while a full recording is open. A manual pause persists. Test manual playback with reduced motion, data saving or a slow connection (where the browser reports these). Check the poster and download button with the MP4 blocked. A browser without JavaScript gets direct links. Keep the cover below 24 KiB and the loop below 200 KiB. The four-photo picker mounts when approached.

The six full recordings still load only when selected. Each has a small WebP preview and a regular MP4 link. Update `CLIPS` in `site/build.py`, both project READMEs and `tools/public_files.txt` together when the gallery changes. Check network requests after scrolling to the previews, then check playback, Escape and focus return.

## Publishing

Google Search Console and Bing Webmaster Tools verify the `/BlinkView/` URL prefix using two public files. Only builds with `GITHUB_REPOSITORY=peterkuo/BlinkView` include them. Keep those files unchanged across releases. The checker verifies their SHA-256 hashes. Local previews and forks omit them by default. If you publish a fork, use your own verification files and update the hashes and repository check in `site/build.py`.

The public repository uses GitHub Actions as its Pages source. The Pages workflow checks out public main, builds a fresh directory and deploys only the checked output. The release workflow verifies the Portable before changing the README download blocks. Successful completion of the README update triggers a fresh site build, including when the bot itself committed the new links. A failed build leaves the existing deployment in place. Run the Pages workflow manually on main to retry. Neither job creates releases.

Use `site/guides.py` for bilingual instructions and `site/build.py` for shared layout, metadata, language links, sitemap and calculations. The historical table is explicitly for version 0.99.1375. Keep this separate from current release metadata. New performance claims require matching hardware, files, settings, timing endpoints and a reproducible trace.

## Assets

The application icon is the project's [reserved branding](../BlinkView/Assets/Branding/README.md). The following real photographs use [CC0 1.0](https://creativecommons.org/publicdomain/zero/1.0/). Each JPEG is the 1280-pixel rendition supplied by Wikimedia Commons. They are independent photographs, not a single burst. The demo uses CSS to frame them.

- `bird-1.jpg` — [LubosHouska](https://commons.wikimedia.org/wiki/File%3AAlcedo_Atthis_881594.jpg)
- `bird-2.jpg` — [yamatsu](https://commons.wikimedia.org/wiki/File%3A%E3%82%AB%E3%83%AF%E3%82%BB%E3%83%9F_%28%E7%BF%A1%E7%BF%A0%29_%28Common_Kingfisher%29_%28Alcedo_atthis%29_%2822744254564%29.jpg)
- `bird-3.jpg` — [Purple Athena](https://commons.wikimedia.org/wiki/File%3ACommon_Kingfisher_SD.jpg)
- `bird-4.jpg` — [AkkiDa](https://commons.wikimedia.org/wiki/File%3AKingfisherSBP.jpg)

## Video credits

[Watch the six clips](https://peterkuo.github.io/BlinkView/#videos) · [六支實速短片](https://peterkuo.github.io/BlinkView/zh-TW/#videos)

首頁短片使用閃視 0.99.1452 實錄。測具在隔離桌面以方向鍵連翻 12 張照片，再往回兩張。保留實際時間，裁去選單和視窗外圍，縮小後無聲循環播放。照片來自不同攝影作品，出處見下表。這段呈現翻圖操作，沒有用來測量每秒解碼張數。

The 3.8-second homepage loop is a separate capture of BlinkView 0.99.1452 in WPF compatibility mode. A harness on an isolated desktop sent 11 right-arrow presses, then two left-arrow presses. The recording preserves timing, including waits. Only the viewing area is shown. These are independent CC0 photographs from the list below, in order 01, 05, 03, 35, 07, 29, 33, 11, 12, 18, 17, 23. The 30 fps recording contains 114 frames. If replacing it, update the shot boundaries in `viewer.js` and verify the counter against the actual pictures.

影片以閃視 0.99.1449 在隔離桌面實際操作。中英文字幕與快捷鍵提示已嵌入，沒有快轉或剪掉等待。第 4 支從單張模式開始，開啟平滑捲動。第 5 支是為示範製作的《飛羽手記》。第 6 支已預先設定 Everything 的 Ctrl+Q，開圖後瀏覽同資料夾的檔案。漫畫、照片及品牌素材各依原授權使用。

These silent recordings show BlinkView 0.99.1449 at real speed. A test harness sent commands on an isolated Windows desktop and captured the application in WPF compatibility mode. Each clip keeps the elapsed time between actions, including waits. The videos illustrate workflows. Capture overhead, the test harness and repeating frames between samples affect timing. The clips are unsuitable for benchmarking.

- Clips 01–03 show quick review, the 36-photo grid and pinned comparison. The photos come from different shoots. Comparison uses photos 01, 20, 04 and 07 from the list below.
- Clip 04 and its thumbnail show [Pepper&Carrot, Episode 1, Potion of Flight](https://www.peppercarrot.com/en/webcomic-sources/ep01_Potion-of-Flight__files.html) © David Revoy, [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/). Art, story and creation by David Revoy. English proofreading by Amireeti and Alex Gryson. Three English pages are shown at different scales, cropped by the viewport and preview framing, with separate demonstration captions. Hereva lead maintainer Craig Maloney. Writers Craig Maloney, Nicolas Artance, Scribblemaniac and Valvin. Correctors Alex Gryson, CGand, Hali, Marno van der Maas, Moini and Willem Sonke.
- Clip 05 uses a six-page sample PDF, *Wingbeats*, with photos 12, 11, 01, 17, 07 and 18.
- Clip 06 uses Everything 1.5.0.1424b with a sample file list. The test invokes the Custom Open 1 command bound to Ctrl+Q, opening the selected file in BlinkView through the capture harness. Navigation then follows the folder, showing 04, 07, 20 and 07.

The clips and preview stills retain the original photo and comic credits. The photographs below are [CC0](https://creativecommons.org/publicdomain/zero/1.0/).

No. | Photo | Photographer
--- | --- | ---
01 | [Kingfisher](https://commons.wikimedia.org/wiki/File%3AAlcedo_Atthis_881594.jpg) | LubosHouska
02 | [Kea](https://www.inaturalist.org/photos/172959642) | Carey_Knox_Southern_Scales
03 | [Hoatzin](https://www.inaturalist.org/photos/335722262) | Philipp Hoenle
04 | [Kingfisher](https://commons.wikimedia.org/wiki/File%3ACommon_Kingfisher_SD.jpg) | Purple Athena
05 | [Zarudny's Sparrow](https://www.inaturalist.org/photos/338957723) | James Eaton
06 | [Bohemian Waxwing](https://www.inaturalist.org/photos/179283618) | Thompson Hyggen
07 | [Kingfisher](https://commons.wikimedia.org/wiki/File%3AKingfisherSBP.jpg) | AkkiDa
08 | [Tuamotu Sandpiper](https://www.inaturalist.org/photos/395655230) | James Eaton
09 | [Osprey](https://www.inaturalist.org/photos/307162871) | Jasper Shide
10 | [Blue Bird-of-Paradise](https://www.inaturalist.org/photos/474206316) | Dustin Chen
11 | [Short-eared Owl](https://www.inaturalist.org/photos/370171323) | Adam Jackson
12 | [Antarctic Shag](https://www.inaturalist.org/photos/291747195) | Eduardo Simioni
13 | [Anna's Hummingbird](https://www.inaturalist.org/photos/599945280) | Dario Taraborelli
14 | [Henderson Island Crake](https://www.inaturalist.org/photos/395654815) | James Eaton
15 | [Flame Bowerbird](https://www.inaturalist.org/photos/474296142) | Dustin Chen
16 | [Mountain Hawk-Eagle](https://www.inaturalist.org/photos/182186101) | Лариса Артемьева
17 | [Black-crowned Night Heron](https://www.inaturalist.org/photos/750238213) | jubileej
18 | [Scarlet Ibis](https://www.inaturalist.org/photos/106850987) | Paulo Caseirito
19 | [Barred Owl](https://www.inaturalist.org/photos/343509678) | David Bird
20 | [Kingfisher](https://commons.wikimedia.org/wiki/File%3A%E3%82%AB%E3%83%AF%E3%82%BB%E3%83%9F_%28%E7%BF%A1%E7%BF%A0%29_%28Common_Kingfisher%29_%28Alcedo_atthis%29_%2822744254564%29.jpg) | yamatsu
21 | [Henderson Fruit Dove](https://www.inaturalist.org/photos/395654956) | James Eaton
22 | [Saddle-billed Stork](https://www.inaturalist.org/photos/102612650) | Tero Linjama
23 | [Red-legged Honeycreeper](https://www.inaturalist.org/photos/353782248) | Adam Jackson
24 | [Polynesian Ground Dove](https://www.inaturalist.org/photos/395654879) | James Eaton
25 | [Costa's Hummingbird](https://www.inaturalist.org/photos/637768563) | Adam Jackson
26 | [Ultramarine Lorikeet](https://www.inaturalist.org/photos/395655070) | James Eaton
27 | [Udzungwa Forest Partridge](https://www.inaturalist.org/photos/614443540) | Heinrich Human
28 | [Northern Fish-Owl](https://www.inaturalist.org/photos/351047218) | James Eaton
29 | [Rough-legged Hawk](https://www.inaturalist.org/photos/56411257) | Kent P. McFarland
30 | [Bell's Vireo](https://www.inaturalist.org/photos/164231514) | Kent P. McFarland
31 | [Greater Prairie-Chicken](https://www.inaturalist.org/photos/362740742) | Adam Jackson
32 | [Ruby-throated Hummingbird](https://www.inaturalist.org/photos/76330558) | David Bird
33 | [Western Red-tailed Hawk](https://www.inaturalist.org/photos/319785046) | Claude Lyneis
34 | [Downy Woodpecker](https://www.inaturalist.org/photos/635214136) | joy4birds
35 | [White-throated Swift](https://www.inaturalist.org/photos/481377938) | Adam Jackson
36 | [Cedar Waxwing](https://www.inaturalist.org/photos/266918153) | Vicki Miller
