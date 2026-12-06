"""Unit tests of files_sha256.py (plan certum-signing, iteration 4; stdlib only):
python -I -m unittest discover -s installer/tests -p test_files_sha256.py"""
import hashlib
import io
import os
import shutil
import sys
import tempfile
import unittest
from contextlib import redirect_stderr, redirect_stdout

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))
import files_sha256 as fs  # noqa: E402


class FilesSha256Test(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp()
        self.stage = os.path.join(self.tmp, "stage")
        self.files = {"Pepite.exe": b"exe", "aide\\index.html": b"<html>", "voices\\siwis\\voice.json": b"{}"}
        for rel, data in self.files.items():
            p = os.path.join(self.stage, *rel.split("\\"))
            os.makedirs(os.path.dirname(p), exist_ok=True)
            with open(p, "wb") as f:
                f.write(data)
        self.list = self.write_list("files.sha256", self.files)

    def tearDown(self):
        shutil.rmtree(self.tmp, ignore_errors=True)

    def write_list(self, name, files):
        path = os.path.join(self.tmp, name)
        with open(path, "w", encoding="utf-8", newline="\n") as f:
            for rel in sorted(files):
                f.write("%s  %s\n" % (hashlib.sha256(files[rel]).hexdigest(), rel))
        return path

    def run_main(self, *argv):
        out, err = io.StringIO(), io.StringIO()
        with redirect_stdout(out), redirect_stderr(err):
            rc = fs.main(list(argv))
        return rc, out.getvalue(), err.getvalue()

    def test_exact_match(self):
        self.assertEqual(fs.check(self.list, self.stage), [])
        rc, out, _ = self.run_main("--check", self.list, self.stage)
        self.assertEqual(rc, 0)
        self.assertIn("0 problem(s)", out)

    def test_changed_file(self):
        with open(os.path.join(self.stage, "Pepite.exe"), "ab") as f:
            f.write(b"!")
        self.assertEqual(fs.check(self.list, self.stage), ["sha256 differs: Pepite.exe"])

    def test_missing_and_extra(self):
        os.remove(os.path.join(self.stage, "aide", "index.html"))
        with open(os.path.join(self.stage, "extra.dll"), "wb") as f:
            f.write(b"x")
        self.assertEqual(fs.check(self.list, self.stage), ["missing: aide\\index.html", "not in the list: extra.dll",
                                                           "empty folder (not in the list, would be installed): aide"])
        rc, out, _ = self.run_main("--check", self.list, self.stage)
        self.assertEqual(rc, 1)
        self.assertIn("3 problem(s)", out)

    def test_case_is_exact(self):
        os.rename(os.path.join(self.stage, "Pepite.exe"), os.path.join(self.stage, "pepite.exe"))
        self.assertEqual(fs.check(self.list, self.stage), ["missing: Pepite.exe", "not in the list: pepite.exe"])

    def test_bad_lists(self):
        for body in ("XYZ  a\n", "%s  /abs\n" % ("0" * 64), "%s  a/b\n" % ("0" * 64), "%s  ..\\x\n" % ("0" * 64),
                     "%s  a\n%s  a\n" % ("0" * 64, "1" * 64), "%s  C:\\x\n" % ("0" * 64)):
            p = os.path.join(self.tmp, "bad.sha256")
            with open(p, "w", encoding="utf-8", newline="\n") as f:
                f.write(body)
            with self.assertRaises(fs.ListError, msg=body):
                fs.read_list(p)
            self.assertEqual(self.run_main("--check", p, self.stage)[0], 2)

    def test_empty_list_is_a_problem(self):
        p = os.path.join(self.tmp, "empty.sha256")
        open(p, "w").close()
        shutil.rmtree(self.stage)
        os.makedirs(self.stage)
        self.assertEqual(len(fs.check(p, self.stage)), 1)

    def test_empty_folder_is_a_problem(self):
        os.makedirs(os.path.join(self.stage, "vide", "sous"))
        self.assertEqual(fs.check(self.list, self.stage),
                         ["empty folder (not in the list, would be installed): vide",
                          "empty folder (not in the list, would be installed): vide\\sous"])
        os.makedirs(os.path.join(self.stage, "voices", "autre"))       # an empty folder beside listed files
        self.assertIn("empty folder (not in the list, would be installed): voices\\autre",
                      fs.check(self.list, self.stage))

    def test_except_skips_the_content_only(self):
        with open(os.path.join(self.stage, "Pepite.exe"), "ab") as f:
            f.write(b"+signature")
        self.assertEqual(fs.check(self.list, self.stage, ["Pepite.exe"]), [])
        rc, out, _ = self.run_main("--check", self.list, self.stage, "--except", "Pepite.exe")
        self.assertEqual(rc, 0, out)
        os.remove(os.path.join(self.stage, "Pepite.exe"))
        self.assertEqual(fs.check(self.list, self.stage, ["Pepite.exe"]), ["missing: Pepite.exe"])
        self.assertEqual(fs.check(self.list, self.stage, ["nope.dll", "Pepite.exe"])[0], "--except nope.dll: not in the list")

    def test_bad_arguments(self):
        self.assertEqual(self.run_main("--check", self.list, os.path.join(self.tmp, "nope"))[0], 2)
        self.assertEqual(self.run_main("--changed", self.list, os.path.join(self.tmp, "nope"))[0], 2)

    def test_changed(self):
        signed = dict(self.files, **{"Pepite.exe": b"exe+signature"})
        b = self.write_list("files-signed.sha256", signed)
        self.assertEqual(fs.changed(self.list, b), (["Pepite.exe"], []))
        rc, out, _ = self.run_main("--changed", self.list, b)
        self.assertEqual((rc, out), (0, "Pepite.exe\n"))

    def test_changed_needs_same_paths(self):
        b = self.write_list("other.sha256", dict(self.files, **{"new.dll": b"n"}))
        paths, problems = fs.changed(self.list, b)
        self.assertEqual(problems, ["only in other.sha256: new.dll"])
        self.assertEqual(self.run_main("--changed", self.list, b)[0], 1)

    @unittest.skipUnless(hasattr(os, "symlink"), "no symlinks")
    def test_link_refused(self):
        try:
            os.symlink(os.path.join(self.stage, "Pepite.exe"), os.path.join(self.stage, "link.exe"))
        except OSError:
            self.skipTest("cannot create a symlink here (Windows without the privilege)")
        with self.assertRaises(fs.ListError):
            fs.check(self.list, self.stage)


if __name__ == "__main__":
    unittest.main()
