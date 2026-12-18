"""Verify the public Portable as a visitor before updating both README files."""
import argparse
import hashlib
import json
import re
from pathlib import Path
from urllib.request import Request, urlopen

REPO = "peterkuo/BlinkView"
RELEASES = f"https://github.com/{REPO}/releases"
API = f"https://api.github.com/repos/{REPO}/releases?per_page=100"
START, END = "<!-- portable:start -->", "<!-- portable:end -->"
TAG = r"v[0-9]+\.[0-9]+\.[0-9]+"


def version(tag):
    if not re.fullmatch(TAG, tag):
        raise ValueError(f"Unexpected version tag: {tag}")
    return tuple(map(int, tag[1:].split(".")))


def newest(releases, published_tag=""):
    # Include Public Beta. GitHub's /latest endpoint excludes prereleases.
    candidates = [r for r in releases if not r["draft"] and r["published_at"]
                  and re.fullmatch(TAG, r["tag_name"])]
    release = max(candidates, key=lambda r: version(r["tag_name"]))
    if published_tag and version(published_tag) > version(release["tag_name"]):
        raise ValueError("The new release is not visible to anonymous visitors yet")
    return release


def anonymous(url):
    return urlopen(Request(url, headers={"User-Agent": "BlinkView-Download-Check"}), timeout=45)


def verify(release):
    tag = release["tag_name"]
    name = f"BlinkView-{tag}-win64-public-portable.zip"
    base = f"{RELEASES}/download/{tag}/"

    def asset(filename):
        item, = [a for a in release["assets"] if a["name"] == filename]
        if item["state"] != "uploaded" or item["browser_download_url"] != base + filename:
            raise ValueError(f"Unexpected release asset: {filename}")
        return item

    portable = asset(name)
    sums = asset("SHA256SUMS.txt")
    with anonymous(sums["browser_download_url"]) as response:
        checksum_file = response.read()
    expected, = re.findall(rb"^([0-9a-fA-F]{64})  " + re.escape(name.encode()) + rb"\r?$",
                           checksum_file, re.MULTILINE)
    sha = hashlib.sha256()
    size = 0
    with anonymous(portable["browser_download_url"]) as response:
        while chunk := response.read(1024 * 1024):
            if size == 0 and not chunk.startswith(b"PK\x03\x04"):
                raise ValueError("The download is not a ZIP")
            sha.update(chunk)
            size += len(chunk)
    if not size or size != portable["size"] or sha.hexdigest() != expected.decode().lower():
        raise ValueError("Portable size or checksum mismatch")
    if portable.get("digest") and portable["digest"] != "sha256:" + sha.hexdigest():
        raise ValueError("GitHub asset digest mismatch")
    print(f"Verified {name}, {size} bytes, SHA-256 {sha.hexdigest()}")
    return portable["browser_download_url"], size, sums["browser_download_url"]


def update(root, release, check=False):
    tag = release["tag_name"]
    current = version(tag)
    url, size, checksums = verify(release)
    changes = {}
    for filename, lang, label, beta in (
        ("README.md", "en", "Download BlinkView for Windows x64 (Portable ZIP)", "Public Beta"),
        ("README.zh-TW.md", "zh-TW", "下載閃視 Windows 64 位元免安裝版 ZIP", "公開測試版"),
    ):
        path = root / filename
        original = path.read_bytes()
        text = original.decode("utf-8")
        if text.count(START) != 1 or text.count(END) != 1 or text.index(END) < text.index(START):
            raise ValueError(f"Invalid download markers in {filename}")
        before, middle = text.split(START)
        old, after = middle.split(END)
        previous = re.search(r"/releases/download/(" + TAG + r")/", old)
        if previous and version(previous[1]) > current:
            raise ValueError("A newer Portable is already linked")
        status = " " + beta if release["prerelease"] else ""
        block = (f"\n\n[![{label}](docs/download-{lang}.svg)]({url})\n\n"
                 f"**[{tag}{status}][release]** · Windows x64 · ZIP · {size / 1048576:.1f} MiB · "
                 f"[SHA-256]({checksums})\n\n[release]: {RELEASES}/tag/{tag}\n\n")
        if "\r\n" in before:
            block = block.replace("\n", "\r\n")
        new = (before + START + block + END + after).encode("utf-8")
        if new != original:
            changes[path] = new
    if check and changes:
        raise ValueError("Stale download links: " + ", ".join(p.name for p in changes))
    for path, data in changes.items():
        path.write_bytes(data)
        print("Updated", path.name)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--published-tag", default="")
    parser.add_argument("--check", action="store_true", help="Check the links without editing files")
    args = parser.parse_args()
    with anonymous(API) as response:
        selected = newest(json.load(response), args.published_tag)
    update(Path(__file__).resolve().parents[1], selected, args.check)
