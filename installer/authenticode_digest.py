#!/usr/bin/env python3
"""Authenticode digest of PE files (plan certum-signing, iteration 2). Stdlib only; run with ``python -I``.

    python -I installer/authenticode_digest.py --list <dir> [--out authenticode.txt]
    python -I installer/authenticode_digest.py --check <authenticode.txt> <dir> [--allow-extra <path> ...]
    python -I installer/authenticode_digest.py --digest <file> [--algorithm sha256]
    python -I installer/authenticode_digest.py --embedded <file>

Signing changes a file's bytes (signature, timestamp, CheckSum), so a signed binary can never be compared with the
unsigned CI build by its SHA-256. The **Authenticode digest** is the hash the signature covers: the file minus the
optional header's CheckSum (4 bytes), the Certificate Table data-directory entry (index 4, 8 bytes) and the attribute
certificate table itself (Microsoft « Windows Authenticode Portable Executable Signature Format » v1.0, 2008-03-21).
A signed file therefore has the same digest as the unsigned file it was made from; ``authenticode.txt`` (CI, unsigned
stage) is what the locally signed files are checked against.

How the digest is computed here (checked against signtool on real files, see the plan):

- the hashed bytes are taken in file order, as one contiguous run with the three ranges above cut out. The spec's
  description (headers, then the sections sorted by file offset, then the data after the last section) gives the same
  bytes for every file a linker writes (sections follow the headers without gaps); the contiguous form is what signtool
  and the Windows verifier produce, including for gaps and for data appended after the last section;
- signtool zero-pads the file to a multiple of 8 bytes before it appends the certificate table (the table must start
  on an 8-byte boundary), and that padding is hashed. An unsigned file is therefore hashed **as if padded to 8**;
  a signed file's table already starts on a boundary, so nothing is added;
- a certificate table that does not start on an 8-byte boundary, and bytes after the table, are refused (the table must be the end of the file; Windows rejects such files
  when padding checks are on, and nothing we ship has them).

``--list`` writes ``<sha256>  <relpath>`` for every PE file (``MZ`` + ``PE\\0\\0`` signature) under ``<dir>``, paths
relative with forward slashes, sorted by ordinal order of the path (``files.sha256`` uses PowerShell's culture order
with backslashes; ``--check`` compares by path, so the order only matters for reading). ``--check`` exits 1 and lists
every mismatch, every listed file that is missing or no longer a PE, and every PE file of ``<dir>`` the list lacks,
except the paths given with ``--allow-extra`` (repeatable, relative with forward slashes): an installation folder also
holds Inno Setup's uninstaller ``unins000.exe``, which the stage (and so the list) does not have; a listed file is
always checked.
``--embedded`` prints ``<algorithm> <hex>`` of the messageDigest in the file's first signature (the PKCS#7 SignedData's
SpcIndirectDataContent); ``--digest`` prints the computed digest. Exit code 0 = fine, 1 = mismatch / not a PE /
no signature, 2 = bad arguments.
"""
import argparse
import hashlib
import os
import re
import struct
import sys

CERT_DIR_INDEX = 4                 # IMAGE_DIRECTORY_ENTRY_SECURITY
WIN_CERT_TYPE_PKCS_SIGNED_DATA = 0x0002
OID_SIGNED_DATA = "1.2.840.113549.1.7.2"
OID_SPC_INDIRECT_DATA = "1.3.6.1.4.1.311.2.1.4"
DIGEST_OIDS = {
    "1.3.14.3.2.26": "sha1",
    "2.16.840.1.101.3.4.2.1": "sha256",
    "2.16.840.1.101.3.4.2.2": "sha384",
    "2.16.840.1.101.3.4.2.3": "sha512",
    "1.2.840.113549.2.5": "md5",
}
CHUNK = 1 << 20
HEX64 = re.compile(r"^[0-9a-f]{64}$")


class PeError(Exception):
    """The input is not a PE file, or its layout is one this tool refuses."""


def pe_layout(f, size):
    """(checksum offset, certificate-entry offset or None, certificate table (offset, size) or None) of an open PE."""
    def read_at(off, n):
        if off < 0 or off + n > size:
            raise PeError("truncated PE (needs %d bytes at offset %d, file has %d)" % (n, off, size))
        f.seek(off)
        b = f.read(n)
        if len(b) != n:
            raise PeError("truncated PE")
        return b

    if size < 64 or read_at(0, 2) != b"MZ":
        raise PeError("not a PE file (no MZ header)")
    pe = struct.unpack("<I", read_at(0x3C, 4))[0]
    if read_at(pe, 4) != b"PE\0\0":
        raise PeError("not a PE file (no PE signature at offset %d)" % pe)
    coff = pe + 4
    opt_size = struct.unpack("<H", read_at(coff + 16, 2))[0]
    opt = coff + 20
    magic = struct.unpack("<H", read_at(opt, 2))[0]
    if magic == 0x10B:                       # PE32
        n_dirs_off, dirs_off = opt + 92, opt + 96
    elif magic == 0x20B:                     # PE32+
        n_dirs_off, dirs_off = opt + 108, opt + 112
    else:
        raise PeError("unknown optional header magic 0x%x" % magic)
    if opt_size < dirs_off - opt:
        raise PeError("optional header too small (%d bytes)" % opt_size)
    checksum = opt + 64
    read_at(checksum, 4)
    n_dirs = struct.unpack("<I", read_at(n_dirs_off, 4))[0]
    entry_off = dirs_off + 8 * CERT_DIR_INDEX
    if n_dirs <= CERT_DIR_INDEX or entry_off + 8 > opt + opt_size:
        return checksum, None, None
    cert_off, cert_size = struct.unpack("<II", read_at(entry_off, 8))
    if cert_size == 0:
        return checksum, entry_off, None
    if cert_off < entry_off + 8 or cert_off + cert_size > size:
        raise PeError("certificate table out of the file (offset %d, size %d, file %d)" % (cert_off, cert_size, size))
    if cert_off % 8:
        raise PeError("certificate table not on an 8-byte boundary (offset %d)" % cert_off)
    if cert_off + cert_size != size:
        raise PeError("%d byte(s) after the certificate table" % (size - cert_off - cert_size))
    return checksum, entry_off, (cert_off, cert_size)


def _hash_range(h, f, start, end):
    f.seek(start)
    left = end - start
    while left > 0:
        b = f.read(min(CHUNK, left))
        if not b:
            raise PeError("unexpected end of file")
        h.update(b)
        left -= len(b)


def authenticode_digest(path, algorithm="sha256"):
    """Hex Authenticode digest of the PE file ``path`` (unsigned files hashed as if zero-padded to 8 bytes)."""
    size = os.path.getsize(path)
    with open(path, "rb") as f:
        checksum, entry, table = pe_layout(f, size)
        end = table[0] if table else size
        h = hashlib.new(algorithm)
        _hash_range(h, f, 0, checksum)
        if entry is None:
            _hash_range(h, f, checksum + 4, end)
        else:
            _hash_range(h, f, checksum + 4, entry)
            _hash_range(h, f, entry + 8, end)
        h.update(b"\0" * (-end % 8))
    return h.hexdigest()


def is_pe(path):
    """True when the file starts with ``MZ`` and has ``PE\\0\\0`` where e_lfanew points."""
    try:
        size = os.path.getsize(path)
        if size < 64:
            return False
        with open(path, "rb") as f:
            head = f.read(64)
            if head[:2] != b"MZ":
                return False
            pe = struct.unpack("<I", head[0x3C:0x40])[0]
            if pe + 4 > size:
                return False
            f.seek(pe)
            return f.read(4) == b"PE\0\0"
    except OSError:
        return False


# ---------------------------------------------------------------- minimal DER reader (no BER indefinite lengths)

def _der(buf, pos):
    """(tag, content start, content end) of the DER element at ``pos``."""
    if pos + 2 > len(buf):
        raise PeError("truncated signature (DER)")
    tag = buf[pos]
    if tag & 0x1F == 0x1F:
        raise PeError("unsupported DER tag")
    n = buf[pos + 1]
    pos += 2
    if n & 0x80:
        k = n & 0x7F
        if k == 0 or k > 4 or pos + k > len(buf):
            raise PeError("unsupported DER length")
        n = int.from_bytes(buf[pos:pos + k], "big")
        pos += k
    if pos + n > len(buf):
        raise PeError("truncated signature (DER)")
    return tag, pos, pos + n


def _children(buf, start, end):
    out, pos = [], start
    while pos < end:
        tag, s, e = _der(buf, pos)
        out.append((tag, s, e))
        pos = e
    return out


def _oid(b):
    if not b:
        raise PeError("empty OID in the signature")
    first = b[0]
    parts = [min(first // 40, 2), first - 40 * min(first // 40, 2)]
    v = 0
    for c in b[1:]:
        v = (v << 7) | (c & 0x7F)
        if not c & 0x80:
            parts.append(v)
            v = 0
    return ".".join(map(str, parts))


def _expect(el, tag, what):
    if el[0] != tag:
        raise PeError("unexpected signature structure (%s: tag 0x%02x)" % (what, el[0]))
    return el


def embedded_digest(path):
    """(algorithm, hex) of the messageDigest in the first signature of the PE file ``path``."""
    size = os.path.getsize(path)
    with open(path, "rb") as f:
        _, _, table = pe_layout(f, size)
        if not table:
            raise PeError("no embedded signature (empty certificate table)")
        f.seek(table[0])
        raw = f.read(table[1])
    if len(raw) < 8:
        raise PeError("certificate table too small")
    length, _revision, ctype = struct.unpack("<IHH", raw[:8])
    if ctype != WIN_CERT_TYPE_PKCS_SIGNED_DATA:
        raise PeError("certificate type 0x%x is not PKCS#7 SignedData" % ctype)
    buf = raw[8:min(length, len(raw))]
    ci = _expect(_der(buf, 0), 0x30, "ContentInfo")
    ci_parts = _children(buf, ci[1], ci[2])
    if len(ci_parts) < 2 or _oid(buf[ci_parts[0][1]:ci_parts[0][2]]) != OID_SIGNED_DATA:
        raise PeError("ContentInfo is not signedData")
    explicit = _expect(ci_parts[1], 0xA0, "[0] content")
    sd = _expect(_der(buf, explicit[1]), 0x30, "SignedData")
    sd_parts = _children(buf, sd[1], sd[2])
    if len(sd_parts) < 3:
        raise PeError("SignedData too short")
    eci = _expect(sd_parts[2], 0x30, "encapContentInfo")
    eci_parts = _children(buf, eci[1], eci[2])
    if len(eci_parts) < 2 or _oid(buf[eci_parts[0][1]:eci_parts[0][2]]) != OID_SPC_INDIRECT_DATA:
        raise PeError("content is not SpcIndirectDataContent")
    content = _expect(eci_parts[1], 0xA0, "[0] eContent")
    spc = _expect(_der(buf, content[1]), 0x30, "SpcIndirectDataContent")
    spc_parts = _children(buf, spc[1], spc[2])
    if len(spc_parts) < 2:
        raise PeError("SpcIndirectDataContent too short")
    di = _expect(spc_parts[1], 0x30, "DigestInfo")
    di_parts = _children(buf, di[1], di[2])
    if len(di_parts) < 2:
        raise PeError("DigestInfo too short")
    alg = _expect(di_parts[0], 0x30, "AlgorithmIdentifier")
    alg_parts = _children(buf, alg[1], alg[2])
    if not alg_parts:
        raise PeError("empty AlgorithmIdentifier")
    alg_oid = alg_parts[0]
    oid = _oid(buf[_expect(alg_oid, 0x06, "OID")[1]:alg_oid[2]])
    digest = _expect(di_parts[1], 0x04, "digest")
    return DIGEST_OIDS.get(oid, oid), buf[digest[1]:digest[2]].hex()


# ---------------------------------------------------------------- lists

def pe_files(root):
    """Sorted relative paths (forward slashes) of every PE file under ``root``."""
    def fail(e):
        raise e

    out = []
    for d, _dirs, files in os.walk(root, onerror=fail):
        for n in files:
            p = os.path.join(d, n)
            if is_pe(p):
                out.append(os.path.relpath(p, root).replace(os.sep, "/"))
    return sorted(out)


def build_list(root):
    return ["%s  %s" % (authenticode_digest(os.path.join(root, r)), r) for r in pe_files(root)]


def read_list(path):
    """{relpath: digest} of an ``authenticode.txt``."""
    out = {}
    with open(path, encoding="utf-8-sig") as f:
        for n, line in enumerate(f, 1):
            line = line.rstrip("\r\n")
            if not line.strip():
                continue
            h, sep, rel = line.partition("  ")
            if not sep or not HEX64.match(h) or not rel:
                raise ValueError("%s:%d: not « <sha256>  <path> » (lowercase hex)" % (path, n))
            parts = rel.split("/")
            if rel.startswith("/") or "\\" in rel or ":" in rel or any(x in ("", ".", "..") for x in parts):
                raise ValueError("%s:%d: not a relative path with forward slashes: %s" % (path, n, rel))
            if rel in out:
                raise ValueError("%s:%d: duplicate path: %s" % (path, n, rel))
            out[rel] = h
    return out


def check(list_path, root, allow_extra=()):
    """Problems (strings) between ``list_path`` and the PE files under ``root``; a PE file of ``root`` outside the
    list is accepted only when its relative path is in ``allow_extra``."""
    expected = read_list(list_path)
    allowed = set(allow_extra)
    problems = []
    for rel in sorted(expected):
        p = os.path.join(root, *rel.split("/"))
        if not os.path.isfile(p):
            problems.append("missing: %s" % rel)
            continue
        try:
            got = authenticode_digest(p)
        except (PeError, OSError) as e:
            problems.append("%s: %s" % (rel, e))
            continue
        if got != expected[rel]:
            problems.append("digest differs: %s (expected %s, found %s)" % (rel, expected[rel], got))
    for rel in pe_files(root):
        if rel not in expected and rel not in allowed:
            problems.append("not in the list: %s" % rel)
    return problems


def main(argv=None):
    ap = argparse.ArgumentParser(description="Authenticode digest of PE files (stdlib only).")
    g = ap.add_mutually_exclusive_group(required=True)
    g.add_argument("--list", metavar="DIR", help="digest of every PE file under DIR")
    g.add_argument("--check", nargs=2, metavar=("LIST", "DIR"), help="compare DIR with an authenticode.txt")
    g.add_argument("--digest", metavar="FILE", help="computed digest of one PE file")
    g.add_argument("--embedded", metavar="FILE", help="messageDigest of the file's embedded signature")
    ap.add_argument("--out", help="with --list: write the list there (UTF-8, LF) instead of stdout")
    ap.add_argument("--allow-extra", action="append", default=[], metavar="PATH",
                    help="with --check: a PE file of DIR the list may lack (e.g. unins000.exe of an installation folder)")
    ap.add_argument("--algorithm", default="sha256", choices=sorted(set(DIGEST_OIDS.values()) - {"md5"}),
                    help="with --digest (default sha256)")
    a = ap.parse_args(argv)
    try:
        if a.list:
            if not os.path.isdir(a.list):
                ap.error("not a folder: %s" % a.list)
            text = "".join(line + "\n" for line in build_list(a.list))
            if a.out:
                with open(a.out, "w", encoding="utf-8", newline="\n") as f:
                    f.write(text)
            else:
                sys.stdout.write(text)
            return 0
        if a.check:
            lst, root = a.check
            if not os.path.isfile(lst) or not os.path.isdir(root):
                ap.error("--check needs an existing list file and folder")
            if a.allow_extra and any("\\" in x or x.startswith("/") or ".." in x.split("/") for x in a.allow_extra):
                ap.error("--allow-extra: a relative path with forward slashes")
            problems = check(lst, root, a.allow_extra)
            for p in problems:
                print(p)
            print("%d problem(s)" % len(problems))
            return 1 if problems else 0
        path = a.digest or a.embedded
        if not os.path.isfile(path):
            ap.error("not a file: %s" % path)
        if a.digest:
            print("%s %s" % (a.algorithm, authenticode_digest(path, a.algorithm)))
        else:
            print("%s %s" % embedded_digest(path))
        return 0
    except (PeError, ValueError, OSError) as e:
        print("error: %s" % e, file=sys.stderr)
        return 1
    except IndexError as e:
        print("error: malformed PE or signature (%s)" % e, file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main())
