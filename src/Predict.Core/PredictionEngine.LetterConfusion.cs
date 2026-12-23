namespace Predict.Core;

/// <summary>
/// 0.13.0 (plan gj-letter, D44; owner Q1–Q5 2026-12-17, from a user's feedback: « proposer des mots en j lorsque l'élève
/// écrit g »). « g / j (lettre) » (<see cref="SoundPairs.GJ"/>) is a letter confusion, not a sound pair: the typed letters
/// with their hard g written j (<see cref="SoundPairsInfo.GjVariants"/>) are looked up beside the letters themselves — in
/// <see cref="Predict"/> (literal and sound prefixes), the personal words, the ≈ list (second tier), and, owner Q3, the
/// below-N list, the same-sound block and the arrows ◀ ▶ (tolerant entries after the exact ones, like the vowel pairs).
/// Each such word costs <see cref="WTolerantLetter"/>. Unticked, or letters without an eligible g: nothing changes.
/// </summary>
public sealed partial class PredictionEngine
{
    /// <summary>0.13.0 (D44, Predict.Eval's report line): the <see cref="Predict"/> queries that looked for j- words (GJ
    /// ticked, an eligible g), and those whose bar showed at least one word found that way.</summary>
    public (long Asked, long Shown) GjCount => (Interlocked.Read(ref _gjAsked), Interlocked.Read(ref _gjShown));
    private long _gjAsked, _gjShown;

    /// <summary>0.13.0 (D44): the letter variants of <paramref name="typed"/> the passes look up — empty when
    /// <see cref="SoundPairs.GJ"/> is not ticked, under <see cref="GjFrom"/> letters, after a capital inside a sentence (a
    /// name is asked for), or in a prefix-only query (the compounds after a hyphen).</summary>
    private IReadOnlyList<string> GjVariantsFor(string typed, bool sentenceStart, SoundPairs tol, bool prefixOnly = false)
    {
        if (prefixOnly || (tol & SoundPairs.GJ) == 0 || typed.Length < Math.Max(1, GjFrom)
            || !sentenceStart && char.IsUpper(typed[0])) return Array.Empty<string>();
        return SoundPairsInfo.GjVariants(typed);
    }

    /// <summary>0.13.0 (D44): a literal range longer than this is scored only in part (<see cref="GjLiteral"/>).</summary>
    public int GjScanMax = 64;
    // the bounded part of each long range (its most frequent entries and its bare elided forms), per variant
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, int[]> _gjTop = new(StringComparer.Ordinal);
    // the entries of a long range an n-gram map or a personal list lifts, per map / list and variant (the maps are cached by
    // the engine and the lists are immutable snapshots: a weak table keyed on them, rebuilt when they change)
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, System.Collections.Concurrent.ConcurrentDictionary<string, int[]>> _gjLift = new();

    /// <summary>
    /// 0.13.0 (D44, speed: « g » → j at one letter scored every j- word, doubling the query): the lexicon entries whose
    /// lowercase form begins with <paramref name="jv"/>. A range of at most <see cref="GjScanMax"/> entries, or
    /// <paramref name="bounded"/> false (an elision bonus or an agreement term added in the pass), is the whole range. A longer
    /// one is its <see cref="GjScanMax"/> most frequent entries and its bare elided forms (« j », « jusqu »: their unigram
    /// is not their frequency), cached per variant, plus the words the context's n-grams hold and, when <paramref name="u"/>
    /// is not null, the personal list lifts (cached per map / list and variant). Without a lift a word's score grows with
    /// its frequency (LM backoff to the unigram, the prefix gate), so the words left out rank below the kept ones, already
    /// more than a bar's window.
    /// </summary>
    private IEnumerable<int> GjLiteral(string jv, Ctx ctx, bool bounded, UserLexicon? u)
    {
        int lo = LowerBound(_aoKeys, jv), hi = LowerBound(_aoKeys, jv + char.MaxValue);
        if (!bounded || hi - lo <= GjScanMax)
        {
            for (int p = lo; p < hi; p++) yield return _ao[p];
            yield break;
        }
        var top = _gjTop.GetOrAdd(jv, _ =>
        {
            var r = new int[hi - lo];
            for (int p = lo; p < hi; p++) r[p - lo] = _ao[p];
            var kept = r.OrderByDescending(i => _e[i].Freq).ThenBy(i => _e[i].OrthoLower, StringComparer.Ordinal).Take(GjScanMax).ToList();
            foreach (var i in r) if (_bare[i] && !kept.Contains(i)) kept.Add(i);
            return kept.ToArray();
        });
        HashSet<int>? seen = null;
        foreach (var i in top) yield return i;
        foreach (var map in new[] { ctx.Four.Map, ctx.Tri.Map, ctx.Bi.Map })
            if (map is not null)
                foreach (var i in Lifted(map, jv, map.Keys))
                    if ((seen ??= new HashSet<int>(top)).Add(i)) yield return i;
        if (u is not null)
            foreach (var i in Lifted(u, jv, u.LowerBonus.Keys))
                if ((seen ??= new HashSet<int>(top)).Add(i)) yield return i;
    }

    /// <summary>The lexicon entries of the words of <paramref name="keys"/> that begin with <paramref name="jv"/>, cached
    /// per <paramref name="owner"/> (an n-gram map or a personal list) and variant.</summary>
    private int[] Lifted(object owner, string jv, IEnumerable<string> keys) =>
        _gjLift.GetValue(owner, _ => new System.Collections.Concurrent.ConcurrentDictionary<string, int[]>(StringComparer.Ordinal))
               .GetOrAdd(jv, _ =>
               {
                   var o = new List<int>();
                   foreach (var w in keys)
                       if (w.StartsWith(jv, StringComparison.Ordinal) && _idxOf.TryGetValue(w, out var i)) o.Add(i);
                   return o.ToArray();
               });
}
