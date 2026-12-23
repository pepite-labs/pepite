using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Xunit;

namespace Predict.Keyboard.Tests;

/// <summary>0.13.0 (D36 amended, owner 2026-12-17): « Proposer des mots après N lettres » defaults to 3 for the profiles made
/// from 0.13.0 on, while every profile made before keeps 1. The built-in layer is per profile
/// (<see cref="Profile.DefaultsRevision"/>, <c>defaultsRevision</c> in <c>profile.json</c> and in a <c>.pepite</c>; absent =
/// made before 0.13.0); nothing is rewritten in an existing file, so there is no one-time migration that could run twice.</summary>
public class MinLettersDefaultTests : IDisposable
{
    private readonly string _base = Path.Combine(Path.GetTempPath(), "kbmin3-" + Guid.NewGuid().ToString("N"));
    private string Root => Path.Combine(_base, "Pepite-Prediction");
    private string Legacy => Path.Combine(_base, "PredictKeyboard");
    private readonly List<string> _log = new();

    public void Dispose() => TestDirs.Delete(_base);

    private sealed class Host : IProfileHost
    {
        public void ResetForSwitch() { }
        public void CancelSpeech() { }
        public void CloseProfileWindows() { }
    }

    private static JsonObject J(string s) => JsonNode.Parse(s)!.AsObject();

    /// <summary>A profiles folder as 0.12.x leaves it: index.json + one profile.json per profile, no <c>defaultsRevision</c>.</summary>
    private void Write012(string active, params (string Id, string Name, string Settings)[] profiles)
    {
        var dir = Path.Combine(Root, ProfileStore.DirName);
        foreach (var (id, name, settings) in profiles)
        {
            Directory.CreateDirectory(Path.Combine(dir, id));
            File.WriteAllText(Path.Combine(dir, id, ProfileStore.ProfileFile),
                $@"{{""schema"":1,""id"":""{id}"",""name"":""{name}"",""avatar"":{{""picto"":null,""color"":""bleu""}},""created"":""2026-11-01T08:00:00Z"",""settings"":{settings}}}");
        }
        var order = string.Join(",", profiles.Select(p => $@"""{p.Id}"""));
        File.WriteAllText(ProfileStore.IndexPath(Root),
            $@"{{""schema"":1,""order"":[{order}],""default"":null,""active"":""{active}"",""policy"":{{}}}}");
        Directory.CreateDirectory(Root);
        File.WriteAllText(Path.Combine(Root, SettingsStore.FileName), @"{""schema"":1,""state"":{""lastVersion"":""0.12.0""}}");
    }

    /// <summary>One start of the app: the stores, the effective settings of the active profile, the profile service.</summary>
    private (SettingsStore App, ProfileStore Store, ProfileService Svc) Start(MachineLayer? machine = null)
    {
        var (app, store) = ProfileMigration.OpenStores(Root, Legacy, null, _log.Add, appVersion: "0.13.0");
        var settings = ProfileService.CreateSettings(store, machine ?? MachineLayer.None, _log.Add);
        return (app, store, new ProfileService(store, settings, new Host(), _log.Add));
    }

    private static void Stop(SettingsStore app, ProfileStore store)
    {
        store.Flush();
        app.Flush();
    }

    private JsonObject ProfileFile(string id) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(Root, ProfileStore.DirName, id, ProfileStore.ProfileFile)))!.AsObject();

    private static int MinOf(ProfileService svc, string id, MachineLayer? machine = null)
    {
        var p = svc.Store.Get(id)!.Profile;
        return SettingsLayering.Merge(machine ?? MachineLayer.None, svc.Store.ClassLayerFor(id), p.Layer, p.DefaultsRevision).Effective.MinLetters;
    }

    // ---- the model

    [Fact]
    public void Builtin_Is_Three_For_Current_Profiles_And_One_For_Legacy_Ones()
    {
        Assert.Equal(3, AppSettings.DefaultMinLetters);
        Assert.Equal(3, new AppSettings().MinLetters);
        Assert.Equal(3, AppSettings.Builtin(AppSettings.CurrentDefaults).MinLetters);
        Assert.Equal(3, AppSettings.Builtin(AppSettings.CurrentDefaults + 1).MinLetters);   // a newer Pépite's revision
        Assert.Equal(1, AppSettings.Builtin(AppSettings.LegacyDefaults).MinLetters);
        // only minLetters differs between the two built-in layers
        Assert.Equal(AppSettings.Builtin(AppSettings.LegacyDefaults) with { MinLetters = 3 }, new AppSettings());
        Assert.Equal(1, SettingsLayering.Merge(null, null, null, null, null, AppSettings.LegacyDefaults).Effective.MinLetters);
        Assert.Equal(3, SettingsLayering.Merge(null, null, null, null, null).Effective.MinLetters);
        // a mistyped value falls back to the profile's own built-in value
        Assert.Equal(1, SettingsLayering.Merge(null, null, J(@"{""words"":{""minLetters"":""2""}}"), null, null, AppSettings.LegacyDefaults).Effective.MinLetters);
        Assert.Equal(3, SettingsLayering.Merge(null, null, J(@"{""words"":{""minLetters"":""2""}}"), null, null).Effective.MinLetters);
    }

    [Theory]
    [InlineData(null, AppSettings.LegacyDefaults)]   // every file of before 0.13.0
    [InlineData("1", 1)]
    [InlineData("2", 2)]
    [InlineData("5", 5)]                             // a newer Pépite: kept as it is, read as the current one
    [InlineData("0", AppSettings.LegacyDefaults)]
    [InlineData("\"2\"", AppSettings.LegacyDefaults)]
    public void Profile_File_Revision(string? json, int expected)
    {
        var o = J(@"{""schema"":1,""name"":""Léa"",""settings"":{}" + (json is null ? "" : @",""defaultsRevision"":" + json) + "}");
        var p = Profile.FromJson(o, "p-aaaaaa", "x");
        Assert.Equal(expected, p.DefaultsRevision);
        var back = p.ToJson();
        if (expected > AppSettings.LegacyDefaults) Assert.Equal(expected, (int)back["defaultsRevision"]!);
        else Assert.False(back.ContainsKey("defaultsRevision"));   // a legacy file stays without the key
    }

    // ---- first start, upgrade, restart

    [Fact]
    public void A_Fresh_First_Start_Gets_Three_And_Its_File_Says_So()
    {
        var (app, store, svc) = Start();
        Assert.Equal(3, svc.Settings.Current.MinLetters);
        Assert.Equal(AppSettings.CurrentDefaults, store.Active.Profile.DefaultsRevision);
        Stop(app, store);
        var f = ProfileFile(store.ActiveId);
        Assert.Equal(AppSettings.CurrentDefaults, (int)f["defaultsRevision"]!);
        Assert.Null(f["settings"]!["words"]);                 // the value itself is not frozen into the profile
        // the next start reads it back the same
        var (app2, store2, svc2) = Start();
        Assert.Equal(3, svc2.Settings.Current.MinLetters);
        Stop(app2, store2);
    }

    [Fact]
    public void A_Profile_Of_0_12_Without_The_Key_Keeps_One_Across_Edits_And_Restarts_And_Is_Never_Rewritten_For_It()
    {
        Write012("p-aaaaaa", ("p-aaaaaa", "Mon profil", @"{""words"":{""count"":5}}"));
        for (int start = 0; start < 3; start++)
        {
            var (app, store, svc) = Start();
            Assert.Equal(1, svc.Settings.Current.MinLetters);
            Assert.Equal(start == 0 ? 5 : 5 + start, svc.Settings.Current.WordCount);   // the previous start's edit was kept
            Assert.Equal(AppSettings.LegacyDefaults, store.Active.Profile.DefaultsRevision);
            // another setting saved: the file gets that leaf only, never minLetters nor a revision
            svc.Settings.Apply(svc.Settings.Current with { WordCount = 6 + start });
            Assert.Equal(1, svc.Settings.Current.MinLetters);
            Stop(app, store);
            var f = ProfileFile("p-aaaaaa");
            Assert.False(f.ContainsKey("defaultsRevision"));
            Assert.Null(f["settings"]!["words"]?["minLetters"]);   // (the 3rd edit, 8, is the built-in count: « words » goes)
        }
    }

    [Fact]
    public void A_Legacy_Profile_That_Chose_Three_Writes_It_And_Back_To_One_Removes_It()
    {
        Write012("p-aaaaaa", ("p-aaaaaa", "Mon profil", @"{}"));
        var (app, store, svc) = Start();
        svc.Settings.Apply(svc.Settings.Current with { MinLetters = 3 });
        Assert.Equal(3, svc.Settings.Current.MinLetters);
        Assert.Equal(3, (int)store.Active.Profile.Layer["words"]!["minLetters"]!);   // differs from its built-in 1: written
        svc.Settings.Apply(svc.Settings.Current with { MinLetters = 1 });
        Assert.Equal(1, svc.Settings.Current.MinLetters);
        Assert.Null(store.Active.Profile.Layer["words"]);                            // equal to its built-in 1: removed
        Stop(app, store);
    }

    [Fact]
    public void A_Profile_Of_0_12_With_Two_Keeps_Two()
    {
        Write012("p-aaaaaa", ("p-aaaaaa", "Mon profil", @"{""words"":{""minLetters"":2}}"));
        var (app, store, svc) = Start();
        Assert.Equal(2, svc.Settings.Current.MinLetters);
        Stop(app, store);
    }

    [Fact]
    public void Settings_Of_0_6_1_Migrated_At_This_Start_Keep_One()
    {
        Directory.CreateDirectory(Legacy);
        File.WriteAllText(Path.Combine(Legacy, "settings.json"), @"{""schema"":1,""words"":{""count"":5}}");
        var (app, store, svc) = Start();
        Assert.Equal(1, svc.Settings.Current.MinLetters);
        Assert.Equal(AppSettings.LegacyDefaults, store.Active.Profile.DefaultsRevision);
        Stop(app, store);
    }

    // ---- new profiles, « Classe », duplicates

    [Fact]
    public void After_The_Upgrade_A_New_Pupil_Gets_Three_Old_Ones_Keep_One_And_Classe_Is_Inherited()
    {
        Write012(Profile.ClassId, (Profile.ClassId, "Classe", @"{}"), ("p-aaaaaa", "Léa", @"{}"), ("p-bbbbbb", "Tom", @"{""words"":{""minLetters"":4}}"));
        var (app, store, svc) = Start();
        Assert.Equal(1, svc.Settings.Current.MinLetters);           // « Classe » (made before) keeps 1
        Assert.Equal(1, MinOf(svc, "p-aaaaaa"));
        Assert.Equal(4, MinOf(svc, "p-bbbbbb"));
        var zoe = svc.Add("Zoé", Avatar.Default).Id;
        Assert.Equal(3, MinOf(svc, zoe));                          // (c) a new pupil: 3
        Assert.Equal(AppSettings.CurrentDefaults, (int)(Stopped(app, store, () => ProfileFile(zoe)))["defaultsRevision"]!);
        // « Dupliquer » keeps the original's behaviour
        var lea2 = svc.Duplicate("p-aaaaaa", "Léa bis").Id;
        Assert.Equal(1, MinOf(svc, lea2));
        Assert.Equal(AppSettings.LegacyDefaults, store.Get(lea2)!.Profile.DefaultsRevision);
        // the teacher sets « Classe » to 2: every pupil without a value of their own follows, old or new
        svc.Settings.Apply(svc.Settings.Current with { MinLetters = 2 });
        Assert.Equal(2, MinOf(svc, "p-aaaaaa"));
        Assert.Equal(2, MinOf(svc, zoe));
        Assert.Equal(4, MinOf(svc, "p-bbbbbb"));
        // a new pupil under that « Classe »: 2, not 3 (« Classe » sets something else)
        Assert.Equal(2, MinOf(svc, svc.Add("Noé", Avatar.Default).Id));
        Stop(app, store);
    }

    private static T Stopped<T>(SettingsStore app, ProfileStore store, Func<T> read)
    {
        Stop(app, store);
        return read();
    }

    [Fact]
    public void Teacher_Management_Turned_On_After_The_Upgrade_Changes_Nothing_For_The_Old_Profile()
    {
        Write012("p-aaaaaa", ("p-aaaaaa", "Mon profil", @"{}"));
        var (app, store, svc) = Start();
        TeacherLock.Iterations = 1000;
        var tf = new JsonFileStore(store.TeacherPath, _log.Add, "profiles", schema: 1);
        tf.Load();
        var mode = new TeacherMode(app, store, new TeacherLock(tf, null, _log.Add), _log.Add);
        mode.Activate("480917");
        svc.ManagementChanged();
        Assert.Equal(1, svc.Settings.Current.MinLetters);          // the pupil (made before) still 1 under a new « Classe »
        Assert.Equal(3, MinOf(svc, Profile.ClassId));              // the new « Classe » itself: 3
        Assert.Equal(3, MinOf(svc, svc.Add("Zoé", Avatar.Default).Id));
        Stop(app, store);
    }

    // ---- the machine file

    [Fact]
    public void A_Machine_Default_Reaches_Old_And_New_Profiles_And_A_Lock_Wins()
    {
        Write012("p-aaaaaa", ("p-aaaaaa", "Mon profil", @"{}"));
        var defaults = new MachineLayer(J(@"{""words"":{""minLetters"":2}}"), null);
        var (app, store, svc) = Start(defaults);
        Assert.Equal(2, svc.Settings.Current.MinLetters);
        var zoe = svc.Add("Zoé", Avatar.Default).Id;
        Assert.Equal(2, MinOf(svc, zoe, defaults));
        // the machine default 0 (the bar before 0.12.0) too
        var zero = new MachineLayer(J(@"{""words"":{""minLetters"":0}}"), null);
        Assert.Equal(0, MinOf(svc, "p-aaaaaa", zero));
        Assert.Equal(0, MinOf(svc, zoe, zero));
        // a lock wins over a profile's own value, old or new
        store.SetLayer(zoe, J(@"{""words"":{""minLetters"":1}}"));
        var locked = new MachineLayer(null, J(@"{""words"":{""minLetters"":4}}"));
        Assert.Equal(4, MinOf(svc, "p-aaaaaa", locked));
        Assert.Equal(4, MinOf(svc, zoe, locked));
        Stop(app, store);
    }

    // ---- .pepite files

    private const string Old012File = @"{""format"":""pepite-profils"",""version"":1,""app"":""Pépite 0.12.0"",""created"":""2026-12-01T08:00:00Z"",
        ""classe"":{""name"":""Classe"",""avatar"":{""picto"":null,""color"":""vert""},""settings"":{}},
        ""profils"":[{""id"":""p-cccccc"",""name"":""Léa"",""avatar"":{""picto"":null,""color"":""rose""},""settings"":{""words"":{""size"":""L""}}}]}";

    [Fact]
    public void Importing_A_File_Of_0_12_Keeps_One_Even_Over_A_New_Classe_And_Over_A_Classe_With_Its_Own_Value()
    {
        var (app, store, svc) = Start();                            // a fresh 0.13.0 PC
        var content = ProfileArchive.Parse(Old012File);
        Assert.Equal(AppSettings.LegacyDefaults, content.Pupils[0].DefaultsRevision);
        Assert.Equal(AppSettings.LegacyDefaults, content.Class!.DefaultsRevision);
        ProfileArchive.Apply(ProfileArchive.Plan(content, store, null, new ImportOptions()), svc, null, _log.Add);
        var lea = store.Profiles.First(e => e.Profile.Name == "Léa").Id;
        Assert.Equal(1, MinOf(svc, lea));
        Assert.Equal(AppSettings.LegacyDefaults, store.Get(lea)!.Profile.DefaultsRevision);
        Assert.Equal(BarSize.L, SettingsLayering.Merge(MachineLayer.None, null, store.Get(lea)!.Profile.Layer, store.Get(lea)!.Profile.DefaultsRevision).Effective.Size);
        Stop(app, store);
        Assert.False(ProfileFile(lea).ContainsKey("defaultsRevision"));

        // a target « Classe » with its own 2: the imported pupil had 1 at its author's, so 1 is written into its layer
        store.Add(Strings.ClassProfileName, Avatar.Default, J(@"{""words"":{""minLetters"":2}}"), Profile.ClassId);
        var plan = ProfileArchive.Plan(content, store, null, new ImportOptions());
        var item = plan.Items.Single(i => i.Action != ImportAction.Skip);
        Assert.Equal(1, (int)item.Layer["words"]!["minLetters"]!);
        ProfileArchive.Apply(plan, svc, null, _log.Add);
        Assert.Equal(1, MinOf(svc, item.TargetId!));
        Stop(app, store);
    }

    [Fact]
    public void Replacing_The_Classe_From_A_File_Of_0_12_Keeps_Its_One_And_A_0_13_Export_Round_Trips_Three()
    {
        var (app, store, svc) = Start();
        store.Add(Strings.ClassProfileName, Avatar.Default, new JsonObject(), Profile.ClassId);
        Assert.Equal(3, MinOf(svc, Profile.ClassId));
        var content = ProfileArchive.Parse(Old012File);
        ProfileArchive.Apply(ProfileArchive.Plan(content, store, null, new ImportOptions(ReplaceClass: true)), svc, null, _log.Add);
        Assert.Equal(1, MinOf(svc, Profile.ClassId));
        Assert.Equal(AppSettings.LegacyDefaults, store.Class!.Profile.DefaultsRevision);

        // a profile made by 0.13.0, exported and imported on another PC, keeps 3
        var zoe = svc.Add("Zoé", Avatar.Default).Id;
        var root = ProfileArchive.Export(store, new[] { zoe }, false, null, "Pépite 0.13.0", DateTime.UtcNow);
        Assert.Equal(AppSettings.CurrentDefaults, (int)root["profils"]![0]!["defaultsRevision"]!);
        Assert.False(((JsonObject)root["classe"]!).ContainsKey("defaultsRevision"));   // « Classe » is a 0.12 one now
        var back = ProfileArchive.Parse(ProfileArchive.ToText(root));
        Assert.Equal(AppSettings.CurrentDefaults, back.Pupils[0].DefaultsRevision);
        var other = new ProfileStore(Path.Combine(_base, "other"), null, _log.Add);
        other.Load();
        var otherSvc = new ProfileService(other, ProfileService.CreateSettings(other, MachineLayer.None, _log.Add), new Host(), _log.Add);
        ProfileArchive.Apply(ProfileArchive.Plan(back, other, null, new ImportOptions()), otherSvc, null, _log.Add);
        var imported = other.Profiles.First(e => e.Profile.Name == "Zoé").Id;
        Assert.Equal(3, MinOf(otherSvc, imported));
        other.Flush();
        Stop(app, store);
    }
    // ---- review fixes

    /// <summary>The built-in layers are frozen: a profile's file does not hold what it never chose, so a change here would
    /// silently change every existing profile. A new default needs a new revision (Settings.cs, <see cref="AppSettings.Builtin"/>).</summary>
    [Fact]
    public void Builtin_Defaults_Are_Frozen()
    {
        Assert.Equal(FrozenLegacy, AppSettings.Builtin(AppSettings.LegacyDefaults).ToJson().ToJsonString());
        Assert.Equal(FrozenCurrent, AppSettings.Builtin(AppSettings.CurrentDefaults).ToJson().ToJsonString());
        Assert.Equal(new[] { AppSettings.LegacyDefaults, AppSettings.CurrentDefaults }, AppSettings.Revisions);
    }

    // only words.minLetters differs (1 / 3); any other change here means a new revision, not an edit of these strings — but
    // a new key with the same value in both revisions (0.13.0, D43 owner Q6: words.sameSoundFirst, on for every profile) is a
    // deliberate edit of both literals: every profile, old or new, gets it on (Nouveautés 0.13.0), so no revision 3; the same
    // for words.soundPairs.gj (0.13.0, D44: « g / j (lettre) », off for every profile, ticked per pupil)
    private const string FrozenLegacy = """{"words":{"count":8,"minLetters":1,"training":false,"size":"M","pictures":true,"keys":"F1-F8","font":"segoe-ui","spacing":"normal","spellingIndicator":true,"namePictures":true,"pluralPictures":"twice","sameSoundPages":true,"sameSoundFirst":true,"clickMode":"listenDouble","keysListenFirst":true,"listenShiftKeys":false,"listenButton":false,"soundPairs":{"chj":true,"fv":false,"kg":false,"td":false,"pb":false,"ee":true,"uou":false,"gj":false}},"bar":{"position":"caret"},"text":{"punctuationSpace":"french"},"speech":{"speakInserted":true,"speakWords":true,"speakSentences":true,"voice":null,"rate":0,"volume":100,"rereadEdits":true},"reading":{"enabled":true,"clipboardFallback":null,"pictures":null,"window":null},"start":{"welcome":true},"lock":{"enabled":false,"pin":null}}""";
    private const string FrozenCurrent = """{"words":{"count":8,"minLetters":3,"training":false,"size":"M","pictures":true,"keys":"F1-F8","font":"segoe-ui","spacing":"normal","spellingIndicator":true,"namePictures":true,"pluralPictures":"twice","sameSoundPages":true,"sameSoundFirst":true,"clickMode":"listenDouble","keysListenFirst":true,"listenShiftKeys":false,"listenButton":false,"soundPairs":{"chj":true,"fv":false,"kg":false,"td":false,"pb":false,"ee":true,"uou":false,"gj":false}},"bar":{"position":"caret"},"text":{"punctuationSpace":"french"},"speech":{"speakInserted":true,"speakWords":true,"speakSentences":true,"voice":null,"rate":0,"volume":100,"rereadEdits":true},"reading":{"enabled":true,"clipboardFallback":null,"pictures":null,"window":null},"start":{"welcome":true},"lock":{"enabled":false,"pin":null}}""";

    /// <summary>« Classe » edited to 3 reaches a pupil of before 0.13.0, to 1 a new pupil (its leaf is always written).</summary>
    [Fact]
    public void A_Classe_Choice_Of_One_Or_Three_Reaches_Old_And_New_Pupils()
    {
        Write012(Profile.ClassId, (Profile.ClassId, "Classe", @"{}"), ("p-aaaaaa", "Léa", @"{}"));
        var (app, store, svc) = Start();
        var zoe = svc.Add("Zoé", Avatar.Default).Id;
        Assert.Equal(1, MinOf(svc, "p-aaaaaa"));
        Assert.Equal(3, MinOf(svc, zoe));
        svc.Settings.Apply(svc.Settings.Current with { MinLetters = 3 });   // « Classe » (legacy, shows 1) set to 3
        Assert.Equal(3, (int)store.Class!.Profile.Layer["words"]!["minLetters"]!);
        Assert.Equal(3, MinOf(svc, "p-aaaaaa"));
        Assert.Equal(3, MinOf(svc, zoe));
        svc.Settings.Apply(svc.Settings.Current with { MinLetters = 1 });   // back to 1: equal to its own default, still written
        Assert.Equal(1, (int)store.Class!.Profile.Layer["words"]!["minLetters"]!);
        Assert.Equal(1, MinOf(svc, zoe));
        Assert.Equal(1, MinOf(svc, "p-aaaaaa"));
        // the same from the Espace enseignant (ProfileEditTarget on « Classe »), and a machine default the choice equals is not frozen
        new ProfileEditTarget(svc, Profile.ClassId).Apply(svc.Settings.Current with { MinLetters = 3 });
        Assert.Equal(3, MinOf(svc, "p-aaaaaa"));
        Stop(app, store);
        var machine = new MachineLayer(J(@"{""words"":{""minLetters"":2}}"), null);
        var (cur, locked) = SettingsLayering.Merge(machine, null, store.Class!.Profile.Layer, AppSettings.LegacyDefaults);
        var layer = SettingsLayering.NewUserLayer(store.Class!.Profile.Layer, cur, cur with { MinLetters = 2 }, machine, locked, null,
                                                  AppSettings.LegacyDefaults, isClass: true);
        Assert.Null(layer["words"]);
    }

    [Fact]
    public void Mon_Profil_Of_0_12_Follows_An_Explicit_Classe_Choice_After_Management_Is_Turned_On()
    {
        Write012("p-aaaaaa", ("p-aaaaaa", "Mon profil", @"{}"));
        var (app, store, svc) = Start();
        TeacherLock.Iterations = 1000;
        var tf = new JsonFileStore(store.TeacherPath, _log.Add, "profiles", schema: 1);
        tf.Load();
        new TeacherMode(app, store, new TeacherLock(tf, null, _log.Add), _log.Add).Activate("480917");
        svc.ManagementChanged();
        Assert.Equal(1, svc.Settings.Current.MinLetters);
        // the new « Classe » shows 3; the teacher chooses 2, then 3: each choice is written and « Mon profil » follows
        var cls = new ProfileEditTarget(svc, Profile.ClassId);
        Assert.Equal(3, cls.Current.MinLetters);
        cls.Apply(cls.Current with { MinLetters = 2 });
        Assert.Equal(2, svc.Settings.Current.MinLetters);
        cls.Apply(cls.Current with { MinLetters = 3 });
        Assert.Equal(3, (int)store.Class!.Profile.Layer["words"]!["minLetters"]!);
        Assert.Equal(3, svc.Settings.Current.MinLetters);
        Stop(app, store);
    }

    [Fact]
    public void ProfileEditTarget_On_A_Legacy_Pupil_Shows_One_Writes_Three_And_Removes_One()
    {
        Write012(Profile.ClassId, (Profile.ClassId, "Classe", @"{}"), ("p-aaaaaa", "Léa", @"{}"));
        var (app, store, svc) = Start();
        var t = new ProfileEditTarget(svc, "p-aaaaaa");
        Assert.Equal(1, t.Current.MinLetters);
        t.Apply(t.Current with { MinLetters = 3 });
        Assert.Equal(3, (int)store.Get("p-aaaaaa")!.Profile.Layer["words"]!["minLetters"]!);
        Assert.Equal(3, t.Current.MinLetters);
        t.Apply(t.Current with { MinLetters = 1 });
        Assert.Null(store.Get("p-aaaaaa")!.Profile.Layer["words"]);
        Assert.Equal(1, t.Current.MinLetters);
        Stop(app, store);
    }

    [Fact]
    public void A_Store_That_Finds_No_Profile_Creates_A_New_One()
    {
        var store = new ProfileStore(Root, null, _log.Add);
        store.Load();
        store.Flush();
        Assert.Equal(AppSettings.CurrentDefaults, store.Active.Profile.DefaultsRevision);
        Assert.Equal(AppSettings.CurrentDefaults, (int)ProfileFile(store.ActiveId)["defaultsRevision"]!);
    }

    // ---- the in-memory session

    [Fact]
    public void In_Memory_Session_Is_Legacy_After_0_12_And_Current_On_A_Fresh_Account()
    {
        // a « profiles » that is a file: the folder cannot be made, the session runs in memory
        Directory.CreateDirectory(Root);
        File.WriteAllText(Path.Combine(Root, ProfileStore.DirName), "x");
        var (_, fresh) = ProfileMigration.OpenStores(Root, Legacy, null, _log.Add, appVersion: "0.13.0");
        Assert.True(fresh.InMemory);
        Assert.Equal(AppSettings.CurrentDefaults, fresh.Active.Profile.DefaultsRevision);
        // the same after a 0.12.0 ran on this account (state.lastVersion)
        File.WriteAllText(Path.Combine(Root, SettingsStore.FileName), @"{""schema"":1,""state"":{""lastVersion"":""0.12.0""}}");
        var (_, after012) = ProfileMigration.OpenStores(Root, Legacy, null, _log.Add, appVersion: "0.13.0");
        Assert.True(after012.InMemory);
        Assert.Equal(AppSettings.LegacyDefaults, after012.Active.Profile.DefaultsRevision);
        var settings = ProfileService.CreateSettings(after012, MachineLayer.None, _log.Add);
        Assert.Equal(1, settings.Current.MinLetters);
    }

    [Fact]
    public void HadOlderData_Reads_The_Account()
    {
        SettingsStore App()
        {
            var a = new SettingsStore(Root, null);
            a.Load();
            a.MakeReadOnly();
            return a;
        }
        Directory.CreateDirectory(Root);
        Assert.False(ProfileMigration.HadOlderData(Root, Legacy, App(), "0.13.0"));
        // profiles of 0.12 (no key)
        Write012("p-aaaaaa", ("p-aaaaaa", "Mon profil", @"{}"));
        File.Delete(Path.Combine(Root, SettingsStore.FileName));
        Assert.True(ProfileMigration.HadOlderData(Root, Legacy, App(), "0.13.0"));
        // the same profile made by 0.13.0: no older data
        var f = Path.Combine(Root, ProfileStore.DirName, "p-aaaaaa", ProfileStore.ProfileFile);
        var o = JsonNode.Parse(File.ReadAllText(f))!.AsObject();
        o["defaultsRevision"] = 2;
        File.WriteAllText(f, o.ToJsonString());
        Assert.False(ProfileMigration.HadOlderData(Root, Legacy, App(), "0.13.0"));
        // an unreadable profile file: doubt = older data
        File.WriteAllText(f, "{ broken");
        Assert.True(ProfileMigration.HadOlderData(Root, Legacy, App(), "0.13.0"));
        // an index without any profile file
        Directory.Delete(Path.Combine(Root, ProfileStore.DirName, "p-aaaaaa"), true);
        Assert.True(ProfileMigration.HadOlderData(Root, Legacy, App(), "0.13.0"));
        // the settings of 0.6.1
        Directory.Delete(Path.Combine(Root, ProfileStore.DirName), true);
        Assert.False(ProfileMigration.HadOlderData(Root, Legacy, App(), "0.13.0"));
        // state.lastVersion: only a version before 0.13.0 counts (0.13.0 → 0.13.1 is judged by the profile files)
        File.WriteAllText(Path.Combine(Root, SettingsStore.FileName), @"{""schema"":1,""state"":{""lastVersion"":""0.13.0""}}");
        Assert.False(ProfileMigration.HadOlderData(Root, Legacy, App(), "0.13.1"));
        File.WriteAllText(Path.Combine(Root, SettingsStore.FileName), @"{""schema"":1,""state"":{""lastVersion"":""0.12.0""}}");
        Assert.True(ProfileMigration.HadOlderData(Root, Legacy, App(), "0.13.1"));
        File.WriteAllText(Path.Combine(Root, SettingsStore.FileName), @"{""schema"":1,""state"":{""lastVersion"":""bizarre""}}");
        Assert.True(ProfileMigration.HadOlderData(Root, Legacy, App(), "0.13.1"));
        File.Delete(Path.Combine(Root, SettingsStore.FileName));
        Directory.CreateDirectory(Legacy);
        File.WriteAllText(Path.Combine(Legacy, "settings.json.avant-profils"), "{}");
        Assert.True(ProfileMigration.HadOlderData(Root, Legacy, App(), "0.13.0"));
    }

    // ---- import: Replace, KeepBoth, Repair, export without « Classe »

    [Fact]
    public void Import_Replace_And_KeepBoth_Take_The_Files_Revision()
    {
        var (app, store, svc) = Start();
        var lea = svc.Add("Léa", Avatar.Default).Id;
        Assert.Equal(3, MinOf(svc, lea));
        var content = ProfileArchive.Parse(Old012File);
        // « Remplacer »: the profile keeps its id, takes the old file's settings and built-in defaults
        var replace = ProfileArchive.Plan(content, store, new Dictionary<int, ImportChoice> { [0] = new(true, ConflictChoice.Replace) }, new ImportOptions());
        Assert.Equal(ImportAction.Replace, replace.Items[0].Action);
        ProfileArchive.Apply(replace, svc, null, _log.Add);
        Assert.Equal(AppSettings.LegacyDefaults, store.Get(lea)!.Profile.DefaultsRevision);
        Assert.Equal(1, MinOf(svc, lea));
        // « Garder les deux »: a copy « Léa (2) » with the file's revision too
        var both = ProfileArchive.Plan(content, store, new Dictionary<int, ImportChoice> { [0] = new(true, ConflictChoice.KeepBoth) }, new ImportOptions());
        Assert.Equal(ImportAction.KeepBoth, both.Items[0].Action);
        ProfileArchive.Apply(both, svc, null, _log.Add);
        var copy = both.Items[0].TargetId!;
        Assert.NotEqual(lea, copy);
        Assert.Equal(AppSettings.LegacyDefaults, store.Get(copy)!.Profile.DefaultsRevision);
        Assert.Equal(1, MinOf(svc, copy));
        Stop(app, store);
    }

    [Fact]
    public void An_Unreadable_Classe_Repaired_From_A_File_Takes_The_Files_Revision()
    {
        Write012("p-aaaaaa", (Profile.ClassId, "Classe", @"{}"), ("p-aaaaaa", "Léa", @"{}"));
        File.WriteAllText(Path.Combine(Root, ProfileStore.DirName, Profile.ClassId, ProfileStore.ProfileFile), "{ broken");
        var (app, store, svc) = Start();
        Assert.True(store.Class!.Unreadable);
        ProfileArchive.Apply(ProfileArchive.Plan(ProfileArchive.Parse(Old012File), store, null, new ImportOptions(ReplaceClass: true)),
                             svc, null, _log.Add);
        Assert.False(store.Class!.Unreadable);
        Assert.Equal(AppSettings.LegacyDefaults, store.Class!.Profile.DefaultsRevision);
        Assert.Equal(1, MinOf(svc, Profile.ClassId));
        Stop(app, store);
    }

    [Fact]
    public void An_Export_Without_Classe_Writes_A_Current_Classe()
    {
        var (app, store, svc) = Start();                 // single user: no « Classe »
        var root = ProfileArchive.Export(store, new[] { store.ActiveId }, false, null, "Pépite 0.13.0", DateTime.UtcNow);
        Assert.Equal(AppSettings.CurrentDefaults, (int)root["classe"]!["defaultsRevision"]!);
        var content = ProfileArchive.Parse(ProfileArchive.ToText(root));
        Assert.Equal(AppSettings.CurrentDefaults, content.Class!.DefaultsRevision);
        // « Remplacer la classe de ce poste » on a PC with an old « Classe »: the new one is a current one (3)
        var other = Path.Combine(_base, "other");
        var ostore = new ProfileStore(other, null, _log.Add);
        ostore.Load();
        ostore.Add(Strings.ClassProfileName, Avatar.Default, new JsonObject(), Profile.ClassId, AppSettings.LegacyDefaults);
        var osvc = new ProfileService(ostore, ProfileService.CreateSettings(ostore, MachineLayer.None, _log.Add), new Host(), _log.Add);
        Assert.Equal(1, MinOf(osvc, Profile.ClassId));
        ProfileArchive.Apply(ProfileArchive.Plan(content, ostore, new Dictionary<int, ImportChoice> { [0] = new(false, ConflictChoice.Skip) },
                                                 new ImportOptions(ReplaceClass: true)), osvc, null, _log.Add);
        Assert.Equal(AppSettings.CurrentDefaults, ostore.Class!.Profile.DefaultsRevision);
        Assert.Equal(3, MinOf(osvc, Profile.ClassId));
        ostore.Flush();
        Stop(app, store);
    }
}
