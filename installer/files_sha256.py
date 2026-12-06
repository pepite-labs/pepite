#!/usr/bin/env python3
"""Check a folder against a ``files.sha256`` list (plan certum-signing, iteration 4). Stdlib only; run with ``python -I``.

    python -I installer/files_sha256.py --check <files.sha256> <dir> [--except <path> ...]
    python -I installer/files_sha256.py --changed <files.sha256> <files-signed.sha256>

``files.sha256`` is written by ``build_installer.ps1`` (one line per installed file: ``<sha256>  <relative path>``,
lowercase hex, backslashes, UTF-8, LF). On the maintainer's PC the CI's stage is signed from a downloaded copy, so that
copy must be **exactly** what the CI listed before anything is linted or signed:

- ``--check``: every listed file is present with that SHA-256, and the folder holds no other file (the path set must
  match too: an added file would be packed into the installer unlisted). Path comparison is exact (case included),
  as the list is written from the folder itself. An empty folder is a problem too (the installer creates every
  folder of the stage, and the list cannot show it). ``--except <path>`` (repeatable): that listed file must be
  present, its content is not compared (a signed copy being resumed: its digest is checked by authenticode_digest.py).
- ``--changed``: the paths whose hash differs between two lists with the same path set (the unsigned and the signed
  stage); prints them one per line, sorted. ``build_installer.ps1 -Sign`` requires them to be exactly the files of
  ``signing.json``.

Exit code 0 = no problem (``--changed``: the paths were printed), 1 = problems (listed), 2 = bad arguments or an
unreadable list.
"""
import argparse
import hashlib
import os
import re
import sys

LINE = re.compile(r"^([0-9a-f]{64})  (.+)$")


class ListError(Exception):
    pass


def read_list(path):
    """{relative path (backslashes): sha256} of a ``files.sha256``."""
    out = {}
    with open(path, encoding="utf-8-sig") as f:
        for n, line in enumerate(f, 1):
            line = line.rstrip("\r\n")
            if not line.strip():
                continue
            m = LINE.match(line)
            if not m:
                raise ListError("%s:%d: not « <sha256>  <path> » (lowercase hex)" % (path, n))
            h, rel = m.groups()
            parts = rel.split("\\")
            if "/" in rel or ":" in rel or rel.startswith("\\") or any(p in ("", ".", "..") for p in parts):
                raise ListError("%s:%d: not a relative path with backslashes: %s" % (path, n, rel))
            if rel in out:
                raise ListError("%s:%d: duplicate path: %s" % (path, n, rel))
            out[rel] = h
    return out


def sha256(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for b in iter(lambda: f.read(1 << 20), b""):
            h.update(b)
    return h.hexdigest()


def files_of(root, empty=None):
    """Relative paths (backslashes) of every file under ``root``; links are refused (they could lead elsewhere).
    ``empty``, a list, receives the folders that hold no file at any depth (the installer creates them too)."""
    out = []

    def fail(e):
        raise e

    for d, dirs, files in os.walk(root, onerror=fail):
        for n in dirs + files:
            if os.path.islink(os.path.join(d, n)) or _is_junction(os.path.join(d, n)):
                raise ListError("link or junction inside the folder: %s" % os.path.join(d, n))
        for n in files:
            out.append(os.path.relpath(os.path.join(d, n), root).replace(os.sep, "\\"))
    if empty is not None:
        held = {os.path.dirname(r) for r in out}
        held |= {r.rsplit("\\", i)[0] for r in held for i in range(1, r.count("\\") + 1)}
        for d, dirs, _files in os.walk(root):
            for n in dirs:
                rel = os.path.relpath(os.path.join(d, n), root).replace(os.sep, "\\")
                if rel not in held:
                    empty.append(rel)
        empty.sort()
    return sorted(out)


def _is_junction(path):
    f = getattr(os.path, "isjunction", None)          # Python 3.12+
    return bool(f and f(path))


def check(list_path, root, skip_hash=()):
    """Problems (strings) between the list and the folder. ``skip_hash``: listed paths that must be present but whose
    content is not compared (the files of a stage copy that signing changes; their Authenticode digest is checked
    instead, authenticode_digest.py --check)."""
    expected = read_list(list_path)
    skip = set(skip_hash)
    problems = ["--except %s: not in the list" % r for r in sorted(skip - set(expected))]
    empty = []
    present = set(files_of(root, empty))
    for rel in sorted(expected):
        if rel not in present:
            problems.append("missing: %s" % rel)
        elif rel in skip:
            continue
        elif sha256(os.path.join(root, *rel.split("\\"))) != expected[rel]:
            problems.append("sha256 differs: %s" % rel)
    for rel in sorted(present - set(expected)):
        problems.append("not in the list: %s" % rel)
    for rel in empty:
        problems.append("empty folder (not in the list, would be installed): %s" % rel)
    if not expected:
        problems.append("the list is empty: %s" % list_path)
    return problems


def changed(a_path, b_path):
    """(paths whose hash differs, problems): the two lists must name the same files."""
    a, b = read_list(a_path), read_list(b_path)
    problems = ["only in %s: %s" % (os.path.basename(a_path), r) for r in sorted(set(a) - set(b))]
    problems += ["only in %s: %s" % (os.path.basename(b_path), r) for r in sorted(set(b) - set(a))]
    return sorted(r for r in set(a) & set(b) if a[r] != b[r]), problems


def main(argv=None):
    ap = argparse.ArgumentParser(description="Check a folder against files.sha256 (stdlib only).")
    g = ap.add_mutually_exclusive_group(required=True)
    g.add_argument("--check", nargs=2, metavar=("LIST", "DIR"), help="the folder must be exactly the list")
    ap.add_argument("--except", dest="skip", action="append", default=[], metavar="PATH",
                    help="with --check: a listed path whose content is not compared (repeatable)")
    g.add_argument("--changed", nargs=2, metavar=("LIST_A", "LIST_B"), help="paths whose hash differs")
    a = ap.parse_args(argv)
    try:
        if a.check:
            lst, root = a.check
            if not os.path.isfile(lst) or not os.path.isdir(root):
                print("--check needs an existing list file and folder", file=sys.stderr)
                return 2
            problems = check(lst, root, a.skip)
            for p in problems:
                print(p)
            print("%d problem(s)" % len(problems))
            return 1 if problems else 0
        la, lb = a.changed
        if not os.path.isfile(la) or not os.path.isfile(lb):
            print("--changed needs two existing list files", file=sys.stderr)
            return 2
        paths, problems = changed(la, lb)
        for p in problems:
            print("PROBLEM: " + p)
        if problems:
            return 1
        for p in paths:
            print(p)
        return 0
    except (ListError, OSError) as e:
        print("error: %s" % e, file=sys.stderr)
        return 2


if __name__ == "__main__":
    sys.exit(main())
