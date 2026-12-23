using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;
using Predict.Core;
using Xunit;

namespace Predict.Keyboard.Tests;

/// <summary>0.12.0 (teacher feedback, plan teacher-feedback-0.12 I2; owner decisions 1–2): below « Proposer des mots après
/// N lettres » the bar holds only the words that sound exactly like the typed letters (<see cref="PredictionEngine.PredictSameSoundOnly"/>):
/// « mai » → mai, mais, mets, never « même » (whose sound only begins like them). A small fixture database for the rules,
/// the real built databases for the owner's examples (skipped with a message when <c>Data.Build/out</c> lacks them).</summary>
public class SameSoundOnlyTests : IDisposable
{
    private readonly string _db = Path.Combine(Path.GetTempPath(), "samesoundonly-" + Guid.NewGuid().ToString("N") + ".sqlite");
    private readonly PredictionEngine _e;

    public SameSoundOnlyTests()
    {
        using (var con = new SqliteConnection($"Data Source={_db}"))
        {
            con.Open();
            using var cmd = con.CreateCommand();
            cmd.CommandText =
                "CREATE TABLE words (ortho TEXT, phon TEXT, freq REAL);" +
                "INSERT INTO words VALUES ('mai','mE',60),('mais','mE',900),('mets','mE',30),('met','mE',80),('maie','mE',0.5)," +
                "('même','mEm',800),('maison','mEz§',400),('maire','mER',50),('Mey','mE',40)," +
                "('eau','o',400),('au','o',5000),('haut','o',120),('aux','o',1900),('os','os',30),('or','OR',200),('oiseau','wazo',100)," +
                "('o','o',57),('a','a',6000),('à','a',19000),('as','a',100),('avec','avEk',3000),('t','t',88),('b','be',31),('bée','be',2)," +
                "('tasse','tas',80),('tas','ta',60),('bus','bys',90),('bu','by',100),('l''','l',9000),('je','Z°',26000),('j','Z',64),('jeu','Z2',200),('le','l°',18000),('la','la',15000)," +
                "('saint','s5',100),('sein','s5',90),('sain','s5',50),('singe','s5Z',300),('sinon','sin§',500);" +
                "CREATE TABLE bigrams (prev TEXT, word TEXT, c INTEGER);" +
                "INSERT INTO bigrams VALUES ('je','mets',90),('il','met',90),('de','mai',50),('le','sein',60);";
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

    private static string[] Below(PredictionEngine e, string typed, string ctx = "", int k = 8) =>
        e.PredictSameSoundOnly(typed, ctx.Length == 0 ? null : ctx.Split(' ', StringSplitOptions.RemoveEmptyEntries), k,
                               sentenceStart: ctx.Length == 0).Select(s => s.Word).ToArray();

    // ---- the group (fixture)

    [Fact]
    public void Mai_Is_Its_Exact_Sound_Never_Meme()
    {
        var b = Below(_e, "mai");
        foreach (var w in new[] { "mai", "mais", "mets", "met" }) Assert.Contains(w, b);
        Assert.DoesNotContain("même", b);     // /mɛm/: only begins like « mai »
        Assert.DoesNotContain("maison", b);   // a literal completion
        Assert.DoesNotContain("maire", b);
        Assert.DoesNotContain("maie", b);     // under the group's floor (0.5 / M)
        Assert.DoesNotContain("Mey", b);      // a name: no name pass below N
    }

    [Fact]
    public void A_One_Symbol_Key_Has_A_Group()
    {
        var o = Below(_e, "o");
        foreach (var w in new[] { "eau", "au", "haut", "aux" }) Assert.Contains(w, o);
        Assert.DoesNotContain("o", o);        // the letter's name (57 / M) is no word of the group
        Assert.DoesNotContain("os", o);       // a sounded final /s/
        Assert.DoesNotContain("or", o);
        Assert.DoesNotContain("oiseau", o);
        var a = Below(_e, "a", "il");
        Assert.Contains("a", a); Assert.Contains("à", a); Assert.Contains("as", a);
        Assert.DoesNotContain("avec", a);
    }

    [Fact]
    public void A_Consonant_Alone_Or_A_Letters_Name_Offers_Nothing()
    {
        Assert.Empty(Below(_e, "j"));          // not « je » (its key drops the mute e)
        Assert.Empty(Below(_e, "l", "il"));    // not « le »
        Assert.Empty(Below(_e, "b"));          // the letter's name /be/ is not looked up: no « bée »
        Assert.Empty(Below(_e, "t"));
        Assert.Empty(Below(_e, ""));
        Assert.Empty(Below(_e, "   "));
        Assert.Equal(new[] { "je" }, Below(_e, "je"));   // typed in full: the ✓ rule keeps it
    }

    [Fact]
    public void A_Typed_Word_Under_The_Floor_Keeps_Its_Tile()
    {
        var b = Below(_e, "maie");
        Assert.Contains("maie", b);           // the ✓ rule
        Assert.Contains("mais", b);           // and the letters' sound
        Assert.DoesNotContain("même", b);
    }

    [Fact]
    public void A_Capital_Inside_A_Sentence_Asks_For_A_Name_Not_The_Group()
    {
        Assert.Empty(Below(_e, "Mai", "avec"));
        Assert.Contains("mais", Below(_e, "Mai"));   // at a sentence start a capital says nothing
    }

    [Fact]
    public void The_Context_Ranks_The_Group_And_Kinds_Say_How_It_Was_Found()
    {
        Assert.Equal("mets", Below(_e, "mai", "je")[0]);
        Assert.Equal("met", Below(_e, "mai", "il")[0]);
        Assert.Equal("mai", Below(_e, "mai", "de")[0]);
        var s = _e.PredictSameSoundOnly("mai", null, 8, true);
        Assert.Equal(MatchKind.Prefix, s.First(x => x.Word == "mai").Kind);     // the typed word: blue
        Assert.Equal(MatchKind.Prefix, s.First(x => x.Word == "mais").Kind);    // begins with the letters: blue
        Assert.Equal(MatchKind.Phonetic, s.First(x => x.Word == "mets").Kind);  // the same sound only: green
        Assert.All(s, x => Assert.False(x.Name));
    }

    [Fact]
    public void K_Caps_The_Bar_And_Fewer_Words_Are_The_First_Ones()
    {
        var all = Below(_e, "o", "", 11);
        Assert.True(all.Length >= 4);
        for (int k = 1; k <= 11; k++) Assert.Equal(all.Take(k), Below(_e, "o", "", k));
        Assert.Empty(Below(_e, "o", "", 0));
    }

    [Fact]
    public void Excluded_Words_Are_Never_Offered()
    {
        var keep = _e.Excluded;
        try
        {
            _e.Excluded = keep.WithExtra(new[] { "mets", "eau" }, _e);
            Assert.DoesNotContain("mets", Below(_e, "mai", "je"));
            Assert.DoesNotContain("eau", Below(_e, "o"));
            Assert.Contains("mais", Below(_e, "mai", "je"));
            Assert.Equal(0, _e.ExcludedLate);   // left out at the source, not by the safety net
        }
        finally { _e.Excluded = keep; }
    }

    /// <summary>The « same-sound: never » lemmas of the exclusions file stay out of the below-N bar too.</summary>
    [Fact]
    public void A_Same_Sound_Never_Lemma_Stays_Out()
    {
        var keep = _e.Excluded;
        var path = Path.Combine(Path.GetTempPath(), "samesoundonly-excl-" + Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            static string B64(string w) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(w));
            File.WriteAllText(path, ExcludedWords.Header + "\n" + B64("zorblat") + "\n" + ExcludedWords.SameSoundMark + "\n" + B64("sain") + "\n");
            _e.Excluded = ExcludedWords.FromFile(path, _e);
            var b = Below(_e, "sin", "le");
            Assert.DoesNotContain("sain", b);
            Assert.Contains("saint", b); Assert.Contains("sein", b);
            Assert.DoesNotContain("singe", b); Assert.DoesNotContain("sinon", b);
        }
        finally { _e.Excluded = keep; try { File.Delete(path); } catch (IOException) { } }
    }

    /// <summary>Decision 2: « Mes mots » (and the lesson words, the same list) only when they sound like the letters.</summary>
    [Fact]
    public void Personal_Words_Only_When_They_Sound_Like_The_Letters()
    {
        var keep = _e.User;
        try
        {
            _e.User = UserLexicon.Build(new[] { new UserWord("mè"), new UserWord("Mè"), new UserWord("maisonnette"), new UserWord("Mélanie"), new UserWord("ô") });
            var b = Below(_e, "mai");
            Assert.Contains("mè", b);
            Assert.Contains("Mè", b);
            Assert.DoesNotContain("maisonnette", b);
            Assert.DoesNotContain("Mélanie", b);
            Assert.True(_e.PredictSameSoundOnly("mai", null, 8, true).First(s => s.Word == "Mè").Name);
            // after a capital inside a sentence: the same-sound personal words only (a name is asked for)
            Assert.Equal(new[] { "Mè", "mè" }.OrderBy(x => x, StringComparer.Ordinal),
                         Below(_e, "Mai", "avec").OrderBy(x => x, StringComparer.Ordinal));
            Assert.DoesNotContain("ô", Below(_e, "o"));   // a one-letter personal form is never offered
        }
        finally { _e.User = keep; }
    }

    /// <summary>Review 2026-12-10: a personal or lesson word is judged by its own Lexique key when the lexicon knows it
    /// (« tasse » /tas/ and « bus » /bys/ drop a sounded final /s/ in their folds), by its fold otherwise (not ending in
    /// s / ce unless the letters do); a key with no vowel brings none (« l » is not « le »).</summary>
    [Fact]
    public void Personal_Words_Keep_The_Groups_Rules()
    {
        var keep = _e.User;
        try
        {
            _e.User = UserLexicon.Build(new[] { new UserWord("tasse"), new UserWord("le"), new UserWord("je"), new UserWord("bus"),
                                                new UserWord("os"), new UserWord("plasse"), new UserWord("tas"), new UserWord("l'") });
            var ta = Below(_e, "ta", "une");
            Assert.DoesNotContain("tasse", ta);
            Assert.Contains("tas", ta);                      // /ta/: it sounds like the letters
            Assert.Empty(Below(_e, "l", "il"));
            Assert.Empty(Below(_e, "j"));
            Assert.DoesNotContain("bus", Below(_e, "bu", "le"));
            Assert.Contains("bus", Below(_e, "bus", "le"));  // letters ending in s sound it
            Assert.DoesNotContain("os", Below(_e, "o"));
            Assert.DoesNotContain("plasse", Below(_e, "pla"));   // unknown to the lexicon: its fold dropped the s
            Assert.Empty(Below(_e, "l'", "il"));              // a bare elision form gets no tile, as « j' »
        }
        finally { _e.User = keep; }
    }

    [Fact]
    public void Predict_Is_Unchanged_By_The_Below_Path()
    {
        // the below-N path is a query of its own: Predict, the 0.11.2 group and its one-symbol rule stay as they were
        var before = _e.Predict("mai", null, 8, true).Select(s => s.Word).ToArray();
        _ = Below(_e, "o"); _ = Below(_e, "mai");
        Assert.Equal(before, _e.Predict("mai", null, 8, true).Select(s => s.Word).ToArray());
        Assert.Contains("même", before);                 // the full bar still has the sound-prefix words
        Assert.Empty(_e.SameSoundOf("o"));               // the 0.11.2 group needs two symbols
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

    [RealGrammarFact]
    public void Real_Owner_Examples()
    {
        Real(e =>
        {
            foreach (var ctx in new[] { "", "le", "je", "il" })
            {
                var mai = Below(e, "mai", ctx);
                Assert.Contains("mais", mai); Assert.Contains("mets", mai);
                Assert.DoesNotContain("même", mai);
            }
            var so = Below(e, "so", "un");
            foreach (var w in new[] { "seau", "saut", "sot" }) Assert.Contains(w, so);
            Assert.DoesNotContain("sauce", so);
            var o = Below(e, "o");
            foreach (var w in new[] { "eau", "au", "haut" }) Assert.Contains(w, o);
            var sin = Below(e, "sin", "le");
            foreach (var w in new[] { "saint", "sein", "sain" }) Assert.Contains(w, sin);
            Assert.DoesNotContain("seins", sin);   // one tile per lemma
            Assert.DoesNotContain("singe", sin);
            Assert.Empty(Below(e, "Lé", "avec"));
            Assert.Empty(Below(e, "j"));
            Assert.Empty(Below(e, "l", "il"));
            return 0;
        });
    }

    /// <summary>Every word of a below-N bar has the letters' sound key (the key the group looks up, or their fold) or is the
    /// typed word itself — the Predict.Eval <c>--min-letters-probe</c> rule, on frequent words cut at 1–3 letters.</summary>
    [RealGrammarFact]
    public void Real_Every_Below_Word_Has_The_Letters_Sound_On_500_Queries()
    {
        Real(e =>
        {
            var words = e.MostFrequent300.OrderBy(w => w, StringComparer.Ordinal).ToArray();
            var ctxs = new[] { null, new[] { "le" }, new[] { "un" }, new[] { "il", "est" }, new[] { "je" } };
            var rnd = new Random(11);
            int offered = 0;
            for (int q = 0; q < 500; q++)
            {
                var w = words[rnd.Next(words.Length)];
                var t = w[..Math.Min(w.Length, rnd.Next(1, 4))];
                var c = ctxs[rnd.Next(ctxs.Length)];
                var (key, fold) = e.SameSoundOnlyKeys(t, c is null);
                var s = e.PredictSameSoundOnly(t, c, 8, c is null);
                var full = e.PredictSameSoundOnly(t, c, 11, c is null);
                Assert.Equal(full.Take(s.Count).Select(x => x.Word), s.Select(x => x.Word));
                foreach (var x in s)
                {
                    offered++;
                    Assert.False(e.Excluded.IsExcluded(x.Word));
                    if (string.Equals(x.Word, t, StringComparison.OrdinalIgnoreCase)) continue;
                    bool sounded = t.EndsWith('s') || t.EndsWith("ce", StringComparison.Ordinal);
                    // 0.13.0 (D46): or a word of the letters' forgotten-e forms (« fam » → femme), by the probe's own rule
                    Assert.True(e.SoundKeysOf(x.Word).Any(k => (k.Key == key || k.Key == fold) && PhoneticKey.HasVowel(k.Key) && (sounded || !k.EndsS))
                                || e.SoundsAs(t, x.Word, c is null),
                                $"« {t} » → {x.Word}");
                }
            }
            Assert.True(offered > 0);
            Assert.Equal(0, e.ExcludedLate);
            return 0;
        });
    }
}
