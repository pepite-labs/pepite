using System;
using Microsoft.Win32;

namespace Predict.Keyboard;

/// <summary>
/// <see cref="IStartupRegistry"/> on the live registry (D41), 64-bit view (the installer writes HKLM in 64-bit mode).
/// HKLM is opened read-only; HKCU is written only under <see cref="AutostartPolicy.RunKey"/> (the value
/// <c>Pepite-Prediction</c>) and only deleted under <see cref="AutostartPolicy.ApprovedKey"/>. Reads never throw (a key
/// that cannot be read counts as absent); writes throw, and the caller logs the exception's type — never a path.
/// </summary>
internal sealed class AutostartRegistry : IStartupRegistry
{
    public static readonly AutostartRegistry Instance = new();

    private static RegistryKey Base(bool machine) =>
        RegistryKey.OpenBaseKey(machine ? RegistryHive.LocalMachine : RegistryHive.CurrentUser, RegistryView.Registry64);

    private static object? Read(bool machine, string key)
    {
        try
        {
            using var root = Base(machine);
            using var k = root.OpenSubKey(key, writable: false);
            return k?.GetValue(AutostartPolicy.ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException) { return null; }
    }

    public string? ReadRun(bool machine) => Read(machine, AutostartPolicy.RunKey) as string;

    public byte[]? ReadApproved(bool machine) => Read(machine, AutostartPolicy.ApprovedKey) switch
    {
        byte[] b => b,
        null => null,
        _ => Array.Empty<byte>(),   // another type: present but unreadable = enabled
    };

    public void WriteUserRun(string command)
    {
        using var root = Base(false);
        using var k = root.CreateSubKey(AutostartPolicy.RunKey, writable: true);
        k.SetValue(AutostartPolicy.ValueName, command, RegistryValueKind.String);
    }

    public void DeleteUserRun() => Delete(AutostartPolicy.RunKey);

    public void DeleteUserApproved() => Delete(AutostartPolicy.ApprovedKey);

    private static void Delete(string key)
    {
        using var root = Base(false);
        using var k = root.OpenSubKey(key, writable: true);
        k?.DeleteValue(AutostartPolicy.ValueName, throwOnMissingValue: false);
    }
}
