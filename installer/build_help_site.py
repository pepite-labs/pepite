#!/usr/bin/env python3
"""Build the online copy of the embedded help for GitHub Pages (plan 13, A10). Stdlib only; run with ``python -I``.

    python -I installer/build_help_site.py --out <site> --fonts <fonts dir> --latest 0.10 \\
        --version 0.10=<source dir> [--version 0.11=<source dir> ...] [--pages <dir>] [--releases <dir>] [--replace]

Each ``<source dir>`` is a source tree of the repository (the checkout, or ``git archive`` of a release tag): its
``aide/`` (the help pages) and the files the help links as ``../<file>`` — ``THIRD-PARTY-NOTICES.txt``, ``COPYING``,
``installer/DEPLOIEMENT.txt`` and ``LISEZ-MOI.txt``, rendered here from ``installer/LISEZ-MOI.txt.in`` as
``build_installer.ps1`` renders it for a public build (version = the ``Version`` of ``src/Directory.Build.props``,
notes = ``installer/notes/<version>.txt``, the pierre credit when ``voices.json`` says pierre is public). So the site needs no
published release (plan 13: it may go live right after the first public push). ``--fonts`` is the fonts folder of the
data release (``fonts-<month>.zip``).

The site mirrors the installed app folder, one folder per **minor** version (a patch release replaces its minor's
folder), so the help files stay the same and ``help_lint --stage`` checks them as in an installed copy:

    <site>/index.html                 redirect to <latest>/aide/index.html, or with --pages the site's own home page
                                      (the repository's site/index.html: the presentation of Pépite)
    <site>/sitemap.xml                with --pages: the pages of --pages (and versions/) and the help pages of <latest>
    <site>/versions/...               with --releases <dir>: « Toutes les versions », generated from the published
                                      releases (installer/build_versions_page.py), and on every page of every minor's
                                      help a footer line « Aide de la version <x.y> · Autres versions » linking to it
    <site>/<minor>/index.html         redirect to aide/index.html
    <site>/<minor>/aide/...           the help, its fonts in aide/fonts/ (as the csproj copies them)
    <site>/<minor>/THIRD-PARTY-NOTICES.txt, COPYING, DEPLOIEMENT.txt, LISEZ-MOI.txt
    <site>/beta/...                   with --pages <dir>: the site's own pages (the repository's site/), copied
    <site>/nouveautes/...             (same: the announcement pages, one folder per feature)
    <site>/vie-privee/index.html      with --pages: the privacy policy at a stable address (Microsoft Store listing),
                                      generated from <latest>/aide/vie-privee.html (:func:`privacy_page`)

``--pages`` adds pages that are not part of the help, such as the testers page ``site/beta/index.html``: every file of
``<dir>`` is copied to the same place under ``<site>`` (never over a minor folder or ``sitemap.xml``; a
``<dir>/index.html`` takes the place of the root redirect: the site's home page), and
``{LATEST}`` in a page becomes the relative path from that page to the ``<latest>`` folder, so a page reuses the help's
style sheet, fonts, logo and display check boxes. :func:`check_page` checks them: the help's document shell and CSP,
its forbidden markup and banned wording, no e-mail address or drive path written out, relative links that resolve in
the site, absolute links only to the project on GitHub (:data:`SITE_LINKS`), files of at most ``help_lint.MAX_IMAGE``
bytes. Unlike the help they may link the project on GitHub, a ``<link rel="canonical">`` may name the page's own public
address (:func:`page_url`), and the « tu / vous » rule is not applied (a poster's alt text quotes its « tu »).
``sitemap.xml`` lists, for search engines, the absolute address (:data:`SITE_URL`) of every page of ``--pages``
(``x/index.html`` as ``x/``) but those carrying :data:`NO_SITEMAP`, and of the ``<latest>/aide/*.html`` pages (not
the ``aller/`` redirect stubs).
``--releases`` adds ``versions/`` (checked like a page of ``--pages``) and the versions footer of the online help: it
is added after ``help_lint`` has checked the help as installed (its ``../../versions/`` link leaves the help folder,
which the installed help may not do), so the installed help never links a page that exists only online.
With both ``--pages`` and ``--releases``, :func:`release_guard` refuses pages written for a release that is not
published yet (the testers page's installer version, the ``<!-- signed-wording -->`` marker against
``installer/notes/signed-releases.txt``, Nouveautés sections newer than the latest release): a Pages run of
``main`` fails, on purpose, while ``main`` holds texts for a release that is not published yet (e.g. the signed wording
written for 0.11.4 before its publication); the tag's own run passes once the release is published.

The only transform of the pages: a banner on every page (« Aide en ligne de Pépite <minor> — l'aide installée avec
Pépite fonctionne sans Internet. »), a paragraph on the privacy page (GitHub Pages logs the visits; no audience
measurement, no cookie from us), and the banner's style rule appended to ``style.css`` (the CSP forbids inline style).
The CSP, the relative links and the no-external-link rule are untouched; ``help_lint.check(stage=True)`` must pass on
every version folder. Exit code 0 = built and clean, 1 = a problem (listed), 2 = bad arguments.
"""
import argparse
import json
import os
import posixpath
import re
import shutil
import sys
import xml.etree.ElementTree as ET

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import build_versions_page  # noqa: E402
import help_lint  # noqa: E402

COPIED = (("THIRD-PARTY-NOTICES.txt", "THIRD-PARTY-NOTICES.txt"), ("COPYING", "COPYING"),
          ("installer/DEPLOIEMENT.txt", "DEPLOIEMENT.txt"))
TEXTS = ("THIRD-PARTY-NOTICES.txt", "COPYING", "DEPLOIEMENT.txt", "LISEZ-MOI.txt")
FONT_EXT = (".ttf", ".otf")
BANNER_BEFORE = '<header class="haut">'
CSS = """
/* Aide en ligne (installer/build_help_site.py) : le bandeau de la copie web. */
.en-ligne { margin: 0; padding: 0.5rem 1rem; background: var(--sable); color: var(--encre); font-size: 1rem;
            border-bottom: 2px solid var(--biscuit); text-align: center; }
"""
PRIVACY = ('<p>Cette copie en ligne de l\'aide est hébergée par GitHub Pages, qui enregistre les '
           'visites dans ses journaux. Nous n\'y ajoutons ni mesure d\'audience ni cookie. L\'aide installée avec Pépite '
           's\'ouvre sans Internet.</p>')
REDIRECT = """<!doctype html>
<html lang="fr">
<head>
<meta charset="utf-8">
<meta http-equiv="Content-Security-Policy" content="{csp}">
<meta name="referrer" content="no-referrer">
<meta http-equiv="refresh" content="0; url={target}">
<title>Aide de Pépite</title>
</head>
<body>
<p><a href="{target}">Ouvrir l'aide de Pépite {minor}</a></p>
</body>
</html>
"""


PAGES_TEXT = (".html", ".css", ".js")
SITE_LINKS = "https://github.com/pepite-labs/pepite"   # the project page and what is under it (not « pepite-x »)
SITE_URL = "https://pepite-labs.github.io/pepite/"     # where pages.yml publishes the site (canonical, sitemap.xml)
SITEMAP_NS = "http://www.sitemaps.org/schemas/sitemap/0.9"


# a page of --pages carrying this comment is published but left out of sitemap.xml (plan microsoft-store, owner
# decision 10: the « bientôt » Store page before the listing is live)
NO_SITEMAP = "<!-- no-sitemap -->"
CANONICAL = re.compile(r'<link\s+rel="canonical"\s+href="([^"]*)"\s*/?>')


class SiteError(Exception):
    pass


def page_url(rel):
    """The public address of the site page ``rel`` (POSIX, relative to the site root): ``x/index.html`` -> ``x/``."""
    return SITE_URL + (rel[:-len("index.html")] if rel == "index.html" or rel.endswith("/index.html") else rel)


def banner(minor):
    return ('<p class="en-ligne">Aide en ligne de Pépite %s — l\'aide installée avec Pépite fonctionne sans '
            'Internet.</p>' % minor)


def transform_page(html, minor, privacy=False):
    """The page with the online banner (and the privacy paragraph); raises SiteError when a marker is missing."""
    if html.count(BANNER_BEFORE) != 1:
        raise SiteError("no single %s to put the banner before" % BANNER_BEFORE)
    html = html.replace(BANNER_BEFORE, banner(minor) + "\n" + BANNER_BEFORE, 1)
    if privacy:
        if "</h1>" not in html:
            raise SiteError("privacy page without </h1>")
        html = html.replace("</h1>", "</h1>\n" + PRIVACY, 1)
    return html


PRIVACY_DIR = "vie-privee"   # the stable privacy address /pepite/vie-privee/ (plan microsoft-store, S2)
PRIVACY_STORE = ("<p>Si vous installez Pépite depuis le Microsoft Store, le Microsoft Store télécharge le programme "
                 "d'installation depuis GitHub (la page des versions de Pépite)&#8239;; Microsoft et GitHub appliquent leurs "
                 "propres règles de confidentialité. Pépite lui-même n'envoie rien.</p>")
PRIVACY_CONTACT = ('<p>Une question sur la vie privée ou sur vos données&#8239;? '
                   '<a href="../beta/index.html#contact">Écrivez-nous</a>.</p>')
ARIA_CURRENT = ' aria-current="page"'
PRIVACY_DESCRIPTION = ("Politique de confidentialité de Pépite : le logiciel travaille sans Internet et n'envoie rien. "
                       "Ce qu'il voit, ce qu'il garde et où.")
LINK_ATTR = re.compile(r'\b(href|src)="([^"]*)"')
TITLE = re.compile(r"<title>[^<]*</title>")


def privacy_page(html, latest):
    """The stable privacy page ``vie-privee/index.html`` from the online ``<latest>/aide/vie-privee.html`` (already
    through :func:`transform_page`): the same text, so it never drifts from the help installed with the latest
    version, plus one sentence on the Microsoft Store and a contact line; its relative links rewritten to ``../<latest>/aide/…``, its own
    title, description and canonical address, and a banner naming the help it comes from. Raises SiteError when a
    marker is missing."""
    for marker in (banner(latest), PRIVACY, "</head>", ARIA_CURRENT):
        if html.count(marker) != 1:
            raise SiteError("%s/aide/vie-privee.html: no single %s for the stable privacy page" % (latest, marker[:40]))
    if len(TITLE.findall(html)) != 1:
        raise SiteError("%s/aide/vie-privee.html: no single <title>" % latest)

    def relink(m):
        value = m.group(2)
        if not value or value.startswith(("#", "/", "\\")) or help_lint.SCHEME.match(value):
            return m.group(0)
        path, _, frag = value.partition("#")
        target = posixpath.normpath(posixpath.join("..", latest, "aide", path))
        return '%s="%s%s"' % (m.group(1), target, "#" + frag if frag else "")
    html = LINK_ATTR.sub(relink, html)
    html = html.replace(ARIA_CURRENT, "", 1)                  # the menu's « Vie privée » is now the help's page
    html = TITLE.sub("<title>Vie privée — Pépite</title>", html, count=1)
    html = html.replace("</head>", '<meta name="description" content="%s">\n<link rel="canonical" href="%s">\n</head>'
                        % (PRIVACY_DESCRIPTION, page_url(PRIVACY_DIR + "/index.html")), 1)
    html = html.replace(banner(latest), '<p class="en-ligne">Politique de confidentialité de Pépite — le texte de la page '
                        '« Vie privée » de l\'aide de la version %s, installée avec Pépite.</p>' % latest, 1)
    return html.replace(PRIVACY, PRIVACY + "\n" + PRIVACY_STORE + "\n" + PRIVACY_CONTACT, 1)


# where a source tree keeps its <Version>: src/Directory.Build.props since 0.11.4 (plan certum-signing), the keyboard
# csproj before (the tags of older minors, which the site still builds)
VERSION_FILES = (("src", "Directory.Build.props"), ("src", "Predict.Keyboard", "Predict.Keyboard.csproj"))


def app_version(src):
    """The x.y.z ``<Version>`` of a source tree: the first of VERSION_FILES that exists and has one."""
    for rel in VERSION_FILES:
        path = os.path.join(src, *rel)
        if not os.path.isfile(path):
            continue
        for v in ET.parse(path).getroot().iter("Version"):
            if v.text and re.match(r"^\d+\.\d+\.\d+$", v.text.strip()):
                return v.text.strip()
    raise SiteError("%s: no x.y.z Version in %s" % (src, " or ".join("/".join(r) for r in VERSION_FILES)))


def signed_release(src, version):
    """True when ``installer/notes/signed-releases.txt`` of the tree lists ``version`` (a release built with
    ``-SignedRelease`` and signed on the maintainer's PC); unknown = unsigned, the wording of every earlier release."""
    path = os.path.join(src, "installer", "notes", "signed-releases.txt")
    if not os.path.isfile(path):
        return False
    with open(path, encoding="utf-8-sig") as f:
        return version in {line.strip() for line in f if line.strip() and not line.lstrip().startswith("#")}


def lisez_moi(src):
    """LISEZ-MOI.txt of a public build, as build_installer.ps1 renders it (CRLF line ends)."""
    version = app_version(src)

    def read(*rel):
        with open(os.path.join(src, *rel), encoding="utf-8-sig") as f:
            return f.read()
    with open(os.path.join(src, "src", "Data.Build", "voices.json"), encoding="utf-8") as f:
        pierre = json.load(f)["voices"].get("pierre", {}).get("public", False)
    t = read("installer", "LISEZ-MOI.txt.in")
    if "{ATTESTATION}" in t:                                 # 0.10.2+: the gh attestation check of a public build
        # a signed release attests the CI's lists, not the installer (plan certum-signing, as build_installer.ps1)
        att = "attestation-signee.txt" if signed_release(src, version) else "attestation.txt"
        t = t.replace("{ATTESTATION}", read("installer", "notes", att).rstrip() + "\n")
    if "{SIGNATURE}" in t:                                   # plan certum-signing: signed or unsigned wording
        kind = "signature-signee" if signed_release(src, version) else "signature-non-signee"
        t = (t.replace("{SIGNATURE}", read("installer", "notes", kind + ".txt").rstrip())
             .replace("{SIGNATURE_INSTALLER}", read("installer", "notes", kind + "-installer.txt").rstrip()))
        avant = ""                                           # the signature check before the double-click: signed only
        if kind == "signature-signee" and "{SIGNATURE_AVANT}" in t:
            avant = read("installer", "notes", "signature-signee-avant.txt").rstrip() + "\n"
        t = t.replace("{SIGNATURE_AVANT}", avant)
    t = (t.replace("{VERSION}", version).replace("{SUFFIXE}", "").replace("{PRIVE}", " - VERSION DE TEST")
         .replace("{NOTES}", read("installer", "notes", version + ".txt").rstrip()))
    credit = read("installer", "notes", "credit-pierre.txt").rstrip() + "\n" if pierre else ""
    t = t.replace("{CREDIT_PIERRE}", credit)
    if "{DONNEES}" in t:                                     # 0.10.2+: the data release of that tree (the credits' link)
        with open(os.path.join(src, "src", "Data.Build", "data-release.lock.json"), encoding="utf-8") as f:
            tag = json.load(f).get("tag")
        if not isinstance(tag, str) or not re.fullmatch(r"data-\d{4}\.\d{2}(\.\d+)?", tag):   # as build_installer.ps1
            raise SiteError("%s: data-release.lock.json tag %r is not data-YYYY.MM[.n]" % (src, tag))
        t = t.replace("{DONNEES}", tag)
    return t.replace("\r\n", "\n").replace("\n", "\r\n")


def build_version(src, fonts, dest, minor):
    aide_src = os.path.join(src, "aide")
    if not os.path.isfile(os.path.join(aide_src, "index.html")):
        raise SiteError("%s: no aide/index.html" % src)
    if ".".join(app_version(src).split(".")[:2]) != minor:
        raise SiteError("%s: version %s is not in the minor %s" % (src, app_version(src), minor))
    for rel, name in COPIED:
        p = os.path.join(src, *rel.split("/"))
        if not os.path.isfile(p):
            raise SiteError("%s: %s missing" % (src, rel))
        shutil.copyfile(p, os.path.join(dest, name))
    try:
        text = lisez_moi(src)
    except (OSError, KeyError, ValueError) as e:
        raise SiteError("%s: LISEZ-MOI.txt not rendered (%s)" % (src, e))
    with open(os.path.join(dest, "LISEZ-MOI.txt"), "w", encoding="utf-8", newline="") as f:
        f.write(text)
    aide = os.path.join(dest, "aide")
    shutil.copytree(aide_src, aide, ignore=shutil.ignore_patterns(*help_lint.NOT_SHIPPED, "fonts"))
    for d, _, fs in os.walk(fonts):                    # as Predict.Keyboard.csproj: *.ttf, *.otf, OFL.txt
        for f in fs:
            if f.lower().endswith(FONT_EXT) or f == "OFL.txt":
                rel = os.path.relpath(os.path.join(d, f), fonts)
                target = os.path.join(aide, "fonts", rel)
                os.makedirs(os.path.dirname(target), exist_ok=True)
                shutil.copyfile(os.path.join(d, f), target)
    for f in sorted(os.listdir(aide)):
        if f.endswith(".html"):
            p = os.path.join(aide, f)
            with open(p, encoding="utf-8") as h:
                html = h.read()
            try:
                html = transform_page(html, minor, privacy=(f == "vie-privee.html"))
            except SiteError as e:
                raise SiteError("%s/aide/%s: %s" % (minor, f, e))
            with open(p, "w", encoding="utf-8", newline="\n") as h:
                h.write(html)
    with open(os.path.join(aide, "style.css"), "a", encoding="utf-8", newline="\n") as h:
        h.write(CSS)
    with open(os.path.join(dest, "index.html"), "w", encoding="utf-8", newline="\n") as h:
        h.write(REDIRECT.format(csp=help_lint.CSP, target="aide/index.html", minor=minor))
    return ["%s/aide: %s" % (minor, p) for p in help_lint.check(aide, stage=True)]


def check_page(out, rel):
    """The problems of one extra page ``rel`` (POSIX, relative to the built site ``out``)."""
    page = help_lint.parse(os.path.join(out, *rel.split("/")))
    problems = []
    help_lint.check_shell(rel, page, problems)
    whole = " ".join(t for t, _ in page.text) + " " + page.title
    for rx, label in help_lint.BANNED:
        if rx.search(whole):
            problems.append("%s: banned wording %s" % (rel, label))
    if help_lint.EMAIL.search(page.raw):
        problems.append("%s: an e-mail address written out (write « nom @ domaine », see contact.js)" % rel)
    if help_lint.DRIVE.search(page.raw):
        problems.append("%s: a drive path" % rel)
    if "{LATEST}" in page.raw:
        problems.append("%s: {LATEST} left" % rel)
    base = posixpath.dirname(rel)
    canonical = set(CANONICAL.findall(page.raw))
    for value, tag in page.links:
        if tag == "a" and (value == SITE_LINKS or value.startswith(SITE_LINKS + "/")):
            continue
        if tag == "link" and value == page_url(rel) and value in canonical:   # rel="canonical": its own address
            continue
        if help_lint.SCHEME.match(value) or value.startswith(("/", "\\")):
            problems.append("%s: link « %s » is neither relative nor to the project on GitHub" % (rel, value[:60]))
            continue
        path, frag = help_lint.split_link(value)
        if not path:
            if frag and frag not in page.ids:
                problems.append("%s: anchor #%s not found" % (rel, frag))
            continue
        target = posixpath.normpath(posixpath.join(base, path))
        if target.startswith("../") or not os.path.isfile(os.path.join(out, *target.split("/"))):
            problems.append("%s: link « %s »: %s not found in the site" % (rel, value[:60], target))
    return problems


def copy_pages(pages, out, latest, reserved):
    """Copy the extra pages of the folder ``pages`` into the site ``out``; returns the copy's problems and the HTML
    pages (checked by :func:`build` once the whole site is there)."""
    problems, html = [], []
    for d, dirs, fs in os.walk(pages):
        dirs[:] = sorted(x for x in dirs if x != "__pycache__")
        for f in sorted(fs):
            rel = os.path.relpath(os.path.join(d, f), pages).replace(os.sep, "/")
            if rel.split("/")[0] in reserved:
                raise SiteError("--pages: %s would replace a file of the help site" % rel)
            target = os.path.join(out, *rel.split("/"))
            os.makedirs(os.path.dirname(target), exist_ok=True)
            if not f.endswith(PAGES_TEXT):
                shutil.copyfile(os.path.join(d, f), target)
                if os.path.getsize(target) > help_lint.MAX_IMAGE:
                    problems.append("%s: %d bytes (at most %d)" % (rel, os.path.getsize(target), help_lint.MAX_IMAGE))
                continue
            with open(os.path.join(d, f), encoding="utf-8") as h:
                text = h.read()
            if f.endswith(".html"):
                text = text.replace("{LATEST}", posixpath.relpath(latest, posixpath.dirname(rel) or "."))
                html.append(rel)
            elif f.endswith(".css"):
                for m in help_lint.CSS_FONT_SIZE.finditer(text):
                    v, unit = float(m.group(1)), m.group(2).lower()
                    if (v if unit in ("rem", "em") else v / 16 if unit == "px" else v / 100) < help_lint.MIN_FONT_REM:
                        problems.append("%s: font-size %s%s below %s rem" % (rel, m.group(1), unit, help_lint.MIN_FONT_REM))
            with open(target, "w", encoding="utf-8", newline="\n") as h:
                h.write(text)
    if not html:
        raise SiteError("--pages %s: no .html page" % pages)
    return problems, html


def sitemap(out, pages_html, latest):
    """The text of ``sitemap.xml``: the pages of ``--pages`` and the help pages of the ``latest`` minor."""
    aide = ["%s/aide/%s" % (latest, f) for f in os.listdir(os.path.join(out, latest, "aide")) if f.endswith(".html")]
    listed = []
    for rel in pages_html:                              # a page marked NO_SITEMAP is published but not listed
        with open(os.path.join(out, *rel.split("/")), encoding="utf-8") as h:
            if NO_SITEMAP not in h.read():
                listed.append(rel)
    rels = sorted(listed, key=page_url) + sorted(aide, key=page_url)   # the home first, a folder before its pages
    root = ET.Element("urlset", xmlns=SITEMAP_NS)
    for rel in rels:
        ET.SubElement(ET.SubElement(root, "url"), "loc").text = page_url(rel)
    ET.indent(root)
    return '<?xml version="1.0" encoding="UTF-8"?>\n' + ET.tostring(root, encoding="unicode") + "\n"


def versions_footer(minor):
    return ('<p class="autres-versions">Aide de la version %s · <a href="../../versions/index.html">Autres versions</a>'
            '</p>' % minor)


def add_versions(out, releases, latest, minors):
    """versions/ from the releases folder, and the footer line on every help page; returns the page written."""
    try:
        found = build_versions_page.load(releases)
    except build_versions_page.VersionsError as e:
        raise SiteError("--releases: %s" % e)
    news = os.path.join(out, "nouveautes", "index.html")
    ids = set(help_lint.parse(news).ids) if os.path.isfile(news) else set()
    os.makedirs(os.path.join(out, "versions"))
    with open(os.path.join(out, "versions", "index.html"), "w", encoding="utf-8", newline="\n") as h:
        h.write(build_versions_page.render(found, latest, ids, set(minors)))
    with open(os.path.join(out, "versions", "versions.css"), "w", encoding="utf-8", newline="\n") as h:
        h.write(build_versions_page.CSS)
    for minor in sorted(minors):
        aide = os.path.join(out, minor, "aide")
        for f in sorted(os.listdir(aide)):
            if f.endswith(".html"):
                p = os.path.join(aide, f)
                with open(p, encoding="utf-8") as h:
                    page = h.read()
                if page.count("</footer>") != 1:
                    raise SiteError("%s/aide/%s: no single </footer> for the versions line" % (minor, f))
                with open(p, "w", encoding="utf-8", newline="\n") as h:
                    h.write(page.replace("</footer>", "  " + versions_footer(minor) + "\n</footer>", 1))
    return ["versions/index.html"]


SIGNED_MARKER = "<!-- signed-wording -->"
INSTALLER_NAME = re.compile(r"Pepite-(\d+\.\d+\.\d+)-installation\.exe")
VERSION_ID = re.compile(r'\bid="v(\d+)-(\d+)-(\d+)"')


def release_guard(pages, releases, signed_list):
    """The site's own pages against the published releases (plan certum-signing, review of iteration 6), so that a
    Pages run of ``main`` cannot publish texts written for a release that is not out yet:

    - the testers page ``beta/index.html`` names only ``Pepite-<latest>-installation.exe``, latest = the newest
      published release of ``releases``;
    - a page carrying :data:`SIGNED_MARKER` (signed-release wording) needs ``<latest>`` in ``signed_list``
      (``installer/notes/signed-releases.txt`` of the tree holding ``pages``; missing = empty);
    - no ``id="v<x>-<y>-<z>"`` section under ``nouveautes/`` newer than ``<latest>``.

    Returns the problems (empty = clean)."""
    try:
        latest = build_versions_page.load(releases)[0]
    except build_versions_page.VersionsError as e:
        raise SiteError("--releases: %s" % e)
    signed = set()
    if os.path.isfile(signed_list):
        with open(signed_list, encoding="utf-8-sig") as f:
            signed = {line.strip() for line in f if line.strip() and not line.lstrip().startswith("#")}
    problems = []
    beta = os.path.join(pages, "beta", "index.html")
    if os.path.isfile(beta):
        with open(beta, encoding="utf-8") as f:
            named = sorted(set(INSTALLER_NAME.findall(f.read())))
        if named != [latest["version"]]:
            problems.append("beta/index.html names the installer of %s, the latest published release is %s"
                            % (", ".join(named) or "no version", latest["version"]))
    for d, dirs, fs in os.walk(pages):
        dirs[:] = sorted(x for x in dirs if x != "__pycache__")
        for f in sorted(x for x in fs if x.endswith(".html")):
            rel = os.path.relpath(os.path.join(d, f), pages).replace(os.sep, "/")
            with open(os.path.join(d, f), encoding="utf-8") as h:
                text = h.read()
            if SIGNED_MARKER in text and latest["version"] not in signed:
                problems.append("%s has signed-release wording, but the latest published release %s is not in "
                                "signed-releases.txt" % (rel, latest["version"]))
            if rel.split("/")[0] == "nouveautes":
                for m in VERSION_ID.finditer(text):
                    if tuple(int(x) for x in m.groups()) > latest["key"]:
                        problems.append("%s has a section for %s, newer than the latest published release %s"
                                        % (rel, ".".join(m.groups()), latest["version"]))
    return problems


def build(out, fonts, versions, latest, pages=None, releases=None):
    if latest not in versions:
        raise SiteError("--latest %s is not one of the --version minors" % latest)
    os.makedirs(out)
    problems = []
    for minor, src in sorted(versions.items()):
        dest = os.path.join(out, minor)
        os.makedirs(dest)
        problems += build_version(src, fonts, dest, minor)
    home = bool(pages) and os.path.isfile(os.path.join(pages, "index.html"))   # site/index.html: the home page
    if not home:
        with open(os.path.join(out, "index.html"), "w", encoding="utf-8", newline="\n") as h:
            h.write(REDIRECT.format(csp=help_lint.CSP, target="%s/aide/index.html" % latest, minor=latest))
    open(os.path.join(out, ".nojekyll"), "w").close()   # serve the files as they are
    html = []
    if pages:
        reserved = (set(versions) | {".nojekyll", "sitemap.xml", "versions", PRIVACY_DIR}
                    | (set() if home else {"index.html"}))
        extra, html = copy_pages(pages, out, latest, reserved)
        problems += ["pages: %s" % p for p in extra]
        with open(os.path.join(out, latest, "aide", "vie-privee.html"), encoding="utf-8") as h:   # before the
            text = privacy_page(h.read(), latest)                                      # versions footer
        os.makedirs(os.path.join(out, PRIVACY_DIR))
        with open(os.path.join(out, PRIVACY_DIR, "index.html"), "w", encoding="utf-8", newline="\n") as h:
            h.write(text)
        html.append(PRIVACY_DIR + "/index.html")
    if releases:
        html = html + add_versions(out, releases, latest, versions)
    if pages and releases:                              # pages written for a release not published yet: refused
        signed_list = os.path.join(os.path.dirname(os.path.abspath(pages)), "installer", "notes", "signed-releases.txt")
        problems += ["release guard: %s" % p for p in release_guard(pages, releases, signed_list)]
    for rel in html:                                    # every link resolves in the whole site, versions/ included
        problems += ["pages: %s" % p for p in check_page(out, rel)]
    if pages:
        with open(os.path.join(out, "sitemap.xml"), "w", encoding="utf-8", newline="\n") as h:
            h.write(sitemap(out, html, latest))
    return problems


def main(argv=None):
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--out", required=True)
    ap.add_argument("--fonts", required=True)
    ap.add_argument("--latest", required=True, help="the latest minor version (x.y): / and the pages link its help")
    ap.add_argument("--version", action="append", default=[], help="<x.y>=<source dir> (repeatable)")
    ap.add_argument("--pages", help="a folder of extra site pages (the repository's site/), copied to the site root")
    ap.add_argument("--releases", help="a folder of the published releases (<tag>.json, <tag>.SHA256SUMS.txt): versions/")
    ap.add_argument("--replace", action="store_true")
    a = ap.parse_args(argv)
    versions = {}
    for v in a.version:
        minor, sep, src = v.partition("=")
        if not sep or not re.match(r"^\d+\.\d+$", minor) or minor in versions:
            print("bad --version %r (expected x.y=<dir>, once per minor)" % v, file=sys.stderr)
            return 2
        versions[minor] = src
    if (not versions or not os.path.isdir(a.fonts) or (a.pages is not None and not os.path.isdir(a.pages))
            or (a.releases is not None and not os.path.isdir(a.releases))):
        print("give at least one --version and an existing --fonts folder (and --pages, --releases folders)",
              file=sys.stderr)
        return 2
    if os.path.exists(a.out):
        if not a.replace:
            print("%s exists (--replace)" % a.out, file=sys.stderr)
            return 2
        shutil.rmtree(a.out)
    try:
        problems = build(a.out, a.fonts, versions, a.latest, a.pages, a.releases)
    except (SiteError, OSError, ET.ParseError, UnicodeDecodeError) as e:
        print("PROBLEM  %s" % e, file=sys.stderr)
        return 1
    for p in problems:
        print("HELP LINT: %s" % p)
    print("help site %s: %s, latest %s%s, %d problem(s)" % (a.out, ", ".join(sorted(versions)), a.latest,
                                                            ", pages %s" % a.pages if a.pages else "", len(problems)))
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())
