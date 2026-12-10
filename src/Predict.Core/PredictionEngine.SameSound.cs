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
    /// <param name="below">0.12.0 (<see cref="PredictSameSoundOnly"/>): a one-symbol key is looked up too (« o » → eau, au),
    /// and a one-letter form counts as a word only from <see cref="SameSoundOnlyLetterFloor"/> per million (à, a, y; not
    /// the letters' names: typed « e » is not /ø/, « b » not /be/). False: the 0.11.2 group, byte for byte.</param>
    /// <returns>The key looked up (the typed word's own Lexique key, else <paramref name="fold"/>).</returns>
    private string SameSoundGroup(string typedLower, string fold, bool[] xe, ExcludedWords x, GrammarLexicon g, List<int> into,
                                  bool below = false)
    {
        double floor = Math.Log10(SameSoundFloor + 1);
        double letter = Math.Log10(SameSoundOnlyLetterFloor + 1);
        string key = GroupKey(typedLower, fold, below, out int refPhon);
        if (key.Length < (below ? 1 : 2)) return key;
        // 0.12.0: below N, a key with no vowel is no word's sound (« j », « l »: not « je », « le », whose mute e the key drops)
        if (below && !PhoneticKey.HasVowel(key)) return key;
        // letters that end in s / ce sound the /s/ the key drops: then the words with a sounded final /s/ belong too (« sos »
        // → sauce)
        bool sounded = typedLower.EndsWith('s') || typedLower.EndsWith("ce", StringComparison.Ordinal);
        for (int p = LowerBound(_fKeys, key); p < _fKeys.Length && _fKeys[p] == key; p++)
        {
            int i = _fIdx[p];
            // the key checked with the pronunciation's hash: two pronunciations with one hash would also need one key
            if (_lexPos[i] != p) continue;
            Try(i);
        }
        // 0.12.0: a one-symbol Lexique key that _fKeys does not hold (« haut » /o/, « et » /e/)
        if (below && key.Length == 1 && _lex1.TryGetValue(key, out var one))
            foreach (var i in one) Try(i);
        return key;

        void Try(int i)
        {
            if (refPhon != 0 ? _phon[i] != refPhon : _endsS[i] && !sounded) return;
            if (xe[i] || _e[i].Freq < floor || _bare[i] || _e[i].Ortho.Length < 2 && !(below && _e[i].Freq >= letter)
                || Elision.IsNoise(_e[i].Ortho) || char.IsUpper(_e[i].Ortho[0])
                || _unlisted.Count > 0 && _unlisted.Contains(_e[i].OrthoLower)
                || x.SameSoundNever(i, _e[i].OrthoLower, g)) return;
            into.Add(i);
        }
    }

    /// <summary>The key <see cref="SameSoundGroup"/> looks up: a typed lexicon word of at least <see cref="SameSoundFloor"/>
    /// per million → its own Lexique key and pronunciation (<paramref name="refPhon"/>), else <paramref name="fold"/> (and 0).
    /// <paramref name="below"/>: a one-symbol Lexique key too, a one-letter word only from
    /// <see cref="SameSoundOnlyLetterFloor"/>.</summary>
    private string GroupKey(string typedLower, string fold, bool below, out int refPhon)
    {
        double floor = Math.Log10(SameSoundFloor + 1);
        refPhon = 0;
        if (_idxOf.TryGetValue(typedLower, out var ti) && _e[ti].Freq >= floor && _phon[ti] != 0
            && (_lexPos[ti] >= 0 || below && _lex1Of.ContainsKey(ti))
            && (!below || typedLower.Length >= 2 || _e[ti].Freq >= Math.Log10(SameSoundOnlyLetterFloor + 1)))
        {
            refPhon = _phon[ti];
            return _lexPos[ti] >= 0 ? _fKeys[_lexPos[ti]] : _lex1Of[ti];   // « lait » folds to « let », is pronounced « le »
        }
        return fold;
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

    // ---- 0.12.0 (teacher feedback, plan teacher-feedback-0.12 I2): below « Proposer des mots après N lettres »

    /// <summary>0.12.0 (<see cref="PredictSameSoundOnly"/>): a one-letter form (« à », « a », « y ») is a word of the group
    /// from this frequency (per million) only; the letters' own names (« o », « b », « t »: 3–90 per million) never are.</summary>
    public double SameSoundOnlyLetterFloor = 1000.0;

    /// <summary>
    /// 0.12.0 (teacher feedback, owner decisions 1–2): the bar while fewer letters than the profile's « Proposer des mots
    /// après N lettres » are typed — only the words that sound exactly like the typed letters (« mai » → mai, mais, mets,
    /// never « même », whose sound only begins like them). The exact-same-sound group of <see cref="SameSoundGroup"/>, a
    /// one-symbol key allowed (« o » → eau, au, haut); the typed word itself when it is a word (the ✓ rule: lexicon or
    /// personal, never a pack-only name); personal and lesson words (« Mes mots ») only when their sound key is the
    /// letters' (decision 2). No prefix, tolerant, edit, split or name pass: after a capital inside a sentence (a name is
    /// asked for) only same-sound personal words. Each word scored by the language model in <paramref name="context"/>
    /// (as the sound pass scores it, the agreement term included), one tile per lemma, by score, the typed word kept in the
    /// bar, then <paramref name="k"/> (fewer words are the first ones of more); blue (<see cref="MatchKind.Prefix"/>) when
    /// it begins with the typed letters, green otherwise. The exclusion safety net (<see cref="Net"/>) as for
    /// <see cref="Predict"/>; the « same-sound: never » lemmas stay out through the group.
    /// </summary>
    public IReadOnlyList<Suggestion> PredictSameSoundOnly(string typed, IReadOnlyList<string>? context = null, int k = 8,
                                                          bool sentenceStart = false)
    {
        var x = _excluded;   // one snapshot for the query and its safety net
        return Net(SameSoundOnlyCore(typed, context, k, sentenceStart, x), x);
    }

    private Suggestion[] SameSoundOnlyCore(string typed, IReadOnlyList<string>? context, int k, bool sentenceStart, ExcludedWords x)
    {
        typed = (typed ?? "").Trim();
        if (typed.Length == 0 || k <= 0) return Array.Empty<Suggestion>();
        var (h, pinned) = RankedGroup(typed, context, sentenceStart, x, below: true);
        if (h.Count == 0) return Array.Empty<Suggestion>();
        // the typed word stays in the bar (its last slot at worst), whatever k: Predict(k) stays a prefix of Predict(n)
        int bar = Math.Max(2, ExactBar);
        if (pinned is { } pw)
        {
            int at = h.IndexOf(pw);
            if (at >= bar) { h.RemoveAt(at); h.Insert(bar - 1, pw); }
        }
        return h.Count > k ? h.GetRange(0, k).ToArray() : h.ToArray();
    }

    /// <summary>
    /// 0.12.0 (I6, D39, « page suivante »): the same-sound words <paramref name="visible"/> (the bar as shown, after trimming)
    /// does not hold, for the arrow's next pages — the exact-same-sound group of <paramref name="typed"/> as
    /// <see cref="Predict"/> looks it up (from <see cref="SameSoundFrom"/> letters), with the same-sound personal and lesson
    /// words (owner Q-D), each scored by the language model in <paramref name="context"/>, one per lemma, best first. Left
    /// out: the visible words (any case), a word whose lemmas a visible word already covers (« seins » after « sein »; never the
    /// typed word itself, which comes back when the bar does not show it: an exact typed word trimmed off page 1 is on page 2).
    /// Nothing with <see cref="SameSoundMode"/> Off, under <see cref="SameSoundFrom"/> letters, or after a
    /// capital inside a sentence (a name is asked for). Through the exclusion safety net (<see cref="Net"/>), then
    /// <paramref name="max"/>. A query apart: <see cref="Predict"/>, <see cref="PredictSameSoundOnly"/> and
    /// <see cref="PredictNext"/> never change (page 1 stays byte for byte).
    /// </summary>
    public IReadOnlyList<Suggestion> SameSoundMore(string typed, IReadOnlyList<string>? context, IReadOnlyCollection<string> visible,
                                                   bool sentenceStart, int max = 12)
    {
        typed = (typed ?? "").Trim();
        if (max <= 0 || SameSoundMode == SameSoundPlacement.Off || typed.Length < SameSoundFrom
            || !sentenceStart && char.IsUpper(typed[0])) return Array.Empty<Suggestion>();
        var x = _excluded;   // one snapshot for the query and its safety net
        var entries = new Dictionary<string, int>(StringComparer.Ordinal);
        var (h, _) = RankedGroup(typed, context, sentenceStart, x, below: false, entries);
        if (h.Count == 0) return Array.Empty<Suggestion>();
        var gq = _grammar;
        var seen = new HashSet<string>(visible, StringComparer.OrdinalIgnoreCase);   // the typed word too when it is visible
        var covered = new List<int>(8);
        if (!gq.IsEmpty)
            foreach (var v in visible)
                if (!string.IsNullOrEmpty(v) && _idxOf.TryGetValue(v.ToLowerInvariant(), out var vi))
                    foreach (var l in gq.LemmasOf(vi)) if (!covered.Contains(l)) covered.Add(l);
        var o = new List<Suggestion>(Math.Min(max, h.Count));
        foreach (var s in h)
        {
            if (seen.Contains(s.Word)) continue;
            if (!gq.IsEmpty && !string.Equals(s.Word, typed, StringComparison.OrdinalIgnoreCase) && entries.TryGetValue(s.Word, out var i))
            {
                var la = gq.LemmasOf(i);
                if (!la.IsEmpty && AllIn(la, covered)) continue;   // its lemmas already have a tile on the bar
            }
            o.Add(s);
        }
        var net = Net(o.ToArray(), x);
        return net.Count > max ? net.Take(max).ToArray() : net;
    }

    /// <summary>
    /// 0.12.0 (I6, D39): the ranked exact-same-sound group of <paramref name="typed"/> (trimmed, not empty) — the core of
    /// <see cref="PredictSameSoundOnly"/> (<paramref name="below"/> true: one-symbol keys, its one-letter floor) and of
    /// <see cref="SameSoundMore"/> (false: the group <see cref="Predict"/> places, from <see cref="SameSoundFrom"/> letters).
    /// Group words, same-sound personal and lesson words (decision 2), the typed word under the ✓ rule; each scored by the
    /// language model in <paramref name="context"/>, one per lemma, by score (no cap, no pinning: the callers do that).
    /// </summary>
    /// <param name="entries">when not null, filled with each lexicon word's entry index (its lemmas; personal words have
    /// none), keyed by its word (the words are distinct).</param>
    /// <returns>The words, best first, and the typed word's suggestion (<c>Pinned</c>) when it is among them.</returns>
    private (List<Suggestion> Words, Suggestion? Pinned) RankedGroup(string typed, IReadOnlyList<string>? context, bool sentenceStart,
                                                                     ExcludedWords x, bool below, Dictionary<string, int>? entries = null)
    {
        var none = (new List<Suggestion>(), (Suggestion?)null);
        var xe = Xe(x);
        var typedLower = typed.ToLowerInvariant();
        var fold = PhoneticKey.Fold(typed);
        var gq = _grammar;   // one grammar snapshot for the query
        var u = _user;       // one personal-words snapshot
        bool capital = !sentenceStart && char.IsUpper(typed[0]);
        var idx = new List<int>(8);
        // a capital inside a sentence asks for a name: no lexicon group (Predict holds its sound pass back there too)
        string key = capital ? fold : SameSoundGroup(typedLower, fold, xe, x, gq, idx, below);
        int refPhon = 0;
        if (!capital) GroupKey(typedLower, fold, below, out refPhon);
        bool sounded = SoundsFinalS(typedLower);
        // I3 review: no group word, no personal word and no ✓ tile for the letters (« m », « l »…) — an empty bar, decided
        // before the context's n-grams are read (cold, they took 1.8 s in the test VM for nothing)
        if (idx.Count == 0 && u.IsEmpty && !(!capital && typed[^1] is not ('\'' or '’') && ExactEligible(typed, sentenceStart, false, x)
                                              && _idxOf.TryGetValue(typedLower, out var t0) && !xe[t0] && !_bare[t0] && !char.IsUpper(_e[t0].Ortho[0])))
            return none;

        var (c1, c2, c3) = PrevWords(context);
        var ctx = ContextMaps(c1, c2, c3);
        double eb = ElisionBonus(c1);
        var gt = GrammarTerm(c1, c2, c3, ref _expect, gq);
        bool user = !u.IsEmpty;
        double share = user && typed.Length >= UserBonusFrom ? WUser : 0;
        double UB(string lower) => share != 0 && u.LowerBonus.TryGetValue(lower, out var w) ? share * w : 0;
        double Lex(int i) => Lm(ctx, _e[i].OrthoLower, _uni[i], UB(_e[i].OrthoLower)) + (_e[i].Elides ? eb : 0) + (gt.On ? gt.Of(i) : 0);
        MatchKind Kind(string lower) => lower.StartsWith(typedLower, StringComparison.Ordinal) ? MatchKind.Prefix : MatchKind.Phonetic;

        var c = new List<(Suggestion S, int I, bool Pinned)>(idx.Count + 2);
        bool Has(string w)
        {
            foreach (var q in c) if (string.Equals(q.S.Word, w, StringComparison.Ordinal)) return true;
            return false;
        }
        foreach (var i in idx)
            if (!Has(_e[i].Ortho))
                c.Add((new Suggestion(_e[i].Ortho, Lex(i), Kind(_e[i].OrthoLower)), i,
                       string.Equals(_e[i].OrthoLower, typedLower, StringComparison.Ordinal)));

        // decision 2: a personal or lesson word only when it sounds like the letters — a word the lexicon knows by its own
        // Lexique key under the group's rules (« tasse » /tas/ is not « ta », « bus » not « bu »), another by its fold
        // (not ending in s / ce unless the letters do); scored as the personal pass scores it (a name's share and capital
        // bonus included)
        if (user)
        {
            foreach (var kk in key == fold ? new[] { fold } : new[] { key, fold })
            {
                if (!PhoneticKey.HasVowel(kk)) continue;   // « j », « l »: no word's whole sound (not « je », « le »)
                for (int p = LowerBound(u.FoldKeys, kk); p < u.FoldKeys.Length && u.FoldKeys[p] == kk; p++)
                {
                    var e = u.Entries[u.FoldIdx[p]];
                    if (e.Form.Length < 2 || x.IsExcluded(e.Form) || Has(e.Form) || !PersonalSoundsLike(e.Lower, key, fold, refPhon, sounded)) continue;
                    double wt = !e.Name ? e.Weight : capital ? e.Weight * NameCapitalLift : e.Weight * NameLowercaseShare;
                    double sc = UserScore(e.Lower, wt, e.Name) + (capital && e.Name ? NameCapitalBonus : 0);
                    c.Add((new Suggestion(e.Form, sc, Kind(e.Lower), e.Name), -1, string.Equals(e.Lower, typedLower, StringComparison.Ordinal)));
                }
            }
        }
        // the ✓ rule: the typed word, spelled right, has a tile — a lexicon word under the group's floor (a personal one is
        // already in: its fold is the letters'; a lexicon or pack name is no group word)
        if (!capital && !Has(typed) && typed[^1] is not ('\'' or '’') && ExactEligible(typed, sentenceStart, false, x)
            && _idxOf.TryGetValue(typedLower, out var li) && !xe[li] && !_bare[li] && !char.IsUpper(_e[li].Ortho[0]) && !Has(_e[li].Ortho))
            c.Add((new Suggestion(_e[li].Ortho, Lex(li), MatchKind.Prefix), li, true));
        if (c.Count == 0) return none;

        // one tile per lemma, as the 0.11.2 step: a form whose lemmas a shorter candidate has too gives way to it (« seins »)
        bool[]? dropped = null;
        if (!gq.IsEmpty)
            for (int a = 0; a < c.Count; a++)
            {
                if (c[a].Pinned || c[a].I < 0) continue;
                var la = gq.LemmasOf(c[a].I);
                if (la.IsEmpty) continue;
                for (int b = 0; b < c.Count; b++)
                    if (b != a && c[b].I >= 0 && c[b].S.Word.Length < c[a].S.Word.Length && AllIn(la, gq.LemmasOf(c[b].I))) { (dropped ??= new bool[c.Count])[a] = true; break; }
            }
        var order = new List<int>(c.Count);
        for (int a = 0; a < c.Count; a++) if (dropped is null || !dropped[a]) order.Add(a);
        order.Sort((p, q) =>
        {
            if (c[p].Pinned != c[q].Pinned) return c[p].Pinned ? -1 : 1;
            int s = c[q].S.Score.CompareTo(c[p].S.Score);
            return s != 0 ? s : c[p].S.Word.Length.CompareTo(c[q].S.Word.Length);
        });
        var h = new List<Suggestion>(order.Count);
        var covered = new List<int>(8);
        Suggestion? pinned = null;
        foreach (var a in order)
        {
            var la = gq.IsEmpty || c[a].I < 0 ? ReadOnlySpan<int>.Empty : gq.LemmasOf(c[a].I);
            if (!c[a].Pinned && !la.IsEmpty && AllIn(la, covered)) continue;   // its lemmas already have a tile
            h.Add(c[a].S);
            if (entries is not null && c[a].I >= 0) entries[c[a].S.Word] = c[a].I;
            if (c[a].Pinned) pinned ??= c[a].S;
            foreach (var l in la) if (!covered.Contains(l)) covered.Add(l);
        }
        h.Sort((p, q) =>
        {
            int s = q.Score.CompareTo(p.Score);
            return s != 0 ? s : p.Word.Length.CompareTo(q.Word.Length);
        });
        return (h, pinned);

        // the personal pass's score of a list word (UserPass): the lexicon's unigram when it knows the word, else UserUnigram
        double UserScore(string lower, double weight, bool name)
        {
            double uni = UserUnigram;
            int ix = -1;
            if (_idxOf.TryGetValue(lower, out var j)) { ix = j; uni = _uni[j]; }
            double s = Lm(ctx, lower, uni, share * weight) + (eb != 0 && _elides.Contains(lower) ? eb : 0);
            return gt.On && ix >= 0 && !name ? s + gt.Of(ix) : s;
        }
    }

    /// <summary>0.12.0 (Predict.Eval <c>--min-letters-probe</c>): the sound keys a below-N bar may hold for
    /// <paramref name="typed"/> — the key its group looks up (the typed word's Lexique key, else the fold) and the fold; empty
    /// after a capital inside a sentence but the fold (personal words only).</summary>
    internal (string Key, string Fold) SameSoundOnlyKeys(string typed, bool sentenceStart)
    {
        var t = (typed ?? "").Trim();
        if (t.Length == 0) return ("", "");
        var fold = PhoneticKey.Fold(t);
        if (!sentenceStart && char.IsUpper(t[0])) return (fold, fold);
        return (GroupKey(t.ToLowerInvariant(), fold, true, out _), fold);
    }

    /// <summary>0.12.0 (the probe): every sound key of <paramref name="word"/> and whether that sound ends in an /s/ the key
    /// drops — the Lexique key of each lexicon entry spelled so (homographs: « est » /ɛ/ and /ɛst/; a personal word the
    /// lexicon knows, whatever its case, is judged by these too), else, for a personal word, its grapheme fold (ending in
    /// s / ce).</summary>
    internal IReadOnlyList<(string Key, bool EndsS)> SoundKeysOf(string word)
    {
        var o = new List<(string, bool)>(2);
        var lower = word.ToLowerInvariant();
        foreach (var i in LexEntriesOf(lower)) o.Add((EntryKey(i)!, _endsS[i]));
        if (o.Count == 0 && _user.Contains(word)) o.Add((PhoneticKey.Fold(word), FoldEndsS(lower)));
        return o;
    }

    /// <summary>The entry's own Lexique key (in <see cref="_fKeys"/> or the one-symbol side index), null when it has none.</summary>
    private string? EntryKey(int i) => _lexPos[i] >= 0 ? _fKeys[_lexPos[i]] : _lex1Of.TryGetValue(i, out var k1) ? k1 : null;

    /// <summary>The lexicon entries spelled <paramref name="lower"/> (any case) that have their own Lexique key.</summary>
    private IEnumerable<int> LexEntriesOf(string lower)
    {
        if (!_strip.TryGetValue(PhoneticKey.StripLower(lower), out var l)) yield break;
        foreach (var i in l)
            if (string.Equals(_e[i].OrthoLower, lower, StringComparison.Ordinal) && _phon[i] != 0 && EntryKey(i) is not null) yield return i;
    }

    /// <summary>Letters ending in s / ce sound the final /s/ a key drops as a plural (« sos » → sauce).</summary>
    private static bool SoundsFinalS(string lower) => lower.EndsWith('s') || lower.EndsWith("ce", StringComparison.Ordinal);

    /// <summary>A spelling whose fold may have dropped a sounded final /s/: an s, ce, sse or a consonant + se (« bus »,
    /// « place », « plasse », « danse »; not « rose », /z/).</summary>
    private static bool FoldEndsS(string lower) =>
        SoundsFinalS(lower) || lower.EndsWith("se", StringComparison.Ordinal) && lower.Length >= 3 && "aeiouyéèêëàâîïôûùü".IndexOf(lower[^3]) < 0;

    /// <summary>0.12.0 (decision 2): does the personal word <paramref name="lower"/> sound exactly like the letters? A word the
    /// lexicon knows: one of its entries has the group's key and passes the group's rule (the typed word's pronunciation
    /// <paramref name="refPhon"/>, else no dropped final /s/ unless the letters sound it). Another: its fold is the key or
    /// the letters' fold, and it does not end in s / ce unless the letters do.</summary>
    private bool PersonalSoundsLike(string lower, string key, string fold, int refPhon, bool sounded)
    {
        bool known = false;
        foreach (var i in LexEntriesOf(lower))
        {
            known = true;
            if (EntryKey(i) == key && (refPhon != 0 ? _phon[i] == refPhon : !(_endsS[i] && !sounded))) return true;
        }
        if (known) return false;
        var f = PhoneticKey.Fold(lower);
        return (f == key || f == fold) && (sounded || !FoldEndsS(lower));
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
