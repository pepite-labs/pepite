namespace Predict.Core;

/// <summary>
/// 0.13.0 (plan forgotten-mute-e, D46; owner Q1–Q7 2026-12-22, from « "fam" ne donne pas "femme" »). A pupil who forgets a
/// mute e changes the sound key: a final vowel + m / n reads as a nasal vowel (« fam » → <c>fA</c>, femme is <c>fam</c>), a
/// final c / g is hard, a final s after a vowel is /s/ not /z/ (« kris » → <c>kri</c>, crise is <c>kriz</c>). The letters
/// with the forgotten e (<see cref="PhoneticKey.MuteEForms"/>: « fame », « kome », « fames ») are looked up on the Lexique
/// rows only — in the same-sound block (D43), the below-N bar, the arrows ◀ ▶ (through <see cref="RankedGroup"/>) and the
/// ≈ list (<see cref="Check"/>, its last <see cref="MuteECheckSlots"/> slots) — each word after the exact ones
/// (<see cref="WTolerantMuteE"/>). Never for letters that are a word (Q3), after a capital inside a sentence, or with the
/// same-sound block off (<see cref="SameSoundPlacement.First"/> only: the 0.11.2 placement is unchanged).
/// </summary>
public sealed partial class PredictionEngine
{
    /// <summary>0.13.0 (D46, owner Q6): always on; off only for Predict.Eval / Predict.Cli (<c>--mute-e 0</c>): the
    /// results without it, byte for byte.</summary>
    public bool ForgottenMuteE = true;
    /// <summary>0.13.0 (D46, owner Q2): the penalty (log10 scale) of a word found only through a forgotten mute e — after
    /// the exact same-sound words, but a frequent one can still pass a rare exact one (« fam » → femme before fend).
    /// Light sweep 0.5 / 1.0 / 1.5 (evaluation.md § e muet oublié).</summary>
    public double WTolerantMuteE = 1.0;
    /// <summary>0.13.0 (D46, owner Q4): the last slots of the ≈ list kept for the forgotten-e words when there are some
    /// (« fam » ≈ fan, fans, fend, fends, femme, femmes).</summary>
    public int MuteECheckSlots = 2;

    /// <summary>0.13.0 (D46, Predict.Eval's report line): the same-sound queries (the block of <see cref="Predict"/>, the
    /// below-N bar) that looked up forgotten-e forms, and those whose result held at least one word found that way.</summary>
    public (long Asked, long Shown) MuteECount => (Interlocked.Read(ref _meAsked), Interlocked.Read(ref _meShown));
    private long _meAsked, _meShown;

    /// <summary>What a <see cref="RankedGroup"/> query did with the forgotten-e forms (the counters' input).</summary>
    private sealed class MuteETrace
    {
        public bool Asked;
        public HashSet<string>? Words;
    }

    /// <summary>Counts a traced query: asked, and shown when <paramref name="shown"/> holds one of its words.</summary>
    private void CountMuteE(MuteETrace t, IEnumerable<Suggestion> shown)
    {
        if (!t.Asked) return;
        Interlocked.Increment(ref _meAsked);
        if (t.Words is null) return;
        foreach (var s in shown) if (t.Words.Contains(s.Word)) { Interlocked.Increment(ref _meShown); return; }
    }

    /// <summary>
    /// 0.13.0 (D46): the forgotten-e forms of <paramref name="typed"/> to look up — none when the switch is off, the same-sound
    /// block is off (not <see cref="SameSoundPlacement.First"/>), the letters are a word (<paramref name="isWord"/>, owner
    /// Q3), after a capital inside a sentence, or when a form reads as the letters do (key and vowels; <paramref name="fin"/>:
    /// the finished-word reading of below N and the ≈ list) or as a key of fewer than 2 symbols or without a vowel.
    /// </summary>
    private IReadOnlyList<string> MuteEVariantsFor(string typed, bool sentenceStart, bool fin, bool isWord)
    {
        var k = MuteEVariantKeys(typed, sentenceStart, fin, isWord);
        if (k is null) return Array.Empty<string>();
        var o = new string[k.Count];
        for (int j = 0; j < o.Length; j++) o[j] = k[j].Form;
        return o;
    }

    /// <summary><see cref="MuteEVariantsFor"/> with each kept form's key (in that reading); null when there is none.</summary>
    private List<(string Form, SoundKey Key)>? MuteEVariantKeys(string typed, bool sentenceStart, bool fin, bool isWord)
    {
        if (!ForgottenMuteE || SameSoundMode != SameSoundPlacement.First || isWord || string.IsNullOrEmpty(typed)
            || !sentenceStart && char.IsUpper(typed[0])) return null;
        var forms = PhoneticKey.MuteEForms(typed);
        if (forms.Count == 0) return null;
        var tk = fin ? TypedFinished(typed) : PhoneticKey.FoldKey(typed);
        List<(string, SoundKey)>? o = null;
        foreach (var f in forms)
        {
            var fk = fin ? TypedFinished(f) : PhoneticKey.FoldKey(f);
            if (fk.Key.Length < 2 || !PhoneticKey.HasVowel(fk.Key)) continue;
            if (fk.Key == tk.Key && fk.Vowels == tk.Vowels) continue;   // the e changes nothing (« kris » → « kries »)
            (o ??= new List<(string, SoundKey)>(2)).Add((f, fk));
        }
        return o;
    }

    /// <summary>0.13.0 (D46, Predict.Eval <c>--mute-e-noise</c>): the forgotten-e spellings of <paramref name="typed"/> when the
    /// letters are no word (<see cref="PhoneticKey.MuteEForms"/>), and those the same-sound block looks up (their key differs
    /// from the letters', the finished-word reading).</summary>
    internal (IReadOnlyList<string> Forms, IReadOnlyList<string> Kept) MuteEProbe(string typed, bool sentenceStart)
    {
        var t = (typed ?? "").Trim();
        if (t.Length == 0 || IsWordForMuteE(t, true)) return (Array.Empty<string>(), Array.Empty<string>());
        return (PhoneticKey.MuteEForms(t), MuteEVariantsFor(t, sentenceStart, true, false));
    }

    /// <summary>0.13.0 (D46, owner Q3): are the letters a word for the forgotten-e rule — a lexicon word of at least
    /// <see cref="SameSoundFloor"/> per million with its own pronunciation (the <c>refPhon</c> test of
    /// <see cref="GroupKey"/>), or a personal word? « kan », « dom » (under the floor) are not.</summary>
    private bool IsWordForMuteE(string typed, bool fin)
    {
        var fk = fin ? TypedFinished(typed) : PhoneticKey.FoldKey(typed);
        GroupKey(typed.ToLowerInvariant(), fk, fin, out int refPhon, out _);
        return refPhon != 0 || _user.Contains(typed);
    }

    /// <summary>
    /// 0.13.0 (D46): the words of the forgotten-e <paramref name="forms"/> — each form's same-sound group
    /// (<see cref="SameSoundGroup"/>: Lexique rows, its exclusions, floors and vowel test), with its penalty
    /// (<see cref="WTolerantMuteE"/>, + <see cref="WTolerantVowel"/> through a ticked vowel pair). Left out: a joined form,
    /// a word of the letters' own group (<paramref name="exact"/>), and, unless <paramref name="belowBar"/>, a word the
    /// letters begin (owner Q5: « pom » → pomme stays a completion from N letters) — literally, accents included, as the
    /// prefix pass reads them: « am » → âme and « dom » → dôme are no completions, so they stay. Null when there is none.
    /// </summary>
    private List<(int I, double Pen)>? MuteEGroup(string typedLower, IReadOnlyList<string> forms, bool below, bool belowBar,
                                                  List<int> exact, bool[] xe, ExcludedWords x, GrammarLexicon g)
    {
        List<(int I, double Pen)>? o = null;
        foreach (var f in forms)
        {
            var fl = f.ToLowerInvariant();
            var fk = below ? TypedFinished(fl) : PhoneticKey.FoldKey(fl);
            var mi = new List<int>(8);
            var mt = new HashSet<int>();
            SameSoundGroup(fl, fk, xe, x, g, mi, below, mt, soundedS: fl.EndsWith("ce", StringComparison.Ordinal));
            foreach (var i in mi)
            {
                if (exact.Contains(i) || Elision.IsJoined(_e[i].Ortho)) continue;
                if (!belowBar && _e[i].OrthoLower.StartsWith(typedLower, StringComparison.Ordinal)) continue;
                bool seen = false;
                if (o is not null) foreach (var (j, _) in o) if (j == i) { seen = true; break; }
                if (seen) continue;
                (o ??= new List<(int, double)>(8)).Add((i, WTolerantMuteE + (mt.Contains(i) ? WTolerantVowel : 0)));
            }
        }
        return o;
    }

    /// <summary>
    /// 0.13.0 (D46, owner Q4): the ≈ list's forgotten-e words for <paramref name="w"/> — the Lexique rows (never a spelling
    /// row) of each form's finished-word key, offerable, not joined, not a « same-sound: never » lemma (as the same-sound
    /// group: « kon » never ≈ conne through the variant), vowels meeting (exactly or through a ticked pair). Null when there
    /// is none.
    /// </summary>
    private List<int>? MuteECheckHits(string w, bool[] xe, ExcludedWords x)
    {
        // the cheap tests first (one call per finished word, on the UI thread): no word test for letters with no form
        if (!ForgottenMuteE || SameSoundMode != SameSoundPlacement.First) return null;
        var forms = MuteEVariantKeys(w, true, true, false);
        if (forms is null || IsWordForMuteE(w, true)) return null;   // the word test last: most letters stop before it
        var tol = Tolerance;
        var g = _grammar;
        bool lone = _lone.Of.Count > 0;
        List<int>? o = null;
        foreach (var (f, fk) in forms)
        {
            // a form ending in « ce » sounds its final /s/, which the key drops: only such words (« glace », not « glas »)
            bool sOnly = f.EndsWith("ce", StringComparison.OrdinalIgnoreCase);
            for (int p = LowerBound(_fKeys, fk.Key); p < _fKeys.Length && _fKeys[p] == fk.Key; p++)
            {
                int i = _fIdx[p];
                if (_lexPos[i] != p || lone && _lone.Of.ContainsKey(i)) continue;
                Add(i, _fVow[p], fk, sOnly);
            }
            if (lone && _lone.ByKey.TryGetValue(fk.Key, out var lr))
                foreach (var r in lr) if (r.Lex) Add(r.I, r.Vow, fk, sOnly);
        }
        return o;

        void Add(int i, ulong vow, in SoundKey fk, bool sOnly)
        {
            if (sOnly && !_endsS[i]) return;
            if (!Offerable(i, w, xe) || Elision.IsJoined(_e[i].Ortho) || o is not null && o.Contains(i)
                || x.SameSoundNever(i, _e[i].OrthoLower, g)) return;
            if (SoundMatch(fk, 0, vow, tol) == VowelMatch.None) return;
            (o ??= new List<int>(4)).Add(i);
        }
    }
}
