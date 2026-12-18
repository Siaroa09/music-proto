using System.Reflection;
using Velopack;
using Velopack.Sources;

namespace YTMusic.App;

/// <summary>
/// 자동 업데이트 (Velopack + GitHub 릴리스).
/// - GitHub Actions가 버전 태그 릴리스마다 Windows에서 빌드해 Velopack 묶음(Setup.exe, 전체·차이 패키지, releases.win.json)을 올린다.
/// - 앱은 켤 때 그 릴리스를 확인하고, 새 버전이 있으면 뒤에서 받아 둔다. 다음에 켤 때 적용된다(Program.Main의 VelopackApp).
///   바로 바꾸려면 "지금 다시 시작".
/// - Setup.exe로 설치한 앱만 업데이트한다. zip을 풀어 실행하거나 개발 중 실행이면 확인하지 않는다.
/// - GitHub에 보내는 것: 공개 릴리스 목록 요청뿐 (로그인·토큰 없음).
/// </summary>
public static class AppUpdates
{
    public const string RepoUrl = "https://github.com/Siaroa09/music-proto";

    private static UpdateManager? _manager;
    private static VelopackAsset? _pending;
    private static bool _checking;

    /// <summary>상태가 바뀌면 (UI 스레드에서 부른 경우 UI 스레드에서)</summary>
    public static event Action? Changed;

    /// <summary>설정 창에 보여 줄 한 줄</summary>
    public static string Status { get; private set; } = "";

    /// <summary>받아 두고 다시 시작을 기다리는 새 버전 (없으면 null)</summary>
    public static string? PendingVersion => _pending?.Version.ToString();

    public static bool IsInstalled => Manager()?.IsInstalled ?? false;

    /// <summary>지금 버전: 설치본이면 Velopack이 아는 버전, 아니면 빌드 버전</summary>
    public static string CurrentVersion
    {
        get
        {
            if (Manager() is { IsInstalled: true, CurrentVersion: { } version }) return version.ToString();
            var informational = typeof(AppUpdates).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            return informational?.Split('+')[0] ?? "개발용";
        }
    }

    private static UpdateManager? Manager()
    {
        try
        {
            // prerelease=true: 미리보기로 올린 릴리스도 받는다
            return _manager ??= new UpdateManager(new GithubSource(RepoUrl, null, true, null), null, null);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>새 버전을 확인하고, 있으면 받아 둔다. 손으로 누른 확인이면 "최신이에요"도 알린다.</summary>
    public static async Task CheckAsync(bool userInitiated)
    {
        if (_checking) return;
        _checking = true;
        try
        {
            var manager = Manager();
            if (manager is not { IsInstalled: true })
            {
                Status = "Setup.exe로 설치한 앱만 자동으로 업데이트해요. (지금은 zip을 풀었거나 개발 중 실행이에요)";
                return;
            }
            if (manager.UpdatePendingRestart is { } waiting)
            {
                _pending = waiting;
                Status = $"새 버전 {waiting.Version}을 받아 뒀어요. 다시 켜면 바뀌어요.";
                return;
            }
            if (userInitiated) Status = "확인하는 중…";
            Changed?.Invoke();
            var update = await manager.CheckForUpdatesAsync();
            if (update == null)
            {
                Status = userInitiated ? $"최신 버전이에요 ({CurrentVersion})." : "";
                return;
            }
            Status = $"새 버전 {update.TargetFullRelease.Version}을 받는 중…";
            Changed?.Invoke();
            await manager.DownloadUpdatesAsync(update, null, CancellationToken.None);
            _pending = update.TargetFullRelease;
            Status = $"새 버전 {update.TargetFullRelease.Version}을 받아 뒀어요. 다시 켜면 바뀌어요.";
        }
        catch (Exception error)
        {
            Status = $"업데이트를 확인하지 못했어요: {error.Message}";
            CrashLog.Write("업데이트 확인", error);
        }
        finally
        {
            _checking = false;
            Changed?.Invoke();
        }
    }

    /// <summary>받아 둔 새 버전으로 바로 다시 시작</summary>
    public static void RestartNow()
    {
        if (Manager() is not { } manager || _pending is not { } asset) return;
        AppSettings.Flush();
        manager.ApplyUpdatesAndRestart(asset);
    }
}
