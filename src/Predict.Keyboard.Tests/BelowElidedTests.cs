using System;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Data.Sqlite;
using Predict.Core;
using Predict.Keyboard;
using Xunit;

namespace Predict.Keyboard.Tests;

/// <summary>0.13.0 (plan below-n-elided, owner Q1–Q5): below « Proposer des mots après N lettres » the elided forms whose
/// whole sound is the letters' join the same-sound words — « cè » → c'est, s'est; « tè » → t'es; « té » → t'es only with
/// é / è; « ce » never c'est (Q1); l'est and m'est (Q3); at most 3 (Q4). A fixture database for the rules (the bare forms'
/// successors are its bigrams), the real built databases for the owner's examples.</summary>
public class BelowElidedTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "belowelided-" + Guid.NewGuid().ToString("N"));
    private readonly string _db;
    private readonly PredictionEngine _e;

    public BelowElidedTests()
    {
        Directory.CreateDirectory(_dir);
        _db = Path.Combine(_dir, "p.sqlite");
        using (var con = new SqliteConnection($"Data Source={_db}"))
        {
            con.Open();
            using var cmd = con.CreateCommand();
            cmd.CommandText =
                "CREATE TABLE words (ortho TEXT, phon TEXT, freq REAL);" +
                "INSERT INTO words VALUES ('est','E',8000),('es','E',300),('ai','e',2000),('a','a',6000),('à','a',19000),('eau','o',400)," +
                "('il','il',10000),('l''un','l1',500),('au','o',5000),('aux','o',1900),('ils','il',3000),('et','e',20000),('y','i',2000),('en','@',9000),('on','§',9000)," +
                "('c''','s',5000),('s''','s',3000),('t''','t',1000),('j''','Z',5000),('l''','l',9000),('d''','d',9000),('n''','n',3000)," +
                "('m''','m',2000),('qu''','k',4000)," +
                "('ce','s2',6000),('se','s°',3000),('ces','se',500),('ses','se',600),('sait','sE',300),('sa','sa',900),('ça','sa',5000)," +
                "('te','t°',2000),('tes','te',300),('thé','te',50),('lait','lE',100),('les','le',20000),('lot','lo',40)," +
                "('mais','mE',900),('mes','me',600),('ma','ma',1000),('dos','do',100),('kilo','kilo',30),('quille','kij',10);" +
                "CREATE TABLE bigrams (prev TEXT, word TEXT, c INTEGER);" +
                "INSERT INTO bigrams VALUES ('c','est',5000),('s','est',2000),('n','est',800),('qu','est',300),('l','est',300),('m','est',200)," +
                "('t','est',90),('d','est',90),('t','es',200),('t','ai',200),('j','ai',3000),('l','ai',400),('l','eau',300),('d','eau',300)," +
                "('n','a',500),('m','a',400),('s','a',100),('c','a',80),('t','il',100),('qu','il',2000),('s','il',400),('c','il',60)," +
                "('c','et',100),('s','et',60),('t','et',60),('n','y',300),('s','en',300),('qu','on',300),('qu','au',300),('qu','aux',100),('t','y',100),('qu','à',200),('l','à',100)," +
                "('il','est',900),('tu','es',300);";
            cmd.ExecuteNonQuery();
        }
        SqliteConnection.ClearAllPools();
        _e = PredictionEngine.Load(_db);
    }

    public void Dispose()
    {
        _e.Dispose();
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static string[] Below(PredictionEngine e, string typed, string ctx = "", int k = 16, bool? start = null) =>
        e.PredictSameSoundOnly(typed, ctx.Length == 0 ? null : ctx.Split(' ', StringSplitOptions.RemoveEmptyEntries), k,
                               sentenceStart: start ?? ctx.Length == 0).Select(s => s.Word).ToArray();

    private static string[] Joined(string[] bar) => bar.Where(w => Elision.IsJoined(w)).ToArray();

    // ---- the owner's examples (fixture)

    [Fact]
    public void Ce_Accent_Grave_Gives_CEst_And_SEst()
    {
        var b = Below(_e, "cè");
        Assert.Contains("c'est", b);
        Assert.Contains("s'est", b);
        Assert.Contains("ces", b);   // the words of the same sound stay
        var s = Below(_e, "sè", "il");
        Assert.Contains("s'est", s);
        Assert.Contains("c'est", s);
        Assert.Contains("n'est", Below(_e, "nè", "ce"));
        Assert.Contains("qu'est", Below(_e, "kè", "il"));
    }

    [Fact]
    public void Te_Accent_Grave_Gives_TEs_Never_TEst()
    {
        var b = Below(_e, "tè", "tu");
        Assert.Contains("t'es", b);
        Assert.DoesNotContain("t'est", b);   // A2: « est » only after c' s' n' qu' (and l' m', Q3)
        Assert.DoesNotContain("t'et", b);
    }

    [Fact]
    public void Te_Accent_Aigu_Gives_TEs_Only_With_The_EE_Pair()
    {
        var keep = _e.Tolerance;
        try
        {
            _e.Tolerance = SoundPairs.ChJ;   // é / è not ticked: exact only
            var off = Below(_e, "té", "tu");
            Assert.DoesNotContain("t'es", off);
            Assert.Contains("t'ai", off);   // « ai » after j' t' l': é by the school norm (D40 Q4)
            Assert.DoesNotContain("t'ai", Below(_e, "tè", "tu"));
            _e.Tolerance = SoundPairs.ChJ | SoundPairs.EE;
            var on = Below(_e, "té", "tu");
            Assert.Contains("t'es", on);
            Assert.True(Array.IndexOf(on, "t'ai") < Array.IndexOf(on, "t'es"), "the exact form before the tolerant one");
            _e.Tolerance = SoundPairs.ChJ;
            Assert.DoesNotContain("c'est", Below(_e, "cé"));
            Assert.DoesNotContain("c'et", Below(_e, "cé"));   // « et » never joins
        }
        finally { _e.Tolerance = keep; }
    }

    [Fact]
    public void Ce_Typed_In_Full_Never_Gives_CEst()
    {
        // Q1: « ce » / « se » are /sə/, c'est and s'est /sɛ/
        foreach (var t in new[] { "ce", "se" })
            foreach (var ctx in new[] { "", "il", "je" })
            {
                var b = Below(_e, t, ctx);
                Assert.DoesNotContain("c'est", b);
                Assert.DoesNotContain("s'est", b);
            }
    }

    [Fact]
    public void Ces_Typed_In_Full_Gives_CEst()
    {
        // a word typed in full: an elided form of its own pronunciation (by the school norm, « ces » is è)
        Assert.Contains("c'est", Below(_e, "ces"));
        Assert.Contains("s'est", Below(_e, "ses"));
    }

    [Fact]
    public void One_Letter_Words_And_Others()
    {
        Assert.Contains("j'ai", Below(_e, "jé"));
        Assert.Contains("l'eau", Below(_e, "lo", "je"));
        Assert.Contains("d'eau", Below(_e, "do", "un verre"));
        Assert.Contains("n'a", Below(_e, "na", "il"));
        Assert.Contains("m'a", Below(_e, "ma", "il"));
        Assert.Contains("qu'il", Below(_e, "kil", "je pense"));
        Assert.Contains("n'y", Below(_e, "ni", "il"));
        Assert.Contains("s'en", Below(_e, "san", "il"));
        Assert.Contains("qu'à", Below(_e, "ka", "il n'y a"));
    }

    [Fact]
    public void LEst_And_MEst_When_Exact()
    {
        // Q3: « il me l'est », « cela m'est égal »
        Assert.Contains("l'est", Below(_e, "lè", "il me"));
        Assert.Contains("m'est", Below(_e, "mè", "cela"));
    }

    [Fact]
    public void No_Nonsense_Joined_Form()
    {
        Assert.DoesNotContain("s'a", Below(_e, "sa", "il"));
        Assert.DoesNotContain("c'a", Below(_e, "ça", "il"));
        Assert.DoesNotContain("c'a", Below(_e, "sa"));
        Assert.DoesNotContain("l'à", Below(_e, "la"));
        Assert.Empty(Joined(Below(_e, "til", "a")));    // never the euphonic t of « a-t-il »
        Assert.DoesNotContain("c'il", Below(_e, "sil", "il"));
        Assert.Contains("s'il", Below(_e, "sil", "je ne sais pas"));
        foreach (var t in new[] { "sé", "té", "cé" }) Assert.DoesNotContain(t[0] + "'et", Below(_e, t, "il"));
    }

    [Fact]
    public void A_Sounded_Final_S_Is_Not_Dropped()
    {
        // « conse » folds to kO (the « s » dropped as a plural): it sounds /kɔ̃s/, never qu'on (measured: « le conse »)
        Assert.Contains("qu'on", Below(_e, "kon", "je pense"));
        foreach (var t in new[] { "conse", "konse", "conce", "konsse" }) Assert.DoesNotContain("qu'on", Below(_e, t, "le"));
        Assert.False(_e.SoundsAs("conse", "qu'on", false));
    }

    [Fact]
    public void Context_Guards()
    {
        // a capital inside a sentence asks for a name
        Assert.Empty(Joined(Below(_e, "Cè", "il dit", start: false)));
        Assert.Contains("c'est", Below(_e, "Cè", "", start: true));
        // right after an elided word (« d'o »): the word itself is asked for
        Assert.Empty(Joined(Below(_e, "lo", "d")));
        // an apostrophe or a hyphen in the letters
        Assert.Empty(Joined(Below(_e, "c'è")));
        Assert.Empty(Joined(Below(_e, "t-è")));
    }

    [Fact]
    public void Exclusions_Keep_Elided_Forms_Out()
    {
        var path = Path.Combine(_dir, "fr.txt");
        var sb = new StringBuilder(ExcludedWords.Header + "\n#categories R 1 H 0 S 0 D 0 X 2 V 0 I 0 G 0\n");
        foreach (var f in new[] { "est", "eau" }) sb.Append(Convert.ToBase64String(Encoding.UTF8.GetBytes(f))).Append('\n');
        File.WriteAllText(path, sb.ToString(), Encoding.ASCII);
        var keep = _e.Excluded;
        try
        {
            Assert.Contains("c'est", Below(_e, "cè"));
            _e.Excluded = ExcludedWords.FromFile(path, _e);
            long late = _e.ExcludedLate;
            Assert.DoesNotContain("c'est", Below(_e, "cè"));
            Assert.DoesNotContain("s'est", Below(_e, "sè", "il"));
            Assert.DoesNotContain("l'eau", Below(_e, "lo", "je"));
            Assert.DoesNotContain("d'eau", Below(_e, "do", "un"));
            Assert.Equal(late, _e.ExcludedLate);   // filtered at the source, not by the safety net
        }
        finally { _e.Excluded = keep; }
    }

    [Fact]
    public void At_Most_Three_And_K_Prefix()
    {
        foreach (var (t, c) in new[] { ("cè", ""), ("sè", "il"), ("tè", "tu"), ("lè", "il me"), ("kil", "je pense") })
        {
            var all = Below(_e, t, c, 20);
            Assert.True(Joined(all).Length <= 3);
            for (int k = 1; k <= all.Length; k++) Assert.Equal(all.Take(k), Below(_e, t, c, k));
        }
        _e.SameSoundOnlySplitMax = 1;
        try { Assert.Single(Joined(Below(_e, "cè", "", 20))); }
        finally { _e.SameSoundOnlySplitMax = 3; }
    }

    [Fact]
    public void Off_Switch_Gives_The_Previous_Results()
    {
        var cases = new[] { ("cè", ""), ("sè", "il"), ("tè", "tu"), ("té", "je"), ("lo", "je"), ("ma", "il"), ("kil", "je pense"), ("lè", "il me"), ("ce", "") };
        var on = cases.Select(c => Below(_e, c.Item1, c.Item2, 20)).ToArray();
        _e.SameSoundOnlySplits = false;
        try
        {
            for (int i = 0; i < cases.Length; i++)
            {
                var off = Below(_e, cases[i].Item1, cases[i].Item2, 20);
                Assert.Empty(Joined(off));
                Assert.Equal(on[i].Where(w => !Elision.IsJoined(w)), off);   // the same words, in the same order
            }
        }
        finally { _e.SameSoundOnlySplits = true; }
    }

    [Fact]
    public void Same_Sound_Pages_Hold_Them_Only_In_The_Block_Mode()
    {
        // the setting « Mots de même son en premier » off (AfterFirst): the 0.12 pages, never a joined form
        var keep = _e.SameSoundMode;
        try
        {
            _e.SameSoundMode = SameSoundPlacement.AfterFirst;
            Assert.Empty(Joined(_e.SameSoundMore("kil", new[] { "je", "pense" }, Array.Empty<string>(), false).Select(s => s.Word).ToArray()));
            _e.SameSoundMode = SameSoundPlacement.First;   // the block's rest: the same words as below N
            var more = _e.SameSoundMore("cè", null, Array.Empty<string>(), true).Select(s => s.Word).ToArray();
            Assert.Contains("c'est", more);
        }
        finally { _e.SameSoundMode = keep; }
    }

    [Fact]
    public void The_Same_Sound_Block_Takes_Them_For_Letters_That_Are_No_Word()
    {
        // D43: from N letters the block is the below-N group — its elided forms only for letters that are no word
        var kil = _e.Predict("kil", new[] { "je", "pense" }, 8).Select(s => s.Word).ToArray();
        Assert.Equal("qu'il", kil[0]);
        Assert.Contains("s'est", Below(_e, "sait", "il"));   // below N: any letters
        Assert.DoesNotContain("s'est", _e.Predict("sait", new[] { "il" }, 8).Select(s => s.Word));   // « il sait » keeps its block
        Assert.DoesNotContain("s'est", _e.SameSoundMore("sait", new[] { "il" }, Array.Empty<string>(), false).Select(s => s.Word));
    }

    [Fact]
    public void Grammatical_Guard_No_Elided_Form_After_A_Determiner()
    {
        // owner 2026-12-17: « un do » is dos, never d'eau; « un ti » never t'y; « le co » never qu'au — below N and in the block
        Assert.Contains("d'eau", Below(_e, "do", "un verre"));
        foreach (var (t, c, w) in new[] { ("do", "un", "d'eau"), ("ti", "un", "t'y"), ("co", "le", "qu'au"), ("lo", "une", "l'eau"),
                                         ("lo", "la", "l'eau"), ("cè", "mes", "c'est"), ("do", "quel", "d'eau"), ("lo", "de la", "l'eau") })
            Assert.DoesNotContain(w, Below(_e, t, c));
        // the block: the window's d'eau (the split pass, normal prediction) no longer joins it after « un »
        Assert.Equal("dos", _e.Predict("do", new[] { "un" }, 8)[0].Word);
        // a lexicon form with an elision too (« l'un » is a Lexique row of its own)
        Assert.Contains("l'un", Below(_e, "lun", "il"));
        Assert.DoesNotContain("l'un", Below(_e, "lun", "un"));
        // « ce » is a pronoun before n' / qu': « ce n'est », « ce qu'il »
        Assert.Contains("n'est", Below(_e, "nè", "ce"));
        Assert.Contains("qu'il", Below(_e, "kil", "ce"));
        Assert.Contains("t'y", Below(_e, "ti", "il"));
    }

    [Fact]
    public void No_QuAu_In_The_Block_Only_Below_N()
    {
        Assert.Contains("qu'au", Below(_e, "ko", "il ne pense"));
        _e.SameSoundMode = SameSoundPlacement.First;
        foreach (var (t, c) in new[] { ("ko", "il ne pense"), ("co", "il"), ("ko", "") })
        {
            // the arrows hold the rest of the block: never qu'au (the bar's own split pass may still offer it)
            var more = _e.SameSoundMore(t, c.Length == 0 ? null : c.Split(' '), Array.Empty<string>(), c.Length == 0).Select(s => s.Word).ToArray();
            Assert.DoesNotContain("qu'au", more); Assert.DoesNotContain("qu'aux", more);
        }
    }

    [Fact]
    public void The_Table_Follows_SplitMinCount()
    {
        Assert.Contains("t'y", _e.BelowJoinedRows().Select(r => r.Written));   // 100 ≥ 50
        int keep = _e.SplitMinCount;
        try
        {
            _e.SplitMinCount = 150;
            var rows = _e.BelowJoinedRows().Select(r => r.Written).ToArray();
            Assert.DoesNotContain("t'y", rows);
            Assert.Contains("c'est", rows);
            Assert.DoesNotContain("t'y", Below(_e, "ti", "il"));
        }
        finally { _e.SplitMinCount = keep; }
        Assert.Contains("t'y", Below(_e, "ti", "il"));
    }

    [Fact]
    public void Probe_Reads_Joined_Forms()
    {
        Assert.True(_e.SoundsAs("cè", "c'est", true));
        Assert.True(_e.SoundsAs("tè", "t'es", false));
        Assert.False(_e.SoundsAs("ce", "c'est", true));
        Assert.False(_e.SoundsAs("lo", "d'eau", false));
    }

    [Fact]
    public void Table_Admits_Only_The_Rules()
    {
        var rows = _e.BelowJoinedRows().Select(r => r.Written).ToHashSet();
        foreach (var w in new[] { "c'est", "s'est", "n'est", "qu'est", "l'est", "m'est", "t'es", "j'ai", "l'eau", "qu'il", "n'a", "m'a" })
            Assert.Contains(w, rows);
        foreach (var w in new[] { "t'est", "d'est", "s'a", "c'a", "t'il", "c'il", "c'et", "s'et", "t'et", "l'à" })
            Assert.DoesNotContain(w, rows);
    }

    [Theory]
    [InlineData("qu", "à", true)] [InlineData("l", "à", false)]
    [InlineData("n", "a", true)] [InlineData("s", "a", false)] [InlineData("c", "a", false)]
    [InlineData("d", "y", true)] [InlineData("d", "où", true)] [InlineData("l", "où", false)] [InlineData("d", "ou", false)]
    [InlineData("c", "et", false)] [InlineData("qu", "il", true)] [InlineData("s", "il", true)] [InlineData("t", "il", false)]
    [InlineData("d", "elle", true)] [InlineData("s", "elle", false)] [InlineData("l", "on", true)] [InlineData("t", "on", false)]
    [InlineData("d", "au", false)] [InlineData("qu", "au", true)] [InlineData("l", "eau", true)]
    public void BelowJoinOk_Rules(string bare, string word, bool ok) => Assert.Equal(ok, Elision.BelowJoinOk(bare, word));

    [Fact]
    public void Keyboard_Shows_Them_Cased_With_The_Documents_Apostrophe()
    {
        var s = new[] { new Suggestion("c'est", 0, MatchKind.Phonetic), new Suggestion("ces", -1, MatchKind.Phonetic) };
        Assert.Equal("C’est", KeyboardPolicy.Shown(s, false, '’', "cè", true, 8)[0].Word);
        Assert.Equal("c'est", KeyboardPolicy.Shown(s, false, '\'', "cè", false, 8)[0].Word);
        Assert.Equal("C'EST", KeyboardPolicy.Shown(s, false, '\'', "CÈ", true, 8)[0].Word);
    }
}

/// <summary>0.13.0 (plan below-n-elided): the owner's examples on the real databases (skipped without them).</summary>
public class BelowElidedRealTests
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

    private static void Real(Action<PredictionEngine> f) { lock (Gate) f(Data.Value); }

    private static string[] Below(PredictionEngine e, string typed, string ctx = "") =>
        e.PredictSameSoundOnly(typed, ctx.Length == 0 ? null : ctx.Split(' '), 8, ctx.Length == 0).Select(s => s.Word).ToArray();

    [RealGrammarFact]
    public void Real_Owner_Examples()
    {
        Real(e =>
        {
            var keep = e.Tolerance;
            try
            {
                e.Tolerance = SoundPairs.ChJ;   // é / è off
                Assert.Contains("c'est", Below(e, "cè"));
                Assert.Contains("s'est", Below(e, "cè"));
                Assert.Contains("t'es", Below(e, "tè", "tu"));
                Assert.Contains("j'ai", Below(e, "jé"));
                Assert.Contains("l'eau", Below(e, "lo", "je bois de"));
                Assert.Contains("d'eau", Below(e, "do", "un verre"));
                Assert.Contains("n'a", Below(e, "na", "il"));
                Assert.Contains("m'a", Below(e, "ma", "il"));
                Assert.Contains("qu'il", Below(e, "kil", "je pense"));
                Assert.Contains("l'est", Below(e, "lè", "il ne"));
                Assert.Contains("m'est", Below(e, "mè", "cela"));
                Assert.DoesNotContain("t'es", Below(e, "té", "tu"));
                foreach (var c in new[] { "", "il", "je veux" }) Assert.DoesNotContain("c'est", Below(e, "ce", c));
                e.Tolerance = SoundPairs.ChJ | SoundPairs.EE;
                Assert.Contains("t'es", Below(e, "té", "tu"));
                // owner 2026-12-17: the grammatical guard and no qu'au in the block
                foreach (var (t, c, w) in new[] { ("co", "le", "qu'au"), ("ti", "un", "t'y"), ("do", "un", "d'eau") })
                {
                    Assert.DoesNotContain(w, Below(e, t, c));
                    Assert.DoesNotContain(w, e.Predict(t, c.Split(' '), 8).Select(s => s.Word));
                }
                var lam = e.Predict("lam", new[] { "une" }, 8).Select(s => s.Word).ToArray();
                Assert.DoesNotContain(lam, w => Elision.IsJoined(w));
                Assert.Contains("lampe", lam);
                Assert.DoesNotContain("qu'au", e.Predict("co", new[] { "le" }, 8).Select(s => s.Word));
                Assert.Contains("conseil", e.Predict("co", new[] { "le" }, 8).Select(s => s.Word));
                Assert.Equal("qu'il", e.Predict("kil", new[] { "je", "pense" }, 8)[0].Word);
                Assert.Contains("c'est", Below(e, "cè"));
            }
            finally { e.Tolerance = keep; }
        });
    }
}
