"""Offline regression checks for the two Portable download buttons."""
import hashlib
import io
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

import update_readme_download as buttons


def fixture(tag, beta=True):
    base = f"{buttons.RELEASES}/download/{tag}/"
    name = f"BlinkView-{tag}-win64-public-portable.zip"
    data = b"PK\x03\x04" + b"x" * 1572860
    digest = hashlib.sha256(data).hexdigest()
    blobs = {base + name: data, base + "SHA256SUMS.txt": f"{digest.upper()}  {name}\r\n".encode()}
    assets = [{"name": url.split("/")[-1], "state": "uploaded", "size": len(blob),
               "browser_download_url": url, "digest": "sha256:" + hashlib.sha256(blob).hexdigest()}
              for url, blob in blobs.items()]
    return dict(tag_name=tag, prerelease=beta, draft=False, published_at="2026-01-01", assets=assets), blobs


class Buttons(unittest.TestCase):
    def setUp(self):
        work = tempfile.TemporaryDirectory()
        self.addCleanup(work.cleanup)
        self.root = Path(work.name)
        self.paths = [self.root / name for name in ("README.md", "README.zh-TW.md")]
        for path, nl in zip(self.paths, ("\n", "\r\n")):
            path.write_bytes(nl.join(["# Test", buttons.START, "old", buttons.END, "Body"]).encode())
        self.release, self.blobs = fixture("v1.0.10")
        mock = patch.object(buttons, "anonymous", side_effect=lambda url: io.BytesIO(self.blobs[url]))
        mock.start()
        self.addCleanup(mock.stop)

    def reject(self):
        before = [p.read_bytes() for p in self.paths]
        with self.assertRaises(ValueError):
            buttons.update(self.root, self.release)
        self.assertEqual(before, [p.read_bytes() for p in self.paths])

    def test_release_order(self):
        older = fixture("v1.0.9", False)[0]
        newer = fixture("v1.1.0")[0]
        releases = [older, self.release, dict(newer, draft=True), dict(newer, published_at=None)]
        self.assertIs(buttons.newest(releases, "v1.0.9"), self.release)
        with self.assertRaises(ValueError):
            buttons.newest(releases, "v1.1.0")

    def test_bilingual_and_repeat(self):
        buttons.update(self.root, self.release)
        buttons.update(self.root, self.release, check=True)
        for path, label, nl in zip(self.paths, ("Public Beta", "公開測試版"), ("\n", "\r\n")):
            text = path.read_bytes().decode()
            self.assertIn(f"/v1.0.10/BlinkView-v1.0.10-win64-public-portable.zip)", text)
            self.assertIn(f"v1.0.10 {label}", text)
            self.assertIn("1.5 MiB", text)
            self.assertTrue(text.endswith(buttons.END + nl + "Body"))
        self.release, self.blobs = fixture("v1.1.0", False)
        buttons.update(self.root, self.release)
        for path in self.paths:
            text = path.read_text(encoding="utf-8")
            self.assertIn("/tag/v1.1.0", text)
            self.assertNotRegex(text, "1[.]0[.]10|Public Beta|公開測試版")
        self.release, self.blobs = fixture("v1.0.9")
        self.reject()

    def test_missing_or_duplicate_zip(self):
        item = self.release["assets"].pop(0)
        self.reject()
        self.release["assets"].extend([item, item])
        self.reject()

    def test_wrong_download(self):
        item = self.release["assets"][0]
        for changes in (dict(state="new"), dict(size=42), dict(digest="sha256:bad"),
                        dict(browser_download_url="https://example.invalid/other")):
            with patch.dict(item, changes):
                self.reject()
        self.blobs[item["browser_download_url"]] = b"PK\x03\x04" + b"y" * (item["size"] - 4)
        self.reject()

    def test_missing_second_marker(self):
        self.paths[1].write_bytes(buttons.START.encode())
        self.reject()


if __name__ == "__main__":
    unittest.main()
