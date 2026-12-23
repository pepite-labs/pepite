using System.Linq;
using Xunit;

namespace Predict.Keyboard.Tests;

/// <summary>The whole-word respellings given to espeak-ng only (« laid » → « lait », « assied » → « assiez »…):
/// same length, whole words, case kept, other words untouched.</summary>
public class EspeakRespellTests
{
    [Theory]
    [InlineData("laid", "lait")]
    [InlineData("laids", "laits")]
    [InlineData("assied", "assiét")]
    [InlineData("assieds", "assiezs")]
    [InlineData("sied", "siét")]
    [InlineData("rassied", "rassiét")]
    [InlineData("rassieds", "rassiezs")]
    [InlineData("coud", "cout")]
    [InlineData("moud", "mout")]
    [InlineData("muid", "muit")]
    [InlineData("muids", "muits")]
    [InlineData("messied", "messiét")]
    public void Every_Pair(string word, string respelt)
    {
        Assert.Equal(respelt, EspeakRespell.Table[word]);
        Assert.Equal(respelt, EspeakRespell.Apply(word));
        Assert.Equal(respelt, TextCleanup.ForEspeak(word));
    }

    [Fact]
    public void Every_Entry_Keeps_The_Length()
    {
        foreach (var (k, v) in EspeakRespell.Table)
            Assert.True(k.Length == v.Length, $"{k} → {v}");
    }

    [Theory]
    [InlineData("Il s'assied.", "Il s'assiét.")]
    [InlineData("Il s’assied.", "Il s'assiét.")]
    [InlineData("l'assied", "l'assiét")]
    [InlineData("Assieds-toi.", "Assiezs-toi.")]
    [InlineData("Je m'assieds ici.", "Je m'assiezs ici.")]
    [InlineData("il est laid", "il est lait")]
    [InlineData("un laid individu", "un lait individu")]
    [InlineData("elle coud une robe, il moud le café", "elle cout une robe, il mout le café")]
    [InlineData("cela lui sied", "cela lui siét")]
    [InlineData("« laid »", "« lait »")]
    [InlineData("laid laid", "lait lait")]
    [InlineData("Il sʼassied.", "Il sʼassiét.")]
    [InlineData("demi-muid", "demi-muit")]
    [InlineData("coud-il", "cout-il")]
    [InlineData("il s'assied à côté", "il s'assiét à côté")]
    public void In_Sentences(string text, string expected)
    {
        Assert.Equal(expected, TextCleanup.ForEspeak(text));
        Assert.Equal(text.Length, TextCleanup.ForEspeak(text).Length);
    }

    [Theory]
    [InlineData("Laid", "Lait")]
    [InlineData("LAID", "LAIT")]
    [InlineData("LAIDS", "LAITS")]
    [InlineData("Assieds-toi", "Assiezs-toi")]
    [InlineData("COUD", "COUT")]
    [InlineData("Il s'ASSIED", "Il s'ASSIÉT")]
    public void Case_Is_Kept(string text, string expected) => Assert.Equal(expected, EspeakRespell.Apply(text));

    [Theory]
    [InlineData("plaid")]
    [InlineData("raid")]
    [InlineData("laide")]
    [InlineData("laides")]
    [InlineData("laideur")]
    [InlineData("laidement")]
    [InlineData("sud")]
    [InlineData("plaidoirie")]
    [InlineData("assiette")]
    [InlineData("assiettes")]
    [InlineData("pied")]
    [InlineData("découd")]
    [InlineData("remoud")]
    [InlineData("recoud")]
    [InlineData("caid")]
    [InlineData("laidé")]
    [InlineData("élaid")]
    [InlineData("sʼassiette")]
    [InlineData("un plaid laineux, une laide assiette")]
    public void Other_Words_Are_Untouched(string text)
    {
        Assert.Same(text, EspeakRespell.Apply(text));
    }

    [Fact]
    public void Digits_Are_A_Boundary_Not_A_Letter()
    {
        // a digit is not a letter: « 2laid » still holds the word « laid » (as espeak splits it)
        Assert.Equal("2lait", EspeakRespell.Apply("2laid"));
        Assert.Equal("", EspeakRespell.Apply(""));
        Assert.Equal(new string(' ', 3), EspeakRespell.Apply("   "));
        Assert.True(EspeakRespell.Table.Keys.All(k => k == k.ToLowerInvariant()));
    }
}
