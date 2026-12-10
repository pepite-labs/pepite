using System;
using System.Collections.Generic;

namespace Predict.Keyboard;

/// <summary>Physical-pixel geometry, independent of WPF / WinForms (unit-tested).</summary>
internal readonly record struct PointI(int X, int Y);
internal readonly record struct SizeI(int W, int H);
internal readonly record struct RectI(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
    public bool Contains(PointI p) => p.X >= Left && p.X < Right && p.Y >= Top && p.Y < Bottom;
}

/// <summary>0.12.0 (D12 amended 2026-12-10, plan teacher-feedback decision 5): the look of the round spelling marker,
/// independent of WPF (unit-tested; drawn by <c>BarBuilder.MakeMarker</c>). ✓ / ≈ / ? are one neutral light-grey ring and
/// symbol with no fill — their former green / blue / red read as the tiles' colours (a green ✓ was taken for « correct »
/// next to a green « sounds like » tile); the symbol and the accessible name carry the meaning. Only the « ne » marker
/// (0.11.0, owner Q4) keeps a coloured disc.</summary>
internal static class MarkerLook
{
    /// <summary>Ring and symbol: #E5E7EB; on the bar's #1F2937 (SuggestionWindow.xaml) 11.9:1 — WCAG 2.2 SC 1.4.3
    /// (text ≥ 4.5:1) and SC 1.4.11 (graphics ≥ 3:1).</summary>
    public const uint Ink = 0xE5E7EB, BarBackground = 0x1F2937;

    /// <summary>True for ✓ / ≈ / ? (the neutral ring), false for the « ne » marker (amber disc, white text).</summary>
    public static bool Neutral(Predict.Core.SpellingMark mark) => mark != Predict.Core.SpellingMark.Grammar;

    /// <summary>The ring's thickness: about a twelfth of the diameter, never under 2 DIP (S bar without pictures).</summary>
    public static double Ring(double diameter) => Math.Max(2, Math.Round(diameter / 12));

    /// <summary>WCAG 2.2 contrast ratio of two sRGB colours (0xRRGGBB), 1 to 21.</summary>
    public static double Contrast(uint a, uint b)
    {
        static double Lin(uint c) { double x = (c & 0xFF) / 255.0; return x <= 0.04045 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
        static double Lum(uint c) => 0.2126 * Lin(c >> 16) + 0.7152 * Lin(c >> 8) + 0.0722 * Lin(c);
        double la = Lum(a), lb = Lum(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }
}

/// <summary>0.12.0 (I6, D39): the look of the arrows ◀ ▶ of the same-sound pages, independent of WPF (unit-tested; drawn by
/// <c>BarBuilder.MakePager</c>): a neutral grey tile (not a word colour: it is no word) with a light outline and a white
/// vector chevron (a shape, never a font glyph nor a « + »: it must not look like the plural badge). ◀ on page 1 is
/// disabled: the same shape at a lower opacity; ▶ on the last page is ⟲ (back to page 1, never disabled).</summary>
internal static class PagerLook
{
    /// <summary>Fill #374151, outline #9CA3AF (against the bar's #1F2937: ≥ 3:1, WCAG 2.2 SC 1.4.11), chevron white
    /// (on the fill ≥ 4.5:1).</summary>
    public const uint Fill = 0x374151, Outline = 0x9CA3AF, Ink = 0xFFFFFF;
    /// <summary>A disabled arrow's opacity: dimmer, still clearly a shape (its outline and chevron stay visible).</summary>
    public const double DisabledOpacity = 0.4;
    /// <summary>The chevrons in a 24-unit box: ▶ (next) and ◀ (previous), drawn as round-capped strokes; ⟲ (owner
    /// 2026-12-10: ▶ on the last page goes back to page 1) an anticlockwise open circle with its arrowhead.</summary>
    public const string NextChevron = "M9,5 L16,12 L9,19", PrevChevron = "M15,5 L8,12 L15,19",
                        WrapGlyph = "M8.5,5.94 A7,7 0 1 0 15.5,5.94 M16.7,10.3 L15.5,5.94 L19.9,4.8";

    /// <summary>The glyph of ▶ on page <paramref name="index"/> (0-based) of <paramref name="count"/>: ⟲ on the last.</summary>
    public static string NextGlyph(int index, int count) => index >= count - 1 ? WrapGlyph : NextChevron;
}

/// <summary>One copy of a picture inside the slot's inner box (DIP, origin top-left), drawn in list order.</summary>
internal readonly record struct PictureCopy(double X, double Y, double Size, double Opacity);

/// <summary>The « + » disc of style E: top-left corner and diameter (DIP, inner-box coordinates: it may stick out of the
/// box, over the tile's colour), its ring, and the « + » drawn as a shape (not a character, so a screen reader never says
/// « plus »): its overall size and the thickness of its bars.</summary>
internal readonly record struct PluralBadge(double X, double Y, double Diameter, double Ring, double CrossDip, double BarDip);

/// <summary>What to draw in a picture slot: the copies of the picture (back to front) and the badge, if any.</summary>
internal sealed record PluralLayout(IReadOnlyList<PictureCopy> Copies, PluralBadge? Badge)
{
    public bool Single => Copies.Count == 1 && Badge is null && Copies[0].Opacity >= 1;
}

/// <summary>
/// 0.12.0 (teacher feedback I5, owner decision 6, D38): how a plural noun's picture is drawn in its unchanged slot,
/// independent of WPF (unit-tested; drawn by <c>BarBuilder.ShowPicture</c>). The pack (table <c>plural_picto</c>) says
/// which forms are plural nouns pictured through their singular; this decides the look, from the owner-reviewed
/// mock-ups: A (<see cref="PluralPictures.Twice"/>, default) two half-size copies side by side, vertically centred;
/// B (<see cref="PluralPictures.Stack"/>) two 77 % copies overlapping, the back one up-right and faded to 55 %; E
/// (<see cref="PluralPictures.Plus"/>) the picture once with a white « + » disc at the top-right corner, partly over the
/// tile (a dark ring keeps it visible on the white slot and on every tile colour). Same bitmap for every copy: nothing
/// decoded twice; the slot's size never changes, so the bar does not move.
/// </summary>
internal static class PluralLook
{
    /// <summary>Disc, « + » and ring: #111827 on white 17.7:1 (WCAG 2.2 SC 1.4.3); ring #1F2937 (the bar's
    /// background) against white and against the blue / green / orange tiles ≥ 3:1 (SC 1.4.11, unit-tested).</summary>
    public const uint BadgeFill = 0xFFFFFF, BadgeInk = 0x111827, BadgeRing = 0x1F2937;
    public const double StackScale = 46.0 / 60, StackBackOpacity = 0.55;

    /// <param name="inner">the slot's inner box (its size minus the padding): S 44, M 60, L 76, XL 92 DIP.</param>
    public static PluralLayout For(PluralPictures style, bool plural, double inner)
    {
        var one = new PictureCopy(0, 0, inner, 1);
        if (!plural) return new(new[] { one }, null);
        switch (style)
        {
            case PluralPictures.Twice:
            {
                double s = inner / 2, y = (inner - s) / 2;
                return new(new[] { new PictureCopy(0, y, s, 1), new PictureCopy(s, y, s, 1) }, null);
            }
            case PluralPictures.Stack:
            {
                double s = Math.Round(inner * StackScale), o = inner - s;
                return new(new[] { new PictureCopy(o, 0, s, StackBackOpacity), new PictureCopy(0, o, s, 1) }, null);
            }
            case PluralPictures.Plus:
            {
                // mock-up E at M: a 20 DIP disc, 4 DIP right of and 2 DIP above the slot's 64 DIP box (padding 2)
                double d = Math.Round(inner / 3);
                return new(new[] { one }, new PluralBadge(inner - d + Math.Round(inner / 10), -Math.Round(inner / 15), d,
                                                          Math.Max(1, Math.Round(d / 20)), Math.Round(d * 0.6), Math.Max(2, Math.Round(d * 0.15))));
            }
            default:
                return new(new[] { one }, null);
        }
    }
}

/// <summary>Sizes of the bar per <see cref="BarSize"/> (D9, owner decision 3). Font sizes are WPF units (DIP);
/// M is the bar of iterations 1–2, unchanged. Pictures are 128 px: 1:1 for M at 200 %.</summary>
internal readonly record struct BarMetrics(double LabelPt, double WordPt, double PictureDip,
                                           double PadH, double PadTop, double PadBottom)
{
    public static BarMetrics For(BarSize s) => s switch
    {
        BarSize.S => new(9, 16, 48, 8, 2, 4),
        BarSize.L => new(13, 28, 80, 14, 4, 7),
        BarSize.XL => new(16, 36, 96, 16, 4, 8),
        _ => new(11, 22, 64, 12, 3, 6),
    };

    /// <summary>Line height of Segoe UI, in em (the F-label and word lines of a tile).</summary>
    public const double LineEm = 1.33;

    /// <summary>Plan 10B: diameter (DIP) of the round spelling marker — the F-label line + the word line when the bar has
    /// pictures, the word line alone without them, so the marker (with its key line above) is never taller than a tile.</summary>
    public double MarkerDiameter(bool pictures) => Math.Round(WordPt * LineEm + (pictures ? LabelPt * LineEm : 0));

    /// <summary>Approximate height (DIP) of a word tile: padding, F-label line, picture slot (+ its 2 + 4 margin), word line,
    /// and the speaker band under the word when option D is on (<paramref name="band"/>).</summary>
    public double TileHeight(bool pictures, bool keys, bool band = false) =>
        PadTop + (keys ? LabelPt * LineEm : 0) + (pictures ? PictureDip + 6 : 0) + WordPt * LineEm + PadBottom + (band ? ListenBandDip : 0);

    /// <summary>Owner 2026-11-25 (listen before inserting, answer 8): height (DIP) of option D's speaker band — a full-width
    /// band under the word, inside the tile: S 24 / M 26 / L 30 / XL 36. The bar gets taller with it, never wider.</summary>
    public double ListenBandDip => WordPt switch { <= 16 => 24, <= 22 => 26, <= 28 => 30, _ => 36 };

    /// <summary>0.12.0 (I6, D39): the least width (DIP) of each arrow ◀ ▶ of the same-sound pages: S 28 / M 36 / L 44 /
    /// XL 52 — at least 24 × 24 (WCAG 2.2 SC 2.5.8); full tile height. ◀ grows to its « Maj+F9 » key line when that is
    /// wider (a fixed width all the same: the same text on every page).</summary>
    public double PagerDip => WordPt switch { <= 16 => 28, <= 22 => 36, <= 28 => 44, _ => 52 };

    /// <summary>Approximate height (DIP) of the spelling marker: padding, key line, circle.</summary>
    public double MarkerHeight(bool pictures, bool keys) =>
        PadTop + (keys ? LabelPt * LineEm : 0) + MarkerDiameter(pictures) + PadBottom;
}

/// <summary>Where the bar goes (D9): next to the caret, docked at the top / bottom of the work area, or where the
/// user dragged it. Every result keeps the whole bar inside the work area used.</summary>
internal static class BarPlacement
{
    public const int DockMargin = 8;

    /// <param name="caret">caret point (Caret mode only).</param>
    /// <param name="workArea">work area of the monitor of the caret (Caret) or of the foreground window (Top/Bottom).</param>
    /// <param name="free">saved top-left (Free mode), or null.</param>
    /// <param name="workAreas">all monitors' work areas, primary first (Free mode).</param>
    public static PointI Compute(BarPosition mode, PointI caret, SizeI bar, RectI workArea, PointI? free,
                                 IReadOnlyList<RectI> workAreas)
    {
        switch (mode)
        {
            case BarPosition.Top:
                return Clamp(new PointI(workArea.Left + (workArea.Width - bar.W) / 2, workArea.Top + DockMargin), bar, workArea);
            case BarPosition.Bottom:
                return Clamp(new PointI(workArea.Left + (workArea.Width - bar.W) / 2, workArea.Bottom - bar.H - DockMargin), bar, workArea);
            case BarPosition.Free:
                if (free is { } f && FreeArea(f, bar, workAreas) is { } b) return Clamp(f, bar, b);
                return DefaultFree(bar, workAreas.Count > 0 ? workAreas[0] : workArea);
            default:
            {
                // under the caret; above it when it would not fit below (iterations 1–2 rule)
                int x = Math.Max(workArea.Left, Math.Min(caret.X, workArea.Right - bar.W));
                int y = caret.Y + 6;
                if (y + bar.H > workArea.Bottom) y = Math.Max(workArea.Top, caret.Y - bar.H - 32);
                return Clamp(new PointI(x, y), bar, workArea);
            }
        }
    }

    /// <summary>Work area of a free position: the monitor holding the top-left, else the one the bar overlaps most
    /// (a bar dropped partly off the left edge has its top-left outside every monitor); null → default place.
    /// Also used to decide how many words fit (the same monitor as the placement).</summary>
    public static RectI? FreeArea(PointI f, SizeI bar, IReadOnlyList<RectI> workAreas)
    {
        RectI? best = null;
        long bestArea = 0;
        foreach (var wa in workAreas)
        {
            if (wa.Contains(f)) return wa;
            long w = Math.Min(wa.Right, f.X + bar.W) - (long)Math.Max(wa.Left, f.X);
            long h = Math.Min(wa.Bottom, f.Y + bar.H) - (long)Math.Max(wa.Top, f.Y);
            if (w > 0 && h > 0 && w * h > bestArea) { bestArea = w * h; best = wa; }
        }
        return best;
    }

    /// <summary>Free mode without a (valid) saved place: bottom-centre of the primary work area.</summary>
    public static PointI DefaultFree(SizeI bar, RectI primary) =>
        Clamp(new PointI(primary.Left + (primary.Width - bar.W) / 2, primary.Bottom - bar.H - DockMargin), bar, primary);

    /// <summary>How many words, from the first, fit in <paramref name="available"/> px next to the bar's fixed part
    /// (border, grip and — plan 10B — the spelling marker, all in <paramref name="fixedWidth"/>); at least one word when
    /// there is any (the bar always shows its first word), none when there is none (a marker-only bar).</summary>
    public static int WordsThatFit(int fixedWidth, IReadOnlyList<int> wordWidths, int available)
    {
        int n = 0;
        long w = fixedWidth;
        foreach (var x in wordWidths)
        {
            if (n > 0 && w + x > available) break;
            w += x;
            n++;
        }
        return n;
    }

    /// <summary>Keep the bar inside <paramref name="wa"/> (left/top win when the bar is larger than the area).</summary>
    public static PointI Clamp(PointI p, SizeI bar, RectI wa) =>
        new(Math.Max(wa.Left, Math.Min(p.X, wa.Right - bar.W)), Math.Max(wa.Top, Math.Min(p.Y, wa.Bottom - bar.H)));
}
