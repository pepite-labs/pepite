"""Unit tests of build_versions_page.py (the « Toutes les versions » page; stdlib only, no network):
python -I -m unittest discover -s installer/tests -p test_build_versions_page.py"""
import io
import json
import os
import shutil
import sys
import tempfile
import unittest
from contextlib import redirect_stderr, redirect_stdout

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, ".."))
import build_versions_page as bv  # noqa: E402

FAKE = {"0.10.2": ("2026-11-18T10:06:23Z", "1" * 64), "0.11.0": ("2026-11-28T06:30:41Z", "a" * 64),
        "0.11.3": ("2026-12-03T14:19:49Z", "b" * 64)}


def write_releases(folder, releases=FAKE, digest=True):
    """A releases folder as pages.yml fetches it (gh release view --json …, SHA256SUMS.txt), with made-up hashes."""
    os.makedirs(folder, exist_ok=True)
    for version, (published, sha) in releases.items():
        tag = "v" + version
        exe = "Pepite-%s-installation.exe" % version
        assets = [{"name": exe, "digest": "sha256:" + sha if digest else None, "size": 1},
                  {"name": "SHA256SUMS.txt", "digest": None, "size": 1}]
        with open(os.path.join(folder, tag + ".json"), "w", encoding="utf-8") as h:
            json.dump({"tagName": tag, "publishedAt": published, "isDraft": False, "isPrerelease": True,
                       "url": "https://github.com/pepite-labs/pepite/releases/tag/" + tag, "assets": assets}, h)
        with open(os.path.join(folder, tag + ".SHA256SUMS.txt"), "w", encoding="utf-8", newline="\n") as h:
            h.write("%s *%s\n%s *symbols-%s.zip\n" % (sha, exe, "c" * 64, version))
    return folder


class BuildVersionsPageTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="versions-")
        self.rel = write_releases(os.path.join(self.tmp, "rel"))

    def tearDown(self):
        shutil.rmtree(self.tmp, ignore_errors=True)

    def edit(self, tag, **changes):
        p = os.path.join(self.rel, tag + ".json")
        with open(p, encoding="utf-8") as h:
            data = json.load(h)
        data.update(changes)
        with open(p, "w", encoding="utf-8") as h:
            json.dump(data, h)

    def test_load_newest_first_with_hashes(self):
        with open(os.path.join(self.rel, "data-2026.11.json"), "w", encoding="utf-8") as h:
            h.write("{}")                                                 # not an app release: ignored
        rs = bv.load(self.rel)
        self.assertEqual([r["tag"] for r in rs], ["v0.11.3", "v0.11.0", "v0.10.2"])
        self.assertEqual(rs[0]["sha256"], "b" * 64)
        self.assertEqual(rs[0]["date_text"], "3 décembre 2026")
        self.assertEqual(rs[2]["minor"], "0.10")
        self.assertEqual(rs[0]["download"],
                         "https://github.com/pepite-labs/pepite/releases/download/v0.11.3/Pepite-0.11.3-installation.exe")

    def test_version_order_is_numeric(self):
        write_releases(self.rel, {"0.11.10": ("2027-01-02T00:00:00Z", "d" * 64)})
        self.assertEqual(bv.load(self.rel)[0]["tag"], "v0.11.10")

    def test_render(self):
        page = bv.render(bv.load(self.rel), "0.11", {"v0-11-3", "v0-11-1"}, {"0.11"})
        self.assertEqual(page.count("class=\"derniere\""), 1)
        self.assertLess(page.index("v0.11.3/Pepite-0.11.3"), page.index("v0.10.2/Pepite-0.10.2"))
        self.assertIn('href="../nouveautes/index.html#v0-11-3"', page)
        self.assertIn("Nouveautés de la version 0.11.3</a>", page)
        self.assertIn('<table class="versions" role="table">', page)             # a table for screen readers on phones
        self.assertEqual(page.count('role="row"'), 4)                           # the header row + 3 versions
        self.assertEqual(page.count('role="rowheader"'), 3)
        self.assertEqual(page.count('role="columnheader"'), 6)
        self.assertEqual(page.count('role="cell"'), 3 * 5)
        self.assertNotIn("#v0-11-0", page.replace('id="v0-11-0"', ""))      # no section on the Nouveautés page
        self.assertIn('href="../0.11/aide/index.html">Aide de la version 0.11', page)
        self.assertNotIn("../0.10/aide/", page)                            # no help folder for 0.10 in that site
        self.assertIn('<time datetime="2026-11-18">18 novembre 2026</time>', page)
        self.assertIn("Les anciennes versions ne sont plus corrigées", page)
        self.assertIn('href="../0.11/aide/style.css"', page)
        self.assertIn("b" * 64, page)

    def test_refusals(self):
        cases = (
            ("draft", lambda: self.edit("v0.11.0", isDraft=True)),
            ("no asset", lambda: self.edit("v0.11.0", assets=[])),
            ("unexpected release url", lambda: self.edit("v0.11.0", url="https://example.org/x")),
            ("bad publishedAt", lambda: self.edit("v0.11.0", publishedAt="hier")),
            ("differ", lambda: self.edit("v0.11.0", assets=[{"name": "Pepite-0.11.0-installation.exe",
                                                               "digest": "sha256:" + "f" * 64}])),
        )
        for label, spoil in cases:
            with self.subTest(label):
                shutil.rmtree(self.rel)
                write_releases(self.rel)
                spoil()
                with self.assertRaises(bv.VersionsError) as e:
                    bv.load(self.rel)
                self.assertIn(label, str(e.exception))
        shutil.rmtree(self.rel)
        write_releases(self.rel, digest=False)                             # no digest from GitHub: SHA256SUMS only
        self.assertEqual(len(bv.load(self.rel)), 3)
        with open(os.path.join(self.rel, "v0.11.0.SHA256SUMS.txt"), "w", encoding="utf-8") as h:
            h.write("%s *symbols-0.11.0.zip\n" % ("c" * 64))
        with self.assertRaises(bv.VersionsError) as e:
            bv.load(self.rel)
        self.assertIn("no line for Pepite-0.11.0-installation.exe", str(e.exception))
        os.remove(os.path.join(self.rel, "v0.11.0.SHA256SUMS.txt"))
        with self.assertRaises(bv.VersionsError):
            bv.load(self.rel)
        empty = os.path.join(self.tmp, "empty")
        os.makedirs(empty)
        with self.assertRaises(bv.VersionsError):
            bv.load(empty)

    def test_main(self):
        with redirect_stdout(io.StringIO()):
            self.assertEqual(bv.main([self.rel]), 0)
        with redirect_stderr(io.StringIO()):
            self.assertEqual(bv.main([os.path.join(self.tmp, "absent")]), 2)


if __name__ == "__main__":
    unittest.main()
