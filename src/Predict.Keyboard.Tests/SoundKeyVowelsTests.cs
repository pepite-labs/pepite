using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Predict.Core;
using Xunit;

namespace Predict.Keyboard.Tests;

/// <summary>
/// 0.12.x (plan sound-key-vowels, D40; owner Q1–Q9, 2026-12-16): the sound key tells « u » from « ou », « é » from « è » and
/// /ø œ/ from both, through the vowel nibbles of <see cref="SoundKey"/>; the ticked vowel pairs « é / è » and « u / ou »
/// bridge them again as « tolerant ». The coarse key is the 0.12.0 one byte for byte. The owner asked for these tests as a
/// regression guard: every row of the Q4 final-vowel table, and every owner example, with the é / è pair off and on.
/// </summary>
public class SoundKeyVowelsTests : IDisposable
{
    private readonly string _db = Path.Combine(Path.GetTempPath(), "soundvowels-" + Guid.NewGuid().ToString("N") + ".sqlite");
    private readonly PredictionEngine _e;

    public SoundKeyVowelsTests()
    {
        using (var con = new SqliteConnection($"Data Source={_db}"))
        {
            con.Open();
            using var cmd = con.CreateCommand();
            cmd.CommandText =
                "CREATE TABLE words (ortho TEXT, phon TEXT, freq REAL);" +
                "INSERT INTO words VALUES ('fée','fe',40),('fées','fe',10),('fait','fE',900),('fais','fE',300),('feu','f2',200)," +
                "('feuille','f9j',150),('thé','te',60),('tes','te',500),('tait','tE',20),('les','le',20000),('lé','le',2)," +
                "('lait','lE',80),('et','e',25000),('est','e',20000),('es','E',300),('ai','E',4000),('ou','u',4000),('où','u',2000)," +
                "('hou','u',2),('houx','u',2),('eu','y',900),('eut','y',300),('tu','ty',9000),('tout','tu',6000),('toux','tu',20)," +
                "('parlerai','paRl°Re',5),('parlerais','paRl°RE',5),('le','l°',18000),('la','la',15000),('je','Z°',26000)," +
                "('il','il',12000),('mai','mE',60),('mais','mE',900),('jouet','ZwE',20),('ces','se',3000),('ses','se',3000)," +
                "('laid','lE',30),('laie','lE',3),('sait','sE',400);" +
                "CREATE TABLE bigrams (prev TEXT, word TEXT, c INTEGER);" +
                "INSERT INTO bigrams VALUES ('je','fais',90),('il','fait',90),('le','thé',20);";
            cmd.ExecuteNonQuery();
        }
        SqliteConnection.ClearAllPools();
        _e = PredictionEngine.Load(_db);
    }

    public void Dispose()
    {
        _e.Dispose();
        SqliteConnection.ClearAllPools();
        try { File.Delete(_db); } catch (IOException) { }
    }

    private string[] Below(string typed, SoundPairs pairs)
    {
        _e.Tolerance = pairs;
        return _e.PredictSameSoundOnly(typed, null, 12, sentenceStart: true).Select(s => s.Word).ToArray();
    }

    // ---- the coarse key is unchanged; the vowels

    [Theory]
    [InlineData("u", "u", PhoneticKey.VY)]
    [InlineData("ou", "u", PhoneticKey.VU)]
    [InlineData("où", "u", PhoneticKey.VU)]
    [InlineData("é", "e", PhoneticKey.VE)]
    [InlineData("è", "e", PhoneticKey.VEh)]
    [InlineData("ê", "e", PhoneticKey.VEh)]
    [InlineData("ai", "e", PhoneticKey.VE | PhoneticKey.VEh)]
    [InlineData("eu", "e", PhoneticKey.VOe | PhoneticKey.VSchwa)]
    [InlineData("œ", "e", PhoneticKey.VOe | PhoneticKey.VSchwa)]
    public void Typed_Vowels_Get_Their_Nibble(string typed, string key, int nibble)
    {
        var k = PhoneticKey.FoldKey(typed);
        Assert.Equal(key, k.Key);
        Assert.Equal(1, k.Slots);
        Assert.Equal((ulong)nibble, k.Vowels & 0xF);
    }

    [Fact]
    public void A_Plain_E_Is_Any_E_And_The_Coarse_Keys_Are_The_Old_Ones()
    {
        Assert.Equal((ulong)PhoneticKey.VAnyE, PhoneticKey.FoldKey("pel").Vowels);
        // the 0.12.0 keys (Release083Tests and the dumps check the rest)
        Assert.Equal("fe", PhoneticKey.Fold("fè"));
        Assert.Equal(PhoneticKey.Fold("fè"), PhoneticKey.Fold("fé"));
        Assert.Equal(PhoneticKey.Fold("tu"), PhoneticKey.Fold("tou"));
        Assert.Equal("ser", PhoneticKey.Fold("cèr"));      // è before c / g: still a soft c
        Assert.Equal("jele", PhoneticKey.Fold("gèlé"));
        Assert.Equal(PhoneticKey.FromLexiquePhon("ty"), PhoneticKey.FromLexiquePhon("tu"));
        Assert.Equal(PhoneticKey.FromLexiquePhon("se"), PhoneticKey.FromLexiquePhonKey("sE", "c'est").Key);
    }

    [Fact]
    public void Variants_Do_Not_Depend_On_The_Vowel_Pairs()
    {
        foreach (var key in new[] { "CardE", "jiA", "viC", "tu", "fe", "pubel" })
            Assert.Equal(PhoneticKey.Variants(key, SoundPairs.ChJ | SoundPairs.FV),
                         PhoneticKey.Variants(key, SoundPairs.ChJ | SoundPairs.FV | SoundPairs.EE | SoundPairs.UOu));
        Assert.Empty(PhoneticKey.Variants("fe", SoundPairsInfo.Vowels));
    }

    [Fact]
    public void Match_Exact_Tolerant_None()
    {
        var u = PhoneticKey.FoldKey("u");
        Assert.Equal(VowelMatch.None, PhoneticKey.Match(u, 0, PhoneticKey.VU, SoundPairs.EE));
        Assert.Equal(VowelMatch.Tolerant, PhoneticKey.Match(u, 0, PhoneticKey.VU, SoundPairs.UOu));
        var e = PhoneticKey.FoldKey("é");
        Assert.Equal(VowelMatch.None, PhoneticKey.Match(e, 0, PhoneticKey.VEh, SoundPairs.UOu));   // u / ou never joins é / è
        Assert.Equal(VowelMatch.Tolerant, PhoneticKey.Match(e, 0, PhoneticKey.VEh, SoundPairs.EE));
        // owner Q3: /ø œ/ is a class of its own, no pair reaches it from é / è; a plain e and eu still do
        Assert.Equal(VowelMatch.None, PhoneticKey.Match(e, 0, PhoneticKey.VOe, SoundPairsInfo.All));
        Assert.Equal(VowelMatch.Exact, PhoneticKey.Match(PhoneticKey.FoldKey("fe"), 0, 0, SoundPairs.None));   // no slot
        Assert.Equal(VowelMatch.Exact, PhoneticKey.Match(PhoneticKey.FoldKey("pel"), 0, PhoneticKey.VOe, SoundPairs.None));
        Assert.Equal(VowelMatch.Exact, PhoneticKey.Match(PhoneticKey.FoldKey("feu"), 0, PhoneticKey.VOe, SoundPairs.None));
        // the regression anchor: every e-like vowel joins
        Assert.Equal(VowelMatch.Tolerant, PhoneticKey.Match(e, 0, PhoneticKey.VOe, SoundPairs.None, mergeE: true));
        // a split rest: the typed slots from 1 against the word's from 0 (« lécole » → l'école)
        var lecole = PhoneticKey.FoldKey("lécole");
        Assert.Equal(VowelMatch.Exact, PhoneticKey.Match(lecole, PhoneticKey.SlotsIn(lecole.Key, 1), PhoneticKey.FoldKey("école").Vowels, SoundPairs.None));
        Assert.Equal(VowelMatch.None, PhoneticKey.Match(lecole, PhoneticKey.SlotsIn(lecole.Key, 1), PhoneticKey.VEh, SoundPairs.None));
    }

    [Fact]
    public void Borrow_Refines_An_Ambiguous_Spelling_Only()
    {
        // « fais »: ai is é or è, Lexique (and the norm) say è
        var fais = PhoneticKey.Borrow(PhoneticKey.FoldKey("fais"), PhoneticKey.FromLexiquePhonKey("fE", "fais"));
        Assert.Equal((ulong)PhoneticKey.VEh, fais);
        // « fée » keeps its é whatever the pronunciation says
        Assert.Equal((ulong)PhoneticKey.VE, PhoneticKey.Borrow(PhoneticKey.FoldKey("fée"), PhoneticKey.FromLexiquePhonKey("fE")));
        // nothing shared: the spelling's own
        Assert.Equal((ulong)PhoneticKey.VE, PhoneticKey.Borrow(PhoneticKey.FoldKey("é"), PhoneticKey.FromLexiquePhonKey("2")));
    }

    // ---- owner Q4: the final-vowel rule (school norm), one test per row of the plan's table

    [Theory]
    // -ai (verb forms: avoir 1s, future, passé simple) → é
    [InlineData("ai", PhoneticKey.VE)]
    [InlineData("j'ai", PhoneticKey.VE)]
    [InlineData("l'ai", PhoneticKey.VE)]
    [InlineData("parlerai", PhoneticKey.VE)]
    [InlineData("chantai", PhoneticKey.VE)]
    // -ais, -ait, -aient → è
    [InlineData("fais", PhoneticKey.VEh)]
    [InlineData("fait", PhoneticKey.VEh)]
    [InlineData("parlais", PhoneticKey.VEh)]
    [InlineData("parlaient", PhoneticKey.VEh)]
    [InlineData("ait", PhoneticKey.VEh)]
    // -est, -es (être); -et inside a longer word → è
    [InlineData("c'est", PhoneticKey.VEh)]
    [InlineData("est", PhoneticKey.VEh)]
    [InlineData("es", PhoneticKey.VEh)]
    [InlineData("t'es", PhoneticKey.VEh)]
    [InlineData("jouet", PhoneticKey.VEh)]
    [InlineData("poulet", PhoneticKey.VEh)]
    // -é, -ée, -és, -er, -ez; the word « et » → é
    [InlineData("thé", PhoneticKey.VE)]
    [InlineData("fée", PhoneticKey.VE)]
    [InlineData("chantés", PhoneticKey.VE)]
    [InlineData("manger", PhoneticKey.VE)]
    [InlineData("chantez", PhoneticKey.VE)]
    [InlineData("et", PhoneticKey.VE)]
    // -è, -ê, -ès, -êt → è
    [InlineData("près", PhoneticKey.VEh)]
    [InlineData("forêt", PhoneticKey.VEh)]
    // nouns / adjectives in -ai, -ait nouns → è
    [InlineData("vrai", PhoneticKey.VEh)]
    [InlineData("balai", PhoneticKey.VEh)]
    [InlineData("mai", PhoneticKey.VEh)]
    [InlineData("gai", PhoneticKey.VEh)]
    [InlineData("lait", PhoneticKey.VEh)]
    // the determiners → è (owner: « ces » se prononce « sè »)
    [InlineData("les", PhoneticKey.VEh)]
    [InlineData("des", PhoneticKey.VEh)]
    [InlineData("mes", PhoneticKey.VEh)]
    [InlineData("tes", PhoneticKey.VEh)]
    [InlineData("ses", PhoneticKey.VEh)]
    [InlineData("ces", PhoneticKey.VEh)]
    // anything else: Lexique's own value
    [InlineData("eh", 0)]
    [InlineData("hé", PhoneticKey.VE)]
    public void Final_Vowel_Follows_The_School_Norm(string ortho, int sound)
    {
        Assert.Equal((byte)sound, PhoneticKey.FinalVowel(ortho));
        // and it is the key's last nibble whatever Lexique wrote (when the rule has a value)
        if (sound != 0)
            foreach (var last in new[] { "e", "E" })
            {
                var k = PhoneticKey.FromLexiquePhonKey("l" + last, ortho);
                Assert.Equal((ulong)sound, k.Vowels & 0xF);
            }
    }

    [Fact]
    public void Final_Vowel_Rule_Needs_An_Open_Final_Syllable()
    {
        // « mer » /mɛʁ/ ends in a consonant: Lexique's own vowel
        Assert.Equal((ulong)PhoneticKey.VEh, PhoneticKey.FromLexiquePhonKey("mER", "mer").Vowels);
        // without the spelling, Lexique's
        Assert.Equal((ulong)PhoneticKey.VE, PhoneticKey.FromLexiquePhonKey("se").Vowels);
        Assert.Equal((ulong)PhoneticKey.VEh, PhoneticKey.FromLexiquePhonKey("se", "c'est").Vowels);
    }

    /// <summary>How a typed form meets a word, as the engine indexes the word (its Lexique row with the norm's final vowel).</summary>
    private static VowelMatch Meets(string typed, string sampa, string ortho, SoundPairs pairs)
    {
        var t = PhoneticKey.FoldKey(typed);
        var l = PhoneticKey.FromLexiquePhonKey(sampa, ortho);
        Assert.Equal(t.Key, l.Key);
        return PhoneticKey.Match(t, 0, l.Vowels, pairs);
    }

    // the owner examples (plan Q4, amended 2026-12-16): ✓ = exact; ✗ = none with é / è off, tolerant with it on
    [Theory]
    [InlineData("cè", "se", "c'est", true)]
    [InlineData("cé", "se", "c'est", false)]
    [InlineData("tè", "tE", "t'es", true)]
    [InlineData("té", "tE", "t'es", false)]
    [InlineData("té", "te", "thé", true)]
    [InlineData("jé", "ZE", "j'ai", true)]
    [InlineData("jè", "ZE", "j'ai", false)]
    [InlineData("fè", "fE", "fais", true)]
    [InlineData("fé", "fE", "fais", false)]
    [InlineData("fé", "fe", "fée", true)]
    [InlineData("lé", "lE", "l'ai", true)]
    [InlineData("lé", "le", "les", false)]
    [InlineData("lé", "lE", "lait", false)]
    [InlineData("lè", "lE", "lait", true)]
    [InlineData("lè", "le", "les", true)]
    [InlineData("cè", "se", "ces", true)]
    [InlineData("cé", "se", "ces", false)]
    [InlineData("é", "e", "et", true)]
    [InlineData("é", "e", "est", false)]
    [InlineData("è", "E", "es", true)]
    [InlineData("è", "e", "est", true)]
    [InlineData("parlerè", "paRl°RE", "parlerais", true)]
    [InlineData("parlerè", "paRl°Re", "parlerai", false)]
    [InlineData("parleré", "paRl°Re", "parlerai", true)]
    [InlineData("parleré", "paRl°RE", "parlerais", false)]
    public void Owner_Examples_With_EE_Off_And_On(string typed, string sampa, string ortho, bool exact)
    {
        Assert.Equal(exact ? VowelMatch.Exact : VowelMatch.None, Meets(typed, sampa, ortho, SoundPairs.ChJ));
        Assert.Equal(exact ? VowelMatch.Exact : VowelMatch.Tolerant, Meets(typed, sampa, ortho, SoundPairs.ChJ | SoundPairs.EE));
    }

    [Fact]
    public void Je_Parlerai_Is_Not_Je_Parlerais()
    {
        var ai = PhoneticKey.FromLexiquePhonKey("paRl°Re", "parlerai");
        var ais = PhoneticKey.FromLexiquePhonKey("paRl°RE", "parlerais");
        Assert.Equal(ai.Key, ais.Key);
        Assert.NotEqual(ai.Vowels, ais.Vowels);
    }

    // ---- below N (PredictSameSoundOnly)

    [Fact]
    public void Below_U_Gives_Eu_Not_Ou_Unless_U_Ou_Is_Ticked()
    {
        var off = Below("u", SoundPairs.ChJ | SoundPairs.EE);
        Assert.Contains("eu", off);
        Assert.Contains("eut", off);
        foreach (var w in new[] { "ou", "où", "hou", "houx" }) Assert.DoesNotContain(w, off);
        var on = Below("u", SoundPairsInfo.Default | SoundPairs.UOu);
        Assert.Contains("ou", on);
        Assert.Contains("eu", on);
        // ranked by the penalty: with a large one the exact « eu » (900 / M) passes the tolerant « ou » (4 000 / M)
        _e.WTolerantVowel = 2;
        try
        {
            on = Below("u", SoundPairsInfo.Default | SoundPairs.UOu);
            Assert.True(Array.IndexOf(on, "eu") < Array.IndexOf(on, "ou"), string.Join(", ", on));
        }
        finally { _e.WTolerantVowel = 0.5; }
    }

    [Fact]
    public void Below_Tu_Gives_Tout_Only_With_U_Ou()
    {
        Assert.DoesNotContain("tout", Below("tu", SoundPairsInfo.Default));
        var on = Below("tu", SoundPairsInfo.Default | SoundPairs.UOu);
        Assert.Contains("tout", on);
        Assert.Equal("tu", on[0]);
        // never with a zero penalty: no tier, the exact pronunciation only
        _e.WTolerantVowel = 0;
        try { Assert.DoesNotContain("tout", Below("tu", SoundPairsInfo.All)); }
        finally { _e.WTolerantVowel = 0.5; }
    }

    [Fact]
    public void Below_Fe_And_Fe_Grave()
    {
        var off = Below("fé", SoundPairs.ChJ);
        Assert.Contains("fée", off);
        foreach (var w in new[] { "fais", "fait", "feu", "feuille" }) Assert.DoesNotContain(w, off);
        var grave = Below("fè", SoundPairs.ChJ);
        Assert.Contains("fais", grave);
        Assert.Contains("fait", grave);
        Assert.DoesNotContain("fée", grave);
        var on = Below("fé", SoundPairs.ChJ | SoundPairs.EE);
        Assert.Contains("fait", on);
        Assert.DoesNotContain("feu", on);        // owner Q3: no pair reaches /ø/
    }

    [Fact]
    public void Below_Le_Le_Grave_E_E_Grave()
    {
        var le = Below("lé", SoundPairs.ChJ);
        Assert.Contains("lé", le);
        Assert.DoesNotContain("les", le);
        Assert.DoesNotContain("lait", le);
        var leg = Below("lè", SoundPairs.ChJ);
        Assert.Contains("lait", leg);
        Assert.Contains("les", leg);
        var e = Below("é", SoundPairs.ChJ);
        Assert.Contains("et", e);
        Assert.DoesNotContain("est", e);
        var eg = Below("è", SoundPairs.ChJ);
        Assert.Contains("est", eg);
        Assert.Contains("es", eg);
        Assert.Contains("ces", Below("cè", SoundPairs.ChJ));
        Assert.DoesNotContain("ces", Below("cé", SoundPairs.ChJ));
        Assert.Contains("ces", Below("cé", SoundPairs.ChJ | SoundPairs.EE));
        // té → thé, and tes only through é / è (les, des… = è)
        Assert.DoesNotContain("tes", Below("té", SoundPairs.ChJ));
        Assert.Contains("thé", Below("té", SoundPairs.ChJ));
        Assert.Contains("tes", Below("tè", SoundPairs.ChJ));
    }

    [Fact]
    public void A_Tolerant_Word_Ranks_After_An_Exact_One_Of_Equal_Weight()
    {
        // « lé » (2 / M) exact and « lait » (80 / M) tolerant: a penalty of 2.5 keeps lait behind lé in the same-sound bar
        _e.WTolerantVowel = 2.5;
        try
        {
            var b = Below("lé", SoundPairs.ChJ | SoundPairs.EE);
            Assert.True(Array.IndexOf(b, "lé") < Array.IndexOf(b, "lait"), string.Join(", ", b));
        }
        finally { _e.WTolerantVowel = 0.5; }
    }

    [Fact]
    public void A_Personal_Word_Joins_By_Its_Vowels()
    {
        var keep = _e.User;
        try
        {
            _e.User = UserLexicon.Build(new[] { new UserWord("tou") });
            Assert.DoesNotContain("tou", Below("tu", SoundPairsInfo.Default));
            Assert.Contains("tou", Below("tu", SoundPairsInfo.Default | SoundPairs.UOu));
            Assert.Contains("tou", Below("tou", SoundPairsInfo.Default));
            // in the full bar too: its sound only with u / ou
            _e.Tolerance = SoundPairsInfo.Default;
            Assert.DoesNotContain("tou", _e.Predict("tu", null, 8, true).Select(s => s.Word));
            _e.Tolerance = SoundPairsInfo.Default | SoundPairs.UOu;
            Assert.Contains("tou", _e.Predict("tu", null, 8, true).Select(s => s.Word));
        }
        finally { _e.User = keep; }
    }

    // ---- owner R3: a typed word's own group follows the school norm's final vowel too

    [Fact]
    public void A_Typed_Word_Brings_The_Words_The_Norm_Says_Sound_Alike()
    {
        _e.Tolerance = SoundPairs.ChJ;
        var lait = _e.SameSoundOf("lait");
        foreach (var w in new[] { "lait", "laid", "laie", "les" }) Assert.Contains(w, lait);   // les = è by the norm
        Assert.DoesNotContain("lé", lait);                                                     // /e/: only through é / è
        var ces = _e.SameSoundOf("ces");
        Assert.Contains("sait", ces);
        Assert.Contains("ses", ces);
        _e.Tolerance = SoundPairs.ChJ | SoundPairs.EE;
        Assert.Contains("lé", _e.SameSoundOf("lait"));
        Assert.Contains("les", _e.SameSoundOf("lait"));
        // never with the anchor: the 0.12.0 group (the raw pronunciation only)
        _e.VowelAnchor = true;
        try { Assert.DoesNotContain("les", _e.SameSoundOf("lait")); }
        finally { _e.VowelAnchor = false; }
    }

    [Fact]
    public void SameSoundMore_Follows_The_Vowel_Pairs()
    {
        _e.Tolerance = SoundPairs.ChJ;
        var off = _e.SameSoundMore("lait", null, new[] { "lait" }, sentenceStart: true).Select(s => s.Word).ToArray();
        Assert.Contains("les", off);
        Assert.DoesNotContain("lé", off);
        Assert.DoesNotContain("lait", off);                   // visible
        _e.Tolerance = SoundPairs.ChJ | SoundPairs.EE;
        var on = _e.SameSoundMore("lait", null, new[] { "lait" }, sentenceStart: true).Select(s => s.Word).ToArray();
        Assert.Contains("lé", on);
    }

    // ---- « est » after c' (the split rest's vowels): « cè » → c'est exact, « cé » only with é / è

    private static PredictionEngine GluedFixture(string path)
    {
        using (var con = new SqliteConnection($"Data Source={path}"))
        {
            con.Open();
            using var cmd = con.CreateCommand();
            cmd.CommandText =
                "CREATE TABLE words (ortho TEXT, phon TEXT, freq REAL);" +
                "INSERT INTO words VALUES ('je','Z°',1000),('il','il',900),('est','e',1500),('et','e',2000),('c','se',60)," +
                "('ce','s°',3000),('ces','se',500),('ses','se',400),('sait','sE',300),('s','Es',40),('s''','s',400),('n''','n',800);" +
                "CREATE TABLE bigrams (prev TEXT, word TEXT, c INTEGER);" +
                "INSERT INTO bigrams VALUES ('c','est',200),('s','est',100),('n','est',100),('il','est',300);" +
                "CREATE TABLE trigrams (p2 TEXT, p1 TEXT, word TEXT, c INTEGER);";
            cmd.ExecuteNonQuery();
        }
        SqliteConnection.ClearAllPools();
        var e = PredictionEngine.Load(path);
        e.SplitMinCount = 1;
        e.EstSplits = true;
        return e;
    }

    [Fact]
    public void Ce_Grave_Gives_Cest_Ce_Acute_Only_With_EE()
    {
        var path = Path.Combine(Path.GetTempPath(), "soundvowels-glued-" + Guid.NewGuid().ToString("N") + ".sqlite");
        var e = GluedFixture(path);
        try
        {
            e.Tolerance = SoundPairs.ChJ;
            Assert.Contains("c'est", e.Predict("cè", new[] { "il" }, 8).Select(s => s.Word));
            Assert.DoesNotContain("c'est", e.Predict("cé", new[] { "il" }, 8).Select(s => s.Word));
            var ce = e.Check("cè");
            Assert.Contains("c'est", ce.Candidates);
            Assert.True(ce.Candidates.ToList().IndexOf("c'est") < ce.Candidates.Count - ce.Tolerant);   // exact tier
            Assert.DoesNotContain("c'est", e.Check("cé").Candidates);

            e.Tolerance = SoundPairs.ChJ | SoundPairs.EE;
            Assert.Contains("c'est", e.Predict("cé", new[] { "il" }, 8).Select(s => s.Word));
            var c2 = e.Check("cé", max: 10);   // six are taken by ce, c and the tolerant ces, ses, sait, s'est
            Assert.Contains("c'est", c2.Candidates);
            Assert.True(c2.Candidates.ToList().IndexOf("c'est") >= c2.Candidates.Count - c2.Tolerant);  // second tier
        }
        finally
        {
            e.Dispose();
            SqliteConnection.ClearAllPools();
            try { File.Delete(path); } catch (IOException) { }
        }
    }

    // ---- the full bar and the spelling check

    [Fact]
    public void Predict_And_Check_Put_The_Tolerant_Words_After_The_Exact_Ones()
    {
        _e.Tolerance = SoundPairs.ChJ;
        var off = _e.Predict("fé", null, 8, true).Select(s => s.Word).ToArray();
        Assert.Contains("fée", off);
        Assert.DoesNotContain("fait", off);
        Assert.DoesNotContain("feu", off);
        var c = _e.Check("fé");
        Assert.Equal(SpellingStatus.SoundsLike, c.Status);
        Assert.DoesNotContain("fait", c.Candidates);
        Assert.Equal(0, c.Tolerant);

        _e.Tolerance = SoundPairs.ChJ | SoundPairs.EE;
        var on = _e.Predict("fé", null, 8, true);
        var fait = on.Single(s => s.Word == "fait");
        Assert.Equal(MatchKind.Phonetic, fait.Kind);                  // green « même son »
        c = _e.Check("fé");
        Assert.Contains("fait", c.Candidates);
        Assert.True(c.Tolerant > 0);
        int tier2 = c.Candidates.Count - c.Tolerant;
        Assert.True(c.Candidates.ToList().IndexOf("fait") >= tier2);  // in the second tier
        Assert.True(c.Candidates.ToList().IndexOf("fée") < tier2);
    }

    [Fact]
    public void Every_Spelling_Of_The_Fixture_Meets_Its_Own_Row()
    {
        Assert.Empty(_e.VowelSelfMismatches());
        foreach (var w in new[] { "fait", "fée", "parlerai", "parlerais", "tout", "ou", "eu", "lait", "les", "est", "et" })
        {
            _e.Tolerance = SoundPairs.None;
            Assert.Equal(SpellingStatus.Known, _e.Check(w).Status);
        }
    }

    // ---- the real database

    /// <summary>SHA-256 of « ortho \t Fold(ortho) \t FromLexiquePhon(phon) » over every row of the shipped database, computed
    /// with the 0.12.0 code (HEAD ba2a952) before the vowel nibbles existed: the coarse keys are unchanged byte for byte.</summary>
    private const string KeyDigest0120 = "FF4F88131AF664E8A98843B0AC7D161A9DC38D646E22E930CB788ECFF79E2BA7";

    [RealGrammarFact]
    public void Real_Coarse_Keys_Are_The_0120_Keys()
    {
        using var con = new SqliteConnection($"Data Source={Path.Combine(RealGrammarFactAttribute.Out, "prediction.sqlite")};Mode=ReadOnly;Pooling=False");
        con.Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = "SELECT ortho, phon FROM words";
        using var r = cmd.ExecuteReader();
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        while (r.Read())
        {
            var o = r.GetString(0);
            var p = r.IsDBNull(1) ? "" : r.GetString(1);
            sha.AppendData(Encoding.UTF8.GetBytes(o + "\t" + PhoneticKey.Fold(o) + "\t" + PhoneticKey.FromLexiquePhonKey(p, o).Key + "\n"));
        }
        Assert.Equal(KeyDigest0120, Convert.ToHexString(sha.GetHashAndReset()));
    }

    [RealGrammarFact]
    public void Real_Every_Spelling_Meets_Its_Own_Row_Exactly()
    {
        // wrong reds stay 0: a word typed in full always meets its own grapheme row, with no pair
        using var e = PredictionEngine.Load(Path.Combine(RealGrammarFactAttribute.Out, "prediction.sqlite"));
        var bad = e.VowelSelfMismatches();
        Assert.True(bad.Count == 0, string.Join(", ", bad.Take(20)));
    }
}
