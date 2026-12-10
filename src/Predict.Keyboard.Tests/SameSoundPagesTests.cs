using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Predict.Core;
using Xunit;

namespace Predict.Keyboard.Tests;

/// <summary>0.12.0 (teacher feedback I6, D39): the arrows ◀ ▶ of the same-sound pages — the engine's
/// <see cref="PredictionEngine.SameSoundMore"/> (a fixture database for the rules, the real databases for « sin »), the pure
/// <see cref="BarPages"/>, F9 / Maj+F9 (<see cref="KeyboardPolicy.F9Action"/>), when a bar or a list may page
/// (<see cref="KeyboardPolicy.BarPagesFor"/>), the arrows' look and widths, and <c>words.sameSoundPages</c>.</summary>
public class SameSoundPagesTests : IDisposable
{
    private static JsonObject J(string s) => JsonNode.Parse(s)!.AsObject();

    private readonly string _db = Path.Combine(Path.GetTempPath(), "samesoundpages-" + Guid.NewGuid().ToString("N") + ".sqlite");
    private readonly PredictionEngine _e;

    public SameSoundPagesTests()
    {
        using (var con = new SqliteConnection($"Data Source={_db}"))
        {
            con.Open();
            using var cmd = con.CreateCommand();
            cmd.CommandText =
                "CREATE TABLE words (ortho TEXT, phon TEXT, freq REAL);" +
                "INSERT INTO words VALUES ('saint','s5',100),('sein','s5',90),('sain','s5',50),('ceint','s5',8),('seing','s5',0.4)," +
                "('singe','s5Z',300),('sinon','sin§',500),('sincère','s5sER',200),('signe','siN',400),('le','l°',18000),('un','1',20000);" +
                "CREATE TABLE bigrams (prev TEXT, word TEXT, c INTEGER);" +
                "INSERT INTO bigrams VALUES ('le','sein',60),('un','saint',60);";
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

    private static string[] Words(IReadOnlyList<Suggestion> s) => s.Select(x => x.Word).ToArray();

    /// <summary>Page 1 (Predict at bar <paramref name="bar"/>) and the next pages' words.</summary>
    private static (string[] Page1, string[] More) Pages(PredictionEngine e, string typed, string? ctx, int bar)
    {
        var keep = e.ExactBar;
        try
        {
            e.ExactBar = bar;
            var c = ctx is null ? null : ctx.Split(' ');
            var page1 = Words(e.Predict(typed, c, bar + 3, ctx is null)).Take(bar).ToArray();
            return (page1, Words(e.SameSoundMore(typed, c, page1, ctx is null)));
        }
        finally { e.ExactBar = keep; }
    }

    // ---- the engine (fixture)

    [Fact]
    public void Sin_At_Two_Words_Reaches_The_Whole_Group_Without_Repeats()
    {
        var (p1, more) = Pages(_e, "sin", "le", 2);
        var all = p1.Concat(more).ToArray();
        foreach (var w in new[] { "saint", "sein", "sain", "ceint" }) Assert.Contains(w, all);
        Assert.Equal(all.Length, all.Distinct(StringComparer.OrdinalIgnoreCase).Count());   // nothing twice
        Assert.DoesNotContain("seing", more);    // under the group's floor
        Assert.DoesNotContain("singe", more);    // only begins like the letters: no filler
        Assert.DoesNotContain("sinon", more);
        Assert.Empty(more.Intersect(p1));
    }

    [Fact]
    public void The_Visible_Words_Are_Never_Offered_Again()
    {
        var more = Words(_e.SameSoundMore("sain", new[] { "il" }, new[] { "SAINT", "sain" }, false));
        Assert.DoesNotContain("saint", more);   // any case
        Assert.DoesNotContain("sain", more);    // the typed word, shown on page 1
        Assert.Contains("sein", more);
        Assert.Contains("ceint", more);
    }

    [Fact]
    public void A_Typed_Word_Trimmed_Off_Page_One_Comes_Back_On_Page_Two()
    {
        // review I6 B1: an exact typed word pinned in the bar but trimmed off by the arrows (« le ver », XL, 4 words) is on
        // no page unless the next pages hold it
        var more = Words(_e.SameSoundMore("sain", new[] { "il" }, new[] { "saint" }, false));
        Assert.Contains("sain", more);
        Assert.DoesNotContain("saint", more);
    }

    [Fact]
    public void Nothing_When_Off_Under_Three_Letters_Or_After_A_Capital_Inside_A_Sentence()
    {
        var keep = _e.SameSoundMode;
        try
        {
            _e.SameSoundMode = SameSoundPlacement.Off;
            Assert.Empty(_e.SameSoundMore("sin", null, Array.Empty<string>(), true));
        }
        finally { _e.SameSoundMode = keep; }
        Assert.Empty(_e.SameSoundMore("si", null, Array.Empty<string>(), true));
        Assert.Empty(_e.SameSoundMore("", null, Array.Empty<string>(), true));
        Assert.Empty(_e.SameSoundMore("Sin", new[] { "le" }, Array.Empty<string>(), false));   // a name is asked for
        Assert.NotEmpty(_e.SameSoundMore("Sin", null, Array.Empty<string>(), true));            // a sentence start says nothing
        Assert.Empty(_e.SameSoundMore("sin", null, Array.Empty<string>(), true, max: 0));
        Assert.Equal(2, _e.SameSoundMore("sin", null, Array.Empty<string>(), true, max: 2).Count);
    }

    [Fact]
    public void Excluded_And_Teacher_Words_Are_Never_Offered()
    {
        var keep = _e.Excluded;
        try
        {
            _e.Excluded = keep.WithExtra(new[] { "ceint" }, _e);
            var more = Words(_e.SameSoundMore("sin", null, Array.Empty<string>(), true));
            Assert.DoesNotContain("ceint", more);
            Assert.Contains("saint", more);
            _e.Excluded = keep;
            WordListService.EngineExclusions(_e, null)(new[] { "sain" });   // the teacher's « Mots à ne jamais proposer »
            more = Words(_e.SameSoundMore("sin", null, Array.Empty<string>(), true));
            Assert.DoesNotContain("sain", more);
            Assert.Contains("ceint", more);
            Assert.Equal(0, _e.ExcludedLate);   // left out at the source, not by the safety net
        }
        finally { _e.Excluded = keep; }
    }

    [Fact]
    public void Same_Sound_Personal_Words_Are_Offered_Others_Not()
    {
        var keep = _e.User;
        try
        {
            _e.User = UserLexicon.Build(new[] { new UserWord("Sinh"), new UserWord("sinusite") });
            var more = Words(_e.SameSoundMore("sin", null, Array.Empty<string>(), true));
            Assert.Contains("Sinh", more);            // its fold is the letters' (owner Q-D, as decision 2 below N)
            Assert.DoesNotContain("sinusite", more);  // only begins like them
        }
        finally { _e.User = keep; }
    }

    [Fact]
    public void Predict_And_The_Below_Path_Are_Unchanged_By_The_Pages()
    {
        var p = Words(_e.Predict("sin", new[] { "le" }, 8));
        var below = Words(_e.PredictSameSoundOnly("sin", new[] { "le" }, 8));
        var next = Words(_e.PredictNext(new[] { "le" }, 8));
        for (int i = 0; i < 3; i++) _ = _e.SameSoundMore("sin", new[] { "le" }, new[] { "sinon" }, false);
        Assert.Equal(p, Words(_e.Predict("sin", new[] { "le" }, 8)));
        Assert.Equal(below, Words(_e.PredictSameSoundOnly("sin", new[] { "le" }, 8)));
        Assert.Equal(next, Words(_e.PredictNext(new[] { "le" }, 8)));
        // the below-N list asked for more words (the keyboard's next pages) starts with the bar asked without them
        Assert.Equal(below, Words(_e.PredictSameSoundOnly("sin", new[] { "le" }, 8 + 12)).Take(below.Length));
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

    [RealGrammarFact]
    public void Real_Sin_At_Two_Words_Pages_Saint_Sein_Sain_Ceint_One_Per_Lemma()
    {
        lock (Gate)
        {
            var e = Data.Value;
            foreach (var ctx in new[] { null, "le", "un", "il est" })
            {
                var (p1, more) = Pages(e, "sin", ctx, 2);
                var all = p1.Concat(more).ToArray();
                foreach (var w in new[] { "saint", "sein", "sain", "ceint" }) Assert.Contains(w, all);
                Assert.Equal(all.Length, all.Distinct(StringComparer.OrdinalIgnoreCase).Count());
                Assert.DoesNotContain("seins", more);   // its lemma has a tile already
                Assert.All(more, w => Assert.False(e.Excluded.IsExcluded(w)));
            }
            Assert.Equal(0, e.ExcludedLate);
        }
    }

    // ---- BarPages (pure)

    private static Suggestion S(string w) => new(w, 0, MatchKind.Phonetic);
    private static List<Suggestion> L(params string[] w) => w.Select(S).ToList();

    [Fact]
    public void Pages_Split_Cap_At_Three_And_Never_Repeat_Page_One()
    {
        var page1 = L("sinon", "sein", "saint");
        var p = BarPages.Build(page1, 3, L("saint", "SEIN", "sain", "ceint", "a", "b", "c", "d", "e", "f"), 3)!;
        Assert.Equal(3, p.Count);
        Assert.Same(page1, p.Current);                                   // page 1 is the very list (bound corrections)
        Assert.True(p.Next()); Assert.Equal(new[] { "sain", "ceint", "a" }, p.Current.Select(x => x.Word));
        Assert.True(p.Next()); Assert.Equal(new[] { "b", "c", "d" }, p.Current.Select(x => x.Word));   // cap: e, f dropped
        Assert.Null(BarPages.Build(page1, 3, L("sein", "Saint"), 3));    // nothing new: no arrows
        Assert.Null(BarPages.Build(page1, 3, L(), 3));
        Assert.Null(BarPages.Build(page1, 3, L("x"), 0));
        Assert.Equal(2, BarPages.Build(page1, 3, L("x"), 3)!.Count);
    }

    [Fact]
    public void Trimmed_Words_Of_Page_One_Go_To_Page_Two_And_The_Typed_Word_Never_Repeats()
    {
        // a below-N list of 5 trimmed to 2 tiles: the rest is the list after them (the pinned typed word « sin » shown on
        // page 1 is never offered again)
        var list = L("sin", "saint", "sein", "sain", "ceint");
        var p = BarPages.Build(list, 2, list.Skip(2).Append(S("SIN")).ToList(), 2)!;
        Assert.Equal(3, p.Count);
        p.Next(); Assert.Equal(new[] { "sein", "sain" }, p.Current.Select(x => x.Word));
        p.Next(); Assert.Equal(new[] { "ceint" }, p.Current.Select(x => x.Word));
    }

    [Fact]
    public void The_Exact_Typed_Word_Trimmed_By_The_Arrows_Is_On_Page_Two()
    {
        // review I6 B1 + B7 (« le ver », 4 words, XL): « ver » pinned last on page 1, trimmed when the arrows came; the pages
        // are rebuilt for the tiles shown and SameSoundMore of those tiles holds « ver » again
        var page1 = L("vers", "verre", "vert", "ver");
        var p = BarPages.Build(page1, 3, L("ver", "vair"), 3)!;
        p.Next();
        Assert.Equal(new[] { "ver", "vair" }, p.Current.Select(x => x.Word));
        Assert.Null(BarPages.Build(page1, 4, L("ver"), 4));   // shown on page 1: never again, no arrows for nothing
    }

    [Fact]
    public void Next_Wraps_From_The_Last_Page_Prev_Stops_On_Page_One()
    {
        // owner 2026-12-10: ▶ is ⟲ on the last page (F9 always acts, a child who only uses F9 never gets stuck)
        var p = BarPages.Build(L("a", "b"), 2, L("c", "d", "e"), 2)!;
        Assert.False(p.CanPrev); Assert.False(p.AtLast);
        Assert.False(p.Prev()); Assert.Equal(0, p.Index);
        Assert.True(p.Next()); Assert.True(p.CanPrev); Assert.False(p.AtLast);
        Assert.True(p.Next()); Assert.True(p.AtLast); Assert.Equal(2, p.Index);
        Assert.True(p.Next()); Assert.Equal(0, p.Index);              // ⟲ back to page 1
        Assert.True(p.Next()); Assert.True(p.Prev()); Assert.Equal(0, p.Index);
    }

    [Fact]
    public void A_Page_Trimmed_To_Fit_Moves_Its_Last_Words_To_The_Next_Page()
    {
        var p = BarPages.Build(L("a", "b", "c"), 3, L("d", "e", "f", "g", "h", "i"), 3)!;
        Assert.False(p.Retrim(2));                                     // page 1: its trimmed words are already on page 2
        p.Next();
        Assert.False(p.Retrim(3));                                     // nothing trimmed
        Assert.True(p.Retrim(1));                                      // only « d » fits: e, f go on
        Assert.Equal(new[] { "d" }, p.Current.Select(x => x.Word));
        Assert.Equal(4, p.Count);
        p.Next(); Assert.Equal(new[] { "e", "f", "g" }, p.Current.Select(x => x.Word));
        p.Next(); Assert.Equal(new[] { "h", "i" }, p.Current.Select(x => x.Word));
        p.Next(); Assert.Equal(0, p.Index);                            // nothing lost, ⟲ as before
    }

    [Theory]
    [InlineData(8, 6, 6)]    // 8 slots, the marker's 6 candidates: page 1 as before 0.12.0, the extras from page 2
    [InlineData(4, 6, 4)]
    [InlineData(7, 3, 3)]
    [InlineData(2, 0, 0)]
    public void Sound_Alike_Page_One_Is_The_List_As_Before(int slots, int baseCount, int expected) =>
        Assert.Equal(expected, KeyboardPolicy.SoundAlikePageOne(slots, baseCount));

    [Fact]
    public void Names_Label_And_Announcement()
    {
        var p = BarPages.Build(L("a", "b"), 2, L("sain", "ceint", "x"), 2)!;
        Assert.Equal("1/3", p.Label);
        Assert.Equal("Page suivante, 1 sur 3", p.NextName);
        Assert.Equal("Page précédente", BarPages.PrevName);
        p.Next();
        Assert.Equal("2/3", p.Label);
        Assert.Equal("Page 2 sur 3 : sain, ceint", p.Announcement(8));
        Assert.Equal("Page 2 sur 3 : sain", p.Announcement(1));          // the words on screen only
        p.Next();
        Assert.Equal("Revenir à la première page, 3 sur 3", p.NextName);   // ⟲
        Assert.Equal(PagerLook.WrapGlyph, PagerLook.NextGlyph(2, 3));
        Assert.Equal(PagerLook.NextChevron, PagerLook.NextGlyph(1, 3));
        p.Next();
        Assert.Equal("Page 1 sur 3 : a, b", p.Announcement(8));
    }

    [Fact]
    public void The_Correction_Follows_The_Page_And_The_Negation_Group_Stays_On_Page_One()
    {
        // the « ne » list: the group tile first, then the ≈ words; a group bound to page 1 matches only page 1
        var page1 = L("ne veut pas", "pas", "pa");
        var full = page1.Concat(L("pat", "pâte")).ToList();
        var p = BarPages.Build(page1, 3, full.Skip(3).ToList(), 3)!;
        var fix = new SoundAlikeCorrection.Target("pa", ' ', 5, (IntPtr)7, page1);
        Assert.Equal(fix, p.Rebind(fix));
        p.Next();
        Assert.DoesNotContain("ne veut pas", p.Current.Select(x => x.Word));
        var on2 = p.Rebind(fix)!;
        Assert.Same(p.Current, on2.List);
        Assert.Equal(("pa", ' ', 5L, (IntPtr)7), (on2.Word, on2.Sep, on2.Version, on2.Fg));
        p.Prev();
        Assert.Same(page1, p.Rebind(fix)!.List);
        Assert.Null(p.Rebind(null));
    }

    // ---- F9 / Maj+F9 (the hook, O(1))

    [Theory]
    //          pager  mark   keys   ctrl   alt    shift  expected
    [InlineData(true,  false, true,  false, false, false, "Page")]       // on the last page too: ⟲ back to page 1
    [InlineData(true,  true,  true,  false, false, false, "Page")]       // the arrows win over the marker
    [InlineData(true,  false, true,  false, false, true,  "PrevPage")]
    [InlineData(true,  true,  true,  false, false, true,  "PrevPage")]
    [InlineData(true,  true,  true,  true,  false, false, "Pass")]       // Ctrl+F9 / Alt+F9: the application's
    [InlineData(true,  true,  true,  false, true,  false, "Pass")]
    [InlineData(true,  false, true,  true,  false, true,  "Pass")]
    [InlineData(true,  true,  false, false, false, false, "Pass")]       // keys off
    [InlineData(true,  false, false, false, false, true,  "Pass")]
    [InlineData(false, true,  true,  false, false, false, "Marker")]
    [InlineData(false, true,  true,  false, false, true,  "Pass")]       // Maj+F9 without arrows: as before 0.12.0
    [InlineData(false, false, true,  false, false, false, "Pass")]
    [InlineData(false, false, true,  false, false, true,  "Pass")]
    [InlineData(false, true,  false, false, false, false, "Pass")]
    [InlineData(false, true,  true,  true,  false, false, "Pass")]
    public void F9_Truth_Table(bool pager, bool mark, bool keys, bool ctrl, bool alt, bool shift, string expected) =>
        Assert.Equal(expected, KeyboardPolicy.F9Action(pager, mark, keys, ctrl, alt, shift).ToString());

    // ---- which bars and lists page

    [Theory]
    [InlineData("Predict", false, false, true, true, false, 3, true)]
    [InlineData("SameSoundOnly", false, false, true, true, false, 3, true)]   // below N too (owner Q-A)
    [InlineData("Next", false, false, true, true, false, 3, false)]           // never a next word
    [InlineData("AfterHyphen", true, true, true, true, false, 3, false)]      // never after « head- »
    [InlineData("Predict", true, false, true, true, false, 3, false)]
    [InlineData("Predict", false, true, true, true, false, 3, false)]         // nor after a typed hyphen
    [InlineData("None", false, false, true, true, false, 0, false)]           // « Mode entraînement » while typing
    [InlineData("Predict", false, false, false, true, false, 3, false)]       // the setting off
    [InlineData("Predict", false, false, true, false, false, 3, false)]       // SameSoundMode Off
    [InlineData("Predict", false, false, true, true, true, 3, false)]         // reading
    [InlineData("Predict", false, false, true, true, false, 0, false)]        // no word
    public void Which_Bars_Page(string q, bool afterHead, bool hyphen, bool setting, bool sameSoundOn, bool reading, int shown, bool expected) =>
        Assert.Equal(expected, KeyboardPolicy.BarPagesFor(Enum.Parse<BarQuery>(q), afterHead, hyphen, setting, sameSoundOn, reading, shown));

    [Fact]
    public void The_Sound_Alike_Lists_Page_In_Training_Too()
    {
        // the ≈ and « ne » lists follow the setting alone (owner Q-C: « Mode entraînement » included)
        Assert.True(KeyboardPolicy.ListPages(setting: true, sameSoundOn: true, reading: false));
        Assert.False(KeyboardPolicy.ListPages(false, true, false));
        Assert.False(KeyboardPolicy.ListPages(true, false, false));
        Assert.False(KeyboardPolicy.ListPages(true, true, true));
    }

    [Fact]
    public void A_Page_Flip_Drops_The_Ring()
    {
        // a flip rebuilds the bar: the ringed word is no longer at its index, so the ring goes (a flip never confirms)
        var l = new ListenFirst();
        l.Press(1, "sein", 4, (IntPtr)9);
        Assert.True(l.Armed);
        Assert.Null(l.KeepAfterRebuild(new[] { "sain", "ceint" }, 2, 4, (IntPtr)9));
        Assert.False(l.Armed);
    }

    // ---- look and layout

    [Fact]
    public void Arrows_Are_At_Least_24_Dip_And_Grow_With_The_Size()
    {
        var w = new[] { BarSize.S, BarSize.M, BarSize.L, BarSize.XL }.Select(s => BarMetrics.For(s).PagerDip).ToArray();
        Assert.Equal(new double[] { 28, 36, 44, 52 }, w);
        Assert.All(w, x => Assert.True(x >= 24));                          // WCAG 2.2 SC 2.5.8, per arrow
        foreach (var s in new[] { BarSize.S, BarSize.M, BarSize.L, BarSize.XL })
            Assert.True(BarMetrics.For(s).TileHeight(false, false) >= 24);
    }

    [Fact]
    public void Arrow_Colours_Are_Visible()
    {
        Assert.True(MarkerLook.Contrast(PagerLook.Outline, MarkerLook.BarBackground) >= 3);   // SC 1.4.11
        Assert.True(MarkerLook.Contrast(PagerLook.Ink, PagerLook.Fill) >= 4.5);
        Assert.NotEqual(PluralLook.BadgeFill, PagerLook.Fill);                                // not the plural « + » disc
        Assert.NotEqual(PagerLook.NextChevron, PagerLook.PrevChevron);
    }

    [Fact]
    public void The_Two_Arrows_Count_In_The_Fixed_Width()
    {
        int[] words = { 100, 100, 100 };
        Assert.Equal(3, BarPlacement.WordsThatFit(40, words, 340));
        Assert.Equal(2, BarPlacement.WordsThatFit(40 + 2 * 36, words, 340));            // ◀ ▶ at M: one word less
        Assert.Equal(1, BarPlacement.WordsThatFit(40 + 2 * 52, new[] { 400 }, 300));     // the first word always stays
    }

    // ---- the setting

    [Fact]
    public void Setting_Default_On_Absent_On_And_Saved()
    {
        Assert.True(new AppSettings().SameSoundPages);
        Assert.True(AppSettings.FromJson(null).SameSoundPages);
        Assert.True(AppSettings.FromJson(J(@"{""words"":{""count"":5}}")).SameSoundPages);   // a file from before 0.12.0
        Assert.False(AppSettings.FromJson(J(@"{""words"":{""sameSoundPages"":false}}")).SameSoundPages);
        Assert.False((bool)(new AppSettings() with { SameSoundPages = false }).ToJson()["words"]!["sameSoundPages"]!);
        Assert.Contains("same-sound-pages off", SettingsService.Describe(new AppSettings() with { SameSoundPages = false }));
    }

    [Fact]
    public void Setting_Is_Inherited_From_Class_And_Lockable()
    {
        var cls = J(@"{""words"":{""sameSoundPages"":false}}");
        Assert.False(SettingsLayering.Merge(null, cls, null, null, null).Effective.SameSoundPages);
        Assert.True(SettingsLayering.Merge(null, cls, J(@"{""words"":{""sameSoundPages"":true}}"), null, null).Effective.SameSoundPages);
        var (eff, locked) = SettingsLayering.Merge(null, cls, J(@"{""words"":{""sameSoundPages"":true}}"), null, J(@"{""words"":{""sameSoundPages"":false}}"));
        Assert.False(eff.SameSoundPages);
        Assert.True(Json.IsLocked(locked, "words.sameSoundPages"));
        int code = MachineLayer.Check("x.json", _ => @"{""schema"":1,""locked"":{""words"":{""sameSoundPages"":false}}}", out var msg);
        Assert.Equal(MachineLayer.CheckValid, code);
        Assert.Contains("words.sameSoundPages", msg);
    }
}
