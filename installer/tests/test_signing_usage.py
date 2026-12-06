"""Unit tests of signing_usage.py (plan certum-signing, iteration 3; stdlib only):
python -I -m unittest discover -s installer/tests -p test_signing_usage.py"""
import datetime
import io
import os
import shutil
import stat
import sys
import tempfile
import unittest
from contextlib import redirect_stderr, redirect_stdout

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))
import signing_usage as su  # noqa: E402


class SigningUsageTest(unittest.TestCase):
    def setUp(self):
        self.dir = tempfile.mkdtemp(prefix="sign-ledger-")
        self.ledger = os.path.join(self.dir, "usage.csv")

    def tearDown(self):
        shutil.rmtree(self.dir, ignore_errors=True)

    def write(self, text):
        with open(self.ledger, "w", encoding="utf-8", newline="") as f:
            f.write(text)

    def test_missing_ledger_counts_zero(self):
        self.assertEqual(su.month_count(su.read_rows(self.ledger), "2026-12"), 0)

    def test_month_count_uses_local_date_and_counts_failures(self):
        self.write("utc,local_date,mode,file,result,tsa,attempt\n"
                   "2026-11-30T23:30:00Z,2026-12-01,canary,x.exe,ok,http://t,1\n"   # local date wins over UTC
                   "2026-12-06T10:00:00Z,2026-12-06,dir,Pepite.exe,failed,http://t,1\n"
                   "2026-12-06T10:00:05Z,2026-12-06,dir,Pepite.exe,ok,http://u,4\n"
                   "2026-12-31T23:30:00Z,2027-01-01,one,setup.exe,ok,http://t,1\n"
                   "2026-11-15T10:00:00Z,2026-11-15,dir,a.dll,ok,http://t,1\n")
        rows = su.read_rows(self.ledger)
        self.assertEqual(su.month_count(rows, "2026-12"), 3)
        self.assertEqual(su.month_count(rows, "2026-11"), 1)
        self.assertEqual(su.month_count(rows, "2027-01"), 1)

    def test_bad_header_refused(self):
        self.write("date,file\n2026-12-06,x\n")
        with self.assertRaises(su.LedgerError):
            su.read_rows(self.ledger)

    def test_short_row_refused(self):
        self.write("utc,local_date,mode,file,result,tsa,attempt\n2026-12-06T10:00:00Z,2026-12-06,dir\n")
        with self.assertRaises(su.LedgerError):
            su.read_rows(self.ledger)

    def test_append_creates_header_and_appends(self):
        now = datetime.datetime(2026, 12, 6, 15, 0, tzinfo=datetime.timezone.utc)
        su.append(self.ledger, "canary", "canary-Predict.Core.dll", "ok", "http://time.certum.pl", 1, now=now)
        su.append(self.ledger, "dir", "Pepite.exe", "failed", "http://time.certum.pl", 2, now=now)
        with open(self.ledger, encoding="utf-8") as f:
            lines = f.read().splitlines()
        self.assertEqual(lines[0], ",".join(su.HEADER))
        self.assertEqual(len(lines), 3)
        self.assertTrue(lines[1].startswith("2026-12-06T15:00:00Z,"))
        self.assertTrue(lines[2].endswith(",dir,Pepite.exe,failed,http://time.certum.pl,2"))
        self.assertEqual(len(su.read_rows(self.ledger)), 2)

    def test_append_refuses_paths_and_bad_values(self):
        for name in ("C:\\stage\\Pepite.exe", "\\Pepite.exe", "/tmp/x.dll", "..\\x.dll", "a/../b.dll", ""):
            with self.assertRaises(su.LedgerError, msg=name):
                su.append(self.ledger, "dir", name, "ok")
        with self.assertRaises(su.LedgerError):
            su.append(self.ledger, "batch", "x.dll", "ok")
        with self.assertRaises(su.LedgerError):
            su.append(self.ledger, "dir", "x.dll", "maybe")
        self.assertFalse(os.path.exists(self.ledger))
        su.append(self.ledger, "dir", "sub\\x.dll", "ok")   # a relative path inside the stage is fine

    def test_pending_rows_count_once(self):
        self.write("utc,local_date,mode,file,result,tsa,attempt\n"
                   "2026-12-06T15:45:00Z,2026-12-06,canary,test-pepite.exe,ok,http://t,1\n"      # by hand: counts
                   "2026-12-06T16:00:00Z,2026-12-06,dir,a.dll,pending,http://t,1\n"
                   "2026-12-06T16:00:01Z,2026-12-06,dir,a.dll,failed,http://t,1\n"               # closes it
                   "2026-12-06T16:00:02Z,2026-12-06,dir,a.dll,pending,http://t,2\n"
                   "2026-12-06T16:00:03Z,2026-12-06,dir,a.dll,ok,http://t,2\n"
                   "2026-12-06T16:00:04Z,2026-12-06,dir,b.dll,pending,http://t,1\n")             # run killed: counts
        self.assertEqual(su.month_count(su.read_rows(self.ledger), "2026-12"), 4)

    def test_pending_in_one_month_closed_in_the_next(self):
        self.write("utc,local_date,mode,file,result,tsa,attempt\n"
                   "2026-12-31T22:59:59Z,2026-12-31,dir,a.dll,pending,http://t,1\n"
                   "2026-12-31T23:00:01Z,2027-01-01,dir,a.dll,ok,http://t,1\n")
        rows = su.read_rows(self.ledger)
        self.assertEqual((su.month_count(rows, "2026-12"), su.month_count(rows, "2027-01")), (1, 0))

    def test_check_refuses_missing_folder_and_missing_ledger(self):
        with redirect_stderr(io.StringIO()):
            self.assertEqual(su.main(["check", "--ledger", os.path.join(self.dir, "nope", "u.csv"), "--planned", "1"]), 2)
            self.assertEqual(su.main(["check", "--ledger", os.path.join(self.dir, "nope", "u.csv"), "--planned", "1",
                                      "--create"]), 2)
            self.assertEqual(su.main(["check", "--ledger", self.ledger, "--planned", "1"]), 2)
        self.assertFalse(os.path.exists(self.ledger))
        with redirect_stdout(io.StringIO()):
            self.assertEqual(su.main(["check", "--ledger", self.ledger, "--planned", "1", "--create"]), 0)
        with open(self.ledger, encoding="utf-8") as f:
            self.assertEqual(f.read(), ",".join(su.HEADER) + "\n")

    def test_check_refuses_read_only_ledger(self):
        self.write(",".join(su.HEADER) + "\n")
        os.chmod(self.ledger, stat.S_IREAD)
        try:
            with redirect_stderr(io.StringIO()):
                self.assertEqual(su.main(["check", "--ledger", self.ledger, "--planned", "1"]), 2)
        finally:
            os.chmod(self.ledger, stat.S_IREAD | stat.S_IWRITE)

    def test_decide_thresholds(self):
        ok, msgs = su.decide(10, 14)
        self.assertTrue(ok)
        self.assertEqual(msgs, ["Signatures ce mois : 10 / 5000"])
        ok, msgs = su.decide(4000, 14)
        self.assertTrue(ok)
        self.assertIn("WARNING", msgs[1])
        ok, _ = su.decide(4886, 14)          # 4900 exactly: allowed
        self.assertTrue(ok)
        ok, msgs = su.decide(4887, 14)
        self.assertFalse(ok)
        self.assertIn("refused", msgs[-1])
        ok, msgs = su.decide(4887, 14, force=True)
        self.assertTrue(ok)
        self.assertIn("-Force", msgs[-1])

    def test_cli_check(self):
        self.write("utc,local_date,mode,file,result,tsa,attempt\n" +
                   "".join(f"2026-12-06T10:00:00Z,2026-12-06,dir,f{i}.dll,ok,-,1\n" for i in range(4890)))
        out = io.StringIO()
        with redirect_stdout(out):
            rc = su.main(["check", "--ledger", self.ledger, "--planned", "21", "--month", "2026-12"])
        self.assertEqual(rc, 1)
        self.assertIn("Signatures ce mois : 4890 / 5000", out.getvalue())
        with redirect_stdout(io.StringIO()):
            self.assertEqual(su.main(["check", "--ledger", self.ledger, "--planned", "10", "--month", "2026-12"]), 0)
            self.assertEqual(su.main(["check", "--ledger", self.ledger, "--planned", "21", "--month", "2027-01"]), 0)
        out = io.StringIO()
        with redirect_stdout(out):
            self.assertEqual(su.main(["count", "--ledger", self.ledger, "--month", "2026-12"]), 0)
        self.assertEqual(out.getvalue().strip(), "4890")


if __name__ == "__main__":
    unittest.main()
