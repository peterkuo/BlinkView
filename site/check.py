"""Offline checks for site/build.py output. Run with python3 -B site/check.py OUT."""
from html.parser import HTMLParser
from hashlib import sha256
import json
from pathlib import Path
import sys
from urllib.parse import urljoin, urldefrag
import xml.etree.ElementTree as ET
from build import ASSETS, LABELS, LANGS, SITE, TRACE, VERIFICATION, portable, route


class Page(HTMLParser):
    def __init__(self, text):
        super().__init__()
        self.tags = {}
        self.feed(text)
        self.close()

    def handle_starttag(self, tag, attrs):
        self.tags.setdefault(tag, []).append(dict(attrs))

    def attrs(self, name):
        return self.tags.get(name, [])


def check(folder):
    routes = {route(lang, slug): (lang, slug) for slug in LABELS for lang in LANGS}
    assets = set(ASSETS) | {"sitemap.xml", "BlinkView.ico", TRACE}
    expected = assets | {path + "index.html" for path in routes} | {"privacy/index.html"}
    actual = {file.relative_to(folder).as_posix() for file in folder.rglob("*") if file.is_file()}
    assert expected == actual, expected ^ actual
    for name, digest in VERIFICATION.items():
        assert sha256((folder / name).read_bytes()).hexdigest() == digest, name
    sitemap = ET.parse(folder / "sitemap.xml")
    assert [n.text for n in sitemap.findall(".//{*}loc")] == [SITE + p for p in routes] + [SITE + "privacy/"]
    tag, size, zip_url, sums, beta = portable()
    policy = (folder / "privacy/index.html").read_text(encoding="utf-8")
    assert not any(s in policy.lower() for s in ("draft", "草稿", "尚未生效", "<script", "noindex"))
    privacy = Page(policy)
    assert [s["id"] for s in privacy.attrs("section")] == ["zh", "en"]
    assert len([a for a in privacy.attrs("a") if a["href"].startswith("mailto:")]) == 2
    ids = {SITE + "privacy/": ["zh", "en"]}
    targets = []
    for path, (lang, slug) in routes.items():
        text = (folder / path / "index.html").read_text(encoding="utf-8")
        doc = Page(text)
        assert len(doc.attrs("h1")) == 1 and doc.attrs("html")[0]["lang"] == lang
        url = SITE + path
        ids[url] = [v["id"] for tags in doc.tags.values() for v in tags if "id" in v]
        assert len(ids[url]) == len(set(ids[url])), url
        assert [e["href"] for e in doc.attrs("link") if e["rel"]=="canonical"] == [url]
        expected_alts = {loc: SITE + route(loc,slug) for loc in LANGS}
        expected_alts["x-default"] = expected_alts["en"]
        assert {e["hreflang"]:e["href"] for e in doc.attrs("link") if e["rel"]=="alternate"} == expected_alts
        assert [urljoin(url,e["href"]) for e in doc.attrs("a") if "hreflang" in e] == [expected_alts[next(k for k in LANGS if k!=lang)]]
        assert all("alt" in img for img in doc.attrs("img"))
        assert tag in text and size in text and sums in text
        assert [a["href"] for a in doc.attrs("a") if a.get("class")=="cta"] == [zip_url]*(1 if slug else 2)
        if not slug:
            schema = json.loads(text.split('<script type="application/ld+json">')[1].split('</script>')[0])
            assert schema["downloadUrl"] == zip_url and schema["url"] == url
            assert len([b for b in doc.attrs("button") if "data-shot" in b]) == 4
        for elements in doc.tags.values():
            for element in elements:
                for key in ("href","src"):
                    if key in element:
                        dest = urljoin(url, element[key])
                        assert dest.startswith("https://"), dest
                        if dest.startswith(SITE):
                            targets.append(urldefrag(dest))
                        else:
                            assert dest.startswith(("https://github.com/peterkuo/BlinkView", "https://commons.wikimedia.org/wiki/File:", "https://creativecommons.org/publicdomain/zero/")), dest
    for dest, section in targets:
        assert dest in ids or dest in {SITE + a for a in assets}, dest
        if section:
            assert section in ids[dest], (dest, section)
    print("Verified",len(ids),"pages,",len(targets),"local references, language pairs, sitemap and",tag)


if __name__ == "__main__":
    check(Path(sys.argv[1]))
