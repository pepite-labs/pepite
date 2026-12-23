using System;

namespace Predict.Keyboard;

/// <summary>What Windows' own switch (Paramètres › Applications › Démarrage) says about a Run value, read from
/// <c>Explorer\StartupApproved\Run</c> (D41).</summary>
internal enum ApprovedState { Absent, Enabled, Disabled }

/// <summary>Why the « Démarrer Pépite avec Windows » box is greyed (null note = it is not).</summary>
internal enum AutostartNote
{
    None,
    /// <summary>A copy without installation: no Run value to manage (Q5).</summary>
    Portable,
    /// <summary>The machine file sets <c>locked.start.withWindows</c> (Q7): « Réglé par l'administrateur ».</summary>
    Locked,
    /// <summary>All users: an administrator disabled the HKLM entry in Windows (HKLM <c>StartupApproved</c>).</summary>
    DisabledForComputer,
    /// <summary>All users: installed without the « demarrage » task, so no HKLM Run value (Q1).</summary>
    NotInstalled,
}

/// <summary>The box as Réglages shows it: ticked or not, usable or greyed with a note.</summary>
internal readonly record struct AutostartView(bool Checked, bool Enabled, AutostartNote Note);

/// <summary>
/// The registry as the autostart box needs it (D41). Writes go to HKCU only — never HKLM, never the bytes of a
/// <c>StartupApproved</c> value (undocumented by Microsoft: it is only read, or deleted). Unit tests use a fake; the app
/// uses <see cref="AutostartRegistry"/> (64-bit view).
/// </summary>
internal interface IStartupRegistry
{
    /// <summary>The Run value <c>Pepite-Prediction</c> of HKLM (<paramref name="machine"/>) or HKCU; null when absent.</summary>
    string? ReadRun(bool machine);
    /// <summary>The <c>StartupApproved\Run</c> bytes of <c>Pepite-Prediction</c>; null when absent.</summary>
    byte[]? ReadApproved(bool machine);
    void WriteUserRun(string command);
    /// <summary>Delete the HKCU Run value (nothing when absent).</summary>
    void DeleteUserRun();
    /// <summary>Delete the HKCU <c>StartupApproved\Run</c> value (nothing when absent).</summary>
    void DeleteUserApproved();
}

/// <summary>
/// « Démarrer Pépite avec Windows » (D41, plan autostart-setting, owner Q1–Q7 2026-12-17), pure. Hybrid: a per-user
/// install adds / removes its HKCU Run value (and deletes its HKCU <c>StartupApproved</c> entry, so that Windows' switch
/// follows the box); an all-users install cannot write HKLM without elevation, so the account's choice is
/// <c>state.autostartOff</c> and an <c>--autostart</c> start with it set exits at once (<see cref="GateExit"/>); a
/// portable copy greys the box. A machine lock <c>locked.start.withWindows</c> wins over everything (Q2).
/// </summary>
internal static class AutostartPolicy
{
    public const string ValueName = "Pepite-Prediction";
    public const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    /// <summary>The Run value's data, byte-identical to the installer's line (<c>"{app}\Pepite.exe" --autostart</c>):
    /// <paramref name="appDir"/> is the install folder, with or without its trailing backslash.</summary>
    public static string RunCommand(string appDir) =>
        "\"" + appDir.TrimEnd('\\', '/') + "\\Pepite.exe\" " + StartupPolicy.AutostartFlag;

    /// <summary>The bytes of a <c>StartupApproved</c> value: a first byte with bit 0 set means disabled (02 = on, 03 = off
    /// in the values Windows writes); absent = <see cref="ApprovedState.Absent"/>; empty or shorter than Windows' 12 bytes
    /// = enabled (a malformed value never unticks the box).</summary>
    public static ApprovedState ParseApproved(byte[]? bytes) =>
        bytes is null ? ApprovedState.Absent
        : bytes.Length < 12 ? ApprovedState.Enabled
        : (bytes[0] & 1) != 0 ? ApprovedState.Disabled : ApprovedState.Enabled;

    /// <summary>What the box shows. <paramref name="locked"/> = <c>locked.start.withWindows</c> (null = no lock);
    /// <paramref name="autostartOff"/> = <c>state.autostartOff</c> (used by an all-users install only).</summary>
    public static AutostartView View(InstallKind kind, IStartupRegistry reg, bool? locked, bool autostartOff)
    {
        switch (kind)
        {
            case InstallKind.PerUser:
                if (locked is bool l) return new AutostartView(l, false, AutostartNote.Locked);
                return new AutostartView(reg.ReadRun(false) != null && ParseApproved(reg.ReadApproved(false)) != ApprovedState.Disabled,
                                         true, AutostartNote.None);
            case InstallKind.AllUsers:
                if (reg.ReadRun(true) is null) return new AutostartView(false, false, AutostartNote.NotInstalled);
                if (ParseApproved(reg.ReadApproved(true)) == ApprovedState.Disabled)
                    return new AutostartView(false, false, AutostartNote.DisabledForComputer);
                if (locked is bool la) return new AutostartView(la, false, AutostartNote.Locked);
                return new AutostartView(!autostartOff, true, AutostartNote.None);
            default:
                return new AutostartView(false, false, AutostartNote.Portable);
        }
    }

    /// <summary>
    /// « Enregistrer » with the box touched: per-user on = write the Run value and delete our HKCU
    /// <c>StartupApproved</c> entry (a « disabled » there would keep Windows from starting it); off = delete both.
    /// All-users = <paramref name="setAutostartOff"/>(!on) only. Portable = nothing. Never an HKLM write. Returns null,
    /// or the exception's type name for the log (the caller shows a message).
    /// </summary>
    public static string? Apply(InstallKind kind, bool on, IStartupRegistry reg, string appDir, Action<bool> setAutostartOff)
    {
        try
        {
            switch (kind)
            {
                case InstallKind.PerUser:
                    if (on) reg.WriteUserRun(RunCommand(appDir)); else reg.DeleteUserRun();
                    reg.DeleteUserApproved();
                    break;
                case InstallKind.AllUsers:
                    setAutostartOff(!on);
                    break;
            }
            return null;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException
                                       or InvalidOperationException)
        {
            return ex.GetType().Name;
        }
    }

    /// <summary>
    /// At start, per-user with a machine lock only (Q2, Q7): lock on = the Run value restored (written when missing or
    /// different) and a « disabled » HKCU <c>StartupApproved</c> entry deleted — the lock wins over the user's Windows
    /// switch; lock off = the Run value and our entry deleted. Returns what was done for the log ("" = nothing), or
    /// "failed (…)"; never throws.
    /// </summary>
    public static string Reconcile(InstallKind kind, bool? locked, IStartupRegistry reg, string appDir)
    {
        if (kind != InstallKind.PerUser || locked is not bool on) return "";
        try
        {
            var done = "";
            if (on)
            {
                var want = RunCommand(appDir);
                if (reg.ReadRun(false) != want) { reg.WriteUserRun(want); done += " run restored"; }
                if (ParseApproved(reg.ReadApproved(false)) == ApprovedState.Disabled) { reg.DeleteUserApproved(); done += " approved deleted"; }
            }
            else
            {
                if (reg.ReadRun(false) != null) { reg.DeleteUserRun(); done += " run deleted"; }
                if (reg.ReadApproved(false) != null) { reg.DeleteUserApproved(); done += " approved deleted"; }
            }
            return done.Trim();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException
                                       or InvalidOperationException)
        {
            return $"failed ({ex.GetType().Name})";
        }
    }

    /// <summary>
    /// An <c>--autostart</c> start that must end at once (before the single-instance check, no window): a machine lock
    /// off (any install), or an all-users install whose account turned the box off (<c>state.autostartOff</c>) without a
    /// lock on. Never for a manual start, nor for the restart after a silent upgrade (<see cref="StartupPolicy.AfterUpdateFlag"/>).
    /// </summary>
    public static bool GateExit(string[] args, InstallKind kind, bool? locked, Func<bool> autostartOff)
    {
        if (StartupPolicy.KindOf(args) != StartKind.Autostart) return false;
        if (StartupPolicy.AfterUpdate(args)) return false;
        if (locked is bool l) return !l;
        return kind == InstallKind.AllUsers && autostartOff();
    }
}
