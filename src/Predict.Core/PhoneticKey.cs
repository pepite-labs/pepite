using System.Globalization;
using System.Numerics;
using System.Text;

namespace Predict.Core;

/// <summary>
/// 0.12.x (plan sound-key-vowels, D40): a sound key with its vowel detail. <see cref="Key"/> is the coarse key of
/// <see cref="PhoneticKey.Fold"/> / <see cref="PhoneticKey.FromLexiquePhon"/> (sorted, looked up, byte for byte the 0.12.0
/// key); <see cref="Vowels"/> holds one 4-bit nibble per coarse <c>e</c> or <c>u</c> symbol of the key, left to right
/// (a slot from 16 on is a wildcard): an <c>e</c> slot's bits are <see cref="PhoneticKey.VE"/> /e/,
/// <see cref="PhoneticKey.VEh"/> /ɛ/, <see cref="PhoneticKey.VOe"/> /ø œ/, <see cref="PhoneticKey.VSchwa"/> /ə/; a
/// <c>u</c> slot's <see cref="PhoneticKey.VY"/> /y ɥ/ and <see cref="PhoneticKey.VU"/> /u/.
/// </summary>
/// <param name="Slots">the number of <c>e</c> / <c>u</c> symbols in <see cref="Key"/>.</param>
/// <param name="USlots">bit s set: slot s is a <c>u</c> slot (the vowel pairs close e and u slots differently).</param>
public readonly record struct SoundKey(string Key, ulong Vowels, int Slots, uint USlots);

/// <summary>0.12.x (D40): how a typed key's vowels meet an indexed key's. <see cref="Tolerant"/>: only through a ticked
/// vowel pair (é / è, u / ou).</summary>
public enum VowelMatch { Exact, Tolerant, None }

/// <summary>
/// French grapheme-level phonetic fold (a Phonex/Sonnex-style key). Maps a written form to a
/// canonical "sound" string so that a word and its phonetic misspelling collapse together:
/// horizon/orizon -> "orizO", maison/maizon -> "mezO". Applied identically to the lexicon (at load)
/// and to what the user types (at query), so matching is symmetric. Prefix-compatible: the fold of a
/// typed prefix is a prefix of the fold of the full word, so it also works mid-word.
///
/// Phoneme alphabet: oral vowels a e i o u ; nasal vowels A(an) E(in) O(on) U(un) ;
/// consonants p b t d k g f v s z l r m n w ; C(ch /ʃ/), j(/ʒ/), N(gn /ɲ/). Built only from open
/// rules.
/// <para>0.8.3 (owner test « si je fè » → fais): /e/, /ɛ/, /ø/, /œ/ and /ə/ share the one symbol <c>e</c> (dyslexic
/// spellers mix é / è / ai / eu), but a final <c>e</c> is dropped only when it is a real mute e — a written unaccented
/// « e » on its own (« pomme », « parle »), Lexique's schwa <c>°</c> — never a sounded one: « fè », « fais » (/fɛ/),
/// « été », « feu » keep it (« fè » → <c>fe</c>; it was <c>f</c>, too short for the sound pass).</para>
/// <para>0.11.0 (plan dys-sound-tolerance): /ʃ/ <c>C</c> and /ʒ/ <c>j</c> — and the other voicing pairs — stay apart in the
/// key (bouge ≠ bouche); a pupil's voicing confusions are bridged on the query side by <see cref="Variants"/>, per profile.</para>
/// <para>0.12.x (plan sound-key-vowels, D40): the coarse key is unchanged, but each <c>e</c> / <c>u</c> symbol now carries
/// which vowels it may be (<see cref="SoundKey"/>, <see cref="FoldKey"/>, <see cref="FromLexiquePhonKey"/>), so that « u »
/// ≠ « ou », « é » ≠ « è » and /ø œ/ is a class of its own; <see cref="Match"/> compares them, the ticked vowel pairs
/// (<see cref="SoundPairs.EE"/>, <see cref="SoundPairs.UOu"/>) bridging é / è and u / ou again as « tolerant ».</para>
/// <para>0.13.0 (plan lone-final-e, limited variant, D42): the « finished-word » keys — a final mute e / schwa dropped
/// only when another vowel comes before it, so the e of a word whose only vowel it is stays (« je » → <c>je</c>, « que »
/// → <c>ke</c>, « les » → <c>le</c>; « pomme » → <c>pom</c> as before), with <c>loneEMute: false</c>; a typed trailing
/// « e » read as a finished word (<see cref="AsFinished"/>, <see cref="FinishedKey"/>) is /ə/, « es » /ɛ/, « eu » /ø/;
/// <see cref="SchoolPhon"/> reads « ce », « re » with /ə/ (= « se »). Only the below-N bar and the ≈ list read them (the
/// engine's side index of the rows they change); <see cref="FoldKey(string)"/> and <see cref="FromLexiquePhonKey(string,
/// string?)"/> keep the 0.12 keys, so the normal prediction is unchanged (a lone e kept in the prefix search cost
/// keystrokes: measured 2026-12-17).</para>
/// </summary>
public static class PhoneticKey
{
    /// <summary>0.13.0 (D42): the regression anchor (Predict.Eval / Predict.Cli <c>--lone-e-anchor</c>, never a setting) —
    /// <see cref="FinishedKey"/> is the 0.12 key, <see cref="SchoolPhon"/> and <see cref="AsFinished"/> do nothing, and the
    /// engine builds no lone-e side index: the 0.12 results byte for byte. Process-wide: set it before an engine is loaded;
    /// the overloads with <c>loneEMute</c> never read it.</summary>
    public static bool LoneEAnchor;

    /// <summary>Internal mark of a sounded e-like vowel (é, ai, ei, eu, oe; Lexique e E 2 9): written <c>e</c> in
    /// the key, but never dropped at the end of the word as a mute e is.</summary>
    private const char Sounded = '\u0001';
    /// <summary>Internal mark of Lexique's schwa <c>°</c>: <c>e</c> inside the key, dropped at its end.</summary>
    private const char Schwa = '\u0002';
    /// <summary>Internal mark of the letter « œ » until the c / g rule has seen it (« cœur » is /k/ like « coeur », not
    /// /s/ as before a plain e); then written as a sounded e, as the digraph « oe » is.</summary>
    private const char Oe = '\u0003';
    /// <summary>0.12.x: internal mark of « è ê ë » (open /ɛ/) until the fold writes it as a sounded e; « é » is
    /// <see cref="Sounded"/> (/e/).</summary>
    private const char OpenE = '\u0004';

    // ---- 0.12.x (D40): the vowel bits of a slot
    /// <summary>e slot: /e/ (é, er, ez; Lexique <c>e</c>).</summary>
    public const byte VE = 1;
    /// <summary>e slot: /ɛ/ (è, ê; Lexique <c>E</c>).</summary>
    public const byte VEh = 2;
    /// <summary>e slot: /ø œ/ (eu, œ; Lexique <c>2</c> <c>9</c>): a class of its own, no pair (owner Q3).</summary>
    public const byte VOe = 4;
    /// <summary>e slot: /ə/ (Lexique <c>°</c>).</summary>
    public const byte VSchwa = 8;
    /// <summary>A written plain « e »: any e-like vowel.</summary>
    public const byte VAnyE = VE | VEh | VOe | VSchwa;
    /// <summary>u slot: /y ɥ/ (u; Lexique <c>y</c> <c>8</c>).</summary>
    public const byte VY = 1;
    /// <summary>u slot: /u/ (ou; Lexique <c>u</c>).</summary>
    public const byte VU = 2;
    /// <summary>Slots from this one on are not stored (wildcards).</summary>
    public const int MaxSlots = 16;

    private static bool IsVowel(char c) => c == Sounded || c == Oe || c == OpenE || "aeiouy".IndexOf(c) >= 0;

    private static string StripDiacritics(string s)
    {
        // plain ASCII has no diacritic: the same string, without the two normalisations (plan 10A: snapshot build time)
        bool ascii = true;
        foreach (var c in s) if (c >= 0x80) { ascii = false; break; }
        if (ascii) return s;
        var d = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        foreach (var c in d)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                sb.Append(c);
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    /// <summary>The key and its vowel nibbles while they are built (one mask byte per symbol, 0 for a symbol that is no
    /// e / u slot).</summary>
    private sealed class Buf
    {
        public readonly StringBuilder O;
        public byte[] M;
        public Buf(int cap) { O = new StringBuilder(cap); M = new byte[Math.Max(4, cap)]; }
        public void Put(char c, byte m = 0)
        {
            if (O.Length == M.Length) Array.Resize(ref M, M.Length * 2);
            M[O.Length] = m;
            O.Append(c);
        }
    }

    /// <summary>
    /// Map Lexique 3.83's SAMPA pronunciation (the <c>phon</c> column) into the same fold alphabet as
    /// <see cref="Fold"/>, so a word's real pronunciation can be matched against the grapheme fold of what
    /// the user typed. Catches irregular spellings the grapheme rules can't (e.g. <c>femme</c> = /fam/).
    /// </summary>
    public static string FromLexiquePhon(string sampa) => FromLexiquePhonKey(sampa).Key;

    /// <summary>0.13.0: <see cref="FromLexiquePhon(string)"/> with the final schwa dropped always (<paramref name="loneEMute"/>
    /// true: the 0.12 key) or only after another vowel (false: the finished-word key).</summary>
    public static string FromLexiquePhon(string sampa, bool loneEMute) => FromLexiquePhonKey(sampa, null, loneEMute).Key;

    /// <summary>
    /// 0.12.x (D40): <see cref="FromLexiquePhon"/> with the vowel nibbles (e → /e/, E → /ɛ/, 2 9 → /ø œ/, ° → /ə/,
    /// y 8 → /y/, u → /u/). With <paramref name="ortho"/>, a pronunciation that ends in <c>e</c> / <c>E</c> takes its final
    /// vowel from the spelling's school norm (<see cref="FinalVowel"/>, owner Q4): Lexique writes « ai » /ɛ/ but « est » /e/.
    /// The coarse key does not depend on <paramref name="ortho"/>.
    /// </summary>
    public static SoundKey FromLexiquePhonKey(string sampa, string? ortho = null) => FromLexiquePhonKey(sampa, ortho, loneEMute: true);

    /// <summary>0.13.0: <see cref="FromLexiquePhonKey(string, string?)"/> with <paramref name="loneEMute"/> (true: the 0.12
    /// key, a final schwa always dropped; false: only after another vowel, the finished-word key).</summary>
    public static SoundKey FromLexiquePhonKey(string sampa, string? ortho, bool loneEMute)
    {
        if (string.IsNullOrEmpty(sampa)) return new SoundKey("", 0, 0, 0);
        var o = new Buf(sampa.Length);
        foreach (var c in sampa)
        {
            switch (c)
            {
                case 'a' or 'A': o.Put('a'); break;
                case 'e': o.Put(Sounded, VE); break;        // /e/ /ɛ/ /ø/ /œ/: one symbol, kept at the end
                case 'E': o.Put(Sounded, VEh); break;
                case '2' or '9': o.Put(Sounded, VOe); break;
                case '°': o.Put(Schwa, VSchwa); break;      // /ə/: dropped at the end (a mute e)
                case '@': o.Put('A'); break;                // ɑ̃ (nasal)
                case 'o' or 'O': o.Put('o'); break;
                case 'u': o.Put('u', VU); break;
                case 'y' or '8': o.Put('u', VY); break;
                case 'i': o.Put('i'); break;
                case '§': o.Put('O'); break;                // ɔ̃ (on)
                case '5': o.Put('E'); break;                // ɛ̃ (in)
                case '1': o.Put('U'); break;                // œ̃ (un)
                case 'S': o.Put('C'); break;                // ʃ
                case 'Z': o.Put('j'); break;                // ʒ
                case 'N' or 'G': o.Put('N'); break;         // ɲ / ŋ
                case 'R': o.Put('r'); break;
                case 'j': o.Put('i'); break;                // yod
                case 'w': o.Put('w'); break;
                case 'x': o.Put('k'); break;
                case 'p' or 'b' or 't' or 'd' or 'k' or 'g' or 'f' or 'v' or 's' or 'z' or 'm' or 'n' or 'l': o.Put(c); break;
            }
        }
        // owner Q4: the final open vowel by the spelling, not by Lexique (« j'ai » /e/, « c'est » /ɛ/)
        if (ortho is not null && sampa[^1] is 'e' or 'E' && o.O.Length > 0 && o.O[^1] == Sounded && FinalVowel(ortho) is var fv && fv != 0)
            o.M[o.O.Length - 1] = fv;
        return Finish(o, loneEMute);
    }

    /// <summary>The nouns and adjectives in « -ai » (/ɛ/ by the school norm, owner Q4); every other « -ai » is a verb form
    /// (j'ai, future, passé simple: /e/).</summary>
    private static readonly HashSet<string> AiNouns = new(StringComparer.Ordinal)
    {
        "vrai", "gai", "mai", "quai", "balai", "essai", "délai", "minerai", "geai", "étai", "remblai", "déblai", "bai",
        "lai", "frai", "rai", "papegai", "chai", "brai",
    };

    /// <summary>
    /// 0.12.x (owner Q4, amended 2026-12-16: one value per word, no « both »): the final vowel of a word whose
    /// pronunciation ends in /e/ or /ɛ/, by the school norm — <see cref="VE"/> /e/, <see cref="VEh"/> /ɛ/, 0 = keep
    /// Lexique's own. Every hesitation of the norm is left to the é / è pair.
    /// <list type="table">
    /// <item>« et » → é</item>
    /// <item>the determiners les, des, mes, tes, ses, ces → è (owner: « ces » se prononce « sè »)</item>
    /// <item>-aient, -ais, -ait, -aît, -aits → è (je fais, il fait, ils parlaient, il ait, lait)</item>
    /// <item>« es » (être), « …'es » (t'es), -est (c'est) → è</item>
    /// <item>-ai: « ai », « …'ai » (j'ai, l'ai) → é; the nouns / adjectives of <see cref="AiNouns"/> (vrai, balai, mai,
    /// gai…) → è; any other (future, passé simple: je parlerai, je chantai) → é</item>
    /// <item>-é, -ée, -és, -ées, -er, -ers, -ez → é (thé, fée, manger, chantez)</item>
    /// <item>-et, -ets in a longer word → è (jouet, poulet)</item>
    /// <item>-è, -ê, -ès, -êt, -êts → è (près, forêt)</item>
    /// <item>anything else (eh, hé, -aie…) → Lexique's value</item>
    /// </list>
    /// </summary>
    public static byte FinalVowel(string ortho)
    {
        var w = (ortho ?? "").ToLowerInvariant().Replace('’', '\'');
        if (w.Length == 0) return 0;
        if (w == "et") return VE;
        if (w is "les" or "des" or "mes" or "tes" or "ses" or "ces") return VEh;
        if (EndsAny(w, "aient", "ais", "ait", "aît", "aits")) return VEh;
        if (w == "es" || w.EndsWith("'es", StringComparison.Ordinal) || w.EndsWith("est", StringComparison.Ordinal)) return VEh;
        if (w.EndsWith("ai", StringComparison.Ordinal))
            return w == "ai" || w.EndsWith("'ai", StringComparison.Ordinal) ? VE : AiNouns.Contains(w) ? VEh : VE;
        if (EndsAny(w, "é", "ée", "és", "ées", "er", "ers", "ez")) return VE;
        if (w.Length > 2 && EndsAny(w, "et", "ets")) return VEh;
        if (EndsAny(w, "è", "ê", "ès", "êt", "êts")) return VEh;
        return 0;

        static bool EndsAny(string w, params string[] ends)
        {
            foreach (var e in ends) if (w.EndsWith(e, StringComparison.Ordinal)) return true;
            return false;
        }
    }

    /// <summary>The e-like symbols of a key as one letter: <see cref="Sounded"/>, <see cref="Schwa"/> and <c>e</c>.</summary>
    private static char Plain(char c) => c is Sounded or Schwa ? 'e' : c;

    /// <summary>Collapse doubles (a sounded e merged with a plain one stays sounded: « réel », « fées »), drop the trailing
    /// plural <c>s</c> and mute e (a plain written e, a schwa — never a sounded e), then write every e-like symbol as
    /// <c>e</c>. 0.12.x: the vowel nibbles collapse in lockstep — sounded + plain → the sounded one's, sounded + sounded →
    /// both, schwa + plain → the plain one's, u + u → both. 0.13.0 (D42): unless <paramref name="loneEMute"/>, a mute e is
    /// dropped only when another vowel comes before it (« je », « les » keep theirs).</summary>
    private static SoundKey Finish(Buf b, bool loneEMute)
    {
        var o = b.O;
        var r = new StringBuilder(o.Length);
        Span<byte> rm = o.Length <= 64 ? stackalloc byte[o.Length] : new byte[o.Length];
        for (int i = 0; i < o.Length; i++)
        {
            char ch = o[i];
            byte m = b.M[i];
            if (r.Length > 0 && Plain(r[^1]) == Plain(ch))
            {
                int at = r.Length - 1;
                if (ch == Sounded) { rm[at] = r[^1] == Sounded ? (byte)(rm[at] | m) : m; r[^1] = Sounded; }
                else if (ch == 'e' && r[^1] == Schwa) { r[^1] = 'e'; rm[at] = m; }
                else if (ch == 'u') rm[at] |= m;
                continue;
            }
            rm[r.Length] = m;
            r.Append(ch);
        }
        while (r.Length > 1 && r[^1] is 'e' or 's' or Schwa)
        {
            if (r[^1] != 's' && !loneEMute && !VowelBefore(r, r.Length - 1)) break;   // 0.13.0: the word's only vowel
            r.Length--;
        }
        ulong v = 0;
        int slots = 0;
        uint us = 0;
        for (int i = 0; i < r.Length; i++)
        {
            char c = r[i];
            if (c is Sounded or Schwa) r[i] = c = 'e';
            if (c is 'e' or 'u')
            {
                if (slots < MaxSlots)
                {
                    v |= (ulong)(rm[i] & 0xF) << (4 * slots);
                    if (c == 'u') us |= 1u << slots;
                }
                slots++;
            }
        }
        return new SoundKey(r.ToString(), v, slots, us);
    }

    /// <summary>0.13.0: a vowel symbol (oral, nasal, sounded or schwa) in <paramref name="r"/>[0..<paramref name="end"/>).</summary>
    private static bool VowelBefore(StringBuilder r, int end)
    {
        for (int i = 0; i < end; i++)
            if (r[i] is Sounded or Schwa or 'a' or 'e' or 'i' or 'o' or 'u' or 'A' or 'E' or 'O' or 'U') return true;
        return false;
    }

    /// <summary>Lower case with the French accents folded (é → <see cref="Sounded"/>, è ê ë → <see cref="OpenE"/>, œ →
    /// <see cref="Oe"/>, æ → e, ç → s, the others to their letter), any other diacritic stripped. Plain ASCII is returned as
    /// is (plan 10A: snapshot build time).</summary>
    private static string Prepare(string word)
    {
        var w = word.ToLowerInvariant();
        bool ascii = true;
        foreach (var c in w) if (c >= 0x80) { ascii = false; break; }
        if (ascii) return w;
        var sb = new StringBuilder(w.Length);
        foreach (var c in w)
        {
            if (c < 0x80) { sb.Append(c); continue; }
            switch (c)
            {
                case 'é': sb.Append(Sounded); break;
                case 'è': case 'ê': case 'ë': sb.Append(OpenE); break;
                case 'à': case 'â': case 'ä': sb.Append('a'); break;
                case 'î': case 'ï': sb.Append('i'); break;
                case 'ô': case 'ö': sb.Append('o'); break;
                case 'ù': case 'û': case 'ü': sb.Append('u'); break;
                case 'ÿ': sb.Append('y'); break;
                case 'ç': sb.Append('s'); break;
                case 'œ': sb.Append(Oe); break;
                case 'æ': sb.Append('e'); break;
                default: sb.Append(StripDiacritics(c.ToString())); break;
            }
        }
        return sb.ToString();
    }

    /// <summary>0.12.0: does a key (of <see cref="Fold"/> or <see cref="FromLexiquePhon"/>) hold a vowel — oral a e i o u or
    /// nasal A E O U? A key without one (« j », « l », « C ») is no word's whole sound.</summary>
    public static bool HasVowel(string key)
    {
        foreach (var c in key) if ("aeiouAEOU".IndexOf(c) >= 0) return true;
        return false;
    }

    // ---- 0.13.0 (plan lone-final-e, D42): a final « e » that is the word's only vowel is never mute

    /// <summary>0.13.0: does <paramref name="key"/> end in an <c>e</c> that is its only vowel (« je », « ke », « ble »)? Two
    /// symbols at least: the one-symbol key « e » is left as it is.</summary>
    public static bool EndsInLoneE(string key)
    {
        if (key is null || key.Length < 2 || key[^1] != 'e') return false;
        for (int i = 0; i < key.Length - 1; i++)
            if (key[i] is 'a' or 'e' or 'i' or 'o' or 'u' or 'A' or 'E' or 'O' or 'U') return false;
        return true;
    }

    /// <summary>
    /// 0.13.0 (D42, owner Q1–Q3): a key that ends in a lone <c>e</c>, read as a finished word — its final vowel narrowed by
    /// what was written: a plain « e » → /ə/ only (« ge » → je, not jeu), « es » → /ɛ/ (like les / des / ces), « eu » /
    /// « eux » / « eus » / « eut » → /ø/ only (« geu » → jeu, not je). As a prefix the key is left as folded (a plain « e » is
    /// any e-like vowel). Only a spelling with one group of vowel letters is narrowed (« cesse » folds to <c>se</c> too, but
    /// that e is its inner /ɛ/). Any other key, or under <see cref="LoneEAnchor"/>, is returned as it is. Pure, no allocation.
    /// </summary>
    public static SoundKey AsFinished(in SoundKey key, string written)
    {
        if (LoneEAnchor || string.IsNullOrEmpty(written) || !EndsInLoneE(key.Key) || VowelGroups(written) != 1) return key;
        int nib = (int)(key.Vowels & 0xF);   // a lone e is the key's only slot
        int to = 0;
        if (nib == VAnyE)
            to = written.EndsWith("es", StringComparison.OrdinalIgnoreCase) ? VEh
               : written.EndsWith('e') || written.EndsWith('E') ? VSchwa : 0;
        else if (nib == (VOe | VSchwa))
            to = written.EndsWith("eu", StringComparison.OrdinalIgnoreCase) || written.EndsWith("eux", StringComparison.OrdinalIgnoreCase)
                 || written.EndsWith("eus", StringComparison.OrdinalIgnoreCase) || written.EndsWith("eut", StringComparison.OrdinalIgnoreCase) ? VOe : 0;
        return to == 0 ? key : key with { Vowels = (key.Vowels & ~0xFUL) | (uint)to };
    }

    /// <summary>0.13.0: the groups of vowel letters in <paramref name="written"/> (« qu » / « gu » before a vowel count as
    /// consonants): 1 for « je », « les », « geu », « que », « mme »; 2 for « cesse », whose fold also ends in a lone e (the
    /// inner one: « cesse » → <c>se</c>, read /ɛ/ by its pronunciation, never narrowed).</summary>
    private static int VowelGroups(string written)
    {
        int n = 0;
        bool inV = false;
        for (int i = 0; i < written.Length; i++)
        {
            char c = char.ToLowerInvariant(written[i]);
            bool v = "aeiouyàâäéèêëîïôöûüùœæ".IndexOf(c) >= 0;
            if (c == 'u' && i > 0 && char.ToLowerInvariant(written[i - 1]) is 'q' or 'g' && i + 1 < written.Length
                && "aeiouyéèêëîï".IndexOf(char.ToLowerInvariant(written[i + 1])) >= 0) v = false;
            if (v && !inV) n++;
            inV = v;
        }
        return n;
    }

    /// <summary>
    /// 0.13.0 (D42, owner Q4: « ce » = « se »): Lexique's pronunciation read by the school norm — a spelling of consonant
    /// letters (« qu » counts as one) + « e » whose pronunciation's only vowel is a final /ø/ or /œ/ (<c>2</c> / <c>9</c>)
    /// is read with /ə/ (<c>°</c>): Lexique writes « ce » <c>s2</c> and « re » <c>R2</c>, but « se », « je », « que » with a
    /// schwa. Only those two change; « ceux », « deux », « jeu », « queue » keep /ø/ (their spelling is no consonants + e).
    /// Any other row, or under <see cref="LoneEAnchor"/>, is returned as it is (the same string).
    /// </summary>
    public static string SchoolPhon(string ortho, string sampa)
    {
        if (LoneEAnchor || string.IsNullOrEmpty(ortho) || string.IsNullOrEmpty(sampa) || sampa.Length < 2
            || sampa[^1] is not ('2' or '9') || ortho.Length < 2 || char.ToLowerInvariant(ortho[^1]) != 'e') return sampa;
        for (int i = 0; i < sampa.Length - 1; i++)
            if ("aAeEiIoOuy29°@§51".IndexOf(sampa[i]) >= 0) return sampa;
        for (int i = 0; i < ortho.Length - 1; i++)
        {
            char c = char.ToLowerInvariant(ortho[i]);
            if (c == 'q' && i + 1 < ortho.Length - 1 && char.ToLowerInvariant(ortho[i + 1]) == 'u') { i++; continue; }
            if (c is < 'a' or > 'z' || c is 'a' or 'e' or 'i' or 'o' or 'u' or 'y') return sampa;
        }
        return string.Concat(sampa.AsSpan(0, sampa.Length - 1), "°");
    }

    /// <summary>0.13.0 (D42): the key of <paramref name="written"/> read as a finished word — a lone final e kept and narrowed
    /// (<see cref="AsFinished"/>: « ge » → <c>je</c> /ə/, « jes » → <c>je</c> /ɛ/, « geu » → <c>je</c> /ø/); the 0.12 key under
    /// <see cref="LoneEAnchor"/>. The below-N bar and the ≈ list read typed letters with it.</summary>
    public static SoundKey FinishedKey(string written) =>
        LoneEAnchor ? FoldKey(written) : AsFinished(FoldKey(written, loneEMute: false), written);

    /// <summary>
    /// 0.13.0 (plan forgotten-mute-e, D46, owner Q1): the spellings a pupil who forgot a mute e may have meant —
    /// <paramref name="typed"/> + « e » (« fam » → « fame », whose key <c>fam</c> is femme's; « kom » → « kome »), and, when
    /// <paramref name="typed"/> ends in a single « s » after a consonant and has 3 letters or more, the e of a plural
    /// (« fams » → « fames »; not after a vowel: « jos » → « joes » would read « oe » as œ). Empty when <paramref name="typed"/> has fewer than 2 letters, ends in a vowel letter
    /// (aeiouy, accented too), an apostrophe or a hyphen, or holds no vowel letter (a consonant-only key gains a lone e:
    /// excluded, D43 Q4). Pure: whether a form changes the key is the engine's test.
    /// </summary>
    public static IReadOnlyList<string> MuteEForms(string typed)
    {
        if (string.IsNullOrEmpty(typed) || typed.Length < 2) return Array.Empty<string>();
        char last = char.ToLowerInvariant(typed[^1]);
        if (IsVowelLetter(last) || last is '\'' or '’' or '-') return Array.Empty<string>();
        bool vowel = false;
        foreach (var c in typed) if (IsVowelLetter(char.ToLowerInvariant(c))) { vowel = true; break; }
        if (!vowel) return Array.Empty<string>();
        bool upper = char.IsUpper(typed[^1]) && typed.Length > 1 && char.IsUpper(typed[^2]);
        string e = upper ? "E" : "e";
        char before = char.ToLowerInvariant(typed[^2]);
        if (last == 's' && typed.Length >= 3 && before is >= 'a' and <= 'z' && before != 's' && !IsVowelLetter(before))
            return new[] { typed + e, string.Concat(typed.AsSpan(0, typed.Length - 1), e, typed[^1].ToString()) };
        return new[] { typed + e };

        static bool IsVowelLetter(char c) => "aeiouyàâäéèêëîïôöûüùÿœæ".IndexOf(c) >= 0;
    }

    /// <summary>Lower-cased, accent-stripped form (for edit-distance matching).</summary>
    public static string StripLower(string word) => StripDiacritics((word ?? "").ToLowerInvariant());

    public static string Fold(string word) => FoldKey(word).Key;

    /// <summary>0.13.0: <see cref="Fold(string)"/> with <paramref name="loneEMute"/> (false: the finished-word key).</summary>
    public static string Fold(string word, bool loneEMute) => FoldKey(word, loneEMute).Key;

    /// <summary>
    /// 0.12.x (D40): <see cref="Fold"/> with the vowel nibbles of what was written: é → /e/; è ê ë → /ɛ/; ai, ei → /e ɛ/;
    /// eu, oe, œ → /ø ə/; a plain « e » → any e-like vowel; u û ù (outside ou / au / eau / qu / un / um) → /y/; ou où oû →
    /// /u/.
    /// </summary>
    public static SoundKey FoldKey(string word) => FoldKey(word, loneEMute: true);

    /// <summary>0.13.0: <see cref="FoldKey(string)"/> with <paramref name="loneEMute"/> (true: the 0.12 key, a final plain e
    /// always dropped; false: dropped only after another vowel, the finished-word key).</summary>
    public static SoundKey FoldKey(string word, bool loneEMute)
    {
        if (string.IsNullOrEmpty(word)) return new SoundKey("", 0, 0, 0);
        var w = Prepare(word);

        int n = w.Length;
        var o = new Buf(n + 4);
        // nasalising context: the n/m is followed by a consonant (not n/m) or ends the word
        bool Nasal(int j) => j >= n || (!IsVowel(w[j]) && w[j] != 'n' && w[j] != 'm');

        for (int i = 0; i < n;)
        {
            // the next two / three letters as chars ('\0' past the end): no substring per position (plan 10A: build time)
            char a0 = w[i], a1 = i + 1 < n ? w[i + 1] : '\0', a2 = i + 2 < n ? w[i + 2] : '\0';

            if (a2 != '\0' && a0 == 'e' && a1 == 'a' && a2 == 'u') { o.Put('o'); i += 3; continue; }
            if (a2 != '\0' && (a0 == 'a' || a0 == 'e') && a1 == 'i' && (a2 == 'n' || a2 == 'm')) { o.Put('E'); i += 3; continue; }

            if (a1 != '\0')
                switch ((a0, a1))
                {
                    case ('a', 'u'): o.Put('o'); i += 2; continue;
                    case ('o', 'u'): o.Put('u', VU); i += 2; continue;
                    case ('e', 'u'): case ('o', 'e'): o.Put(Sounded, VOe | VSchwa); i += 2; continue;   // feu, coeur: /ø/ /œ/
                    case ('a', 'i'): case ('e', 'i'): o.Put(Sounded, VE | VEh); i += 2; continue;      // fais, neige: /ɛ/ (or /e/)
                    case ('o', 'i'): o.Put('w'); o.Put('a'); i += 2; continue;
                    case ('p', 'h'): o.Put('f'); i += 2; continue;
                    case ('c', 'h'): o.Put('C'); i += 2; continue;
                    case ('g', 'n'): o.Put('N'); i += 2; continue;
                    case ('q', 'u'): o.Put('k'); i += 2; continue;
                    case ('a', 'n'): case ('a', 'm'): case ('e', 'n'): case ('e', 'm'):
                        if (Nasal(i + 2)) { o.Put('A'); i += 2; continue; } break;
                    case ('o', 'n'): case ('o', 'm'):
                        if (Nasal(i + 2)) { o.Put('O'); i += 2; continue; } break;
                    case ('u', 'n'): case ('u', 'm'):
                        if (Nasal(i + 2)) { o.Put('U'); i += 2; continue; } break;
                    case ('i', 'n'): case ('i', 'm'): case ('y', 'n'): case ('y', 'm'):
                        if (Nasal(i + 2)) { o.Put('E'); i += 2; continue; } break;
                }

            char c = w[i];
            char next = i + 1 < n ? w[i + 1] : '\0';
            switch (c)
            {
                case 'c': o.Put(next is 'e' or 'i' or 'y' or Sounded or OpenE ? 's' : 'k'); break;
                case 'g': o.Put(next is 'e' or 'i' or 'y' or Sounded or OpenE ? 'j' : 'g'); break;
                case 'q': o.Put('k'); break;
                case 's':
                    bool betweenVowels = o.O.Length > 0 && IsVowel(o.O[^1]) && IsVowel(next);
                    o.Put(betweenVowels ? 'z' : 's'); break;
                case 'h': break;              // silent
                case 'y': o.Put('i'); break;
                case 'w': o.Put('v'); break;
                case 'x': o.Put('k'); o.Put('s'); break;
                case Oe: o.Put(Sounded, VOe | VSchwa); break;   // « œ » = the digraph « oe » (cœur / coeur, sœur / soeur: one key)
                case Sounded: o.Put(Sounded, VE); break;        // é
                case OpenE: o.Put(Sounded, VEh); break;         // è ê ë
                case 'e': o.Put('e', VAnyE); break;             // a plain e: any e-like vowel
                case 'u': o.Put('u', VY); break;
                default: o.Put(c); break;     // vowels + remaining consonants map to themselves
            }
            i++;
        }

        return Finish(o, loneEMute);
    }

    /// <summary>The number of <c>e</c> / <c>u</c> slots in <paramref name="key"/>[0..<paramref name="end"/>) (where a split
    /// rest starts in the typed key).</summary>
    public static int SlotsIn(string key, int end)
    {
        int s = 0;
        for (int i = 0; i < end && i < key.Length; i++) if (key[i] is 'e' or 'u') s++;
        return s;
    }

    /// <summary>0.12.x: a coarse key with given vowel nibbles (its slot count and kinds read from the key).</summary>
    public static SoundKey WithVowels(string key, ulong vowels)
    {
        int s = 0;
        uint us = 0;
        foreach (var c in key)
            if (c is 'e' or 'u') { if (c == 'u' && s < MaxSlots) us |= 1u << s; s++; }
        return new SoundKey(key, vowels, s, us);
    }

    /// <summary>The nibble of slot <paramref name="s"/> (a wildcard from <see cref="MaxSlots"/> on).</summary>
    private static int Nib(ulong v, int s) => s >= MaxSlots ? 0xF : (int)(v >> (4 * s)) & 0xF;

    /// <summary>
    /// 0.12.x (D40): do the typed key's vowels meet an indexed key's? Typed slots <paramref name="typedFrom"/>.. (to its
    /// last) against the entry's slots 0.. — the entry's coarse key starts with the typed key from that slot (a prefix, a
    /// whole key, a split rest). <see cref="VowelMatch.Exact"/>: every pair of nibbles shares a vowel;
    /// <see cref="VowelMatch.Tolerant"/>: they do only after the ticked vowel pairs of <paramref name="pairs"/> join é with è
    /// (<see cref="SoundPairs.EE"/>) and u with ou (<see cref="SoundPairs.UOu"/>); else <see cref="VowelMatch.None"/>. Pure bit
    /// work, no allocation. <paramref name="mergeE"/>: every e-like vowel joins (/ø/ and /ə/ too) — the regression anchor
    /// only, never a setting.
    /// </summary>
    public static VowelMatch Match(in SoundKey typed, int typedFrom, ulong entry, SoundPairs pairs, bool mergeE = false)
    {
        bool tol = false;
        int n = Math.Min(typed.Slots, MaxSlots);
        for (int s = typedFrom; s < n; s++)
        {
            int t = Nib(typed.Vowels, s), e = Nib(entry, s - typedFrom);
            if (t == 0) t = 0xF;
            if (e == 0) e = 0xF;
            if ((t & e) != 0) continue;
            bool u = (typed.USlots & (1u << s)) != 0;
            int c = t;
            if (u ? (pairs & SoundPairs.UOu) != 0 : (pairs & SoundPairs.EE) != 0)
                if ((c & 3) != 0) c |= 3;
            if (!u && mergeE) c = 0xF;
            if ((c & e) == 0) return VowelMatch.None;
            tol = true;
        }
        return tol ? VowelMatch.Tolerant : VowelMatch.Exact;
    }

    /// <summary>0.12.x (D40): a grapheme key's nibbles refined by the Lexique key of the same word (the load: an indexed
    /// spelling's row). Only when both keys have the same slots (count and kinds); per slot, a single-vowel spelling (é,
    /// è, ou, u) keeps its own, an ambiguous one (a plain e, ai, eu) keeps what it shares with the pronunciation (« fais »
    /// ai → /ɛ/), or its own when they share nothing. So the spelling typed in full always meets its own row exactly.</summary>
    public static ulong Borrow(in SoundKey graph, in SoundKey lex)
    {
        if (graph.Slots != lex.Slots || graph.USlots != lex.USlots) return graph.Vowels;
        ulong v = 0;
        int n = Math.Min(graph.Slots, MaxSlots);
        for (int s = 0; s < n; s++)
        {
            int g = Nib(graph.Vowels, s), l = Nib(lex.Vowels, s);
            int r = BitOperations.PopCount((uint)g) <= 1 || (g & l) == 0 ? g : g & l;
            v |= (ulong)r << (4 * s);
        }
        return v;
    }

    /// <summary>
    /// 0.11.0 (plan dys-sound-tolerance): the keys a pupil who confuses the <paramref name="pairs"/> may have meant —
    /// <paramref name="key"/> with 1 to <paramref name="maxSwaps"/> of its swappable symbols replaced by their partner
    /// (<see cref="SoundPairsInfo.Partner"/>: « CardE » → « jardE » for ch/j). Only the first <paramref name="maxPositions"/>
    /// swappable positions count, left to right; single swaps first by position, then the pairs of positions in lexicographic
    /// order (and so on). Never <paramref name="key"/> itself; empty for <see cref="SoundPairs.None"/> or nothing swappable.
    /// The variants keep the key's length, so a variant of a typed prefix is a prefix of the meant word's key (the fold is
    /// symbol by symbol): the engine looks them up in its existing sound index, no new index. At most 4 + 6 = 10 keys with the
    /// defaults. 0.12.x: the vowel pairs never swap a symbol here (they act on the vowel nibbles, <see cref="Match"/>).
    /// </summary>
    public static IReadOnlyList<string> Variants(string key, SoundPairs pairs, int maxSwaps = 2, int maxPositions = 4)
    {
        pairs &= SoundPairsInfo.Voicing;
        if (pairs == SoundPairs.None || string.IsNullOrEmpty(key) || maxSwaps <= 0 || maxPositions <= 0) return Array.Empty<string>();
        Span<int> pos = stackalloc int[Math.Min(maxPositions, 16)];
        int n = 0;
        for (int i = 0; i < key.Length && n < pos.Length; i++)
            if (SoundPairsInfo.Partner(key[i], pairs) != '\0') pos[n++] = i;
        if (n == 0) return Array.Empty<string>();
        var o = new List<string>(n * (n + 1) / 2);
        Span<int> pick = stackalloc int[n];
        var buf = key.ToCharArray();
        for (int size = 1; size <= Math.Min(maxSwaps, n); size++)
        {
            // the combinations of `size` positions among n, in lexicographic order
            for (int j = 0; j < size; j++) pick[j] = j;
            while (true)
            {
                for (int j = 0; j < size; j++) buf[pos[pick[j]]] = SoundPairsInfo.Partner(key[pos[pick[j]]], pairs);
                o.Add(new string(buf));
                for (int j = 0; j < size; j++) buf[pos[pick[j]]] = key[pos[pick[j]]];
                int t = size - 1;
                while (t >= 0 && pick[t] == n - size + t) t--;
                if (t < 0) break;
                pick[t]++;
                for (int j = t + 1; j < size; j++) pick[j] = pick[j - 1] + 1;
            }
        }
        return o;
    }
}
