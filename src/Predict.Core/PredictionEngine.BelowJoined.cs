namespace Predict.Core;

/// <summary>
/// 0.13.0 (plan below-n-elided, owner Q1–Q5 2026-12-16; « cè » showed no « c'est » with N = 3): the elided forms (bare form +
/// word) whose <i>whole</i> pronunciation is the typed letters' sound join the same-sound group read as a finished word
/// (<see cref="RankedGroup"/> with <c>below</c>) — the below-N bar (<see cref="PredictionEngine.PredictSameSoundOnly"/>), and
/// through it the same-sound block of <see cref="SameSoundPlacement.First"/> (D43) and its arrows, there only for letters that
/// are no word (a typed « ces » keeps its block without c'est: measured). « cè » → c'est, s'est;
/// « tè » → t'es; « jé » → j'ai; « lo » → l'eau; « kil » → qu'il; « lè » → l'est (Q3). The sound is the bare form's SAMPA
/// followed by the word's, read with the split vowel key and the school norm's final vowel (D40 Q4:
/// <c>FromLexiquePhonKey(sampa, "c'est")</c> is /sɛ/), matched exactly, é / è only through the ticked pair (Q2): « té » →
/// t'es only with é / è, « ce » never (/sə/ ≠ /sɛ/, Q1). At most <see cref="SameSoundOnlySplitMax"/> tiles (Q4), scored as
/// the split pass scores a joined form (<see cref="JoinedScore"/>). <see cref="SameSoundOnlySplits"/> false: the results
/// without them, byte for byte.
/// </summary>
public sealed partial class PredictionEngine
{
    /// <summary>0.13.0 (plan below-n-elided): the elided forms in the finished-word same-sound group (the below-N bar, the
    /// D43 block, its arrows). False: the 0.13.0 results without them, byte for byte (Predict.Eval / Predict.Cli
    /// <c>--below-splits 0</c>).</summary>
    public bool SameSoundOnlySplits = true;
    /// <summary>0.13.0 (owner Q4): at most this many elided tiles in one group.</summary>
    public int SameSoundOnlySplitMax = 3;

    /// <summary>A word's pronunciation is kept for the elided forms when it has at most this many SAMPA symbols (the below-N
    /// bar holds a few letters; « c'est » needs 1).</summary>
    private const int BelowJoinedPhonMax = 8;

    /// <summary>The SAMPA of the entries that take an elision, of <see cref="BelowJoinedPhonMax"/> symbols at most (load).</summary>
    private Dictionary<int, string> _elPhon = new();

    /// <summary>One admitted elided form: its sound key and vowels (<see cref="PhoneticKey.FromLexiquePhonKey(string, string?)"/>
    /// of the bare form's SAMPA + the word's, with the joined spelling), the bare form (an index into
    /// <see cref="Elision.SplitForms"/>), the word's entry, the corpus count of the pair, whether its pronunciation ends in a
    /// sounded /s/, its pronunciation's hashes (as <c>_phon</c> / <c>_phonV</c>) and its written form.</summary>
    internal readonly record struct BelowJoinRow(string Key, ulong Vow, int B, int I, int Count, bool EndsS, int Phon, int PhonV, string Written);

    private sealed class BelowJoinTable
    {
        public BelowJoinRow[] Rows = Array.Empty<BelowJoinRow>();
        public string[] Keys = Array.Empty<string>();
        /// <summary>The <see cref="SplitMinCount"/> it was built with (a change rebuilds it).</summary>
        public int MinCount;
    }

    private BelowJoinTable? _belowJoined;
    private readonly object _belowJoinedLock = new();
    private (GrammarLexicon? G, string? P3, string? P2, string? P1, bool Par, bool Wide, Expect Ex) _belowExpect;

    /// <summary>
    /// The admitted elided forms, built once at the first query that needs them (the bare forms' successors are in by then):
    /// every pair « bare'word » the corpus wrote <see cref="SplitMinCount"/> times (A1, <see cref="SplitPair"/>), the word with
    /// its own pronunciation (A2: « est » only after c' s' n' qu' — and l' m', owner Q3: « il me l'est », « cela m'est
    /// égal »), <see cref="Elision.BelowJoinOk"/> (A3–A5). The query checks the rest (exclusions, floor, sound).
    /// </summary>
    private BelowJoinTable BelowJoined()
    {
        var t = Volatile.Read(ref _belowJoined);
        int min = SplitMinCount;
        if (t is not null && t.MinCount == min) return t;
        lock (_belowJoinedLock)
        {
            if (_belowJoined is { } t2 && t2.MinCount == min) return t2;
            var rows = new List<BelowJoinRow>(2048);
            for (int b = 0; b < _bareNext.Length && b < Elision.BareSampa.Count; b++)
            {
                var bs = Elision.BareSampa[b];
                if (bs is null || _bareNext[b].Map is not { Count: > 0 } map) continue;
                var bare = Elision.SplitForms[b];
                foreach (var (w, n) in map)
                {
                    if (!_idxOf.TryGetValue(w, out var i) || !_e[i].Elides || !_elPhon.TryGetValue(i, out var ph)) continue;
                    if (n < min || !SplitPair(b, i, n) || !Elision.BelowJoinOk(bare, w)) continue;
                    if (i == _estIdx && !(_estForm[b] || bare is "l" or "m")) continue;   // A2 (« t'est », « d'est »: no)
                    var sampa = bs + ph;
                    var written = Elision.Join(bare, _e[i].Ortho);
                    var k = PhoneticKey.FromLexiquePhonKey(sampa, written);
                    if (!PhoneticKey.HasVowel(k.Key)) continue;
                    rows.Add(new BelowJoinRow(k.Key, k.Vowels, b, i, n, sampa.EndsWith('s'), PhonHash(sampa),
                                              PhonHash(sampa.Replace('e', 'E').Replace('y', 'u')), written));
                }
            }
            rows.Sort((p, q) =>
            {
                int c = string.CompareOrdinal(p.Key, q.Key);
                return c != 0 ? c : string.CompareOrdinal(p.Written, q.Written);
            });
            var tb = new BelowJoinTable { Rows = rows.ToArray(), Keys = rows.Select(r => r.Key).ToArray(), MinCount = min };
            Volatile.Write(ref _belowJoined, tb);
            return tb;
        }
    }

    /// <summary>0.13.0 (Predict.Cli <c>--below-joined</c>, the reviewer's list; tests): every admitted elided form — its
    /// written form, sound key, vowel nibbles (hex) and corpus count, in key order.</summary>
    public IReadOnlyList<(string Written, string Key, string Vowels, int Count)> BelowJoinedRows() =>
        BelowJoined().Rows.Select(r => (r.Written, r.Key, r.Vow.ToString("x"), r.Count)).ToArray();

    /// <summary>
    /// The admitted elided forms whose whole sound is the group's key <paramref name="gk"/> (exactly, or through a ticked vowel
    /// pair: <see cref="VowelMatch.Tolerant"/>), for the typed letters — none with <see cref="SameSoundOnlySplits"/> off, after
    /// a capital inside a sentence (a name is asked for), right after an elided word (« d'o » is eau), or when the letters hold
    /// an apostrophe or a hyphen. When the letters are a word (<paramref name="refPhon"/> ≠ 0), its pronunciation must be the
    /// form's (or differ only by é / è and meet its vowels, as the group's R3 rule): « ces » → c'est, « ce » never. A6: not
    /// excluded (the word, the bare form), not « same-sound: never », above <see cref="SameSoundFloor"/>.
    /// </summary>
    /// <param name="belowBar">the below-N bar itself; false: the D43 block or its arrows, which never take qu'au / qu'aux
    /// (owner 2026-12-17: « le co » is conseil, corps…, /ko/ there is noise).</param>
    private List<(int Row, VowelMatch Vm)>? BelowJoinedFor(string typed, string typedLower, in SoundKey gk, int refPhon, int ti, string? c1,
                                                           bool[] xe, ExcludedWords x, GrammarLexicon g, bool belowBar)
    {
        if (!SameSoundOnlySplits || SameSoundOnlySplitMax <= 0 || _bareNext.Length == 0 || !PhoneticKey.HasVowel(gk.Key)) return null;
        foreach (var ch in typed) if (ch is '\'' or '’' or '-') return null;
        if (c1 is not null && Elision.IsBare(c1)) return null;   // right after « l' », « d' »…: the word itself is asked for
        bool afterDet = AfterDeterminer(c1);
        var t = BelowJoined();
        int p = LowerBound(t.Keys, gk.Key);
        if (p >= t.Keys.Length || t.Keys[p] != gk.Key) return null;
        double floor = Math.Log10(SameSoundFloor + 1);
        bool soundedOnly = JoinedSoundedOnly(typedLower), sounded = SoundsFinalS(typedLower) || soundedOnly;
        var tol = Tolerance;
        List<(int, VowelMatch)>? o = null;
        for (; p < t.Keys.Length && t.Keys[p] == gk.Key; p++)
        {
            var r = t.Rows[p];
            // owner 2026-12-17 (grammatical guard): no elided form right after a determiner (« un ti » is no t'y, « un do »
            // no d'eau) — but « ce n'est », « ce qu'il »; and no qu'au / qu'aux in the block
            if (afterDet && !(c1 == "ce" && Elision.SplitForms[r.B] is "n" or "qu")) continue;
            if (!belowBar && _e[r.I].OrthoLower is "au" or "aux") continue;
            var vm = SoundMatch(gk, 0, r.Vow, tol);
            if (vm == VowelMatch.None) continue;
            if (refPhon != 0)
            {
                if (r.Phon != refPhon && (VowelAnchor || r.PhonV != PhonVOf(ti, true))) continue;
            }
            else if (r.EndsS && !sounded || !r.EndsS && soundedOnly) continue;
            int i = r.I;
            if (!Injectable(i, xe) || _e[i].Freq < floor || x.SameSoundNever(i, _e[i].OrthoLower, g)) continue;
            int bi = _bareIdx[r.B], ba = _bareAposIdx[r.B];
            if (bi >= 0 && xe[bi] || ba >= 0 && xe[ba]) continue;
            (o ??= new List<(int, VowelMatch)>(4)).Add((p, vm));
        }
        return o;
    }

    /// <summary>Extra determiners of the guard (<see cref="AgreementContext.IsDeterminer"/> holds the agreement rules' list:
    /// articles, possessives, demonstratives, numerals).</summary>
    private static readonly HashSet<string> GuardDeterminers = new(StringComparer.Ordinal)
    { "leur", "quel", "quelle", "quels", "quelles", "chaque", "aucun", "aucune", "certains", "certaines", "différents", "différentes" };

    /// <summary>
    /// Owner 2026-12-17 (grammatical guard): is the previous word a determiner? An elided form (a clitic or « de » + word)
    /// never follows one: « le co » is not qu'au, « une lam » not l'an. The list is the one the grammar's agreement rules
    /// read for their Determiner expectation (<see cref="AgreementContext.IsDeterminer"/>, available without the grammar
    /// file) plus <see cref="GuardDeterminers"/>; « de la » ends in « la ».
    /// </summary>
    private static bool AfterDeterminer(string? c1) => c1 is not null && (AgreementContext.IsDeterminer(c1) || GuardDeterminers.Contains(c1));

    /// <summary>The grammatical guard for a joined form <paramref name="w"/> after <paramref name="context"/>: its last word
    /// is a determiner (« ce » before n' / qu' aside, « ce n'est »).</summary>
    private bool GuardedJoin(IReadOnlyList<string>? context, string w)
    {
        var (c1, _, _) = PrevWords(context);
        if (!AfterDeterminer(c1) || !Elision.IsJoined(w, out var bare, out _)) return false;
        return !(c1 == "ce" && bare.ToLowerInvariant() is "n" or "qu");
    }

    /// <summary>The best <see cref="SameSoundOnlySplitMax"/> of <paramref name="rows"/> as suggestions (green), each scored as
    /// the split pass scores a joined form, − <see cref="WTolerantVowel"/> through a ticked vowel pair; best first.</summary>
    private List<Suggestion> ScoreBelowJoined(List<(int Row, VowelMatch Vm)> rows, Ctx ctx, string? c1, string? c2, GrammarLexicon g)
    {
        var t = BelowJoined();
        double lift = ChainLift(c1, c2);
        var states = new JoinState[Elision.SplitForms.Count];
        for (int b = 0; b < states.Length; b++) states[b] = new JoinState(b);
        var o = new List<Suggestion>(rows.Count);
        foreach (var (p, vm) in rows)
        {
            var r = t.Rows[p];
            double sc = JoinedScore(ref states[r.B], r.I, ctx, c1, c2, lift, ref _belowExpect, g) - (vm == VowelMatch.Tolerant ? WTolerantVowel : 0);
            o.Add(new Suggestion(r.Written, sc, MatchKind.Phonetic));
        }
        o.Sort((a, b) =>
        {
            int s = b.Score.CompareTo(a.Score);
            return s != 0 ? s : string.CompareOrdinal(a.Word, b.Word);
        });
        if (o.Count > SameSoundOnlySplitMax) o.RemoveRange(SameSoundOnlySplitMax, o.Count - SameSoundOnlySplitMax);
        return o;
    }

    /// <summary>0.13.0 (the probe, <see cref="SoundKeysOf"/>): the sound keys of the joined form <paramref name="word"/> — the
    /// bare form's SAMPA + each homograph of its word's (with a kept pronunciation), and whether it ends in a sounded /s/.</summary>
    private void JoinedSoundKeys(string word, List<(string Key, bool EndsS)> into)
    {
        if (!Elision.IsJoined(word, out var bare, out var main)) return;
        int b = -1;
        for (int j = 0; j < Elision.SplitForms.Count; j++)
            if (string.Equals(Elision.SplitForms[j], bare, StringComparison.OrdinalIgnoreCase)) { b = j; break; }
        if (b < 0 || Elision.BareSampa[b] is not { } bs) return;
        var ml = main.ToLowerInvariant();
        if (!_strip.TryGetValue(PhoneticKey.StripLower(ml), out var l)) return;
        foreach (var i in l)
            if (string.Equals(_e[i].OrthoLower, ml, StringComparison.Ordinal) && _elPhon.TryGetValue(i, out var ph))
                into.Add((PhoneticKey.FromLexiquePhonKey(bs + ph, Elision.Join(bare.ToLowerInvariant(), ml)).Key, (bs + ph).EndsWith('s')));
    }

    /// <summary>
    /// Letters that can only end in a sounded /s/ for an elided form: « ss » / « sse » (<see cref="SoundsOnlyFinalS"/>), and
    /// also « ce » or a consonant + « se » after another letter (« conse », « tance »): their fold drops that /s/ as a plural
    /// s (« conse » → <c>kO</c>, which is qu'on), so only a form whose pronunciation ends in /s/ may come (measured: « le
    /// conse » brought qu'on, qu'ont before conseil).
    /// </summary>
    private static bool JoinedSoundedOnly(string lower)
    {
        if (SoundsOnlyFinalS(lower)) return true;
        if (lower.Length < 3) return false;
        return lower.EndsWith("ce", StringComparison.Ordinal)
               || lower.EndsWith("se", StringComparison.Ordinal) && "aeiouyéèêëàâîïôûùüœ".IndexOf(lower[^3]) < 0;
    }

    /// <summary>0.13.0 (Predict.Eval <c>--min-letters-probe</c>): does the joined form <paramref name="word"/> (« c'est ») sound
    /// like the typed letters read as a finished word? Recomputed from the pronunciations (not the table): the bare form's
    /// SAMPA + any homograph of its word's, its key equal to the letters' group key or fold, the vowels meeting them (exactly,
    /// or through the ticked pairs), no dropped final /s/ unless the letters sound it; when the letters are a word, its
    /// pronunciation too (« ce » is never c'est).</summary>
    private bool JoinedSoundsAsBelow(string t, string word, bool sentenceStart)
    {
        if (!Elision.IsJoined(word, out var bare, out var main)) return false;
        int b = -1;
        for (int j = 0; j < Elision.SplitForms.Count; j++)
            if (string.Equals(Elision.SplitForms[j], bare, StringComparison.OrdinalIgnoreCase)) { b = j; break; }
        if (b < 0 || Elision.BareSampa[b] is not { } bs) return false;
        var fk = TypedFinished(t);
        var lower = t.ToLowerInvariant();
        if (!sentenceStart && char.IsUpper(t[0])) return false;   // a capital inside a sentence: no elided form
        var gk = GroupKey(lower, fk, true, out int refPhon, out int ti);
        bool soundedOnly = JoinedSoundedOnly(lower), sounded = SoundsFinalS(lower) || soundedOnly;
        var tol = Tolerance;
        var ml = main.ToLowerInvariant();
        if (!_strip.TryGetValue(PhoneticKey.StripLower(ml), out var l)) return false;
        foreach (var i in l)
        {
            if (!string.Equals(_e[i].OrthoLower, ml, StringComparison.Ordinal) || !_elPhon.TryGetValue(i, out var ph)) continue;
            var sampa = bs + ph;
            var k = PhoneticKey.FromLexiquePhonKey(sampa, Elision.Join(bare.ToLowerInvariant(), ml));
            bool endsS = sampa.EndsWith('s');
            if (!sounded && endsS || soundedOnly && !endsS) continue;
            if (refPhon != 0 && PhonHash(sampa) != refPhon
                && (VowelAnchor || PhonHash(sampa.Replace('e', 'E').Replace('y', 'u')) != PhonVOf(ti, true))) continue;
            if (k.Key == gk.Key && PhoneticKey.Match(gk, 0, k.Vowels, tol, VowelAnchor) != VowelMatch.None) return true;
            if (refPhon == 0 && k.Key == fk.Key && PhoneticKey.Match(fk, 0, k.Vowels, tol, VowelAnchor) != VowelMatch.None) return true;
        }
        return false;
    }
}
