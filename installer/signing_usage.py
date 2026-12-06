#!/usr/bin/env python3
"""Monthly signature ledger (plan certum-signing, iteration 3). Stdlib only; run with ``python -I``.

    python -I installer/signing_usage.py count  --ledger <csv> [--month YYYY-MM]
    python -I installer/signing_usage.py check  --ledger <csv> --planned N [--limit 5000] [--force] [--create]
                                                [--month YYYY-MM]
    python -I installer/signing_usage.py append --ledger <csv> --mode canary|dir|one --file <relative name>
                                                --result pending|ok|failed [--tsa <url>] [--attempt N]

The certificate's cloud key allows at most ``limit`` (5 000) signatures per calendar month. ``sign_local.ps1`` writes a
``pending`` row **before** every ``signtool sign`` call and an ``ok`` / ``failed`` row after it, so a signature can never
go unrecorded (a run killed between the two leaves its ``pending`` row, which counts). Failed attempts count too (a
timestamp failure happens after the signature was made): the count errs on the high side. The ledger is kept
**outside the repository** (``sign_local.ps1`` takes it from ``-Ledger`` or the ``PEPITE_SIGN_LEDGER`` environment
variable); rows hold no full path and no certificate subject.

Columns: ``utc,local_date,mode,file,result,tsa,attempt``. Counting: a ``pending`` row is one signing operation, in the
month of its ``local_date`` (the machine's local time); the ``ok`` / ``failed`` row that closes it (same mode, file,
timestamp server and attempt) is not counted again; an ``ok`` / ``failed`` row without an open ``pending`` row (a row
written by hand) counts on its own. Rows are only ever appended.

``check`` refuses (exit 2) when the ledger's folder is missing, when the ledger itself is missing (unless ``--create``:
the first use, on purpose), or when it cannot be opened for appending (read-only, locked): a signing run must be able to
record every signature before it makes the first one. It then prints « Signatures ce mois : N / 5000 », warns from
``WARN_AT`` (4 000) and refuses (exit 1) when N + planned exceeds ``CAP`` (4 900: a margin under the limit) unless
``--force``. ``planned`` is an estimate (files + canary, and room for retries); ``sign_local.ps1`` also stops before an
attempt that would take the running total over the cap. Exit codes: 0 fine, 1 refused, 2 bad arguments or ledger
unusable.
"""
import argparse
import csv
import datetime
import os
import sys

HEADER = ["utc", "local_date", "mode", "file", "result", "tsa", "attempt"]
MODES = ("canary", "dir", "one")
RESULTS = ("pending", "ok", "failed")
LIMIT = 5000
WARN_AT = 4000
CAP = 4900


class LedgerError(Exception):
    pass


def read_rows(path):
    """The ledger's rows as dicts ([] when the file does not exist yet)."""
    if not os.path.exists(path):
        return []
    with open(path, encoding="utf-8-sig", newline="") as f:
        reader = csv.reader(f)
        head = next(reader, None)
        if head != HEADER:
            raise LedgerError(f"{path}: not a signature ledger (header {head!r}, expected {','.join(HEADER)})")
        rows = []
        for n, r in enumerate(reader, start=2):
            if not r:
                continue
            if len(r) != len(HEADER):
                raise LedgerError(f"{path}: line {n} has {len(r)} fields, expected {len(HEADER)}")
            rows.append(dict(zip(HEADER, r)))
        return rows


def month_count(rows, month):
    """Signing operations whose local date falls in ``month`` (``YYYY-MM``); see the module doc for the pairing."""
    open_pending = {}
    count = 0
    for r in rows:
        key = (r["mode"], r["file"], r["tsa"], r["attempt"])
        if r["result"] == "pending":
            open_pending[key] = open_pending.get(key, 0) + 1
            count += r["local_date"][:7] == month
        elif open_pending.get(key):
            open_pending[key] -= 1        # closes its pending row: already counted
        else:
            count += r["local_date"][:7] == month
    return count


def decide(count, planned, limit=LIMIT, warn_at=WARN_AT, cap=CAP, force=False):
    """(ok, messages) for a run that will use up to ``planned`` more signatures this month."""
    msgs = [f"Signatures ce mois : {count} / {limit}"]
    if count >= warn_at:
        msgs.append(f"WARNING: {count} signatures this month already (warning from {warn_at}, limit {limit})")
    if count + planned > cap:
        if force:
            msgs.append(f"WARNING: {count} + {planned} planned > {cap} (margin under {limit}): going on (-Force)")
        else:
            msgs.append(f"refused: {count} + {planned} planned (an estimate) > {cap} (margin under the monthly limit "
                        f"{limit}); wait for next month, or re-run with -Force if you are sure")
            return False, msgs
    return True, msgs


def check_name(name):
    """A ledger file name is relative (no drive, no leading separator, no ``..``) and holds no newline."""
    if not name or "\n" in name or "\r" in name:
        raise LedgerError("empty file name or newline in it")
    if os.path.isabs(name) or name[1:2] == ":" or name.startswith(("\\", "/")) or ".." in name.replace("\\", "/").split("/"):
        raise LedgerError(f"the ledger takes a relative file name, not a path: {name}")
    return name


def ensure_usable(path, create=False):
    """Refuse a ledger that could not record the run's signatures; create it (header only) with ``create``."""
    folder = os.path.dirname(os.path.abspath(path))
    if not os.path.isdir(folder):
        raise LedgerError(f"the ledger's folder does not exist: {folder}")
    if not os.path.exists(path):
        if not create:
            raise LedgerError(f"no ledger at {path}: give the existing one, or create it on purpose (-NewLedger)")
        with open(path, "x", encoding="utf-8", newline="") as f:
            csv.writer(f, lineterminator="\n").writerow(HEADER)
    rows = read_rows(path)
    with open(path, "a", encoding="utf-8", newline=""):   # writable now (read-only or locked: OSError)
        pass
    return rows


def append(path, mode, name, result, tsa="-", attempt=1, now=None):
    if mode not in MODES:
        raise LedgerError(f"mode {mode!r}: expected one of {', '.join(MODES)}")
    if result not in RESULTS:
        raise LedgerError(f"result {result!r}: expected one of {', '.join(RESULTS)}")
    check_name(name)
    read_rows(path)   # refuse to append to something that is not a ledger
    now = now or datetime.datetime.now(datetime.timezone.utc)
    local = now.astimezone()
    new = not os.path.exists(path)
    with open(path, "a", encoding="utf-8", newline="") as f:
        w = csv.writer(f, lineterminator="\n")
        if new:
            w.writerow(HEADER)
        w.writerow([now.strftime("%Y-%m-%dT%H:%M:%SZ"), local.strftime("%Y-%m-%d"), mode, name, result,
                    tsa or "-", str(int(attempt))])


def this_month():
    return datetime.datetime.now().astimezone().strftime("%Y-%m")


def main(argv=None):
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = p.add_subparsers(dest="cmd", required=True)
    c = sub.add_parser("count")
    c.add_argument("--ledger", required=True)
    c.add_argument("--month")
    k = sub.add_parser("check")
    k.add_argument("--ledger", required=True)
    k.add_argument("--planned", type=int, required=True)
    k.add_argument("--limit", type=int, default=LIMIT)
    k.add_argument("--force", action="store_true")
    k.add_argument("--create", action="store_true", help="create a missing ledger (first use, on purpose)")
    k.add_argument("--month")
    a = sub.add_parser("append")
    a.add_argument("--ledger", required=True)
    a.add_argument("--mode", required=True)
    a.add_argument("--file", required=True)
    a.add_argument("--result", required=True)
    a.add_argument("--tsa", default="-")
    a.add_argument("--attempt", type=int, default=1)
    o = p.parse_args(argv)
    try:
        if o.cmd == "append":
            append(o.ledger, o.mode, o.file, o.result, o.tsa, o.attempt)
            return 0
        month = o.month or this_month()
        if o.cmd == "count":
            print(month_count(read_rows(o.ledger), month))
            return 0
        count = month_count(ensure_usable(o.ledger, o.create), month)
        cap = o.limit - (LIMIT - CAP)
        ok, msgs = decide(count, o.planned, limit=o.limit, warn_at=min(WARN_AT, cap), cap=cap, force=o.force)
        for m in msgs:
            print(m)
        return 0 if ok else 1
    except (LedgerError, OSError) as e:
        print(f"signature ledger: {e}", file=sys.stderr)
        return 2


if __name__ == "__main__":
    sys.exit(main())
