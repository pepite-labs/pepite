using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Predict.Core;

// Predictor benchmark tool. Two modes (auto-detected by the second argument):
//   cases   : curated cases (cases.json)
//   heldout : large-scale next-word / completion / keystroke-savings on held-out text  (.txt)
//
// usage: Predict.Eval <prediction.sqlite> <cases.json | sentences.txt> [--max N] [--prefix P]
//        [--no4gram] [--elision-boost F]   (F overrides PredictionEngine.ElisionBoost; 1 = off)
//        [--elision-uni F]      0.10.2: PredictionEngine.ElisionUnigram, the context-free prior of j' m' c' qu'… (0 = 0.10.1)
//        plan 10A, personal words:
//        [--user <mots.json>]   load a word-list fixture (the app's mots.json format) as the personal words
//        [--keep-case]          held-out: type the words with their capitals; a word after . ! ? (and, 0.8.3, : « " —) is a
//                               sentence start [--old-starts: . ! ? only]
//        [--oov-typed]          held-out: words unknown to the engine count as fully typed instead of being skipped,
//                               so KSS is over the same words with and without a list
//        [--w-user F] [--w-spelling F] [--user-unigram F] [--user-from N]   override the personal-word weights
//        --sweep-user [--cases cases-personal.json --user fixture.json] [--neutral a.txt,b.txt --neutral-max N]
//        Predict.Eval <db> <lesson-dir> --lesson-set [--sweep-user [--cases cases-personal.json]]
//                               lesson-domain set: per topic, <t>.lesson.txt -> LessonExtractor -> list,
//                               KSS (--oov-typed) on <t>.test.txt without vs with the list
//        plan 10B, spelling indicator:
//        Predict.Eval <db> spelling-cases.json --spelling [--user <mots.json>]
//                               each case's text is typed from the start of a document; the mark of its last word
//                               (SpellingIndicator + engine.Check) is compared with the expected one, per category
//        [--dump <file>]        held-out: the letters typed per word, one line each (to diff two builds)
//        [--select-cost C]      held-out (2026-11-25, listen before inserting): KSS_c for c = 0…max(2, C) — choosing a word
//                               costs c keystrokes (c = 1: the default « Touches F1–F8 » second press, mode 3's double
//                               click, the « 1er clic : écouter » second click); per word
//                               cost = min(p + c, |w|) at the first p where it is top-1 (else |w|); KSS_0 = the headline
//        plan 10C, names pack (any mode):
//        [--names <noms.json | folder>] [--name-cap F] [--names-from N]   load the « Noms propres » pack as the names layer
//        [--names-rare-from N] [--names-rare-floor F]   0.10.2: NamesRecognisedFrom / NamesRecognisedFloor (99 = the 0.10.1
//                               engine: the recognised tier after a capital inside a sentence only)
//        plan 11 (10D-0), grammar (any mode):
//        [--grammar <grammar.sqlite>]   load the morphology table (Data.Build/build_grammar.py) for the sets below
//        [--grammar-from-morph]         review 10D-0: build the entry index at load from morph instead of reading pred_index
//        [--no-grammar-rank]            keep engine.Grammar = Empty (the 0.8.3 baseline)
//        plan 11 (10D-1), the agreement term (with --grammar):
//        [--w-nominal F] [--w-verbal F] [--w-noun-subj F] [--inject-gap F] [--agree-bonus F] [--inject-sources N] [--inject-per-source N]
//        [--par-inf 0|1] [--wide 0|1] [--grammar-off]   override the weights; --grammar-off = GrammarOn false (all 0 = 0.8.3 byte for byte)
//        Predict.Eval <db> <grammar-cases.json | g-*.jsonl> --grammar-predict [--split dev|test|all] [--json <out>]
//                               cases: top-1 / hit@8 / MRR of `intended` per category × p (0…3 letters typed; p0 = next
//                               word) and `wrong` typed in full (swap), per domain, pooled; jsonl: each labelled error typed
//                               in full after the typed sentence before it — is `gold` top-1 / in the 8 words, per class
//        Predict.Eval <db> <heldout.txt> --siblings --grammar <g> [--max N] [--skip N] [--json <out>]
//                               P-auto: words with sound-alike siblings (same lemma, same fold, or a homophone family);
//                               prefix mode (their common prefix typed: sib-top1, top1, hit@8) and swap mode (the most
//                               frequent sibling typed in full), per class; plus a qy2p-phon row (same Lexique
//                               pronunciation, Q / Y / 2p: mangé / manger / mangez), measured apart, not in « all »
//        Predict.Eval <db> <any> --grammar <g> --grammar-load-compare [--rounds N]
//                               the shipped pred_index load against an index built at load from morph (time, memory, equality)
//        Predict.Eval <db> <grammar-cases.json> --sweep-grammar --grammar <g> --heldout <subs.txt,wiki.txt>
//                               the 10D-1 sweep on the dev slices: coordinate descent + a small joint grid, objective
//                               P-agree dev + P-auto dev sib-top1 + swap top-1 under a dev KSS loss <= 0.05 pt
//        0.10.2, the exact typed word (any mode):
//        [--exact off|present|first] [--exact-margin F] [--exact-bar N]   PredictionEngine.ExactTyped / ExactMargin / ExactBar
//        [--exact-report]       held-out: each word typed in full (exact-present@8, top-1, mean rank, a bar shown), and the
//                               words that have a shorter ✓ word as a prefix (« maison » at « mai »): top-1 there vs off.
//                               Extra queries only: KSS and the dumps are those of the same run without it
//        cases: an optional "also" word must be in the 8 too (exact-not-first: « il et » → est, and et)
//        0.10.2, glued words (any mode; plan glued-words.md):
//        [--splits | --no-splits] [--w-split F] [--split-known 0|1] [--split-min N]   PredictionEngine.Splits / WSplit / SplitKnown / SplitMinCount
//        Predict.Eval <db> <heldout.txt> --glued [--max N]   each elided pair of the text (« t'aime », « l'école ») typed glued
//                               (« taime », « lécole ») and without its accents (« lecole »), with the words before it: the
//                               joined form's rank at full length and at 3 letters (top-1, hit@8), the ≈ check (≈, among the
//                               candidates), and the ≈ list's top-1 in the Check order vs ordered with the context
//        spelling: category « glued » (text glued, "among": the joined form that must be among the ≈ candidates); every case
//                               with a target / among: the ≈ list's top-1 without vs with the context (RankCorrections)
//        0.11.0, glued words follow-up (any mode; plan glued-words-followup.md):
//        [--est | --no-est] [--split3 | --no-split3] [--expr | --no-expr] [--expr-b2 | --no-expr-b2]   PredictionEngine.EstSplits / Split3 /
//                               Expressions / ExprB2;  [--est-known 0|1] [--mute-prefix 0|1] [--w-split3 F] [--w-expr F] [--expr-min N]
//                               [--split3-min N] [--split3-from N] [--expr-from N] [--expr-not-prefix 0|1]   EstFromKnown / WSplit3 / WExpr / ExprMinCount /
//                               Split3MinCount / Split3From / ExprFrom / ExprNotPrefix
//        --glued                also the new kinds after the 0.10.2 lines: c'est s'est n'est qu'est typed bare + « é » (and « ce » /
//                               « se »), « subject clitic'word » typed glued (and « j », and without accents), each kept expression
//                               typed glued with and without accents
//        Predict.Eval <db> <heldout.txt> --glued-noise [--max N]   clean words typed in full and at 3 letters: the bars with a
//                               tile of the new kinds, and the top-1 intrusions
//        spelling: categories « glued-est », « glued-3 », « glued-expr »… (« among »): ≈ and among per category
//        0.11.0, mots exclus (any mode; plan offensive-words):
//        [--exclusions <fr.txt>|none]   the engine's list (default: exclusions\fr.txt next to the database; none = off, A/B
//                               only); prints « excluded: list N forms » and, at the end, « excluded: late drops 0 »
//        Predict.Eval <db> any --probe-exclusions [--grammar <g>] [--names <folder>] [--forms forms.tsv] [--edits]
//                               the exhaustive probe (ExclusionProbe): every excluded form typed every way; failures by form
//                               id, never a word; exit 1 on any failure
//        0.11.0, the missing « ne » (plan negation; needs --grammar):
//        Predict.Eval <db> Predict.Eval/cases-negation.json --negation --grammar <g>   curated positives (exact rewrite) and
//                               negatives (no alarm anywhere), each text typed word by word as the keyboard checks it
//        Predict.Eval <db> <heldout.txt | g-clean.jsonl> --negation --grammar <g> [--max N] [--neg-dump <file>] [--neg-offered <file>]
//                               (1) each simple negation loses its « ne »: fired / exact / wrong per negation word; (2) the same
//                               with noise (pa, jamé, veu); (3) the clean text: alarms per 1000 sentences, dumped for hand
//                               labelling (--neg-dump, appended; held-out text: keep it outside the repository); --neg-offered:
//                               every group offered, one per line (scan_dumps.py --text); [--nv-margin F] Negation.NousVousMargin
//        0.11.0, sound confusions (any mode; plan dys-sound-tolerance):
//        [--sound-pairs none|chj|chj,fv,kg,td,pb|all5|ee|uou|all7] [--w-tolerant F] [--tolerant-from N] [--tolerant-check-from N]
//                               PredictionEngine.Tolerance / WTolerant / TolerantFrom / TolerantCheckFrom (default chj, ee)
//        0.12.x, vowels in the sound key (plan sound-key-vowels): [--w-tolerant-vowel F] PredictionEngine.WTolerantVowel;
//        [--vowel-anchor]       every e-like vowel joins the others (the regression anchor: with --sound-pairs chj,ee,uou and
//                               --w-tolerant-vowel 0, the 0.12.0 results byte for byte)
//        0.13.0, « g / j (lettre) » (plan gj-letter, D44): --sound-pairs …,gj | all8; [--w-tolerant-letter F] [--gj-from N]
//                               PredictionEngine.WTolerantLetter / GjFrom; a « gj: » line (the Predict queries that looked for
//                               j- words, and those whose bar showed one) when any query did
//        Predict.Eval <db> <heldout.txt> --gj-noise [--max N]   the prefixes with an eligible g of the held-out words that
//                               start with g: GJ off vs on (the run's pairs ± gj), bars of 8 and of 3 — the bars with a j-
//                               word, the bars the gold word left, and the top-1 changes
//        0.13.0, the forgotten mute e (plan forgotten-mute-e, D46; « fam » → femme): [--mute-e 0|1] [--w-tolerant-mute-e F]
//                               PredictionEngine.ForgottenMuteE (on) / WTolerantMuteE; a « mute-e: » line (the same-sound
//                               queries that looked up forgotten-e forms, and those whose result showed a word found so) when
//                               any query did; cases: Predict.Eval/cases-mute-e.json
//        Predict.Eval <db> <heldout.txt> --mute-e-noise [--max N]   each held-out word typed letter by letter after the words
//                               before it: the prefixes with a forgotten-e form (letters that are no word), those whose key the
//                               e changes, by case (nasal m / n, c / g, s → z, plural « es »); there, the forgotten mute e off
//                               vs on, bars of 8 and of 3: a new word in the bar, the gold word pushed out, the top-1 changes
//        0.13.0, a lone final e (plan lone-final-e, limited variant, D42): [--lone-e-anchor] no finished-word reading below N
//                               and in the ≈ list (« ge » → nothing, as in 0.12), read before the load, no line printed:
//                               the 0.12 results byte for byte
//        0.13.0, elided forms below N letters (plan below-n-elided; « cè » → c'est): [--below-splits 0|1] [--below-split-max N]
//                               PredictionEngine.SameSoundOnlySplits / SameSoundOnlySplitMax (on, 3); with --min-letters-probe the
//                               probe also counts the joined forms offered and the nonsense ones (target 0) and times the below-N
//                               queries (p50 / p99); --glued --min-letters N adds the elided pairs whose glued spelling (and, for
//                               c' s' n' qu' + est, bare + « è ») has fewer than N letters: top-1 / hit@8 in the below-N bar;
//                               cases: Predict.Eval/cases-min-elided.json (min-elided, min-elided-guard)
//        0.11.2, same-sound words (any mode; « sin » → saint, sein, sain):
//        [--same-sound off|inbar|afterfirst] [--same-sound-from N] [--same-sound-first-from N] [--same-sound-floor F]
//        [--same-sound-max N]   PredictionEngine.SameSoundMode / SameSoundFrom / SameSoundFirstFrom / SameSoundFloor /
//                               SameSoundMax (0 = ⌈ExactBar / 2⌉, at most 4); cases: Predict.Eval/cases-homophones.json
//        0.13.0, same-sound words first (plan same-sound-first, D43; the default, « --same-sound first »; afterfirst = the
//                               setting off): [--sound-first-from N] [--sound-first-margin F|inf] [--sound-first-max N]
//                               PredictionEngine.SoundFirstFrom (1) / SoundFirstMargin (+∞: the block always first) /
//                               SoundFirstMax (0 = the whole bar); [--sound-first-floor F] SoundFirstFloor (2 per million:
//                               a rarer lexicon word of the block goes to the arrows; 0 = off); held-out and cases print a « block first » line (the
//                               Predict queries that asked for the block, and those where it was placed)
//        Predict.Eval <db> dys-sound/dys-sound-cases.json [--split dev|test|all]   cases and spelling cases with an "id":
//                               even = dev, odd = test (default all); spelling: per « dys-* » category with a target, ≈ recall,
//                               the target among the candidates, first in the Check order, first with the words before
//        0.11.0, words after a typed hyphen (any mode; plan hyphen-names):
//        [--no-hyphen] [--no-compound-slot] [--hyphen-max N]   PredictionEngine.HyphenCompounds / CompoundNameSlot / HyphenMax
//                               (both off = the results without them, byte for byte); cases: a context ending with a glued « - »
//                               (« je vais à Saint- ») is asked as after « head- » (PredictAfterHyphen)
//        Predict.Eval <db> <heldout.txt> --hyphen-report [--max N]   each hyphen of the text's hyphenated words: the part after
//                               it with 0–3 letters typed, compounds off → on (top-1, hit@8), all and the pronoun subset
//        0.12.0, « Proposer des mots après N lettres » (plan teacher-feedback-0.12 I2):
//        [--min-letters N]      held-out and cases: with fewer than N letters typed the bar is PredictSameSoundOnly (the
//                               words that sound exactly like the letters), with none it is empty (no next word); from N
//                               letters as without the flag (0 = off, the default: the run is the one without it)
//        [--min-letters-probe]  held-out: every word of a below-N bar must have the letters' sound key (or be the typed word),
//                               with a vowel and no dropped final /s/ unless the letters end in s / ce; [--user <mots.json>] adds personal words;
//                               the violations are counted (target 0), the first ones printed
//        cases: an optional "soundPairs" (0.12.x: the case's own pairs, --sound-pairs syntax)
//        cases: an optional "minLetters" (the case's own N) and "never" (words that must not be in its bar); an empty
//                               "intended" = the bar must be empty (Predict.Eval/cases-min-letters.json)
//        0.12.0, the « page suivante » arrow of the same-sound words (plan teacher-feedback-0.12 I6, D39):
//        Predict.Eval <db> <cases.json> --same-sound-pages [--min-letters N]   at bars of 2 / 3 / 4 / 8 words (ExactBar), each
//                               case's page 1 (the bar as before) and its next pages (≥ N: SameSoundMore of the page-1 words;
//                               below N: the rest of PredictSameSoundOnly), page size = the bar, at most 3 pages: hit@page1,
//                               hit@pages≤3, the bars with an arrow, words repeated from page 1 and excluded words (target 0)
//        Predict.Eval <db> <heldout.txt> --same-sound-pages [--max N]   SameSoundMore timed after each Predict bar of 8 (3–6
//                               letters): p50 / p99 / max, the bars with an arrow, excluded or repeated words (target 0)
//        Predict.Eval <db> <heldout.txt> --slot-report [--max N]   the compound name slot on clean words typed with 4–8 letters:
//                               fire rate, hit@8 off → on, targets displaced / brought

Console.OutputEncoding = Encoding.UTF8;
var db = args.Length > 0 ? args[0] : "Data.Build/out/prediction.sqlite";
var target = args.Length > 1 ? args[1] : "Predict.Eval/cases.json";
int Arg(string name, int def) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? int.Parse(args[i + 1]) : def; }

// 0.13.0 (plan lone-final-e): the regression anchor is process-wide and read by the load; no line is printed for it, so an
// anchor run's output can be compared with the 0.12 binary's byte for byte
if (args.Contains("--lone-e-anchor")) PhoneticKey.LoneEAnchor = true;
using var engine = PredictionEngine.Load(db);
Console.WriteLine(engine.UnlistedCount > 0 ? $"spelling reference: {engine.UnlistedCount} unlisted" : "spelling reference: absent");
if (args.Contains("--no4gram")) engine.UseFourgrams = false;
{ int bi = Array.IndexOf(args, "--elision-boost"); if (bi >= 0 && bi + 1 < args.Length) engine.ElisionBoost = double.Parse(args[bi + 1], System.Globalization.CultureInfo.InvariantCulture); }
{ int ui = Array.IndexOf(args, "--elision-uni"); if (ui >= 0 && ui + 1 < args.Length) engine.ElisionUnigram = double.Parse(args[ui + 1], System.Globalization.CultureInfo.InvariantCulture); }
double ArgD(string name, double def) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? double.Parse(args[i + 1], System.Globalization.CultureInfo.InvariantCulture) : def; }
string? ArgS(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
engine.WUser = ArgD("--w-user", engine.WUser);
engine.WSpelling = ArgD("--w-spelling", engine.WSpelling);
engine.UserUnigram = ArgD("--user-unigram", engine.UserUnigram);
engine.UserBonusFrom = Arg("--user-from", engine.UserBonusFrom);
engine.NameLowercaseShare = ArgD("--name-lower", engine.NameLowercaseShare);
engine.NameCapitalLift = ArgD("--name-capital", engine.NameCapitalLift);
engine.NameCapitalBonus = ArgD("--name-capital-bonus", engine.NameCapitalBonus);
bool oovTyped = args.Contains("--oov-typed");
bool oldStarts = args.Contains("--old-starts");   // held-out --keep-case: sentence starts after . ! ? … only (0.8.2)
bool keepCase = args.Contains("--keep-case");   // held-out: type each word as written (capitals), sentence starts known
double lastStart = 0;   // sentence-start words (capital typed) kept top-1, from the last PersonalScores
if (ArgS("--user") is { } userPath)
{
    var sw0 = Stopwatch.StartNew();
    engine.User = LoadUser(userPath);
    Console.WriteLine(FormattableString.Invariant($"personal words: {engine.User.Count} forms + {engine.User.FixCount} spelling pairs from {Path.GetFileName(userPath)} (built in {sw0.Elapsed.TotalMilliseconds:0.0} ms); WUser={engine.WUser} WSpelling={engine.WSpelling} UserUnigram={engine.UserUnigram}"));
}
if (ArgS("--names") is { } namesPath)
{
    // plan 10C: the « Noms propres » pack (noms.json or its folder) as the engine's names layer
    long m0 = GC.GetTotalMemory(true);
    var sw0 = Stopwatch.StartNew();
    _ = engine.MostFrequent300;   // computed by the engine anyway: not the pack's memory
    m0 = GC.GetTotalMemory(true);
    // in a method of its own: the parsed document dies with its frame (the app keeps only the lexicon and the picture map)
    var (nl, title, edition) = LoadNames(namesPath, engine, ArgD("--name-cap", 5.0));
    engine.Names = nl;
    double ms = sw0.Elapsed.TotalMilliseconds;
    long m1 = GC.GetTotalMemory(true);
    if (args.Contains("--names-twice"))
    {
        // a second, warm load: the first one also pays for one-time statics (JSON, regex, code); this delta is the layer
        long w0 = GC.GetTotalMemory(true);
        var again = LoadNames(namesPath, engine, ArgD("--name-cap", 5.0));
        long w1 = GC.GetTotalMemory(true);
        Console.WriteLine(FormattableString.Invariant($"names layer alone (second load): +{(w1 - w0) / 1048576.0:0.0} MB ({again.Item1.Count} forms)"));
        GC.KeepAlive(again.Item1);
    }
    engine.NamesFrom = Arg("--names-from", engine.NamesFrom);
    engine.NamesRecognisedFrom = Arg("--names-rare-from", engine.NamesRecognisedFrom);
    engine.NamesRecognisedFloor = ArgD("--names-rare-floor", engine.NamesRecognisedFloor);
    Console.WriteLine(FormattableString.Invariant($"names pack: « {title} » edition {edition}: {nl.NameCount} names -> {nl.Count} forms, loaded in {ms:0} ms, managed memory +{(m1 - m0) / 1048576.0:0.0} MB"));
    Console.WriteLine(FormattableString.Invariant($"names recognised without a capital: from {engine.NamesRecognisedFrom} letters, rang >= {engine.NamesRecognisedFloor}"));
}
GrammarLexicon? grammar = null;
if (ArgS("--grammar") is { } grammarPath)
{
    // plan 11: the morphology table; engine.Grammar stays Empty with --no-grammar-rank (in 10D-0 nothing scores with it)
    grammar = PredictEval.GrammarEval.Load(grammarPath, engine, args.Contains("--grammar-from-morph"));
    if (!args.Contains("--no-grammar-rank")) engine.Grammar = grammar;
    // plan 11 (10D-1): the agreement weights (defaults = the engine's, chosen by --sweep-grammar)
    engine.WNominal = ArgD("--w-nominal", engine.WNominal);
    engine.WVerbal = ArgD("--w-verbal", engine.WVerbal);
    engine.WNounSubj = ArgD("--w-noun-subj", engine.WNounSubj);
    engine.InjectGap = ArgD("--inject-gap", engine.InjectGap);
    engine.AgreeBonus = ArgD("--agree-bonus", engine.AgreeBonus);
    engine.InjectSources = Arg("--inject-sources", engine.InjectSources);
    engine.InjectPerSource = Arg("--inject-per-source", engine.InjectPerSource);
    if (ArgS("--par-inf") is { } par) engine.ParInfinitive = par != "0";
    if (ArgS("--wide") is { } wide) engine.WideDisfavour = wide != "0";
    if (args.Contains("--grammar-off")) engine.GrammarOn = false;
    Console.WriteLine(args.Contains("--no-grammar-rank") ? "grammar rank: off (--no-grammar-rank, the 0.8.3 baseline)"
        : FormattableString.Invariant($"grammar rank: {(engine.GrammarOn ? "on" : "off (--grammar-off)")}; WNominal={engine.WNominal} WVerbal={engine.WVerbal} WNounSubj={engine.WNounSubj} InjectGap={engine.InjectGap} AgreeBonus={engine.AgreeBonus} wide={(engine.WideDisfavour ? 1 : 0)} sources={engine.InjectSources}x{engine.InjectPerSource} par={(engine.ParInfinitive ? 1 : 0)}"));
}
// 0.11.0 (plan offensive-words A4): the « mots exclus » — by default the engine's own (exclusions next to the database),
// « --exclusions none » for an A/B run without them, or another file; with --grammar, expanded as the app does once the
// grammar is in. Counts only, never a word.
if (ArgS("--exclusions") is { } exclArg)
    engine.Excluded = exclArg == "none" ? ExcludedWords.Empty : ExcludedWords.FromFile(exclArg, engine);
if (ArgS("--grammar") is { } exclGrammar && !engine.Excluded.IsEmpty) engine.Excluded = engine.Excluded.WithGrammar(exclGrammar, engine);
Console.WriteLine(engine.Excluded.IsEmpty ? "excluded: none" + (engine.ExclusionsProblem is { } xpb ? " (" + xpb + ")" : "")
                                          : $"excluded: list {engine.Excluded.Count} forms ({engine.Excluded.Describe()})");
// 0.10.2: the exact typed word rule (plan exact-typed-word); its line is printed only when a flag changes it, so the default
// run's output is as before
var exactDefault = (engine.ExactTyped, engine.ExactMargin, engine.ExactBar);
if (ArgS("--exact") is { } exactMode)
    engine.ExactTyped = exactMode switch
    {
        "off" => ExactTypedMode.Off, "present" => ExactTypedMode.Present, "first" => ExactTypedMode.First,
        _ => throw new ArgumentException("--exact off|present|first: " + exactMode),
    };
engine.ExactMargin = ArgD("--exact-margin", engine.ExactMargin);
engine.ExactBar = Arg("--exact-bar", engine.ExactBar);
bool exactReport = args.Contains("--exact-report");
if (args.Contains("--exact") || (engine.ExactTyped, engine.ExactMargin, engine.ExactBar) != exactDefault)
    Console.WriteLine(FormattableString.Invariant($"exact typed word: {engine.ExactTyped}, margin {engine.ExactMargin}, bar {engine.ExactBar}"));
// 0.10.2: glued words (plan glued-words.md); the line is printed only when a flag is given, so the default run's output is as before
if (args.Contains("--splits")) engine.Splits = true;
if (args.Contains("--no-splits")) engine.Splits = false;
engine.WSplit = ArgD("--w-split", engine.WSplit);
if (ArgS("--split-known") is { } splitKnown) engine.SplitKnown = splitKnown != "0";
engine.SplitMinCount = Arg("--split-min", engine.SplitMinCount);
if (args.Contains("--splits") || args.Contains("--no-splits") || args.Contains("--w-split") || args.Contains("--split-known") || args.Contains("--split-min"))
    Console.WriteLine(FormattableString.Invariant($"glued words: splits {(engine.Splits ? "on" : "off")}, WSplit {engine.WSplit}, SplitMax {engine.SplitMax}, from {engine.SplitFrom}, known {engine.SplitKnown}, min count {engine.SplitMinCount}"));
// 0.11.0: glued words follow-up (plan glued-words-followup.md); the line is printed only when a flag is given, so the default
// run's output is as before
if (args.Contains("--est")) engine.EstSplits = true;
if (args.Contains("--no-est")) engine.EstSplits = false;
if (args.Contains("--split3")) engine.Split3 = true;
if (args.Contains("--no-split3")) engine.Split3 = false;
if (args.Contains("--expr")) engine.Expressions = true;
if (args.Contains("--no-expr")) engine.Expressions = false;
if (args.Contains("--expr-b2")) engine.ExprB2 = true;
if (args.Contains("--no-expr-b2")) engine.ExprB2 = false;
if (ArgS("--est-known") is { } estKnown) engine.EstFromKnown = estKnown != "0";
if (ArgS("--mute-prefix") is { } mutePrefix) engine.MuteEPrefix = mutePrefix != "0";
engine.WSplit3 = ArgD("--w-split3", engine.WSplit3);
engine.WExpr = ArgD("--w-expr", engine.WExpr);
engine.ExprMinCount = Arg("--expr-min", engine.ExprMinCount);
engine.Split3MinCount = Arg("--split3-min", engine.Split3MinCount);
engine.Split3From = Arg("--split3-from", engine.Split3From);
engine.ExprFrom = Arg("--expr-from", engine.ExprFrom);
if (ArgS("--expr-not-prefix") is { } enp) engine.ExprNotPrefix = enp != "0";
if (new[] { "--est", "--no-est", "--split3", "--no-split3", "--expr", "--no-expr", "--expr-b2", "--no-expr-b2", "--est-known", "--mute-prefix", "--w-split3", "--w-expr",
            "--expr-min", "--split3-min", "--split3-from", "--expr-from", "--expr-not-prefix" }.Any(args.Contains))
    Console.WriteLine(FormattableString.Invariant($"glued words follow-up: est {(engine.EstSplits ? "on" : "off")} (from known {engine.EstFromKnown}, mute-e prefix {engine.MuteEPrefix}), three words {(engine.Split3 ? "on" : "off")} (WSplit3 {engine.WSplit3}, from {engine.Split3From}, min {engine.Split3MinCount}), expressions {(engine.Expressions ? "on" : "off")} (WExpr {engine.WExpr}, from {engine.ExprFrom}, not a word start {engine.ExprNotPrefix}, min {engine.ExprMinCount}, B2 {engine.ExprB2})"));
// 0.11.0: sound confusions (plan dys-sound-tolerance); the line is printed only when a flag is given, so the default run's
// output is as before
if (ArgS("--sound-pairs") is { } soundPairs) engine.Tolerance = SoundPairsInfo.Parse(soundPairs);
if (ArgS("--w-tolerant-vowel") is { } wtv) engine.WTolerantVowel = double.Parse(wtv, System.Globalization.CultureInfo.InvariantCulture);
if (args.Contains("--vowel-anchor")) engine.VowelAnchor = true;
engine.WTolerant = ArgD("--w-tolerant", engine.WTolerant);
engine.TolerantFrom = Arg("--tolerant-from", engine.TolerantFrom);
engine.TolerantCheckFrom = Arg("--tolerant-check-from", engine.TolerantCheckFrom);
// 0.13.0 (plan gj-letter, D44): « g / j (lettre) »'s penalty and its first letter
engine.WTolerantLetter = ArgD("--w-tolerant-letter", engine.WTolerantLetter);
engine.GjFrom = Arg("--gj-from", engine.GjFrom);
if (args.Contains("--sound-pairs") || args.Contains("--w-tolerant") || args.Contains("--tolerant-from") || args.Contains("--tolerant-check-from")
    || args.Contains("--w-tolerant-vowel") || args.Contains("--vowel-anchor") || args.Contains("--w-tolerant-letter") || args.Contains("--gj-from"))
    Console.WriteLine(FormattableString.Invariant($"sound pairs: {SoundPairsInfo.Describe(engine.Tolerance)}, WTolerant {engine.WTolerant}, WTolerantVowel {engine.WTolerantVowel}{(engine.VowelAnchor ? " (vowel anchor)" : "")}, from {engine.TolerantFrom}, check from {engine.TolerantCheckFrom}, max swaps {engine.TolerantMaxSwaps}")
                      + ((engine.Tolerance & SoundPairs.GJ) != 0 || args.Contains("--w-tolerant-letter") || args.Contains("--gj-from")
                          ? FormattableString.Invariant($", WTolerantLetter {engine.WTolerantLetter}, gj from {engine.GjFrom}") : ""));
// 0.11.2: same-sound words; the line is printed only when a flag is given, so the default run's output is as before
if (ArgS("--same-sound") is { } sameSound) engine.SameSoundMode = ParseSameSound(sameSound);
engine.SameSoundFrom = Arg("--same-sound-from", engine.SameSoundFrom);
engine.SameSoundFirstFrom = Arg("--same-sound-first-from", engine.SameSoundFirstFrom);
engine.SameSoundFloor = ArgD("--same-sound-floor", engine.SameSoundFloor);
engine.SameSoundMax = Arg("--same-sound-max", engine.SameSoundMax);
// 0.13.0 (plan same-sound-first, D43): the block first (the default) — from N letters, its margin, its page-1 cap
engine.SoundFirstFrom = Arg("--sound-first-from", engine.SoundFirstFrom);
if (ArgS("--sound-first-margin") is { } sfm)
    engine.SoundFirstMargin = sfm == "inf" ? double.PositiveInfinity : double.Parse(sfm, System.Globalization.CultureInfo.InvariantCulture);
engine.SoundFirstMax = Arg("--sound-first-max", engine.SoundFirstMax);
engine.SoundFirstFloor = ArgD("--sound-first-floor", engine.SoundFirstFloor);
if (new[] { "--same-sound", "--same-sound-from", "--same-sound-first-from", "--same-sound-floor", "--same-sound-max",
            "--sound-first-from", "--sound-first-margin", "--sound-first-max", "--sound-first-floor" }.Any(args.Contains))
    Console.WriteLine(FormattableString.Invariant($"same-sound words: {engine.SameSoundMode}, from {engine.SameSoundFrom}, first from {engine.SameSoundFirstFrom}, floor {engine.SameSoundFloor} per million, max {engine.SameSoundMax}")
                      + (engine.SameSoundMode == SameSoundPlacement.First
                          ? FormattableString.Invariant($"; block first from {engine.SoundFirstFrom}, margin {engine.SoundFirstMargin}, page-1 max {engine.SoundFirstMax}, page-1 floor {engine.SoundFirstFloor}") : ""));
static SameSoundPlacement ParseSameSound(string s) => s switch
{
    "off" => SameSoundPlacement.Off, "inbar" => SameSoundPlacement.InBar, "afterfirst" => SameSoundPlacement.AfterFirst,
    "first" => SameSoundPlacement.First,
    _ => throw new ArgumentException("--same-sound off|inbar|afterfirst|first: " + s),
};
// 0.13.0 (plan below-n-elided): the elided forms of the finished-word same-sound group (« cè » → c'est); the line only with
// a flag, so the default run's output is as before
if (ArgS("--below-splits") is { } bsp) engine.SameSoundOnlySplits = bsp != "0";
engine.SameSoundOnlySplitMax = Arg("--below-split-max", engine.SameSoundOnlySplitMax);
if (args.Contains("--below-splits") || args.Contains("--below-split-max"))
    Console.WriteLine($"below-N elided forms: {(engine.SameSoundOnlySplits ? "on" : "off")}, max {engine.SameSoundOnlySplitMax}");
// 0.13.0 (plan forgotten-mute-e, D46): the forgotten mute e; the line only with a flag, so the default run's output is as before
if (ArgS("--mute-e") is { } mute) engine.ForgottenMuteE = mute != "0";
engine.WTolerantMuteE = ArgD("--w-tolerant-mute-e", engine.WTolerantMuteE);
if (args.Contains("--mute-e") || args.Contains("--w-tolerant-mute-e"))
    Console.WriteLine(FormattableString.Invariant($"forgotten mute e: {(engine.ForgottenMuteE ? "on" : "off")}, WTolerantMuteE {engine.WTolerantMuteE}, ≈ slots {engine.MuteECheckSlots}"));
// 0.11.0 (plan hyphen-names): the compounds after a typed hyphen and the compound name slot; the line only with a flag
if (args.Contains("--no-hyphen")) engine.HyphenCompounds = false;
if (args.Contains("--no-compound-slot")) engine.CompoundNameSlot = false;
engine.HyphenMax = Arg("--hyphen-max", engine.HyphenMax);
if (args.Contains("--no-hyphen") || args.Contains("--no-compound-slot") || args.Contains("--hyphen-max"))
    Console.WriteLine($"hyphen compounds {(engine.HyphenCompounds ? "on" : "off")} (max {engine.HyphenMax}), compound name slot {(engine.CompoundNameSlot ? "on" : "off")}");
Console.WriteLine(FormattableString.Invariant($"loaded {engine.Count} words; context={engine.HasContext}; 4-grams={engine.UseFourgrams}; elision boost={engine.ElisionBoost}; elision unigram={engine.ElisionUnigram}\n"));

GrammarLexicon NeedGrammar() => grammar ?? throw new ArgumentException("this mode needs --grammar <grammar.sqlite>");
if (args.Contains("--probe-exclusions"))
    Environment.ExitCode = PredictEval.ExclusionProbe.Run(engine, db, ArgS("--forms") ?? "Data.Build/exclusions/forms.tsv", args.Contains("--edits"));
else if (args.Contains("--same-sound-pages")) RunSameSoundPages(engine, target);
else if (args.Contains("--grammar-predict"))
{
    if (target.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase)) PredictEval.GrammarEval.RunJsonl(engine, target, ArgS("--json"));
    else PredictEval.GrammarEval.RunCases(engine, target, ArgS("--split") ?? "all", ArgS("--json"));
}
else if (args.Contains("--siblings"))
    PredictEval.GrammarEval.RunSiblings(engine, NeedGrammar(), target, Arg("--max", 20000), Arg("--skip", 0), true, ArgS("--json"),
                                        PredictEval.GrammarEval.ReadPhon(db));
else if (args.Contains("--grammar-load-compare")) PredictEval.GrammarEval.CompareLoads(ArgS("--grammar")!, engine, Arg("--rounds", 3));
else if (args.Contains("--sweep-grammar"))
    PredictEval.GrammarEval.RunSweep(engine, NeedGrammar(), target, (ArgS("--heldout") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries));
else if (args.Contains("--negation"))
{
    NeedGrammar();
    if (ArgS("--nv-margin") is { } nvm) Negation.NousVousMargin = double.Parse(nvm, System.Globalization.CultureInfo.InvariantCulture);
    if (target.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) PredictEval.NegationEval.RunCases(engine, target);
    else PredictEval.NegationEval.RunHeldout(engine, target, Arg("--max", 2000), ArgS("--neg-dump"), ArgS("--neg-offered"));
}
else if (args.Contains("--spelling")) RunSpelling(engine, target);
else if (args.Contains("--lesson-set"))
{
    if (args.Contains("--sweep-user")) RunSweepUser(engine, target, ArgS("--cases"));
    else RunLessonSet(engine, target, true);
}
else if (target.EndsWith(".txt"))
{
    if (args.Contains("--hyphen-report")) RunHyphenReport(engine, target, Arg("--max", 2000));
    else if (args.Contains("--slot-report")) RunSlotReport(engine, target, Arg("--max", 2000));
    else if (args.Contains("--glued")) RunGlued(engine, target, Arg("--max", 2000));
    else if (args.Contains("--glued-noise")) RunGluedNoise(engine, target, Arg("--max", 2000));
    else if (args.Contains("--gj-noise")) RunGjNoise(engine, target, Arg("--max", 2000));
    else if (args.Contains("--mute-e-noise")) RunMuteENoise(engine, target, Arg("--max", 2000));
    else if (args.Contains("--sweep")) RunSweep(engine, target, Arg("--max", 15000), Arg("--n", 6000));
    else RunHeldout(engine, target, Arg("--max", 20000));
}
else RunCases(engine, target);
// 0.11.0: the words a source let through and the safety net dropped (must be 0)
if (!engine.Excluded.IsEmpty) Console.WriteLine($"excluded: late drops {engine.ExcludedLate}");
// 0.13.0 (plan same-sound-first): how often Predict put the same-sound block first (only in First mode, so that an
// « --same-sound afterfirst » run's output is HEAD's)
if (engine.SameSoundMode == SameSoundPlacement.First && engine.SoundFirstCount is var (sfa, sfp) && sfa > 0)
    Console.WriteLine(FormattableString.Invariant($"block first: {sfp} of {sfa} Predict queries that asked for it = {sfp / (double)sfa:0.0000}"));
// 0.13.0 (plan gj-letter, D44): the queries that looked for j- words (only when one did: the output is otherwise as before)
if (engine.GjCount is var (gja, gjs) && gja > 0)
    Console.WriteLine(FormattableString.Invariant($"gj: {gja} Predict queries looked for j- words, {gjs} bars showed one = {gjs / (double)gja:0.0000}"));
// 0.13.0 (plan forgotten-mute-e, D46): the same-sound queries that looked up forgotten-e forms (only when one did and the
// switch is on: a « --mute-e 0 » run's output is HEAD's)
if (engine.ForgottenMuteE && engine.MuteECount is var (mea, mes) && mea > 0)
    Console.WriteLine(FormattableString.Invariant($"mute-e: {mea} same-sound queries looked up forgotten-e forms, {mes} showed a word found so = {mes / (double)mea:0.0000}"));
// 0.11.0 (plan hyphen-names): the bars the compound name slot changed (only when it did: the output is otherwise as before)
if (engine.CompoundSlotFired > 0) Console.WriteLine($"compound name slot: {engine.CompoundSlotFired} bars");

// ------------------------------------------------------------------ 0.12.0: the « page suivante » arrow (plan teacher-feedback-0.12 I6)
// cases: each case's page 1 and next pages at ExactBar 2 / 3 / 4 / 8, as the keyboard pages them (no trimming); held-out:
// SameSoundMore timed after each bar of 8
void RunSameSoundPages(PredictionEngine eng, string path)
{
    const int MaxPages = 3;
    int keepBar = eng.ExactBar;
    var excl = eng.Excluded;
    if (path.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
    {
        var tok = new Regex("[a-zà-ÿœ]+", RegexOptions.Compiled);
        int max = Arg("--max", 2000);
        eng.ExactBar = 8;
        var times = new List<double>();
        long words = 0, arrows = 0, bad = 0;
        foreach (var line in File.ReadLines(path))
        {
            var toks = Tokens(tok, line);
            for (int j = 1; j < toks.Count && words < max; j++)
            {
                var tgt = toks[j];
                if (tgt.Length < 3 || !eng.Knows(tgt)) continue;
                var ctx = toks.GetRange(0, j);
                words++;
                for (int p = 3; p <= Math.Min(6, tgt.Length); p++)
                {
                    var pre = tgt[..p];
                    var page1 = Elision.Apply(eng.Predict(pre, ctx, 8)).Take(8).Select(x => x.Word).ToList();
                    long t0 = Stopwatch.GetTimestamp();
                    var more = eng.SameSoundMore(pre, ctx, page1, false);
                    times.Add((Stopwatch.GetTimestamp() - t0) * 1e6 / Stopwatch.Frequency);
                    if (more.Count > 0) arrows++;
                    foreach (var m in more) if (excl.IsExcluded(m.Word) || page1.Contains(m.Word, StringComparer.OrdinalIgnoreCase)) bad++;
                }
            }
            if (words >= max) break;
        }
        eng.ExactBar = keepBar;
        times.Sort();
        double Q(double q) => times.Count == 0 ? 0 : times[Math.Min(times.Count - 1, (int)(q * times.Count))];
        Console.WriteLine(FormattableString.Invariant(
            $"same-sound pages (held-out): {words} words, {times.Count} bars (3–6 letters, bar of 8); arrow on {arrows} = {arrows / (double)Math.Max(1, times.Count):0.0000}; excluded or repeated words {bad} (target 0)"));
        Console.WriteLine(FormattableString.Invariant($"  SameSoundMore: p50 {Q(0.5):0.0} µs, p99 {Q(0.99):0.0} µs, max {(times.Count > 0 ? times[^1] : 0):0.0} µs (target p99 ≤ 50 µs)"));
        return;
    }
    var cases = JsonSerializer.Deserialize<List<Case>>(File.ReadAllText(path), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
    int minAll = Arg("--min-letters", 0);
    Console.WriteLine($"same-sound pages: {cases.Count} cases, --min-letters {minAll} (or the case's own), at most {MaxPages} pages\n");
    Console.WriteLine($"{"bar",4} {"paged",6} {"hit@page1",10} {"hit@pages≤3",12} {"arrows",7} {"repeated",9} {"excluded",9}");
    foreach (var bar in new[] { 2, 3, 4, 8 })
    {
        eng.ExactBar = bar;
        int n = 0, h1 = 0, h3 = 0, arrows = 0, rep = 0, ex = 0;
        var gained = new List<string>();
        foreach (var c in cases)
        {
            var typed = (c.Typed ?? "").Trim();
            if (typed.Length == 0 || c.Intended.Length == 0 || HyphenOf(c.Context) is not null) continue;   // never paged
            var ctxArr = c.Context is null ? null : new[] { c.Context };
            bool start = AtStart(c.Context);
            int minN = c.MinLetters ?? minAll;
            List<string> page1, rest;
            if (minN > 0 && typed.Length < minN)
            {
                // below N: the same-sound list itself, cut into pages (the keyboard asks for k + 12)
                var all = Elision.Apply(eng.PredictSameSoundOnly(typed, ctxArr, bar + 3 + 12, start)).Select(x => x.Word).ToList();
                page1 = all.Take(bar).ToList();
                rest = all.Skip(bar).ToList();
            }
            else
            {
                page1 = Elision.Apply(eng.Predict(typed, ctxArr, bar + 3, start)).Take(bar).Select(x => x.Word).ToList();
                rest = Elision.Apply(eng.SameSoundMore(typed, ctxArr, page1, start)).Select(x => x.Word).ToList();
            }
            rest = rest.Take((MaxPages - 1) * bar).ToList();
            n++;
            if (rest.Count > 0) arrows++;
            foreach (var w in rest)
            {
                if (page1.Contains(w, StringComparer.OrdinalIgnoreCase)) rep++;
                if (excl.IsExcluded(w)) ex++;
            }
            bool in1 = page1.Any(w => Eq(w, c.Intended)), in3 = in1 || rest.Any(w => Eq(w, c.Intended));
            if (in1) h1++;
            if (in3) h3++;
            if (!in1 && in3 && gained.Count < 12) gained.Add($"{c.Context} {typed} → {c.Intended}");
        }
        Console.WriteLine(FormattableString.Invariant($"{bar,4} {n,6} {h1 / (double)Math.Max(1, n),10:0.00} {h3 / (double)Math.Max(1, n),12:0.00} {arrows,7} {rep,9} {ex,9}"));
        foreach (var gl in gained) Console.WriteLine($"       page ≥ 2: {gl.Trim()}");
    }
    eng.ExactBar = keepBar;
}

// ------------------------------------------------------------------ 0.11.0: words after a typed hyphen (plan hyphen-names)
// --slot-report: the compound name slot on clean held-out words (lower case, lexicon words of 4 letters or more, the line's
// words before them as the context), typed with 4 to 8 letters, bars of 8 with the slot off then on: how often it fires,
// hit@8 off → on, the targets it pushed out of the 8 (displaced) and the targets it brought (the name itself). --max words.
void RunSlotReport(PredictionEngine eng, string path, int max)
{
    var tok = new Regex("[a-zà-ÿœ]+", RegexOptions.Compiled);
    long words = 0, queries = 0, fired = 0, hitOff = 0, hitOn = 0, displaced = 0, brought = 0;
    bool keep = eng.CompoundNameSlot;
    var sw = Stopwatch.StartNew();
    try
    {
        foreach (var line in File.ReadLines(path))
        {
            var toks = Tokens(tok, line);
            for (int j = 1; j < toks.Count; j++)
            {
                var tgt = toks[j];
                if (tgt.Length < 4 || !eng.Knows(tgt)) continue;
                var ctx = toks.GetRange(0, j);
                for (int p = 4; p <= Math.Min(8, tgt.Length); p++)
                {
                    eng.CompoundNameSlot = false;
                    var off = eng.Predict(tgt[..p], ctx, 8);
                    eng.CompoundNameSlot = true;
                    var on = eng.Predict(tgt[..p], ctx, 8);
                    queries++;
                    if (!off.Select(x => x.Word).SequenceEqual(on.Select(x => x.Word))) fired++;
                    int r0 = RankOf(off, tgt), r1 = RankOf(on, tgt);
                    if (r0 > 0) hitOff++;
                    if (r1 > 0) hitOn++;
                    if (r0 > 0 && r1 == 0) displaced++;
                    if (r0 == 0 && r1 > 0) brought++;
                }
                if (++words >= max) goto done;
            }
        }
    }
    finally { eng.CompoundNameSlot = keep; }
done:
    sw.Stop();
    double q = Math.Max(1, queries);
    Console.WriteLine($"slot report: {words} words, {queries} bars (4–8 letters), {sw.ElapsedMilliseconds} ms");
    Console.WriteLine(FormattableString.Invariant(
        $"  fired {fired} = {fired / q:0.0000}; hit@8 off {hitOff / q:0.0000} → on {hitOn / q:0.0000}; targets displaced {displaced}, brought {brought}"));
}

// --hyphen-report: each hyphenated word of the held-out text (« peut-être », « dis-moi », « a-t-il », « saint-nicolas », lower
// case), at each of its hyphens: the head before it (the words before it as its context, a line start = neutral) and the part
// after it typed with 0–3 letters, asked as the keyboard asks (PredictAfterHyphen, 8 tiles as Elision.Apply shows them after a
// hyphen), with the compounds off then on. Right = a tile writing the part (« moi »), the head and the part (« peut-être »),
// or the whole word (« saint-pierre-et-miquelon »), any case. Per letters typed: n, top-1, hit@8, off → on; the same for the
// pronoun subset (the part is a subject / object pronoun of an inversion or an imperative: « dis-moi », « a-t-il »). --max
// positions.
void RunHyphenReport(PredictionEngine eng, string path, int max)
{
    var tok = new Regex("[a-zà-ÿœ]+", RegexOptions.Compiled);
    var rx = new Regex(@"(?<![a-zà-ÿœ'’\-])[a-zà-ÿœ]+(?:-[a-zà-ÿœ]+)+(?![a-zà-ÿœ\-])", RegexOptions.Compiled);
    var pron = new HashSet<string>(StringComparer.Ordinal) { "je", "tu", "il", "elle", "on", "nous", "vous", "ils", "elles", "moi", "toi",
                                                              "le", "la", "les", "lui", "leur", "y", "en", "t", "ce" };
    // [subset 0 all / 1 pronouns, letters 0..3, off 0 / on 1, (n, top1, hit8)]
    var st = new long[2, 4, 2, 3];
    long positions = 0, withCompound = 0;
    bool keep = eng.HyphenCompounds, lost = args.Contains("--hyphen-lost");
    var sw = Stopwatch.StartNew();
    try
    {
        foreach (var line in File.ReadLines(path))
        {
            var low = line.ToLowerInvariant();
            foreach (Match m in rx.Matches(low))
            {
                var parts = m.Value.Split('-');
                var before = Tokens(tok, low[..m.Index]);
                for (int i = 1; i < parts.Length; i++)
                {
                    var head = string.Join("-", parts, 0, i);
                    var part = parts[i];
                    var whole = m.Value;
                    var headPart = head + "-" + part;
                    var ctx = new List<string>(before);
                    for (int j = 0; j < i; j++) ctx.Add(TokenFold.Fold(parts[j]));
                    bool neutral = before.Count == 0;
                    bool isPron = pron.Contains(part);
                    bool any = false;
                    for (int p = 0; p <= Math.Min(3, part.Length); p++)
                    {
                        int offRank = 0;
                        for (int on = 0; on < 2; on++)
                        {
                            eng.HyphenCompounds = on == 1;
                            var s = Elision.Apply(eng.PredictAfterHyphen(head, part[..p], ctx, 8, false, neutral), afterHyphen: true);
                            int r = 0;
                            for (int q = 0; q < Math.Min(8, s.Count); q++)
                                if (Eq(s[q].Word, part) || Eq(s[q].Word, headPart) || Eq(s[q].Word, whole)) { r = q + 1; break; }
                            if (on == 1 && p == 0) any = s.Any(x => x.Word.StartsWith(head + "-", StringComparison.OrdinalIgnoreCase));
                            for (int sub = 0; sub < (isPron ? 2 : 1); sub++)
                            {
                                st[sub, p, on, 0]++;
                                if (r == 1) st[sub, p, on, 1]++;
                                if (r > 0) st[sub, p, on, 2]++;
                            }
                            // --hyphen-lost: the positions the compounds pushed out of the 8 (to look at; held-out text stays
                            // outside the repository)
                            if (on == 0) offRank = r;
                            else if (lost && offRank > 0 && r == 0)
                                Console.WriteLine($"  lost p={p} {head}-[{part}] (off #{offRank}) | {string.Join(", ", s.Take(8).Select(x => x.Word))}");
                        }
                    }
                    if (any) withCompound++;
                    if (++positions >= max) goto done;
                }
            }
        }
    }
    finally { eng.HyphenCompounds = keep; }
done:
    sw.Stop();
    Console.WriteLine($"hyphen positions: {positions} (from {Path.GetFileName(path)}), a compound tile after the bare hyphen in {withCompound}; {sw.ElapsedMilliseconds} ms\n");
    Console.WriteLine($"{"subset",-9} {"letters",7} {"n",6} {"top1 off",9} {"top1 on",8} {"hit@8 off",10} {"hit@8 on",9} {"Δ hit@8",8}");
    for (int sub = 0; sub < 2; sub++)
        for (int p = 0; p < 4; p++)
        {
            long n0 = st[sub, p, 0, 0];
            if (n0 == 0) continue;
            double t0 = st[sub, p, 0, 1] / (double)n0, t1 = st[sub, p, 1, 1] / (double)n0, h0 = st[sub, p, 0, 2] / (double)n0, h1 = st[sub, p, 1, 2] / (double)n0;
            Console.WriteLine(FormattableString.Invariant(
                $"{(sub == 0 ? "all" : "pronouns"),-9} {p,7} {n0,6} {t0,9:0.000} {t1,8:0.000} {h0,10:0.000} {h1,9:0.000} {100 * (h1 - h0),+7:+0.0;-0.0;0.0}pt"));
        }
}

[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
static (NamesLexicon, string, string) LoadNames(string path, PredictionEngine eng, double cap)
{
    var (nl, nd) = NamesLexicon.Load(path, eng, cap);
    return (nl, nd.Titre, nd.Edition ?? "?");
}

// ------------------------------------------------------------------ plan 10A: personal words
// a word-list fixture in the app's mots.json format: { listes: [ { active, mots: [ { w } ] } ], fautes: [ { ecrit, mot } ] }
static UserLexicon LoadUser(string path)
{
    var root = JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? throw new InvalidDataException("not a JSON object: " + path);
    var words = new List<UserWord>();
    foreach (var l in root["listes"] as JsonArray ?? new JsonArray())
    {
        if (l is not JsonObject lo || (lo["active"] is JsonValue av && av.TryGetValue<bool>(out var on) && !on)) continue;
        foreach (var m in lo["mots"] as JsonArray ?? new JsonArray())
            if (m?["w"] is JsonValue wv && wv.TryGetValue<string>(out var w)) words.Add(new UserWord(w));
    }
    var fixes = new List<SpellingFix>();
    foreach (var f in root["fautes"] as JsonArray ?? new JsonArray())
        if (f?["ecrit"] is JsonValue ev && ev.TryGetValue<string>(out var e) && f["mot"] is JsonValue mv && mv.TryGetValue<string>(out var m))
            fixes.Add(new SpellingFix(e, m));
    return UserLexicon.Build(words, fixes);
}

// the lesson-domain set (built by Data.Build/build_lesson_set.py into <work>): per topic, the lesson half gives the list
// (LessonExtractor, ticked words only), KSS --oov-typed on the test half without vs with that list
(long baseUsed, long withUsed, long len) RunLessonSet(PredictionEngine eng, string dir, bool print, Func<int, bool>? topicFilter = null)
{
    var topics = Directory.GetFiles(dir, "*.lesson.txt").OrderBy(f => f, StringComparer.Ordinal).ToList();
    long bU = 0, wU = 0, L = 0; int listWords = 0, used = 0;
    var keep = eng.User;
    if (print) Console.WriteLine($"{"topic",-22} {"list",5} {"words",6} {"KSS without",12} {"KSS with",9} {"gain",7}");
    for (int t = 0; t < topics.Count; t++)
    {
        if (topicFilter != null && !topicFilter(t)) continue;
        var name = Path.GetFileName(topics[t])[..^".lesson.txt".Length];
        var test = Path.Combine(dir, name + ".test.txt");
        if (!File.Exists(test)) continue;
        eng.User = UserLexicon.Empty;
        var list = LessonExtractor.Extract(File.ReadAllText(topics[t]), w => eng.Knows(w), eng.MostFrequent300)
                                  .Where(x => x.Ticked).Select(x => new UserWord(x.Form)).ToList();
        var (u0, l0, n0) = KssCount(eng, test, int.MaxValue, true);
        eng.User = UserLexicon.Build(list);
        var (u1, _, _) = KssCount(eng, test, int.MaxValue, true);
        bU += u0; wU += u1; L += l0; listWords += list.Count; used++;
        if (print) Console.WriteLine(FormattableString.Invariant($"{name,-22} {list.Count,5} {n0,6} {100.0 * (1 - u0 / (double)l0),11:0.0}% {100.0 * (1 - u1 / (double)l0),8:0.0}% {100.0 * (u0 - u1) / l0,7:+0.0;-0.0}"));
    }
    eng.User = keep;
    if (print && L > 0)
        Console.WriteLine(FormattableString.Invariant($"\nlesson-domain set ({used} topics, {listWords} list words, --oov-typed): KSS {100.0 * (1 - bU / (double)L):0.00}% without -> {100.0 * (1 - wU / (double)L):0.00}% with the lesson lists (gain {100.0 * (bU - wU) / L:+0.00;-0.00} pts; typed {bU} -> {wU} of {L} letters)"));
    return (bU, wU, L);
}

// --sweep-user: WUser x UserBonusFrom x UserUnigram: lesson-set gain on the even topics (dev) and the odd ones (test),
// the curated personal cases (top-1 within 2 letters for names / lesson words, top-1 for the spelling pairs) with the
// fixture, and the neutrality loss (KSS with the fixture vs without) on the first --neutral-max words of each --neutral set
void RunSweepUser(PredictionEngine eng, string dir, string? casesPath)
{
    double[] WU = (ArgS("--grid") ?? "1e-4,3e-4,1e-3,3e-3").Split(',').Select(x => double.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray(), UU = { 1e-6 };
    int[] FROM = (ArgS("--grid-from") ?? "1").Split(',').Select(int.Parse).ToArray();
    var cases = casesPath is null ? null : JsonSerializer.Deserialize<List<Case>>(File.ReadAllText(casesPath), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
    var fixture = ArgS("--user") is { } up ? LoadUser(up) : null;
    var neutral = (ArgS("--neutral") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
    int nmax = Arg("--neutral-max", 3000);
    var keep = eng.User;
    var baseNeutral = new List<(long u, long l)>();
    eng.User = UserLexicon.Empty;
    foreach (var t in neutral) { var (u, l, _) = KssCount(eng, t, nmax, false); baseNeutral.Add((u, l)); }
    Console.WriteLine($"{"WUser",6} {"from",5} {"UserUni",8} {"dev gain",9} {"test gain",10} {"top1<=2",8} {"fautes",7} {"start",6} " + string.Join(" ", neutral.Select(n => $"{"loss " + Path.GetFileName(n)[..Math.Min(12, Path.GetFileName(n).Length)],18}")));
    foreach (var wu in WU) foreach (var fr in FROM) foreach (var uu in UU)
    {
        eng.WUser = wu; eng.UserUnigram = uu; eng.UserBonusFrom = fr;
        eng.User = UserLexicon.Empty;
        var d = RunLessonSet(eng, dir, false, t => t % 2 == 0);
        var te = RunLessonSet(eng, dir, false, t => t % 2 == 1);
        string c = "", nl = "";
        if (fixture != null)
        {
            eng.User = fixture;
            if (cases != null) { var (w2, fa) = PersonalScores(eng, cases); c = FormattableString.Invariant($"{w2,8:0.000} {fa,7:0.000} {lastStart,6:0.000}"); }
            for (int i = 0; i < neutral.Length; i++)
            {
                var (u, l, _) = KssCount(eng, neutral[i], nmax, false);
                nl += FormattableString.Invariant($" {100.0 * (u - baseNeutral[i].u) / baseNeutral[i].l,17:+0.00;-0.00}");
            }
        }
        Console.WriteLine(FormattableString.Invariant($"{wu,6} {fr,5} {uu,8:0e0} {100.0 * (d.baseUsed - d.withUsed) / Math.Max(1, d.len),9:+0.00;-0.00} {100.0 * (te.baseUsed - te.withUsed) / Math.Max(1, te.len),10:+0.00;-0.00} {c}{nl}"));
    }
    eng.User = keep;
}

// personal cases: (top-1 within 2 letters over the names / lesson words, top-1 over the spelling pairs)
(double within2, double fautes) PersonalScores(PredictionEngine eng, List<Case> cases)
{
    var hit = new Dictionary<string, bool>(StringComparer.Ordinal);
    int fa = 0, fn = 0, st = 0, sn = 0;
    foreach (var k in cases)
    {
        var sugg = CaseBar(eng, k.Context, k.Typed, 8);
        bool top1 = RankInBar(sugg, k.Intended, k.Context) == 1;
        if (k.Category.StartsWith("fautes", StringComparison.Ordinal)) { fn++; if (top1) fa++; }
        else if (k.Category.StartsWith("start", StringComparison.Ordinal)) { sn++; if (top1) st++; }
        else if (k.Typed.Length <= 2) hit[k.Intended] = (hit.TryGetValue(k.Intended, out var h) && h) || top1;
    }
    lastStart = sn == 0 ? 0 : st / (double)sn;
    return (hit.Count == 0 ? 0 : hit.Values.Count(v => v) / (double)hit.Count, fn == 0 ? 0 : fa / (double)fn);
}

// ------------------------------------------------------------------ weight sweep (optimise held-out KSS)
void RunSweep(PredictionEngine eng, string path, int testWords, int devWords)
{
    (double wl, double wp, double we, double al) def = (eng.WLm, eng.WPrefix, eng.WEdit, eng.Alpha);
    void Set(double wp, double we, double al) { eng.WLm = 1.0; eng.WPrefix = wp; eng.WEdit = we; eng.Alpha = al; }

    Set(def.wp, def.we, def.al);
    double baseKss = Kss(eng, path, testWords, 0);
    Console.WriteLine($"baseline weights (WPrefix={def.wp} WEdit={def.we} Alpha={def.al}): test KSS = {baseKss * 100:0.00}% ({testWords} words)\n");

    double[] WP = { 1, 1.5, 2, 3, 4 }, WE = { 1, 1.5, 2.5 }, AL = { 0.2, 0.4, 0.6 };
    double bestProxy = -1; (double wp, double we, double al) best = (def.wp, def.we, def.al);
    Console.WriteLine("sweeping on a DISJOINT dev split (proxy = top-1 at 1+2 letters)…");
    foreach (var wp in WP) foreach (var we in WE) foreach (var al in AL)
    {
        Set(wp, we, al);
        double proxy = Proxy(eng, path, devWords, testWords);   // dev = words AFTER the test slice
        if (proxy > bestProxy) { bestProxy = proxy; best = (wp, we, al); Console.WriteLine($"  WPrefix={wp,-4} WEdit={we,-4} Alpha={al,-4} -> dev proxy {proxy * 100:0.00}%  *"); }
    }

    Set(best.wp, best.we, best.al);
    double tunedKss = Kss(eng, path, testWords, 0);
    Console.WriteLine($"\nbest weights: WPrefix={best.wp} WEdit={best.we} Alpha={best.al}");
    Console.WriteLine($"test KSS: baseline {baseKss * 100:0.00}%  ->  tuned {tunedKss * 100:0.00}%   (delta {(tunedKss - baseKss) * 100:+0.00;-0.00}%)");
}

// keystroke savings with --oov-typed (every word of 2+ letters counts; one the engine cannot propose costs all its
// letters): (typed letters, total letters, words)
(long used, long len, long words) KssCount(PredictionEngine eng, string path, int max, bool oov)
{
    var tok = new Regex("[a-zà-ÿœ]+", RegexOptions.Compiled);
    long used = 0, len = 0, words = 0;
    foreach (var line in File.ReadLines(path))
    {
        var toks = Tokens(tok, line);
        for (int j = 1; j < toks.Count; j++)
        {
            var tgt = toks[j];
            if (tgt.Length < 2) continue;
            if (!eng.KnowsAny(tgt))
            {
                if (!oov) continue;
                used += tgt.Length; len += tgt.Length;
                if (++words >= max) return (used, len, words);
                continue;
            }
            var ctx = toks.GetRange(0, j);
            int u = tgt.Length;
            for (int p = 0; p <= Math.Min(tgt.Length, 8); p++)
            {
                var s = p == 0 ? eng.PredictNext(ctx, 1) : eng.Predict(tgt.Substring(0, p), ctx, 1);
                if (s.Count > 0 && Eq(s[0].Word, tgt)) { u = p; break; }
            }
            used += u; len += tgt.Length;
            if (++words >= max) return (used, len, words);
        }
    }
    return (used, len, words);
}

// keystroke savings over `max` words, skipping the first `skip` eligible words
double Kss(PredictionEngine eng, string path, int max, int skip)
{
    var tok = new Regex("[a-zà-ÿœ]+", RegexOptions.Compiled);
    long used = 0, len = 0, words = 0, seen = 0;
    foreach (var line in File.ReadLines(path))
    {
        var toks = Tokens(tok, line);
        for (int j = 1; j < toks.Count; j++)
        {
            var tgt = toks[j];
            if (tgt.Length < 2 || !eng.Knows(tgt)) continue;
            if (seen++ < skip) continue;
            var ctx = toks.GetRange(0, j);
            int u = tgt.Length;
            for (int p = 0; p <= Math.Min(tgt.Length, 8); p++)
            {
                var s = p == 0 ? eng.PredictNext(ctx, 1) : eng.Predict(tgt.Substring(0, p), ctx, 1);
                if (s.Count > 0 && Eq(s[0].Word, tgt)) { u = p; break; }
            }
            used += u; len += tgt.Length;
            if (++words >= max) return 1.0 - used / (double)len;
        }
    }
    return len == 0 ? 0 : 1.0 - used / (double)len;
}

// fast tuning proxy: top-1 accuracy at 1 and 2 typed letters, over `n` words after `skip`
double Proxy(PredictionEngine eng, string path, int n, int skip)
{
    var tok = new Regex("[a-zà-ÿœ]+", RegexOptions.Compiled);
    long hit = 0, tot = 0, seen = 0, words = 0;
    foreach (var line in File.ReadLines(path))
    {
        var toks = Tokens(tok, line);
        for (int j = 1; j < toks.Count; j++)
        {
            var tgt = toks[j];
            if (tgt.Length < 2 || !eng.Knows(tgt)) continue;
            if (seen++ < skip) continue;
            var ctx = toks.GetRange(0, j);
            foreach (var p in new[] { 1, 2 })
            {
                if (tgt.Length < p) continue;
                var s = eng.Predict(tgt.Substring(0, p), ctx, 1);
                tot++; if (s.Count > 0 && Eq(s[0].Word, tgt)) hit++;
            }
            if (++words >= n) return hit / (double)tot;
        }
    }
    return tot == 0 ? 0 : hit / (double)tot;
}

static List<string> Tokens(Regex tok, string line)
{
    var o = new List<string>();
    foreach (Match m in tok.Matches(line.ToLowerInvariant().Replace('\'', ' ').Replace('’', ' ').Replace('-', ' '))) o.Add(TokenFold.Fold(m.Value));   // « œ » fold per token (corpus-light 0.1)
    return o;
}

// ------------------------------------------------------------------ curated cases
void RunCases(PredictionEngine eng, string casesPath)
{
    const int K = 8, DEEP = 25;
    var cases = JsonSerializer.Deserialize<List<Case>>(File.ReadAllText(casesPath),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
    cases = cases.Where(c => InSplit(c.Id)).ToList();   // 0.11.0: --split dev|test on the cases with an id
    Console.WriteLine($"{cases.Count} curated cases\n");
    var agg = new Dictionary<string, Stat>();
    var also = new SortedDictionary<string, (int N, int Hit)>(StringComparer.Ordinal);   // 0.10.2: the « also » words, per category
    // 0.12.0 (plan teacher-feedback-0.12 I2): the case's own « minLetters », else --min-letters (0 = the bar as before)
    int minAll = Arg("--min-letters", 0);
    bool minReport = minAll > 0 || cases.Any(c => c.MinLetters is not null || c.Never is { Length: > 0 });
    int neverN = 0, neverBad = 0, emptyN = 0, emptyOk = 0;
    foreach (var c in cases)
    {
        // empty "typed" = next-word prediction; the list is shown as the bar shows it (elisions with their apostrophe)
        int minN = c.MinLetters ?? minAll;
        var runPairs = eng.Tolerance;
        IReadOnlyList<Suggestion> sugg;
        try
        {
            if (c.SoundPairs is { } csp) eng.Tolerance = SoundPairsInfo.Parse(csp);
            sugg = minN > 0 && (c.Typed ?? "").Trim().Length < minN && HyphenOf(c.Context) is null
                ? MinBar(eng, c.Context, c.Typed, DEEP) : CaseBar(eng, c.Context, c.Typed, DEEP);
        }
        finally { eng.Tolerance = runPairs; }
        // an empty "intended": the bar must be empty (a guard of the below-N bar)
        int rank = c.Intended.Length == 0 ? (sugg.Count == 0 ? 1 : 0) : RankInBar(sugg, c.Intended, c.Context);
        if (c.Intended.Length == 0) { emptyN++; if (sugg.Count == 0) emptyOk++; }
        string neverMark = "";
        if (c.Never is { Length: > 0 } nv)
            foreach (var w in nv)
            {
                neverN++;
                if (RankOf(sugg.Take(K).ToList(), w) > 0) { neverBad++; neverMark += $"   NEVER {w} offered"; }
            }
        Bump(agg, c.Category, rank, K); Bump(agg, "overall", rank, K);
        var mark = rank == 1 ? "✓1" : rank is > 0 and <= K ? $"✓{rank}" : "✗ ";
        var shown = string.IsNullOrEmpty(c.Typed) ? $"[{c.Context}] ∅" : c.Typed;
        string alsoMark = "";
        if (c.Also is { Length: > 0 } a)
        {
            int ra = RankInBar(sugg, a, c.Context);
            var (an, ah) = also.TryGetValue(c.Category, out var v) ? v : (0, 0);
            also[c.Category] = (an + 1, ah + (ra is > 0 and <= K ? 1 : 0));
            alsoMark = $"   (also {a}: {(ra is > 0 and <= K ? "✓" + ra : "✗")})";
        }
        Console.WriteLine($"  {mark} {shown,-11} → {(c.Intended.Length == 0 ? "(nothing)" : c.Intended),-12} | {Trunc(string.Join(", ", sugg.Take(K).Select(x => x.Word)), 64)}{alsoMark}{neverMark}");
    }
    Console.WriteLine($"\n=== Quality by category (hit@{K}) ===\n{"category",-14} {"cases",5} {"top1",7} {"hit@" + K,7} {"MRR",7}");
    foreach (var k in agg.Keys.Where(k => k != "overall").OrderBy(k => k).Append("overall"))
    {
        var s = agg[k];
        Console.WriteLine($"{k,-14} {s.N,5} {s.Top1 / (double)s.N,7:0.00} {s.Hit / (double)s.N,7:0.00} {s.Mrr / s.N,7:0.00}"
            + (k == "overall" ? "   => " + Grade(agg["overall"]) : ""));
    }
    foreach (var (cat, (an, ah)) in also)
        Console.WriteLine(FormattableString.Invariant($"also words ({cat}): hit@{K} {ah}/{an} = {ah / (double)an:0.00}"));
    if (minReport)
        Console.WriteLine($"min letters (--min-letters {minAll}, or the case's own): never-words offered {neverBad} of {neverN} checked (target 0); empty bars {emptyOk}/{emptyN}");
    if (cases.Any(c => c.Category.StartsWith("fautes", StringComparison.Ordinal)))
    {
        var (w2, fa) = PersonalScores(eng, cases);
        Console.WriteLine(FormattableString.Invariant($"\npersonal words: names / lesson words top-1 within 2 letters {w2:0.000}; spelling pairs (« Mes fautes ») top-1 {fa:0.000}; sentence-start words top-1 {lastStart:0.000}"));
    }
}

// ------------------------------------------------------------------ large held-out benchmark
void RunHeldout(PredictionEngine eng, string path, int maxWords)
{
    var tok = new Regex("[a-zà-ÿœ]+", RegexOptions.Compiled);
    int[] P = { 0, 1, 2, 3 };               // letters typed before predicting (0 = pure next word)
    var n = new long[4]; var t1 = new long[4]; var t3 = new long[4]; var h8 = new long[4]; var mrr = new double[4];
    long tot = 0, cov = 0, words = 0, ksUsed = 0, ksLen = 0;
    long elWords = 0, elUsed = 0, elLen = 0, elTop1 = 0;   // the subset right after an elision (l' d' qu'…), D22
    long stWords = 0, stUsed = 0, stLen = 0;              // 0.10.2, --keep-case: the words typed at a sentence start
    // 0.10.2: the elided forms themselves (« j » of « j'ai »: 1-letter tokens, skipped by KSS): their rank as the next word
    // and with their first letter typed; inside a line (the KSS words' positions) and, apart, as a line's first word
    var elf = new long[5]; var elStart = new long[3];   // n, next top-1, next hit@8, 1 letter top-1, hit@8; start: n, top-1, hit@8
    // 0.10.2 --exact-report: the word typed in full (n ✓, in the 8, top-1, rank sum with 26 for « not in the 25 », a bar shown)
    // and the ✓ words that are a prefix of the target (n, target top-1 off, top-1 with the rule, lost, gained, prefix word top-1)
    var exw = new long[5]; var exp = new long[6];
    // 2026-11-25 --select-cost: the letters typed when choosing a word costs c keystrokes (c = 0 is the headline KSS)
    int selCost = Arg("--select-cost", -1);
    var selUsed = new long[Math.Max(3, selCost + 1)];
    // 0.12.0 (plan teacher-feedback-0.12 I2): below N letters the bar is the same-sound words only, with none it is empty;
    // --min-letters-probe checks each below-N word's sound key (target 0 violations)
    int minLetters = Arg("--min-letters", 0);
    bool minProbe = args.Contains("--min-letters-probe");
    long probeQueries = 0, probeWords = 0, probeBad = 0, probeExcluded = 0, probeJoined = 0, probeNonsense = 0, probeJoinedBars = 0;
    var probeShown = new List<string>();
    var probeTimes = new List<double>();   // 0.13.0 (plan below-n-elided): the below-N queries' time, µs
    IReadOnlyList<Suggestion> Bar(List<string> c, string typedT, int p, int k, bool start)
    {
        if (minLetters <= 0 || p >= minLetters) return p == 0 ? eng.PredictNext(c, k) : eng.Predict(typedT.Substring(0, p), c, k, start);
        if (p == 0) return Array.Empty<Suggestion>();
        var pre = typedT.Substring(0, p);
        var s = eng.PredictSameSoundOnly(pre, c, k, start);
        if (minProbe)
        {
            // warm: the same query again (its context's n-grams are cached by now; the cold read is the n-gram tables')
            long q0 = Stopwatch.GetTimestamp();
            eng.PredictSameSoundOnly(pre, c, k, start);
            probeTimes.Add((Stopwatch.GetTimestamp() - q0) * 1e6 / Stopwatch.Frequency);
        }
        if (minProbe)
        {
            probeQueries++;
            if (s.Any(x => Elision.IsJoined(x.Word))) probeJoinedBars++;
            foreach (var x in s)
            {
                probeWords++;
                if (eng.Excluded.IsExcluded(x.Word)) probeExcluded++;
                if (Elision.IsJoined(x.Word))
                {
                    probeJoined++;
                    // 0.13.0 (plan below-n-elided): never « s'a », « t'il », « c'et »… (the split pass's and A3–A5's rules)
                    if (NonsenseJoined(x.Word) || Elision.IsJoined(x.Word, out var jb, out var jm) && !Elision.BelowJoinOk(jb, jm)
                        || c.Count > 0 && AgreementContext.IsDeterminer(c[^1]) && !(c[^1] == "ce" && jb is "n" or "qu"))   // owner: no elided form after a determiner
                    { probeNonsense++; if (probeShown.Count < 10) probeShown.Add($"{pre} -> {x.Word} (nonsense)"); }
                }
                if (string.Equals(x.Word, pre, StringComparison.OrdinalIgnoreCase)) continue;   // the typed word (the ✓ rule)
                // the letters' key (or fold), with a vowel, and no dropped final /s/ unless the letters sound it; 0.12.x (D40):
                // and vowels that meet the letters' (exactly, or through the ticked vowel pairs)
                bool ok = eng.SoundsAs(pre, x.Word, start);
                if (!ok) { probeBad++; if (probeShown.Count < 10) probeShown.Add($"{pre} -> {x.Word}"); }
            }
        }
        return s;
    }
    var sw = Stopwatch.StartNew();
    // --dump <file>: one line per evaluated word (index, last 3 context words, the word, letters typed): diff two builds
    using var dump = ArgS("--dump") is { } dp ? new StreamWriter(dp, false, new UTF8Encoding(false)) : null;
    foreach (var line in File.ReadLines(path))
    {
        var toks = new List<string>();
        var typedToks = new List<string>();   // --keep-case: the word as written (its capital), else lowercase
        var starts = new List<bool>();        // --keep-case: the word follows . ! ? … in the line
        var lowered = line.ToLowerInvariant().Replace('\'', ' ').Replace('’', ' ').Replace('-', ' ');
        bool cased = keepCase && lowered.Length == line.Length;
        int prevEnd = 0;
        foreach (Match m in tok.Matches(lowered))
        {
            // « œ » / « æ » folded per token after the match (corpus-light 0.1), never on the line (it keeps its length for
            // --keep-case); the word typed with its capital is folded too (« Œuvre » → « Oeuvre »), as the lexicon spells it
            toks.Add(TokenFold.Fold(m.Value));
            typedToks.Add(TokenFold.Fold(cased ? line.Substring(m.Index, m.Length) : m.Value));
            // 0.8.3: as the keyboard's tracker, a capital after « : « " — » says nothing about a name either (--old-starts: . ! ? … only)
            var gap = line.Substring(prevEnd, m.Index - prevEnd);
            starts.Add(keepCase && (toks.Count == 1 || gap.IndexOfAny(new[] { '.', '!', '?', '…' }) >= 0 || !oldStarts && CapitalContext.OpensIn(gap)));
            prevEnd = m.Index + m.Length;
        }
        for (int j = 0; j < toks.Count; j++)
        {
            var tgt = toks[j];
            var typedT = typedToks[j];
            bool atStart = starts[j];
            // 0.10.2: counted before the skips below, so that KSS and the dumps stay byte-comparable
            if (Elision.IsBare(tgt) && j + 1 < toks.Count && eng.Knows(tgt))
            {
                var c0 = toks.GetRange(0, j);
                // ranked as the bar shows it: the engine may return Lexique's own « l' » row as well as the bare « l »
                // (Elision.Apply merges them), so the target is its displayed form; spares as the keyboard asks for
                var shownTgt = Elision.Display(tgt);
                int Shown(IReadOnlyList<Suggestion> s) => RankOf(Elision.Apply(s).Take(8).ToList(), shownTgt);
                int r1 = Shown(Bar(c0, typedT, 1, 11, atStart || j == 0));
                if (j == 0) { elStart[0]++; if (r1 == 1) elStart[1]++; if (r1 is > 0 and <= 8) elStart[2]++; }
                else
                {
                    int r0 = Shown(Bar(c0, typedT, 0, 11, false));
                    elf[0]++; if (r0 == 1) elf[1]++; if (r0 is > 0 and <= 8) elf[2]++; if (r1 == 1) elf[3]++; if (r1 is > 0 and <= 8) elf[4]++;
                }
            }
            if (j == 0) continue;
            if (tgt.Length < 2) continue;
            tot++;
            // plan 10C: with --keep-case a capitalised word the names pack knows (« Paris », « Emma ») is predictable too
            if (oovTyped && !eng.KnowsAny(tgt) && !(cased && eng.KnowsAny(typedT)))
            {
                // --oov-typed: a word the engine cannot propose costs all its letters (same words with and without a list)
                foreach (var p in P) if (p <= tgt.Length) n[p]++;
                ksUsed += tgt.Length; ksLen += tgt.Length;
                for (int c = 0; c < selUsed.Length; c++) selUsed[c] += tgt.Length;
                if (keepCase && atStart) { stWords++; stUsed += tgt.Length; stLen += tgt.Length; }
                if (++words >= maxWords) goto done;
                continue;
            }
            if (!oovTyped && !eng.Knows(tgt)) continue;      // OOV words are unpredictable; measure over the lexicon
            cov++;
            var ctx = toks.GetRange(0, j);
            foreach (var p in P)
            {
                if (p > tgt.Length) continue;
                var sugg = Bar(ctx, typedT, p, 8, atStart);
                int r = RankOf(sugg, tgt);
                n[p]++; if (r == 1) t1[p]++; if (r is > 0 and <= 3) t3[p]++; if (r is > 0 and <= 8) h8[p]++; if (r > 0) mrr[p] += 1.0 / r;
            }
            int used = tgt.Length;              // keystroke savings: first prefix length that makes it top-1
            for (int p = 0; p <= Math.Min(tgt.Length, 8); p++)
            {
                var sugg = Bar(ctx, typedT, p, 1, atStart);
                if (sugg.Count > 0 && Eq(sugg[0].Word, tgt)) { used = p; break; }
            }
            ksUsed += used; ksLen += tgt.Length;
            // choosing costs c more keys: worth it only when the word is top-1 early enough (p + c < |w|), else typed in full
            for (int c = 0; c < selUsed.Length; c++) selUsed[c] += used < tgt.Length ? Math.Min(used + c, tgt.Length) : tgt.Length;
            if (keepCase && atStart) { stWords++; stUsed += used; stLen += tgt.Length; }
            dump?.WriteLine($"{words}	{string.Join(" ", ctx.Skip(Math.Max(0, ctx.Count - 3)))}	{typedT}	{used}");
            if (Elision.IsBare(ctx[^1])) { elWords++; elUsed += used; elLen += tgt.Length; if (used <= 1) elTop1++; }
            if (exactReport) ExactReport(eng, ctx, tgt, typedT, atStart, exw, exp);
            if (++words >= maxWords) goto done;
        }
    }
done:
    sw.Stop();
    Console.WriteLine($"held-out words evaluated: {words}  (coverage: in-lexicon {cov}/{tot} = {100.0 * cov / tot:0.0}%)   {sw.ElapsedMilliseconds} ms\n");
    Console.WriteLine($"{"prefix",-8} {"top1",7} {"top3",7} {"hit@8",7} {"MRR",7}   (given the previous words + the first <prefix> letters)");
    foreach (var p in P)
        if (n[p] > 0)
            Console.WriteLine($"{(p == 0 ? "next" : p + " letter"),-8} {t1[p] / (double)n[p],7:0.000} {t3[p] / (double)n[p],7:0.000} {h8[p] / (double)n[p],7:0.000} {mrr[p] / n[p],7:0.000}");
    Console.WriteLine($"\nkeystroke savings (KSS): {100.0 * (1.0 - ksUsed / (double)ksLen):0.0}%   " +
                      $"(typed {ksUsed} of {ksLen} letters to reach top-1)");
    if (selCost >= 0 && ksLen > 0)
        Console.WriteLine("  selection cost (keys to choose a word): " + string.Join("   ", selUsed.Select((u, c) =>
            FormattableString.Invariant($"KSS_{c} {100.0 * (1.0 - u / (double)ksLen):0.00}%"))) +
            (selUsed[0] == ksUsed ? "" : "   (KSS_0 MISMATCH)"));
    if (keepCase && stLen > 0)
        Console.WriteLine($"  sentence-start words: {stWords}, KSS {100.0 * (1.0 - stUsed / (double)stLen):0.00}% (typed {stUsed} of {stLen})");
    if (elf[0] > 0)
        Console.WriteLine(FormattableString.Invariant($"  elided forms: {elf[0]}, next top-1/hit@8 {elf[1] / (double)elf[0]:0.000}/{elf[2] / (double)elf[0]:0.000}, 1 letter top-1/hit@8 {elf[3] / (double)elf[0]:0.000}/{elf[4] / (double)elf[0]:0.000}"));
    if (elStart[0] > 0)
        Console.WriteLine(FormattableString.Invariant($"  elided forms as a line's first word: {elStart[0]}, 1 letter top-1/hit@8 {elStart[1] / (double)elStart[0]:0.000}/{elStart[2] / (double)elStart[0]:0.000}"));
    if (elLen > 0)
        Console.WriteLine($"  after an elision: {elWords} words, KSS {100.0 * (1.0 - elUsed / (double)elLen):0.0}% " +
                          $"(typed {elUsed} of {elLen}), top-1 within 1 letter {elTop1 / (double)elWords:0.000}");
    if (minLetters > 0)
        Console.WriteLine($"  min letters {minLetters}: below it the same-sound words only, with no letter nothing");
    if (minProbe)
    {
        Console.WriteLine($"  min-letters probe: {probeQueries} below-{minLetters} bars, {probeWords} words, violations {probeBad} (target 0), excluded words {probeExcluded} (target 0)");
        // 0.13.0 (plan below-n-elided): the joined forms offered below N, the nonsense ones, the below-N queries' time
        probeTimes.Sort();
        double PQ(double q) => probeTimes.Count == 0 ? 0 : probeTimes[Math.Min(probeTimes.Count - 1, (int)(q * probeTimes.Count))];
        Console.WriteLine(FormattableString.Invariant(
            $"  min-letters probe: joined forms offered {probeJoined} in {probeJoinedBars} bars, nonsense joined {probeNonsense} (target 0); below-N query (warm) p50 {PQ(0.5):0.0} µs, p99 {PQ(0.99):0.0} µs, max {(probeTimes.Count > 0 ? probeTimes[^1] : 0):0.0} µs"));
        foreach (var v in probeShown) Console.WriteLine($"    violation: {v}");
    }
    if (exactReport && exw[0] > 0)
    {
        Console.WriteLine(FormattableString.Invariant(
            $"  exact typed word ({eng.ExactTyped}): {exw[0]} words typed in full and ✓, exact-present@8 {exw[1] / (double)exw[0]:0.0000}, exact-top1 {exw[2] / (double)exw[0]:0.000}, mean rank {exw[3] / (double)exw[0]:0.00}, a bar shown {exw[4] / (double)exw[0]:0.0000}"));
        if (exp[0] > 0)
            Console.WriteLine(FormattableString.Invariant(
                $"  prefix words (a shorter ✓ word typed, « mai » of « maison »): {exp[0]}, target top-1 off {exp[1] / (double)exp[0]:0.000} -> {eng.ExactTyped} {exp[2] / (double)exp[0]:0.000} (lost {exp[3]}, gained {exp[4]}), the prefix word itself top-1 {exp[5] / (double)exp[0]:0.000}"));
    }
}

// 0.10.2 --exact-report: one held-out word. Extra queries only (KSS and the dumps unchanged); the « off » queries switch the
// rule off for one call and back
static void ExactReport(PredictionEngine eng, List<string> ctx, string tgt, string typedT, bool atStart, long[] exw, long[] exp)
{
    if (eng.KnowsForMark(typedT, atStart))
    {
        var s = eng.Predict(typedT, ctx, 25, atStart);
        int r = RankOf(s, tgt);
        exw[0]++; if (r is > 0 and <= 8) exw[1]++; if (r == 1) exw[2]++; exw[3] += r > 0 ? r : 26; if (s.Count > 0) exw[4]++;
    }
    var mode = eng.ExactTyped;
    for (int p = 2; p < Math.Min(typedT.Length, 9); p++)
    {
        var pre = typedT.Substring(0, p);
        if (!eng.KnowsForMark(pre, atStart)) continue;
        var on = eng.Predict(pre, ctx, 1, atStart);
        eng.ExactTyped = ExactTypedMode.Off;
        IReadOnlyList<Suggestion> off;
        try { off = eng.Predict(pre, ctx, 1, atStart); } finally { eng.ExactTyped = mode; }
        bool t0 = off.Count > 0 && Eq(off[0].Word, tgt), t1 = on.Count > 0 && Eq(on[0].Word, tgt);
        exp[0]++; if (t0) exp[1]++; if (t1) exp[2]++; if (t0 && !t1) exp[3]++; if (t1 && !t0) exp[4]++;
        if (on.Count > 0 && Eq(on[0].Word, pre)) exp[5]++;
    }
}

// ------------------------------------------------------------------ 0.10.2: glued words (plan glued-words.md)
// --glued: every elided pair of the held-out text (« t'aime », « l'école », not after a letter or « - »: no « aujourd'hui »,
// « a-t-il ») whose word the lexicon knows, typed glued with its own letters and, apart, without accents; the context is the
// line's words before it (a line start is a sentence start). Measured: the joined form's rank in the bar (as Elision.Apply
// shows it) at full length and at 3 letters, the ≈ check of the glued word (≈, joined form among the candidates), and the ≈
// list's top-1 in the Check order vs ordered by RankCorrections with the context
void RunGlued(PredictionEngine eng, string path, int max)
{
    var rx = new Regex(@"(?<![a-zà-ÿœ\-])(jusqu|lorsqu|puisqu|qu|[ldjmnstc])['’]([a-zà-ÿœ]+)", RegexOptions.Compiled);
    var tok = new Regex("[a-zà-ÿœ]+", RegexOptions.Compiled);
    // per variant (0 glued, 1 without accents): n, full top-1, full hit@8, 3 letters top-1, 3 letters hit@8, ≈, among,
    // list top-1 (Check order), list top-1 (with context), n with ≈ among (the list's denominator)
    var st = new long[2, 10];
    var byBare = new SortedDictionary<string, long[]>(StringComparer.Ordinal);   // glued variant: n, full hit@8, among
    long pairs = 0;
    double rankMs = 0; long rankN = 0;
    var sw = Stopwatch.StartNew();
    foreach (var line in File.ReadLines(path))
    {
        var low = line.ToLowerInvariant();
        foreach (Match m in rx.Matches(low))
        {
            var bare = m.Groups[1].Value;
            var word = TokenFold.Fold(m.Groups[2].Value);
            if (!eng.Knows(word)) continue;
            var joined = Elision.Join(bare, word);
            var ctx = Tokens(tok, low[..m.Index]);
            bool atStart = ctx.Count == 0;
            var glued = bare + m.Groups[2].Value;
            var plain = PhoneticKey.StripLower(glued);
            if (!byBare.TryGetValue(bare, out var bb)) byBare[bare] = bb = new long[3];
            bb[0]++;
            for (int v = 0; v < 2; v++)
            {
                var typed = v == 0 ? glued : plain;
                if (v == 1 && typed == glued) continue;   // no accent to strip
                int Rank(string t) => RankOf(Elision.Apply(eng.Predict(t, ctx, 11, atStart)).Take(8).ToList(), joined);
                int rf = Rank(typed), r3 = typed.Length > 3 ? Rank(typed[..3]) : rf;
                st[v, 0]++; if (rf == 1) st[v, 1]++; if (rf is > 0 and <= 8) st[v, 2]++; if (r3 == 1) st[v, 3]++; if (r3 is > 0 and <= 8) st[v, 4]++;
                var chk = eng.Check(typed);
                bool among = chk.Status == SpellingStatus.SoundsLike && chk.Candidates.Contains(joined, StringComparer.Ordinal);
                if (chk.Status == SpellingStatus.SoundsLike) st[v, 5]++;
                if (among)
                {
                    st[v, 6]++; st[v, 9]++;
                    if (chk.Candidates[0] == joined) st[v, 7]++;
                    long t0 = Stopwatch.GetTimestamp();
                    var ranked = eng.RankCorrections(chk.Candidates, ctx, typed, chk.Tolerant);
                    rankMs += (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency; rankN++;
                    if (ranked[0] == joined) st[v, 8]++;
                }
                if (v == 0) { if (rf is > 0 and <= 8) bb[1]++; if (among) bb[2]++; }
            }
            if (++pairs >= max) goto done;
        }
    }
done:
    sw.Stop();
    Console.WriteLine($"glued pairs: {pairs} (from {Path.GetFileName(path)}), {sw.ElapsedMilliseconds} ms\n");
    Console.WriteLine($"{"typed",-16} {"n",5} {"full top1",10} {"full hit@8",11} {"3 top1",7} {"3 hit@8",8} {"≈",7} {"among",7} {"list top1 freq",15} {"ctx",6}");
    for (int v = 0; v < 2; v++)
    {
        double n = Math.Max(1, st[v, 0]), a = Math.Max(1, st[v, 9]);
        Console.WriteLine(FormattableString.Invariant(
            $"{(v == 0 ? "glued" : "without accents"),-16} {st[v, 0],5} {st[v, 1] / n,10:0.000} {st[v, 2] / n,11:0.000} {st[v, 3] / n,7:0.000} {st[v, 4] / n,8:0.000} {st[v, 5] / n,7:0.000} {st[v, 6] / n,7:0.000} {st[v, 7] / a,15:0.000} {st[v, 8] / a,6:0.000}"));
    }
    Console.WriteLine("\nper bare form (glued): n, full hit@8, among");
    foreach (var (b, a) in byBare)
        Console.WriteLine(FormattableString.Invariant($"  {b + "'",-8} {a[0],5} {a[1] / (double)Math.Max(1, a[0]),7:0.000} {a[2] / (double)Math.Max(1, a[0]),7:0.000}"));
    if (rankN > 0) Console.WriteLine(FormattableString.Invariant($"RankCorrections: {rankN} lists, mean {rankMs / rankN:0.000} ms"));
    RunGluedFollowup(eng, path, max);
    if (Arg("--min-letters", 0) is var gn && gn > 0) RunGluedBelow(eng, path, max, gn);
}

// 0.13.0 (plan below-n-elided): each elided pair of the text whose glued spelling (« tes » for t'es, « lo » is no spelling of
// it: the text's own letters) has fewer than N letters, and « est » after c' s' n' qu' typed bare + « è » (« cè », « kè » for
// qu'est), asked as the below-N bar (PredictSameSoundOnly, the words before it as the context): the joined form's top-1 and
// hit@8 (as the bar shows it), per bare form. --max pairs.
void RunGluedBelow(PredictionEngine eng, string path, int max, int n)
{
    var rx = new Regex(@"(?<![a-zà-ÿœ\-])(qu|[ldjmnstc])['’]([a-zà-ÿœ]+)(?![a-zà-ÿœ\-'’])", RegexOptions.Compiled);
    var tok = new Regex("[a-zà-ÿœ]+", RegexOptions.Compiled);
    var by = new SortedDictionary<string, long[]>(StringComparer.Ordinal);   // label: n, top-1, hit@8
    long pairs = 0;
    foreach (var line in File.ReadLines(path))
    {
        var low = line.ToLowerInvariant();
        foreach (Match m in rx.Matches(low))
        {
            var bare = m.Groups[1].Value;
            var word = TokenFold.Fold(m.Groups[2].Value);
            if (!eng.Knows(word)) continue;
            var joined = Elision.Join(bare, word);
            var ctx = Tokens(tok, low[..m.Index]);
            bool atStart = ctx.Count == 0;
            var typedList = new List<(string Label, string Typed)>();
            var glued = bare + m.Groups[2].Value;
            if (glued.Length < n) typedList.Add(("glued " + bare + "'", glued));
            if (word == "est" && bare is "c" or "s" or "n" or "qu") typedList.Add(("est: " + bare + " + è", (bare == "qu" ? "k" : bare) + "è"));
            foreach (var (label, typed) in typedList)
            {
                if (typed.Length >= n) continue;
                var bar = Elision.Apply(eng.PredictSameSoundOnly(typed, ctx, 11, atStart)).Take(8).ToList();
                int r = RankOf(bar, joined);
                if (!by.TryGetValue(label, out var a)) by[label] = a = new long[3];
                a[0]++; if (r == 1) a[1]++; if (r is > 0 and <= 8) a[2]++;
            }
            if (typedList.Count > 0 && ++pairs >= max) goto done;
        }
    }
done:
    long tn = by.Values.Sum(a => a[0]), t1 = by.Values.Sum(a => a[1]), t8 = by.Values.Sum(a => a[2]);
    Console.WriteLine(FormattableString.Invariant($"\nelided forms below {n} letters (PredictSameSoundOnly, bar of 8): {pairs} pairs, {tn} queries, top-1 {t1 / (double)Math.Max(1, tn):0.000}, hit@8 {t8 / (double)Math.Max(1, tn):0.000}"));
    foreach (var (label, a) in by)
        Console.WriteLine(FormattableString.Invariant($"  {label,-14} {a[0],6} {a[1] / (double)Math.Max(1, a[0]),7:0.000} {a[2] / (double)Math.Max(1, a[0]),7:0.000}"));
}

// 0.11.0 (plan glued-words-followup.md): the new kinds, each section on its own, after the 0.10.2 lines (unchanged). (a) c'est
// s'est n'est qu'est typed bare + « é » (and « ce » / « se »); (b) « subject clitic'word » typed glued (and « j » for « je »,
// and without accents); (c) each expression the engine kept, typed glued with and without accents (B1, B2 apart). Same
// measures as above: the tile's rank at full length and at 3 letters, the ≈ check, the ≈ list's top-1 (Check order / with the
// words before); per expression its n and full hit@8. Each section stops at --max occurrences.
void RunGluedFollowup(PredictionEngine eng, string path, int max)
{
    var tok = new Regex("[a-zà-ÿœ]+", RegexOptions.Compiled);
    var rows = new List<(string Label, long[] St)>();
    long[] Row(string label) { var r = rows.Find(x => x.Label == label); if (r.St is null) { r = (label, new long[10]); rows.Add(r); } return r.St; }
    var perExpr = new SortedDictionary<string, long[]>(StringComparer.Ordinal);   // glued: n, full hit@8, among
    var sw = Stopwatch.StartNew();
    (int Rf, bool Among) Measure(long[] st, string typed, string target, List<string> ctx, bool atStart)
    {
        int Rank(string t) => RankOf(Elision.Apply(eng.Predict(t, ctx, 11, atStart)).Take(8).ToList(), target);
        int rf = Rank(typed), r3 = typed.Length > 3 ? Rank(typed[..3]) : rf;
        st[0]++; if (rf == 1) st[1]++; if (rf is > 0 and <= 8) st[2]++; if (r3 == 1) st[3]++; if (r3 is > 0 and <= 8) st[4]++;
        var chk = eng.Check(typed);
        bool among = chk.Status == SpellingStatus.SoundsLike && chk.Candidates.Contains(target, StringComparer.Ordinal);
        if (chk.Status == SpellingStatus.SoundsLike) st[5]++;
        if (among)
        {
            st[6]++; st[9]++;
            if (chk.Candidates[0] == target) st[7]++;
            if (eng.RankCorrections(chk.Candidates, ctx, typed, chk.Tolerant)[0] == target) st[8]++;
        }
        return (rf, among);
    }
    void Scan(Regex rx, Func<Match, string, IEnumerable<(string Label, string Typed, string Target)>> variants)
    {
        long seen = 0;
        foreach (var line in File.ReadLines(path))
        {
            var low = line.ToLowerInvariant();
            foreach (Match m in rx.Matches(low))
            {
                var ctx = Tokens(tok, low[..m.Index]);
                foreach (var (label, typed, target) in variants(m, low)) Measure(Row(label), typed, target, ctx, ctx.Count == 0);
                if (++seen >= max) return;
            }
        }
    }
    // (a) « est » after c' s' n' qu'
    var estRx = new Regex(@"(?<![a-zà-ÿœ\-])(c|s|n|qu)['’]est(?![a-zà-ÿœ\-'’])", RegexOptions.Compiled);
    Scan(estRx, (m, _) =>
    {
        var b = m.Groups[1].Value;
        var v = new List<(string, string, string)> { ("est: bare + é", b + "é", b + "'est") };
        if (b is "c" or "s") v.Add(("est: ce / se", b + "e", b + "'est"));
        return v;
    });
    // (b) subject + clitic + word
    var s3Rx = new Regex(@"(?<![\w-])(je|tu|il|ils|elle|elles|on|nous|vous)\s+([mtsln])['’]([a-zà-ÿœ]+)", RegexOptions.Compiled);
    Scan(s3Rx, (m, _) =>
    {
        var word = TokenFold.Fold(m.Groups[3].Value);
        var v = new List<(string, string, string)>();
        if (!eng.Knows(word)) return v;
        var s = m.Groups[1].Value; var b = m.Groups[2].Value;
        var target = s + " " + Elision.Join(b, word);
        var glued = s + b + m.Groups[3].Value;
        v.Add(("3 words: glued", glued, target));
        if (s == "je") v.Add(("3 words: j + clitic", "j" + b + m.Groups[3].Value, target));
        var plain = PhoneticKey.StripLower(glued);
        if (plain != glued) v.Add(("3 words: without accents", plain, target));
        return v;
    });
    // (c) the expressions the engine kept
    foreach (var e in eng.GetExpressions())
    {
        if (e.Dropped is not null) continue;
        var pat = new StringBuilder(@"(?<![\w'’-])");
        foreach (var ch in e.Written)
            pat.Append(ch switch { '\'' => "['’]", ' ' => @"\s+", '-' => @"[-\s]", _ => Regex.Escape(ch.ToString()) });
        if (!Elision.IsApostrophe(e.Written[^1])) pat.Append(@"(?![\w'’-])");
        var rx = new Regex(pat.ToString(), RegexOptions.Compiled);
        var glued = GluedExpressions.Glued(e.Written);
        var plain = PhoneticKey.StripLower(glued);
        var group = e.B2 ? "B2" : "B1";
        if (!perExpr.TryGetValue(e.Written, out var pe)) perExpr[e.Written] = pe = new long[3];
        long seen = 0;
        foreach (var line in File.ReadLines(path))
        {
            var low = line.ToLowerInvariant();
            foreach (Match m in rx.Matches(low))
            {
                var ctx = Tokens(tok, low[..m.Index]);
                var (rf, among) = Measure(Row($"expressions {group}: glued"), glued, e.Written, ctx, ctx.Count == 0);
                pe[0]++; if (rf is > 0 and <= 8) pe[1]++; if (among) pe[2]++;
                if (plain != glued) Measure(Row($"expressions {group}: without accents"), plain, e.Written, ctx, ctx.Count == 0);
                if (++seen >= max) goto next;
            }
        }
    next:;
    }
    sw.Stop();
    Console.WriteLine($"\n0.11.0 glued words follow-up ({sw.ElapsedMilliseconds} ms)\n{"typed",-30} {"n",5} {"full top1",10} {"full hit@8",11} {"3 top1",7} {"3 hit@8",8} {"≈",7} {"among",7} {"list top1 freq",15} {"ctx",6}");
    foreach (var (label, st) in rows)
    {
        double n = Math.Max(1, st[0]), a = Math.Max(1, st[9]);
        Console.WriteLine(FormattableString.Invariant(
            $"{label,-30} {st[0],5} {st[1] / n,10:0.000} {st[2] / n,11:0.000} {st[3] / n,7:0.000} {st[4] / n,8:0.000} {st[5] / n,7:0.000} {st[6] / n,7:0.000} {st[7] / a,15:0.000} {st[8] / a,6:0.000}"));
    }
    Console.WriteLine("\nper expression (glued): n, full hit@8, among");
    foreach (var (w, a) in perExpr)
        Console.WriteLine(FormattableString.Invariant($"  {w,-18} {a[0],5} {a[1] / (double)Math.Max(1, a[0]),7:0.000} {a[2] / (double)Math.Max(1, a[0]),7:0.000}"));
}

// 0.11.0 --glued-noise (plan glued-words-followup.md): clean held-out words (lexicon forms, 2 letters or more), typed in full
// and at 3 letters with the words before them: the bars (8 tiles as Elision.Apply shows them) holding a tile of the new kinds
// (several words, or « est » joined after c' s' n' qu'), and the top-1 intrusions (such a tile first while the word is not
// it). --max words.
void RunGluedNoise(PredictionEngine eng, string path, int max)
{
    var tok = new Regex("[a-zà-ÿœ]+", RegexOptions.Compiled);
    static bool NewKind(string w) =>
        w.IndexOf(' ') > 0 || Elision.IsJoined(w, out var b, out var main) && string.Equals(main, "est", StringComparison.OrdinalIgnoreCase)
                              && Elision.EstForms.Contains(b);
    var st = new long[2, 3];   // [full, 3 letters]: n, bars with a new-kind tile, top-1 intrusions
    long words = 0;
    var sw = Stopwatch.StartNew();
    foreach (var line in File.ReadLines(path))
    {
        var toks = Tokens(tok, line);
        for (int j = 0; j < toks.Count; j++)
        {
            var tgt = toks[j];
            if (tgt.Length < 2 || !eng.Knows(tgt)) continue;
            var ctx = toks.GetRange(0, j);
            for (int v = 0; v < 2; v++)
            {
                if (v == 1 && tgt.Length <= 3) continue;
                var typed = v == 0 ? tgt : tgt[..3];
                var bar = Elision.Apply(eng.Predict(typed, ctx, 11, j == 0)).Take(8).ToList();
                st[v, 0]++;
                if (bar.Any(s => NewKind(s.Word))) st[v, 1]++;
                if (bar.Count > 0 && NewKind(bar[0].Word) && !Eq(bar[0].Word, tgt)) st[v, 2]++;
            }
            if (++words >= max) goto done;
        }
    }
done:
    sw.Stop();
    Console.WriteLine($"glued noise: {words} clean words (from {Path.GetFileName(path)}), {sw.ElapsedMilliseconds} ms\n");
    for (int v = 0; v < 2; v++)
    {
        double n = Math.Max(1, st[v, 0]);
        Console.WriteLine(FormattableString.Invariant(
            $"{(v == 0 ? "full length" : "3 letters"),-12} n {st[v, 0],6}   bars with a new-kind tile {st[v, 1],5} ({100 * st[v, 1] / n:0.00} %)   top-1 intrusions {st[v, 2],4} ({100 * st[v, 2] / n:0.00} %)"));
    }
}

// 0.13.0 --gj-noise (plan gj-letter, D44): the held-out words that start with g, typed letter by letter after the words
// before them; at each prefix with an eligible g (SoundPairsInfo.GjVariants) the bar with the run's pairs without and with
// « g / j (lettre) », as a bar of 8 and (review 2026-12-17) a bar of 3 (ExactBar 3, as the keyboard sets it): the bars that
// show a j- word (a word that begins like a variant, not like the letters), the bars the gold word left (in the bar off,
// not on), and the top-1 changes. --max words.
void RunGjNoise(PredictionEngine eng, string path, int max)
{
    var tok = new Regex("[a-zà-ÿœ]+", RegexOptions.Compiled);
    var run = eng.Tolerance;
    int keepBar = eng.ExactBar;
    long words = 0, bars = 0, top1 = 0, goldTop1Off = 0, goldTop1On = 0;
    var withJ = new long[2]; var left = new long[2];   // [bar of 8, bar of 3]
    var byLen = new SortedDictionary<int, long[]>();   // prefix length: bars, with a j- word (8), gold left (8), with a j- word (3), gold left (3)
    var sw = Stopwatch.StartNew();
    List<string> Bar(string typed, List<string> ctx, bool start, SoundPairs pairs, int n)
    {
        eng.Tolerance = pairs;
        eng.ExactBar = n;
        return Elision.Apply(eng.Predict(typed, ctx, n, start)).Take(n).Select(s => s.Word).ToList();
    }
    try
    {
        foreach (var line in File.ReadLines(path))
        {
            var toks = Tokens(tok, line);
            for (int j = 0; j < toks.Count; j++)
            {
                var tgt = toks[j];
                if (tgt.Length < 2 || tgt[0] != 'g' || !eng.Knows(tgt)) continue;
                var ctx = toks.GetRange(0, j);
                for (int p = 1; p <= tgt.Length; p++)
                {
                    var typed = tgt[..p];
                    var vs = SoundPairsInfo.GjVariants(typed);
                    if (vs.Count == 0) continue;
                    bars++;
                    if (!byLen.TryGetValue(Math.Min(p, 5), out var bl)) byLen[Math.Min(p, 5)] = bl = new long[5];
                    bl[0]++;
                    for (int b = 0; b < 2; b++)
                    {
                        int n = b == 0 ? keepBar : 3;
                        var off = Bar(typed, ctx, j == 0, run & ~SoundPairs.GJ, n);
                        var on = Bar(typed, ctx, j == 0, run | SoundPairs.GJ, n);
                        bool hasJ = on.Any(w => !off.Contains(w) && vs.Any(v => PhoneticKey.StripLower(w).StartsWith(PhoneticKey.StripLower(v), StringComparison.Ordinal)));
                        if (hasJ) { withJ[b]++; bl[1 + 2 * b]++; }
                        if (off.Any(w => Eq(w, tgt)) && !on.Any(w => Eq(w, tgt))) { left[b]++; bl[2 + 2 * b]++; }
                        if (b != 0) continue;
                        if (off.Count > 0 && on.Count > 0 && !string.Equals(off[0], on[0], StringComparison.Ordinal)) top1++;
                        if (off.Count > 0 && Eq(off[0], tgt)) goldTop1Off++;
                        if (on.Count > 0 && Eq(on[0], tgt)) goldTop1On++;
                    }
                }
                if (++words >= max) goto done;
            }
        }
    }
    finally { eng.Tolerance = run; eng.ExactBar = keepBar; }
done:
    sw.Stop();
    double nb = Math.Max(1, bars);
    Console.WriteLine($"gj noise: {words} g- words (from {Path.GetFileName(path)}), {bars} prefixes with an eligible g, {sw.ElapsedMilliseconds} ms\n");
    Console.WriteLine(FormattableString.Invariant(
        $"bar of {keepBar}: with a j- word {withJ[0]} ({100 * withJ[0] / nb:0.00} %)   gold left the bar {left[0]} ({100 * left[0] / nb:0.00} %)   top-1 changed {top1} ({100 * top1 / nb:0.00} %)   gold top-1 off {goldTop1Off} -> on {goldTop1On}"));
    Console.WriteLine(FormattableString.Invariant(
        $"bar of 3: with a j- word {withJ[1]} ({100 * withJ[1] / nb:0.00} %)   gold left the bar {left[1]} ({100 * left[1] / nb:0.00} %)"));
    foreach (var (len, a) in byLen)
    {
        double n = Math.Max(1, a[0]);
        Console.WriteLine(FormattableString.Invariant(
            $"  {(len >= 5 ? "5+" : len.ToString()),2} letters: n {a[0],6}   bar of {keepBar}: with a j- word {100 * a[1] / n,6:0.00} %, gold left {100 * a[2] / n,6:0.00} %   bar of 3: with a j- word {100 * a[3] / n,6:0.00} %, gold left {100 * a[4] / n,6:0.00} %"));
    }
}

// 0.13.0 --mute-e-noise (plan forgotten-mute-e, D46): each held-out word typed letter by letter after the words before it; at
// each prefix whose letters are no word and have a forgotten-e form (PhoneticKey.MuteEForms) — by case: a final m / n (nasal),
// c / g, s (→ z) and the plural « es » form — the prefixes whose key the e changes (the forms the block looks up); there the
// bar without and with the forgotten mute e, as a bar of 8 and a bar of 3 (ExactBar 3, as the keyboard sets it): a new word
// in the bar, the gold word pushed out of it, the top-1 changes. --max words.
void RunMuteENoise(PredictionEngine eng, string path, int max)
{
    var tok = new Regex("[a-zà-ÿœ]+", RegexOptions.Compiled);
    bool keepOn = eng.ForgottenMuteE;
    int keepBar = eng.ExactBar;
    long words = 0, prefixes = 0, withForm = 0, eligible = 0, top1 = 0, goldTop1Off = 0, goldTop1On = 0;
    var newWord = new long[2]; var left = new long[2];   // [bar of 8, bar of 3]
    string[] cases = { "nasal m/n", "c/g", "s -> z", "plural es" };
    var byCase = new long[cases.Length, 2];   // forms, key changed
    var sw = Stopwatch.StartNew();
    List<string> Bar(string typed, List<string> ctx, bool start, bool on, int n)
    {
        eng.ForgottenMuteE = on;
        eng.ExactBar = n;
        return Elision.Apply(eng.Predict(typed, ctx, n, start)).Take(n).Select(s => s.Word).ToList();
    }
    try
    {
        foreach (var line in File.ReadLines(path))
        {
            var toks = Tokens(tok, line);
            for (int j = 0; j < toks.Count; j++)
            {
                var tgt = toks[j];
                if (tgt.Length < 2 || !eng.Knows(tgt)) continue;
                var ctx = toks.GetRange(0, j);
                for (int p = 2; p <= tgt.Length; p++)
                {
                    var typed = tgt[..p];
                    prefixes++;
                    eng.ForgottenMuteE = true;
                    var (forms, kept) = eng.MuteEProbe(typed, j == 0);
                    if (forms.Count == 0) continue;
                    withForm++;
                    char last = typed[^1];
                    foreach (var f in forms)
                    {
                        int c = f.EndsWith("es", StringComparison.Ordinal) && last == 's' && f.Length == typed.Length + 1 ? 3
                              : last is 'm' or 'n' ? 0 : last is 'c' or 'g' ? 1 : last == 's' ? 2 : -1;
                        if (c < 0) continue;
                        byCase[c, 0]++;
                        if (kept.Contains(f)) byCase[c, 1]++;
                    }
                    if (kept.Count == 0) continue;
                    eligible++;
                    for (int b = 0; b < 2; b++)
                    {
                        int n = b == 0 ? keepBar : 3;
                        var off = Bar(typed, ctx, j == 0, false, n);
                        var on = Bar(typed, ctx, j == 0, true, n);
                        if (on.Any(w => !off.Contains(w))) newWord[b]++;
                        if (off.Any(w => Eq(w, tgt)) && !on.Any(w => Eq(w, tgt))) left[b]++;
                        if (b != 0) continue;
                        if (off.Count > 0 && on.Count > 0 && !string.Equals(off[0], on[0], StringComparison.Ordinal)) top1++;
                        if (off.Count > 0 && Eq(off[0], tgt)) goldTop1Off++;
                        if (on.Count > 0 && Eq(on[0], tgt)) goldTop1On++;
                    }
                }
                if (++words >= max) goto done;
            }
        }
    }
    finally { eng.ForgottenMuteE = keepOn; eng.ExactBar = keepBar; }
done:
    sw.Stop();
    double np = Math.Max(1, prefixes), ne = Math.Max(1, eligible);
    Console.WriteLine($"mute-e noise: {words} words (from {Path.GetFileName(path)}), {prefixes} prefixes of 2+ letters, {sw.ElapsedMilliseconds} ms\n");
    Console.WriteLine(FormattableString.Invariant(
        $"letters with a forgotten-e form (no word): {withForm} ({100 * withForm / np:0.00} %); key changed (looked up): {eligible} ({100 * eligible / np:0.00} %)"));
    for (int c = 0; c < cases.Length; c++)
        Console.WriteLine(FormattableString.Invariant(
            $"  {cases[c],-10}: forms {byCase[c, 0],7}, key changed {byCase[c, 1],7} ({100.0 * byCase[c, 1] / Math.Max(1, byCase[c, 0]):0.00} %)"));
    Console.WriteLine(FormattableString.Invariant(
        $"bar of {keepBar}: a new word {newWord[0]} ({100 * newWord[0] / ne:0.00} %)   gold pushed out {left[0]} ({100 * left[0] / ne:0.00} %)   top-1 changed {top1} ({100 * top1 / ne:0.00} %)   gold top-1 off {goldTop1Off} -> on {goldTop1On}"));
    Console.WriteLine(FormattableString.Invariant(
        $"bar of 3: a new word {newWord[1]} ({100 * newWord[1] / ne:0.00} %)   gold pushed out {left[1]} ({100 * left[1] / ne:0.00} %)"));
}

// ------------------------------------------------------------------ plan 10B: spelling indicator
// spelling-cases.json: [ { cat, text, expect: known|sounds|unknown|none|notred|notknown|nononsense, target?, among? } ]. Gates (plan 10B): no correct
// lexicon word red; SoundsLike recall on the phonetic misspellings >= 0.8; numbers, acronyms, names, elisions, hyphenated
// words and punctuation never red wrongly. The typed word is never printed by the app; here the cases are ours.
void RunSpelling(PredictionEngine eng, string path)
{
    var cases = JsonSerializer.Deserialize<List<SpellCase>>(File.ReadAllText(path), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
    cases = cases.Where(c => InSplit(c.Id)).ToList();   // 0.11.0: --split dev|test on the cases with an id
    Console.WriteLine($"{cases.Count} spelling cases\n");
    // 0.11.0 (plan dys-sound-tolerance): per « dys-* » category with a target: n, ≈, target among, first (Check order),
    // first with the words before (RankCorrections, two tiers)
    var dys = new SortedDictionary<string, int[]>(StringComparer.Ordinal);
    var byCat = new SortedDictionary<string, int[]>(StringComparer.Ordinal);   // per category: n, known, sounds, unknown, none, as expected
    int phon = 0, phonKnown = 0, phonSounds = 0, phonFirst = 0, phonAmong = 0, badRed = 0, inner = 0, innerRed = 0;
    var misses = new List<string>();
    var innerMarks = new int[4];
    int names = 0, namesKnown = 0, namesSounds = 0, starts = 0, startSounds = 0, startRed = 0;
    // 0.10.2 (glued words): the « glued » category (≈, the joined form among the candidates), and the ≈ list's top-1 for every
    // case with an intended correction among the candidates: the Check order vs ordered with the words before (RankCorrections)
    int glued = 0, gluedSounds = 0, gluedAmong = 0, listN = 0, listFreq = 0, listCtx = 0;
    // 0.11.0 (glued words follow-up): the new « glued-* » categories (not glued-neg): n, ≈, among; and the ≈ list top-1 of the
    // cases outside them (the 0.10.2 gate: the same lists as before these categories)
    var gluedNew = new SortedDictionary<string, int[]>(StringComparer.Ordinal);
    // 0.13.0 (plan forgotten-mute-e, D46): the « mute-e* » categories — n, ≈, the target / among in the candidates, a « never »
    // word offered (target 0); printed only when such cases exist
    var muteE = new SortedDictionary<string, int[]>(StringComparer.Ordinal);
    int oldN = 0, oldFreq = 0, oldCtx = 0;
    var tokRx = new Regex("[a-zà-ÿœ]+", RegexOptions.Compiled);
    foreach (var c in cases)
    {
        // every finished word along the text is judged as the keyboard shows it while typing (« www. » before « ecole »…);
        // the words before the last are correct by construction: any red there is a wrong red
        var (states, w) = SpellingIndicator.Scan(c.Text);
        int nInner = w is { After: not '\0' } ? states.Count - 1 : states.Count;
        for (int s = 0; s < nInner; s++)
        {
            var im = SpellingIndicator.Finished(states[s], x => eng.Check(x));
            inner++; innerMarks[(int)im]++;
            if (im == SpellingMark.Unknown) { innerRed++; misses.Add($"  (inner) red on « {states[s].Word} » after '{states[s].After}' in « {c.Text.TrimEnd()} »"); }
        }
        SpellingMark mark = SpellingMark.None;
        SpellingCheck chk = SpellingCheck.Unknown;
        if (w is { } fw)
        {
            if (fw.After == '\0') mark = SpellingIndicator.Typing(fw, x => eng.KnowsForMark(x, fw.SentenceStart));   // 0.8.3: as the keyboard
            else mark = SpellingIndicator.Finished(fw, x => chk = eng.Check(x));
        }
        bool ok = c.Expect switch
        {
            "known" => mark == SpellingMark.Known,
            "sounds" => mark == SpellingMark.SoundsLike,
            "unknown" => mark == SpellingMark.Unknown,
            "none" => mark == SpellingMark.None,
            "notknown" => mark != SpellingMark.Known,   // 0.8.3: a lexicon form the spelling reference does not have (« yeah »)
            // 0.10.2 review (glued-neg): whatever the mark, no nonsense joined form among the ≈ candidates (« sai » → s'e)
            "nononsense" => !chk.Candidates.Any(NonsenseJoined),
            _ => mark != SpellingMark.Unknown,   // notred
        };
        if (!byCat.TryGetValue(c.Cat, out var a)) byCat[c.Cat] = a = new int[6];
        int col = mark switch { SpellingMark.Known => 1, SpellingMark.SoundsLike => 2, SpellingMark.Unknown => 3, _ => 4 };
        a[0]++; a[col]++; if (ok) a[5]++;
        // a wrong red: a case that must never be red (a correct word, number, acronym, name, elision, hyphen, punctuation);
        // a misspelling shown red instead of ≈ is a recall miss, not a wrong red
        if (c.Expect is "known" or "none" or "notred" && mark == SpellingMark.Unknown) badRed++;
        // plan 10C: names (with the pack: ✓, never ≈ nor ?) and misspellings at a sentence start (« Maizon » ≈ maison)
        if (c.Cat is "name" or "name-pack") { names++; if (mark == SpellingMark.Known) namesKnown++; if (mark == SpellingMark.SoundsLike) namesSounds++; }
        if (c.Cat == "start-fault") { starts++; if (mark == SpellingMark.SoundsLike) startSounds++; if (mark == SpellingMark.Unknown) startRed++; }
        if (c.Cat == "glued")
        {
            glued++;
            if (mark == SpellingMark.SoundsLike) gluedSounds++;
            if (mark == SpellingMark.SoundsLike && c.Among != null && chk.Candidates.Contains(c.Among, StringComparer.Ordinal)) gluedAmong++;
        }
        if (c.Cat.StartsWith("mute-e", StringComparison.Ordinal))
        {
            if (!muteE.TryGetValue(c.Cat, out var me)) muteE[c.Cat] = me = new int[4];
            me[0]++;
            if (mark == SpellingMark.SoundsLike) me[1]++;
            if ((c.Target ?? c.Among) is { } mw && chk.Candidates.Contains(mw, StringComparer.Ordinal)) me[2]++;
            if (c.Never is { } nv && chk.Candidates.Any(nv.Contains)) { me[3]++; misses.Add($"  (mute-e) a never word offered in « {c.Text.TrimEnd()} »"); }
        }
        bool newGlued = c.Cat.StartsWith("glued-", StringComparison.Ordinal) && c.Cat != "glued-neg";
        if (newGlued)
        {
            if (!gluedNew.TryGetValue(c.Cat, out var g)) gluedNew[c.Cat] = g = new int[3];
            g[0]++;
            if (mark == SpellingMark.SoundsLike) g[1]++;
            if (mark == SpellingMark.SoundsLike && c.Among != null && chk.Candidates.Contains(c.Among, StringComparer.Ordinal)) g[2]++;
        }
        if (c.Cat.StartsWith("dys-", StringComparison.Ordinal) && c.Target is { } dt)
        {
            if (!dys.TryGetValue(c.Cat, out var d)) dys[c.Cat] = d = new int[5];
            d[0]++;
            if (mark == SpellingMark.SoundsLike)
            {
                d[1]++;
                if (chk.Candidates.Contains(dt, StringComparer.Ordinal))
                {
                    d[2]++;
                    if (chk.Candidates[0] == dt) d[3]++;
                    var before = Tokens(tokRx, c.Text);
                    if (before.Count > 0) before.RemoveAt(before.Count - 1);
                    if (w is { } dw && eng.RankCorrections(chk.Candidates, before, dw.Word, chk.Tolerant)[0] == dt) d[4]++;
                }
            }
        }
        if (mark == SpellingMark.SoundsLike && (c.Target ?? c.Among) is { } want && chk.Candidates.Contains(want, StringComparer.Ordinal) && w is { } lw)
        {
            var before = Tokens(tokRx, c.Text);
            if (before.Count > 0) before.RemoveAt(before.Count - 1);
            listN++;
            if (chk.Candidates[0] == want) listFreq++;
            bool ctxTop = eng.RankCorrections(chk.Candidates, before, lw.Word, chk.Tolerant)[0] == want;
            if (ctxTop) listCtx++;
            if (!newGlued) { oldN++; if (chk.Candidates[0] == want) oldFreq++; if (ctxTop) oldCtx++; }
        }
        if (c.Cat == "phonetic")
        {
            phon++;
            if (mark == SpellingMark.Known) phonKnown++;
            if (mark == SpellingMark.SoundsLike)
            {
                phonSounds++;
                if (c.Target != null && string.Equals(chk.Candidate, c.Target, StringComparison.Ordinal)) phonFirst++;
                if (c.Target != null && chk.Candidates.Contains(c.Target, StringComparer.Ordinal)) phonAmong++;
            }
        }
        // a name shown ≈ (only at a sentence start) is not wrong, but worth seeing
        if (ok && c.Cat == "name" && mark != SpellingMark.None)
            misses.Add($"  (info) {c.Cat,-6} {mark,-10} « {c.Text.TrimEnd()} »" + (chk.Candidates.Count > 0 ? $" ≈ {string.Join(", ", chk.Candidates)}" : ""));
        if (!ok) misses.Add($"  {c.Cat,-10} expect {c.Expect,-7} got {mark,-10} « {c.Text.TrimEnd()} »" +
                            (chk.Candidates.Count > 0 ? $" ≈ {string.Join(", ", chk.Candidates)}" : ""));
    }
    Console.WriteLine($"{"category",-11} {"cases",5} {"✓",5} {"≈",5} {"?",5} {"none",5} {"as expected",12}");
    foreach (var (cat, a) in byCat)
        Console.WriteLine($"{cat,-11} {a[0],5} {a[1],5} {a[2],5} {a[3],5} {a[4],5} {a[5],7}/{a[0]}");
    if (misses.Count > 0) Console.WriteLine("\nnot as expected (and the names that got a mark):\n" + string.Join("\n", misses));
    // speed: Check over every case word, 200 rounds (the app does one per finished word, on the UI thread)
    var words = cases.Select(c => SpellingIndicator.LastWord(c.Text)?.Word).Where(x => x != null).Cast<string>().ToList();
    foreach (var x in words) eng.Check(x);
    var times = new List<double>(words.Count * 200);
    GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
    int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
    long alloc0 = GC.GetAllocatedBytesForCurrentThread();
    for (int r = 0; r < 200; r++)
        foreach (var x in words)
        {
            long t0 = Stopwatch.GetTimestamp();
            eng.Check(x);
            times.Add((Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency);
        }
    long alloc = GC.GetAllocatedBytesForCurrentThread() - alloc0;
    int dg0 = GC.CollectionCount(0) - g0, dg1 = GC.CollectionCount(1) - g1, dg2 = GC.CollectionCount(2) - g2;
    int over1 = times.Count(t => t > 1.0);
    times.Sort();
    double mean = times.Count == 0 ? 0 : times.Average(), p99 = times.Count == 0 ? 0 : times[(int)(times.Count * 0.99)], worst = times.Count == 0 ? 0 : times[^1];
    Console.WriteLine(FormattableString.Invariant($"\ngates: wrong reds {badRed} (target 0); SoundsLike recall on phonetic misspellings {phonSounds}/{phon} = {phonSounds / (double)Math.Max(1, phon):0.000} (target >= 0.8; {phonSounds}/{phon - phonKnown} = {phonSounds / (double)Math.Max(1, phon - phonKnown):0.000} without the {phonKnown} that are lexicon forms), intended word first {phonFirst}/{phon}, among the candidates {phonAmong}/{phon}"));
    Console.WriteLine(FormattableString.Invariant($"names (plan 10C): {names} cases, ✓ {namesKnown}, ≈ {namesSounds} (target 0 with the pack); sentence-start misspellings: {startSounds}/{starts} ≈ = recall {startSounds / (double)Math.Max(1, starts):0.000}, red {startRed} (a capitalised word is never red)"));
    if (glued > 0)
        Console.WriteLine(FormattableString.Invariant($"glued words (0.10.2): {glued} cases, ≈ {gluedSounds}/{glued} = {gluedSounds / (double)glued:0.000}, joined form among the candidates {gluedAmong}/{glued} = {gluedAmong / (double)glued:0.000}"));
    foreach (var (cat, d) in dys)
        Console.WriteLine(FormattableString.Invariant($"{cat} (0.11.0): {d[0]} cases, ≈ {d[1]}/{d[0]} = {d[1] / (double)d[0]:0.000}, target among {d[2]}/{d[0]} = {d[2] / (double)d[0]:0.000}, first (Check order) {d[3]}/{d[0]} = {d[3] / (double)d[0]:0.000}, first with the words before {d[4]}/{d[0]} = {d[4] / (double)d[0]:0.000}"));
    if (listN > 0)
        Console.WriteLine(FormattableString.Invariant($"≈ list top-1 (the intended correction, {listN} lists): Check order {listFreq}/{listN} = {listFreq / (double)listN:0.000}, with the words before {listCtx}/{listN} = {listCtx / (double)listN:0.000}"));
    foreach (var (cat, me) in muteE)
        Console.WriteLine(FormattableString.Invariant($"{cat} (0.13.0): {me[0]} cases, ≈ {me[1]}/{me[0]} = {me[1] / (double)me[0]:0.000}, target among the candidates {me[2]}/{me[0]}, never words offered {me[3]} (target 0)"));
    foreach (var (cat, g) in gluedNew)
        Console.WriteLine(FormattableString.Invariant($"{cat} (0.11.0): {g[0]} cases, ≈ {g[1]}/{g[0]} = {g[1] / (double)g[0]:0.000}, among the candidates {g[2]}/{g[0]} = {g[2] / (double)g[0]:0.000}"));
    if (gluedNew.Count > 0 && oldN > 0)
        Console.WriteLine(FormattableString.Invariant($"≈ list top-1 without the 0.11.0 glued categories ({oldN} lists): Check order {oldFreq}/{oldN} = {oldFreq / (double)oldN:0.000}, with the words before {oldCtx}/{oldN} = {oldCtx / (double)oldN:0.000}"));
    Console.WriteLine(FormattableString.Invariant($"every finished word before the last: {inner} judged (✓ {innerMarks[1]}, ≈ {innerMarks[2]}, ? {innerMarks[3]}, none {innerMarks[0]}); wrong reds there {innerRed} (target 0)"));
    Console.WriteLine(FormattableString.Invariant($"Check: mean {mean * 1000:0.0} µs, p99 {p99 * 1000:0.0} µs, max {worst:0.000} ms over {times.Count} calls; {over1} calls > 1 ms; GC during the loop gen0 {dg0} gen1 {dg1} gen2 {dg2}; {alloc / (double)Math.Max(1, times.Count):0} bytes allocated per call (timing list included)"));
}

// ------------------------------------------------------------------ helpers
// 0.11.0: --split dev|test|all for the cases that carry an id (even = dev, odd = test); a case without one is always in
bool InSplit(int? id) => ArgS("--split") is not ("dev" or "test") || id is not int n || (n % 2 == 0) == (ArgS("--split") == "dev");
static int RankOf(IReadOnlyList<Suggestion> s, string word)
{ for (int i = 0; i < s.Count; i++) if (Eq(s[i].Word, word)) return i + 1; return 0; }
// a curated case's bar as the keyboard shows it (elisions with their apostrophe): empty "typed" = the next word; 0.11.0 (plan
// hyphen-names) a context ending with a glued « - » (« je vais à Saint- ») is asked as after « head- » (PredictAfterHyphen,
// the inversion t of « va-t » kept bare); with --no-hyphen that is Predict / PredictNext exactly
static IReadOnlyList<Suggestion> CaseBar(PredictionEngine eng, string? context, string? typed, int k)
{
    var ctxArr = context is null ? null : new[] { context };
    if (HyphenOf(context) is { } h)
        return Elision.Apply(eng.PredictAfterHyphen(h.Head, typed ?? "", ctxArr, k, false, h.Neutral), afterHyphen: true);
    return Elision.Apply(string.IsNullOrEmpty(typed) ? eng.PredictNext(ctxArr, k) : eng.Predict(typed, ctxArr, k, AtStart(context)));
}
// 0.12.0 (plan teacher-feedback-0.12 I2): a curated case's bar below « Proposer des mots après N lettres »: nothing with no
// letter typed, else the same-sound words only (as the bar shows them)
static IReadOnlyList<Suggestion> MinBar(PredictionEngine eng, string? context, string? typed, int k)
{
    var t = (typed ?? "").Trim();
    if (t.Length == 0) return Array.Empty<Suggestion>();
    return Elision.Apply(eng.PredictSameSoundOnly(t, context is null ? null : new[] { context }, k, AtStart(context)));
}
// 0.11.0: the head before a context's final « - » (HyphenHead, as the keyboard's tracker finds it) and whether its capital
// says nothing about a name
static (string Head, bool Neutral)? HyphenOf(string? context)
{
    if (context is null || context.Length < 2 || context[^1] != '-' || !HyphenHead.Find(context, context.Length - 1, 0, out int s)) return null;
    return (context[s..^1], HyphenHead.NeutralBefore(context, s, 0));
}
// a curated case typed at a sentence start: no context, or a context ending with . ! ? …
static bool AtStart(string? context) => context is null || context.TrimEnd().Length == 0 || ".!?…".IndexOf(context.TrimEnd()[^1]) >= 0;
static bool Eq(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
// 0.10.2 review: a joined form no French text writes — a one-letter main word but a / à / y, or « au » / « aux » after a bare
// form that is not qu' jusqu' lorsqu' puisqu'
// 0.11.0 (glued words follow-up): or « et » / « ou » after a bare form (« c'et », « m'et », « s'et »: corpus noise)
static bool NonsenseJoined(string w) =>
    Elision.IsJoined(w, out var bare, out var main) &&
    (main.Length == 1 && main.ToLowerInvariant() is not ("a" or "à" or "y") ||
     main.ToLowerInvariant() is "au" or "aux" && !bare.ToLowerInvariant().EndsWith("qu", StringComparison.Ordinal) ||
     main.ToLowerInvariant() is "et" or "ou");
// 0.11.0 (plan hyphen-names, review): after « head- » a tile also hits when the head and it write the intended word (« être »
// after « peut- » writes « peut-être »; « Nicolas » after « Saint- » writes « Saint-Nicolas », not after « saint- »)
static int RankInBar(IReadOnlyList<Suggestion> s, string word, string? context)
{
    if (HyphenOf(context) is not { } h) return RankOfCase(s, word);
    bool cased = word.Any(char.IsUpper);
    bool Same(string a) => cased ? string.Equals(a, word, StringComparison.Ordinal) : Eq(a, word);
    for (int i = 0; i < s.Count; i++) if (Same(s[i].Word) || Same(h.Head + "-" + s[i].Word)) return i + 1;
    return 0;
}
// curated cases: an intended word with a capital (a personal name, plan 10 Q13) must come with it
static int RankOfCase(IReadOnlyList<Suggestion> s, string word)
{
    if (!word.Any(char.IsUpper)) return RankOf(s, word);
    for (int i = 0; i < s.Count; i++) if (string.Equals(s[i].Word, word, StringComparison.Ordinal)) return i + 1;
    return 0;
}
static void Bump(Dictionary<string, Stat> a, string key, int rank, int k)
{ var s = a.TryGetValue(key, out var v) ? v : new Stat(); s.Add(rank, k); a[key] = s; }
static string Grade(Stat s)
{ double hit = s.Hit / (double)s.N, top1 = s.Top1 / (double)s.N; return hit >= 0.85 && top1 >= 0.55 ? "GOOD" : hit >= 0.65 ? "FAIR" : "POOR"; }
static string Trunc(string s, int n) => s.Length <= n ? s : s[..n] + "…";

/// <param name="Also">0.10.2: a second word that must be in the 8 as well (exact-not-first: the typed word behind the
/// agreeing homophone).</param>
/// <param name="Id">0.11.0: the case's number in a generated set (even = dev, odd = test, <c>--split</c>).</param>
/// <param name="MinLetters">0.12.0: the case is asked as below « Proposer des mots après N lettres » with this N.</param>
/// <param name="Never">0.12.0: words that must not be in the case's bar (« mai » → never « même »).</param>
/// <param name="SoundPairs">0.12.x (plan sound-key-vowels): the case's own « Sons que l'élève confond » (<c>--sound-pairs</c>
/// syntax: « chj », « chj,ee,uou »…), else the run's.</param>
record Case(string Category, string? Context, string Typed, string Intended, string? Also = null, int? Id = null,
            int? MinLetters = null, string[]? Never = null, string? SoundPairs = null);
/// <param name="Among">0.10.2 (glued words): a correction that must be among the ≈ candidates (not necessarily first).</param>
/// <param name="Never">0.13.0 (plan forgotten-mute-e): words that must not be among the ≈ candidates (the « mute-e* » categories).</param>
record SpellCase(string Cat, string Text, string Expect, string? Target, string? Among = null, int? Id = null, string[]? Never = null);
struct Stat
{
    public int N, Top1, Hit; public double Mrr;
    public void Add(int rank, int k) { N++; if (rank == 1) Top1++; if (rank is > 0 && rank <= k) Hit++; if (rank > 0) Mrr += 1.0 / rank; }
}
