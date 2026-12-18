using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.XamlTypeInfo;

namespace YTMusic.App;

/// XAML 파일이 없는 앱은 WinUI 기본 컨트롤의 형식 정보를 직접 넘겨줘야 컨트롤 모양(템플릿)이 붙는다.
public sealed partial class App : Application, IXamlMetadataProvider
{
    private readonly XamlControlsXamlMetaDataProvider _provider = new();

    /// 응답 언어 (예: "ko") — Windows 표시 언어를 따른다
    public static string Language { get; } =
        System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName is { Length: > 0 } code ? code : "ko";
    private MainWindow? _window;

    public App()
    {
        RequestedTheme = ApplicationTheme.Dark;
        UnhandledException += (_, e) =>
        {
            // 창이 뜨기 전 오류는 삼키면 창 없는 프로세스만 남는다 → 알리고 끝낸다
            if (CrashLog.Starting) CrashLog.Fatal($"창을 여는 중: {e.Message}", e.Exception);
            CrashLog.Write($"처리 못 한 오류: {e.Message}", e.Exception);
            e.Handled = true;
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            Resources.MergedDictionaries.Add(new XamlControlsResources());
            _window = new MainWindow();
            _window.Activate();
            // 첫 배치·그리기까지 끝난 뒤부터는 오류가 나도 창은 살아 있으니 기록만 한다
            _window.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => CrashLog.Starting = false);
        }
        catch (Exception error)
        {
            CrashLog.Fatal("창을 여는 중", error);
        }
    }

    public IXamlType GetXamlType(Type type) => _provider.GetXamlType(type);
    public IXamlType GetXamlType(string fullName) => _provider.GetXamlType(fullName);
    public XmlnsDefinition[] GetXmlnsDefinitions() => _provider.GetXmlnsDefinitions();
}
