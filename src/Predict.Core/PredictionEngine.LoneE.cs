namespace Predict.Core;

/// <summary>
/// 0.13.0 (plan lone-final-e, limited variant, D42; owner 2026-12-17): a final « e » that is a word's only vowel is never mute
/// — but only where the letters are read as a <i>finished</i> word: the below-N bar (<see cref="PredictionEngine.PredictSameSoundOnly"/>
/// and its probe) and the ≈ list (<see cref="PredictionEngine.Check"/>). « ge » → je, « ke » → que, « ce » = « se », « les »
/// /ɛ/, « geu » → jeu (not je). The index, <see cref="PredictionEngine.Predict"/>, the glued forms and the same-sound step
/// from N letters keep the 0.12 keys byte for byte: the whole rule in the prefix search cost keystrokes (−0.06 to −0.11 pt
/// KSS, 2026-12-17: « de », « le », « ce » woke up at 2 letters before « dessin », « leçon »).
/// </summary>
public sealed partial class PredictionEngine
{
    /// <summary>0.13.0: an entry whose finished-word rows differ from its 0.12 ones (its key, vowels or pronunciation):
    /// its Lexique key (null: none), that key's vowels, and its pronunciation's hashes (<see cref="PhoneticKey.SchoolPhon"/>).</summary>
    internal readonly record struct LoneEntry(string? LexKey, ulong LexVow, int Phon, int PhonV);

    /// <summary>0.13.0: one finished-word row of a changed entry (as a <c>_fKeys</c> row: the entry, its vowels, whether it is
    /// the entry's Lexique key).</summary>
    internal readonly record struct LoneRow(int I, ulong Vow, bool Lex);

    /// <summary>0.13.0: the side index of the finished-word reading, built at the load (empty under
    /// <see cref="PhoneticKey.LoneEAnchor"/>). In that reading a changed entry's <c>_fKeys</c> / one-symbol rows are replaced by
    /// its rows here; every other entry reads as in 0.12.</summary>
    internal sealed class LoneEIndex
    {
        public static readonly LoneEIndex Empty = new();
        public readonly Dictionary<int, LoneEntry> Of = new();
        public readonly Dictionary<string, List<LoneRow>> ByKey = new(StringComparer.Ordinal);
        /// <summary>Pronunciations <see cref="PhoneticKey.SchoolPhon"/> read with a schwa (« ce », « re »).</summary>
        public int SchoolPhon;
        /// <summary>Spellings whose lone final e Lexique does not sound, kept on their 0.12 key (« mme », « tee »).</summary>
        public int Legacy;
        /// <summary>Those spellings (any case): typed, they are read with their 0.12 key too (« Mme » is never ≈ me).</summary>
        public readonly HashSet<string> LegacyOrtho = new(StringComparer.OrdinalIgnoreCase);

        public void Add(int i, string gk, ulong gVow, string pk, ulong pVow, string phon)
        {
            Of[i] = new LoneEntry(pk.Length > 0 ? pk : null, pVow, PhonHash(phon), PhonHash(phon.Replace('e', 'E').Replace('y', 'u')));
            Row(gk, new LoneRow(i, gVow, pk == gk));
            if (pk.Length > 0 && pk != gk) Row(pk, new LoneRow(i, pVow, true));
        }

        private void Row(string key, LoneRow r)
        {
            if (!ByKey.TryGetValue(key, out var l)) ByKey[key] = l = new List<LoneRow>(2);
            l.Add(r);
        }
    }

    private LoneEIndex _lone = LoneEIndex.Empty;

    /// <summary>0.13.0 (the load log): the entries the finished-word reading changes, the pronunciations read with a schwa
    /// (« ce », « re ») and the spellings kept on their 0.12 key (« mme »). (0, 0, 0) under <see cref="PhoneticKey.LoneEAnchor"/>.</summary>
    public (int Entries, int SchoolPhon, int LegacyKeys) LoneEInfo => (_lone.Of.Count, _lone.SchoolPhon, _lone.Legacy);

    /// <summary>0.13.0 (tests, the Cli log): the spellings the finished-word reading changes, and those kept on their 0.12
    /// key, each sorted (ordinal, distinct).</summary>
    public (string[] Changed, string[] Legacy) LoneESpellings() =>
        (_lone.Of.Keys.Select(i => _e[i].Ortho).Distinct(StringComparer.Ordinal).OrderBy(s => s, StringComparer.Ordinal).ToArray(),
         _lone.LegacyOrtho.OrderBy(s => s, StringComparer.Ordinal).ToArray());

    /// <summary>
    /// 0.13.0 (the load, one row): adds <paramref name="idx"/> to <paramref name="lone"/> when its finished-word rows differ
    /// from the 0.12 ones (<paramref name="gs"/>, <paramref name="ps"/>). Only a row whose key may hold a lone e (no vowel left,
    /// or a final lone e) or whose pronunciation <see cref="PhoneticKey.SchoolPhon"/> reads otherwise is recomputed.
    /// </summary>
    private static void AddLoneE(LoneEIndex lone, int idx, string ortho, string phon, in SoundKey gs, in SoundKey ps)
    {
        var phonF = PhoneticKey.SchoolPhon(ortho, phon);
        bool school = !ReferenceEquals(phonF, phon);
        if (!school && PhoneticKey.HasVowel(gs.Key) && PhoneticKey.HasVowel(ps.Key)
            && !PhoneticKey.EndsInLoneE(gs.Key) && !PhoneticKey.EndsInLoneE(ps.Key)) return;
        var gsF = PhoneticKey.AsFinished(PhoneticKey.FoldKey(ortho, loneEMute: false), ortho);
        var psF = PhoneticKey.FromLexiquePhonKey(phonF, ortho, loneEMute: false);
        // a spelling whose lone final e Lexique does not sound (« mme », « tee ») keeps its 0.12 key: « me » never brings Mme
        bool legacy = PhoneticKey.EndsInLoneE(gsF.Key) && !PhoneticKey.EndsInLoneE(psF.Key) && gsF.Key != gs.Key;
        if (legacy) { gsF = gs; lone.Legacy++; lone.LegacyOrtho.Add(ortho); }
        ulong vow = PhoneticKey.Borrow(gs, ps), vowF = PhoneticKey.Borrow(gsF, psF);
        if (!school && gsF.Key == gs.Key && vowF == vow && psF.Key == ps.Key && psF.Vowels == ps.Vowels) return;
        if (school) lone.SchoolPhon++;
        lone.Add(idx, gsF.Key, vowF, psF.Key, psF.Vowels, phonF);
    }

    /// <summary>0.13.0 (D42): typed letters read as a finished word (<see cref="PhoneticKey.FinishedKey"/>) — except a
    /// spelling the load kept on its 0.12 key (« mme »: Lexique does not sound its e), read with that key as its row is.</summary>
    private SoundKey TypedFinished(string typed)
    {
        var f = PhoneticKey.FinishedKey(typed);
        return PhoneticKey.EndsInLoneE(f.Key) && _lone.LegacyOrtho.Count > 0 && _lone.LegacyOrtho.Contains(typed)
            ? PhoneticKey.FoldKey(typed) : f;
    }

    /// <summary>0.13.0: is entry <paramref name="i"/> read from the side index in the finished-word reading?</summary>
    private bool LoneChanged(int i, bool fin) => fin && _lone.Of.Count > 0 && _lone.Of.ContainsKey(i);

    /// <summary><see cref="EntryKey(int)"/>, in the finished-word reading when <paramref name="fin"/>.</summary>
    private string? EntryKey(int i, bool fin) => fin && _lone.Of.TryGetValue(i, out var l) ? l.LexKey : EntryKey(i);

    /// <summary><see cref="EntryVowels(int)"/>, in the finished-word reading when <paramref name="fin"/>.</summary>
    private ulong EntryVowels(int i, bool fin) => fin && _lone.Of.TryGetValue(i, out var l) ? l.LexVow : EntryVowels(i);

    /// <summary>The pronunciation hash, in the finished-word reading when <paramref name="fin"/> (« ce » = « se »).</summary>
    private int PhonOf(int i, bool fin) => fin && _lone.Of.TryGetValue(i, out var l) ? l.Phon : _phon[i];

    private int PhonVOf(int i, bool fin) => fin && _lone.Of.TryGetValue(i, out var l) ? l.PhonV : _phonV[i];

    /// <summary>
    /// 0.13.0: the personal words whose key is <paramref name="key"/> and their vowels — in the finished-word reading
    /// (<paramref name="fin"/>) for a key that may hold a lone e: each word's <see cref="PhoneticKey.FinishedKey"/> is
    /// recomputed (the personal index keeps the 0.12 keys: « je » sits under <c>j</c>), from the 0.12 key's rows too.
    /// </summary>
    private static IEnumerable<(int Ui, ulong Vow)> UserRows(UserLexicon u, string key, bool fin)
    {
        bool slow = fin && !PhoneticKey.LoneEAnchor && (!PhoneticKey.HasVowel(key) || PhoneticKey.EndsInLoneE(key));
        for (int p = LowerBound(u.FoldKeys, key); p < u.FoldKeys.Length && u.FoldKeys[p] == key; p++)
        {
            int ui = u.FoldIdx[p];
            if (!slow) { yield return (ui, u.FoldVow[ui]); continue; }
            var f = PhoneticKey.FinishedKey(u.Entries[ui].Form);
            if (f.Key == key) yield return (ui, f.Vowels);
        }
        if (!slow || !PhoneticKey.EndsInLoneE(key)) yield break;
        int len = key.Length;
        while (len > 1 && key[len - 1] is 'e' or 's') len--;   // the 0.12 key of the same letters (« le » ← « les » → l)
        var head = key[..len];
        for (int p = LowerBound(u.FoldKeys, head); p < u.FoldKeys.Length && u.FoldKeys[p] == head; p++)
        {
            int ui = u.FoldIdx[p];
            var f = PhoneticKey.FinishedKey(u.Entries[ui].Form);
            if (f.Key == key) yield return (ui, f.Vowels);
        }
    }
}
