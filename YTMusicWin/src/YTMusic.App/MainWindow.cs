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
    private readonly Border _videoArt = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly QueuePanel _panel;
    private readonly Border _panelShadow = new() { Background = Theme.Black(0.35), Visibility = Visibility.Collapsed };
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
    private string? _videoArtFor;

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

        _body = new Grid
        {
            Margin = new Thickness(Theme.Gutter, 0, Theme.Gutter, 0),
            ColumnSpacing = Theme.Gutter,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(Theme.SidebarWidth) },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = new GridLength(0) },
            },
        };
        Grid.SetRow(_body, 1);
        _root.Children.Add(_body);
        _body.Children.Add(BuildSidebar());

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
        Grid.SetRow(_playerBar, 2);
        _root.Children.Add(_playerBar);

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
        sidebar.Children.Add(_navList);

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
        foreach (var child in _navList.Children.OfType<Border>())
        {
            var selected = child.Tag is SidebarSection section && section == _navigator.Section;
            child.Background = selected ? Theme.Fill : Theme.Transparent;
            // Mac 사이드바처럼 고른 칸은 채운 아이콘 (house → house.fill)
            if (child.Tag is SidebarSection tagged && child.Child is StackPanel { Children: [FrameworkElement icon, ..] })
                Ui.SetIcon(icon, tagged.IconGlyph(selected));
        }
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

        // 들어가면 오른쪽에서, 뒤로 가면 왼쪽에서, 섹션을 바꾸면 제자리에서 떠오르며
        page.Transitions = [new EntranceThemeTransition { FromHorizontalOffset = direction * 80, FromVerticalOffset = direction == 0 ? 16 : 0 }];
        _pageHost.Children.Clear();
        _pageHost.Children.Add(page);
        _currentPage = page;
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
        UpdateVideoStage();
    }

    /// <summary>패널 폭과 자리: 본문이 560보다 좁아지면 본문 옆이 아니라 본문 위에 띄운다 (Mac panelLayout)</summary>
    private void LayoutPanel()
    {
        var room = _body.ActualWidth - Theme.SidebarWidth - Theme.Gutter * 2;
        var width = Math.Min(360, Math.Max(300, room - MinMainWidth));
        var overlays = room - width < MinMainWidth;
        var show = ShowsPanel;

        if (_panelOverlays != overlays || (_panel.Parent == null) == show)
        {
            // 자리를 옮긴다 (옆 칸 ↔ 본문 위)
            (_panel.Parent as Panel)?.Children.Remove(_panel);
            (_panelShadow.Parent as Panel)?.Children.Remove(_panelShadow);
            _panelOverlays = overlays;
            if (show)
            {
                _panel.Transitions = [new EntranceThemeTransition { FromHorizontalOffset = 120 }];
                if (overlays)
                {
                    _panelShadow.Visibility = Visibility.Visible;
                    _main.Children.Add(_panelShadow);
                    _main.Children.Add(_panel);
                }
                else
                {
                    Grid.SetColumn(_panel, 2);
                    _body.Children.Add(_panel);
                }
            }
        }
        var column = show && !overlays ? width : 0;
        if (Math.Abs(_body.ColumnDefinitions[2].Width.Value - column) > 0.5) _body.ColumnDefinitions[2].Width = new GridLength(column);
        if (overlays)
        {
            _panel.Width = 340;
            _panel.HorizontalAlignment = HorizontalAlignment.Right;
            _panelShadow.Width = 340 + 24;
            _panelShadow.HorizontalAlignment = HorizontalAlignment.Right;
            _panelShadow.CornerRadius = new CornerRadius(Theme.PanelRadius);
        }
        else
        {
            _panel.Width = double.NaN;
            _panel.HorizontalAlignment = HorizontalAlignment.Stretch;
        }
    }

    private void TogglePanel(PanelTab tab)
    {
        if (_player.Current == null) return;
        _player.TogglePanel(tab);
    }

    // MARK: Video

    private void BuildVideoStage()
    {
        _videoStage.Children.Add(_videoArt);
        var close = Ui.CircleButton(Glyph.ChevronDown, "영상 닫기 (Esc)", 36, () => _player.SetVideoOpen(false), filled: true);
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.VerticalAlignment = VerticalAlignment.Top;
        close.Margin = new Thickness(0, 16, 16, 0);
        Canvas.SetZIndex(close, 2);
        _videoStage.Children.Add(close);
        _videoStage.SizeChanged += (_, _) => UpdateVideoStage();
    }

    /// <summary>
    /// 영상 보기: 본문을 검은 무대로 덮고, 숨어 있던 재생 웹뷰를 가운데 16:9 틀로 보이게 한다 (같은 플레이어라 소리가 끊기지 않는다).
    /// 웹뷰를 다른 부모로 옮기지 않고 같은 자리에서 크기·순서만 바꾼다 (WebView2는 부모를 바꾸면 다시 만들어질 수 있다).
    /// 영상이 없는 곡은 큰 아트를 보여 준다.
    /// </summary>
    private void UpdateVideoStage()
    {
        var open = _player.IsVideoOpen && _player.Current != null;
        _videoStage.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        Canvas.SetZIndex(_videoStage, open ? 2 : 0);
        var view = _web.View;
        var hasVideo = open && _player.Current?.VideoVersionId != null;
        if (hasVideo)
        {
            var availableWidth = Math.Max(160, _main.ActualWidth - 96);
            var availableHeight = Math.Max(90, _main.ActualHeight - 120);
            var width = Math.Min(availableWidth, availableHeight * 16 / 9);
            view.Width = width;
            view.Height = width * 9 / 16;
            view.HorizontalAlignment = HorizontalAlignment.Center;
            view.VerticalAlignment = VerticalAlignment.Center;
            view.Opacity = 1;
            view.IsHitTestVisible = true;
            Canvas.SetZIndex(view, 3);
            _videoArt.Visibility = Visibility.Collapsed;
        }
        else
        {
            view.Width = 2;
            view.Height = 2;
            view.HorizontalAlignment = HorizontalAlignment.Left;
            view.VerticalAlignment = VerticalAlignment.Top;
            view.Opacity = 0;
            view.IsHitTestVisible = false;
            Canvas.SetZIndex(view, 0);
            if (open && _player.Current is { } track)
            {
                var size = Math.Max(120, Math.Min(_main.ActualWidth, _main.ActualHeight) - 160);
                _videoArt.Width = size;
                _videoArt.Height = size;
                // 곡이 바뀔 때만 그림을 새로 받는다 (재생 상태는 0.25초마다 바뀐다)
                if (_videoArtFor != track.VideoId)
                {
                    _videoArtFor = track.VideoId;
                    var art = Ui.Art(JsonPath.Resized(track.ThumbnailUrl, 600) ?? track.ThumbnailUrl, size, size, 12);
                    _videoArt.CornerRadius = art.CornerRadius;
                    _videoArt.Background = art.Background;
                }
                _videoArt.Visibility = Visibility.Visible;
            }
        }
        // 떠 있는 패널은 영상 위에
        if (_panel.Parent == _main) Canvas.SetZIndex(_panel, 4);
        if (_panelShadow.Parent == _main) Canvas.SetZIndex(_panelShadow, 4);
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
