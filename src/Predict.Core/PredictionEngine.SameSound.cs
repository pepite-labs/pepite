namespace Predict.Core;

/// <summary>0.11.2 (same-sound words): where <see cref="PredictionEngine.SameSoundMode"/> puts the words that sound exactly
/// like the typed letters.</summary>
public enum SameSoundPlacement
{
    /// <summary>No same-sound step (the 0.11 results, byte for byte).</summary>
    Off,
    /// <summary>Always pulled into the bar: those already in it stay where they are, the missing ones take the places of the
    /// weakest other words at the bar's end.</summary>
    InBar,
    /// <summary>The owner's choice (B2): letters that are not a word (« sin ») get the group right after the first tile;
    /// letters that are a word (« ver ») get its homophones pulled into the bar as <see cref="InBar"/>.</summary>
    AfterFirst,
}

/// <summary>
/// 0.11.2 (owner, 2026-11-28: « un enfant qui tape "sin" ne voit pas saint, sein… »). The sound pass is a prefix search, so a
/// word that sounds exactly like the typed letters only gets its language-model score while the literal completions also get
/// the prefix bonus: « sin » showed sinon, singe, sinistre… and rarely saint, sein, sain. This self-contained candidate source
/// (id <see cref="SameSoundSourceId"/>; a kind of the planned 0.12 candidate sources) finds the exact-same-sound group and puts
/// it in the bar without touching slot 1, so the keystroke savings (top-1) never change.
/// </summary>
public sealed partial class PredictionEngine
{
    /// <summary>The source / rule id of the same-sound words (logs, docs, the 0.12 candidate sources).</summary>
    public const string SameSoundSourceId = "same-sound";

    /// <summary>0.11.2: where the same-sound group goes (default <see cref="SameSoundPlacement.AfterFirst"/>, owner B2);
    /// <see cref="SameSoundPlacement.Off"/> = the results without it, byte for byte.</summary>
    public SameSoundPlacement SameSoundMode = SameSoundPlacement.AfterFirst;
    /// <summary>0.11.2: typed letters needed before the group is looked for (2 letters: « so » is still every word in so…).</summary>
    public int SameSoundFrom = 3;
    /// <summary>0.11.2 (<see cref="SameSoundPlacement.AfterFirst"/>): typed letters needed before a non-word puts the group right
    /// after the first tile; with fewer, it is pulled into the bar like a word's.</summary>
    public int SameSoundFirstFrom = 3;
    /// <summary>0.11.2: a group word needs this frequency (per million): no « taon », « vair », « seing ».</summary>
    public double SameSoundFloor = 1.0;
    /// <summary>0.11.2: at most this many group tiles; 0 = ⌈<see cref="ExactBar"/> / 2⌉, at most 4 (half the bar stays the
    /// completions).</summary>
    public int SameSoundMax = 0;

    private int SameSoundLimit => SameSoundMax > 0 ? SameSoundMax : Math.Min(4, (Math.Max(2, ExactBar) + 1) / 2);

    /// <summary>
    /// The exact-same-sound group of <paramref name="typedLower"/> (entry indices, in key order) into <paramref name="into"/>.
    /// A typed lexicon word of at least <see cref="SameSoundFloor"/> per million: the words with its own Lexique pronunciation
    /// (« lait » → laid, laie; « cou » → coup, coût; « pou » → pouls, not pu). Otherwise the words whose Lexique key is the typed letters'
    /// fold, without a sounded final /s/ unless the letters end in s / ce (« so » → seau, saut, sot, sceau, not sauce; « san »
    /// → sang, sans, cent, not sens; « sos » → sauce).
    /// Never an excluded word (<paramref name="xe"/>), a « same-sound: never » lemma of the reviewed list
    /// (<see cref="ExcludedWords.SameSoundNever"/>), a word under the floor, a spelling the reference does not list, a bare
    /// elision form, a single letter (« q » for « kou ») or a name (a capital in the lexicon). Near sounds (é / è / eu, u / ou) only meet in the second rule, where
    /// the typed letters cannot tell them apart.
    /// </summary>
    private void SameSoundGroup(string typedLower, string fold, bool[] xe, ExcludedWords x, GrammarLexicon g, List<int> into)
    {
        double floor = Math.Log10(SameSoundFloor + 1);
        int refPhon = 0;
        string key = fold;
        if (_idxOf.TryGetValue(typedLower, out var ti) && _e[ti].Freq >= floor && _phon[ti] != 0 && _lexPos[ti] >= 0)
        {
            refPhon = _phon[ti];
            key = _fKeys[_lexPos[ti]];   // « lait » folds to « let », is pronounced « le »
        }
        if (key.Length < 2) return;
        // letters that end in s / ce sound the /s/ the key drops: then the words with a sounded final /s/ belong too (« sos »
        // → sauce)
        bool sounded = typedLower.EndsWith('s') || typedLower.EndsWith("ce", StringComparison.Ordinal);
        for (int p = LowerBound(_fKeys, key); p < _fKeys.Length && _fKeys[p] == key; p++)
        {
            int i = _fIdx[p];
            // the key checked with the pronunciation's hash: two pronunciations with one hash would also need one key
            if (_lexPos[i] != p) continue;
            if (refPhon != 0 ? _phon[i] != refPhon : _endsS[i] && !sounded) continue;
            if (xe[i] || _e[i].Freq < floor || _bare[i] || _e[i].Ortho.Length < 2 || Elision.IsNoise(_e[i].Ortho) || char.IsUpper(_e[i].Ortho[0])
                || _unlisted.Count > 0 && _unlisted.Contains(_e[i].OrthoLower)
                || x.SameSoundNever(i, _e[i].OrthoLower, g)) continue;
            into.Add(i);
        }
    }

    /// <summary>
    /// Puts the same-sound group in the ranked window <paramref name="res"/> (after <see cref="CapNames"/>, before
    /// <see cref="PlaceExact"/>), then keeps <paramref name="k"/>. A group word already scored keeps its score; a missing one
    /// gets the sound pass's (<paramref name="score"/>). Green (<see cref="MatchKind.Phonetic"/>), except a literal prefix
    /// (blue). One tile per lemma, the lemma's own form preferred (« sein », not « seins »), at most
    /// <see cref="SameSoundLimit"/>; the best result and the typed word always stay. Not a word, from
    /// <see cref="SameSoundFirstFrom"/> letters (<see cref="SameSoundPlacement.AfterFirst"/>): the group right after the first
    /// tile (from slot 1 only when the best result is in it). Otherwise: the group pulled into the bar (those in it stay; the
    /// missing ones at its end). A missing group word takes the place of the weakest ordinary filler of the bar (a
    /// sound-prefix or correction candidate, never slot 1); a protected tile (<paramref name="isProtected"/>) is never
    /// pushed out, so a group word with no such place is left out.
    /// </summary>
    private Suggestion[] PlaceSameSound(Suggestion[] res, Dictionary<string, (double score, MatchKind kind)> best, string typedLower,
                                        string fold, int k, bool known, SameSoundPlacement mode, Func<string, double, double>? adj,
                                        Func<string, bool> name, bool[] xe, Func<int, double> score, GrammarLexicon g,
                                        Func<Suggestion, bool> isProtected, ExcludedWords x)
    {
        var idx = new List<int>(8);
        SameSoundGroup(typedLower, fold, xe, x, g, idx);
        if (idx.Count == 0) return res;
        string? top = res.Length > 0 ? res[0].Word : null;

        // the candidates, scored as the ranking scores them
        var c = new List<(Suggestion S, int I, bool Pinned)>(idx.Count);
        foreach (var i in idx)
        {
            var w = _e[i].Ortho;
            MatchKind kind = MatchKind.Phonetic;
            double sc;
            if (best.TryGetValue(w, out var v)) { sc = v.score; if (v.kind == MatchKind.Prefix) kind = MatchKind.Prefix; }
            else sc = score(i);
            bool pinned = string.Equals(w, top, StringComparison.Ordinal) || string.Equals(_e[i].OrthoLower, typedLower, StringComparison.Ordinal);
            c.Add((new Suggestion(w, adj is null ? sc : adj(w, sc), kind, name(w)), i, pinned));
        }

        // one tile per lemma: a form whose lemmas a shorter group form has too gives way to it (« seins » to « sein »)
        bool[]? dropped = null;
        if (!g.IsEmpty)
            for (int a = 0; a < c.Count; a++)
            {
                if (c[a].Pinned) continue;
                var la = g.LemmasOf(c[a].I);
                if (la.IsEmpty) continue;
                for (int b = 0; b < c.Count; b++)
                    if (b != a && c[b].S.Word.Length < c[a].S.Word.Length && AllIn(la, g.LemmasOf(c[b].I))) { (dropped ??= new bool[c.Count])[a] = true; break; }
            }
        var order = new List<int>(c.Count);
        for (int a = 0; a < c.Count; a++) if (dropped is null || !dropped[a]) order.Add(a);
        order.Sort((x, y) =>
        {
            if (c[x].Pinned != c[y].Pinned) return c[x].Pinned ? -1 : 1;   // the best result and the typed word are kept first
            int s = c[y].S.Score.CompareTo(c[x].S.Score);
            return s != 0 ? s : c[x].S.Word.Length.CompareTo(c[y].S.Word.Length);
        });
        int max = SameSoundLimit;
        var h = new List<Suggestion>(max);
        var covered = new List<int>(8);
        foreach (var a in order)
        {
            if (h.Count >= max) break;
            var la = g.IsEmpty ? ReadOnlySpan<int>.Empty : g.LemmasOf(c[a].I);
            if (!c[a].Pinned && !la.IsEmpty && AllIn(la, covered)) continue;   // its lemmas already have a tile
            h.Add(c[a].S);
            foreach (var l in la) if (!covered.Contains(l)) covered.Add(l);
        }
        // by score; the best result first when it is in the group (slot 1 never changes)
        h.Sort((x, y) =>
        {
            bool tx = string.Equals(x.Word, top, StringComparison.Ordinal), ty = string.Equals(y.Word, top, StringComparison.Ordinal);
            if (tx != ty) return tx ? -1 : 1;
            int s = y.Score.CompareTo(x.Score);
            return s != 0 ? s : x.Word.Length.CompareTo(y.Word.Length);
        });

        // owner 2026-11-28: a group word only takes the place of an ordinary filler (a sound-prefix or correction candidate);
        // a protected tile (a literal completion, the typed word, a ticked-pair word, an agreeing sibling, a personal word,
        // a name) always stays in the bar, and a group word that finds no such place is left out
        int bar = Math.Max(2, ExactBar);   // not k: Predict(k) stays a prefix of Predict(n)
        var win = new List<Suggestion>(Math.Min(bar, res.Length) + h.Count);
        for (int j = 0; j < res.Length && j < bar; j++) win.Add(res[j]);
        var missing = new List<Suggestion>(h.Count);
        foreach (var q in h) if (!Has(win, q.Word)) missing.Add(q);
        int room = bar - win.Count;
        var gone = new List<Suggestion>(missing.Count);
        for (int j = win.Count - 1; j >= 1 && room < missing.Count; j--)
            if (!Has(h, win[j].Word) && !isProtected(win[j])) { gone.Insert(0, win[j]); win.RemoveAt(j); room++; }
        var admitted = new List<Suggestion>(Math.Min(room, missing.Count));
        for (int j = 0; j < missing.Count && j < room; j++) admitted.Add(missing[j]);
        if (admitted.Count == 0 && !(mode == SameSoundPlacement.AfterFirst && !known && typedLower.Length >= SameSoundFirstFrom)) return res;

        var o = new List<Suggestion>(res.Length + admitted.Count);
        if (mode == SameSoundPlacement.AfterFirst && !known && typedLower.Length >= SameSoundFirstFrom)
        {
            // not a word: the group (those in the bar and those admitted) right after the first tile, by score
            var grp = new List<Suggestion>(h.Count);
            foreach (var q in h) if (Has(win, q.Word) || Has(admitted, q.Word)) grp.Add(q);
            bool topIn = top is not null && Has(grp, top);
            if (!topIn && win.Count > 0) o.Add(win[0]);
            o.AddRange(grp);
            for (int j = topIn ? 0 : 1; j < win.Count; j++) if (!Has(grp, win[j].Word)) o.Add(win[j]);
        }
        else
        {
            // a word: those in the bar stay where they are, the admitted ones at its end
            o.AddRange(win);
            o.AddRange(admitted);
        }
        o.AddRange(gone);
        for (int j = bar; j < res.Length; j++) if (!Has(o, res[j].Word)) o.Add(res[j]);
        return Keep(o, k);

        static Suggestion[] Keep(List<Suggestion> l, int k) => l.Count > k ? l.GetRange(0, k).ToArray() : l.ToArray();

        static bool Has(List<Suggestion> l, string w)
        {
            foreach (var s in l) if (string.Equals(s.Word, w, StringComparison.Ordinal)) return true;
            return false;
        }
    }

    /// <summary>Tests: the group of <paramref name="typed"/> (<see cref="SameSoundGroup"/>, before the one-tile-per-lemma
    /// rule), whatever the mode, the bar or the number of letters.</summary>
    internal IReadOnlyList<string> SameSoundOf(string typed)
    {
        var t = (typed ?? "").Trim();
        var idx = new List<int>(8);
        var x = _excluded;
        if (t.Length > 0) SameSoundGroup(t.ToLowerInvariant(), PhoneticKey.Fold(t), Xe(x), x, _grammar, idx);
        var o = new string[idx.Count];
        for (int j = 0; j < o.Length; j++) o[j] = _e[idx[j]].Ortho;
        return o;
    }

    /// <summary>Every lemma of <paramref name="a"/> is in <paramref name="b"/>.</summary>
    private static bool AllIn(ReadOnlySpan<int> a, ReadOnlySpan<int> b)
    {
        foreach (var x in a) if (b.IndexOf(x) < 0) return false;
        return true;
    }

    private static bool AllIn(ReadOnlySpan<int> a, List<int> b)
    {
        foreach (var x in a) if (!b.Contains(x)) return false;
        return true;
    }
}
