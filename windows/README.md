# Windows

C# notification-area app for Windows 10 and 11 x64. It ships as one self-contained `TalkPasswordFill.exe`.

## Use

1. Open `TalkPasswordFill.exe`. Enter the KakaoTalk password and click **Save**. The window closes and the app stays in the notification area.
2. Open KakaoTalk. When the login window appears, the password is filled into its empty password field. Click **Log In** yourself.
3. Click the tray icon to open settings again. Right-click it for **Fill now**, **Pause**, **Delete saved password**, and **Quit**.

With **Launch at Windows sign-in** selected, Save copies the app to `%LOCALAPPDATA%\Programs\Talk Password Fill` and starts it from there at sign-in. Opening a newer version replaces a running older one.

The app reacts to KakaoTalk windows as they appear, through WinEvent hooks, and checks once a second as a fallback. The official client hides its password edit behind a painted placeholder. After filling it, the app posts a click on the field so the masked characters show, without moving the pointer.

The password is encrypted at rest with per-user DPAPI. The app is unsigned and may show a SmartScreen prompt.

## Build

With the .NET 10 SDK, from the repository root:

```powershell
dotnet publish windows/TalkPasswordFill.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true -p:DebugType=none -o dist/windows
```

The icon is `Assets/AppIcon.ico`. `Assets/Logo.png` is the logo in the settings window.

## Checks

[`.github/workflows/windows.yml`](../.github/workflows/windows.yml) runs `tests/windows` on a Windows runner:

- Login-field matching, and the hidden-edit reveal, against fixture windows.
- Screenshots of the settings window in English and Korean.
- Launch, background start, and reopening the running copy.
- Save closes the window, stores the password, installs the app, and enables sign-in start.
- Fill delay on the official KakaoTalk login window with a dummy password, cold and warm.
