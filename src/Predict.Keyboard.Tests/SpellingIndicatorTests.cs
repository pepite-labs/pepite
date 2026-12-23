using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Predict.Core;
using Xunit;

namespace Predict.Keyboard.Tests;

/// <summary>Plan 10B: the spelling indicator — the engine's <c>Check</c> (known / sounds like / unknown, personal words),
/// the pure rules of <see cref="SpellingIndicator"/> (what is never marked), the tracker's finished word (the same as the
/// Eval scanner on every case of spelling-cases.json), the setting (default, round trip, machine lock, « Classe » layer)
/// and the bar geometry with the marker.</summary>
public class SpellingIndicatorTests : IDisposable
{
    private readonly string _db = Path.Combine(Path.GetTempPath(), "spell-" + Guid.NewGuid().ToString("N") + ".sqlite");
    private readonly PredictionEngine _e;

    private static readonly (string W, string Phon, double F)[] Words =
    {
        ("maison", "mEz§", 400), ("maisons", "mEz§", 90), ("mais", "mE", 5000), ("mai", "mE", 50), ("école", "ekOl", 200),
        ("femme", "fam", 500), ("pomme", "pOm", 60), ("paume", "pom", 10), ("le", "l°", 20000), ("la", "la", 18000),
        ("l", "l", 900), ("vert", "vER", 60), ("ver", "vER", 10), ("chat", "Sa", 300), ("pierre", "pjER", 80),
        ("ma", "ma", 2000), ("je", "Z°", 20000),
    };

    public SpellingIndicatorTests()
    {
        using (var con = new SqliteConnection($"Data Source={_db}"))
        {
            con.Open();
            using var cmd = con.CreateCommand();
            cmd.CommandText = "CREATE TABLE words (ortho TEXT, phon TEXT, freq REAL)";
            cmd.ExecuteNonQuery();
            foreach (var (w, p, f) in Words)
            {
                cmd.CommandText = "INSERT INTO words VALUES ($o, $p, $f)";
                cmd.Parameters.Clear();
                cmd.Parameters.AddWithValue("$o", w);
                cmd.Parameters.AddWithValue("$p", p);
                cmd.Parameters.AddWithValue("$f", f);
                cmd.ExecuteNonQuery();
            }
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

    // ------------------------------------------------------------------ engine Check

    [Fact]
    public void Check_Known_SoundsLike_Unknown()
    {
        Assert.Equal(SpellingStatus.Known, _e.Check("maison").Status);
        Assert.Equal(SpellingStatus.Known, _e.Check("Maison").Status);           // case does not matter
        var z = _e.Check("maizon");                                               // same whole sound key
        Assert.Equal(SpellingStatus.SoundsLike, z.Status);
        Assert.Equal("maison", z.Candidate);                                      // the most frequent first
        Assert.Contains("maisons", z.Candidates);
        var e = _e.Check("ecole");                                                // accents missing
        Assert.Equal(SpellingStatus.SoundsLike, e.Status);
        Assert.Equal("école", e.Candidate);
        Assert.Equal("femme", _e.Check("famme").Candidate);                       // Lexique pronunciation key
        Assert.Equal(SpellingStatus.Unknown, _e.Check("xqzt").Status);
        Assert.Equal(SpellingStatus.Unknown, _e.Check("maisn").Status);           // a typo is not a sound-alike
        Assert.Equal(SpellingStatus.Unknown, _e.Check("").Status);
        Assert.Equal(SpellingStatus.Known, _e.Check("ver").Status);               // a homophone that is a real word stays known
    }

    [Fact]
    public void Check_Personal_Words_And_Mes_Fautes()
    {
        Assert.Equal(SpellingStatus.Unknown, _e.Check("Vésuve").Status);
        _e.User = UserLexicon.Build(new[] { new UserWord("Vésuve"), new UserWord("zorglub") }, new[] { new SpellingFix("pome", "pomme") });
        try
        {
            Assert.Equal(SpellingStatus.Known, _e.Check("Vésuve").Status);       // a personal word is known
            Assert.Equal(SpellingStatus.Known, _e.Check("zorglub").Status);
            var v = _e.Check("Vesuve");                                           // its accent missing: sounds like it
            Assert.Equal(SpellingStatus.SoundsLike, v.Status);
            Assert.Equal("Vésuve", v.Candidate);
            Assert.Equal("pomme", _e.Check("pome").Candidate);                    // « Mes fautes » first
            // a « Classe » word hidden by the pupil is not in the snapshot: not a personal word any more
            _e.User = UserLexicon.Build(new[] { new UserWord("Vésuve") });
            Assert.Equal(SpellingStatus.Unknown, _e.Check("zorglub").Status);
        }
        finally { _e.User = UserLexicon.Empty; }
    }

    // ------------------------------------------------------------------ the pure rules

    private SpellingMark Fin(string w, char before = ' ', char after = ' ', string? prev = "la", bool start = false, bool digit = false, bool split = false,
                             char then = '\0') =>
        SpellingIndicator.Finished(new FinishedWord(w, before, after, prev, start, digit, split, then), x => _e.Check(x));

    [Fact]
    public void A_Word_Finished_By_A_Dot_Or_Colon_Is_Only_Green_Until_A_Space()
    {
        Assert.Equal(SpellingMark.None, Fin("xqzt", after: '.'));                 // « www. »: maybe an address
        Assert.Equal(SpellingMark.None, Fin("maizon", after: ':'));               // « https: »
        Assert.Equal(SpellingMark.None, Fin("xqzt", after: ':', then: '/'));      // « http:// »
        Assert.Equal(SpellingMark.Known, Fin("maison", after: '.'));              // ✓ at once
        Assert.Equal(SpellingMark.SoundsLike, Fin("maizon", after: '.', then: ' '));   // a space follows: judged in full
        Assert.Equal(SpellingMark.Unknown, Fin("xqzt", after: '.', then: '\n'));
        Assert.False(SpellingIndicator.IsWordChar('\u00F7'));                     // ÷ is not a letter
        Assert.True(SpellingIndicator.IsWordChar('\u00F8') && SpellingIndicator.IsWordChar('\u00E9'));
    }

    [Fact]
    public void A_Fragment_After_An_Unread_Jump_Is_Not_Marked()
    {
        // keys-only host: « Le chev| », a click (Reset, the read fails), then « al␣ »: « al » is a fragment
        var t = new WordTracker();
        foreach (var c in "Le chev") t.Type(c);
        t.Reset();
        foreach (var c in "al") t.Type(c);
        Assert.True(t.Typing!.Value.Split);
        t.Type(' ');
        Assert.True(t.Finished!.Value.Split);
        Assert.Equal(SpellingMark.None, SpellingIndicator.Finished(t.Finished.Value, x => _e.Check(x)));
        foreach (var c in "maizon ") t.Type(c);                                   // the next word's start is known
        Assert.Equal(SpellingMark.SoundsLike, SpellingIndicator.Finished(t.Finished!.Value, x => _e.Check(x)));
        // a word whose start a read gave is whole
        t.Reset();
        t.Seed("mai", Array.Empty<string>(), 0, "", '\0', "uia");
        foreach (var c in "zon ") t.Type(c);
        Assert.False(t.Finished!.Value.Split);
        Assert.Equal("maizon", t.Finished.Value.Word);
    }

    /// <summary>The ✓ of the word being typed, as the controller asks it.</summary>
    private SpellingMark TypingMark(WordTracker t)
    {
        var w = t.Typing!.Value;
        return SpellingIndicator.Typing(w, x => _e.KnowsForMark(x, w.SentenceStart));
    }

    [Fact]
    public void A_Capitalised_Known_Word_At_A_Sentence_Start_Is_Green()
    {
        // fix-first-word (owner 2026-12-10): the capital is not why « Ma » had no ✓ — a known word at a seeded sentence start
        // is ✓ while typing and once finished, also after « . »
        foreach (var w in new[] { "Ma", "Le", "La", "Je", "Maison" })
        {
            var t = new WordTracker();
            t.Seed("", Array.Empty<string>(), 0, "", '\0', "win32", atSentenceStart: true);
            foreach (var c in w) t.Type(c);
            Assert.True(t.Typing!.Value.SentenceStart);
            Assert.Equal(SpellingMark.Known, TypingMark(t));
            t.Type(' ');
            Assert.Equal(SpellingMark.Known, SpellingIndicator.Finished(t.Finished!.Value, x => _e.Check(x)));
            foreach (var c in "chat. " + w) t.Type(c);                                  // the next sentence
            Assert.Equal(SpellingMark.Known, TypingMark(t));
            t.Type(' ');
            Assert.Equal(SpellingMark.Known, SpellingIndicator.Finished(t.Finished!.Value, x => _e.Check(x)));
        }
    }

    [Fact]
    public void The_First_Word_After_An_Unseeded_Reset_Has_No_Mark_Until_A_Read_Seeds_It()
    {
        // the owner's report: Pause → Reprendre (or Pépite started with Notepad in front) reset the tracker with no read, so
        // « Ma » was a fragment (unknown start) and never marked; the controller now reads there (seed only), which gives
        // its start
        var t = new WordTracker();
        t.Reset();
        foreach (var c in "Ma") t.Type(c);
        Assert.True(t.Typing!.Value.Split);
        Assert.Equal(SpellingMark.None, TypingMark(t));
        t.Reset();
        t.Seed("", Array.Empty<string>(), 0, "", '\0', "win32", atSentenceStart: true);   // the resume / start read
        foreach (var c in "Ma") t.Type(c);
        Assert.False(t.Typing!.Value.Split);
        Assert.Equal(SpellingMark.Known, TypingMark(t));
        t.Type(' ');
        Assert.Equal(SpellingMark.Known, SpellingIndicator.Finished(t.Finished!.Value, x => _e.Check(x)));
        // « . Maizon␣ » after a seeded start: still ≈
        foreach (var c in "chat. Maizon ") t.Type(c);
        Assert.Equal(SpellingMark.SoundsLike, SpellingIndicator.Finished(t.Finished!.Value, x => _e.Check(x)));
    }

    [Fact]
    public void A_Read_Of_An_Empty_Field_Seeds_A_Sentence_Start_And_The_First_Word_Is_Marked()
    {
        // owner 2026-12-10: « the read succeeded, the field is empty » is not « the app cannot be read ». The win32 / UIA / IA2
        // reads give this context for an empty document (caret 0, nothing before or after): valid, empty, start of the text
        foreach (var ctx in new[] { ContextExtractor.Extract("", 0, false, false), ContextExtractor.ExtractAround("", "", false, false) })
        {
            Assert.True(ctx.Valid);
            Assert.Equal("", ctx.Prefix);
            Assert.Empty(ctx.Context);
            Assert.True(ctx.AtSentenceStart);
            var t = new WordTracker();
            t.Reset();
            // as OnRead seeds it
            t.Seed(ctx.Prefix, ctx.Context, ctx.Separators, ctx.Suffix, ctx.NextChar, "win32", ctx.AtSentenceStart, ctx.Apostrophe);
            foreach (var c in "Ma") t.Type(c);
            Assert.False(t.Typing!.Value.Split);
            Assert.True(t.Typing!.Value.SentenceStart);
            Assert.Equal(SpellingMark.Known, TypingMark(t));
            t.Type(' ');
            Assert.Equal(SpellingMark.Known, SpellingIndicator.Finished(t.Finished!.Value, x => _e.Check(x)));
        }
        // a window cut before the caret (not the start of the document) is no sentence start, but still a known start
        var cut = ContextExtractor.Extract("", 0, true, false);
        Assert.True(cut.Valid);
        Assert.False(cut.AtSentenceStart);
        var u = new WordTracker();
        u.Seed(cut.Prefix, cut.Context, cut.Separators, cut.Suffix, cut.NextChar, "uia", cut.AtSentenceStart);
        foreach (var c in "ma") u.Type(c);
        Assert.False(u.Typing!.Value.Split);
        Assert.Equal(SpellingMark.Known, TypingMark(u));
        // only a read that failed (keys-only host, unreadable app) leaves the first word unmarked: no Seed after the Reset
        var k = new WordTracker();
        k.Reset();
        foreach (var c in "Ma") k.Type(c);
        Assert.Equal(SpellingMark.None, TypingMark(k));
    }

    [Fact]
    public void Line_End_Needs_The_Caret_On_A_New_Line_Of_The_Same_Control()
    {
        var edit = new IntPtr(0x1234);
        Assert.True(KeyboardPolicy.NewLineAfterEnter(edit, 10, edit, 32));                    // Notepad: one line down
        Assert.False(KeyboardPolicy.NewLineAfterEnter(edit, 10, edit, 10));                   // Save As box still open: same line
        Assert.False(KeyboardPolicy.NewLineAfterEnter(edit, 32, edit, 10));                   // a chat sent the line: caret back up
        Assert.False(KeyboardPolicy.NewLineAfterEnter(edit, 10, new IntPtr(0x5678), 32));     // another control has the caret
        Assert.False(KeyboardPolicy.NewLineAfterEnter(IntPtr.Zero, 0, IntPtr.Zero, 0));       // no system caret: never
    }

    [Fact]
    public void A_Word_Finished_By_A_Line_Break_Is_Marked_Only_By_The_Line_End_Check()
    {
        // a chat sends « maizon⏎ », then the pupil types a space: the sent word must not get a marker from a later update
        var t = new WordTracker();
        t.Seed("", Array.Empty<string>(), 0, "", '\0', "win32", atSentenceStart: true);
        foreach (var c in "la maizon\n") t.Type(c);
        long accepted = t.Version;                                                          // the line-end check accepted this state
        Assert.NotNull(KeyboardPolicy.FinishedForMark(t.Finished, t.Version, accepted));
        Assert.Null(KeyboardPolicy.FinishedForMark(t.Finished, t.Version, -1));            // never accepted: nothing to mark
        t.Type(' ');
        Assert.Equal('\n', t.Finished!.Value.After);                                        // still the sent word …
        Assert.Null(KeyboardPolicy.FinishedForMark(t.Finished, t.Version, accepted));      // … but no longer markable
        var space = new FinishedWord("maizon", ' ', ' ', "la", false);
        Assert.Equal(space, KeyboardPolicy.FinishedForMark(space, 7, -1));                   // other separators: unchanged
    }

    [Fact]
    public void The_Last_Word_Of_A_Line_Keeps_Its_Mark()
    {
        // owner decision (option B): Enter finishes the word; ≈ / ? are shown alone on the new line, ✓ is not
        var t = new WordTracker();
        t.Seed("", Array.Empty<string>(), 0, "", '\0', "win32", atSentenceStart: true);
        foreach (var c in "la maizon\n") t.Type(c);
        Assert.Equal(SpellingMark.SoundsLike, SpellingIndicator.Finished(t.Finished!.Value, x => _e.Check(x)));
        t.Reset();
        foreach (var c in "la maison\n") t.Type(c);
        Assert.Equal(SpellingMark.Known, SpellingIndicator.Finished(t.Finished!.Value, x => _e.Check(x)));   // never alone in the bar
        foreach (var c in "www.e") t.Type(c);
        Assert.Null(t.Finished);                                                  // the next letter clears it
    }

    [Fact]
    public void Finished_Word_States()
    {
        Assert.Equal(SpellingMark.Known, Fin("maison"));
        Assert.Equal(SpellingMark.SoundsLike, Fin("maizon"));
        Assert.Equal(SpellingMark.Unknown, Fin("xqzt"));
        Assert.Equal(SpellingMark.Known, Fin("maison", after: '.'));
        Assert.Equal(SpellingMark.Known, Fin("maison", after: ','));
    }

    [Fact]
    public void Never_Marked_Where_The_Letters_Cannot_Be_Judged()
    {
        Assert.Equal(SpellingMark.None, Fin("m"));                                // a letter: never ≈ nor ? (« ma » sounds near)
        Assert.Equal(SpellingMark.None, Fin("SNCB"));                             // acronym
        Assert.Equal(SpellingMark.None, Fin("XQ"));
        Assert.Equal(SpellingMark.None, Fin("xqzt", digit: true));                // « 3xqzt »
        Assert.Equal(SpellingMark.None, Fin("xqzt", split: true));                // the caret was inside a word
        Assert.Equal(SpellingMark.None, Fin("xqzt", before: '-'));                // a part of a compound
        Assert.Equal(SpellingMark.None, Fin("xqzt", after: '-'));
        Assert.Equal(SpellingMark.None, Fin("aujourd", after: '\''));             // before an apostrophe
        Assert.Equal(SpellingMark.None, Fin("hui", before: '\'', prev: "aujourd")); // after an apostrophe that is no elision
        Assert.Equal(SpellingMark.None, Fin("xqzt", before: '@'));                // an address, a path
        Assert.Equal(SpellingMark.None, Fin("xqzt", after: '/'));
        Assert.Equal(SpellingMark.None, Fin("be", before: '.'));                  // « ecole.be »
    }

    /// <summary>Owner 2026-12-11 (D12 amendment): the one-letter words « a », « à », « y », « ô » get ✓ like any other word
    /// (while typing and finished) when the reference knows them; the other letters — even those the reference holds as a
    /// letter's name (« b », « x ») or a bare elision form (« l ») — get no mark at all; a lone capital is judged at a
    /// sentence start only (plan 10C), never inside a sentence (an initial).</summary>
    [Fact]
    public void One_Letter_Words_Get_A_Tick_Other_Letters_Nothing()
    {
        string db = Path.Combine(Path.GetTempPath(), "spell1-" + Guid.NewGuid().ToString("N") + ".sqlite");
        using (var con = new SqliteConnection($"Data Source={db}"))
        {
            con.Open();
            using var cmd = con.CreateCommand();
            cmd.CommandText = "CREATE TABLE words (ortho TEXT, phon TEXT, freq REAL);" +
                "INSERT INTO words VALUES ('a','a',6350),('à','a',19209),('y','i',4346),('ô','o',33),('b','be',32),('x','iks',7)," +
                "('l','l',78),('j','Z',64),('il','il',13000),('le','l°',20000),('ma','ma',2000)";
            cmd.ExecuteNonQuery();
        }
        SqliteConnection.ClearAllPools();
        try
        {
            using var e = PredictionEngine.Load(db);
            SpellingMark F(string w, bool start = false, char before = ' ', char after = ' ', string? prev = "il") =>
                SpellingIndicator.Finished(new FinishedWord(w, before, after, start ? null : prev, start), x => e.Check(x));
            SpellingMark T(string w, bool start = false) =>
                SpellingIndicator.Typing(new FinishedWord(w, ' ', '\0', start ? null : "il", start), x => e.KnowsForMark(x, start));
            foreach (var w in new[] { "a", "à", "y", "ô" })
            {
                Assert.Equal(SpellingMark.Known, F(w));                           // finished
                Assert.Equal(SpellingMark.Known, T(w));                           // while typing
            }
            Assert.Equal(SpellingMark.Known, F("a", after: '.'));                 // « il a. »: ✓ even before the space
            Assert.Equal(SpellingMark.Known, F("y", before: '\'', prev: "j"));    // « j'y »: after an elision, checked
            Assert.Equal(SpellingMark.Known, F("à", before: '\'', prev: "jusqu")); // « jusqu'à »
            foreach (var w in new[] { "b", "x", "c", "l", "j", "m" })            // known letters or not: never a mark
            {
                Assert.Equal(SpellingMark.None, F(w));
                Assert.Equal(SpellingMark.None, T(w));
            }
            Assert.Equal(SpellingMark.None, F("c", after: ')'));                  // a list label « c) »
            // capitals: at a sentence start judged as lowercase (plan 10C), inside a sentence an initial
            Assert.Equal(SpellingMark.Known, F("A", start: true));
            Assert.Equal(SpellingMark.Known, T("A", start: true));
            Assert.Equal(SpellingMark.Known, F("À", start: true));
            Assert.Equal(SpellingMark.None, F("A"));
            Assert.Equal(SpellingMark.None, T("A"));
            Assert.Equal(SpellingMark.None, F("J", after: '.'));                  // « J. Dupont »
            Assert.Equal(SpellingMark.None, F("B", start: true));                 // a letter at a sentence start: nothing
            // every other exclusion unchanged
            Assert.Equal(SpellingMark.None, F("l", after: '\''));                 // « l' »
            Assert.Equal(SpellingMark.None, F("j", after: '’'));                  // « j' »
            Assert.Equal(SpellingMark.None, F("a", after: '-'));                  // « a-t-il »
            Assert.Equal(SpellingMark.None, F("y", before: '-'));                 // « vas-y »
            Assert.Equal(SpellingMark.None, SpellingIndicator.Finished(new FinishedWord("a", '\0', ' ', null, false, AfterDigit: true), x => e.Check(x)));   // « 3a »
            Assert.Equal(SpellingMark.None, SpellingIndicator.Finished(new FinishedWord("a", ' ', ' ', null, false, Split: true), x => e.Check(x)));
            Assert.Equal(SpellingMark.None, F("a", before: '@'));                 // an address
            Assert.Equal(SpellingMark.None, F("y", before: '.'));                 // « ecole.y »
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { File.Delete(db); } catch (IOException) { }
        }
    }

    [Fact]
    public void After_An_Elision_The_Word_Is_Checked()
    {
        Assert.Equal(SpellingMark.Known, Fin("école", before: '\'', prev: "l"));
        Assert.Equal(SpellingMark.SoundsLike, Fin("ecole", before: '’', prev: "l"));
        Assert.Equal(SpellingMark.Unknown, Fin("xqzt", before: '\'', prev: "qu"));
    }

    [Fact]
    public void Capitalised_Words_Are_Never_Red()
    {
        Assert.Equal(SpellingMark.None, Fin("Bruxelles"));                        // a name mid-sentence
        Assert.Equal(SpellingMark.None, Fin("Bruxelles", start: true, prev: null)); // at a sentence start too
        Assert.Equal(SpellingMark.Known, Fin("Maison", start: true, prev: null));
        // plan 10C (owner 2026-11-14): at a sentence start a capitalised word is judged by its letters (≈), never red
        Assert.Equal(SpellingMark.SoundsLike, Fin("Maizon", start: true, prev: null));
        Assert.Equal(SpellingMark.None, Fin("Maizon"));
        Assert.Equal(SpellingMark.SoundsLike, Fin("maizon", start: true, prev: null));
    }

    [Fact]
    public void While_Typing_Only_Green()
    {
        SpellingMark T(string w) => SpellingIndicator.Typing(new FinishedWord(w, ' ', '\0', null, false), _e.KnowsAny);
        Assert.Equal(SpellingMark.Known, T("mai"));
        Assert.Equal(SpellingMark.Known, T("mais"));
        Assert.Equal(SpellingMark.None, T("maiz"));                               // never ≈ nor ? while typing (Q8)
        Assert.Equal(SpellingMark.None, T("xqzt"));
        Assert.Equal(SpellingMark.None, T("m"));
        Assert.Equal(SpellingMark.None, T("MAIS"));
    }

    // ------------------------------------------------------------------ the tracker's finished word

    [Fact]
    public void Tracker_Keeps_The_Finished_Word_Until_The_Next_Letter()
    {
        var t = new WordTracker();
        t.Seed("", Array.Empty<string>(), 0, "", '\0', "win32", atSentenceStart: true);
        foreach (var c in "la maizon") t.Type(c);
        Assert.Null(t.Finished);
        Assert.Equal("maizon", t.Typing!.Value.Word);
        t.Type(' ');
        Assert.Equal(new FinishedWord("maizon", ' ', ' ', "la", false), t.Finished);
        t.Type(',');                                                              // more separators: kept
        Assert.Equal("maizon", t.Finished!.Value.Word);
        t.Type('e');                                                              // the next letter: gone
        Assert.Null(t.Finished);
        t.Type(' ');
        t.Backspace();                                                            // a Backspace: gone
        Assert.Null(t.Finished);
        t.Reset();
        foreach (var c in "3e ") t.Type(c);
        Assert.True(t.Finished!.Value.AfterDigit);
        t.Reset();
        t.Accept("maison", true);                                               // an inserted word is finished too
        Assert.Equal(new FinishedWord("maison", '\0', ' ', null, false), t.Finished);
        t.Accept("l'", false);
        Assert.Equal(new FinishedWord("l", ' ', '\'', "maison", false), t.Finished);
    }

    private static string CasesPath()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            var p = Path.Combine(d.FullName, "Predict.Eval", "spelling-cases.json");
            if (File.Exists(p)) return p;
        }
        throw new FileNotFoundException("Predict.Eval/spelling-cases.json not found above " + AppContext.BaseDirectory);
    }

    [Fact]
    public void Tracker_And_Eval_Scanner_Agree_On_Every_Case()
    {
        var cases = JsonNode.Parse(File.ReadAllText(CasesPath()))!.AsArray();
        Assert.True(cases.Count >= 200, "cases: " + cases.Count);
        foreach (var c in cases)
        {
            var text = (string)c!["text"]!;
            var t = new WordTracker();
            t.Seed("", Array.Empty<string>(), 0, "", '\0', "win32", atSentenceStart: true);   // a click into an empty document
            foreach (var ch in text) t.Type(ch);
            var tracker = t.Typing ?? t.Finished;
            Assert.True(SpellingIndicator.LastWord(text) == tracker, $"« {text} »: scanner {SpellingIndicator.LastWord(text)} tracker {tracker}");
            // the same text after a jump the keyboard could not read (start unknown: the first word is a fragment)
            var u = new WordTracker();
            u.Reset();
            foreach (var ch in text) u.Type(ch);
            var ut = u.Typing ?? u.Finished;
            Assert.True(SpellingIndicator.LastWord(text, startKnown: false) == ut, $"« {text} » (unknown start): scanner {SpellingIndicator.LastWord(text, false)} tracker {ut}");
        }
    }

    // ------------------------------------------------------------------ setting and bar geometry

    [Fact]
    public void Setting_Default_On_Round_Trip_Lock_And_Class_Layer()
    {
        Assert.True(new AppSettings().SpellingIndicator);
        var off = new AppSettings() with { SpellingIndicator = false };
        Assert.Equal(false, (bool?)off.ToJson()["words"]?["spellingIndicator"]);
        Assert.False(AppSettings.FromJson(off.ToJson()).SpellingIndicator);
        Assert.True(AppSettings.FromJson(JsonNode.Parse(@"{""words"":{""spellingIndicator"":""non""}}") as JsonObject).SpellingIndicator);
        JsonObject J(string s) => (JsonObject)JsonNode.Parse(s)!;
        // « Classe » turns it off for every pupil who did not choose; a pupil's own choice wins
        Assert.False(SettingsLayering.Merge(null, J(@"{""words"":{""spellingIndicator"":false}}"), null, null, null).Effective.SpellingIndicator);
        Assert.True(SettingsLayering.Merge(null, J(@"{""words"":{""spellingIndicator"":false}}"), J(@"{""words"":{""spellingIndicator"":true}}"), null, null)
                                    .Effective.SpellingIndicator);
        // the machine file locks it: the pupil's value is ignored and the path is reported locked (checkbox disabled)
        var (eff, locked) = SettingsLayering.Merge(null, null, J(@"{""words"":{""spellingIndicator"":true}}"), null,
                                                   J(@"{""words"":{""spellingIndicator"":false}}"));
        Assert.False(eff.SpellingIndicator);
        Assert.True(Json.IsLocked(locked, "words.spellingIndicator"));
    }

    [Fact]
    public void Marker_Never_Makes_The_Bar_Taller()
    {
        foreach (var size in new[] { BarSize.S, BarSize.M, BarSize.L, BarSize.XL })
            foreach (var pictures in new[] { true, false })
                foreach (var keys in new[] { true, false })
                {
                    var m = BarMetrics.For(size);
                    Assert.True(m.MarkerHeight(pictures, keys) <= m.TileHeight(pictures, keys) + 0.5, $"{size} pictures={pictures} keys={keys}");
                    Assert.True(m.MarkerDiameter(pictures) >= m.WordPt, $"{size}: the marker is at least a word high");
                }
    }

    [Fact]
    public void Marker_Is_Neutral_And_Readable()
    {
        // 0.12.0 (D12 amended 2026-12-10): ✓ / ≈ / ? share one neutral ring with no fill — the symbol and the accessible
        // name carry the meaning, never a colour that could be read as a tile's; « ne » keeps its amber disc (0.11.0, Q4)
        Assert.True(MarkerLook.Neutral(SpellingMark.Known));
        Assert.True(MarkerLook.Neutral(SpellingMark.SoundsLike));
        Assert.True(MarkerLook.Neutral(SpellingMark.Unknown));
        Assert.False(MarkerLook.Neutral(SpellingMark.Grammar));
        foreach (var size in new[] { BarSize.S, BarSize.M, BarSize.L, BarSize.XL })
            foreach (var pictures in new[] { true, false })
                Assert.InRange(MarkerLook.Ring(BarMetrics.For(size).MarkerDiameter(pictures)), 2, 6);
        // WCAG 2.2 SC 1.4.3 (text ≥ 4.5:1) against the bar's background; the formula checked on known pairs
        Assert.Equal(21.0, MarkerLook.Contrast(0xFFFFFF, 0x000000), 2);
        Assert.Equal(1.0, MarkerLook.Contrast(0x1F2937, 0x1F2937), 6);
        Assert.InRange(MarkerLook.Contrast(MarkerLook.Ink, MarkerLook.BarBackground), 11.8, 11.9);
    }

    [Fact]
    public void Trimming_Counts_The_Marker()
    {
        var words = new[] { 100, 100, 100, 100 };
        Assert.Equal(4, BarPlacement.WordsThatFit(20, words, 420));               // grip / border only
        Assert.Equal(3, BarPlacement.WordsThatFit(20 + 60, words, 420));          // + a 60 px marker: one word less
        Assert.Equal(1, BarPlacement.WordsThatFit(500, words, 420));              // the first word always stays
        Assert.Equal(0, BarPlacement.WordsThatFit(60, Array.Empty<int>(), 420));  // a marker-only bar
    }
}
