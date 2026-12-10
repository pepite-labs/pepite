using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Predict.Core;
using Xunit;

namespace Predict.Keyboard.Tests;

/// <summary>0.12.0 (teacher feedback, plan teacher-feedback-0.12 I4, D37): « Mode entraînement » — <c>words.training</c> in
/// the settings model (off by default, absent = off), inherited from « Classe » and lockable; off when the machine file locks
/// the indicator off (<see cref="SettingsLayering.TrainingRule"/>); the controller's decisions (<see cref="KeyboardPolicy"/>:
/// no query, no ✓ while typing, the marker alone on the finished word ✓ included, F-keys passed, « ? » reads again, the word
/// echo forced) on the tracker + engine path of a small fixture database; the Réglages display (<see cref="TrainingControls"/>).</summary>
public class TrainingModeTests : IDisposable
{
    private static JsonObject J(string s) => JsonNode.Parse(s)!.AsObject();

    private readonly string _db = Path.Combine(Path.GetTempPath(), "training-" + Guid.NewGuid().ToString("N") + ".sqlite");
    private readonly PredictionEngine _e;

    public TrainingModeTests()
    {
        using (var con = new SqliteConnection($"Data Source={_db}"))
        {
            con.Open();
            using var cmd = con.CreateCommand();
            cmd.CommandText =
                "CREATE TABLE words (ortho TEXT, phon TEXT, freq REAL);" +
                "INSERT INTO words VALUES ('maison','mEz§',400),('maisons','mEz§',90),('mais','mE',5000),('mai','mE',50)," +
                "('la','la',18000),('le','l°',20000),('ma','ma',2000),('main','m5',300);" +
                "CREATE TABLE bigrams (prev TEXT, word TEXT, c INTEGER);" +
                "INSERT INTO bigrams VALUES ('la','maison',90),('la','main',40);";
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
    public void Off_By_Default_And_Absent_Means_Off()
    {
        Assert.False(new AppSettings().Training);
        Assert.False(AppSettings.FromJson(null).Training);
        Assert.False(AppSettings.FromJson(J(@"{""words"":{""count"":5}}")).Training);   // a file from before 0.12.0
        Assert.False((bool)new AppSettings().ToJson()["words"]!["training"]!);
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    [InlineData("1", false)]        // not a boolean: the default
    [InlineData("\"true\"", false)]
    [InlineData("null", false)]
    public void Json_Value_Or_Default(string json, bool expected) =>
        Assert.Equal(expected, AppSettings.FromJson(J(@"{""words"":{""training"":" + json + "}}")).Training);

    [Fact]
    public void Json_Round_Trip()
    {
        var s = new AppSettings() with { Training = true, MinLetters = 3 };
        Assert.Equal(s, AppSettings.FromJson(s.ToJson()));
    }

    [Fact]
    public void Class_Is_Inherited_The_Pupils_Own_Choice_Wins_And_A_Machine_Lock_Wins_Over_Both()
    {
        var cls = J(@"{""words"":{""training"":true}}");
        Assert.True(SettingsLayering.Merge(null, cls, null, null, null).Effective.Training);
        Assert.False(SettingsLayering.Merge(null, cls, J(@"{""words"":{""training"":false}}"), null, null).Effective.Training);
        Assert.True(SettingsLayering.Merge(J(@"{""words"":{""training"":true}}"), null, null, null, null).Effective.Training);
        var (eff, locked) = SettingsLayering.Merge(null, cls, J(@"{""words"":{""training"":true}}"), null, J(@"{""words"":{""training"":false}}"));
        Assert.False(eff.Training);
        Assert.True(Json.IsLocked(locked, "words.training"));
    }

    [Fact]
    public void A_Saved_Edit_Writes_Only_The_Changed_Leaf()
    {
        var (cur, locked) = SettingsLayering.Merge(MachineLayer.None, null, null);
        var user = SettingsLayering.NewUserLayer(null, cur, cur with { Training = true }, MachineLayer.None, locked, null);
        Assert.Equal(@"{""words"":{""training"":true}}", user.ToJsonString());
        // a locked leaf is never written
        var machine = new MachineLayer(null, J(@"{""words"":{""training"":false}}"));
        var (cur2, locked2) = SettingsLayering.Merge(machine, null, null);
        Assert.Null(SettingsLayering.NewUserLayer(null, cur2, cur2 with { Training = true }, machine, locked2, null)["words"]);
    }

    [Fact]
    public void Check_Config_Accepts_The_Key()
    {
        int code = MachineLayer.Check("x.json", _ => @"{""schema"":1,""defaults"":{""words"":{""training"":true}}," +
                                                       @"""locked"":{""words"":{""training"":false}}}", out var msg);
        Assert.Equal(MachineLayer.CheckValid, code);
        Assert.Contains("words.training", msg);
    }

    [Fact]
    public void The_Indicator_Locked_Off_Turns_Training_Off_Otherwise_Training_Implies_The_Marker()
    {
        var user = J(@"{""words"":{""training"":true}}");
        // the machine file locks the indicator off: no training (the pupil's value stays in the file)
        Assert.False(SettingsLayering.Merge(null, null, user, null, J(@"{""words"":{""spellingIndicator"":false}}")).Effective.Training);
        // locked on: training stays
        Assert.True(SettingsLayering.Merge(null, null, user, null, J(@"{""words"":{""spellingIndicator"":true}}")).Effective.Training);
        // the indicator off by the pupil's own choice (not locked): training stays, and shows the marker anyway
        var own = SettingsLayering.Merge(null, null, J(@"{""words"":{""training"":true,""spellingIndicator"":false}}"), null, null).Effective;
        Assert.True(own.Training);
        Assert.False(own.SpellingIndicator);
        // a machine default (not a lock) of the indicator off: training stays
        Assert.True(SettingsLayering.Merge(J(@"{""words"":{""spellingIndicator"":false}}"), null, user, null, null).Effective.Training);
    }

    // ---- the controller's decisions

    [Theory]
    [InlineData("Normal", "mai", false, 0, false)]
    [InlineData("Normal", "", true, 2, false)]          // N = 0: no next word either
    [InlineData("Normal", "", true, 1, true)]           // nor the compounds right after « head- »
    [InlineData("Normal", "ê", false, 1, true)]
    [InlineData("SameSoundOnly", "m", false, 0, false)] // nor the same-sound group below N
    [InlineData("Nothing", "", true, 2, false)]
    public void Training_Never_Asks_The_Engine(string below, string cur, bool after, int ctx, bool head)
    {
        Assert.Equal(BarQuery.None, KeyboardPolicy.QueryFor(Enum.Parse<BelowN>(below), cur, after, ctx, head, training: true));
        if (below == "Normal" && cur.Length > 0 && !head) Assert.Equal(BarQuery.Predict, KeyboardPolicy.QueryFor(BelowN.Normal, cur, after, ctx, head));
    }

    [Theory]
    // D12 Q10: ≈, ? and « ne » alone; ✓ alone only in training (D12 amended for that mode)
    [InlineData(SpellingMark.Known, false, false)]
    [InlineData(SpellingMark.Known, true, true)]
    [InlineData(SpellingMark.SoundsLike, false, true)]
    [InlineData(SpellingMark.SoundsLike, true, true)]
    [InlineData(SpellingMark.Unknown, true, true)]
    [InlineData(SpellingMark.Grammar, true, true)]
    [InlineData(SpellingMark.None, true, false)]
    [InlineData(SpellingMark.None, false, false)]
    public void Marker_Shown_Alone(SpellingMark mark, bool training, bool expected) =>
        Assert.Equal(expected, KeyboardPolicy.MarkShownAlone(mark, training));

    [Fact]
    public void Only_The_Actionable_Markers_Take_F9_And_The_Click()
    {
        Assert.False(KeyboardPolicy.MarkActs(SpellingMark.Known));   // ✓ alone: F9 goes to the application
        Assert.True(KeyboardPolicy.MarkActs(SpellingMark.SoundsLike));
        Assert.True(KeyboardPolicy.MarkActs(SpellingMark.Unknown));
        Assert.True(KeyboardPolicy.MarkActs(SpellingMark.Grammar));
    }

    [Fact]
    public void Question_Mark_Offers_No_Add_In_Training_It_Reads_Again()
    {
        Assert.Equal(UnknownMarkAction.ReadAgain, KeyboardPolicy.OnUnknownMarker(training: true));
        Assert.Equal(UnknownMarkAction.OfferAdd, KeyboardPolicy.OnUnknownMarker(training: false));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(7)]
    public void F_Keys_Pass_To_The_Application_With_No_Tile(int i)
    {
        foreach (bool listenFirst in new[] { true, false })
            Assert.Equal(FKeyAct.Pass, KeyboardPolicy.FKeyAction(i, false, false, false, keysOn: true, listenShift: false, listenFirst, suggCount: 0, first: null));
        Assert.Equal(FKeyAct.Pass, KeyboardPolicy.FKeyAction(i, false, false, true, keysOn: true, listenShift: true, true, suggCount: 0, first: null));
    }

    [Fact]
    public void A_Machine_Lock_Of_The_Word_Echo_Off_Wins_Over_Training()
    {
        // owner 2026-12-10 (decision A): the marker shows, the word is not read
        Assert.False(KeyboardPolicy.SpeakWords(false, true, lockedOff: true));
        var user = J(@"{""words"":{""training"":true}}");
        var eff = SettingsLayering.Merge(null, null, user, null, J(@"{""speech"":{""speakWords"":false}}")).Effective;
        Assert.True(eff.Training);
        Assert.True(eff.SpeakWordsLockedOff);
        Assert.False(KeyboardPolicy.SpeakWords(eff.Speech.SpeakWords, eff.Training, eff.SpeakWordsLockedOff));
        // the pupil's own false (not locked), a machine default false, a lock to true: training reads the word
        foreach (var (machineDefaults, pupil, locked) in new[] {
                     ((string?)null, @"{""words"":{""training"":true},""speech"":{""speakWords"":false}}", (string?)null),
                     (@"{""speech"":{""speakWords"":false}}", @"{""words"":{""training"":true}}", null),
                     (null, @"{""words"":{""training"":true}}", @"{""speech"":{""speakWords"":true}}") })
        {
            var e = SettingsLayering.Merge(machineDefaults is null ? null : J(machineDefaults), null, J(pupil), null, locked is null ? null : J(locked)).Effective;
            Assert.False(e.SpeakWordsLockedOff);
            Assert.True(KeyboardPolicy.SpeakWords(e.Speech.SpeakWords, e.Training, e.SpeakWordsLockedOff));
        }
        // never written to a file
        Assert.DoesNotContain("LockedOff", eff.ToJson().ToJsonString(), StringComparison.OrdinalIgnoreCase);
        // Réglages: the locked value (unticked), disabled, no « Inclus dans le mode entraînement » note
        var c = TrainingControls.For(training: true, speakWords: false, false, false, false, speakWordsLocked: true);
        Assert.False(c.SpeakWordsChecked);
        Assert.False(c.SpeakWordsEnabled);
        Assert.False(c.SpeakWordsNote);
    }

    [Fact]
    public void Word_Echo_Is_Forced_On_In_Training()
    {
        Assert.True(KeyboardPolicy.SpeakWords(false, true));
        Assert.True(KeyboardPolicy.SpeakWords(true, false));
        Assert.False(KeyboardPolicy.SpeakWords(false, false));
        var echo = new SpeechEcho { SpeakWords = KeyboardPolicy.SpeakWords(setting: false, training: true), SpeakSentences = false };
        EchoEvent? ev = null;
        foreach (var c in "la maison ") ev = echo.Type(c) ?? ev;
        Assert.Equal(EchoKind.Word, ev!.Kind);
        Assert.Equal("maison", ev.Text);
    }

    // ---- the tracker + engine path: what Update shows in training

    /// <summary>What <c>KeyboardController.Update</c> decides after typing <paramref name="text"/>: the engine query, the
    /// marker (the word being typed, else the word just finished) and whether the bar is shown (tiles, or the marker alone).</summary>
    private (BarQuery Query, SpellingMark Mark, bool Shown, WordTracker Tracker) Bar(string text, bool training, WordTracker? t = null)
    {
        t ??= new WordTracker();
        foreach (var c in text) t.Type(c);
        var cur = t.Current;
        var head = t.LastSeparator == '-' ? t.HyphenHead : null;
        var q = KeyboardPolicy.QueryFor(KeyboardPolicy.Below(1, cur, head), cur, t.AfterSeparator, t.Context.Count, head is not null, training);
        var (typing, finished) = KeyboardPolicy.MarkSubject(t.Typing, t.Finished, training);
        var mark = typing is { } tw ? SpellingIndicator.Typing(tw, w => _e.KnowsForMark(w, tw.SentenceStart))
                 : finished is { } fw ? SpellingIndicator.Finished(fw, w => _e.Check(w)) : SpellingMark.None;
        int tiles = q switch
        {
            BarQuery.Predict => _e.Predict(cur, t.Context.ToList(), 8, t.AtSentenceStart).Count,
            BarQuery.Next => _e.PredictNext(t.Context.ToList(), 8).Count,
            BarQuery.None => 0,
            _ => throw new InvalidOperationException(q.ToString()),
        };
        return (q, mark, tiles > 0 || KeyboardPolicy.MarkShownAlone(mark, training), t);
    }

    [Theory]
    [InlineData("l'é")]        // the letters after an apostrophe
    [InlineData("l'")]         // right after an elision
    [InlineData("il peut-ê")]  // a hyphenated word being typed
    [InlineData("il peut-")]   // right after « head- »: no compound tile either
    public void Training_Shows_Nothing_Inside_Elisions_And_Hyphenated_Words(string text)
    {
        var (q, mark, shown, _) = Bar(text, training: true);
        Assert.Equal(BarQuery.None, q);
        Assert.Equal(SpellingMark.None, mark);
        Assert.False(shown);
    }

    [Fact]
    public void While_Typing_No_Tile_And_No_Tick()
    {
        foreach (var prefix in new[] { "la m", "la mai", "la maizon", "la maison" })
        {
            var (q, mark, shown, _) = Bar(prefix, training: true);
            Assert.Equal(BarQuery.None, q);
            Assert.Equal(SpellingMark.None, mark);   // « maison » being typed: no ✓ while typing
            Assert.False(shown);
        }
        // not in training: the bar, and ✓ on « maison » being typed
        var (q1, mark1, shown1, _) = Bar("la maison", training: false);
        Assert.Equal(BarQuery.Predict, q1);
        Assert.Equal(SpellingMark.Known, mark1);
        Assert.True(shown1);
    }

    [Theory]
    [InlineData("la maizon ", SpellingMark.SoundsLike)]
    [InlineData("la maison ", SpellingMark.Known)]      // ✓ alone (D12 amended for training)
    [InlineData("la zorglub ", SpellingMark.Unknown)]
    [InlineData("la maison,", SpellingMark.Known)]      // punctuation finishes the word too
    [InlineData("la maison.", SpellingMark.Known)]      // a sentence end (the sentence echo reads the whole sentence)
    public void A_Finished_Word_Shows_Its_Marker_Alone(string text, SpellingMark expected)
    {
        var (q, mark, shown, _) = Bar(text, training: true);
        Assert.Equal(BarQuery.None, q);                  // no next word
        Assert.Equal(expected, mark);
        Assert.True(shown);
        // not in training: ✓ alone stays hidden (D12 Q10)
        var (_, m0, shown0, _) = Bar(text, training: false);
        Assert.Equal(expected, m0);
        Assert.Equal(expected != SpellingMark.Known, shown0);
    }

    [Fact]
    public void The_Next_Letter_Clears_The_Marker()
    {
        var (_, _, _, t) = Bar("la maizon ", training: true);
        var (q, mark, shown, _) = Bar("e", training: true, t);
        Assert.Equal(BarQuery.None, q);
        Assert.Equal(SpellingMark.None, mark);
        Assert.False(shown);
    }

    [Fact]
    public void Sound_Alike_List_Then_The_Chosen_Word_Replaces_The_Pupils_Word()
    {
        var (_, mark, _, t) = Bar("la maizon ", training: true);
        Assert.Equal(SpellingMark.SoundsLike, mark);
        Assert.True(KeyboardPolicy.MarkActs(mark));                 // F9 / click open the list as today (decision 3)
        Assert.Contains("maison", _e.Check("maizon").Candidates);
        Assert.True(t.CanCorrect("maizon", out char sep));          // the replacement path of 0.8.3, unchanged
        Assert.Equal(' ', sep);
        t.CorrectFinished("maizon", "maison");
        Assert.Equal("maison", t.Finished!.Value.Word);
        // after the replacement the finished word is ✓ — shown alone in training
        var (q, after, shown, _) = Bar("", training: true, t);
        Assert.Equal(BarQuery.None, q);
        Assert.Equal(SpellingMark.Known, after);
        Assert.True(shown);
    }

    // ---- Réglages

    [Fact]
    public void Settings_Display_Greys_N_And_Shows_The_Echo_Included()
    {
        var on = TrainingControls.For(training: true, speakWords: false, false, false, false, false);
        Assert.False(on.MinLettersEnabled);
        Assert.True(on.MinLettersNote);
        Assert.True(on.SpeakWordsChecked);     // shown ticked (the profile's false is kept)
        Assert.False(on.SpeakWordsEnabled);
        Assert.True(on.SpeakWordsNote);
        Assert.True(on.TrainingEnabled);
        Assert.False(on.TrainingLockNote);
        var off = TrainingControls.For(training: false, speakWords: false, false, false, false, false);
        Assert.True(off.MinLettersEnabled);
        Assert.False(off.MinLettersNote);
        Assert.False(off.SpeakWordsChecked);   // the profile's own value again
        Assert.True(off.SpeakWordsEnabled);
        Assert.False(off.SpeakWordsNote);
        // machine locks keep their control disabled
        var locks = TrainingControls.For(training: false, speakWords: true, false, false, minLettersLocked: true, speakWordsLocked: true);
        Assert.False(locks.MinLettersEnabled);
        Assert.False(locks.SpeakWordsEnabled);
        Assert.True(locks.SpeakWordsChecked);
    }

    [Fact]
    public void Settings_Training_Box_Disabled_By_Its_Lock_Or_The_Indicator_Locked_Off()
    {
        var a = TrainingControls.For(false, true, trainingLocked: true, spellingLockedOff: false, false, false);
        Assert.False(a.TrainingEnabled);
        Assert.True(a.TrainingLockNote);
        var b = TrainingControls.For(false, true, trainingLocked: false, spellingLockedOff: true, false, false);
        Assert.False(b.TrainingEnabled);
        Assert.True(b.TrainingLockNote);
    }

    [Fact]
    public void Settings_Training_Access_Key_Is_Free_On_The_Words_Tab()
    {
        // the « Mots » tab is built in code: its access keys are the training box, the indicator, the word editor's and the
        // window's Enregistrer
        char Key(string s) => char.ToLowerInvariant(s[s.IndexOf('_') + 1]);
        var others = new[] { Strings.SpellingIndicatorLabel, Strings.WordSave, Strings.WordSearch, Strings.Save }.Select(Key).ToList();
        Assert.Equal('m', Key(Strings.TrainingLabel));
        Assert.DoesNotContain(Key(Strings.TrainingLabel), others);
    }

    [Fact]
    public void Tray_Says_Training()
    {
        Assert.Equal("Pépite (Léa) — mode entraînement", Strings.TrayText(false, null, "Léa", training: true));
        Assert.Equal("Pépite — mode entraînement", Strings.TrayText(false, null, null, training: true));
        Assert.Equal(Strings.TrayPaused, Strings.TrayText(true, null, null, training: true));   // paused wins
        Assert.Equal(Strings.TrayActive, Strings.TrayText(false, null));
    }

    [Fact]
    public void Help_Topic()
    {
        Assert.Equal(HelpTopic.SettingsTraining, HelpLinks.ForSettings("entrainement", wordsTab: true));
        Assert.Equal((@"aide\enseignants.html", @"aide\aller\enseignants-entrainement.html"), HelpLinks.Target(HelpTopic.SettingsTraining));
    }
}
