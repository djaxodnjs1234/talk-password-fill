using Microsoft.Win32;
using System.IO;

namespace TalkPasswordFill;

/// <summary>Launch at Windows sign-in, the per-user install location, and the paused preference.</summary>
internal static class Startup
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Entry = "TalkPasswordFill";
    private const string PreviewEntry = "TalkPasswordFillPreview";
    private const string SettingsKey = @"Software\TalkPasswordFill";

    /// <summary>Where a single-file build copies itself so sign-in start survives moving or deleting the download.</summary>
    internal static string InstallPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Talk Password Fill", "TalkPasswordFill.exe");

    internal static bool Enabled
    {
        get
        {
            using var run = Registry.CurrentUser.OpenSubKey(RunKey);
            return run?.GetValue(Entry) is string { Length: > 0 } || run?.GetValue(PreviewEntry) is string { Length: > 0 };
        }
    }

    internal static void SetEnabled(bool enabled)
    {
        using var run = Registry.CurrentUser.CreateSubKey(RunKey);
        run.DeleteValue(PreviewEntry, throwOnMissingValue: false);
        if (!enabled)
        {
            run.DeleteValue(Entry, throwOnMissingValue: false);
            return;
        }
        string command = $"\"{Install()}\" --background";
        if (command.Length > 260) throw new InvalidOperationException("The install path is too long.");
        run.SetValue(Entry, command);
    }

    private static string Install()
    {
        string current = Environment.ProcessPath ?? throw new InvalidOperationException("The executable path is unavailable.");
        // A folder build needs its DLLs beside it, so it starts from where it is.
        if (File.Exists(Path.Combine(Path.GetDirectoryName(current)!, "TalkPasswordFill.dll"))) return current;
        string target = InstallPath;
        if (string.Equals(Path.GetFullPath(current), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)) return current;
        var source = new FileInfo(current);
        var installed = new FileInfo(target);
        if (installed.Exists && installed.Length == source.Length && installed.LastWriteTimeUtc == source.LastWriteTimeUtc) return target;
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        string staging = target + ".new";
        File.Copy(current, staging, overwrite: true);
        File.Move(staging, target, overwrite: true);
        return target;
    }

    internal static bool Paused
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(SettingsKey);
            return key?.GetValue("Paused") is int value && value != 0;
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(SettingsKey);
            key.SetValue("Paused", value ? 1 : 0, RegistryValueKind.DWord);
        }
    }
}
