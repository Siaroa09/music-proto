using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using YTMusic.Core;

namespace YTMusic.App;

/// <summary>
/// 설정 창이 메인 창에 묻고 부탁하는 것들. 로그인 상태와 계정 정보는 메인 창이 갖고 있어서,
/// 설정 창은 그때그때 물어보고, 바뀌면 <see cref="AccountChanged"/>로 다시 그린다.
/// </summary>
public sealed class SettingsHost
{
    public required Func<bool> IsSignedIn { get; init; }
    public required Func<AccountInfo?> Account { get; init; }
    public required Action SignIn { get; init; }
    /// <summary>설정 창이 확인 창을 먼저 띄우고, "로그아웃"을 눌렀을 때만 부른다</summary>
    public required Action SignOut { get; init; }
    /// <summary>로그인·로그아웃하거나 계정 정보(이름·사진)를 받아 오면 메인 창이 <see cref="RaiseAccountChanged"/>로 알린다</summary>
    public event Action? AccountChanged;
    public void RaiseAccountChanged() => AccountChanged?.Invoke();
}

/// <summary>
/// 설정 창 (Ctrl+,). Mac 버전 SettingsView.swift를 Windows 11 설정 앱 모양으로 옮긴 것:
/// 위쪽 탭 네 개(일반 · 소리 · 가사 · 집중 모드) + 둥근 카드 묶음(왼쪽 이름, 오른쪽 컨트롤, 아래 설명).
/// 여기 있는 항목은 모두 실제 동작에 연결돼 있고, 바꾸면 바로 반영된다.
/// Mac 일반 탭의 노치 플레이어·메뉴 막대 플레이어, 소리 탭의 이퀄라이저·필터는 Windows판에 없어서 뺐다.
/// </summary>
public sealed partial class SettingsWindow : Window
{
    private static SettingsWindow? _instance;

    /// <summary>탭 키(AppSettings.SettingsTab에 저장, Mac과 같은 값) · 이름 · Segoe 아이콘</summary>
    private static readonly (string Key, string Title, string Glyph)[] TabList =
    [
        ("general", "일반", "\uE713"),
        ("sound", "소리", "\uE767"),
        ("lyrics", "가사", "\uE8BD"),
        ("focus", "집중 모드", "\uE740"),
    ];

    /// <summary>전체화면에서 위쪽 막대를 숨기기까지 (초, 0이면 숨기지 않기) — Mac Picker와 같은 네 가지</summary>
    private static readonly (double Seconds, string Title)[] AutoHideChoices =
    [
        (2.5, "2.5초 뒤"),
        (5, "5초 뒤"),
        (10, "10초 뒤"),
        (0, "숨기지 않기"),
    ];

    private const double CardRadius = 8;
    private const int WidthDips = 640;
    private const int HeightDips = 560;

    private readonly PlayerController _player;
    private readonly SettingsHost _host;
    /// <summary>AppSettings.Changed는 바꾼 쪽 스레드에서 불리므로, UI 스레드로 넘길 때 쓴다 (창 속성은 다른 스레드에서 읽지 않는다)</summary>
    private readonly DispatcherQueue _dispatcher;
    private readonly Grid _root;
    private readonly ScrollViewer _scroller = new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollMode = ScrollMode.Disabled,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
    };
    private readonly Dictionary<string, TabParts> _tabs = [];
    private readonly Dictionary<string, UIElement> _pages = [];
    private string _tab = "general";
    /// <summary>설정 값을 컨트롤에 넣는 중 (ToggleSwitch.Toggled·Slider.ValueChanged는 코드로 바꿔도 불려서, 그때는 다시 저장하지 않는다)</summary>
    private bool _syncing;
    private bool _closed;
    /// <summary>ContentDialog는 한 번에 하나만 열 수 있다</summary>
    private bool _dialogOpen;

    // 일반
    private readonly StackPanel _account = new();

    // 소리
    private readonly Slider _rate = NewSlider(0.5, 2, 0.05, 0.25);
    private readonly TextBlock _rateText = ValueText(44);
    private readonly Button _rateReset = new() { Content = "1×로" };
    private readonly ToggleSwitch _pitch = NewSwitch("음높이 유지");

    // 가사
    private readonly ToggleSwitch _lrclib = NewSwitch("LRCLIB에서 시간 가사 찾기");
    private readonly ToggleSwitch _genie = NewSwitch("LRCLIB에 없으면 지니에서 찾기");
    private readonly TextBlock _genieLabel = Label("LRCLIB에 없으면 지니에서 찾기");
    private readonly TextBlock _timedNote = Footnote("");
    private readonly ToggleSwitch _interludes = NewSwitch("간주 표시");
    private readonly Slider _offset = NewSlider(-AppSettings.LyricsOffsetLimit, AppSettings.LyricsOffsetLimit, 0.1, 0.5);
    private readonly TextBlock _offsetText = ValueText(110);
    private readonly Button _offsetReset = new() { Content = "0초로 되돌리기" };

    // 집중 모드
    private readonly ToggleSwitch _focusLyrics = NewSwitch("가사 보이기");
    private readonly ComboBox _autoHide = new() { MinWidth = 140 };

    /// <summary>설정 창을 연다. 이미 열려 있으면 앞으로 가져오고, <paramref name="tab"/>을 주면 그 탭으로 바꾼다.</summary>
    /// <param name="tab">"general" · "sound" · "lyrics" · "focus" (null이면 마지막으로 본 탭)</param>
    public static void Show(PlayerController player, SettingsHost host, string? tab = null)
    {
        if (_instance == null)
        {
            _instance = new SettingsWindow(player, host, tab);
        }
        else if (tab != null)
        {
            _instance.Select(tab);
        }
        _instance.Activate();
    }

    /// <summary>메인 창이 닫힐 때 부른다. (WinUI 앱은 마지막 창이 닫혀야 끝나서, 설정 창만 남으면 앱이 계속 돈다)</summary>
    public static void CloseIfOpen() => _instance?.Close();

    private SettingsWindow(PlayerController player, SettingsHost host, string? tab)
    {
        _player = player;
        _host = host;
        _dispatcher = DispatcherQueue;
        MainWindow.TrySetIcon(AppWindow);
        Title = "설정";
        ExtendsContentIntoTitleBar = true;

        // 제목 막대: 끌어서 옮기는 영역. 탭 버튼은 이 안에 두면 눌리지 않아서 아래 줄에 둔다.
        var titleBar = new Grid { Height = 32, Background = Theme.Transparent };
        titleBar.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(16, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                Ui.Icon("\uE713", 12, Theme.TextSecondary),
                Ui.Text("설정", 12, FontWeights.Normal, Theme.TextSecondary),
            },
        });

        var tabRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 2, 0, 10),
        };
        foreach (var (key, title, glyph) in TabList)
        {
            var parts = TabButton(key, title, glyph);
            _tabs[key] = parts;
            tabRow.Children.Add(parts.Button);
        }

        _pages["general"] = BuildGeneral();
        _pages["sound"] = BuildSound();
        _pages["lyrics"] = BuildLyrics();
        _pages["focus"] = BuildFocus();
        var pageHost = new Grid { MaxWidth = 640, Padding = new Thickness(24, 20, 24, 28) };
        foreach (var page in _pages.Values) pageHost.Children.Add(page);
        _scroller.Content = pageHost;

        _root = new Grid
        {
            Background = Theme.Panel,
            RequestedTheme = ElementTheme.Dark,
            RowDefinitions =
            {
                new RowDefinition { Height = new GridLength(32) },
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
            },
        };
        _root.Children.Add(titleBar);
        Grid.SetRow(tabRow, 1);
        _root.Children.Add(tabRow);
        var divider = new Border { Height = 1, Background = Theme.Divider };
        Grid.SetRow(divider, 2);
        _root.Children.Add(divider);
        Grid.SetRow(_scroller, 3);
        _root.Children.Add(_scroller);

        Content = _root;
        SetTitleBar(titleBar);
        var bar = AppWindow.TitleBar;
        bar.ButtonBackgroundColor = Colors.Transparent;
        bar.ButtonInactiveBackgroundColor = Colors.Transparent;
        bar.ButtonForegroundColor = Colors.White;
        bar.ButtonHoverBackgroundColor = ColorHelper.FromArgb(40, 255, 255, 255);
        PlaceWindow();

        // Esc로 닫기. 확인 창이나 콤보 상자 목록이 열려 있으면 그쪽이 먼저 닫히게 둔다.
        var escape = new KeyboardAccelerator { Key = Windows.System.VirtualKey.Escape, ScopeOwner = null };
        escape.Invoked += (_, e) =>
        {
            if (_dialogOpen || _autoHide.IsDropDownOpen || _presetBox.IsDropDownOpen) return;
            e.Handled = true;
            Close();
        };
        _root.KeyboardAccelerators.Add(escape);
        // 처음 열 때 아무것도 포커스를 받지 않으면 키 입력(Esc)이 창 안으로 들어오지 않아서, 지금 탭 버튼에 둔다
        _root.Loaded += (_, _) =>
        {
            if (_root.XamlRoot != null && FocusManager.GetFocusedElement(_root.XamlRoot) == null)
            {
                _tabs[_tab].Button.Focus(FocusState.Programmatic);
            }
        };

        AppSettings.Changed += OnSettingChanged;
        _host.AccountChanged += OnAccountChanged;
        _player.Changed += OnPlayerChangedForAudio;
        Closed += (_, _) =>
        {
            _closed = true;
            AppSettings.Changed -= OnSettingChanged;
            _host.AccountChanged -= OnAccountChanged;
            _player.Changed -= OnPlayerChangedForAudio;
            if (_instance == this) _instance = null;
        };

        RenderAccount();
        RefreshAll();
        Select(tab ?? AppSettings.SettingsTab);
    }

    /// <summary>
    /// 창 크기와 자리. AppWindow.Resize는 물리 픽셀이라 640×560을 그대로 주면 배율 150% 화면에서 너무 작아서,
    /// 창이 있는 모니터의 DPI로 키운 뒤 그 화면 가운데에 둔다. 최소화·최대화 단추는 설정 창에 필요 없어서 끈다.
    /// </summary>
    private void PlaceWindow()
    {
        var dpi = GetDpiForWindow(Win32Interop.GetWindowFromWindowId(AppWindow.Id));
        var scale = dpi >= 96 ? dpi / 96.0 : 1;
        var width = (int)Math.Round(WidthDips * scale);
        var height = (int)Math.Round(HeightDips * scale);
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsMinimizable = false;
            presenter.IsMaximizable = false;
            presenter.PreferredMinimumWidth = (int)Math.Round(520 * scale);
            presenter.PreferredMinimumHeight = (int)Math.Round(400 * scale);
        }
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        width = Math.Min(width, area.Width);
        height = Math.Min(height, area.Height);
        AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(
            area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height));
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    // MARK: 탭

    private sealed record TabParts(Button Button, IconElement Icon, TextBlock Label);

    private TabParts TabButton(string key, string title, string glyph)
    {
        // 소리·가사 아이콘은 글꼴에 없을 수 있어 앱이 직접 그린 것으로 (Icons)
        IconElement icon = key switch
        {
            "sound" => Icons.Get(Icons.Names.Equalizer, 18, Theme.TextSecondary),
            "lyrics" => Icons.Get(Icons.Names.Lyrics, 18, Theme.TextSecondary),
            _ => Ui.Icon(glyph, 18, Theme.TextSecondary),
        };
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        var label = Ui.Text(title, 12, FontWeights.Medium, Theme.TextSecondary);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        var button = new Button
        {
            Content = new StackPanel { Spacing = 4, Children = { icon, label } },
            MinWidth = 76,
            Padding = new Thickness(12, 8, 12, 6),
            CornerRadius = new CornerRadius(CardRadius),
            Background = Theme.Transparent,
            BorderThickness = new Thickness(0),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, title);
        button.Click += (_, _) => Select(key);
        return new TabParts(button, icon, label);
    }

    /// <summary>탭을 바꾸고 마지막 탭으로 기억한다 (모르는 키면 일반)</summary>
    private void Select(string tab)
    {
        if (!_pages.ContainsKey(tab)) tab = "general";
        _tab = tab;
        foreach (var (key, page) in _pages)
        {
            page.Visibility = key == tab ? Visibility.Visible : Visibility.Collapsed;
        }
        foreach (var (key, parts) in _tabs)
        {
            var selected = key == tab;
            parts.Button.Background = selected ? Theme.Fill : Theme.Transparent;
            parts.Icon.Foreground = selected ? Theme.Accent : Theme.TextSecondary;
            parts.Label.Foreground = selected ? Theme.TextPrimary : Theme.TextSecondary;
        }
        _scroller.ChangeView(null, 0, null, true);
        if (AppSettings.SettingsTab != tab) AppSettings.SettingsTab = tab;
    }

    // MARK: 일반

    private StackPanel BuildGeneral()
    {
        // 계정 카드는 로그인 상태에 따라 RenderAccount가 통째로 다시 그린다
        var card = new Border { Background = Theme.Raised, CornerRadius = new CornerRadius(CardRadius), Child = _account };
        var page = Page();
        page.Children.Add(BuildShell());
        page.Children.Add(Section("계정", card, null));
        page.Children.Add(BuildVersion());
        return page;
    }

    // MARK: 버전 · 자동 업데이트

    private readonly TextBlock _updateStatus = Footnote("");

    private UIElement BuildVersion()
    {
        var check = new Button { Content = "업데이트 확인" };
        check.Click += (_, _) => _ = AppUpdates.CheckAsync(userInitiated: true);
        var restart = new Button { Content = "지금 다시 시작", Visibility = Visibility.Collapsed };
        restart.Click += (_, _) => AppUpdates.RestartNow();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { restart, check } };
        void Refresh()
        {
            _updateStatus.Text = AppUpdates.Status.Length > 0 ? AppUpdates.Status : "켤 때마다 GitHub 릴리스에서 새 버전을 확인하고, 있으면 받아 뒀다가 다음에 켤 때 바꿔요.";
            restart.Visibility = AppUpdates.PendingVersion != null ? Visibility.Visible : Visibility.Collapsed;
        }
        void OnChanged()
        {
            if (_closed) return;
            if (_dispatcher.HasThreadAccess) Refresh(); else _dispatcher.TryEnqueue(Refresh);
        }
        AppUpdates.Changed += OnChanged;
        Closed += (_, _) => AppUpdates.Changed -= OnChanged;
        Refresh();
        return Section("버전", Card(Row(Label($"Music Proto {AppUpdates.CurrentVersion}"), buttons)), _updateStatus);
    }

    // MARK: 작업 표시줄 · 트레이 (Mac의 노치 플레이어 · 메뉴 막대 플레이어 대신)

    private readonly ToggleSwitch _taskbarPlayer = NewSwitch("작업 표시줄 플레이어");
    private readonly ToggleSwitch _trayIcon = NewSwitch("알림 영역 아이콘");
    /// 위젯을 앱이 끄지 못했을 때만 보이는 안내 줄
    private readonly Grid _widgetsNotice = new() { Visibility = Visibility.Collapsed };

    private UIElement BuildShell()
    {
        _taskbarPlayer.Toggled += (_, _) =>
        {
            if (!_syncing && _taskbarPlayer.IsOn != AppSettings.TaskbarPlayer) AppSettings.TaskbarPlayer = _taskbarPlayer.IsOn;
        };
        _taskbarPlayer.IsEnabled = TaskbarPlayer.IsSupported;
        _trayIcon.Toggled += (_, _) =>
        {
            if (!_syncing && _trayIcon.IsOn != AppSettings.TrayIcon) AppSettings.TrayIcon = _trayIcon.IsOn;
        };
        // Windows가 위젯 끄기를 막았을 때: 직접 끄는 곳을 열어 준다
        var openTaskbarSettings = new HyperlinkButton { Content = "작업 표시줄 설정 열기" };
        openTaskbarSettings.Click += (_, _) => _ = Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:taskbar"));
        _widgetsNotice.Children.Clear();
        var noticeRow = Row(Label("위젯(날씨)을 끄지 못했어요. 작업 표시줄 설정에서 위젯을 끄면 플레이어가 왼쪽 끝으로 가요."), openTaskbarSettings);
        _widgetsNotice.Children.Add(noticeRow);
        var playerLabel = TaskbarPlayer.IsSupported ? "작업 표시줄 플레이어" : "작업 표시줄 플레이어 (Windows 11 전용)";
        return Section("작업 표시줄", Card(
                Row(Label(playerLabel), _taskbarPlayer),
                _widgetsNotice,
                Row(Label("알림 영역(트레이) 아이콘"), _trayIcon)),
            Footnote(TaskbarPlayer.IsSupported
                ? "작업 표시줄 플레이어는 곡이 있을 때 작업 표시줄에 붙어서 지금 곡과 이전·재생·다음을 보여 줘요. 누르면 앱이 열려요. "
                  + "작업 표시줄이 가운데 정렬이면 왼쪽 끝에, 왼쪽 정렬이면 오른쪽 끝(시계 옆)에 놓여요. 가운데 정렬일 때 왼쪽 끝의 위젯(날씨)은 처음 한 번 꺼요(플레이어를 끄면 다시 켜요). "
                  + "트레이 아이콘을 누르면 작은 플레이어가, 오른쪽 클릭하면 메뉴가 나와요."
                : "작업 표시줄 플레이어는 Windows 11 작업 표시줄에서만 써요. 트레이 아이콘을 누르면 작은 플레이어가, 오른쪽 클릭하면 메뉴가 나와요."));
    }

    private void RefreshShell()
    {
        var playerOn = AppSettings.TaskbarPlayer && TaskbarPlayer.IsSupported;
        if (_taskbarPlayer.IsOn != playerOn) _taskbarPlayer.IsOn = playerOn;
        _widgetsNotice.Visibility = playerOn && AppSettings.TaskbarWidgets == "blocked" ? Visibility.Visible : Visibility.Collapsed;
        if (_trayIcon.IsOn != AppSettings.TrayIcon) _trayIcon.IsOn = AppSettings.TrayIcon;
    }

    private void RenderAccount()
    {
        _account.Children.Clear();
        if (_host.IsSignedIn())
        {
            var account = _host.Account();
            var row = new Grid
            {
                Padding = new Thickness(16, 12, 16, 12),
                ColumnSpacing = 12,
                ColumnDefinitions =
                {
                    new ColumnDefinition { Width = GridLength.Auto },
                    new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                    new ColumnDefinition { Width = GridLength.Auto },
                },
            };
            row.Children.Add(Avatar(account));

            // 계정 정보를 아직 못 받았으면 Mac처럼 "YouTube Music / 로그인돼 있어요"
            var names = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            names.Children.Add(Ui.Text(account?.Name ?? "YouTube Music", 14, FontWeights.SemiBold));
            names.Children.Add(Ui.Text(account?.Handle ?? "로그인돼 있어요", 12, FontWeights.Normal, Theme.TextSecondary));
            Grid.SetColumn(names, 1);
            row.Children.Add(names);

            var manage = new Button { Content = "Google 계정 관리" };
            manage.Click += (_, _) => _ = Windows.System.Launcher.LaunchUriAsync(new Uri("https://myaccount.google.com/"));
            var signOut = new Button { Content = "로그아웃…" };
            signOut.Click += (_, _) => ConfirmSignOut();
            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { manage, signOut },
            };
            Grid.SetColumn(buttons, 2);
            row.Children.Add(buttons);
            _account.Children.Add(row);
        }
        else
        {
            var title = new StackPanel { Spacing = 2 };
            title.Children.Add(Label("YouTube Music"));
            title.Children.Add(Ui.Text("로그인하지 않았어요", 12, FontWeights.Normal, Theme.TextSecondary));
            var signIn = new Button { Content = "로그인…" };
            signIn.Click += (_, _) => _host.SignIn();
            _account.Children.Add(Row(title, signIn));
        }
    }

    /// <summary>프로필 사진 (지름 40). 사진이 없으면 이름 첫 글자, 이름도 없으면 사람 아이콘.</summary>
    private static Border Avatar(AccountInfo? account)
    {
        var avatar = Ui.Art(account?.PhotoUrl, 40, 40, 0, circle: true);
        avatar.VerticalAlignment = VerticalAlignment.Center;
        if (account?.PhotoUrl == null)
        {
            avatar.Background = Theme.Fill;
            FrameworkElement mark = account?.Name is { Length: > 0 } name
                ? Ui.Text(char.IsSurrogate(name[0]) && name.Length > 1 ? name[..2] : name[..1].ToUpperInvariant(), 16, FontWeights.SemiBold)
                : Ui.Icon(Glyph.Account, 18, Theme.TextSecondary);
            mark.HorizontalAlignment = HorizontalAlignment.Center;
            mark.VerticalAlignment = VerticalAlignment.Center;
            avatar.Child = mark;
        }
        return avatar;
    }

    /// <summary>로그아웃 확인 창. ContentDialog는 창마다 XamlRoot를 직접 줘야 하고(Window.Current가 없다), 한 번에 하나만 열 수 있다.</summary>
    private async void ConfirmSignOut()
    {
        if (_dialogOpen || _closed || _root.XamlRoot == null) return;
        _dialogOpen = true;
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = _root.XamlRoot,
                RequestedTheme = ElementTheme.Dark,
                Title = "로그아웃할까요?",
                Content = new TextBlock
                {
                    Text = "이 PC에 저장된 YouTube 로그인이 지워져요. 다시 쓰려면 Google 계정으로 다시 로그인해야 해요.",
                    TextWrapping = TextWrapping.Wrap,
                },
                PrimaryButtonText = "로그아웃",
                CloseButtonText = "취소",
                DefaultButton = ContentDialogButton.Close,
            };
            // 코드로 만든 ContentDialog는 요즘 모양(DefaultContentDialogStyle)을 직접 붙여야 한다
            if (Application.Current.Resources.TryGetValue("DefaultContentDialogStyle", out var style) && style is Style dialogStyle)
            {
                dialog.Style = dialogStyle;
            }
            if (await dialog.ShowAsync() == ContentDialogResult.Primary && !_closed) _host.SignOut();
        }
        catch (Exception error)
        {
            // 다른 확인 창이 이미 떠 있으면 ShowAsync가 예외를 던진다
            System.Diagnostics.Debug.WriteLine($"로그아웃 확인 창을 열지 못했어요: {error.Message}");
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    private void OnAccountChanged()
    {
        if (_closed) return;
        if (!_dispatcher.HasThreadAccess)
        {
            _dispatcher.TryEnqueue(OnAccountChanged);
            return;
        }
        RenderAccount();
    }

    // MARK: 소리

    private StackPanel BuildSound()
    {
        _rate.Width = 200;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_rate, "재생 속도");
        _rate.ValueChanged += (_, e) =>
        {
            var rate = RoundRate(e.NewValue);
            ShowRate(rate);
            if (_syncing || Math.Abs(rate - _player.PlaybackRate) < 0.001) return;
            _player.SetPlaybackRate(rate, _player.PreservesPitch);
        };
        // 두 번 누르면 1×로 (슬라이더가 누르기를 먼저 처리해도 받도록 handledEventsToo)
        _rate.AddHandler(UIElement.DoubleTappedEvent, new DoubleTappedEventHandler((_, _) => ResetRate()), true);
        ToolTipService.SetToolTip(_rate, "두 번 누르면 1×로 돌아가요");
        _rateReset.Click += (_, _) => ResetRate();
        _pitch.Toggled += (_, _) =>
        {
            if (_syncing || _pitch.IsOn == _player.PreservesPitch) return;
            _player.SetPlaybackRate(_player.PlaybackRate, _pitch.IsOn);
        };

        var rateControl = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Children = { _rate, _rateText, _rateReset },
        };
        var page = Page();
        page.Children.Add(BuildEqualizer());
        page.Children.Add(BuildFilters());
        page.Children.Add(BuildAudioStatus());
        page.Children.Add(Section("재생 속도", Card(
                Row(Label("재생 속도"), rateControl),
                Row(Label("음높이 유지"), _pitch)),
            Footnote("음높이 유지를 끄면 빠르게 할 때 목소리가 높아지고(나이트코어), 느리게 할 때 낮아져요.")));
        return page;
    }

    private void ResetRate()
    {
        if (Math.Abs(_player.PlaybackRate - 1) < 0.001) return;
        _player.SetPlaybackRate(1, _player.PreservesPitch);
    }

    /// <summary>0.05 단위로 (슬라이더 값은 1.2500000001처럼 끝이 남는다)</summary>
    private static double RoundRate(double value) => Math.Clamp(Math.Round(value * 20) / 20, 0.5, 2);

    private void ShowRate(double rate)
    {
        _rateText.Text = rate.ToString("0.##", CultureInfo.InvariantCulture) + "×";
        _rateReset.IsEnabled = Math.Abs(rate - 1) >= 0.001;
    }

    // MARK: 가사

    private StackPanel BuildLyrics()
    {
        _lrclib.Toggled += (_, _) =>
        {
            if (_syncing || _lrclib.IsOn == AppSettings.LyricsUseLRCLIB) return;
            AppSettings.LyricsUseLRCLIB = _lrclib.IsOn;
            _player.ReloadLyrics();
        };
        _genie.Toggled += (_, _) =>
        {
            if (_syncing || _genie.IsOn == AppSettings.LyricsUseGenie) return;
            AppSettings.LyricsUseGenie = _genie.IsOn;
            _player.ReloadLyrics();
        };
        _interludes.Toggled += (_, _) =>
        {
            if (_syncing || _interludes.IsOn == AppSettings.LyricsShowInterludes) return;
            AppSettings.LyricsShowInterludes = _interludes.IsOn;
        };

        _offset.Width = 200;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_offset, "가사 타이밍");
        _offset.ValueChanged += (_, e) =>
        {
            var offset = Math.Round(e.NewValue * 10) / 10;
            ShowOffset(offset);
            if (_syncing || Math.Abs(offset - AppSettings.LyricsOffset) < 0.01) return;
            AppSettings.LyricsOffset = offset;
        };
        _offsetReset.Click += (_, _) => AppSettings.LyricsOffset = 0;

        var offsetControl = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Children =
            {
                SliderEnd("빠르게"),
                _offset,
                SliderEnd("늦게"),
            },
        };
        var offsetValue = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Children = { _offsetText, _offsetReset },
        };

        var page = Page();
        page.Children.Add(Section("시간 가사", Card(
                Row(Label("LRCLIB에서 시간 가사 찾기"), _lrclib),
                Row(_genieLabel, _genie)),
            _timedNote));
        page.Children.Add(Section(null, Card(
                Row(Label("간주 표시"), _interludes)),
            Footnote("전주와 간주 자리에 점 세 개를 두고, 다음 줄까지 하나씩 차오르게 해요.")));
        page.Children.Add(Section("타이밍", Card(
                Row(Label("가사 타이밍"), offsetControl),
                Row(Label("지금 값"), offsetValue)),
            Footnote("가사가 노래보다 먼저 넘어가면 ‘늦게’ 쪽으로, 늦게 넘어가면 ‘빠르게’ 쪽으로 옮기세요. 모든 곡에 똑같이 적용되고, 듣는 중에도 바로 반영돼요.")));
        return page;
    }

    /// <summary>Mac timedLyricsNote와 같은 문장: 켜 둔 곳에 무엇을 보내는지</summary>
    private static string TimedLyricsNote(bool usesLRCLIB, bool usesGenie) => (usesLRCLIB, usesGenie) switch
    {
        (true, true) => "노래에 맞춰 넘어가는 가사를 lrclib.net에서 찾고, 없으면 지니(genie.co.kr)에서 찾아요. LRCLIB에는 지금 듣는 곡의 곡명·아티스트·앨범·길이를, 지니에는 곡명·아티스트만 보내요. 계정 정보는 보내지 않아요. 찾은 가사가 YouTube 가사와 다르면 쓰지 않아요.",
        (true, false) => "노래에 맞춰 넘어가는 가사를 lrclib.net에서 찾아요. 지금 듣는 곡의 곡명·아티스트·앨범·길이만 보내고, 계정 정보는 보내지 않아요. 찾은 가사가 YouTube 가사와 다르면 쓰지 않아요.",
        (false, true) => "노래에 맞춰 넘어가는 가사를 지니(genie.co.kr)에서 찾아요. 지금 듣는 곡의 곡명·아티스트만 보내고, 계정 정보는 보내지 않아요. 찾은 가사가 YouTube 가사와 다르면 쓰지 않아요.",
        (false, false) => "YouTube 가사만 보여 줘요. 노래에 맞춰 넘어가지 않고, 다른 곳에는 아무것도 보내지 않아요.",
    };

    private void ShowOffset(double offset)
    {
        var isZero = Math.Abs(offset) < 0.05;
        _offsetText.Text = OffsetText(offset);
        _offsetReset.IsEnabled = !isZero;
    }

    /// <summary>"0초" · "0.3초 늦게" · "0.5초 빠르게" (Mac과 같은 표기)</summary>
    private static string OffsetText(double offset)
    {
        if (Math.Abs(offset) < 0.05) return "0초";
        var amount = Math.Abs(offset).ToString("0.0", CultureInfo.InvariantCulture);
        return offset > 0 ? $"{amount}초 늦게" : $"{amount}초 빠르게";
    }

    // MARK: 집중 모드

    private StackPanel BuildFocus()
    {
        _focusLyrics.Toggled += (_, _) =>
        {
            if (_syncing || _focusLyrics.IsOn == AppSettings.FocusShowsLyrics) return;
            AppSettings.FocusShowsLyrics = _focusLyrics.IsOn;
        };
        foreach (var (_, title) in AutoHideChoices) _autoHide.Items.Add(title);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_autoHide, "전체화면에서 위쪽 막대 숨기기");
        _autoHide.SelectionChanged += (_, _) =>
        {
            if (_syncing || _autoHide.SelectedIndex < 0) return;
            var seconds = AutoHideChoices[_autoHide.SelectedIndex].Seconds;
            if (Math.Abs(seconds - AppSettings.FocusAutoHideDelay) > 0.001) AppSettings.FocusAutoHideDelay = seconds;
        };

        var page = Page();
        page.Children.Add(Section(null, Card(
                Row(Label("가사 보이기"), _focusLyrics)),
            Footnote("컨트롤 아래에 가사 세 줄을 보여 줘요. 가운데 줄이 지금 부르는 줄이에요. 집중 모드 창의 가사 버튼과 같은 설정이에요.")));
        page.Children.Add(Section(null, Card(
                Row(Label("전체화면에서 위쪽 막대 숨기기"), _autoHide)),
            Footnote("전체화면에서 포인터를 움직이지 않으면, 이 시간이 지난 뒤 위쪽 막대를 숨겨요.")));
        return page;
    }

    /// <summary>저장된 값과 같은 항목. 목록에 없는 값이면 가장 가까운 항목을 보여 주기만 하고 저장은 하지 않는다.</summary>
    private static int AutoHideIndex(double seconds)
    {
        if (seconds <= 0) return Array.FindIndex(AutoHideChoices, choice => choice.Seconds == 0);
        var best = 0;
        for (var i = 1; i < AutoHideChoices.Length; i++)
        {
            if (AutoHideChoices[i].Seconds <= 0) continue;
            if (Math.Abs(AutoHideChoices[i].Seconds - seconds) < Math.Abs(AutoHideChoices[best].Seconds - seconds)) best = i;
        }
        return best;
    }

    // MARK: 설정 값 → 컨트롤

    /// <summary>다른 곳(재생 막대 메뉴, 집중 모드 창 등)에서 설정을 바꿔도 이 창의 컨트롤이 따라간다</summary>
    private void OnSettingChanged(string key)
    {
        if (_closed) return;
        if (!_dispatcher.HasThreadAccess)
        {
            _dispatcher.TryEnqueue(() => OnSettingChanged(key));
            return;
        }
        // 볼륨은 끄는 동안 계속 바뀌고 이 창과 상관없다. 나머지는 키 이름에 기대지 않게 전부 다시 맞춘다(같으면 안 바꾼다).
        if (key is "volume" or "settingsTab") return;
        RefreshAll();
    }

    private void RefreshAll()
    {
        var was = _syncing;
        _syncing = true;
        try
        {
            // 소리: 실제로 적용된 값은 플레이어가 갖고 있다
            var rate = RoundRate(_player.PlaybackRate);
            if (Math.Abs(_rate.Value - rate) > 0.001) _rate.Value = rate;
            ShowRate(rate);
            if (_pitch.IsOn != _player.PreservesPitch) _pitch.IsOn = _player.PreservesPitch;

            // 가사
            var usesLRCLIB = AppSettings.LyricsUseLRCLIB;
            var usesGenie = AppSettings.LyricsUseGenie;
            if (_lrclib.IsOn != usesLRCLIB) _lrclib.IsOn = usesLRCLIB;
            if (_genie.IsOn != usesGenie) _genie.IsOn = usesGenie;
            _genieLabel.Text = usesLRCLIB ? "LRCLIB에 없으면 지니에서 찾기" : "지니에서 시간 가사 찾기";
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_genie, _genieLabel.Text);
            _timedNote.Text = TimedLyricsNote(usesLRCLIB, usesGenie);
            if (_interludes.IsOn != AppSettings.LyricsShowInterludes) _interludes.IsOn = AppSettings.LyricsShowInterludes;
            var offset = AppSettings.LyricsOffset;
            if (Math.Abs(_offset.Value - offset) > 0.001) _offset.Value = offset;
            ShowOffset(offset);

            // 작업 표시줄 · 트레이
            RefreshShell();

            // 이퀄라이저·필터
            RefreshAudio();

            // 집중 모드
            if (_focusLyrics.IsOn != AppSettings.FocusShowsLyrics) _focusLyrics.IsOn = AppSettings.FocusShowsLyrics;
            var index = AutoHideIndex(AppSettings.FocusAutoHideDelay);
            if (_autoHide.SelectedIndex != index) _autoHide.SelectedIndex = index;
        }
        finally
        {
            _syncing = was;
        }
    }

    // MARK: 묶음 도우미 (Windows 11 설정 카드 모양)

    private static StackPanel Page() => new() { Spacing = 28 };

    /// <summary>묶음: 위에 제목(있으면), 둥근 카드, 아래에 설명(있으면)</summary>
    private static StackPanel Section(string? header, UIElement card, TextBlock? footnote)
    {
        var section = new StackPanel { Spacing = 8 };
        if (header != null)
        {
            var title = Ui.Text(header, 13, FontWeights.SemiBold, Theme.TextSecondary);
            title.Margin = new Thickness(4, 0, 0, 0);
            section.Children.Add(title);
        }
        section.Children.Add(card);
        if (footnote != null) section.Children.Add(footnote);
        return section;
    }

    /// <summary>줄 여러 개를 담은 둥근 카드. 줄 사이에 가는 선.</summary>
    private static Border Card(params UIElement[] rows)
    {
        var stack = new StackPanel();
        for (var i = 0; i < rows.Length; i++)
        {
            if (i > 0) stack.Children.Add(new Border { Height = 1, Background = Theme.Divider, Margin = new Thickness(16, 0, 16, 0) });
            stack.Children.Add(rows[i]);
        }
        return new Border { Background = Theme.Raised, CornerRadius = new CornerRadius(CardRadius), Child = stack };
    }

    /// <summary>카드 한 줄: 왼쪽 이름, 오른쪽 컨트롤</summary>
    private static Grid Row(FrameworkElement label, FrameworkElement control)
    {
        var row = new Grid
        {
            MinHeight = 52,
            Padding = new Thickness(16, 8, 16, 8),
            ColumnSpacing = 16,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
        };
        label.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(label);
        control.VerticalAlignment = VerticalAlignment.Center;
        control.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(control, 1);
        row.Children.Add(control);
        return row;
    }

    private static TextBlock Label(string text) => new()
    {
        Text = text,
        FontSize = 14,
        Foreground = Theme.TextPrimary,
        TextWrapping = TextWrapping.Wrap,
    };

    private static TextBlock Footnote(string text) => new()
    {
        Text = text,
        FontSize = 12,
        Foreground = Theme.TextTertiary,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(4, 0, 4, 0),
    };

    /// <summary>슬라이더 옆 지금 값 (글자 수가 바뀌어도 옆 단추가 흔들리지 않게 너비를 잡아 둔다)</summary>
    private static TextBlock ValueText(double width)
    {
        var text = Ui.Text("", 13, FontWeights.Medium, Theme.TextSecondary);
        text.MinWidth = width;
        text.TextAlignment = TextAlignment.Right;
        text.VerticalAlignment = VerticalAlignment.Center;
        return text;
    }

    private static TextBlock SliderEnd(string text)
    {
        var block = Ui.Text(text, 12, FontWeights.Normal, Theme.TextTertiary);
        block.VerticalAlignment = VerticalAlignment.Center;
        return block;
    }

    /// <summary>
    /// 오른쪽 끝에 붙는 스위치. 기본 스타일은 "켬/끔" 글자 자리와 최소 너비 154를 잡아서 오른쪽 정렬이 어긋나니,
    /// 글자를 비우고 최소 너비를 0으로, 템플릿이 스위치 뒤에 두는 12 간격은 음수 여백으로 상쇄한다.
    /// </summary>
    private static ToggleSwitch NewSwitch(string name)
    {
        var toggle = new ToggleSwitch
        {
            OnContent = "",
            OffContent = "",
            MinWidth = 0,
            Margin = new Thickness(0, 0, -12, 0),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle, name);
        return toggle;
    }

    private static Slider NewSlider(double minimum, double maximum, double step, double largeChange) => new()
    {
        Minimum = minimum,
        Maximum = maximum,
        StepFrequency = step,
        SmallChange = step,
        LargeChange = largeChange,
        IsThumbToolTipEnabled = false,
        VerticalAlignment = VerticalAlignment.Center,
    };
}
