# Build & run

## Prerequisites

- **.NET SDK** — exactly the version pinned in [`global.json`](../global.json) (10.0.115, `rollForward: disable`: the
  SDK patch fixes the bundled runtime packs of a self-contained publish, 10.0.15 here, which THIRD-PARTY-NOTICES.txt
  names; the CI installs the same SDK and checks `dotnet --version`, so a local rebuild matches the CI one).
  The projects target `net10.0` / `net10.0-windows` (.NET 10 LTS, since 0.10.2). A portable SDK unpacked in a folder
  works too: call its `dotnet.exe` by path, or put that folder first in `PATH` for the session (`build_installer.ps1`
  calls `dotnet` from `PATH`). No `DOTNET_ROLL_FORWARD` is needed any more. The framework-dependent exes it builds
  (`Predict.Cli.exe`, `Predict.Eval.exe`, the `Pepite.exe` of a dev build that `render_help_images.ps1` starts) do not
  search `PATH` for the runtime: with a portable SDK also set `DOTNET_ROOT` to that folder for the session, or run
  `dotnet <the .dll>` instead (`dotnet run` works as is).
  Control-flow Enforcement Technology (CET shadow stacks): .NET 10 marks the app CET-compatible by default and we keep
  that default. Fallback if a third-party DLL loaded in the process (a voice engine, an injected hook) crashes on a
  CET-enabled CPU: `<CETCompat>false</CETCompat>` in `Predict.Keyboard.csproj`, then rebuild.
- **Python 3.12** (standard library only for the build and test scripts — uses `sqlite3`); run scripts with `python -I`.
- **Lexique 3.83** — only to rebuild the word base (maintainers, § 1): `Lexique383.tsv` from <http://www.lexique.org>
  (CC BY-SA 4.0). Not committed.
- NuGet access on first build (restores `Microsoft.Data.Sqlite`).

## 0. Get the prebuilt data (default)

The word base and the other data are **provided already built** (owner decision 2026-11-16): a normal build — a
developer, the GitHub Actions « app » workflow — does not rebuild them. One command downloads the data release
(`src\Data.Build\data-release.lock.json`: GitHub Release `data-2026.12` of `pepite-labs/pepite`), checks every asset's
SHA-256 and size, unpacks it into `src\Data.Build\out\` and checks the word base with `verify_data_pack.py`:

```
python -I src\Data.Build\fetch_data_release.py --cache <work>\data-cache
```

| Asset | Unpacked into `out\` | Licence |
|---|---|---|
| `pepite-data-2026.11.1.zip` | `prediction.sqlite`, `prediction-SOURCES.txt`, `spelling.sqlite` + `spelling\`, `grammar.sqlite` + `grammar\` | CC BY-SA 4.0 + MPL-2.0 |
| `pictos-arasaac-2026-11-08-2026-12-10.zip` | `pictos.sqlite`, `ARASAAC-LICENCE.txt` | CC BY-NC-SA 4.0 (separate component) |
| `noms-2026.3.zip` | `noms-pack\noms\` | CC BY 4.0 |
| `fonts-2026.11.zip` | `fonts\` | OFL 1.1 |
| `espeak-ng-win-x64-724808c5.zip` | `espeak\` | GPL-3.0-or-later |
| `espeak-ng-<commit>.tar.gz` | kept as a file (the source offer; `build_installer.ps1 -EspeakSourceArchive`) | GPL-3.0-or-later |
| `voice-siwis-cf910fb5.zip`, `voice-pierre-cf910fb5.zip` | `voices\siwis\`, `voices\pierre\` | CC BY 4.0 / CC BY-SA 4.0 |

`--from <dir>` takes local copies of the assets instead of downloading; `--list` prints the plan; `--only <asset>`
fetches one asset; an existing file in `out\` is never overwritten without `--replace`. Only the Visual C++ runtime is
not in the data release: `stage_vcruntime.ps1` copies it from the build machine (§ 2). A maintainer makes a new data
release with `package_data_release.py` (§ 1i).

Pack `pepite-data` 2026.11.1: `prediction.sqlite` (CC BY-SA 4.0 data, 149.3 MB, SHA-256 `1ea686f1…2992`) with its
`prediction-SOURCES.txt`; `spelling.sqlite` (MPL-2.0, 140 KB, SHA-256 `0633b963…acda9`) and `grammar.sqlite` (MPL-2.0),
each with its notices. 2026.11.1 only moved the spelling tables out of `prediction.sqlite` (pack 2026.11,
`f53f1ab6…e254`, held them) into their own MPL-2.0 file: same words and n-grams, same results. The « Noms propres » pack, the pictures,
fonts, espeak-ng and voices keep their own fetch / build scripts (§ 1c–1h).

## 1. Maintainers: rebuilding the word base (optional)

Only to make a new data pack (the future manual « data » workflow): § 1–1b3 rebuild `prediction.sqlite` and
`grammar.sqlite` from the pinned inputs; then update `data-pack.lock.json` with the new SHA-256s.

### 1a. Build the lexicon DB

```
python -I src/Data.Build/build_db.py /path/to/Lexique383.tsv src/Data.Build/out/prediction.sqlite
```

Produces `prediction.sqlite` (~8 MB, ~125 k French forms): table `words(ortho, lemma, cgram, phon, freq)`.
The runtime library computes the phonetic key itself, so this step is just a clean import.

### 1b. Add the context (bigram + trigram) model

Download one or more open French corpora and train n-grams into the same DB. Good choices:
**Tatoeba** `fra_sentences.tsv` (CC-BY, conversational) from
<https://downloads.tatoeba.org/exports/per_language/fra/>, and **Leipzig** `fra_news_2023_1M-sentences.txt`
from <https://wortschatz.uni-leipzig.de/en/download/French> (CC BY; the provider states no version). The pinned
inputs and the corpus experiment are in § 1b1.

```
python -I src/Data.Build/build_ngrams.py src/Data.Build/out/prediction.sqlite         /path/to/fra_sentences.tsv /path/to/fra_news_2023_1M-sentences.txt --min2 3 --min3 3
```

Adds tables `bigrams(prev, word, c)` and `trigrams(p2, p1, word, c)`. Optionally also add **4-grams**
(3 words of context) with a second pass:

```
python -I src/Data.Build/build_4grams.py src/Data.Build/out/prediction.sqlite <corpus...> --min 4
```

Adds `fourgrams(p3, p2, p1, word, c)`. The engine then ranks candidates by `P(word | up to three previous
words)` (4-gram → trigram → bigram → unigram stupid-backoff); without any n-grams it falls back to frequency.
The n-gram *counts* are statistics derived from the corpora — the corpora themselves are not redistributed.
With the written corpora (≈ 39.5 M tokens: Leipzig news 2023, Tatoeba, Vikidia, public-domain children's books; § 1b1)
the DB is ≈ 150 MB (within the resource budget). 4-grams help most when the text resembles the training corpus (see evaluation.md).
Both builders fold « œ » → « oe » and « æ » → « ae » in each token (Lexique spells « coeur »), as the engine does with
the context words.

### 1b1. Corpus build: pinned inputs, held-out sets, samples (plan corpus-light)

Every corpus input is pinned in `src\Data.Build\data.lock.json` (URL, version, SHA-256, size, licence, credit, use,
public). The bulk files live in a work folder outside the repository, named by `PEPITE_CORPUS_WORK` (no default).
Network jobs make one request every 2 s; jobs on the work disk run one at a time.

```
set PEPITE_CORPUS_WORK=<work>\corpus-work
python -I src\Data.Build\corpus\fetch_corpus.py adopt <id> <local file> [--archive]   # an input already on disk (recorded in <work>\local-paths.json)
python -I src\Data.Build\corpus\fetch_corpus.py fetch            # missing pinned files (resumable, never overwrites, stops on a mismatch)
python -I src\Data.Build\corpus\fetch_corpus.py pin-new          # first pin of a reviewed input (Gutendex snapshot, books)
python -I src\Data.Build\corpus\fetch_corpus.py books            # Gutendex snapshot -> corpus\pd-books.tsv + book entries in the lock
python -I src\Data.Build\corpus\fetch_corpus.py verify           # re-hash everything; exit 1 on a mismatch or a gap
python -m venv <work>\venv-corpus
<work>\venv-corpus\Scripts\python -m pip install --require-hashes --only-binary :all: -r src\Data.Build\requirements-corpus.txt
<work>\venv-corpus\Scripts\python -I src\Data.Build\corpus\prepare_corpus.py extract   # Vikidia <p> text + Gutenberg books
python -I src\Data.Build\corpus\prepare_corpus.py split          # Vikidia hash bucket, books by role (stops on a held-out id in training)
python -I src\Data.Build\corpus\prepare_corpus.py heldout        # E1, E2, E3, W, S-unseen + manifest.json (seen sentences dropped)
python -I src\Data.Build\corpus\prepare_corpus.py sample         # A1 / D1 samples of the same token mass
python -I src\Data.Build\corpus\prepare_corpus.py full           # Phase 2: full D input list (full\D.list), books capped at 20 %
python -I src\Data.Build\corpus\db_checks.py <db> --json <out>   # rows, OCR-noise mass, passé-simple mass
python -I src\Data.Build\corpus\compare_runs.py <work>\corpus-light\runs   # paired Δ KSS, bootstrap, verdict -> results.md
python -I src\Data.Build\corpus\write_sources.py --out <dir>\prediction-SOURCES.txt   # credits of a release DB, from the lock
python -I -m unittest discover -s src\Data.Build\corpus\tests
```

`pd-books.tsv` keeps a Gutendex « children » book only when every author and every translator died in 1955 or earlier,
and drops a translation without a named translator, then (owner review) adult fiction, textbooks / manuals / word lists
and pre-1835 spellings (role `excluded-content`, reason column); its `role` column holds the seeded held-out picks (E1) and the
training lists. `libzim` (GPL-3.0-or-later) is a build-time tool only and never ships. Outputs, held-out sets and
manifests stay in `<work>` and are never committed. Design: [data-pipeline-design.md](../design/data-pipeline-design.md)
§ 5 (plan corpus-light).

### 1b2. Build the spelling reference (`spelling.sqlite`, 0.8.3, D12)

After 1 and 1b (it reads the `words` table of the finished database):

```
set PREDICT_GRAMMALECTE_RAW=%PREDICT_BUILD_DIR%\grammalecte-raw
python -I src\Data.Build\build_spelling_ref.py fetch                 # French.lex at the pinned commit, SHA-256 checked (20 MB)
python -I src\Data.Build\build_spelling_ref.py build                 # reads out\prediction.sqlite -> out\spelling.sqlite + out\spelling\
python -I -m unittest discover -s src\Data.Build -p test_build_spelling_ref.py
```

`fetch --from <French.lex>` copies a local copy instead (same SHA-256 required). The pinned file is Grammalecte's
« Lexique simplifié » v7.7 (MPL-2.0), commit `08511c2…` of the GitHub mirror Pofilo/grammalecte (Grammalecte 2.3.0). The
build writes `spelling_unlisted(ortho)` — the letters-only lexicon forms French.lex lacks, also after « oe » → « œ »
(3 836 of 125 348: « yeah », « team », « mam », « till ») — and `spelling_source` (source, SHA-256, counts) into
`spelling.sqlite` (reproducible with the same Python / SQLite versions, recorded in its SOURCE.txt), with `spelling\SOURCE.txt` and `spelling\MPL-2.0.txt`: the table is MPL-2.0 data
derived from French.lex, so it is kept out of the CC BY-SA `prediction.sqlite` (publication cleanup, 2026-11-16; a
database that still holds the old tables loses them here and is VACUUMed). The engine reads `spelling.sqlite` next to the
database, else the old tables of the database. Without either, every lexicon form is ✓ as in 0.8.2. Prediction does not read it. The plan 10D morphology table reads the same
pinned file (`read_lex`).

### 1b3. Build the grammar morphology table (`grammar.sqlite`, plan 11 / 10D-0, optional)

After 1b2 (it reads the `words` table and the same pinned French.lex; pins in `src\Data.Build\grammar.lock.json`):

```
set PREDICT_GRAMMALECTE_RAW=%PREDICT_BUILD_DIR%\grammalecte-raw
python -I src\Data.Build\build_grammar.py fetch                     # the 4 pinned files, SHA-256 checked
python -I src\Data.Build\build_grammar.py check-official            # optional (O1): compares with grammalecte.net, never blocks
python -I src\Data.Build\build_grammar.py build                     # -> src\Data.Build\out\grammar.sqlite + out\grammar\
python -I src\Data.Build\build_grammar.py mapping-report --lexique \path\to\Lexique383.tsv --report <work>\grammar\mapping-report.txt
python -I -m unittest discover -s src\Data.Build -p test_build_grammar.py
```

`fetch-archive --dest <work>\grammar\archive` downloads the pinned tarball once and keeps it (SHA-256 checked); `fetch
--from-archive <tarball>` then reads the four files from it by name, so the build does not need the mirror. `fetch --from-dir <dir>` copies from an extracted copy of the pinned archive (`codeload.github.com/Pofilo/grammalecte/tar.gz/08511c2…`,
SHA-256 `065affe4…a077`) instead of downloading; every file must have its pinned SHA-256. `build` is byte-reproducible (it
prints the SHA-256 of the file: two runs must agree) and writes `out\grammar\SOURCE.txt` and `out\grammar\MPL-2.0.txt`
(from `licenses\mpl-2.0\LICENSE.txt`) — ship both next to `grammar.sqlite` (MPL-2.0). `mapping-report` exits 1 when number
on N/A or person on finite verbs agree with Lexique less than 95 % (a decoding bug). Format and numbers:
[data-pipeline-design.md](../design/data-pipeline-design.md) § 8. In 10D-0 the app does not load it yet (10D-1 does).

The grammar test sets (test text only, never committed; plan 11 Q4) go into `<work>\grammar-sets\` — one network job, one
request at a time:

```
python -I src\Data.Build\build_grammar_sets.py fetch --out <work>\grammar-sets
python -I src\Data.Build\build_grammar_sets.py build --out <work>\grammar-sets --heldout-subs <heldout_subs_40k.txt> --heldout-wiki <heldout_wiki_8k.txt>
python -I src\Data.Build\build_grammar_sets.py check <work>\grammar-sets\g-synthetic.jsonl <work>\grammar-sets\g-clean.jsonl src\Predict.Eval\grammar\g-invented.jsonl
python -I -m unittest discover -s src\Data.Build -p test_build_grammar_sets.py
```

A re-fetch gives other text (the articles keep changing): keep `<work>\grammar-sets\raw\` to reproduce the SHA-256s of
`manifest.json`.

### 1b4. The « mots exclus » list (plan offensive-words, Phase 0)

Words Pépite never offers (slurs, obscene words, insults, drug words; a pupil who types one writes it normally). The
candidates come from the usage labels of the French Wiktionnaire (kaikki.org raw wiktextract extraction, CC BY-SA 4.0 +
GFDL), with LDNOOBW `fr` (CC BY 4.0) as a cross-check seed; both are pinned in
`src\Data.Build\exclusions\exclusions.lock.json` (downloads under `<work>\data\`, never committed). **No script prints a
word**: consoles show counts and row ids (`C…` lemma rows, `F…` form rows) only.

```
python -I src\Data.Build\exclusions\find_candidates.py probe --wikt <work>\data\wiktionnaire\raw-wiktextract-data.jsonl.gz
python -I src\Data.Build\exclusions\find_candidates.py candidates --wikt <…jsonl.gz> --ldnoobw <work>\data\ldnoobw\fr.txt ^
    --db src\Data.Build\out\prediction.sqlite --out <work>\exclusions\candidates.tsv     # proposed decision + reason
python -I src\Data.Build\exclusions\make_review.py --candidates <work>\exclusions\candidates.tsv --out <work>\exclusions\review.html
#   (--batches <work>\exclusions\review-batches: text files of 50 rows for a phone review)
#   the owner reviews the static page (no network) and exports exclusions-decisions-<date>.json, or answers the text
#   batches with the ids to change:
python -I src\Data.Build\exclusions\build_exclusions.py decisions-from-text --candidates <work>\exclusions\candidates.tsv ^
    --text "garder: C0055, C0089 ; exclure: C1234" --out <export.json> --reviewed <date>
python -I src\Data.Build\exclusions\build_exclusions.py decisions --candidates <work>\exclusions\candidates.tsv ^
    --decisions <export.json> --reviewed <date>                                             # -> exclusions\lemmas.tsv
python -I src\Data.Build\exclusions\build_exclusions.py forms --db src\Data.Build\out\prediction.sqlite ^
    --grammar src\Data.Build\out\grammar.sqlite                                            # -> exclusions\forms.tsv
python -I src\Data.Build\exclusions\build_exclusions.py questions --db src\Data.Build\out\prediction.sqlite ^
    --grammar src\Data.Build\out\grammar.sqlite --candidates <work>\exclusions\candidates.tsv ^
    --out <work>\exclusions\owner-answers\questions-forms.txt                                # words: work folder only
python -I src\Data.Build\exclusions\build_exclusions.py form-answers --questions <…questions-forms.txt> ^
    --answers <owner answers « Q03 exclure la forme »> --reviewed <date>     # -> form+ / form- / keep rows, lemmas.tsv
#   then run « forms » again
python -I src\Data.Build\exclusions\build_exclusions.py ship --out-dir src\Data.Build\out\exclusions --reviewed <date> ^
    --db src\Data.Build\out\prediction.sqlite --grammar src\Data.Build\out\grammar.sqlite    # SHA-256 pins in SOURCE.txt
python -I -m unittest discover -s src\Data.Build\exclusions\tests -p "test*.py"
#   Phase A checks (ids and counts only; exit 1 on a hit / a failure):
python -I src\Data.Build\exclusions\scan_dumps.py --grammar src\Data.Build\out\grammar.sqlite --db src\Data.Build\out\prediction.sqlite <Eval .log / .dump files>
python -I src\Data.Build\exclusions\scan_dumps.py --text <docs, logs, commit message files>
Predict.Eval src\Data.Build\out\prediction.sqlite x --probe-exclusions --grammar src\Data.Build\out\grammar.sqlite --names <pack> [--edits]
```

Policy (owner, 2026-11-26 and 2026-11-27): R (ethnic / racial / religious), H (homophobic / transphobic) and S
(sexist) slurs are excluded when the slur is the dominant sense, every sense is flagged, or LDNOOBW lists the word —
a sense counts for R / H / S only with an insult or slur label, never « péjoratif » alone;
V (vulgar, not sexual: swear words, scatology) is always kept;
D (disability), X (sexual / obscene), I (insult) and G (drugs) only when the flagged sense dominates (first sense, or at
least half the senses); a « péjoratif » label alone is proposed « keep ».

`forms` expands each excluded lemma to its forms and writes only those of `prediction.sqlite` (Lexique 3.83, CC BY-SA
4.0); a form found only in `grammar.sqlite` (French.lex, MPL-2.0) is not written — the engine adds it at load time from
the excluded lemmas. Homograph guard: a form is excluded only when every lemma it has in both databases is excluded; an
excluded headword whose own spelling is also another word's stays offered unless `lemmas.tsv` has a `form+` row for it.
Fold twins (accents, case, « œ ») of an excluded form are added only when every lemma they have is excluded or their only
lemma folds like the excluded lemma; a reviewed « keep » word is never a twin (`--no-twins` turns twins off). `form+` /
`form-` rows add or remove one form. The console lists by id: (a) excluded lemmas left with no form, (b) « keep » rows
whose spelling is excluded, (c) guarded own spellings, each split into open rows and rows the owner already answered
(an answer row `Qnn` names the row it answers for, « (row C0123) ») — `questions` writes the open ones, with the words,
for the owner. A question of kind (t) (a reviewed « keep » spelling that is the fold twin of an excluded form) is not
generated: it is added by hand to the questions file, and `form-answers` turns « exclure la forme » into a `form+` row.
`ship` writes `out\exclusions\fr.txt` (a header line, a `#categories` line with the forms per category, one base64-encoded form per line, then `#lemmas` and the excluded
lemmas: out of a child's sight, not a secret) and `out\exclusions\SOURCE.txt` (credits, review date, SHA-256 of
`forms.tsv`, `prediction.sqlite` and `grammar.sqlite`).
The review date and the SHA-256 of the two databases `forms.tsv` was expanded from are pinned in
`exclusions.lock.json` (`forms_inputs`): `ship` without `--reviewed` takes the date from there and refuses other databases
(`--other-inputs` overrides), so every build writes the same `fr.txt` and `SOURCE.txt`. `out/exclusions/` is not fetched:
after `fetch_data_release.py`, run `ship` (the CI test and installer jobs do; `build_installer.ps1` stops early without the
two files, `release_lint.py` fails a stage without them). With `PEPITE_REQUIRE_DATA=1` (set in the CI test job) the xUnit
tests on the real data and list fail when a file is missing instead of being skipped.

### 1c. Build the picture pack (`pictos.sqlite`, optional)

ARASAAC pictograms (CC BY-NC-SA 4.0) for the bar. Needs **Pillow** (build time only:
`python -m pip install --user pillow`). Raw downloads (the index and ~5 k PNGs) go
to `--raw`, or the folder named by the environment variable `PREDICT_PICTOS_RAW`; there is **no default** (the
script stops with « set --raw or PREDICT_PICTOS_RAW »), so bulk data never lands in the source tree by accident —
point it at a bulk-data disk. Only the pack goes to `src/Data.Build/out/`. `report` reads the held-out texts from
`--subs` / `--wiki`, or from `PREDICT_CORPUS_DIR` (`heldout_subs_40k.txt`, `heldout_wiki_8k.txt`); without them it
stops with a message.

```
cd src/Data.Build
python -I build_pictos.py fetch-index                                   # api.arasaac.org …/pictograms/all/fr (6.9 MB)
python -I build_pictos.py map --lexique <Lexique383.tsv> --db out/prediction.sqlite   # uses picto_overrides.tsv,
                                                                        # out/grammar.sqlite + picto_plural_overrides.tsv
python -I build_pictos.py report --db out/prediction.sqlite             # coverage vs the D4b floors (work/coverage.json)
python -I build_pictos.py fetch-images                                  # ~5 k PNGs, sequential, ≥ 0.3 s apart (~30 min), resumable
python -I build_pictos.py pack                                          # → out/pictos.sqlite + out/ARASAAC-LICENCE.txt
python -I build_pictos.py sheet --forms top300 --db out/prediction.sqlite   # contact sheets for review
python -I build_pictos.py sheet --forms plurals --db out/prediction.sqlite  # the 200 most frequent forms marked plural
python -I -m unittest discover -s . -p test_build_pictos.py
```

`report` exits 1 when coverage falls below the floors the owner accepted in D4b (product-decisions.md:
subtitle held-out text 53 %, wiki 38 %, lexicon 52 %, measured on 2026-11-08 without the forms excluded on purpose); the plan-02 75/65/70 %
gates are superseded, and the distance to the plan-02 prototype is printed for information only.
`fetch-images` downloads the most frequent words' pictures first (a CDN 404 is retried once on the API URL); `pack --partial` packs what is already
fetched (the words of missing pictures get none; meta `partial` says so) — re-run `pack` once the fetch is
complete. 0.12.0 (D38): `map` also writes `work/plural.tsv` — every pictured noun with its verdict (plural through the
singular or not, and why: `not-plural-only`, `no-singular`, `own-plural-picture`, `differs-from-singular`,
`picture-not-noun`, `verb-homograph` (verb readings, not adjectives, ≥ 20 % of the noun's in Lexique), `name`, `override-never`) — from `grammar.sqlite` (`--grammar`, default `out/grammar.sqlite`; absent =
no file, no marking) and `picto_plural_overrides.tsv` (`form<TAB>never`); `pack` turns it into the optional table
`plural_picto(form)` (schema stays 1; meta `plural_forms`; the licence notice's « Modifications » says how the app may
draw a plural) and copies it to `out/plural_report.tsv` for review (2 903 forms on 2026-12-10: +44 KB). Forms written
with « œ » in `grammar.sqlite` are matched under their « oe » spelling. `package_data_release.py` names the picture asset
`pictos-arasaac-<index>.zip` when the pack was built the day of its catalogue index, else
`pictos-arasaac-<index>-<build>.zip` (a rebuilt pack never reuses a published name). The keyboard build copies `out/pictos.sqlite` + `ARASAAC-LICENCE.txt` next to the exe when they
exist. Icon (committed output): `python -I make_icon.py` → `src/Predict.Keyboard/Assets/app.{svg,ico}`,
`app-paused.ico` (deterministic).

### 1d. Fetch the bundled fonts (`fonts\`, optional)

OpenDyslexic v0.91.12, Lexend (commit 7894f02) and Andika 7.000 for the bar (D16), all SIL OFL 1.1. Standard
library only; every download is checked against a pinned SHA-256 and the files are copied **unmodified**
(Reserved Font Names: no subsetting, no conversion). Raw files go to `--raw` (default: the
environment variable `PREDICT_FONTS_RAW`, else `src/Data.Build/out/raw-fonts/`, git-ignored).

```
cd src/Data.Build
python -I fetch_fonts.py all          # fetch (resumable, hash-checked) + pack → out/fonts/{OpenDyslexic,Lexend,Andika}/
python -I fetch_fonts.py pack         # re-pack from the raw files only (refuses to replace a folder it did not write)
python -m unittest discover -s . -p test_fetch_fonts.py   # pin check, refuse-to-delete
```

`pack` writes each family's font files, `OFL.txt` (+ `FONTLOG.txt` / `README.txt` when upstream has them) and a
`SOURCE.txt` (URL, version/commit, SHA-256, date), and fails above 8 MB (currently 2.23 MB). The keyboard build
copies `out/fonts/` next to the exe as `fonts\` when it exists; without it only Segoe UI is offered.

### 1e. Build espeak-ng for the Piper voice (`out\espeak\`, optional; plan 08a)

The Piper voice needs `libespeak-ng.dll` at the exact commit piper1-gpl 1.8.0 uses (`724808c5`, 1.52.0.1: it has
`espeak_TextToPhonemesWithTerminator`, which no official espeak-ng release has). `build_espeak.ps1` builds it with a
pinned MSYS2 UCRT64 gcc toolchain installed **entirely in the work folder** (nothing on C:, no admin): every download is
checked against `espeak-ng.lock.json`, the DLL may import only system DLLs, and the compiled French + English data must
be byte-identical to the piper-tts 1.8.0 wheel. About 1.5 GB in the work folder, ~10 min the first time.

```
powershell -ExecutionPolicy Bypass -File src\Data.Build\build_espeak.ps1 -Work %PREDICT_BUILD_DIR%\espeak
#   PREDICT_BUILD_DIR: a folder of your choice off the system drive (e.g. D:\build\predict); the script has no default   -Pin: re-resolve the toolchain packages once and print lock entries
```

It stages `out\espeak\` (git-ignored, 1.5 MB): `libespeak-ng.dll`, `espeak-ng-data\` (phontab, phonindex, phondata,
intonations, fr_dict, en_dict, lang\roa\fr, lang\gmw\en), `COPYING` and `SOURCE.txt` (commit, toolchain versions, cmake
line, SHA-256 of every file). Two runs give the same files, DLL included. On a volume without hard links (exFAT) the
script restores the packages' hard links as copies.

### 1f. Fetch and patch the Piper voices (`out\voices\siwis\`, `out\voices\pierre\`, optional; plans 08a, 08b)

```
python -m venv %PREDICT_BUILD_DIR%\venv-voices
%PREDICT_BUILD_DIR%\venv-voices\Scripts\python -I -m pip install --require-hashes --only-binary=:all: -r src\Data.Build\requirements-voices.txt
cd src\Data.Build
%PREDICT_BUILD_DIR%\venv-voices\Scripts\python -I fetch_voices.py all --raw %PREDICT_BUILD_DIR%\voices-raw
python -I -m unittest discover -s . -p test_fetch_voices.py     # pins, bad hash, patched hash, refuse-to-overwrite
```

`--voice siwis|pierre` limits a command to one voice (`all --voice pierre`: about 77 MB downloaded).

After a test-release publish, `python -I src\Data.Build\size_report.py --new <work>\publish-X --old <work>\publish-Y
--out <work>\publish-X\size-report.md [--notes notes.md]` writes the size report; it names the folders as
`<work>\…`, never by their local path, and lists the `"public": false` packs.

`fetch` downloads the pinned `fr_FR-siwis-medium` files (piper-voices `cf910fb5`) and the CC BY 4.0 legal code;
`patch` marks the model's `Ceil` tensor as an output (onnx 1.23.2) and must give SHA-256 `d1120ace…`; `pack` writes
`out\voices\siwis\` (git-ignored, 60.3 MiB) with `voice.json` (the app's card: sizes + SHA-256), `SOURCE.txt` (the CC
BY change notice), `LICENSE.txt`, `MODEL_CARD`. The keyboard build copies `out\espeak\` and `out\voices\` next to the
exe; without them the app has the SAPI voices only.

**pierre** (plan 08b, D28) is speaker `pierre` (id 1) of the two-speaker `fr_FR-upmc-medium` model: upstream
`9abb3800…`, patched `7f763f70…` (76.7 MB), CC BY-SA 4.0 (`LICENSE.txt`, plus the dataset's `DATASET-LICENSE.md` and
`DATASET-README.md` pinned at upmc-pierre-data commit `93d6429b`; the credit quotes that README verbatim). Its card says `"speaker": "pierre"`, `"order": 2` and **`"public": false`**:
the model was fine-tuned from the lessac voice (research-only training data), so it ships in private test releases
only; a public release (plan 10) must leave it out. An optional `"inference"` block in a pin is copied to the card and
overrides the scales of the `.onnx.json` (which is never edited).

`onnxruntime.dll` needs the Visual C++ 2015–2022 x64 runtime, which a clean Windows lacks (the test VM): stage the four
DLLs for an app-local copy (A13) from a machine where Microsoft's redistributable is installed; each must be signed by
Microsoft, version ≥ 14.40:

```
powershell -ExecutionPolicy Bypass -File src\Data.Build\stage_vcruntime.ps1      # -> out\vcruntime\ (+ SOURCE.txt)
```

### 1h. Build the « Noms propres » pack (`out\noms-pack\noms\`, optional; plan 10C, D30)

```
set PEPITE_NOMS_RAW=%PREDICT_BUILD_DIR%\names-pack\raw
python -I src\Data.Build\pepite-noms\build_names.py fetch                       # pinned inputs, one at a time, SHA-256 checked
python -I src\Data.Build\pepite-noms\build_names.py build --out %PREDICT_BUILD_DIR%\names-pack\out [--previous <last>\noms\noms.json]
python -I -m unittest discover -s src\Data.Build\pepite-noms\tests
xcopy /E /I %PREDICT_BUILD_DIR%\names-pack\out\noms src\Data.Build\out\noms-pack\noms
```

Inputs and snapshots are pinned in `names.lock.json` (INSEE, Statbel, CLDR 49, flag-icons 7.6.0, 12 Commons flags, four
Wikidata query snapshots, the CC BY 4.0 legal code, the resvg 0.50.0 build tool, and since edition 2026.3 Pépite's own
drawings in « dessins »: the committed `pepite-noms/images/saint-nicolas.svg`, CC0 1.0, 128 × 128 PNG, not on its variant
« Sint-Niklaas »); `snapshot <id>` re-runs a Wikidata query
on purpose and re-pins it, `fetch --pin-new` pins a new input after review. Python 3.10+ and Pillow; about 10 MB of raw
downloads. The build writes `noms\` (2.9 MB: `noms.json`, `images\`, `LICENCE.txt`, `SOURCES.md`, `ATTRIBUTION-fr.txt`),
`noms-<edition>.zip`, `diff-<edition>.md` and `build-report.json`; it fails above 10 MB, on a picture outside the licence
allow-list (MIT, public domain, CC0), on a drawing whose SVG changed or whose entry is missing, restricted or already
pictured, or on a historical figure without a death date. The keyboard build copies
`out\noms-pack\noms\` next to the exe as `noms\` when it holds `noms.json` and `LICENCE.txt`; without it no name is proposed
(`names: off`). The folder is meant to become its own repository (« pepite-noms »): see its README.

### 1g. Golden test and speech bench (plans 08a, 08b)

`dotnet test src\Predict.Keyboard.Tests` runs the golden test: the C# port of Piper's phonemizer against
`Fixtures\piper-golden-siwis.json` and `Fixtures\piper-golden-pierre.json` (40/40 each; regenerate with
`tools\voice-lab\golden_ids.py` in the voice-lab piper venv — defaults = siwis; pierre: `--model fr_FR-upmc-medium
--speaker pierre --out …\piper-golden-pierre.json`), and, when `out\espeak\` exists (`HAVE_ESPEAK`), our espeak-ng build through the P/Invoke against Piper's own
clauses (40/40). The latency / highlight / footprint bench installs no hook and may run on the host; it plays sound
unless `--audio null`. The app needs the WindowsDesktop runtime: on this host, run it from the self-contained publish.

```
Pepite.exe --speech-bench <outDir> --profile normal --audio device ^
    --sentences development\voice-test\sentences.txt [--volume 30]
```

`--sentences` is needed by the default bench and by `--wav` alone: an installed or published copy has no
`development\voice-test\` (only a build output under `bin\` finds it by itself); without it the bench exits 2 and says
so in `bench.md` (0.10.2; in the 0.10.1 VM the reason was only in `bench-error.txt`). `--wav … --word`,
`--wav … --word-items` and `--switch` do not read it. Exit codes: 0 = done, 1 = a gate failed (device audio), 2 = could
not run (reason in `bench.md`, `bench.log` or `bench-error.txt`).

Options: `--voice siwis|pierre` (default siwis), `--switch` (siwis configured, a preview of pierre, its unload 30 s
later: switch time and working sets), `--wav <dir> [--items L01,…] [--variant ns,ls,nw]` (each item once, saved as a
WAV, with the liaison consonant durations in `liaison.json`; the listening page of plan 08b step 7),
`--wav <dir> --word-items <file> [--word-suffix .] [--carrier "Le mot : {0}."] [--phoneme-fix a=b;…]` (each item of a
sentences.txt-format file, category `word` said as a word echo, N takes with the word cache off; take 1 saved as
`<id>.wav`, per-take length / silences / onset-offset level / alignment / ORT time in `words.json`; voice-evaluation.md
§ 9d), `--word-reps N`, `--sentence-reps N` (default 10 / 3), `--long-text <file>` (one long utterance: first audio
and peak working set), `--ort-spinning on` (A/B only; the app never spins). It writes `bench.json`, `bench.md`,
`bench.log`; exit code 1 when a gate fails (device audio only).

### 1i. Package a data release (maintainers; plan 13)

After § 1–1h (`out\` holds the pinned data pack, pictures, names, fonts, espeak-ng build and patched voices), one heavy
job on the work disk:

```
python -I src\Data.Build\package_data_release.py --dest <work>\data-release\data-YYYY.MM ^
    --espeak-source <espeak-ng-<commit>.tar.gz> [--replace] [--write-lock]
python -I src\Data.Build\fetch_data_release.py --from <work>\data-release\data-YYYY.MM --out <work>\data-release\verify-out
python -I -m unittest discover -s src\Data.Build -p "test_*_data_release.py"
```

It checks the sources first (the data pack against `data-pack.lock.json`, `libespeak-ng.dll` against
`espeak-ng.lock.json`, each voice model against `voices.json`, the commit recorded in the `git archive` header of the
espeak-ng source archive), then writes one asset per component named as in `data-release.lock.json`, plus
`SHA256SUMS.txt` and `BUILD-INFO.txt`. The zips are **deterministic** (sorted members, the first day of the tag's month
as date, mode 644, deflate level 9): two runs on the same files and the same Python give the same SHA-256 (checked for
`data-2026.11`: identical `SHA256SUMS.txt` over two runs). `--write-lock` writes the new SHA-256 and sizes into the lock.
Before uploading, scan the unpacked tree (`export.py … --scan-data <verify-out>`) and decide each note. The release is
created by the owner (`gh release create data-YYYY.MM`, published, not a pre-release); a published asset is never
replaced: a new pack is a new tag and a new lock.

**`data-2026.11.2` (0.10.2, made 2026-11-18):** the same eight asset names as `data-2026.11` except `noms-2026.2.zip`
(replaces `noms-2026.1.zip`). Six assets are **byte-identical** to `data-2026.11` (pepite-data 2026.11.1, pictures,
fonts, espeak-ng build and source, pierre). Two changed: `noms-2026.2.zip` (`2df79a67…cd5a`, 464 079 bytes; its
`noms.json` is `54b08005…78fe`; the zip `0f03da2b…8568` of `build_names.py` holds the same files, only its entry date
differs: 2026-01-01 there, the tag's month here) and `voice-siwis-cf910fb5.zip` (`5de127f0…d90a`: `fetch_voices.py pack
--voice siwis` again, so its `voice.json` carries `word_carrier` « Le mot : {0}. » and `word_carrier_except` « eu »,
« les »; `SOURCE.txt` records the new pack date). Its name is unchanged (the name follows the piper-voices revision), so
an old download cache holding the `data-2026.11` siwis zip fails the SHA-256 check and is fetched again. Checked with
`fetch_data_release.py --from` (8 × ok, 314 files, data pack 0 problems) and the `Data.Build` Python suite. The
release command, for the release session — run it **before pushing the commits that pin `data-2026.11.2` / opening
their PR to `pepite-labs/pepite`**: the `test` job of `app.yml` (every PR and push to `main`) and `pages.yml` fetch
the tag the lock names, so the release must exist first; `--target main` works without those commits. `--latest`
follows the `data-2026.11` precedent: the app releases are still pre-releases, which GitHub never marks Latest, so the
data release keeps that mark (bash, `S` = the staging folder on the work disk; title, body and asset
list as `data-2026.11`: « Données … », `BUILD-INFO.txt` as notes, the eight lock assets + `SHA256SUMS.txt` +
`BUILD-INFO.txt`; published, not a pre-release, on `main`):

```
S=<work>/data-release/data-2026.11.2-local-staging
(cd "$S" && sha256sum -c --strict SHA256SUMS.txt)
gh release create data-2026.11.2 --repo pepite-labs/pepite --target main --title "Données 2026.11.2" --latest \
    --notes-file "$S/BUILD-INFO.txt" "$S"/*.zip "$S"/espeak-ng-*.tar.gz "$S/SHA256SUMS.txt" "$S/BUILD-INFO.txt"
gh release view data-2026.11.2 --repo pepite-labs/pepite --json tagName,isDraft,isImmutable,assets   # 10 assets, tag set
```

**`data-2026.11.3` (0.11.0, made 2026-11-27):** the same asset names as `data-2026.11.2` except `noms-2026.3.zip`
(replaces `noms-2026.2.zip`): names pack 2026.3, Pépite's Saint-Nicolas drawing (CC0 1.0; owner 2026-11-27, D30 amended),
`3c0dbd4a…0f3b`, 467 710 bytes, 263 files; its `noms.json` is `0ad3cc50…a621` (the `build_names.py` zip `be5fc55d…494a`
holds the same files with the 2026-01-01 entry date; two builds give the same SHA-256). The seven other assets are
**byte-identical** to `data-2026.11.2` (packaged again from an unpack of `data-2026.11.2` with only `noms-pack\noms\`
replaced; every SHA-256 and size equal to the previous lock). Checked: `sha256sum -c` (8 × OK), `fetch_data_release.py
--from` (8 × ok, 315 files, data pack 0 problems), the `Data.Build` and `pepite-noms` Python suites, `export.py
--scan-data` on the unpacked tree (no note on the names pack; the notes on `prediction.sqlite` / `grammar.sqlite` are
those of the unchanged pepite-data asset). The release command — **before pushing the commits that pin
`data-2026.11.3`** (same reason as above; title, notes and asset list as `data-2026.11.2`):

```
S=<work>/data-release/data-2026.11.3
(cd "$S" && sha256sum -c --strict SHA256SUMS.txt)
gh release create data-2026.11.3 --repo pepite-labs/pepite --target main --title "Données 2026.11.3" --latest \
    --notes-file "$S/BUILD-INFO.txt" "$S"/*.zip "$S"/espeak-ng-*.tar.gz "$S/SHA256SUMS.txt" "$S/BUILD-INFO.txt"
gh release view data-2026.11.3 --repo pepite-labs/pepite --json tagName,isDraft,isImmutable,assets   # 10 assets, tag set
```

**`data-2026.12` (0.12.0, made and published 2026-12-11):** the same asset names as `data-2026.11.3` except
`pictos-arasaac-2026-11-08-2026-12-10.zip` (replaces `pictos-arasaac-2026-11-08.zip`): the picture pack of D38 (table
`plural_picto`, 2 903 forms; souris → 2546; bois / tour / tours without picture), `ca46810e…f5cc`, 13 934 572 bytes,
entry date 2026-12-01. The seven other assets are **the `data-2026.11.3` files themselves** (downloaded from that
release, `sha256sum -c` 8 × OK, uploaded unchanged): a new month changes the zip entry date and the fonts asset name, so
`package_data_release.py` (run with a copy of the lock tagged `data-2026.12` on an unpack of `data-2026.11.3` with only
`pictos.sqlite` / `ARASAAC-LICENCE.txt` replaced) was used for the picture zip only; its other zips held the same
members and CRCs as the locked ones. `SHA256SUMS.txt` and `BUILD-INFO.txt` were written for the carried-forward assets
(a note in `BUILD-INFO.txt` says so). Checked: `fetch_data_release.py --from` and, after the upload, `--cache` (8 × ok,
315 files, data pack 0 problem(s)), `export.py --scan-data` on the unpacked tree (no note on the picture pack; the notes
on `prediction.sqlite` / `grammar.sqlite` are those of the unchanged pepite-data asset), the `Data.Build` and installer
Python suites. Created as the earlier ones (published, `--latest`, `--target main`) before pushing the commits that pin it:

```
S=<work>/data-release/data-2026.12
(cd "$S" && sha256sum -c --strict SHA256SUMS.txt)
gh release create data-2026.12 --repo pepite-labs/pepite --target main --title "Données 2026.12" --latest \
    --notes-file "$S/BUILD-INFO.txt" "$S"/*.zip "$S"/espeak-ng-*.tar.gz "$S/SHA256SUMS.txt" "$S/BUILD-INFO.txt"
gh release view data-2026.12 --repo pepite-labs/pepite --json tagName,isDraft,isImmutable,assets   # 10 assets, tag set
```

## 2. Installer (plan 12, from 0.10.0)

One command builds the installer from a clean checkout with the pinned data of § 1 in `src\Data.Build\out\`
(`prediction.sqlite` + `prediction-SOURCES.txt`, `grammar.sqlite` + notices, `pictos.sqlite` + `ARASAAC-LICENCE.txt`, `noms-pack\noms\`, `fonts\`,
`espeak\`, `vcruntime\`, `voices\`). `<work>` is a bulk-data folder outside the repository; nothing it produces is
committed.

```
powershell -ExecutionPolicy Bypass -File installer\fetch_innosetup.ps1 -WorkDir <work> -Pin     # once: Inno Setup 7.1.1
powershell -ExecutionPolicy Bypass -File installer\build_installer.ps1 -Version 0.13.0 -WorkDir <work> [-Private] [-VerifyReproducible]
python -I -m unittest discover -s installer\tests -p test_release_lint.py
# the CI form (plan 13, .github/workflows/app.yml): no word list, no earlier release, the data release's source archive
powershell -ExecutionPolicy Bypass -File installer\build_installer.ps1 -Version 0.13.0 -WorkDir <work> -NoForbiddenList ^
    -OldRelease none -EspeakSourceArchive <cache>\espeak-ng-<commit>.tar.gz
```

`-OldRelease none` = no size comparison. Write `none` whenever the script is started with `powershell -File` (from
`cmd` or another program): an empty `''` there reaches the script as a missing argument and the call fails (release
session 0.11.0). `-OldRelease ''` works only from inside PowerShell, as in the CI step (`pwsh`, `./installer/…`).

- **Inno Setup** (`installer\innosetup.lock.json`): `fetch_innosetup.ps1` downloads the official installer, checks its
  Authenticode signature on the first `-Pin` run (signer, URL, SHA-256 recorded), then only accepts that SHA-256
  (« sha256 mismatch » otherwise), and installs the compiler without admin rights in `<work>\tools\innosetup-7.1.1\`
  (`/CURRENTUSER /PORTABLE=1`: no uninstall entry). A build tool, never shipped; its licence allows any use.
- **`build_installer.ps1`**, one heavy job at a time (the test VM must be off): preconditions (clean working tree —
  `-AllowDirty` only for a test build, recorded in `BUILD-INFO.txt` —, commit, SDK, pinned data and licence files) →
  a non-incremental `dotnet build` + `dotnet publish` (self-contained win-x64, `PathMap` so that no local path ends up
  in the binaries) to `<work>\build\stage-<ver>` → voice packs (a public build removes every `"public": false` pack and
  fails if one remains, D28; `-Private` keeps them and adds the `-test` suffix) → `LISEZ-MOI.txt` from
  `installer\LISEZ-MOI.txt.in` (placeholders `{VERSION}`, `{PRIVE}`, `{SUFFIXE}`, `{NOTES}` = `installer\notes\<ver>.txt`,
  `{SIGNATURE}` / `{SIGNATURE_INSTALLER}` = `installer\notes\signature-non-signee[-installer].txt`, or
  `signature-signee[-installer].txt` with `-SignedRelease` (the CI build of a release that will be signed, § 2d),
  `{CREDIT_PIERRE}` = `installer\notes\credit-pierre.txt` when pierre ships, `{DONNEES}` = the tag of
  `data-release.lock.json`, the link of the credits; the text opens with the « préversion non signée » banner — with
  `-SignedRelease` the signed one, « version de test signée », and step 3 then warns against an « Éditeur inconnu »;
  the online help picks the same wording for the versions listed in `installer\notes\signed-releases.txt` — and step 1
  of INSTALLER shows `gh attestation verify … --source-ref refs/tags/v<ver>` (`{ATTESTATION}` =
  `installer\notes\attestation.txt`, public builds only: a `-Private` build has no attestation)) → **release lint** → PDBs to `symbols-<ver>.zip`
  (not installed) → `files.sha256` (one line per installed file; the installed `prediction.sqlite` must equal the
  source one) → `authenticode.txt` (the Authenticode digest of every PE file of the stage, § 2d; not in `SHA256SUMS.txt`
  until the release job lists it, plan certum-signing iteration 5) → `ISCC.exe installer\pepite.iss` → `size-report.md` (`size_report.py --installer`; `-OldRelease none` =
  no comparison) → the espeak-ng source archive (`git archive` of the pinned commit, or `-EspeakSourceArchive` = the
  one of the data release; the GPL-3 source offer) → `signatures.txt` (embedded Authenticode status of every PE file of
  the stage and of the installer, `sign_local.ps1 -Signatures`, § 2d: signer thumbprint or « Microsoft », never a name) → `BUILD-INFO.txt` (commit, SDK, Python, Inno Setup, VC++ runtime versions, the
  forbidden-term pass; on GitHub Actions the runner image and the run URL) → `SHA256SUMS.txt` (flat names) → with
  `-VerifyReproducible`, a second build of the same commit compared file by file. Outputs in `<work>\release-<ver>\`,
  all at the top of the folder, as the release assets are (plan 13).
- **Release lint** (`installer\release_lint.py`): forbidden words from a list kept **outside the repository**
  (`-Forbidden`, default `<work>\release-config\release-lint-forbidden.txt`; a line `own:<words>` applies only to our
  own texts and binaries, for generic words that third-party licence texts legitimately contain), absolute drive paths (except the
  documented install locations), build paths inside `Pepite.exe` / `Pepite.dll` / `Predict.Core.dll`, plain `http://`
  links and leftover placeholders in our own texts, and `"public": false` voice packs in a public build.
  `-NoForbiddenList` (`release_lint.py --no-forbidden`; the CI build: the list never goes to GitHub) skips the word
  pass only and records it in `BUILD-INFO.txt`; such a build is published only after the owner's local rebuild from
  the same tag passes the full lint (plan 13, A8). The embedded
  help (`aide\`, fonts excepted) counts as our own texts; `installer\help_lint.py` runs on it, and a public build
  requires `aide\index.html`.
  It also checks that every runtime pack and package of `Pepite.deps.json` that ships files has its version in
  `THIRD-PARTY-NOTICES.txt`, and that the publish carries the licence texts `licenses\dotnet\`, `licenses\windowsdesktop\`,
  `licenses\system-speech\` and `licenses\apache-2.0\` (non-empty). The csproj takes the two runtime-pack licences from
  the packs the SDK resolved (target `PepiteRuntimePackLicenses`) and fails a self-contained build or publish when one
  is missing; a framework-dependent dev build does not copy them.
- **Embedded help** (`freeware/aide/`, plan « aide intégrée »): copied by the csproj to `aide\` with the fonts of
  `src/Data.Build/out/fonts` in `aide\fonts\`. Check the pages with `python -I installer\help_lint.py aide` (tests:
  `python -I -m unittest discover -s installer\tests -p test_help_lint.py`). The bar pictures `aide\img\barre-*.png` (the real screenshots are
  `aide\img\capture-*.png`, never redrawn by the script)
  are redrawn by `powershell -File src\Data.Build\render_help_images.ps1` (a Release build with its fonts;
  `Pepite.exe --render-bar --no-pictures`, no hook) after a change of the bar's look; contributor notes in
  `aide\README.md`.
- **Reproducibility**: `files.sha256` is the gate (identical across two builds of one commit). The installer's
  installed-file dates are the commit date (`TouchDate` / `TouchTime`, UTC). Checked on 2026-11-15 with an earlier
  build of the 0.10.0 tree (identical `files.sha256`, byte-identical installer); `-VerifyReproducible` writes
  `reproducibility.txt` next to the installer when it is run.
- **Preconditions of `build_installer.ps1`** (0.10.2): it stops with a clear message when `git status` fails (not a
  repository, « dubious ownership », git missing: never read as a clean tree), when `dotnet` is not on `PATH` or does
  not start as `global.json` asks (it names the `dotnet.exe` it found and its SDKs: put the folder of SDK 10.0.115 first
  in `PATH`), and when a version variable is set in the environment (`VERSION`, `VersionPrefix`, `VersionSuffix`,
  `AssemblyVersion`, `FileVersion`, `InformationalVersion`, `PackageVersion`). MSBuild reads every environment variable
  as a property, names compared without case, so `VERSION` became the `Version` of each project without its own: in
  0.10.1 the CI's `Predict.Core.dll` said 0.10.1 and a local rebuild 1.0.0. The workflow now passes the version in
  `PEPITE_VERSION` (checked locally: `VERSION=9.9.9` → `Predict.Core.dll` 9.9.9.0, `PEPITE_VERSION=9.9.9` → 1.0.0.0).
- **Where the version lives** (plan certum-signing, from 0.11.4): `src\Directory.Build.props` is the single source of
  `Version`, `Product` « Pépite », `Company` « Les auteurs de Pépite » and `Copyright` for every project under `src\`
  (so `Pepite.exe`, `Pepite.dll` and `Predict.Core.dll` carry the same ProductName / ProductVersion; before, the version
  was in `Predict.Keyboard.csproj` and `Predict.Core.dll` said 1.0.0). `IncludeSourceRevisionInInformationalVersion` is
  off: ProductVersion is `x.y.z` without the `+<commit>` suffix. The version commit at release prep changes it there;
  `app.yml` (tag = Version), `pages.yml` (input `minor`) and `build_help_site.py` read it there (the latter falls back to
  `Predict.Keyboard.csproj` for the tags of older minors). After the publish, `build_installer.ps1` stops when
  `Pepite.exe`, `Pepite.dll` or `Predict.Core.dll` of the stage has a ProductName other than « Pépite » or a
  ProductVersion other than `-Version` (a `-Version` that does not match the props therefore fails the build).
- **Authenticode digest** (plan certum-signing, iteration 2; wired into the build in iteration 4: `authenticode.txt`):
  `installer\authenticode_digest.py` (stdlib, `python -I`) computes the hash an Authenticode signature covers — the PE
  file without its CheckSum, its certificate-table entry and the certificate table, an unsigned file hashed as if
  zero-padded to 8 bytes as signtool pads it — so a signed file has the same digest as the unsigned file it was made
  from. `--list <stage> [--out authenticode.txt]` (`<sha256>  <relpath>`, forward slashes, every PE file),
  `--check authenticode.txt <dir>` (exit 1 on a difference, a missing file or an unlisted PE), `--digest <file>`,
  `--embedded <file>` (the messageDigest of the file's signature). Tests:
  `python -I -m unittest discover -s installer\tests -p test_authenticode_digest.py`. Checked on 2026-12-06 with
  signtool and a throwaway self-signed certificate on `Pepite.exe`, `Pepite.dll`, `Predict.Core.dll`, `NAudio.Core.dll`,
  `e_sqlite3.dll` and `libespeak-ng.dll` (length not a multiple of 8): unsigned digest = signed digest = embedded
  messageDigest.
- **Comparing a CI build with a local rebuild** (plan 13 A8; byte-equal from 0.10.2). The CI publish uses SDK 10.0.115,
  whose bundled 10.0.15 runtime also runs the compiler, so a host with the same SDK (installed or portable, first in
  `PATH`; `DOTNET_ROOT` = that folder; no `DOTNET_ROLL_FORWARD`) gives the same compiled bytes. In 0.10.1 the host ran the
  compiler on another runtime (no 6.0 runtime there) and the PDB / DLL bytes differed. Steps, on the work disk:

  ```
  git clone --branch v<ver> https://github.com/pepite-labs/pepite <work>\rebuild\src     # a fresh clone of the tag
  cd <work>\rebuild\src
  python -I src\Data.Build\fetch_data_release.py --cache <work>\rebuild\data-cache        # the lock's data release
  python -I src\Data.Build\exclusions\build_exclusions.py ship --out-dir src\Data.Build\out\exclusions ^
      --db src\Data.Build\out\prediction.sqlite --grammar src\Data.Build\out\grammar.sqlite   # out\exclusions (§ 1b4; not fetched)
  powershell -ExecutionPolicy Bypass -File src\Data.Build\stage_vcruntime.ps1
  powershell -ExecutionPolicy Bypass -File installer\build_installer.ps1 -Version <ver> -WorkDir <work>\rebuild ^
      -OldRelease none -EspeakSourceArchive <work>\rebuild\data-cache\espeak-ng-<commit>.tar.gz   # full forbidden list
      # + -SignedRelease for a signed release (0.11.4+, § 2d): else LISEZ-MOI.txt differs from the CI's
  gh release download v<ver> --repo pepite-labs/pepite --pattern files.sha256 --pattern BUILD-INFO.txt --dir <work>\rebuild\ci
  python -I -c "import sys; r=lambda p: dict(l.rstrip('\n').split('  ',1)[::-1] for l in open(p,encoding='utf-8') if l.strip()); a,b=r(sys.argv[1]),r(sys.argv[2]); d=sorted(k for k in a.keys()|b.keys() if a.get(k)!=b.get(k)); print(len(a),len(b),'differ:',len(d)); print('\n'.join(d))" <work>\rebuild\ci\files.sha256 <work>\rebuild\release-<ver>\files.sha256
  ```

  `files.sha256` lists every installed file (`<sha256>  <path>`), so the comparison is file by file. Expected: no
  difference except `msvcp140.dll`, `msvcp140_1.dll`, `vcruntime140.dll`, `vcruntime140_1.dll` and
  `licenses\vcruntime\SOURCE.txt`, which `stage_vcruntime.ps1` takes from the build machine (the runner image's Visual
  C++ runtime; compare the versions in the two `BUILD-INFO.txt`). Any other line is a finding (0.10.1 had two more,
  `Pepite.dll` and `Predict.Core.dll`: the version variable and the compiler's runtime above).
  **Known difference until fixed (0.11.0, accepted for the bêta):** `Pepite.dll` and `Predict.Core.dll` also differ,
  by the PDB path data only, not by code: the SourceLink JSON embedded in each PDB names the build root (the runner's
  checkout folder, or the local clone), because `PathMap` maps `src\` only; each DLL carries its PDB's id and checksum,
  so about 70 bytes of its debug directory differ too (same length). The two `symbols-<ver>.zip` differ in the same
  way. The fix (a repository-root `PathMap`, or `ContinuousIntegrationBuild=true` in the CI and in local release
  builds) is planned for a later release; until then these two lines are expected as well. The installer itself is byte-equal only when `files.sha256` is fully
  identical (same VC++ runtime, same Inno Setup of `innosetup.lock.json`, same commit date). `-NoForbiddenList` is the
  CI's switch only: the local rebuild runs the full lint.
- **The installer script** (`installer\pepite.iss`, GPL-3 « Corresponding Source »): fixed `AppId`
  `{999AA879-43C2-4C22-9785-691AA95A3455}` (never change it; `InstallInfo.AppId` in the app reads the same uninstall
  entry), per-user by default, all-users on demand, Windows 11 x64 only, components `app` (fixed), `images`,
  `voix\siwis`, `voix\pierre` (private builds), tasks `demarrage`, `pepite`, `bureau`, the school's machine file
  (`/CONFIG=`, checked with `Pepite.exe --check-config`), the uninstall data question. Behaviour and switches:
  [../design/keyboard-design.md](../design/keyboard-design.md) § 8 and `installer\DEPLOIEMENT.txt`.
- **Tests in the VM**: `installer\tests\Test-PepiteInstall.ps1` (scenarios T1–T15 and the upgrade rows U1, U1b, U1c,
  U6a–c, U8Check, U2* of plan installer-upgrade, dot-sourced inside the Windows 11 test VM; never run an installer on a
  development PC: it installs global hooks and writes the Run key). **At every release** (plan installer-upgrade R3):
  T15 (silent upgrade from the previous release, installed tree = `files.sha256`) and one **interactive** upgrade from
  the previous public release (U1: the « Mise à jour de Pépite » page names both versions, two clicks, profiles kept,
  one `-mise-a-jour.zip`) — part of the A8 short VM session.

## 2a. GitHub Actions (plan 13)

`.github/workflows/app.yml`; every action is a GitHub-owned action pinned to a full commit SHA (the tag in a comment),
the workflow token is read-only except in the `release` job, `pull_request_target` is never used.

| Job | When | What |
|---|---|---|
| `test` (windows-2025) | every pull request, push to `main`, `v<x.y.z>` tag | the word base of the data release (`--only pepite-data-…zip`), `dotnet build` / `dotnet test --filter "Category!=Timing"` of `Pepite.sln`, the Python suites, `help_lint` — the required check |
| `installer` | a `v<x.y.z>` tag, or « Run workflow » with `installer` ticked | tag = `Version` of `src\Directory.Build.props` (else the job fails); `fetch_data_release.py`, `stage_vcruntime.ps1` (the runner's VC++ runtime), `fetch_innosetup.ps1`, `build_installer.ps1 -NoForbiddenList -OldRelease '' -EspeakSourceArchive …`, plus `-SignedRelease` when the version is listed in `installer\notes\signed-releases.txt` (or, on « Run workflow », `signed_release` is ticked: a rehearsal); artifacts `installer-<v>` (the release folder) and `stage-<v>` (the unsigned stage, for § 2d), kept 14 days (approve the `release` environment within 14 days, else re-run the workflow) |
| `smoke` | after `installer` | `installer\tests\Smoke-PepiteInstall.ps1` on the disposable runner (refuses to run elsewhere): silent per-user install, installed files = `files.sha256`, `--check-config` example → 0 and broken JSON → 2, HKCU uninstall key, silent uninstall removes the folder and the key; `--speech-bench --audio null` reported, never fatal |
| `release` (ubuntu) | pushed tags only (never a « Run workflow », even on a tag), environment `release` (owner approval) | `sha256sum -c SHA256SUMS.txt` and the asset list (`authenticode.txt` included), `actions/attest` on the installer and the symbols, `installer\release_notes.py`, `gh release create --draft --prerelease --verify-tag` with every asset (immutable releases: assets are uploaded while it is a draft; the owner publishes after the checks of plan 13 A8). **Signed release** (installer built with `-SignedRelease`): `actions/attest` on `files.sha256`, `authenticode.txt` and the symbols (never on the installer, which is signed locally), the draft gets every asset **but the installer**, with a short « en préparation » body; the maintainer completes it (§ 2d) |

The forbidden-term list never goes to GitHub: a CI build records « SKIPPED » in `BUILD-INFO.txt`, and the owner's
local rebuild from the same tag runs the full lint before the draft is published. `actionlint` (a downloaded, hash-checked
binary; third-party actions are not allowed in the workflow) is run locally on the workflow files. The online help has
its own workflow, `pages.yml` (§ 2c).

**« Timing » tests: local only (owner decision, 2026-11-18).** The tests marked `[Trait("Category", "Timing")]` use
background threads, timeouts or wall-clock bounds (the echo guard, the caret-read queue, the speech thread, the picture
loader, the background file writes, the performance bounds). They are written to be deterministic (events, the worker's
own start, 30–60 s bounds), but a shared 2-core runner can still starve a thread for seconds, so the `test` job skips
them (`--filter "Category!=Timing"`). They are not skipped anywhere else: the export gate run locally before every
push (`export.py --build`) and a plain `dotnet test Pepite.sln` run all of them, and the export
baseline counts them. A new test that waits on a thread or a clock gets the trait. In the test assembly, `TestSetup`
raises `JsonFileStore.DefaultFlushTimeoutMs` (3 s in the app) to 60 s, so that a test reopening a file after `Flush()`
always finds it written.

## 2d. Signature (Certum)

Plan certum-signing (internal): the tools, the signed package, the CI side and the release checklist
(« Release checklist of a signed release » below; D6 amended). The certificate is named **only by its SHA-1 thumbprint**, in `installer\signing.json` (with its end of
validity, the timestamp servers — `http://time.certum.pl`, then `http://timestamp.digicert.com` — and the exact list of
the 10 PE files of the stage we sign); its subject is never written in the repository, a log, the ledger or a release
asset.

```powershell
# the owner's SimplySign Desktop session must be open (the certificate then appears in Cert:\CurrentUser\My)
$env:PEPITE_SIGN_LEDGER = '<a folder outside the repository>\signatures-usage.csv'
powershell -ExecutionPolicy Bypass -File installer\sign_local.ps1 -Dir <copy of the stage> -WhatIf   # checks only
powershell -ExecutionPolicy Bypass -File installer\sign_local.ps1 -Dir <copy of the stage>           # signs
powershell -ExecutionPolicy Bypass -File installer\sign_local.ps1 -One <file>                        # Inno Setup's Sign Tool
powershell -ExecutionPolicy Bypass -File installer\sign_local.ps1 -Signatures <out>\signatures.txt -Dir <stage> -Also <installer.exe>
python -I installer\release_lint.py --signatures <out>\signatures.txt --expect-thumbprint <signing.json thumbprint> --require Pepite.exe
```

- **`-Dir`** signs a **copy** of the stage (refused: a folder inside the repository, a folder that is or sits under
  a link / junction, a folder holding `files.sha256` or `authenticode.txt`, i.e. the reference stage). Preflight: the certificate by thumbprint with
  its private key (« SimplySign session closed? » otherwise), warning under 60 days to expiry, refusal under 14.
  Selection: the PE files without an embedded signature (plus those already signed by us) must be **exactly** the
  `sign` list, and every other PE file must carry a Valid **embedded** Microsoft signature — else nothing is signed and
  the differences are listed. Only embedded signatures count: `Get-AuthenticodeSignature` also reports catalog
  signatures, and a driver catalog installed on the build PC covered `e_sqlite3.dll` (« Valid », while the file is
  unsigned on every other PC). Then a **canary** (a temporary copy of the smallest file, signed, timestamped, deleted),
  then each file: `signtool sign /sha1 … /fd sha256 /tr <tsa> /td sha256`, 3 attempts per timestamp server (Certum,
  then DigiCert, the server used recorded per file), and a check: our thumbprint, a timestamp, `signtool verify /pa`
  (embedded signature only), the Authenticode digest unchanged (`authenticode_digest.py`). Idempotent: a re-run after an
  interruption skips the files already signed with a timestamp. Log: `-Log`, default `%TEMP%\pepite-sign-<time>.log`.
- **`signatures.txt`** (also written by `build_installer.ps1`): `<status>  <signer thumbprint | Microsoft | ->  <timestamp
  authority | ->  <ProductVersion | ->  <path>`, status of the embedded signature (Valid / Invalid / NotSigned). The
  signed mode of the release lint wants every line Valid, by our thumbprint with a timestamp or by Microsoft, at least one line ours,
  and each `--require <path>` ours.
- **Monthly quota.** Certum allows at most **5 000 signatures per calendar month**. Every `signtool sign` call that may
  reach the key (the canary, each attempt, each `-One`) is appended to a CSV ledger kept **outside the repository**:
  `PEPITE_SIGN_LEDGER` (or `-Ledger`; without one, signing is refused, `-WhatIf` does not need it). The ledger's folder
  must exist and the file must exist and be writable (read-only / locked: refused); `-NewLedger` creates it, on first
  use only. Columns `utc,local_date,mode,file,result,tsa,attempt` (file = relative name only); a `pending` row is
  written **before** each `signtool sign` call and the `ok` / `failed` row after it, so a run killed in between still
  counts its signature. Before signing the script prints « Signatures ce mois : N / 5000 » (`installer\signing_usage.py`,
  month of the local date), warns from 4 000 and refuses when N + planned exceeds 4 900, unless `-Force`; « planned »
  (2 × (files + canary)) is only an estimate, so each attempt is also stopped if it would take the running total over
  4 900. It prints the new total at the end.
- **Tests without the Certum key**: `-Config <temp json>` naming a throwaway self-signed code-signing certificate,
  `-TestCertificate` (its untrusted root accepted, the signature checked with SignedCms; refused for the `signing.json`
  thumbprint) and a **separate** temporary `-Ledger`; remove the test certificate from `Cert:\CurrentUser\My` and
  `Cert:\CurrentUser\CA` afterwards.

### The signed package (`build_installer.ps1 -Sign`, plan certum-signing iteration 4)

The CI builds the stage (with `-SignedRelease`: the LISEZ-MOI's signed wording) and its lists; the maintainer's PC signs a
copy of that stage and packs it. Nothing is rebuilt, so the CI's attested `files.sha256` / `authenticode.txt` stay the
reference of what was signed.

```powershell
# the checkout at the CI's commit; <ci-stage> = the stage-<v> artifact, <ci-assets> = the CI's release assets
$env:PEPITE_SIGN_LEDGER = '<a folder outside the repository>\signatures-usage.csv'
powershell -ExecutionPolicy Bypass -File installer\build_installer.ps1 -Version <v> -WorkDir <work> -Sign `
    -FromStage <ci-stage> -ReferenceDir <ci-assets> [-CiRunUrl <url of the CI run>]
```

- `-ReferenceDir` must hold `files.sha256`, `authenticode.txt`, `BUILD-INFO.txt`, `SHA256SUMS.txt`,
  `symbols-<v>.zip` and `espeak-ng-<commit>.tar.gz` (`size-report.md` when present). Its `BUILD-INFO.txt` must be a
  GitHub Actions build (its « runner image … » and « run https://github.com/…/actions/runs/<id> » lines) and name
  `Pepite <v>`, the checkout's commit and commit date (the installer script, its texts and the installed files' dates
  come from the checkout); a CI build of a dirty tree is refused unless `-AllowDirty` (tests).
- **Attestation check first:** `gh attestation verify` of the `-ReferenceDir` `files.sha256` and `authenticode.txt`
  (`--repo pepite-labs/pepite --signer-workflow pepite-labs/pepite/.github/workflows/app.yml --source-ref
  refs/tags/v<v> --deny-self-hosted-runners`, gh 2.104): the lists that define what is signed must be the ones the
  release job of the tag attested; nothing is signed otherwise. It needs the **gh CLI, logged in** (`gh auth login`; a
  clear error when `gh` is missing). Skipped with `-TestCertificate`, or with `-NoAttestationCheck` for a rehearsal from
  a « Run workflow » build (no tag, no release job, so no attestation): refused unless the CI `BUILD-INFO.txt` has a
  `ref <git ref> (<event>)` line that is not `refs/tags/…`; `BUILD-INFO.txt` then records « NOT checked (rehearsal: not a
  release) », and `release_notes.py --signed` refuses such a package (and a test-certificate one).
- Steps: the CI stage (`-FromStage`) is exactly `files.sha256` (every file, no other, no empty folder:
  `installer\files_sha256.py --check`) and `authenticode.txt` → its LISEZ-MOI has the signed wording → the **full**
  release lint, forbidden-term pass included, on that unsigned stage (never on signed files: a signature names the
  signer) → a copy in `<work>\build\stage-<v>-signed`, checked again; the copy of an interrupted run is **resumed**
  when it is still the CI stage (every file outside `signing.json` identical, the `signing.json` files with the CI's
  Authenticode digests: `files_sha256.py --check --except …` and `authenticode_digest.py --check`), so re-running the
  same command signs only the files left → `sign_local.ps1 -Dir` → `authenticode_digest.py --check` against the CI's list (0 problems) →
  `files-signed.sha256`, whose differences with `files.sha256` must be exactly the `signing.json` files
  (`files_sha256.py --changed`) → ISCC `/DSIGN /Spepite=powershell.exe … sign_local.ps1 -One $f` (`pepite.iss`:
  `SignTool=pepite`, `SignedUninstaller=yes`, `SignToolRetryCount=1`; the compiler signs Setup and the uninstaller,
  at least 2 signed files are required, see `sign-one.log`) → `signatures.txt` and `release_lint.py --signatures`
  with `--require` for each `signing.json` file and the installer → the CI's other assets carried over (checked against
  the CI's `SHA256SUMS.txt`) → `BUILD-INFO.txt` = the CI's, with its `installer` line replaced by
  « installer `<sha256>` — signed and packaged on the maintainer's PC `<date>`; CI run `<url>` », its « forbidden-term
  pass … SKIPPED » line replaced **in place** by the local result (« done on the maintainer's PC, on the unsigned CI
  stage before signing … »; `ConvertTo-SignedBuildInfo`, tested by `installer/tests/test_build_installer_info.py`: the
  two lines side by side read as a contradiction, rehearsal of 2026-12-06), and the attestation / signer lines →
  `SHA256SUMS.txt` over the final assets (installer, symbols, `files.sha256`, `files-signed.sha256`,
  `authenticode.txt`, LISEZ-MOI, DEPLOIEMENT, example, espeak-ng sources, BUILD-INFO, signatures).
- Outputs in `<work>\release-<v>-signed\`; logs (`sign-dir.log`, `sign-one.log`, `iscc.log`, without the signer's
  subject) in `<work>\build\sign-<v>-logs\`. Refused: `-Private`, `-NoForbiddenList`, `-SignedRelease` and the build
  switches; `-FromStage`, `-ReferenceDir` or `-WorkDir` inside the repository; a `release-<v>-signed` that already holds
  the installer, unless `-Force` (rebuilds the package).
- `Smoke-PepiteInstall.ps1` and T15 of `Test-PepiteInstall.ps1` compare the installed files with `files-signed.sha256`
  when the release folder has one.
- **Test run without the Certum key:** `-SignConfig <temp json> -TestCertificate -Ledger <temp csv>` are passed to
  `sign_local.ps1` (as above: a throwaway self-signed certificate, a separate ledger created beforehand with
  `python -I installer\signing_usage.py check --ledger <csv> --planned 0 --create`). Only with `-TestCertificate`, a
  reference built locally (no GitHub Actions lines) and a missing `SHA256SUMS.txt` are accepted.

### After the CI draft: sign, upload, notes (plan certum-signing iteration 5)

A signed release: the version is in `installer\notes\signed-releases.txt` (release-preparation commit), so the tag's
`installer` job builds with `-SignedRelease` and the `release` job (after the owner's approval) attests `files.sha256`,
`authenticode.txt` and the symbols and creates the draft **without the installer** (its body: « En préparation — ne pas
publier »). Then, on the maintainer's PC (a **clean clone of `pepite-labs/pepite` checked out at the tag**, see step 4
of the checklist below; SimplySign session open for the signing step):

```powershell
$v = '<x.y.z>'; $run = '<id of the app.yml run of the tag>'      # gh run list --workflow app.yml --branch v$v
gh run download $run --repo pepite-labs/pepite -n "stage-$v" -D <work>\ci-$v\stage          # the unsigned stage
gh run download $run --repo pepite-labs/pepite -n "installer-$v" -D <work>\ci-$v\release    # the CI release folder
$env:PEPITE_SIGN_LEDGER = '<a folder outside the repository>\signatures-usage.csv'
powershell -ExecutionPolicy Bypass -File installer\build_installer.ps1 -Version $v -WorkDir <work> -Sign `
    -FromStage <work>\ci-$v\stage -ReferenceDir <work>\ci-$v\release `
    -CiRunUrl "https://github.com/pepite-labs/pepite/actions/runs/$run"
python -I installer\release_notes.py --version $v --sums <work>\release-$v-signed\SHA256SUMS.txt `
    --repo pepite-labs/pepite --out <work>\release-$v-signed\notes.md --signed
# after the VM checks (T15 / U1, Smart App Control audit) and the owner's proofreading of notes.md:
$assets = @("Pepite-$v-installation.exe", 'SHA256SUMS.txt', 'BUILD-INFO.txt', 'signatures.txt', 'files-signed.sha256',
            'files.sha256', 'authenticode.txt', "symbols-$v.zip", 'LISEZ-MOI.txt', 'DEPLOIEMENT.txt',
            'exemple-etablissement.json', (Get-ChildItem <work>\release-$v-signed\espeak-ng-*.tar.gz).Name) |
          ForEach-Object { Join-Path <work>\release-$v-signed $_ }
gh release upload "v$v" --repo pepite-labs/pepite --clobber @assets
gh release edit "v$v" --repo pepite-labs/pepite --notes-file <work>\release-$v-signed\notes.md
```

- `--clobber` replaces the CI's `SHA256SUMS.txt` (it listed the unsigned installer), `BUILD-INFO.txt` and
  `signatures.txt`; `files.sha256`, `authenticode.txt`, the symbols, LISEZ-MOI, DEPLOIEMENT, the example and the
  espeak-ng sources are byte-identical to the CI's (`-Sign` checks them against the CI's `SHA256SUMS.txt`), so the
  attestations of the draft's `files.sha256`, `authenticode.txt` and symbols stay valid. Upload while the release is a
  **draft** (immutable releases); the owner publishes it.
- The artifacts expire after 14 days: sign within that time, else re-run the workflow (a new run, new artifacts and
  attestations of the same bytes).
- `release_notes.py --signed` wants the signed package's `SHA256SUMS.txt` (it must list `files.sha256`,
  `files-signed.sha256` and `authenticode.txt`) and its `BUILD-INFO.txt` (next to it, or `--build-info`) with the
  « attestation … verified » line. The notes tell users how to check the Windows signature
  (Propriétés › Signatures numériques, « Open Source Developer » then « le nom du développeur », « Éditeur inconnu » =
  do not run it) and, for experts,
  `gh attestation verify files.sha256` / `authenticode.txt` and `authenticode_digest.py --check authenticode.txt
  <dossier d'installation> --allow-extra unins000.exe` (the uninstaller is the only PE file of an installation folder
  that the stage lacks). The LISEZ-MOI of a signed release carries the same attestation text
  (`installer\notes\attestation-signee.txt`, also in the online help of a listed version).
- **Rehearsal (no tag):** « Run workflow » on a branch with `installer` and `signed_release` ticked (on a tag,
  `signed_release` is refused unless the version is listed), download both artifacts of that
  run, then `-Sign … -NoAttestationCheck` (there is no release job, so no attestation): not a release.

### Release checklist of a signed release (plan certum-signing iteration 6)

Every release from 0.11.4 is signed. Owner ≈ 10 minutes (five moments, marked **owner**); the rest is done by agents
(≈ 1–1.5 h), one step at a time, the owner's answers asked one at a time.

1. **Release preparation commit** (agent, reviewed like any change), on `main`:
   - `src\Directory.Build.props`: `<Version>` = the new version (the only version source: app, tools, `app.yml`,
     `pages.yml`, `build_help_site.py` read it there);
   - `installer\notes\signed-releases.txt`: add the version on its own line (the tag's CI build then runs with
     `-SignedRelease`; the online help renders that version's LISEZ-MOI with the signed wording);
   - `installer\notes\<v>.txt` (release notes body), the usual version strings (`README.md`, this file's examples,
     `build_installer.ps1` / `release_notes.py` examples, `Test-PepiteInstall.ps1`, `site\beta\contact.js`), the
     testers page `site\beta\index.html` (version, date, links; the SHA-256 left as the « À REMPLIR APRÈS LA CI »
     comment) and the Nouveautés pages (one card per feature + « petites améliorations », exact date); the owner
     proofreads the French texts (**owner**, part of the 10 minutes);
   - first signed release only (0.11.4): `README.md` drops « non signée »; the « 0.11.4 » of « Depuis la version
     0.11.4 » / « avant la 0.11.4 » in the testers page, the help, `DEPLOIEMENT.txt` and THIRD-PARTY-NOTICES stays
     (the first signed version). The Smart App Control sentences were made prudent after iteration 7 (« faite pour
     fonctionner avec le Contrôle intelligent activé : gardez-le activé ; si Windows la bloque quand même,
     écrivez-nous »): keep them so until testers confirm (T3 of the 0.11.4 notes).
2. **Tag and CI** (agent pushes the tag after the export gate, owner pre-approval): `app.yml` builds the stage with
   `-SignedRelease`; the owner approves the `release` environment (**owner**); the draft holds every asset but the
   installer, body « En préparation — ne pas publier ».
3. **A8 local rebuild** (agent, § 2 « Comparing a CI build with a local rebuild »), **with `-SignedRelease`**: the
   CI's `files.sha256` lists the signed-wording `LISEZ-MOI.txt`, so a rebuild without the switch differs by that file.
   Same expected differences as before (the VC++ runtime files, the two PDB-path DLLs).
4. **Sign** (agent prepares, **owner** opens the SimplySign Desktop session and types its code; ≈ 2 minutes):
   - **Where:** a clean clone of the public repository `pepite-labs/pepite` (for example the clone used for pushing),
     `git fetch --tags`, `git checkout v<v>`, `git status` clean — never the development repository. The public
     repository's commits are those of the export, so only that clone can be at the commit the CI built, and `-Sign`
     refuses any other commit (the CI `BUILD-INFO.txt` « commit » line: the installer script, its texts and the
     installed files' dates come from the checkout). Found in the rehearsal of 2026-12-06.
   - « After the CI draft » above — `gh run download` of `stage-<v>` and `installer-<v>`, `build_installer.ps1 -Sign
     -FromStage -ReferenceDir -CiRunUrl` (checks the attestations, signs the 10 files, the uninstaller and the installer,
     `signatures.txt`, `SHA256SUMS.txt`), then `release_notes.py --signed`. Check the ledger total it prints
     (« Signatures ce mois »; a release costs ≈ 15).
5. **VM** (agent): T15 and U1 on the signed installer (installed tree = `files-signed.sha256`), the signature of the
   installer and of `Pepite.exe` (Propriétés › Signatures numériques), Smart App Control (iteration 7 procedure).
   What the VM can and cannot show (iteration 7, 2026-12-06/07): the **Smart App Control audit passes are the check**
   (signature only « NoISG » offline, then « ISG » online once: 0 CodeIntegrity 3076 / 3077 events for Pépite files,
   Setup's temporary `is-*.tmp` engine and `_unins.tmp` signed with our thumbprint, installed tree =
   `authenticode.txt` with `--allow-extra unins000.exe`). The evaluation VM does **not** reproduce a real block: with
   Smart App Control « On », online or offline, it let the unsigned 0.11.3 and a fresh unsigned test program run
   (stale Defender platform and signatures, 446 days; cause not proven), so an enforced pass proves nothing more.
   SmartScreen with a Mark of the Web (ZoneId=3) still shows « application non reconnue » for the new certificate (no
   reputation yet); « Informations complémentaires » shows « Éditeur : BE, <region>, <city>, Open Source Developer,
   Open Source Developer » followed by the developer's name, then « Exécuter quand même ».
6. **Upload and publish**: `gh release upload --clobber` + `gh release edit --notes-file` (agent), the owner reads
   `notes.md` and publishes the draft (**owner**). Then, as in § 2c: the `pages.yml` run of the tag is approved only
   after publishing, or rejected (**owner**); the testers-page SHA-256 commit on `main`; a « Run workflow » of
   `pages.yml` with `help: release` (owner approves `github-pages`). The release guard of `build_help_site.py` (§ 2c)
   fails any Pages run while the release is still a draft.
7. **Partner Center (Microsoft Store, plan microsoft-store)** (**owner**, after step 6): new submission of the
   Store app with the **new versioned package URL** on the GitLab.com Generic Package Registry (plan decision 11: the
   GitHub asset URL redirects, which Partner Center refuses)
   `https://gitlab.com/api/v4/projects/90091367/packages/generic/pepite/<v>/Pepite-<v>-installation.exe` (same silent
   parameters, architecture, language and return codes as `development/store/listing-fr.md` § 3, internal) and the
   « Quoi de neuf » text (a short French summary of the Nouveautés, ≤ 1500 characters). The Store never updates
   existing EXE installs: Store users reinstall from the Store (owner decision 7). **Never replace an installer once it
   was submitted to the Store** (neither `gh release upload --clobber` nor a GitLab re-upload: its URL must keep
   serving the same bytes): a fix is a new version.
   Automated via `tools/store/store_update.py` (interne; Microsoft Store submission API for MSI or EXE apps):
   `check --version <v> --sha256 <hex>` (dry run: URL 200 without redirect, SHA-256, Authenticode thumbprint, diff of
   the draft), then `apply` (package URL + « Quoi de neuf », no submission), then `submit` (the owner types the
   version to confirm). An agent without a console may instead run `submit --version <v> --confirm <v>` (owner
   decision 2026-12-17), **only after the owner has explicitly approved the submission of that exact version**: the
   value must repeat `--version` exactly (else exit 1, no network call), every other check stays (re-check, draft on
   this version's URL, installer parameters, « Quoi de neuf », `isReady`, no submission in progress), and the run logs
   « confirmed by --confirm <v> (owner approval given outside the tool) ».

## 2c. Online help on GitHub Pages (plan 13, A10)

`.github/workflows/pages.yml` publishes <https://pepite-labs.github.io/pepite/>: one folder per **minor** version
(`0.10/aide/…`; a patch release replaces its minor's folder); `/` is the home page presenting Pépite (`site/index.html`,
since 2026-12-03; before, `/` redirected to the latest help). Triggers: « Run workflow » on
`main` (input `minor`, default `0.11`, must be the minor of `src\Directory.Build.props`: the site can go live right
after the first public push) and every `v<x.y.z>` tag; environment `github-pages` (owner approval). The other minor folders are rebuilt from the
latest published release tag of each minor (a Pages deployment replaces the whole site).

Where the **current** minor's help comes from (dispatch input `help`, since 2026-11-27):

| Run | Current minor's folder (`<x.y>/aide/…`) | `site/` pages |
|---|---|---|
| dispatch, `help: release` (the default) | `git archive` of the **latest published release tag** of that minor (drafts are not counted), like every other minor: the online help stays the released one while `main` moves on | from `main` |
| dispatch, `help: release`, no published release of that minor yet | from the checkout (`main`) | from `main` |
| dispatch, `help: main` | from the checkout (`main`): only to preview a help that is not released yet | from `main` |
| `v<x.y.z>` tag | from the tag's checkout | from the tag |

So an announcement page of `site/` may be published from `main` before its release, but it may link only to help
sections that exist in the help the run publishes (with `help: release`, the last release's help): otherwise the link
is plain text until the release (owner rule, 2026-11-27: a link to a page that exists, or no link). `check_page` checks
the file exists, not the anchor of another page: check the `#…` of each `{LATEST}/aide/…` link by hand.

```
python -I installer\build_help_site.py --out <site> --fonts <out>\fonts --latest 0.11 --version 0.11=<source tree> --pages site --releases <releases folder>
python -I -m unittest discover -s installer\tests -p "test_build_*.py"
```

The site holds the same files as `aide\` laid out as in an installed copy (`<minor>\aide\…`, fonts in `aide\fonts\`,
next to `THIRD-PARTY-NOTICES.txt`, `COPYING`, `DEPLOIEMENT.txt` and `LISEZ-MOI.txt` — rendered from the template as a
public build does). The transform only adds a banner « Aide en ligne de Pépite <x.y> — l'aide installée avec Pépite
fonctionne sans Internet. » on every page (style rule appended to `style.css`), and a paragraph on the privacy page
(GitHub Pages logs the visits; no audience measurement, no cookie). The CSP and the no-external-link rule stay;
`help_lint --stage` runs on every version folder and fails the build.

`--pages site` (the workflow passes it when `site\` exists) adds the site's own pages: `site\index.html` becomes the
home page `/` (it takes the place of the redirect to the latest help, which the build writes only when `--pages` has
no `index.html`), `site\beta\` becomes `/beta/`, the testers page of the current test release, and
`site\nouveautes\` becomes `/nouveautes/`. The build also writes `/sitemap.xml` for search engines: the absolute
address of every page of `site\` (`x/index.html` as `x/`) and of the latest minor's help pages (`<x.y>/aide/*.html`,
not the `aller/` stubs). The home page carries a `<link rel="canonical">` to `https://pepite-labs.github.io/pepite/`
(the only absolute non-GitHub link `check_page` accepts, on a `<link>`) and Open Graph tags; no analytics. It has no
version number (the testers page has it): update it when the bêta / stable status changes. `robots.txt` cannot live
under `/pepite/` (crawlers read it only at the host root): it is in `site-org-root\`, the content of the separate
organisation-site repository `pepite-labs/pepite-labs.github.io` that sends `https://pepite-labs.github.io/` to
`/pepite/` (`site-org-root\README.md`: how to publish it). `{LATEST}` in a page is replaced by the relative path to the
latest minor folder, so the page reuses the help's `style.css`, fonts, logo and `prefs.js`. `check_page` keeps the
help's shell and CSP and also requires links that resolve in the site (absolute links only to
`github.com/pepite-labs/pepite`) and no e-mail address written out. Update the page by hand for each test release
(version, download link, SHA-256, date, mail subject in `contact.js`). The installer's SHA-256 exists only once the CI
has built the tag: the version commit leaves a marked comment « À REMPLIR APRÈS LA CI » and a sentence pointing to the
release's `SHA256SUMS.txt`; after the draft is checked (plan 13 A8) and published, a small commit on `main` puts the
hash in, then a new « Run workflow » of `pages.yml` (`help: release`) publishes it. The Pages run of the tag itself
shows the interim sentence and a download link that works only once the release is published: approve its
`github-pages` deployment after publishing (or reject it before dispatching the run that puts the hash in). Since
2026-12-03 a tag run whose release is not published yet (still a draft) fails at once with that advice: `/versions/`
lists only published releases.

**Stable privacy page and Store page (plan microsoft-store, 2026-12-09).** With `--pages`, the build also writes
`/vie-privee/index.html` (`privacy_page`): the online `<latest>/aide/vie-privee.html` (so the text never drifts from
the help installed with the latest version), with its relative links rewritten to `../<latest>/aide/…`, its own title,
description and canonical address, a banner naming the help version it comes from, and one sentence on the Microsoft
Store (installing from the Store goes through Microsoft's service; Pépite itself sends nothing). It is checked like a
page of `site/` and listed in the sitemap; `vie-privee` is reserved (`site/` may not hold it). Its address
`https://pepite-labs.github.io/pepite/vie-privee/` is the privacy URL of the Store listing. `site/microsoft-store/` is
the maintained page « Pépite dans le Microsoft Store » (updates, coexistence with a GitHub copy, start with Windows,
pupils' data, silent parameters and return codes); it does not link the Store listing until it is live (TODO comment
in the page; that absolute link will also need to be allowed by `check_page`). Until the listing is live it is
worded « bientôt » (future tense) and carries `<!-- no-sitemap -->`: `build_help_site.py` publishes a `site/` page
with that comment but leaves it out of `sitemap.xml` (owner decision 10); remove the comment when the page switches to
the present tense.

**Release guard (plan certum-signing, 2026-12-06).** With `--pages` and `--releases`, `build_help_site.py` also
refuses the site's own pages when they were written for a release that is not published yet: the testers page must
name only `Pepite-<latest>-installation.exe` (latest = the newest published release), a page carrying the
`<!-- signed-wording -->` comment (the signed-release texts of `site/beta/` and `site/nouveautes/`) needs `<latest>` in
`installer/notes/signed-releases.txt`, and no `id="v<x>-<y>-<z>"` section of `site/nouveautes/` may be newer than
`<latest>`. So a « Run workflow » of `pages.yml` on `main` **fails on purpose** from the moment `main` holds texts for
the next release (since 2026-12-06: the signed wording written for 0.11.4) until that release is published; the
tag's run, approved after publishing, passes. Remove the marker only from a page that no longer has signed wording.

**`/versions/` — « Toutes les versions » (owner 2026-12-03), generated, never edited by hand.** The workflow fetches,
read-only with `gh`, each published app release `v<x.y.z>` of the tag list (`gh release view <tag> --json
tagName,publishedAt,isDraft,isPrerelease,url,assets` and its `SHA256SUMS.txt`) into a folder passed as
`--releases`; `installer\build_versions_page.py` (tested with a fixture, no network:
`installer\tests\test_build_versions_page.py`) turns it into one table, newest first: version (the newest marked
« dernière version », « version de test » for a GitHub pre-release), publication date (the **UTC** date of
`publishedAt`: a release published late in the evening in Belgium may show the next day), installer download and release page, the installer's
SHA-256 (from `SHA256SUMS.txt`, cross-checked with the asset `digest` when GitHub gives one), the link to its section
of `nouveautes/index.html` when an `id="v0-11-3"`-style anchor exists, and the link to its minor's online help. A
missing installer asset or hash line fails the build; so does an API failure (no « tags only » fallback: the tag list
already needs the same API, and a page without hashes is worse than no update); the workflow also checks that it
fetched one release per tag. On small screens the table becomes one card per version (CSS only); its ARIA roles keep
it a table for screen readers. The same option adds, on **every page
of every minor's online help** (old minors built from their tags included), a footer line « Aide de la version <x.y> ·
Autres versions » to `../../versions/index.html` — after `help_lint` has checked that help as installed, since the
installed help may not link outside its folder; `aide\` itself is not changed. The home page, `/beta/` (next to the
download) and the sitemap link `/versions/`. Locally, fetch the same files with the two `gh` commands into a folder
outside the repository and pass `--releases <folder>` (without it, the links to `versions/` are reported broken).
So the home page and `/beta/` need **at least one published app release**: before the first one, `pages.yml` passes no
`--releases` and the build fails on those links.

**Release step — « Nouveautés » pages (every release, owner 2026-11-28).** At release prep, next to the version
commit, add to `site/nouveautes/` one page per important new feature **and** one « Petites améliorations » page for
the rest (one folder each, `index.html` + `img/`, same shell and `nouveautes.css` as the existing pages), and one card
per page in `site/nouveautes/index.html`. Page rules: French, « vous » (parents, teachers, therapists, testers);
real screenshots of that version taken in the test VM (installed release build, cropped, optimised PNG, no
personal data, user name or path visible); « Page publiée le … » dated; say when the version is a bêta / test
version; no broken link (a `{LATEST}/aide/…#anchor` link only if the anchor exists in the help that the Pages run
publishes, otherwise no link); never an offensive word, not even as an example; no mention of where feedback came
from. Then the site build above (0 problem(s)), a link / anchor check and the forbidden-term scan; **the owner
proofreads the pages before they are published** (a `pages.yml` run).

## 2b. Try the predictor

```
dotnet run --project src/Predict.Cli -c Release -- src/Data.Build/out/prediction.sqlite orizon maizon boku
```

Expected: `orizon → horizon …`, `maizon → maison …`, `boku → beaucoup …`.

## 3. Run the quality benchmark

```
dotnet run --project src/Predict.Eval -c Release -- src/Data.Build/out/prediction.sqlite src/Predict.Eval/cases.json
```

Prints per-case hits and a per-category scorecard (top-1 / hit@8 / MRR + a GOOD/FAIR/POOR grade). Add cases to
[`src/Predict.Eval/cases.json`](../src/Predict.Eval/cases.json).

For the **large held-out benchmark** (overall quality + keystroke savings) pass a `.txt` of sentences the
model was *not* trained on:

```
dotnet run --project src/Predict.Eval -c Release -- src/Data.Build/out/prediction.sqlite held_out.txt --max 20000
```

Methodology and current numbers are in [evaluation.md](evaluation.md).

## Notes

- The C# projects are a plain SDK solution; open `src/` in Visual Studio / Rider, or use the `dotnet` CLI.
- `Predict.Core` is the reusable library; `Predict.Cli` / `Predict.Eval` are thin drivers.
