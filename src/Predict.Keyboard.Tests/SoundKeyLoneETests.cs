using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Predict.Core;
using Xunit;

namespace Predict.Keyboard.Tests;

/// <summary>
/// 0.13.0 (plan lone-final-e, limited variant, D42; owner Q1–Q6, 2026-12-17): a final « e » that is the word's only vowel is
/// never mute where the letters are read as a finished word — below N and in the ≈ list. « ge » meets « je »; a typed
/// trailing « e » is /ə/, « es » /ɛ/, « eu » /ø/; « ce » and « se » share a sound. The default keys (and so
/// <see cref="PredictionEngine.Predict"/>) stay the 0.12 ones.
/// </summary>
public class SoundKeyLoneETests : IDisposable
{
    private readonly string _db = Path.Combine(Path.GetTempPath(), "lonee-" + Guid.NewGuid().ToString("N") + ".sqlite");
    private readonly PredictionEngine _e;

    public SoundKeyLoneETests()
    {
        using (var con = new SqliteConnection($"Data Source={_db}"))
        {
            con.Open();
            using var cmd = con.CreateCommand();
            cmd.CommandText =
                "CREATE TABLE words (ortho TEXT, phon TEXT, freq REAL);" +
                "INSERT INTO words VALUES ('je','Z°',26000),('jeu','Z2',200),('jeux','Z2',90),('geai','ZE',3),('ja','Za',2),('joue','Zu',80)," +
                "('que','k°',12000),('queue','k2',60),('ce','s2',9000),('se','s°',8000),('ces','se',3000),('ses','se',3000)," +
                "('ceux','s2',900),('le','l°',18000),('les','le',20000),('lait','lE',80),('me','m°',4000),('mes','me',2000)," +
                "('mme','madam',40),('de','d°',30000),('des','de',15000),('deux','d2',2000),('dé','de',20),('pomme','pOm',60)," +
                "('petit','p°ti',900),('peu','p2',3000),('gens','Z@',600),('re','R2',2),('il','il',12000);" +
                "CREATE TABLE bigrams (prev TEXT, word TEXT, c INTEGER);" +
                "INSERT INTO bigrams VALUES ('il','se',90),('je','me',50);";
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

    private string[] Below(string typed, string? ctx = null) =>
        _e.PredictSameSoundOnly(typed, ctx?.Split(' '), 12, sentenceStart: ctx is null).Select(s => s.Word).ToArray();

    // ---- the keys

    [Theory]
    [InlineData("je", "je")] [InlineData("ge", "je")] [InlineData("le", "le")] [InlineData("les", "le")] [InlineData("ce", "se")]
    [InlineData("que", "ke")] [InlineData("pomme", "pom")] [InlineData("petite", "petit")] [InlineData("parle", "parl")]
    [InlineData("parlent", "parlAt")] [InlineData("vie", "vi")] [InlineData("rue", "ru")] [InlineData("gue", "gu")] [InlineData("e", "e")]
    [InlineData("jes", "je")] [InlineData("geu", "je")] [InlineData("ble", "ble")] [InlineData("table", "tabl")]
    public void Finished_Fold_Keeps_A_Lone_Final_E(string word, string key) => Assert.Equal(key, PhoneticKey.Fold(word, loneEMute: false));

    /// <summary>The default keys stay the 0.12 ones: the index, Predict and the glued forms read them.</summary>
    [Theory]
    [InlineData("je", "j")] [InlineData("les", "l")] [InlineData("que", "k")] [InlineData("pomme", "pom")] [InlineData("geu", "je")]
    public void Default_Fold_Is_The_012_Key(string word, string key)
    {
        Assert.Equal(key, PhoneticKey.Fold(word));
        Assert.Equal(PhoneticKey.Fold(word, loneEMute: true), PhoneticKey.Fold(word));
    }

    [Theory]
    [InlineData("Z°", "je")] [InlineData("k°", "ke")] [InlineData("l°", "le")] [InlineData("p°tit", "petit")] [InlineData("pOm", "pom")]
    [InlineData("tabl°", "tabl")] [InlineData("s2", "se")]
    public void Finished_Lexique_Key_Keeps_A_Lone_Final_Schwa(string sampa, string key) =>
        Assert.Equal(key, PhoneticKey.FromLexiquePhon(sampa, loneEMute: false));

    [Theory]
    [InlineData("Z°", "j")] [InlineData("l°", "l")] [InlineData("pOm", "pom")]
    public void Default_Lexique_Key_Is_The_012_Key(string sampa, string key) => Assert.Equal(key, PhoneticKey.FromLexiquePhon(sampa));

    [Theory]
    [InlineData("ce", "s2", "s°")] [InlineData("re", "R2", "R°")] [InlineData("ceux", "s2", "s2")] [InlineData("deux", "d2", "d2")]
    [InlineData("queue", "k2", "k2")] [InlineData("e", "2", "2")] [InlineData("que", "k°", "k°")] [InlineData("jeu", "Z2", "Z2")]
    [InlineData("le", "l°", "l°")] [InlineData("sœur", "s9R", "s9R")]
    public void SchoolPhon_Reads_Ce_And_Re_With_A_Schwa(string ortho, string sampa, string read) =>
        Assert.Equal(read, PhoneticKey.SchoolPhon(ortho, sampa));

    [Theory]
    [InlineData("ge", PhoneticKey.VSchwa)] [InlineData("Ge", PhoneticKey.VSchwa)] [InlineData("ke", PhoneticKey.VSchwa)]
    [InlineData("jes", PhoneticKey.VEh)] [InlineData("les", PhoneticKey.VEh)] [InlineData("geu", PhoneticKey.VOe)]
    [InlineData("peu", PhoneticKey.VOe)] [InlineData("jé", PhoneticKey.VE)] [InlineData("jè", PhoneticKey.VEh)]
    public void FinishedKey_Narrows_The_Lone_E(string typed, int nibble)
    {
        var k = PhoneticKey.FinishedKey(typed);
        Assert.Equal((ulong)nibble, k.Vowels & 0xF);
        Assert.Equal(PhoneticKey.Fold(typed, loneEMute: false), k.Key);   // the coarse key is the finished fold
    }

    [Theory]
    [InlineData("pomme")] [InlineData("maison")] [InlineData("petit")] [InlineData("e")] [InlineData("fè")]
    public void FinishedKey_Is_The_Default_Key_Without_A_Lone_E(string typed) =>
        Assert.Equal(PhoneticKey.FoldKey(typed), PhoneticKey.FinishedKey(typed));

    [Theory]
    [InlineData("je", true)] [InlineData("ke", true)] [InlineData("ble", true)] [InlineData("e", false)] [InlineData("pom", false)]
    [InlineData("tue", false)] [InlineData("Ae", false)] [InlineData("", false)]
    public void EndsInLoneE(string key, bool lone) => Assert.Equal(lone, PhoneticKey.EndsInLoneE(key));

    // ---- the engine (an invented lexicon)

    [Fact]
    public void The_Side_Index_Holds_The_Lone_E_Rows_Only()
    {
        // je que ce se ces ses le les me mes de des re; « ce », « re » with a schwa; « mme » on its 0.12 key
        Assert.Equal((13, 2, 1), _e.LoneEInfo);
    }

    [Fact]
    public void Below_N_Ge_Brings_Je_Only()
    {
        Assert.Equal(new[] { "je" }, Below("ge"));
        var geu = Below("geu");
        Assert.Contains("jeu", geu);
        Assert.DoesNotContain("je", geu);
        var ke = Below("ke");
        Assert.Contains("que", ke);
        Assert.DoesNotContain("queue", ke);
        Assert.Contains("deux", Below("deu"));
        Assert.DoesNotContain("de", Below("deu"));
    }

    [Fact]
    public void Below_N_Ce_And_Se_Share_A_Sound_Les_Is_E_Grave()
    {
        var ce = Below("ce");
        Assert.Contains("ce", ce); Assert.Contains("se", ce);
        Assert.DoesNotContain("ceux", ce); Assert.DoesNotContain("ces", ce);
        var se = Below("se", "il");
        Assert.Contains("se", se); Assert.Contains("ce", se);
        Assert.Equal(new[] { "le" }, Below("le"));   // not les, lait (è)
        var les = Below("les");
        Assert.Contains("les", les); Assert.DoesNotContain("le", les);
        var de = Below("de");
        Assert.Contains("de", de);
        foreach (var w in new[] { "des", "deux", "dé" }) Assert.DoesNotContain(w, de);
        Assert.DoesNotContain("mme", Below("me"));
        Assert.DoesNotContain("mes", Below("me"));
    }

    [Fact]
    public void Check_Ge_Sounds_Like_Je()
    {
        var c = _e.Check("ge");
        Assert.Equal(SpellingStatus.SoundsLike, c.Status);
        Assert.Contains("je", c.Candidates);
        Assert.DoesNotContain("jeu", c.Candidates);
        var k = _e.Check("ke");
        Assert.Equal(SpellingStatus.SoundsLike, k.Status);
        Assert.Contains("que", k.Candidates);
        Assert.DoesNotContain("queue", k.Candidates);
        Assert.Contains("jeu", _e.Check("geu").Candidates);
        Assert.DoesNotContain("je", _e.Check("geu").Candidates);
    }

    /// <summary>The normal prediction keeps the 0.12 keys (the whole rule there cost keystrokes, measured 2026-12-17); 0.13.0
    /// (D43): the same-sound block it puts first reads the letters as a finished word, as below N (« ge » → je).</summary>
    [Fact]
    public void Predict_Keeps_The_012_Keys()
    {
        var keep = _e.SameSoundMode;
        try
        {
            _e.SameSoundMode = SameSoundPlacement.AfterFirst;   // « Mots de même son en premier » off
            Assert.DoesNotContain("je", _e.Predict("ge", null, 8, sentenceStart: true).Select(s => s.Word));
            _e.SameSoundMode = SameSoundPlacement.First;
            Assert.Equal("je", _e.Predict("ge", null, 8, sentenceStart: true)[0].Word);
        }
        finally { _e.SameSoundMode = keep; }
        Assert.Empty(_e.VowelSelfMismatches());
    }
}

/// <summary>0.13.0 (plan lone-final-e, limited variant): the real databases — the below-N and ≈ cases of the plan, the bar
/// as in 0.12, and the digest of the finished-word keys of every row (the 0.12 digest: <see cref="SoundKeyVowelsTests"/>).</summary>
public class SoundKeyLoneERealTests
{
    private static readonly string Out = RealGrammarFactAttribute.Out;
    private static readonly object Gate = new();
    private static readonly Lazy<PredictionEngine> Data = new(() =>
    {
        var e = PredictionEngine.Load(Path.Combine(Out, "prediction.sqlite"));
        e.Grammar = GrammarLexicon.Load(Path.Combine(Out, "grammar.sqlite"), e);
        if (!e.Excluded.IsEmpty) e.Excluded = e.Excluded.WithGrammar(Path.Combine(Out, "grammar.sqlite"), e);
        return e;
    });

    private static T Real<T>(Func<PredictionEngine, T> f) { lock (Gate) return f(Data.Value); }

    private static string[] Below(PredictionEngine e, string typed, string ctx = "") =>
        e.PredictSameSoundOnly(typed, ctx.Length == 0 ? null : ctx.Split(' '), 8, ctx.Length == 0).Select(s => s.Word).ToArray();

    private static string[] Bar(PredictionEngine e, string typed, string ctx = "") =>
        e.Predict(typed, ctx.Length == 0 ? null : ctx.Split(' '), 8, ctx.Length == 0).Select(s => s.Word).ToArray();

    [RealGrammarFact]
    public void Real_Below_N_Lone_E_Cases()
    {
        Real(e =>
        {
            var ge = Below(e, "ge");
            Assert.Contains("je", ge);
            foreach (var w in new[] { "ja", "jou", "geai", "jeu" }) Assert.DoesNotContain(w, ge);
            var ke = Below(e, "ke", "je pense");
            Assert.Contains("que", ke); Assert.DoesNotContain("queue", ke);
            var ce = Below(e, "ce", "je veux");
            Assert.Contains("ce", ce); Assert.Contains("se", ce);
            Assert.DoesNotContain("ceux", ce); Assert.DoesNotContain("c'est", ce);
            var se = Below(e, "se", "il");
            Assert.Contains("se", se); Assert.Contains("ce", se);
            var le = Below(e, "le", "je prends");
            Assert.Contains("le", le); Assert.DoesNotContain("les", le); Assert.DoesNotContain("lait", le);
            var me = Below(e, "me", "il");
            Assert.Contains("me", me); Assert.DoesNotContain("mes", me);
            var de = Below(e, "de", "un verre");
            Assert.Contains("de", de);
            foreach (var w in new[] { "des", "deux", "dé" }) Assert.DoesNotContain(w, de);
            Assert.Contains("je", Below(e, "je"));
            var geu = Below(e, "geu", "un");
            Assert.Contains("jeu", geu); Assert.DoesNotContain("je", geu);
            return 0;
        });
    }

    [RealGrammarFact]
    public void Real_Bar_As_In_012_And_Check()
    {
        Real(e =>
        {
            Assert.Contains("c'est", Bar(e, "ce"));          // the glued forms as before (owner Q5)
            Assert.DoesNotContain("t'es", Bar(e, "te"));
            Assert.DoesNotContain("Mme", Bar(e, "me"));
            var ge = e.Check("ge");
            Assert.Equal(SpellingStatus.SoundsLike, ge.Status);
            Assert.Equal("je", ge.Candidates[0]);
            var ke = e.Check("ke");
            Assert.Equal(SpellingStatus.SoundsLike, ke.Status);
            Assert.Contains("que", ke.Candidates);
            // « mme »: Lexique does not sound its e — typed, it keeps its 0.12 key (never ≈ me)
            Assert.DoesNotContain("me", e.Check("Mme").Candidates);
            return 0;
        });
    }

    [RealGrammarFact]
    public void Real_Every_Lone_E_Word_Is_In_Its_Own_Bar()
    {
        Real(e =>
        {
            Assert.Empty(e.VowelSelfMismatches());
            foreach (var w in new[] { "je", "le", "de", "que", "ce", "se", "me", "te", "ne" })
            {
                Assert.Contains(w, Bar(e, w, "il dit"));
                Assert.Contains(w, Below(e, w, "il dit"));
                Assert.Equal(SpellingStatus.Known, e.Check(w).Status);
            }
            return 0;
        });
    }

    /// <summary>0.13.0: the finished-word keys of every row (a change of the key rules must update this digest on purpose).</summary>
    [RealGrammarFact]
    public void Real_Finished_Keys_Are_The_0130_Keys()
    {
        var d = Digest(o => PhoneticKey.Fold(o, loneEMute: false),
                       (p, o) => PhoneticKey.FromLexiquePhonKey(PhoneticKey.SchoolPhon(o, p), o, loneEMute: false).Key);
        Assert.True(d == KeyDigest0130, "the finished-word keys' digest is now " + d);
    }

    internal const string KeyDigest0130 = "7435604317F861224DAE67D2F89DDB5F71B202853EF8FF646061AA5E23870246";

    private static string Digest(Func<string, string> fold, Func<string, string, string> lex)
    {
        using var con = new SqliteConnection($"Data Source={Path.Combine(Out, "prediction.sqlite")};Mode=ReadOnly;Pooling=False");
        con.Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = "SELECT ortho, phon FROM words";
        using var r = cmd.ExecuteReader();
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        while (r.Read())
        {
            var o = r.GetString(0);
            var p = r.IsDBNull(1) ? "" : r.GetString(1);
            sha.AppendData(Encoding.UTF8.GetBytes(o + "\t" + fold(o) + "\t" + lex(p, o) + "\n"));
        }
        return Convert.ToHexString(sha.GetHashAndReset());
    }
}
