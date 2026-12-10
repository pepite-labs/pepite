// xUnit1031: blocking on the store's load task is deliberate (the test checks the state its background load leaves behind)
#pragma warning disable xUnit1031
using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Predict.Keyboard.Tests;

/// <summary>0.12.0 (teacher feedback I5, owner decision 6, D38): « Pluriel en image » — <c>words.pluralPictures</c> in the
/// settings model (twice by default, absent = twice), inherited from « Classe » and lockable; the pack's optional
/// <c>plural_picto</c> table (<see cref="PictureStore.IsPlural"/>); the layout of each style (<see cref="PluralLook"/>, the
/// non-WPF part of <c>BarBuilder.ShowPicture</c>).</summary>
public sealed class PluralPicturesTests : IDisposable
{
    private static JsonObject J(string s) => JsonNode.Parse(s)!.AsObject();

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "plural-" + Guid.NewGuid().ToString("N"));

    public PluralPicturesTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    // ------------------------------------------------------------------ settings

    [Fact]
    public void Default_Is_Twice_For_Everyone_And_Every_Value_Round_Trips()
    {
        Assert.Equal(PluralPictures.Twice, new AppSettings().Plural);
        Assert.Equal(PluralPictures.Twice, AppSettings.FromJson(J("{}")).Plural);   // a file before 0.12.0
        Assert.Equal("twice", (string?)new AppSettings().ToJson()["words"]?["pluralPictures"]);
        foreach (var (style, name) in AppSettings.PluralNames)
        {
            var s = new AppSettings() with { Plural = style };
            Assert.Equal(name, (string?)s.ToJson()["words"]?["pluralPictures"]);
            Assert.Equal(style, AppSettings.FromJson(s.ToJson()).Plural);
        }
        Assert.Equal(new[] { "twice", "stack", "plus", "off" }, AppSettings.PluralNames.Values.ToArray());
    }

    [Fact]
    public void Unknown_Or_Mistyped_Values_Fall_Back_To_Twice()
    {
        Assert.Equal(PluralPictures.Twice, AppSettings.FromJson(J(@"{""words"":{""pluralPictures"":""trois""}}")).Plural);
        Assert.Equal(PluralPictures.Twice, AppSettings.FromJson(J(@"{""words"":{""pluralPictures"":2}}")).Plural);
        Assert.Equal(PluralPictures.Stack, AppSettings.FromJson(J(@"{""words"":{""pluralPictures"":""STACK""}}")).Plural);
        Assert.Equal(PluralPictures.Twice, (new AppSettings() with { Plural = (PluralPictures)42 }).Validated().Plural);
    }

    [Fact]
    public void Class_Is_Inherited_The_Pupils_Own_Choice_Wins_And_A_Machine_Lock_Wins_Over_Both()
    {
        var cls = J(@"{""words"":{""pluralPictures"":""plus""}}");
        Assert.Equal(PluralPictures.Plus, SettingsLayering.Merge(null, cls, null, null, null).Effective.Plural);
        Assert.Equal(PluralPictures.Stack,
                     SettingsLayering.Merge(null, cls, J(@"{""words"":{""pluralPictures"":""stack""}}"), null, null).Effective.Plural);
        var (eff, locked) = SettingsLayering.Merge(null, cls, J(@"{""words"":{""pluralPictures"":""stack""}}"), null,
                                                   J(@"{""words"":{""pluralPictures"":""off""}}"));
        Assert.Equal(PluralPictures.Off, eff.Plural);
        Assert.True(Json.IsLocked(locked, "words.pluralPictures"));
    }

    [Fact]
    public void A_Saved_Edit_Writes_Only_The_Changed_Leaf_And_Never_A_Locked_One()
    {
        var (cur, locked) = SettingsLayering.Merge(MachineLayer.None, null, null);
        var user = SettingsLayering.NewUserLayer(null, cur, cur with { Plural = PluralPictures.Plus }, MachineLayer.None, locked, null);
        Assert.Equal(@"{""words"":{""pluralPictures"":""plus""}}", user.ToJsonString());
        var machine = new MachineLayer(null, J(@"{""words"":{""pluralPictures"":""twice""}}"));
        var (cur2, locked2) = SettingsLayering.Merge(machine, null, null);
        Assert.Null(SettingsLayering.NewUserLayer(null, cur2, cur2 with { Plural = PluralPictures.Off }, machine, locked2, null)["words"]);
    }

    // ------------------------------------------------------------------ the pack's plural_picto table

    private string MakePack(bool pluralTable)
    {
        var path = Path.Combine(_dir, $"p{Guid.NewGuid():N}.sqlite");
        using var con = new SqliteConnection($"Data Source={path};Pooling=False");
        con.Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = "CREATE TABLE meta(key TEXT PRIMARY KEY, value TEXT); INSERT INTO meta VALUES ('schema', '1');" +
                          "CREATE TABLE picto(id INTEGER PRIMARY KEY, png BLOB NOT NULL); INSERT INTO picto VALUES (1, x'01'), (2, x'02');" +
                          "CREATE TABLE word_picto(form TEXT PRIMARY KEY, picto_id INTEGER NOT NULL) WITHOUT ROWID;" +
                          "INSERT INTO word_picto VALUES ('sapin',1),('sapins',1),('souris',2);" +
                          (pluralTable ? "CREATE TABLE plural_picto(form TEXT PRIMARY KEY) WITHOUT ROWID; INSERT INTO plural_picto VALUES ('sapins');" : "");
        cmd.ExecuteNonQuery();
        return path;
    }

    [Fact]
    public void The_Pack_Marks_Its_Plural_Forms_Case_Insensitively()
    {
        var log = new System.Collections.Generic.List<string>();
        using var s = PictureStore.Open(MakePack(pluralTable: true), b => "img" + b[0], m => { lock (log) log.Add(m); })!;
        Assert.True(s.Loaded.Wait(30000));
        Assert.True(s.IsPlural("sapins"));
        Assert.True(s.IsPlural("Sapins"));
        Assert.False(s.IsPlural("sapin"));
        Assert.False(s.IsPlural("souris"));   // invariable: never in the table
        Assert.Equal(1, s.PluralCount);
        lock (log) Assert.Contains(log, l => l.StartsWith("pictos: 3 words, 2 pictures, loaded in") && l.EndsWith("(1 plural forms)"));
    }

    [Fact]
    public void A_Pack_Without_The_Table_Marks_Nothing_And_Still_Opens()
    {
        using var s = PictureStore.Open(MakePack(pluralTable: false), b => "img" + b[0], null)!;
        Assert.NotNull(s);
        Assert.True(s.Loaded.Wait(30000));
        Assert.True(s.Has("sapins"));
        Assert.False(s.IsPlural("sapins"));
        Assert.Equal(0, s.PluralCount);
    }

    // ------------------------------------------------------------------ layout of each style (non-WPF part)

    [Theory]
    [InlineData("twice")]
    [InlineData("stack")]
    [InlineData("plus")]
    [InlineData("off")]
    public void A_Singular_Is_Always_The_Picture_Alone(string name)
    {
        var style = AppSettings.PluralNames.Single(kv => kv.Value == name).Key;   // (the enum is internal)
        var l = PluralLook.For(style, plural: false, 60);
        Assert.True(l.Single);
        Assert.Equal(new PictureCopy(0, 0, 60, 1), l.Copies[0]);
        Assert.True(PluralLook.For(PluralPictures.Off, plural: true, 60).Single);   // « Une seule image »
    }

    [Theory]
    [InlineData(44.0)]   // S
    [InlineData(60.0)]   // M
    [InlineData(92.0)]   // XL
    public void Twice_Is_Two_Half_Size_Copies_Side_By_Side_Inside_The_Slot(double inner)
    {
        var l = PluralLook.For(PluralPictures.Twice, true, inner);
        Assert.Null(l.Badge);
        Assert.Equal(2, l.Copies.Count);
        Assert.All(l.Copies, c => { Assert.Equal(inner / 2, c.Size); Assert.Equal(1, c.Opacity); Assert.Equal((inner - c.Size) / 2, c.Y); });
        Assert.Equal(0, l.Copies[0].X);
        Assert.Equal(inner, l.Copies[1].X + l.Copies[1].Size);   // never wider than the slot: the bar does not move
    }

    [Fact]
    public void Stack_Puts_A_Faded_Copy_Behind_Up_Right_And_The_Front_Copy_Down_Left()
    {
        var l = PluralLook.For(PluralPictures.Stack, true, 60);   // mock-up B at M: 46 DIP copies, back one at 55 %
        Assert.Null(l.Badge);
        Assert.Equal(new PictureCopy(14, 0, 46, 0.55), l.Copies[0]);
        Assert.Equal(new PictureCopy(0, 14, 46, 1), l.Copies[1]);   // drawn last: the front one (the tile's own Image)
        Assert.False(l.Single);
    }

    [Fact]
    public void Plus_Is_The_Picture_Once_With_A_Disc_At_The_Top_Right_Corner()
    {
        var l = PluralLook.For(PluralPictures.Plus, true, 60);   // mock-up E at M: a 20 DIP disc, 4 right and 2 above the box
        Assert.Equal(new PictureCopy(0, 0, 60, 1), Assert.Single(l.Copies));
        var b = Assert.IsType<PluralBadge>(l.Badge);
        Assert.Equal(20, b.Diameter);
        Assert.Equal(46, b.X);
        Assert.Equal(-4, b.Y);
        Assert.True(b.X + b.Diameter > 60 && b.Y < 0);   // over the corner of the slot, partly on the tile
        Assert.True(b.Ring >= 1);
        Assert.Equal(12, b.CrossDip);   // the « + » is a shape, 60 % of the disc, bars 3 DIP thick
        Assert.Equal(3, b.BarDip);
        Assert.False(l.Single);
    }

    [Fact]
    public void The_Badge_Contrasts_With_The_Slot_And_Every_Tile_Colour()
    {
        // WCAG 2.2: the « + » on the white disc as text (SC 1.4.3, ≥ 4.5:1), the disc's ring as a graphic (SC 1.4.11, ≥ 3:1)
        Assert.True(MarkerLook.Contrast(PluralLook.BadgeInk, PluralLook.BadgeFill) >= 4.5);
        foreach (uint tile in new uint[] { 0x2D7DD2, 0x2E9E5B, 0xD97B16, 0xFFFFFF /* the slot */ })
            Assert.True(MarkerLook.Contrast(PluralLook.BadgeRing, tile) >= 3.0, $"ring on {tile:X6}");
        Assert.True(MarkerLook.Contrast(PluralLook.BadgeFill, 0x374151) >= 3.0);   // a reading tile (dark grey): the white disc itself
    }
}
