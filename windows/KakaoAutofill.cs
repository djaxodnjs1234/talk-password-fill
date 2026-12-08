using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;

namespace TalkPasswordFill;

// One instance is used by one scan at a time.
internal sealed class KakaoAutofill(PasswordVault vault)
{
    private readonly Dictionary<(int Id, DateTime Started), bool> trustedProcesses = new();
    // UI Automation is slow on large windows, so each fallback window is re-checked only after a pause.
    private readonly Dictionary<nint, long> nextAutomationCheck = new();
    private FieldIdentity? filled;
    private int lastRetry;

    internal FillStatus Scan(int retry, bool manual, CancellationToken cancellation)
    {
        if (lastRetry != retry)
        {
            lastRetry = retry;
            filled = null;
            nextAutomationCheck.Clear();
        }

        var found = new List<LoginField>();
        var fallback = new List<(nint Window, int Pid, DateTime Started)>();
        var running = new HashSet<(int Id, DateTime Started)>();
        var windows = new HashSet<nint>();
        bool sawUnverifiedApp = false;
        bool sawVerifiedApp = false;
        foreach (Process process in Process.GetProcessesByName("KakaoTalk"))
        {
            using (process)
            {
                try
                {
                    int pid = process.Id;
                    DateTime started = process.StartTime;
                    running.Add((pid, started));
                    if (!trustedProcesses.TryGetValue((pid, started), out bool trusted))
                    {
                        string? executable = Native.ProcessPath(pid);
                        trusted = executable != null &&
                            string.Equals(Path.GetFileName(executable), "KakaoTalk.exe", StringComparison.OrdinalIgnoreCase) &&
                            Publisher.IsKakao(executable);
                        trustedProcesses[(pid, started)] = trusted;
                    }
                    if (!trusted)
                    {
                        sawUnverifiedApp = true;
                        continue;
                    }

                    sawVerifiedApp = true;
                    foreach (nint window in Native.VisibleWindows(pid))
                    {
                        windows.Add(window);
                        if (MatchNative(window, pid, started, out bool needsAutomation) is { } login) found.Add(login);
                        else if (needsAutomation) fallback.Add((window, pid, started));
                    }
                }
                catch (Exception error) when (error is Win32Exception or InvalidOperationException)
                {
                    // The target may exit between process enumeration and window inspection.
                }
            }
        }

        foreach (var key in trustedProcesses.Keys.Where(key => !running.Contains(key)).ToArray()) trustedProcesses.Remove(key);
        foreach (nint window in nextAutomationCheck.Keys.Where(window => !windows.Contains(window)).ToArray()) nextAutomationCheck.Remove(window);

        if (found.Count == 0)
        {
            long now = Environment.TickCount64;
            foreach (var (window, pid, started) in fallback)
            {
                if (cancellation.IsCancellationRequested) break;
                if (!manual && nextAutomationCheck.TryGetValue(window, out long next) && now < next) continue;
                LoginField? login = MatchAutomation(window, pid, started, out bool namedLogin);
                nextAutomationCheck[window] = now + (namedLogin ? 1000 : 5000);
                if (login is not null) found.Add(login);
            }
        }

        if (found.Count == 0)
        {
            filled = null;
            if (sawVerifiedApp) return FillStatus.WaitingForLogin;
            return sawUnverifiedApp ? FillStatus.Untrusted : FillStatus.WaitingForApp;
        }
        if (found.Count != 1) return FillStatus.MultipleLogins;

        LoginField candidate = found[0];
        if (filled == candidate.Identity) return FillStatus.AlreadyFilled;
        if (CheckReadiness(candidate, manual, cancellation) is { } unavailable) return unavailable;

        char[] password = vault.Read();
        try
        {
            if (CheckReadiness(candidate, manual, cancellation) is { } changed) return changed;
            if (!candidate.Set(password)) return FillStatus.Rejected;

            filled = candidate.Identity;
            return FillStatus.Filled;
        }
        finally
        {
            Array.Clear(password);
        }
    }

    private static FillStatus? CheckReadiness(LoginField candidate, bool manual, CancellationToken cancellation)
    {
        if (cancellation.IsCancellationRequested || !candidate.IsCurrent()) return FillStatus.WaitingForLogin;
        int? length = candidate.NativeHandle == 0 ? null : Native.TextLength(candidate.NativeHandle);
        if (length > 0) return FillStatus.HasText;
        if (length is null && (!manual || candidate.Automation is null))
        {
            return candidate.Automation is null ? FillStatus.WindowUnavailable : FillStatus.ClearFieldFirst;
        }
        return null;
    }

    /// <summary>Finds the password field with native or UI Automation checks; used by the regression tests.</summary>
    internal static LoginField? FindLoginField(nint window, int pid, DateTime started) =>
        MatchNative(window, pid, started, out bool needsAutomation) ??
        (needsAutomation ? MatchAutomation(window, pid, started, out _) : null);

    private static (bool Login, bool App) TitleKind(nint window)
    {
        string title = Native.WindowTitle(window).Trim();
        bool namedLogin = IsLoginLabel(title) ||
            title.Equals("KakaoTalk Login", StringComparison.OrdinalIgnoreCase) ||
            title.Equals("KakaoTalk - Login", StringComparison.OrdinalIgnoreCase) ||
            title is "카카오톡 로그인" or "카카오톡 - 로그인";
        bool namedApp = title.Equals("KakaoTalk", StringComparison.OrdinalIgnoreCase) || title == "카카오톡";
        return (namedLogin, namedApp);
    }

    /// <summary>Cheap Win32-only match. Sets <paramref name="needsAutomation"/> when only UI Automation can decide.</summary>
    private static LoginField? MatchNative(nint window, int pid, DateTime started, out bool needsAutomation)
    {
        needsAutomation = false;
        var (namedLogin, namedApp) = TitleKind(window);
        if (!namedLogin && !namedApp) return null;

        if (namedApp && FindKakaoLoginEdit(window, pid) is { } loginEdit)
        {
            return new LoginField(new(pid, started, window, loginEdit.ToString()), loginEdit, null, KakaoLoginLayout: true);
        }
        nint[] edits = Native.ChildWindows(window).Where(field => Native.IsEditable(field, window, pid)).ToArray();
        nint[] passwordEdits = edits.Where(Native.IsMasked).Take(2).ToArray();
        if (passwordEdits.Length > 1) return null;

        // The normal login view has one account field and one masked password field.
        bool hasAccountAndPassword = edits.Length == 2 && passwordEdits.Length == 1;
        if (passwordEdits.Length == 1 && (namedLogin || hasAccountAndPassword))
        {
            nint field = passwordEdits[0];
            return new LoginField(new(pid, started, window, field.ToString()), field, null);
        }

        // The official client's main window is an EVA_Window; its login view always matches above,
        // so walking its large accessibility tree would only cost time.
        needsAutomation = namedLogin || Native.WindowClass(window) != "EVA_Window";
        return null;
    }

    private static LoginField? MatchAutomation(nint window, int pid, DateTime started, out bool namedLogin)
    {
        namedLogin = TitleKind(window).Login;
        try
        {
            AutomationElement root = AutomationElement.FromHandle(window);
            if (!namedLogin && !HasLoginButton(root, pid)) return null;
            nint[] passwordEdits = Native.ChildWindows(window)
                .Where(field => Native.IsEditable(field, window, pid) && Native.IsMasked(field)).Take(2).ToArray();
            if (passwordEdits.Length == 1)
            {
                nint field = passwordEdits[0];
                return new LoginField(new(pid, started, window, field.ToString()), field, null);
            }
            if (passwordEdits.Length > 1) return null;

            var conditions = new AndCondition(
                new PropertyCondition(AutomationElement.IsPasswordProperty, true),
                new PropertyCondition(AutomationElement.ProcessIdProperty, pid));
            var protectedFields = root.FindAll(TreeScope.Descendants, conditions).Cast<AutomationElement>()
                .Where(element => element.Current.IsEnabled && !element.Current.IsOffscreen)
                .Take(2).ToArray();
            if (protectedFields.Length != 1) return null;
            AutomationElement target = protectedFields[0];
            if (!CanWrite(target, pid)) return null;

            nint nativeHandle = (nint)(uint)target.Current.NativeWindowHandle;
            if (!Native.IsEditable(nativeHandle, window, pid)) nativeHandle = 0;
            return new LoginField(new(pid, started, window, string.Join(",", target.GetRuntimeId())), nativeHandle, target);
        }
        catch (Exception error) when (error is ElementNotAvailableException or COMException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    private static nint? FindKakaoLoginEdit(nint window, int pid)
    {
        // KakaoTalk paints a placeholder while its standard password edit is hidden.
        // Match the login view by its host class, account control ID, and two edit controls.
        if (Native.WindowClass(window) != "EVA_Window" ||
            Native.WindowTitle(window).Trim() is not ("KakaoTalk" or "카카오톡")) return null;

        nint[] loginEdits = Native.ChildWindows(window)
            .Where(field => Native.IsEditable(field, window, pid, includeHidden: true)).Take(3).ToArray();
        if (loginEdits.Length != 2) return null;

        nint account = Array.Find(loginEdits, field => Native.ControlId(field) == 1060 && !Native.IsMasked(field));
        if (account == 0) return null;
        nint password = loginEdits[0] == account ? loginEdits[1] : loginEdits[0];
        return Native.IsMasked(password) && (Native.IsVisible(account) || Native.IsVisible(password)) ? password : null;
    }

    private static bool HasLoginButton(AutomationElement root, int pid)
    {
        var conditions = new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
            new PropertyCondition(AutomationElement.ProcessIdProperty, pid));
        return root.FindAll(TreeScope.Descendants, conditions).Cast<AutomationElement>()
            .Any(button => !button.Current.IsOffscreen && IsLoginLabel(button.Current.Name));
    }

    private static bool CanWrite(AutomationElement target, int pid) =>
        target.Current.ProcessId == pid && target.Current.IsPassword &&
        target.Current.IsEnabled && !target.Current.IsOffscreen &&
        target.TryGetCurrentPattern(ValuePattern.Pattern, out object? pattern) &&
        pattern is ValuePattern value && !value.Current.IsReadOnly;

    internal static bool IsLoginLabel(string? title) => title?.Trim().ToLowerInvariant() is "로그인" or "login" or "log in" or "sign in";

    internal readonly record struct FieldIdentity(int Pid, DateTime ProcessStart, nint Window, string Control);

    internal sealed record LoginField(FieldIdentity Identity, nint NativeHandle, AutomationElement? Automation, bool KakaoLoginLayout = false)
    {
        internal bool IsCurrent()
        {
            if (!Native.IsVisibleWindow(Identity.Window, Identity.Pid)) return false;
            if (KakaoLoginLayout) return FindKakaoLoginEdit(Identity.Window, Identity.Pid) == NativeHandle;
            if (Automation is null)
            {
                return Native.IsEditable(NativeHandle, Identity.Window, Identity.Pid) && Native.IsMasked(NativeHandle);
            }

            try
            {
                return CanWrite(Automation, Identity.Pid) &&
                    (NativeHandle == 0 || Native.IsEditable(NativeHandle, Identity.Window, Identity.Pid));
            }
            catch (Exception error) when (error is ElementNotAvailableException or COMException or InvalidOperationException)
            {
                return false;
            }
        }

        internal bool Set(char[] password)
        {
            int expectedLength = password.Length - 1;
            if (Automation is null)
            {
                if (!Native.SetText(NativeHandle, password) || Native.TextLength(NativeHandle) != expectedLength) return false;
                // The official client keeps the edit hidden behind a painted placeholder until the field is
                // clicked, so a filled password looked missing. Click the field the way a person would.
                if (!Native.IsVisible(NativeHandle) && Native.Reveal(NativeHandle) &&
                    Native.TextLength(NativeHandle) == 0 && !Native.SetText(NativeHandle, password)) return false;
                Native.MoveCaretToEnd(NativeHandle, expectedLength);
                return Native.TextLength(NativeHandle) == expectedLength;
            }

            try
            {
                if (!Automation.TryGetCurrentPattern(ValuePattern.Pattern, out object? pattern) ||
                    pattern is not ValuePattern value || value.Current.IsReadOnly) return false;
                value.SetValue(new string(password, 0, expectedLength));
                int? actualLength = NativeHandle == 0 ? null : Native.TextLength(NativeHandle);
                return actualLength is null || actualLength == expectedLength;
            }
            catch (Exception error) when (error is ElementNotAvailableException or COMException or InvalidOperationException or ArgumentException)
            {
                return false;
            }
        }
    }
}

internal static class Native
{
    private const int StyleIndex = -16;
    private const long PasswordStyle = 0x20;
    private const long ReadOnlyStyle = 0x800;
    private const uint GetPasswordChar = 0x00D2;
    private const uint GetTextLength = 0x000E;
    private const uint SetTextMessage = 0x000C;
    private const uint SetSelection = 0x00B1;
    private const uint MouseMove = 0x0200;
    private const uint LeftButtonDown = 0x0201;
    private const uint LeftButtonUp = 0x0202;
    private const nint LeftButton = 0x0001;
    private const uint AbortIfHung = 0x0002;
    private const uint ErrorOnExit = 0x0020;
    private const uint RootAncestor = 2;
    private const uint SkipInvisible = 0x0001;
    private const uint SkipDisabled = 0x0002;
    private const uint SkipTransparent = 0x0004;
    private const uint QueryLimitedInformation = 0x1000;

    internal static List<nint> VisibleWindows(int pid)
    {
        var windows = new List<nint>();
        EnumWindows((window, _) =>
        {
            if (IsVisibleWindow(window, pid)) windows.Add(window);
            return true;
        }, 0);
        return windows;
    }

    internal static List<nint> ChildWindows(nint parent)
    {
        var windows = new List<nint>();
        EnumChildWindows(parent, (window, _) => { windows.Add(window); return true; }, 0);
        return windows;
    }

    internal static string WindowTitle(nint window)
    {
        var buffer = new StringBuilder(256);
        GetWindowText(window, buffer, buffer.Capacity);
        return buffer.ToString();
    }

    internal static bool IsVisibleWindow(nint window, int pid) =>
        OwnsWindow(window, pid) && IsWindowVisible(window) && !IsIconic(window);

    internal static string WindowClass(nint window)
    {
        var buffer = new StringBuilder(64);
        return GetClassName(window, buffer, buffer.Capacity) != 0 ? buffer.ToString() : string.Empty;
    }

    internal static int ControlId(nint window) => GetDlgCtrlID(window);

    internal static bool IsVisible(nint window) => IsWindowVisible(window);

    internal static int WindowProcess(nint window) => GetWindowThreadProcessId(window, out int owner) != 0 ? owner : 0;

    /// <summary>The full executable path of a process, or null when Windows will not say.</summary>
    internal static string? ProcessPath(int pid)
    {
        nint process = OpenProcess(QueryLimitedInformation, false, pid);
        if (process == 0) return null;
        try
        {
            var buffer = new StringBuilder(1024);
            int length = buffer.Capacity;
            return QueryFullProcessImageName(process, 0, buffer, ref length) ? buffer.ToString(0, length) : null;
        }
        finally
        {
            CloseHandle(process);
        }
    }

    internal static bool IsEditable(nint field, nint parent, int pid, bool includeHidden = false)
    {
        if (!OwnsWindow(field, pid) || GetAncestor(field, RootAncestor) != parent ||
            (!includeHidden && !IsWindowVisible(field)) || !IsWindowEnabled(field)) return false;
        string fieldClass = WindowClass(field);
        if (!fieldClass.Equals("Edit", StringComparison.OrdinalIgnoreCase) &&
            !fieldClass.StartsWith("RichEdit", StringComparison.OrdinalIgnoreCase)) return false;
        return (GetWindowLongPtr(field, StyleIndex) & ReadOnlyStyle) == 0;
    }

    internal static bool IsMasked(nint field) => (GetWindowLongPtr(field, StyleIndex) & PasswordStyle) != 0 ||
        (SendMessageTimeout(field, GetPasswordChar, 0, 0, AbortIfHung | ErrorOnExit, 250, out nint mask) != 0 && mask != 0);

    internal static int? TextLength(nint field)
    {
        if (SendMessageTimeout(field, GetTextLength, 0, 0, AbortIfHung | ErrorOnExit, 250, out nint length) == 0) return null;
        return length >= 0 && length <= int.MaxValue ? (int)length : null;
    }

    internal static unsafe bool SetText(nint field, char[] characters)
    {
        fixed (char* password = characters)
        {
            return SendMessageTimeout(field, SetTextMessage, 0, (nint)password, AbortIfHung | ErrorOnExit, 250, out nint result) != 0 && result != 0;
        }
    }

    internal static void MoveCaretToEnd(nint field, int length) =>
        SendMessageTimeout(field, SetSelection, length, length, AbortIfHung | ErrorOnExit, 250, out _);

    /// <summary>
    /// Posts a click at the center of a hidden edit to the visible control under it, so the app shows
    /// and focuses the edit itself. The real pointer does not move. Returns whether the edit became visible.
    /// </summary>
    internal static bool Reveal(nint field)
    {
        nint parent = GetParent(field);
        if (parent == 0 || !GetWindowRect(field, out Rect rect) || rect.Right <= rect.Left || rect.Bottom <= rect.Top) return false;
        var screen = new Point((rect.Left + rect.Right) / 2, (rect.Top + rect.Bottom) / 2);
        var point = screen;
        if (!ScreenToClient(parent, ref point)) return false;
        nint target = ChildWindowFromPointEx(parent, point, SkipInvisible | SkipDisabled | SkipTransparent);
        if (target == 0) target = parent;
        if (target != parent)
        {
            point = screen;
            if (!ScreenToClient(target, ref point)) return false;
        }
        nint position = (nint)(((point.Y & 0xFFFF) << 16) | (point.X & 0xFFFF));
        PostMessage(target, MouseMove, 0, position);
        PostMessage(target, LeftButtonDown, LeftButton, position);
        PostMessage(target, LeftButtonUp, 0, position);
        for (int wait = 0; wait < 30; wait++)
        {
            if (IsWindowVisible(field)) return true;
            Thread.Sleep(10);
        }
        return IsWindowVisible(field);
    }

    private static bool OwnsWindow(nint window, int pid) => GetWindowThreadProcessId(window, out int owner) != 0 && owner == pid;

    private delegate bool WindowCallback(nint window, nint parameter);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        internal int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point(int x, int y)
    {
        internal int X = x, Y = y;
    }

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(WindowCallback callback, nint parameter);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(nint parent, WindowCallback callback, nint parameter);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint window);

    [DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(nint window);

    [DllImport("user32.dll")]
    private static extern int GetDlgCtrlID(nint window);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out int processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint window, StringBuilder className, int count);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint window, StringBuilder text, int count);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(nint window, int index);

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint window, uint flags);

    [DllImport("user32.dll")]
    private static extern nint GetParent(nint window);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint window, out Rect rect);

    [DllImport("user32.dll")]
    private static extern bool ScreenToClient(nint window, ref Point point);

    [DllImport("user32.dll")]
    private static extern nint ChildWindowFromPointEx(nint parent, Point point, uint flags);

    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    private static extern bool PostMessage(nint window, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    private static extern nint SendMessageTimeout(nint window, uint message, nint wParam, nint lParam, uint flags, uint timeout, out nint result);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint OpenProcess(uint access, bool inherit, int processId);

    [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(nint process, uint flags, StringBuilder name, ref int size);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(nint handle);
}
