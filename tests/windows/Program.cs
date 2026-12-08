using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Forms;
using Microsoft.Win32;
using TalkPasswordFill;

// Windows checks for Talk Password Fill. Without arguments: window-matching fixtures.
//   --screenshots <dir>                      settings window in English and Korean
//   --save-flow <app exe> <dir>              Save closes settings, stores the password, enables sign-in start
//   --official-client <KakaoTalk.exe> <app exe> <dir>
//                                            fill latency on the real login window, cold and warm
internal static partial class WindowsSmoke
{
    private const string TestPassword = "Windows-Smoke-Test!";
    private const uint EditStyles = 0x50010080; // WS_CHILD | WS_VISIBLE | WS_TABSTOP | ES_AUTOHSCROLL
    private const uint Visible = 0x10000000;
    private const uint PasswordStyle = 0x20;

    [STAThread]
    private static int Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        try
        {
            return args.FirstOrDefault() switch
            {
                "--screenshots" => Screenshots(args[1]),
                "--save-flow" => SaveFlow(args[1], args[2]),
                "--official-client" => OfficialClient(args[1], args[2], args[3]),
                _ => Fixtures(),
            };
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    private static int Fixtures()
    {
        using (var form = new Form { Text = "KakaoTalk" })
        {
            form.Show();
            int pid = Environment.ProcessId;
            nint account = AddEdit(form.Handle, y: 20, password: false);
            nint password = AddEdit(form.Handle, y: 55, password: true);
            using var process = Process.GetCurrentProcess();
            var candidate = KakaoAutofill.FindLoginField(form.Handle, pid, process.StartTime);
            Require(candidate?.NativeHandle == password, "The window matcher did not pick the password field over the account field.");
            Require(Native.TextLength(password) == 0, "The new password field is not empty.");
            char[] dummy = [.. TestPassword, '\0'];
            Require(candidate!.Set(dummy), "Could not write the masked field.");
            Require(Native.TextLength(account) == 0, "The account field changed.");
            Require(Native.TextLength(password) == TestPassword.Length, "The masked field did not receive the full value.");
            _ = AddEdit(form.Handle, y: 90, password: true);
            Require(KakaoAutofill.FindLoginField(form.Handle, pid, process.StartTime) is null, "An ambiguous password form was accepted.");
        }
        Console.WriteLine("Login matching, account-field isolation, setter, and ambiguity checks passed.");

        // A client that keeps its edit hidden until the field area is clicked, like the official login view.
        using (var form = new Form { Text = "Reveal fixture", ClientSize = new Size(300, 120) })
        {
            form.Show();
            nint hidden = AddEdit(form.Handle, y: 40, password: true, visible: false);
            bool clicked = false;
            form.MouseDown += (_, args) =>
            {
                clicked = true;
                if (args.Button == MouseButtons.Left && args.Y is >= 40 and < 66)
                {
                    ShowWindow(hidden, 5);
                    SetFocus(hidden);
                }
            };
            var reveal = Task.Run(() => Native.Reveal(hidden));
            var clock = Stopwatch.StartNew();
            while (!reveal.IsCompleted && clock.ElapsedMilliseconds < 3000) Application.DoEvents();
            Require(reveal.IsCompleted && reveal.Result, $"The posted click did not reveal the hidden edit (click seen: {clicked}).");
            Require(Native.IsVisible(hidden), "The edit is still hidden.");
        }
        Console.WriteLine("Posted-click reveal of a hidden password edit passed.");
        return 0;
    }

    private static int Screenshots(string folder)
    {
        Directory.CreateDirectory(folder);
        foreach (bool korean in new[] { false, true })
        {
            foreach (bool saved in new[] { false, true })
            {
                Strings.Korean = korean;
                using var form = new SettingsForm { StartPosition = FormStartPosition.Manual, Location = new Point(60, 60), TopMost = true };
                form.PasswordSaved = saved;
                form.StartAtSignIn.Checked = true;
                form.Show();
                form.Activate();
                Pump(700);
                string name = $"settings-{(korean ? "ko" : "en")}-{(saved ? "saved" : "new")}";
                Capture(form.Handle, Path.Combine(folder, name + ".png"));
                if (!saved)
                {
                    form.Password.Text = "abcdefgh";
                    Pump(300);
                    Capture(form.Handle, Path.Combine(folder, name + "-typed.png"));
                }
            }
        }
        Strings.Korean = false;
        Console.WriteLine($"Settings screenshots saved to {folder}.");
        return 0;
    }

    private static int SaveFlow(string app, string folder)
    {
        var vault = new PasswordVault();
        Require(!vault.Exists, "Run the save flow under a Windows user without a saved password.");
        Directory.CreateDirectory(folder);
        string installed = Startup.InstallPath;
        using var helper = Process.Start(new ProcessStartInfo(Path.GetFullPath(app)) { WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(app)) })!;
        try
        {
            nint window = WaitFor(() => TopWindow(helper.Id, Strings.AppName), 20000, "Settings did not open on first launch.");
            Pump(500);
            Capture(window, Path.Combine(folder, "app-first-launch.png"));
            AutomationElement root = AutomationElement.FromHandle(window);
            var edit = root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit));
            Require(edit is not null, "The password box is missing.");
            nint editHandle = (nint)edit!.Current.NativeWindowHandle;
            SendMessage(editHandle, 0x000C, 0, TestPassword);
            var save = root.FindFirst(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                new PropertyCondition(AutomationElement.NameProperty, "Save")));
            Require(save is not null && save.Current.IsEnabled, "The Save button is missing or disabled after typing.");
            var clock = Stopwatch.StartNew();
            ((InvokePattern)save!.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
            WaitFor(() => IsWindowVisible(window) ? 0 : 1, 5000, "Settings stayed open after Save.");
            Console.WriteLine($"Settings closed {clock.ElapsedMilliseconds} ms after Save.");

            Require(vault.Exists, "Save did not store the password.");
            char[] stored = vault.Read();
            try
            {
                Require(new string(stored, 0, stored.Length - 1) == TestPassword, "The stored password differs.");
            }
            finally
            {
                Array.Clear(stored);
            }
            // Sign-in start is registered after the window closes, once the app has been copied.
            string expected = $"\"{installed}\" --background";
            string? command = null;
            WaitFor(() =>
            {
                using var run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
                command = run?.GetValue("TalkPasswordFill") as string;
                return command == expected ? 1 : 0;
            }, 20000, "Sign-in start was not registered.");
            Console.WriteLine($"Sign-in start registered {clock.ElapsedMilliseconds} ms after Save.");
            Require(File.Exists(installed), "The app was not copied to the per-user programs folder.");

            // Opening the app again shows the running copy's settings, now in the saved state.
            using (var again = Process.Start(new ProcessStartInfo(Path.GetFullPath(app)))!)
            {
                Require(again.WaitForExit(10000) && again.ExitCode == 0, "The second launch did not hand off and exit.");
            }
            WaitFor(() => IsWindowVisible(window) ? 1 : 0, 5000, "The second launch did not reopen settings.");
            Pump(500);
            Capture(window, Path.Combine(folder, "app-reopened.png"));
            Console.WriteLine("Save stores the password, closes settings, installs the app, and enables sign-in start. Reopen passed.");
            return 0;
        }
        finally
        {
            if (!helper.HasExited) helper.Kill();
            helper.WaitForExit(5000);
            if (vault.Exists) vault.Delete();
            using (var run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true))
            {
                run?.DeleteValue("TalkPasswordFill", throwOnMissingValue: false);
            }
            try
            {
                Directory.Delete(Path.GetDirectoryName(installed)!, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    private static int OfficialClient(string kakao, string app, string folder)
    {
        Directory.CreateDirectory(folder);
        var vault = new PasswordVault();
        Require(!vault.Exists, "Run the official-client check under a Windows user without a saved password.");
        vault.Save(TestPassword);
        Process? helper = null;
        try
        {
            helper = Process.Start(new ProcessStartInfo(Path.GetFullPath(app), "--background"))!;
            Thread.Sleep(2000);
            Require(!helper.HasExited, "The helper exited in the background.");
            var delays = new List<long>();
            foreach (string round in new[] { "cold", "warm" })
            {
                using var client = Process.Start(new ProcessStartInfo(kakao) { WorkingDirectory = Path.GetDirectoryName(kakao) })!;
                var clock = Stopwatch.StartNew();
                long? appeared = null;
                long? filled = null;
                nint field = 0;
                nint window = 0;
                while (clock.ElapsedMilliseconds < 45000 && filled is null)
                {
                    foreach (Process process in Process.GetProcessesByName("KakaoTalk"))
                    {
                        using (process)
                        {
                            foreach (nint candidate in Native.VisibleWindows(process.Id))
                            {
                                if (KakaoAutofill.FindLoginField(candidate, process.Id, process.StartTime) is not { NativeHandle: not 0 } login) continue;
                                appeared ??= clock.ElapsedMilliseconds;
                                field = login.NativeHandle;
                                window = candidate;
                                if (Native.TextLength(field) == TestPassword.Length) filled = clock.ElapsedMilliseconds;
                            }
                        }
                    }
                    Thread.Sleep(5);
                }
                Require(appeared is not null, $"{round}: the KakaoTalk login window did not appear.");
                Require(filled is not null, $"{round}: the helper did not fill the login window within 45 s.");
                bool revealedAtFill = Native.IsVisible(field);
                Thread.Sleep(500);
                bool revealed = Native.IsVisible(field);
                Capture(window, Path.Combine(folder, $"kakao-{round}.png"));
                long delay = filled!.Value - appeared!.Value;
                delays.Add(delay);
                Console.WriteLine($"{round}: login field visible at {appeared} ms, filled at {filled} ms (delay {delay} ms); " +
                    $"edit shown at fill {revealedAtFill}, after 500 ms {revealed}; length {Native.TextLength(field)}.");
                Require(Native.TextLength(field) == TestPassword.Length, $"{round}: KakaoTalk did not keep the password.");
                Require(revealed, $"{round}: the password edit stayed hidden behind KakaoTalk's placeholder.");

                foreach (Process process in Process.GetProcessesByName("KakaoTalk"))
                {
                    using (process)
                    {
                        process.Kill(entireProcessTree: true);
                        process.WaitForExit(5000);
                    }
                }
                Thread.Sleep(1500);
            }
            Require(delays[^1] < 500, $"The warm fill took {delays[^1]} ms after the login field appeared.");
            return 0;
        }
        finally
        {
            if (helper is { HasExited: false }) helper.Kill();
            helper?.Dispose();
            vault.Delete();
        }
    }

    private static nint TopWindow(int pid, string title)
    {
        foreach (nint window in Native.VisibleWindows(pid))
        {
            if (Native.WindowTitle(window) == title) return window;
        }
        return 0;
    }

    private static nint WaitFor(Func<nint> probe, int milliseconds, string failure)
    {
        var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < milliseconds)
        {
            nint result = probe();
            if (result != 0) return result;
            Thread.Sleep(20);
        }
        throw new InvalidOperationException(failure);
    }

    private static void Pump(int milliseconds)
    {
        var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < milliseconds)
        {
            Application.DoEvents();
            Thread.Sleep(10);
        }
    }

    private static void Capture(nint window, string path)
    {
        if (DwmGetWindowAttribute(window, 9, out WindowRect rect, Marshal.SizeOf<WindowRect>()) != 0 &&
            !GetWindowRect(window, out rect)) return;
        int width = rect.Right - rect.Left;
        int height = rect.Bottom - rect.Top;
        if (width is <= 0 or >= 4000 || height is <= 0 or >= 4000) return;
        using var picture = new Bitmap(width, height);
        using (var graphics = Graphics.FromImage(picture))
        {
            graphics.CopyFromScreen(rect.Left, rect.Top, 0, 0, picture.Size);
        }
        picture.Save(path, ImageFormat.Png);
    }

    private static nint AddEdit(nint parent, int y, bool password, bool visible = true)
    {
        uint style = (visible ? EditStyles : EditStyles & ~Visible) | (password ? PasswordStyle : 0);
        nint handle = CreateWindowEx(0, "Edit", "", style, 20, y, 220, 26, parent, 0, 0, 0);
        Require(handle != 0, "Could not create the fixture edit control.");
        return handle;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    [LibraryImport("user32.dll", EntryPoint = "CreateWindowExW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateWindowEx(uint extendedStyle, string className, string title, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint module, nint parameter);

    [DllImport("user32.dll", EntryPoint = "SendMessageW", CharSet = CharSet.Unicode)]
    private static extern nint SendMessage(nint window, uint message, nint wParam, string lParam);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint window, int command);

    [DllImport("user32.dll")]
    private static extern nint SetFocus(nint window);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint window, out WindowRect rect);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint window, int attribute, out WindowRect value, int size);

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowRect
    {
        internal int Left, Top, Right, Bottom;
    }
}
