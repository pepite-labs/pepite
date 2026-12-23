namespace Predict.Core;

/// <summary>
/// 0.11.0 (plan dys-sound-tolerance, owner Q2): the voicing pairs a pupil may confuse (« chardin » for jardin). Each pair
/// links two symbols of the <see cref="PhoneticKey"/> alphabet: ch/j <c>C</c>↔<c>j</c> (ch ↔ j / g / ge), f/v <c>f</c>↔<c>v</c>,
/// k/g <c>k</c>↔<c>g</c>, t/d <c>t</c>↔<c>d</c>, p/b <c>p</c>↔<c>b</c>. No s/z (too noisy) and no nasal vowels (later): the
/// study's measurements (development/studies/dys-sound-confusions.md § 4.1).
/// 0.12.x (plan sound-key-vowels, D40): two vowel pairs, « u / ou » <see cref="UOu"/> (/y/ ↔ /u/) and « é / è »
/// <see cref="EE"/> (/e/ ↔ /ɛ/). They swap no symbol (the key's <c>e</c> / <c>u</c> stay as they are): they join the vowel
/// nibbles of <see cref="SoundKey"/> in <see cref="PhoneticKey.Match"/>.
/// 0.13.0 (plan gj-letter, D44): « g / j (lettre) » <see cref="GJ"/> is a letter confusion, not a sound pair: a hard g
/// written for the j sound (« gardin » for jardin). It swaps typed letters (<see cref="SoundPairsInfo.GjVariants"/>), never
/// a key symbol, so <see cref="SoundPairsInfo.Voicing"/>, <see cref="SoundPairsInfo.Vowels"/> and
/// <see cref="SoundPairsInfo.All"/> leave it out.
/// </summary>
[Flags]
public enum SoundPairs { None = 0, ChJ = 1, FV = 2, KG = 4, TD = 8, PB = 16, UOu = 32, EE = 64, GJ = 128 }

public static class SoundPairsInfo
{
    /// <summary>The five voicing pairs, in the order of the setting (ch/j first).</summary>
    public static readonly SoundPairs Voicing = SoundPairs.ChJ | SoundPairs.FV | SoundPairs.KG | SoundPairs.TD | SoundPairs.PB;
    /// <summary>0.12.x: the two vowel pairs (é / è, u / ou).</summary>
    public static readonly SoundPairs Vowels = SoundPairs.UOu | SoundPairs.EE;
    /// <summary>0.12.x: all seven pairs.</summary>
    public static readonly SoundPairs All = Voicing | Vowels;
    /// <summary>0.13.0 (D44): the letter confusions (« g / j (lettre) »): typed-letter variants, not key symbols.</summary>
    public static readonly SoundPairs Letters = SoundPairs.GJ;
    /// <summary>0.12.x: the engine's default (the keyboard's: ch/j and é / è, owner Q2). 0.13.0 (D44): « g / j (lettre) » is
    /// off by default (owner 2026-12-17, after the bars of 3), ticked per pupil.</summary>
    public static readonly SoundPairs Default = SoundPairs.ChJ | SoundPairs.EE;

    /// <summary>The other symbol of <paramref name="c"/>'s pair when that pair is enabled, else <c>'\0'</c>.</summary>
    public static char Partner(char c, SoundPairs pairs) => c switch
    {
        'C' when (pairs & SoundPairs.ChJ) != 0 => 'j',
        'j' when (pairs & SoundPairs.ChJ) != 0 => 'C',
        'f' when (pairs & SoundPairs.FV) != 0 => 'v',
        'v' when (pairs & SoundPairs.FV) != 0 => 'f',
        'k' when (pairs & SoundPairs.KG) != 0 => 'g',
        'g' when (pairs & SoundPairs.KG) != 0 => 'k',
        't' when (pairs & SoundPairs.TD) != 0 => 'd',
        'd' when (pairs & SoundPairs.TD) != 0 => 't',
        'p' when (pairs & SoundPairs.PB) != 0 => 'b',
        'b' when (pairs & SoundPairs.PB) != 0 => 'p',
        _ => '\0',
    };

    /// <summary>Short names for logs and tools: « chj, fv » (« none » when empty).</summary>
    public static string Describe(SoundPairs pairs)
    {
        if (pairs == SoundPairs.None) return "none";
        var parts = new List<string>(8);
        if ((pairs & SoundPairs.ChJ) != 0) parts.Add("chj");
        if ((pairs & SoundPairs.FV) != 0) parts.Add("fv");
        if ((pairs & SoundPairs.KG) != 0) parts.Add("kg");
        if ((pairs & SoundPairs.TD) != 0) parts.Add("td");
        if ((pairs & SoundPairs.PB) != 0) parts.Add("pb");
        if ((pairs & SoundPairs.EE) != 0) parts.Add("ee");
        if ((pairs & SoundPairs.UOu) != 0) parts.Add("uou");
        if ((pairs & SoundPairs.GJ) != 0) parts.Add("gj");
        return string.Join(", ", parts);
    }

    /// <summary>Parse « none », « all5 » (the five voicing pairs), « all7 » (with the vowel pairs), « all8 » (0.13.0: with
    /// « g / j (lettre) ») or a comma list of chj / fv / kg / td / pb / ee / uou / gj (tools' <c>--sound-pairs</c>).</summary>
    public static SoundPairs Parse(string s)
    {
        var r = SoundPairs.None;
        foreach (var raw in (s ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            r |= raw.ToLowerInvariant() switch
            {
                "none" => SoundPairs.None,
                "all5" or "all" => Voicing,
                "all7" => All,
                "all8" => All | Letters,
                "chj" => SoundPairs.ChJ,
                "fv" => SoundPairs.FV,
                "kg" => SoundPairs.KG,
                "td" => SoundPairs.TD,
                "pb" => SoundPairs.PB,
                "ee" => SoundPairs.EE,
                "uou" => SoundPairs.UOu,
                "gj" => SoundPairs.GJ,
                _ => throw new ArgumentException("sound pairs: none | all5 | all7 | all8 | chj,fv,kg,td,pb,ee,uou,gj — not « " + raw + " »"),
            };
        return r;
    }

    /// <summary>
    /// 0.13.0 (plan gj-letter, D44): the letters a pupil who writes a hard g for the j sound may have meant — <paramref name="typed"/>
    /// (lower-cased here) with 1 to <paramref name="maxSwaps"/> of its eligible g written j (« gardin » → jardin, « gup » →
    /// jup, « déga » → déja, « g » → j). An eligible g is the last letter, or a g before a / à / â / o / ô / u / û — not a
    /// « gu » before a vowel (guerre, guide: the u is silent), not gn / gr / gl, not a soft g (ge / gi / gy, already /ʒ/ in the
    /// key), not a g after a g. Only the first <paramref name="maxPositions"/> eligible positions count, left to right; single
    /// swaps first by position, then the pairs (as <see cref="PhoneticKey.Variants"/>): at most 3 + 3 = 6 strings with the
    /// defaults, never the input itself. Not the reverse (j → g): a written j is always /ʒ/.
    /// </summary>
    public static IReadOnlyList<string> GjVariants(string typed, int maxSwaps = 2, int maxPositions = 3)
    {
        if (string.IsNullOrEmpty(typed) || maxSwaps <= 0 || maxPositions <= 0 || typed.IndexOf('g') < 0 && typed.IndexOf('G') < 0)
            return Array.Empty<string>();
        var lower = typed.ToLowerInvariant();
        Span<int> pos = stackalloc int[Math.Min(maxPositions, 8)];
        int n = 0;
        for (int i = 0; i < lower.Length && n < pos.Length; i++)
            if (lower[i] == 'g' && EligibleG(lower, i)) pos[n++] = i;
        if (n == 0) return Array.Empty<string>();
        var o = new List<string>(n * (n + 1) / 2);
        var buf = lower.ToCharArray();
        for (int a = 0; a < n; a++)
        {
            buf[pos[a]] = 'j';
            o.Add(new string(buf));
            buf[pos[a]] = 'g';
        }
        if (maxSwaps >= 2)
            for (int a = 0; a < n; a++)
                for (int b = a + 1; b < n; b++)
                {
                    buf[pos[a]] = 'j'; buf[pos[b]] = 'j';
                    o.Add(new string(buf));
                    buf[pos[a]] = 'g'; buf[pos[b]] = 'g';
                }
        return o;
    }

    /// <summary>0.13.0 (D44): is the g at <paramref name="i"/> of <paramref name="lower"/> a hard g a pupil may have written
    /// for j (see <see cref="GjVariants"/>)?</summary>
    private static bool EligibleG(string lower, int i)
    {
        if (i > 0 && lower[i - 1] == 'g') return false;
        if (i == lower.Length - 1) return true;
        char nx = lower[i + 1];
        if (nx is 'a' or 'à' or 'â' or 'o' or 'ô') return true;
        if (nx is not ('u' or 'û')) return false;
        // « gu » + vowel: the u only hardens the g (guerre, guide, guépard)
        return i + 2 >= lower.Length || "aeiouyàâäéèêëîïôöùûü".IndexOf(lower[i + 2]) < 0;
    }
}
