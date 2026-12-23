using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Predict.Core;

namespace Predict.Keyboard;

/// <summary>The « Plusieurs élèves » section of Réglages (plan 09): is teacher management on, turn it on, open the
/// Espace enseignant.</summary>
/// <param name="CanSave">false in an in-memory session (the profiles folder is unusable): activation is disabled.</param>
internal sealed record PupilsSection(Func<bool> ManagementOn, Func<bool> CanSave, Action Activate, Action OpenTeacher);

/// <summary>« Afficher le message de bienvenue au prochain démarrage » (plan « aide intégrée »): an app-level flag, the
/// same for every profile — <paramref name="Due"/> reads it, <paramref name="SetDue"/> writes it on « Enregistrer ».</summary>
internal sealed record WelcomeFlag(Func<bool> Due, Action<bool> SetDue);

/// <summary>« Démarrer Pépite avec Windows » (0.13.0, D41): not a profile setting but the Windows account's —
/// <paramref name="View"/> reads the registry / app state now (<see cref="AutostartPolicy.View"/>), <paramref name="Apply"/>
/// changes it on « Enregistrer » and returns null, or what failed (the window then shows a message).</summary>
internal sealed record AutostartBox(Func<AutostartView> View, Func<bool, string?> Apply);

/// <summary>
/// « Réglages » (D8): edits a working copy of the settings with a live preview of the real bar buttons;
/// « Enregistrer » applies and saves, « Annuler » / Esc / closing discards (owner decision 8). Values locked by the
/// machine file are disabled with « Réglé par l'administrateur ». A normal activating window, one instance;
/// while it is in front the bar is hidden and nothing is tracked (our own window). Every control has an
/// AutomationId (scripted tests drive it through UI Automation).
/// </summary>
public partial class SettingsWindow : Window
{
    private static SettingsWindow? _open;

    private readonly ISettingsTarget _service;
    private readonly PupilsSection? _pupils;
    private readonly Speaker? _speaker;
    private readonly PictureStore? _pictures;
    private readonly FontCatalog _fonts;
    private readonly Action<string>? _log;
    private AppSettings _w;           // working copy
    private bool _loading = true;
    private bool _welcomeTouched;     // ShowWelcome changed in this window (else Enregistrer writes nothing for it)
    private readonly WelcomeFlag? _welcome;
    private readonly AutostartBox? _autostart;
    private bool _autostartShown;     // the box's state when the window opened: Enregistrer applies only a change
    private string? _defaultVoice;    // D24: piper:siwis when installed, else the first fr-FR SAPI voice: what "no saved voice" means
    // plan 10B: « Indicateur d'orthographe » on the « Mots » tab — a setting of the profile (saved by Enregistrer, layered,
    // lockable), above the word editor (whose changes are saved at once)
    // 0.12.0 (D37): « Mode entraînement » on the « Mots » tab, above the indicator — a setting of the profile (saved by
    // Enregistrer, layered, lockable); off when the machine file locks the indicator off (SettingsLayering.TrainingRule)
    private readonly CheckBox TrainingBox = new() { Content = Strings.TrainingLabel, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock LockTraining = new();
    private readonly CheckBox SpellingBox = new() { Content = Strings.SpellingIndicatorLabel, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock LockSpelling = new();
    private readonly CheckBox NamePicturesBox = new() { Content = Strings.NamePicturesLabel, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock LockNamePictures = new();
    // D33 (plan dys-sound-tolerance Phase 2): « Sons que l'élève confond » — five pairs, a setting of the profile like the two above
    private readonly CheckBox SoundChJBox = new() { Content = Strings.SoundPairChJLabel, VerticalAlignment = VerticalAlignment.Center };
    private readonly CheckBox SoundFVBox = new() { Content = Strings.SoundPairFVLabel, VerticalAlignment = VerticalAlignment.Center };
    private readonly CheckBox SoundKGBox = new() { Content = Strings.SoundPairKGLabel, VerticalAlignment = VerticalAlignment.Center };
    private readonly CheckBox SoundTDBox = new() { Content = Strings.SoundPairTDLabel, VerticalAlignment = VerticalAlignment.Center };
    private readonly CheckBox SoundPBBox = new() { Content = Strings.SoundPairPBLabel, VerticalAlignment = VerticalAlignment.Center };
    // 0.12.x (D40): the vowel pairs, after p / b (owner Q7)
    private readonly CheckBox SoundEEBox = new() { Content = Strings.SoundPairEELabel, VerticalAlignment = VerticalAlignment.Center };
    private readonly CheckBox SoundUOuBox = new() { Content = Strings.SoundPairUOuLabel, VerticalAlignment = VerticalAlignment.Center };
    // 0.13.0 (D44): the letter confusion « g / j (lettre) », after u / ou
    private readonly CheckBox SoundGJBox = new() { Content = Strings.SoundPairGJLabel, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock LockSoundChJ = new(), LockSoundFV = new(), LockSoundKG = new(), LockSoundTD = new(), LockSoundPB = new(),
                               LockSoundEE = new(), LockSoundUOu = new(), LockSoundGJ = new();

    /// <summary>Open Réglages for <paramref name="target"/> (one window: another profile's request replaces it).</summary>
    internal static void ShowSingle(ISettingsTarget target, PupilsSection? pupils, Speaker? speaker, PictureStore? pictures, FontCatalog fonts,
                                    Action<string>? log, WordsContext? words = null, WelcomeFlag? welcome = null,
                                    AutostartBox? autostart = null)
    {
        if (_open is { } w)
        {
            if (w._service.ProfileId == target.ProfileId) { w.Activate(); return; }
            w.Close();
        }
        var win = _open = new SettingsWindow(target, pupils, speaker, pictures, fonts, log, words, welcome, autostart);
        win.Closed += (_, _) => { if (_open == win) _open = null; };
        win.Show();
        win.Activate();
        log?.Invoke($"settings window opened ({target.ProfileId})");
    }

    /// <summary>A profile switch: the open window shows the previous profile (plan 09).</summary>
    internal static void CloseOpen() => _open?.Close();

    /// <summary>Teacher management was turned on / off: the « Plusieurs élèves » section follows.</summary>
    internal static void RefreshPupils() => _open?.ShowPupils();

    internal SettingsWindow(ISettingsTarget service, PupilsSection? pupils, Speaker? speaker, PictureStore? pictures, FontCatalog fonts,
                            Action<string>? log, WordsContext? words = null, WelcomeFlag? welcome = null, AutostartBox? autostart = null)
    {
        _welcome = welcome;
        _autostart = autostart;
        InitializeComponent();
        // plan 10A: the « Mots » tab edits the words of the profile shown (saved at once, not by Enregistrer); plan 10B: the
        // spelling indicator setting above it
        System.Windows.Automation.AutomationProperties.SetAutomationId(SpellingBox, "SpellingIndicator");
        LockSpelling.Style = (Style)FindResource("Locked");
        var spellRow = new StackPanel { Orientation = Orientation.Horizontal };
        spellRow.Children.Add(SpellingBox);
        spellRow.Children.Add(LockSpelling);
        spellRow.Children.Add(HelpButtonFor("orthographe", "HelpSpelling", Strings.SpellingIndicatorLabel.Replace("_", ""), new Thickness(12, 0, 0, 0)));
        var spellHint = new TextBlock { Text = Strings.SpellingIndicatorHint, TextWrapping = TextWrapping.Wrap, MaxWidth = 620, Opacity = 0.75,
                                        Margin = new Thickness(0, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        System.Windows.Automation.AutomationProperties.SetAutomationId(spellHint, "SpellingIndicatorHint");
        System.Windows.Automation.AutomationProperties.SetHelpText(SpellingBox, Strings.SpellingIndicatorHint);
        var spellPanel = new StackPanel { Margin = new Thickness(0, 8, 0, 10), Tag = "aide:orthographe" };
        spellPanel.Children.Add(TrainingPanel());
        spellPanel.Children.Add(spellRow);
        spellPanel.Children.Add(spellHint);
        // plan 10C: « Images pour les noms propres » (flags of the « Noms propres » pack, the teacher's pictures of names)
        System.Windows.Automation.AutomationProperties.SetAutomationId(NamePicturesBox, "NamePictures");
        System.Windows.Automation.AutomationProperties.SetHelpText(NamePicturesBox, Strings.NamePicturesHint);
        LockNamePictures.Style = (Style)FindResource("Locked");
        var namesRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        namesRow.Children.Add(NamePicturesBox);
        namesRow.Children.Add(LockNamePictures);
        spellPanel.Children.Add(namesRow);
        spellPanel.Children.Add(new TextBlock { Text = Strings.NamePicturesHint, TextWrapping = TextWrapping.Wrap, MaxWidth = 620, Opacity = 0.75,
                                                Margin = new Thickness(0, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Left });
        spellPanel.Children.Add(SoundPairsPanel());
        var wordsDock = new DockPanel();
        DockPanel.SetDock(spellPanel, Dock.Top);
        wordsDock.Children.Add(spellPanel);
        if (words != null)
            wordsDock.Children.Add(new WordEditor(words, service.ProfileId, teacher: false,
                                                  HelpButtonFor("mes-mots", "HelpMyWords", Strings.MyWordsList, new Thickness(10, 0, 0, 0)))
                                   { Tag = "aide:mes-mots" });
        // 0.11.0: « Classe »'s Mots tab is taller than a 768-pixel screen: the window never outgrows the work area and the
        // tab scrolls (reviewer 2026-11-27); 0.11.1: « Barre et voix » scrolls too (GeneralScroll, XAML) — at 1920×1080
        // its last sections were under the button row
        WordsTab.Content = Ui.Scroll(wordsDock);
        Ui.ForwardWheel(GeneralScroll);
        Ui.FitToWorkArea(this);
        // Enter in the word search box must not « Enregistrer » and close the window
        Tabs.SelectionChanged += (_, e) => { if (e.OriginalSource == Tabs) SaveButton.IsDefault = Tabs.SelectedItem != WordsTab; };
        _service = service;
        _pupils = pupils;
        Title = service.ProfileName is { } pn ? string.Format(Strings.SettingsTitleFor, pn) : Strings.SettingsTitle;
        _speaker = speaker;
        _pictures = pictures;
        _fonts = fonts;
        _log = log;
        _w = service.Current;
        Icon = AboutWindow.AppIcon(16);

        for (int i = AppSettings.MinWords; i <= AppSettings.MaxWords; i++) WordCount.Items.Add(i);
        // 0.12.0 (D36): 1–4 offered; 0 (« dès l'espace ») only appears when a settings file set it (Load)
        for (int i = AppSettings.FirstOfferedMinLetters; i <= AppSettings.MaxMinLetters; i++) MinLettersBox.Items.Add(MinLettersItem(i));
        foreach (var spec in FontSpecs.All)
        {
            bool ok = fonts.IsAvailable(spec.Font);
            var name = FontLabel(spec.Font);
            var item = new ComboBoxItem
            {
                Content = ok ? name : string.Format(Strings.FontMissing, name), Tag = spec.Font, IsEnabled = ok,
                FontFamily = fonts.Resolve(spec.Font).Family, FontWeight = fonts.Resolve(spec.Font).Weight,
            };
            System.Windows.Automation.AutomationProperties.SetAutomationId(item, "Font-" + AppSettings.FontNames[spec.Font]);
            FontBox.Items.Add(item);
        }
        // 2026-11-25 owner: « Clic sur un mot » and « Touches F1–F8 » (listen before inserting)
        foreach (var (mode, text) in new[] { (ClickMode.Insert, Strings.ClickInsert), (ClickMode.ListenFirst, Strings.ClickListenFirst),
                                             (ClickMode.ListenDouble, Strings.ClickListenDouble) })
        {
            var item = new ComboBoxItem { Content = text, Tag = mode };
            System.Windows.Automation.AutomationProperties.SetAutomationId(item, "ClickMode-" + AppSettings.ClickModeNames[mode]);
            ClickModeBox.Items.Add(item);
        }
        // 0.12.0 (D38): « Pluriel en image »
        foreach (var (style, text) in new[] { (PluralPictures.Twice, Strings.PluralTwice), (PluralPictures.Stack, Strings.PluralStack),
                                              (PluralPictures.Plus, Strings.PluralPlus), (PluralPictures.Off, Strings.PluralOff) })
        {
            var item = new ComboBoxItem { Content = text, Tag = style };
            System.Windows.Automation.AutomationProperties.SetAutomationId(item, "PluralPictures-" + AppSettings.PluralNames[style]);
            PluralBox.Items.Add(item);
        }
        foreach (var (listenFirst, text, id) in new[] { (false, Strings.KeysInsert, "insert"), (true, Strings.KeysListenFirst, "listenFirst") })
        {
            var item = new ComboBoxItem { Content = text, Tag = listenFirst };
            System.Windows.Automation.AutomationProperties.SetAutomationId(item, "KeysMode-" + id);
            KeysModeBox.Items.Add(item);
        }
        // 0.11.0 (owner 2026-11-27): « Copier la sélection par Ctrl+C… » — Writer only (not set) / Partout / Jamais
        foreach (var (value, text, id) in new (bool?, string, string)[] { (null, Strings.ReadingClipboardWriter, "writer"),
                                                                           (true, Strings.ReadingClipboardEverywhere, "everywhere"),
                                                                           (false, Strings.ReadingClipboardNever, "never") })
        {
            var item = new ComboBoxItem { Content = text, Tag = new ClipboardChoice(value) };
            System.Windows.Automation.AutomationProperties.SetAutomationId(item, "ReadingClipboard-" + id);
            ReadingClipboard.Items.Add(item);
        }
        Voice.Items.Add(new ComboBoxItem { Content = Strings.VoiceLoading, IsEnabled = false });
        Voice.SelectedIndex = 0;

        Load(_w);
        ShowAutostart();
        WireEvents();
        Lock();
        _loading = false;
        RefreshPreview();
        Loaded += (_, _) => CentreOnPrimary();
        WireHelp();
        // the row's « ? » sits next to the combo box: its name is the setting's, not the « lettre(s) » after the box
        System.Windows.Automation.AutomationProperties.SetName(HelpMinLetters, Strings.HelpButtonName(Strings.MinLettersTitle));
        System.Windows.Automation.AutomationProperties.SetName(HelpSameSoundPages, Strings.HelpButtonName(Strings.SameSoundPagesTitle));
        System.Windows.Automation.AutomationProperties.SetName(HelpSameSoundFirst, Strings.HelpButtonName(Strings.SameSoundFirstTitle));
        _ = FillVoicesAsync();
        PupilsButton.Click += (_, _) =>
        {
            if (_pupils is null) return;
            if (_pupils.ManagementOn()) _pupils.OpenTeacher(); else _pupils.Activate();
        };
        ShowPupils();
    }

    /// <summary>« Plusieurs élèves »: off → « Activer la gestion enseignant… » + one line; on → « Ouvrir l'Espace
    /// enseignant… ».</summary>
    private void ShowPupils()
    {
        bool on = _pupils?.ManagementOn() == true;
        bool canSave = _pupils?.CanSave() != false;
        PupilsButton.Content = on ? Strings.OpenTeacherSpace : Strings.ActivateManagement;
        PupilsHint.Text = on ? Strings.ManagementOnHint : canSave ? Strings.ActivateManagementHint : Strings.CannotSaveHint;
        PupilsButton.IsEnabled = _pupils != null && (on || canSave);
        Title = _service.ProfileName is { } pn && on ? string.Format(Strings.SettingsTitleFor, pn) : Strings.SettingsTitle;
    }

    /// <summary>Plan « aide intégrée »: the « ? » buttons of the « Barre et voix » sections (declared in XAML with a
    /// <c>aide:&lt;section&gt;</c> tag) get their screen-reader name and open their section; F1 (ApplicationCommands.Help,
    /// this window only) opens the section holding the focus. The hook never sees F1 here: our own window is in front
    /// (KeyboardController.OnKeyDown returns before the F-keys, and the bar is hidden).</summary>
    private void WireHelp()
    {
        foreach (var b in Descendants<Button>(Tabs))
        {
            if (b.Tag is not string tag || !tag.StartsWith(HelpTag, StringComparison.Ordinal)) continue;
            if (b.Parent is Panel head && head.Children.OfType<TextBlock>().FirstOrDefault() is { } title)
                System.Windows.Automation.AutomationProperties.SetName(b, Strings.HelpButtonName(title.Text));
            var name = tag.Substring(HelpTag.Length);
            b.Click += (_, _) => OpenHelp(HelpLinks.ForSettings(name, wordsTab: false), "button");
        }
        CommandBindings.Add(new System.Windows.Input.CommandBinding(System.Windows.Input.ApplicationCommands.Help, (_, e) =>
        {
            e.Handled = true;
            OpenHelp(HelpLinks.ForSettings(SectionAt(System.Windows.Input.Keyboard.FocusedElement as DependencyObject),
                                           Tabs.SelectedItem == WordsTab), "F1");
        }));
    }

    private const string HelpTag = "aide:";

    /// <summary>A « ? » button built in code (the « Mots » tab).</summary>
    private Button HelpButtonFor(string section, string automationId, string sectionTitle, Thickness margin)
    {
        var b = new Button { Style = (Style)FindResource("HelpButton"), Margin = margin, VerticalAlignment = VerticalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetAutomationId(b, automationId);
        System.Windows.Automation.AutomationProperties.SetName(b, Strings.HelpButtonName(sectionTitle));
        b.Click += (_, _) => OpenHelp(HelpLinks.ForSettings(section, wordsTab: true), "button");
        return b;
    }

    /// <summary>0.12.0 (D37): « Mode entraînement » — the box (access key m), its lock note, its « ? » (→
    /// <c>enseignants.html#entrainement</c>) and the hint; its own help section (F1 on it opens that page).</summary>
    private StackPanel TrainingPanel()
    {
        System.Windows.Automation.AutomationProperties.SetAutomationId(TrainingBox, "Training");
        System.Windows.Automation.AutomationProperties.SetName(TrainingBox, Strings.TrainingLabel.Replace("_", ""));
        System.Windows.Automation.AutomationProperties.SetHelpText(TrainingBox, Strings.TrainingHint);
        LockTraining.Style = (Style)FindResource("Locked");
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(TrainingBox);
        row.Children.Add(LockTraining);
        row.Children.Add(HelpButtonFor("entrainement", "HelpTraining", Strings.TrainingTitle, new Thickness(12, 0, 0, 0)));
        var hint = new TextBlock { Text = Strings.TrainingHint, TextWrapping = TextWrapping.Wrap, MaxWidth = 620, Opacity = 0.75,
                                   Margin = new Thickness(0, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        System.Windows.Automation.AutomationProperties.SetAutomationId(hint, "TrainingHint");
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 10), Tag = HelpTag + "entrainement" };
        panel.Children.Add(row);
        panel.Children.Add(hint);
        return panel;
    }

    /// <summary>« Sons que l'élève confond » (D33, D40, D44): the header with its « ? » (→ <c>reglages.html#sons</c>), the eight boxes on one
    /// wrapping row (each with its lock note) to keep the Mots tab short on a 768-pixel screen, and the hint.</summary>
    private StackPanel SoundPairsPanel()
    {
        var panel = new StackPanel { Margin = new Thickness(0, 10, 0, 0), Tag = HelpTag + "sons" };
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        var title = new TextBlock { Text = Strings.SoundPairsHeader, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetAutomationId(title, "SoundPairsHeader");
        head.Children.Add(title);
        head.Children.Add(HelpButtonFor("sons", "HelpSoundPairs", Strings.SoundPairsHeader, new Thickness(12, 0, 0, 0)));
        panel.Children.Add(head);
        var row = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0), MaxWidth = 620,
                                  HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var (box, note, id) in new[] { (SoundChJBox, LockSoundChJ, "SoundPairChJ"), (SoundFVBox, LockSoundFV, "SoundPairFV"),
                                                (SoundKGBox, LockSoundKG, "SoundPairKG"), (SoundTDBox, LockSoundTD, "SoundPairTD"),
                                                (SoundPBBox, LockSoundPB, "SoundPairPB"), (SoundEEBox, LockSoundEE, "SoundPairEE"),
                                                (SoundUOuBox, LockSoundUOu, "SoundPairUOu"), (SoundGJBox, LockSoundGJ, "SoundPairGJ") })
        {
            System.Windows.Automation.AutomationProperties.SetAutomationId(box, id);
            System.Windows.Automation.AutomationProperties.SetHelpText(box, Strings.SoundPairsHint);
            note.Style = (Style)FindResource("Locked");
            var item = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 18, 2) };
            item.Children.Add(box);
            item.Children.Add(note);
            row.Children.Add(item);
        }
        panel.Children.Add(row);
        var hint = new TextBlock { Text = Strings.SoundPairsHint, TextWrapping = TextWrapping.Wrap, MaxWidth = 620, Opacity = 0.75,
                                   Margin = new Thickness(0, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        System.Windows.Automation.AutomationProperties.SetAutomationId(hint, "SoundPairsHint");
        panel.Children.Add(hint);
        return panel;
    }

    /// <summary>The section (<c>aide:&lt;name&gt;</c> tag) holding an element: walk up the visual tree, else the logical
    /// one (a popup's items); null = none (the window's buttons, an open drop-down).</summary>
    private static string? SectionAt(DependencyObject? d)
    {
        for (int guard = 0; d != null && guard < 200; guard++)
        {
            if (d is FrameworkElement { Tag: string tag } && tag.StartsWith(HelpTag, StringComparison.Ordinal)) return tag.Substring(HelpTag.Length);
            d = (d is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D ? System.Windows.Media.VisualTreeHelper.GetParent(d) : null)
                ?? LogicalTreeHelper.GetParent(d);
        }
        return null;
    }

    private void OpenHelp(HelpTopic topic, string how)
    {
        _log?.Invoke($"settings: help ({how}) {topic}");
        HelpUi.Open(topic, this, _log);
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is T t) yield return t;
            foreach (var x in Descendants<T>(child)) yield return x;
        }
    }

    private static string FontLabel(BarFont f) => f switch
    {
        BarFont.OpenDyslexic => Strings.FontOpenDyslexic,
        BarFont.Lexend => Strings.FontLexend,
        BarFont.Andika => Strings.FontAndika,
        _ => Strings.FontSegoe,
    };

    private void CentreOnPrimary()
    {
        var wa = SystemParameters.WorkArea;   // primary monitor, DIP
        Left = wa.Left + Math.Max(0, (wa.Width - ActualWidth) / 2);
        Top = wa.Top + Math.Max(0, (wa.Height - ActualHeight) / 2);
    }

    /// <summary>0.12.0 (D36): an item of « Proposer des mots après N lettres »; 0 (« dès l'espace », a settings file's value)
    /// says so to a screen reader.</summary>
    private static ComboBoxItem MinLettersItem(int n)
    {
        var item = new ComboBoxItem { Content = n.ToString(System.Globalization.CultureInfo.InvariantCulture), Tag = n };
        System.Windows.Automation.AutomationProperties.SetAutomationId(item, "MinLetters-" + n);
        if (n == 0) System.Windows.Automation.AutomationProperties.SetName(item, Strings.MinLettersZero);
        return item;
    }

    /// <summary>0.12.0 (D36, owner decision 8): select <paramref name="n"/>. A 0 read from a settings file is shown (with its
    /// note) as long as it is the value; the window never offers it otherwise — once another value is chosen it leaves the list.</summary>
    private void ShowMinLetters(int n)
    {
        var zero = MinLettersBox.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (int)i.Tag == 0);
        if (n == 0 && zero is null) MinLettersBox.Items.Insert(0, zero = MinLettersItem(0));
        MinLettersBox.SelectedItem = MinLettersBox.Items.Cast<ComboBoxItem>().First(i => (int)i.Tag == n);
        if (n != 0 && zero != null) MinLettersBox.Items.Remove(zero);
        MinLettersZeroNote.Visibility = n == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Load(AppSettings s)
    {
        WordCount.SelectedItem = s.WordCount;
        ShowMinLetters(s.MinLetters);
        (s.Size switch { BarSize.S => SizeS, BarSize.L => SizeL, BarSize.XL => SizeXL, _ => SizeM }).IsChecked = true;
        FontBox.SelectedItem = FontBox.Items.Cast<ComboBoxItem>().First(i => (BarFont)i.Tag == s.Font);
        (s.Spacing switch { LetterSpacing.Wider => SpacingWider, LetterSpacing.Widest => SpacingWidest, _ => SpacingNormal }).IsChecked = true;
        Pictures.IsChecked = s.Pictures;
        if (_pictures is null) { Pictures.IsEnabled = false; PicturesMissing.Visibility = Visibility.Visible; }
        PluralBox.SelectedItem = PluralBox.Items.Cast<ComboBoxItem>().First(i => (PluralPictures)i.Tag == s.Plural);
        Keys.IsChecked = s.Keys == KeyMode.F1F8;
        ClickModeBox.SelectedItem = ClickModeBox.Items.Cast<ComboBoxItem>().First(i => (ClickMode)i.Tag == s.Click);
        KeysModeBox.SelectedItem = KeysModeBox.Items.Cast<ComboBoxItem>().First(i => (bool)i.Tag == s.KeysListenFirst);
        ClickBandNote.Visibility = s.ListenButton ? Visibility.Visible : Visibility.Collapsed;
        ListenShiftBox.IsChecked = s.ListenShiftKeys;
        ListenButtonBox.IsChecked = s.ListenButton;
        // the hidden "french-nbsp" (JSON only) is French typography too
        (s.Punctuation == PunctuationSpacing.None ? PunctNone : PunctFrench).IsChecked = true;
        (s.Position switch { BarPosition.Top => PosTop, BarPosition.Bottom => PosBottom, BarPosition.Free => PosFree, _ => PosCaret }).IsChecked = true;
        SpeakInserted.IsChecked = s.Speech.SpeakInserted;
        SpeakWords.IsChecked = s.Speech.SpeakWords;
        SpeakSentences.IsChecked = s.Speech.SpeakSentences;
        RereadEdits.IsChecked = s.Speech.RereadEdits;
        ReadingEnabled.IsChecked = s.Reading.Enabled;
        ReadingPictures.IsChecked = s.ReadingPictures;
        if (_pictures is null) ReadingPictures.IsEnabled = false;
        ReadingClipboard.SelectedItem = ReadingClipboard.Items.Cast<ComboBoxItem>().First(i => ((ClipboardChoice)i.Tag).Value == s.Reading.ClipboardFallback);
        // locked by the machine file: its value; else the app-level « shown » flag (the profile's value never decides now)
        ShowWelcome.IsChecked = _welcome is null || _service.IsLocked("start.welcome") ? s.Welcome : _welcome.Due();
        TrainingBox.IsChecked = s.Training;
        SameSoundPagesBox.IsChecked = s.SameSoundPages;   // 0.12.0 (D39)
        SameSoundFirstBox.IsChecked = s.SameSoundFirst;   // 0.13.0 (D43)
        SpellingBox.IsChecked = s.SpellingIndicator;
        NamePicturesBox.IsChecked = s.NamePictures;
        SoundChJBox.IsChecked = s.Sounds.ChJ;
        SoundFVBox.IsChecked = s.Sounds.FV;
        SoundKGBox.IsChecked = s.Sounds.KG;
        SoundTDBox.IsChecked = s.Sounds.TD;
        SoundPBBox.IsChecked = s.Sounds.PB;
        SoundEEBox.IsChecked = s.Sounds.EE;
        SoundUOuBox.IsChecked = s.Sounds.UOu;
        SoundGJBox.IsChecked = s.Sounds.GJ;
        Rate.Value = s.Speech.Rate;
        Volume.Value = s.Speech.Volume;
        FreeHint.Visibility = s.Position == BarPosition.Free ? Visibility.Visible : Visibility.Collapsed;
        ShowTuning();
    }

    /// <summary>D41: the box from the registry / app state now (not from the profile): greyed with its note for a portable
    /// copy, a machine lock, an all-users install without the task or disabled by an administrator. Without a context
    /// (tests), greyed as a portable copy.</summary>
    private void ShowAutostart()
    {
        var v = _autostart?.View() ?? new AutostartView(false, false, AutostartNote.Portable);
        StartWithWindows.IsChecked = _autostartShown = v.Checked;
        StartWithWindows.IsEnabled = v.Enabled;
        LockStartWithWindows.Text = v.Note switch
        {
            AutostartNote.Portable => Strings.StartWithWindowsPortable,
            AutostartNote.DisabledForComputer => Strings.StartWithWindowsDisabledForComputer,
            AutostartNote.NotInstalled => Strings.StartWithWindowsNotInstalled,
            _ => Strings.LockedNote,
        };
        LockStartWithWindows.Visibility = v.Note == AutostartNote.None ? Visibility.Collapsed : Visibility.Visible;
        _log?.Invoke($"settings: autostart shown {(v.Checked ? "on" : "off")}{(v.Enabled ? "" : ", greyed (" + v.Note + ")")}");
    }

    /// <summary>A position of the Ctrl+C choice (a boxed bool? cannot tell null from « no tag »).</summary>
    private sealed record ClipboardChoice(bool? Value);

    /// <summary>The chosen speed and volume as words next to the sliders, and in their UI Automation name, so a screen
    /// reader says « Vitesse : Un peu lente (−2) » rather than a bare number (owner, 2026-11-14).</summary>
    private void ShowTuning()
    {
        var rate = Strings.RateValue((int)Math.Round(Rate.Value));
        var volume = Strings.VolumeValue((int)Math.Round(Volume.Value));
        RateValue.Text = rate;
        VolumeValue.Text = volume;
        System.Windows.Automation.AutomationProperties.SetName(Rate, Strings.SliderName(Strings.RateLabel, rate));
        System.Windows.Automation.AutomationProperties.SetName(Volume, Strings.SliderName(Strings.VolumeLabel, volume));
        System.Windows.Automation.AutomationProperties.SetHelpText(Rate, rate);
        System.Windows.Automation.AutomationProperties.SetHelpText(Volume, volume);
    }

    private void WireEvents()
    {
        WordCount.SelectionChanged += (_, _) => Edit(w => w with { WordCount = WordCount.SelectedItem is int n ? n : w.WordCount });
        MinLettersBox.SelectionChanged += (_, _) =>
        {
            if (_loading || MinLettersBox.SelectedItem is not ComboBoxItem { Tag: int n }) return;
            Edit(w => w with { MinLetters = n });
            if (n != 0) Dispatcher.BeginInvoke(() => { if (_w.MinLetters == n) ShowMinLetters(n); });   // drop the file's 0 (not inside its own event)
        };
        foreach (var (rb, v) in new[] { (SizeS, BarSize.S), (SizeM, BarSize.M), (SizeL, BarSize.L), (SizeXL, BarSize.XL) })
            rb.Checked += (_, _) => Edit(w => w with { Size = v });
        FontBox.SelectionChanged += (_, _) => Edit(w => w with { Font = FontBox.SelectedItem is ComboBoxItem { Tag: BarFont f } ? f : w.Font });
        foreach (var (rb, v) in new[] { (SpacingNormal, LetterSpacing.Normal), (SpacingWider, LetterSpacing.Wider), (SpacingWidest, LetterSpacing.Widest) })
            rb.Checked += (_, _) => Edit(w => w with { Spacing = v });
        // Checked/Unchecked rather than Click: also raised by UI Automation's Toggle and by Space
        void OnToggle(System.Windows.Controls.Primitives.ToggleButton b, Func<AppSettings, bool, AppSettings> f)
        {
            b.Checked += (_, _) => Edit(w => f(w, true));
            b.Unchecked += (_, _) => Edit(w => f(w, false));
        }
        OnToggle(Pictures, (w, on) => w with { Pictures = on });
        Pictures.Checked += (_, _) => SyncPlural();
        Pictures.Unchecked += (_, _) => SyncPlural();
        PluralBox.SelectionChanged += (_, _) => Edit(w => w with { Plural = PluralBox.SelectedItem is ComboBoxItem { Tag: PluralPictures p } ? p : w.Plural });
        OnToggle(Keys, (w, on) => w with { Keys = on ? KeyMode.F1F8 : KeyMode.Off });
        // 2026-11-25: « Touches F1–F8 » and Maj + F1…F8 need the F-keys (disabled, not changed, while they are off)
        Keys.Checked += (_, _) => SyncListenControls();
        Keys.Unchecked += (_, _) => SyncListenControls();
        ClickModeBox.SelectionChanged += (_, _) => Edit(w => w with { Click = ClickModeBox.SelectedItem is ComboBoxItem { Tag: ClickMode m } ? m : w.Click });
        KeysModeBox.SelectionChanged += (_, _) => Edit(w => w with { KeysListenFirst = KeysModeBox.SelectedItem is ComboBoxItem { Tag: bool b } ? b : w.KeysListenFirst });
        OnToggle(ListenShiftBox, (w, on) => w with { ListenShiftKeys = on });
        OnToggle(ListenButtonBox, (w, on) => w with { ListenButton = on });
        // the speaker band (D) on: a click on the word inserts at once whatever the click mode (owner answer 4) — greyed
        ListenButtonBox.Checked += (_, _) => SyncListenControls();
        ListenButtonBox.Unchecked += (_, _) => SyncListenControls();
        PunctFrench.Checked += (_, _) => Edit(w => w with
        { Punctuation = w.Punctuation == PunctuationSpacing.None ? PunctuationSpacing.French : w.Punctuation });
        PunctNone.Checked += (_, _) => Edit(w => w with { Punctuation = PunctuationSpacing.None });
        foreach (var (rb, v) in new[] { (PosCaret, BarPosition.Caret), (PosTop, BarPosition.Top), (PosBottom, BarPosition.Bottom), (PosFree, BarPosition.Free) })
            rb.Checked += (_, _) =>
            {
                FreeHint.Visibility = v == BarPosition.Free ? Visibility.Visible : Visibility.Collapsed;
                Edit(w => w with { Position = v });
            };
        OnToggle(SpeakInserted, (w, on) => w with { Speech = w.Speech with { SpeakInserted = on } });
        OnToggle(SpeakWords, (w, on) => w with { Speech = w.Speech with { SpeakWords = on } });
        OnToggle(SpeakSentences, (w, on) => w with { Speech = w.Speech with { SpeakSentences = on } });
        OnToggle(RereadEdits, (w, on) => w with { Speech = w.Speech with { RereadEdits = on } });
        OnToggle(ReadingEnabled, (w, on) => w with { Reading = w.Reading with { Enabled = on } });
        OnToggle(ReadingPictures, (w, on) => w with { Reading = w.Reading with { Pictures = on } });
        ReadingClipboard.SelectionChanged += (_, _) => Edit(w => ReadingClipboard.SelectedItem is ComboBoxItem { Tag: ClipboardChoice c }
            ? w with { Reading = w.Reading with { ClipboardFallback = c.Value } } : w);
        OnToggle(SpellingBox, (w, on) => w with { SpellingIndicator = on });
        OnToggle(TrainingBox, (w, on) => w with { Training = on });
        OnToggle(SameSoundPagesBox, (w, on) => w with { SameSoundPages = on });   // 0.12.0 (D39)
        OnToggle(SameSoundFirstBox, (w, on) => w with { SameSoundFirst = on });   // 0.13.0 (D43)
        TrainingBox.Checked += (_, _) => SyncTraining();
        TrainingBox.Unchecked += (_, _) => SyncTraining();
        OnToggle(NamePicturesBox, (w, on) => w with { NamePictures = on });
        OnToggle(SoundChJBox, (w, on) => w with { Sounds = w.Sounds with { ChJ = on } });
        OnToggle(SoundFVBox, (w, on) => w with { Sounds = w.Sounds with { FV = on } });
        OnToggle(SoundKGBox, (w, on) => w with { Sounds = w.Sounds with { KG = on } });
        OnToggle(SoundTDBox, (w, on) => w with { Sounds = w.Sounds with { TD = on } });
        OnToggle(SoundPBBox, (w, on) => w with { Sounds = w.Sounds with { PB = on } });
        OnToggle(SoundEEBox, (w, on) => w with { Sounds = w.Sounds with { EE = on } });
        OnToggle(SoundUOuBox, (w, on) => w with { Sounds = w.Sounds with { UOu = on } });
        OnToggle(SoundGJBox, (w, on) => w with { Sounds = w.Sounds with { GJ = on } });
        ShowWelcome.Checked += (_, _) => { if (!_loading) _welcomeTouched = true; };
        ShowWelcome.Unchecked += (_, _) => { if (!_loading) _welcomeTouched = true; };
        Voice.SelectionChanged += (_, _) =>
        {
            if (Voice.SelectedItem is ComboBoxItem { Tag: string name })
            {
                Edit(w => w with { Speech = w.Speech with { Voice = name == _defaultVoice && w.Speech.Voice is null ? null : name } });
                // a Piper voice takes 2.5–5 s to load: start it on selection (not only on « Écouter »), so Enregistrer
                // usually finds it Ready; unloaded 30 s later when not saved (Annuler leaves the configured voice)
                if (!_loading && VoiceId.Parse(name) is { IsPiper: true }) _speaker?.Preload(name);
                ShowVoiceStatus(name, _speaker?.VoiceState(name) ?? PiperState.NotLoaded, announce: false);
            }
        };
        Rate.ValueChanged += (_, _) => { ShowTuning(); Edit(w => w with { Speech = w.Speech with { Rate = (int)Math.Round(Rate.Value) } }); };
        Volume.ValueChanged += (_, _) => { ShowTuning(); Edit(w => w with { Speech = w.Speech with { Volume = (int)Math.Round(Volume.Value) } }); };
        Listen.Click += (_, _) => { _speaker?.Preview(Strings.ListenText, _w.Speech); _log?.Invoke("settings: listen (preview voice)"); };
        SaveButton.Click += (_, _) =>
        {
            _log?.Invoke("settings: Enregistrer");
            // start.welcome of the profile is never written here any more (ForSave keeps the current value); the box
            // drives the app-level flag
            _service.Apply(StartupPolicy.ForSave(_w, _service.Current));
            if (_welcomeTouched && _welcome != null && !_service.IsLocked("start.welcome")) _welcome.SetDue(ShowWelcome.IsChecked == true);
            // D41: the account's autostart, only when the box was changed (Windows' own switch is left alone otherwise)
            bool autostartOn = StartWithWindows.IsChecked == true;
            if (_autostart != null && StartWithWindows.IsEnabled && autostartOn != _autostartShown
                && _autostart.Apply(autostartOn) is { } failed)
            {
                _log?.Invoke($"settings: autostart {(autostartOn ? "on" : "off")} failed ({failed})");
                MessageBox.Show(this, Strings.StartWithWindowsFailed, Strings.AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            Close();
        };
        CancelButton.Click += (_, _) => { _log?.Invoke("settings: Annuler"); Close(); };
        // the load state of the selected voice, live (status line; a screen reader announces it: LiveSetting polite)
        if (_speaker is { } sp)
        {
            void OnVoiceState(string id, PiperState _) => Dispatcher.BeginInvoke(() =>
            {
                // the state now, not the event's (events of one voice may arrive in another order than they happened)
                if (Voice.SelectedItem is ComboBoxItem { Tag: string sel } && sel == id) ShowVoiceStatus(id, sp.VoiceState(id), announce: true);
            });
            sp.VoiceStateChanged += OnVoiceState;
            Closed += (_, _) => sp.VoiceStateChanged -= OnVoiceState;
        }
    }

    /// <summary>« Chargement de la voix Pierre… » / « ✓ Voix Pierre prête » / unavailable; nothing for a SAPI voice.</summary>
    private void ShowVoiceStatus(string voiceId, PiperState state, bool announce)
    {
        var text = Strings.VoiceStatus(voiceId, state);
        // a voice not loaded yet whose preload was just asked: the Loading event follows at once
        VoiceStatus.Text = text ?? "";
        VoiceStatus.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
        if (announce && text != null)
            (System.Windows.Automation.Peers.UIElementAutomationPeer.FromElement(VoiceStatus)
             ?? System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(VoiceStatus))
                ?.RaiseAutomationEvent(System.Windows.Automation.Peers.AutomationEvents.LiveRegionChanged);
    }

    private void Edit(Func<AppSettings, AppSettings> f)
    {
        if (_loading) return;
        _w = f(_w).Validated();
        RefreshPreview();
    }

    /// <summary>Machine-locked values (D11): control disabled, note shown.</summary>
    private void Lock()
    {
        void L(string path, TextBlock note, params Control[] controls)
        {
            if (!_service.IsLocked(path)) return;
            foreach (var c in controls) c.IsEnabled = false;
            note.Visibility = Visibility.Visible;
        }
        L("words.count", LockWordCount, WordCount);
        L("words.minLetters", LockMinLetters, MinLettersBox);
        L("words.sameSoundPages", LockSameSoundPages, SameSoundPagesBox);   // 0.12.0 (D39)
        L("words.sameSoundFirst", LockSameSoundFirst, SameSoundFirstBox);   // 0.13.0 (D43)
        L("words.size", LockSize, SizeS, SizeM, SizeL, SizeXL);
        L("words.font", LockFont, FontBox);
        L("words.spacing", LockSpacing, SpacingNormal, SpacingWider, SpacingWidest);
        L("words.pictures", LockPictures, Pictures);
        L("words.pluralPictures", LockPlural, PluralBox);
        SyncPlural();
        L("words.keys", LockKeys, Keys);
        L("words.clickMode", LockClickMode, ClickModeBox);
        L("words.keysListenFirst", LockKeysMode, KeysModeBox);
        L("words.listenShiftKeys", LockListenShift, ListenShiftBox);
        L("words.listenButton", LockListenButton, ListenButtonBox);
        SyncListenControls();
        L("text.punctuationSpace", LockPunct, PunctFrench, PunctNone);
        L("bar.position", LockPosition, PosCaret, PosTop, PosBottom, PosFree);
        L("speech.speakInserted", LockSpeakInserted, SpeakInserted);
        L("speech.speakWords", LockSpeakWords, SpeakWords);
        L("speech.speakSentences", LockSpeakSentences, SpeakSentences);
        L("speech.rereadEdits", LockRereadEdits, RereadEdits);
        L("speech.voice", LockVoice, Voice);
        L("reading.enabled", LockReadingEnabled, ReadingEnabled);
        L("reading.pictures", LockReadingPictures, ReadingPictures);
        L("reading.clipboardFallback", LockReadingClipboard, ReadingClipboard);
        L("start.welcome", LockShowWelcome, ShowWelcome);
        L("words.spellingIndicator", LockSpelling, SpellingBox);
        // 0.12.0 (D37): « Mode entraînement » — its own lock, or the indicator locked off (SyncTraining)
        SyncTraining();
        L("words.namePictures", LockNamePictures, NamePicturesBox);
        L("words.soundPairs.chj", LockSoundChJ, SoundChJBox);
        L("words.soundPairs.fv", LockSoundFV, SoundFVBox);
        L("words.soundPairs.kg", LockSoundKG, SoundKGBox);
        L("words.soundPairs.td", LockSoundTD, SoundTDBox);
        L("words.soundPairs.pb", LockSoundPB, SoundPBBox);
        L("words.soundPairs.ee", LockSoundEE, SoundEEBox);
        L("words.soundPairs.uou", LockSoundUOu, SoundUOuBox);
        L("words.soundPairs.gj", LockSoundGJ, SoundGJBox);
        L("speech.rate", LockSpeechTuning, Rate);
        L("speech.volume", LockSpeechTuning, Volume);
    }

    /// <summary>0.12.0 (D37): while « Mode entraînement » is ticked, « Proposer des mots après N lettres » is greyed (« Sans
    /// effet en mode entraînement ») and « Lire chaque mot après une espace » shows ticked and greyed (« Inclus dans le mode
    /// entraînement ») — display only: the profile's own values are kept and come back when training is unticked. A machine
    /// lock keeps its control disabled.</summary>
    private void SyncTraining()
    {
        var c = TrainingControls.For(TrainingBox.IsChecked == true, _w.Speech.SpeakWords, _service.IsLocked("words.training"),
                                     _service.IsLocked("words.spellingIndicator") && !_w.SpellingIndicator,
                                     _service.IsLocked("words.minLetters"), _service.IsLocked("speech.speakWords"));
        // (a « Lire chaque mot » lock keeps its locked value and « Réglé par l'administrateur »: owner 2026-12-10)
        TrainingBox.IsEnabled = c.TrainingEnabled;
        LockTraining.Visibility = c.TrainingLockNote ? Visibility.Visible : Visibility.Collapsed;
        MinLettersBox.IsEnabled = c.MinLettersEnabled;
        MinLettersTrainingNote.Visibility = c.MinLettersNote ? Visibility.Visible : Visibility.Collapsed;
        bool wasLoading = _loading;
        _loading = true;   // shown, not edited: the box's Checked / Unchecked must not change the working copy
        SpeakWords.IsChecked = c.SpeakWordsChecked;
        _loading = wasLoading;
        SpeakWords.IsEnabled = c.SpeakWordsEnabled;
        SpeakWordsTrainingNote.Visibility = c.SpeakWordsNote ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>0.12.0 (D38): « Pluriel en image » is greyed while the pictures are off or the pack is absent (its value is
    /// kept); a machine lock keeps it disabled.</summary>
    private void SyncPlural() =>
        PluralBox.IsEnabled = _pictures != null && Pictures.IsChecked == true && !_service.IsLocked("words.pluralPictures");

    /// <summary>2026-11-25 (listen before inserting): « Touches F1–F8 » and Maj + F1…F8 are greyed while the F-keys are
    /// off; « Clic sur un mot » is greyed, with its note, while the speaker band is on (a click on the word then inserts at
    /// once). A machine lock keeps its control disabled.</summary>
    private void SyncListenControls()
    {
        bool keys = Keys.IsChecked == true, band = ListenButtonBox.IsChecked == true;
        KeysModeBox.IsEnabled = keys && !_service.IsLocked("words.keysListenFirst");
        ListenShiftBox.IsEnabled = keys && !_service.IsLocked("words.listenShiftKeys");
        ClickModeBox.IsEnabled = !band && !_service.IsLocked("words.clickMode");
        ClickBandNote.Visibility = band ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshPreview()
    {
        Preview.Children.Clear();
        // 0.12.0 (D37): « Mode entraînement » never shows tiles — the preview says so instead of showing some
        if (_w.Training)
        {
            Preview.Children.Add(new TextBlock { Text = Strings.PreviewTrainingNote, Foreground = BarBuilder.White, Margin = new Thickness(10, 8, 10, 8),
                                                 TextWrapping = TextWrapping.Wrap, MaxWidth = 420 });
            return;
        }
        var look = new BarLook(BarMetrics.For(_w.Size), _pictures != null && _w.Pictures, _w.Keys == KeyMode.F1F8,
                               _fonts.Resolve(_w.Font), _w.Spacing, _w.Click, _w.KeysListenFirst, _w.ListenButton, _w.Plural);
        var styles = BarStyles.From(this);
        var kinds = new[] { MatchKind.Prefix, MatchKind.Phonetic, MatchKind.Edit };
        for (int i = 0; i < Strings.SettingsPreviewWords.Length; i++)
        {
            var word = Strings.SettingsPreviewWords[i];
            var b = BarBuilder.MakeTile(i, new Suggestion(word, 0, kinds[i % 3]), look, styles, out var slot, out _).Root;   // with D: the band under the word
            b.IsHitTestVisible = false;
            if (slot is { } sl && _pictures?.GetNow(word) is System.Windows.Media.ImageSource img)
                BarBuilder.ShowPicture(sl.Slot, sl.Img, img, _pictures.IsPlural(word), _w.Plural);   // 0.12.0 (D38): « chats »
            Preview.Children.Add(b);
        }
    }

    private async System.Threading.Tasks.Task FillVoicesAsync()
    {
        IReadOnlyList<VoiceEntry> voices = Array.Empty<VoiceEntry>();
        if (_speaker != null)
        {
            try { voices = await _speaker.Voices; }   // the speech thread enumerates them; the UI never waits
            catch (Exception) { }
        }
        bool wasLoading = _loading;
        _loading = true;
        Voice.Items.Clear();
        // the router's rule (EngineRouter.DefaultVoice): siwis, never another Piper voice implicitly (plan 08b)
        _defaultVoice = voices.FirstOrDefault(v => v.Id == EngineRouter.DefaultPiperVoice)?.Id
                        ?? voices.FirstOrDefault(v => v.Engine == VoiceId.Sapi && v.Culture.StartsWith("fr", StringComparison.OrdinalIgnoreCase))?.Id
                        ?? voices.FirstOrDefault(v => v.Engine == VoiceId.Sapi)?.Id ?? voices.FirstOrDefault()?.Id;
        foreach (var v in voices)
            Voice.Items.Add(new ComboBoxItem { Content = Label(v), Tag = v.Id });
        var saved = VoiceId.Normalize(_w.Speech.Voice);
        if (saved != null && voices.All(v => v.Id != saved) && VoiceId.Parse(saved) is { } missing)
            Voice.Items.Add(new ComboBoxItem
            {
                Content = string.Format(Strings.VoiceMissing, missing.IsPiper ? Strings.PiperVoiceName(missing.Name) : missing.Name), Tag = saved,
            });
        if (Voice.Items.Count == 0) Voice.Items.Add(new ComboBoxItem { Content = Strings.VoiceNone, IsEnabled = false });
        var want = saved ?? _defaultVoice;
        Voice.SelectedItem = Voice.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (i.Tag as string) == want) ?? Voice.Items[0];
        _loading = wasLoading;
        _log?.Invoke($"settings window: {voices.Count} voices listed");
    }

    /// <summary>« Siwis — voix naturelle (femme) » for a Piper voice, « &lt;name&gt; (fr-FR) » for a Windows voice.</summary>
    private static string Label(VoiceEntry v) => v.Engine == VoiceId.Piper ? Strings.PiperVoiceName(v.Name) : $"{v.Name} ({v.Culture})";
}
