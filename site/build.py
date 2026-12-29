"""Build BlinkView's bilingual documentation site into a new, isolated directory."""
import argparse
import csv
import json
import os
import re
import shutil
from decimal import Decimal, ROUND_HALF_UP
from html import escape
from pathlib import Path
from statistics import median
from xml.etree import ElementTree as ET

from guides import GUIDES

ROOT = Path(__file__).resolve().parents[1]
SITE = "https://peterkuo.github.io/BlinkView/"
STORE = "https://apps.microsoft.com/detail/9p1bl5lctqqz"
REPO = "https://github.com/peterkuo/BlinkView"
DOCS = REPO + "/blob/main/docs/"
TRACE = "adaptive-1375-steps.csv"
ASSETS = ["style.css", "viewer.js", "bird-1.jpg", "bird-2.jpg", "bird-3.jpg", "bird-4.jpg"]
ASSETS.extend(["demos/flip.mp4", "demos/flip.webp"])
CLIPS = [
    ("01-flight", "0:16", ("Fast browsing", "高速連翻"),
     ("Go back three shots to catch two birds in flight.", "翻過頭了？倒回三張，找出兩隻鳥一起飛的瞬間。")),
    ("02-owl", "0:16", ("From 36 shots to one", "從 36 格看單張"),
     ("Check the owl’s eye at 100%, then return to the same spot.", "放大到原尺寸檢查眼神，再回到剛才那一格。")),
    ("03-compare", "0:20", ("Side-by-side comparison", "固定照片比較"),
     ("Keep one photo on the left while you browse on the right.", "左邊留著最喜歡的照片，右邊繼續挑。")),
    ("04-comic", "0:26", ("Continuous scrolling", "漫畫連續捲動"),
     ("Fit a comic to the window width and scroll across pages.", "按 A 適合頁寬，捲過頁尾就接著看下一頁。")),
    ("05-pdf", "0:21", ("PDF text search", "PDF 原文搜尋"),
     ("Find “Kingfisher” and jump between highlighted pages.", "找出 Kingfisher，收起搜尋框後用 F3 繼續找。")),
    ("06-everything", "0:21", ("Open from Everything", "從 Everything 開圖"),
     ("Use your Ctrl+Q shortcut, then browse nearby photos.", "設好快捷鍵後，按 Ctrl+Q 開圖，左右翻同資料夾的照片。")),
]
ASSETS.extend(f"demos/{key}.{ext}" for key, *_ in CLIPS for ext in ("mp4", "webp"))
# Only the original Pages deployment should prove ownership for these accounts.
VERIFICATION = {
    "google09c9fb975b26190f.html": "0ab8e66642ca3e415f164c7aaa2cb8983b4a9f512651eb3a312ace3f7e975e72",
    "BingSiteAuth.xml": "db09637647ec679b528c1682460be3ceab3f9f36bd4d3ff638f97c966302f2be",
} if os.environ.get("GITHUB_REPOSITORY") == "peterkuo/BlinkView" else {}
ASSETS.extend(VERIFICATION)
PHOTOS = [
    ("LubosHouska", "Alcedo_Atthis_881594.jpg", "Kingfisher looking up", "仰頭的翠鳥"),
    ("Purple Athena", "Common_Kingfisher_SD.jpg", "Kingfisher looking down", "低頭的翠鳥"),
    ("yamatsu", "カワセミ_(翡翠)_(Common_Kingfisher)_(Alcedo_atthis)_(22744254564).jpg", "Kingfisher above the water", "水面枝頭上的翠鳥"),
    ("AkkiDa", "KingfisherSBP.jpg", "Kingfisher with a red bill", "紅嘴的翡翠"),
]
LABELS = {
    "": ("Home", "首頁"),
    "photo-culling": ("Photo culling", "連拍挑片"),
    "raw": ("RAW focus", "RAW 判焦"),
    "benchmarks": ("Speed tests", "速度實測"),
    "comics": ("Comics & PDF", "漫畫與 PDF"),
}
LANGS = ("en", "zh-TW")


def portable():
    # Keep Pages and both green GitHub buttons on the same verified release,
    # even for pre-releases excluded from GitHub's releases/latest endpoint.
    choices = []
    for name in ("README.md", "README.zh-TW.md"):
        s = (ROOT / name).read_text(encoding="utf-8")
        block, = re.findall(r"<!-- portable:start -->(.*?)<!-- portable:end -->", s, re.S)
        tag, = re.findall(r"/releases/tag/(v\d+\.\d+\.\d+)", block)
        url = f"{REPO}/releases/download/{tag}/"
        zip_url = url + f"BlinkView-{tag}-win64-public-portable.zip"
        sums = url + "SHA256SUMS.txt"
        size, = re.findall(r"ZIP · (\d+\.\d MiB)", block)
        if f"]({zip_url})" not in block or f"[SHA-256]({sums})" not in block:
            raise ValueError("Unexpected Portable or checksum URL in " + name)
        choices.append((tag, size, zip_url, sums, "Public Beta" in block or "公開測試版" in block))
    if choices[0] != choices[1]:
        raise ValueError("Inconsistent English and Traditional Chinese release buttons")
    return choices[0]


def route(lang, path):
    return ("" if lang == "en" else "zh-TW/") + (path + "/" if path else "")


def figures():
    with (ROOT / "docs/measurements" / TRACE).open(encoding="utf-8-sig", newline="") as file:
        data = [r for r in csv.DictReader(file) if r["scene"] == "Photo"]
    groups = [
        [r for r in data if r["action"] == "open"],
        [r for r in data if r["action"] == "forward" and r["step"] == "1"],
        [r for r in data if r["action"] == "forward" and r["step"] != "1"],
        [r for r in data if r["action"] == "back"],
        [r for r in data if r["action"] == "compare"],
    ]
    if list(map(len, groups)) != [5, 5, 90, 40, 30] or len(data) != 170:
        raise ValueError("Unexpected historical sample")
    def ms(value):
        return value.quantize(Decimal("0.01"), rounding=ROUND_HALF_UP)
    for group in groups:
        times = [Decimal(r["ms"]) for r in group]
        yield len(group), sum(int(r["ready"]) for r in group), ms(median(times)), ms(max(times))


def recordings(base, t):
    cards = []
    for key, length, title, summary in CLIPS:
        src = f"{base}demos/{key}"
        cards.append(f"""<a class="clip" href="{src}.mp4">
          <span class="still"><img src="{src}.webp" alt="" width="544" height="306" loading="lazy" decoding="async" fetchpriority="low">
          <span class="runtime">{length}</span></span>
          <h3>{t(*title)}</h3><p>{t(*summary)}</p></a>""")
    return f"""<section class="wrap films" id="videos" aria-labelledby="videos-heading">
      <h2 id="videos-heading">{t("See BlinkView in action", "閃視操作實錄")}</h2>
      <p>{t("Six real-time demos, each under 30 seconds. English and Chinese captions, no audio.",
            "六支實速短片，每支不到 30 秒。繁中與英文雙語字幕，無聲播放。")}</p>
      <div class="clips">{''.join(cards)}</div>
      <p class="film-notes">{t("Recorded in BlinkView 0.99.1449", "錄製版本 0.99.1449")} ·
      <a href="{REPO}/blob/main/site/README.md#video-credits">{t("Footage and credits", "錄影說明與素材來源")}</a></p>
      <dialog id="player" aria-labelledby="clip-title">
        <div class="player-bar"><strong id="clip-title"></strong>
        <a class="open-file" target="_blank" rel="noopener" aria-label="{t("Open MP4 in a new tab","另開分頁播放 MP4")}">MP4 ↗</a>
        <button type="button" aria-label="{t("Close video","關閉影片")}" autofocus>×</button></div>
        <div class="screen"><video controls playsinline muted preload="none" aria-labelledby="clip-title"></video></div>
      </dialog>
    </section>"""


def page(lang, slug, info):
    zh = lang == "zh-TW"
    def t(en, tw):
        return tw if zh else en
    def label(key):
        return t(*LABELS[key])
    path = route(lang, slug)
    base = "../" * path.count("/") or "./"
    def href(key):
        return base + route(lang, key)
    def nav(key):
        current = ' aria-current="page"' if key == slug else ""
        return f'<a href="{href(key)}"{current}>{label(key)}</a>'
    def rawlink(url, text):
        return f'<a href="{url}">{text}</a>'
    alt = t("zh-TW", "en")
    here = SITE + path
    tag, size, zip_url, sums, beta = info
    release = REPO + "/releases/tag/" + tag
    story = DOCS + t("STORY.md", "STORY.zh-TW.md")
    state = t("Public Beta", "公開測試版") if beta else t("Release", "正式版")
    brand = f'<a class="brand" href="{href("")}"><img src="{base}BlinkView.ico" width="36" height="36" alt="">BlinkView</a>'
    down = '<svg width="21" height="21" viewBox="0 0 24 24" aria-hidden="true"><path d="M12 3v12m-5-5 5 5 5-5M4 16v4h16v-4" stroke="currentColor" fill="none" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"/></svg>'
    store_url = STORE + "?hl=" + t("en-US", "zh-TW")
    bag = '<svg width="22" height="22" viewBox="0 0 24 24" aria-hidden="true" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linejoin="round" stroke-linecap="round"><path d="M4 7h16l1 14H3L4 7ZM8 9V6a4 4 0 0 1 8 0v3M12 11v6m-3-3 3 3 3-3"/></svg>'
    store_button = f'<a class="cta" href="{store_url}">{bag}{t("Get it on Microsoft Store", "從 Microsoft Store 免費下載")}</a>'
    zip_button = f'<a class="portable" href="{zip_url}">{down}{t("Download portable ZIP", "下載免安裝版 ZIP")}</a>'
    release_info = f'<a href="{release}">{tag} {state}</a> · {size}'
    footer = f"""<footer><div class="wrap bottom">{brand}
      <div><a href="{story}">{t("The story", "開發故事")}</a><a href="{REPO}/issues">{t("Report a bug", "回報問題")}</a>
      <a href="{REPO}/blob/main/LICENSE">{t("License", "授權")}</a>
      <a href="{base}privacy/#{t("en","zh")}">{t("Store privacy policy", "商店版隱私權政策")}</a>
      <a href="{href("")}#credits">{t("Photo credits", "照片來源")}</a></div>
      <small>© TaiOne · {t("Made in Taiwan", "臺灣製作")}</small></div></footer>"""
    header = f"""<header class="wrap">{brand}
      <nav aria-label="{t("Guides","使用指南")}">{''.join(nav(k) for k in LABELS if k)}</nav>
      <div class="tools"><a lang="{alt}" hreflang="{alt}" href="{base + route(alt, slug)}">{t("繁體中文", "English")}</a>
      <a class="git" href="{REPO}">GitHub <span aria-hidden="true">↗</span></a></div></header>"""
    install = f"""<section class="install wrap" id="download">
      <p class="eyebrow">WINDOWS x64 &nbsp; / &nbsp; .NET FRAMEWORK 4.8</p>
      <h2>{t("Get BlinkView for Windows", "下載 Windows 版閃視")}</h2>
      <p>{t("Free and open source · 18 languages", "免費開源 · 支援 18 種語言")}</p>
      <div class="editions"><div>
      <h3>Microsoft Store</h3>
      <p>{t("Look for BlinkView by TaiOne in the Microsoft Store. Install it for free and let the Store handle updates.", "在 Microsoft Store 找到 BlinkView，確認發行者是 TaiOne，就能免費安裝。後續更新交給商店自動處理。")}</p>
      {store_button}
      <p>{t("The Store and portable editions keep their settings separate.", "商店版與免安裝版各自保留設定。")} <a href="{base}privacy/#{t("en","zh")}">{t("Store privacy policy", "商店版隱私權政策")}</a></p>
      </div><div>
      <h3>{t("Portable ZIP", "免安裝版 ZIP")}</h3>
      <p>{t("Extract the entire ZIP to a writable folder. Run", "把 ZIP 完整解壓縮到可寫入的資料夾，執行")} <code>BlinkView&#92;BlinkView.exe</code>{t(" and drop in a folder. Press", "，拖入照片資料夾。按")} <kbd>F1</kbd> {t("for shortcuts.", "看快捷鍵。")}</p>
      {zip_button}
      <div class="version">{release_info}</div>
      <p>{t("This portable beta is unsigned. " if beta else "", "免安裝測試版未簽章。" if beta else "")}{t("Verify the ZIP with the", "下載後先核對 ZIP 的")} <a href="{sums}">SHA-256</a>{t(" checksum. Try file operations on copies first.", "。第一次測試檔案操作請用副本。")}</p>
      </div></div>
      <details><summary>{t("File formats and optional components","支援格式與選用元件")}</summary>
      <p>{t("All six official plug-ins, FlashRaw GPU/AVX2 RAW acceleration (NVIDIA, AMD and Intel), built-in BSD libwebp (static & animated WebP) and BSD libavif+dav1d (8/10/12-bit AVIF) are included out of the box. JPEG XL works via Windows 11 WIC or optional FFmpeg. Some HEIC files require Microsoft Store HEIF/HEVC extensions. OpenCC and fallback LibRaw paths require Visual C++ x64.", "內含六個官方外掛、FlashRaw 全顯卡 GPU／AVX2 RAW 加速（NVIDIA／AMD／Intel 免 CUDA）、原生 BSD libwebp（靜態與動畫 WebP）與 BSD libavif+dav1d（8/10/12-bit AVIF）開箱即用；支援 JPEG XL（Windows 11 WIC 或選用 FFmpeg）。部分 HEIC 需要 Microsoft Store 的 HEIF／HEVC 擴充，OpenCC 與備援 LibRaw 需要 Visual C++ x64。")}</p></details>
      </section>"""
    if not slug:
        title = t("BlinkView — Fast Windows Image Viewer & Free RAW Photo Culling", "閃視 BlinkView｜Windows 高速看圖軟體與免費 RAW 挑片工具")
        desc = t("Get BlinkView free from the Microsoft Store or download the portable ZIP for Windows x64. Flip through photos, compare up to 36 shots, check RAW focus and read comics and PDFs.", "從 Microsoft Store 免費下載閃視 BlinkView，或選用 Windows x64 免安裝版。按住方向鍵連翻，最多 36 張並排比較、同步放大、RAW 判焦和鍵盤評星，也能讀漫畫與 PDF。")
        shots = "".join(f"""<button type="button" data-shot="{n}" aria-label="{t(en,tw)}" aria-pressed="{str(n==1).lower()}">
            <img src="{base}bird-{j}.jpg" alt="" width="116" height="66"></button>"""
            for n,(j,(_,__,en,tw)) in enumerate(zip((1,3,2,4),PHOTOS),1))
        credits = " · ".join(rawlink("https://commons.wikimedia.org/wiki/File:" + source, author) for author,source,_,_ in PHOTOS)
        teaser = [
            ("photo-culling", "X &nbsp; Z", t("Compare up to 36 photos","一次比較最多 36 張"), t("Check one shot up close, then go straight back to the same spot and zoom in the grid.", "進單張看表情，再回到多圖，剛才比到哪一排、放多大都還記得。")),
            ("raw", "1 &nbsp; A", t("Is the eye in focus?","眼睛有沒有對到焦？"), t("Know when you’re looking at the camera preview and when the RAW has finished decoding.", "看懂相機預覽和 RAW 完整解碼的差別，再用原尺寸確認眼神。")),
            ("benchmarks", "← &nbsp; →", t("Turn back a frame","突然想看上一張"), t("See how preloading handles a change of direction and what our timings actually measure.", "好照片往往多按了一下才發現。看看回翻的等待怎麼量，什麼時候還是得等。")),
        ]
        guides = "".join(f'<a href="{href(k)}"><span class="keys">{keys}</span><h3>{h}</h3><p>{p}</p><b>{label(k)} <span aria-hidden="true">↗</span></b></a>' for k,keys,h,p in teaser)
        body = f"""<div class="wrap hero"><div class="headline">
          <p class="eyebrow"><span class="dot"></span>{t("Windows image viewer", "Windows 高速看圖軟體")}</p>
          <h1>{t("Flip through photos<br> <em>like watching a video.</em>", "翻頁快到<br><em>像在看影片。</em>")}</h1>
          </div>
          <figure class="reel">
            <video id="flip" width="768" height="426" muted playsinline loop preload="none"
              poster="{base}demos/flip.webp" data-src="{base}demos/flip.mp4"
              aria-label="{t("BlinkView flips through 12 bird photos, then goes back two shots to a pair in flight.", "閃視連翻 12 張鳥類照片，再倒回兩張，停在雙鳥飛翔的畫面。")}"></video>
            <figcaption><span class="speed">1×</span> {t("Real-time capture", "實速連翻")}
              <span class="track" aria-hidden="true"></span><span id="position" aria-hidden="true">01 / 12</span>
              <button type="button" id="toggle-flip" hidden aria-controls="flip"
                data-play="{t("Play preview", "播放短片")}" data-pause="{t("Pause preview", "暫停短片")}"></button>
              <noscript><a href="{base}demos/flip.mp4">{t("Play", "播放")} ▶</a></noscript>
            </figcaption>
          </figure>
          <div class="pitch">
          <p class="lead">{t("Hold <kbd>→</kbd> to fly through a folder.<br>Let go when a photo catches your eye.", "按住 <kbd>→</kbd>，讓照片一張張飛過。<br>放開，慢慢欣賞你喜歡的那一張。")}</p>
          <div class="download">{store_button}
          <p class="terms">{t("Free · Published by TaiOne · Automatic Store updates", "發行者 TaiOne · 由 Microsoft Store 自動更新")}</p>
          <div class="version">{zip_button}<span>{release_info}</span></div></div>
          <div class="shortcuts"><a class="safe" href="#download">{t("Installation options", "安裝方式與檔案驗證")} ↓</a>
          <a class="safe" href="#videos">▶ {t("Watch 6 demos", "看 6 支操作短片")}</a></div>
          </div></div>
          <aside class="wrap story"><div><p class="eyebrow">TAIONE &nbsp; / &nbsp; {t("FROM THE AUTHOR","作者的話")}</p>
          <h2>{t("You paid for the hardware.<br>Why wait for the next photo?", "都花錢買硬體了，<br>看張照片還要等？")}</h2></div>
          <div><p>{t("While you’re looking at shot 20, BlinkView can get 21 ready and keep 19 nearby. It adjusts to how you browse and how much memory is available.", "你在看第 20 張的時候，電腦就可以先準備第 21 張，順便把第 19 張留著。閃視會依翻圖方向、速度和可用記憶體調整預載。")}</p>
          <a href="{story}">{t("I used AI to build a viewer that doesn’t need it.", "我用 AI 寫了一套沒用到 AI 的看圖軟體。")} ↗</a></div></aside>
          <div class="paper"><section class="wrap quick"><h2>{t("One burst. Three decisions.", "從一整排連拍，挑到最後一張。")}</h2>
          <div class="columns">{guides}</div></section>
          <div class="wrap extra"><a href="{href("comics")}">{t("Reading comics or PDFs? Scroll continuously, sharpen manga bubbles with GPU Line Rebuild, search text, or add notes to PDFs.", "也用電腦讀漫畫、看 PDF？支援連續捲動、GPU 漫畫線條重建超清、原文搜尋，還能直接在 PDF 塗鴉與加字。")} →</a></div></div>
          <section class="wrap picking"><div>
          <p class="eyebrow">{t("Try it here", "試試挑片")}</p>
          <h2>{t("Which shot would you keep?", "這四張，你會留哪張？")}</h2>
          <p class="lead">{t("Pick a thumbnail. Click the photo for a closer look, then tick your favorite.", "點縮圖換照片，點大圖看細節，再打勾選出你喜歡的那張。")}</p></div>
          <figure id="demo" aria-label="{t("Picking demonstration", "挑片示意")}">
          <template>
          <div class="viewer"><div class="bar"><span>BLINKVIEW &nbsp; / &nbsp; {t("PICKING DEMO", "挑片示意")}</span><span id="index" aria-live="polite">01 / 04</span></div>
          <div class="stage"><button type="button" id="zoom" aria-label="{t("Inspect detail", "放大看細節")}" aria-pressed="false"><img width="1280" height="720" id="main-photo" src="{base}bird-1.jpg" alt="{t(*PHOTOS[0][2:])}"><span class="loupe" aria-hidden="true">＋</span></button>
          <button type="button" id="pick" aria-pressed="false" aria-label="{t("Pick this photo", "勾選這張照片")}"><svg viewBox="0 0 24 24" width="22" height="22" aria-hidden="true"><path d="m5 12 5 5 9-10" fill="none" stroke="currentColor" stroke-width="2.6" stroke-linecap="round" stroke-linejoin="round"/></svg></button></div>
          <div class="strip">{shots}</div></div>
          </template>
          <noscript><img src="{base}bird-1.jpg" loading="lazy" alt="{t(*PHOTOS[0][2:])}">
          <p>{t("Enable JavaScript to try the photo picker.", "開啟 JavaScript 即可試用挑片示意。")}</p></noscript>
          </figure></section>
          {recordings(base, t)}
          {install}
          <p class="wrap credits" id="credits">{t("Demo only. Four separate photographs on Wikimedia Commons", "挑片操作示意，採用四張不同的實拍作品。照片來自維基共享資源")} (<a href="https://creativecommons.org/publicdomain/zero/1.0/">CC0</a>) · {credits}</p>"""
    else:
        if slug == "benchmarks":
            title, desc, heading, lead, sections = benchmark(t, base)
        else:
            title, desc, heading, lead, sections = GUIDES[slug][lang]
        title = title + t(" | BlinkView", "｜閃視 BlinkView")
        rows = "".join(f'<section><span class="num">{i:02}</span><div><h2>{escape(h)}</h2>{p}</div></section>' for i,(h,p) in enumerate(sections,1))
        related = "".join(nav(k) for k in LABELS if k != slug)
        body = f"""<div class="wrap intro"><a href="{href("")}">← BlinkView</a>
          <p class="eyebrow">{label(slug)}</p><h1>{escape(heading)}</h1><p class="lead">{escape(lead)}</p></div>
          <div class="paper"><article class="wrap">{rows}<nav class="more" aria-label="{t("Further reading","延伸閱讀")}">{related}</nav></article></div>{install}"""
    alternates = "".join(f'<link rel="alternate" hreflang="{code}" href="{SITE + route(loc,slug)}">\n' for code,loc in (("en","en"),("zh-TW","zh-TW"),("x-default","en")))
    keywords = t(
        "BlinkView, fast Windows image viewer, free RAW photo culling, FlashRaw GPU RAW, portable photo viewer, side-by-side image comparison, open source, AVIF WebP JXL HEIC, comic PDF reader annotate, TaiOne",
        "閃視, BlinkView, Windows 高速看圖軟體, 免費 RAW 挑片工具, FlashRaw GPU 加速, 多圖並排比較, 免安裝看圖軟體, AVIF WebP JXL, 漫畫 PDF 閱讀與標註, 開源, TaiOne",
    )
    if not slug:
        structured = {
            "@context": "https://schema.org",
            "@type": "SoftwareApplication",
            "name": "BlinkView",
            "alternateName": "閃視",
            "applicationCategory": "MultimediaApplication",
            "operatingSystem": "Windows 10, Windows 11 (x64)",
            "softwareVersion": tag[1:],
            "url": here,
            "description": desc,
            "image": SITE + "bird-1.jpg",
            "downloadUrl": zip_url,
            "installUrl": store_url,
            "isAccessibleForFree": True,
            "license": REPO + "/blob/main/LICENSE",
            "inLanguage": ["en", "zh-TW", "zh-CN", "ja", "ko", "es", "pt", "fr", "de", "it", "ru", "tr", "ar", "hi", "bn", "id", "vi", "th"],
            "featureList": t(
                "Adaptive preloading, up to 36 side-by-side photo comparisons, FlashRaw GPU/AVX2 RAW focus checking (NVIDIA/AMD/Intel), built-in BSD WebP and AVIF decoders, JPEG XL, keyboard photo culling, Detail View with Gaussian and ghost-free motion deblur, GPU comic line-rebuild text clarity, comics and PDF reading with custom palettes/annotations/bookmarks/extract/unlock/keyless web translate, portable x64 ZIP, 18 languages, free and open source",
                "自適應預載、最多 36 張並排同步比較、FlashRaw 全顯卡 GPU／AVX2 RAW 判焦、內建 BSD WebP 與 AVIF 原生解碼、JPEG XL、鍵盤快速挑片評星、細節檢視多核自然去模糊、GPU 漫畫線條重建超清、漫畫與 PDF 閱讀／自訂配色／標註／書籤／擷取／解鎖／免金鑰網頁翻譯、免安裝 x64 單一壓縮檔、18 種語言、免費開源",
            ),
            "offers": {"@type": "Offer", "price": "0", "priceCurrency": "USD"},
            "author": {"@type": "Person", "name": "TaiOne", "url": "https://peterkuo.github.io/"},
        }
        markup = '<script type="application/ld+json">'+json.dumps(structured,ensure_ascii=False)+'</script>\n<script defer src="'+base+'viewer.js"></script>'
    else:
        article = {
            "@context": "https://schema.org",
            "@type": "TechArticle",
            "headline": heading,
            "description": desc,
            "url": here,
            "inLanguage": lang,
            "image": SITE + "bird-1.jpg",
            "author": {"@type": "Person", "name": "TaiOne", "url": "https://peterkuo.github.io/"},
            "about": {"@type": "SoftwareApplication", "name": "BlinkView", "url": SITE},
        }
        markup = '<script type="application/ld+json">'+json.dumps(article,ensure_ascii=False)+'</script>'
    return f"""<!doctype html>
<html lang="{lang}"><head>
<meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
<meta name="author" content="TaiOne">
<title>{escape(title)}</title>
<meta name="description" content="{escape(desc)}">
<meta name="keywords" content="{escape(keywords)}"><link rel="canonical" href="{here}">
{alternates}<meta property="og:site_name" content="BlinkView"><meta property="og:type" content="{'article' if slug else 'website'}">
<meta property="og:locale" content="{t('en_US','zh_TW')}"><meta property="og:locale:alternate" content="{t('zh_TW','en_US')}"><meta property="og:url" content="{here}">
<meta property="og:title" content="{escape(title)}"><meta property="og:description" content="{escape(desc)}">
<meta property="og:image" content="{SITE}bird-1.jpg"><meta property="og:image:alt" content="{t(*PHOTOS[0][2:])}">
<meta name="twitter:card" content="summary_large_image"><meta name="twitter:title" content="{escape(title)}">
<meta name="twitter:description" content="{escape(desc)}"><meta name="twitter:image" content="{SITE}bird-1.jpg"><meta name="twitter:image:alt" content="{t(*PHOTOS[0][2:])}">
<link rel="icon" href="{base}BlinkView.ico"><link rel="stylesheet" href="{base}style.css">
{markup}</head><body><a class="skip" href="#main">{t("Skip to content","直接看內容")}</a>
{header}<main id="main">{body}</main>{footer}</body></html>
"""



def benchmark(t, base):
    names = [t("Open", "開啟照片"), t("First advance", "第一次往前翻"), t("Next 18 shots", "後續連翻"), t("Reverse", "回翻"), t("Alternate", "兩張來回")]
    cols = [t("Action","操作"), t("Ready / total","已備妥／次數"), t("Median","中位數"), t("Slowest","最慢")]
    headers = "".join(f"<th scope='col'>{c}</th>" for c in cols)
    rows = "".join(f"<tr><th scope='row'>{name}</th><td>{ready} / {n}</td><td>{mid}</td><td>{slow}</td></tr>" for name, (n, ready, mid, slow) in zip(names, figures()))
    table = f"""<table><caption>{t("Historical data · BlinkView 0.99.1375 · milliseconds","歷史資料 · 閃視 0.99.1375 · 毫秒")}</caption><thead><tr>{headers}</tr></thead><tbody>{rows}</tbody></table>
        <p><a href="{base}{TRACE}" download>{t("Download the original CSV", "下載原始 CSV")}</a> · <a href="{REPO}/blob/main/site/build.py">{t("Calculation", "計算方式")}</a></p>"""
    return (
        t("Windows image viewer speed tests and preloading", "Windows 看圖速度實測與預載方法"),
        t("Why measure first open, continuous browsing and backtracking separately? Inspect BlinkView’s historical 24 MP JPEG trace and plan a fair test on your own PC.", "開第一張、連續翻圖和突然回頭，需要等多久？下載閃視 1375 版的 2,400 萬畫素 JPEG 原始量測，了解測試條件和比較方法。"),
        t("How long do you wait for the next shot?", "翻到下一張，要等多久？"),
        t("Open a folder, hold the arrow key, then go back one photo. Those three waits have different causes. Here’s how to tell them apart.", "開第一張、一路往前翻、再突然往回一張，等的時間可能差很多。把這幾段分開量，才知道快在哪裡。"),
        [
            (t("Start with the first turn", "先看第一次翻圖"),
             t("<p>In this older test, the first advance caught the viewer before its preview was ready in all five runs. For the next 18 shots per run, the preview was ready every time. That difference matters if you often open just two shots.</p><p>These are developer measurements of 0.99.1375. The public beta has changed since then. We have no comparable current ranking against other viewers.</p>",
               "<p>這份舊測試跑了五輪。第一次按下一張時，五輪都還沒備妥預覽。接下來每輪連翻 18 張，90 次都已備妥。如果你經常只開兩張照片比一下，第一個數字更有參考價值。</p><p>這是開發者當年量的 0.99.1375 資料。現在的版本已經改動許多，目前沒有同條件的新版競品排名。</p>") + table),
            (t("Where the clock stopped", "時間量到哪裡"),
             t("<p>Five runs in an already open 980 × 720 DIP window. CPU decoding, 20 synthetic 24 MP JPEGs. The OS file cache stayed intact. Each step allowed at least 245 ms, with longer pauses at the start and step ten. The timer ran from issuing the command until the test observed the correct image in WPF.</p><p>The table uses only the 170 Photo rows, grouped by action with the first advance split out. Ready means a preview was available before that action. The measurements exclude monitor scanout. They cannot establish decode throughput or performance on other hardware.</p>",
               "<p>五輪都從已開啟的 980 × 720 DIP 視窗開始，使用 CPU 解碼 20 張合成的 2,400 萬畫素 JPEG，未清空系統檔案快取。每步至少停留 245 毫秒，開圖和第十步停得較久。從送出指令計時，到測試程式在 WPF 觀察到正確圖片為止。</p><p>表格只取 CSV 內 170 筆 Photo，依動作分組，第一次順翻另計。已備妥指操作前已有預覽可用。這裡沒有量到螢幕實際呈現，不能拿來推算每秒解碼張數或其他電腦的速度。</p>")),
            (t("Try the same sequence on your PC","在你的電腦上比一輪"),
             t("<p>Use the same folder, monitor, zoom and storage device for each viewer. Record the first open, first advance, forward run, sudden stop and reversal separately. Repeat with the files already cached. For RAW, record the preview and the fully decoded view separately.</p>",
               "<p>兩套軟體使用相同資料夾、螢幕、倍率和儲存裝置，分別記錄首張、第一次翻圖、連翻、急停和回翻。等檔案進入快取後再試一次。測 RAW 時，預覽出現和原圖顯影完成要分開記。</p>") +
             f'<p><a href="{REPO}/issues">{t("Tell us where you waited", "回報卡住的那一步")}</a>{t(". Include your version, CPU, GPU, memory and image dimensions. Remove personal file paths and private photos.", "，附上版號、CPU、顯示卡、記憶體和照片尺寸。請先移除個人檔案路徑和私人照片。")}</p>'),
        ],
    )


def build(out):
    info = portable()
    out.mkdir(parents=True, exist_ok=False)
    for asset in ASSETS:
        (out / asset).parent.mkdir(exist_ok=True, parents=True)
        shutil.copyfile(ROOT / "site/assets" / asset, out / asset)
    shutil.copyfile(ROOT / "BlinkView/Assets/Branding/BlinkView.ico", out / "BlinkView.ico")
    shutil.copyfile(ROOT / "docs/measurements" / TRACE, out / TRACE)
    (out / "privacy").mkdir()
    shutil.copyfile(ROOT / "site/privacy.html", out / "privacy/index.html")
    sitemap = ET.Element("urlset", xmlns="http://www.sitemaps.org/schemas/sitemap/0.9")
    for slug in LABELS:
        for lang in LANGS:
            path = route(lang, slug)
            (out / path).mkdir(parents=True, exist_ok=True)
            (out / path / "index.html").write_text(page(lang, slug, info), encoding="utf-8")
            ET.SubElement(ET.SubElement(sitemap, "url"), "loc").text = SITE + path
    ET.SubElement(ET.SubElement(sitemap, "url"), "loc").text = SITE + "privacy/"
    ET.ElementTree(sitemap).write(out / "sitemap.xml", encoding="utf-8", xml_declaration=True)
    print("Built", len(sitemap), "pages for", info[:2], "at", out)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("destination", type=Path)
    build(parser.parse_args().destination)
