# BlinkView product site

[English](https://peterkuo.github.io/BlinkView/) · [繁體中文](https://peterkuo.github.io/BlinkView/zh-TW/) · [Sitemap](https://peterkuo.github.io/BlinkView/sitemap.xml)

These pages document the Windows desktop viewer. The four-photo illustration runs locally in the browser, with no image uploads or analytics. It demonstrates choices, magnification and marking with sample photos. It measures no application performance.

## Preview from the repository root

Use Python 3.10+ with an unused destination. Only serve the generated files.

```sh
python -B site/build.py tmp/preview/BlinkView
python -B site/check.py tmp/preview/BlinkView
node --check site/assets/viewer.js
python -m http.server 8000 --bind 127.0.0.1 --directory tmp/preview
```

Open [the English page](http://127.0.0.1:8000/BlinkView/) or [the Traditional Chinese page](http://127.0.0.1:8000/BlinkView/zh-TW/). Pick a shot, switch thumbnails, inspect detail and return. Check each guide at large and small viewport widths.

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
