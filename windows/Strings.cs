using System.Globalization;

namespace TalkPasswordFill;

internal enum FillStatus
{
    NoPassword,
    Paused,
    WaitingForApp,
    WaitingForLogin,
    Filled,
    AlreadyFilled,
    HasText,
    ClearFieldFirst,
    MultipleLogins,
    Rejected,
    Untrusted,
    VaultUnavailable,
    WindowUnavailable,
}

/// <summary>Short Korean or English strings, picked from the Windows display language.</summary>
internal static class Strings
{
    internal static bool Korean { get; set; } = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ko";

    private static string T(string ko, string en) => Korean ? ko : en;

    internal const string AppName = "Talk Password Fill";

    internal static string PasswordPlaceholder => T("카카오톡 비밀번호", "KakaoTalk password");
    internal static string SavedPlaceholder => T("저장됨 · 바꿀 때만 입력", "Saved · type to change");
    internal static string StartAtSignIn => T("Windows 시작 시 실행", "Launch at Windows sign-in");
    internal static string Save => T("저장", "Save");

    internal static string FillNow => T("지금 채우기", "Fill now");
    internal static string Pause => T("일시 정지", "Pause");
    internal static string Resume => T("다시 시작", "Resume");
    internal static string Settings => T("설정…", "Settings…");
    internal static string DeletePassword => T("저장된 비밀번호 삭제…", "Delete saved password…");
    internal static string Quit => T("종료", "Quit");

    internal static string SavedTitle => T("저장했어요", "Saved");
    internal static string SavedDetail => T("카카오톡 로그인 창이 열리면 바로 채워요.", "The KakaoTalk login window will be filled automatically.");
    internal static string ConfirmDelete => T("이 PC에 저장된 비밀번호를 삭제할까요?", "Delete the password saved on this PC?");
    internal static string SaveFailed => T("비밀번호를 저장하지 못했어요.", "Couldn't save the password.");
    internal static string StartupFailed => T("Windows 시작 설정을 바꾸지 못했어요.", "Couldn't change the Windows sign-in setting.");
    internal static string DeleteFailed => T("비밀번호를 삭제하지 못했어요.", "Couldn't delete the password.");
    internal static string StartFailed => T("Talk Password Fill을 시작하지 못했어요.", "Talk Password Fill couldn't start.");

    internal static string Status(FillStatus status) => status switch
    {
        FillStatus.NoPassword => T("비밀번호를 설정하세요", "Set your password"),
        FillStatus.Paused => T("일시 정지됨", "Paused"),
        FillStatus.WaitingForApp => T("카카오톡 대기 중", "Waiting for KakaoTalk"),
        FillStatus.WaitingForLogin => T("로그인 창 대기 중", "Waiting for the login window"),
        FillStatus.Filled or FillStatus.AlreadyFilled => T("비밀번호 입력됨", "Password filled"),
        FillStatus.HasText => T("비밀번호 칸에 이미 글자가 있어요", "The password field already has text"),
        FillStatus.ClearFieldFirst => T("비밀번호 칸을 비우고 '지금 채우기'", "Clear the field, then Fill now"),
        FillStatus.MultipleLogins => T("로그인 창이 여러 개 열려 있어요", "More than one login window is open"),
        FillStatus.Rejected => T("카카오톡이 입력을 받지 않았어요", "KakaoTalk didn't accept the password"),
        FillStatus.Untrusted => T("카카오톡 서명을 확인할 수 없어요", "Couldn't verify KakaoTalk's signature"),
        FillStatus.VaultUnavailable => T("저장된 비밀번호를 읽을 수 없어요", "Couldn't read the saved password"),
        _ => T("카카오톡 창을 확인할 수 없어요", "Couldn't inspect the KakaoTalk window"),
    };
}
