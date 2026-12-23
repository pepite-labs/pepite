using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;
using Predict.Core;
using Xunit;

namespace Predict.Keyboard.Tests;

/// <summary>0.11.2 (same-sound words, owner 2026-11-28: « un enfant qui tape "sin" ne voit pas saint, sein… »). The words
/// pronounced exactly like the typed letters get tiles: right after the first one when the letters are no word (« sin »),
/// pulled into the bar when they are one (« ver »); slot 1 never changes. A small fixture database for the group's rules,
/// the real built databases for the owner's examples (skipped with a message when <c>Data.Build/out</c> lacks them).</summary>
public class SameSoundTests : IDisposable
{
    private readonly string _db = Path.Combine(Path.GetTempPath(), "samesound-" + Guid.NewGuid().ToString("N") + ".sqlite");
    private readonly PredictionEngine _e;

    public SameSoundTests()
    {
        using (var con = new SqliteConnection($"Data Source={_db}"))
        {
            con.Open();
            using var cmd = con.CreateCommand();
            cmd.CommandText =
                "CREATE TABLE words (ortho TEXT, phon TEXT, freq REAL);" +
                "INSERT INTO words VALUES ('saint','s5',100),('sein','s5',90),('sain','s5',50),('ceint','s5',3),('seing','s5',0.5)," +
                "('Cinh','s5',40),('sinh','s5',30),('cinq','s5k',200),('sinon','sin§',500),('singe','s5Z',300),('sinistre','sinistR',100)," +
                "('simple','s5pl',300),('sincère','s5sER',100),('signal','siNal',100),('sieste','sjEst',50)," +
                "('sauce','sos',50),('seau','so',80),('saut','so',60),('sot','so',20),('sceau','so',5),('sauf','sof',400)," +
                "('sauver','sove',100),('sauvage','sovaZ',100),('saucisse','sosis',30),('sautiller','sotije',10)," +
                "('ver','vER',50),('vers','vER',800),('verre','vER',200),('vert','vER',150),('vair','vER',0.5),('verbe','vERb',50)," +
                "('verdict','vERdikt',60),('verger','vERZe',40),('vertige','vERtiZ',30),('version','vERsj§',90),('verser','vERse',40)," +
                "('cou','ku',100),('coup','ku',500),('coût','ku',80),('pou','pu',60),('pouls','pu',20),('pu','py',200),('couple','kupl',100),('couteau','kuto',50)," +
                "('cours','kuR',300),('courant','kuR@',100),('courage','kuRaZ',90),('le','l°',3000),('un','1',2000);" +
                "CREATE TABLE spelling_unlisted (ortho TEXT); INSERT INTO spelling_unlisted VALUES ('sinh');" +
                "CREATE TABLE bigrams (prev TEXT, word TEXT, c INTEGER);" +
                "INSERT INTO bigrams VALUES ('un','verre',80),('un','vers',5),('le','singe',40);";
            cmd.ExecuteNonQuery();
        }
        SqliteConnection.ClearAllPools();
        // 0.13.0 (D43): these tests pin the 0.11.2 placement — « Mots de même son en premier (homophones) » off; the block
        // first (the default) is SoundFirstTests'
        _e = PredictionEngine.Load(_db);
        _e.SameSoundMode = SameSoundPlacement.AfterFirst;
    }

    public void Dispose()
    {
        _e.Dispose();
        SqliteConnection.ClearAllPools();
        try { File.Delete(_db); } catch (IOException) { }
    }

    private static string[] Bar(PredictionEngine e, string typed, string ctx = "", int k = 8) =>
        e.Predict(typed, Ctx(ctx), k, sentenceStart: ctx.Length == 0).Select(s => s.Word).ToArray();

    private static string[]? Ctx(string ctx) => ctx.Length == 0 ? null : ctx.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    // ---- the group (fixture)

    [Fact]
    public void Group_Is_The_Exact_Sound_With_The_Floor_And_No_Name_Or_Unlisted_Spelling()
    {
        var g = _e.SameSoundOf("sin");
        Assert.Equal(new[] { "ceint", "sain", "saint", "sein" }, g.OrderBy(x => x, StringComparer.Ordinal));   // not seing (0.5 / M)
        Assert.DoesNotContain("cinq", g);     // another sound
        Assert.DoesNotContain("Cinh", g);     // a name
        Assert.DoesNotContain("sinh", g);     // a spelling the reference does not list
    }

    [Fact]
    public void A_Sounded_Final_S_Stays_Out()
    {
        var g = _e.SameSoundOf("sau");
        Assert.Contains("seau", g); Assert.Contains("saut", g); Assert.Contains("sot", g); Assert.Contains("sceau", g);
        Assert.DoesNotContain("sauce", g);    // /sos/: its key drops the s as a plural
        Assert.Contains("sauce", _e.SameSoundOf("sos"));   // unless the letters sound it
    }

    [Fact]
    public void A_Typed_Word_Uses_Its_Own_Pronunciation()
    {
        var g = _e.SameSoundOf("cou");
        Assert.Contains("coup", g); Assert.Contains("coût", g); Assert.Contains("cou", g);
        var pou = _e.SameSoundOf("pou");
        Assert.Contains("pouls", pou);
        Assert.DoesNotContain("pu", pou);     // /py/: one key with /pu/, another pronunciation
        Assert.Equal(new[] { "ver", "vers", "verre", "vert" }.OrderBy(x => x, StringComparer.Ordinal),
                     _e.SameSoundOf("ver").OrderBy(x => x, StringComparer.Ordinal));   // not vair (0.5 / M)
    }

    /// <summary>0.11.2 (owner 2026-11-28): a « same-sound: never » lemma of the exclusions file (here the fixture word
    /// « ceint ») never comes through the group; typed in full it stays offered.</summary>
    [Fact]
    public void A_Same_Sound_Never_Lemma_Stays_Out_Of_The_Group_Only()
    {
        var keep = _e.Excluded;
        var path = Path.Combine(Path.GetTempPath(), "samesound-excl-" + Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            static string B64(string w) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(w));
            File.WriteAllText(path, ExcludedWords.Header + "\n" + B64("zorblat") + "\n" + ExcludedWords.SameSoundMark + "\n" + B64("ceint") + "\n");
            _e.Excluded = ExcludedWords.FromFile(path, _e);
            Assert.Equal(1, _e.Excluded.SameSoundNeverCount);
            Assert.False(_e.Excluded.IsExcluded("ceint"));                // not excluded: only kept out of the group
            Assert.DoesNotContain("ceint", _e.SameSoundOf("sin"));
            Assert.Contains("saint", _e.SameSoundOf("sin"));
            Assert.DoesNotContain("ceint", Bar(_e, "sin"));
            Assert.Contains("ceint", Bar(_e, "ceint"));                    // typed in full
        }
        finally { _e.Excluded = keep; try { File.Delete(path); } catch (IOException) { } }
    }

    [Fact]
    public void An_Excluded_Word_Is_Never_In_The_Group_Or_The_Bar()
    {
        var keep = _e.Excluded;
        try
        {
            _e.Excluded = keep.WithExtra(new[] { "saint" }, _e);
            Assert.DoesNotContain("saint", _e.SameSoundOf("sin"));
            Assert.DoesNotContain("saint", Bar(_e, "sin"));
            Assert.DoesNotContain("saint", Bar(_e, "sin", "le", 11));
            Assert.Equal(0, _e.ExcludedLate);
        }
        finally { _e.Excluded = keep; }
    }

    // ---- the placement (fixture)

    [Fact]
    public void Not_A_Word_The_Group_Goes_Right_After_The_First_Tile()
    {
        var off = With(_e, SameSoundPlacement.Off, () => Bar(_e, "sin"));
        var on = Bar(_e, "sin");
        Assert.Equal(off[0], on[0]);                                   // slot 1 never changes
        var g = _e.SameSoundOf("sin");
        int n = on.Skip(1).TakeWhile(g.Contains).Count();
        Assert.True(n >= 2, string.Join(", ", on));                    // the group right after the first tile…
        Assert.DoesNotContain(on.Skip(1 + n), g.Contains);             // …all of it
        Assert.Contains("saint", on); Assert.Contains("sein", on);
        Assert.DoesNotContain("seing", on);
        // owner 2026-11-28: a literal completion of the bar is never pushed out by the group
        foreach (var s in With(_e, SameSoundPlacement.Off, () => _e.Predict("sin", null, 8, sentenceStart: true)))
            if (s.Kind == MatchKind.Prefix) Assert.Contains(s.Word, on);
    }

    [Fact]
    public void A_Word_Gets_Its_Homophones_Pulled_Into_The_Bar()
    {
        var on = Bar(_e, "ver", "un");
        foreach (var w in new[] { "vers", "verre", "vert", "ver" }) Assert.Contains(w, on);
        var off = With(_e, SameSoundPlacement.Off, () => Bar(_e, "ver", "un"));
        Assert.Equal(off[0], on[0]);
        // the words already in the bar keep their places
        for (int i = 0; i < off.Length; i++)
            if (new[] { "vers", "verre", "vert", "ver" }.Contains(off[i])) Assert.Equal(off[i], on[i]);
    }

    [Fact]
    public void Two_Letters_Or_Off_Change_Nothing_And_K_Gives_A_Prefix()
    {
        var off = With(_e, SameSoundPlacement.Off, () => (Bar(_e, "si"), Bar(_e, "sin")));
        Assert.Equal(off.Item1, Bar(_e, "si"));
        Assert.NotEqual(off.Item2, Bar(_e, "sin"));
        // fewer words are the first ones of more words: the group is placed in a whole bar whatever k
        var all = Bar(_e, "sin", "", 11);
        for (int k = 1; k <= 11; k++) Assert.Equal(all.Take(k), Bar(_e, "sin", "", k));
    }

    [Fact]
    public void A_Capital_Inside_A_Sentence_Asks_For_A_Name_Not_The_Group()
    {
        var off = With(_e, SameSoundPlacement.Off, () => _e.Predict("Sin", new[] { "le" }, 8).Select(s => s.Word).ToArray());
        Assert.Equal(off, _e.Predict("Sin", new[] { "le" }, 8).Select(s => s.Word).ToArray());
    }

    [Fact]
    public void Group_Words_Are_Green_A_Literal_Prefix_Stays_Blue()
    {
        var on = _e.Predict("ver", new[] { "un" }, 8);
        Assert.Equal(MatchKind.Prefix, on.First(s => s.Word == "verre").Kind);
        var sin = _e.Predict("sin", null, 8, sentenceStart: true);
        Assert.Equal(MatchKind.Phonetic, sin.First(s => s.Word == "saint").Kind);
    }

    private static T With<T>(PredictionEngine e, SameSoundPlacement mode, Func<T> f)
    {
        var keep = e.SameSoundMode;
        try { e.SameSoundMode = mode; return f(); }
        finally { e.SameSoundMode = keep; }
    }

    // ---- the real databases

    private static readonly string Out = RealGrammarFactAttribute.Out;
    private static readonly object Gate = new();
    private static readonly Lazy<PredictionEngine> Data = new(() =>
    {
        var e = PredictionEngine.Load(Path.Combine(Out, "prediction.sqlite"));
        e.Grammar = GrammarLexicon.Load(Path.Combine(Out, "grammar.sqlite"), e);
        if (!e.Excluded.IsEmpty) e.Excluded = e.Excluded.WithGrammar(Path.Combine(Out, "grammar.sqlite"), e);
        e.SameSoundMode = SameSoundPlacement.AfterFirst;   // 0.13.0: the 0.11.2 placement (the setting off), as above
        return e;
    });

    private static T Real<T>(Func<PredictionEngine, T> f) { lock (Gate) return f(Data.Value); }

    [RealGrammarFact]
    public void Real_Sin_Shows_Saint_Sein_Sain_Not_Cinq()
    {
        Real(e =>
        {
            var g = e.SameSoundOf("sin");
            Assert.Contains("saint", g); Assert.Contains("sein", g); Assert.Contains("sain", g);
            Assert.DoesNotContain("cinq", g);
            foreach (var ctx in new[] { "", "le", "un" })
            {
                var bar = Bar(e, "sin", ctx);
                Assert.Contains("saint", bar); Assert.Contains("sein", bar);
                Assert.DoesNotContain("seins", bar);    // one tile per lemma, the lemma's own form
            }
            return 0;
        });
    }

    /// <summary>0.11.2: the shipped list's « same-sound: never » lemmas (read from the data file, never written here) are
    /// never in a group, the owner's probes included; typed in full they stay offered.</summary>
    [RealGrammarFact]
    public void Real_Same_Sound_Never_Lemmas_Stay_Out_Of_The_Groups()
    {
        var file = Path.Combine(Out, ExcludedWords.FolderName, ExcludedWords.FileName);
        if (!File.Exists(file)) return;
        var never = new List<string>();
        bool on = false;
        foreach (var line in File.ReadAllLines(file))
        {
            if (line.StartsWith('#')) { on = line == ExcludedWords.SameSoundMark; continue; }
            if (on && line.Length > 0) never.Add(System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(line)));
        }
        Assert.NotEmpty(never);
        Real(e =>
        {
            Assert.Equal(never.Count, e.Excluded.SameSoundNeverCount);
            Assert.True(e.Excluded.SameSoundNeverResolved > 0);
            var set = new HashSet<string>(never, StringComparer.Ordinal);
            // the probes come from the list itself: each spelling, its fold typed as letters, its letters but the last
            foreach (var w in never)
                foreach (var t in Probes(w))
                    Assert.DoesNotContain(e.SameSoundOf(t), x => set.Contains(x));
            foreach (var t in new[] { "sin", "mer", "ver" }) Assert.DoesNotContain(e.SameSoundOf(t), x => set.Contains(x));
            int typedKept = 0;
            foreach (var w in never)
            {
                if (!e.Knows(w)) continue;
                Assert.DoesNotContain(w, e.SameSoundOf(w));
                if (e.Predict(w, new[] { "le" }, 8).Any(s => s.Word == w)) typedKept++;
            }
            Assert.True(typedKept > 0);
            return 0;
        });
    }

    /// <summary>The typed letters a pupil may write for <paramref name="w"/>: the spelling, its sound key typed as letters,
    /// the spelling without its last letter.</summary>
    private static IEnumerable<string> Probes(string w)
    {
        yield return w;
        var f = PhoneticKey.Fold(w);
        if (f.Length >= 2) yield return f.ToLowerInvariant();
        if (w.Length >= 4) yield return w[..^1];
    }

    /// <summary>Review 2026-11-28: the engine built the app's way (the exclusions next to the database, then
    /// <c>GrammarPack</c>: grammar forms and the « same-sound: never » ids in one swap) keeps every form of a never-lemma —
    /// its listed spellings and every inflection the grammar gives only to such lemmas — out of every group. Data-driven
    /// from the shipped list: no word is written here.</summary>
    [RealGrammarFact]
    public void Real_App_Load_Keeps_Every_Never_Form_Out_Of_The_Groups()
    {
        var e = PredictionEngine.Load(Path.Combine(Out, "prediction.sqlite"));
        try
        {
            if (e.Excluded.SameSoundNeverCount == 0) return;   // no shipped list in this setup
            var g = Predict.Keyboard.GrammarPack.LoadAsync(Path.Combine(Out, "grammar.sqlite"), e, false, null).GetAwaiter().GetResult();
            Assert.NotNull(g);
            var x = e.Excluded;
            Assert.True(x.SameSoundNeverResolved > 0);
            var ids = new HashSet<int>(x.SameSoundNeverIds);
            var forms = new HashSet<string>(x.SameSoundNeverSpellings.Where(e.Knows), StringComparer.Ordinal);
            foreach (var id in ids)
                foreach (var f in g!.FormsOfLemma(id).ToArray())
                {
                    bool all = true;
                    foreach (var l in g.LemmasOf(f)) if (!ids.Contains(l)) { all = false; break; }
                    if (all) forms.Add(e.FormAt(f));
                }
            Assert.True(forms.Count > x.SameSoundNeverSpellings.Count(e.Knows) / 2);
            foreach (var w in forms)
                foreach (var t in Probes(w))
                    Assert.DoesNotContain(e.SameSoundOf(t), s => forms.Contains(s));
        }
        finally { e.Dispose(); }
    }

    [RealGrammarFact]
    public void Real_So_Is_Not_Sauce_Pou_Is_Not_Pu()
    {
        Real(e =>
        {
            var so = e.SameSoundOf("so");
            foreach (var w in new[] { "seau", "saut", "sot", "sceau" }) Assert.Contains(w, so);
            Assert.DoesNotContain("sauce", so);
            var cou = e.SameSoundOf("cou");
            Assert.Contains("coup", cou); Assert.Contains("coût", cou);
            var pou = e.SameSoundOf("pou");
            Assert.Contains("pouls", pou);
            Assert.DoesNotContain("pu", pou);
            var lait = e.SameSoundOf("lait");
            Assert.Contains("laid", lait);
            return 0;
        });
    }

    [RealGrammarFact]
    public void Real_Un_Ver_Has_Vers_Verre_Vert_Ver()
    {
        var bar = Real(e => Bar(e, "ver", "un"));
        foreach (var w in new[] { "vers", "verre", "vert", "ver" }) Assert.Contains(w, bar);
    }

    /// <summary>The probes of the two 500-query checks: frequent words cut at 1–6 letters, the owner's sound spellings,
    /// with and without words before.</summary>
    private static List<(string Typed, string[]? Ctx)> Queries(PredictionEngine e)
    {
        var words = e.MostFrequent300.OrderBy(w => w, StringComparer.Ordinal).ToArray();
        var sounds = new[] { "sin", "kar", "mere", "vere", "ceau", "sau", "san", "tems", "kou", "ven", "fain", "lai", "pau", "ver",
                             "cou", "foi", "fin", "faim", "pin", "pain", "lait", "sel", "mai", "tan", "mer", "cent", "sot", "sein" };
        var ctxs = new[] { null, new[] { "le" }, new[] { "un" }, new[] { "il", "est" }, new[] { "la" }, new[] { "je" } };
        var rnd = new Random(7);
        var q = new List<(string, string[]?)>(500);
        foreach (var s in sounds) q.Add((s, ctxs[rnd.Next(ctxs.Length)]));
        while (q.Count < 500)
        {
            var w = words[rnd.Next(words.Length)];
            if (w.Length < 2) continue;
            q.Add((w[..Math.Min(w.Length, rnd.Next(1, 7))], ctxs[rnd.Next(ctxs.Length)]));
        }
        return q;
    }

    [RealGrammarFact]
    public void Real_Slot_One_Never_Changes_On_500_Queries()
    {
        Real(e =>
        {
            foreach (var (t, c) in Queries(e))
            {
                var one = e.Predict(t, c, 1, c is null);
                var full = e.Predict(t, c, 11, c is null);
                if (one.Count > 0) Assert.True(one[0].Word == full[0].Word, $"« {t} »: {one[0].Word} / {full[0].Word}");
                var off = With(e, SameSoundPlacement.Off, () => e.Predict(t, c, 11, c is null));
                if (off.Count > 0) Assert.True(off[0].Word == full[0].Word, $"« {t} »: off {off[0].Word} / on {full[0].Word}");
            }
            return 0;
        });
    }

    [RealGrammarFact]
    public void Real_Off_Is_The_Ranking_Without_The_Group_On_500_Queries()
    {
        // Off never reaches the step; on, slot 1 is Off's, every protected tile of Off's bar (a literal completion here) is
        // still in the bar, in Off's order, and with fewer than three letters (or a capital inside a sentence) the bar is
        // Off's, score for score
        Real(e =>
        {
            int moved = 0;
            foreach (var (t, c) in Queries(e))
            {
                var on = e.Predict(t, c, 11, c is null);
                var off = With(e, SameSoundPlacement.Off, () => e.Predict(t, c, 11, c is null));
                var off2 = With(e, SameSoundPlacement.Off, () => e.Predict(t, c, 11, c is null));
                Assert.Equal(off, off2);
                if (t.Length < e.SameSoundFrom) { Assert.Equal(off, on); continue; }
                var group = new HashSet<string>(e.SameSoundOf(t), StringComparer.Ordinal);
                if (off.Count > 0) Assert.Equal(off[0].Word, on[0].Word);
                var bar = e.ExactBar;
                var keptOff = off.Take(bar).Where(s => s.Kind == MatchKind.Prefix && !group.Contains(s.Word)).Select(s => s.Word).ToList();
                var keptOn = on.Take(bar).Where(s => keptOff.Contains(s.Word)).Select(s => s.Word).ToList();
                Assert.True(keptOff.SequenceEqual(keptOn), $"« {t} »: {string.Join(", ", off.Select(s => s.Word))} / {string.Join(", ", on.Select(s => s.Word))}");
                if (!on.Select(s => s.Word).SequenceEqual(off.Select(s => s.Word))) moved++;
            }
            Assert.True(moved > 0);
            return 0;
        });
    }
}
