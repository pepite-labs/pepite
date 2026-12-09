"""Unit tests of build_help_site.py (plan 13, A10; stdlib only), on the real help and texts of the repository:
python -I -m unittest discover -s installer/tests -p test_build_help_site.py"""
import io
import json
import os
import shutil
import sys
import tempfile
import unittest
import xml.etree.ElementTree as ET
from contextlib import redirect_stderr, redirect_stdout

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, ".."))
import build_help_site as bs  # noqa: E402
import help_lint  # noqa: E402
from test_build_versions_page import FAKE, write_releases  # noqa: E402

REPO = os.path.normpath(os.path.join(HERE, "..", ".."))
AIDE = os.path.join(REPO, "aide")
FONTS = {"Lexend": ["Lexend-Regular.ttf", "Lexend-SemiBold.ttf"], "Andika": ["Andika-Regular.ttf", "Andika-SemiBold.ttf"],
         "OpenDyslexic": ["OpenDyslexic-Regular.otf", "OpenDyslexic-Bold.otf"]}
SOURCE_FILES = ("THIRD-PARTY-NOTICES.txt", "COPYING", "installer/DEPLOIEMENT.txt", "installer/LISEZ-MOI.txt.in",
                "installer/notes/credit-pierre.txt", "installer/notes/attestation.txt",
                "installer/notes/attestation-signee.txt", "installer/notes/signature-signee.txt",
                "installer/notes/signature-signee-installer.txt", "installer/notes/signature-signee-avant.txt",
                "installer/notes/signature-non-signee.txt",
                "installer/notes/signature-non-signee-installer.txt", "installer/notes/signed-releases.txt",
                "src/Data.Build/voices.json",
                "src/Data.Build/data-release.lock.json")


class BuildHelpSiteTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="helpsite-")
        self.fonts = os.path.join(self.tmp, "fonts")
        for fam, files in FONTS.items():
            os.makedirs(os.path.join(self.fonts, fam))
            for f in files + ["OFL.txt", "SOURCE.txt"]:
                with open(os.path.join(self.fonts, fam, f), "wb") as h:
                    h.write(b"font")
        self.minor = ".".join(bs.app_version(REPO).split(".")[:2])     # the repository itself is a source tree

    def tearDown(self):
        shutil.rmtree(self.tmp, ignore_errors=True)

    def source_tree(self, name, version):
        """A copy of the files the site reads from a source tree, another Version in its csproj (as old tags)."""
        src = os.path.join(self.tmp, name)
        shutil.copytree(AIDE, os.path.join(src, "aide"), ignore=shutil.ignore_patterns("fonts"))
        for rel in SOURCE_FILES:
            target = os.path.join(src, *rel.split("/"))
            os.makedirs(os.path.dirname(target), exist_ok=True)
            shutil.copyfile(os.path.join(REPO, *rel.split("/")), target)
        with open(os.path.join(src, "installer", "notes", version + ".txt"), "w", encoding="utf-8") as h:
            h.write("NOUVEAU DANS LA %s\n" % version)
        os.makedirs(os.path.join(src, "src", "Predict.Keyboard"))
        with open(os.path.join(src, "src", "Predict.Keyboard", "Predict.Keyboard.csproj"), "w", encoding="utf-8") as h:
            h.write("<Project><PropertyGroup><Version>%s</Version></PropertyGroup></Project>" % version)
        return src

    def run_main(self, *args):
        buf = io.StringIO()
        with redirect_stdout(buf), redirect_stderr(buf):
            rc = bs.main(list(args))
        return rc, buf.getvalue()

    def read(self, *parts):
        with open(os.path.join(*parts), encoding="utf-8", newline="") as h:
            return h.read()

    def test_site_layout_banner_privacy_and_lint(self):
        out = os.path.join(self.tmp, "site")
        old = self.source_tree("old", "0.9.3")
        rc, text = self.run_main("--out", out, "--fonts", self.fonts, "--latest", self.minor,
                                 "--version", "0.9=" + old, "--version", "%s=%s" % (self.minor, REPO))
        self.assertEqual(rc, 0, text)
        self.assertIn("0 problem(s)", text)
        self.assertIn("url=%s/aide/index.html" % self.minor, self.read(out, "index.html"))
        self.assertTrue(os.path.isfile(os.path.join(out, ".nojekyll")))
        for minor in ("0.9", self.minor):
            self.assertTrue(os.path.isfile(os.path.join(out, minor, "index.html")))
            for t in bs.TEXTS:
                self.assertTrue(os.path.isfile(os.path.join(out, minor, t)), t)
            self.assertTrue(os.path.isfile(os.path.join(out, minor, "aide", "fonts", "Lexend", "OFL.txt")))
            self.assertFalse(os.path.exists(os.path.join(out, minor, "aide", "fonts", "Lexend", "SOURCE.txt")))
            self.assertFalse(os.path.exists(os.path.join(out, minor, "aide", "README.md")))
            self.assertEqual(help_lint.check(os.path.join(out, minor, "aide"), stage=True), [])
            lisez = self.read(out, minor, "LISEZ-MOI.txt")
            self.assertNotIn("{", lisez)                                   # every placeholder rendered
            self.assertNotIn("\r\r", lisez)
            self.assertIn("\r\n", lisez)
        self.assertIn("NOUVEAU DANS LA 0.9.3\r\n", self.read(out, "0.9", "LISEZ-MOI.txt"))
        with open(os.path.join(REPO, "src", "Data.Build", "data-release.lock.json"), encoding="utf-8") as h:
            tag = json.load(h)["tag"]
        self.assertIn("/releases/tag/%s\r\n" % tag, self.read(out, self.minor, "LISEZ-MOI.txt"))   # the data link
        version = bs.app_version(REPO)                                     # the attestation check of a public build
        self.assertIn("--source-ref refs/tags/v%s\r\n" % version, self.read(out, self.minor, "LISEZ-MOI.txt"))
        self.assertIn("NON SIGNÉE", self.read(out, "0.9", "LISEZ-MOI.txt"))   # not in signed-releases.txt: unsigned
        page = self.read(out, "0.9", "aide", "index.html")
        self.assertIn("Aide en ligne de Pépite 0.9 ", page)
        self.assertIn(help_lint.CSP, page)                                 # the CSP is untouched
        self.assertIn("GitHub Pages", self.read(out, self.minor, "aide", "vie-privee.html"))
        self.assertNotIn("GitHub Pages", self.read(out, self.minor, "aide", "orthographe.html"))
        self.assertIn(".en-ligne", self.read(out, self.minor, "aide", "style.css"))
        self.assertNotIn("en-ligne", self.read(out, self.minor, "aide", "aller", "reglages-voix.html"))   # stubs as they are

    def published_site(self):
        """The repository's site/ as on the day its next release is published: the releases folder ends with the
        version the testers page names (or the newest Nouveautés section, when later), listed as signed."""
        tree = os.path.join(self.tmp, "tree")
        pages = os.path.join(tree, "site")
        shutil.copytree(os.path.join(REPO, "site"), pages)
        with open(os.path.join(pages, "beta", "index.html"), encoding="utf-8") as h:
            beta = h.read()
        named = sorted(set(bs.INSTALLER_NAME.findall(beta)))
        self.assertEqual(len(named), 1, named)
        keys = [tuple(int(x) for x in named[0].split("."))]
        for d, _, fs in os.walk(os.path.join(pages, "nouveautes")):
            for f in fs:
                if f.endswith(".html"):
                    with open(os.path.join(d, f), encoding="utf-8") as h:
                        keys += [tuple(int(x) for x in m.groups()) for m in bs.VERSION_ID.finditer(h.read())]
        version = ".".join(str(x) for x in max(keys))
        if version != named[0]:
            with open(os.path.join(pages, "beta", "index.html"), "w", encoding="utf-8", newline="\n") as h:
                h.write(beta.replace("Pepite-%s-installation.exe" % named[0], "Pepite-%s-installation.exe" % version))
        os.makedirs(os.path.join(tree, "installer", "notes"))
        with open(os.path.join(tree, "installer", "notes", "signed-releases.txt"), "w", encoding="utf-8") as h:
            h.write(version + "\n")
        fake = dict(FAKE)
        fake[version] = ("2026-12-20T10:00:00Z", "d" * 64)
        return pages, write_releases(os.path.join(self.tmp, "rel"), fake)

    def test_pages_beta_copied_rendered_and_checked(self):
        out = os.path.join(self.tmp, "site")
        old = self.source_tree("old", "0.9.3")
        pages, rel = self.published_site()
        rc, text = self.run_main("--out", out, "--fonts", self.fonts, "--latest", self.minor,
                                 "--version", "0.9=" + old, "--version", "%s=%s" % (self.minor, REPO),
                                 "--pages", pages, "--releases", rel)
        self.assertEqual(rc, 0, text)
        versions = self.read(out, "versions", "index.html")                 # generated, checked, in the sitemap
        self.assertIn("Toutes les versions de Pépite", versions)
        self.assertTrue(os.path.isfile(os.path.join(out, "versions", "versions.css")))
        self.assertEqual(bs.check_page(out, "versions/index.html"), [])
        self.assertIn("<loc>%sversions/</loc>" % bs.SITE_URL, self.read(out, "sitemap.xml"))
        for minor in ("0.9", self.minor):                                   # every online help page, old minors too
            for f in ("index.html", "vie-privee.html"):
                page = self.read(out, minor, "aide", f)
                self.assertEqual(page.count(bs.versions_footer(minor)), 1, (minor, f))
                self.assertLess(page.index("autres-versions"), page.index("</footer>"))
            self.assertNotIn("autres-versions", self.read(out, minor, "aide", "aller", "reglages-voix.html"))
        with open(os.path.join(AIDE, "index.html"), encoding="utf-8") as h:
            self.assertNotIn("autres-versions", h.read())                    # the installed help is unchanged
        page = self.read(out, "beta", "index.html")
        self.assertNotIn("{LATEST}", page)
        self.assertIn('href="../%s/aide/style.css"' % self.minor, page)       # the help's look, fonts and logo
        self.assertIn('href="../%s/DEPLOIEMENT.txt"' % self.minor, page)
        self.assertIsNone(help_lint.EMAIL.search(page))                     # the address is never written out
        for f in os.listdir(os.path.join(REPO, "site", "beta", "img")):
            self.assertTrue(os.path.isfile(os.path.join(out, "beta", "img", f)), f)
        self.assertEqual(bs.check_page(out, "beta/index.html"), [])
        home = self.read(out, "index.html")                                 # site/index.html replaces the redirect
        self.assertNotIn("http-equiv=\"refresh\"", home)
        self.assertNotIn("{LATEST}", home)
        self.assertIn('href="%s/aide/index.html"' % self.minor, home)
        self.assertIn('<link rel="canonical" href="%s">' % bs.SITE_URL, home)
        self.assertEqual(bs.check_page(out, "index.html"), [])
        for bad in ('<link rel="stylesheet" href="%s">' % bs.SITE_URL,             # canonical only, own address only
                    '<link rel="canonical" href="%sbeta/">' % bs.SITE_URL):
            with open(os.path.join(out, "index.html"), "w", encoding="utf-8") as h:
                h.write(home.replace('<link rel="canonical" href="%s">' % bs.SITE_URL, bad))
            self.assertTrue([p for p in bs.check_page(out, "index.html") if "neither relative" in p], bad)
        with open(os.path.join(out, "index.html"), "w", encoding="utf-8") as h:
            h.write(home)
        privacy = self.read(out, "vie-privee", "index.html")               # the stable privacy page (Store listing)
        self.assertEqual(bs.check_page(out, "vie-privee/index.html"), [])
        self.assertIn('<link rel="canonical" href="%svie-privee/">' % bs.SITE_URL, privacy)
        self.assertIn('href="../%s/aide/style.css"' % self.minor, privacy)
        self.assertIn('href="../%s/aide/enseignants.html#journal"' % self.minor, privacy)
        self.assertIn('href="#contenu"', privacy)                           # an anchor of the page stays
        self.assertIn("Microsoft Store", privacy)
        self.assertIn('href="../beta/index.html#contact"', privacy)         # the contact line
        self.assertIn("GitHub Pages", privacy)
        self.assertNotIn("aria-current", privacy)
        self.assertNotIn("autres-versions", privacy)                        # generated before the versions footer
        self.assertNotIn("Aide en ligne de Pépite", privacy)
        with open(os.path.join(AIDE, "vie-privee.html"), encoding="utf-8") as h:
            installed = h.read()
        self.assertNotIn("Microsoft Store", installed)                       # the installed help is unchanged
        self.assertIn(installed[installed.index('<h2 id="donnees">'):installed.index("</main>")], privacy)
        ns = {"s": bs.SITEMAP_NS}                                           # sitemap.xml: valid, absolute, existing
        locs = [e.text for e in ET.parse(os.path.join(out, "sitemap.xml")).getroot().findall("s:url/s:loc", ns)]
        self.assertEqual(locs[0], bs.SITE_URL)
        self.assertIn(bs.SITE_URL + "beta/", locs)
        self.assertIn(bs.SITE_URL + "nouveautes/", locs)
        self.assertIn(bs.SITE_URL + "vie-privee/", locs)
        for d, _, fs in os.walk(pages):                                     # a no-sitemap page: published, not listed
            for f in fs:
                if f.endswith(".html"):
                    rel = os.path.relpath(os.path.join(d, f), pages).replace(os.sep, "/")
                    with open(os.path.join(d, f), encoding="utf-8") as h:
                        if bs.NO_SITEMAP in h.read():
                            self.assertTrue(os.path.isfile(os.path.join(out, *rel.split("/"))), rel)
                            self.assertNotIn(bs.page_url(rel), locs)
        self.assertIn(bs.SITE_URL + "%s/aide/" % self.minor, locs)
        self.assertIn(bs.SITE_URL + "%s/aide/vie-privee.html" % self.minor, locs)
        self.assertFalse([u for u in locs if "/aller/" in u])               # not the redirect stubs
        self.assertEqual(len(locs), len(set(locs)))
        for u in locs:
            rel = u[len(bs.SITE_URL):]
            rel = rel + "index.html" if rel == "" or rel.endswith("/") else rel
            self.assertTrue(os.path.isfile(os.path.join(out, *rel.split("/"))), u)

    def test_pages_problems(self):
        pages = os.path.join(self.tmp, "pages")
        os.makedirs(os.path.join(pages, "p"))
        with open(os.path.join(REPO, "site", "beta", "index.html"), encoding="utf-8") as h:
            good = h.read()
        bad = (good.replace('href="#contact"', 'href="#nulle-part"', 1)
               .replace("img/affiche-maizon.png", "img/absente.png")
               .replace("https://github.com/pepite-labs/pepite/issues", "https://github.com/pepite-labs/pepite-x/issues")
               .replace("</main>", "<p>a" + "@" + "b.example.org</p></main>"))
        with open(os.path.join(pages, "p", "index.html"), "w", encoding="utf-8") as h:
            h.write(bad)
        os.makedirs(os.path.join(pages, "q"))                              # published, left out of the sitemap
        with open(os.path.join(pages, "q", "index.html"), "w", encoding="utf-8") as h:
            h.write(good.replace("<body>", "<body>\n" + bs.NO_SITEMAP, 1))
        for f in ("beta.css", "contact.js"):
            shutil.copyfile(os.path.join(REPO, "site", "beta", f), os.path.join(pages, "p", f))
        shutil.copytree(os.path.join(REPO, "site", "beta", "img"), os.path.join(pages, "p", "img"))
        out = os.path.join(self.tmp, "site")
        rc, text = self.run_main("--out", out, "--fonts", self.fonts, "--latest", self.minor,
                                 "--version", "%s=%s" % (self.minor, REPO), "--pages", pages)
        self.assertEqual(rc, 1)
        self.assertIn("anchor #nulle-part not found", text)
        self.assertIn("img/absente.png not found in the site", text)
        self.assertIn("neither relative nor to the project on GitHub", text)
        self.assertIn("e-mail address written out", text)
        self.assertIn("url=%s/aide/index.html" % self.minor, self.read(out, "index.html"))   # no home page: redirect
        self.assertNotIn(bs.SITE_URL + "\n", self.read(out, "sitemap.xml"))
        self.assertIn("<loc>%sp/</loc>" % bs.SITE_URL, self.read(out, "sitemap.xml"))
        self.assertTrue(os.path.isfile(os.path.join(out, "q", "index.html")))
        self.assertNotIn("<loc>%sq/</loc>" % bs.SITE_URL, self.read(out, "sitemap.xml"))
        os.makedirs(os.path.join(pages, self.minor))                       # never over a version folder
        with open(os.path.join(pages, self.minor, "x.html"), "w", encoding="utf-8") as h:
            h.write(good)
        rc, text = self.run_main("--out", out, "--fonts", self.fonts, "--latest", self.minor,
                                 "--version", "%s=%s" % (self.minor, REPO), "--pages", pages, "--replace")
        self.assertEqual(rc, 1)
        self.assertIn("would replace a file of the help site", text)
        shutil.rmtree(os.path.join(pages, self.minor))                    # nor over the generated sitemap.xml
        with open(os.path.join(pages, "sitemap.xml"), "w", encoding="utf-8") as h:
            h.write("<urlset/>")
        rc, text = self.run_main("--out", out, "--fonts", self.fonts, "--latest", self.minor,
                                 "--version", "%s=%s" % (self.minor, REPO), "--pages", pages, "--replace")
        self.assertEqual(rc, 1)
        self.assertIn("sitemap.xml would replace a file of the help site", text)

    def write_guard_pages(self, beta_version, nouveautes_id, marker=True):
        pages = os.path.join(self.tmp, "g", "site")
        os.makedirs(os.path.join(pages, "beta"), exist_ok=True)
        os.makedirs(os.path.join(pages, "nouveautes"), exist_ok=True)
        with open(os.path.join(pages, "beta", "index.html"), "w", encoding="utf-8") as h:
            h.write("<body>\n%s<a href=\"x/Pepite-%s-installation.exe\">t</a></body>"
                    % (bs.SIGNED_MARKER + "\n" if marker else "", beta_version))
        with open(os.path.join(pages, "nouveautes", "index.html"), "w", encoding="utf-8") as h:
            h.write('<h2 id="%s">x</h2><h2 id="v0-11-3">y</h2><p id="v0-x">z</p>' % nouveautes_id)
        return pages

    def test_release_guard(self):
        signed = os.path.join(self.tmp, "signed-releases.txt")
        rel = write_releases(os.path.join(self.tmp, "rel"))                      # latest published: 0.11.3
        # main before 0.11.4 is out: signed wording and a 0.11.4 section are refused
        pages = self.write_guard_pages("0.11.3", "v0-11-4")
        problems = bs.release_guard(pages, rel, signed)                          # no signed-releases.txt: none listed
        self.assertEqual(len(problems), 2, problems)
        self.assertTrue([p for p in problems if "beta/index.html has signed-release wording" in p and "0.11.3" in p])
        self.assertTrue([p for p in problems if "nouveautes/index.html has a section for 0.11.4" in p])
        # the testers page already names the next installer
        pages = self.write_guard_pages("0.11.4", "v0-11-3", marker=False)
        problems = bs.release_guard(pages, rel, signed)
        self.assertEqual(len(problems), 1, problems)
        self.assertIn("names the installer of 0.11.4, the latest published release is 0.11.3", problems[0])
        # no marker, nothing newer: clean even without a signed list
        self.assertEqual(bs.release_guard(self.write_guard_pages("0.11.3", "v0-11-2", marker=False), rel, signed), [])
        # 0.11.4 published and listed as signed: clean
        fake = dict(FAKE)
        fake["0.11.4"] = ("2026-12-20T10:00:00Z", "d" * 64)
        rel = write_releases(os.path.join(self.tmp, "rel"), fake)
        with open(signed, "w", encoding="utf-8") as h:
            h.write("# comment\n0.11.4\n")
        self.assertEqual(bs.release_guard(self.write_guard_pages("0.11.4", "v0-11-4"), rel, signed), [])
        with open(signed, "w", encoding="utf-8") as h:
            h.write("# 0.11.4\n")                                                 # a comment is not a listing
        self.assertEqual(len(bs.release_guard(self.write_guard_pages("0.11.4", "v0-11-4"), rel, signed)), 1)

    def test_release_guard_in_build(self):
        """A Pages build of the repository's site/ with releases that stop before the version it was written for
        fails (as a Pages run of main does until that release is published); the published fixture passes."""
        pages, rel = self.published_site()
        newest = max((f[:-len(".json")] for f in os.listdir(rel) if f.endswith(".json")),
                     key=lambda t: tuple(int(x) for x in t[1:].split(".")))
        for suffix in (".json", ".SHA256SUMS.txt"):                              # not published yet
            os.remove(os.path.join(rel, newest + suffix))
        out = os.path.join(self.tmp, "site")
        rc, text = self.run_main("--out", out, "--fonts", self.fonts, "--latest", self.minor,
                                 "--version", "%s=%s" % (self.minor, REPO), "--pages", pages, "--releases", rel)
        self.assertEqual(rc, 1, text)
        self.assertIn("release guard:", text)

    def test_signed_wording_only_for_listed_versions(self):
        src = self.source_tree("signed", "0.9.4")
        marker = os.path.join(src, "installer", "notes", "signed-releases.txt")
        self.assertFalse(bs.signed_release(src, "0.9.4"))
        unsigned = bs.lisez_moi(src)
        self.assertIn("PRÉVERSION NON SIGNÉE", unsigned)
        self.assertNotIn("{SIGNATURE", unsigned)
        with open(marker, "a", encoding="utf-8") as h:
            h.write("0.9.3\n# 0.9.4\n")
        self.assertFalse(bs.signed_release(src, "0.9.4"))                 # a comment is not a listing
        with open(marker, "a", encoding="utf-8") as h:
            h.write(" 0.9.4 \n")
        signed = bs.lisez_moi(src)
        self.assertIn("VERSION DE TEST SIGNÉE", signed)
        self.assertNotIn("NON SIGNÉE", signed)
        # the attestation of a signed release covers the CI's lists, never the installer signed on the maintainer's PC
        self.assertIn("gh attestation verify Pepite-0.9.4-installation.exe", unsigned)
        self.assertIn("gh attestation verify files.sha256", signed)
        self.assertIn("gh attestation verify authenticode.txt", signed)
        self.assertNotIn("gh attestation verify Pepite-", signed)
        self.assertNotIn("{VERSION}", signed)
        self.assertNotIn("{SIGNATURE", signed)
        # the signature check (step 1) comes before the double-click (step 2), signed releases only
        self.assertLess(signed.index("Signatures numériques"), signed.index("2. Double-cliquez"))
        self.assertNotIn("Signatures numériques", unsigned)
        os.remove(marker)
        self.assertFalse(bs.signed_release(src, "0.9.4"))                 # no marker: unsigned

    def test_refusals(self):
        out = os.path.join(self.tmp, "site")
        self.assertEqual(self.run_main("--out", out, "--fonts", self.fonts, "--latest", "0.10", "--version", "0.10")[0], 2)
        src = self.source_tree("s", "0.10.7")
        rc, _ = self.run_main("--out", out, "--fonts", self.fonts, "--latest", "0.11", "--version", "0.10=" + src)
        self.assertEqual(rc, 1)                                            # --latest is not built
        rc, text = self.run_main("--out", out, "--fonts", self.fonts, "--latest", "0.11", "--version", "0.11=" + src,
                                 "--replace")
        self.assertEqual(rc, 1)
        self.assertIn("is not in the minor 0.11", text)
        os.remove(os.path.join(src, "COPYING"))
        rc, text = self.run_main("--out", out, "--fonts", self.fonts, "--latest", "0.10", "--version", "0.10=" + src,
                                 "--replace")
        self.assertEqual(rc, 1)
        self.assertIn("COPYING missing", text)

    def test_app_version_props_first_then_csproj(self):
        """src/Directory.Build.props since plan certum-signing; the keyboard csproj of older tags as a fallback."""
        self.assertTrue(os.path.isfile(os.path.join(REPO, "src", "Directory.Build.props")))
        self.assertRegex(bs.app_version(REPO), r"^\d+\.\d+\.\d+$")
        src = self.source_tree("v", "0.10.7")                              # an old tag: csproj only
        self.assertEqual(bs.app_version(src), "0.10.7")
        props = os.path.join(src, "src", "Directory.Build.props")
        with open(props, "w", encoding="utf-8") as h:                      # the props win over a stale csproj value
            h.write("<Project><PropertyGroup><Product>P</Product><Version>0.11.4</Version></PropertyGroup></Project>")
        self.assertEqual(bs.app_version(src), "0.11.4")
        with open(props, "w", encoding="utf-8") as h:                      # props without a version: the csproj one
            h.write("<Project><PropertyGroup><Product>P</Product></PropertyGroup></Project>")
        self.assertEqual(bs.app_version(src), "0.10.7")
        os.remove(os.path.join(src, "src", "Predict.Keyboard", "Predict.Keyboard.csproj"))
        with self.assertRaises(bs.SiteError) as e:
            bs.app_version(src)
        self.assertIn("Directory.Build.props", str(e.exception))

    def test_bad_data_tag_refused(self):
        src = self.source_tree("t", "0.10.7")
        with open(os.path.join(src, "src", "Data.Build", "data-release.lock.json"), "w", encoding="utf-8") as h:
            json.dump({"tag": "data-latest"}, h)
        with self.assertRaises(bs.SiteError) as e:
            bs.lisez_moi(src)
        self.assertIn("data-YYYY.MM", str(e.exception))

    def test_privacy_page_needs_its_markers(self):
        page = bs.transform_page('<head><title>Vie privée — Aide</title></head><body>\n<header class="haut"></header>'
                                 '<a href="vie-privee.html" aria-current="page">V</a><h1>T</h1>', "0.10", privacy=True)
        text = bs.privacy_page(page, "0.10")
        self.assertIn('href="../0.10/aide/vie-privee.html"', text)
        self.assertLess(text.index("GitHub Pages"), text.index("Microsoft Store"))
        for missing in ("</head>", 'aria-current="page"', "<title>Vie privée — Aide</title>"):
            with self.assertRaises(bs.SiteError):
                bs.privacy_page(page.replace(missing, ""), "0.10")
        with self.assertRaises(bs.SiteError):                              # the banner of another minor
            bs.privacy_page(page, "0.11")

    def test_transform_needs_its_markers(self):
        with self.assertRaises(bs.SiteError):
            bs.transform_page("<html><body><p>x</p></body></html>", "0.10")
        page = bs.transform_page('<body>\n<header class="haut"></header><h1>T</h1>', "0.10", privacy=True)
        self.assertLess(page.index("en-ligne"), page.index('<header class="haut">'))
        self.assertLess(page.index("</h1>"), page.index("GitHub Pages"))


if __name__ == "__main__":
    unittest.main()
