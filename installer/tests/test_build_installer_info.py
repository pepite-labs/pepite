"""Unit test of ConvertTo-SignedBuildInfo in build_installer.ps1 (plan certum-signing, iteration 7: the signed
BUILD-INFO.txt replaces the CI's « forbidden-term pass … SKIPPED » line instead of adding a contradictory one). The
function is cut out of the script between its BEGIN / END markers and run by Windows PowerShell (or pwsh); skipped
where neither exists. python -I -m unittest discover -s installer/tests -p test_build_installer_info.py"""
import json
import os
import re
import shutil
import subprocess
import tempfile
import unittest

SCRIPT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "build_installer.ps1")
SHELL = shutil.which("powershell") or shutil.which("pwsh")
SHA = "ab" * 32
CI = [
    "Pepite 0.11.4", "commit " + "c" * 40, "commit date (TouchDate/TouchTime, UTC) 2026-12-08 10:00:00",
    "runner image win25 20261201.1 (Windows X64)",
    "forbidden-term pass of the release lint: SKIPPED (-NoForbiddenList: CI build; the full lint runs on the local "
    "rebuild before publishing)",
    "size report compared with: none", "prediction.sqlite " + "d" * 64, "installer " + SHA,
]


def function_text():
    with open(SCRIPT, encoding="utf-8-sig") as f:
        text = f.read()
    m = re.search(r"^# BEGIN ConvertTo-SignedBuildInfo\b.*?^# END ConvertTo-SignedBuildInfo$", text, re.S | re.M)
    assert m, "markers of ConvertTo-SignedBuildInfo not found in build_installer.ps1"
    return m.group(0)


def ps_quote(path):
    """A path inside a PowerShell single-quoted string: ' doubled (a temp folder may contain one)."""
    return path.replace("'", "''")


@unittest.skipUnless(SHELL, "Windows PowerShell / pwsh not found")
class SignedBuildInfoTest(unittest.TestCase):
    def convert(self, lines):
        tmp = tempfile.mkdtemp()
        try:
            src, out = os.path.join(tmp, "BUILD-INFO.txt"), os.path.join(tmp, "out.json")
            with open(src, "w", encoding="utf-8", newline="\n") as f:     # read as -Sign reads the CI's record
                f.write("\n".join(lines) + "\n")
            ps = os.path.join(tmp, "t.ps1")
            with open(ps, "w", encoding="utf-8-sig") as f:      # BOM: Windows PowerShell 5.1 reads it as UTF-8
                f.write("$ErrorActionPreference = 'Stop'\n" + function_text() + "\n"
                        "$ri = @([IO.File]::ReadAllLines('%s', [Text.Encoding]::UTF8))\n"
                        "$r = @(ConvertTo-SignedBuildInfo $ri)\n"
                        "$utf8 = New-Object Text.UTF8Encoding $false\n"
                        "[IO.File]::WriteAllText('%s', (ConvertTo-Json -InputObject $r), $utf8)\n"
                        % (ps_quote(src), ps_quote(out)))
            p = subprocess.run([SHELL, "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", ps],
                               capture_output=True, text=True, timeout=120)
            self.assertEqual(p.returncode, 0, p.stdout + p.stderr)
            with open(out, encoding="utf-8") as f:
                return json.load(f)
        finally:
            shutil.rmtree(tmp, ignore_errors=True)

    def test_the_skipped_line_is_replaced_in_place_and_the_installer_line_dropped(self):
        got = self.convert(CI)
        forbidden = [l for l in got if "forbidden-term" in l]
        self.assertEqual(len(forbidden), 1, got)
        self.assertNotIn("SKIPPED", forbidden[0])
        self.assertIn("done on the maintainer's PC, on the unsigned CI stage before signing", forbidden[0])
        self.assertEqual(got.index(forbidden[0]), CI.index(CI[4]))          # same place as the CI's line
        self.assertNotIn("installer " + SHA, got)
        self.assertEqual([l for l in got if l != forbidden[0]], [l for l in CI if l not in (CI[4], CI[-1])])

    def test_a_record_without_the_line_still_gets_the_local_result(self):
        got = self.convert([l for l in CI if "forbidden-term" not in l])
        self.assertEqual(len([l for l in got if "forbidden-term pass" in l]), 1, got)
        self.assertTrue(got[-1].startswith("forbidden-term pass of the release lint: done"))


if __name__ == "__main__":
    unittest.main()
