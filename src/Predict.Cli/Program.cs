using System.Diagnostics;
using Predict.Core;

// usage: Predict.Cli <prediction.sqlite> [--bench | --bench-user | --cold | typed ...]
//        plan 11 (10D-1): --probe [--grammar <grammar.sqlite>] [--grammar-off] "context|typed[|start]" ("context|" = next word);
//        --bench-grammar [<grammar.sqlite>]  speed with the agreement term on / off;
//        --mem-grammar [<grammar.sqlite>]    memory of the grammar lexicon load in this fresh process (run it 3 times)
//        0.10.2 (plan exact-typed-word): --exact off|present|first [--exact-margin F] for --probe and --bench;
//        --bench-exact [--grammar <g>] [--names <folder>]  speed of the rule (2 000 grammar-context queries typed as words)
//        0.10.2 (glued words): --splits / --no-splits [--w-split F] [--split-known 0|1] for --probe and --bench;
//        --bench-split [--grammar <g>] [--names <folder>]  speed of the split pass (off / on) and of RankCorrections
//        0.11.0 (glued words follow-up): --est / --no-est, --split3 / --no-split3, --expr / --no-expr, --expr-b2 / --no-expr-b2,
//        --est-known 0|1, --w-split3 F, --w-expr F for --probe and --bench (--bench-split: the 0.11.0 kinds follow Splits)
//        0.11.0 (plan dys-sound-tolerance): --sound-pairs none|chj|chj,fv,kg,td,pb|all5 [--w-tolerant F] [--tolerant-from N]
//        [--tolerant-check-from N] for --probe and --bench; 0.12.x (plan sound-key-vowels): also ee, uou, all7 (default chj, ee),
//        [--w-tolerant-vowel F] [--vowel-anchor] (the regression anchor, see Predict.Eval); 0.13.0 (plan gj-letter, D44): also gj,
//        all8 (« g / j (lettre) »), [--w-tolerant-letter F] [--gj-from N]
//        0.13.0 (plan lone-final-e): --lone-e-anchor (any mode, read before the load: no finished-word reading below N and
//        in the ≈ list, see Predict.Eval); --bench-sound adds a « lone-e » group
//        --bench-sound [--grammar <g>] [--names <folder>] [--dys <dys-sound folder>]  speed with the pairs none / chj / chj+ee /
//        chj+ee+gj / all seven; 0.13.0 (plan gj-letter): a « g » group (letters with an eligible g, « g » included) off / on
//        0.11.2 (same-sound words): --same-sound off|inbar|afterfirst|first [--same-sound-from N] [--same-sound-first-from N]
//        [--same-sound-floor F] [--same-sound-max N] for --probe and --bench; 0.13.0 (plan same-sound-first, D43): first is the
//        default, [--sound-first-from N] [--sound-first-margin F|inf] [--sound-first-max N] [--sound-first-floor F]
//        0.12.0 (plan teacher-feedback-0.12 I2): --probe --min-letters N  below N letters the same-sound words only
//        (PredictSameSoundOnly), nothing with no letter
//        0.13.0 (plan below-n-elided): --below-splits 0|1 [--below-split-max N] for --probe and --bench (the elided forms of the
//        below-N bar, « cè » → c'est); --below-joined  every admitted elided form with its sound key and corpus count
//        0.13.0 (plan forgotten-mute-e, D46): --mute-e 0|1 [--w-tolerant-mute-e F] for --probe and --bench (the words of the
//        letters with a forgotten mute e, « fam » → femme: PredictionEngine.ForgottenMuteE / WTolerantMuteE); --bench-sound adds
//        a « mute-e » group (Predict, PredictSameSoundOnly and Check, off / on)
//        0.11.0 (plan offensive-words): --exclusions <fr.txt>|none (any mode; default: the list next to the database;
//        --grammar expands it as the app does); --mem-exclusions [--grammar <g>]  load time and memory of the list;
//        the exhaustive probe is Predict.Eval --probe-exclusions
//        0.11.0 (plan negation): --bench-negation [--grammar <g>] [--names <folder>]  speed of the « ne » detector (clause + MissingNe)
Console.OutputEncoding = System.Text.Encoding.UTF8;
var db = args.Length > 0 ? args[0] : "Data.Build/out/prediction.sqlite";
// 0.13.0 (plan lone-final-e): the regression anchor is process-wide and read by the load
if (args.Contains("--lone-e-anchor")) PhoneticKey.LoneEAnchor = true;
var sw = Stopwatch.StartNew();
using var engine = PredictionEngine.Load(db);
sw.Stop();
Console.WriteLine($"loaded {engine.Count} words in {sw.ElapsedMilliseconds} ms; context={engine.HasContext}");
Console.WriteLine(PhoneticKey.LoneEAnchor ? "lone e: anchor (no finished-word reading)"
    : $"lone e: {engine.LoneEInfo.Entries} entries read otherwise below N and in the ≈ list ({engine.LoneEInfo.SchoolPhon} pronunciations with a schwa: ce, re; {engine.LoneEInfo.LegacyKeys} spellings on their 0.12 key)"
      + $": {string.Join(" ", engine.LoneESpellings().Changed)} | 0.12 key: {string.Join(" ", engine.LoneESpellings().Legacy)}");
// 0.11.0 (plan offensive-words A4): the « mots exclus » — the engine's own (next to the database), « --exclusions none »
// (A/B, benches) or another file; counts only, never a word
if (Array.IndexOf(args, "--exclusions") is var xi && xi >= 0 && xi + 1 < args.Length)
    engine.Excluded = args[xi + 1] == "none" ? ExcludedWords.Empty : ExcludedWords.FromFile(args[xi + 1], engine);
Console.WriteLine((engine.Excluded.IsEmpty ? "excluded: none" : FormattableString.Invariant($"excluded: {engine.Excluded.Describe()}, {engine.ExclusionsLoadMs:0.0} ms")) + "\n");
string OptAfter(string name, string def) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal) ? args[i + 1] : def; }
const string DefaultGrammar = "Data.Build/out/grammar.sqlite";
static ExactTypedMode ParseExact(string s) => s switch
{
    "off" => ExactTypedMode.Off, "present" => ExactTypedMode.Present, "first" => ExactTypedMode.First,
    _ => throw new ArgumentException("--exact off|present|first: " + s),
};
// 0.10.2: the exact typed word rule for --probe and --bench (default: the engine's)
engine.ExactTyped = ParseExact(OptAfter("--exact", engine.ExactTyped.ToString().ToLowerInvariant()));
engine.ExactMargin = double.Parse(OptAfter("--exact-margin", engine.ExactMargin.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                                  System.Globalization.CultureInfo.InvariantCulture);
if (args.Contains("--exact") || args.Contains("--exact-margin"))
    Console.WriteLine(FormattableString.Invariant($"exact typed word: {engine.ExactTyped}, margin {engine.ExactMargin}, bar {engine.ExactBar}\n"));
// 0.10.2 (glued words): --splits / --no-splits, --w-split F, --split-known 0|1 for --probe and --bench
if (args.Contains("--splits")) engine.Splits = true;
if (args.Contains("--no-splits")) engine.Splits = false;
engine.WSplit = double.Parse(OptAfter("--w-split", engine.WSplit.ToString(System.Globalization.CultureInfo.InvariantCulture)), System.Globalization.CultureInfo.InvariantCulture);
if (OptAfter("--split-known", "") is { Length: > 0 } sk) engine.SplitKnown = sk != "0";
engine.SplitMinCount = int.Parse(OptAfter("--split-min", engine.SplitMinCount.ToString()));
if (args.Contains("--splits") || args.Contains("--no-splits") || args.Contains("--w-split") || args.Contains("--split-known"))
    Console.WriteLine(FormattableString.Invariant($"glued words: splits {(engine.Splits ? "on" : "off")}, WSplit {engine.WSplit}, SplitMax {engine.SplitMax}, from {engine.SplitFrom}, known {engine.SplitKnown}\n"));

// 0.11.0 (plan glued-words-followup.md): the new glued kinds for --probe and --bench (default: the engine's)
if (args.Contains("--est")) engine.EstSplits = true;
if (args.Contains("--no-est")) engine.EstSplits = false;
if (args.Contains("--split3")) engine.Split3 = true;
if (args.Contains("--no-split3")) engine.Split3 = false;
if (args.Contains("--expr")) engine.Expressions = true;
if (args.Contains("--no-expr")) engine.Expressions = false;
if (args.Contains("--expr-b2")) engine.ExprB2 = true;
if (args.Contains("--no-expr-b2")) engine.ExprB2 = false;
if (OptAfter("--est-known", "") is { Length: > 0 } ek) engine.EstFromKnown = ek != "0";
engine.WSplit3 = double.Parse(OptAfter("--w-split3", engine.WSplit3.ToString(System.Globalization.CultureInfo.InvariantCulture)), System.Globalization.CultureInfo.InvariantCulture);
engine.WExpr = double.Parse(OptAfter("--w-expr", engine.WExpr.ToString(System.Globalization.CultureInfo.InvariantCulture)), System.Globalization.CultureInfo.InvariantCulture);
if (new[] { "--est", "--no-est", "--split3", "--no-split3", "--expr", "--no-expr", "--expr-b2", "--no-expr-b2", "--est-known", "--w-split3", "--w-expr" }.Any(args.Contains))
    Console.WriteLine(FormattableString.Invariant($"glued words follow-up: est {(engine.EstSplits ? "on" : "off")} (from known {engine.EstFromKnown}), three words {(engine.Split3 ? "on" : "off")} (WSplit3 {engine.WSplit3}), expressions {(engine.Expressions ? "on" : "off")} (WExpr {engine.WExpr}, B2 {engine.ExprB2})\n"));

// 0.11.0 (plan dys-sound-tolerance): the pupil's confused sounds for --probe and --bench (default: the engine's)
if (OptAfter("--sound-pairs", "") is { Length: > 0 } sp) engine.Tolerance = SoundPairsInfo.Parse(sp);
engine.WTolerant = double.Parse(OptAfter("--w-tolerant", engine.WTolerant.ToString(System.Globalization.CultureInfo.InvariantCulture)), System.Globalization.CultureInfo.InvariantCulture);
engine.TolerantFrom = int.Parse(OptAfter("--tolerant-from", engine.TolerantFrom.ToString()));
engine.TolerantCheckFrom = int.Parse(OptAfter("--tolerant-check-from", engine.TolerantCheckFrom.ToString()));
// 0.12.x (plan sound-key-vowels): the vowel pairs' penalty and the regression anchor
engine.WTolerantVowel = double.Parse(OptAfter("--w-tolerant-vowel", engine.WTolerantVowel.ToString(System.Globalization.CultureInfo.InvariantCulture)), System.Globalization.CultureInfo.InvariantCulture);
if (args.Contains("--vowel-anchor")) engine.VowelAnchor = true;
// 0.13.0 (plan gj-letter, D44): « g / j (lettre) »'s penalty and its first letter
engine.WTolerantLetter = double.Parse(OptAfter("--w-tolerant-letter", engine.WTolerantLetter.ToString(System.Globalization.CultureInfo.InvariantCulture)), System.Globalization.CultureInfo.InvariantCulture);
engine.GjFrom = int.Parse(OptAfter("--gj-from", engine.GjFrom.ToString()));
if (args.Contains("--sound-pairs") || args.Contains("--w-tolerant") || args.Contains("--tolerant-from") || args.Contains("--tolerant-check-from")
    || args.Contains("--w-tolerant-vowel") || args.Contains("--vowel-anchor") || args.Contains("--w-tolerant-letter") || args.Contains("--gj-from"))
    Console.WriteLine(FormattableString.Invariant($"sound pairs: {SoundPairsInfo.Describe(engine.Tolerance)}, WTolerant {engine.WTolerant}, WTolerantVowel {engine.WTolerantVowel}{(engine.VowelAnchor ? " (vowel anchor)" : "")}, from {engine.TolerantFrom}, check from {engine.TolerantCheckFrom}, max swaps {engine.TolerantMaxSwaps}")
                      + ((engine.Tolerance & SoundPairs.GJ) != 0 || args.Contains("--w-tolerant-letter") || args.Contains("--gj-from")
                          ? FormattableString.Invariant($", WTolerantLetter {engine.WTolerantLetter}, gj from {engine.GjFrom}") : "") + "\n");

// 0.11.2 (same-sound words) for --probe and --bench (default: the engine's)
if (OptAfter("--same-sound", "") is { Length: > 0 } ss)
    engine.SameSoundMode = ss switch
    {
        "off" => SameSoundPlacement.Off, "inbar" => SameSoundPlacement.InBar, "afterfirst" => SameSoundPlacement.AfterFirst,
        "first" => SameSoundPlacement.First,
        _ => throw new ArgumentException("--same-sound off|inbar|afterfirst|first: " + ss),
    };
engine.SameSoundFrom = int.Parse(OptAfter("--same-sound-from", engine.SameSoundFrom.ToString()));
engine.SameSoundFirstFrom = int.Parse(OptAfter("--same-sound-first-from", engine.SameSoundFirstFrom.ToString()));
engine.SameSoundFloor = double.Parse(OptAfter("--same-sound-floor", engine.SameSoundFloor.ToString(System.Globalization.CultureInfo.InvariantCulture)), System.Globalization.CultureInfo.InvariantCulture);
engine.SameSoundMax = int.Parse(OptAfter("--same-sound-max", engine.SameSoundMax.ToString()));
// 0.13.0 (plan same-sound-first, D43): the block first (the default mode)
engine.SoundFirstFrom = int.Parse(OptAfter("--sound-first-from", engine.SoundFirstFrom.ToString()));
if (OptAfter("--sound-first-margin", "") is { Length: > 0 } sfm)
    engine.SoundFirstMargin = sfm == "inf" ? double.PositiveInfinity : double.Parse(sfm, System.Globalization.CultureInfo.InvariantCulture);
engine.SoundFirstMax = int.Parse(OptAfter("--sound-first-max", engine.SoundFirstMax.ToString()));
engine.SoundFirstFloor = double.Parse(OptAfter("--sound-first-floor", engine.SoundFirstFloor.ToString(System.Globalization.CultureInfo.InvariantCulture)), System.Globalization.CultureInfo.InvariantCulture);
if (new[] { "--same-sound", "--same-sound-from", "--same-sound-first-from", "--same-sound-floor", "--same-sound-max",
            "--sound-first-from", "--sound-first-margin", "--sound-first-max", "--sound-first-floor" }.Any(args.Contains))
    Console.WriteLine(FormattableString.Invariant($"same-sound words: {engine.SameSoundMode}, from {engine.SameSoundFrom}, first from {engine.SameSoundFirstFrom}, floor {engine.SameSoundFloor} per million, max {engine.SameSoundMax}")
                      + (engine.SameSoundMode == SameSoundPlacement.First
                          ? FormattableString.Invariant($"; block first from {engine.SoundFirstFrom}, margin {engine.SoundFirstMargin}, page-1 max {engine.SoundFirstMax}, page-1 floor {engine.SoundFirstFloor}") : "") + "\n");

// 0.13.0 (plan below-n-elided): the elided forms of the finished-word same-sound group (« cè » → c'est) for --probe and
// --bench; --below-joined prints every admitted form (the reviewer's list) and stops
if (OptAfter("--below-splits", "") is { Length: > 0 } bsp) engine.SameSoundOnlySplits = bsp != "0";
engine.SameSoundOnlySplitMax = int.Parse(OptAfter("--below-split-max", engine.SameSoundOnlySplitMax.ToString()));
if (args.Contains("--below-splits") || args.Contains("--below-split-max"))
    Console.WriteLine($"below-N elided forms: {(engine.SameSoundOnlySplits ? "on" : "off")}, max {engine.SameSoundOnlySplitMax}\n");
// 0.13.0 (plan forgotten-mute-e, D46): the forgotten mute e for --probe and --bench (default: the engine's, on)
if (OptAfter("--mute-e", "") is { Length: > 0 } mev) engine.ForgottenMuteE = mev != "0";
engine.WTolerantMuteE = double.Parse(OptAfter("--w-tolerant-mute-e", engine.WTolerantMuteE.ToString(System.Globalization.CultureInfo.InvariantCulture)), System.Globalization.CultureInfo.InvariantCulture);
if (args.Contains("--mute-e") || args.Contains("--w-tolerant-mute-e"))
    Console.WriteLine(FormattableString.Invariant($"forgotten mute e: {(engine.ForgottenMuteE ? "on" : "off")}, WTolerantMuteE {engine.WTolerantMuteE}, ≈ slots {engine.MuteECheckSlots}\n"));
if (args.Contains("--below-joined"))
{
    var rows = engine.BelowJoinedRows();
    Console.WriteLine($"below-N elided forms admitted: {rows.Count} (key, vowel nibbles, corpus count)");
    foreach (var r in rows) Console.WriteLine($"  {r.Key,-8} {r.Vowels,-4} {r.Written,-16} {r.Count,8}");
    return;
}

// 0.11.0 (plan hyphen-names): the compounds after a typed hyphen and the compound name slot, for --probe and --bench
if (args.Contains("--no-hyphen")) engine.HyphenCompounds = false;
if (args.Contains("--no-compound-slot")) engine.CompoundNameSlot = false;
engine.HyphenMax = int.Parse(OptAfter("--hyphen-max", engine.HyphenMax.ToString()));
if (args.Contains("--no-hyphen") || args.Contains("--no-compound-slot") || args.Contains("--hyphen-max"))
    Console.WriteLine($"hyphen compounds {(engine.HyphenCompounds ? "on" : "off")} (max {engine.HyphenMax}), compound name slot {(engine.CompoundNameSlot ? "on" : "off")}\n");

if (args.Contains("--bench-hyphen"))
{
    // 0.11.0: the speed of PredictAfterHyphen as the keyboard asks it (k = 11 with letters, 9 for the next word): heads of
    // common compounds and names typed with 0–3 letters after the hyphen, in « je vais à » / no context; 200 warm-up queries,
    // 3 rounds of 2 000, with the grammar (and the names pack with --names). Gate: p95 < 1 ms, warm max < 5 ms.
    engine.Grammar = LoadGrammar(OptAfter("--grammar", DefaultGrammar), engine);
    if (OptAfter("--names", "") is { Length: > 0 } np) engine.Names = LoadNames(np, engine);
    (string Head, string Ending)[] heads =
    {
        ("saint", "nicolas"), ("Saint", "nicolas"), ("Saint", "marin"), ("Saint-Pierre", "et"), ("Jean", "pierre"), ("jean", "baptiste"),
        ("peut", "être"), ("grand", "mère"), ("vingt", "cinq"), ("là", "bas"), ("celui", "là"), ("dis", "moi"), ("a-t", "il"),
        ("va", "t"), ("Sainte", "lucie"), ("Marie", "france"), ("arc", "en"), ("porte", "monnaie"), ("après", "midi"), ("New", "york"),
    };
    var rnd = new Random(1);
    var qs = new List<(string H, string T, string[] C)>();
    for (int i = 0; i < 2000; i++)
    {
        var (h, e) = heads[rnd.Next(heads.Length)];
        var t = e[..Math.Min(e.Length, rnd.Next(0, 4))];
        if (char.IsUpper(h[0]) && t.Length > 0 && rnd.Next(2) == 0) t = char.ToUpperInvariant(t[0]) + t[1..];
        var c = (rnd.Next(2) == 0 ? new[] { "je", "vais", "à" } : Array.Empty<string>()).Concat(h.Split('-')).ToArray();
        qs.Add((h, t, c));
    }
    bool Neutral(string[] c, string h) => c.Length == h.Split('-').Length;
    // off = today's list alone (Predict / PredictNext of the letters after the hyphen): the compounds' own cost is on − off
    for (int round = 1; round <= 3; round++)
    foreach (var on in new[] { false, true })
    {
        engine.HyphenCompounds = on;
        foreach (var (h, t, c) in qs.Take(200)) engine.PredictAfterHyphen(h, t, c, t.Length > 0 ? 11 : 9, false, Neutral(c, h));
        var times = new double[qs.Count];
        for (int i = 0; i < qs.Count; i++)
        {
            var (h, t, c) = qs[i];
            var t0 = Stopwatch.GetTimestamp();
            engine.PredictAfterHyphen(h, t, c, t.Length > 0 ? 11 : 9, false, Neutral(c, h));
            times[i] = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
        }
        Array.Sort(times);
        Console.WriteLine(FormattableString.Invariant(
            $"round {round} after a hyphen, compounds {(on ? "on " : "off")}: 2000 queries: mean {times.Average():0.000} ms, p50 {times[1000]:0.000}, p95 {times[1899]:0.000}, p99 {times[1979]:0.000}, max {times[^1]:0.000} ms"));
    }
    return;
}

if (args.Contains("--mem-exclusions"))
{
    // 0.11.0: the time and managed memory of the list (the file, then the grammar expansion), 5 rounds; counts only
    var path = PredictionEngine.ExclusionsNextTo(db) ?? throw new FileNotFoundException("no exclusions next to the database");
    var gpath = OptAfter("--grammar", DefaultGrammar);
    for (int r = 1; r <= 5; r++)
    {
        long m0 = GC.GetTotalMemory(true);
        var t0 = Stopwatch.GetTimestamp();
        var x = ExcludedWords.FromFile(path, engine);
        double ms1 = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        t0 = Stopwatch.GetTimestamp();
        var y = x.WithGrammar(gpath, engine);
        double ms2 = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        long m1 = GC.GetTotalMemory(true);
        Console.WriteLine(FormattableString.Invariant($"round {r}: file {ms1:0.0} ms ({x.Count} forms), grammar expansion {ms2:0.0} ms (+{y.GrammarCount}); managed memory +{(m1 - m0) / 1024.0:0} KB"));
        GC.KeepAlive(y);
    }
    return;
}

if (args.Contains("--bench-sound"))
{
    // 0.11.0: the speed of the tolerant pass. 2 000 queries: two thirds the dys set's misspellings (dys-sound-cases.json, the
    // « -full » cases with their context) typed letter by letter (2 letters to full), one third the --bench inputs in « il
    // fait »; 200 warm-up queries, 3 rounds of the pairs none / chj / all five at k = 11 (the keyboard's 8 + 3 spares), with
    // the grammar (and the names pack with --names). Then Check over the dys spelling words (200 rounds per setting).
    engine.Grammar = LoadGrammar(OptAfter("--grammar", DefaultGrammar), engine);
    if (OptAfter("--names", "") is { Length: > 0 } np) engine.Names = LoadNames(np, engine);
    var dir = OptAfter("--dys", "Predict.Eval/dys-sound");
    var full = new List<(string T, string[] C)>();
    using (var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "dys-sound-cases.json"))))
        foreach (var c in doc.RootElement.EnumerateArray())
            if (c.GetProperty("category").GetString()!.EndsWith("-full", StringComparison.Ordinal) &&
                c.GetProperty("context").ValueKind == System.Text.Json.JsonValueKind.String)
                full.Add((c.GetProperty("typed").GetString()!, c.GetProperty("context").GetString()!.Split(' ', StringSplitOptions.RemoveEmptyEntries)));
    var spellWords = new List<string>();
    using (var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "dys-sound-spelling.json"))))
        foreach (var c in doc.RootElement.EnumerateArray())
            if (SpellingIndicator.LastWord(c.GetProperty("text").GetString()!)?.Word is { } lw) spellWords.Add(lw);
    var common = new[] { "maiz", "oriz", "bo", "sou", "enfan", "ordi", "ékri", "boku", "tele", "kestion" };
    var rnd = new Random(1);
    var qs = new List<(string Q, string[] C)>();
    for (int i = 0; i < 2000; i++)
    {
        if (i % 3 == 2) { qs.Add((common[rnd.Next(common.Length)], new[] { "il", "fait" })); continue; }
        var (w, c) = full[rnd.Next(full.Count)];
        qs.Add((w[..Math.Min(w.Length, rnd.Next(2, w.Length + 1))], c));
    }
    var keepTol = engine.Tolerance;
    // 0.13.0 (plan gj-letter, D44): the default pairs without and with « g / j (lettre) »
    var defNoGj = SoundPairsInfo.Default & ~SoundPairs.GJ;
    var settings = new[] { SoundPairs.None, SoundPairs.ChJ, defNoGj, defNoGj | SoundPairs.GJ, SoundPairsInfo.All };
    for (int round = 1; round <= 3; round++)
        foreach (var pairs in settings)
        {
            engine.Tolerance = pairs;
            for (int i = 0; i < 200; i++) engine.Predict(qs[i].Q, qs[i].C, 11);
            var times = new double[qs.Count];
            for (int i = 0; i < qs.Count; i++)
            {
                var t0 = Stopwatch.GetTimestamp();
                engine.Predict(qs[i].Q, qs[i].C, 11);
                times[i] = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
            }
            Array.Sort(times);
            Console.WriteLine(FormattableString.Invariant(
                $"round {round} pairs {SoundPairsInfo.Describe(pairs),-22}: 2000 queries: mean {times.Average():0.000} ms, p50 {times[1000]:0.000}, p95 {times[1899]:0.000}, p99 {times[1979]:0.000}, max {times[^1]:0.000} ms"));
        }
    foreach (var pairs in settings)
    {
        engine.Tolerance = pairs;
        foreach (var x in spellWords) engine.Check(x);
        var ct = new List<double>(spellWords.Count * 200);
        for (int r = 0; r < 200; r++)
            foreach (var x in spellWords)
            {
                var t0 = Stopwatch.GetTimestamp();
                engine.Check(x);
                ct.Add((Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency);
            }
        ct.Sort();
        Console.WriteLine(FormattableString.Invariant(
            $"Check pairs {SoundPairsInfo.Describe(pairs),-22}: {spellWords.Count} dys spelling words × 200: mean {ct.Average() * 1000:0.0} µs, p99 {ct[(int)(ct.Count * 0.99)] * 1000:0.0} µs, max {ct[^1]:0.000} ms"));
    }
    // 0.13.0 (plan gj-letter, D44): the « g » group — letters with an eligible g, from one letter (« g » scans every j- word
    // too), each with a short context: Predict (k = 11) without and with « g / j (lettre) »; gate: warm p99 < 1 ms
    var gq = new[] { "g", "ga", "go", "gu", "gar", "gou", "gup", "gam", "gaun", "gardin", "déga", "bigou", "aug", "gâteau", "garçon" };
    string[][] gCtx = { new[] { "il", "fait" }, new[] { "je", "vais" }, new[] { "le" }, Array.Empty<string>(), new[] { "dans", "la" } };
    for (int round = 1; round <= 3; round++)
        foreach (var pairs in new[] { defNoGj, defNoGj | SoundPairs.GJ })
        {
            engine.Tolerance = pairs;
            foreach (var q in gq) foreach (var c in gCtx) engine.Predict(q, c, 11);
            var gt = new List<double>(gq.Length * gCtx.Length * 20);
            var per = new Dictionary<string, List<double>>();
            for (int r = 0; r < 20; r++)
                foreach (var q in gq)
                    foreach (var c in gCtx)
                    {
                        var t0 = Stopwatch.GetTimestamp();
                        engine.Predict(q, c, 11);
                        double ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
                        gt.Add(ms);
                        var key = string.Join(' ', c) + "|" + q;
                        if (!per.TryGetValue(key, out var pl)) per[key] = pl = new List<double>(20);
                        pl.Add(ms);
                    }
            gt.Sort();
            // the slowest queries by their median (where the time goes)
            if (round == 3)
                Console.WriteLine("  slowest (median ms): " + string.Join(", ", per.Select(kv => (kv.Key, M: kv.Value.OrderBy(v => v).ElementAt(kv.Value.Count / 2)))
                                                            .OrderByDescending(t => t.M).Take(6).Select(t => FormattableString.Invariant($"« {t.Key} » {t.M:0.00}"))));
            Console.WriteLine(FormattableString.Invariant(
                $"round {round} g group pairs {SoundPairsInfo.Describe(pairs),-16}: {gt.Count} queries: mean {gt.Average():0.000} ms, p99 {gt[(int)(gt.Count * 0.99)]:0.000}, max {gt[^1]:0.000} ms"));
        }
    engine.Tolerance = keepTol;
    // 0.13.0 (plan lone-final-e): the « lone-e » group — letters whose finished-word key ends in a lone e (« ge », « pre »,
    // « jes »), each with a short context: Predict (k = 11, unchanged), PredictSameSoundOnly (below N) and Check, the
    // default pairs; gates: below N p99 ≤ 1 ms, Check p99 ≤ 30 µs
    var lone = new[] { "ge", "je", "ke", "que", "ce", "se", "le", "me", "de", "te", "ne", "pe", "re", "be", "fe", "ve", "ble", "pre",
                       "tre", "cre", "gre", "fle", "geu", "deu", "jes", "les", "mes", "des", "ses", "ces", "gen", "pren" };
    string[][] loneCtx = { new[] { "il", "fait" }, new[] { "je", "vais" }, new[] { "le" }, Array.Empty<string>(), new[] { "c'est" } };
    var lq = new List<(string Q, string[] C)>();
    for (int i = 0; i < 2000; i++) lq.Add((lone[rnd.Next(lone.Length)], loneCtx[rnd.Next(loneCtx.Length)]));
    for (int round = 1; round <= 3; round++)
        foreach (var (name, run) in new (string, Action<string, string[]>)[]
                 { ("Predict", (q, c) => engine.Predict(q, c, 11)), ("SameSoundOnly", (q, c) => engine.PredictSameSoundOnly(q, c, 11)),
                   ("Check", (q, _) => engine.Check(q)) })
        {
            for (int i = 0; i < 200; i++) run(lq[i].Q, lq[i].C);
            var times = new double[lq.Count];
            for (int i = 0; i < lq.Count; i++)
            {
                var t0 = Stopwatch.GetTimestamp();
                run(lq[i].Q, lq[i].C);
                times[i] = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
            }
            Array.Sort(times);
            Console.WriteLine(FormattableString.Invariant(
                $"round {round} lone-e {name,-13}: 2000 queries: mean {times.Average():0.000} ms, p50 {times[1000]:0.000}, p95 {times[1899]:0.000}, p99 {times[1979]:0.000}, max {times[^1]:0.000} ms"));
        }
    // 0.13.0 (plan forgotten-mute-e, D46): the « mute-e » group — letters a forgotten mute e changes (« fam », « kom », « kris »,
    // « fams ») and letters it leaves alone, each with a short context: Predict (k = 11), PredictSameSoundOnly and Check, the
    // forgotten mute e off and on, interleaved; gates: Predict +≤ 0.05 ms, Check p99 +≤ 2 µs, below N p99 ≤ 1 ms
    var meWords = new[] { "fam", "kom", "om", "kopin", "telefon", "kris", "fams", "sen", "plen", "tron", "krem", "semen", "pren", "lun",
                          "pom", "plag", "glac", "kan", "fon", "en", "bon", "maizon", "orizon", "boku", "tabl", "ékri" };
    string[][] meCtx = { new[] { "il", "fait" }, new[] { "une" }, new[] { "le" }, Array.Empty<string>(), new[] { "que", "je" } };
    var mq = new List<(string Q, string[] C)>();
    for (int i = 0; i < 2000; i++) mq.Add((meWords[rnd.Next(meWords.Length)], meCtx[rnd.Next(meCtx.Length)]));
    bool keepMe = engine.ForgottenMuteE;
    for (int round = 1; round <= 3; round++)
        foreach (var (name, run) in new (string, Action<string, string[]>)[]
                 { ("Predict", (q, c) => engine.Predict(q, c, 11)), ("SameSoundOnly", (q, c) => engine.PredictSameSoundOnly(q, c, 11)),
                   ("Check", (q, _) => engine.Check(q)) })
            foreach (var on in new[] { false, true })
            {
                engine.ForgottenMuteE = on;
                for (int i = 0; i < 200; i++) run(mq[i].Q, mq[i].C);
                var times = new double[mq.Count];
                for (int i = 0; i < mq.Count; i++)
                {
                    var t0 = Stopwatch.GetTimestamp();
                    run(mq[i].Q, mq[i].C);
                    times[i] = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
                }
                Array.Sort(times);
                Console.WriteLine(FormattableString.Invariant(
                    $"round {round} mute-e {(on ? "on " : "off")} {name,-13}: 2000 queries: mean {times.Average() * 1000:0.0} µs, p50 {times[1000] * 1000:0.0}, p95 {times[1899] * 1000:0.0}, p99 {times[1979] * 1000:0.0}, max {times[^1]:0.000} ms"));
            }
    engine.ForgottenMuteE = keepMe;
    return;
}

if (args.Contains("--bench-exact"))
{
    // 0.10.2: the speed of the exact typed word rule. 2 000 queries in grammar contexts whose typed letters are words (the
    // rule applies: « mai » < maison, « par » < partir, homophones et / est, mange / mangent; one in ten at a sentence start
    // with a capital), 200 warm-up queries, 3 rounds of off / present / first at k = 11 (the keyboard's 8 + 3 spares), with
    // the grammar (and the names pack with --names)
    engine.Grammar = LoadGrammar(OptAfter("--grammar", DefaultGrammar), engine);
    if (OptAfter("--names", "") is { Length: > 0 } np) engine.Names = LoadNames(np, engine);
    string[][] ctxs = { new[] { "les" }, new[] { "ils" }, new[] { "elle", "est" }, new[] { "il", "a" }, new[] { "pour" }, new[] { "je", "vais" },
                        new[] { "le", "chat" }, new[] { "la" }, new[] { "il" }, new[] { "je" }, new[] { "c'est" } };
    var words = new[] { "mai", "par", "bon", "ver", "pas", "et", "est", "son", "sont", "mange", "mangent", "la", "le", "ma", "mais", "en",
                        "faim", "fin", "ba", "pi", "port", "maison", "chat", "petit", "petite", "tout", "tous", "mer", "mère", "sa", "ça",
                        "ou", "où", "on", "ont", "ce", "se", "ces", "ses", "porte", "joue", "jouer", "fait", "fais", "va", "vas", "di", "dit" };
    foreach (var w in words) if (!engine.KnowsForMark(w, false)) Console.WriteLine($"note: « {w} » is not ✓: the rule does not apply to it");
    var rnd = new Random(1);
    var qs = new List<(string Q, string[] C, bool Start)>();
    for (int i = 0; i < 2000; i++)
    {
        var w = words[rnd.Next(words.Length)];
        bool start = rnd.Next(10) == 0;
        qs.Add((start ? char.ToUpperInvariant(w[0]) + w[1..] : w, start ? Array.Empty<string>() : ctxs[rnd.Next(ctxs.Length)], start));
    }
    for (int round = 1; round <= 3; round++)
        foreach (var m in new[] { ExactTypedMode.Off, ExactTypedMode.Present, ExactTypedMode.First })
        {
            engine.ExactTyped = m;
            for (int i = 0; i < 200; i++) engine.Predict(qs[i].Q, qs[i].C, 11, qs[i].Start);
            var times = new double[qs.Count];
            for (int i = 0; i < qs.Count; i++)
            {
                var t0 = Stopwatch.GetTimestamp();
                engine.Predict(qs[i].Q, qs[i].C, 11, qs[i].Start);
                times[i] = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
            }
            Array.Sort(times);
            Console.WriteLine(FormattableString.Invariant(
                $"round {round} exact {m,-7}: 2000 queries: mean {times.Average():0.000} ms, p50 {times[1000]:0.000}, p95 {times[1899]:0.000}, p99 {times[1979]:0.000}, max {times[^1]:0.000} ms"));
        }
    return;
}

if (args.Contains("--bench-negation"))
{
    // 0.11.0 (plan negation): the speed of the « ne » detector as the keyboard runs it once per finished word — the clause
    // from the kept text (Negation.ClauseOf) + PredictionEngine.MissingNe. 5 000 calls per round: the curated kinds (the
    // negation word last, with and without « ne », ≈ words, nous / vous) and, two calls in three, ordinary clauses whose last
    // word is no negation (most finished words); 200 warm-up calls, 3 rounds. Gate: p99 < 50 µs, max < 1 ms.
    engine.Grammar = LoadGrammar(OptAfter("--grammar", DefaultGrammar), engine);
    if (OptAfter("--names", "") is { Length: > 0 } np) engine.Names = LoadNames(np, engine);
    string[] neg =
    {
        "mon cousin veu pa ", "c'est pas ", "j'aime plus.\n", "je l'ai pas ", "on a jamais ", "il fé pas ", "les enfants dorment pas ",
        "le petit chien aboie pas ", "Mange pas ", "vous inquiétez pas ", "Vous êtes pas ", "je le lui donne pas ", "il ne veut pas ",
        "il fait un pas ", "plus que jamais ", "le meilleur ami qu'il ait jamais ", "la situation économique s'améliore guère ",
        "et les hausses de prix des médicaments génériques peuvent pas ", "Rusty est pas ", "elle en a plus !",
    };
    string[] plain =
    {
        "il fait ", "la maison ", "je mange une pomme ", "nous sommes allés à la plage ", "le chat dort sur le lit ",
        "c'est l'heure ", "elle aime les ", "demain, on ira ", "les enfants jouent ", "il y a ",
    };
    var rnd = new Random(1);
    var texts = new List<string>();
    for (int i = 0; i < 5000; i++) texts.Add(i % 3 == 0 ? neg[rnd.Next(neg.Length)] : plain[rnd.Next(plain.Length)]);
    int fired = 0;
    double Once(string t)
    {
        var t0 = Stopwatch.GetTimestamp();
        if (Negation.ClauseOf(t, 0, true, out var toks, out bool start, out _, out bool plus) && engine.MissingNe(toks, start, plus) is not null) fired++;
        return (Stopwatch.GetTimestamp() - t0) * 1e6 / Stopwatch.Frequency;
    }
    for (int i = 0; i < 200; i++) Once(texts[i]);
    var best = Enumerable.Repeat(double.MaxValue, texts.Count).ToArray();
    for (int round = 1; round <= 3; round++)
    {
        fired = 0;
        var times = texts.Select(Once).ToArray();
        for (int i = 0; i < times.Length; i++) best[i] = Math.Min(best[i], times[i]);
        Array.Sort(times);
        Console.WriteLine(FormattableString.Invariant(
            $"round {round}: 5000 calls ({fired} fixes): mean {times.Average():0.0} µs, p50 {times[2500]:0.0}, p95 {times[4749]:0.0}, p99 {times[4949]:0.0}, max {times[^1]:0.0} µs (GC gen0 so far {GC.CollectionCount(0)})"));
    }
    // a lone slow call is the host (a preemption, a GC): the same call's fastest of the three rounds is the detector's own cost
    Array.Sort(best);
    Console.WriteLine(FormattableString.Invariant($"each call's fastest of 3 rounds: p99 {best[4949]:0.0} µs, max {best[^1]:0.0} µs"));
    return;
}

if (args.Contains("--bench-split"))
{
    // 0.10.2 (glued words): the speed of the split pass. 2 000 queries: the glued words of the plan typed letter by letter
    // (2 letters to full) in their contexts, a third common inputs in « il fait »; 200 warm-up queries, 3 rounds of splits
    // off / on at k = 11 (the keyboard's 8 + 3 spares), with the grammar (and the names pack with --names). Then the ≈ list
    // ordering (RankCorrections) of the same glued words, warm.
    engine.Grammar = LoadGrammar(OptAfter("--grammar", DefaultGrammar), engine);
    if (OptAfter("--names", "") is { Length: > 0 } np) engine.Names = LoadNames(np, engine);
    (string W, string[] C)[] glued =
    {
        ("tème", new[] { "je" }), ("jai", Array.Empty<string>()), ("lécole", new[] { "à" }), ("cétait", new[] { "mais" }),
        ("cest", new[] { "et" }), ("quil", new[] { "je", "pense" }), ("daccord", new[] { "oui" }), ("jusqua", new[] { "je", "marche" }),
        ("ma", new[] { "il" }), ("sil", new[] { "ne", "sais", "pas" }), ("mappelle", new[] { "je" }), ("larbre", new[] { "dans" }),
        ("nest", new[] { "il" }), ("lami", new[] { "avec" }), ("lhistoire", new[] { "c'est" }), ("lecole", new[] { "la", "de" }),
        // 0.11.0 (glued words follow-up): « est », three words, expressions
        ("cé", new[] { "et" }), ("nè", new[] { "il" }), ("ce", Array.Empty<string>()), ("jtaime", Array.Empty<string>()),
        ("jemapelle", new[] { "bonjour" }), ("ilsapelle", new[] { "mon", "chien" }), ("tumas", new[] { "et" }),
        ("ilya", Array.Empty<string>()), ("parceque", new[] { "c'est" }), ("quelquechose", new[] { "il", "y", "a" }),
        ("toutdesuite", new[] { "viens" }), ("keske", Array.Empty<string>()),
    };
    var common = new[] { "maiz", "oriz", "bo", "sou", "enfan", "ordi", "ékri", "boku", "tele", "kestion" };
    var rnd = new Random(1);
    var qs = new List<(string Q, string[] C, bool Start)>();
    for (int i = 0; i < 2000; i++)
    {
        if (i % 3 == 2) { qs.Add((common[rnd.Next(common.Length)], new[] { "il", "fait" }, false)); continue; }
        var (w, c) = glued[rnd.Next(glued.Length)];
        qs.Add((w[..Math.Min(w.Length, rnd.Next(2, w.Length + 1))], c, c.Length == 0));
    }
    bool keep = engine.Splits;
    // 0.11.0: « on » = the engine's kinds as set (default, or the flags above); « off » = Splits off turns them all off
    for (int round = 1; round <= 3; round++)
        foreach (var on in new[] { false, true })
        {
            engine.Splits = on;
            for (int i = 0; i < 200; i++) engine.Predict(qs[i].Q, qs[i].C, 11, qs[i].Start);
            var times = new double[qs.Count];
            for (int i = 0; i < qs.Count; i++)
            {
                var t0 = Stopwatch.GetTimestamp();
                engine.Predict(qs[i].Q, qs[i].C, 11, qs[i].Start);
                times[i] = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
            }
            Array.Sort(times);
            Console.WriteLine(FormattableString.Invariant(
                $"round {round} splits {(on ? "on " : "off")}: 2000 queries: mean {times.Average():0.000} ms, p50 {times[1000]:0.000}, p95 {times[1899]:0.000}, p99 {times[1979]:0.000}, max {times[^1]:0.000} ms"));
        }
    engine.Splits = true;
    var lists = glued.Select(g => (L: engine.Check(g.W).Candidates, g.C, g.W)).Where(x => x.L.Count > 1).ToList();
    foreach (var (l, c, w) in lists) engine.RankCorrections(l, c, w);   // warm
    var rt = new List<double>();
    for (int r = 0; r < 50; r++)
        foreach (var (l, c, w) in lists)
        {
            var t0 = Stopwatch.GetTimestamp();
            engine.RankCorrections(l, c, w);
            rt.Add((Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency);
        }
    rt.Sort();
    if (rt.Count > 0)
        Console.WriteLine(FormattableString.Invariant($"RankCorrections ({lists.Count} glued ≈ lists × 50, warm): mean {rt.Average():0.000} ms, p99 {rt[(int)(rt.Count * 0.99)]:0.000}, max {rt[^1]:0.000} ms"));
    engine.Splits = keep;
    return;
}

if (args.Contains("--mem-grammar"))
{
    // plan 11: the app's way alone in a fresh process — engine loaded and queried once, then GrammarLexicon.Load; managed /
    // GC committed / private / working set after a compacting GC, before and after
    var path = OptAfter("--mem-grammar", DefaultGrammar);
    (long Gc, long Com, long Priv, long Ws) Snap()
    {
        System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(2, GCCollectionMode.Forced, true, true);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Forced, true, true);
        var p = Process.GetCurrentProcess();
        return (GC.GetTotalMemory(false), GC.GetGCMemoryInfo().TotalCommittedBytes, p.PrivateMemorySize64, p.WorkingSet64);
    }
    engine.Predict("m", new[] { "les" }, 8);   // the engine's own first-query state, not the grammar's
    var a = Snap();
    var lt = Stopwatch.StartNew();
    var g = LoadGrammar(path, engine);
    lt.Stop();
    var b = Snap();
    engine.Grammar = g;
    engine.Predict("m", new[] { "les" }, 8);
    var c = Snap();
    Console.WriteLine(FormattableString.Invariant(
        $"grammar load ({g.FormCount} forms, {g.LemmaCount} lemmas, {g.AnalysisCount} analyses) in {lt.ElapsedMilliseconds} ms: managed {(b.Gc - a.Gc) / 1048576.0:+0.0} MB, GC committed {(b.Com - a.Com) / 1048576.0:+0.0} MB, private {(b.Priv - a.Priv) / 1048576.0:+0.0} MB, working set {(b.Ws - a.Ws) / 1048576.0:+0.0} MB (total {b.Ws / 1048576.0:0} MB); after a grammar query: working set {(c.Ws - a.Ws) / 1048576.0:+0.0} MB; file {new FileInfo(path).Length / 1048576.0:0.0} MB"));
    GC.KeepAlive(g);
    return;
}

if (args.Contains("--bench-grammar"))
{
    // plan 11: the speed gate of the agreement term. Query sets run with the grammar off and on, alternating, 3 rounds, 200
    // warm-up queries each: the --bench inputs (context « il fait », no rule applies), 2 000 queries in grammar contexts
    // (« les », « ils », « elle est », « il a », « pour », « je vais », « le chat ») with prefixes of 1–6 letters of words
    // that agree or not, and 2 000 next-word queries in those contexts
    var path = OptAfter("--bench-grammar", DefaultGrammar);
    var g = LoadGrammar(path, engine);
    engine.InjectSources = int.Parse(OptAfter("--inject-sources", engine.InjectSources.ToString()));
    if (args.Contains("--no-lift")) engine.InjectPerSource = 0;
    string[][] ctxs = { new[] { "les" }, new[] { "ils" }, new[] { "elle", "est" }, new[] { "il", "a" }, new[] { "pour" }, new[] { "je", "vais" }, new[] { "le", "chat" } };
    var words = new[] { "maisons", "mangent", "allée", "mangé", "manger", "journaux", "petites", "enfants", "sont", "est", "chats",
                        "regardent", "fatiguée", "trouvé", "partir", "jouer", "blanches", "dorment", "contente", "arrivés", "et", "son", "a" };
    var bench = new[] { "maiz", "oriz", "bo", "sou", "enfan", "ordi", "ékri", "boku", "tele", "kestion" };
    var rnd = new Random(1);
    var setA = Enumerable.Range(0, 2000).Select(i => (Q: bench[i % bench.Length], C: new[] { "il", "fait" })).ToList();
    var setB = new List<(string Q, string[] C)>();
    for (int i = 0; i < 2000; i++) { var w = words[rnd.Next(words.Length)]; setB.Add((w[..Math.Min(w.Length, rnd.Next(1, 7))], ctxs[rnd.Next(ctxs.Length)])); }
    var setN = Enumerable.Range(0, 2000).Select(i => ctxs[i % ctxs.Length]).ToList();
    foreach (var (name, n) in new[] { ("bench (il fait)", 0), ("grammar contexts", 1), ("next word", 2) })
        for (int round = 1; round <= 3; round++)
            foreach (var on in new[] { false, true })
            {
                engine.Grammar = on ? g : GrammarLexicon.Empty;
                void Run(int i)
                {
                    if (n == 0) engine.Predict(setA[i].Q, setA[i].C, 8);
                    else if (n == 1) engine.Predict(setB[i].Q, setB[i].C, 8);
                    else engine.PredictNext(setN[i], 8);
                }
                for (int i = 0; i < 200; i++) Run(i);
                var times = new double[2000];
                for (int i = 0; i < 2000; i++)
                {
                    var t0 = Stopwatch.GetTimestamp();
                    Run(i);
                    times[i] = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
                }
                Array.Sort(times);
                Console.WriteLine(FormattableString.Invariant(
                    $"{name,-17} round {round} grammar {(on ? "on " : "off")}: 2000 queries: mean {times.Average():0.000} ms, p50 {times[1000]:0.000}, p95 {times[1899]:0.000}, max {times[^1]:0.000} ms"));
            }
    return;
}

if (args.Contains("--cold"))
{
    // first-call latency for very frequent context words (worst case: tens of thousands of successors)
    foreach (var w in new[] { "la", "de", "le", "et", "je", "il", "que", "un" })
    {
        var t = Stopwatch.StartNew();
        var r = engine.PredictNext(new[] { w }, 8);
        Console.WriteLine($"cold PredictNext([{w}]) {t.Elapsed.TotalMilliseconds,7:0.0} ms -> {string.Join(", ", r.Take(4).Select(x => x.Word))}");
    }
    return;
}

if (args.Contains("--bench"))
{
    string[] ctx = { "il", "fait" };
    var inputs = new[] { "maiz", "oriz", "bo", "sou", "enfan", "ordi", "ékri", "boku", "tele", "kestion" };
    // warm up
    foreach (var t in inputs) engine.Predict(t, ctx, 8);
    int N = 20000;
    var w = Stopwatch.StartNew();
    for (int i = 0; i < N; i++) engine.Predict(inputs[i % inputs.Length], ctx, 8);
    w.Stop();
    Console.WriteLine($"{N} predictions in {w.ElapsedMilliseconds} ms = {w.Elapsed.TotalMilliseconds / N:0.000} ms/prediction");
    Console.WriteLine($"working set: {Process.GetCurrentProcess().WorkingSet64 / (1024 * 1024)} MB; DB on disk: {new FileInfo(db).Length / (1024 * 1024)} MB");
    return;
}

if (args.Contains("--bench-user"))
{
    // plan 10A: the speed gate with personal words. ONE query set (2 000 prefixes of 1–7 letters: half from the 15 000-word
    // list, half common inputs) run with 0, 1 000 and 15 000 invented words (half with a capital, 1 in 20 hyphenated)
    // + 500 spelling pairs, so the three rows compare the same work; 200 warm-up queries first, 3 rounds, context « il fait »
    string[] ctx = { "il", "fait" };
    string[] syl = { "ba", "lo", "mi", "ré", "su", "ta", "vo", "ni", "cha", "pou", "lin", "dé", "gor", "fé", "zan", "qui", "bru", "tal", "on", "ex" };
    var common = new[] { "maiz", "oriz", "bo", "sou", "enfan", "ordi", "ékri", "boku", "tele", "kestion", "m", "pa", "vé" };
    var rnd = new Random(1);
    string Word() { var s = string.Concat(Enumerable.Range(0, rnd.Next(2, 5)).Select(_ => syl[rnd.Next(syl.Length)])); return rnd.Next(2) == 0 ? char.ToUpperInvariant(s[0]) + s[1..] : s; }
    var all = new List<UserWord>();
    for (int i = 0; i < 15000; i++) all.Add(new UserWord(i % 20 == 0 ? Word() + "-" + Word() : Word()));
    var fixes = Enumerable.Range(0, 500).Select(i => new SpellingFix(Word().ToLowerInvariant() + "x", Word())).ToList();
    var queries = new List<string>();
    for (int i = 0; i < 2000; i++)
    {
        if (i % 2 == 0) { var w0 = all[rnd.Next(all.Count)].Form; queries.Add(w0[..Math.Min(w0.Length, rnd.Next(1, 8))]); }
        else queries.Add(common[rnd.Next(common.Length)]);
    }
    for (int round = 1; round <= 3; round++)
        foreach (var n in new[] { 0, 1000, 15000 })
        {
            var words = all.Take(n).ToList();
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            long mem0 = GC.GetTotalMemory(true);
            var bt = Stopwatch.StartNew();
            var lex = UserLexicon.Build(words, n == 0 ? null : fixes);
            bt.Stop();
            long mem1 = GC.GetTotalMemory(true);
            engine.User = lex;
            foreach (var q in queries.Take(200)) engine.Predict(q, ctx, 8);   // warm up
            var times = new double[queries.Count];
            for (int i = 0; i < queries.Count; i++)
            {
                var t0 = Stopwatch.GetTimestamp();
                engine.Predict(queries[i], ctx, 8);
                times[i] = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
            }
            Array.Sort(times);
            Console.WriteLine(FormattableString.Invariant(
                $"round {round} user words {n,6} ({lex.Count} forms, {lex.FixCount} pairs): build {bt.Elapsed.TotalMilliseconds:0.0} ms, snapshot +{(mem1 - mem0) / 1048576.0:0.0} MB; ") + FormattableString.Invariant(
                $"2000 queries: mean {times.Average():0.000} ms, p50 {times[1000]:0.000}, p95 {times[1899]:0.000}, max {times[^1]:0.000} ms"));
            engine.User = UserLexicon.Empty;
        }
    return;
}

if (args.Contains("--mem-names-stream"))
{
    // plan 10C review: the app's way alone in a fresh process — engine loaded, top-300 list computed, then the streaming
    // load of the pack; managed / GC committed / private / working set after a compacting GC, before and after
    int i0 = Array.IndexOf(args, "--mem-names-stream");
    var pack = i0 + 1 < args.Length ? args[i0 + 1] : "Data.Build/out/noms-pack/noms";
    (long Gc, long Com, long Priv, long Ws) Snap()
    {
        System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(2, GCCollectionMode.Forced, true, true);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Forced, true, true);
        var p = Process.GetCurrentProcess();
        return (GC.GetTotalMemory(false), GC.GetGCMemoryInfo().TotalCommittedBytes, p.PrivateMemorySize64, p.WorkingSet64);
    }
    _ = engine.MostFrequent300;
    var a = Snap();
    var lex = LoadStreaming(pack, engine);
    var b = Snap();
    engine.Names = lex;
    Console.WriteLine(FormattableString.Invariant(
        $"streaming load ({lex.Count} forms): managed {(b.Gc - a.Gc) / 1048576.0:+0.0} MB, GC committed {(b.Com - a.Com) / 1048576.0:+0.0} MB, private {(b.Priv - a.Priv) / 1048576.0:+0.0} MB, working set {(b.Ws - a.Ws) / 1048576.0:+0.0} MB (total {b.Ws / 1048576.0:0} MB)"));
    GC.KeepAlive(lex);
    return;
}

if (args.Contains("--mem-names"))
{
    // plan 10C review: where the pack's memory goes, in a fresh process. Managed heap (after a full compacting GC) and the
    // working set at each step: the engine's own top-300 list, the parsed file (records alive), the layer built, the
    // records dropped (what the app keeps).
    int i0 = Array.IndexOf(args, "--mem-names");
    var pack = i0 + 1 < args.Length ? args[i0 + 1] : "Data.Build/out/noms-pack/noms";
    (long Gc, long Ws, long Priv, long Com) Snap()
    {
        System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(2, GCCollectionMode.Forced, true, true);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Forced, true, true);
        var p = Process.GetCurrentProcess();
        return (GC.GetTotalMemory(false), p.WorkingSet64, p.PrivateMemorySize64, GC.GetGCMemoryInfo().TotalCommittedBytes);
    }
    string D((long Gc, long Ws, long Priv, long Com) a, (long Gc, long Ws, long Priv, long Com) b) => FormattableString.Invariant(
        $"managed {(b.Gc - a.Gc) / 1048576.0:+0.0;-0.0} MB, GC committed {(b.Com - a.Com) / 1048576.0:+0.0;-0.0} MB, private {(b.Priv - a.Priv) / 1048576.0:+0.0;-0.0} MB, working set {(b.Ws - a.Ws) / 1048576.0:+0.0;-0.0} MB");
    var s0 = Snap();
    _ = engine.MostFrequent300;
    var s1 = Snap();
    var file = Directory.Exists(pack) ? Path.Combine(pack, "noms.json") : pack;
    // the old way: every record in a list, then the layer (kept for comparison)
    var box = new NamesDocument?[1];
    int names = ParseInto(file, box);
    var s2 = Snap();
    var old = BuildFrom(box, engine);
    var s3 = Snap();
    box[0] = null; old = null!;
    var s4 = Snap();
    // the app's way since the review: a streaming parse straight into the layer (NamesLexicon.Load), no record list
    var lex = LoadStreaming(pack, engine);
    var s5 = Snap();
    engine.Names = lex;
    Console.WriteLine($"engine top-300 list: {D(s0, s1)}");
    Console.WriteLine($"parsed file ({names} records alive): {D(s1, s2)}");
    Console.WriteLine($"layer built ({lex.Count} forms): {D(s2, s3)}");
    Console.WriteLine($"records and old layer dropped: {D(s3, s4)}");
    Console.WriteLine($"old way, kept (layer only, vs before the pack): {D(s1, s4)}");
    Console.WriteLine($"streaming load (the app's way), kept: {D(s4, s5)}");
    Console.WriteLine($"both steps in this process vs before the pack: {D(s1, s5)}; total working set {s5.Ws / 1048576.0:0} MB");
    GC.KeepAlive(lex);
    return;
}

if (args.Contains("--bench-names"))
{
    // plan 10C: the speed with and without the « Noms propres » pack. ONE query set (2 000 queries: 1–4 letters, a third
    // starting with a capital inside a sentence — the widest names pass —, the rest common inputs), 200 warm-up queries,
    // 3 rounds alternating pack off / on; the working set after loading the pack. usage: --bench-names <noms.json | folder>
    int i0 = Array.IndexOf(args, "--bench-names");
    var pack = i0 + 1 < args.Length ? args[i0 + 1] : "Data.Build/out/noms-pack/noms";
    string[] ctx = { "il", "voit" };
    var common = new[] { "maiz", "oriz", "bo", "sou", "enfan", "ordi", "ékri", "boku", "tele", "kestion", "ma", "pa", "vé", "be", "em", "lu" };
    var caps = new[] { "M", "Ma", "Mar", "Be", "Bel", "E", "Em", "Lu", "Pa", "Ca", "Ju", "Na", "Lo", "Br", "Yp" };
    var rnd = new Random(1);
    var queries = new List<(string Q, bool Start)>();
    for (int i = 0; i < 2000; i++)
        queries.Add(i % 3 == 0 ? (caps[rnd.Next(caps.Length)], false) : (common[rnd.Next(common.Length)], rnd.Next(4) == 0));
    _ = engine.MostFrequent300;   // the engine's own one-time list (the app computes it for lessons anyway)
    System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
    GC.Collect(2, GCCollectionMode.Forced, true, true);
    long ws0 = Process.GetCurrentProcess().WorkingSet64, gc0 = GC.GetTotalMemory(true);
    var lt = Stopwatch.StartNew();
    var names = LoadNames(pack, engine);   // a method of its own: the parsed file is unreachable once it returns
    lt.Stop();
    // as the app does once the pack is built (NamesPack): one compacting collection, so the parse buffers leave the working set
    System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
    GC.Collect(2, GCCollectionMode.Forced, true, true);
    long ws1 = Process.GetCurrentProcess().WorkingSet64, gc1 = GC.GetTotalMemory(true);
    Console.WriteLine(FormattableString.Invariant($"names pack: {names.NameCount} names, {names.Count} forms, built in {lt.ElapsedMilliseconds} ms; working set {ws0 / 1048576.0:0} -> {ws1 / 1048576.0:0} MB (+{(ws1 - ws0) / 1048576.0:0.0} MB), managed heap +{(gc1 - gc0) / 1048576.0:0.0} MB"));
    for (int round = 1; round <= 3; round++)
        foreach (var on in new[] { false, true })
        {
            engine.Names = on ? names : NamesLexicon.Empty;
            foreach (var (q, st) in queries.Take(200)) engine.Predict(q, ctx, 8, st);
            var times = new double[queries.Count];
            for (int i = 0; i < queries.Count; i++)
            {
                var t0 = Stopwatch.GetTimestamp();
                engine.Predict(queries[i].Q, ctx, 8, queries[i].Start);
                times[i] = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
            }
            Array.Sort(times);
            Console.WriteLine(FormattableString.Invariant(
                $"round {round} pack {(on ? "on " : "off")}: 2000 queries: mean {times.Average():0.000} ms, p50 {times[1000]:0.000}, p95 {times[1899]:0.000}, max {times[^1]:0.000} ms"));
        }
    return;
}

if (args.Contains("--probe"))
{
    // 0.8.3: usage --probe [--names <folder>] "context|typed[|start]" ...  → the bar's words and the spelling check of typed
    int ni = Array.IndexOf(args, "--names");
    if (ni >= 0 && ni + 1 < args.Length) engine.Names = LoadNames(args[ni + 1], engine);
    int gi = Array.IndexOf(args, "--grammar");
    if (gi >= 0 && gi + 1 < args.Length) engine.Grammar = LoadGrammar(args[gi + 1], engine);
    if (args.Contains("--grammar-off")) engine.GrammarOn = false;
    bool scores = args.Contains("--scores");
    // 0.10.2: the context-free estimate of each elided form (per million); « kept » = Lexique has an apostrophe row
    var et = Stopwatch.StartNew();
    var estimates = engine.GetElisionEstimates();
    et.Stop();
    Console.WriteLine(FormattableString.Invariant($"elided forms (ElisionUnigram={engine.ElisionUnigram}; all {estimates.Count} estimated again in {et.Elapsed.TotalMilliseconds:0.0} ms): ") +
        string.Join(", ", estimates.Select(x => FormattableString.Invariant($"{x.Bare}' {x.Estimate:0} ({(x.Calibrated ? "Lexique bare row" : "Lexique, kept")} {x.Lexique:0.##})"))));
    // 0.10.2 (glued words): the bare forms' successors kept at load (words taking an elision / all successors' count)
    Console.WriteLine("bare successors (glued words): " + string.Join(", ", engine.GetBareSuccessors().Select(x =>
        FormattableString.Invariant($"{x.Bare}' {x.Successors}/{x.Total} ({x.PerMillion:0}/M)"))));
    // 0.11.0 (glued words follow-up): the subject + clitic contexts and the expression table as loaded
    var s3i = engine.GetSplit3Info();
    Console.WriteLine($"three words: {s3i.Contexts} subject + clitic contexts, {s3i.Rows} trigram rows, {s3i.Attested} at or above {engine.Split3MinCount}");
    var ex = engine.GetExpressions();
    Console.WriteLine($"expressions: {ex.Count(e => e.Dropped is null)} kept of {ex.Count}; keys equal to a word's whole key {ex.Sum(e => e.KeyCollisions)}");
    foreach (var e in ex)
        Console.WriteLine($"  {(e.B2 ? "B2" : "B1")} {e.Written,-16} count {e.Count,6}  keys {string.Join("/", e.Keys)}{(e.KeyCollisions > 0 ? $" ({e.KeyCollisions} = a word's key)" : "")}{(e.Dropped is { } d ? "  LEFT OUT: " + d : "")}");
    // 0.12.0 (plan teacher-feedback-0.12 I2): --min-letters N = the bar below « Proposer des mots après N lettres »: nothing
    // with no letter, only the same-sound words (PredictSameSoundOnly) with fewer than N; from N letters as without it
    int minLetters = int.Parse(OptAfter("--min-letters", "0"));
    if (minLetters > 0) Console.WriteLine($"min letters: {minLetters} (below: same-sound words only; no letter: nothing)");
    foreach (var a in args.Skip(1).Where((a, i) => a.Contains('|')))
    {
        var parts = a.Split('|');
        var ctx = parts[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool start = parts.Length > 2 && parts[2] == "start";
        var expect = engine.Grammar.IsEmpty ? "" : $"   expect={engine.ExpectOf(ctx)}";
        if (minLetters > 0 && parts[1].Trim().Length < minLetters && HyphenProbe(parts[0]) is null)
        {
            var below = parts[1].Trim().Length == 0 ? Array.Empty<Suggestion>() : engine.PredictSameSoundOnly(parts[1], ctx, 8, start);
            Console.WriteLine($"[{parts[0]}] {parts[1],-10}{(start ? " (start)" : "")} -> (below {minLetters}) {string.Join(", ", below.Select(x => x.Word + (x.Kind == MatchKind.Prefix ? "" : "~") + (x.Name ? "@" : "") + (scores ? "(" + x.Score.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + ")" : "")))}");
            continue;
        }
        if (parts[1].Length == 0 && HyphenProbe(parts[0]) is null)
        {
            // plan 11: an empty typed word = the next-word bar
            Console.WriteLine($"[{parts[0]}] (next)     -> {string.Join(", ", engine.PredictNext(ctx, 8).Select(x => x.Word))}{expect}");
            continue;
        }
        // 0.11.0 (plan hyphen-names): a context ending with a glued « - » (« je vais à Saint-|Ni ») is asked as the keyboard does
        // after « head- » (PredictAfterHyphen; the head and the words before it are the context)
        IReadOnlyList<Suggestion> s;
        if (HyphenProbe(parts[0]) is { } hp)
        {
            s = engine.PredictAfterHyphen(hp.Head, parts[1], hp.Ctx, 8, start, hp.Neutral);
            if (parts[1].Length == 0)
            {
                Console.WriteLine($"[{parts[0]}] (next)     -> {string.Join(", ", s.Select(x => x.Word + (x.Name ? "@" : "")))}   head={hp.Head}{(hp.Neutral ? " (neutral)" : "")}");
                continue;
            }
        }
        else s = engine.Predict(parts[1], ctx, 8, start);
        var c = engine.Check(parts[1]);
        // ~ = sounds like (Phonetic), * = correction (Edit)
        Console.WriteLine($"[{parts[0]}] {parts[1],-10}{(start ? " (start)" : "")} -> {string.Join(", ", s.Select(x => x.Word + (x.Kind == MatchKind.Prefix ? "" : x.Kind == MatchKind.Phonetic ? "~" : "*") + (scores ? "(" + x.Score.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + ")" : "")))}   check={c.Status} {string.Join("/", c.Candidates)}{(c.Tolerant > 0 ? $" (tolerant tier {c.Tolerant})" : "")}{expect}");
    }
    return;
}

var tests = args.Length > 1 ? args[1..] : new[] { "orizon", "maizon", "famme", "oto", "boku" };

// 0.11.0 (plan hyphen-names): a context ending with « head- » → the head (HyphenHead, as the keyboard's tracker finds it),
// whether its capital says nothing about a name, and the context the tracker would hold (the hyphen ends a word)
static (string Head, bool Neutral, string[] Ctx)? HyphenProbe(string context)
{
    if (context.Length < 2 || context[^1] != '-' || !HyphenHead.Find(context, context.Length - 1, 0, out int s0)) return null;
    var words = System.Text.RegularExpressions.Regex.Matches(context, "[a-zA-Zà-ÿÀ-ÖØ-ÞœŒ]+").Select(m => m.Value).ToArray();
    return (context[s0..^1], HyphenHead.NeutralBefore(context, s0, 0), words);
}
foreach (var t in tests)
{
    var s = engine.Predict(t, null, 8);
    Console.WriteLine($"{t,-12} -> {string.Join("  ", s.Select(x => $"{x.Word}[{(x.Kind == MatchKind.Prefix ? "p" : "ph")}]"))}");
}

[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
static GrammarLexicon LoadGrammar(string path, PredictionEngine eng)
{
    var g = GrammarLexicon.Load(path, eng);
    var x0 = eng.Excluded;
    eng.Excluded = x0.WithGrammar(path, eng);   // 0.11.0: as the app once its grammar is in (plan offensive-words A1)
    if (!ReferenceEquals(x0, eng.Excluded)) Console.WriteLine($"excluded: +{eng.Excluded.GrammarCount} grammar forms ({eng.Excluded.Count} in all)");
    return g;
}

[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
static NamesLexicon LoadNames(string path, PredictionEngine eng) => NamesLexicon.Load(path, eng).Lexicon;

[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
static int ParseInto(string file, NamesDocument?[] box) { box[0] = NamesFile.ParseJson(File.ReadAllBytes(file)); return box[0]!.Noms.Count; }

[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
static NamesLexicon BuildFrom(NamesDocument?[] box, PredictionEngine eng) =>
    NamesLexicon.Build(box[0]!.Noms, eng.Knows, eng.MostFrequent300, 5.0, box[0]!.Edition);

[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
static NamesLexicon LoadStreaming(string path, PredictionEngine eng) => NamesLexicon.Load(path, eng).Lexicon;
