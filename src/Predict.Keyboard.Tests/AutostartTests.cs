// xUnit1031: blocking on a task is deliberate here (the store's background write must be on disk before the re-read)
#pragma warning disable xUnit1031
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Xunit;

namespace Predict.Keyboard.Tests;

/// <summary>
/// 0.13.0 (D41, plan autostart-setting): « Démarrer Pépite avec Windows » — the pure policy on a fake registry (no test
/// ever touches the host's registry), the machine lock <c>locked.start.withWindows</c>, <c>state.autostartOff</c>, and
/// the installer's side (text assertions on <c>pepite.iss</c>).
/// </summary>
public class AutostartTests
{
    /// <summary>A registry in memory that records every call; HKLM has no write method at all (the interface has none).</summary>
    private sealed class FakeRegistry : IStartupRegistry
    {
        public string? UserRun, MachineRun;
        public byte[]? UserApproved, MachineApproved;
        public readonly List<string> Calls = new();
        public Exception? Throw;

        public string? ReadRun(bool machine) => machine ? MachineRun : UserRun;
        public byte[]? ReadApproved(bool machine) => machine ? MachineApproved : UserApproved;
        public void WriteUserRun(string command) { Fail(); Calls.Add("write run"); UserRun = command; }
        public void DeleteUserRun() { Fail(); Calls.Add("delete run"); UserRun = null; }
        public void DeleteUserApproved() { Fail(); Calls.Add("delete approved"); UserApproved = null; }
        private void Fail() { if (Throw != null) throw Throw; }
    }

    private const string AppDir = @"C:\Users\eleve\AppData\Local\Programs\Pepite-Prediction";
    private static readonly string Cmd = "\"" + AppDir + "\\Pepite.exe\" --autostart";
    private static byte[] Approved(byte first) => new byte[] { first, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8 };

    // ---------------------------------------------------------------- StartupApproved bytes

    [Fact]
    public void ParseApproved_Reads_Bit_0_Of_The_First_Byte()
    {
        Assert.Equal(ApprovedState.Absent, AutostartPolicy.ParseApproved(null));
        Assert.Equal(ApprovedState.Enabled, AutostartPolicy.ParseApproved(Array.Empty<byte>()));
        Assert.Equal(ApprovedState.Enabled, AutostartPolicy.ParseApproved(new byte[] { 3 }));          // short: never unticks
        Assert.Equal(ApprovedState.Enabled, AutostartPolicy.ParseApproved(new byte[] { 3, 0, 0, 0 }));
        Assert.Equal(ApprovedState.Enabled, AutostartPolicy.ParseApproved(Approved(2)));
        Assert.Equal(ApprovedState.Enabled, AutostartPolicy.ParseApproved(Approved(6)));
        Assert.Equal(ApprovedState.Disabled, AutostartPolicy.ParseApproved(Approved(3)));
        Assert.Equal(ApprovedState.Disabled, AutostartPolicy.ParseApproved(Approved(7)));
        Assert.Equal(ApprovedState.Disabled, AutostartPolicy.ParseApproved(Approved(1)));
        Assert.Equal(ApprovedState.Enabled, AutostartPolicy.ParseApproved(new byte[20]));
    }

    [Fact]
    public void RunCommand_Equals_The_Installer_Line()
    {
        Assert.Equal(Cmd, AutostartPolicy.RunCommand(AppDir));
        Assert.Equal(Cmd, AutostartPolicy.RunCommand(AppDir + "\\"));
        // the [Registry] line's ValueData, with {app} replaced the way Inno Setup does (no trailing backslash)
        var line = Iss().Split('\n').Single(l => l.StartsWith("Root: HKA; Subkey: \"Software\\Microsoft\\Windows\\CurrentVersion\\Run\"; ValueType: string",
                                                               StringComparison.Ordinal));
        var data = line.Split("ValueData: \"")[1].Split("\"; Flags:")[0].Replace("\"\"", "\"");
        Assert.Equal(Cmd, data.Replace("{app}", AppDir));
        Assert.Equal(AutostartPolicy.ValueName, line.Split("ValueName: \"")[1].Split('"')[0]);
    }

    // ---------------------------------------------------------------- View

    [Theory]
    // run value, HKCU approved first byte (0 = absent), expected tick
    [InlineData(false, 0, false)]
    [InlineData(true, 0, true)]
    [InlineData(true, 2, true)]
    [InlineData(true, 3, false)]                 // turned off in Windows' Démarrage list
    [InlineData(false, 2, false)]
    public void View_Per_User_Follows_Run_And_Windows_Switch(bool run, byte approved, bool ticked)
    {
        var reg = new FakeRegistry { UserRun = run ? Cmd : null, UserApproved = approved == 0 ? null : Approved(approved),
                                     MachineApproved = Approved(3) };   // HKLM is not ours: ignored
        Assert.Equal(new AutostartView(ticked, true, AutostartNote.None), AutostartPolicy.View(InstallKind.PerUser, reg, null, autostartOff: true));
    }

    [Fact]
    public void View_Per_User_Locked_Shows_The_Lock()
    {
        var reg = new FakeRegistry { UserRun = null };
        Assert.Equal(new AutostartView(true, false, AutostartNote.Locked), AutostartPolicy.View(InstallKind.PerUser, reg, true, false));
        reg.UserRun = Cmd;
        Assert.Equal(new AutostartView(false, false, AutostartNote.Locked), AutostartPolicy.View(InstallKind.PerUser, reg, false, false));
    }

    [Fact]
    public void View_All_Users_Matrix()
    {
        var reg = new FakeRegistry { MachineRun = "\"C:\\Program Files\\Pepite-Prediction\\Pepite.exe\" --autostart" };
        Assert.Equal(new AutostartView(true, true, AutostartNote.None), AutostartPolicy.View(InstallKind.AllUsers, reg, null, false));
        Assert.Equal(new AutostartView(false, true, AutostartNote.None), AutostartPolicy.View(InstallKind.AllUsers, reg, null, true));
        Assert.Equal(new AutostartView(true, false, AutostartNote.Locked), AutostartPolicy.View(InstallKind.AllUsers, reg, true, true));
        Assert.Equal(new AutostartView(false, false, AutostartNote.Locked), AutostartPolicy.View(InstallKind.AllUsers, reg, false, false));
        reg.MachineApproved = Approved(2);
        Assert.Equal(new AutostartView(true, true, AutostartNote.None), AutostartPolicy.View(InstallKind.AllUsers, reg, null, false));
        reg.MachineApproved = Approved(3);   // an administrator disabled it for the computer
        Assert.Equal(new AutostartView(false, false, AutostartNote.DisabledForComputer), AutostartPolicy.View(InstallKind.AllUsers, reg, null, false));
        Assert.Equal(new AutostartView(false, false, AutostartNote.DisabledForComputer), AutostartPolicy.View(InstallKind.AllUsers, reg, true, false));
        reg.MachineRun = null;               // installed without the task (Q1)
        Assert.Equal(new AutostartView(false, false, AutostartNote.NotInstalled), AutostartPolicy.View(InstallKind.AllUsers, reg, null, false));
        Assert.Equal(new AutostartView(false, false, AutostartNote.NotInstalled), AutostartPolicy.View(InstallKind.AllUsers, reg, true, false));
        reg.UserRun = Cmd;                   // a HKCU value never counts for an all-users install
        Assert.Equal(AutostartNote.NotInstalled, AutostartPolicy.View(InstallKind.AllUsers, reg, null, false).Note);
    }

    [Fact]
    public void View_Portable_Is_Greyed()
    {
        var reg = new FakeRegistry { UserRun = Cmd, MachineRun = Cmd };
        Assert.Equal(new AutostartView(false, false, AutostartNote.Portable), AutostartPolicy.View(InstallKind.Portable, reg, null, false));
        Assert.Equal(new AutostartView(false, false, AutostartNote.Portable), AutostartPolicy.View(InstallKind.Portable, reg, true, false));
    }

    // ---------------------------------------------------------------- Apply

    [Fact]
    public void Apply_Per_User_Writes_Hkcu_Only_And_Clears_Our_Approved_Entry()
    {
        var reg = new FakeRegistry { UserApproved = Approved(3), MachineRun = "x", MachineApproved = Approved(3) };
        bool? off = null;
        Assert.Null(AutostartPolicy.Apply(InstallKind.PerUser, true, reg, AppDir, v => off = v));
        Assert.Equal(Cmd, reg.UserRun);
        Assert.Null(reg.UserApproved);
        Assert.Equal(new[] { "write run", "delete approved" }, reg.Calls);
        Assert.Null(off);                                    // the app state is not used per-user
        Assert.Equal("x", reg.MachineRun);                   // HKLM untouched (no write method exists)
        Assert.NotNull(reg.MachineApproved);
        reg.Calls.Clear();
        reg.UserApproved = Approved(2);
        Assert.Null(AutostartPolicy.Apply(InstallKind.PerUser, false, reg, AppDir, v => off = v));
        Assert.Null(reg.UserRun);
        Assert.Null(reg.UserApproved);
        Assert.Equal(new[] { "delete run", "delete approved" }, reg.Calls);
    }

    [Fact]
    public void Apply_All_Users_Only_Sets_The_App_State()
    {
        var reg = new FakeRegistry { MachineRun = "x" };
        bool? off = null;
        Assert.Null(AutostartPolicy.Apply(InstallKind.AllUsers, false, reg, AppDir, v => off = v));
        Assert.True(off);
        Assert.Null(AutostartPolicy.Apply(InstallKind.AllUsers, true, reg, AppDir, v => off = v));
        Assert.False(off);
        Assert.Empty(reg.Calls);
        Assert.Null(AutostartPolicy.Apply(InstallKind.Portable, true, reg, AppDir, v => off = null));
        Assert.Empty(reg.Calls);
    }

    [Fact]
    public void Apply_Reports_A_Failure_Without_Throwing()
    {
        var reg = new FakeRegistry { Throw = new UnauthorizedAccessException("denied") };
        Assert.Equal(nameof(UnauthorizedAccessException), AutostartPolicy.Apply(InstallKind.PerUser, true, reg, AppDir, _ => { }));
        Assert.Equal(nameof(IOException), AutostartPolicy.Apply(InstallKind.AllUsers, false, reg, AppDir, _ => throw new IOException("read-only")));
    }

    // ---------------------------------------------------------------- Reconcile (machine lock, per-user)

    [Fact]
    public void Reconcile_Lock_On_Restores_The_Run_Value_And_Wins_Over_Windows_Switch()
    {
        var reg = new FakeRegistry { UserApproved = Approved(3) };
        Assert.Equal("run restored approved deleted", AutostartPolicy.Reconcile(InstallKind.PerUser, true, reg, AppDir));
        Assert.Equal(Cmd, reg.UserRun);
        Assert.Null(reg.UserApproved);
        reg.Calls.Clear();
        Assert.Equal("", AutostartPolicy.Reconcile(InstallKind.PerUser, true, reg, AppDir));   // idempotent
        Assert.Empty(reg.Calls);
        reg.UserApproved = Approved(2);                                                         // enabled: left as it is
        reg.UserRun = "\"D:\\old\\Pepite.exe\" --autostart";
        Assert.Equal("run restored", AutostartPolicy.Reconcile(InstallKind.PerUser, true, reg, AppDir));
        Assert.Equal(Cmd, reg.UserRun);
        Assert.NotNull(reg.UserApproved);
    }

    [Fact]
    public void Reconcile_Lock_Off_Deletes_And_No_Lock_Does_Nothing()
    {
        var reg = new FakeRegistry { UserRun = Cmd, UserApproved = Approved(2) };
        Assert.Equal("", AutostartPolicy.Reconcile(InstallKind.PerUser, null, reg, AppDir));
        Assert.Equal("", AutostartPolicy.Reconcile(InstallKind.AllUsers, false, reg, AppDir));
        Assert.Equal("", AutostartPolicy.Reconcile(InstallKind.Portable, true, reg, AppDir));
        Assert.Empty(reg.Calls);
        Assert.Equal("run deleted approved deleted", AutostartPolicy.Reconcile(InstallKind.PerUser, false, reg, AppDir));
        Assert.Null(reg.UserRun);
        Assert.Null(reg.UserApproved);
        reg.Throw = new System.Security.SecurityException();
        reg.UserRun = Cmd;
        Assert.Equal("failed (SecurityException)", AutostartPolicy.Reconcile(InstallKind.PerUser, false, reg, AppDir));
    }

    // ---------------------------------------------------------------- the --autostart gate

    [Theory]
    // args, install, lock (null = none: "-"), autostartOff, exits
    [InlineData("--autostart", "all", "-", true, true)]
    [InlineData("--autostart", "all", "-", false, false)]
    [InlineData("", "all", "-", true, false)]                          // a manual start always starts
    [InlineData("--autostart --after-update", "all", "-", true, false)] // the silent upgrade's restart
    [InlineData("--autostart --after-update", "user", "off", false, false)]
    [InlineData("--autostart", "all", "on", true, false)]               // the lock wins over the account
    [InlineData("--autostart", "all", "off", false, true)]
    [InlineData("--autostart", "user", "off", false, true)]
    [InlineData("--autostart", "user", "-", true, false)]                 // per-user: the registry decides
    [InlineData("--autostart", "portable", "-", true, false)]
    [InlineData("--AUTOSTART", "all", "-", true, true)]
    [InlineData("--log", "all", "off", true, false)]
    public void GateExit_Matrix(string args, string kindArg, string lockArg, bool off, bool exits)
    {
        var kind = kindArg switch { "all" => InstallKind.AllUsers, "user" => InstallKind.PerUser, _ => InstallKind.Portable };
        bool? locked = lockArg switch { "on" => true, "off" => false, _ => null };
        var a = args.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(exits, AutostartPolicy.GateExit(a, kind, locked, () => off));
    }

    [Fact]
    public void GateExit_Reads_The_State_Only_When_Needed()
    {
        int reads = 0;
        AutostartPolicy.GateExit(new[] { "--log" }, InstallKind.AllUsers, null, () => { reads++; return true; });
        AutostartPolicy.GateExit(new[] { "--autostart" }, InstallKind.PerUser, null, () => { reads++; return true; });
        Assert.Equal(0, reads);
        Assert.True(StartupPolicy.AfterUpdate(new[] { "--autostart", "--After-Update" }));
        Assert.Equal(StartKind.Autostart, StartupPolicy.KindOf(new[] { "--autostart", "--after-update" }));
        Assert.Empty(CommandLine.Positional(new[] { "--autostart", "--after-update" }));
    }

    // ---------------------------------------------------------------- machine file

    [Fact]
    public void MachineLayer_Takes_Start_WithWindows_Out_Of_Locked()
    {
        var m = MachineLayer.Parse("{\"schema\":1,\"locked\":{\"start\":{\"withWindows\":false,\"welcome\":false},\"words\":{\"count\":4}}}", out var err)!;
        Assert.Null(err);
        Assert.False(m.StartWithWindows);
        Assert.Equal(new[] { "start.welcome", "words.count" }, Json.LeafPaths(m.Locked).OrderBy(p => p, StringComparer.Ordinal));
        m = MachineLayer.Parse("{\"locked\":{\"start\":{\"withWindows\":true}}}", out _)!;
        Assert.True(m.StartWithWindows);
        Assert.Empty(Json.LeafPaths(m.Locked));
        m = MachineLayer.Parse("{\"locked\":{\"start\":{\"withWindows\":\"yes\"}}}", out _)!;
        Assert.Null(m.StartWithWindows);
        Assert.True(m.StartWithWindowsInvalid);
        Assert.Empty(Json.LeafPaths(m.Locked));
        m = MachineLayer.Parse("{\"defaults\":{\"start\":{\"withWindows\":false},\"words\":{\"count\":4}}}", out _)!;
        Assert.Null(m.StartWithWindows);
        Assert.True(m.StartWithWindowsDefaultIgnored);
        Assert.Equal(new[] { "words.count" }, Json.LeafPaths(m.Defaults));
        m = MachineLayer.Parse("{\"locked\":{\"words\":{\"count\":4}}}", out _)!;
        Assert.Null(m.StartWithWindows);
        Assert.False(m.StartWithWindowsInvalid || m.StartWithWindowsDefaultIgnored);
        // the effective settings never see the key (the frozen profile defaults are unchanged)
        var eff = SettingsLayering.Merge(MachineLayer.Parse("{\"locked\":{\"start\":{\"withWindows\":true}}}", out _)!, null).Effective;
        Assert.Equal(AppSettings.Builtin(AppSettings.CurrentDefaults).ToJson().ToJsonString(), eff.ToJson().ToJsonString());
    }

    [Fact]
    public void Check_Config_Counts_Start_WithWindows()
    {
        Assert.Equal(MachineLayer.CheckValid, MachineLayer.Check("x", _ => "{\"locked\":{\"start\":{\"withWindows\":false}}}", out var msg));
        Assert.Contains("start.withWindows locked off", msg);
        Assert.Contains("locked []", msg);
        MachineLayer.Check("x", _ => "{\"locked\":{\"start\":{\"withWindows\":true}}}", out msg);
        Assert.Contains("start.withWindows locked on", msg);
        MachineLayer.Check("x", _ => "{\"locked\":{\"start\":{\"withWindows\":1}}}", out msg);
        Assert.Contains("locked.start.withWindows ignored", msg);
        MachineLayer.Check("x", _ => "{\"defaults\":{\"start\":{\"withWindows\":true}}}", out msg);
        Assert.Contains("defaults.start.withWindows ignored", msg);
        MachineLayer.Check("x", _ => "{}", out msg);
        Assert.DoesNotContain("withWindows", msg);
    }

    // ---------------------------------------------------------------- state.autostartOff

    [Fact]
    public void AutostartOff_Round_Trip_And_Peek()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pepite-autostart-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            Assert.False(SettingsStore.PeekAutostartOff(dir));                 // no file
            var s = new SettingsStore(dir, null);
            s.Load();
            s.SetWelcomeShown(true).Wait();
            Assert.False(s.AutostartOff);
            s.SetAutostartOff(true);
            Assert.True(s.AutostartOff);
            Assert.True(SettingsStore.PeekAutostartOff(dir));                  // written at once
            var again = new SettingsStore(dir, null);
            again.Load();
            Assert.True(again.AutostartOff);
            Assert.True(again.WelcomeShown);                                   // the other state is kept
            again.SetAutostartOff(false);
            Assert.False(again.AutostartOff);
            Assert.False(SettingsStore.PeekAutostartOff(dir));
            var st = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, SettingsStore.FileName)))!["state"]!.AsObject();
            Assert.False(st.ContainsKey("autostartOff"));                     // removed, not written false
            File.WriteAllText(Path.Combine(dir, SettingsStore.FileName), "{ not json");
            Assert.False(SettingsStore.PeekAutostartOff(dir));                 // unreadable = Pépite starts
            Assert.True(File.Exists(Path.Combine(dir, SettingsStore.FileName))); // and nothing moved aside
        }
        finally { TestDirs.Delete(dir); }
    }

    [Fact]
    public void AutostartOff_In_A_Read_Only_Session_Fails_Cleanly()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pepite-autostart-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var s = new SettingsStore(dir, null);
            s.MakeReadOnly();
            s.Load();
            Assert.Equal(nameof(IOException),
                         AutostartPolicy.Apply(InstallKind.AllUsers, false, new FakeRegistry(), AppDir, s.SetAutostartOff));
            Assert.False(File.Exists(Path.Combine(dir, SettingsStore.FileName)));
        }
        finally { TestDirs.Delete(dir); }
    }

    // ---------------------------------------------------------------- installer (pepite.iss)

    private static string Iss()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            var p = Path.Combine(d.FullName, "installer", "pepite.iss");
            if (File.Exists(p)) return File.ReadAllText(p).Replace("\r\n", "\n");
        }
        throw new FileNotFoundException("installer/pepite.iss");
    }

    private static string CodeOf(string iss, string header)
    {
        int i = iss.IndexOf(header, StringComparison.Ordinal);
        Assert.True(i >= 0, header);
        return iss.Substring(i, iss.IndexOf("\nend;", i, StringComparison.Ordinal) - i);
    }

    [Fact]
    public void Installer_Respects_An_Opt_Out_At_Upgrade()
    {
        var iss = Iss();
        var run = iss.Split('\n').Single(l => l.Contains("ValueName: \"Pepite-Prediction\"") && l.Contains("ValueType: string"));
        Assert.EndsWith("Tasks: demarrage; Check: not AutostartTurnedOff", run.TrimEnd());
        var init = CodeOf(iss, "function InitializeSetup(): Boolean;");
        Assert.Contains("RunValueBefore := RegValueExists(HKLM64, RunKey, RunValueName)", init);
        Assert.Contains("RunValueBefore := RegValueExists(HKCU, RunKey, RunValueName)", init);
        Assert.True(init.IndexOf("RunValueBefore :=", StringComparison.Ordinal) < init.IndexOf("Result := CheckInstalledVersion();", StringComparison.Ordinal));
        var off = CodeOf(iss, "function AutostartTurnedOff(): Boolean;");
        foreach (var part in new[] { "IsUpgrade", "PrevTasksKnown", "not TasksPageSeen", "CmdValue('TASKS') = ''", "',demarrage,'", "not RunValueBefore" })
            Assert.Contains(part, off);
        Assert.Contains("(PrevTaskOn('demarrage') and not AutostartTurnedOff) or AutostartTurnedOn", CodeOf(iss, "function UpgradeSummary(): String;"));
    }

    /// <summary>Reviewer 2026-12-17: the mirror case — an install made without « demarrage » whose Run value was added by
    /// the Réglages box keeps it at an upgrade that keeps the previous choices, and the tasks page shows the account's
    /// current choice.</summary>
    [Fact]
    public void Installer_Keeps_A_Tick_Added_In_Reglages_At_Upgrade()
    {
        var iss = Iss();
        var del = iss.Split('\n').Single(l => l.Contains("ValueName: \"Pepite-Prediction\"") && l.Contains("ValueType: none"));
        Assert.EndsWith("Tasks: not demarrage; Check: not AutostartTurnedOn", del.TrimEnd());
        var on = CodeOf(iss, "function AutostartTurnedOn(): Boolean;");
        foreach (var part in new[] { "IsUpgrade", "PrevTasksKnown", "not TasksPageSeen", "CmdValue('TASKS') = ''", "',demarrage,'", ") = 0)", "and RunValueBefore" })
            Assert.Contains(part, on);
        Assert.DoesNotContain("not RunValueBefore", on);
        var page = CodeOf(iss, "procedure CurPageChanged(CurPageID: Integer);");
        Assert.Contains("WizardSelectTasks('demarrage')", page);
        Assert.Contains("WizardSelectTasks('!demarrage')", page);
        Assert.Contains("if RunValueBefore then", page);
        Assert.True(page.IndexOf("WizardSelectTasks('demarrage')", StringComparison.Ordinal) < page.IndexOf("TasksPageSeen := True;", StringComparison.Ordinal));
    }

    [Fact]
    public void Installer_Restart_After_Update_And_Uninstall_Clean_Up()
    {
        var iss = Iss();
        Assert.Contains("'--autostart --after-update'", CodeOf(iss, "procedure RestartAfterSilentInstall();"));
        Assert.Contains("'Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\StartupApproved\\Run'", iss);
        var del = CodeOf(iss, "procedure DeleteOwnStartupValues();");
        Assert.Contains("Root := HKLM64;", del);
        Assert.Contains("Root := HKCU;", del);
        Assert.Contains("IsAdminInstallMode", del);
        // the Run value too: a per-user value written by the Réglages box has no uninsdeletevalue entry
        Assert.Contains("RegDeleteValue(Root, RunKey, RunValueName)", del);
        Assert.Contains("RegDeleteValue(Root, ApprovedKey, RunValueName)", del);
        Assert.Contains("DeleteOwnStartupValues();", CodeOf(iss, "procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);"));
        // Setup never writes StartupApproved: no [Registry] line names it, and [Code] only deletes it
        Assert.DoesNotContain(iss.Split('\n'), l => l.StartsWith("Root:", StringComparison.Ordinal) && l.Contains("StartupApproved"));
        var code = iss[iss.IndexOf("\n[Code]\n", StringComparison.Ordinal)..];
        Assert.DoesNotContain("RegWriteBinaryValue", code);
        Assert.Contains("Setup never writes it", iss);
    }
}
