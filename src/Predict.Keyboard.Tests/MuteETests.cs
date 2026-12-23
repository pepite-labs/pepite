using System;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;
using Predict.Core;
using Xunit;

namespace Predict.Keyboard.Tests;

/// <summary>0.13.0 (plan forgotten-mute-e, D46; owner Q1–Q7 2026-12-22, « "fam" ne donne pas "femme" »): the letters with a
/// forgotten mute e (« fam » → « fame », femme's key) are looked up in the same-sound block, the below-N bar, the arrows and
/// the ≈ list, after the exact words. A fixture database for the rules; the owner's examples on the real built databases are
/// in <see cref="SoundFirstTests"/> (<c>Real_MuteE_*</c>, its engine: one real engine less in the test process).</summary>
public class MuteETests : IDisposable
{
    private readonly string _db = Path.Combine(Path.GetTempPath(), "mutee-" + Guid.NewGuid().ToString("N") + ".sqlite");
    private readonly PredictionEngine _e;

    public MuteETests()
    {
        using (var con = new SqliteConnection($"Data Source={_db}"))
        {
            con.Open();
            using var cmd = con.CreateCommand();
            cmd.CommandText =
                "CREATE TABLE words (ortho TEXT, phon TEXT, freq REAL);" +
                "INSERT INTO words VALUES ('femme','fam',1000),('femmes','fam',300),('fend','f@',5),('fan','f@',10),('fans','f@',4)," +
                "('famille','famij',600),('comme','kOm',5000),('homme','Om',1500),('on','§',8000),('ont','§',3000),('quand','k@',2000)," +
                "('canne','kan',10),('pomme','pOm',60),('lune','lyn',80),('une','yn',20000),('un','1',25000),('en','@',30000)," +
                "('haine','En',50),('conne','kOn',5),('cône','kon',5),('scène','sEn',200),('sans','s@',3000),('copine','kopin',50)," +
                "('copain','kop5',80),('crise','kRiz',100),('cri','kRi',50),('le','l°',18000),('la','la',15000),('l''','l',9000);" +
                "CREATE TABLE bigrams (prev TEXT, word TEXT, c INTEGER);" +
                "INSERT INTO bigrams VALUES ('une','femme',300),('le','fend',2);" +
                "CREATE TABLE trigrams (p2 TEXT, p1 TEXT, word TEXT, c INTEGER);";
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

    private static string[]? Ctx(string ctx) => ctx.Length == 0 ? null : ctx.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    private static string[] Bar(PredictionEngine e, string typed, string ctx = "", int k = 8) =>
        e.Predict(typed, Ctx(ctx), k, sentenceStart: ctx.Length == 0).Select(s => s.Word).ToArray();

    private static string[] Below(PredictionEngine e, string typed, string ctx = "") =>
        e.PredictSameSoundOnly(typed, Ctx(ctx), 8, sentenceStart: ctx.Length == 0).Select(s => s.Word).ToArray();

    private static int At(string[] bar, string w) => Array.IndexOf(bar, w);

    private static T With<T>(PredictionEngine e, bool on, Func<T> f)
    {
        var keep = e.ForgottenMuteE;
        try { e.ForgottenMuteE = on; return f(); }
        finally { e.ForgottenMuteE = keep; }
    }

    // ---- the spellings (pure)

    [Theory]
    [InlineData("fam", "fame")]
    [InlineData("kom", "kome")]
    [InlineData("om", "ome")]
    [InlineData("lun", "lune")]
    [InlineData("fams", "famse|fames")]
    [InlineData("kris", "krise")]
    [InlineData("jos", "jose")]
    [InlineData("kiss", "kisse")]
    [InlineData("plag", "plage")]
    [InlineData("FAM", "FAME")]
    [InlineData("j", "")]
    [InlineData("je", "")]
    [InlineData("fé", "")]
    [InlineData("ss", "")]
    [InlineData("l'", "")]
    [InlineData("peut-", "")]
    [InlineData("", "")]
    public void MuteEForms_Lists_The_Forgotten_E(string typed, string expected)
    {
        var want = expected.Length == 0 ? Array.Empty<string>() : expected.Split('|');
        Assert.Equal(want, PhoneticKey.MuteEForms(typed));
    }

    [Fact]
    public void Defaults_Are_On_With_The_Planned_Weights()
    {
        Assert.True(_e.ForgottenMuteE);
        Assert.Equal(1.0, _e.WTolerantMuteE);
        Assert.Equal(2, _e.MuteECheckSlots);
    }

    // ---- the block, below N, the arrows (fixture)

    [Fact]
    public void Fam_Gives_Femme_Green_Before_Fend()
    {
        var b = Bar(_e, "fam");
        Assert.True(At(b, "femme") >= 0 && At(b, "femme") < At(b, "fend"), string.Join(", ", b));
        Assert.Equal(MatchKind.Phonetic, _e.Predict("fam", null, 8, true).First(s => s.Word == "femme").Kind);
        Assert.Equal("femme", Bar(_e, "fam", "une")[0]);
    }

    [Fact]
    public void The_Exact_Words_Stay_Ahead_At_An_Equal_Frequency()
    {
        // a rare forgotten-e word never passes a frequent exact one (− WTolerantMuteE)
        var b = Bar(_e, "kan");
        Assert.True(At(b, "quand") >= 0 && At(b, "quand") < At(b, "canne"), string.Join(", ", b));
    }

    [Fact]
    public void Kom_Om_Kopin_Kris_Find_Their_Word()
    {
        Assert.Contains("comme", Bar(_e, "kom").Take(3));
        Assert.Contains("homme", Bar(_e, "om").Take(3));
        Assert.Contains("copine", Bar(_e, "kopin").Take(3));
        Assert.Contains("crise", Bar(_e, "kris").Take(3));
    }

    [Fact]
    public void Below_N_The_Bar_Has_The_Forgotten_E_Words_And_The_Prefix_Words()
    {
        Assert.Contains("femme", Below(_e, "fam"));
        Assert.Contains("homme", Below(_e, "om"));
        // owner Q5: a word the letters begin joins the below-N bar…
        Assert.Contains("lune", Below(_e, "lun", "une"));
        Assert.Contains("pomme", Below(_e, "pom"));
        // …and from N letters it stays a blue completion, not a block word
        var pom = _e.Predict("pom", null, 8, true);
        Assert.Equal(MatchKind.Prefix, pom.First(s => s.Word == "pomme").Kind);
    }

    [Fact]
    public void The_Arrows_Hold_The_Forgotten_E_Words_Not_On_Page_One()
    {
        var more = _e.SameSoundMore("fam", null, new[] { "fend" }, true).Select(s => s.Word).ToArray();
        Assert.Contains("femme", more);
        Assert.DoesNotContain(_e.SameSoundMore("fam", null, new[] { "femme", "fend", "fan", "fans" }, true), s => s.Word == "femme");
    }

    // ---- the ≈ list

    [Fact]
    public void Check_Keeps_The_Last_Slots_For_The_Forgotten_E_Words()
    {
        var c = _e.Check("fam");
        Assert.Equal(SpellingStatus.SoundsLike, c.Status);
        Assert.Contains("femme", c.Candidates);
        Assert.Contains("femmes", c.Candidates);
        // max 3: one exact word, then the two reserved slots
        var c3 = _e.Check("fam", 3);
        Assert.Equal(3, c3.Candidates.Count);
        Assert.Equal(new[] { "femme", "femmes" }, c3.Candidates.Skip(1).ToArray());
        Assert.Equal(2, c3.Tolerant);
        Assert.Contains("femmes", _e.Check("fams").Candidates);
        Assert.Contains("homme", _e.Check("om").Candidates);
    }

    [Fact]
    public void Check_Without_Forgotten_E_Words_Keeps_Every_Slot()
    {
        var on = _e.Check("fen");
        var off = With(_e, false, () => _e.Check("fen"));
        Assert.Equal(off.Candidates, on.Candidates);
    }

    // ---- exclusions

    [Fact]
    public void Excluded_And_Never_Words_Are_Not_Offered()
    {
        var keep = _e.Excluded;
        var path = Path.Combine(Path.GetTempPath(), "mutee-excl-" + Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            Assert.Contains("cône", Bar(_e, "kon"));
            static string B64(string w) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(w));
            File.WriteAllText(path, ExcludedWords.Header + "\n" + B64("zorblat") + "\n" + ExcludedWords.SameSoundMark + "\n" + B64("conne") + "\n");
            _e.Excluded = ExcludedWords.FromFile(path, _e);
            Assert.DoesNotContain("conne", Bar(_e, "kon", "", 11));
            Assert.DoesNotContain("conne", Below(_e, "kon"));
            Assert.DoesNotContain("conne", _e.SameSoundMore("kon", null, Array.Empty<string>(), true).Select(x => x.Word));
            Assert.DoesNotContain("conne", _e.Check("kon").Candidates);
            Assert.Contains("cône", _e.Check("kon").Candidates);
            _e.Excluded = keep.WithExtra(new[] { "cône" }, _e);
            Assert.DoesNotContain("cône", Bar(_e, "kon", "", 11));
            Assert.DoesNotContain("cône", _e.Check("kon").Candidates);
            Assert.Equal(0, _e.ExcludedLate);
        }
        finally { _e.Excluded = keep; try { File.Delete(path); } catch (IOException) { } }
    }

    // ---- when nothing changes

    [Fact]
    public void Switch_Off_Gives_The_Bars_Without_The_Variant()
    {
        var off = With(_e, false, () => Bar(_e, "fam"));
        Assert.DoesNotContain("femme", off);
        Assert.DoesNotContain("femme", With(_e, false, () => Below(_e, "fam")));
        Assert.DoesNotContain("femme", With(_e, false, () => _e.Check("fam").Candidates.ToArray()));
        // letters without a forgotten-e form: on = off
        foreach (var t in new[] { "au", "f", "fen", "comm", "j", "cri" })
            Assert.Equal(With(_e, false, () => Bar(_e, t)), Bar(_e, t));
    }

    [Fact]
    public void Same_Sound_Block_Off_Changes_Nothing()
    {
        var keep = _e.SameSoundMode;
        try
        {
            _e.SameSoundMode = SameSoundPlacement.AfterFirst;
            foreach (var t in new[] { "fam", "kom", "om", "kopin", "kris" })
            {
                Assert.Equal(With(_e, false, () => Bar(_e, t)), Bar(_e, t));
                Assert.Equal(With(_e, false, () => Below(_e, t)), Below(_e, t));
                Assert.Equal(With(_e, false, () => _e.Check(t).Candidates.ToArray()), _e.Check(t).Candidates.ToArray());
            }
        }
        finally { _e.SameSoundMode = keep; }
    }

    [Fact]
    public void A_Capital_Inside_A_Sentence_Gets_No_Variant()
    {
        Assert.DoesNotContain(_e.Predict("Fam", new[] { "une" }, 8, sentenceStart: false), s => s.Word.Equals("femme", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(_e.PredictSameSoundOnly("Fam", new[] { "une" }, 8, sentenceStart: false), s => s.Word.Equals("femme", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void After_A_Hyphen_Or_An_Apostrophe_Nothing()
    {
        Assert.DoesNotContain(_e.PredictAfterHyphen("grand", "fam", null, 8, false, false), s => s.Word == "femme");
        Assert.Empty(PhoneticKey.MuteEForms("l'"));
        Assert.Empty(PhoneticKey.MuteEForms("fam-"));
    }

    [Fact]
    public void A_Typed_Word_Gets_No_Variant()
    {
        // « en » is a word (owner Q3): no « ene » → haine
        Assert.DoesNotContain("haine", Bar(_e, "en", "", 11));
        Assert.DoesNotContain("haine", Below(_e, "en"));
        Assert.Equal(SpellingStatus.Known, _e.Check("en").Status);
        Assert.DoesNotContain("homme", Bar(_e, "on", "", 11));
    }

    [Fact]
    public void The_Counters_Count_The_Queries()
    {
        var (a0, s0) = _e.MuteECount;
        Bar(_e, "fam");
        var (a1, s1) = _e.MuteECount;
        Assert.Equal(a0 + 1, a1);
        Assert.Equal(s0 + 1, s1);
        Bar(_e, "au");
        Assert.Equal(a1, _e.MuteECount.Asked);
    }
}
