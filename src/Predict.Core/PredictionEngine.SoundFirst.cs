namespace Predict.Core;

/// <summary>
/// 0.13.0 (plan same-sound-first, D43; owner Q1–Q8 2026-12-17: « mettre l'accent sur les sons qui se prononcent les mêmes,
/// avant la prédiction de mots sur base de ce qui manque encore »). From <see cref="SoundFirstFrom"/> letters the bar starts
/// with the same-sound block — the words that sound exactly like the typed letters, as the below-N bar finds them
/// (<see cref="RankedGroup"/> with <c>below</c>: the finished-word reading of D42, one-symbol keys, the one-letter floor,
/// same-sound « Mes mots », the ✓ typed word), ranked by the context — then the completions. « au » → au, eau, haut… before
/// aussi; « o » → au, eau…; « le cou » → cou, coup, coût. The same sound comes before the keystroke savings (owner Q2: the
/// KSS loss is measured and documented, not a gate). <see cref="SameSoundPlacement.AfterFirst"/> stays the setting off.
/// </summary>
public sealed partial class PredictionEngine
{
    /// <summary>0.13.0 (D43, owner Q4, confirmed with option B 2026-12-17): typed letters needed before the block comes
    /// first (1: « o » → eau). A key with no vowel (a lone consonant) has no block anyway.</summary>
    public int SoundFirstFrom = 1;
    /// <summary>0.13.0 (D43, owner Q1): a completion stays ahead of the block when it scores more than this above the
    /// block's best word (log10 scale). +∞ = the pure principle: the block is always first.</summary>
    public double SoundFirstMargin = double.PositiveInfinity;
    /// <summary>0.13.0 (D43, owner Q5): at most this many block words on page 1; 0 = the whole bar if needed (the rest of the
    /// block is behind ◀ ▶).</summary>
    public int SoundFirstMax = 0;
    /// <summary>0.13.0 (D43, owner 2026-12-17: option B, an engine constant, not a user setting): a lexicon word of the block
    /// under this frequency (per million) is left off page 1 — the arrows ◀ ▶ hold it (« sin » → ceint, « déch » → dèche);
    /// never the typed word, a personal word or a joined form. 2 keeps « coût » (3.6 / M); 0 = off.</summary>
    public double SoundFirstFloor = 2;

    /// <summary>0.13.0: the letters from which <see cref="Predict"/> places same-sound words and <see cref="SameSoundMore"/>
    /// has pages, in the current mode: <see cref="SoundFirstFrom"/> in <see cref="SameSoundPlacement.First"/>, else
    /// <see cref="SameSoundFrom"/>.</summary>
    public int SameSoundMoreFrom => SameSoundFromFor(SameSoundMode);

    private int SameSoundFromFor(SameSoundPlacement mode) => mode == SameSoundPlacement.First ? SoundFirstFrom : SameSoundFrom;

    /// <summary>0.13.0 (D43): the « block-first » counters of <see cref="Predict"/> (Predict.Eval's report line): the queries
    /// that asked for the block, and those where at least one block word was placed on page 1.</summary>
    public (long Asked, long Placed) SoundFirstCount => (Interlocked.Read(ref _soundFirstAsked), Interlocked.Read(ref _soundFirstPlaced));
    private long _soundFirstAsked, _soundFirstPlaced;

    /// <summary>
    /// Puts the same-sound block first in the ranked window <paramref name="res"/> (after <see cref="CapNames"/>, before
    /// <see cref="PlaceExact"/>), then keeps <paramref name="k"/>. A « Mes fautes » target of the window's page 1 comes
    /// <i>before</i> the block (owner 2026-12-17: the teacher's explicit choice for this pupil, « oss » → aussi). The other
    /// page-1 words that are the pupil's own — a personal word, a name — and not in the block stay on page 1 after it
    /// (owner Q5): the block takes the bar but their places (all of it if needed, <see cref="SoundFirstMax"/>; none when
    /// they fill the bar), then they come, then the rest of the window without repeats. The block words that do not fit are
    /// left out (the arrows' <see cref="SameSoundMore"/> holds them); a joined form of the window that does not fit stays in
    /// the window (the arrows hold only the group's own elided forms, 0.13.0 plan below-n-elided, not the window's). A
    /// lexicon word of the block under <see cref="SoundFirstFloor"/> goes to the arrows. The typed word, when the block has
    /// it, is ranked by the context inside it (owner Q7) and on page 1 (its last block slot at worst). Built from the first
    /// <see cref="ExactBar"/> words of <paramref name="res"/> whatever <paramref name="k"/>, so that Predict(k) stays a prefix
    /// of Predict(n).
    /// </summary>
    /// <returns>Null when the block is empty: the caller falls back to the 0.11.2 placement.</returns>
    private Suggestion[]? PlaceSoundFirst(Suggestion[] res, string typed, IReadOnlyList<string>? context, bool sentenceStart,
                                          ExcludedWords x, int k, UserLexicon u)
    {
        Interlocked.Increment(ref _soundFirstAsked);
        var me = new MuteETrace();   // 0.13.0 (D46): the forgotten-e words, for the counters
        var (block, pinned) = RankedGroup(typed, context, sentenceStart, x, below: true, trace: me);   // a fresh list: changed in place
        if (block.Count == 0) { CountMuteE(me, block); return null; }
        int bar = Math.Max(2, ExactBar);
        var inBlock = new HashSet<string>(StringComparer.Ordinal);
        foreach (var s in block) inBlock.Add(s.Word);

        // a joined form of the window that sounds like the letters is a same-sound word too (« je tème » → t'aime, « je
        // lai » → l'ai, glued words 0.10.2): it joins the block by its score; one that does not (« ce » → c'est) stays after it
        List<Suggestion>? joined = null;
        for (int j = 0; j < res.Length && j < bar; j++)
        {
            if (!inBlock.Contains(res[j].Word))
            {
                // 0.13.0 (owner 2026-12-17, the grammatical guard; with the elided forms on): after a determiner a joined
                // form of the window stays a completion, never a same-sound word (« un do » → dos, not d'eau, first)
                if (JoinedSoundsLike(typed, res[j].Word) && !(SameSoundOnlySplits && GuardedJoin(context, res[j].Word)))
                    (joined ??= new List<Suggestion>(1)).Add(res[j]);
                continue;
            }
            // 0.13.0 (plan below-n-elided): an elided form of the group that the window has too keeps the better of its two
            // scores (the window's split pass reads « lai » as /le/ or /lɛ/, the group by the typed word's own /lɛ/): never twice
            if (!SameSoundOnlySplits || !Elision.IsJoined(res[j].Word)) continue;
            int at0 = block.FindIndex(b => string.Equals(b.Word, res[j].Word, StringComparison.Ordinal));
            if (at0 >= 0 && res[j].Score > block[at0].Score)
            {
                block.RemoveAt(at0);
                inBlock.Remove(res[j].Word);
                (joined ??= new List<Suggestion>(1)).Add(res[j]);
            }
        }
        if (joined is not null)
        {
            foreach (var s in joined)
            {
                int at = 0;
                while (at < block.Count && block[at].Score >= s.Score) at++;
                block.Insert(at, s);
                inBlock.Add(s.Word);
            }
        }

        // owner 2026-12-17: the « Mes fautes » targets first; owner Q5: the other own words of page 1 stay on it — one that
        // is a block word but for its case (a name « Pierre » for « pierre ») takes that word's place in the block
        var fixes = new List<Suggestion>(1);
        var keep = new List<Suggestion>(2);
        for (int j = 0; j < res.Length && j < bar; j++)
        {
            var s = res[j];
            if (!u.IsEmpty && u.IsFixTarget(s.Word))
            {
                fixes.Add(s);
                int dup = block.FindIndex(b => string.Equals(b.Word, s.Word, StringComparison.OrdinalIgnoreCase));
                if (dup >= 0)
                {
                    if (pinned is { } pd && pd.Equals(block[dup])) pinned = null;   // on page 1 already, first
                    block.RemoveAt(dup);
                }
                continue;
            }
            if (inBlock.Contains(s.Word)) continue;
            if (!(s.Name || !u.IsEmpty && u.Contains(s.Word))) continue;
            int same = block.FindIndex(b => string.Equals(b.Word, s.Word, StringComparison.OrdinalIgnoreCase));
            if (same < 0) { keep.Add(s); continue; }
            var was = block[same];
            block[same] = s with { Score = was.Score };
            inBlock.Add(s.Word);
            if (pinned is { } p0 && p0.Equals(was)) pinned = block[same];
        }
        // a rare lexicon word of the block (under SoundFirstFloor; 0 = off) goes to the arrows, not page 1 — never the typed
        // word, a personal word or a joined form
        if (SoundFirstFloor > 0)
        {
            double fl = Math.Log10(SoundFirstFloor + 1);
            block.RemoveAll(b => !(pinned is { } pf && pf.Equals(b)) && !Elision.IsJoined(b.Word, out _, out _)
                                 && !(!u.IsEmpty && u.Contains(b.Word))
                                 && _idxOf.TryGetValue(b.Word.ToLowerInvariant(), out var bi) && _e[bi].Freq < fl);
        }
        // a completion far above the block's best word stays ahead of it (only with a finite margin; +∞ by default)
        var lead = new List<Suggestion>(1);
        if (!double.IsPositiveInfinity(SoundFirstMargin) && block.Count > 0)
            for (int j = 0; j < res.Length && j < bar; j++)
            {
                var s = res[j];
                if (inBlock.Contains(s.Word) || keep.Contains(s) || fixes.Contains(s)) continue;
                if (s.Score > block[0].Score + SoundFirstMargin) lead.Add(s); else break;
            }
        // the pupil's own words keep their places on page 1, even when they fill it (the block then goes to the arrows)
        int room = Math.Max(0, bar - fixes.Count - keep.Count - lead.Count);
        if (SoundFirstMax > 0) room = Math.Min(room, SoundFirstMax);
        var page = block.Count > room ? block.GetRange(0, room) : block;
        // the typed word is always on page 1 (Q7: ranked by the context, never forced first; its last block slot at worst)
        if (pinned is { } pw && room > 0 && block.Count > room && !page.Contains(pw)) page[^1] = pw;
        if (page.Count > 0) Interlocked.Increment(ref _soundFirstPlaced);
        // a joined form off page 1 stays in the window (the arrows' SameSoundMore holds only the group's words and elided forms)
        foreach (var s in block) if (!page.Contains(s) && Elision.IsJoined(s.Word, out _, out _)) inBlock.Remove(s.Word);

        var o = new List<Suggestion>(res.Length + page.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Add(Suggestion s) { if (seen.Add(s.Word)) o.Add(s); }
        foreach (var s in fixes) Add(s);
        foreach (var s in lead) Add(s);
        foreach (var s in page) Add(s);
        foreach (var s in keep) Add(s);
        // the rest of the window; the block words that did not fit go to the arrows, not to the spares
        foreach (var s in res) if (!inBlock.Contains(s.Word)) Add(s);
        var r = o.Count > k ? o.GetRange(0, k).ToArray() : o.ToArray();
        CountMuteE(me, r);
        return r;
    }

    /// <summary>0.13.0 (D43): is <paramref name="w"/> a joined form (« t'aime ») whose sound is the typed letters' — its bare
    /// form's key followed by the Lexique key of its main word equals the letters' fold (as <see cref="Predict"/> reads them:
    /// « tème » → t'aime, « lai » → l'ai; « ce » is not c'est)? The letters' grapheme fold of the whole joined spelling is no
    /// guide (« taime » folds like « teint »).</summary>
    private bool JoinedSoundsLike(string typed, string w)
    {
        if (!Elision.IsJoined(w, out var bare, out var main)) return false;
        var key = PhoneticKey.FoldKey(typed).Key;
        var bk = PhoneticKey.FoldKey(bare).Key;
        if (bk.Length == 0 || !key.StartsWith(bk, StringComparison.Ordinal)) return false;
        foreach (var i in LexEntriesOf(main.ToLowerInvariant(), false))
            if (string.Equals(EntryKey(i), key[bk.Length..], StringComparison.Ordinal)) return true;
        return false;
    }
}
