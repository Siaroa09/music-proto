using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using YTMusic.Core;

namespace YTMusic.App;

/// 로그인 세션: 로그인 창과 숨은 재생 엔진이 함께 쓰는 WebView2 환경 하나와, 거기서 꺼낸 쿠키.
///
/// - 사용자 데이터 폴더(`%LOCALAPPDATA%\MusicProto\WebView2`)에 쿠키가 남아서 껐다 켜도 로그인이 유지된다.
/// - 자동 재생 제한을 끄는 옵션은 환경을 만들 때만 줄 수 있어서, 두 웹뷰가 같은 환경을 공유한다.
/// - User-Agent는 WebView2 기본값을 그대로 쓰고, API 요청(HttpClient)에도 같은 값을 넣는다.
public static class Session
{
    public static string UserDataFolder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MusicProto", "WebView2");

    private static Task<CoreWebView2Environment>? _environment;

    public static Task<CoreWebView2Environment> EnvironmentAsync()
    {
        return _environment ??= Create();

        static async Task<CoreWebView2Environment> Create()
        {
            Directory.CreateDirectory(UserDataFolder);
            var options = new CoreWebView2EnvironmentOptions
            {
                // 우리 버튼에서 시작한 재생이 "사용자 동작 필요"로 막히지 않게
                AdditionalBrowserArguments = "--autoplay-policy=no-user-gesture-required",
            };
            return await CoreWebView2Environment.CreateWithOptionsAsync(null, UserDataFolder, options);
        }
    }

    /// music.youtube.com에 보낼 쿠키로 자격 증명을 만든다 (HttpOnly 쿠키 포함). 로그인 전이면 null.
    public static async Task<Credentials?> ReadCredentialsAsync(CoreWebView2 core)
    {
        var cookies = await core.CookieManager.GetCookiesAsync("https://music.youtube.com");
        // ytmusicapi는 __Secure-3PAPISID를 읽는다. 값은 보통 SAPISID와 같다.
        var sapisid = cookies.FirstOrDefault(c => c.Name == "__Secure-3PAPISID")?.Value
            ?? cookies.FirstOrDefault(c => c.Name == "SAPISID")?.Value;
        if (string.IsNullOrEmpty(sapisid)) return null;
        var header = string.Join("; ", cookies.Select(c => $"{c.Name}={c.Value}"));
        return new Credentials(header, sapisid);
    }

    public static void SignOut(CoreWebView2 core) => core.CookieManager.DeleteAllCookies();
}

/// Google 로그인 창. 로그인을 마치고 music.youtube.com에 도착하면 쿠키를 읽고 닫힌다.
public sealed class LoginWindow : Window
{
    private const string LoginUrl =
        "https://accounts.google.com/ServiceLogin?service=youtube&passive=true"
        + "&continue=https%3A%2F%2Fwww.youtube.com%2Fsignin%3Faction_handle_signin%3Dtrue%26app%3Ddesktop"
        + "%26next%3Dhttps%253A%252F%252Fmusic.youtube.com%252F";

    private readonly WebView2 _web = new();
    private readonly TaskCompletionSource<Credentials?> _result = new();

    public Task<Credentials?> Result => _result.Task;

    public LoginWindow()
    {
        MainWindow.TrySetIcon(AppWindow);
        Title = "Google 계정으로 로그인";
        AppWindow.Resize(new Windows.Graphics.SizeInt32(520, 720));
        Content = new Grid { Children = { _web } };
        Closed += (_, _) => _result.TrySetResult(null);
        _ = StartAsync();
    }

    private async Task StartAsync()
    {
        try
        {
            await _web.EnsureCoreWebView2Async(await Session.EnvironmentAsync());
            var core = _web.CoreWebView2;
            // 로그인 중 뜨는 새 창(도움말 등)은 같은 창에서 연다
            core.NewWindowRequested += (_, e) => { e.Handled = true; core.Navigate(e.Uri); };
            core.NavigationCompleted += async (_, _) =>
            {
                if (!Uri.TryCreate(core.Source, UriKind.Absolute, out var url) || url.Host != "music.youtube.com") return;
                var credentials = await Session.ReadCredentialsAsync(core);
                if (credentials == null) return;
                _result.TrySetResult(credentials);
                Close();
            };
            core.Navigate(LoginUrl);
        }
        catch (Exception error)
        {
            Content = new TextBlock { Text = $"로그인 창을 열지 못했어요: {error.Message}", Margin = new Thickness(24), TextWrapping = TextWrapping.Wrap };
        }
    }
}
