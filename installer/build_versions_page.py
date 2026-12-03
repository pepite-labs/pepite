#!/usr/bin/env python3
"""The « Toutes les versions » page of the Pépite site (``/pepite/versions/``), built from the published releases.
Stdlib only, no network; run with ``python -I`` (it is called by ``build_help_site.py --releases <dir>``).

``<dir>`` holds, for every published (non-draft) app release ``v<x.y.z>`` — fetched by ``.github/workflows/pages.yml``
with ``gh``, read-only:

    <tag>.json              gh release view <tag> --json tagName,publishedAt,isDraft,isPrerelease,url,assets
    <tag>.SHA256SUMS.txt    gh release download <tag> --pattern SHA256SUMS.txt

The page lists every version, newest first: version (the newest marked « dernière version »), publication date,
download link of the installer ``Pepite-<x.y.z>-installation.exe`` and the release page on GitHub, the installer's
SHA-256 (from ``SHA256SUMS.txt``, checked against the asset's ``digest`` when GitHub gives one), the link to the
version's section of the « Nouveautés » page when it has one (``nouveautes/index.html#v0-11-3``), and the link to the
online help of its minor (``<x.y>/aide/index.html``) when the site has that folder. Any missing or inconsistent piece
is an error (:class:`VersionsError`): the page never shows a guessed hash. ``python -I installer/build_versions_page.py
<dir>`` prints what it read (a check, no output file).
"""
import html
import json
import os
import re
import sys

TAG = re.compile(r"^v(\d+)\.(\d+)\.(\d+)$")
SUMS = re.compile(r"^([0-9a-f]{64}) [ *](.+)$")
MOIS = ("janvier", "février", "mars", "avril", "mai", "juin", "juillet", "août", "septembre", "octobre", "novembre",
        "décembre")
REPO_URL = "https://github.com/pepite-labs/pepite"
CSP = ("default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self'; font-src 'self'; "
       "form-action 'none'; base-uri 'none'")   # the help's one (help_lint.CSP; build_help_site checks the page)

CSS = """/* Page « Toutes les versions » de Pépite (générée par installer/build_versions_page.py) — complète la feuille de
   style de l'aide ; aucune ressource distante. Licence : CC BY-SA 4.0 (comme l'aide). */
.petit { font-size: 0.9em; color: var(--encre-douce); }
main { max-width: 72rem; }                     /* a wider table: six columns */
table.versions { border-collapse: collapse; width: 100%; margin: 1.2rem 0; background: var(--papier); }
table.versions th, table.versions td { text-align: left; vertical-align: top; padding: 0.6rem 0.7rem;
  border-bottom: 1px solid #EAD9C2; }
table.versions thead th { font-family: var(--texte-titre); background: var(--sable); }
table.versions td.empreinte samp { font-size: 0.85em; }
.derniere { display: inline-block; margin-top: 0.2em; padding: 0 0.5em; border-radius: 0.6em; background: var(--pepite);
  color: #fff; font-size: 0.85em; font-weight: 600; }
@media (max-width: 48rem) {                 /* one card per version; the ARIA roles keep it a table for screen readers */
  table.versions thead { position: absolute; left: -9999px; }
  table.versions, table.versions tbody, table.versions tr, table.versions th, table.versions td { display: block; }
  table.versions tr { border-bottom: 0.2rem solid var(--biscuit-clair); padding: 0.4rem 0; }
  table.versions td, table.versions th { border: 0; padding: 0.25rem 0.7rem; }
  table.versions td::before { content: attr(data-titre) " : "; font-weight: 600; }
}
"""

PAGE = """<!doctype html>
<html lang="fr">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<meta http-equiv="Content-Security-Policy" content="{csp}">
<meta name="referrer" content="no-referrer">
<meta name="description" content="Toutes les versions publiées de Pépite : date, téléchargement, empreinte SHA-256, nouveautés et aide de chaque version.">
<title>Pépite — toutes les versions</title>
<link rel="stylesheet" href="{latest}/aide/style.css">
<link rel="stylesheet" href="versions.css">
<script src="{latest}/aide/prefs.js" defer></script>
</head>
<body>
<!-- Page générée à chaque construction du site par installer/build_versions_page.py, à partir des versions publiées
     sur GitHub : ne pas la modifier à la main. Licence : CC BY-SA 4.0. -->
<a class="saut" href="#contenu">Aller au texte</a>
<header class="haut">
  <a class="marque" href="../index.html"><img src="{latest}/aide/img/pepite.svg" alt="" width="100" height="100"><span><b>Pépite</b><span>prédiction de mots</span></span></a>
  <fieldset class="choix">
    <legend>Affichage</legend>
    <label><input type="checkbox" id="choix-od"> Lettres OpenDyslexic</label>
    <label><input type="checkbox" id="choix-grand"> Texte plus grand</label>
  </fieldset>
</header>
<nav class="menu" aria-label="Pages du site">
  <ul>
      <li><a href="../index.html">Accueil</a></li>
      <li><a href="../beta/index.html">Télécharger</a></li>
      <li><a href="../nouveautes/index.html">Les nouveautés</a></li>
      <li><a href="{latest}/aide/index.html">L'aide</a></li>
  </ul>
</nav>
<main id="contenu">
<h1>Toutes les versions de Pépite</h1>
<div class="attention"><p>Les anciennes versions ne sont plus corrigées&#8239;: utilisez la dernière version, sauf besoin particulier.</p></div>
<p>Chaque version publiée de Pépite, de la plus récente à la plus ancienne, avec son aide et ses nouveautés. Pour installer la dernière version, suivez plutôt <a href="../beta/index.html">la page de téléchargement</a>&#8239;: elle explique aussi l'avertissement de Windows.</p>
<table class="versions" role="table">
  <thead role="rowgroup"><tr role="row"><th scope="col" role="columnheader">Version</th><th scope="col" role="columnheader">Publiée le</th><th scope="col" role="columnheader">Télécharger</th><th scope="col" role="columnheader">Empreinte SHA-256 du fichier d'installation</th><th scope="col" role="columnheader">Nouveautés</th><th scope="col" role="columnheader">Aide</th></tr></thead>
  <tbody role="rowgroup">
{rows}
  </tbody>
</table>
<p class="petit">Vérifier l'empreinte dans PowerShell, dans le dossier du fichier téléchargé&#8239;: <samp>Get-FileHash .\\Pepite-&lt;version&gt;-installation.exe</samp>. Toutes les versions sont aussi sur <a href="{repo}/releases">la page des versions du projet sur GitHub</a>.</p>
</main>
<footer class="bas">
  <p>© 2026 Les auteurs de Pépite · logiciel libre, licence GPL-3.0-or-later · <a href="{repo}">github.com/pepite-labs/pepite</a>. Cette page est hébergée par GitHub Pages, qui enregistre les visites dans ses journaux&#8239;; nous n'y ajoutons ni mesure d'audience ni cookie.</p>
</footer>
</body>
</html>
"""


class VersionsError(Exception):
    pass


def french_date(iso):
    """``2026-12-03T14:19:49Z`` -> (``2026-12-03``, ``3 décembre 2026``) — the UTC date of the publication."""
    m = re.match(r"^(\d{4})-(\d{2})-(\d{2})T", iso or "")
    if not m or not 1 <= int(m.group(2)) <= 12:
        raise VersionsError("bad publishedAt %r" % iso)
    y, mo, d = m.groups()
    return "%s-%s-%s" % (y, mo, d), "%d %s %s" % (int(d), MOIS[int(mo) - 1], y)


def load_release(folder, tag):
    """One release of ``folder`` as a dict; raises VersionsError when a piece is missing or inconsistent."""
    m = TAG.match(tag)
    if not m:
        raise VersionsError("%s: not an app release tag v<x.y.z>" % tag)
    version = "%s.%s.%s" % m.groups()
    try:
        with open(os.path.join(folder, tag + ".json"), encoding="utf-8") as f:
            data = json.load(f)
        with open(os.path.join(folder, tag + ".SHA256SUMS.txt"), encoding="utf-8-sig") as f:
            sums = f.read()
    except (OSError, ValueError) as e:
        raise VersionsError("%s: %s" % (tag, e))
    if data.get("tagName") != tag:
        raise VersionsError("%s: the JSON is the release %r" % (tag, data.get("tagName")))
    if data.get("isDraft"):
        raise VersionsError("%s: a draft release" % tag)
    url = data.get("url", "")
    if url != "%s/releases/tag/%s" % (REPO_URL, tag):
        raise VersionsError("%s: unexpected release url %r" % (tag, url))
    installer = "Pepite-%s-installation.exe" % version
    assets = {a.get("name"): a for a in data.get("assets") or []}
    if installer not in assets:
        raise VersionsError("%s: no asset %s" % (tag, installer))
    hashes = {}
    for line in sums.splitlines():
        s = SUMS.match(line.strip())
        if s:
            hashes[s.group(2)] = s.group(1)
    if installer not in hashes:
        raise VersionsError("%s: SHA256SUMS.txt has no line for %s" % (tag, installer))
    digest = assets[installer].get("digest") or ""
    if digest.startswith("sha256:") and digest[len("sha256:"):].lower() != hashes[installer]:
        raise VersionsError("%s: SHA256SUMS.txt and the asset digest of %s differ" % (tag, installer))
    iso, text = french_date(data.get("publishedAt"))
    return {"tag": tag, "version": version, "key": tuple(int(x) for x in m.groups()),
            "minor": "%s.%s" % m.groups()[:2], "date": iso, "date_text": text, "url": url,
            "prerelease": bool(data.get("isPrerelease")), "installer": installer,
            "download": "%s/releases/download/%s/%s" % (REPO_URL, tag, installer), "sha256": hashes[installer]}


def load(folder):
    """Every app release of ``folder`` (``v<x.y.z>.json``), newest first; at least one."""
    tags = sorted(f[:-len(".json")] for f in os.listdir(folder) if f.endswith(".json") and TAG.match(f[:-len(".json")]))
    releases = sorted((load_release(folder, t) for t in tags), key=lambda r: r["key"], reverse=True)
    if not releases:
        raise VersionsError("%s: no app release v<x.y.z>.json" % folder)
    return releases


def anchor(version):
    """The id of a version's section on the « Nouveautés » page: ``0.11.3`` -> ``v0-11-3``."""
    return "v" + version.replace(".", "-")


def render(releases, latest, nouveautes_ids, help_minors):
    """The page (versions/index.html). ``latest``: the help folder the page reuses (x.y); ``nouveautes_ids``: the ids
    of nouveautes/index.html; ``help_minors``: the minor folders the site has."""
    e = html.escape
    rows = []
    for i, r in enumerate(releases):
        v = "<b>%s</b>" % e(r["version"])
        if r["prerelease"]:
            v += " <span class=\"petit\">(version de test)</span>"
        if i == 0:
            v += "<br><span class=\"derniere\">dernière version</span>"
        news = ('<a href="../nouveautes/index.html#%s">Nouveautés de la version %s</a>' % (anchor(r["version"]), e(r["version"]))
                if anchor(r["version"]) in nouveautes_ids else "—")
        aide = ('<a href="../%s/aide/index.html">Aide de la version %s</a>' % (e(r["minor"]), e(r["minor"]))
                if r["minor"] in help_minors else "—")
        rows.append(
            '    <tr id="%s" role="row"><th scope="row" role="rowheader">%s</th><td role="cell" data-titre="Publiée le"><time datetime="%s">%s</time></td>'
            '<td role="cell" data-titre="Télécharger"><a href="%s">%s</a><br><a class="petit" href="%s">Page de la version sur GitHub</a></td>'
            '<td class="empreinte" role="cell" data-titre="SHA-256"><samp>%s</samp></td><td role="cell" data-titre="Nouveautés">%s</td>'
            '<td role="cell" data-titre="Aide">%s</td></tr>'
            % (anchor(r["version"]), v, r["date"], e(r["date_text"]), e(r["download"]), e(r["installer"]), e(r["url"]),
               r["sha256"], news, aide))
    return PAGE.format(csp=CSP, latest="../" + latest, rows="\n".join(rows), repo=REPO_URL)


def main(argv=None):
    argv = sys.argv[1:] if argv is None else argv
    if len(argv) != 1 or not os.path.isdir(argv[0]):
        print("usage: build_versions_page.py <releases dir>", file=sys.stderr)
        return 2
    try:
        releases = load(argv[0])
    except VersionsError as e:
        print("PROBLEM  %s" % e, file=sys.stderr)
        return 1
    for r in releases:
        print("%s  %s  %s  %s%s" % (r["tag"], r["date"], r["sha256"], r["installer"], "  (pre-release)" if r["prerelease"] else ""))
    return 0


if __name__ == "__main__":
    sys.exit(main())
