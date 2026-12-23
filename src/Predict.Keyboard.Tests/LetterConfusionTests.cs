using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Predict.Core;
using Xunit;

namespace Predict.Keyboard.Tests;

/// <summary>
/// 0.13.0 (plan gj-letter, D44; owner Q1–Q5, 2026-12-17): « g / j (lettre) » — a pupil who writes a hard g for the j sound
/// (« gardin », « gupe », « déga ») gets the j- word too: in the bar (green, after the exact words), the ≈ list (second
/// tier), the personal words, and (owner Q3) the below-N list, the same-sound block and the arrows. Unticked, or letters
/// without an eligible g, nothing changes.
/// </summary>
public class LetterConfusionTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gjletter-" + Guid.NewGuid().ToString("N"));
    private readonly string _db;
    private readonly PredictionEngine _e;
    private static readonly SoundPairs Off = SoundPairs.ChJ | SoundPairs.EE;
    private static readonly SoundPairs On = SoundPairs.ChJ | SoundPairs.EE | SoundPairs.GJ;

    public LetterConfusionTests()
    {
        Directory.CreateDirectory(_dir);
        _db = Path.Combine(_dir, "p.sqlite");
        using (var con = new SqliteConnection($"Data Source={_db}"))
        {
            con.Open();
            using var cmd = con.CreateCommand();
            cmd.CommandText =
                "CREATE TABLE words (ortho TEXT, phon TEXT, freq REAL);" +
                "INSERT INTO words VALUES ('jupe','Zyp',60),('jupes','Zyp',10),('jupon','Zyp§',10),('jardin','ZaRd5',100)," +
                "('jardins','ZaRd5',40),('jambe','Z@b',60),('je','Z°',26000),('jour','ZuR',900),('jus','Zy',50),('déjà','deZa',800)," +
                "('garçon','gaRs§',200),('gâteau','gato',80),('gare','gaR',100),('gens','Z@',900),('grand','gR@',1500)," +
                "('guerre','gER',500),('gros','gRo',600),('gars','ga',300),('jas','Za',3000),('gardien','gaRdj5',50)," +
                "('joue','Zu',80),('jouer','Zwe',200),('jaune','Zon',100),('goût','gu',120),('jorbal','ZoRbal',50)," +
                "('la','la',15000),('le','l°',18000),('il','il',12000),('une','yn',9000),('mon','m§',900),('dans','d@',5000);" +
                "CREATE TABLE bigrams (prev TEXT, word TEXT, c INTEGER);" +
                "INSERT INTO bigrams VALUES ('mon','jardin',40),('une','jupe',30),('la','jambe',20),('le','goût',10);";
            cmd.ExecuteNonQuery();
        }
        SqliteConnection.ClearAllPools();
        _e = PredictionEngine.Load(_db);
        _e.Tolerance = On;
    }

    public void Dispose()
    {
        _e.Dispose();
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private Suggestion[] Bar(string typed, string? ctx = null, int k = 8, bool start = false) =>
        _e.Predict(typed, ctx is null ? null : ctx.Split(' '), k, sentenceStart: start || ctx is null).ToArray();

    private string[] Words(string typed, string? ctx = null, int k = 8) => Bar(typed, ctx, k).Select(s => s.Word).ToArray();

    // ---- SoundPairsInfo.GjVariants

    [Theory]
    [InlineData("g", "j")]
    [InlineData("ga", "ja")]
    [InlineData("gup", "jup")]
    [InlineData("gu", "ju")]
    [InlineData("gue", "")]           // « gu » + vowel: the u hardens the g (guerre)
    [InlineData("gui", "")]           // guide
    [InlineData("gn", "")]            // gn, gr, gl: no j sound meant
    [InlineData("gr", "")]
    [InlineData("ge", "")]            // a soft g is already /ʒ/ in the key
    [InlineData("gardin", "jardin")]
    [InlineData("déga", "déja")]
    [InlineData("aug", "auj")]
    [InlineData("garage", "jarage")]  // the second g is soft
    [InlineData("gg", "")]            // a g after a g, and a g before a g
    [InlineData("", "")]
    [InlineData("Gardin", "jardin")]  // lower-cased
    [InlineData("gâteau", "jâteau")]
    [InlineData("gôle", "jôle")]
    [InlineData("gûr", "jûr")]
    public void GjVariants_Table(string typed, string expected)
    {
        var v = SoundPairsInfo.GjVariants(typed);
        Assert.Equal(expected.Length == 0 ? Array.Empty<string>() : new[] { expected }, v);
    }

    [Fact]
    public void GjVariants_Singles_Then_Pairs_Never_The_Input_At_Most_Six()
    {
        Assert.Equal(new[] { "jag", "gaj", "jaj" }, SoundPairsInfo.GjVariants("gag"));
        var v = SoundPairsInfo.GjVariants("gagogug");   // four eligible g: only the first three count
        Assert.Equal(6, v.Count);
        Assert.All(v, x => Assert.EndsWith("g", x));
        Assert.DoesNotContain("gagogug", v);
        Assert.Equal(v.Count, v.Distinct().Count());
        Assert.Equal(3, SoundPairsInfo.GjVariants("gagogug", maxSwaps: 1).Count);
    }

    [Fact]
    public void Gj_Is_A_Letter_Pair_Outside_All_Voicing_And_Vowels()
    {
        Assert.Equal(SoundPairs.None, SoundPairsInfo.All & SoundPairs.GJ);
        Assert.Equal(SoundPairs.GJ, SoundPairsInfo.Letters);
        Assert.Equal(SoundPairs.GJ, SoundPairsInfo.Parse("gj"));
        Assert.Equal(SoundPairsInfo.All | SoundPairs.GJ, SoundPairsInfo.Parse("all8"));
        Assert.Equal("chj, ee, gj", SoundPairsInfo.Describe(On));
        Assert.Empty(PhoneticKey.Variants("gup", SoundPairs.GJ));   // never a key-symbol swap
    }

    // ---- Predict

    [Fact]
    public void Gup_Brings_Jupe_In_The_Bar_Only_When_Ticked()
    {
        Assert.Contains("jupe", Words("gup", "elle porte une"));
        _e.Tolerance = Off;
        Assert.DoesNotContain("jupe", Words("gup", "elle porte une"));
    }

    [Fact]
    public void Gardin_Gives_Jardin_First_And_Green()
    {
        var b = Bar("gardin", "mon");
        Assert.Equal("jardin", b[0].Word);
        Assert.Equal(MatchKind.Phonetic, b[0].Kind);
    }

    [Fact]
    public void One_Letter_G_Brings_J_Words_And_Keeps_G_Words()
    {
        var w = Words("g", "il", 8);
        Assert.Contains(w, x => x.StartsWith('j'));
        Assert.Contains(w, x => x.StartsWith('g'));
        Assert.Contains("déjà", Words("déga", "il est"));
    }

    [Fact]
    public void Garcon_And_Gateau_Stay_First_Typed_In_Full()
    {
        Assert.Equal("garçon", Words("garçon", "un")[0]);
        Assert.Equal("gâteau", Words("gâteau", "un")[0]);
        Assert.Equal("garçon", Words("garçon")[0]);
    }

    [Fact]
    public void A_Capital_Inside_A_Sentence_Gets_No_Variant()
    {
        var w = _e.Predict("Gup", new[] { "elle", "porte", "une" }, 8, sentenceStart: false).Select(s => s.Word).ToArray();
        Assert.DoesNotContain("jupe", w);
    }

    [Fact]
    public void Predict_K_Stays_A_Prefix_Of_Predict_N()
    {
        foreach (var (t, c) in new[] { ("g", "il"), ("gup", "une"), ("gardin", "mon"), ("gou", "le"), ("déga", "il") })
        {
            var all = Words(t, c, 8);
            for (int k = 1; k < 8; k++) Assert.Equal(all.Take(k), Words(t, c, k));
        }
    }

    [Fact]
    public void Letters_Without_An_Eligible_G_Are_Unchanged()
    {
        foreach (var (t, c) in new[] { ("gr", "il"), ("guer", "la"), ("ge", "je"), ("jar", "mon"), ("mai", "la") })
        {
            var on = Bar(t, c);
            _e.Tolerance = Off;
            var off = Bar(t, c);
            _e.Tolerance = On;
            Assert.Equal(off, on);
            Assert.Equal(_e.PredictSameSoundOnly(t, c.Split(' '), 8).ToArray(), Below(t, c, Off));
        }
    }

    private Suggestion[] Below(string t, string c, SoundPairs pairs)
    {
        var keep = _e.Tolerance;
        _e.Tolerance = pairs;
        try { return _e.PredictSameSoundOnly(t, c.Length == 0 ? null : c.Split(' '), 8).ToArray(); }
        finally { _e.Tolerance = keep; }
    }

    // ---- personal words

    [Fact]
    public void A_Personal_Jonglerie_Is_Reached_By_Gongl()
    {
        var keep = _e.User;
        try
        {
            _e.User = UserLexicon.Build(new[] { new UserWord("jonglerie") });
            Assert.Contains("jonglerie", Words("gongl", "la"));
            _e.Tolerance = Off;
            Assert.DoesNotContain("jonglerie", Words("gongl", "la"));
        }
        finally { _e.User = keep; }
    }

    // ---- Check (the ≈ list)

    [Fact]
    public void Gambe_Sounds_Like_Jambe_In_The_Second_Tier()
    {
        var c = _e.Check("gambe");
        Assert.Equal(SpellingStatus.SoundsLike, c.Status);
        Assert.Contains("jambe", c.Candidates);
        Assert.True(c.Tolerant >= 1);
        Assert.Contains("jambe", c.Candidates.Skip(c.Candidates.Count - c.Tolerant));
        Assert.Contains("jupe", _e.Check("gupe").Candidates);
        Assert.Contains("jardin", _e.Check("gardin").Candidates);
        Assert.Equal(SpellingStatus.Known, _e.Check("gare").Status);      // a known word never gets a ≈
        Assert.Equal(SpellingStatus.Known, _e.Check("garçon").Status);
        _e.Tolerance = Off;
        Assert.DoesNotContain("jambe", _e.Check("gambe").Candidates);
    }

    // ---- exclusions

    [Fact]
    public void An_Excluded_J_Word_Is_Never_Offered()
    {
        Assert.Contains("jorbal", Words("gorb", "le"));
        Assert.Contains("jorbal", _e.Check("gorbal").Candidates);
        var path = Path.Combine(_dir, "x.txt");
        var sb = new StringBuilder(ExcludedWords.Header + "\n#categories R 1 H 0 S 0 D 0 X 0 V 0 I 0 G 0\n");
        sb.Append(Convert.ToBase64String(Encoding.UTF8.GetBytes("jorbal"))).Append('\n');
        File.WriteAllText(path, sb.ToString(), Encoding.ASCII);
        _e.Excluded = ExcludedWords.FromFile(path, _e);
        try
        {
            long late = _e.ExcludedLate;
            Assert.DoesNotContain("jorbal", Words("gorb", "le"));
            Assert.DoesNotContain("jorbal", Words("gorbal", "le"));
            Assert.DoesNotContain("jorbal", _e.Check("gorbal").Candidates);
            Assert.DoesNotContain("jorbal", _e.SameSoundMore("gorbal", null, Array.Empty<string>(), true).Select(s => s.Word));
            Assert.Equal(late, _e.ExcludedLate);   // filtered at the source, not by the safety net
        }
        finally { _e.Excluded = ExcludedWords.Empty; }
    }

    // ---- the same-sound lists (owner Q3)

    [Fact]
    public void Below_N_Gu_Gives_Jus_When_Ticked_Only()
    {
        Assert.Contains("jus", Below("gu", "un", On).Select(s => s.Word));
        Assert.Empty(Below("gu", "un", Off));
    }

    [Fact]
    public void Below_N_The_J_Words_Come_After_The_Exact_Ones()
    {
        // « ga » sounds like gars; « ja » like jas (ten times more frequent here, but a tolerant entry: after gars)
        var on = Below("ga", "le", On).Select(s => s.Word).ToArray();
        Assert.Equal("gars", on[0]);
        Assert.Contains("jas", on);
        var off = Below("ga", "le", Off).Select(s => s.Word).ToArray();
        Assert.DoesNotContain("jas", off);
        Assert.Equal(off, on.Where(w => w != "jas"));
    }

    [Fact]
    public void Lone_E_Ge_Still_Gives_Je()
    {
        Assert.Equal(Below("ge", "", Off), Below("ge", "", On));
        Assert.Contains("je", Below("ge", "", On).Select(s => s.Word));
    }

    [Fact]
    public void The_Block_And_The_Arrows_Take_The_J_Words_When_Ticked()
    {
        // « gou » sounds like goût; ticked, its variant « jou » sounds like joue: after it in the block, on the arrows
        var on = Words("gou", "le", 8);
        Assert.Equal("goût", on[0]);
        Assert.Contains("joue", on);
        var more = _e.SameSoundMore("gou", new[] { "le" }, new[] { "goût" }, false).Select(s => s.Word).ToArray();
        Assert.Contains("joue", more);
        _e.Tolerance = Off;
        Assert.DoesNotContain("joue", Words("gou", "le", 8));
        Assert.DoesNotContain("joue", _e.SameSoundMore("gou", new[] { "le" }, new[] { "goût" }, false).Select(s => s.Word));
    }

    // ---- the curated cases

    [Fact]
    public void Every_Gj_Case_Is_One_Letter_Variant_Away()
    {
        var path = Path.Combine(RepoSrc(), "Predict.Eval", "dys-sound", "dys-sound-cases.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        int n = 0;
        foreach (var c in doc.RootElement.EnumerateArray())
        {
            var cat = c.GetProperty("category").GetString()!;
            if (cat is not ("gj-full" or "gj-p3" or "gj-p4")) continue;
            var typed = c.GetProperty("typed").GetString()!;
            var intended = c.GetProperty("intended").GetString()!;
            var vs = SoundPairsInfo.GjVariants(typed).Select(PhoneticKey.StripLower).ToArray();
            var want = PhoneticKey.StripLower(intended);
            Assert.True(cat == "gj-full" ? vs.Contains(want) : vs.Any(v => want.StartsWith(v, StringComparison.Ordinal)),
                        $"{cat}: {typed} → {intended}: {string.Join(", ", vs)}");
            n++;
        }
        Assert.True(n >= 40, "gj cases: " + n);
    }

    private static string RepoSrc()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (Directory.Exists(Path.Combine(d.FullName, "Predict.Eval", "dys-sound"))) return d.FullName;
        throw new DirectoryNotFoundException("src\\Predict.Eval\\dys-sound not found above " + AppContext.BaseDirectory);
    }
}
