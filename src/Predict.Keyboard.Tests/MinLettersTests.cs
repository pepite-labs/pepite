using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Predict.Core;
using Xunit;

namespace Predict.Keyboard.Tests;

/// <summary>0.12.0 (teacher feedback, plan teacher-feedback-0.12 I3, D36): « Proposer des mots après N lettres » —
/// <c>words.minLetters</c> in the settings model (default 3 since 0.13.0, 1 for the profiles made before — see
/// <see cref="MinLettersDefaultTests"/>; 0–4 in a file, clamped, absent = the default), inherited from « Classe »
/// and lockable like any <c>words.*</c> leaf; <see cref="KeyboardPolicy.Below"/> and <see cref="KeyboardPolicy.QueryFor"/>
/// (the decision table of <c>KeyboardController.Update</c>), and the tracker + engine path on a small fixture database.</summary>
public class MinLettersTests : IDisposable
{
    private static JsonObject J(string s) => JsonNode.Parse(s)!.AsObject();

    private readonly string _db = Path.Combine(Path.GetTempPath(), "minletters-" + Guid.NewGuid().ToString("N") + ".sqlite");
    private readonly PredictionEngine _e;

    public MinLettersTests()
    {
        using (var con = new SqliteConnection($"Data Source={_db}"))
        {
            con.Open();
            using var cmd = con.CreateCommand();
            cmd.CommandText =
                "CREATE TABLE words (ortho TEXT, phon TEXT, freq REAL);" +
                "INSERT INTO words VALUES ('mai','mE',60),('mais','mE',900),('mets','mE',30),('même','mEm',800),('maison','mEz§',400)," +
                "('le','l°',18000),('l''','l',9000),('la','la',15000),('école','ekOl',300),('été','ete',500),('et','e',20000)," +
                "('peut','p2',800),('être','EtR',900),('est','E',20000);" +
                "CREATE TABLE bigrams (prev TEXT, word TEXT, c INTEGER);" +
                "INSERT INTO bigrams VALUES ('la','maison',90),('le','mai',50);";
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

    // ---- settings

    [Fact]
    public void Default_Is_Three_And_Absent_Means_The_Default()
    {
        // 0.13.0 (D36 amended): 3 for the current built-in defaults; a legacy profile's built-in layer gives 1
        Assert.Equal(3, new AppSettings().MinLetters);
        Assert.Equal(3, AppSettings.FromJson(null).MinLetters);
        Assert.Equal(3, AppSettings.FromJson(J(@"{""words"":{""count"":5}}")).MinLetters);
        Assert.Equal(1, AppSettings.FromJson(J(@"{""words"":{""count"":5}}"), AppSettings.Builtin(AppSettings.LegacyDefaults)).MinLetters);
        Assert.Equal(3, (int)new AppSettings().ToJson()["words"]!["minLetters"]!);
    }

    [Theory]
    [InlineData("0", 0)]          // the hidden « dès l'espace » (owner decision 8): valid in a file
    [InlineData("1", 1)]
    [InlineData("3", 3)]
    [InlineData("4", 4)]
    [InlineData("5", 4)]          // clamped
    [InlineData("99", 4)]
    [InlineData("-2", 0)]
    [InlineData("2.4", 2)]        // a number written as a double
    [InlineData("\"2\"", 3)]      // a string: the default
    [InlineData("null", 3)]
    [InlineData("true", 3)]
    [InlineData("[2]", 3)]
    public void Json_Value_Is_Clamped_Or_Falls_Back(string json, int expected) =>
        Assert.Equal(expected, AppSettings.FromJson(J(@"{""words"":{""minLetters"":" + json + "}}")).MinLetters);

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(4)]
    public void Json_Round_Trip(int n)
    {
        var s = new AppSettings() with { MinLetters = n };
        Assert.Equal(s, AppSettings.FromJson(s.ToJson()));
        Assert.Equal(4, (new AppSettings() with { MinLetters = 7 }).Validated().MinLetters);
    }

    [Fact]
    public void Class_Is_Inherited_The_Pupils_Own_Choice_Wins_And_A_Machine_Lock_Wins_Over_Both()
    {
        var cls = J(@"{""words"":{""minLetters"":3}}");
        Assert.Equal(3, SettingsLayering.Merge(null, cls, null, null, null).Effective.MinLetters);
        Assert.Equal(2, SettingsLayering.Merge(null, cls, J(@"{""words"":{""minLetters"":2}}"), null, null).Effective.MinLetters);
        // a machine default 0 (a school deployment that keeps the bar of before 0.12.0) reaches a pupil who set nothing
        Assert.Equal(0, SettingsLayering.Merge(J(@"{""words"":{""minLetters"":0}}"), null, null, null, null).Effective.MinLetters);
        var (eff, locked) = SettingsLayering.Merge(null, cls, J(@"{""words"":{""minLetters"":2}}"), null, J(@"{""words"":{""minLetters"":4}}"));
        Assert.Equal(4, eff.MinLetters);
        Assert.True(Json.IsLocked(locked, "words.minLetters"));
        Assert.False(Json.IsLocked(locked, "words.count"));
    }

    [Fact]
    public void A_Saved_Edit_Writes_Only_The_Changed_Leaf_And_The_Class_Value_Is_Inherited_Again()
    {
        var cls = J(@"{""words"":{""minLetters"":3}}");
        var (cur, locked) = SettingsLayering.Merge(MachineLayer.None, cls, null);
        var user = SettingsLayering.NewUserLayer(null, cur, cur with { MinLetters = 2 }, MachineLayer.None, locked, cls);
        Assert.Equal(@"{""words"":{""minLetters"":2}}", user.ToJsonString());
        var (cur2, _) = SettingsLayering.Merge(MachineLayer.None, cls, user);
        var back = SettingsLayering.NewUserLayer(user, cur2, cur2 with { MinLetters = 3 }, MachineLayer.None, locked, cls);
        Assert.Null(back["words"]);
        // a locked leaf is never written
        var machine = new MachineLayer(null, J(@"{""words"":{""minLetters"":4}}"));
        var (cur3, locked3) = SettingsLayering.Merge(machine, null, null);
        Assert.Null(SettingsLayering.NewUserLayer(null, cur3, cur3 with { MinLetters = 1 }, machine, locked3, null)["words"]);
    }

    [Fact]
    public void Check_Config_Accepts_The_Key()
    {
        int code = MachineLayer.Check("x.json", _ => @"{""schema"":1,""defaults"":{""words"":{""minLetters"":0}}," +
                                                       @"""locked"":{""words"":{""minLetters"":2}}}", out var msg);
        Assert.Equal(MachineLayer.CheckValid, code);
        Assert.Contains("words.minLetters", msg);
    }

    // ---- Below: the full decision table

    [Theory]
    // N = 0 (« dès l'espace », file only): the bar before 0.12.0 whatever is typed
    [InlineData(0, "", "Normal")]
    [InlineData(0, "m", "Normal")]
    [InlineData(0, "mai", "Normal")]
    // N = 1 (the default): no letter → nothing (no next word), a letter → the full bar
    [InlineData(1, "", "Nothing")]
    [InlineData(1, "m", "Normal")]
    [InlineData(1, "é", "Normal")]
    [InlineData(1, "maison", "Normal")]
    // N = 2
    [InlineData(2, "", "Nothing")]
    [InlineData(2, "m", "SameSoundOnly")]
    [InlineData(2, "ma", "Normal")]
    // N = 3
    [InlineData(3, "ma", "SameSoundOnly")]
    [InlineData(3, "mai", "Normal")]
    // N = 4
    [InlineData(4, "", "Nothing")]
    [InlineData(4, "m", "SameSoundOnly")]
    [InlineData(4, "mai", "SameSoundOnly")]
    [InlineData(4, "sin", "SameSoundOnly")]
    [InlineData(4, "mais", "Normal")]
    [InlineData(4, "maison", "Normal")]
    [InlineData(4, "Mai", "SameSoundOnly")]     // a capital counts as a letter; the engine decides about names
    // digits are no letters
    [InlineData(2, "2", "Nothing")]
    [InlineData(2, "1e", "SameSoundOnly")]
    [InlineData(2, "1er", "Normal")]
    // out of range (never after Validated) stays sensible
    [InlineData(-1, "", "Normal")]
    [InlineData(9, "maison", "SameSoundOnly")]
    public void Below_Table(int n, string typed, string expected) => Assert.Equal(expected, KeyboardPolicy.Below(n, typed).ToString());

    [Theory]
    // owner 2026-12-10: a hyphenated word counts whole (the head's letters + the letters after the hyphen)
    [InlineData(4, "peut", "", "Normal")]             // « peut- » = 4: the compounds as before
    [InlineData(4, "peut", "ê", "Normal")]            // « peut-ê » = 5
    [InlineData(5, "peut", "", "Nothing")]            // 4 < 5, nothing after the hyphen
    [InlineData(5, "peut", "ê", "Normal")]
    [InlineData(4, "au", "", "Nothing")]              // « au- » = 2, nothing after the hyphen
    [InlineData(4, "au", "d", "SameSoundOnly")]       // « au-d » = 3: the letters after the hyphen, sound only
    [InlineData(4, "au", "de", "Normal")]             // « au-de » = 4
    [InlineData(1, "au", "", "Normal")]               // N = 1: the compounds right after « au- », as before
    [InlineData(0, "au", "", "Normal")]
    public void Below_Counts_A_Hyphenated_Word_Whole(int n, string head, string typed, string expected) =>
        Assert.Equal(expected, KeyboardPolicy.Below(n, typed, head).ToString());

    [Fact]
    public void Below_Null_Typed_Is_No_Letter()
    {
        Assert.Equal(BelowN.Nothing, KeyboardPolicy.Below(1, null));
        Assert.Equal(BelowN.Normal, KeyboardPolicy.Below(0, null));
    }

    [Theory]
    // below decides first
    [InlineData("Nothing", "", true, 2, false, "None")]
    [InlineData("Nothing", "", true, 2, true, "None")]           // right after « head- »: nothing either
    [InlineData("SameSoundOnly", "m", false, 0, false, "SameSoundOnly")]
    [InlineData("SameSoundOnly", "d", false, 1, true, "SameSoundOnly")]   // « au-d » below N
    // Normal: as before 0.12.0
    [InlineData("Normal", "ê", false, 1, true, "AfterHyphen")]
    [InlineData("Normal", "", true, 1, true, "AfterHyphen")]     // N = 0: the compounds right after « head- »
    [InlineData("Normal", "", true, 0, true, "None")]
    [InlineData("Normal", "mai", false, 0, false, "Predict")]
    [InlineData("Normal", "", true, 2, false, "Next")]           // N = 0: the next word after a space
    [InlineData("Normal", "", true, 0, false, "None")]
    [InlineData("Normal", "", false, 2, false, "None")]
    public void QueryFor_Table(string below, string cur, bool after, int ctx, bool head, string expected) =>
        Assert.Equal(expected, KeyboardPolicy.QueryFor(Enum.Parse<BelowN>(below), cur, after, ctx, head).ToString());

    // ---- the controller's path: tracker → Below → QueryFor → engine (what Update asks)

    /// <summary>The words Update would ask the engine for after typing <paramref name="text"/> with N letters.</summary>
    private (BarQuery Query, string[] Words) Bar(string text, int n)
    {
        var t = new WordTracker();
        foreach (var c in text) t.Type(c);
        var cur = t.Current;
        var ctx = t.Context.ToList();
        var head = t.LastSeparator == '-' ? t.HyphenHead : null;
        var q = KeyboardPolicy.QueryFor(KeyboardPolicy.Below(n, cur, head), cur, t.AfterSeparator, ctx.Count, head is not null);
        IReadOnlyList<Suggestion> s = q switch
        {
            BarQuery.SameSoundOnly => _e.PredictSameSoundOnly(cur, ctx, 8, t.AtSentenceStart),
            BarQuery.AfterHyphen => _e.PredictAfterHyphen(head!, cur, ctx, 8, t.AtSentenceStart, false),
            BarQuery.Predict => _e.Predict(cur, ctx, 8, t.AtSentenceStart),
            BarQuery.Next => _e.PredictNext(ctx, 8),
            _ => Array.Empty<Suggestion>(),
        };
        return (q, s.Select(x => x.Word).ToArray());
    }

    [Fact]
    public void After_A_Space_N1_Shows_Nothing_And_N0_The_Next_Word()
    {
        var (q1, w1) = Bar("la ", 1);
        Assert.Equal(BarQuery.None, q1);
        Assert.Empty(w1);
        var (q0, w0) = Bar("la ", 0);
        Assert.Equal(BarQuery.Next, q0);
        Assert.Contains("maison", w0);
    }

    [Fact]
    public void Mai_Below_Four_Is_The_Same_Sound_Group_Never_Meme_And_From_Four_The_Full_Bar()
    {
        var (q, w) = Bar("le mai", 4);
        Assert.Equal(BarQuery.SameSoundOnly, q);
        Assert.Contains("mai", w);
        Assert.Contains("mais", w);
        Assert.Contains("mets", w);
        Assert.DoesNotContain("même", w);
        Assert.DoesNotContain("maison", w);
        var (q1, w1) = Bar("le mai", 1);
        Assert.Equal(BarQuery.Predict, q1);
        Assert.Contains("maison", w1);
        var (q4, w4) = Bar("le mais", 4);
        Assert.Equal(BarQuery.Predict, q4);
    }

    [Fact]
    public void Same_Sound_Tiles_Are_Blue_When_They_Begin_With_The_Letters()
    {
        var t = _e.PredictSameSoundOnly("mai", new[] { "le" }, 8, false);
        Assert.Equal(MatchKind.Prefix, t.First(s => s.Word == "mais").Kind);
        Assert.Equal(MatchKind.Phonetic, t.First(s => s.Word == "mets").Kind);
    }

    [Fact]
    public void Letters_After_An_Apostrophe_Are_Counted_Alone()
    {
        var (q0, _) = Bar("l'", 2);
        Assert.Equal(BarQuery.None, q0);                       // nothing right after « l' »
        var (q1, w1) = Bar("l'é", 2);
        Assert.Equal(BarQuery.SameSoundOnly, q1);              // « l'é » = 1 letter
        Assert.DoesNotContain("école", w1);
        var (q2, _) = Bar("l'éc", 2);
        Assert.Equal(BarQuery.Predict, q2);
    }

    [Fact]
    public void A_Hyphenated_Word_Counts_Whole()
    {
        var (q0, _) = Bar("il peut-", 4);
        Assert.Equal(BarQuery.AfterHyphen, q0);                // « peut- » = 4 letters: the compounds as before
        var (q1, _) = Bar("il peut-ê", 4);
        Assert.Equal(BarQuery.AfterHyphen, q1);                // « peut-ê » = 5
        var (q2, w2) = Bar("il peut-", 5);
        Assert.Equal(BarQuery.None, q2);                       // 4 < 5 and nothing after the hyphen
        Assert.Empty(w2);
        var (q3, _) = Bar("il peut-ê", 6);
        Assert.Equal(BarQuery.SameSoundOnly, q3);              // 5 < 6: the letters after the hyphen, sound only
        var (qn, _) = Bar("il peut-", 0);
        Assert.Equal(BarQuery.AfterHyphen, qn);                // N = 0: as before
    }
    // ---- the real databases (skipped when Data.Build/out lacks them)

    private static readonly Lazy<PredictionEngine> Real = new(() =>
        PredictionEngine.Load(Path.Combine(RealGrammarFactAttribute.Out, "prediction.sqlite")));
    private static readonly object Gate = new();

    /// <summary>Owner 2026-12-10: right after « head- » with N ≥ 1 only the compound tiles, never a next-word list; N = 0 as
    /// before (the compounds merged with the next words).</summary>
    [RealGrammarFact]
    public void After_A_Hyphen_With_N_At_Least_One_Only_The_Compounds()
    {
        lock (Gate)
        {
            var e = Real.Value;
            foreach (var (head, ctx) in new[] { ("peut", new[] { "il", "peut" }), ("mange", new[] { "il", "mange" }) })
            {
                var only = e.PredictAfterHyphen(head, "", ctx, 9, false, false, null, compoundsOnly: true);
                Assert.All(only, s => Assert.StartsWith(head + "-", s.Word, StringComparison.OrdinalIgnoreCase));
                var all = e.PredictAfterHyphen(head, "", ctx, 9, false, false);
                Assert.Contains(all, s => !s.Word.StartsWith(head + "-", StringComparison.OrdinalIgnoreCase));   // N = 0: next words too
            }
            Assert.Contains(e.PredictAfterHyphen("peut", "", new[] { "il", "peut" }, 9, compoundsOnly: true), s => s.Word == "peut-être");
            // a letter typed after the hyphen: the flag changes nothing
            Assert.Equal(e.PredictAfterHyphen("peut", "ê", new[] { "il", "peut" }, 11).Select(s => s.Word),
                         e.PredictAfterHyphen("peut", "ê", new[] { "il", "peut" }, 11, compoundsOnly: true).Select(s => s.Word));
        }
    }

    /// <summary>I3 review: a consonant alone has no same-sound group — an empty bar, the same with or without a context.</summary>
    [RealGrammarFact]
    public void A_Consonant_Alone_Below_N_Is_Empty()
    {
        lock (Gate)
            foreach (var t in new[] { "m", "l", "t", "b" })
                Assert.Empty(Real.Value.PredictSameSoundOnly(t, new[] { "le" }, 11));
    }
}
