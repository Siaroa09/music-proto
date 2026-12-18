using System.Reflection;
using System.Runtime.InteropServices;

namespace YTMusic.App;

/// <summary>
/// 앱 데이터 폴더 한 곳 (설정·로그인 쿠키·오류 기록): <c>%APPDATA%\MusicProto</c>.
/// <c>%LOCALAPPDATA%\MusicProto</c>는 설치 프로그램(Velopack)이 앱을 까는 자리라 쓰지 않는다:
/// 거기에 데이터가 먼저 있으면 설치 프로그램이 멈추고, 앱을 지우면 데이터도 같이 지워진다.
/// </summary>
public static class AppPaths
{
    public static readonly string Data =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MusicProto");
}

/// <summary>
/// 처리 못 한 오류를 파일(<see cref="FilePath"/>)에 남긴다. 메인 창이 뜨기 전에 죽으면 알림 상자로 알리고 끝낸다:
/// 예전에는 시작 중 오류도 조용히 삼켜서, 창 없이 프로세스만 남거나 아무 말 없이 꺼졌다.
/// </summary>
public static class CrashLog
{
    public static readonly string FilePath = Path.Combine(AppPaths.Data, "logs", "error.log");

    /// <summary>메인 창을 화면에 띄우기 전이면 true (이때 난 오류는 앱을 못 쓰게 만드니 알리고 끝낸다)</summary>
    public static bool Starting { get; set; } = true;

    private static readonly object Gate = new();

    public static string Version { get; } =
        Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? "?";

    public static void Write(string where, object? error)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                // 너무 커지면 뒤쪽 절반만 남긴다
                if (File.Exists(FilePath) && new FileInfo(FilePath).Length > 512 * 1024)
                {
                    var text = File.ReadAllText(FilePath);
                    File.WriteAllText(FilePath, text[(text.Length / 2)..]);
                }
                File.AppendAllText(FilePath,
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] Music Proto {Version} · {Environment.OSVersion.VersionString} · {RuntimeInformation.OSArchitecture}\n"
                    + $"{where}\n{error}\n\n");
            }
        }
        catch
        {
            // 기록을 못 해도 앱을 더 망가뜨리지 않는다
        }
    }

    /// <summary>앱을 쓸 수 없는 오류: 기록하고 알린 뒤 끝낸다.</summary>
    public static void Fatal(string where, Exception? error)
    {
        Write(where, error);
        var reason = error == null ? "알 수 없는 오류" : $"{error.GetType().Name}: {error.Message}";
        MessageBoxW(IntPtr.Zero,
            $"Music Proto를 여는 중에 문제가 생겨서 닫을게요.\n\n{reason}\n\n자세한 기록은 이 파일에 있어요:\n{FilePath}",
            "Music Proto", MbOk | MbIconError | MbSetForeground);
        Environment.Exit(1);
    }

    private const uint MbOk = 0x0, MbIconError = 0x10, MbSetForeground = 0x10000;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr owner, string text, string caption, uint type);
}
