using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.System;
using YTMusic.Core;

namespace YTMusic.App;

/// <summary>
/// 창 전체: #030303 바탕 위에 사이드바 · 본문 · (오른쪽 패널)을 8 간격으로 띄우고, 아래에 재생 막대.
/// 소리를 내는 숨은 웹뷰는 본문 뒤에 2×2로 붙어 있고, 영상 보기를 열면 본문 위 16:9 틀로 보이게 한다. (Mac ContentView.swift)
///
/// 창이 좁을 때 (Mac과 같은 규칙): 오른쪽 패널은 300~360으로 줄어들고, 그래도 본문이 560보다 좁아지면
/// 본문 옆이 아니라 본문 위(오른쪽)에 띄운다. 최소 크기에서 패널을 열면 본문이 눌려 페이지가 깨지던 일을 막는다.
/// </summary>
public sealed class MainWindow : Window
{
    private const double MinMainWidth = 560;

    private readonly Navigator _navigator = new();
    private readonly WebPlayer _web = new();
    private readonly PlayerController _player;
    private readonly Grid _root;
    private readonly Grid _body;
    private readonly Grid _main = new() { Background = Theme.Panel, CornerRadius = new CornerRadius(Theme.PanelRadius) };
    private readonly Grid _pageHost = new();
    private readonly Grid _videoStage = new() { Background = Theme.Black(1), Visibility = Visibility.Collapsed };
    private readonly QueuePanel _panel;
    /// 좁은 창에서 본문 위에 뜬 패널의 그림자 (Mac: 검정 0.55, 반경 28, 왼쪽으로 10)
    private readonly Border _panelShadow = new() { IsHitTestVisible = false };
    private TintShadow? _panelShadowEffect;
    /// 아트가 재생 막대 ↔ 오른쪽 패널로 날아가는 층 (창 맨 위)
    private readonly Canvas _flyLayer = new() { IsHitTestVisible = false };
    /// 사이드바에서 고른 칸 바탕 (칸 사이를 미끄러진다)
    private readonly Border _navHighlight = new() { Background = Theme.Fill, CornerRadius = new CornerRadius(8), VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, Opacity = 0 };
    private bool _panelShown;
    private double _panelColumn;
    private static readonly Curve PanelCurve = Curve.Spring(0.58, 0.84);
    private static readonly Curve PageCurve = Curve.Spring(0.42, 0.88);
    private static readonly Curve NavCurve = Curve.Spring(0.4, 0.82);
    private readonly StackPanel _navList = new() { Spacing = 2 };
    private readonly PlaylistSection _playlists;
    private readonly Grid _accountRow = new();
    private readonly PlayerBar _playerBar;
    private BrowseView? _currentPage;
    private Credentials? _credentials;
    private AccountInfo? _account;
    private readonly SettingsHost _settingsHost;
    private bool _panelOverlays;
    /// <summary>새 버전을 받아 뒀을 때 본문 아래에 뜨는 알림</summary>
    private readonly InfoBar _updateBar = new()
    {
        Title = "새 버전",
        IsClosable = true,
        Severity = InfoBarSeverity.Informational,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Bottom,
        Margin = new Thickness(0, 0, 0, 16),
        MaxWidth = 520,
    };

    public MainWindow()
    {
        Title = "Music Proto";
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1360, 880));
        ExtendsContentIntoTitleBar = true;
        TrySetIcon(AppWindow);

        _player = new PlayerController(_web);
        _playerBar = new PlayerBar(_player);
        _playerBar.FocusRequested += ToggleFocus;
        _panel = new QueuePanel(_player);
        _playlists = new PlaylistSection(_navigator, Open, () => _account?.Name);
        _navigator.PageChanged += ShowCurrentPage;
        _navigator.PlaylistsChanged += _playlists.Render;
        _settingsHost = new SettingsHost
        {
            IsSignedIn = () => _credentials != null,
            Account = () => _account,
            SignIn = () => _ = SignInAsync(),
            SignOut = SignOut,
        };

        var titleBar = new Grid { Height = 32, Background = Theme.Transparent };
        titleBar.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(16, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                Ui.Icon(Glyph.Logo, 13, Theme.Accent),
                Ui.Text("Music", 13, FontWeights.Bold),
                Ui.Text("Proto", 13, FontWeights.Normal, Theme.TextTertiary),
            },
        });

        _root = new Grid
        {
            Background = Theme.Ground,
            RequestedTheme = ElementTheme.Dark,
            RowDefinitions =
            {
                new RowDefinition { Height = new GridLength(32) },
                new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
                new RowDefinition { Height = GridLength.Auto },
            },
        };
        _root.Children.Add(titleBar);

        // 사이드바(+간격) | 본문 | 패널 자리(+간격). 패널 자리 폭은 패널이 열리고 닫힐 때 스프링으로 바뀐다 (본문이 자리를 내준다).
        _body = new Grid
        {
            Margin = new Thickness(Theme.Gutter, 0, Theme.Gutter, 0),
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(Theme.SidebarWidth + Theme.Gutter) },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = new GridLength(0) },
            },
        };
        Grid.SetRow(_body, 1);
        _root.Children.Add(_body);
        var sidebar = (FrameworkElement)BuildSidebar();
        sidebar.Margin = new Thickness(0, 0, Theme.Gutter, 0);
        _body.Children.Add(sidebar);

        Grid.SetColumn(_main, 1);
        // 소리 엔진 (평소엔 보이지 않음) · 페이지 · 영상 무대 · (좁은 창의) 떠 있는 패널
        _main.Children.Add(_web.View);
        _main.Children.Add(_pageHost);
        BuildVideoStage();
        _main.Children.Add(_videoStage);
        var restart = new Button { Content = "지금 다시 시작" };
        restart.Click += (_, _) => AppUpdates.RestartNow();
        _updateBar.ActionButton = restart;
        Canvas.SetZIndex(_updateBar, 10);
        _main.Children.Add(_updateBar);
        AppUpdates.Changed += ShowUpdateBar;
        _body.Children.Add(_main);
        _body.SizeChanged += (_, _) => LayoutPanel();

        _playerBar.Margin = new Thickness(Theme.Gutter);
        _playerBar.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetRow(_playerBar, 2);
        _root.Children.Add(_playerBar);
        Grid.SetRowSpan(_flyLayer, 3);
        Canvas.SetZIndex(_flyLayer, 100);
        _root.Children.Add(_flyLayer);

        Content = _root;
        SetTitleBar(titleBar);
        var bar = AppWindow.TitleBar;
        bar.ButtonBackgroundColor = Colors.Transparent;
        bar.ButtonInactiveBackgroundColor = Colors.Transparent;
        bar.ButtonForegroundColor = Colors.White;
        bar.ButtonHoverBackgroundColor = ColorHelper.FromArgb(40, 255, 255, 255);

        AddShortcuts();
        _player.Changed += OnPlayerChanged;
        // Mac의 노치 플레이어 → 작업 표시줄 플레이어, 메뉴 막대 플레이어 → 알림 영역 아이콘 (설정에서 켜고 끔)
        // 작업 표시줄 플레이어·트레이 아이콘은 덤이라, 실패해도 메인 창은 뜨게 한다
        try { TaskbarPlayer.Install(_player, ShowFromShell, ToggleFocus); }
        catch (Exception error) { CrashLog.Write("작업 표시줄 플레이어", error); }
        try { TrayIcon.Install(_player, ShowFromShell, ToggleFocus, () => OpenSettings()); }
        catch (Exception error) { CrashLog.Write("트레이 아이콘", error); }
        _root.Loaded += (_, _) => ApplyMinimumSize();
        // 메인 창을 닫으면 다른 창도 닫는다 (WinUI 앱은 마지막 창이 닫혀야 끝난다)
        Closed += (_, _) =>
        {
            SettingsWindow.CloseIfOpen();
            FocusWindow.CloseIfOpen();
            // 숨은 플레이어 창이 남으면 앱이 끝나지 않는다
            TaskbarPlayer.Uninstall();
            TrayIcon.Uninstall();
            AppSettings.Flush();
        };

        _ = StartAsync();
    }

    /// <summary>
    /// 시험용 (GitHub Actions에서 움직임을 찍으려고): "초:동작" 목록을 차례로 한다. 동작마다 시각을 logs\steps.log에 적는다.
    /// 동작: queue·lyrics(패널 탭 누르기), video(영상 보기 켜고 끄기), home·explore·library(사이드바), genres(페이지 들어가기), back(뒤로),
    /// rapid(패널을 0.3초 간격으로 세 번 누르기)
    /// </summary>
    private async Task RunTestStepsAsync(string spec)
    {
        var log = System.IO.Path.Combine(AppPaths.Data, "logs", "steps.log");
        System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(log)!);
        var start = DateTime.Now;
        System.IO.File.AppendAllText(log, $"{start:HH:mm:ss.fff} start animations={Ui.AnimationsEnabled} slowmo={Motion.TimeScale}\n");
        foreach (var step in spec.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = step.Split(':');
            if (parts.Length != 2 || !double.TryParse(parts[0], System.Globalization.CultureInfo.InvariantCulture, out var at)) continue;
            var wait = start.AddSeconds(at) - DateTime.Now;
            if (wait > TimeSpan.Zero) await Task.Delay(wait);
            System.IO.File.AppendAllText(log, $"{DateTime.Now:HH:mm:ss.fff} {parts[1]}\n");
            try
            {
            switch (parts[1])
            {
                case "queue": TogglePanel(PanelTab.Queue); break;
                case "lyrics": TogglePanel(PanelTab.Lyrics); break;
                case "video": _player.SetVideoOpen(!_player.IsVideoOpen); break;
                case "home": _navigator.Select(SidebarSection.Home); break;
                case "explore": _navigator.Select(SidebarSection.Explore); break;
                case "library": _navigator.Select(SidebarSection.Library); break;
                case "genres": _navigator.Push(new BrowseEndpoint("FEmusic_moods_and_genres"), "분위기 및 장르"); break;
                case "back": _navigator.Back(); break;
                case "next":
                    if (_player.CurrentIndex is int current && current + 1 < _player.Queue.Count) _player.Start(current + 1);
                    break;
                case "repeat": _player.CycleRepeat(); break;
                case "focus": ToggleFocus(); break;
                case "focusqueue": FocusWindow.TestToggleQueue(); break;
                case "scroll": _currentPage?.TestScroll(600); break;
                case "top": _currentPage?.TestScroll(0); break;
                case "refresh": _ = _navigator.RefreshAsync(_navigator.Model(_navigator.Current)); break;
                case "chip":
                    // 홈 칩 하나를 누른 것처럼 (흰 바탕이 미끄러지는지)
                    var model = _navigator.Model(_navigator.Current);
                    if (model.Chips.Skip(1).FirstOrDefault() is { } chip)
                    {
                        model.Select(chip);
                        _ = model.ReloadAsync();
                    }
                    break;
                case "search": _navigator.Push(BrowseEndpoint.Search("NewJeans"), "‘NewJeans’ 검색 결과"); break;
                case "artist":
                    var artist = _navigator.Model(_navigator.Current).Shelves.SelectMany(s => s.Items).FirstOrDefault(i => i.Kind == MediaKind.Artist);
                    if (artist != null) Open(artist);
                    break;
                case "card":
                    // 지금 페이지의 첫 재생목록·앨범 카드를 연다 (재생목록 머리 등장 확인용)
                    var card = _navigator.Model(_navigator.Current).Shelves.SelectMany(s => s.Items)
                        .FirstOrDefault(i => i.Kind is MediaKind.Playlist or MediaKind.Album && !i.PlaysOnClick);
                    if (card != null) Open(card);
                    break;
                case "rapid":
                    for (var i = 0; i < 3; i++)
                    {
                        TogglePanel(PanelTab.Queue);
                        await Task.Delay(300);
                    }
                    break;
            }
            }
            catch (Exception error)
            {
                System.IO.File.AppendAllText(log, $"{DateTime.Now:HH:mm:ss.fff} 실패 {parts[1]}: {error}\n");
            }
        }
    }

    /// <summary>시험용: 그린 아이콘 전부 (이름 · 24px · 사이드바와 같은 줄)</summary>
    private static void ShowIconGallery()
    {
        var grid = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 230, ItemHeight = 40, Margin = new Thickness(12) };
        foreach (var field in typeof(Symbols).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static))
        {
            if (field.GetValue(null) is not string name) continue;
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(new DrawnIcon(name, 24, Theme.TextPrimary));
            row.Children.Add(Ui.Icon(name, 13, Theme.TextPrimary));
            row.Children.Add(Ui.Text(field.Name, 11, FontWeights.Normal, Theme.TextSecondary));
            grid.Children.Add(row);
        }
        var window = new Window { Title = "아이콘 시험", Content = new ScrollViewer { Content = grid, Background = Theme.Panel } };
        window.AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(0, 0, 1880, 1000));
        window.Activate();
    }

    /// <summary>앱 아이콘: exe 옆 Assets\MusicProto.ico (없으면 기본 아이콘)</summary>
    internal static void TrySetIcon(AppWindow window)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", "MusicProto.ico");
        try
        {
            if (File.Exists(path)) window.SetIcon(path);
        }
        catch (Exception error)
        {
            CrashLog.Write("창 아이콘", error);
        }
    }

    /// <summary>창은 1040×640(본문 기준)보다 작아지지 않는다. 최소 크기는 실제 화소라서 화면 배율을 곱한다.</summary>
    private void ApplyMinimumSize()
    {
        if (AppWindow.Presenter is not OverlappedPresenter presenter) return;
        var scale = _root.XamlRoot?.RasterizationScale ?? 1;
        presenter.PreferredMinimumWidth = (int)(1040 * scale);
        presenter.PreferredMinimumHeight = (int)(640 * scale);
        // 처음 크기(1360×880)도 화면 배율을 곱한다. 창 크기는 실제 화소라서, 150% 화면에서는 곱하지 않으면 최소 크기보다 작게 열렸다.
        if (_sizedForScale) return;
        _sizedForScale = true;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var width = Math.Min((int)(1360 * scale), area.Width);
        var height = Math.Min((int)(880 * scale), area.Height);
        AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(
            area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height));
    }

    private bool _sizedForScale;

    /// <summary>WebView2 환경 → 숨은 엔진 → 저장된 쿠키로 로그인 상태 확인 → 첫 페이지</summary>
    private async Task StartAsync()
    {
        // 자동 업데이트: 켤 때 한 번 확인해서, 새 버전이 있으면 뒤에서 받아 둔다 (다음에 켤 때 적용).
        // 맨 먼저 시작한다: WebView2·로그인·첫 페이지가 실패해도 고친 새 버전은 받을 수 있게.
        _ = AppUpdates.CheckAsync(userInitiated: false);
        try
        {
            var environment = await Session.EnvironmentAsync();
            await _web.InitializeAsync(environment);
            // API 요청도 WebView2와 같은 브라우저로 보이게
            InnerTubeClient.UserAgent = _web.Core!.Settings.UserAgent;
            await UseCredentialsAsync(await Session.ReadCredentialsAsync(_web.Core!));
            // 자동 시험용(GitHub Actions): 환경 변수 MUSICPROTO_TEST_PLAY에 곡 id가 있으면 켜자마자 그 곡을 튼다.
            // 재생·작업 표시줄 플레이어를 사람 손 없이 확인하려고 둔다. 평소에는 이 변수가 없어서 아무 일도 안 한다.
            // MUSICPROTO_TEST_ICONS가 있으면 그린 아이콘을 모두 늘어놓은 창을 띄운다 (Windows에서 아이콘이 제대로 그려지는지 확인용).
            if (Environment.GetEnvironmentVariable("MUSICPROTO_TEST_ICONS") is { Length: > 0 }) ShowIconGallery();
            // MUSICPROTO_TEST_OPEN=settings:<탭>|focus면 설정 창(general·sound·lyrics·focus 탭)이나 집중 모드를 연다 (아이콘·화면 확인용)
            switch (Environment.GetEnvironmentVariable("MUSICPROTO_TEST_OPEN"))
            {
                case { } open when open.StartsWith("settings", StringComparison.Ordinal):
                    OpenSettings(open.Contains(':') ? open[(open.IndexOf(':') + 1)..] : null);
                    break;
                case "focus": ToggleFocus(); break;
            }
            // MUSICPROTO_TEST_PANEL=queue|lyrics면 곡을 튼 뒤 오른쪽 패널을 그 탭으로 연다 (패널 배경 확인용).
            if (Environment.GetEnvironmentVariable("MUSICPROTO_TEST_PLAY") is { Length: > 0 } testVideoId)
            {
                await _player.PlayAsync(new PlayTarget(VideoId: testVideoId));
                var panel = Environment.GetEnvironmentVariable("MUSICPROTO_TEST_PANEL");
                if (panel is "queue" or "lyrics") _player.TogglePanel(panel == "queue" ? PanelTab.Queue : PanelTab.Lyrics);
                // MUSICPROTO_TEST_STEPS="초:동작,…"면 곡을 튼 뒤 그 시각마다 동작을 한다 (움직임을 화면 사진으로 확인하려고)
                if (Environment.GetEnvironmentVariable("MUSICPROTO_TEST_STEPS") is { Length: > 0 } steps) _ = RunTestStepsAsync(steps);
            }
        }
        catch (Exception error)
        {
            _pageHost.Children.Clear();
            _pageHost.Children.Add(new TextBlock
            {
                Text = $"WebView2를 시작하지 못했어요. Microsoft Edge WebView2 런타임이 설치돼 있는지 확인해 주세요.\n\n{error.Message}",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(32),
                Foreground = Theme.TextSecondary,
            });
        }
    }

    private async Task UseCredentialsAsync(Credentials? credentials)
    {
        _credentials = credentials;
        _account = null;
        _navigator.Use(credentials);
        _player.Use(credentials);
        if (credentials != null) _web.Preload();
        RenderAccount();
        _settingsHost.RaiseAccountChanged();
        if (credentials == null) return;
        // 프로필 줄: 계정 이름·핸들·사진 (account_menu)
        try
        {
            _account = await _player.Client.AccountInfoAsync();
        }
        catch
        {
            _account = null;
        }
        if (_credentials != credentials) return;
        RenderAccount();
        _playlists.Render();
        _settingsHost.RaiseAccountChanged();
    }

    // MARK: Sidebar

    private UIElement BuildSidebar()
    {
        var sidebar = new Grid
        {
            Background = Theme.Panel,
            CornerRadius = new CornerRadius(Theme.PanelRadius),
            Padding = new Thickness(8, 12, 8, 0),
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
                new RowDefinition { Height = GridLength.Auto },
            },
        };
        foreach (var section in Enum.GetValues<SidebarSection>())
        {
            _navList.Children.Add(NavRow(section));
        }
        var navHost = new Grid();
        navHost.Children.Add(_navHighlight);
        navHost.Children.Add(_navList);
        sidebar.Children.Add(navHost);

        var divider = new Border { Height = 1, Background = Theme.Divider, Margin = new Thickness(8, 12, 8, 10) };
        Grid.SetRow(divider, 1);
        sidebar.Children.Add(divider);

        Grid.SetRow(_playlists, 2);
        sidebar.Children.Add(_playlists);

        _accountRow.Margin = new Thickness(-8, 0, -8, 0);
        _accountRow.BorderBrush = Theme.Divider;
        _accountRow.BorderThickness = new Thickness(0, 1, 0, 0);
        Grid.SetRow(_accountRow, 3);
        sidebar.Children.Add(_accountRow);
        RenderNav();
        return sidebar;
    }

    private UIElement NavRow(SidebarSection section)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Padding = new Thickness(14, 12, 14, 12) };
        row.Children.Add(Ui.Icon(section.IconGlyph(), 18)); // 고르면 채운 모양으로 (RenderNav)
        row.Children.Add(Ui.Text(section.Title(), 15, FontWeights.SemiBold));
        var pressable = Ui.Pressable(row, () => _navigator.Select(section), radius: 8);
        pressable.Tag = section;
        ToolTipService.SetToolTip(pressable, $"{section.Title()} (Ctrl+{(int)section + 1})");
        return pressable;
    }

    private void RenderNav()
    {
        Border? selectedRow = null;
        foreach (var child in _navList.Children.OfType<Border>())
        {
            var selected = child.Tag is SidebarSection section && section == _navigator.Section;
            if (selected) selectedRow = child;
            // Mac 사이드바처럼 고른 칸은 채운 아이콘 (house → house.fill)
            if (child.Tag is SidebarSection tagged && child.Child is StackPanel { Children: [FrameworkElement icon, ..] })
                Ui.SetIcon(icon, tagged.IconGlyph(selected));
        }
        MoveNavHighlight(selectedRow);
    }

    /// <summary>고른 칸 바탕이 그 칸으로 미끄러진다 (Mac matchedGeometryEffect "navSelection", 스프링 0.4초)</summary>
    private void MoveNavHighlight(Border? row)
    {
        if (row == null)
        {
            _navHighlight.Opacity = 0;
            return;
        }
        if (row.ActualHeight <= 0)
        {
            Motion.AfterLayout(row, () => MoveNavHighlight(row));
            return;
        }
        var y = row.ActualOffset.Y;
        _navHighlight.Height = row.ActualHeight;
        if (_navHighlight.Opacity > 0) Motion.Y(_navHighlight, y, NavCurve);
        else Motion.SetY(_navHighlight, y);
        _navHighlight.Opacity = 1;
    }

    /// <summary>사이드바 맨 아래: 로그인했으면 프로필(사진·이름·핸들) 버튼 → 계정 메뉴, 아니면 로그인 + 설정</summary>
    private void RenderAccount()
    {
        _accountRow.Children.Clear();
        if (_credentials != null)
        {
            var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(8, 8, 8, 8), ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }, new ColumnDefinition { Width = GridLength.Auto } } };
            row.Children.Add(_account?.PhotoUrl is { } photo
                ? Ui.Art(photo, 36, 36, 0, circle: true)
                : new Border { Width = 36, Height = 36, CornerRadius = new CornerRadius(18), Background = Theme.Fill, Child = Ui.Icon(Glyph.Account, 16, Theme.TextSecondary) });
            var texts = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
            texts.Children.Add(Ui.Text(_account?.Name ?? "로그인됨", 14, FontWeights.SemiBold));
            if (_account?.Handle is { } handle) texts.Children.Add(Ui.Text(handle, 12, FontWeights.Normal, Theme.TextTertiary));
            Grid.SetColumn(texts, 1);
            row.Children.Add(texts);
            var chevron = Ui.Icon(Glyph.AccountChevron, 10, Theme.TextTertiary);
            chevron.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(chevron, 2);
            row.Children.Add(chevron);
            // Pressable이 누르기를 처리하고 끝내므로(Handled) 메뉴 열기는 그 동작으로 넘긴다
            Border? button = null;
            button = Ui.Pressable(row, () => ShowAccountMenu(button!), radius: 10);
            button.Margin = new Thickness(8, 8, 8, 8);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, $"{_account?.Name ?? "계정"} 메뉴");
            _accountRow.Children.Add(button);
        }
        else
        {
            var row = new Grid { Padding = new Thickness(14), ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }, new ColumnDefinition { Width = GridLength.Auto } } };
            var signIn = Ui.Pill("로그인", () => _ = SignInAsync(), prominent: true);
            signIn.HorizontalAlignment = HorizontalAlignment.Left;
            row.Children.Add(signIn);
            var settings = Ui.CircleButton(Glyph.Settings, "설정 (Ctrl+,)", 32, () => OpenSettings());
            Grid.SetColumn(settings, 1);
            row.Children.Add(settings);
            _accountRow.Children.Add(row);
        }
    }

    /// <summary>계정 메뉴 (Mac AccountMenu): 머리, 설정, 잠자기 타이머 ▸, 재생 속도 ▸, 집중 모드, 웹에서 열기, 계정 관리, 로그아웃…</summary>
    private void ShowAccountMenu(FrameworkElement anchor)
    {
        var menu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.TopEdgeAlignedLeft };
        if (_account is { } account)
        {
            menu.Items.Add(new MenuFlyoutItem { Text = account.Handle is { } h ? $"{account.Name}  {h}" : account.Name, IsEnabled = false });
            menu.Items.Add(new MenuFlyoutSeparator());
        }
        menu.Items.Add(Item("설정…", Glyph.Settings, () => OpenSettings(), "Ctrl+,"));
        var sound = new MenuFlyoutItem { Text = "소리와 이퀄라이저…", Icon = Icons.Get(Icons.Names.Equalizer, 16) };
        sound.Click += (_, _) => OpenSettings("sound");
        menu.Items.Add(sound);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(SleepTimerMenu());
        menu.Items.Add(SpeedMenu());
        menu.Items.Add(EqualizerMenu());
        menu.Items.Add(FilterMenu());
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item("집중 모드", Glyph.FullScreen, ToggleFocus, "Ctrl+Shift+F"));
        menu.Items.Add(Item("키보드 단축키", Glyph.Keyboard, () => _ = ShowShortcutsAsync(), "F1"));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item("YouTube Music 웹에서 열기", Glyph.Globe, () => _ = Launcher.LaunchUriAsync(new Uri("https://music.youtube.com/"))));
        menu.Items.Add(Item("Google 계정 관리…", Glyph.Account, () => _ = Launcher.LaunchUriAsync(new Uri("https://myaccount.google.com/"))));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item("로그아웃…", Glyph.SignOut, () => _ = ConfirmSignOutAsync()));
        menu.ShowAt(anchor);
    }

    private static MenuFlyoutItem Item(string text, string glyph, Action action, string? shortcut = null)
    {
        var item = new MenuFlyoutItem { Text = text, Icon = Ui.MenuIcon(glyph) };
        if (shortcut != null) item.KeyboardAcceleratorTextOverride = shortcut;
        item.Click += (_, _) => action();
        return item;
    }

    /// <summary>잠자기 타이머: 시간으로 멈추면 4초 동안 소리를 줄인 뒤 멈추고, "지금 곡이 끝나면"은 넘기지 않고 멈춘다</summary>
    private MenuFlyoutSubItem SleepTimerMenu()
    {
        var title = _player.SleepTimerEnd is { } end
            ? $"잠자기 타이머 ({Math.Max(1, (int)Math.Ceiling((end - DateTimeOffset.Now).TotalMinutes))}분 남음)"
            : _player.SleepsAtTrackEnd ? "잠자기 타이머 (지금 곡이 끝나면)" : "잠자기 타이머";
        var sub = new MenuFlyoutSubItem { Text = title, Icon = Ui.MenuIcon(Glyph.Moon) };
        foreach (var (label, minutes) in new[] { ("15분", 15), ("30분", 30), ("45분", 45), ("1시간", 60), ("1시간 30분", 90), ("2시간", 120) })
        {
            var item = new MenuFlyoutItem { Text = label };
            item.Click += (_, _) => _player.SetSleepTimer(minutes);
            sub.Items.Add(item);
        }
        var trackEnd = new ToggleMenuFlyoutItem { Text = "지금 곡이 끝나면", IsChecked = _player.SleepsAtTrackEnd };
        trackEnd.Click += (_, _) => _player.SetSleepAtTrackEnd();
        sub.Items.Add(trackEnd);
        if (_player.IsSleepTimerActive)
        {
            sub.Items.Add(new MenuFlyoutSeparator());
            var off = new MenuFlyoutItem { Text = "끄기" };
            off.Click += (_, _) => _player.CancelSleepTimer();
            sub.Items.Add(off);
        }
        return sub;
    }

    /// <summary>이퀄라이저 ▸ 켜기 · 프리셋 (Mac 계정 메뉴에는 없지만 Windows에는 제어 메뉴가 없어서 여기 둔다)</summary>
    private MenuFlyoutSubItem EqualizerMenu()
    {
        var current = AppSettings.EqEnabled ? Equalizer.AllPresets().FirstOrDefault(p => p.Id == AppSettings.EqPreset)?.Name ?? "직접 조절" : "끔";
        var sub = new MenuFlyoutSubItem { Text = $"이퀄라이저 ({current})", Icon = Icons.Get(Icons.Names.Equalizer, 16) };
        var on = new ToggleMenuFlyoutItem { Text = "이퀄라이저 켜기", IsChecked = AppSettings.EqEnabled };
        on.Click += (_, _) => AppSettings.EqEnabled = on.IsChecked;
        sub.Items.Add(on);
        sub.Items.Add(new MenuFlyoutSeparator());
        foreach (var preset in Equalizer.AllPresets())
        {
            var item = new RadioMenuFlyoutItem { Text = preset.Name, GroupName = "eq", IsChecked = AppSettings.EqEnabled && AppSettings.EqPreset == preset.Id };
            item.Click += (_, _) => Equalizer.Apply(preset);
            sub.Items.Add(item);
        }
        return sub;
    }

    /// <summary>필터 ▸ 없음 · 공간 · 질감 · 분위기 (Mac 계정 메뉴의 필터와 같은 목록, 앱이 그린 아이콘)</summary>
    private MenuFlyoutSubItem FilterMenu()
    {
        var current = SoundEffects.Current;
        var sub = new MenuFlyoutSubItem { Text = current.Id == "none" ? "필터" : $"필터 ({current.Title})", Icon = Icons.Get(Icons.Names.Filter, 16) };
        void Add(SoundEffect effect)
        {
            var item = new MenuFlyoutItem { Text = (effect.Id == current.Id ? "✓ " : "") + effect.Title, Icon = Icons.Get(effect.Icon, 16) };
            ToolTipService.SetToolTip(item, effect.Detail);
            item.Click += (_, _) => AppSettings.SoundEffect = effect.Id;
            sub.Items.Add(item);
        }
        Add(SoundEffects.None);
        foreach (var (_, effects) in SoundEffects.Groups)
        {
            sub.Items.Add(new MenuFlyoutSeparator());
            foreach (var effect in effects) Add(effect);
        }
        return sub;
    }

    private MenuFlyoutSubItem SpeedMenu()
    {
        var sub = new MenuFlyoutSubItem { Text = $"재생 속도 ({AppSettings.Format(_player.PlaybackRate)}×)", Icon = Ui.MenuIcon(Glyph.Speed) };
        foreach (var rate in new[] { 0.5, 0.75, 1, 1.25, 1.5, 1.75, 2 })
        {
            var item = new RadioMenuFlyoutItem { Text = $"{AppSettings.Format(rate)}×", GroupName = "speed", IsChecked = Math.Abs(_player.PlaybackRate - rate) < 0.01 };
            item.Click += (_, _) => _player.SetPlaybackRate(rate);
            sub.Items.Add(item);
        }
        sub.Items.Add(new MenuFlyoutSeparator());
        var pitch = new ToggleMenuFlyoutItem { Text = "음높이 유지", IsChecked = _player.PreservesPitch };
        pitch.Click += (_, _) => _player.SetPlaybackRate(_player.PlaybackRate, pitch.IsChecked);
        sub.Items.Add(pitch);
        return sub;
    }

    private async Task SignInAsync()
    {
        var login = new LoginWindow();
        login.Activate();
        var credentials = await login.Result;
        if (credentials == null || _web.Core == null) return;
        // 로그인 창과 엔진은 같은 쿠키 저장소를 쓴다: 엔진 쪽에서 다시 읽어 확인
        await UseCredentialsAsync(await Session.ReadCredentialsAsync(_web.Core) ?? credentials);
    }

    private async Task ConfirmSignOutAsync()
    {
        var dialog = new ContentDialog
        {
            XamlRoot = _root.XamlRoot,
            Title = "로그아웃할까요?",
            Content = "이 PC에 저장된 YouTube 로그인이 지워져요. 다시 쓰려면 Google 계정으로 다시 로그인해야 해요.",
            PrimaryButtonText = "로그아웃",
            CloseButtonText = "취소",
            DefaultButton = ContentDialogButton.Close,
            RequestedTheme = ElementTheme.Dark,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) SignOut();
    }

    private void SignOut()
    {
        if (_web.Core != null) Session.SignOut(_web.Core);
        _ = UseCredentialsAsync(null);
    }

    // MARK: Pages

    private void ShowCurrentPage(int direction)
    {
        RenderNav();
        _playlists.Render();
        var endpoint = _navigator.Current;
        var model = _navigator.Model(endpoint);
        var page = new BrowseView(model, new BrowseContext
        {
            FallbackTitle = _navigator.TitleHint(endpoint),
            IsHome = endpoint == BrowseEndpoint.Home,
            IsSignedIn = _navigator.IsSignedIn,
            CanGoBack = _navigator.CanGoBack,
            Back = () => _navigator.Back(),
            Refresh = () => _ = _navigator.RefreshAsync(model),
            Open = Open,
            Play = Play,
            OpenEndpoint = OpenEndpoint,
            SignIn = () => _ = SignInAsync(),
            Player = _player,
            Search = query => _navigator.Push(BrowseEndpoint.Search(query), $"‘{query}’ 검색 결과"),
            Client = () => _navigator.Client,
        });

        // Mac pageTransition (스프링 0.42초, 감쇠 0.88):
        // 들어가면 새 페이지는 오른쪽 80에서, 옛 페이지는 왼쪽 40으로 / 뒤로 가면 반대로 /
        // 섹션을 바꾸면 새 페이지는 제자리에서 0.985배(위 기준)에서 커지며, 옛 페이지는 사라지기만.
        var old = _pageHost.Children.OfType<FrameworkElement>().ToList();
        _pageHost.Children.Add(page);
        _currentPage = page;
        foreach (var o in old)
        {
            o.IsHitTestVisible = false;
            if (direction != 0) Motion.X(o, direction * -40, PageCurve);
            Motion.Opacity(o, 0, PageCurve, done: () => _pageHost.Children.Remove(o));
        }
        if (old.Count > 0)
        {
            if (direction != 0) Motion.X(page, 0, PageCurve, from: direction * 80);
            else Motion.Scale(page, 1, PageCurve, 0.5, 0, from: 0.985);
            Motion.Opacity(page, 1, PageCurve, from: 0);
        }
        _ = model.LoadIfNeededAsync();
    }

    /// <summary>
    /// 카드·곡을 눌렀을 때: 곡·영상은 어디를 눌러도 재생, 앨범·재생목록·믹스·아티스트는 페이지를 연다.
    /// (재생은 카드의 재생 버튼이나 페이지의 재생 버튼으로) 앱이 못 그리는 페이지는 웹으로.
    /// </summary>
    private void Open(MediaItem item)
    {
        if (item.PlaysOnClick)
        {
            Play(item);
        }
        else if (item.Endpoint == null && item.Kind is MediaKind.Playlist or MediaKind.Album
                 && (item.Play?.PlaylistId ?? item.PlaylistId) is string playlistId)
        {
            _navigator.Push(new BrowseEndpoint("VL" + playlistId), item.Title);
        }
        else if (item.Endpoint is BrowseEndpoint endpoint)
        {
            _navigator.Push(endpoint, item.Title);
        }
        else if (item.Play != null)
        {
            Play(item);
        }
        else if (item.WebUrl is Uri url)
        {
            _ = Launcher.LaunchUriAsync(url);
        }
    }

    private void OpenEndpoint(BrowseEndpoint endpoint, string title)
    {
        if (endpoint.IsInAppPage) _navigator.Push(endpoint, title);
        else _ = Launcher.LaunchUriAsync(new Uri($"https://music.youtube.com/browse/{endpoint.BrowseId}"));
    }

    private void Play(MediaItem item)
    {
        if (item.Play is PlayTarget target) _ = _player.PlayAsync(target);
    }

    // MARK: Right panel

    private bool ShowsPanel => _player.IsPanelOpen && _player.Current != null;

    private void OnPlayerChanged()
    {
        LayoutPanel();
        SyncVideo();
    }

    /// <summary>
    /// 패널 폭과 자리: 본문이 560보다 좁아지면 본문 옆이 아니라 본문 위에 띄운다 (Mac panelLayout).
    /// 열고 닫을 때만 움직인다 (Mac: 스프링 0.58초, 감쇠 0.84):
    /// 패널은 오른쪽 밖에서 밀려 들어오며 나타나고, 본문은 그만큼 자리를 내준다. 재생 막대의 아트는 패널로 날아간다.
    /// 플레이어 상태는 1초에 몇 번씩 바뀌므로 여닫힘이 바뀐 때만 움직임을 시작한다.
    /// </summary>
    private void LayoutPanel()
    {
        if (_body.ActualWidth <= 0) return;
        var room = _body.ActualWidth - Theme.SidebarWidth - Theme.Gutter * 2;
        var width = Math.Min(360, Math.Max(300, room - MinMainWidth));
        var overlays = room - width < MinMainWidth;
        var panelWidth = overlays ? 340 : width;
        var show = ShowsPanel;

        if (show != _panelShown)
        {
            _panelShown = show;
            if (show) OpenPanel(overlays, panelWidth);
            else CloseSidePanel();
            return;
        }
        if (!show || Motion.IsRunning(_body, "panel")) return;
        // 열린 채로 창 크기가 바뀜: 자리·폭을 바로 맞춘다
        if (overlays != _panelOverlays || Math.Abs(_panel.Width - panelWidth) > 0.5) PlacePanel(overlays, panelWidth);
        SetPanelColumn(overlays ? 0 : panelWidth + Theme.Gutter);
    }

    private void SetPanelColumn(double value)
    {
        _panelColumn = value;
        var width = Math.Max(0, value);
        if (Math.Abs(_body.ColumnDefinitions[2].Width.Value - width) > 0.05) _body.ColumnDefinitions[2].Width = new GridLength(width);
    }

    /// <summary>패널을 제자리에 둔다: 본문 옆이면 본문+패널 칸에 걸쳐 오른쪽 끝, 좁은 창이면 본문 위 오른쪽 (그림자와 함께)</summary>
    private void PlacePanel(bool overlays, double width)
    {
        _panelOverlays = overlays;
        _panel.Width = width;
        _panel.HorizontalAlignment = HorizontalAlignment.Right;
        _panelShadow.Width = width;
        _panelShadow.HorizontalAlignment = HorizontalAlignment.Right;
        var parent = overlays ? _main : _body;
        if (_panel.Parent == parent) return;
        (_panel.Parent as Panel)?.Children.Remove(_panel);
        (_panelShadow.Parent as Panel)?.Children.Remove(_panelShadow);
        if (overlays)
        {
            _main.Children.Add(_panelShadow);
            _main.Children.Add(_panel);
            _panelShadowEffect ??= new TintShadow(_panelShadow, 28, 0, 0.55, inset: 0, offsetX: -10);
            _panelShadowEffect.SetColor(Colors.Black, animate: false);
            Canvas.SetZIndex(_panelShadow, 4);
            Canvas.SetZIndex(_panel, 4);
        }
        else
        {
            Grid.SetColumn(_panel, 1);
            Grid.SetColumnSpan(_panel, 2);
            Canvas.SetZIndex(_panel, 1);
            _body.Children.Add(_panel);
        }
    }

    private void OpenPanel(bool overlays, double width)
    {
        // 닫히는 중에 다시 열면 지금 자리에서 되돌아온다
        var reopening = _panel.Parent != null;
        _panel.Refresh();
        PlacePanel(overlays, width);
        var offset = width + Theme.Gutter;
        if (!reopening)
        {
            Motion.CancelAll(_panel);
            _panel.Opacity = 0;
        }
        // 아트가 날아갈 도착점: 패널이 제자리에 있을 때의 아트 자리
        Motion.Cancel(_panel, "x");
        var startX = _panel.Translation.X;
        _panel.Translation = default;
        _root.UpdateLayout();
        var target = _panel.ArtTarget;
        var to = target.ActualWidth > 0 ? ArtFlight.Bounds(target, _root) : default;

        Motion.X(_panel, 0, PanelCurve, from: reopening ? startX : offset);
        Motion.Opacity(_panel, 1, PanelCurve);
        if (overlays)
        {
            Motion.X(_panelShadow, 0, PanelCurve, from: reopening ? startX : offset);
            Motion.Opacity(_panelShadow, 1, PanelCurve, from: reopening ? null : 0);
            Motion.Animate(_body, "panel", _panelColumn, 0, PanelCurve, SetPanelColumn);
        }
        else
        {
            Motion.Animate(_body, "panel", _panelColumn, width + Theme.Gutter, PanelCurve, SetPanelColumn);
        }

        var source = _playerBar.ArtElement;
        var from = source.ActualWidth > 0 && source.XamlRoot != null ? ArtFlight.Bounds(source, _root) : default;
        var brush = _playerBar.ArtBrush;
        _playerBar.SetArtHidden(true);
        _playerBar.SetPanelOpen(true, PanelCurve);
        _panel.SetArtHidden(true);
        ArtFlight.Fly(_flyLayer, from, to, 6, _panel.ArtRadius, brush, PanelCurve, FinishArtFlight);
    }

    /// <summary>패널을 닫는다: 오른쪽으로 밀려 나가며 사라지고, 본문이 다시 넓어지고, 아트는 재생 막대로 돌아간다</summary>
    private void CloseSidePanel()
    {
        if (_panel.Parent == null) return;
        var offset = _panel.Width + Theme.Gutter;
        var source = _panel.ArtTarget;
        var from = source.ActualWidth > 0 && _panel.Opacity > 0.05 ? ArtFlight.Bounds(source, _root) : default;
        var brush = _panel.ArtBrush;
        var target = _playerBar.ArtElement;
        var to = target.ActualWidth > 0 && _playerBar.Visibility == Visibility.Visible ? ArtFlight.Bounds(target, _root) : default;
        _panel.SetArtHidden(true);
        _playerBar.SetArtHidden(true);
        _playerBar.SetPanelOpen(false, PanelCurve);
        ArtFlight.Fly(_flyLayer, from, to, _panel.ArtRadius, 6, brush, PanelCurve, FinishArtFlight);

        Motion.X(_panel, offset, PanelCurve);
        Motion.Opacity(_panel, 0, PanelCurve, done: () =>
        {
            if (_panelShown) return;
            (_panel.Parent as Panel)?.Children.Remove(_panel);
            (_panelShadow.Parent as Panel)?.Children.Remove(_panelShadow);
            Motion.Reset(_panel);
            _panel.SetArtHidden(false);
        });
        if (_panelShadow.Parent != null)
        {
            Motion.X(_panelShadow, offset, PanelCurve);
            Motion.Opacity(_panelShadow, 0, PanelCurve);
        }
        Motion.Animate(_body, "panel", _panelColumn, 0, PanelCurve, SetPanelColumn);
    }

    /// <summary>날아간 아트가 내려앉으면: 지금 상태대로 진짜 아트를 보인다</summary>
    private void FinishArtFlight()
    {
        _panel.SetArtHidden(false);
        _playerBar.SetArtHidden(_panelShown);
    }

    private void TogglePanel(PanelTab tab)
    {
        if (_player.Current == null) return;
        _player.TogglePanel(tab);
    }

    // MARK: Video

    private static readonly Curve VideoOpenCurve = Curve.Spring(0.75, 0.9);
    private static readonly Curve VideoCloseCurve = Curve.Spring(0.45, 0.95);
    private static readonly Curve StageAppearCurve = Curve.Spring(0.62, 0.8);
    private static readonly Curve StageTitleCurve = Curve.Spring(0.45, 0.85);

    /// 무대 가운데서 번지는 아트 색 (반경 30에서 0.45 → 0.12 → 560에서 투명)
    private readonly Border _stageTint = new() { Width = 1120, Height = 1120, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
    private readonly GradientStop[] _stageTintStops = [new() { Offset = 30.0 / 560 }, new() { Offset = 0.5 }, new() { Offset = 1 }];
    private readonly Grid _videoLayout = new() { Padding = new Thickness(28, 16, 28, 24), RowSpacing = 18 };
    private Button? _videoClose;
    private readonly Border _videoLabel = new() { CornerRadius = new CornerRadius(12), Background = Theme.Fill, Padding = new Thickness(10, 5, 10, 5), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _videoLabelText = Ui.Text("", 12, FontWeights.SemiBold, Theme.TextSecondary);
    /// 16:9 틀이 놓이는 칸 (원근이 여기 걸린다)
    private readonly Grid _videoArea = new();
    /// 틀 + 틀 뒤 색 번짐: 등장할 때 기울어진 채 아래에서 떠오른다
    private readonly Grid _videoFrameHost = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _videoGlowHost = new() { IsHitTestVisible = false };
    /// 기울기(3D)를 거는 칸: 배율·이동을 쓰는 요소에는 3D 변환을 못 걸어서 한 겹 안쪽에 둔다
    private readonly Grid _videoTilt = new();
    private TintShadow? _videoGlow;
    private readonly Grid _videoFrame = new() { Background = Theme.Black(1), BorderBrush = Theme.White(0.08), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14) };
    private readonly Grid _videoCover = new();
    private readonly Grid _videoTitle = new() { HorizontalAlignment = HorizontalAlignment.Center };
    /// 영상 위 클릭 = 재생/일시정지 (웹 페이지에 클릭이 닿지 않게 막는 층이기도 하다)
    private readonly Grid _videoHit = new() { Background = Theme.Transparent, Visibility = Visibility.Collapsed };
    private readonly Border _videoBadge = new() { Width = 72, Height = 72, CornerRadius = new CornerRadius(36), Background = Theme.Black(0.55), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Opacity = 0, IsHitTestVisible = false };
    private bool _videoShown;
    private bool _videoLive;
    private string? _videoTrackId;
    private double _iris = 1;
    private Microsoft.UI.Composition.CompositionEllipseGeometry? _irisGeometry;
    private int _videoTintGeneration;
    private int _badgeGeneration;
    private Windows.Foundation.Size _videoFrameSize;

    /// <summary>
    /// 영상 보기 무대 (Mac VideoStage.swift): 본문을 검은 무대로 덮는다.
    /// 위 왼쪽 닫기(⌄) · 오른쪽 버전 표시 / 가운데 16:9 틀 / 아래 제목·아티스트.
    /// </summary>
    private void BuildVideoStage()
    {
        var tint = new RadialGradientBrush();
        foreach (var stop in _stageTintStops) tint.GradientStops.Add(stop);
        _stageTint.Background = tint;
        _videoStage.Children.Add(_stageTint);

        _videoLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _videoLayout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _videoLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var header = new Grid();
        _videoClose = Ui.CircleButton(Glyph.ChevronDown, "영상 닫기 (Esc)", 32, () => _player.SetVideoOpen(false), filled: true);
        _videoClose.HorizontalAlignment = HorizontalAlignment.Left;
        header.Children.Add(_videoClose);
        _videoLabel.Child = _videoLabelText;
        header.Children.Add(_videoLabel);
        _videoLayout.Children.Add(header);

        _videoGlow = new TintShadow(_videoGlowHost, 50, 0, 0.55, inset: 6, plate: Colors.Black);
        _videoFrame.Children.Add(_videoCover);
        RoundedClip.Apply(_videoFrame, 14);
        _videoTilt.Children.Add(_videoGlowHost);
        _videoTilt.Children.Add(_videoFrame);
        _videoFrameHost.Children.Add(_videoTilt);
        _videoArea.Children.Add(_videoFrameHost);
        Grid.SetRow(_videoArea, 1);
        _videoLayout.Children.Add(_videoArea);
        Grid.SetRow(_videoTitle, 2);
        _videoLayout.Children.Add(_videoTitle);
        _videoStage.Children.Add(_videoLayout);

        _videoArea.SizeChanged += (_, _) => LayoutVideo();
        _videoLayout.SizeChanged += (_, _) => LayoutVideo();

        _videoBadge.Child = Ui.Icon(Glyph.Play, 28, Theme.TextPrimary);
        ((FrameworkElement)_videoBadge.Child).HorizontalAlignment = HorizontalAlignment.Center;
        ((FrameworkElement)_videoBadge.Child).VerticalAlignment = VerticalAlignment.Center;
        _videoHit.Children.Add(_videoBadge);
        _videoHit.Tapped += (_, e) =>
        {
            e.Handled = true;
            var wasPlaying = _player.IsPlaying;
            _player.TogglePlayPause();
            FlashBadge(wasPlaying ? Glyph.Pause : Glyph.Play);
        };
        _main.Children.Add(_videoHit);
        RoundedClip.Apply(_web.View, 14);
    }

    /// <summary>
    /// 플레이어 상태가 바뀔 때마다 불린다. 열림·닫힘·곡이 바뀐 순간에만 움직임을 시작하고,
    /// 그 밖에는 웹뷰의 크기·투명도를 건드리지 않는다 (움직임이 그 값을 쥐고 있다).
    /// </summary>
    private void SyncVideo()
    {
        var open = _player.IsVideoOpen && _player.Current != null;
        if (open != _videoShown)
        {
            _videoShown = open;
            if (open) OpenVideo();
            else CloseVideo();
            return;
        }
        if (open && _player.Current is { } track && track.VideoId != _videoTrackId)
        {
            // 열린 채로 곡이 바뀜: 그림·제목을 바꾸고, 새 영상이 뜰 때까지 그림으로 가린다
            ShowVideoTrack(track, animated: true);
            HideLive(Curve.EaseOut(0.2));
            RevealLive(1.0);
        }
    }

    /// <summary>
    /// 열기 (Mac: 스프링 0.75초): 재생 막대 쪽(왼쪽 아래)에서 원이 퍼지며 무대가 열리고, 뒤 페이지는 0.94배로 물러나며 반쯤 흐려진다.
    /// 무대 안은 0.08초 뒤 스프링(0.62초)으로: 색이 번지고, 틀이 16° 기운 채 80 아래에서 0.8배로 떠올라 제자리에 서고,
    /// 닫기 단추·제목이 따라 나타난다. 그동안 그림을 보여 주다가 실제 영상(웹뷰)이 녹아들며 바뀐다.
    /// </summary>
    private void OpenVideo()
    {
        var track = _player.Current!;
        Motion.CancelAll(_videoStage);
        _videoStage.Opacity = 1;
        _videoStage.Visibility = Visibility.Visible;
        Canvas.SetZIndex(_videoStage, 2);
        ShowVideoTrack(track, animated: false);
        _videoStage.UpdateLayout();
        LayoutVideo();

        // 무대: 원이 퍼진다
        Motion.Animate(_videoStage, "iris", _iris >= 1 ? 0 : _iris, 1, VideoOpenCurve, SetIris, done: () => SetIris(1));
        // 뒤 페이지: 물러나며 흐려진다 (Mac은 흐림 16도 있지만 WinUI엔 요소 흐림이 없다)
        Motion.Scale(_pageHost, 0.94, VideoOpenCurve);
        Motion.Opacity(_pageHost, 0.5, VideoOpenCurve);

        // 무대 안쪽 등장
        const double delay = 0.08;
        Motion.Scale(_stageTint, 1, StageAppearCurve, delay: delay, from: 0.4);
        Motion.Opacity(_stageTint, 1, StageAppearCurve, delay, from: 0);
        Motion.Opacity(_videoClose!, 1, StageAppearCurve, delay, from: 0);
        Motion.Y(_videoClose!, 0, StageAppearCurve, delay, from: -10);
        Motion.Opacity(_videoLabel, 1, StageAppearCurve, delay, from: 0);
        Motion.Opacity(_videoTitle, 1, StageAppearCurve, delay, from: 0);
        Motion.Y(_videoTitle, 0, StageAppearCurve, delay, from: 24);
        Motion.Opacity(_videoFrameHost, 1, StageAppearCurve, delay, from: 0);
        Motion.Y(_videoFrameHost, 0, StageAppearCurve, delay, from: 80);
        Motion.Scale(_videoFrameHost, 1, StageAppearCurve, delay: delay, from: 0.8);
        var tilt = new Microsoft.UI.Xaml.Media.Media3D.CompositeTransform3D();
        _videoTilt.Transform3D = tilt;
        Motion.Animate(_videoTilt, "tilt", 16, 0, StageAppearCurve, v =>
        {
            tilt.CenterY = _videoTilt.ActualHeight;
            tilt.CenterX = _videoTilt.ActualWidth / 2;
            tilt.RotationX = v;
        }, delay, done: () => _videoTilt.Transform3D = null);
        Motion.Scale(_videoGlowHost, 1.04, StageAppearCurve, delay: delay, from: 0.6);
        Motion.Animate(_videoGlowHost, "glow", 0, 0.9, StageAppearCurve, v => { if (_videoGlow != null) _videoGlow.Opacity = Math.Clamp(v, 0, 1); }, delay);

        // 실제 영상: 웹뷰를 틀 자리에 두되 안 보이게 → 노래가 영상 버전으로 바뀌면 1초, 처음부터 영상이면 0.6초 뒤 녹아든다
        HideLive(null);
        RevealLive(track.IsVideo ? 0.6 : 1.0);
    }

    /// <summary>
    /// 닫기 (Mac: 스프링 0.45초): 웹뷰를 먼저 감추고, 원이 왼쪽 아래로 오므라들며 사라진다. 뒤 페이지는 제자리로.
    /// 웹뷰는 바로 감춘다: 닫는 순간 노래 버전으로 돌아가며 웹 페이지 전체 화면이 잠깐 비치기 때문.
    /// </summary>
    private void CloseVideo()
    {
        HideLive(null, park: true);
        Motion.Animate(_videoStage, "iris", _iris, 0, VideoCloseCurve, SetIris);
        Motion.Opacity(_videoStage, 0, VideoCloseCurve, done: () =>
        {
            if (_videoShown) return;
            _videoStage.Visibility = Visibility.Collapsed;
            _videoStage.Opacity = 1;
            Canvas.SetZIndex(_videoStage, 0);
            SetIris(1);
        });
        Motion.Scale(_pageHost, 1, VideoCloseCurve);
        Motion.Opacity(_pageHost, 1, VideoCloseCurve);
        _videoHit.Visibility = Visibility.Collapsed;
    }

    /// <summary>원으로 드러내기: 중심은 무대 왼쪽 아래(재생 막대의 아트 쪽), 반지름은 대각선의 1.05배 × 진행도</summary>
    private void SetIris(double progress)
    {
        _iris = progress;
        var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(_videoStage);
        if (progress >= 1)
        {
            visual.Clip = null;
            _irisGeometry = null;
            return;
        }
        if (_irisGeometry == null)
        {
            _irisGeometry = visual.Compositor.CreateEllipseGeometry();
            visual.Clip = visual.Compositor.CreateGeometricClip(_irisGeometry);
        }
        var (w, h) = (_videoStage.ActualWidth, _videoStage.ActualHeight);
        var radius = (float)(Math.Sqrt(w * w + h * h) * 1.05 * Math.Max(progress, 0.001));
        _irisGeometry.Center = new System.Numerics.Vector2(36, (float)(h - 20));
        _irisGeometry.Radius = new System.Numerics.Vector2(radius, radius);
    }

    /// <summary>무대 내용: 버전 표시, 틀 안의 그림(영상이면 썸네일 가득, 노래면 아트를 여백 28로), 아래 제목</summary>
    private void ShowVideoTrack(QueueTrack track, bool animated)
    {
        _videoTrackId = track.VideoId;
        var hasVideo = track.VideoVersionId != null;
        _videoLabelText.Text = !hasVideo ? "이 곡은 뮤직비디오가 없어요" : !track.IsVideo ? "뮤직비디오" : "";
        _videoLabel.Visibility = _videoLabelText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        var cover = new Grid { Background = Theme.Black(1) };
        if (hasVideo)
        {
            var url = track.IsVideo ? track.ThumbnailUrl : track.Alternate?.ThumbnailUrl ?? track.ThumbnailUrl;
            var art = Ui.Art(JsonPath.Resized(url, 640) ?? url, 640, 360, 0);
            art.Width = double.NaN;
            art.Height = double.NaN;
            cover.Children.Add(art);
        }
        else
        {
            var art = Ui.Art(JsonPath.Resized(track.ThumbnailUrl, 720) ?? track.ThumbnailUrl, 360, 360, 8);
            art.Margin = new Thickness(28);
            art.Width = double.NaN;
            art.Height = double.NaN;
            var square = new Viewbox { Child = new Border { Width = 360, Height = 360, CornerRadius = new CornerRadius(8), Background = art.Background }, Margin = new Thickness(28) };
            cover.Children.Add(square);
        }
        Swap.CrossFade(_videoCover, cover, Curve.EaseOut(0.3), animated);

        var texts = new StackPanel { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center };
        var title = Ui.Text(track.Title, 22, FontWeights.Bold);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        texts.Children.Add(title);
        var artist = Ui.Text(track.Artist, 14, FontWeights.Normal, Theme.TextSecondary);
        artist.HorizontalAlignment = HorizontalAlignment.Center;
        texts.Children.Add(artist);
        Swap.Push(_videoTitle, texts, StageTitleCurve, animated);
        _ = TintVideoAsync(track);
    }

    private async Task TintVideoAsync(QueueTrack track)
    {
        var generation = ++_videoTintGeneration;
        if (track.ThumbnailUrl is not Uri url) return;
        var color = await ArtColors.ForAsync(url);
        if (generation != _videoTintGeneration || color is not { } c) return;
        _stageTintStops[0].Color = ArtColors.WithAlpha(c, 0.45);
        _stageTintStops[1].Color = ArtColors.WithAlpha(c, 0.12);
        _stageTintStops[2].Color = ArtColors.WithAlpha(c, 0);
        _videoGlow?.SetColor(c);
    }

    /// <summary>16:9 틀을 칸에 맞추고, 실제 영상(웹뷰)과 클릭 층을 그 자리에 둔다</summary>
    private void LayoutVideo()
    {
        var (areaW, areaH) = (_videoArea.ActualWidth, _videoArea.ActualHeight);
        if (areaW <= 0 || areaH <= 0) return;
        var width = Math.Max(0, Math.Min(areaW, areaH * 16 / 9));
        var height = width * 9 / 16;
        _videoFrameSize = new Windows.Foundation.Size(width, height);
        _videoFrameHost.Width = width;
        _videoFrameHost.Height = height;
        _videoGlowHost.Width = width;
        _videoGlowHost.Height = height;
        // 원근: 소실점은 틀 아래 가운데 (Mac anchor .bottom, perspective 0.5)
        _videoArea.Transform3D = new Microsoft.UI.Xaml.Media.Media3D.PerspectiveTransform3D { Depth = Math.Max(width, height) * 2, OffsetY = height / 2 };
        if (_videoLive || _videoHit.Visibility == Visibility.Visible) PlaceLive();
    }

    /// <summary>틀의 제자리 (본문 기준): 칸의 자리 + 가운데 정렬</summary>
    private Windows.Foundation.Rect FrameRect()
    {
        var area = _videoArea.ActualOffset + _videoLayout.ActualOffset + _videoStage.ActualOffset;
        var (w, h) = (_videoFrameSize.Width, _videoFrameSize.Height);
        return new Windows.Foundation.Rect(area.X + (_videoArea.ActualWidth - w) / 2, area.Y + (_videoArea.ActualHeight - h) / 2, w, h);
    }

    private void PlaceLive()
    {
        var rect = FrameRect();
        foreach (var element in new FrameworkElement[] { _web.View, _videoHit })
        {
            element.Width = rect.Width;
            element.Height = rect.Height;
            element.HorizontalAlignment = HorizontalAlignment.Left;
            element.VerticalAlignment = VerticalAlignment.Top;
            element.Margin = new Thickness(rect.X, rect.Y, 0, 0);
        }
    }

    /// <summary>웹뷰(실제 영상)를 감춘다. park면 다 감춘 뒤 원래의 숨은 자리(2×2)로 돌려보낸다.</summary>
    private void HideLive(Curve? curve, bool park = false)
    {
        _videoLive = false;
        _revealGeneration++;
        _videoHit.Visibility = Visibility.Collapsed;
        var view = _web.View;
        Motion.Cancel(view, "opacity");
        void Park()
        {
            if (_videoLive) return;
            view.Width = 2;
            view.Height = 2;
            view.Margin = new Thickness(0);
            view.HorizontalAlignment = HorizontalAlignment.Left;
            view.VerticalAlignment = VerticalAlignment.Top;
            view.IsHitTestVisible = false;
            Canvas.SetZIndex(view, 0);
        }
        if (curve is { } c) Motion.Opacity(view, 0, c, done: park ? Park : null);
        else
        {
            view.Opacity = 0;
            if (park) Park();
        }
    }

    private int _revealGeneration;

    /// <summary>
    /// 몇 초 뒤 실제 영상이 0.45초 easeInOut으로 녹아든다 (영상이 없는 곡이면 그림 그대로).
    /// 기다림은 타이머로 한다: 애니메이션을 끈 PC에서도 영상 버전으로 바뀌는 동안 웹 페이지가 비치지 않게.
    /// </summary>
    private async void RevealLive(double after)
    {
        var generation = ++_revealGeneration;
        if (_player.Current?.VideoVersionId == null) return;
        var view = _web.View;
        PlaceLive();
        view.IsHitTestVisible = false;
        Canvas.SetZIndex(view, 3);
        Canvas.SetZIndex(_videoHit, 4);
        _videoHit.Visibility = Visibility.Visible;
        _videoLive = true;
        await Task.Delay(TimeSpan.FromSeconds(after * Motion.TimeScale));
        if (generation != _revealGeneration || !_videoLive) return;
        Motion.Opacity(view, 1, Curve.EaseInOut(0.45), from: view.Opacity);
    }

    /// <summary>영상을 누르면 가운데에 재생/일시정지 표시가 튀어 올랐다가(스프링 0.3초) 0.65초 뒤 사라진다</summary>
    private async void FlashBadge(string glyph)
    {
        Ui.SetIcon((FrameworkElement)_videoBadge.Child, glyph);
        var generation = ++_badgeGeneration;
        Motion.Scale(_videoBadge, 1, Curve.Spring(0.3, 0.7), from: 0.7);
        Motion.Opacity(_videoBadge, 1, Curve.Spring(0.3, 0.7), from: 0);
        await Task.Delay(TimeSpan.FromMilliseconds(650 * Motion.TimeScale));
        if (generation != _badgeGeneration) return;
        Motion.Scale(_videoBadge, 0.7, Curve.EaseOut(0.25));
        Motion.Opacity(_videoBadge, 0, Curve.EaseOut(0.25));
    }

    // MARK: Windows

    private void ShowUpdateBar()
    {
        if (!DispatcherQueue.HasThreadAccess)
        {
            DispatcherQueue.TryEnqueue(ShowUpdateBar);
            return;
        }
        if (AppUpdates.PendingVersion is not { } version || _updateBar.IsOpen) return;
        _updateBar.Message = $"{version}을 받아 뒀어요. 다시 켜면 바뀌어요.";
        _updateBar.IsOpen = true;
    }

    /// <summary>작업 표시줄 플레이어·트레이에서 "앱 열기": 최소화돼 있으면 되돌리고 앞으로 가져온다</summary>
    private void ShowFromShell()
    {
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter) presenter.Restore();
        AppWindow.Show();
        Activate();
    }

    private void ToggleFocus() => FocusWindow.Toggle(_player);

    private void OpenSettings(string? tab = null) => SettingsWindow.Show(_player, _settingsHost, tab);

    // MARK: Shortcuts

    /// <summary>
    /// 단축키 (Mac 제어 메뉴·단축키 창과 맞춤. ⌘ → Ctrl, ⌥⌘ → Ctrl+Shift):
    /// Ctrl+F 검색, Ctrl+1–4 섹션, Ctrl+↑/↓ 볼륨, Ctrl+Shift+L 가사 · U 재생목록 · V 영상 · F 집중 모드,
    /// Ctrl+, 설정, Alt+← 뒤로, F1 단축키, Esc 영상 닫기. (Space·Ctrl+←/→·F5는 재생 막대와 페이지가 갖고 있다)
    /// </summary>
    private void AddShortcuts()
    {
        Add(VirtualKey.F, VirtualKeyModifiers.Control, () => _currentPage?.FocusSearch());
        Add(VirtualKey.Number1, VirtualKeyModifiers.Control, () => _navigator.Select(SidebarSection.Home));
        Add(VirtualKey.Number2, VirtualKeyModifiers.Control, () => _navigator.Select(SidebarSection.Explore));
        Add(VirtualKey.Number3, VirtualKeyModifiers.Control, () => _navigator.Select(SidebarSection.Library));
        Add(VirtualKey.Number4, VirtualKeyModifiers.Control, () => _navigator.Select(SidebarSection.History));
        Add(VirtualKey.Up, VirtualKeyModifiers.Control, () => _player.ChangeVolume(0.05));
        Add(VirtualKey.Down, VirtualKeyModifiers.Control, () => _player.ChangeVolume(-0.05));
        Add(VirtualKey.L, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () => TogglePanel(PanelTab.Lyrics));
        Add(VirtualKey.U, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () => TogglePanel(PanelTab.Queue));
        Add(VirtualKey.V, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () =>
        {
            if (_player.Current != null) _player.SetVideoOpen(!_player.IsVideoOpen);
        });
        Add(VirtualKey.F, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, ToggleFocus);
        Add((VirtualKey)188, VirtualKeyModifiers.Control, () => OpenSettings()); // Ctrl+, (VK_OEM_COMMA)
        Add(VirtualKey.Left, VirtualKeyModifiers.Menu, () => _navigator.Back());
        Add(VirtualKey.F1, VirtualKeyModifiers.None, () => _ = ShowShortcutsAsync());
        Add(VirtualKey.Escape, VirtualKeyModifiers.None, () =>
        {
            if (_player.IsVideoOpen) _player.SetVideoOpen(false);
        });

        void Add(VirtualKey key, VirtualKeyModifiers modifiers, Action action)
        {
            var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
            accelerator.Invoked += (_, e) =>
            {
                e.Handled = true;
                action();
            };
            _root.KeyboardAccelerators.Add(accelerator);
        }
    }

    private bool _shortcutsOpen;

    /// <summary>F1: 단축키를 한 장에 모은 창 (Mac 도움말 › 키보드 단축키)</summary>
    private async Task ShowShortcutsAsync()
    {
        if (_shortcutsOpen || _root.XamlRoot == null) return;
        _shortcutsOpen = true;
        var rows = new (string Key, string What)[]
        {
            ("Space", "재생 / 일시정지"),
            ("Ctrl+← / Ctrl+→", "이전 곡 / 다음 곡"),
            ("Ctrl+↑ / Ctrl+↓", "볼륨 높이기 / 낮추기"),
            ("Ctrl+F", "검색"),
            ("Ctrl+1–4", "홈 · 둘러보기 · 보관함 · 기록"),
            ("Alt+←", "뒤로"),
            ("F5", "새로고침"),
            ("Ctrl+Shift+L", "가사"),
            ("Ctrl+Shift+U", "재생목록"),
            ("Ctrl+Shift+V", "영상 보기"),
            ("Ctrl+Shift+F", "집중 모드"),
            ("F11 (집중 모드)", "전체화면"),
            ("Esc", "영상 닫기 · 전체화면 끝내기"),
            ("Ctrl+,", "설정"),
        };
        var grid = new Grid { ColumnSpacing = 24, RowSpacing = 8, ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) } } };
        for (var i = 0; i < rows.Length; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var key = Ui.Text(rows[i].Key, 13, FontWeights.SemiBold);
            Grid.SetRow(key, i);
            grid.Children.Add(key);
            var what = Ui.Text(rows[i].What, 13, FontWeights.Normal, Theme.TextSecondary);
            Grid.SetRow(what, i);
            Grid.SetColumn(what, 1);
            grid.Children.Add(what);
        }
        var dialog = new ContentDialog
        {
            XamlRoot = _root.XamlRoot,
            Title = "키보드 단축키",
            Content = grid,
            CloseButtonText = "닫기",
            RequestedTheme = ElementTheme.Dark,
        };
        try
        {
            await dialog.ShowAsync();
        }
        finally
        {
            _shortcutsOpen = false;
        }
    }
}
