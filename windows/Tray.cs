using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Windows.Forms;

namespace TalkPasswordFill;

/// <summary>The notification-area app: reacts to KakaoTalk windows as they appear and fills the login field.</summary>
internal sealed class Tray : ApplicationContext
{
    private readonly PasswordVault vault = new();
    private readonly KakaoAutofill autofill;
    private readonly ContextMenuStrip menu = new();
    private readonly ToolStripMenuItem status = new() { Enabled = false };
    private readonly ToolStripMenuItem pause = new();
    private readonly ToolStripMenuItem delete = new(Strings.DeletePassword);
    private readonly NotifyIcon icon;
    // Window events trigger scans right away; this timer only covers events Windows did not deliver.
    private readonly System.Windows.Forms.Timer fallback = new() { Interval = 1000 };
    // KakaoTalk shows several windows in a burst; wait for the burst to settle before scanning.
    private readonly System.Windows.Forms.Timer settle = new() { Interval = 30 };
    private readonly SynchronizationContext ui;
    private readonly KakaoWindowEvents events;
    private readonly RegisteredWaitHandle showWait;
    private readonly RegisteredWaitHandle quitWait;
    private SettingsForm? settings;
    private CancellationTokenSource? scan;
    private FillStatus? shown;
    private bool rescan;
    private bool paused = Startup.Paused;
    private bool fillRequested;
    private bool closing;
    private int retry;

    internal Tray(EventWaitHandle showRequest, EventWaitHandle quitRequest)
    {
        autofill = new KakaoAutofill(vault);
        menu.Items.Add(status);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Strings.FillNow, null, (_, _) => RequestFill());
        menu.Items.Add(pause);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Strings.Settings, null, (_, _) => OpenSettings());
        menu.Items.Add(delete);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Strings.Quit, null, (_, _) => ExitThread());
        pause.Click += (_, _) => TogglePause();
        delete.Click += (_, _) => DeletePassword();
        menu.Opening += (_, _) =>
        {
            pause.Text = paused ? Strings.Resume : Strings.Pause;
            delete.Enabled = vault.Exists;
        };
        ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();

        icon = new NotifyIcon { Icon = Brand.TrayIcon(), Text = Strings.AppName, Visible = true, ContextMenuStrip = menu };
        icon.MouseClick += (_, args) =>
        {
            if (args.Button == MouseButtons.Left) OpenSettings();
        };

        showWait = ThreadPool.RegisterWaitForSingleObject(showRequest,
            (_, _) => ui.Post(_ => { if (!closing) OpenSettings(); }, null), null, Timeout.Infinite, executeOnlyOnce: false);
        quitWait = ThreadPool.RegisterWaitForSingleObject(quitRequest,
            (_, _) => ui.Post(_ => ExitThread(), null), null, Timeout.Infinite, executeOnlyOnce: false);

        events = new KakaoWindowEvents(RequestScan);
        settle.Tick += (_, _) =>
        {
            settle.Stop();
            Scan();
        };
        fallback.Tick += (_, _) => Scan();
        fallback.Start();
        WarmUpSignatureCheck();
        ShowStatus(vault.Exists ? (paused ? FillStatus.Paused : FillStatus.WaitingForApp) : FillStatus.NoPassword);
        RequestScan();
    }

    internal bool HasPassword => vault.Exists;

    internal void OpenSettings()
    {
        if (settings is null)
        {
            settings = new SettingsForm();
            settings.Save.Click += (_, _) => SaveSettings();
            settings.FormClosing += (_, args) =>
            {
                if (args.CloseReason != CloseReason.UserClosing) return;
                args.Cancel = true;
                settings.ClearPassword();
                settings.Hide();
            };
        }

        settings.PasswordSaved = vault.Exists;
        if (!settings.Visible)
        {
            settings.ClearPassword();
            settings.StartAtSignIn.Checked = Startup.Enabled || !vault.Exists;
            settings.Show();
        }
        if (settings.WindowState == FormWindowState.Minimized) settings.WindowState = FormWindowState.Normal;
        settings.Activate();
        settings.Password.Focus();
    }

    /// <summary>Called for KakaoTalk window events, a save, Fill now, or Resume.</summary>
    private void RequestScan()
    {
        if (closing) return;
        if (scan is not null)
        {
            rescan = true;
            return;
        }
        // Start the short wait once per burst rather than restarting it on every event.
        if (!settle.Enabled) settle.Start();
    }

    private async void Scan()
    {
        if (closing || scan is not null) return;
        if (paused && !fillRequested)
        {
            ShowStatus(FillStatus.Paused);
            return;
        }
        if (!vault.Exists)
        {
            fillRequested = false;
            ShowStatus(FillStatus.NoPassword);
            return;
        }

        using var pending = new CancellationTokenSource();
        scan = pending;
        bool manual = fillRequested;
        fillRequested = false;
        int requestedRetry = retry;
        FillStatus result;
        try
        {
            result = await Task.Run(() => autofill.Scan(requestedRetry, manual, pending.Token));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException or SecurityException)
        {
            result = FillStatus.VaultUnavailable;
        }
        catch (Exception error) when (error is Win32Exception or COMException or InvalidOperationException)
        {
            result = FillStatus.WindowUnavailable;
        }
        finally
        {
            scan = null;
        }

        if (closing) return;
        if (!pending.IsCancellationRequested) ShowStatus(result);
        // KakaoTalk is not running: check rarely, and forget cached process IDs in case one is reused.
        fallback.Interval = result is FillStatus.WaitingForApp ? 2000 : 1000;
        if (result is FillStatus.WaitingForApp) events.ForgetProcesses();
        if (rescan || pending.IsCancellationRequested)
        {
            rescan = false;
            RequestScan();
        }
    }

    private void ShowStatus(FillStatus next)
    {
        if (shown == next) return;
        shown = next;
        string text = Strings.Status(next);
        status.Text = text;
        string tip = $"{Strings.AppName}\n{text}";
        icon.Text = tip.Length <= 127 ? tip : tip[..127];
    }

    private void RequestFill()
    {
        if (!vault.Exists)
        {
            OpenSettings();
            return;
        }
        retry++;
        fillRequested = true;
        scan?.Cancel();
        RequestScan();
    }

    private void TogglePause()
    {
        paused = !paused;
        try
        {
            Startup.Paused = paused;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            // The choice still applies until the app quits.
        }
        scan?.Cancel();
        ShowStatus(paused ? FillStatus.Paused : FillStatus.WaitingForApp);
        RequestScan();
    }

    private async void SaveSettings()
    {
        if (settings is null) return;
        string password = settings.Password.Text;
        bool hadPassword = vault.Exists;
        if ((password.Length == 0 && !hadPassword) || password.Contains('\0'))
        {
            settings.Password.Focus();
            return;
        }

        scan?.Cancel();
        try
        {
            if (password.Length > 0) vault.Save(password);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException or SecurityException)
        {
            ShowError(Strings.SaveFailed);
            return;
        }

        // Close at once; copying the app for sign-in start can take a moment and happens off the UI thread.
        bool startAtSignIn = settings.StartAtSignIn.Checked;
        settings.ClearPassword();
        settings.PasswordSaved = true;
        settings.Hide();
        retry++;
        shown = null;
        RequestScan();

        bool startupChanged = await Task.Run(() =>
        {
            try
            {
                Startup.SetEnabled(startAtSignIn);
                return true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or SecurityException)
            {
                return false;
            }
        });
        if (closing) return;
        if (!startupChanged) ShowError(Strings.StartupFailed);
        else if (!hadPassword) icon.ShowBalloonTip(4000, Strings.SavedTitle, Strings.SavedDetail, ToolTipIcon.None);
    }

    private void DeletePassword()
    {
        if (MessageBox.Show(Strings.ConfirmDelete, Strings.AppName, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        scan?.Cancel();
        fillRequested = false;
        try
        {
            vault.Delete();
            Startup.SetEnabled(false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            ShowError(Strings.DeleteFailed);
        }
        if (settings is not null)
        {
            settings.ClearPassword();
            settings.PasswordSaved = vault.Exists;
            settings.StartAtSignIn.Checked = Startup.Enabled;
        }
        ShowStatus(vault.Exists ? FillStatus.WaitingForApp : FillStatus.NoPassword);
    }

    private void ShowError(string message) =>
        MessageBox.Show(message, Strings.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);

    /// <summary>Checks the installed client's signature ahead of time so the first login window fills at once.</summary>
    private static void WarmUpSignatureCheck()
    {
        string[] candidates =
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Kakao", "KakaoTalk", "KakaoTalk.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Kakao", "KakaoTalk", "KakaoTalk.exe"),
        ];
        Task.Run(() =>
        {
            foreach (string path in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    if (File.Exists(path)) Publisher.IsKakao(path);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
                {
                    // The scan verifies the running client anyway.
                }
            }
        });
    }

    protected override void ExitThreadCore()
    {
        if (!closing)
        {
            closing = true;
            fallback.Stop();
            settle.Stop();
            scan?.Cancel();
            showWait.Unregister(null);
            quitWait.Unregister(null);
            events.Dispose();
            settings?.Dispose();
            icon.Visible = false;
            icon.Dispose();
            fallback.Dispose();
            settle.Dispose();
            menu.Dispose();
        }
        base.ExitThreadCore();
    }
}

/// <summary>
/// Out-of-context WinEvent hooks for windows that appear or come to the front. Calls back on the UI thread,
/// only for windows that belong to a KakaoTalk.exe process.
/// </summary>
internal sealed class KakaoWindowEvents : IDisposable
{
    private const uint ForegroundChanged = 0x0003;
    private const uint ObjectShown = 0x8002;
    private const uint OutOfContext = 0x0000;
    private const uint SkipOwnProcess = 0x0002;
    private const int WindowObject = 0;

    private readonly Action changed;
    private readonly WinEventCallback callback;
    private readonly nint[] hooks;
    private readonly Dictionary<int, bool> kakaoProcesses = new();

    internal KakaoWindowEvents(Action changed)
    {
        this.changed = changed;
        callback = OnEvent;
        hooks =
        [
            SetWinEventHook(ForegroundChanged, ForegroundChanged, 0, callback, 0, 0, OutOfContext | SkipOwnProcess),
            SetWinEventHook(ObjectShown, ObjectShown, 0, callback, 0, 0, OutOfContext | SkipOwnProcess),
        ];
    }

    internal void ForgetProcesses() => kakaoProcesses.Clear();

    private void OnEvent(nint hook, uint eventType, nint window, int objectId, int childId, uint thread, uint time)
    {
        if (objectId != WindowObject || window == 0) return;
        int pid = Native.WindowProcess(window);
        if (pid == 0) return;
        if (!kakaoProcesses.TryGetValue(pid, out bool kakao))
        {
            string? path = Native.ProcessPath(pid);
            kakao = path != null && string.Equals(Path.GetFileName(path), "KakaoTalk.exe", StringComparison.OrdinalIgnoreCase);
            if (kakaoProcesses.Count > 512) kakaoProcesses.Clear();
            kakaoProcesses[pid] = kakao;
        }
        if (kakao) changed();
    }

    public void Dispose()
    {
        foreach (nint hook in hooks)
        {
            if (hook != 0) UnhookWinEvent(hook);
        }
        GC.KeepAlive(callback);
    }

    private delegate void WinEventCallback(nint hook, uint eventType, nint window, int objectId, int childId, uint thread, uint time);

    [DllImport("user32.dll")]
    private static extern nint SetWinEventHook(uint eventMin, uint eventMax, nint module, WinEventCallback callback,
        uint processId, uint threadId, uint flags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(nint hook);
}
