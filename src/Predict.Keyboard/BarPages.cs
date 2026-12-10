using System;
using System.Collections.Generic;
using Predict.Core;

namespace Predict.Keyboard;

/// <summary>
/// 0.12.0 (teacher feedback I6, D39): the pages of the same-sound words behind the arrows ◀ ▶ at the right of the bar.
/// Page 1 is the bar as shown (the very list object the controller holds, so a correction or a « ne » group bound to it
/// still matches when the pupil comes back to it); the next pages hold the other same-sound words (or the rest of a
/// same-sound-only / ≈ list), <c>pageSize</c> at a time, at most <c>maxPages</c> pages (<see cref="Retrim"/> may add one when a later page is trimmed to fit); a word of page 1 is never shown
/// again (the pinned typed word included). ◀ is disabled on page 1; ▶ is never disabled: on the last page it is ⟲ and goes
/// back to page 1 (owner 2026-12-10: F9 always does something, a child who only uses F9 never gets stuck). Pure (no WPF),
/// UI thread.
/// </summary>
internal sealed class BarPages
{
    public const int DefaultMaxPages = 3;

    private readonly List<IReadOnlyList<Suggestion>> _pages;
    private readonly int _pageSize;

    private BarPages(List<IReadOnlyList<Suggestion>> pages, int pageSize) { _pages = pages; _pageSize = pageSize; }

    /// <summary>The pages, or null when <paramref name="rest"/> holds nothing new (no arrow).</summary>
    /// <param name="page1">the bar as it is (its list object is page 1, whatever its length).</param>
    /// <param name="visible">the tiles page 1 really shows (trimmed to fit the screen); the words beyond them are not
    /// repeated either way.</param>
    /// <param name="rest">the candidates for the next pages, best first.</param>
    /// <param name="pageSize">tiles per page (page 1's visible tiles).</param>
    public static BarPages? Build(IReadOnlyList<Suggestion> page1, int visible, IReadOnlyList<Suggestion> rest, int pageSize,
                                  int maxPages = DefaultMaxPages)
    {
        if (pageSize < 1 || maxPages < 2 || rest.Count == 0) return null;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < page1.Count && i < Math.Max(0, visible); i++) seen.Add(page1[i].Word);
        var more = new List<Suggestion>();
        foreach (var s in rest)
            if (seen.Add(s.Word)) more.Add(s);
        if (more.Count == 0) return null;
        var pages = new List<IReadOnlyList<Suggestion>> { page1 };
        for (int at = 0; at < more.Count && pages.Count < maxPages; at += pageSize)
            pages.Add(more.GetRange(at, Math.Min(pageSize, more.Count - at)));
        return new BarPages(pages, pageSize);
    }

    /// <summary>Number of pages (≥ 2).</summary>
    public int Count => _pages.Count;
    /// <summary>The page shown, 0-based.</summary>
    public int Index { get; private set; }
    public IReadOnlyList<Suggestion> Current => _pages[Index];
    public bool CanPrev => Index > 0;
    /// <summary>The last page is shown: ▶ is ⟲ (back to page 1).</summary>
    public bool AtLast => Index == _pages.Count - 1;

    /// <summary>The next page, or page 1 from the last one (⟲). Always moves.</summary>
    public bool Next() { Index = AtLast ? 0 : Index + 1; return true; }

    /// <summary>The previous page; false on page 1.</summary>
    public bool Prev() { if (!CanPrev) return false; Index--; return true; }

    /// <summary>
    /// Review I6: the page shown (2 or later) was trimmed to fit the screen — its words are wider than page 1's — and shows
    /// only <paramref name="shown"/> tiles. The trimmed words move to the start of the next page and the later pages are cut
    /// again (page size kept, possibly one page more), so no word is lost. False (nothing changes) on page 1 (its trimmed
    /// words are already on page 2) or when nothing was trimmed.
    /// </summary>
    public bool Retrim(int shown)
    {
        if (Index == 0 || shown < 1 || shown >= Current.Count) return false;
        var cur = Current;
        var tail = new List<Suggestion>();
        for (int i = shown; i < cur.Count; i++) tail.Add(cur[i]);
        for (int p = Index + 1; p < _pages.Count; p++) tail.AddRange(_pages[p]);
        var kept = new List<Suggestion>(shown);
        for (int i = 0; i < shown; i++) kept.Add(cur[i]);
        _pages.RemoveRange(Index, _pages.Count - Index);
        _pages.Add(kept);
        for (int at = 0; at < tail.Count; at += _pageSize) _pages.Add(tail.GetRange(at, Math.Min(_pageSize, tail.Count - at)));
        return true;
    }

    /// <summary>« 2/3 » under ▶.</summary>
    public string Label => Strings.PagerLabel(Index + 1, Count);
    /// <summary>UI Automation name of ▶ (« Page suivante, 1 sur 2 »; on the last page ⟲ « Revenir à la première page, 2 sur 2 »).</summary>
    public string NextName => AtLast ? Strings.PagerFirstName(Index + 1, Count) : Strings.PagerNextName(Index + 1, Count);
    public static string PrevName => Strings.PagerPrevName;

    /// <summary>The polite announcement after a flip (« Page 2 sur 3 : sain, ceint »): the words of the page, at most
    /// <paramref name="shown"/> of them (those on screen).</summary>
    public string Announcement(int shown)
    {
        var words = new List<string>();
        for (int i = 0; i < Current.Count && i < shown; i++) words.Add(Current[i].Word);
        return Strings.PagerAnnouncement(Index + 1, Count, string.Join(Strings.PagerWordSep, words));
    }

    /// <summary>The ≈ list's correction for the page shown: the same finished word, separator, version and window, bound to
    /// this page's list (else a word of page 2 would go in at the caret instead of replacing the word). Page 1 gives back a
    /// target equal to the original one. Null stays null.</summary>
    public SoundAlikeCorrection.Target? Rebind(SoundAlikeCorrection.Target? fix) => fix is null ? null : fix with { List = Current };
}
