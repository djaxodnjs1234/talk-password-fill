using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Application = System.Windows.Forms.Application;

namespace TalkPasswordFill;

internal static class Program
{
    // Shared with the 0.2 previews so the two never run side by side.
    private const string InstanceName = @"Local\TalkPasswordFillPreview";
    private const string ShowRequestName = @"Local\TalkPasswordFill.ShowSettings";
    private const string QuitRequestName = @"Local\TalkPasswordFill.Quit";
    private const int AnyProcess = -1;

    [STAThread]
    private static void Main(string[] args)
    {
        bool background = args.Contains("--background", StringComparer.Ordinal);
        try
        {
            ApplicationConfiguration.Initialize();
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);

            using var running = new Mutex(true, InstanceName, out bool first);
            if (!first && !TakeOver(running, background)) return;

            using var showRequest = new EventWaitHandle(false, EventResetMode.AutoReset, ShowRequestName);
            using var quitRequest = new EventWaitHandle(false, EventResetMode.AutoReset, QuitRequestName);
            using var tray = new Tray(showRequest, quitRequest);
            if (!background) tray.OpenSettings();
            Application.Run(tray);
        }
        catch (Exception error)
        {
            MessageBox.Show($"{Strings.StartFailed}\n({error.GetType().Name})", Strings.AppName,
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    /// <summary>
    /// Another copy is running. The same or a newer version just shows its settings. An older version is
    /// asked to quit, or stopped if it predates that request, so an upgrade takes effect at once.
    /// Returns true when this copy now owns the instance mutex.
    /// </summary>
    private static bool TakeOver(Mutex running, bool background)
    {
        Process? other = OtherInstance();
        if (other is null || !IsOlder(other))
        {
            other?.Dispose();
            if (!background)
            {
                // Let the running copy bring its window to the front; Windows would otherwise only flash it.
                AllowSetForegroundWindow(AnyProcess);
                Signal(ShowRequestName);
            }
            return false;
        }

        using (other)
        {
            Signal(QuitRequestName);
            if (!other.WaitForExit(2000))
            {
                try
                {
                    other.Kill();
                    other.WaitForExit(2000);
                }
                catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    return false;
                }
            }
        }
        try
        {
            return running.WaitOne(3000);
        }
        catch (AbandonedMutexException)
        {
            return true;
        }
    }

    private static Process? OtherInstance()
    {
        Process? found = null;
        int session = Process.GetCurrentProcess().SessionId;
        foreach (Process process in Process.GetProcessesByName("TalkPasswordFill"))
        {
            if (found is null && process.Id != Environment.ProcessId && process.SessionId == session)
            {
                found = process;
                continue;
            }
            process.Dispose();
        }
        return found;
    }

    private static bool IsOlder(Process other)
    {
        string? path = Native.ProcessPath(other.Id);
        if (path is null) return false;
        if (string.Equals(path, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) return false;
        Version mine = typeof(Program).Assembly.GetName().Version ?? new Version(0, 0);
        // The 0.2 previews were built without version resources, so a missing version means older.
        return !Version.TryParse(FileVersionInfo.GetVersionInfo(path).FileVersion, out Version? theirs) || theirs < mine;
    }

    private static void Signal(string name)
    {
        for (int attempt = 0; attempt < 10; attempt++)
        {
            if (EventWaitHandle.TryOpenExisting(name, out EventWaitHandle? request))
            {
                using (request) request.Set();
                return;
            }
            Thread.Sleep(80);
        }
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);
}
