"""Unit tests of authenticode_digest.py (plan certum-signing, iteration 2; stdlib only, no committed binaries):
python -I -m unittest discover -s installer/tests -p test_authenticode_digest.py

The PE files are built here; the Windows-only test reads an Authenticode-signed binary present locally and on the CI
runner (the Windows SDK's signtool.exe, the .NET host, the running Python) and checks that the embedded messageDigest
equals the computed digest."""
import glob
import hashlib
import io
import os
import shutil
import struct
import sys
import tempfile
import unittest
from contextlib import redirect_stderr, redirect_stdout

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))
import authenticode_digest as ad  # noqa: E402


def make_pe(plus=False, body=b"\x90" * 0x200, overlay=b"", n_dirs=16):
    """A minimal PE32 (or PE32+) file: DOS header, PE header, one section of ``body``, then ``overlay``."""
    pe_off = 0x80
    opt_size = (112 if plus else 96) + 8 * n_dirs
    headers_end = pe_off + 4 + 20 + opt_size + 40
    raw_off = (headers_end + 0x1FF) // 0x200 * 0x200
    dos = bytearray(pe_off)
    dos[0:2] = b"MZ"
    dos[0x3C:0x40] = struct.pack("<I", pe_off)
    coff = struct.pack("<HHIIIHH", 0x8664 if plus else 0x14C, 1, 0, 0, 0, opt_size, 0x22)
    opt = bytearray(opt_size)
    struct.pack_into("<H", opt, 0, 0x20B if plus else 0x10B)
    struct.pack_into("<I", opt, 64, 0x12345678)                 # CheckSum
    struct.pack_into("<I", opt, 60, raw_off)                    # SizeOfHeaders
    struct.pack_into("<I", opt, 108 if plus else 92, n_dirs)
    section = struct.pack("<8sIIIIIIHHI", b".text", len(body), 0x1000, len(body), raw_off, 0, 0, 0, 0, 0x60000020)
    head = bytes(dos) + b"PE\0\0" + coff + bytes(opt) + section
    return head + b"\0" * (raw_off - len(head)) + body + overlay


def read_bytes(path):
    with open(path, "rb") as f:
        return f.read()


def cert_entry_offset(data):
    pe = struct.unpack_from("<I", data, 0x3C)[0]
    opt = pe + 24
    plus = struct.unpack_from("<H", data, opt)[0] == 0x20B
    return opt + (112 if plus else 96) + 8 * 4


def der(tag, content):
    n = len(content)
    if n < 0x80:
        return bytes([tag, n]) + content
    b = n.to_bytes((n.bit_length() + 7) // 8, "big")
    return bytes([tag, 0x80 | len(b)]) + b + content


def der_oid(dotted):
    parts = [int(x) for x in dotted.split(".")]
    out = bytes([40 * parts[0] + parts[1]])
    for v in parts[2:]:
        enc = [v & 0x7F]
        v >>= 7
        while v:
            enc.insert(0, 0x80 | (v & 0x7F))
            v >>= 7
        out += bytes(enc)
    return der(0x06, out)


def fake_pkcs7(digest_hex, alg_oid="2.16.840.1.101.3.4.2.1", alg_der=None):
    """A ContentInfo / SignedData / SpcIndirectDataContent carrying ``digest_hex`` (no certificates, no signer);
    ``alg_der`` replaces the whole AlgorithmIdentifier (malformed-input tests)."""
    if alg_der is None:
        alg_der = der(0x30, der_oid(alg_oid) + b"\x05\x00")
    digest_info = der(0x30, alg_der + der(0x04, bytes.fromhex(digest_hex)))
    spc = der(0x30, der(0x30, der_oid("1.3.6.1.4.1.311.2.1.15")) + digest_info)
    eci = der(0x30, der_oid(ad.OID_SPC_INDIRECT_DATA) + der(0xA0, spc))
    sd = der(0x30, der(0x02, b"\x01") + der(0x31, b"") + eci + der(0x31, b""))
    return der(0x30, der_oid(ad.OID_SIGNED_DATA) + der(0xA0, sd))


def sign_like_signtool(data, digest_hex="00" * 32, pad=True, blob=None):
    """What signtool does to the bytes: zero-pad to 8, append a WIN_CERTIFICATE, fill the entry, change CheckSum."""
    data = bytearray(data)
    if pad:
        data += b"\0" * (-len(data) % 8)
    if blob is None:
        blob = fake_pkcs7(digest_hex)
    cert = struct.pack("<IHH", 8 + len(blob), 0x200, 2) + blob
    cert += b"\0" * (-len(cert) % 8)
    entry = cert_entry_offset(data)
    struct.pack_into("<II", data, entry, len(data), len(cert))
    pe = struct.unpack_from("<I", data, 0x3C)[0]
    struct.pack_into("<I", data, pe + 24 + 64, 0xCAFEBABE)
    return bytes(data) + cert


class DigestTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="authenticode-")

    def tearDown(self):
        shutil.rmtree(self.tmp, ignore_errors=True)

    def write(self, name, data):
        p = os.path.join(self.tmp, *name.split("/"))
        os.makedirs(os.path.dirname(p), exist_ok=True)
        with open(p, "wb") as f:
            f.write(data)
        return p

    def run_main(self, *args):
        out, err = io.StringIO(), io.StringIO()
        with redirect_stdout(out), redirect_stderr(err):
            try:
                rc = ad.main(list(args))
            except SystemExit as e:
                rc = e.code
        return rc, out.getvalue(), err.getvalue()

    def test_signed_equals_unsigned_pe32_and_pe32plus(self):
        for plus in (False, True):
            for overlay in (b"", b"x", b"abc", b"1234567", b"12345678"):
                with self.subTest(plus=plus, overlay=len(overlay)):
                    unsigned = make_pe(plus, overlay=overlay)
                    a = ad.authenticode_digest(self.write("u.exe", unsigned))
                    b = ad.authenticode_digest(self.write("s.exe", sign_like_signtool(unsigned)))
                    self.assertEqual(a, b)

    def test_unsigned_is_hashed_as_if_padded_to_8(self):
        unsigned = make_pe(overlay=b"abc")
        self.assertNotEqual(len(unsigned) % 8, 0)
        entry = cert_entry_offset(unsigned)
        pe = struct.unpack_from("<I", unsigned, 0x3C)[0]
        cs = pe + 24 + 64
        padded = unsigned + b"\0" * (-len(unsigned) % 8)
        expected = hashlib.sha256(padded[:cs] + padded[cs + 4:entry] + padded[entry + 8:]).hexdigest()
        self.assertEqual(ad.authenticode_digest(self.write("u.exe", unsigned)), expected)

    def test_checksum_excluded_but_content_covered(self):
        base = make_pe()
        d0 = ad.authenticode_digest(self.write("a.exe", base))
        pe = struct.unpack_from("<I", base, 0x3C)[0]
        changed = bytearray(base)
        struct.pack_into("<I", changed, pe + 24 + 64, 1)
        self.assertEqual(ad.authenticode_digest(self.write("b.exe", bytes(changed))), d0)
        changed = bytearray(base)
        changed[-1] ^= 1
        self.assertNotEqual(ad.authenticode_digest(self.write("c.exe", bytes(changed))), d0)

    def test_few_data_directories(self):
        p = self.write("few.exe", make_pe(n_dirs=3))
        unsigned = read_bytes(p)
        pe = struct.unpack_from("<I", unsigned, 0x3C)[0]
        cs = pe + 24 + 64
        padded = unsigned + b"\0" * (-len(unsigned) % 8)
        self.assertEqual(ad.authenticode_digest(p), hashlib.sha256(padded[:cs] + padded[cs + 4:]).hexdigest())

    def test_rejects_non_pe_and_truncated(self):
        cases = {
            "text.exe": b"hello world" * 20,
            "mz-only.exe": b"MZ" + b"\0" * 100,
            "truncated.exe": make_pe()[:0x90],
            "bad-magic.exe": make_pe()[:0x98] + b"\x07\x01" + make_pe()[0x9A:],
            "empty.exe": b"",
        }
        for name, data in cases.items():
            with self.subTest(name=name):
                with self.assertRaises(ad.PeError):
                    ad.authenticode_digest(self.write(name, data))
        rc, _, err = self.run_main("--digest", self.write("t.txt", b"not a pe file at all" * 5))
        self.assertEqual(rc, 1)
        self.assertIn("not a PE file", err)

    def test_rejects_data_after_certificate_table(self):
        signed = sign_like_signtool(make_pe()) + b"tail"
        with self.assertRaises(ad.PeError):
            ad.authenticode_digest(self.write("tail.exe", signed))

    def test_rejects_unaligned_certificate_table(self):
        signed = sign_like_signtool(make_pe(overlay=b"abc"), pad=False)
        with self.assertRaisesRegex(ad.PeError, "8-byte boundary"):
            ad.authenticode_digest(self.write("unaligned.exe", signed))

    def test_malformed_signature_is_a_clean_error(self):
        cases = {
            "empty-oid": fake_pkcs7("00" * 32, alg_der=der(0x30, der(0x06, b""))),
            "empty-alg": fake_pkcs7("00" * 32, alg_der=der(0x30, b"")),
            "truncated": fake_pkcs7("00" * 32)[:40],
            "garbage": b"\x30\x84\xff\xff\xff\xff" + b"\0" * 20,
        }
        for name, blob in cases.items():
            with self.subTest(name=name):
                p = self.write(name + ".exe", sign_like_signtool(make_pe(), blob=blob))
                with self.assertRaises(ad.PeError):
                    ad.embedded_digest(p)
                rc, _, err = self.run_main("--embedded", p)
                self.assertEqual(rc, 1)
                self.assertTrue(err.startswith("error: "), err)

    def test_missing_folder_is_an_error(self):
        with self.assertRaises(OSError):
            ad.pe_files(os.path.join(self.tmp, "no-such-folder"))

    def test_rejects_table_outside_file(self):
        data = bytearray(make_pe())
        struct.pack_into("<II", data, cert_entry_offset(data), len(data), 64)
        with self.assertRaises(ad.PeError):
            ad.authenticode_digest(self.write("out.exe", bytes(data)))

    def test_embedded_digest(self):
        unsigned = make_pe(plus=True, overlay=b"xy")
        want = ad.authenticode_digest(self.write("u.exe", unsigned))
        signed = self.write("s.exe", sign_like_signtool(unsigned, want))
        self.assertEqual(ad.embedded_digest(signed), ("sha256", want))
        rc, out, _ = self.run_main("--embedded", signed)
        self.assertEqual((rc, out.strip()), (0, "sha256 " + want))
        rc, _, err = self.run_main("--embedded", self.write("u2.exe", unsigned))
        self.assertEqual(rc, 1)
        self.assertIn("no embedded signature", err)

    def test_list_and_check(self):
        root = os.path.join(self.tmp, "stage")
        self.write("stage/Pepite.exe", make_pe(overlay=b"a"))
        self.write("stage/sub/Lib.dll", make_pe(plus=True))
        self.write("stage/readme.txt", b"MZ but not a PE, just text" * 4)
        self.write("stage/a.dll", b"not a PE")
        out = os.path.join(self.tmp, "authenticode.txt")
        self.assertEqual(self.run_main("--list", root, "--out", out)[0], 0)
        with open(out, "rb") as f:
            text = f.read().decode("utf-8")
        self.assertNotIn("\r", text)
        rels = [line.split("  ", 1)[1] for line in text.splitlines()]
        self.assertEqual(rels, ["Pepite.exe", "sub/Lib.dll"])
        self.assertEqual(self.run_main("--check", out, root)[0], 0)

        # signing every file keeps --check green
        for rel in rels:
            p = os.path.join(root, *rel.split("/"))
            data = read_bytes(p)
            with open(p, "wb") as f:
                f.write(sign_like_signtool(data))
        rc, stdout, _ = self.run_main("--check", out, root)
        self.assertEqual(rc, 0, stdout)

        # a changed file, a missing file and an extra PE are all reported
        self.write("stage/Pepite.exe", make_pe(body=b"\xcc" * 0x200))
        os.remove(os.path.join(root, "sub", "Lib.dll"))
        self.write("stage/extra.dll", make_pe())
        rc, stdout, _ = self.run_main("--check", out, root)
        self.assertEqual(rc, 1)
        self.assertIn("digest differs: Pepite.exe", stdout)
        self.assertIn("missing: sub/Lib.dll", stdout)
        self.assertIn("not in the list: extra.dll", stdout)
        self.assertIn("3 problem(s)", stdout)

    def test_check_allow_extra(self):
        # an installation folder: the listed files plus Inno Setup's uninstaller (signed release notes)
        root = os.path.join(self.tmp, "app")
        self.write("app/Pepite.exe", make_pe())
        out = os.path.join(self.tmp, "authenticode.txt")
        self.assertEqual(self.run_main("--list", root, "--out", out)[0], 0)
        self.write("app/unins000.exe", make_pe(overlay=b"u"))
        rc, stdout, _ = self.run_main("--check", out, root)
        self.assertEqual(rc, 1)
        self.assertIn("not in the list: unins000.exe", stdout)
        rc, stdout, _ = self.run_main("--check", out, root, "--allow-extra", "unins000.exe")
        self.assertEqual(rc, 0, stdout)
        self.assertIn("0 problem(s)", stdout)
        # only the named extra: another unknown PE file is still reported, and a listed file is always checked
        self.write("app/other.dll", make_pe())
        self.write("app/Pepite.exe", make_pe(body=b"\xcc" * 0x200))
        rc, stdout, _ = self.run_main("--check", out, root, "--allow-extra", "unins000.exe", "--allow-extra", "Pepite.exe")
        self.assertEqual(rc, 1)
        self.assertIn("not in the list: other.dll", stdout)
        self.assertIn("digest differs: Pepite.exe", stdout)
        with self.assertRaises(SystemExit):
            with redirect_stderr(io.StringIO()):
                ad.main(["--check", out, root, "--allow-extra", "..\\x.exe"])

    def test_bad_list_lines(self):
        os.makedirs(os.path.join(self.tmp, "d"), exist_ok=True)
        h = "a" * 64
        cases = {
            "not-hex": "nothash  x.exe\n",
            "upper": "A" * 64 + "  x.exe\n",
            "short": "a" * 63 + "  x.exe\n",
            "dotdot": h + "  ../x.exe\n",
            "inner-dotdot": h + "  sub/../../x.exe\n",
            "absolute": h + "  /x.exe\n",
            "drive": h + "  C:/x.exe\n",
            "backslash": h + "  sub\\x.exe\n",
            "duplicate": h + "  x.exe\n" + h + "  x.exe\n",
        }
        for name, text in cases.items():
            with self.subTest(name=name):
                bad = self.write(name + ".txt", text.encode("utf-8"))
                rc, _, err = self.run_main("--check", bad, os.path.join(self.tmp, "d"))
                self.assertEqual(rc, 1)
                self.assertIn(name + ".txt:", err)


def signed_candidates():
    """Authenticode-signed (embedded, not catalog) binaries found on Windows and on the windows-latest runner."""
    pf86 = os.environ.get("ProgramFiles(x86)", r"C:\Program Files (x86)")
    found = sorted(glob.glob(os.path.join(pf86, "Windows Kits", "10", "bin", "10.*", "x64", "signtool.exe")))[-1:]
    found += [os.path.join(os.environ[v], "dotnet.exe") for v in ("DOTNET_ROOT",) if v in os.environ]
    found += [shutil.which("dotnet") or "", getattr(sys, "_base_executable", ""), sys.executable]
    out = []
    for p in found:
        if p and os.path.isfile(p) and p not in out and ad.is_pe(p):
            try:
                with open(p, "rb") as f:
                    if ad.pe_layout(f, os.path.getsize(p))[2]:
                        out.append(p)
            except ad.PeError:
                pass
    return out


@unittest.skipUnless(sys.platform == "win32", "Authenticode-signed binaries are looked up on Windows only")
class RealSignedBinaryTest(unittest.TestCase):
    def test_embedded_equals_computed(self):
        files = signed_candidates()
        if not files:
            self.skipTest("no Authenticode-signed binary found (Windows SDK, .NET host, Python)")
        for p in files:
            with self.subTest(file=p):
                alg, embedded = ad.embedded_digest(p)
                self.assertEqual(ad.authenticode_digest(p, alg), embedded)


if __name__ == "__main__":
    unittest.main()
