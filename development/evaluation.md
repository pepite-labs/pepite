# Predictor quality benchmark

How we judge whether the open predictor is good. Implemented in
[`src/Predict.Eval`](../src/Predict.Eval); run it as in [BUILD.md](BUILD.md) § 3.

Commit ids cited below refer to the pre-publication history, which is not public.

The tool (`Predict.Eval`) has **two modes**, auto-detected by the second argument:

- **`cases`** (a `.json`) — the curated, hand-labelled cases. Good for *specific* behaviours (phonetic,
  transposition, named context phrases).
- **`heldout`** (a `.txt` of sentences) — a **large-scale** automatic benchmark on text the model was not
  trained on: next-word and completion accuracy by prefix length, plus keystroke savings. Good for
  *overall* quality and for tuning, because it is a number over thousands of predictions.

```
dotnet run --project Predict.Eval -- <db> cases.json
dotnet run --project Predict.Eval -- <db> heldout.txt --max 20000
```

## Large held-out benchmark (the honest overall quality number)

For every word of held-out text, give the model the previous words plus the first *p* letters of the word
and check the rank of the true word. Metrics per *p*: top-1 / top-3 / hit@8 / MRR, plus **keystroke
savings** (KSS — the share of letters you *don't* type if you accept the word as soon as it is the top
suggestion; the standard AAC word-prediction metric). `p = 0` is pure **next-word** prediction from context
alone (`PredictNext`, the grey ghost word a keyboard shows).

Current model — **stupid-backoff LM (4-gram) + tuned weights**, measured on two held-out sets *not in
training*: OpenSubtitles (same conversational domain as part of the corpus) and Wikipedia (a different,
formal domain). The gap between them is the honest spread of real-world quality.

```
                       in-domain (subtitles)        cross-domain (Wikipedia)
prefix     top1  hit@8                   top1  hit@8
next       0.502  0.770                  0.141  0.349     <- context only, before any letter
1 letter   0.765  0.948                  0.362  0.665
2 letter   0.876  0.985                  0.568  0.798
3 letter   0.930  0.996                  0.636  0.846
KSS        78.7 %                        44.2 %
```

Re-measured 2026-11-08 with the current DB (`Predict.Eval <db> <heldout> --max 20000`, first 20 000 held-out
words of each set; identical in the plan-02 and plan-03 runs). The figures first published here (KSS 78.8 % /
45.4 %) came from an earlier run of the same model and are superseded; the 4-gram comparison table below
keeps the numbers of that earlier run.

**Elisions (plan 04, D22, 2026-11-09).** The engine now favours vowel / mute-h words after a bare elision in the
context (`ElisionBoost`, ×8 on the probability; `--elision-boost F` overrides it). Held-out, `--max 20000`, same
sets — KSS overall and on the subset of words that follow an elision (`l d j m n s t c qu jusqu lorsqu puisqu`):

| boost | subtitles KSS | after an elision (1 602 words) | Wikipedia KSS | after an elision (1 000 words) |
|---|---|---|---|---|
| 1 (off, before) | 78.7 % (19 062 / 89 416) | 81.6 % (1 321 / 7 177) | 44.2 % (53 838 / 96 515) | 52.6 % (2 857 / 6 027) |
| 4 | 78.7 % (19 062) | 81.6 % (1 321) | 44.2 % (53 837) | 52.6 % (2 856) |
| **8 (default)** | 78.7 % (19 062) | 81.6 % (1 321) | 44.2 % (53 836) | 52.6 % (2 855) |
| 16 / 32 | 78.7 % (19 062) | 81.6 % (1 321) | 44.2 % (53 836) | 52.6 % (2 855) |

The boost is neutral in-domain and saves 2 letters cross-domain: after `l d qu…` the n-gram tables already list
almost only vowel-initial words, so it only matters when the model backs off to unigrams (rare words). It is kept
because it is a ranking hint that cannot hurt (8 = smallest value reaching the best score). The display mapping
(`l` → `l'`) is applied after ranking, so it does not change these measures. Curated set: 15 new `elision` cases
(`[vers] → l'`, `[vers l'] h → horizon`, `[parce qu'] → il`, `[je] m → m'`, `[l'] hu → huile`…, empty `typed` =
next-word): hit@8 1.00, top-1 0.47; the 31 earlier cases are unchanged (hit@8 1.00, top-1 0.81).

Reading it: on conversational text (the target use case — messages, everyday sentences) the user types
~21 % of the letters; on formal encyclopedic prose, ~55 %. The truth for a given user is between, nearer the
conversational end. Corpus: Tatoeba + Leipzig news 1M + **OpenSubtitles fr** ≈ 5.7 M sentences;
`prediction.sqlite` ≈ 163 MB; 0.26 ms/prediction, 107 MB RAM (within the ≈ 240 MB budget).

### Smoothing + weight tuning (what moved these numbers)

The ranking was changed from a crude blend (`TriWeight·tri + bi`) to a proper **stupid-backoff language
model** — `P(word | prev2, prev)` backing off trigram → bigram → unigram (the unigram from Lexique
frequency) — plus the frequency-gated prefix bonus and the edit penalty. Then the weights were tuned on a
**disjoint dev split** by maximising a fast proxy (top-1 at 1 + 2 letters), with **keystroke savings
re-measured on a held-out test split** (`Predict.Eval … --sweep`):

| | top-1 (next) | top-1 (1 letter) | **KSS** |
|---|---|---|---|
| old crude blend | 0.186 | 0.496 | 56.6 % |
| **backoff LM + tuned** (`WPrefix=1, WEdit=1, Alpha=0.2`) | **0.321** | **0.653** | **69.8 %** |

The smoothing is the dominant gain (KSS ≈ +12 pts); the weight sweep added a further **+0.59 pt** on the
clean test split (69.18 % → 69.77 %). The tuned weights are the engine defaults. The curated set is
unchanged (top-1 0.81, hit@8 1.00) — the backoff did not cost any specific behaviour.

### 4-grams — a big *in-domain* gain, but domain-sensitive

Adding a 4-gram level (3 words of context) was measured with the engine's `--no4gram` toggle on the same
test sets:

| held-out | trigram KSS | +4-gram KSS | real gain |
|---|---|---|---|
| subtitles (in-domain) | 69.8 % | **78.8 %** | +9.0 |
| Wikipedia (cross-domain, unseen) | 45.0 % | **45.4 %** | **+0.4** |

So 4-grams help **a lot** when the text resembles the training corpus and **almost nothing** on novel formal
text — most of the in-domain gain is remembered stock phrases (subtitles repeat them between train and
test). This is exactly why the benchmark now carries a **cross-domain** test: a single in-domain KSS number
(78.8 %) would badly overstate general quality. 4-grams are kept on by default (they help the conversational
use case and cost ~50 MB), but the realistic everyday-writing KSS is between the two columns. The lesson for
a shipped product: **train the n-grams on text like what the user writes**, and tune the weights on that
domain.

## Method (curated cases)

A **case** is `{ category, context?, typed, intended }`
([cases.json](../src/Predict.Eval/cases.json)):

- `typed` — what the user has entered (often a phonetic misspelling), `intended` — the word they meant.
  An empty `typed` asks for next-word prediction from the context; suggestions are compared as the bar shows
  them (elisions with their apostrophe, `Elision.Apply`).
- `category` — `phonetic` (dyslexic/sound spelling) or `completion` (normal prefix).
- 0.12.0 (optional): `minLetters` — the case is asked as below « Proposer des mots après N lettres » with that N
  (`PredictSameSoundOnly`; nothing with no letter); `never` — words that must not be in its bar; an empty `intended` —
  the bar must be empty ([cases-min-letters.json](../src/Predict.Eval/cases-min-letters.json)).

For each case we ask the engine for its top suggestions and find the **rank** of `intended`. Metrics:

- **top-1** — intended is the first suggestion.
- **hit@8** — intended is in the top 8 (the bar shows up to 8 words).
- **MRR** — mean reciprocal rank (1/rank), rewards ranking it higher.

Aggregated per category and overall, with a grade: **GOOD** (hit@8 ≥ 0.85 and top-1 ≥ 0.55), **FAIR**
(hit@8 ≥ 0.65), else **POOR**.

## Score — v4 (trigram context + two phonetic keys + **transposition/edit feature**)

(MRR re-measured 2026-11-08 with the current 4-gram DB: completion 0.70, overall 0.89; top-1 and hit@8 unchanged.)

```
category        cases   top1   hit@8   MRR
completion          6   0.50   1.00    0.70
context2            5   1.00   1.00    1.00
phonetic           14   0.86   1.00    0.92
transposition       6   0.83   1.00    0.92
overall            31   0.81   1.00    0.89   => GOOD
```

**Reading it.** The intended word is in the top 8 on **every** case (hit@8 = 1.00), top-1 0.81.
The remaining non-top-1 cases are reasonable (`tortu→torture` outranks `tortue` by frequency — a labelling
nuance).

### What changed, step by step (each verified by the benchmark)

| step | change | fixed |
|---|---|---|
| v2 | **bigram** context `P(word\|prev)` (Tatoeba) | `sou→souris`, `bo→beau` |
| v3 | **trigram** context `P(word\|prev2,prev)` (+ Leipzig news 1M; 1.73 M sentences) | 2-word-context cases |
| v3 | **2nd phonetic key** from Lexique's `phon` (real pronunciation) | `famme→femme` (irregular) |
| v3 | **frequency-gated** literal-prefix bonus | `oto→auto` |
| v4 | **transposition / edit-distance feature** (Damerau-1, on by default) | all letter-inversions: `lbeu→bleu`, `porbleme→problème`, `jadrin→jardin`, `bojnour→bonjour`, `masion→maison`, `oridnateur→ordinateur` |

Ranking: `log10(freq+1)` + `CtxWeight·log10(TriWeight·tri + bi + 1)` + `PrefixBonus·gate(freq)`, with
edit-distance candidates added at `−EditPenalty` (they rank below clean matches but still surface). Context
counts settle ties — `une souris` 105 ≫ `une sous` 5, `fait beau` 81 > `fait bon` 32.

### Transposition / inversion

Prefix and sound-alike matching alone catch a transposition only when the mangled word still begins
correctly or still sounds close, and miss the rest (`lbeu→bleu`). The engine therefore adds an explicit
**Damerau distance-1** branch (transposition, deletion, substitution, insertion) over an accent-insensitive
lexicon index — **on by default** — so letter inversions are handled as a first-class feature
(`lbeu→bleu`, `jadrin→jardin`, `oridnateur→ordinateur`).

## Personal words (plan 10A, 0.8.0, 2026-11-14)

Commands (`Predict.Eval`, same DB and sets as above; `<work>` = the local bulk-data folder):

```
Predict.Eval <db> cases.json | heldout_subs_40k.txt | heldout_wiki_8k.txt [--max 20000]           # no list: identical to 0.7
Predict.Eval <db> <set> --user personal-fixture.json [--oov-typed]                                 # an unrelated class loaded
Predict.Eval <db> cases-personal.json --user personal-fixture.json                                 # names, lessons, « Mes fautes »
python -I src/Data.Build/build_lesson_set.py <work>/lesson-set-wiki                                # 20 Wikipedia articles
Predict.Eval <db> <work>/lesson-set-wiki --lesson-set [--sweep-user --cases … --user … --neutral a.txt,b.txt]
Predict.Cli <db> --bench-user                                                                      # speed, 0 / 1 000 / 15 000 words
```

`personal-fixture.json` (committed, invented): 25 first names (one hyphenated), a school, a hyphenated town, two lessons
(volcanoes, digestion: 30 words) and 20 « Mes fautes ». `cases-personal.json`: each fixture word typed with 1 and 2
letters in a short context (names with their capital), each pair's spelling and its first 3 letters, and 22
sentence-start words typed with a capital (« Le », « Nous »…: they must not lose to the names). The **lesson-domain
set**: 20 French Wikipedia articles on school topics (volcan, dinosaures, système solaire, Égypte antique… — titles,
revision ids and SHA-256 in `<work>/lesson-set-wiki/manifest.json`; Wikipedia is not in the training corpora); the first
half of each article (≤ 10 000 characters) is the lesson pasted into `LessonExtractor` (its default ticks: 8 136 list
words in all), the second half the test text; KSS with `--oov-typed` (a word the engine cannot propose costs all its
letters, so both runs count the same words). A first, keyword-selected set (sentences of Leipzig `fra_wikipedia_2021_1M`
mentioning the topic) was dropped: the two halves shared too few rare words (0.4 % of the test letters were new words
of the list, against 1.8 % for the articles).

**Weights** (`--sweep-user`, dev = even topics, test = odd topics; neutrality on the first 2 000 words of each held-out set
with the fixture). Three scoring forms were tried:

| Form | lesson gain (dev / test) | names top-1 ≤ 2 letters | Wikipedia loss with the fixture |
|---|---|---|---|
| log bonus `+WUser` (× 10 / × 100 on the probability), keyword set | +0.75 / +0.50 (WUser 1, from 2 letters); −0.7 / −1.0 (WUser 2) | 0.21–0.37 | −0.07 … +1.00 pt |
| mixture `P + λ/N` (share of the list), keyword set | −0.6 … −1.8 | 0.56–0.63 | +0.46 … +1.82 pt |
| **unigram-level lift `max(s, α³(uni + WUser·w))`**, article set | **+0.99 / +0.80** (3e-4), +0.71 / +0.56 (1e-3), +0.36 / +0.11 (3e-3) | 0.39–0.44 | +0.10 … +0.13 pt |

The log bonus lifts a list word over context (n-gram) predictions and over its own inflections (« éruption » boosted,
« éruptions » typed); the mixture gives each word of a short list (names) a huge share. The kept form lifts only the
unigram level: it never displaces a context prediction. Names (stored with a capital) get `× NameCapitalLift` when the
pupil starts with a capital and `× NameLowercaseShare` (0.1) otherwise. Chosen: **`WUser` 1e-4, `NameCapitalLift` 30,
`NameLowercaseShare` 0.1, `WSpelling` 3, `UserUnigram` 1e-6** (lesson gain +0.98 at 1e-4, +0.91 at 3e-5; names 0.386 and
sentence-start words unchanged at 30, 0.318 at 100).

**Results** (final build):

| Measure | Target (plan) | Result | |
|---|---|---|---|
| No list: `cases.json`, subtitles, Wikipedia | identical to 0.7.2 | identical (output byte for byte, timings aside): 0.70 / 1.00 GOOD; KSS 78.7 % (19 062 / 89 416), 44.2 % (53 836 / 96 515) | met |
| Unrelated fixture loaded: KSS loss | ≤ 0.1 pt each | subtitles **−0.02** (19 041: a gain), Wikipedia **+0.06** (53 897); `cases.json` unchanged (0.70 / 1.00) | met |
| The same with the text's capitals kept (`--keep-case`: each word typed as written, a word after `. ! ? …` is a sentence start) | ≤ 0.1 pt each | without a list identical to the lowercase runs (19 062 / 53 836); with the fixture subtitles **−0.02** (19 041), Wikipedia **+0.07** (53 901) | met |
| Lesson-domain set, `--oov-typed` | ≥ +2.0 pts (reject < +1.0) | **+0.98 pt** (36.11 % → 37.09 %, 93 151 → 91 720 of 145 793 letters) | **not met, accepted by the owner 2026-11-14** |
| `cases-personal.json`: names / lesson words top-1 within 2 letters | ≥ 0.8, hit@8 = 1.0 | **0.386** pooled — names at 2 letters top-1 0.67, hit@8 1.00; lesson words at 2 letters top-1 0.04, hit@8 0.19 | **not met, accepted by the owner 2026-11-14** |
| « Mes fautes » exact → top-1 | 1.0 | exact 1.00 (20), 3-letter prefix 1.00 (18) | met |
| Sentence-start words (capital typed: no context, or after « Il pleut. », « Bonjour ! »…; 30 cases) | not worse than without a list | top-1 0.53 / 0.43 / 0.50 (1 letter, 2 letters, after a sentence) — the names are not lifted by a sentence-start capital | met |

Why the two gaps: the oracle of the article set caps what a list can give — words of the list that are new to the
lexicon are 1.8 % of the test letters and rare known ones (rank > 20 000) 7.7 %; lifting known words further costs more
(context predictions and inflections) than it saves. The personal cases put each lesson word after a short context that
strongly predicts common words (« on parle du » → « mal », « marché »), and several list words share their first two
letters (« ma »: Maël, magma, magmatique) — only one can be first. Reaching 0.8 would need the list to override context
predictions, which the neutrality and lesson measures above reject. Next measured steps (not in 10A): a next-word
(n-gram) bonus for list words after their own lesson context, lemma families (lift « éruptions » with « éruption »).

**Speed** (`Predict.Cli --bench-user`, this PC, quiet: **one** set of 2 000 queries — prefixes of 1–7 letters, half from
the 15 000-word list, half common inputs, context « il fait » — run with 0, 1 000 and 15 000 words; 200 warm-up queries,
3 rounds; rounds 2–3 shown, round 1 in brackets):

| User words | Build | Snapshot (managed) | mean | p50 | p95 | max |
|---|---|---|---|---|---|---|
| 0 | — | — | 0.32 ms (0.52) | 0.09 | 1.20–1.21 (2.07) | 17–23 ms |
| 1 000 (983 forms + 466 pairs) | 1.5–1.6 ms (4.1) | +0.3 MB | 0.39 | 0.11 | 1.42–1.43 | 16–19 |
| 15 000 (10 718 forms + 466 pairs) | 19–20 ms (30.3) | +2.6 MB | 0.45 | 0.13 | 1.74–1.77 | 16–18 |

On the same queries 15 000 words add **≈ 0.55 ms to the p95** and nothing to the max (which comes from the engine's
1-letter prefixes, as with no list). The plan's absolute gate (p95 ≤ 0.6 ms, max < 5 ms) is not met by the 0.7 engine
itself on this PC; the personal pass adds the 0.55 ms. A short prefix over thousands of new words scores only the 32
heaviest / shortest of them (`ShortlistSize`: new words the context never saw all score alike): without it a 1-letter
prefix over 10 000 class words took 15–16 ms in the VM.

**Snapshot build**: 19–20 ms warm, 30 ms the first time, for 15 000 words (gate ≤ 30 ms: met warm). Since the review
fixes the app reads the files and builds the snapshot **on a worker thread** and only swaps it in on the UI thread; before
that the 0.8.0 VM run measured 164 ms at start (three files read) and 144 ms on the first switch to a pupil, on the UI
thread. The last two snapshots are kept, so going back and forth between two pupils reuses them (VM: 1–5 ms).

**Memory** (xUnit `Word_Store_Memory_With_15000_Words`, managed heap after a full GC): three word files (« Classe » 10 000 +
two pupils × 5 000) loaded and both pupils' 15 000-word snapshots cached = **+9.9 MB** (13.9 MB before the review fix that
drops each file's JSON tree once read). The plan's gate is ≤ +5 MB working set: **not met, accepted by the owner 2026-11-14** (re-measure if more than two
snapshots are ever cached) for 20 000 stored words and two
cached snapshots (one 15 000-word snapshot alone is +2.6 MB). **App, VM recheck** (final build, the same steps three
times — start, switch Léa → Tom → Léa, 20 s idle — with no word file, with « Classe » 10 000 + Léa 5 000 + Tom 5 000, and
with no word file again): working set 283 / 267 / 285 MB, private bytes 263 / 266 / 253 MB. The difference with 15 000
words (+3 MB private against the first run, +13 MB against the third) is within the run-to-run spread (10 MB between
the two runs without words); the plan's ≤ +5 MB gate cannot be confirmed or refuted at that resolution. (The 917 MB seen
at the end of the first W9 run came after long typing bursts and many switches, with no same-run baseline.)

## Spelling indicator (plan 10B, 0.8.1, 2026-11-14)

```
Predict.Eval <db> spelling-cases.json --spelling [--user personal-fixture.json]
```

`spelling-cases.json` (committed, 275 cases written for this test): each case is a short text typed from the start of a
document; the mark of its last word is computed as the keyboard does (`SpellingIndicator.LastWord` gives the same finished
word as the keyboard's tracker — an xUnit test types every case into `WordTracker` and compares) and compared with the
expected one. Categories: correct lexicon words in sentences (64, with accents, inflections, a capital at a sentence start,
punctuation after them), **phonetic misspellings** of known words (75: silent letters dropped or added, o/au/eau, s/ss/c/ç,
an/en, ai/è, f/ph, k/qu/c, g/j, h dropped, double letters — « maizon », « famme », « abitude », « kado », « bocou »), accents
missing (15), numbers, acronyms, proper names, elisions, hyphenated words, punctuation and addresses, random letters, typos,
homophones that are real words, and the word being typed.

| Category | Cases | ✓ | ≈ | ? | none | as expected |
|---|---|---|---|---|---|---|
| lexicon (correct words) | 64 | 64 | 0 | 0 | 0 | 64 |
| phonetic misspellings | 75 | 5 | 62 | 8 | 0 | 62 |
| accents missing | 15 | 0 | 15 | 0 | 0 | 15 |
| elisions (« l'école », « l'ecole », « aujourd'hui », « l' ») | 18 | 11 | 2 | 0 | 5 | 18 |
| hyphenated (« peut-être », « Jean-Pierre », « a-t-il ») | 10 | 0 | 0 | 0 | 10 | 10 |
| numbers (« 3pommes », « le 2e », « 10h », « J'ai 3 pommes ») | 11 | 2 | 0 | 0 | 9 | 11 |
| acronyms (« SNCB », « la SNCF ») | 8 | 0 | 0 | 0 | 8 | 8 |
| proper names (« Bruxelles », « Emma », « avec Léa ») | 17 | 2 | 0 | 0 | 15 | 17 (never red) |
| punctuation, addresses (« www. », « https://www.ecole.be », « ecole. »), line ends (« la maizon⏎ ») | 26 | 12 | 4 | 0 | 10 | 26 |
| random letters (« xqzt ») | 7 | 0 | 0 | 7 | 0 | 7 |
| typos (« maisno », informational) | 5 | 0 | 1 | 4 | 0 | 4 |
| homophones that are words (« ver », « foret », informational) | 7 | 7 | 0 | 0 | 0 | 7 (✓ by construction) |
| the word being typed (« mai », « mais » ✓; « maiz », « SNC » none) | 12 | 5 | 0 | 0 | 7 | 12 |

| Gate (plan 10B) | Target | Result | |
|---|---|---|---|
| Correct lexicon words (and every number, acronym, name, elision, hyphen, punctuation case) red | 0 | **0** | met |
| Every finished word before the last one along each case (317 judged as typed: « www. » before « ecole », « l » before « école »…) red | 0 | **0** (✓ 244, ≈ 1, none 72) | met |
| SoundsLike recall on the phonetic misspellings | ≥ 0.8 | **0.827** (62 / 75; 0.886 = 62 / 70 without the 5 misspellings that are lexicon forms: « tortu », « souri », « nui », « kan », « fau ») | met |
| No list / indicator off: `cases.json`, subtitles, Wikipedia identical to 0.8.0 | identical | `cases.json` output **byte for byte** identical to a 0.8.0 build; KSS **78.7 % (19 062 / 89 416)**, **44.2 % (53 836 / 96 515)**, after-elision 81.6 % / 52.6 % — the recorded 0.8.0 numbers (the engine's `Predict` / `PredictNext` are unchanged; `Check` is a separate call) | met |

The intended word is the first candidate for 50 / 75 and among the candidates for 60 / 75 (what a click on ≈ shows). Misses
(red instead of ≈): « pharmasie », « ivert », « samdi », « bisiclette », « cocho », « profeseur », « zoizo », « pingoin » —
the grapheme fold differs (s between vowels → z, a dropped or added final consonant) and no Lexique pronunciation matches
the *whole* key. A typo is red, not ≈ (« maisno »; « chein » gets ≈ « chaîne » from the fold). With `--user
personal-fixture.json` the fixture's names become ✓ (9 of 17 names cases) and nothing else changes.

**Proper names** (decided in 10B): an unknown word with a capital is never marked. A first version kept ≈ at a sentence
start (« Maizon » → ≈ maison); the names cases then showed « Emma » ≈ « aimât » and « Inès » ≈ « in » — dropped.

**Review fixes (0.8.1)**: a word finished by « . » / « : » is only ✓ until a space follows (« www. » and « https: » were red
before, « ecole. » ≈ for one key); a fragment typed after a jump the keyboard could not read is not marked; the Eval now
judges every finished word of each case, not only the last; « ca va » became « ca » (the case was about « ca »).

**Speed** (`Check` over the 271 case words × 200 = 54 200 calls, this PC, after the review's rewrite without LINQ / closures):
mean **1.4 µs**, p99 **7.6 µs**, max 0.9–1.1 ms (0–1 call over 1 ms), **2 gen-0 collections and none of gen 1 / 2** during the
loop, ≈ 245 bytes allocated per call. The first version (LINQ) measured mean 2.4 µs, p99 11 µs and single 9–13 ms outliers;
their cause was not measured then (GC counts were not recorded), so it stays unverified. In the app the check runs on the UI
thread once per update while a finished word is kept; VM figures: development/keyboard.md § Spelling indicator.

## Names pack (plan 10C, 0.8.2, 2026-11-14)

```
Predict.Eval <db> <cases.json | heldout.txt | spelling-cases.json --spelling> [--names <noms folder>] [--names-twice]
Predict.Cli <db> --bench-names <noms folder>
```

The « Noms propres » pack, edition 2026.1 (`src/Data.Build/pepite-noms/`, D30): **31 299 names** after the 2026-11-15
rebuild (Statbel newborns, places below first names; 6 `restreint`); the breakdown below is of the first build (31 297):
29 089 first names
(4 964 predicted, 24 125 recognised only), 247 countries + 7 continents, 3 + 9 + 560 Belgian regions / provinces /
municipalities, 14 + 96 French regions / departments, 901 towns, 371 historical figures; 258 flags. Folder **2.88 MB**
(`noms.json` 2.6 MB + 258 PNG), zip **0.46 MB**. In the engine: 32 110 indexed forms (names, variants, parts).

| Measure (gate, plan 10 / study 10c) | Result | |
|---|---|---|
| No pack: `cases.json`, subtitles, Wikipedia identical to 0.8.1 | `cases.json` output identical; held-out results identical to the 0.8.1 build of HEAD `3c6c148` (KSS **78.7 % (19 062 / 89 416)**, **44.2 % (53 836 / 96 515)**, every rate line equal) | met |
| Pack loaded, held-out KSS loss ≤ 0.1 pt | subtitles **78.7 % → 78.7 %** (19 062 → 19 062 letters); Wikipedia **44.2 % → 44.2 %** (53 836 → 53 844 letters: −0.01 pt; top-1 / hit@8 at 3 letters 0.636 → 0.636 / 0.846 → 0.845) | met |
| Pack loaded, `cases.json` top-1 loss ≤ 0.02, hit@8 unchanged | output identical to the run without the pack | met |
| `cases-personal.json` with `personal-fixture.json` | identical with and without the pack; since the capital bonus (`NameCapitalBonus` 2.5, which also lifts capitalised list words without the pack) top-1 within 2 letters **0.474** (0.8.1: 0.386), « Mes fautes » 1.000, sentence-start words 0.500. « No pack = 0.8.1 » holds for profiles without capitalised list words | met (improved) |
| `--spelling`: 0 wrong reds, no name ≈ | wrong reds **0** (and 0 among the 371 inner words); **87 name cases** (17 of 10B + 70 new): ✓ 86, ≈ **0**, ? 0, none 1 (« Mme Dupont »: a surname, not in the pack). Without the pack: ✓ 14, ≈ 6 | met |
| Sentence-start misspellings (35 new cases, « Maizon », « Bocou »…) | with the pack ≈ **30 / 35 = 0.857** after the owner decision of 2026-11-15 (« Pome », a very rare name, is now ≈ pomme at a sentence start; no name case flipped: 86 ✓, 0 ≈), red 0; misses « Kan » (✓: a Lexique form, not a name), « Samdi », « Cocho », « Profeseur », « Zoizo » (no mark: the same fold misses as in lowercase, 10B); without the pack 30 / 35 | reported |
| Phonetic recall (10B gate ≥ 0.8) | 62 / 75 = **0.827** (unchanged); intended word first 49 / 75 (50 without the pack) | met |
| Memory ≤ +15 MB | `Predict.Cli --mem-names`, 3 fresh processes (identical runs; .NET 8 runtime on this host, the app ships .NET 6): parse **+4.1 MB managed** (records, freed after the build), layer **+4.9 MB managed kept**; after a compacting GC the process keeps **GC committed +8.8 MB, private bytes +14.7–15.6 MB (median 14.9), working set +16.3–16.5 MB (median 16.3)**. Attribution: 4.9 MB the layer; ≈ 3.9 MB GC memory committed for the parse's peak and not given back; ≈ 6 MB outside the GC heap (JIT code of the parser and the build, first use of the JSON reader). The first parse used `JsonNode` (+30.8 MB managed), then `JsonDocument` (+19.9), now a forward-only `Utf8JsonReader` with no document. VM (app, .NET 6): +12.2 MB in one session, not reproducible in a second (the guest trimmed working sets) | private bytes at the limit before the streaming load (working set +16.3 MB, 1.3 MB over). **After the streaming load** (owner request 2026-11-15: one pass straight into the layer, no record list; `--mem-names-stream`, 3 fresh processes): managed +4.9 MB, GC committed +8.0 MB, **private +13.4 / 14.0 / 14.4 MB (median 14.0)**, **working set +15.4 / 15.5 / 16.0 MB (median 15.5)** — 0.5 MB over the gate on the working set, within it on private bytes | **working set: not met (+15.5 MB), accepted by the owner 2026-11-15**; a later reduction is in TODO.md |
| Prediction speed unchanged | `--bench-names` after the review rewrite (no context, tier key arrays, the best k + 4 picked by frequency): rounds 2–3 mean **0.330 → 0.359 ms** and **0.343 → 0.344 ms**, p95 1.10–1.12 → 1.14–1.15 ms (round 1 is warm-up). Before the rewrite: +0.03–0.05 ms (+11 %) | within noise of 0.8.1 on one round, +9 % on the other |
| Load time | 0.33–0.44 s on a worker thread (parse + build), then one compacting GC (60 ms in the VM) | — |

**Names typed with their capital** (`--keep-case --oov-typed`, 20 000 words, a capitalised word the pack knows counts as
predictable): Wikipedia KSS **39.5 % → 40.3 % (+0.8 pt)** (coverage 91.2 % → 94.3 %); subtitles **74.6 % → 76.7 % (+2.1 pt)**
(coverage 96.2 % → 98.8 %: first names). The first version, which took the names' own context counts, gave +1.1 pt on
Wikipedia but broke the pack's ranking (« je vois ca » → Casey 3rd; « avec Jo » → John, Joey, Johnny without Joseph;
« avec Lé » → Lénine before Léa): the reviewer's fix makes names unigrams only.

**Capital bonus** (VM recheck 2026-11-15): `NameCapitalBonus` 2.0 (log10; **2.5** since the first-names-first pack, below) for names — pack and lists — after a capital typed
inside a sentence (bonus 0 / 0.5 / 1.0 / 1.5 / 2.0 on `cases-personal` with the pack, pack names alone: 0.386 / 0.386 / 0.351 / 0.193 / 0.053;
with the bonus on the lists' names too, 2.0: **0.439** with or without the pack). Keep-case KSS with the pack: subtitles
**74.6 → 76.7 %**, Wikipedia **39.5 → 40.5 %**; `cases.json`, held-out lowercase and `--spelling` unchanged (no capital
inside a sentence there; spelling: 0 wrong reds, names ✓ 86 / ≈ 0, sentence-start recall 0.857).

**First names first** (owner 2026-11-15; pack rebuilt, zip `6f87d5d6…`, `noms.json` `5f0646f5…`): places scaled below the
1 000th predicted first name, Belgian first names by newborns 2016–2025 (Statbel). Ranks (`rang`): Joseph 0.292 > Johan 0.199
> Jonas 0.188 > Johannesbourg 0.130 > Jozef 0.056 (before: Johannesbourg / Cali 1.0, Johan 0.571, Jozef 0.442, Joseph 0.419);
Camille 0.661 > Cali 0.130; Belgique 0.081; Ypres 0.039. With the bonus at 2.0, « avec Jo » gave **joie**, Joseph (the
towns no longer pushed « joie » out), so the bonus went to **2.5** (sweep: 2.5 and 3.0 give the same results here):

| Measure (with the pack) | Round 5 (bonus 2.0, old pack) | Final (bonus 2.5, new pack) |
|---|---|---|
| `cases.json` | = without the pack | = without the pack (and the no-pack run = round 5) |
| Held-out KSS subtitles / Wikipedia | 78.7 % (19 062) / 44.2 % (53 844) | 78.7 % (19 062) / 44.2 % (**53 836** = without the pack) |
| Keep-case KSS subtitles / Wikipedia | 76.7 % (21 148) / 40.5 % (58 965) | 76.7 % (21 125) / 40.5 % (59 013) |
| `cases-personal` names top-1 within 2 letters (with / without the pack) | 0.439 / 0.439 | **0.474 / 0.474** |
| `--spelling` | 0 wrong reds, names ✓ 86 ≈ 0, recall 0.827, start 30/35 | identical |
| Probe (« avec Ad / Jo / d'Em / de Hit / Ca », « en Belg », « à Ypr ») | Adam 6th, Joseph 6th, Emma 1st, Hitler 1st, Cali … | **Adam, Joseph, Emma, Hitler, Camille 1st**; Belgique 2nd (after Belgrade); Ypres 1st |

At a sentence start and in lowercase the first names that are common words stay out of the bar (« Ca » → car, cas…;
« Ro » → route, …, rose; « lou » → loup, …): no exclusion from tier 1 was needed.

**Ranking** (defaults, no sweep): name frequency cap 5 per million × `rang`, lowercase share 0.1, capital lift 30, 2
letters without a capital, rare-homograph merge ≤ 1 per million; historical figures scaled below the lowest predicted first
name by the builder (« Ad » → Adam before Adolf); vowel-initial names take the elision boost (« d'Em » → Emma).

## 0.8.3 fixes (2026-11-15)

Same commands as above; « before » = the 0.8.2 build (HEAD `d828bdd`, its database and its pack), « after » = 0.8.3 (the
database with `spelling_unlisted`, the rebuilt pack). Every run with the pack (`--names`), as the app.

| Measure | 0.8.2 | 0.8.3 | |
|---|---|---|---|
| `cases.json`, the 46 earlier cases | top-1 0.70, hit@8 1.00 | **identical** (line for line) | met |
| `cases.json`, 11 new `sounded-e` cases (« si je fè » → fais, « je mè » → mets, « jamè », « tré », « sé » → ces / ses, « alé » → aller / allé, « parlé », « il fé » → fait, « tu fé » → fais) | hit@8 5 / 11, top-1 5 / 11 | **hit@8 11 / 11, top-1 8 / 11** (« mè » → mets 2nd after mère, « sé » → ses 2nd, ces 5th) | improved |
| Held-out KSS subtitles | 78.7 % (19 062 / 89 416) | 78.7 % (**19 088**) | −0.03 pt |
| Held-out KSS Wikipedia | 44.2 % (53 836 / 96 515) | 44.2 % (**53 856**) | −0.02 pt |
| Keep-case KSS subtitles / Wikipedia (`--keep-case --oov-typed`) | 76.7 % (21 125) / 40.5 % (59 013) | 76.7 % (**21 164**) / 40.5 % (**58 992**) | −0.04 / +0.02 pt |
| `cases-personal` (names / lesson words top-1 within 2 letters) | 0.474 | **0.474** (« Mes fautes » 1.000, sentence starts 0.500) | met (gate ≥ 0.474) |
| `--spelling` wrong reds (all cases, 387 inner words) | 0 | **0** | met |
| SoundsLike recall on the 75 phonetic misspellings | 62 / 75 = 0.827; intended first 49, among the candidates 60 | 62 / 75 = 0.827; intended first **51**, among **62** | up (first / among) |
| 11 new sounded-e misspellings (`--spelling`) | ≈ 11 / 11 | ≈ 11 / 11 | — |
| 11 new reference cases (« mam », « yeah », « team », « till » not ✓; « coeur », « oeil », « soeur », « oeuf » ✓) | ✓ 10 (« mam », « yeah »… were ✓) | ✓ 4, ≈ 4, ? 2, none 1 — 11 / 11 as expected | met |
| Names: 87 cases ✓ / sentence-start misspellings | ✓ 86, ≈ 0 / 30 of 35 | ✓ 86, ≈ 0 / 30 of 35 | unchanged |
| `Check` speed (81 600 calls) | mean 1.8 µs, p99 10.1 µs | mean 1.7 µs, p99 7.3 µs | — |
| `Predict.Cli --bench` (20 000 predictions, alternating runs) | 0.195 / 0.197 ms | **0.182 / 0.185 ms** | faster |
| `Predict.Cli --bench-names` rounds 2–3, pack on (two alternating runs) | 0.329–0.348 ms, p95 1.10–1.15 | 0.366–0.374 ms, p95 1.21–1.28 | **+7 to +13 %** |
| Engine load | 778–784 ms | 726–756 ms | — |

**Pack rebuilt** (same edition 2026.1, same 31 299 names, only the ranks of about 1 820 places changed): zip `a03421a8…`, `noms.json`
`41e3b2b5…` (`build-report.json` in the build output); « né en Bel » → Belgique, Belize, Belo, Belo Horizonte…
(0.8.2: Belo, Belo Horizonte, Bella, Belém, Belgrade, Belgique).

**Why no KSS gain from the sounded e**: the held-out sets are correctly spelled, so the fix cannot help them; it costs a
little because the sound pass now also runs for prefixes ending in a sounded e that used to fold to one symbol (« deu »
→ `de`, « pé » → `pe`: before, `d` / `p` and no sound pass), and a sound-alike sometimes beats the literal completion
with the context (« sur deu » → des before deux). A per-word diff of the Wikipedia run (`--dump`): 109 words worse by 136
letters, 108 better by 116. The same reason explains the names bench (« vé », « Be » now have a sound pass: more
candidates scored); the `--bench` set got faster because a candidate already scored (a literal prefix, or its other sound
key) is no longer scored again — a change that leaves every result identical (the held-out and curated outputs are equal
before / after it). Absolute cost +0.03 ms per prediction, far below the 5 ms target. One phonetic case lost its ≈:
« ausi » was ≈ « osier » only because both keys dropped osier's sounded final e (now red: no French word sounds like it);
« il fau » (a Lexique form missing from the reference) is ≈ faut now, so the recall count stays 62.

**Review fixes (final run, `final083-*`)**: « œ » is folded after the c / g rule (« cœur » and « coeur » share one key,
`keur` — in 0.8.2 `cœur` folded as `ser`): every result identical except keep-case Wikipedia 58 994 → 58 992 letters;
`Predict.Eval` prints `spelling reference: 3836 unlisted` (or `absent`), the app logs the same line at load, and
`size_report.py` refuses a release whose `prediction.sqlite` lacks the table.

**Capital after « : », « « » or an unknown context, names at most half the bar, sound-alikes after a capital**: with
« Lé » keeping its sounded e, « avec Lé » first gave « les » (its Lexique key `le`) before Léa (`cases-personal` 0.456);
a sound-alike common word now loses `NameCapitalBonus` when the word starts with a capital inside a sentence (back to
0.474). `--keep-case` counts « : « " — » as sentence starts like the keyboard (`--old-starts`: . ! ? … only).

## Grammar (10D-0 baseline, 2026-11-15)

Plan 11, 10D-0 delivers the measuring tools and the **baseline of the 0.8.3 engine**, which has no grammar term yet; 10D-1
adds one. Every run has the names pack (`--names`), as in the app, and the morphology table loaded but not used for
ranking (`--grammar out\grammar.sqlite --no-grammar-rank`). The engine refactor of 10D-0 (`_idxOf`, the `Grammar` slot)
changes no result: the output of `cases.json` and the held-out runs (`--dump`, with and without the pack, plus keep-case
Wikipedia) is byte-identical to the 0.8.3 build (HEAD `f4accae`). KSS stays 78.7 % (19 088 / 89 416) on subtitles and
44.2 % (53 856 / 96 515) on Wikipedia.

**Sets**

| Set | Where | Size | SHA-256 |
|---|---|---|---|
| P-agreement `grammar-cases.json` (invented; 13 categories × 17 cases, `fam-ces` 9 for information, 20 precision cases — 26 since the 10D-1 review; dev = even ids, test = odd ids) | `src/Predict.Eval/grammar/` | 250 cases (256 since the 10D-1 review) | `b0eb1d4e…cb33` (250); `4579064e…bdce6` (256, after the 10D-1 review) |
| G-invented `g-invented.jsonl` (invented, CE2–6e level, P-agreement categories, 100 sentences with 2–4 errors) | `src/Predict.Eval/grammar/` | 400 sentences, 525 errors | `55f095fe…3b33` |
| G-synthetic `g-synthetic.jsonl` (Wikipedia + Vikidia school articles, same-sound injection, seed 20261115) | `<work>\grammar-sets\` (never committed) | 5 000 sentences, 5 934 errors | `bcd84b5f…a7a0` |
| G-clean `g-clean.jsonl` (3 606 untouched Wikipedia + 1 394 Vikidia sentences, plus 2 500 + 2 500 held-out sentences; for the 10D-4 false-alarm count) | `<work>\grammar-sets\` | 10 000 sentences | `ab4c6803…57f7` |
| `manifest.json` (117 titles per site with revision ids and timestamps; licences read from each site's `rightsinfo` on 2026-11-15: CC BY-SA 4.0 and CC BY-SA 3.0; terms pages; held-out SHA-256s; seed) | `<work>\grammar-sets\` | — | `004537a9…1bfb` (records grammar.sqlite `d0c4122a…8301`) |

Synthetic classes: `num` 2 138, `family` 1 489, `person` 1 001, `qy2p` 557, `qgn` 413, `gender` 336. A substitution is either
a form of the same French.lex lemma with the same Lexique pronunciation, or a member of the same homophone family. The builder
never uses a word that is both a noun and a verb, or that is also a function word. It never touches capitalised words inside
a sentence or parts of hyphenated compounds. Two builds from the same `raw\` give the same files. **A re-fetch gives other text** (the articles keep changing): keep
`<work>\grammar-sets\raw\` to reproduce the SHA-256s. G-clean is not run in 10D-0: it counts the false alarms of the
10D-4 checker.

The two committed sets are written by `src/Predict.Eval/grammar/gen_cases.py` and `gen_invented.py` (GPL-3.0-or-later,
our own sentences in a compact table): `python -I -X utf8 Predict.Eval/grammar/gen_cases.py <out>` reproduces
`grammar-cases.json` byte for byte, and `gen_invented.py` reproduces `g-invented.jsonl`; edit the generator, never the output.

**Commands**

```
Predict.Eval <db> Predict.Eval\grammar\grammar-cases.json --grammar-predict --split dev|test|all [--json out.json] --grammar <g> --no-grammar-rank --names <noms>
Predict.Eval <db> Predict.Eval\grammar\g-invented.jsonl --grammar-predict  …        (same for <work>\grammar-sets\g-synthetic.jsonl)
Predict.Eval <db> heldout_subs_40k.txt --siblings --max 20000  …                     (same for heldout_wiki_8k.txt)
Predict.Eval <db> Predict.Eval\grammar\grammar-cases.json --sweep-grammar --heldout <subs>,<wiki>  …
```

**P-agreement** (each cell is top-1 / hit@8):
- p0 to p3: number of letters of the intended word typed; p0 = next-word prediction.
- swap: the wrong sibling is typed in full.
- pooled: top-1 over p0 to p3.

| Category | p0 | p1 | p2 | p3 | swap | pooled top-1 |
|---|---|---|---|---|---|---|
| det-num | 0.06 / 0.06 | 0.06 / 0.35 | 0.24 / 0.82 | 0.59 / 0.88 | 0.94 / 0.94 | 0.24 |
| adj-gender | 0.06 / 0.24 | 0.29 / 0.82 | 0.59 / 1.00 | 1.00 / 1.00 | 0.88 / 0.94 | 0.49 |
| post-adj | 0.00 / 0.35 | 0.53 / 0.71 | 0.59 / 0.82 | 0.71 / 0.88 | 0.71 / 0.94 | 0.46 |
| subj-verb | 0.00 / 0.06 | 0.24 / 0.59 | 0.35 / 0.76 | 0.71 / 0.88 | 0.29 / 0.59 | 0.32 |
| noun-subj | 0.00 / 0.12 | 0.18 / 0.47 | 0.35 / 0.53 | 0.41 / 0.53 | 0.35 / 0.47 | 0.24 |
| etre-part | 0.12 / 0.24 | 0.24 / 0.47 | 0.29 / 0.65 | 0.47 / 0.82 | 0.53 / 1.00 | 0.28 |
| avoir-ppas | 0.00 / 0.06 | 0.18 / 0.59 | 0.47 / 0.94 | 0.65 / 0.94 | 0.71 / 0.76 | 0.32 |
| prep-inf | 0.00 / 0.06 | 0.29 / 0.47 | 0.41 / 0.76 | 0.53 / 0.94 | 0.82 / 0.82 | 0.31 |
| modal-inf | 0.00 / 0.00 | 0.24 / 0.59 | 0.35 / 0.76 | 0.76 / 0.82 | 0.71 / 0.88 | 0.34 |
| fam-a | 0.18 / 0.76 | 0.76 / 1.00 | — | — | 0.00 / 0.00 | 0.47 |
| fam-et | 0.35 / 1.00 | 0.76 / 1.00 | 1.00 / 1.00 | 1.00 / 1.00 | 0.00 / 0.00 | 0.76 |
| fam-son | 0.35 / 0.65 | 0.71 / 1.00 | 0.94 / 1.00 | 1.00 / 1.00 | 0.71 / 1.00 | 0.75 |
| fam-on | 0.24 / 0.76 | 1.00 / 1.00 | 1.00 / 1.00 | 1.00 / 1.00 | 0.59 / 0.59 | 0.79 |
| fam-ces (information) | 0.00 / 0.11 | 0.11 / 1.00 | 0.67 / 1.00 | 0.89 / 1.00 | 0.00 / 0.00 | 0.42 |
| precision | 0.10 / 0.30 | 0.25 / 0.55 | 0.35 / 0.80 | 0.60 / 0.80 | 0.21 / 0.36 | 0.33 |
| domain conv (131) | 0.12 / 0.40 | 0.51 / 0.81 | 0.66 / 0.91 | 0.81 / 0.93 | 0.59 / 0.68 | 0.52 |
| domain school (119) | 0.08 / 0.24 | 0.27 / 0.57 | 0.40 / 0.77 | 0.61 / 0.83 | 0.43 / 0.60 | 0.33 |
| **all (250)** | 0.10 / 0.32 | 0.40 / 0.70 | 0.54 / 0.84 | 0.71 / 0.88 | 0.51 / 0.64 | **0.43** |

By split, pooled top-1 is **0.42 on dev** and **0.43 on test** (hit@8 at p1: 0.66 dev, 0.73 test). The 10D-1 gate on test is
pooled top-1 ≥ 0.53.

Swap mode is the weak point. When the typed word is itself a lexicon form, it stays first:
- after « il », typing « à » never gives « a » (0 of 17);
- typing « et » never gives « est » (0 of 17).

Swap hit@8 already reaches 0.80 for det-num, etre-part, prep-inf and fam-son; avoir-ppas is just below at 0.76.

**G-invented and G-synthetic**: each error is typed in full, with the typed sentence before it as the context. « Typed
first » means the typed form itself stays first in the bar.

| G-invented class | errors | gold top-1 / hit@8 | typed first |
|---|---|---|---|
| det-num | 53 | 0.92 / 0.98 | 0.06 |
| adj-gender | 33 | 0.76 / 0.82 | 0.15 |
| post-adj | 33 | 0.64 / 0.91 | 0.30 |
| subj-verb | 34 | 0.50 / 0.65 | 0.41 |
| noun-subj | 43 | 0.16 / 0.58 | 0.49 |
| etre-part | 40 | 0.28 / 0.93 | 0.40 |
| avoir-ppas | 38 | 0.50 / 0.71 | 0.45 |
| prep-inf | 28 | 0.93 / 1.00 | 0.00 |
| modal-inf | 35 | 0.60 / 0.89 | 0.29 |
| fam-a | 48 | 0.00 / 0.00 | 0.65 |
| fam-et | 40 | 0.00 / 0.00 | 0.80 |
| fam-ces | 28 | 0.00 / 0.00 | 0.93 |
| fam-son | 39 | 0.69 / 1.00 | 0.31 |
| fam-on | 33 | 0.55 / 0.67 | 0.45 |
| **all** | **525** | **0.46 / 0.65** | 0.40 |

| G-synthetic class | errors | gold top-1 / hit@8 | typed first |
|---|---|---|---|
| num | 2 138 | 0.74 / 0.99 | 0.17 |
| gender | 336 | 0.53 / 0.96 | 0.27 |
| person | 1 001 | 0.29 / 0.68 | 0.41 |
| qy2p | 557 | 0.44 / 0.82 | 0.37 |
| qgn | 413 | 0.26 / 0.92 | 0.22 |
| family | 1 489 | 0.12 / 0.19 | 0.69 |
| **all** | **5 934** | **0.43 / 0.72** | 0.37 |

**P-auto** (`--siblings --max 20000`) counts the occurrences of held-out words that have a sound-alike sibling: a form of the
same lemma with the same `PhoneticKey.Fold`, or a member of the same homophone family. Prefix mode types the common prefix of
the word and its siblings, capped at the word's length − 1. Swap mode types the most frequent sibling in full.

| Class | n | letters | sib-top1 | top1 | hit@8 | swap top1 / hit@8 |
|---|---|---|---|---|---|---|
| **Subtitles** | | | | | | |
| num | 11 630 | 4.5 | 0.99 | 0.96 | 1.00 | 0.91 / 0.93 |
| person | 2 536 | 3.8 | 0.97 | 0.93 | 0.98 | 0.78 / 0.81 |
| family | 2 344 | 1.0 | 0.91 | 0.84 | 0.95 | 0.12 / 0.14 |
| qgn | 2 335 | 4.2 | 0.95 | 0.91 | 0.99 | 0.90 / 0.99 |
| gender | 1 155 | 4.6 | 0.96 | 0.93 | 1.00 | 0.88 / 1.00 |
| all | 20 000 | 4.0 | **0.97** | 0.93 | 0.99 | 0.80 / 0.84 |
| **Wikipedia** | | | | | | |
| num | 13 274 | 5.3 | 0.91 | 0.81 | 0.98 | 0.78 / 0.95 |
| person | 1 138 | 4.5 | 0.91 | 0.67 | 0.94 | 0.70 / 0.98 |
| family | 2 406 | 1.2 | 0.74 | 0.65 | 0.92 | 0.15 / 0.27 |
| qgn | 1 846 | 5.5 | 0.69 | 0.55 | 0.95 | 0.50 / 0.97 |
| gender | 1 336 | 5.4 | 0.81 | 0.74 | 0.98 | 0.67 / 0.99 |
| all | 20 000 | 4.8 | **0.86** | 0.75 | 0.97 | 0.67 / 0.87 |

The first 10D-1 gate « sib-top1 ≥ baseline + 5 pts » could not be met on the subtitles (baseline 0.97). Plan 11 was
revised after the 10D-0 review: prefix sib-top1 error reduction ≥ 30 % on both sets (≥ 0.979 / ≥ 0.902), swap top-1
≥ + 5 pts on both (0.80 → 0.85, 0.67 → 0.72), and no class losing more than 1 pt.

**Q / Y / 2p row (`qy2p-phon`, added after the 10D-0 review)**: the grapheme fold keeps `-é`, `-er` and `-ez` apart
(`mangé` ≠ `manger`), so these pairs are never « same fold » siblings. They get their own row: siblings of the same
lemma with the **same Lexique pronunciation** (`words.phon`) whose pair is Q / Y / 2p. It covers the same stretch of
text, is measured apart and is **not counted in `all`**, so the rows above are unchanged.

| qy2p-phon | n | letters | sib-top1 | top1 | hit@8 | swap top1 / hit@8 |
|---|---|---|---|---|---|---|
| Subtitles | 2 405 | 4.9 | 0.98 | 0.91 | 0.99 | 0.89 / 0.98 |
| Wikipedia | 1 663 | 5.6 | 0.76 | 0.56 | 0.89 | 0.48 / 0.81 |

The 4-decimal values used by the revised 10D-1 gates (plan 11) are in `<work>\grammar\review\siblings_*.json`.

**Sweep baseline point** (`--sweep-grammar`). 10D-0 runs only the grammar-off point; the grid of 648 joint points is
printed for 10D-1.

| Measure | Baseline |
|---|---|
| P-agree dev, pooled top-1 | 0.42 (475 queries) |
| P-auto dev sib-top1 (subtitle occurrences 20 001–25 000) | 0.96 |
| Dev KSS, words 20 001–25 000, subtitles | 78.34 % |
| Dev KSS, words 20 001–25 000, Wikipedia | 45.47 % |

**Load**: `GrammarLexicon` reads 119 849 forms, 84 795 lemmas and 152 062 analyses in 215–236 ms, for +2.5 MB of managed
memory; `grammar.sqlite` takes 26.8 MB on disk.

**Load alternative for 10D-1 (review 10D-0, owner's choice; not switched)**. The `pred_index` keys are Lexique spellings.
The alternative ships no `pred_index`: the engine builds the entry index at load from `morph`, with the same
normalisation (`GrammarLexicon.LoadFromMorph`, `Predict.Eval … --grammar-from-morph`). Both give identical arrays
(`--grammar-load-compare`, xUnit `An_Index_Built_From_Morph_Equals_Pred_Index`). Host measurements, 3 fresh processes
each, after the engine load:

| Loader | load | managed kept | working set after load | peak working set | file |
|---|---|---|---|---|---|
| `pred_index` (shipped index) | 162–167 ms | +2.5 MB | +2–3 MB | 92–93 MB | 26.8 MB |
| from `morph` (no `pred_index`) | 826–839 ms | +2.5 MB | +58 MB (not trimmed yet) | 166 MB | 23.9 MB |

In-process alternating rounds: 111–135 ms and 19 MB allocated, against 624–720 ms and 160 MB allocated. The `morph`
route fits the 300 ms budget only if the index is built once and cached, or if `morph` is read lazily. It keeps the file
free of Lexique data, at about 5× the load time and +70 MB transient memory on a worker thread.

## Grammar (10D-1 grammatical prediction, 2026-11-15) — test release 0.9.0

Plan 11, steps 10–13: `AgreementContext` (rules S / N / NP / E / A / I over the last three tokens), `HomophoneFamilies`,
the agreement term in the passes, the personal pass and `PredictNext`, and the added (or lifted) agreeing form; design in
[predict-core-design.md](../design/predict-core-design.md) § 5e. Every run as the 10D-0 baseline: names pack loaded,
`--grammar out\grammar.sqlite`, now **with** the ranking (engine defaults). Outputs: `<work>\grammar\10d1\` (`sweep\`,
`final3\`, `identity*\`, bench and memory files).

**Byte identity.** `GrammarOn = false`, every weight at 0 (`--w-nominal 0 --w-verbal 0 --w-noun-subj 0 --inject-gap 0`)
or no `grammar.sqlite`: `cases.json` (with and without the pack) and the held-out `--dump` files (subtitles, Wikipedia,
subtitles with the pack, Wikipedia keep-case with the pack) are byte-identical to the 0.8.3 build (`identity.sh`, run
again after each engine change: `identity*.log`). xUnit: 500 queries identical with weights 0 / `GrammarOn` false. Since the review's next-word filter (below), identical except the next-word lists that held an accent variant (5 subtitle words, 2 keep-case Wikipedia words).

**What changed on the way (measured, then kept)**:

| Change | Why (measured) |
|---|---|
| `AgreeBonus` = 0: an agreeing form gets no bonus, only the forms that disagree lose W (plan formula = 1) | with + W every agreeing verb passed the clitics and adverbs that often follow a subject (« je ne », « je vous », « je te »): subtitle KSS 78.7 → 78.0 %; with 0: 78.7 % (19 061 letters, better than 0.8.3) |
| a lemma sibling is lent only by the word typed in full (or its sound-alike / correction), not by a completion of the typed letters | adding forms while a word is being typed cost 1.7 pt of subtitle KSS in the first run (20 756 letters) |
| « wide » disfavoured lists (our extension): after a subject also noun and adjective, and participle / infinitive after a bare subject; after a determiner a finite verb | verbs that are also nouns / adjectives / participles (`fait`, `dit`, `est`) were never judged (« tu fait » stayed first); dev KSS +0.24 / +0.48 pt with them |
| the infinitive / participle part only after a bare subject (not `nous` / `vous`, not after a word that can be a verb); `nous` / `vous` after a verb are objects; an inversion needs a verb of the subject's person (« la cantine, ils ») | the first wide version lost « puis-je vous raconter », « il va nous voir » (P-auto Q/Y/2p swap 0.89 → 0.86) |
| bare elision forms (`s l m qu`…) are never judged | French.lex knows them as letters (nouns): « il s' » lost its `s'` (`cases.json` elision 0.47 → 0.40; back to 0.47) |
| an agreeing sibling already in the list is lifted to the injection score | « tu fait » → `fais`, found by its sound far below |
| the term is added at the ranking, only to the best candidates (`LazyTop`, a heap; exact when the bonus is 0) | speed gate: in the passes it cost +0.07–0.16 ms per query in grammar contexts and +0.45 ms per next-word query (random memory reads of the analyses of thousands of candidates); same outputs (dump and P-agreement JSON compared) |

**Sweep** (`--sweep-grammar`, dev slices only: P-agreement even ids, P-auto subtitle occurrences 20 001–25 000, KSS
words 20 001–25 000 of both sets; objective = P-agree + sib-top1 + swap top-1 under a dev KSS loss ≤ 0.05 pt; three runs,
the last 34 points in 17 min, `sweep\sweep3.txt`):

| Point | P-agree dev | sib-top1 | swap top-1 | objective | dKSS subs | dKSS wiki |
|---|---|---|---|---|---|---|
| grammar off | 0.4189 | 0.9554 | 0.7692 | 2.1435 | — | — |
| N=1 V=1 NS=0.5 gap=0.5 bonus=0 wide=1 (**chosen**) | 0.4253 | 0.9588 | 0.7846 | 2.1687 | +0.24 | +0.48 |
| N=1.5 V=1.5 (best objective) | 0.4274 | 0.9590 | 0.7844 | 2.1708 | +0.16 | +0.56 |
| … bonus 0.5 | 0.4358 | 0.9620 | 0.7732 | 2.1710 | **−0.56** | +0.87 |
| … bonus 1 | 0.4295 | 0.9610 | 0.7754 | 2.1659 | **−1.54** | −0.35 |
| … wide 0 | 0.4189 | 0.9580 | 0.7846 | 2.1615 | +0.01 | +0.43 |
| N=0 V=1 | 0.4253 | 0.9560 | 0.7798 | 2.1611 | +0.22 | +0.16 |

Above W ≈ 1 the results stop moving (a penalty larger than the language-model gap between two siblings changes nothing
more). Pick (smallest weights within 0.5 pt of the best): `WNominal = 1`, `WVerbal = 1`, `WNounSubj = 0.5` (NS 0 / 1:
± 0.0005), `InjectGap = 0.5`, `AgreeBonus = 0`, `WideDisfavour = true`, `par` off (no effect). Per-family rule (O7):
`WNounSubj` and `par` show no loss on test either way; kept as picked.

**Gates on the test splits** (`final3\`):

| Measure | Baseline (10D-0) | 10D-1 | Gate | |
|---|---|---|---|---|
| P-auto prefix sib-top1, subtitles | 0.9721 | 0.9735 (error −5.0 %) | ≥ 0.9805 (−30 %); reject < −10 % | **not met, accepted by the owner 2026-11-15** |
| P-auto prefix sib-top1, Wikipedia | 0.8608 | 0.8785 (error −12.7 %) | ≥ 0.9026 | **not met, accepted by the owner 2026-11-15** |
| P-auto swap top-1, subtitles | 0.7970 | 0.8121 (+1.5 pts) | ≥ 0.85 | **not met, accepted by the owner 2026-11-15** |
| P-auto swap top-1, Wikipedia | 0.6666 | 0.6886 (+2.2 pts) | ≥ 0.72 | **not met, accepted by the owner 2026-11-15** |
| P-auto per class (sib-top1, swap top-1) | | worst: Q/Y/2p subtitles sib-top1 −0.12 pt, family Wikipedia sib-top1 −0.08 pt | no class −1 pt | met |
| P-agreement test, pooled top-1 (p0–p3) | 0.43 | 0.44 | ≥ 0.53 | **not met, accepted by the owner 2026-11-15** |
| P-agreement test, any category pooled | | all equal or better (subj-verb 0.34 → 0.38) | ≥ −2 pts | met |
| P-agreement precision cases | pooled 0.30, swap 0.25 / 0.50 | pooled 0.30, swap 0.75 / 0.88 | unchanged or better | met at category level (not checked case by case) |
| P-agreement swap hit@8 ≥ 0.80 | | det-num, subj-verb, etre-part, avoir-ppas, prep-inf, fam-son 1.00; fam-et 0.78, fam-on 0.67, fam-a 0.50 | reported | 6 of 9 |
| Held-out KSS subtitles (`--max 20000`) | 19 088 letters (78.7 %) | **19 013** (78.7 %) | ≤ 19 177 | met (better) |
| Held-out KSS Wikipedia | 53 856 (44.2 %) | **53 441** (44.6 %) | ≤ 53 953 | met (better) |
| Wikipedia keep-case with the pack | 58 992 (40.5 %) | 58 602 (40.9 %) | — | better |
| `cases.json` (with the pack) | top-1 0.70, hit@8 1.00 | top-1 **0.72**, hit@8 1.00 | loss ≤ 0.02, hit@8 unchanged | met |
| `cases-personal` + fixture | 0.474, « Mes fautes » 1.000 | 0.474, 1.000 | ≥ 0.474; 1.000 | met |
| `--spelling` | 0 wrong reds | identical (0) | identical | met |
| Weights 0 / no grammar.sqlite | | byte-identical | byte-identical | met |

**Why the main gates are out of reach for this design.** The rules fire on 68 % of the P-auto occurrences (subtitles;
65 % Wikipedia: `--siblings` now prints the share with a rule) and there sib-top1 is already 0.96–0.98 without grammar.
Only the forms that disagree are demoted, and in most failures the language model's first choice already agrees (the
wrong sibling is not first) or the deciding word is outside the three-word window (« les enfants de la classe mang… »,
« a été créée »). P-agreement pooled top-1 measures the exact word after 0–3 letters: the competitors are other words of
the right form (« les » + `c` → `choses` before `chats`), which agreement cannot separate; only the swap columns move
(test swap top-1 0.57 → 0.67, hit@8 0.67 → 0.88). A bonus for agreeing forms (`AgreeBonus` 0.5 / 1) lifts P-agree dev to
0.43–0.44 only, and costs 0.6–1.5 pt of subtitle KSS.

| Swap mode (the typed sibling in full) | Baseline | 10D-1 |
|---|---|---|
| P-agreement test top-1 / hit@8 | 0.57 / 0.67 | 0.67 / 0.88 |
| P-auto swap hit@8 subtitles / Wikipedia | 0.84 / 0.87 | 0.91 / 0.89 |
| P-auto family swap top-1 / hit@8, subtitles | 0.12 / 0.14 | 0.21 / 0.54 |
| G-invented gold top-1 / hit@8 | 0.46 / 0.65 | 0.54 / 0.83 |
| G-synthetic gold top-1 / hit@8 | 0.43 / 0.72 | 0.47 / 0.78 |

**Speed** (`Predict.Cli --bench-grammar`, host, rounds 2–3, grammar off → on, after the lazy ranking): the `--bench`
inputs (no rule) 0.244–0.258 → 0.250–0.259 ms mean, p95 0.86–0.88 → 0.85–0.89 ms; 2 000 queries in grammar contexts
0.80–0.81 → 0.72–0.74 ms mean (faster: the heap replaces a full sort), p95 2.95–3.05 → 2.52–2.54 ms; 2 000 next-word
queries 1.48–1.52 → 1.49–1.52 ms mean, p95 3.22–3.24 → 3.19–3.22 ms. Gate (mean ≤ +0.05 ms, p95 ≤ +0.10 ms): met. A
second run on a busier host (`bench_grammar_final.txt`) varied by ± 0.1 ms between rounds in both directions.

**Memory** (`Predict.Cli --mem-grammar`, 3 fresh processes): load 291 / 319 / 468 ms (10D-0: 162–236 ms; the host was
slower that day), managed +2.4 MB, private +2.2–2.5 MB, working set +2.5–2.8 MB (+1.9–3.2 MB after a grammar query).
Gate ≤ +5 MB: met; load ≤ 300 ms: 2 of 3 above it, off the UI thread. Disk: `grammar.sqlite` 26.8 MB (≤ 30 MB). In the test VM
(W-G6): the load took 4.5 s at the first, cold start, then 0.3–1.0 s (worker thread; the bar ranks as 0.8.3 meanwhile), and
the working set with / without the file stayed within the run-to-run spread (medians 300.0 / 304.5 MB). Size report
`<work>\publish-0.9.0-size-report.md`: app without voices +26.9 MB (grammar.sqlite 26.8 MB).

**Owner decision (2026-11-15)**: publish 0.9.0 as it is, with the measured gains. The P-agreement pooled top-1, P-auto
prefix sib-top1 and P-auto swap top-1 gates are « not met, accepted by the owner 2026-11-15 »: the baselines are saturated
(the language model already ranks the agreeing form first in most cases where a rule fires), a bonus for agreeing forms
costs KSS, and the real gain is in swap mode and hit@8 (P-agreement swap hit@8 0.67 → 0.88, P-auto swap hit@8 0.84 → 0.91
on subtitles). Further gains are expected from 10D-2 (correction of the previous words), which reaches beyond the
three-word window.

**Review round (2026-11-15, after the VM run; `<work>\grammar\10d1\final5\`, `identity5\`).** Fixes:

- A sibling is lent only through an analysis of the lending lemma and of the source's part-of-speech class. Before,
  « être » lent « étais » (plural of the noun « étai ») and « êtres » after « mon vélo neuf est », « deux est »,
  « les est », « mes été »: they came above the correct typed word.
- `nous` / `vous` after a noun, an unknown word (a name) or « qui » are objects: no rule (« le maître nous a », « celui
  qui nous a », « la maîtresse vous a », « Léa nous a »).
- A numeral after a noun is an adjective (« un vélo neuf »).
- A noun group after « et » / « ou » gives no verb person (« le chien et le chat » + `son` → `sont` first).
- The next-word list never proposes a corpus spelling that is no lexicon form but the accent variant of one (« ést »,
  « etait » after « c' »), grammar or not.
  - The reviewer also asked to drop the lexicon forms left out of the spelling reference. Measured, that removed the
    lowercase names the next-word bar needs (« amérique », « berlin », « york », « reich », « hui »): 91 subtitle words,
    +85 letters (19 173). So it is not done.
- `grammar-cases.json` has 6 more precision cases (256; ids 251–256, generated by `gen_cases.py`).

**Identity, re-defined.** With the grammar off / weights 0 / no `grammar.sqlite`, outputs are identical to 0.8.3 except
the next-word lists that held such an accent variant:

| Run | Words that differ | Letters typed |
|---|---|---|
| `cases.json` (with and without the pack) | 0 | identical |
| Held-out Wikipedia `--dump` | 0 | identical |
| Held-out subtitles `--dump` (with and without the pack) | 5 | −5 letters: 19 083 vs 19 088 |
| Wikipedia keep-case with the pack | 2 | +8 letters: 59 000 vs 58 992 (two capitalised names whose lowercase is an accent variant of a word: « the », « Denis ») |

**Gates after the review** (final5; baseline = the 0.8.3 engine on the same 256-case file where it changed):

| Measure | 0.8.3 | before the review | after the review |
|---|---|---|---|
| P-agreement test, pooled top-1 (128 cases) | 0.4312 | — | 0.4333 |
| P-agreement test, swap top-1 / hit@8 | 0.57 / 0.67 | — | 0.67 / 0.87 |
| P-agreement test, precision | pooled 0.29, swap 0.25 / 0.50 | — | pooled 0.29, swap 0.63 / 0.75 |
| P-agreement, any category below 0.8.3 − 2 pts | — | — | none |
| P-auto sib-top1 / swap top-1, subtitles | 0.9721 / 0.7970 | 0.9735 / 0.8121 | 0.9735 / **0.8144** |
| P-auto sib-top1 / swap top-1, Wikipedia | 0.8608 / 0.6666 | 0.8785 / 0.6886 | 0.8784 / 0.6889 |
| Held-out KSS, letters typed (subtitles / Wikipedia) | 19 088 / 53 856 | 19 013 / 53 441 | **19 009 / 53 442** |
| Wikipedia keep-case with the pack | 58 992 | 58 602 | 58 612 |
| G-invented top-1 / hit@8 | 0.46 / 0.65 | 0.54 / 0.83 | 0.54 / 0.84 |
| G-synthetic top-1 / hit@8 | 0.43 / 0.72 | 0.47 / 0.78 | 0.47 / 0.78 |

Unchanged:
- `cases.json` 0.72 / 1.00.
- `cases-personal` 0.474 / « Mes fautes » 1.000.
- `--spelling` 0 wrong reds.
- No P-auto class loses more than 1 pt (worst: Q/Y/2p subtitles sib-top1 −0.12 pt).

## Installer (plan 12, 0.10.0, 2026-11-15) — prediction unchanged

The installer ships the scored database unchanged: `prediction.sqlite` SHA-256
`9ec68fafa57c087e264475820870e86ea208eba8a9ade0515e3c688877d045cd` in `src\Data.Build\out\`, in the 0.9.0 publish,
in the stage folder (`files.sha256`, checked by `build_installer.ps1`) and in the installed folder in the VM (T1i: the
installed tree equals `files.sha256`; T3a: the SHA-256 of the installed file). No Eval rerun is needed: the curated and
held-out numbers of the 10D-1 section above stand for 0.10.0. VM figures of the installed copy (hook time, start-up,
first prediction): **not measured** — plan 12 step 10 was deferred by the owner (TODO « System requirements »).
Since 2026-11-16 the 0.10.0 installer ships the written-corpus database instead (§ Full written-corpus database D:
`f53f1ab6cf0ed57554e2469d3c7bb9463df059762f36df28f08bcdb5a32de254`, 149.5 MB, with `prediction-SOURCES.txt`); the 0.9.0
file is kept as `src\Data.Build\out\prediction-0.9.0.sqlite` (git-ignored) for comparisons.

## Light corpus experiment A′ vs D (plan corpus-light, Phase 1, 2026-11-16)

Two databases from samples of the same token mass (study « corpus written children », plan corpus-light): **A1** = today's sources with the « œ » fold (Leipzig news, Tatoeba,
OpenSubtitles, each line kept with probability 0.15: 7 321 231 tokens); **D1** = the same news and Tatoeba lines, no
subtitles, Vikidia (training bucket, solved rate 0.205: 2 192 124 tokens) + 27 public-domain children's books
(1 193 647 tokens, 16.3 % of D1): 7 321 242 tokens. Phase 1 used the book roles **before** the owner's content review:
its 27 light books include 6 that Phase 2 excludes (Moll Flanders, Sébastien Roch, Le Vicaire de Wakefield, La
Maternelle, the cosmography and French Reader textbooks, the 1822 « Conversations »); the committed `pd-books.tsv` is
the post-review list. Same Lexique `words` table and spelling reference; release thresholds (2/3-grams ≥ 3, 4-grams ≥ 4); A1 32.4 MB,
D1 33.1 MB. Eval as the app ships (`--grammar out\grammar.sqlite`, no names pack, lower case), Predict.Eval with the
« œ » fold. Held-out sets drawn with seed 20261115, every sentence seen in a training pool dropped (`<work>\corpus-light\
heldout\manifest.json`): E1 = 3 held-out books (Porchat, Carroll tr. Bué, Stevenson tr. Grousset), E2 = Vikidia
articles with `sha256(title) mod 20 == 0`, E3 = the corrected G-invented sentences (69 of 400 dropped as seen in
training), W = Leipzig Wikipedia 2021 (random draw), S-unseen = the subtitle held-out minus seen sentences.

| Set (evaluated words) | A1 KSS | D1 KSS | Δ (pt) | 0.9.0 DB |
|---|---|---|---|---|
| E1 books (5 000) | 41.75 | 43.50 | +1.75 | 43.85 |
| E2 Vikidia (5 000) | 42.39 | 47.53 | +5.14 | 46.17 |
| E3 pupil-level sentences (1 536) | 47.33 | 49.28 | +1.95 | 52.89 |
| **KSS(E)**, mean of E1–E3 | **43.83** | **46.77** | **+2.95**, 95 % bootstrap by sentence [+2.53, +3.38] | 47.64 |
| W Wikipedia (10 000, context) | 40.43 | 43.12 | +2.69 | 43.81 |
| S-unseen subtitles (10 000, context) | 46.00 | 44.63 | −1.37 | 50.07 |

Gates for D1: `cases.json` hit@8 **0.98** (A1 1.00; top-1 0.72 vs 0.70) — **fails**: « vers l' » + « h » → horizon
falls out of the 8 because the trigram « vers l horizon » (4 in A1, from the subtitles) is below the count threshold in
the light D1 sample; `cases-personal` 0.509 / « Mes fautes » 1.000 (pass); `--spelling` 0 wrong reds (pass); OCR mass
(strict list, without « ii » / « ia », which in D1 are Roman numeral II and « IA ») 0.0009 % vs A1 0.12 % (pass; with
them 0.10 %; the strict list and its 0.02 % threshold were defined **after** seeing D1's « ii » / « ia » mass, accepted by
the owner); G-invented top-1 / hit@8 0.50 / 0.83 vs A1 0.48 / 0.83 (pass); passé-simple mass 0.119 % vs A1 0.020 %
(≤ A1 + 0.5 pt: pass). grammar-cases test pooled top-1: A1 0.35, D1 0.37, 0.9.0 0.43 (information). The bootstrap
resamples sentence blocks (reconstructed from the dumps' contexts; review 2026-11-16), not single words.

**« œ » fold check (step 0.1) on the 0.9.0 DB**, Predict.Eval before / after the fold (`--grammar`, `--max 20000
--dump`): the dumps are identical except at words that are or follow an « œ » word — subtitles 6 lines (plus the last 7
words of the run, shifted out of the 20 000 because the folded « cœur » words now count), KSS 78.7 % both (19 009 / 89 416
→ 19 029 / 89 426 letters); Wikipedia 41 lines (plus 18 tail words), KSS 44.6 % both (53 442 / 96 515 → 53 463 / 96 525).
xUnit `ContextFoldTests` (« mon cœur » ≡ « mon coeur ») passes; the whole suite 1 312 / 1 312.

**Verdict by the plan's rule: D-LOSES** (a gate failed), although D1 beats A1 by +2.95 pt on KSS(E) with an interval
far from 0 and on every decision set. The failing gate is one curated case lost to the light sample's size; the owner
decides between the rule's next step (D′: Tatoeba × 2) and a full-size D (Phase 2), where that trigram is likely back.
**Owner (2026-11-16): Phase 2** — see the next section.
`results.md`, the runs and the dumps are in `<work>\corpus-light\` (Phase 1 wall time ≈ 18 min: extract + split +
held-out + sample 6 min, both builds 46 s, three Eval suites 10 min).

## Full written-corpus database D (plan corpus-light, Phase 2, 2026-11-16) — release candidate

Owner decision after Phase 1: build the full D despite the light verdict (the lost « horizon » case was judged a
sample-size artefact), after removing from training the books that are not children's reading (`pd-books.tsv` role
`excluded-content`: 6 adult novels, 4 textbooks / manuals / word lists / reports, 2 books in pre-1835 spelling — 12 books,
0.82 M tokens; the held-out E1 books do not move). **Inputs:** all of Leipzig news 2023 (20.5 M tokens), Tatoeba (5.8 M),
the Vikidia training bucket (10.7 M), 56 public-domain books (2.5 M, 6.3 % of 39.5 M; cap 20 %); no subtitles. Build
2.5 min (n-grams 87 s, 4-grams 54 s): 1 070 787 bigrams, 1 637 796 trigrams, 626 961 4-grams, **149.5 MB** (0.9.0:
163.5 MB), SHA-256 `f53f1ab6…e254`, now `src\Data.Build\out\prediction.sqlite` with `prediction-SOURCES.txt` (adopted,
below; data pack `pepite-data` 2026.11, `data-pack.lock.json`). `grammar.sqlite` rebuilt from it: same SHA-256
`d0c4122a…8301`.

Same runs as Phase 1 (as shipped: `--grammar`, no names pack), D full against the 0.9.0 DB, paired
(`<work>\corpus-light\results-phase2.md`):

| Set (evaluated words) | 0.9.0 KSS | D full KSS | Δ (pt) |
|---|---|---|---|
| E1 books (5 000) | 43.85 | 45.25 | +1.41 |
| E2 Vikidia (5 000) | 46.17 | 51.98 | +5.80 |
| E3 pupil-level sentences (1 536) | 52.89 | 54.57 | +1.68 |
| **KSS(E)** | **47.64** | **50.60** | **+2.96**, 95 % bootstrap by sentence [+2.51, +3.40] |
| W Wikipedia, random draw (10 000) | 43.81 | 46.95 | +3.14 |
| S-unseen subtitles (10 000) | 50.07 | 47.26 | −2.81 |

| Gate (D full vs 0.9.0) | 0.9.0 | D full | |
|---|---|---|---|
| `cases.json` hit@8 / top-1 | 1.00 / 0.72 | **1.00** / **0.68** | hit@8 met (« vers l' » + `h` → horizon 4th); top-1 −0.04 (`h` → habitude 1st → 5th, `mè` → mets 1st → 2nd; also `sou` → souris 2 → 3, `sé` → ses 2 → 6): **not met against 0.9.0** (gate: ≥ baseline − 0.02); met against the light A1 (0.70 − 0.02) |
| `cases-personal` / « Mes fautes » | 0.474 / 1.000 | 0.491 / 1.000 | met |
| `--spelling` wrong reds | 0 | 0 | met |
| OCR mass, strict list (max of the tables) | 0.14 % | 0.0021 % | met |
| Passé-simple mass (all tables) | 0.025 % | 0.070 % | met (≤ + 0.5 pt) |
| G-invented top-1 / hit@8 | 0.54 / 0.84 | 0.55 / 0.84 | met |

10D-1 suite (names pack + `--grammar`, as the 0.9.0 measurements; `<work>\corpus-light\runs-p2\`):

| Measure | 0.9.0 | D full |
|---|---|---|
| `cases.json` with the pack, top-1 / hit@8 | 0.72 / 1.00 | 0.68 / 1.00 |
| Held-out subtitles `heldout_subs_40k` (`--max 20000`) | 78.7 % (19 029 letters) | **52.0 %** (42 942) — expected: the set leaks 51.9 % of its sentences from the subtitle training (study § 1.3) |
| Held-out Wikipedia `heldout_wiki_8k` | 44.6 % (53 462) | **47.7 %** (50 469) |
| P-auto subtitles sib-top1 / swap top-1 (all) | 0.97 / 0.81 | 0.92 / 0.72 (every class lower: family 0.91 → 0.79, gender 0.96 → 0.87, qgn 0.96 → 0.82, Q/Y/2p 0.98 → 0.88) |
| P-auto Wikipedia sib-top1 / swap top-1 (all) | 0.88 / 0.69 | 0.89 / 0.71 (every class equal or better) |
| P-agreement test, pooled top-1 | 0.43 | 0.48 |
| G-synthetic gold top-1 / hit@8 | 0.47 / 0.78 | 0.51 / 0.78 |
| G-invented gold top-1 / hit@8 | 0.54 / 0.84 | 0.55 / 0.84 |
| `Predict.Cli --bench` (3 runs) | 0.182–0.185 ms, working set 101–108 MB, load 730–782 ms | 0.180–0.183 ms, 101–108 MB, load 754–924 ms |
| `--bench-grammar` next-word rounds 2–3, grammar on | 0.78–0.81 ms | 0.76–0.78 ms |
| Picture coverage (`build_pictos.py report`) | gate OK | identical (it reads only the `words` table) |
| App size (`size_report.py` not run: no publish) | — | −14 MB (`prediction.sqlite` 163.5 → 149.5 MB) |

Reading: on written and children's text D full is better everywhere (+1.4 to +5.8 KSS points, P-agreement +5 pts,
G-synthetic +4 pts, Wikipedia P-auto equal or better); on subtitle text it is worse (unseen subtitles −2.8 pt, P-auto
subtitles −5 pts sib-top1, −9 pts swap) — the spoken register the subtitles brought. One gate is not met against 0.9.0:
`cases.json` top-1 0.68 (four curated « h » / short-prefix cases rank lower).

**Owner decision (2026-11-16): adopt D full** for 0.10.0, accepting the two misses: `cases.json` top-1 0.68 vs 0.72
(« not met, accepted by the owner 2026-11-16 »; hit@8 stays 1.00) and the subtitle-register P-auto drop (subtitles
sib-top1 0.97 → 0.92, swap top-1 0.81 → 0.72; Wikipedia equal or better). It is now `src\Data.Build\out\prediction.sqlite`,
with `prediction-SOURCES.txt` next to it (copied next to the exe and installed). Follow-up in TODO: the short-prefix top-1.

**Clitic chain fix (owner 2026-11-16).** With the written base, « je les » + `mang` gave « manger » before « mange »: the
wide disfavour of the infinitive / participle applied only after a bare subject (alone or + « ne »). It now also applies
when object / reflexive clitics follow the subject pronoun (« je les », « je ne les », « tu le », « il nous », « nous les »;
`nous` / `vous` only with a clitic after them; never after a word that can be a verb, and after a verb there is no
subject chain: « je vais les », « il faut les » keep the infinitive first). xUnit `A_Clitic_Chain_Keeps_The_Subject`: je les
mang → mange, je ne les mang → mange (by the language model since the review below), tu le prend → prends, il nous regard → regarde 2nd after « regardait » (a 3s form
first; the infinitive below), je vais les / il faut les mang → manger. The unit case « je vous » + manger moved from
neutral to disfavoured; « puis je vous » + manger stays neutral. Review (2026-11-16): a clitic chain that fills the
three-word window has an unknown word before its subject, which may be an inverted verb (« veux tu nous les donner »,
« voulez vous me le dire »): neutral (« je ne les », « tu nous les »); « veux tu nous les » + `donn` keeps « donner » in
the top 3. Measured on the new base after the review (`<work>\corpus-light\results-clitics.md`): KSS(E) 50.60 → 50.61
(E1 +0.03, E2 0, E3 +0.01; W +0.01, S-unseen +0.02; bootstrap [+0.00, +0.03]), `cases.json` identical (0.68 / 1.00),
grammar-cases test pooled top-1 0.48 → 0.48, G-invented 0.55 / 0.84 → 0.55 / 0.84, cases-personal 0.491 and « Mes
fautes » 1.000, spelling 0 wrong reds; « je les » / « je ne les » + `mang` → « mange » first.
The « œ » fold reaches `AgreementContext` already: the engine passes it the folded `PrevWords` tokens.

## Spelling reference moved to `spelling.sqlite` (publication cleanup, 2026-11-16) — results unchanged

The MPL-2.0 tables `spelling_unlisted` / `spelling_source` left `prediction.sqlite` (CC BY-SA 4.0) for their own file
(data pack 2026.11.1; `prediction.sqlite` VACUUMed, same `words`, bigram, trigram and 4-gram row counts; the 3 836
unlisted forms and the source row identical). Measured with the 2026.11 database (tables inside) against the 2026.11.1
pair (`spelling.sqlite` next to it):

| Run | 2026.11 | 2026.11.1 |
|---|---|---|
| `cases.json` | 0.68 / 1.00 | identical output |
| `--spelling --names` | 0 wrong reds, recall 0.827, names ✓ 86 ≈ 0 | identical output (timings aside) |
| held-out subtitles `--max 20000` (context set) | KSS 51.7 % (43 154 / 89 426) | identical output |
| held-out Wikipedia `--max 20000` | KSS 47.4 % (50 800 / 96 525) | identical output |

## Elided forms from the first letter (0.10.2)

Plan `elisions.md`: the context-free prior of `j' m' c' qu' jusqu' lorsqu' puisqu'` (`ElisionUnigram`, predict-core-design
§4). Same binary, `--grammar out\grammar.sqlite`, no names pack; `base` = `--elision-uni 0`, `calib` = default (1), plus
the sweep 0.5 / 2. Outputs: `<work>\corpus-light\runs-elision\` (`runs\<label>\`, `results-*.md`, probes). `base`
reproduces the 0.10.1 dumps byte for byte (all five sets identical to `runs\Dfull-g2`).

Estimates (per million; Lexique row in brackets): j' 10 982 (bare 64), m' 3 880 (70), c' 3 320 (60), qu' 1 718 (22),
jusqu' 642 (2.3), lorsqu' 186 (0.04), puisqu' 91 (0.03); check against Lexique's apostrophe rows: l' 13 790 (12 747),
d' 10 053 (11 876), n' 11 869 (8 860), s' 6 086 (5 392), t' 9 111 (4 344). Ranks at a sentence start: j' 2nd, m' 3rd,
c' 3rd, qu' 5th, jusqu' 2nd, lorsqu' 3rd, puisqu' 7th, all within hit@8 (the plan expected qu' 4th, lorsqu' 2nd,
puisqu' 3rd: the literal-prefix gate still reads the bare rows' Lexique frequency, which the plan keeps; weight kept at 1,
owner Q4).

| Set (words) | base KSS | calib KSS | Δ | ×0.5 Δ | ×2 Δ |
|---|---|---|---|---|---|
| E1 (5 000) | 45.28 | 45.29 | +0.00 | +0.00 | −0.04 |
| E2 (5 000) | 51.98 | 51.98 | +0.00 | +0.00 | −0.02 |
| E3 (1 536) | 54.58 | 54.57 | −0.01 | +0.00 | −0.04 |
| **KSS(E)** | 50.61 | 50.61 | −0.00 [−0.01, +0.01] | +0.00 | −0.03 [−0.05, −0.01] |
| W (10 000) | 46.96 | 46.95 | −0.00 | −0.00 | −0.04 |
| S-unseen (10 000) | 47.28 | 47.28 | −0.00 | +0.00 | −0.04 |

New Eval line « elided forms » (the 1-letter tokens KSS skips, inside a line; `next` = next-word bar), ranked as the bar
shows them (`Elision.Apply` of the engine's list against `Elision.Display` of the target: the engine also returns
Lexique's own « l' » row, which the first count, against the bare token, wrongly took for a miss; review 2026-11-17;
KSS and the dumps are unchanged). 1-letter hit@8 base → calib: E1 0.945 → 0.976, E2 0.963 → 0.990, E3 1.000 → 1.000
(20 forms, already at the ceiling), W 0.967 → 0.980, S-unseen 0.946 → 0.984; next-word unchanged (top-1/hit@8 0.076/0.543,
0.097/0.685, 0.100/0.950, 0.071/0.684, 0.052/0.515). As a line's first word (no context, the case the change is for)
1-letter hit@8 base → calib: E1 0.269 → 0.962 (26 forms), E2 0.706 → 0.941 (17), E3 0.176 → 1.000 (17), W 0.737 → 0.947
(38), S-unseen 0.168 → 0.988 (167); base is not 0 there because l' d' n' s' t' already had their Lexique rows. Top-1
there stays 0 at weight 1 (je / le / ce / que first). The ×0.5 / ×2 sweep was read with the first (bare-token) count
only: in-sentence hit@8 within 0.003 of ×1, line-start top-1 0.18–0.42 at ×2. The metric is noisy at the margin: a
1-letter bare token is also the euphonic « t » of « a-t-il », an abbreviation (« M. ») or an initial.

| Gate | base | calib | ×0.5 | ×2 |
|---|---|---|---|---|
| `elision-start` hit@8 = 1 (planner's 18 cases) | 0.56 | 0.94 | 0.89 | 0.94 |
| `elision-start` hit@8 = 1 (case fixed, below) | 0.61 | **1.00** (top-1 0.50) | | |
| 57 old cases hit@8 1.00, top-1 ≥ 0.66 | 1.00 / 0.68 | 1.00 / 0.68 | 1.00 / 0.68 | 1.00 / 0.68 |
| KSS Δ ≥ −1.0 pt on every set | — | met | met | met |
| `cases-personal` ≥ 0.474, « Mes fautes » 1.000 | 0.491 / 1.000 | 0.491 / 1.000 | same | same |
| `--spelling` wrong reds | 0 | 0 | 0 | 0 |
| G-invented within 2 pts | 0.55 / 0.84 | 0.55 / 0.84 | same | same |
| elided forms 1-letter hit@8 rises on E2 and E3 | — | E2 yes; E3 1.000 → 1.000: met at its ceiling | same | same |
| load + ≤ 50 ms (median) | ≈ 749 ms | ≈ 760 ms (+11) | | |

The one `elision-start` miss at every weight was the planner's case « jusqu' » + `a` → « à »: « à » is not a literal
prefix of `a`, and the phonetic keys need 2 letters, so a typed `a` never reaches « à » (base misses it too, and no
weight can change that). « à » is first in the next-word bar after « jusqu' » before any letter, so the case now tests
that: « jusqu' » + nothing typed → « à » (orchestrator decision, 2026-11-17). The E3 elided-forms line cannot rise: its
20 in-sentence forms are already all within the 8 (1.000 → 1.000), counted as met at its ceiling (E2 rises, and the
line-start forms of E3 go 0.176 → 1.000). **Verdict: every gate met at weight 1**; KSS unchanged (no Δ near −0.2 pt).

Speed: `Predict.Cli --bench` (3 runs, mean per prediction) 0.180–0.182 ms base, 0.186–0.224 ms calib (one noisy run; the
query path is unchanged), working set 101–103 MB both. **Load** (alternating fresh processes, median of 8 pairs) ≈ 749 →
≈ 760 ms, **+11 ms**. Deviation from the plan's « at load »: the calibration's ≈ 11 000 bigram rows cost ≈ 51 ms of index
seeks on the load thread (over the 50 ms gate), so `Load` reads them on a second read-only connection (≈ 64 ms there)
while it builds its indexes, and applies the estimates at the end of the constructor (the main connection is the
fallback if the second one fails).

## First names of all generations (0.10.2)

Plan `prenoms-adultes.md` (owner 2026-11-17, D30 amendment): the names pack **2026.2** also predicts the 1 000 first names
most given since 1900, and the engine searches the recognised tier without a capital from 4 letters
(`NamesRecognisedFrom`, rang ≥ `NamesRecognisedFloor` 0.02; predict-core-design § 5d). `names-base` = HEAD `f8751c4` +
pack 2026.1; `names-new` = the new engine + pack 2026.2; `new-rare-off` = `names-new` with `--names-rare-from 99`. Every run
uses `--grammar out\grammar.sqlite --names <pack>`, one at a time. Outputs: `<work>\corpus-light\runs-names\`
(`runs\<label>\`, probes, binaries, packs).

**Pack 2026.2** (`build_names.py build --previous` the shipped 2026.1, `noms.json` `41e3b2b5…`): 31 299 names, 0 added and
0 removed in every category. Tiers: `prenom` 4 962 → 5 226, `prenom (reconnu)` 24 129 → 23 865. 265 names promoted; one of
them, Brecht (a Belgian municipality), keeps its 2026.1 values. Only these 264 `prenom` entries change (`niveau`, `rang`),
and the header changes only in its edition text; the images are identical. Roger is 481st and Martine 523rd among the
predicted first names. The places and the figures are byte-identical. `noms.json`
`54b0800586b5567fdbba56d7552647afde1b71e83fd2056123f7d6bbbd7178fe`; `noms-2026.2.zip`
`0f03da2bf04a4eb69366e97beef98092fcfb470806aef3e7d4d8374fe4508568` (464 079 bytes); folder 2 878 714 bytes.

Probes (`Predict.Cli --probe`): `|Rodol|start` empty → Rodolphe 1st; `|Rog|start` → Roger 3rd; `avec|rodolphe` empty →
Rodolphe; `|rodol|start` → Rodolphe; `|Ros|start`, `une|ros` and `la|pierr` are unchanged (rose and pierre first).

New `Predict.Eval\cases-names.json` (38 cases; `--names-rare-from` / `--names-rare-floor` flags; with `--keep-case` a
« sentence-start words » line, while the total KSS and the dumps stay as before):

| Category | base | new | new-rare-off |
|---|---|---|---|
| `name-start` (10: Rodol, Rodo, Rog, Martine, Franço, Gérar, Sylv, Sandr, Moniq, Ginet) hit@8 | 0.00 | **1.00** (top-1 0.40) | 1.00 |
| `name-neutral` (2, after « Il pleut. ») | 0.00 | **1.00** | 1.00 |
| `name-lower` (3, « avec » + rodolphe, roger, gérard in full) | 0.00 | **1.00** | 1.00 |
| `name-start-lower` (2: rodol, sandr) | 0.00 | **1.00** | 1.00 |
| `name-band` (4, recognised, rang 0.027–0.097: Edwig, Romua, Lysia, Goulv) | 0.00 | **1.00** | 0.00 |
| `name-guard` (14 common words) | hit@8 1.00, top-1 0.79 | every rank equal | equal |
| `name-limit` (3, reported, not gated) | 0 / 3 | 0 / 3 | 0 / 3 |

**Known limits (`name-limit`, owner 2026-11-17).** In these 3 cases common words outrank the name:
- `Marti` at a start: martiale, martini, martinez and Martin fill the 8. Martine scores −7.68 (typed in full), and the 8th
  word scores −7.46. Typed in full, « Martine » is 5th, which is now the `name-start` case.
- `Franç` at a start: français, française and francs fill the 8. « Franço » gives Françoise 2nd.
- `avec martine`, typed in full in lowercase: a lowercase name inside a sentence keeps ×0.1, and martin, marine and
  martinez stay ahead.

Neither of the plan's fallbacks helps, because both lower names: floor 0.05 keeps the same 3 misses and drops `name-band`
to 3 / 4; `PROMOTED_SCALE` 0.35 keeps the same 3 misses. Even 1.0 (information only) still misses Franç and martine. The
upcoming « exact typed word » rule (plan `exact-typed-word.md`) is expected to guarantee the fully typed name (« avec
martine » → Martine).

| Gate | base | new | Result |
|---|---|---|---|
| `cases-names` positives hit@8 = 1.00 | 0 / 21 | 21 / 21 | met (with the `name-limit` cases moved, owner) |
| `name-guard` keeps its base rank | — | 14 / 14 equal | met |
| `cases.json --names` top-1 / hit@8 | 0.64 / 1.00 | 0.64 / 1.00 | met |
| `cases-personal` / « Mes fautes » / start | 0.491 / 1.000 / 0.500 | same | met |
| `--spelling --names` | 0 wrong reds, ✓ 86 ≈ 0, start 30 / 35, recall 0.827 | same | met |
| Held-out lowercase KSS (E1 / E2 / E3 / W / S-unseen) | 45.29 / 51.98 / 54.57 / 46.95 / 47.28 | dumps byte-identical | met (Δ 0) |
| Held-out keep-case `--oov-typed`, all words | 44.41 / 48.73 / 54.48 / 43.80 / 43.82 | +0.00 / +0.00 / +0.00 / +0.01 / +0.01 | met |
| Keep-case, sentence-start words | E1 21.97 (73 words), E2 19.83 (48), W 21.96 (84), S-unseen 18.72 (122) | Δ 0.00 everywhere | met |
| `--bench-names` rounds 2–3, pack on | 0.345–0.361 ms, p95 1.07–1.21 | 0.350–0.359 ms, p95 1.10–1.22 | met |
| `--mem-names-stream` private bytes (3 runs) | 13.3 / 12.8 / 13.3 MB | 12.8 / 13.5 / 12.1 MB (median 12.8) | met |
| Pack diff | — | only `prenom` tiers and rangs | met |

E1 and E2 use `--max 5000`, E3 all its words, W and S-unseen `--max 10000`. E3 has no sentence-start word (its lines are
single sentences, and a line's first word is not scored). The base sentence-start numbers come from the new binary with
`--names-rare-from 99` on pack 2026.1, which reproduces the base binary byte for byte (cases, personal, spelling and the five
keep-case dumps). The new keep-case dumps differ from base in 3 / 6 / 5 words (E2 / W / S-unseen), all of them capitalised
names inside a sentence (±1–4 letters); the cause is the tier change of the pack (the same differences with
`new-rare-off`). Lowercase held-out runs are unchanged, because a name typed in lowercase inside a sentence keeps ×0.1.

Floor sweep (information): 0.0105 gives the same results as 0.02 on the curated sets and S-unseen keep-case (KSS 43.8 %,
start 18.72 %); 0.05 is the same except `name-band` 3 / 4. Working set +14.5–14.7 MB for both packs (`--mem-names-stream`).

## Exact typed word (0.10.2)

Plan `exact-typed-word.md` (owner 2026-11-17; predict-core-design § 5f): the word typed in full and spelled right (✓ while
typing) is always among the bar's words. Three modes measured with the same binary (`--exact off|present|first`, then
`first --exact-margin 1.0` because First failed), each with `--grammar out\grammar.sqlite --names <pack 2026.2>` and
`--exact-report`, one run at a time. E1 and E2 `--max 5000`, E3 all, W and S-unseen `--max 10000`; « lc » = lowercase,
« kc » = `--keep-case --oov-typed`. `off` reproduces the base binary (HEAD `35f7791`) byte for byte: the curated, spelling
and grammar outputs and the ten dumps. Outputs: `<work>\corpus-light\runs-exact\` (`runs\<label>\`, probes, benches).
**Decision (owner): Present, the engine default.**

New `Predict.Eval\cases-exact.json` (42 cases; a case may carry `also`, a second word that must be in the 8):
`exact-first` 17, `exact-present` 12, `exact-not-first` 5 (« il et » → est, also et), `prefix-word` 7 (« la mai » →
maison), `exact-limit` 1 (« avec martine », reported, not gated: a lowercase first name inside a sentence is not ✓ — a
pack form needs its capital — so the rule does not reach it). `--exact-report` adds, per held-out set: the words typed in
full and ✓ (exact-present@8, exact-top1, mean rank, a bar shown), and the ✓ words that are a prefix of the target (« mai »
of « maison »): the target's top-1 there with the rule off and on.

| Gate | off (= base) | **present** | first (V1) | first + margin 1.0 |
|---|---|---|---|---|
| KSS lc E1 / E2 / E3 / W / S-unseen (Δ ≥ −0.2 pt) | 45.29 / 51.98 / 54.57 / 46.95 / 47.28 | **identical** (dumps byte-identical) | 43.21 / 50.13 / 51.66 / 45.14 / 45.01 ✗ | 44.91 / 51.77 / 54.21 / 46.73 / 46.93 ✗ |
| KSS kc, same sets | 44.41 / 48.73 / 54.48 / 43.81 / 43.83 | identical | 42.36 / 46.97 / 51.57 / 42.04 / 41.64 ✗ | 44.03 / 48.50 / 54.13 / 43.57 / 43.47 ✗ |
| kc sentence-start words E1 / E2 / W / S-unseen | 21.97 / 19.83 / 21.96 / 18.72 | identical | 21.97 / 18.14 / 19.64 / 18.11 | 21.97 / 19.41 / 21.45 / 18.31 |
| Held-out hit@8 at 1 / 2 / 3 letters, lc (Δ ≥ −0.5 pt) | E1 .705 / .841 / .883, E2 .719 / .839 / .880, E3 .738 / .891 / .951 | E1 .705 / .839 / .882, E2 .719 / .838 / .879, E3 .738 / .887 / .951 (Δ 0 to −0.4 pt) | E1 .705 / .838 / .880, E2 .719 / .836 / .877, E3 .738 / .887 / .949 (Δ 0 to −0.4 pt) | E1 .705 / .839 / .882, E2 .719 / .838 / .878, E3 .738 / .887 / .951 (Δ 0 to −0.4 pt) |
| Same, W / S-unseen lc and the kc runs (Δ) | W .670 / .799 / .850, S-unseen .726 / .854 / .897 | 0 to −0.4 pt | 0 to −0.5 pt | 0 to −0.4 pt |
| Held-out exact-present@8 (≥ 0.999), lc / kc | 0.994–1.000 / 0.994–1.000 | **1.0000** / 0.9998–1.0000 | 1.0000 / 0.9998–1.0000 | 1.0000 / 0.9998–1.0000 |
| Held-out exact-top1 (info) | 0.904–0.964 | same | 0.962–0.995 | 0.948–0.989 |
| Prefix words: target top-1 at the shorter word (E1 lc, 3 860) | 0.525 | 0.525 | 0.175 (1 389 lost) | 0.474 (200 lost) |
| `cases.json` (75) hit@8 / top-1 (gate 1.00 / 0.66) | 1.00 / 0.64 | 1.00 / 0.64 | 1.00 / 0.64 | 1.00 / 0.63 |
| `exact-first` + `exact-present` + `also` hit@8 (1.00) | 1.00 / 0.58 / 0.80 | **1.00 / 1.00 / 1.00** | 1.00 / 1.00 / 1.00 | 1.00 / 1.00 / 1.00 |
| `exact-first` top-1 (≥ 0.90, V1) | 1.00 | 1.00 | 1.00 | 1.00 |
| `exact-not-first` top-1 (≥ off) | 0.60 | 0.60 | 0.80 | 0.60 |
| `prefix-word` hit@8 (top-1: V1's cost) | 1.00 (0.57) | 1.00 (0.57) | 1.00 (0.00) | 1.00 (0.57) |
| `cases-personal` (≥ 0.491) / « Mes fautes » (1.000) | 0.491 / 1.000 | 0.491 / 1.000 | 0.333 / 0.789 ✗ | 0.456 / 0.974 ✗ |
| `cases-names` unchanged | — | unchanged | changed ✗ | changed ✗ |
| `--spelling` wrong reds | 0 | 0 | 0 | 0 |
| `grammar-cases` all, top-1 p2 / p3; G-invented top-1 (within 2 pts) | 0.76 / 0.62; 0.55 | identical | 0.57 / 0.53; 0.48 ✗ | 0.73 / 0.61; 0.56 |
| `--bench` (3 runs, +≤ 0.02 ms) | 0.182–0.184 ms | 0.183–0.186 ms | 0.185–0.186 ms | — |
| `--bench-exact` rounds 2–3 (p99 < 1 ms, max < 5 ms) | p99 0.51–0.55, max 10–15 ms | p99 0.50–0.55, max 0.7–16 ms | p99 0.50–0.57, max 0.9–18 ms | — |

**`cases.json` top-1** was 0.64, below its 0.66 gate, before this work (since the names pack); the rule does not change it
(the gate is not attributable to this plan). **`--bench-exact`** (2 000 grammar-context queries whose letters are words, k = 11,
two runs): the p99 gate is met in every mode once warm; the cold first round has p99 ≈ 1.2 ms and isolated maxima of
8–19 ms appear in every mode, **Off included**, at the same rate (GC / scheduling, not the rule): TODO.

**Why not First.** Every typed prefix that is a ✓ word wins over its completions (« mai » / maison, « par » / partir,
« bon » / bonjour), and V1 lets only homophones go ahead (owner Q4): the target is top-1 at such a prefix 0.53 → 0.18, which
costs 1.8–2.9 KSS points, the personal names, the « Mes fautes » targets and the agreement
sets. A margin of 1.0 (a completion ten times more probable stays ahead) keeps most completions but still costs 0.2–0.4
pt and fails `cases-personal`. **What Present changes**: only the bar's last slot when the typed word is not in it — in
the curated sets « sou », « to », « lu », « kan », « jam »… in 8th place, with the same hit@8 and top-1 there. On the
held-out sets KSS and top-1 cannot change (k = 1 is below the bar), but hit@8 at 2 and 3 letters loses up to 0.4 pt
(E3 2 letters .891 → .887): the typed prefix that is a word (« ma », « par ») sometimes takes the 8th slot of the target.
Re-measured with the Present default, no flag (E1 / E2 `--max 5000`, E3 all, `runs\hit8-recheck\`): the same numbers.

Probes (`Predict.Cli --probe`, present): « la mai » → maison, main, mais, même, mairie, mer, mère, **mai**; « je par » →
… **par** 8th; « elle mai » → **mai** 8th; « Mai » at a start → **mai** 8th; « il et » → et 7th (in the 8 already), « ils
mange » → mangent 1st, mange 6th; « avec Rodolphe », « Rodolphe » at a start → Rodolphe; « avec martine » unchanged (not ✓).
First gave « mais, mai, maison », « pars, par », « ait, est, et » (« ait » shares the pronunciation of « et » in Lexique),
« mangent, mange », « bon, bonjour » for « dire bon », « par, partir » for « je vais par ».

## Glued words (0.10.2)

Plan `glued-words.md` (owner 2026-11-17; predict-core-design § 5g): « je tème » → « t'aime », « jai » → « j'ai »,
« lécole » → « l'école ». Same binary (HEAD `332218e`, step 7) with `--no-splits` and `--splits --w-split 0 | 0.5 | 1`, each
with `--grammar out\grammar.sqlite --names <pack 2026.2>`, one run at a time; E1 and E2 `--max 5000`, E3 all, W and
S-unseen `--max 10000`, « lc » / « kc » as § Exact typed word; `--glued --max 2000` per set (fewer pairs exist). Outputs:
`<work>\corpus-light\runs-glued\` (`runs\<label>\`, `gates.py`, benches). `--no-splits` reproduces the base binary
(HEAD `e6563a7`) byte for byte: the ten dumps, the held-out, grammar, names, personal and `cases-exact` logs; `cases.json`
and `spelling-cases.json` differ only by the cases added at their end (and the counts).

New cases: `cases.json` `split` (36: « je tème », « jai » at a start, « je vais à lécole », « il ma » → m'a, « je ne sais
pas sil » → s'il…) and `split-neg` (16: the typed word intended — thème, lait, dame, sait, tante, lune, sel, mange, lit,
dent, temps, mère, lac, dit, ciel, sort); `spelling-cases.json` `glued` (20, `among`: the joined form among the ≈
candidates). `--glued`: every elided pair of a held-out set (not after a letter or « - »), typed glued and without
accents, with the words before it.

| Gate | base (off) | **WSplit 0** | 0.5 | 1.0 |
|---|---|---|---|---|
| `split` hit@8 ≥ 0.90, top-1 ≥ 0.60 | — | **1.00 / 0.81** | 1.00 / 0.69 | 0.94 / 0.61 |
| `split-neg` top-1 = 1.00 | — | **1.00** | 1.00 | 1.00 |
| 57 old cases hit@8 1.00, top-1 ≥ 0.66; 18 elision-start | 1.000 / 0.685; 1.00 / 0.50 | **identical** (ranks unchanged) | identical | identical |
| `--glued` full length hit@8 ≥ 0.80, E1 / E2 / E3 | — | **0.927 / 0.913 / 1.000** | 0.886 / 0.906 / 1.000 | 0.874 / 0.892 / 1.000 |
| `--glued` full length top-1, E1 / E2 / E3 / W / S-unseen | — | **0.664 / 0.726 / 0.946 / 0.747 / 0.651** | 0.553 / 0.642 / 0.784 / 0.665 / 0.501 | 0.456 / 0.590 / 0.676 / 0.585 / 0.413 |
| KSS lc E1 / E2 / E3 / W / S-unseen (Δ ≥ −0.2 pt) | 45.29 / 51.98 / 54.57 / 46.95 / 47.28 | 45.26 / 51.97 / 54.57 / 46.94 / 47.26 (Δ ≤ −0.03) | 45.27 / 51.97 / 54.57 / 46.94 / 47.27 | 45.28 / 51.97 / 54.57 / 46.95 / 47.27 |
| KSS kc, same sets | 44.41 / 48.73 / 54.48 / 43.81 / 43.83 | 44.39 / 48.73 / 54.48 / 43.79 / 43.81 (Δ ≤ −0.02) | 44.39 / 48.73 / 54.48 / 43.80 / 43.82 | 44.40 / 48.73 / 54.48 / 43.80 / 43.83 |
| `--spelling`: wrong reds; old categories; `glued` ≈ / among (≥ 0.9) | 0; — | **0; unchanged; 1.000 / 1.000** | same | same |
| ≈ list top-1 of the intended correction, Check order → with the words before (142 lists) | — | **0.817 → 0.901** | same | same |
| `--glued` ≈ list top-1, Check order → with context, E3 (known cross-domain cost) | — | **0.784 → 0.730 (−5.4 pts)**; E1 / E2 / W / S-unseen gain | same | same |
| G-invented top-1 (within 2 pts) | 0.55 | **0.55** | 0.55 | 0.55 |
| `cases-personal` (≥ 0.474) / « Mes fautes » (1.000) | 0.491 / 1.000 | **0.491 / 1.000** | same | same |
| `cases-exact` (42), `cases-names` (38) | 0.60 / 0.98; 0.66 / 0.92 | **identical ranks** | identical | identical |

Held-out hit@8 at 1 / 2 / 3 letters moves by 0 to −0.2 pt (a joined tile takes an 8th slot: E3 3 letters .951 → .949 at
WSplit 0). At 3 letters the joined form is rarely reached (`--glued` 3-letter hit@8 0.28–0.38): « léc » is still mostly
« lec… » words; the full word is the case the plan targets. Without accents (« lecole ») full-length hit@8 is 0.84–1.00.
Per bare form (E1, WSplit 0, full hit@8 / among the ≈): c' j' jusqu' 1.00, l' 0.95 / 0.90, n' 0.95 / 0.90, d' 0.93 / 0.80,
s' 0.91 / 0.79, qu' 0.88 / 0.79, m' 0.76 / 0.68 (« m'a », « m'en »: a word typed in full that is itself a word competes).
**Known cost: the context-ranked ≈ list loses on E3** (top-1 of the joined form 0.784 → 0.730 with the context, 37 pairs:
the n-grams of the other domains outvote it there), while the other sets gain (E1 0.874 → 0.898, W 0.852 → 0.887,
S-unseen 0.887 → 0.907) and the curated spelling lists gain 0.817 → 0.901. (After the review fixes below: E3 0.784 →
0.811.)

**Choice: WSplit = 0** — every gate met at 0, 0.5 and 1.0 except `split` hit@8 at 1.0; 0 is the smallest and has the best
glued top-1. The penalty's job is done by **ChainLift** (a deviation from the plan's literal `Lm(ctx ⊕ bare, w)`): with
the literal formula the chain's second word carried the missing n-gram levels a second time (−0.7 to −1.4 in log10:
« jai » with no context and « il ma » left j'ai and m'a out of the 8, at WSplit 0.5), which the plan's
WSplit grid {0, 0.5, 1} could not give back. Probes (WSplit 0): « je tème » → t'aime 1st, « le tème » → thème 1st,
« tème » alone → même, tête, t'aime…, « jai » → j'ai 1st, « je pense quil » → qu'il, qu'ils, « a-til » → t'il dropped by
the display step after « - », « il ma » → m'a 3rd. « ce », « cé », « sé », « nè » never give c'est / n'est: Fold(« ce ») = `s`
has no vowel after the bare sound (no split), and for « cé » / « nè » the rest `e` is not the key of « est » — its
spelled key is `est`, and keys shorter than 2 letters are not indexed from Lexique's pronunciation (TODO 0.11.0).
The plan's step-3 test « tème alone → thème first » holds on the xUnit fixture at WSplit 0 and 0.5; on the real database
« tème » alone gives même, tête, t'aime… with thème 6th, splits on or off (no context: the frequent sound-alikes lead).

Speed (idle machine, 3 runs): `--bench` mean +≤ 0.05 ms: base 0.161–0.167, splits off 0.158–0.164, on 0.168–0.170 ms;
load +≤ 50 ms: 755–780 ms (base) vs 770–799 ms (warm runs; the 13 000 successors are read on the second connection);
working set 112–119 MB in every variant (noise ±4 MB). `Check` p99 < 20 µs: 12.7–13.6 µs with splits (6.6–6.7 µs off;
one earlier run under load 18.5 µs). `--bench-split` (2 000 queries, glued words typed letter by letter + common inputs,
k = 11): p99 < 1 ms met once warm (rounds 2–3: 0.59–0.61 ms on, 0.59–0.66 off; cold round 1.4 ms both); **max < 5 ms
warm not met: 12–26 ms with splits on, and 10–17 ms with splits off or with SplitKnown = false** — the same isolated
maxima as `--bench-exact` (GC / scheduling, not the pass: TODO). `RankCorrections` warm: mean 0.003 ms, max 0.016 ms
(budget 5 ms). **Owner 2026-11-18: on by default with WSplit = 0**; the max spikes are pre-existing (splits off has them
too; the plan's fallback, SplitKnown = false, does not change them) and accepted, investigated separately (TODO).

**Review fixes (2026-11-18, `runs\fix-min50\`).** The attested-pair filter let corpus noise make joined forms (« sai » →
s'e / c'e, « jo » → j'o, « mo » → m'au, « to » → t'o, « ju » → j'ou, « ty » → t'i, « lau » / « dau » → l'au / d'au). Now a
one-letter main word is only a / à / y, « au » / « aux » only after qu' jusqu' lorsqu' puisqu', and a pair needs
**`SplitMinCount` = 50** bigram counts: between 10 and 50 the pairs left are mostly noise (« c on » 44, « d ou » 45,
« c un » 42, « m un » 40, « j et » 37), the rarest wanted curated pair is « m aime » (241). Re-checked, WSplit 0:
`split` 1.00 / 0.81, `split-neg` 1.00, old cases and `cases-exact` ranks unchanged (only bar tails: « j'amène »,
« jusqu'a » gone), `--spelling` 0 wrong reds, `glued` 1.000 / 1.000, new `glued-neg` (sai, Sai, jo, mo, to, ju, ty, lau,
dau: no nonsense joined form) 9/9, ≈ list top-1 0.811 → 0.902, `--glued` full length hit@8 / top-1 E1 0.842 / 0.608, E2
0.865 / 0.691, E3 1.000 / 0.946 (W 0.874, S-unseen 0.874), ≈ among E1 0.775 / E2 0.806 / E3 1.000, G-invented 0.55,
`cases-personal` 0.491 / 1.000, names unchanged. The minimum costs 4–8 pts of `--glued` hit@8 (rare true pairs: minimum 10
→ E1 0.904, 20 → 0.886, 30 → 0.874) but every gate holds. The ≈ merge now puts a joined form before the first place from
which every remaining entry is rarer (« sai » keeps « sais » ahead). `Check` p99 13.0 µs. KSS was not re-run: the change
only removes split candidates, and the KSS harness never ranks a joined form as a target.

## Glued words follow-up (0.11.0)

Plan `glued-words-followup.md` (owner 2026-11-27: Q1 no — three words and expressions for an unknown typed word only; Q2
B1 + B2, B2 dropped if its own gates fail; predict-core-design § 5g « 0.11.0 »): A « cé » → c'est, « nè » → n'est, « ce »
at a start → c'est; B fixed expressions (« ilya » → il y a, « parceque », « keske »); C subject + clitic + word (« jtaime »
→ je t'aime, « ilsapelle »). Method: HEAD `7a098b7`'s binary and the final one, with `--no-est --no-split3 --no-expr` (off,
`runs\off-final\`) and the defaults (on, `runs\final\`), each with `--grammar` and `--names <pack>`, one run at a time; light held-out sets
`<work>\corpus-work\corpus-light\heldout\` (E1, E2, W, S-unseen `--max 2000`, E3 all), lower case and keep-case; `--glued
--max 2000` and the new `--glued-noise --max 2000` per set. Outputs: `<work>\runs-glued2\` (`run.sh`, `bench.sh`,
`compare.py`, `gates.py`, `runs\<label>\`). The baseline of the new cases and sections is the new binary with the three
switches off, which is HEAD byte for byte (first gate).

New cases (ours): `cases.json` `split-est` (13), `split-3` (17), `expr` (21), `expr-b2` (8), `split-neg` + 14 (ces, ses,
les, des, mes, tes, jeté, jeter, entrain, parce, île, élan, onze, illégal, each typed in full after a context where it is
top-1 at HEAD); `spelling-cases.json` `glued-est` (8), `glued-3` (11), `glued-expr` (12), `glued-b2` (4), `glued-neg` + 8
(cet, set, met, cava, parsec, ile, sava, jeté: no « c'et » / « m'et » / « s'et », now nonsense in the harness too).
`--glued` sections: (a) c'est / s'est / n'est / qu'est typed bare + « é » and « ce » / « se »; (b) « subject clitic'word »
typed glued (and « j » for je, and without accents); (c) each kept expression glued, with and without accents.

| Gate (plan) | HEAD / off | **Final (defaults)** |
|---|---|---|
| Switches off = HEAD, byte for byte | — | **met**: every curated and dys log, the HEAD case files, the ten dumps; `--glued` and `--spelling` logs differ only by the appended lines |
| Old `cases.json` categories: ranks unchanged or better; `split` ≥ 1.00 / 0.81 | 0.73 / 1.00 (127) | **one rank lower: `sounded-e` « sé » → ces 5th → 6th** (c'est, a same-sound candidate, now 3rd; hit@8 kept); `split` 1.00 / 0.81 |
| `split-est` hit@8 ≥ 0.90, top-1 ≥ 0.60 | 0.00 / 0.00 | **0.92 / 0.62** (« kè » → qu'est missed: qu'est alone is rare) |
| `split-3` hit@8 ≥ 0.90, top-1 ≥ 0.60 | 0.00 / 0.00 | **1.00 / 0.94** |
| `expr` hit@8 ≥ 0.90, top-1 ≥ 0.70 | 0.00 / 0.00 | **1.00 / 1.00** |
| `split-neg` top-1 = 1.00 | 1.00 (30) | **1.00** |
| KSS lc / kc E1 E2 E3 W S-unseen, Δ ≥ −0.1 pt | lc 44.67 / 50.86 / 54.57 / 48.07 / 46.36; kc 44.61 / 50.83 / 54.58 / 48.07 / 46.24 | **Δ 0.00 except S-unseen −0.01 (lc and kc)**; eight dumps identical |
| `--spelling`: 0 wrong reds; old categories; `glued` 1.000 / 1.000; `glued-neg` all | 0; —; 1.000 / 1.000; 9/9 | **0; unchanged (HEAD file identical); 1.000 / 1.000; 17/17** |
| new ≈ and among ≥ 0.90 | — | `glued-3` **1.000 / 1.000**, `glued-expr` **1.000 / 1.000**, `glued-est` **1.000 / 0.750 — not met** (s'est after « sé »: the 6-candidate ≈ list keeps se, ce, ses, c'est, sais, ces, all more frequent, before the words before order it) |
| ≈ list top-1 with context (the 143 old lists) ≥ 0.902 | 0.902 | **0.902** |
| `--glued` new sections full hit@8 ≥ 0.80 where n ≥ 30 | — | « est » bare + é W 0.900 (30), S-unseen 0.907 (86); ce / se S-unseen 0.938 (80); B1 S-unseen 1.000 (62); **three words E1 0.762 (42), S-unseen 0.693 (101) — not met** (see below) |
| `--glued-noise` top-1 intrusions ≤ 0.2 % per set | — | **≤ 0.10 %** (full length 0.00–0.10 %, 3 letters 0.00 %; bars with a new tile 0.49–0.95 % full, 0.00–0.09 % at 3 letters) |
| B2 rows: own gates | — | **failed → B2 dropped** (`ExprB2` = false): `--glued` B2 hit@8 E3 0.636 (44), S-unseen 0.594 (69); « je suis » took bar slots in the dys sets (« geaise », « jaise ») |
| G-invented top-1 within 2 pts | 0.55 | **0.55** |
| `cases-personal` / « Mes fautes » ≥ 0.474 / 1.000 | 0.491 / 1.000 | **0.491 / 1.000** |
| Dys sets: `chj-full` and guards unchanged | — | **met** (two `jemi` / `gemi` bars, already missed, show « je m'y ») |
| D35 | — | `ExcludedLate` 0 in every log; see below |

**Three words on natural text.** The kind needs the trigram « subject clitic word » ≥ 50 (`Split3MinCount`); on S-unseen
only 76 of the 101 pairs are that frequent (« je m'occuperais » 3, « vous l'abattez » 0, « tu m'aimais » 17), so 0.75 is the
ceiling there; the bar reaches 0.69. With the minimum at 20: E1 0.833, S-unseen 0.693; at 10: S-unseen 0.733 (noise
unchanged). The plan's fallbacks do not raise coverage (a weight only lowers the tile, `Split3From` = 5 removes cases);
the last one, the kind off, would make it 0. **C is left on** (curated 1.00 / 0.94, ≈ 1.00, noise 0, KSS unchanged) —
confirmed by the owner (below).

**Adjustments made while measuring** (each against a gate the plan's first design failed):
- **`ExprNotPrefix`** (not in the plan): no expression in the bar while the typed letters start a lexicon word — « Sylv »
  showed « s'il vous plaît » before Sylvie (`cases-names` 2nd → 3rd). The plan's fallback `ExprFrom` = 5 fixed it too
  but also removed « ilya »; with the rule `cases-names` is identical.
- **« est » in the bar only for a typed word of 3 letters at most ending in an e** (not in the plan): « nei » gave n'est
  first, before neige (a `dys` guard, 1st → 2nd). The ≈ check keeps the plan's rule.
- **`MuteEPrefix`** (a deviation from « same score »): « ce » / « se » typed in full get the literal-prefix bonus on their
  c'est / s'est tile (the typed letters start « cest »); with the plain chain score c'est was not among the 25 first
  candidates (`split-est` « ce » cases ✗).
- **Subject sounds** beyond the plan's list: the letters a glued subject keeps (« elle » `ele`: « ellesapelle »; « ils »,
  « vous », « nous » with their s; « on » `on` before m / n), and a « s' » the fold voices `z` after a vowel read back as
  `s`. « jtadore » (11 counts) was replaced by « jtavais » in the cases (the plan's example is below the minimum).
- **Load**: the new counts read with the bare forms' made the load +250–400 ms; they are now read on another connection
  once the bare forms' are in, and the first query that needs them waits (deterministic).
- **Weights**: `WSplit3` = `WExpr` = 0 (0.5 gives the same hit@8, lower top-1: « enfait » → en fait 1st → 2nd, three
  words E1 top-1 0.738 → 0.738 / hit 0.762 → 0.738, expressions W top-1 0.857 → 0.714). `EstFromKnown` stays true (its
  fallback did not apply: the failures were unknown words).

**Speed** (`bench.sh`: three rounds, HEAD / off / on interleaved, same host, not idle — logged values only): `--bench`
mean HEAD 0.176–0.187, off 0.179–0.198, on 0.175–0.176 ms (one on run 0.258 under load) — **+≤ 0.05 met**; load HEAD
809–861 ms, new 854–946 ms (one off run 1 396) — the load does not depend on the switches (the new counts are read after
it), so HEAD vs new is **+13 ms (off) to +57 ms (on) by median: at the +50 ms gate, within this host's noise; a quiet
re-measure is left for the release session**; working set 113–119 vs 112–121 MB. `Check` p99 (`--spelling` on the HEAD
case file, 87 400 calls): HEAD 13.1 / 13.8 / 14.0, off 13.7 / 13.6 / 13.5, **on 16.6 / 15.6 / 16.1 µs (< 20 met)**, mean
3.0 → 3.5 µs, 333 → 365 bytes per call. `--bench-split` warm p99 (rounds 2–3, two reruns): on 0.616–0.659 ms, off
0.638–0.661 ms (**< 1 ms met**; a first run under load gave 1.07–2.99 on and 0.74–1.32 off); `RankCorrections` mean
0.003 ms. The isolated 10–16 ms maxima are the pre-existing ones (§ Glued words).

**D35**: `Predict.Eval --probe-exclusions` (grammar, names; every listed form also typed glued after a clitic and after a
subject + clitic, bar and ≈): 849 787 queries, **0 offered, ExcludedLate 0, 0 failures**; `scan_dumps.py` over every final
log and dump: **0 offered** (2 « expected »: one listed word is a target word of the S-unseen text, line 1963 of both
dumps — the same in the HEAD run); `ExcludedLate` 0 in every log; xUnit: an excluded word is never inside a joined or
multi-word tile, `IsExcluded` tests each space-separated part.

Probes (`Predict.Cli --probe`, defaults; `~` sounds like): « il cé » → s'est~ 1st (c'est in the ≈ list); « et cé » →
c'est 2nd; « il nè » → n'est 1st; « ce » at a start → ce, c'est~; « jtaime » → je t'aime~ (≈ je t'aime); « jemapelle »,
« ilsapelle », « ellesapelle », « tumas », « onsen » → their form 1st; « ilya » → il y a~, il y avait~; « parceque » → parce
que~, parce qu'~, parsecs, parsec (≈ the same order); « keske », « eske » → qu'est-ce que / est-ce que; « silteplai » → s'il
te plaît; « jeté », « cet », « met », « entrain », « parce » → nothing new. Expression table at load: 30 kept of 33 (« ça
va », « tu es », « tu as » glued are words; B2 off by default), 10 keys equal to a word's whole key (kept, counted).

**Owner decisions (2026-11-27)** on the gates not met (no plan fallback applied): (1) **C stays on with `Split3MinCount`
= 50**; the 0.80 three-word coverage gate is documented as **not met** (`--glued` hit@8 0.76 E1 / 0.69 S-unseen: a missed
pair gives no tile, noise 0; the plan's last fallback, C off, would make it 0; 20 would give E1 0.833, S-unseen unchanged);
(2) `glued-est` among 0.75 **accepted**, no change to the ≈ cut (s'est is cut from the 6-candidate ≈ list after « sé »; the
bar shows s'est first after il / elle); (3) the old curated rank « sé » → ces 5th → 6th (behind the new c'est) **accepted**;
(4) the five adjustments the plan did not list **accepted**: `ExprNotPrefix`; « est » only for a typed word of 3 letters at
most ending in an e, in the bar and (since the review) in the ≈ check (« sai » keeps sais / sait); `MuteEPrefix`; the extra
subject sounds and the « s' » read `z` after a vowel; **a sound key equal to a word's whole key is counted and kept, not
dropped** (10 keys; the plan said dropped — needed for « parceque » ≈ parce que before parsec); (5) the load time accepted
provisionally, re-measured on a quiet host at the release session (TODO). An expression ending in an apostrophe (« parce
qu' ») is a bar tile only, never in the ≈ list (review).

**After the review** (`runs\final\` vs the run before it): every curated, dys and spelling log and every dump identical;
in `--glued` only the ≈ columns move — the 0.10.2 pairs' list top-1 in the Check order rises (E1 0.860 → 0.872,
S-unseen 0.882 → 0.892: c'est no longer pushes « sait » off), and « parce qu' » leaves the ≈ list (B1 among E1 1.000 →
0.813, S-unseen 1.000 → 0.968; bar hit@8 unchanged 1.000). Full xUnit suite with `PEPITE_REQUIRE_DATA=1`: 1 791 passed, 0
skipped; `scan_dumps.py` 0 offered.

## Sound confusions ch/j (0.11.0, Phase 1)

Plan `dys-sound-tolerance.md` (study `dys-sound-confusions.md`, owner Q1–Q6, Q-A, Q-B; predict-core-design § 5h): a pupil
who swaps a voiced and a voiceless consonant (« chardin » for jardin, « jien » for chien, « mancher » for manger) still gets
the word. Method: one binary (the plan's steps 1–4 on HEAD `55699dc`), `--sound-pairs none | chj` and `--w-tolerant
0.5 | 1.0 | 1.5`, each with `--grammar out\grammar.sqlite --names <pack>`, one run at a time; light held-out lower case
(E1, E2, W `--max 2000`, E3 all: `<work>\corpus-work\corpus-light\heldout\`). Outputs: `<work>\runs-sound\`
(`run.sh`, `runs\<label>\`).

**Set** — `src/Predict.Eval/dys-sound/` (generated, committed with its generator; owner Q6: invented, no pupil data):

```
python -I -X utf8 Predict.Eval/dys-sound/gen_dys_sound.py Predict.Eval/dys-sound [--verify Data.Build/out/prediction.sqlite]
```

Our own frequent child words with a short context (54 for ch/j, 25 per other pair), one grapheme-level sound swap each
(ch → j / g before e,i / ge before a,o,u; final « che » → « ge », « je »; j / g(e,i) → ch; f/ph ↔ v; c / qu / k ↔ g; t ↔ d
and p ↔ b on sounded letters), plus the literature patterns (« visache », national CE2 evaluation 2026; « crogne », a dyslexia fact sheet; « pifteck », after Jaffré 1992) and the user's
chardin, jien, gien, mancher. A form is kept only if its key differs from the intended word's key in exactly one symbol of
the pair (a Python port of `Fold`; 8 forms dropped: « ge » before a/o/u writes an extra `e`, « gu » keeps its `u`); the
xUnit test `Every_Full_Dys_Case_Is_One_Variant_Away` checks it on the C# fold. `--verify` found 10 generated forms that
are lexicon words (cavé, vête, care, coûter, cris, gour, pureau, doit, drain, ratio): moved to `-real`. 1 472 cases
(ch/j: `full` 142, `p4` 42 + `p4-cut` 46, `p3` 26 + `p3-cut` 62, `real` 14, `guard` 216; « -cut » = a prefix the tolerant
pass cannot reach, see below), each with and without its context; `id` even = dev, odd =
test (`--split`; the split is by context variant, not by word: each typed form has its with-context case in one split and
its no-context case in the other); 342 spelling cases (`dys-<pair>` expect ≈ with a target, `dys-<pair>-real` and `dys-guard` expect ✓).

| Gate (plan) | head / `none` | chj, W 0.5 | chj, W 1.0 | **chj, W 1.5** |
|---|---|---|---|---|
| `--sound-pairs none` = head, byte for byte (curated logs, timing aside; four dumps) | — | | | **met** |
| KSS lc E1 / E2 / E3 / W (Δ ≥ −0.10 pt each) | 44.67 / 50.86 / 54.57 / 48.07 | not run | 44.67 / 50.86 / 54.57 / 48.07 (dumps identical) | **44.67 / 50.86 / 54.57 / 48.07, Δ 0.00, the four dumps and the hit@8 lines identical** |
| `cases.json` top-1 / hit@8 (127) | 0.73 / 1.00 | identical ranks | identical ranks | **identical ranks** |
| `cases-exact`, `cases-personal` (« Mes fautes » 1.000), `grammar-cases`, G-invented | 0.60 / 0.98; 0.491 / 1.000 | identical | identical | **identical** |
| `cases-names` (38) | 0.66 / 0.92 | « roger » → Roger 1st → 3rd (rochers, rocher ahead) | same | **identical** |
| `--spelling`: wrong reds, recall, intended first, junk + typo | 0; 0.827; 51 / 75; 11 / 12 | identical table | identical | **identical** (only the ≈ list of the already-missed typo « chein » grows: + gym, gin, geint, geins) |
| `chj-full` test hit@8 ≥ 0.90, top-1 ≥ 0.60 | 0.00 / 0.00 | 1.00 / 0.77 | 1.00 / 0.70 | **0.93 / 0.63** |
| `chj-p4` test hit@8 ≥ 0.50, reachable prefixes (owner 2026-11-26; p3 reported) | 0.00 (0.00) | 0.90 (1.00) | 0.81 (0.92) | **0.71 (0.62), met** (21 and 13 cases) |
| `chj-p4-cut` / `chj-p3-cut` hit@8 (reported, not gated) | 0.00 / 0.00 | 0.00 / 0.00 | 0.00 / 0.00 | 0.00 / 0.00 (23 and 31 cases) |
| all 44 p4 test prefixes (the plan's first definition) | 0.00 | 0.43 | 0.39 | 0.34 |
| `chj-guard` keeps its rank (dev and test) | — | 100 % | 100 % | **100 %** |
| `chj-real` hit@8 (info) | 0.00 | 0.57 | 0.43 | 0.43 |
| dys spelling ch/j: ≈ recall ≥ 0.90, target among ≥ 0.90, first with context ≥ 0.70; `real`, `guard` all ✓ | — | 1.000 / 1.000 / 0.873; 7/7, 154/154 | same | **1.000 / 1.000 / 0.873** (Check order 0.761); **7/7, 154/154** |
| `--bench` mean (3 runs) +≤ 0.05 ms | 0.174–0.179 ms | | | **0.171–0.173 ms** |
| `--bench-sound` warm p99 < 1 ms; max < 5 ms vs `none` | — | | | p99 none 0.63–0.73, chj 0.66–0.77, all five 0.67–0.68 ms; max none 12.6–13.4, chj 2.1–11.9, all five 2.0–13.9 ms (the pre-existing spikes, § Glued words) |
| `--bench-split` warm p99 | 0.63–0.68 ms | | | 0.62–0.68 ms |
| `Check` p99 < 20 µs | 12.9 µs | 13.2 | 13.6 | **13.5 µs** (`--bench-sound` dys words: none 4.4, chj 5.3, all five 6.4 µs) |
| working set / load | 119–120 MB; 828–1000 ms | | | 114–115 MB; 803–840 ms |

**Reachable prefixes (owner 2026-11-26)**: 23 of the 44 test prefixes cannot reach the tolerant pass by construction — the
fold of 4 letters has fewer than `TolerantFrom` = 3 symbols (« chou » `Cu`, « cham » `CA`, « chen » `CA`, « geau » `jo`,
« jais » `je`) or the prefix cuts a digraph or a nasal (« jerc » `jerk` for chercher, « jemi » for chemin, « cojo » for
cochon). Measured on all 44 the gate failed at every penalty (0.43 / 0.39 / 0.34). The owner kept `TolerantFrom` = 3
(it protects « je » / « chez ») and redefined the gate on the reachable prefixes — key ≥ 3 symbols and, one symbol swapped,
a prefix of the word's key — which the generator now writes as `<pair>-p4` / `-p3`; the others stay in the set as
`<pair>-p4-cut` / `-p3-cut`, reported, not gated.
**Choice of the penalty (plan rule)**: 0.5 has the best `chj-full` top-1, but it and 1.0 move a `cases-names` rank
(« roger »); 1.5 is the only value with every curated set identical. **Step 6 done (owner 2026-11-26)**: engine default
`Tolerance = ChJ`, `WTolerant` = 1.5; the curated suite and the dys sets with no flag equal the `chj-w1.5` run (timing
aside), and the whole xUnit suite (1 652 tests) passes with no expectation changed.

Probes (`Predict.Cli --probe`, chj, W 1.5; `~` sounds like, `*` edit): « chardin » → jardin~ 1st, ≈ jardin / jardins
(tolerant tier 2); « le chard » → jardin~ 1st; « mon jien » → chien~ 1st (alone: 4th after bien, rien, mien); « mancher »
→ marcher*, manger~ 2nd, ≈ manger first; « il faut manch » → manger~ 1st; « visache » → visage~ 1st; « le jat » →
château~, chat~ 2nd; « bouche » stays ✓ (bar unchanged); « chanbe » → chambre~ 1st, jambes~ 7th, ≈ jambes / jambe.

## Sound confusions — the other pairs (0.11.0, Phase 2, 2026-11-27)

Phase 2 of `dys-sound-tolerance.md` makes the pairs a profile setting (« Sons que l'élève confond », D33: ch/j on, f/v,
k/g, t/d, p/b off) and measures the four extra pairs. No engine change: the binary is HEAD `0618c05`'s engine (Phase 1 +
the offensive-word exclusion), `--sound-pairs chj,<p>` for each pair, then `--sound-pairs all5`, each with `--grammar
out\grammar.sqlite --names <pack>`, one run at a time; light held-out lower case (per pair E2 `--max 2000` and E3 all;
all five: E1, E2, W `--max 2000`, E3 all). Baseline: the same binary with no flag (= ch/j, the shipped default).
Outputs: `<work>\runs-sound\runs\{p2-default, chj+fv, chj+kg, chj+td, chj+pb, all5}` (`phase2.sh`,
`phase2_summary.py`).

**Per pair** (with ch/j; dys set test split, 736 cases; dys spelling 342 cases):

| Pair | `-full` top-1 / hit@8 | `-p4` hit@8 | `-p3` hit@8 | `-guard` ranks | ≈ recall / target among / first with the words before | KSS Δ E2 / E3 | Curated sets |
|---|---|---|---|---|---|---|---|
| none extra (ch/j only) | fv 0.65 / 0.91, kg 0.65 / 1.00, td 0.68 / 0.95, pb 0.67 / 1.00 (the edit pass already finds most whole words) | 0.00 each | 0.00 each | — | fv 0.22 / 0.00 / 0.00, kg 0.25 / 0.00 / 0.00, td 0.23 / 0.00 / 0.00, pb 0.21 / 0.00 / 0.00 | — | — |
| f/v | 0.65 / **0.91** | 0.00 → **0.79** (14) | 0.00 → 0.64 (14) | 49 unchanged | **1.00 / 0.91 / 0.78** | 0.00 / 0.00 | ranks identical; 1 bar tail |
| k/g | 0.65 / **1.00** | 0.00 → **0.81** (16) | 0.00 → 0.33 (15) | 50 unchanged | **1.00 / 1.00 / 0.75** | 0.00 / 0.00 | ranks identical; bar tails (cases 2, personal 1); `--spelling` phonetic ≈ 62 → 63 / 75 |
| t/d | 0.68 / **1.00** (one case up, one down) | 0.00 → **0.79** (14) | 0.00 → 0.60 (10) | 49 unchanged | **1.00 / 0.95 / 0.77** | −0.01 / 0.00 | ranks identical; bar tails (cases 8, exact 1, personal 2, names 2); `chj-full` hit@8 0.93 → 0.92 (one case), `dys-chj` ≈ first in Check order 54 → 52 / 71 (with the words before unchanged, 62) |
| p/b | 0.67 / **1.00** | 0.00 → **0.71** (14) | 0.00 → 0.83 (12) | 50 unchanged | **1.00 / 1.00 / 0.79** | 0.00 / 0.00 | ranks identical; bar tails (cases 2, names 1) |

**All five pairs on**:

| Gate (plan, Phase 2) | Result |
|---|---|
| Defaults unchanged: curated suite and dys sets with no flag = the Phase 1 result | **met**: identical to HEAD's last recorded run (offensive-words Phase A `excl2`), timing aside |
| 0 wrong reds; `junk` and `typo` | **0 wrong reds**; junk 7 / 7, typo 4 / 5 — **11 / 12, as before the pairs** (the typo « chein » was already ≈ from the fold, Phase 1); phonetic ≈ recall 0.827 → **0.853**, sentence-start ≈ 30 → 32 / 35 |
| Each pair alone (with ch/j), test split: `<pair>-full` hit@8 ≥ 0.80; `<pair>-guard` keeps its rank | **met**: 0.91 / 1.00 / 1.00 / 1.00; no guard case moved (test and dev) |
| KSS per pair (E2, E3) and all five (four sets): reported, a pair costing > 0.5 pt flagged | per pair ≤ 0.01 pt; all five **E1 44.62 (−0.05), E2 50.85 (−0.01), E3 54.57 (0.00), W 47.98 (−0.10)**; **no pair flagged** |
| `--bench-sound` p99 < 1 ms warm | **met**: rounds 2–3 none 0.86–0.89, ch/j 0.93, all five 0.87–0.94 ms; max all five 2.98–12.7 ms vs none 2.9–14.1 (the pre-existing spikes) |
| `Check` p99 < 20 µs | **not measurable on this host; fallback not applied** (decision 2026-11-27, coordinator + reviewer). Logged p99: `--spelling` (87 400 calls) all five 19.0 µs, the default (ch/j) 19.1 µs, ch/j + k/g 24.8 µs; dys spelling words (68 400 calls) all five 25.5 µs, the default 71.5 µs; `--bench-sound` dys words none 18.9, ch/j 7.8, all five 9.8 µs; `check-p99.txt` (six interleaved rounds, host loaded): ch/j alone 23.8–110.5 µs, all five 19.4–122.0, all five with one swap 38.0–143.8. The p99 here measures the host load (ch/j alone, the shipped default, goes over 20 µs as often as all five). `Check` runs once per finished word (≈ 0.15 % of a frame); all five is opt-in; one swap only would miss the double confusions of exactly the pupils who tick several pairs (its ≈ results were identical on the dys set, but that set has one swap per word). A quiet-host re-measure is a TODO item before the release |
| Mots exclus (D35) with every pair on | **0 hits**: `scan_dumps.py` over every Phase 2 log and dump (85 files); `Predict.Eval --probe-exclusions` (ch/j and all five): 808 747 queries, listed forms offered 0, ExcludedLate 0, failures 0 |

**Green for a ticked pair (owner 2026-11-27)**: a word reached by both the tolerant pass and the edit pass keeps the
better score but the tolerant kind (green « même son »). Re-run with that build (`runs\b-*`: the default, each pair,
all five with the four held-out sets): every curated, dys and spelling log and every dump is **identical** to the runs
above (timing aside) — no rank moved. Probes (`Predict.Cli --probe`, all five): « la dable » → table~ 1st, « il crogne »
→ grogne~ 1st, « le pateau » → bateau~ 2nd, « la foiture » → voiture~ 1st (with ch/j only: the same words, `*` orange).

The dys set's `-real` categories (a swap that is a real word: info) do not move. The bar changes on the curated sets are
tail tiles only (a tolerant word replaces a weak 6th–8th candidate), never an expected word's rank. Off by default and
per pupil, so no reject gate (plan); the help says to tick only what the assessment shows.

## Selection cost — « Écouter avant d'insérer » (2026-11-25)

Listen before inserting (owner request, on by default) makes the pupil act twice on a tile: the first action speaks the
word, the second inserts it. `Predict.Eval --select-cost 2` reports KSS_c, where choosing a word costs c keys (method:
`design/benchmark-design.md` §4). **c = 1** covers each default and setting that asks for a second action: « Touches
F1–F8 : 1er appui : écouter, 2e : insérer » (the default: a second F*n*), « Clic sur un mot » in its default mode 3 (« Clic :
écouter ; double-clic ou clic droit : insérer »: the double click is one more click) and in mode C (« 1er clic :
écouter, 2e clic : insérer »: the second click). A mode-3 right-click inserts at once and costs nothing extra (c = 0,
like « Touches F1–F8 : Insérer tout de suite » and « Clic sur un mot : Insérer tout de suite »).
No predictor change: KSS_0 is the headline, and the run checks it against the previous build. **Light run** (owner: no multi-hour job): `--max 2000` per set (E3: all its 1 536 words), the shipped DB and
`--grammar out\grammar.sqlite`, lower case, one run at a time.

| Set (evaluated words) | KSS_0 (= KSS) | KSS_1 | KSS_2 |
|---|---|---|---|
| E1 books (2 000) | 44.67 | 27.58 | 14.92 |
| E2 Vikidia (2 000) | 50.86 | 35.23 | 22.63 |
| E3 pupil-level sentences (1 536) | 54.57 | 36.64 | 21.94 |
| W Leipzig Wikipedia (2 000) | 48.07 | 33.26 | 21.26 |

**Coût du choix**: one more key per chosen word costs 15–19 KSS points (17.1 on E1, 15.6 on E2, 17.9 on E3, 14.8 on W);
a second one 12–15 more. KSS_0 and the `--dump` files are byte-identical to the build before the change on all four
sets, and so is the rest of the held-out output; `cases.json` unchanged (127 cases, overall 0.73 / 1.00 / 0.84). E3 at
54.57 equals the last committed full-set figure; E1, E2 and W are on fewer words than the committed `--max 5000` /
`--max 10000` runs, so their KSS_0 differs from those tables only by the word count (the same build gives the same numbers
at the same `--max`). The cost is the price of hearing before writing; for pupils who do not need it, a profile sets
« Touches F1–F8 : Insérer tout de suite » and « Clic sur un mot : Insérer tout de suite » (or the pupil uses the right-click
in mode 3). The numbers above were measured before the click modes were split from the keys (238c58b); the predictor and the
harness are unchanged since, so they still hold (not re-run).

## Mots exclus (0.11.0, plan offensive-words Phase A, 2026-11-27)

Plan `offensive-words.md` (D35; predict-core-design § 5i): 258 listed forms (R 38, H 8, S 16, D 7, X 148, I 13, G 28) from 148
reviewed lemmas, + 255 grammar forms added at load from those lemmas = 513 excluded forms. Method: one binary from the
Phase A working tree against HEAD `3edd90f` (no exclusions), both with `--grammar out\grammar.sqlite --names <pack>`, one
run at a time; the new binary also with `--exclusions none` (A/B check); light held-out lower case (E1, E2, W `--max
2000`, E3 all, `<work>\corpus-work\corpus-light\heldout\`). Outputs: `<work>\runs-excl\`. `scan_dumps.py` reports listed
forms by `forms.tsv` id only.

| Gate (plan) | HEAD (no list) | **Phase A (list)** |
|---|---|---|
| `--exclusions none` = HEAD, byte for byte (every curated and dys log, timing aside) | — | **met** |
| `scan_dumps.py` over the logs and dumps (offered / expected) | **25 offered** / 0 expected (the Phase 1 run gives the same 25) | **0 / 0** |
| expected words on the list (curated, dys, held-out dumps) | 0 | 0 (so no case is exempt) |
| « Ginet » (`cases-names`, the trigger) | F00055 in the bar | **absent**, case rank unchanged |
| curated, dys and spelling sets: ranks | — | **identical**; 21 case lines differ only by a listed form gone from their bar (cases 2, cases-names 1, dys dev 10, dys test 8) |
| KSS lc E1 / E2 / E3 / W (Δ ≥ −0.05 pt each) | 44.67 / 50.86 / 54.57 / 48.07 | **44.67 / 50.86 / 54.57 / 48.07, Δ 0.00**; the four dumps identical (E1 hit@k at 3 letters +0.001) |
| exhaustive probe (`Predict.Eval --probe-exclusions`, 513 forms: every prefix × 6 contexts × ch/j and all five pairs, Check of every edit-1, next word after the top-20 bigram / trigram predecessors, all as personal words and « Mes fautes » targets; `--edits` also predicts every edit-1) | — | **0 offered, ExcludedLate 0, 0 failures** (808 747 queries, 19.7 s; with `--edits` 1 560 321 queries, 92 s) |
| pack names colliding with a listed form (for a `form-` decision) | — | 3 collisions: 2 exempt (owner: F00099, F00186, capitalised pack names, also at a sentence start), F00178 blocked |
| `--bench` mean (3 runs, k 8) +≤ 0.02 ms | 0.165–0.166 ms | **0.166–0.167 ms** (`--exclusions none` 0.166–0.168) |
| `--bench-sound` warm p99 < 1 ms (chj, grammar, names) | 0.654–0.793 ms | **0.667–0.827 ms** |
| `Check` mean +≤ 0.5 µs (342 dys spelling words × 200) | 1.3 µs (p99 5.5) | **1.3 µs** (p99 5.7) |
| load ≤ 15 ms; RAM < 1 MB | — | **file 0.6 ms warm, 4.4 ms in the first `Load`**; the grammar expansion 23 ms on the grammar worker thread (after the grammar's own load, off the UI thread); ≈ 0.2 MB |

The only changes are the bars that held a listed form: the word is gone and the next candidate fills the tile; no
expected word moved. 45 of the listed lexicon forms are not in the spelling reference (they were never ✓); a typed listed
word keeps exactly the mark it had without the list (checked for the 513 forms by `RealExclusionTests`).

## Négation (0.11.0, plan negation, 2026-11-27)

Plan `negation.md` (owner answers 2026-11-17; predict-core-design § 5j, keyboard-design § 6h). Method: one binary of the
working tree against HEAD `adda5ca`, both with `--grammar out\grammar.sqlite --names <pack>`, one run at a time on this
host (loaded: timings are noisy). Each text is typed word by word and checked after each word's one or two separators,
exactly as the keyboard checks (`Negation.ClauseOf`, the same clause as `WordTracker.TryClause`). Outputs:
`<work>\runs-neg\` (the dumps for hand labelling stay there, never in the repository).

**Rule: never tune on the untouched sets.** Two kinds of sets:

- **dev (tuned)**: the curated `cases-negation.json`, the held-out sets of `<work>\corpus-work\corpus-light\heldout\` (E1, E2,
  W, S-unseen `--max 2000`, E3 all), G-clean (`<work>\grammar-sets\g-clean.jsonl`, 10 000 sentences) and, after the review,
  the reviewer's `books-4000` (4 000 random lines of `<work>\corpus-work\corpus-light\full\books.txt`, seed 20261127): the
  rules were refined on their misses and false alarms (names not in the pack, « N de N », post-nominal adjectives, « leur »,
  « s'il » / « l'on », « ce qui », « que » dropped from the « ever » guards, the opener as the n-gram context; after the
  review: « ne », « n' », « pas » added to those guards, no fix for a noun / verb homograph after determiner + adjective
  unless it is être / avoir). The « nous / vous » margin stayed at the plan's 1.0.
- **untouched**: 4 000 other random lines of the same `books.txt` (seed **20261128**, the reviewer's lines left out;
  `<work>\runs-neg\sets\books-4000-s20261128.txt`), measured once after the rules were frozen. And the reviewer's invented
  `review-cases.json` (37 cases, never seen before the run).

**Owner decision 2026-11-27**: « plus » is a negation only before . ! ? … or a line end (« , ; : » removed: « j'en veux
plus, merci » means « more »).

| Gate (plan) | dev (tuned) | untouched | |
|---|---|---|---|
| Curated positives: exact rewrite ≥ 0.90 | **44 / 44** | reviewer's: **20 / 20** | met |
| Curated negatives: 0 alarms | **0 / 53** | reviewer's: 0 / 10 plain negatives; its 7 « risk » probes: 5 alarms (below) | met on negatives |
| Deletion test, pas + jamais + rien pooled: exact ≥ 0.70, wrong ≤ 2 % of alarms | five held-out sets **208 / 229 = 0.908**, wrong 1 / 209; G-clean **534 / 634 = 0.842**, wrong 1 / 535; books-4000 **605 / 685 = 0.883**, wrong 0 | books s20261128: **552 / 646 = 0.854**, wrong **1 / 553 = 0.2 %** | met |
| « plus » (. ! ? … or a line end): exact ≥ 0.50, wrong ≤ 2 % | S-unseen 1 / 1, G-clean 5 / 5, books-4000 9 / 10; wrong 0 | 3 / 3, wrong 0 | kept (few sites) |
| Clean text: ≤ 5 false alarms per 1 000 sentences per set | 0 false alarm in E1, E2, E3, W, S-unseen (8 alarms), G-clean (12), books-4000 (8: before the review fixes 11, 3 false) | **2 false of 8 alarms = 0.5 per 1 000** | met |
| Precision ≥ 0.95 (hand-labelled) | 28 / 28 = 1.00 | **6 / 8 = 0.75** (n = 8) | **not met, accepted by the owner 2026-11-27**: on by default in the 0.11.0 bêta; n = 8 alarms too small; false-alarm rate 0.5 per 1 000 meets ≤ 5 per 1 000; marker only, never auto-applied |
| KSS E1 / E2 / E3 / W / S-unseen, lower case and keep case: byte-identical | **10 / 10 dumps identical** (`Predict` untouched); KSS lc 44.7 / 50.9 / 54.6 / 46.4 / 48.1 | — | met |
| `--spelling`: 0 wrong reds; unchanged | **0**; the log identical to HEAD's but for the timings | — | met |
| `--bench-negation` (clause + `MissingNe`, 5 000 calls × 3 rounds): p99 < 50 µs, max < 1 ms | **p99 17–18 µs**, mean 3–4 µs; raw max 0.13–6.2 ms in 2 of 3 rounds on plain inputs (host preemption: the same calls took < 40 µs in another round); each call's best of the 3 rounds: **p99 17 µs, max 37 µs** | — | met (raw max: re-measure on a quiet host) |
| `--bench` and `Check` unchanged | `--bench` 0.177–0.220 ms (HEAD 0.177–0.197, interleaved, noisy host); `Check` code untouched | — | met |
| Data / working set: +0 data, ≤ +1 MB | **+0 data** (our closed word lists only) | — | met |
| D35 | `scan_dumps.py --text` on every group offered and the curated logs: **0 hits**; `ExcludedLate` 0 in every log | — | met |

The two false alarms of the untouched sample are « ever / intensifier » readings the rules do not see: « Et tu crois que
je ferais jamais une chose pareille ! » (« jamais » = ever, after « tu crois que ») and « ça allait rien barder ! » (« rien »
= « very », regional). Both are literary dialogue; no rule was changed for them (untouched set). The reviewer's « risk »
probes: « Vous mangez pas ? », « Nous partons pas ce soir. », « Vous parlez pas assez fort. » get the « ne » (real dropped
« ne »: the rewrite is right); « j'en veux plus ! » gets it by the owner's « plus » rule; « il marche pas à pas. » is a
false alarm the check cannot avoid (it runs at the first « pas », before « à pas » is typed — like « j'ai pas mal de »).

Noisy variant (pa, jamé, veu): five sets 196 / 218 = 0.899 exact, G-clean 506 / 604 = 0.838, books s20261128 512 / 593 =
0.863, wrong 1 each. The wrong rewrites are « Vous vendez pas » → « Ne vous vendez pas » (the n-grams prefer the imperative
by more than the margin) and one in books s20261128. The misses are mostly out of scope (an adverb in between, no
subject, a subject beyond a comma, an infinitive or a participle) or longer noun groups.

## Noms à trait d'union (0.11.0, plan hyphen-names, 2026-11-27)

Plan hyphen-names (owner Q1 = B: the whole name; Q2: the same tile where the head cannot be replaced; predict-core-design
§ 5k, keyboard-design § 6h). Method: the working tree after the review fixes against **HEAD 45eb16c** (the baseline binary
was built at 567fd1e; 45eb16c only changed the names-pack loader's picture flag, so the prediction numbers hold), both with
`--grammar out\grammar.sqlite --names <pack 2026.2>`, one run at a time; the same binary with `--no-hyphen
--no-compound-slot` is the curated baseline (it is HEAD byte for byte, and scores the cases with the same rule). Light
held-out (E1, E2, W `--max 2000`, E3 all, `<work>\corpus-work\corpus-light\heldout\`). Outputs: `<work>\runs-hyphen\`.
The held-out KSS never sees a hyphen context (its tokeniser splits on `-`): it checks that `Predict` did not move;
`--hyphen-report` measures the new path and `--slot-report` the name slot. Curated cases after « head- » count a tile as
right when it, or the head and it, write the intended word (« être » after « peut- » is « peut-être »).

| Gate (plan) | Result | |
|---|---|---|
| switches off = HEAD, byte for byte | every pre-existing case line of `cases`, `cases-exact`, `cases-personal`, `cases-names` identical; the 7 held-out dumps identical | met |
| curated sets (baseline = switches off) | the real gains are names: `cases-names` 0.54 / 0.78 → **0.65 / 0.93** (top-1 / hit@8): `hyphen-name` top-1 0/5 → **5/5** (« saint- »+n, « Saint- »+∅, « Saint-Pierre- »+e, « je vais à Saint- »+Ni → Saint-Nicolas, « Jean- »+∅), `compound-head` hit@8 0/3 → **3/3** (8th place). `cases.json` `hyphen` / `hyphen-keep` and `cases-personal` « Jean-B » were already right without the feature (« être », « bas », « cinq », « Baptiste » write the compound after the head): unchanged, 0.77 / 0.96 and 0.54 / 0.73 both ways; `cases-exact` unchanged | met |
| KSS lc E1 / E2 / E3 / W and kc E1 / E2 / W: no set −0.05 pt | 44.7 / 50.9 / 54.6 / 48.1 and 44.6 / 50.8 / 48.1, **Δ 0.00**, dumps byte-identical (re-checked after the review fixes, lowercase) | met |
| `--hyphen-report --max 2000`: hit@8 at 0 letters must not fall; pronoun subset ≤ −2 pt | hit@8 at 0 letters **Δ 0.0** on the four sets; 1–3 letters 0.0 to +3.9 pt; pronoun subset **unchanged** everywhere (table below) | met |
| name slot on clean text (`--slot-report --max 2000`, 4–8 letters) | fires in **0.71 / 0.71 / 0.74 %** of bars (E1 / E2 / W); hit@8 0.9534 / 0.9603 / 0.9419 both ways; **0 targets pushed out of the 8**, 0 brought | met (no tightening needed) |
| `--bench` mean +≤ 0.02 ms | HEAD 0.167–0.175, new 0.167–0.174 ms (interleaved) | met |
| `--bench-hyphen` p95 < 1 ms, warm max < 5 ms | warm p95 1.6–1.7 ms, max 16–19 ms, **the same with the compounds off** (p95 1.6–1.7 ms, max 19–20 ms: today's `Predict` / `PredictNext` with the grammar in these contexts); the compounds add no measurable mean | **not met as absolute numbers**; not caused by the feature |

Top-1 / hit@8 after a typed hyphen (`--hyphen-report`, compounds off → on; n = hyphen positions):

| Set | Subset | 0 letters | 1 letter | 2 letters | 3 letters |
|---|---|---|---|---|---|
| E1 | all | .429→.429 / .724→.724 (n 98) | .745→.745 / .918→.929 (n 98) | .867→.878 / .956→.967 (n 90) | .893→.911 / .946→.964 (n 56) |
| E1 | pronouns | .466→.466 / .810→.810 (n 58) | .879→.879 / 1.000→1.000 (n 58) | .980→.980 / 1.000→1.000 (n 50) | 1.000→1.000 / 1.000→1.000 (n 19) |
| E2 | all | .357→.333 / .667→.667 (n 42) | .595→.571 / .690→.690 (n 42) | .675→.675 / .725→.725 (n 40) | .656→.656 / .656→.656 (n 32) |
| E2 | pronouns | .000→.000 / .000→.000 (n 2) | .000→.000 / 1.000→1.000 (n 2) | 1.000→1.000 / 1.000→1.000 (n 2) | — |
| W | all | .237→.226 / .462→.462 (n 93) | .419→.398 / .548→.581 (n 93) | .500→.511 / .589→.622 (n 90) | .481→.481 / .584→.623 (n 77) |
| W | pronouns | .500→.500 / .500→.500 (n 2) | .500→.500 / 1.000→1.000 (n 2) | 1.000→1.000 / 1.000→1.000 (n 2) | 1.000→1.000 / 1.000→1.000 (n 1) |
| S-unseen | all | .430→.430 / .664→.664 (n 128) | .695→.695 / .797→.797 (n 128) | .770→.770 / .828→.828 (n 122) | .722→.722 / .789→.811 (n 90) |
| S-unseen | pronouns | .471→.471 / .794→.794 (n 68) | .838→.838 / .985→.985 (n 68) | .968→.968 / 1.000→1.000 (n 62) | 1.000→1.000 / 1.000→1.000 (n 34) |

History: the first version put every compound ahead of today's list. With no cap E2's hit@8 at 0 letters fell 11.9 pt
(heads with many compounds: « ex-[aequo] », « vice-[présidents] »), so `HyphenMax` = 5 was set (the plan's fallback); the
review then found the top-1 losses (« il va-[t] » → « va-tout », « qu'est-[c] » → « est-ce-que », E2 −11.9 pt top-1 at
0 and 1 letters, E1 pronouns −5 / −6 pt at 1 / 2 letters). Now only names go ahead; the remaining top-1 dips (E2 −2.4 pt
at 0 and 1 letters, W −1.1 / −2.1 pt) are a name tile first where the plain word was right. The 0-letter hit@8 is
unchanged because most heads have no name.

## Same-sound words (0.11.2, owner 2026-11-28)

Owner (URGENT): « un enfant qui tape "sin" ne voit pas saint, sein… ». Option **B2** (predict-core-design § 5l): slot 1
never changes; letters that are no word get the exact-same-sound group right after the first tile, a typed word gets its
homophones pulled into the bar. Method: HEAD `06a7222` (baseline binary) against the working tree, default flags and
`--same-sound off`, each with `--grammar out\grammar.sqlite --names <pack 2026.2>`, one run at a time; light held-out
lower case (E2, W, S-unseen `--max 2000`, E3 all, `<work>\corpus-work\corpus-light\heldout\`). New curated set
`src/Predict.Eval/cases-homophones.json` (60 cases: `homo-nonword` 22, `homo-word` 28, `homo-guard` 10; invented, short
child contexts).

| Gate | HEAD | **AfterFirst (default)** | |
|---|---|---|---|
| `--same-sound off` = HEAD, byte for byte | — | every curated log and the probe identical (timing and the flag line aside); the four held-out dumps identical | met |
| KSS lc E2 / E3 / W / S-unseen (Δ ≥ −0.05 pt) | 50.9 / 54.6 / 48.1 / 46.4 | **50.9 / 54.6 / 48.1 / 46.4, Δ 0.00, dumps byte-identical** | met |
| `cases`, `cases-exact`, `cases-names`, `cases-personal`: no top-1 / hit@8 change | 0.77 / 0.96; 0.60 / 0.98; 0.65 / 0.93; 0.491 / 1.000 | identical top-1 and hit@8 (ranks inside the 8 move: « oto » 3 → 2, « maime » 2 → 4, five « mai » / « par » 8 → 6–7) | met |
| `dys-sound` test: no top-1 / hit@8 change | 0.48 / 0.65 | **identical top-1 and hit@8** (protected tiles; the first version lost « gen » → genou, « cho » → chocolat, « dau » → dauphin) | met |
| `homo-nonword` hit@8 ≥ 0.95 | 0.77 | **0.95** (« le po » → pot: 2 letters, by design); also-words 5/5 | met |
| `homo-word` hit@8 ≥ 0.95 | 0.86 | **0.96** (« le cou » → coût: its bar is all literal completions, nothing to replace; 1.00 before the protection) | met |
| `homo-guard` unchanged | 1.00 | **1.00** (« le cou » keeps couteau) | met |
| held-out hit@8 at 2 letters (Δ ≥ −0.5 pt) | E2 .839, E3 .887, W .800, S .851 | identical (the step starts at 3 letters) | met |
| held-out hit@8 at 3 letters (reported; flag < −1.5 pt) | E2 .875, E3 .949, W .857, S .894 | E2 .877 (+0.2), E3 .949 (0.0), W .857 (0.0), S .896 (+0.2) | reported, no loss |
| excluded probe (849 787 queries) | 0 offered, 0 late drops | **0 offered, 0 late drops** | met |
| `--bench` mean (3 interleaved runs) +≤ 0.02 ms | 0.164–0.179 ms | 0.169–0.176 ms (two series; within noise) | met |
| `--bench-exact` warm p99 < 1 ms | 0.55–0.67 ms | 0.55–0.69 ms (the 10–17 ms maxima are pre-existing, Off included) | met |
| load / working set | 833–846 ms (warm); 114–123 MB | 857–868 ms; 120–123 MB | ≈ +20 ms, +≤ 0.6 MB managed |

The table is the final version (owner 2026-11-28: protected tiles, « same-sound: never » lemmas, no single letter; the
step placed in a bar of `max(k, ExactBar)` words whatever `k`; one grammar snapshot per query); the first version (every
filler of the bar's end replaceable) had `dys-sound` hit@8 −3 / +1, `homo-guard` 0.90 and held-out hit@8 at 3 letters
−0.4 to −1.1 pt. `--same-sound-max 3` on that first version (information): homophone sets unchanged, held-out hit@8 at 3 letters +0.1 / +0.2 pt (E2 / W), the
same four `dys-sound` changes: the default (⌈8 / 2⌉ = 4) stays. Probes of the final build (`Predict.Cli --probe`
with `--grammar` and the names pack, `~` sounds like): « sin » → sinon, saint~, sein~, sain~, singe, sinistre, sincère,
singes; « le sin » → singe, saint~, sein~, sain~, ceint~, syndicat~, sinistre, sinon; « un ver » → verre, véritable~,
ver, vers, vert, verbe, verdict, verger; « le mais » → même~, mai~, meilleur~, maire~, maison, mais, mets~, maie~;
« le cou » → unchanged (couteau kept); « le sau » → sol~, saut, seau~, sceau~, sot~…; « sos » → …, sauce~, seau~, saut~
(letters ending in s / ce keep the words with a sounded final /s/).

**Not done**: the optional ≈-list step (the strict group before the conflations in `Check`, « mere » → mère, mer, maire
before meurt): for letters that are no word the group *is* the Lexique key, which merges é / è / eu (meurt) and u / ou
(« bou » → bu), so it cannot separate them; a stricter test needs a letter-to-sound model of its own (owner decision).

## Proposer après N lettres (0.12.0, plan teacher-feedback-0.12 I2, 2026-12-10)

A specialised teacher's feedback: prediction short-circuits the pupil's phoneme → grapheme work, and « mai » → « même »
green looks like « the same sound ». Owner decisions 1–2: a per-profile « Proposer des mots après N lettres » (1–4,
default 1, the setting is I3): **with no letter typed nothing** (no next word), **below N letters only the words that
sound exactly like the letters** (`PredictSameSoundOnly`, predict-core-design § 5m), from N letters the bar as before.
This iteration is the engine path and the measurement only (no UI). Method: `Predict.Eval --min-letters N` (p = 0 → an
empty bar, 1 ≤ p < N → `PredictSameSoundOnly`, p ≥ N → `Predict`) with `--min-letters-probe`; the shipped DB,
`--grammar out\grammar.sqlite --names <pack 2026.2>`, lower case, **light**: `--max 2000` (E3 all its 1 536 words),
`--select-cost 1`, one run at a time, HEAD `e926666` beside the working tree for N = 0.

| Set (words) | N | KSS_0 | Δ vs N = 0 (pt) | KSS_1 | Δ (pt) | hit@8 next | hit@8 1 letter | 2 letters | 3 letters |
|---|---|---|---|---|---|---|---|---|---|
| E1 books (2 000) | 0 | 44.67 | — | 27.58 | — | 0.354 | 0.703 | 0.839 | 0.876 |
| | 1 | 41.26 | **−3.41** | 24.16 | −3.42 | 0 | 0.703 | 0.839 | 0.876 |
| | 2 | 33.19 | −11.48 | 19.57 | −8.01 | 0 | 0.040 | 0.839 | 0.876 |
| | 3 | 26.53 | −18.14 | 14.36 | −13.22 | 0 | 0.040 | 0.300 | 0.876 |
| | 4 | 21.24 | −23.43 | 9.92 | −17.66 | 0 | 0.040 | 0.300 | 0.382 |
| E2 Vikidia (2 000) | 0 | 50.86 | — | 35.23 | — | 0.438 | 0.718 | 0.839 | 0.877 |
| | 1 | 46.88 | **−3.98** | 31.26 | −3.97 | 0 | 0.718 | 0.839 | 0.877 |
| | 2 | 39.26 | −11.60 | 26.56 | −8.67 | 0 | 0.056 | 0.839 | 0.877 |
| | 3 | 32.33 | −18.53 | 21.29 | −13.94 | 0 | 0.056 | 0.273 | 0.877 |
| | 4 | 26.70 | −24.16 | 16.41 | −18.82 | 0 | 0.056 | 0.273 | 0.317 |
| E3 pupil-level sentences (1 536) | 0 | 54.57 | — | 36.64 | — | 0.413 | 0.738 | 0.887 | 0.949 |
| | 1 | 51.37 | **−3.20** | 33.46 | −3.18 | 0 | 0.738 | 0.887 | 0.949 |
| | 2 | 43.25 | −11.32 | 27.22 | −9.42 | 0 | 0.032 | 0.887 | 0.949 |
| | 3 | 33.75 | −20.82 | 19.39 | −17.25 | 0 | 0.032 | 0.184 | 0.949 |
| | 4 | 25.83 | −28.74 | 12.61 | −24.03 | 0 | 0.032 | 0.184 | 0.326 |
| W Leipzig Wikipedia (2 000) | 0 | 48.07 | — | 33.26 | — | 0.389 | 0.669 | 0.800 | 0.857 |
| | 1 | 45.05 | **−3.02** | 30.25 | −3.01 | 0 | 0.669 | 0.800 | 0.857 |
| | 2 | 38.66 | −9.41 | 26.35 | −6.91 | 0 | 0.051 | 0.800 | 0.857 |
| | 3 | 32.37 | −15.70 | 21.71 | −11.55 | 0 | 0.051 | 0.260 | 0.857 |
| | 4 | 27.01 | −21.06 | 16.94 | −16.32 | 0 | 0.051 | 0.260 | 0.305 |
| S-unseen subtitles (2 000) | 0 | 46.35 | — | 29.56 | — | 0.376 | 0.731 | 0.851 | 0.896 |
| | 1 | 42.97 | **−3.38** | 26.18 | −3.38 | 0 | 0.731 | 0.851 | 0.896 |
| | 2 | 34.84 | −11.51 | 20.96 | −8.60 | 0 | 0.039 | 0.851 | 0.896 |
| | 3 | 27.00 | −19.35 | 14.75 | −14.81 | 0 | 0.039 | 0.264 | 0.896 |
| | 4 | 20.99 | −25.36 | 9.95 | −19.61 | 0 | 0.039 | 0.264 | 0.386 |

**Cost of the default N = 1 (owner question)**: only the next word goes (nothing after a space): **−3.0 to −4.0 KSS
points, mean −3.40** (E1 −3.41, E2 −3.98, E3 −3.20, W −3.02, S-unseen −3.38), the same with a select cost of 1 (KSS_1
−3.0 to −4.0). From the first letter the bar is the one of today. Each further letter of N costs far more: N = 2 −9.4 to
−11.6 (mean −11.1), N = 3 −15.7 to −20.8 (mean −18.5), N = 4 −21.1 to −28.7 (mean −24.5), because the same-sound bar
almost never holds the word being written: hit@8 at the letters below N falls to 0.03–0.06 (1 letter) and 0.18–0.30
(2 letters), top-1 to 0.02–0.04 and 0.18–0.29. That is the point of the setting (the pupil writes the word's sounds
without help), and it is why N above 1 is a teacher's choice for training, not a default.

| Gate | Result | |
|---|---|---|
| N = 0 = HEAD, byte for byte | held-out: the five `--dump` files and outputs identical (timing aside); curated `cases`, `cases-exact`, `cases-names`, `cases-personal`, `cases-homophones`, `dys-sound`, `cases-negation --negation`, `spelling-cases --spelling`: logs identical | met |
| p ≥ N unchanged | every hit@8 / top-1 at p ≥ N equals the N = 0 row (table) | met |
| `--min-letters-probe` (each below-N word has the letters' key or is the typed word; no excluded word) | 0 violations, 0 excluded words over 3 109–11 052 below-N bars per set and N; late drops 0 | met |
| curated `cases-min-letters.json` (34 invented cases: `min-group` 27, `min-guard` 7) | hit@8 1.00, top-1 0.82 (the others are homophones of the intended word in the same bar: « un so » → saut, seau…), also-words 10/10, never-words offered 0 of 57, empty bars 7/7 | met |
| `Predict.Cli --bench` mean (3 interleaved runs) +≤ 0.02 ms | HEAD 0.207 / 0.187 / 0.204 ms (mean 0.199), working tree 0.193 / 0.212 / 0.196 ms (mean 0.200) | met |

Probes (`Predict.Cli --probe --min-letters 5`, `~` = green): « mai » → mais, mets~, mai, maie; « il mai » → met~, mais,
mets~, mai, maie; « un so » → saut~, seau~, sot, sceau~; « o » → au~, aux~, oh, eau~, haut~, ho~; « je vais a » → à~, a,
as, ah, ha~; « le sin » → saint~, sein~, sain~, ceint~; « avec Lé », « j », « l », « b », « c », « s » → nothing; « je »
→ je; « le cou » → coup, coût~, cou; « la mer » → mer, mère~, maire~. **Noisy one-letter groups** (the fold merges near
sounds, as in § Same-sound words): « é » → et, est, ai, eux, eh, hé, euh, heu; « e » the same (the letter's name is not
looked up); « u » → ou, où, eu, hou, ouh, hue, houx; « i » → y, hi; the yod folds to i, so « ki » → qui, quille, chi. Rules added for this path (predict-core-design § 5m):
a one-symbol key is looked up (with a side index for the one-symbol Lexique keys the sound index lacks: « haut », « et »),
a key with no vowel offers nothing (« j » is not « je »), a one-letter form is a word only from 1 000 / M (à, a, y).

## Flèches des mots de même son (0.12.0, plan teacher-feedback-0.12 I6, D39, 2026-12-10)

When the bar cannot show every word that sounds exactly like the typed letters, the arrows ◀ ▶ page through the rest
(keyboard-design § 6, predict-core-design § 5n). Method: `Predict.Eval <cases> --same-sound-pages [--min-letters 4]` —
each case asked at bars of 2 / 3 / 4 / 8 words (`ExactBar`), page 1 = the bar as before (no trimming), next pages = from
N letters `SameSoundMore` of the page-1 words, below N the rest of `PredictSameSoundOnly` asked with 12 more words; page
size = the bar, at most 3 pages; held-out: `SameSoundMore` timed after each bar of 8 (3–6 letters, `--max 2000`). The
shipped DB, `--grammar out\grammar.sqlite --names <pack>`, light runs only, one at a time.

| Set | N | bar | cases paged | hit@page1 | hit@pages≤3 | bars with arrows | repeated / excluded |
|---|---|---|---|---|---|---|---|
| `cases-homophones.json` (60) | ≥ N | 2 | 60 | 0.60 | **0.92** | 58 | 0 / 0 |
| | | 3 | 60 | 0.82 | **0.93** | 52 | 0 / 0 |
| | | 4 | 60 | 0.87 | **0.95** | 49 | 0 / 0 |
| | | 8 | 60 | 0.97 | 0.98 | 13 | 0 / 0 |
| | `--min-letters 4` | 2 | 60 | 0.62 | **0.82** | 55 | 0 / 0 |
| | | 3 | 60 | 0.77 | **0.82** | 38 | 0 / 0 |
| | | 4 | 60 | 0.80 | **0.83** | 17 | 0 / 0 |
| | | 8 | 60 | 0.83 | 0.83 | 1 | 0 / 0 |
| `cases-min-letters.json` (27 with letters; each case's own N) | — | 2 | 27 | 0.96 | **1.00** | 25 | 0 / 0 |
| | | 3 | 27 | 0.96 | **1.00** | 21 | 0 / 0 |
| | | 4 | 27 | 1.00 | 1.00 | 8 | 0 / 0 |
| | | 8 | 27 | 1.00 | 1.00 | 1 | 0 / 0 |

Reached on a later page at 2 words, for example: « le sin » → sein, « le kou » → cou, « le cou » → coût, « j'ai fin » →
faim, « un pain » → pin, « il est lait » → laid, « il mai » → met; at 4 words « le conte » → compte, « le coup » → cou.
With `--min-letters 4` the 3-letter homophone cases are asked below N: the cases whose intended word is no exact-same-sound
word (« kar » → car) stay out of reach on any page, as on page 1 (the same-sound-only bar's rule).

| Gate | Result | |
|---|---|---|
| page 1 unchanged: `Predict` / `PredictSameSoundOnly` / `PredictNext` byte-identical (KSS Δ 0.00) | HEAD `c2c0b6e` vs the working tree, both held-out sets (`--max 2000`, `--dump`) with and without `--min-letters 4`, and `cases`, `cases-exact`, `cases-names`, `cases-personal`, `cases-homophones`, `cases-min-letters` with and without `--min-letters 4`: 20 outputs / dumps identical (timing lines aside) | met |
| hit@pages≤3 rises at bars ≤ 4 | homophones ≥ N +0.32 / +0.11 / +0.08 at 2 / 3 / 4 words; below N (`--min-letters 4`) +0.20 / +0.05 / +0.03; min-letters cases +0.04 / +0.04 / 0 | met |
| no page repeats a word, no excluded word | 0 / 0 on every row; held-out 0 over 11 292 bars | met |
| exclusion probe (`--probe-exclusions`, now with `SameSoundMore` for every prefix from 3 letters, with and without « Mes mots ») | 891 400 queries, listed forms offered 0, safety-net drops 0, failures 0 | met |
| `SameSoundMore` p99 ≤ 50 µs | subtitles 5 403 bars: p50 7.1 µs, p99 36.7 µs; Wikipedia 5 889 bars: p50 8.4 µs, p99 41.2 µs (max 3.3 ms: the first, cold call) | met |
| a flip ≤ 5 ms mean / 16 ms max (build + show) | logged by the keyboard (`page 2/3 (F9) build+show x.x ms`); to measure in the test VM (development/keyboard.md, I6 rows) | not yet measured |

Review re-run (same day): `SameSoundMore` no longer leaves out the typed word itself (only the visible words), so an exact
typed word the arrows trim off page 1 is on page 2; the dumps above stay identical (20 / 20), the table's numbers are
unchanged (the Eval does not trim page 1) and the exclusion probe is still 0 failures in 891 400 queries.

How often: after a bar of 8 the arrows would show on 14–16 % of the held-out bars of 3–6 letters (the group has a word
the bar does not show); with the default bar of 8 that is mostly an unchanged page 1 plus one short page.

## Vowels in the sound key (0.12.x, plan sound-key-vowels, D40, 2026-12-16)

Owner Q1–Q9 (predict-core-design § 5o): the key keeps « u » / « ou », « é » / « è » and /ø œ/ apart; the « é / è » pair
(on) and « u / ou » pair (off) bridge them as tolerant, at `WTolerantVowel`. Method: one binary (HEAD `ba2a952` beside
the working tree), `--grammar out\grammar.sqlite --names <pack 2026.3>`, light held-out lower case (E1, E2, W, S-unseen
`--max 2000`, E3 all), one run at a time; outputs on the lab disk (not in the repository). The dys set gained 46 + 44 vowel cases (`ee-*`, `uou-*`; generator rules é → è, è / ê / ai → é,
u ↔ ou; 3 forms that are lexicon words moved to `-real`); the earlier 1 472 cases keep their ids. `cases-min-letters.json`
gained 10 `min-vowel` cases, each with its own `soundPairs`.

| Run | KSS E1 / E2 / E3 / W / S-unseen | `cases.json` top-1 / hit@8 | dys overall | ee-full | uou-full | uou-p4 / p3 |
|---|---|---|---|---|---|---|
| R0 HEAD (ch/j) | 44.67 / 50.86 / 54.57 / 48.07 / 46.35 | 0.77 / 0.96 | 0.52 / 0.70 | 0.75 / 1.00 | 0.77 / 1.00 | 0.90 / 0.50 |
| R4 anchor: ch/j, é/è, u/ou, penalty 0, `--vowel-anchor` | **identical, the five dumps byte for byte** | identical | identical | — | — | — |
| R4 without `--vowel-anchor` (the plan's literal anchor) | 44.76 / 50.96 / 54.58 / 48.18 / 46.38 (dumps differ in 7 / 8 / 1 / 8 / 3 words) | 0.77 / 0.96 | 0.52 / 0.70 | | | |
| R2 ch/j only (both vowel pairs off) | 44.91 / 51.06 / 54.59 / 48.21 / 46.52 | 0.73 / 0.89 | 0.50 / 0.66 | 0.59 / 0.82 | 0.64 / 0.82 | 0.00 / 0.00 |
| R1 ch/j + é/è, penalty 0.5 (**shipped default**) | **44.85 / 51.03 / 54.59 / 48.20 / 46.47** | 0.76 / 0.94 | 0.51 / 0.68 | 0.70 / 1.00 | 0.64 / 0.82 | 0.00 / 0.00 |
| R1, penalty 1.0 | 44.88 / 51.06 / 54.59 / 48.20 / 46.50 | 0.75 / 0.94 | 0.50 / 0.68 | 0.61 / 1.00 | 0.64 / 0.82 | 0.00 / 0.00 |
| R1, penalty 1.5 | 44.91 / 51.06 / 54.59 / 48.21 / 46.50 | 0.74 / 0.94 | 0.50 / 0.68 | 0.64 / 0.98 | 0.64 / 0.82 | 0.00 / 0.00 |
| R3 ch/j + é/è + u/ou, penalty 0.5 | 44.83 / 51.03 / 54.59 / 48.20 / 46.47 | 0.77 / 0.95 | 0.52 / 0.70 | 0.70 / 1.00 | 0.68 / 1.00 | 0.85 / 0.54 |
| R3, penalty 1.0 | 44.86 / 51.06 / 54.59 / 48.20 / 46.50 | 0.76 / 0.95 | 0.51 / 0.70 | 0.61 / 1.00 | 0.59 / 1.00 | 0.85 / 0.36 |
| R3, penalty 1.5 | 44.89 / 51.06 / 54.59 / 48.21 / 46.50 | 0.75 / 0.95 | 0.51 / 0.69 | 0.64 / 0.98 | 0.66 / 1.00 | 0.75 / 0.25 |

(the top-1 / hit@8 pairs of the dys columns; « uou-p4 / p3 » = hit@8.)

- **Anchor**: the 0.12.0 key merged every e-like vowel, /ø/ and /ə/ included, which no vowel pair joins (owner Q3), so the
  plan's literal anchor (both pairs, penalty 0) cannot equal HEAD: its dumps differ in 1–8 words per set, all gains
  (« deux », « gaillard » reach top-1 a letter earlier: the words of another e-like class no longer compete). `--vowel-anchor` joins every e-like vowel as the old key did; with it, both pairs
  and a zero penalty every held-out dump and every curated log is HEAD's (timing lines aside). The coarse keys themselves
  are HEAD's byte for byte (SHA-256 of every row's two keys, `Real_Coarse_Keys_Are_The_0120_Keys`).
- **Penalty sweep (Q6)**: 0.5 is best on `cases.json`, the dys `ee-*` cases (full top-1 0.70 vs 0.61 / 0.64; p3 hit@8
  0.89 vs 0.79 / 0.71) and u / ou when ticked; KSS is within 0.03 pt of 1.0 and above HEAD everywhere. **`WTolerantVowel`
  = 0.5.**
- **Gates with the defaults** (R1 at 0.5): KSS **+0.18 / +0.17 / +0.02 / +0.13 / +0.12 pt** (met, no loss); spelling
  wrong reds 0, ≈ recall 62/75 = 0.827 (met), dys spelling wrong reds 0; negation 44/44 exact, 0 alarms (unchanged);
  `cases-exact`, `cases-personal`, `cases-names` unchanged (ranks inside the 8 move), `cases-homophones` top-1 0.45 → 0.47,
  `grammar-cases` / G-invented slightly up (det-num, noun-subj); `--min-letters 2 --min-letters-probe` 0 violations, 0
  excluded words on E2 and E3; `cases-min-letters` 1.00 hit@8, never-words offered 0 of 68. **`cases.json` top-1 / hit@8
  0.77 / 0.96 → 0.76 / 0.94: not met** — « boku » → beaucoup (twice: u ≠ ou, owner Q1; with u / ou ticked it is back) and
  « sé » → ses (ses = è by the norm, owner Q4: now tolerant, 7th → out of the 8; « sé » → ces 6th → 7th); **the owner
  accepted this drop (R1, 2026-12-16)**, and `WTolerantVowel` = 0.5 (R2). The ≈ list
  top-1 (information) 135/172 → 133/171; `glued-est` « among » 6/8 → 5/8 (« cé » ≈ c'est is now in the second tier).
- **Owner R3 (2026-12-16): a typed real word's same-sound group follows the Q4 rule** — the words of its key whose Lexique
  pronunciation differs from its own only by e / E or y / u (a second hash, `_phonV`) join when their vowels meet its own
  (exact) or through a ticked pair (tolerant); never with `--vowel-anchor`. Re-measured (defaults): E2 / E3 dumps identical
  (KSS unchanged); `cases.json` 0.76 / 0.94, `cases-homophones` 0.47 / 0.97 and `cases-min-letters` 0.86 / 1.00 unchanged,
  ranks inside the 8 only (« lait » → lait, les, laid, let, laie, lé; « mai » → mai, mes, mais, mets, maie; « sait » → …
  ses, ces); never-words 0 of 68; `--min-letters 2 --min-letters-probe` on E2 0 violations, 0 excluded; the anchor still
  byte for byte (E2, E3 dumps, `cases`, `cases-homophones`).
- **What is lost when u / ou is off (Q1)**, dys set (R1 vs R3 at 0.5): 41 cases — `uou-full` 8 (jous → jus, lup → loup,
  pule → poule, supe → soupe, mour → mur), `uou-p4` 17 (buch → bouche, bute → bouteille, duch → douche, joup → jupe, loun →
  lune, plou → plume, pupé → poupée, mous → musique, souc → sucre, suri → souris), `uou-p3` 15, `uou-p4-cut` 1, `uou-real` 1;
  plus `cases.json` « boku » → beaucoup. Below N, « u » gives eu, eut (and hue), no longer ou / où / hou / houx (Q9).
- **Speed** (`Predict.Cli --bench-sound`, 3 interleaved rounds on a loaded host): `Predict` p99 HEAD ch/j 0.77 / 0.73 / 1.04 ms
  vs ch/j + é/è 0.94 / 0.61 / 0.57 ms (mean of the three p99 0.84 → 0.71: met); all seven pairs 4.3 (a noisy first round)
  / 0.89 / 0.83 ms; `Check` p99 HEAD 7.8 / 8.2 / 10.7 µs vs 26.3 / 8.3 / 8.7 µs. `--bench` 0.199 / 0.178 → 0.128 / 0.128
  ms per prediction (the sound pass skips the rows whose vowels do not meet). Load 0.89–1.24 s both (one `ulong` per index
  row), working set 117–125 vs 119 MB. No database change, no data release.

## A lone final e (0.13.0, plan lone-final-e, D42, 2026-12-17)

Owner Q1–Q6 (predict-core-design § 5p): « ge » → je; a final « e » that is a word's only vowel is never mute; « ce » = « se ».
Method as § Vowels in the sound key: HEAD `f22f5c0` beside the working tree, `--grammar out\grammar.sqlite --names <pack
2026.3>`, light held-out lower case (E1, E2, W, S-unseen `--max 2000`, E3 all), one run at a time, outputs on the lab
disk. `cases-min-letters.json` gained 14 `min-lone-e` cases with never-lists, `spelling-cases.json` 2 `lone-e` cases.

| Run | KSS E1 / E2 / E3 / W / S-unseen | Held-out dumps vs HEAD |
|---|---|---|
| H0 HEAD | 44.85 / 51.03 / 54.59 / 48.20 / 46.47 | — |
| Whole rule (index, prefix search, below N, ≈ list), P3 = the best fallback | 44.79 / 51.04 / 54.48 / 48.19 / 46.37 (−0.06 / +0.01 / −0.11 / −0.01 / −0.10) | differ: **rejected** (gate ≤ 0.05 pt per set) |
| **Limited variant** (below N and the ≈ list only, **kept**) | 44.85 / 51.03 / 54.59 / 48.20 / 46.47 | **identical, the five dumps byte for byte** |
| Limited variant with `--lone-e-anchor` | identical | identical; every curated log too |

- **Why the whole rule lost**: kept in the prefix search, the e made a two-symbol sound range at 2 letters: « des »,
  « dess » brought de / des / deux before dessin, dessus; « leç » brought le before leçon; ce = se and « es » = è cost
  cesse, ses, western. So the normal prediction keeps the 0.12 keys and only the finished-word reading changes.
- **Gates of the limited variant** (all met): `Predict` dumps identical (KSS Δ 0.00 on the five sets); `cases.json` 0.76 /
  0.94, `cases-homophones` 0.47 / 0.97, `cases-exact`, `cases-personal`, `cases-names`, grammar, G-invented, dys (0.51 /
  0.68) and dys spelling (0 wrong reds) logs identical to HEAD; `cases-min-letters` `min-lone-e` 14 cases hit@8 1.00 (top-1
  1.00; « ce » → ce, se; « les » → les, lait, laid…; « geu » → jeu; « deu » → deux), the existing cases still 1.00, never-words
  offered 0 of 90; spelling 0 wrong reds, ≈ recall 62/75, the 2 `lone-e` cases ≈ (« ge » ≈ je, « je pense ke » ≈ que), ≈ list
  top-1 133/171 → 135/173 (the two new lists); negation 44/44 exact, 0 alarms; `--min-letters 2|3 --min-letters-probe`
  on E2 and E3 0 violations, 0 excluded words (with N = 3 the below-N KSS of E2 moves by one letter, 6674 → 6675 typed);
  the anchor byte for byte on every held-out dump and every curated log (with the new case files: HEAD's binary on them).
- **One fix found by the measurement**: « Mme » at a sentence start became ≈ me, messe (its typed letters read as « me »);
  a spelling the load keeps on its 0.12 key (Lexique does not sound its e: mme, mlle, tee, tees) is now read with that key
  when typed too. The side index holds 37 entries (je le de ne se me te que ce re, les des mes tes ses ces, and spellings
  whose 0.12 fold ate an inner e: cesse, presse, messe, stress…, which keep their /ɛ/).
- **Speed** (`Predict.Cli --bench-sound`, 3 rounds): `Check` p99 with the default pairs 8.6 µs (HEAD 11.3); the « lone-e »
  group (32 letter strings ending in a lone e, 5 contexts) `PredictSameSoundOnly` p99 0.006–0.013 ms, `Check` p99 3–4 µs,
  `Predict` p99 0.91–1.76 ms (anchor 0.87–0.95: the same code path). Spelling loop run alternately: `Check` p99 HEAD 20.6–26.4
  µs, variant 22.9–24.5 µs. Load 0.95–1.13 s (HEAD 1.57 s in the same session); no database change.

## Mots de même son en premier (homophones) (0.13.0, plan same-sound-first, D43, 2026-12-17)

Owner Q1–Q8 (predict-core-design § 5q): from the first letter the same-sound block comes first, the whole bar if
needed; **KSS is measured, not a gate** (Q2). Method: HEAD `e705bc5` (its binary) beside the working tree, both with
`--same-sound afterfirst` for the off-switch check and the working tree's defaults for the rest, `--grammar
out\grammar.sqlite --names <pack 2026.3>`, light held-out lower case (E1, E2, W, S-unseen `--max 2000`, E3 all), one run
at a time, outputs on the lab disk (not in the repository). `cases-homophones.json` gained 26 `homo-first` cases
(invented child contexts: « je bois de l'au » → eau, « ça vaut le cou » → coup, « ils son » → sont…) and 3
`homo-first-guard` cases (a completion intended: « je vais à la mai » → maison), reported only.

**Owner decision after the first measurement (option B, 2026-12-17)**: the first version (no floor) failed the plan's
two hit@8 gates (dys-sound 1 272 → 1 263 of 1 872, cases-personal 133 → 132 of 183). The owner kept the start at **1
letter** and chose a **page-1 rarity floor of 2 per million** (`SoundFirstFloor`, an engine constant): a rarer lexicon
word of the block goes to the ◀ ▶ arrows instead of page 1. **The remaining hit@8 losses and the KSS loss are accepted**
as the price of the principle. **Review fixes and owner decisions of the same day**: « Mes fautes » targets come
**before** the block (the teacher's explicit choice for this pupil); letters ending in « ss » / « sse » are read with
their sounded /s/ (« oss » → os, hausse, no longer au, eau); the pupil's own words keep page 1 even when they fill it; a
joined form off page 1 stays in the window. The tables below are the shipped defaults (from 1 letter, floor 2, these fixes).

**KSS (information, owner Q2)**

| Set | N = 0: HEAD | shipped | first version (no floor) | from 2 / from 3 letters (no floor, information) | N = 3: HEAD | shipped |
|---|---|---|---|---|---|---|
| E1 books | 44.85 | 36.20 (−8.65) | 35.61 (−9.24) | 37.58 / 41.05 | 26.71 | 18.67 (−8.03) |
| E2 Vikidia | 51.03 | 42.54 (−8.49) | 42.00 (−9.02) | 44.42 / 47.38 | 32.54 | 24.38 (−8.17) |
| E3 pupil-level | 54.59 | 41.72 (−12.87) | 40.48 (−14.12) | 42.70 / 48.16 | 33.88 | 20.08 (−13.80) |
| W Wikipedia | 48.20 | 39.81 (−8.39) | 39.06 (−9.14) | 40.85 / 44.28 | 32.61 | 24.80 (−7.81) |
| S-unseen subtitles | 46.47 | 36.94 (−9.54) | 36.51 (−9.96) | 38.99 / 42.72 | 27.20 | 18.75 (−8.45) |

The next word is unchanged. The block is placed in about 60 % of the `Predict` queries at N = 0 and 75 % at N = 3 (the
others have no same-sound word: a lone consonant, or letters that sound like no word).

| Gate | Result | |
|---|---|---|
| the off switch (`AfterFirst`) = HEAD, byte for byte | the five held-out dumps at N = 0 and N = 3 and every curated log (cases, exact, names, personal, homophones, min-letters, negation, spelling, grammar, G-invented, dys, dys spelling): identical (load and timing lines aside) | met |
| below N, `PredictNext`, `Check` unchanged (but « ss » / « sse » below N, owner 2026-12-17) | N = 3 held-out: the next-word, 1- and 2-letter rows identical; the probe 0 violations / 0 excluded (E2 8 057, E3 6 144 below-N bars); `spelling`, `dys-spelling`, `negation`, `cases-min-letters`, `--same-sound-pages` on `cases-min-letters`: identical | met |
| 0 excluded words | `--probe-exclusions` (now with `SameSoundMore` from the first letter): 1 331 762 queries, listed forms offered 0, safety-net drops 0, failures 0; late drops 0 in every run | met |
| spelling unchanged, 0 wrong reds; negation 44 / 44 | identical logs | met |
| `--bench` mean +≤ 0.05 ms | HEAD 0.127 / 0.125 / 0.129, working tree 0.132 / 0.131 / 0.131 ms (interleaved; +0.004 ms) | met |
| `--bench-exact` warm p99 < 1 ms | rounds 2–3: 0.54–0.60 ms | met |
| **Gain**: `homo-word` top-1 +0.15 | 0.43 → **0.68 (+0.25)**; hit@8 0.96 → 1.00 | met |
| **Gain**: `homo-first` top-1 ≥ 0.80 | 0.62 → **0.92**; hit@8 0.77 → 1.00 | met |
| `dys-sound` hit@8 does not fall | 1 272 → **1 267** of 1 872 (7 lost: « cho » → chocolat, « gour » → cour, « can » → canard, « des » → dessin, « dau » → dauphin, « bou » → bougie, « fré » → fraise; 2 gained: « cha » → chat, « lai » → lait); first version 1 263 | **not met — accepted by the owner** |
| `cases-personal` / « Mes fautes » hit@8 | « Mes fautes » 38 / 38, top-1 1.00 (met, the targets first); overall 133 → **132** of 183 (« E » at a sentence start → elle: the block et, est, ai, eux, eh, hé, euh, heu fills the bar) | **not met — accepted by the owner** |

Reported (not gates): `homo-nonword` top-1 0.50 → 0.82, hit@8 0.95 → 1.00; `homo-guard` top-1 0.50 → 0.00, hit@8
1.00 → 0.90 (« le cou » → couteau falls off the 8); `homo-first-guard` top-1 0.67 → 0.00. `cases.json` top-1 / hit@8
0.76 / 0.94 → 0.73 / 0.95; `cases-exact` 0.60 / 0.98 → 0.60 / 0.98; `cases-names` 0.65 / 0.93 → 0.59 / 0.93; dys top-1
0.51 → 0.44 (951 → 821 of 1 872); personal top-1 0.54 → 0.49 (« Mes fautes » top-1 1.00 → 1.00 with the targets before
the block; it was 0.63 when they came after it; sentence-start words 0.50 → 0.30). Page-1 floor sweep (information, no floor = the first version): dys lost / gained F = 2 → 7 / 2 (shipped), F =
5 → 5 / 2 (but « coût », 3.6 / M, leaves page 1), F = 10 → 8 / 3; « E » → elle lost at every F.

Bars (shipped defaults, `Predict.Cli --probe`, N = 1, `~` = green): « o » → au, aux, oh, eau, haut, ho, on, oui; « e » →
et, est, ai, eux, eh, hé, euh, heu; « au » → au, aux, oh, eau, haut, ho, aussi, autre; « je bois de l'au » → eau, au, aux,
oh, ho, haut, autre, autorité; « le cou » → coup, coût, cou, couple, cours…; « ce » → se, ce, c'est, cette…; « sin » →
saint, sein, sain, sinon, cinq, singe… (ceint, 1.4 / M, on the arrows); « la » → la, là, las, laisse…; « oss » → os,
hausse, osseux, ossements…

## g / j (lettre) (0.13.0, plan gj-letter, D44, 2026-12-17)

Owner Q1–Q5 (predict-core-design § 5r): a hard g written for the j sound (« gardin » → jardin), from 1 letter, its j- words
also in the same-sound lists (Q3). Method: HEAD `4ebef68` (D43; its binary) beside the working tree, `--grammar
out\grammar.sqlite --names <pack 2026.3>`, light held-out lower case (E1, E2, W, S-unseen `--max 2000`, E3 all) at N = 0
and N = 3, one run at a time, outputs on the lab disk (not in the repository). The dys set gained the `gj-*` cases
(generator `gj` block: 12 typed forms × 2 contexts in `gj-full`, their 3- and 4-letter prefixes, 5 real-word forms in
`gj-real` — « gambe » and « gouet » are dictionary words, moved there by `--verify` — and `gj-guard`: 41 g- words typed in
full and at 3 letters, 162 cases); the spelling set gained `dys-gj` (12), `dys-gj-real` (5) and 41 g- guard words (✓).

**Sweep of `WTolerantLetter` (GJ ticked, from 1 letter)** — KSS Δ against HEAD, pt; `gj-guard` top-1 off = 102 / 162

| Weight | N = 0: E1 / E2 / E3 / W / S-unseen | N = 3 (same order) | `gj-guard` top-1 | `gj-full` top-1 / hit@8 | `gj-p3` hit@8 |
|---|---|---|---|---|---|
| 0.5 | −0.02 / −0.02 / 0.00 / −0.10 / −0.10 | −0.02 / −0.01 / 0.00 / −0.01 / −0.04 | 98 (−0.025) | 19 / 24 of 24 | 21 / 22 |
| 1.0 | −0.02 / −0.02 / 0.00 / −0.06 / −0.07 | −0.02 / −0.01 / 0.00 / −0.01 / −0.04 | 98 (−0.025) | 19 / 24 | 19 / 22 |
| **1.5 (kept)** | **−0.02 / −0.02 / 0.00 / −0.02 / −0.06** | **−0.02 / −0.01 / 0.00 / −0.01 / −0.04** | **99 (−0.019)** | **19 / 24** | 17 / 22 |
| 2.0 | −0.02 / −0.02 / 0.00 / −0.01 / −0.06 | −0.02 / −0.01 / 0.00 / 0.00 / −0.04 | 100 (−0.012) | 18 / 24 | 16 / 22 |
| 1.5, from 2 letters (information) | identical to from 1 | identical | 99 | 19 / 24 | 17 / 22 |

- **Q1 rule applied**: at 1.5 every set loses ≤ 0.06 pt (≤ 0.1) and the guard's top-1 drops 3 / 162 = 0.019 (≤ 0.02):
  the rule says ticked, `GjFrom` = 1 (Q5: no fallback needed). 1.0 and 0.5 fail the guard (4 / 162). **The owner then
  chose unticked by default (2026-12-17)** after the bars of 3 (review: « le gar » → gare, gares, jarres instead of
  garçon; 43 of 95 common g- bars of 3 change): the teacher ticks it per pupil. The default is therefore HEAD's bar.
- **A fix found by the measurement**: the first version lost up to −0.46 pt (E3): « mang » → variant « manj » sounds like
  « mange », which joined the D43 block ahead of « mangent » (nage, montage, berge, rouge the same way). The j- groups no
  longer take a word the typed letters begin (it stays a completion); the numbers above are with that rule.
- With GJ off (HD = HEAD on the new case files) → on: `gj-full` top-1 16 → 19 of 24, hit@8 23 → 24; `gj-p4` hit@8 0 →
  17 / 18 (top-1 7); `gj-p3` 0 → 17 / 22 (top-1 7); `gj-real` hit@8 5 → 6 of 10; `gj-guard` hit@8 153 → 151 of 162.

**Gates (g / j ticked: ch/j, é / è, g / j, `WTolerantLetter` 1.5, from 1 letter; the default is unticked)**

| Gate | Result | |
|---|---|---|
| unticked (the default) = HEAD byte for byte | the default run with no flag (and earlier `--sound-pairs chj,ee`): the five held-out dumps at N = 0 and N = 3, the probes and every curated log (cases, exact, names, personal, homophones, min-letters, negation, spelling, grammar, G-invented, dys and dys spelling on the new case files, pages): 36 files identical (timing and the « sound pairs » line aside) | met |
| 0 excluded words; negation 44 / 44 | `--probe-exclusions --sound-pairs chj,ee,gj`: 1 331 762 queries, listed forms offered 0, safety-net drops 0, failures 0; late drops 0 in every run; `--min-letters 3 --min-letters-probe` on E2 and E3: 0 violations, 0 excluded words; negation log identical | met |
| spelling: 0 wrong reds, ≈ recall unchanged | `spelling-cases.json` log identical (with GJ on); dys spelling: wrong reds 0, the 41 g- guard words ✓, `dys-gj` ≈ 11 / 12 (« augourd'hui » gets no mark: the apostrophe), target first with the words before 6 / 12 | met |
| dys-sound of the other pairs unchanged | top-1 821, hit@8 1 267 of 1 872 with GJ off and on (ranks inside the 8 move in a few k/g cases: « gan » → canard, both ✗) | met |
| `gj-full` hit@8 ≥ 0.80, top-1 ≥ 0.50 | 1.00 / 0.79 | met |
| curated sets with GJ on | `cases`, `cases-exact`, `cases-names`, `cases-personal`, `cases-homophones`, `cases-min-letters`, grammar, G-invented: identical to HEAD (the « gj: » counter line aside) | — |

**Noise** (`--gj-noise`, the held-out g- words, each prefix with an eligible g, bar of 8 off vs on): bars with a j- word
28.6–33.3 %; gold word pushed out of the 8 in 0–1.7 % (0–3 bars per set); top-1 changed in 1.3–13.8 %; gold top-1
61 → 58 (E1), 84 → 77 (E2), 31 → 30 (E3), 127 → 119 (W), 124 → 107 (S-unseen) — almost all at 1–3 letters (from 4
letters ≤ 15 % of the bars hold a j- word and the gold word never leaves). **Bars of 3** (`ExactBar` 3, as the keyboard sets
it): a j- word in 10.4–21.7 % of the bars; the gold word pushed out in 0.4–2.8 % (E1 2.78, E2 1.66, E3 1.30, W 1.62,
S-unseen 0.36 %). The review's own count on common g- words: 43 of 95 bars of 3 change (« le gar » → gare, gares, jarres
instead of garçon), a j- word in 21–26 % of them, the gold word lost in 1.5–4.4 % — the reason for the owner's « unticked
by default » (D44). The « gj: » counter: about 3–20 % of the
`Predict` queries that look for j- words show one.

Bars (defaults, `Predict.Cli --probe`, N = 1, bar of 8 — a bar of 3 is its first three; `~` = green): « gup » → jupe,
jupes, guppy, jupons…; « elle porte une gup » → jupe, guppy, jupes…; « mon gardin » → jardin, gardien, jardins, jardinier…;
« g » → je, gens, grand, grande, j, guerre, gars, général; « il g » → gagne, garde, grandit, gardait, joue…; « il a mal à
la gambe » → jambe, gambe, gamme… (« gambe » is a dictionary word: ✓, no ≈); « … gamb » → jambe first, and a finished
« gamb » ≈ gambe, jambes, jambe; « il est déga » → déjà, dégâts, dégagé…, finished « déga » ≈ dégâts, dégât, déjà (déjà in
the second tier); « le gou » → goût, joug, joue, gouvernement, gouverneur, jour…; « les enfants mang » → mangent,
mangeaient, manger… (unchanged: « mange » stays a completion). Below N (N = 3): « gu » → jus (unticked: empty); « ga » →
gars; « g » → empty (no vowel).

- **Speed** (g / j ticked; final code): `--bench` (default pairs, interleaved, 3 rounds) HEAD 0.153 / 0.141 / 0.147 ms,
  working tree 0.151 / 0.153 / 0.139 ms per prediction (met, +≤ 0.05 ms). `--bench-exact` warm p99 0.61–0.64 ms (HEAD
  0.64–0.72; met). `--bench-sound` 2 000 dys queries, rounds 2–3, p99 ch/j + é/è 0.71 / 0.78 ms, + g / j 0.68 / 0.78 ms;
  `Check` p99 6.8 µs with g / j vs 6.5 µs without (met, +≤ 2 µs). The « g » group (15 letter strings with an eligible g —
  « g » itself, « ga », « gou », « gup », « gardin »… — × 5 contexts; 1 / 15 of them the one-letter « g »): p99 off
  0.72–0.74 ms, on **0.91 / 0.90 / 0.97 ms** (3 rounds; met, < 1 ms). History: « g » at one letter first scored every j-
  word (p99 1.13–1.23 ms); the literal range of a variant is now bounded (`GjScanMax` = 64 most frequent + its bare elided
  forms + the words the context's n-grams or the personal list lift, those lifts cached per map / list and variant); the
  review measured 0.84–1.06 ms before the cache. Every measured output is identical with and without the bound. The
  one-letter « g » after a context: median 0.54–0.74 ms on vs 0.50–0.63 ms off.

## Formes élidées sous N lettres (0.13.0, plan below-n-elided, D36 amended, 2026-12-17)

Owner Q1–Q5 (2026-12-16; predict-core-design § 5m): below N the bar also offers the elided forms whose whole sound is
the letters' (« cè » → c'est, s'est; « tè » → t'es; « jé » → j'ai; « lo » → l'eau; « kil » → qu'il; « lè » → l'est,
« mè » → m'est), at most 3, exact sound (« té » → t'es only with é / è), « ce » never c'est. Through `RankedGroup(below:
true)` they also reach the D43 block and its arrows — there only for letters that are no word, and never qu'au / qu'aux.
**Owner guards (2026-12-17, after the first measurement)**: no qu'au / qu'aux in the block from N letters (they stay below
N and in the split pass), and a **grammatical guard everywhere**: no elided form right after a determiner (the agreement
rules' list + leur, quel…, chaque, aucun; « ce » before n' / qu' passes). Method: HEAD `fc9f1fe` (its binary) beside the
final working-tree binary, `--grammar out\grammar.sqlite --names <pack 2026.3>`, light held-out lower case (E1, E2, W,
S-unseen `--max 2000`, E3 all) at N = 0 / 2 / 3 / 4, one run at a time, outputs on the lab disk (not in the repository).
New curated set `cases-min-elided.json`: 23 `min-elided` cases (the owner's examples in child contexts, é / è on and off)
and 8 `min-elided-guard` cases (« ce », « se », « tu té » with é / è off, « cé », after « d' », a capital inside a
sentence, « til », « ce qu il »). The table holds 2 426 admitted forms (`Predict.Cli --below-joined`).

**KSS (information: the owner's same-sound principle, D43 Q2; HEAD → working tree, pt)**

| Set | N = 0 | N = 2 | N = 3 | N = 4 |
|---|---|---|---|---|
| E1 books | 36.17 → 36.14 (−0.03) | 21.94 → 21.90 (−0.03) | 18.65 → 18.63 (−0.02) | 16.93 → 16.92 (−0.01) |
| E2 Vikidia | 42.53 → 42.52 (−0.01) | 27.59 → 27.58 (−0.01) | 24.37 → 24.36 (−0.01) | 21.85 → 21.84 (−0.01) |
| E3 pupil-level | 41.72 → 41.62 (−0.10) | 25.69 → 25.67 (−0.03) | 20.08 → 20.05 (−0.03) | 17.27 → 17.15 (−0.12) |
| W Wikipedia | 39.81 → 39.78 (−0.03) | 27.71 → 27.65 (−0.06) | 24.80 → 24.78 (−0.02) | 22.41 → 22.41 (−0.01) |
| S-unseen subtitles | 36.94 → 36.89 (−0.04) | 22.31 → 22.25 (−0.06) | 18.75 → 18.75 (0.00) | 16.75 → 16.71 (−0.03) |

Letters lost / gained over the five sets: N = 0 23 / 5, N = 2 27 / 10, N = 3 17 / 10, N = 4 15 / 0. The rest: « sai » →
s'est, c'est before sait (8), « ti » → t'y (7–10, not after a determiner), « largem » → l'argent and « lentem » → l'entend
(the letters read as a finished word, « em » = /ɑ̃/), « détr » → d'être (é / è). The gains are the guard's: after a
determiner the window's own joined forms no longer join the block (« un lun » → lune before l'un). **History**: the first
version (no guard, qu'au in the block) lost −0.13 to −0.18 pt at N = 0 and −0.23 to −0.46 at N = 2, 119 of 161 letters
from « co » / « cô » → qu'au, qu'aux before conseil, côté; it also gave « le conse » → qu'on (the fold drops the sounded
/s/ of « nse »: letters ending in « ce » or a consonant + « se » now take only a form ending in /s/).

| Gate | Result | |
|---|---|---|
| `SameSoundOnlySplits = false` (`--below-splits 0`) = HEAD byte for byte | final binary: 61 files identical (timing lines, the flag line and the probe's new lines aside): every curated log (cases, exact, names, personal, homophones, min-letters, negation, spelling, grammar, G-invented, dys, dys spelling), both `--same-sound-pages` logs, the 20 held-out dumps and logs at N = 0 / 2 / 3 / 4, the six probe logs. The probe's new nonsense counter flags HEAD's own Lexique row « l'un » after a determiner (« un lun », 6 bars at N = 4): the guard removes it when the knob is on | met |
| existing `cases-min-letters` unchanged | every rank and the category table identical (some bars hold one more elided tile, « mai » → m'est, m'ait); never-words 0 | met |
| `min-elided` hit@8 ≥ 0.90 | HEAD 0.00 → **1.00** (top-1 0.83; same with é / è off); guards hit@8 1.00, never-words 0 of 13, empty bars 2 / 2 (« tu té » with é / è off: t'ai first, then thé — t'es never) | met |
| probe: 0 violations, 0 excluded, 0 nonsense (incl. after a determiner) | `--min-letters-probe` E2, E3, S-unseen at N = 3 and 4: 0 / 0 / 0; 322–818 joined forms offered in 186–511 bars per run | met |
| `--probe-exclusions` | 1 342 022 queries (with each listed form glued after a bare form, below N), listed forms offered 0, safety-net drops 0, failures 0 | met |
| spelling: 0 wrong reds; negation 44 / 44 | `spelling`, `dys-spelling`, `negation`, G-invented logs identical to HEAD | met |
| below-N p99 ≤ 1 ms warm | the probe's warm repeat of each below-N query: p50 2.8–5.1 µs, p99 52–78 µs (max 0.7–10 ms: single GC / disk outliers) | met |
| `--bench` (`Predict`) | HEAD 0.147 / 0.143 / 0.141 ms, working tree 0.144 / 0.140 / 0.144 ms (interleaved, before the guards) | met |

Curated (final): `cases.json` top-1 152 → 155, hit@8 197 → 198 of 208 (« cé » → c'est ✓5 → ✓1 twice, « lami » → l'ami
✓3 → ✓1, « kè » → qu'est ✗ → ✓2); dys top-1 939 → 938 (« jose » → j'ose before chose twice; « un lun » → lune ✓2 → ✓1),
hit@8 1 448 unchanged; personal, exact, names, homophones, min-letters: identical ranks; grammar p3 top-1 0.38 → 0.37
(fam-ces « il sai » → s'est before sait: information). `--glued --min-letters N` (S-unseen, 2 000 pairs; the pairs whose
glued spelling has fewer than N letters, and c' s' n' qu' + est typed bare + « è »): N = 3 → 120 queries, hit@8 1.00,
top-1 0.40; N = 4 → 236 queries, hit@8 1.00, top-1 0.62 (at N = 5, not a setting, « cest » is /sɛst/: no c'est).

**The D43 block (from N letters).** A version that also gave a typed *word* its elided forms lost the G-invented « ces »
family top-1 0.89 → 0.61 (a typed « ses » or « ces » → c'est first), `cases.json` split-neg 1.00 → 0.93 (« il sait » →
s'est first) and « mai » → maison (dys) left the 8: the block takes them only for letters that are no word (below N: any
letters). A joined form the window's split pass also has keeps the better of its two scores (« je lai » → l'ai first, as
in HEAD).

Bars (final, `Predict.Cli --probe`, é / è ticked unless said, `~` = green). Below N (`--min-letters 4`): « cè » → ses,
c'est, sais, ces, s'est, sait, sers; « tu tè » → t'es, tes, t'ai…; « tu té » → t'es, tes, t'ai, thé… (é / è off: t'ai,
thé, té, thés); « jé » → j'ai, j'aie, jais; « je pense kil » → qu'il, qu'ils, kil; « il ne pense ko » → qu'au, qu'aux;
« ce nè » → n'est, n'ai…; « un do » → dos, do; « une lam » → lent, lents; « ce » → se, ce. From N letters (N = 1): « le co »
→ conseil, corps, coeur, coup…; « un ti » → titre, tiers, tir…; « une lam » → lent, lents, lampe…; « un do » → dos, do,
dossier…; « un verre do » → d'eau, dos…; « je pense kil » → qu'il, qu'ils, kil, kilomètres….

## e muet oublié (0.13.0, plan forgotten-mute-e, D46, 2026-12-22)

Owner Q1–Q7 (predict-core-design § 5s): the letters with a forgotten mute e (« fam » → femme) in the same-sound block,
below N, the arrows and the ≈ list. Method: HEAD `635086d` (its binary) beside the working tree, `--grammar
out\grammar.sqlite --names <pack>`, light held-out lower case (E1, E2, W, S-unseen `--max 2000`, E3 all) at N = 0 and
N = 3, one run at a time, outputs on the lab disk (not in the repository). New cases `cases-mute-e.json` (49:
`mute-e` 21, `mute-e-plural` 3, `mute-e-prefix` 6 below N, `mute-e-guard` 12, `mute-e-word` 7) and 7 spelling cases
(`mute-e`, `mute-e-guard`).

**Off switch and D43 off (M0)**: `--mute-e 0` against HEAD (HEAD's spelling cases): the five held-out dumps at N = 0 and
N = 3, their logs and every curated log (cases, exact, names, personal, homophones, min-letters, min-elided, negation,
spelling, grammar, G-invented, dys, dys spelling) — 33 files identical (the flag's own line aside). Switch on with
`--same-sound afterfirst` against HEAD with the same flag: curated logs and E3 / S-unseen at N = 0 and N = 3 — 21 files
identical. **Met.**

**Sweep of `WTolerantMuteE`** (`cases-mute-e` at N = 1 and N = 4; `cases.json`, homophones and dys did not move with the
weight; E3 at N = 3 neither: the block is always first, so the weight only orders it)

| Weight | `mute-e` top-1 / hit@8 | `mute-e-guard` top-1 / hit@8 | plural / prefix / word hit@8 |
|---|---|---|---|
| HEAD | 0.10 / 0.29 | 0.83 / 1.00 | 0.00 / 0.00 / 1.00 |
| 0.5 | 0.86 / 1.00 | **0.75** / 1.00 | 1.00 / 1.00 / 1.00 |
| **1.0 (kept)** | **0.81 / 1.00** | **0.83 / 1.00** | 1.00 / 1.00 / 1.00 |
| 1.5 | 0.81 / 1.00 | 0.83 / 1.00 | 1.00 / 1.00 / 1.00 |

Identical at N = 1 and N = 4 (the prefix cases are below N by their own N). The 0.5 / 1.5 rows were measured before two
fixes the sweep found: « merc » → merce brought mère, mer ahead of merci (the key drops the sounded /s/ of « ce » as a
plural s: a « ce » form now keeps only words with a sounded final /s/), and « jos » → « joes » read « oe » as œ (je,
jeu: the plural « es » form now only after a consonant). With them E3 at N = 3 went from −0.34 to −0.12 pt. Curated at
1.0: `cases.json` top-1 0.75 → 0.74, hit@8 0.95 kept (« merc » → merci 1st → 2nd behind mœurs); homophones and dys
overall unchanged (a few dys bars gain a forgotten-e word: « chen » → chêne, chaîne; « jerc » → nothing new after the fix).

**Held-out KSS (M2, weight 1.0)** — Δ against HEAD, pt; **owner 2026-12-22, option A: accepted, documented, not a gate**
(as D43 Q2)

| Set | N = 0 | N = 3 | words changed (N = 0 / 3) |
|---|---|---|---|
| E1 | 36.14 → 36.03 (−0.11) | 18.63 → 18.52 (−0.11) | 5 / 5 |
| E2 | 42.52 → 42.40 (−0.12) | 24.36 → 24.25 (−0.10) | 7 / 11 |
| E3 | 41.62 → 41.50 (−0.12) | 20.05 → 19.93 (−0.12) | 2 / 2 |
| W | 39.78 → 39.67 (−0.11) | 24.78 → 24.69 (−0.09) | 9 / 9 |
| S-unseen | 36.89 → 36.75 (−0.15) | 18.75 → 18.65 (−0.10) | 5 / 4 |

Cause: a forgotten-e word joins the block (always first) at a prefix of a longer word — mostly the **final c / g**
reading: « ag » → âge (agents, agences), « desc » → déesse (descendues 4 → 10 letters), « touc » → tous, tousse (toucher),
« nég » → neige, « eng » → ange, « lyc », « beauc »; some nasal: « promen » → promène, « scien » → sienne, « sentim ». A
few bars gain (« âge » 3 → 2 letters twice, « âme »). The « mute-e: » counter: 17–27 % of the same-sound queries that look
up a forgotten-e form show a word found so.

**Noise** (`--mute-e-noise`, every held-out word typed from 2 letters, off vs on; E3 all / S-unseen `--max 2000`):
letters with a forgotten-e form and no word 20.1 / 22.6 % of the prefixes, whose key the e changes (looked up) 6.8 /
6.6 % — by case, key changed: nasal m / n 281 of 339 / 260 of 382, c / g 106 of 127 / 126 of 153, s → z 33 of 79 / 43 of
71, plural « es » 11 of 18 / 6 of 7. There, bar of 8: a new word 10.9 / 15.8 %, gold word pushed out 0.23 / 0.69 %, top-1
changed 2.8 / 8.3 % (gold top-1 204 → 200 / 184 → 175); **bar of 3**: a new word 9.0 / 12.4 %, gold word pushed out
**4.6 / 4.6 %** (20 bars each) — the cost behind the KSS line above, accepted with it (option A).

**Gates**

| Gate | Result | |
|---|---|---|
| `--mute-e 0` = HEAD byte for byte; D43 off = HEAD | 33 / 33 and 21 / 21 files identical | met |
| `mute-e` hit@8 ≥ 0.90 at N = 1 and below N | 1.00 / 1.00 (top-1 0.81); plural 1.00, prefix (below N) 1.00 | met |
| guard top-1 drop ≤ 0.02, no guard hit@8 lost | 0.83 → 0.83, hit@8 1.00 → 1.00; `mute-e-word` bars unchanged | met |
| no excluded word offered | `--probe-exclusions`: 1 342 022 queries, listed forms offered 0, late drops 0, failures 0; late drops 0 in every run; « kon » never ≈ conne (« same-sound: never », also in the ≈ tier) | met |
| `--min-letters 3 --min-letters-probe` | E2 8 057 bars, E3 6 144 bars: 0 violations, 0 excluded words, 0 nonsense joined | met |
| negation 44 / 44, spelling 0 wrong reds | negation log identical to HEAD (44 / 44, 0 alarms); spelling 0 wrong reds, ≈ recall 62 / 75 as before, `mute-e` ≈ 6 / 6 with the target among the candidates, `mute-e-guard` never-words 0; dys spelling identical to HEAD | met |
| held-out KSS | −0.09 to −0.15 pt (table above) | not a gate: accepted by the owner (option A) |
| speed | `--bench` interleaved, 3 rounds: HEAD 0.225 / 0.158 / 0.186, new 0.202 / 0.214 / 0.154 ms (mean 0.190 both; noisy host); `--bench-sound`: `Check` on the 497 dys spelling words p99 HEAD 6.6–8.8 µs, new 7.2–9.4 µs (+≤ 1.3); the « mute-e » group (26 letter strings, most of them with a forgotten-e form, × 5 contexts), off → on: Predict p99 0.80–1.01 → 0.82–0.92 ms (rounds 2–3; round 1 had a host spike to 3.6 ms), below N p99 9–14 → 17–25 µs (≤ 1 ms), `Check` p99 2.2–3.6 → 4.6–9.4 µs | met on the general lines; the targeted `Check` gate (+≤ 2 µs) is **not met**: +3 to +7 µs, ≤ 10.5 µs p99 at worst (reviewer, bench-sound files), accepted as negligible (about 10 µs per finished word) |

The two fixes of the sweep and two speed changes (the word test last, each form's key computed once) left every output of
the final binary identical to the measured one (mute-e cases, spelling, dys spelling, negation, probes, exclusion probe).

## Performance / footprint (the resource budget)

Measured (`Predict.Cli --bench`, .NET 6, 125 k words, 746 k bigrams, 1.1 M trigrams):

| | measured |
|---|---|
| per prediction | **0.20 ms** |
| load time | ~0.8 s (once) |
| RAM (working set) | **105 MB** |
| data on disk | **82 MB** |

So the whole model is small and ~instant per keystroke — comfortably inside the « ≈ 240 MB disk + memory,
fast on a home PC » budget. The word list is in RAM; the n-gram tables are queried on disk (indexed,
cached per context), so memory stays flat as the corpus grows.

## Further gains (optional)

- A bigger/again-more-conversational corpus (OpenSubtitles fr) and 4-grams would lift top-1.
- Interpolated/Kneser-Ney smoothing instead of the current stupid-backoff-style blend.
- A small quantised neural LM (ONNX) as a Tier-B reranker — only if the n-gram top-1 plateaus.

## Extending

Add rows to `cases.json` (`{ category, context?, typed, intended }`). A larger, balanced
set (more everyday sentences, more error types) makes the score trustworthy; 20 cases is a smoke test.
