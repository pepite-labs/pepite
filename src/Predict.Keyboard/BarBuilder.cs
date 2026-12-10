using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Path = System.Windows.Shapes.Path;
using Predict.Core;

namespace Predict.Keyboard;

/// <summary>Everything that decides how one suggestion looks (size, picture slot, F-label, font, spacing).</summary>
/// <param name="Click">owner 2026-11-25, « Clic sur un mot » (listen before inserting): only the tooltip and the UIA help
/// text change (the tile itself looks the same).</param>
/// <param name="KeysListenFirst">« Touches F1–F8 : 1er appui : écouter, 2e : insérer »: the UIA help text.</param>
/// <param name="ListenButton">option D: the speaker band under the word (the tile gets taller, never wider).</param>
/// <param name="Plural">0.12.0 (D38): how the picture of a plural noun is drawn (« Pluriel en image »).</param>
internal sealed record BarLook(BarMetrics Metrics, bool Pictures, bool ShowKeys, ResolvedFont Font, LetterSpacing Spacing,
                               ClickMode Click = ClickMode.Insert, bool KeysListenFirst = false, bool ListenButton = false,
                               PluralPictures Plural = PluralPictures.Twice)
{
    public static BarLook Default(FontCatalog fonts) =>
        new(BarMetrics.For(BarSize.M), true, true, fonts.Resolve(BarFont.SegoeUI), LetterSpacing.Normal);
}

/// <summary>The styles of a tile (App.xaml): the plain tile, and with option D its word part, its speaker band and the ring
/// around both.</summary>
internal sealed record BarStyles(Style Tile, Style Word, Style Band, Style Ring)
{
    public static BarStyles From(FrameworkElement e) =>
        new((Style)e.FindResource("Sugg"), (Style)e.FindResource("SuggWord"), (Style)e.FindResource("SuggBand"), (Style)e.FindResource("SuggRing"));
}

/// <summary>One tile of the bar: <c>Root</c> goes into the bar (one child per word); <c>Word</c> is the button that inserts
/// (the whole tile when option D is off; a <see cref="TileButton"/>: its UI Automation Invoke is not a mouse click);
/// <c>Band</c> the speaker band (option D), a sibling of the word button, never nested in it (a routed Click would bubble
/// from the band to the word).</summary>
internal sealed record BarTile(FrameworkElement Root, TileButton Word, Button? Band);

/// <summary>
/// Builds one suggestion button of the bar — shared by the bar window, the settings preview and the render
/// sheets. Colours: blue = completion of what was typed, green = phonetic match, orange = letter inversion/typo.
/// The F-label stays Segoe UI (UI chrome); only the word uses the chosen font. Normal spacing keeps a plain
/// <see cref="TextBlock"/> (pixel-identical to iterations 1–2, kerning kept); wider spacings use <see cref="SpacedText"/>.
/// </summary>
internal static class BarBuilder
{
    /// <summary>Owner 2026-11-25: the tile whose word was heard and waits for its confirming press (« Écouter avant
    /// d'insérer »). Set on the tile's root and inherited by its parts: the template draws a white ring (a shape, not only a
    /// colour: WCAG 2.2 SC 1.4.1 / 1.4.11) and the speaker band shows a third wave.</summary>
    public static readonly DependencyProperty ListeningProperty = DependencyProperty.RegisterAttached(
        "Listening", typeof(bool), typeof(BarBuilder), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));
    public static bool GetListening(DependencyObject d) => (bool)d.GetValue(ListeningProperty);
    public static void SetListening(DependencyObject d, bool value) => d.SetValue(ListeningProperty, value);

    public static readonly Brush Blue = Frozen(0x2D, 0x7D, 0xD2), Green = Frozen(0x2E, 0x9E, 0x5B),
                                  Orange = Frozen(0xD9, 0x7B, 0x16), White = Frozen(0xFF, 0xFF, 0xFF);
    private static readonly FontFamily Chrome = new("Segoe UI");

    /// <param name="slot">the picture slot (border + image), null when the look has no pictures.</param>
    /// <param name="fallback">true when the word fell back to a TextBlock (a character missing from the font).</param>
    public static TileButton MakeButton(int i, Suggestion s, BarLook look, Style style, out (Border Slot, Image Img)? slot, out bool fallback)
    {
        var m = look.Metrics;
        var sp = new StackPanel();
        if (look.ShowKeys)
            sp.Children.Add(new TextBlock { Text = $"F{i + 1}", FontSize = m.LabelPt, FontFamily = Chrome, Opacity = 0.75,
                                            HorizontalAlignment = HorizontalAlignment.Center });
        slot = null;
        if (look.Pictures)
        {
            // same size with or without a picture: the bar height is constant and late pictures never move it
            var img = new Image { Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            var border = new Border
            {
                Width = m.PictureDip, Height = m.PictureDip, CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 2, 0, 4),
                Padding = new Thickness(2), Background = Brushes.Transparent, Child = img, HorizontalAlignment = HorizontalAlignment.Center,
            };
            sp.Children.Add(border);
            slot = (border, img);
        }
        fallback = false;
        var f = look.Font;
        double spacing = FontSpecs.SpacingEm(look.Spacing);
        if (spacing > 0 && f.Glyphs != null)
        {
            var st = new SpacedText(s.Word, f.Glyphs, f.Family, f.Weight, m.WordPt, spacing, White) { HorizontalAlignment = HorizontalAlignment.Center };
            fallback = st.Fallback;
            sp.Children.Add(st);
        }
        else
            sp.Children.Add(new TextBlock { Text = s.Word, FontSize = m.WordPt, FontFamily = f.Family, FontWeight = f.Weight,
                                            HorizontalAlignment = HorizontalAlignment.Center });
        var b = new TileButton   // a UI Automation Invoke follows « Touches F1–F8 », not the mouse Click (owner 2026-11-25)
        {
            Style = style,
            Content = sp,
            Padding = new Thickness(m.PadH, m.PadTop, m.PadH, m.PadBottom),
            Background = s.Kind switch { MatchKind.Phonetic => Green, MatchKind.Edit => Orange, _ => Blue },
            ToolTip = s.Kind switch
            {
                MatchKind.Phonetic => Strings.TipPhonetic,
                MatchKind.Edit => Strings.TipEdit,
                _ => Strings.TipPrefix,
            } + Strings.TipActionsFor(look.Click, look.ListenButton),
        };
        System.Windows.Automation.AutomationProperties.SetName(b, s.Word);
        System.Windows.Automation.AutomationProperties.SetHelpText(b,
            Strings.TileHelp(look.ShowKeys ? i + 1 : null, look.KeysListenFirst, look.Click, look.ListenButton));
        ToolTipService.SetPlacement(b, System.Windows.Controls.Primitives.PlacementMode.Bottom);   // below the bar: never cover the words nor the line being typed
        ToolTipService.SetInitialShowDelay(b, 1200);
        return b;
    }

    private static readonly Brush BadgeFill = Frozen(PluralLook.BadgeFill), BadgeInk = Frozen(PluralLook.BadgeInk),
                                  BadgeRing = Frozen(PluralLook.BadgeRing);

    /// <summary>
    /// Put a picture in a tile's slot (bar, ≈ list, reading tiles, settings preview, render sheets) and give the slot its white
    /// background. 0.12.0 (D38): <paramref name="plural"/> — a plural noun pictured through its singular (the pack's
    /// <c>plural_picto</c>; the caller passes false for a teacher's or a name's picture) — is drawn as <paramref name="style"/>
    /// says (<see cref="PluralLook"/>): the extra copies share the same frozen bitmap, the slot keeps its size. Idempotent: a
    /// slot shown again (a late picture, a reused slot) is rebuilt from <paramref name="img"/>. UI thread.
    /// </summary>
    public static void ShowPicture(Border slot, Image img, ImageSource src, bool plural, PluralPictures style)
    {
        img.Source = src;
        img.Opacity = 1;
        slot.Background = White;   // ARASAAC's black outlines are unreadable on blue/green/orange
        double h = double.IsNaN(slot.Height) ? slot.ActualHeight : slot.Height;   // every slot has its Height (BarMetrics)
        double inner = Math.Max(1, h - slot.Padding.Top - slot.Padding.Bottom);
        var layout = PluralLook.For(style, plural, inner);
        if (img.Parent is Canvas old && !ReferenceEquals(slot.Child, img)) old.Children.Remove(img);
        if (layout.Single)
        {
            img.Width = img.Height = double.NaN;
            if (!ReferenceEquals(slot.Child, img)) slot.Child = img;
            return;
        }
        if (ReferenceEquals(slot.Child, img)) slot.Child = null;
        var canvas = new Canvas { Width = inner, Height = inner };   // no clip: the « + » disc may stick out over the tile
        for (int k = 0; k < layout.Copies.Count; k++)
        {
            var c = layout.Copies[k];
            var im = k == layout.Copies.Count - 1 ? img : new Image { Source = src, Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(im, BitmapScalingMode.HighQuality);
            im.Width = im.Height = c.Size;
            im.Opacity = c.Opacity;
            Canvas.SetLeft(im, c.X);
            Canvas.SetTop(im, c.Y);
            canvas.Children.Add(im);
        }
        if (layout.Badge is { } b)
        {
            var disc = new Border
            {
                Width = b.Diameter, Height = b.Diameter, CornerRadius = new CornerRadius(b.Diameter / 2), Background = BadgeFill,
                BorderBrush = BadgeRing, BorderThickness = new Thickness(b.Ring),
                Child = Cross(b.CrossDip, b.BarDip),   // a shape: screen readers never read « plus » (the tile's name is the word)
            };
            Canvas.SetLeft(disc, b.X);
            Canvas.SetTop(disc, b.Y);
            canvas.Children.Add(disc);
        }
        slot.Child = canvas;
    }

    /// <summary>The « + » of the plural disc: two crossed bars, centred.</summary>
    private static Path Cross(double size, double bar)
    {
        double o = (size - bar) / 2;
        var g = new GeometryGroup { FillRule = FillRule.Nonzero };
        g.Children.Add(new RectangleGeometry(new Rect(0, o, size, bar)));
        g.Children.Add(new RectangleGeometry(new Rect(o, 0, bar, size)));
        g.Freeze();
        return new Path
        {
            Data = g, Fill = BadgeInk, Width = size, Height = size,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
    }

    /// <summary>0.12.0 (D12 amended): the neutral ring and symbol of ✓ / ≈ / ? — see <see cref="MarkerLook"/>.</summary>
    public static readonly Brush MarkerInk = Frozen((byte)((MarkerLook.Ink >> 16) & 0xFF), (byte)((MarkerLook.Ink >> 8) & 0xFF), (byte)(MarkerLook.Ink & 0xFF));
    /// <summary>0.11.0 (plan negation, owner Q4): the « ne » marker's amber — discreet, and dark enough for its white text
    /// (#8A5A00 on white text: contrast 5.9:1, WCAG 2.2 SC 1.4.3 AA for normal text).</summary>
    public static readonly Brush Amber = Frozen(0x8A, 0x5A, 0x00);
    private static readonly FontFamily Symbols = new("Segoe UI Symbol, Segoe UI");

    /// <summary>The marker's fill (null: the neutral ring of <see cref="MarkerInk"/>), symbol, accessible name and action
    /// hint (null: nothing to do on a click).</summary>
    /// <remarks>0.12.0 (D37): in « Mode entraînement » (<paramref name="training"/>) a click on « ? » reads the word again
    /// instead of offering to add it (owner decision 4): its tooltip and help text say so.</remarks>
    public static (Brush? Fill, string Symbol, string Name, string? Action) MarkerSpec(SpellingMark mark, bool training = false)
    {
        Brush? fill = MarkerLook.Neutral(mark) ? null : Amber;   // the unit-tested rule decides what is drawn
        return mark switch
        {
            SpellingMark.Known => (fill, "✓", Strings.SpellKnownName, null),
            SpellingMark.SoundsLike => (fill, "≈", Strings.SpellSoundsName, Strings.SpellSoundsAction),
            SpellingMark.Grammar => (fill, "ne", Strings.SpellNegationName, Strings.SpellNegationAction),   // 0.11.0, owner Q4
            _ => (fill, "?", Strings.SpellUnknownName, training ? Strings.SpellUnknownTrainingAction : Strings.SpellUnknownAction),
        };
    }

    /// <summary>
    /// Plan 10B (Q9): the round spelling marker left of the words — a symbol (✓ ≈ ?, never ✗) in a neutral light-grey ring
    /// (0.12.0, D12 amended; the « ne » marker keeps its amber disc and white text), with an accessible name (« Orthographe :
    /// mot inconnu ») and a tooltip. Diameter = the F-label line + the word line when the bar has pictures (room enough), the
    /// word line alone without them, so the marker never makes the bar taller. Above it, like the tiles, the key that acts on it (« F9 », for ≈ and ? only; an
    /// empty line of the same height for ✓). Not focusable (the bar never takes the focus); UI Automation can invoke it.
    /// </summary>
    /// <param name="keyLabel">0.12.0 (I6, D39): false while the arrows ◀ ▶ are shown — they own F9 then, so the marker's key
    /// line stays empty and its tooltip / help text drop « (F9) » (a click still acts).</param>
    public static Button MakeMarker(SpellingMark mark, BarLook look, Style style, bool training = false, bool keyLabel = true)
    {
        var m = look.Metrics;
        var (fill, symbol, name, action) = MarkerSpec(mark, training);
        double d = m.MarkerDiameter(look.Pictures);
        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        if (look.ShowKeys)
            sp.Children.Add(new TextBlock { Text = action != null && keyLabel ? Strings.PagerKeyNext : " ", FontSize = m.LabelPt, FontFamily = Chrome, Opacity = 0.75,
                                            HorizontalAlignment = HorizontalAlignment.Center });
        var circle = new Border
        {
            Width = d, Height = d, CornerRadius = new CornerRadius(d / 2), HorizontalAlignment = HorizontalAlignment.Center,
            Background = fill ?? Brushes.Transparent, BorderBrush = fill is null ? MarkerInk : null,
            BorderThickness = new Thickness(fill is null ? MarkerLook.Ring(d) : 0),
            Child = new TextBlock
            {
                Text = symbol, FontFamily = Symbols, FontSize = Math.Round(d * (symbol.Length > 1 ? 0.45 : 0.6)), FontWeight = FontWeights.Bold,
                Foreground = fill is null ? MarkerInk : White,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        };
        sp.Children.Add(circle);
        var b = new Button
        {
            Style = style, Content = sp, Background = Brushes.Transparent, VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(Math.Max(2, m.PadH / 3), m.PadTop, Math.Max(2, m.PadH / 3), m.PadBottom),
            ToolTip = name + (action != null ? Strings.SpellActionSep + action + (look.ShowKeys && keyLabel ? Strings.SpellKeyF9 : "") : "") + Strings.SpellListen,
        };
        System.Windows.Automation.AutomationProperties.SetAutomationId(b, "SpellingMarker");
        System.Windows.Automation.AutomationProperties.SetName(b, name);
        System.Windows.Automation.AutomationProperties.SetHelpText(b, action is null ? "" : action + (look.ShowKeys && keyLabel ? Strings.SpellKeyF9 : ""));
        ToolTipService.SetPlacement(b, System.Windows.Controls.Primitives.PlacementMode.Bottom);
        ToolTipService.SetInitialShowDelay(b, 1200);
        return b;
    }

    private static readonly Brush PagerFill = Frozen(PagerLook.Fill), PagerOutline = Frozen(PagerLook.Outline), PagerInk = Frozen(PagerLook.Ink);

    /// <summary>
    /// 0.12.0 (teacher feedback I6, D39): the arrows ◀ ▶ of the same-sound pages, one fixed group right of the words —
    /// two non-focusable <see cref="TileButton"/>s (UIA <c>PrevPage</c> « Page précédente » and <c>NextPage</c> « Page
    /// suivante, 1 sur 2 », Invoke on both), each at least <see cref="BarMetrics.PagerDip"/> wide, full tile height: a
    /// neutral grey tile with a light outline and a white vector chevron (<see cref="PagerLook"/>), the key above it when the
    /// keys are on (« Maj+F9 » over ◀, « F9 » over ▶) and the page « n/N » under ▶ (an empty line of the same height under ◀,
    /// so both chevrons line up). ◀ is dimmed and not invokable on page 1; ▶ is never disabled: on the last page it shows ⟲
    /// (« Revenir à la première page ») and goes back to page 1 (owner 2026-12-10). The group's width is the same on every page.
    /// </summary>
    public static (StackPanel Group, TileButton Prev, TileButton Next) MakePager(BarLook look, int index, int count)
    {
        var m = look.Metrics;
        var prev = MakeArrow(look, PagerLook.PrevChevron, Strings.PagerKeyPrev, " ");
        var next = MakeArrow(look, PagerLook.NextChevron, Strings.PagerKeyNext, Strings.PagerLabel(index + 1, count));
        System.Windows.Automation.AutomationProperties.SetAutomationId(prev, "PrevPage");
        System.Windows.Automation.AutomationProperties.SetAutomationId(next, "NextPage");
        System.Windows.Automation.AutomationProperties.SetHelpText(prev, Strings.PagerPrevHelp + (look.ShowKeys ? Strings.PagerKeyPrevHint : ""));
        System.Windows.Automation.AutomationProperties.SetHelpText(next, Strings.PagerNextHelp + (look.ShowKeys ? Strings.PagerKeyNextHint : ""));
        prev.ToolTip = Strings.PagerPrevName + Strings.SpellActionSep + Strings.PagerPrevHelp + (look.ShowKeys ? Strings.PagerKeyPrevHint : "");
        var group = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(Math.Max(2, m.PadH / 3), 0, 0, 0) };
        group.Children.Add(prev);
        group.Children.Add(next);
        SetPager(prev, next, index, count);
        return (group, prev, next);
    }

    /// <summary>The group's state for page <paramref name="index"/> (0-based) of <paramref name="count"/>: ◀ / ▶ enabled or
    /// dimmed, the « n/N » line, ▶'s accessible name and tooltip. No size changes (the label keeps its width class).</summary>
    public static void SetPager(TileButton prev, TileButton next, int index, int count)
    {
        // owner 2026-12-10: ◀ disabled on page 1; ▶ never disabled — ⟲ on the last page, back to page 1 (F9 always acts)
        bool last = index >= count - 1;
        prev.IsEnabled = index > 0;
        prev.Opacity = prev.IsEnabled ? 1 : PagerLook.DisabledOpacity;
        next.IsEnabled = true;
        next.Opacity = 1;
        System.Windows.Automation.AutomationProperties.SetName(prev, Strings.PagerPrevName);
        string name = last ? Strings.PagerFirstName(index + 1, count) : Strings.PagerNextName(index + 1, count);
        string help = last ? Strings.PagerFirstHelp : Strings.PagerNextHelp;
        bool keys = next.Tag is true;
        System.Windows.Automation.AutomationProperties.SetName(next, name);
        System.Windows.Automation.AutomationProperties.SetHelpText(next, help + (keys ? Strings.PagerKeyNextHint : ""));
        next.ToolTip = name + Strings.SpellActionSep + help + (keys ? Strings.PagerKeyNextHint : "");
        if (next.Content is StackPanel sp && sp.Children.Count > 1)
        {
            if (sp.Children[^1] is TextBlock n) n.Text = Strings.PagerLabel(index + 1, count);
            if (sp.Children[^2] is Viewbox { Child: Canvas { Children.Count: > 0 } c } && c.Children[0] is Path p)
                p.Data = Geometry.Parse(PagerLook.NextGlyph(index, count));
        }
    }

    /// <summary>One arrow: [key line] chevron [page line], vertically centred in a full-height outlined grey tile.</summary>
    private static TileButton MakeArrow(BarLook look, string chevron, string key, string under)
    {
        var m = look.Metrics;
        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        if (look.ShowKeys)
            sp.Children.Add(new TextBlock { Text = key, FontSize = m.LabelPt, FontFamily = Chrome, Opacity = 0.75, Foreground = White,
                                            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 2) });
        double icon = Math.Round(Math.Min(m.PagerDip - 6, m.WordPt * 1.3));
        var path = new Path
        {
            Data = Geometry.Parse(chevron), Stroke = PagerInk, StrokeThickness = 3,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
        };
        var c = new Canvas { Width = 24, Height = 24 };
        c.Children.Add(path);
        sp.Children.Add(new Viewbox { Width = icon, Height = icon, Child = c, HorizontalAlignment = HorizontalAlignment.Center });
        sp.Children.Add(new TextBlock { Text = under, FontSize = m.LabelPt, FontFamily = Chrome, Opacity = 0.75, Foreground = White,
                                        HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) });
        var b = new TileButton
        {
            Content = sp, Focusable = false, MinWidth = m.PagerDip, Margin = new Thickness(3), Padding = new Thickness(2, m.PadTop, 2, m.PadBottom),
            VerticalAlignment = VerticalAlignment.Stretch, Cursor = System.Windows.Input.Cursors.Hand, Tag = look.ShowKeys,
            Template = PagerTemplate,
        };
        ToolTipService.SetPlacement(b, System.Windows.Controls.Primitives.PlacementMode.Bottom);
        ToolTipService.SetInitialShowDelay(b, 1200);
        ToolTipService.SetShowOnDisabled(b, true);
        return b;
    }

    private static readonly ControlTemplate PagerTemplate = MakePagerTemplate();

    /// <summary>The arrow's template: the grey fill, a 1 DIP outline, the tile's corner radius; dimmed under the mouse like a
    /// tile (no system chrome).</summary>
    private static ControlTemplate MakePagerTemplate()
    {
        var border = new FrameworkElementFactory(typeof(Border), "B");
        border.SetValue(Border.BackgroundProperty, PagerFill);
        border.SetValue(Border.BorderBrushProperty, PagerOutline);
        border.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(cp);
        var t = new ControlTemplate(typeof(Button)) { VisualTree = border };
        var hover = new MultiTrigger();
        hover.Conditions.Add(new Condition(UIElement.IsMouseOverProperty, true));
        hover.Conditions.Add(new Condition(UIElement.IsEnabledProperty, true));
        hover.Setters.Add(new Setter(UIElement.OpacityProperty, 0.8, "B"));
        t.Triggers.Add(hover);
        t.Seal();
        return t;
    }

    /// <summary>
    /// A whole tile. Option D off: today's button (<see cref="MakeButton"/> with the <c>Sugg</c> style), pixel-identical.
    /// Option D on (owner answer 8): a ring border holding a vertical grid of two sibling buttons — the word (top corners
    /// rounded) and, under it, the full-width speaker band (bottom corners rounded, the tile's colour darkened by 25 %),
    /// <see cref="BarMetrics.ListenBandDip"/> high, with a vector speaker icon (no font). The band has its own UIA id
    /// (<c>Listen{n}</c>), name (« Écouter {mot} ») and tooltip; nothing in the bar is focusable.
    /// </summary>
    public static BarTile MakeTile(int i, Suggestion s, BarLook look, BarStyles styles, out (Border Slot, Image Img)? slot, out bool fallback)
    {
        if (!look.ListenButton)
        {
            var plain = MakeButton(i, s, look, styles.Tile, out slot, out fallback);
            return new BarTile(plain, plain, null);
        }
        var word = MakeButton(i, s, look, styles.Word, out slot, out fallback);
        var band = new Button
        {
            Style = styles.Band, Background = word.Background, Height = look.Metrics.ListenBandDip,
            Content = SpeakerIcon(Math.Round(look.Metrics.ListenBandDip * 0.72)), ToolTip = Strings.ListenButtonTip,
        };
        System.Windows.Automation.AutomationProperties.SetAutomationId(band, "Listen" + (i + 1));
        System.Windows.Automation.AutomationProperties.SetName(band, string.Format(Strings.ListenButtonName, s.Word));
        ToolTipService.SetPlacement(band, System.Windows.Controls.Primitives.PlacementMode.Bottom);
        ToolTipService.SetInitialShowDelay(band, 1200);
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(band, 1);
        grid.Children.Add(word);
        grid.Children.Add(band);
        var ring = new Border { Style = styles.Ring, Child = grid };
        return new BarTile(ring, word, band);
    }

    /// <summary>The word button of a tile root (the root itself when option D is off).</summary>
    public static Button? WordButtonOf(UIElement root) =>
        root as Button ?? (root is Border { Child: Grid g } && g.Children.Count > 0 ? g.Children[0] as Button : null);

    /// <summary>Speaker body and two waves (white strokes in a 24-unit box), plus a third wave shown only while the tile is
    /// armed (<see cref="ListeningProperty"/>, inherited).</summary>
    private static Viewbox SpeakerIcon(double size)
    {
        var c = new Canvas { Width = 24, Height = 24 };
        c.Children.Add(new Path { Data = Geometry.Parse("M2,9 L7,9 L12,4 L12,20 L7,15 L2,15 Z"), Fill = White });
        static Path Wave(string d) => new()
        {
            Data = Geometry.Parse(d), Stroke = White, StrokeThickness = 2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
        };
        c.Children.Add(Wave("M15,9 A4,4 0 0 1 15,15"));
        c.Children.Add(Wave("M17.5,6.5 A7.5,7.5 0 0 1 17.5,17.5"));
        var third = Wave("M20,4 A11,11 0 0 1 20,20");
        third.Style = ThirdWave;
        c.Children.Add(third);
        return new Viewbox
        {
            Width = size, Height = size, Child = c, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
    }

    private static readonly Style ThirdWave = MakeThirdWave();

    private static Style MakeThirdWave()
    {
        var st = new Style(typeof(Path));
        st.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Hidden));
        var t = new Trigger { Property = ListeningProperty, Value = true };
        t.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible));
        st.Triggers.Add(t);
        st.Seal();
        return st;
    }

    private static Brush Frozen(byte r, byte g, byte b) { var x = new SolidColorBrush(Color.FromRgb(r, g, b)); x.Freeze(); return x; }
    private static Brush Frozen(uint rgb) => Frozen((byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF));
}
