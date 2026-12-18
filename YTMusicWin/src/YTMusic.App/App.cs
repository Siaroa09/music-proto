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
            System.Diagnostics.Debug.WriteLine($"처리 못 한 오류: {e.Exception}");
            e.Handled = true;
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Resources.MergedDictionaries.Add(new XamlControlsResources());
        _window = new MainWindow();
        _window.Activate();
    }

    public IXamlType GetXamlType(Type type) => _provider.GetXamlType(type);
    public IXamlType GetXamlType(string fullName) => _provider.GetXamlType(fullName);
    public XmlnsDefinition[] GetXmlnsDefinitions() => _provider.GetXmlnsDefinitions();
}
