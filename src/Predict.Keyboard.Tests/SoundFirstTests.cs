using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Predict.Core;
using Xunit;

namespace Predict.Keyboard.Tests;

/// <summary>0.13.0 (plan same-sound-first, D43; owner Q1–Q8 2026-12-17, then option B: a page-1 floor of 2 per million):
/// « Mots de même son en premier (homophones) » — from the first letter the same-sound block (<see cref="SameSoundPlacement.First"/>, the engine's default) comes before
/// the completions: « au » → au, eau, haut… before aussi; the typed word is ranked by the context inside it, always on page
/// 1; the pupil's own words stay on page 1; the arrows hold the rest of the block. A fixture database for the rules, the
/// real built databases for the owner's examples (skipped with a message when <c>Data.Build/out</c> lacks them).</summary>
public class SoundFirstTests : IDisposable
{
    private readonly string _db = Path.Combine(Path.GetTempPath(), "soundfirst-" + Guid.NewGuid().ToString("N") + ".sqlite");
    private readonly PredictionEngine _e;

    public SoundFirstTests()
    {
        using (var con = new SqliteConnection($"Data Source={_db}"))
        {
            con.Open();
            using var cmd = con.CreateCommand();
            cmd.CommandText =
                "CREATE TABLE words (ortho TEXT, phon TEXT, freq REAL);" +
                "INSERT INTO words VALUES ('au','o',5000),('aux','o',1900),('eau','o',400),('haut','o',120),('oh','o',60)," +
                "('aussi','osi',2000),('os','os',30),('autre','otR',1800),('auto','oto',50),('autour','otuR',300),('aujourd''hui','oZuRdHi',900)," +
                "('saint','s5',100),('sein','s5',90),('sain','s5',50),('ceint','s5',8),('singe','s5Z',300),('sinon','sin§',500)," +
                "('cou','ku',100),('coup','ku',500),('coût','ku',80),('couteau','kuto',50),('couple','kupl',100),('cours','kuR',300)," +
                "('le','l°',18000),('la','la',15000),('là','la',900),('de','d°',30000),('l''','l',9000),('je','Z°',26000),('bois','bwa',200)," +
                "('ma','ma',3000),('maman','mam@',400),('main','m5',800),('maison','mEz§',900),('mars','maRs',60),('mât','ma',5);" +
                "CREATE TABLE bigrams (prev TEXT, word TEXT, c INTEGER);" +
                "INSERT INTO bigrams VALUES ('l','eau',400),('de','l',900),('bois','de',300),('le','coût',90),('le','sein',60);" +
                "CREATE TABLE trigrams (p2 TEXT, p1 TEXT, word TEXT, c INTEGER);" +
                "INSERT INTO trigrams VALUES ('de','l','eau',300);";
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

    private static T With<T>(PredictionEngine e, SameSoundPlacement mode, Func<T> f)
    {
        var keep = e.SameSoundMode;
        try { e.SameSoundMode = mode; return f(); }
        finally { e.SameSoundMode = keep; }
    }

    private static int At(string[] bar, string w) => Array.IndexOf(bar, w);

    // ---- the block (fixture)

    [Fact]
    public void First_Is_The_Default_From_One_Letter_With_A_Floor_Of_Two()
    {
        Assert.Equal(SameSoundPlacement.First, _e.SameSoundMode);
        Assert.Equal(1, _e.SoundFirstFrom);
        Assert.True(double.IsPositiveInfinity(_e.SoundFirstMargin));
        Assert.Equal(0, _e.SoundFirstMax);
        Assert.Equal(2.0, _e.SoundFirstFloor);
        Assert.Equal(1, _e.SameSoundMoreFrom);
        Assert.Equal(_e.SameSoundFrom, With(_e, SameSoundPlacement.AfterFirst, () => _e.SameSoundMoreFrom));
    }

    [Fact]
    public void Au_Puts_The_Block_Before_Aussi()
    {
        var b = Bar(_e, "au");
        foreach (var w in new[] { "au", "aux", "eau", "haut", "oh" }) Assert.Contains(w, b);
        int last = new[] { "au", "aux", "eau", "haut", "oh" }.Max(w => At(b, w));
        Assert.True(last < At(b, "aussi"), string.Join(", ", b));
        Assert.True(last < At(b, "autre"), string.Join(", ", b));
    }

    [Fact]
    public void O_Gives_Eau_And_Au_In_The_Block()
    {
        var b = Bar(_e, "o");
        Assert.Contains("eau", b.Take(5));
        Assert.Contains("au", b.Take(5));
        Assert.Equal(MatchKind.Phonetic, _e.Predict("o", null, 8, true).First(s => s.Word == "eau").Kind);   // green: not « o… »
        Assert.NotEmpty(_e.SameSoundMore("o", null, Array.Empty<string>(), true));
    }

    [Fact]
    public void A_Rare_Block_Word_Goes_To_The_Arrows()
    {
        // ceint (8 / M here) stays on page 1 above the floor; with a floor of 10 it is on the arrows' pages only
        Assert.Contains("ceint", Bar(_e, "sin"));
        var keep = _e.SoundFirstFloor;
        try
        {
            _e.SoundFirstFloor = 10;
            var b = Bar(_e, "sin", "", 11);
            Assert.DoesNotContain("ceint", b);
            Assert.Contains("ceint", _e.SameSoundMore("sin", null, b.Take(8).ToList(), true).Select(s => s.Word));
            Assert.Contains("saint", b.Take(3));
        }
        finally { _e.SoundFirstFloor = keep; }
    }

    [Fact]
    public void Je_Bois_De_L_Au_Gives_Eau_First()
    {
        var b = Bar(_e, "au", "je bois de l'");
        Assert.Equal("eau", b[0]);
        Assert.Contains("au", b);   // the typed word: ranked by the context (owner Q7), still on page 1
    }

    [Fact]
    public void Sin_Gives_Saint_Sein_Sain_Before_Sinon()
    {
        var b = Bar(_e, "sin");
        foreach (var w in new[] { "saint", "sein", "sain" }) Assert.True(At(b, w) >= 0 && At(b, w) < At(b, "sinon"), string.Join(", ", b));
        Assert.Equal("sein", Bar(_e, "sin", "le")[0]);
    }

    [Fact]
    public void Le_Cou_Has_Cout_On_Page_One_And_The_Completions_After()
    {
        var b = Bar(_e, "cou", "le");
        Assert.Equal("coût", b[0]);
        foreach (var w in new[] { "cou", "coup" }) Assert.True(At(b, w) is >= 0 and < 3, string.Join(", ", b));
        Assert.True(At(b, "couteau") > 2, string.Join(", ", b));
    }

    [Fact]
    public void A_Lone_Consonant_Or_A_Capital_Inside_A_Sentence_Has_No_Block()
    {
        // « m »: no vowel, no word's whole sound; the bar is the setting off's
        Assert.Equal(With(_e, SameSoundPlacement.AfterFirst, () => Bar(_e, "m")), Bar(_e, "m"));
        // « Au » inside a sentence asks for a name: no block
        Assert.Equal(With(_e, SameSoundPlacement.AfterFirst, () => Bar(_e, "Au", "le")), Bar(_e, "Au", "le"));
    }

    [Fact]
    public void Excluded_And_Never_Words_Are_Not_In_The_Block()
    {
        var keep = _e.Excluded;
        var path = Path.Combine(Path.GetTempPath(), "soundfirst-excl-" + Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            _e.Excluded = keep.WithExtra(new[] { "haut" }, _e);
            Assert.DoesNotContain("haut", Bar(_e, "o"));
            Assert.DoesNotContain("haut", Bar(_e, "au", "", 11));
            Assert.DoesNotContain("haut", _e.SameSoundMore("au", null, Array.Empty<string>(), true).Select(x => x.Word));
            static string B64(string w) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(w));
            File.WriteAllText(path, ExcludedWords.Header + "\n" + B64("zorblat") + "\n" + ExcludedWords.SameSoundMark + "\n" + B64("ceint") + "\n");
            _e.Excluded = ExcludedWords.FromFile(path, _e);
            // a « same-sound: never » word gets no block place (the ordinary passes may still reach it, after the block)
            var sin = Bar(_e, "sin", "", 11);
            Assert.True(At(sin, "ceint") < 0 || At(sin, "ceint") > At(sin, "sinon"), string.Join(", ", sin));
            Assert.DoesNotContain("ceint", _e.SameSoundMore("sin", null, Array.Empty<string>(), true).Select(x => x.Word));
            Assert.Equal(0, _e.ExcludedLate);
        }
        finally { _e.Excluded = keep; try { File.Delete(path); } catch (IOException) { } }
    }

    [Fact]
    public void The_Pupils_Own_Words_Stay_On_Page_One()
    {
        var keep = _e.User;
        try
        {
            // a personal word and a « Mes fautes » target among the completions of « ma »
            _e.User = UserLexicon.Build(new[] { new UserWord("Maëlle") }, new[] { new SpellingFix("mama", "maman") });
            foreach (var bar in new[] { 3, 8 })
            {
                var kb = _e.ExactBar;
                try
                {
                    _e.ExactBar = bar;
                    var b = Bar(_e, "ma", "", bar);
                    Assert.Contains("ma", b);                            // the block
                    var f = Bar(_e, "mama", "", bar);
                    Assert.Contains("maman", f);                         // the « Mes fautes » target
                    Assert.Contains("Maëlle", Bar(_e, "maë", "", bar));   // the personal word
                }
                finally { _e.ExactBar = kb; }
            }
        }
        finally { _e.User = keep; }
    }

    [Fact]
    public void A_Mes_Fautes_Target_Comes_Before_The_Block()
    {
        var keep = _e.User;
        try
        {
            // owner 2026-12-17: the teacher's pair « oss » → aussi wins over the block (os); « au » → aussi likewise
            _e.User = UserLexicon.Build(Array.Empty<UserWord>(), new[] { new SpellingFix("oss", "aussi"), new SpellingFix("ao", "au") });
            var b = Bar(_e, "oss");
            Assert.Equal("aussi", b[0]);
            Assert.Contains("os", b);
            Assert.Equal("au", Bar(_e, "ao")[0]);
        }
        finally { _e.User = keep; }
    }

    [Fact]
    public void Oss_Sounds_Its_S_Os_Keeps_Both()
    {
        // owner 2026-12-17: « oss » ends in a sounded /s/ — os, never au / eau / haut; a single final « s » keeps both readings
        var oss = _e.PredictSameSoundOnly("oss", null, 8, true).Select(s => s.Word).ToArray();
        Assert.Contains("os", oss);
        foreach (var w in new[] { "au", "eau", "haut", "aux" }) Assert.DoesNotContain(w, oss);
        Assert.DoesNotContain("eau", Bar(_e, "oss"));
        Assert.Contains("os", Bar(_e, "os"));
    }

    [Fact]
    public void The_Pupils_Own_Words_Keep_Their_Places_Even_When_They_Fill_The_Bar()
    {
        var keep = _e.User;
        var kb = _e.ExactBar;
        try
        {
            _e.User = UserLexicon.Build(new[] { new UserWord("Léa"), new UserWord("Léo"), new UserWord("Léon") });
            _e.ExactBar = 3;
            var off = With(_e, SameSoundPlacement.AfterFirst, () => Bar(_e, "Lé", "", 3));
            var on = Bar(_e, "Lé", "", 3);
            foreach (var w in off.Where(w => w is "Léa" or "Léo" or "Léon")) Assert.Contains(w, on);
        }
        finally { _e.User = keep; _e.ExactBar = kb; }
    }

    [Fact]
    public void Fewer_Words_Are_The_First_Ones_Of_More()
    {
        foreach (var (t, c) in new[] { ("au", ""), ("o", ""), ("au", "je bois de l'"), ("sin", ""), ("sin", "le"), ("cou", "le"), ("ma", ""), ("la", "") })
        {
            var all = Bar(_e, t, c, 11);
            for (int k = 1; k <= 11; k++) Assert.True(all.Take(k).SequenceEqual(Bar(_e, t, c, k)), $"« {c} {t} » k={k}: {string.Join(", ", all)}");
        }
    }

    [Fact]
    public void The_Typed_Word_Is_Always_On_Page_One_In_Short_Bars()
    {
        foreach (var bar in new[] { 2, 3 })
        {
            var kb = _e.ExactBar;
            try
            {
                _e.ExactBar = bar;
                foreach (var (t, c) in new[] { ("au", ""), ("au", "je bois de l'"), ("cou", "le"), ("ma", "") })
                    Assert.Contains(t, Bar(_e, t, c, bar));
            }
            finally { _e.ExactBar = kb; }
        }
    }

    [Fact]
    public void The_Arrows_Hold_The_Rest_Of_The_Block_Without_Repeats()
    {
        var kb = _e.ExactBar;
        try
        {
            _e.ExactBar = 2;
            var page1 = Bar(_e, "au", "", 2);
            var more = _e.SameSoundMore("au", null, page1, true).Select(s => s.Word).ToArray();
            var all = page1.Concat(more).ToArray();
            foreach (var w in new[] { "au", "aux", "eau", "haut", "oh" }) Assert.Contains(w, all);
            Assert.Equal(all.Length, all.Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.DoesNotContain("aussi", more);   // a completion is no page word
            // from the first letter in First mode; nothing below SameSoundFrom with the setting off
            Assert.NotEmpty(_e.SameSoundMore("au", null, Array.Empty<string>(), true));
            Assert.Empty(With(_e, SameSoundPlacement.AfterFirst, () => _e.SameSoundMore("au", null, Array.Empty<string>(), true)));
        }
        finally { _e.ExactBar = kb; }
    }

    [Fact]
    public void The_Setting_Off_Ignores_The_Block_Knobs()
    {
        // AfterFirst (the setting off) never reads SoundFirstFrom / Margin / Max: its bars stay the 0.11.2 ones
        var probes = new[] { ("au", ""), ("o", ""), ("sin", ""), ("cou", "le"), ("ma", "") };
        var before = probes.Select(p => With(_e, SameSoundPlacement.AfterFirst, () => string.Join(",", Bar(_e, p.Item1, p.Item2, 11)))).ToArray();
        var keep = (_e.SoundFirstFrom, _e.SoundFirstMargin, _e.SoundFirstMax);
        try
        {
            (_e.SoundFirstFrom, _e.SoundFirstMargin, _e.SoundFirstMax) = (3, 0.5, 2);
            var after = probes.Select(p => With(_e, SameSoundPlacement.AfterFirst, () => string.Join(",", Bar(_e, p.Item1, p.Item2, 11)))).ToArray();
            Assert.Equal(before, after);
        }
        finally { (_e.SoundFirstFrom, _e.SoundFirstMargin, _e.SoundFirstMax) = keep; }
    }

    [Fact]
    public void The_Knobs_From_Margin_And_Max_Act()
    {
        var keep = (_e.SoundFirstFrom, _e.SoundFirstMargin, _e.SoundFirstMax);
        try
        {
            _e.SoundFirstFrom = 3;   // « au »: 2 letters, the setting off's bar
            Assert.Equal(With(_e, SameSoundPlacement.AfterFirst, () => Bar(_e, "au")), Bar(_e, "au"));
            _e.SoundFirstFrom = 1;
            _e.SoundFirstMax = 2;    // two block words on page 1
            var b = Bar(_e, "au");
            Assert.Equal(2, b.Take(2).Count(w => w is "au" or "aux" or "eau" or "haut" or "oh"));
            Assert.DoesNotContain(b.Skip(2), w => w is "aux" or "eau" or "haut" or "oh");
            _e.SoundFirstMax = 0;
            _e.SoundFirstMargin = 0;  // a completion above the block's best word goes ahead of it
            Assert.Equal("aussi", Bar(_e, "au", "je")[0]);
        }
        finally { (_e.SoundFirstFrom, _e.SoundFirstMargin, _e.SoundFirstMax) = keep; }
    }

    // ---- the real databases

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

    // ---- 0.13.0 (plan forgotten-mute-e, D46): the owner's examples, on this class's engine (one real engine less in memory)

    [RealGrammarFact]
    public void Real_MuteE_The_Owners_Examples()
    {
        Real(e =>
        {
            Assert.Equal("femme", Bar(e, "fam", "une")[0]);
            Assert.Contains("femme", Bar(e, "fam").Take(3));
            Assert.Contains("comme", Bar(e, "kom").Take(3));
            Assert.Contains("homme", Bar(e, "om", "un").Take(3));
            Assert.Contains("téléphone", Bar(e, "telefon", "le").Take(3));
            Assert.Contains("copine", Bar(e, "kopin", "ma").Take(3));
            Assert.Contains("femme", e.PredictSameSoundOnly("fam", new[] { "une" }, 8).Select(s => s.Word));
            Assert.Contains("lame", e.PredictSameSoundOnly("lam", new[] { "une" }, 8).Select(s => s.Word));
            Assert.Equal("quand", Bar(e, "kan")[0]);
            Assert.Equal("fond", Bar(e, "fon", "le")[0]);
            return 0;
        });
    }

    [RealGrammarFact]
    public void Real_MuteE_The_Approx_List_And_The_Never_Words()
    {
        Real(e =>
        {
            Assert.Equal(new[] { "fan", "fans", "fend", "fends", "femme", "femmes" }, e.Check("fam").Candidates.ToArray());
            Assert.Contains("comme", e.Check("kom").Candidates);
            Assert.Contains("copine", e.Check("kopin").Candidates);
            Assert.DoesNotContain("conne", e.Check("kon").Candidates);
            Assert.DoesNotContain("conne", Bar(e, "kon", "", 11));
            return 0;
        });
    }

    [RealGrammarFact]
    public void Real_MuteE_Words_Get_No_Variant()
    {
        Real(e =>
        {
            foreach (var w in new[] { "en", "on", "an", "un", "son", "bon", "ton" })
            {
                var keep = e.ForgottenMuteE;
                string[] off;
                try { e.ForgottenMuteE = false; off = Bar(e, w); }
                finally { e.ForgottenMuteE = keep; }
                Assert.Equal(off, Bar(e, w));
            }
            return 0;
        });
    }

    [RealGrammarFact]
    public void Real_The_Owners_Examples()
    {
        Real(e =>
        {
            var au = Bar(e, "au");
            Assert.True(At(au, "eau") >= 0 && At(au, "eau") < At(au, "aussi"), string.Join(", ", au));
            Assert.Contains("eau", Bar(e, "o").Take(6));
            Assert.Contains("là", Bar(e, "la").Take(3));
            Assert.DoesNotContain("ceint", Bar(e, "sin"));   // 1.4 / M: under the page-1 floor, on the arrows' pages
            Assert.Equal("eau", Bar(e, "au", "je bois de l'")[0]);
            Assert.Contains("coût", Bar(e, "cou", "le"));
            var sin = Bar(e, "sin");
            foreach (var w in new[] { "saint", "sein", "sain" }) Assert.True(At(sin, w) >= 0 && At(sin, w) < At(sin, "sinon"), string.Join(", ", sin));
            Assert.Equal("est", Bar(e, "et", "il")[0]);
            Assert.Contains("mangent", Bar(e, "mange", "ils").Take(2));
            var la = Bar(e, "la");
            Assert.Contains("là", la.Take(3));
            return 0;
        });
    }

    [RealGrammarFact]
    public void Real_Ce_Gives_Se_With_Cest_After_The_Block()
    {
        Real(e =>
        {
            var b = Bar(e, "ce");
            Assert.True(At(b, "se") >= 0 && At(b, "ce") >= 0, string.Join(", ", b));
            Assert.True(At(b, "c'est") > Math.Max(At(b, "se"), At(b, "ce")), string.Join(", ", b));
            return 0;
        });
    }

    [RealGrammarFact]
    public void Real_A_Joined_Form_Of_The_Same_Sound_Is_In_The_Block()
    {
        // glued words (0.10.2): « je tème » → t'aime, ranked by the context with thème
        Real(e =>
        {
            Assert.Equal("t'aime", Bar(e, "tème", "je")[0]);
            Assert.Equal("l'ai", Bar(e, "lai", "je")[0]);
            return 0;
        });
    }

    [RealGrammarFact]
    public void Real_Final_S_Typed()
    {
        Real(e =>
        {
            string[] B(string t) => e.PredictSameSoundOnly(t, null, 8, true).Select(s => s.Word).ToArray();
            var oss = B("oss");
            Assert.Contains("os", oss);
            foreach (var w in new[] { "au", "eau", "haut", "aux", "oh" }) Assert.DoesNotContain(w, oss);
            Assert.DoesNotContain("eau", Bar(e, "oss"));
            Assert.Contains("os", B("os"));
            Assert.Contains("bus", B("bus"));
            Assert.Contains("les", B("les"));
            Assert.Contains("chats", Bar(e, "chats"));
            Assert.Contains("chat", Bar(e, "chats"));      // the dictionary side keeps the mute plural s
            Assert.Contains("grosse", Bar(e, "grosse"));
            Assert.Contains("aussi", Bar(e, "auss"));       // aussi typed as a prefix
            // « sse » sounds its /s/ too: a non-empty group of /s/ words, never the /o/ words
            var ausse = B("ausse");
            Assert.Contains("hausse", ausse);
            foreach (var w in new[] { "au", "eau", "haut" }) Assert.DoesNotContain(w, ausse);
            var osse = B("osse");
            Assert.Contains("os", osse);
            Assert.Contains("hausse", osse);
            Assert.DoesNotContain("eau", osse);
            return 0;
        });
    }

    [RealGrammarFact]
    public void Real_Fewer_Words_Are_The_First_Ones_Of_More_On_300_Queries()
    {
        Real(e =>
        {
            var rnd = new Random(43);
            var words = new[] { "au", "eau", "haut", "sin", "saint", "cou", "coup", "ce", "se", "la", "là", "mer", "mère", "ver", "verre", "vert",
                                "pain", "pin", "fin", "faim", "son", "sont", "peu", "peut", "mai", "mais", "maison", "parce", "partir", "avec", "aussi" };
            var ctxs = new[] { null, new[] { "le" }, new[] { "la" }, new[] { "je" }, new[] { "il" }, new[] { "ils" }, new[] { "je", "bois", "de", "l'" } };
            for (int q = 0; q < 300; q++)
            {
                var w = words[rnd.Next(words.Length)];
                var t = w[..Math.Min(w.Length, rnd.Next(1, 6))];
                var c = ctxs[rnd.Next(ctxs.Length)];
                var all = e.Predict(t, c, 11, c is null).Select(s => s.Word).ToArray();
                for (int k = 1; k <= 11; k++)
                    Assert.True(all.Take(k).SequenceEqual(e.Predict(t, c, k, c is null).Select(s => s.Word)), $"« {t} » k={k}: {string.Join(", ", all)}");
                // the arrows never repeat a page-1 word
                var page1 = all.Take(8).ToArray();
                var more = e.SameSoundMore(t, c, page1, c is null).Select(s => s.Word).ToArray();
                Assert.Empty(more.Intersect(page1, StringComparer.OrdinalIgnoreCase));
            }
            return 0;
        });
    }
}

/// <summary>0.13.0 (D43, owner Q6, Q8): the setting <c>words.sameSoundFirst</c> — on by default for every profile (both
/// built-in revisions), absent = on, per profile, inherited from « Classe », lockable by the machine file, its help page.</summary>
public class SoundFirstSettingsTests
{
    private static JsonObject J(string s) => JsonNode.Parse(s)!.AsObject();

    [Fact]
    public void Setting_Default_On_For_Every_Profile_Absent_On_And_Saved()
    {
        Assert.True(new AppSettings().SameSoundFirst);
        Assert.True(AppSettings.Builtin(AppSettings.LegacyDefaults).SameSoundFirst);    // a profile made before 0.13.0 too
        Assert.True(AppSettings.Builtin(AppSettings.CurrentDefaults).SameSoundFirst);
        Assert.True(AppSettings.FromJson(null).SameSoundFirst);
        Assert.True(AppSettings.FromJson(J(@"{""words"":{""count"":5,""sameSoundPages"":false}}")).SameSoundFirst);   // a file from before 0.13.0
        Assert.False(AppSettings.FromJson(J(@"{""words"":{""sameSoundFirst"":false}}")).SameSoundFirst);
        Assert.False((bool)(new AppSettings() with { SameSoundFirst = false }).ToJson()["words"]!["sameSoundFirst"]!);
        Assert.False(AppSettings.FromJson((new AppSettings() with { SameSoundFirst = false }).ToJson()).SameSoundFirst);   // round trip (.pepite layers)
        Assert.Contains("same-sound-first off", SettingsService.Describe(new AppSettings() with { SameSoundFirst = false }));
        Assert.Contains("same-sound-first on", SettingsService.Describe(new AppSettings()));
    }

    [Fact]
    public void Setting_Is_Inherited_From_Class_And_Lockable()
    {
        var cls = J(@"{""words"":{""sameSoundFirst"":false}}");
        Assert.False(SettingsLayering.Merge(null, cls, null, null, null).Effective.SameSoundFirst);
        Assert.True(SettingsLayering.Merge(null, cls, J(@"{""words"":{""sameSoundFirst"":true}}"), null, null).Effective.SameSoundFirst);
        var (eff, locked) = SettingsLayering.Merge(null, cls, J(@"{""words"":{""sameSoundFirst"":true}}"), null, J(@"{""words"":{""sameSoundFirst"":false}}"));
        Assert.False(eff.SameSoundFirst);
        Assert.True(Json.IsLocked(locked, "words.sameSoundFirst"));
        int code = MachineLayer.Check("x.json", _ => @"{""schema"":1,""locked"":{""words"":{""sameSoundFirst"":false}}}", out var msg);
        Assert.Equal(MachineLayer.CheckValid, code);
        Assert.Contains("words.sameSoundFirst", msg);
    }

    [Fact]
    public void Label_Says_Homophones()
    {
        Assert.Equal("Mots de même son en premier (homophones)", Strings.SameSoundFirstLabel);
        Assert.Equal(HelpTopic.SettingsSameSoundFirst, HelpLinks.ForSettings("meme-son-d-abord", false));
    }
}
