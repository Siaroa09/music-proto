using System.Runtime.InteropServices;
using System.Text;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Win32;
using Windows.Graphics;
using Windows.UI;
using YTMusic.Core;

namespace YTMusic.App;

/// <summary>
/// 작업 표시줄 플레이어 (Mac 노치 플레이어 대신). Windows 11 작업 표시줄에만 얹는다 (Windows 10에서는 쓰지 않는다).
/// 작은 알약 창: 아트 · 제목/아티스트 · 이전 · 재생 · 다음 · 집중 모드, 아래 가장자리에 2px 진행 선.
/// - 자리: 작업 표시줄 단추가 가운데 정렬이면 왼쪽 끝(거기 있는 위젯·날씨 단추는 처음 한 번 끈다),
///   왼쪽 정렬이면 오른쪽 끝(알림 영역 바로 왼쪽). 정렬·위젯·테마는 2초마다 다시 읽는다.
/// - 색: 작업 표시줄 테마(밝음/어두움)를 따라 아크릴 바탕·글자·단추 색을 바꿔서 작업 표시줄의 일부처럼 보이게 한다.
/// - 곡이 있을 때만 보인다. 전체화면 앱이 앞에 있거나 자동 숨기기로 작업 표시줄이 내려가 있으면 같이 숨는다.
/// - 눌러도 앞으로 오지 않는 창(WS_EX_NOACTIVATE)이라, 다른 앱에서 일하다 눌러도 그 앱에 머문다 (Mac 노치의 비활성 패널과 같다).
/// - 작업 표시줄은 누를 때마다 자기를 맨 위로 올리므로, 0.5초마다 우리 창이 작업 표시줄 아래로 내려갔는지 보고 다시 올린다.
///   같은 타이머가 작업 표시줄·알림 영역 크기와 자리(아이콘 수, 배율, 탐색기 다시 시작)도 따라간다.
/// - 아래쪽 작업 표시줄만 다룬다 (Windows 11 작업 표시줄은 아래에만 있다). 못 찾으면 작업 영역 오른쪽 아래 구석에 띄운다.
/// </summary>
public static class TaskbarPlayer
{
    private static PlayerController? _player;
    private static Action? _showMainWindow;
    private static Action? _toggleFocus;
    private static DispatcherQueue? _dispatcher;
    private static PillWindow? _window;
    /// AppSettings.TaskbarPlayer를 player.Changed(1초에 네 번쯤)마다 읽지 않으려고 들고 있는 값
    private static bool _enabled;
    /// 창을 만들거나 그리다 실패하면 설정을 다시 바꿀 때까지 쉬다 (1초에 네 번 다시 시도하며 같은 오류를 내지 않게)
    private static bool _failed;

    /// <summary>Windows 11(빌드 22000 이상)에서만 쓴다. Windows 10 작업 표시줄은 모양과 자리 규칙이 달라 지원하지 않는다.</summary>
    public static bool IsSupported { get; } = Environment.OSVersion.Version.Build >= 22000;

    /// <summary>메인 창이 만들어질 때 UI 스레드에서 부른다. 설정(작업 표시줄 플레이어 켜기)이 바뀌면 알아서 따라간다.</summary>
    public static void Install(PlayerController player, Action showMainWindow, Action toggleFocus)
    {
        Uninstall();
        if (!IsSupported) return;
        _player = player;
        _showMainWindow = showMainWindow;
        _toggleFocus = toggleFocus;
        _dispatcher = DispatcherQueue.GetForCurrentThread();
        _enabled = AppSettings.TaskbarPlayer;
        _failed = false;
        AppSettings.Changed += OnSettingChanged;
        player.Changed += OnPlayerChanged;
        OnPlayerChanged();
    }

    /// <summary>메인 창이 닫힐 때 부른다. 숨은 창이라도 남아 있으면 WinUI 앱이 끝나지 않는다.</summary>
    public static void Uninstall()
    {
        AppSettings.Changed -= OnSettingChanged;
        if (_player != null) _player.Changed -= OnPlayerChanged;
        CloseWindow();
        _player = null;
        _showMainWindow = null;
        _toggleFocus = null;
        _dispatcher = null;
    }

    private static void OnSettingChanged(string key)
    {
        if (key != "taskbarPlayer") return;
        if (_dispatcher is { HasThreadAccess: false } dispatcher)
        {
            dispatcher.TryEnqueue(() => OnSettingChanged(key));
            return;
        }
        if (_player == null) return;
        _enabled = AppSettings.TaskbarPlayer;
        _failed = false;
        if (!_enabled)
        {
            CloseWindow();
            RestoreWidgets();
        }
        else if (_window == null) OnPlayerChanged();
        else _window.PlaceNow();
    }

    // MARK: 위젯 (가운데 정렬일 때 왼쪽 끝 자리)

    /// <summary>
    /// 가운데 정렬 작업 표시줄의 왼쪽 끝은 위젯(날씨) 단추 자리라, 플레이어를 거기 두려고 처음 한 번 끈다.
    /// 한 번만 한다: 사용자가 다시 켜면 그 뜻을 따르고 플레이어는 오른쪽 끝으로 간다. 플레이어를 끄면 다시 켠다.
    /// Windows가 막으면(일부 버전은 앱이 이 설정을 못 바꾼다) "blocked"로 적어 두고 설정 창이 직접 끄는 길을 알려 준다.
    /// </summary>
    private static void HideWidgetsOnce()
    {
        if (AppSettings.TaskbarWidgets != "") return;
        AppSettings.TaskbarWidgets = "trying";
        var dispatcher = _dispatcher;
        _ = Task.Run(() =>
        {
            var hidden = TaskbarShell.TrySetWidgets(false);
            dispatcher?.TryEnqueue(() =>
            {
                AppSettings.TaskbarWidgets = hidden ? "hidden" : "blocked";
                _window?.RefreshShellState();
                _window?.PlaceNow();
            });
        });
    }

    /// <summary>앱이 끈 위젯을 다시 켠다 (작업 표시줄 플레이어를 껐을 때)</summary>
    private static void RestoreWidgets()
    {
        var state = AppSettings.TaskbarWidgets;
        AppSettings.TaskbarWidgets = "";
        if (state == "hidden") _ = Task.Run(() => TaskbarShell.TrySetWidgets(true));
    }

    private static void OnPlayerChanged()
    {
        if (_dispatcher is { HasThreadAccess: false } dispatcher)
        {
            dispatcher.TryEnqueue(OnPlayerChanged);
            return;
        }
        if (_player is not { } player || !_enabled || _failed) return;
        // 어떤 이유로든 창이 닫혀 버렸으면 새로 만든다
        if (_window is { IsClosed: true }) _window = null;
        // player.Changed의 다른 구독자(재생 막대 등)까지 오류가 번지지 않게 여기서 잡는다
        try
        {
            if (_window == null)
            {
                // 창은 첫 곡이 생길 때 만든다 (곡 없이 켜 둔 앱은 창 하나만큼 가볍다)
                if (player.Current == null) return;
                _window = new PillWindow(player, () => _showMainWindow?.Invoke(), () => _toggleFocus?.Invoke());
            }
            _window.Update();
        }
        catch (Exception error)
        {
            System.Diagnostics.Debug.WriteLine($"작업 표시줄 플레이어를 띄우지 못했어요: {error}");
            _failed = true;
            CloseWindow();
        }
    }

    private static void CloseWindow()
    {
        var window = _window;
        _window = null;
        try
        {
            window?.Shutdown();
        }
        catch (Exception error)
        {
            System.Diagnostics.Debug.WriteLine($"작업 표시줄 플레이어를 닫지 못했어요: {error}");
        }
    }

    /// <summary>작업 표시줄 위에 얹히는 알약 창</summary>
    private sealed class PillWindow : Window
    {
        private const double PillWidth = 300;
        /// 알림 영역(또는 화면 왼쪽 끝)과 띄우는 틈
        private const double EdgeGap = 8;
        private const double ArtSize = 28;
        /// 알약 모서리. Windows 11이 창에 줄 수 있는 둥근 모서리는 8px뿐이라, 네모난 창 안에 이 모양을 직접 그리고
        /// 창의 네 귀퉁이는 바로 옆 작업 표시줄 색으로 칠한다(투명 SystemBackdrop으로 바탕을 투명하게 해 봤는데 귀퉁이가 흰색·검은색으로 칠해졌다).
        /// 안쪽 모양은 바깥 곡선과 같은 중심을 갖게 (바깥 반지름 - 안쪽으로 들어온 거리) 깎는다.
        private const double PillRadius = 16;
        private static readonly Color Ink = ColorHelper.FromArgb(255, 0x1A, 0x1A, 0x1A);

        private readonly PlayerController _player;
        private readonly AppWindow _appWindow;
        private readonly IntPtr _hwnd;
        private readonly DispatcherQueueTimer _timer;

        // 작업 표시줄 테마(밝음/어두움)를 따르는 색. 붓은 그대로 두고 색만 바꿔서, 테마가 바뀌어도 화면을 다시 만들지 않는다.
        private readonly SolidColorBrush _text = new();
        private readonly SolidColorBrush _textSecondary = new();
        private readonly SolidColorBrush _hover = new();
        private readonly SolidColorBrush _pressed = new();
        private readonly SolidColorBrush _disc = new();
        private readonly SolidColorBrush _discHover = new();
        private readonly SolidColorBrush _discPressed = new();
        private readonly SolidColorBrush _onDisc = new();
        private readonly SolidColorBrush _track = new();
        /// 알약 바탕·가는 테두리
        private readonly SolidColorBrush _fill = new();
        private readonly SolidColorBrush _stroke = new();
        /// 곡이 바뀌면 3초 동안 바탕이 살짝 밝아진다 (Mac 노치가 잠깐 펼쳐 제목을 보여 주는 것 대신)
        private readonly SolidColorBrush _peekFill = new();
        /// 창 귀퉁이(알약 바깥): 바로 옆 작업 표시줄에서 읽은 색
        private readonly SolidColorBrush _base = new();

        private readonly Border _shell;
        private readonly Grid _root;
        private readonly Border _art = new()
        {
            Width = ArtSize,
            Height = ArtSize,
            CornerRadius = new CornerRadius(PillRadius - 6), // 바깥에서 6 들어와 있다
            VerticalAlignment = VerticalAlignment.Center,
        };
        private readonly TextBlock _title;
        private readonly TextBlock _artist;
        private readonly Button _playButton;
        private readonly FrameworkElement _playIcon;
        private readonly Button _nextButton;
        private readonly FrameworkElement _nextIcon;
        private readonly Border _progress;

        // 작업 표시줄 (탐색기가 다시 시작되면 핸들이 바뀌어서 그때마다 다시 찾는다)
        private IntPtr _taskbar;
        private IntPtr _tray;
        private ShellInterop.RECT _lastBar;
        private uint _edge = ShellInterop.ABE_BOTTOM;
        private bool _autoHide;
        // 작업 표시줄 설정 (2초마다 다시 읽는다)
        private bool? _light;
        private bool _sampled;
        private bool _centered = true;
        private bool _widgetsShown;
        private int _ticks;

        // 상태
        private RectInt32 _placed;
        private bool _hasPlaced;
        private string? _shownVideoId;
        private bool? _shownPlaying;
        private bool? _shownHasNext;
        private int _peekGeneration;
        private bool _closed;

        public PillWindow(PlayerController player, Action showMainWindow, Action toggleFocus)
        {
            _player = player;
            Title = "Music Proto — 작업 표시줄 플레이어";
            _appWindow = AppWindow;
            _hwnd = ShellInterop.MakeFloatingPanel(this, activates: false);
            ShellInterop.ClearWindowShape(_hwnd);
            _art.Background = _track;

            // 아트 + 제목/아티스트: 누르면 앱을 연다
            _title = Ui.Text("", 12, FontWeights.SemiBold, _text);
            _title.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
            _title.LineHeight = 16;
            _artist = Ui.Text("", 11, FontWeights.Normal, _textSecondary);
            _artist.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
            _artist.LineHeight = 14;
            var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _title, _artist } };
            var nowPlaying = new Grid
            {
                ColumnSpacing = 10,
                Padding = new Thickness(2, 0, 8, 0),
                ColumnDefinitions =
                {
                    new ColumnDefinition { Width = GridLength.Auto },
                    new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                },
            };
            nowPlaying.Children.Add(_art);
            Grid.SetColumn(titles, 1);
            nowPlaying.Children.Add(titles);
            var open = Ui.Pressable(nowPlaying, showMainWindow, radius: PillRadius - 4, hover: _hover);
            open.Margin = new Thickness(4, 4, 2, 4);
            ToolTipService.SetToolTip(open, "Music Proto 열기");
            AutomationProperties.SetName(open, "Music Proto 열기");

            // 단추: 작업 표시줄 단추처럼 둥근 네모에 옅은 바탕이 올라온다. 재생만 꽉 찬 원으로 무게를 준다.
            var previous = ControlButton(Glyph.Previous, "이전 곡", player.Previous, out _);
            _playIcon = Ui.Icon(Glyph.Play, 12, _onDisc);
            _playButton = new Button
            {
                Content = _playIcon,
                Width = 28,
                Height = 28,
                Margin = new Thickness(2, 0, 2, 0),
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(14),
                Background = _disc,
                BorderThickness = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center,
                AllowFocusOnInteraction = false,
                IsTabStop = false,
            };
            _playButton.Resources["ButtonBackgroundPointerOver"] = _discHover;
            _playButton.Resources["ButtonBackgroundPressed"] = _discPressed;
            _playButton.Click += (_, _) => player.TogglePlayPause();
            ToolTipService.SetToolTip(_playButton, "재생");
            AutomationProperties.SetName(_playButton, "재생");
            _nextButton = ControlButton(Glyph.Next, "다음 곡", player.Next, out _nextIcon);
            var focus = ControlButton(Glyph.FullScreen, "집중 모드", toggleFocus, out var focusIcon, 12);
            Ui.SetIconBrush(focusIcon, _textSecondary);
            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 4, 0),
                Children = { previous, _playButton, _nextButton, focus },
            };

            // 진행 선: 아래 가장자리 안쪽에 옅은 바탕 위로 빨간 선 (둥근 모서리 곡선 안쪽에서 시작하고 끝난다)
            _progress = new Border
            {
                Width = 0,
                Background = Theme.Accent,
                CornerRadius = new CornerRadius(1),
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            var progressTrack = new Grid
            {
                Height = 2,
                Margin = new Thickness(PillRadius, 0, PillRadius, 2),
                CornerRadius = new CornerRadius(1),
                Background = _track,
                VerticalAlignment = VerticalAlignment.Bottom,
                IsHitTestVisible = false,
                Children = { _progress },
            };

            _root = new Grid
            {
                ColumnDefinitions =
                {
                    new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                    new ColumnDefinition { Width = GridLength.Auto },
                },
            };
            _root.Children.Add(open);
            Grid.SetColumn(buttons, 1);
            _root.Children.Add(buttons);
            Grid.SetColumnSpan(progressTrack, 2);
            _root.Children.Add(progressTrack);
            progressTrack.SizeChanged += (_, _) => UpdateProgress();

            // 알약: 반투명 바탕(아래 작업 표시줄 색이 비친다) + 가는 테두리. 둘레는 작업 표시줄 색으로 채워 둥근 모서리만 보이게.
            _shell = new Border
            {
                Background = _fill,
                BorderBrush = _stroke,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(PillRadius),
                Child = _root,
            };
            if (new Windows.UI.ViewManagement.UISettings().AnimationsEnabled)
            {
                _shell.BackgroundTransition = new BrushTransition { Duration = TimeSpan.FromMilliseconds(250) };
            }
            Content = new Grid { Background = _base, Children = { _shell } };
            RefreshShellState();

            _timer = DispatcherQueue.CreateTimer();
            _timer.Interval = TimeSpan.FromMilliseconds(500);
            _timer.IsRepeating = true;
            _timer.Tick += OnTick;
            Closed += (_, _) =>
            {
                _closed = true;
                _timer.Stop();
            };
        }

        /// 32×32 단추: 포인터를 올리면 옅은 동그란 바탕
        private Button ControlButton(string glyph, string label, Action action, out FrameworkElement icon, double glyphSize = 13)
        {
            icon = Ui.Icon(glyph, glyphSize, _text);
            var button = new Button
            {
                Content = icon,
                Width = 32,
                Height = 32,
                Padding = new Thickness(0),
                // 둥근 알약 안이라 단추 바탕도 동그랗게
                CornerRadius = new CornerRadius(16),
                Background = Theme.Transparent,
                BorderThickness = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center,
                // 포커스를 받을 일이 없는 창이라 포커스 테두리도 필요 없다
                AllowFocusOnInteraction = false,
                IsTabStop = false,
            };
            button.Resources["ButtonBackgroundPointerOver"] = _hover;
            button.Resources["ButtonBackgroundPressed"] = _pressed;
            // 못 누를 때(다음 곡 없음) 회색 바탕이 생기지 않게
            button.Resources["ButtonBackgroundDisabled"] = Theme.Transparent;
            ToolTipService.SetToolTip(button, label);
            AutomationProperties.SetName(button, label);
            button.Click += (_, _) => action();
            return button;
        }

        /// <summary>작업 표시줄 테마·정렬·위젯을 다시 읽는다 (레지스트리 값 몇 개라 싸다)</summary>
        public void RefreshShellState()
        {
            ApplyTheme(TaskbarShell.IsLight());
            _centered = TaskbarShell.IsCentered();
            _widgetsShown = TaskbarShell.WidgetsShown();
            SampleTaskbarColor();
        }

        /// <summary>
        /// 창 귀퉁이를 칠할 작업 표시줄 색을 알약 바로 옆(빈 작업 표시줄)에서 읽는다. 테마·배경 화면이 바뀌면 2초 안에 따라간다.
        /// 오른쪽 끝에 있으면 왼쪽 옆, 왼쪽 끝에 있으면 오른쪽 옆을 읽는다 (둘 다 단추가 없는 자리다).
        /// </summary>
        private void SampleTaskbarColor()
        {
            if (!_hasPlaced || !_appWindow.IsVisible || _lastBar.Width <= 0) return;
            var gap = Math.Max(4, _placed.Height / 8);
            var x = _placed.X > _lastBar.Left + _lastBar.Width / 2 ? _placed.X - gap : _placed.X + _placed.Width + gap;
            var top = ShellInterop.SampleScreen(x, _placed.Y + gap);
            var bottom = ShellInterop.SampleScreen(x, _placed.Y + _placed.Height - gap);
            if (top is not { } a || bottom is not { } b) return;
            var color = ColorHelper.FromArgb(255, (byte)((a.R + b.R) / 2), (byte)((a.G + b.G) / 2), (byte)((a.B + b.B) / 2));
            _sampled = true;
            if (_base.Color != color) _base.Color = color;
        }

        /// 작업 표시줄 테마에 맞춘 색
        private void ApplyTheme(bool light)
        {
            if (_light == light) return;
            _light = light;
            var ink = light ? Ink : Colors.White;
            _text.Color = ink;
            // 보조 글자: 밝은 알약(#FAFAFA) 위 약 5:1, 어두운(#2B2B2B) 위 약 8:1
            _textSecondary.Color = Alpha(ink, light ? 0.64 : 0.72);
            _hover.Color = Alpha(ink, light ? 0.06 : 0.08);
            _pressed.Color = Alpha(ink, light ? 0.035 : 0.05);
            _disc.Color = ink;
            _discHover.Color = Alpha(ink, 0.86);
            _discPressed.Color = Alpha(ink, 0.72);
            _onDisc.Color = light ? Colors.White : Ink;
            _track.Color = Alpha(ink, light ? 0.1 : 0.14);
            // 작업 표시줄 위에 반투명하게 얹힌 것처럼: 밝으면 하얗게, 어두우면 살짝 밝게 떠 보인다
            _fill.Color = light ? ColorHelper.FromArgb(200, 255, 255, 255) : ColorHelper.FromArgb(20, 255, 255, 255);
            _peekFill.Color = light ? ColorHelper.FromArgb(250, 255, 255, 255) : ColorHelper.FromArgb(36, 255, 255, 255);
            _stroke.Color = light ? ColorHelper.FromArgb(18, 0, 0, 0) : ColorHelper.FromArgb(26, 255, 255, 255);
            // 작업 표시줄 색을 읽기 전까지 쓸 Windows 11 기본 작업 표시줄 색
            if (!_sampled) _base.Color = light ? ColorHelper.FromArgb(255, 0xEE, 0xEE, 0xEE) : ColorHelper.FromArgb(255, 0x1C, 0x1C, 0x1C);
            _shell.RequestedTheme = light ? ElementTheme.Light : ElementTheme.Dark; // 툴팁도 같은 테마로
        }

        private static Color Alpha(Color color, double opacity) => ColorHelper.FromArgb((byte)Math.Round(opacity * 255), color.R, color.G, color.B);

        public bool IsClosed => _closed;

        public void Shutdown()
        {
            if (_closed) return;
            _closed = true;
            _timer.Stop();
            Close();
        }

        // MARK: 재생 상태 따라가기

        /// player.Changed마다 (1초에 네 번쯤). 바뀐 것만 다시 그린다.
        public void Update()
        {
            if (_closed) return;
            var track = _player.Current;
            if (track == null)
            {
                // 곡이 없으면 숨고 타이머도 멈춘다 (다음 곡이 생기면 player.Changed가 다시 깨운다)
                _timer.Stop();
                HideNow();
                _shownVideoId = null;
                return;
            }
            if (track.VideoId != _shownVideoId) ShowTrack(track);

            var playing = _player.IsPlaying;
            if (playing != _shownPlaying)
            {
                _shownPlaying = playing;
                Ui.SetIcon(_playIcon, playing ? Glyph.Pause : Glyph.Play);
                // 재생 삼각형은 살짝 오른쪽에 둬야 가운데로 보인다
                _playIcon.Margin = new Thickness(playing ? 0 : 1.5, 0, 0, 0);
                var label = playing ? "일시정지" : "재생";
                ToolTipService.SetToolTip(_playButton, label);
                AutomationProperties.SetName(_playButton, label);
            }
            var hasNext = _player.HasNext;
            if (hasNext != _shownHasNext)
            {
                _shownHasNext = hasNext;
                _nextButton.IsEnabled = hasNext;
                _nextIcon.Opacity = hasNext ? 1 : 0.35;
            }

            if (!_timer.IsRunning)
            {
                _timer.Start();
                Place(); // 처음 보일 때는 타이머를 기다리지 않는다
            }
            UpdateProgress();
        }

        private void ShowTrack(QueueTrack track)
        {
            var peek = _shownVideoId != null;
            _shownVideoId = track.VideoId;
            // 노래든 뮤직비디오든 정사각형으로 가운데를 잘라 보여 준다 (단추 줄과 리듬이 맞게)
            _art.Background = track.ThumbnailUrl is Uri url
                ? Ui.Art(JsonPath.Resized(url, 120), ArtSize, ArtSize, 4).Background
                : _track;
            _title.Text = track.Title;
            _artist.Text = track.Artist;
            if (peek) _ = PeekAsync();
        }

        private async Task PeekAsync()
        {
            var generation = ++_peekGeneration;
            _shell.Background = _peekFill;
            await Task.Delay(3000);
            if (_closed || generation != _peekGeneration) return;
            _shell.Background = _fill;
        }

        /// 아래 진행 선. 보이는 동안만 그린다 (숨어 있으면 아무것도 하지 않는다).
        private void UpdateProgress()
        {
            if (_closed || !_appWindow.IsVisible || _progress.Parent is not FrameworkElement track) return;
            var duration = _player.Duration;
            var fraction = duration > 0 ? Math.Clamp(_player.EstimatedTime() / duration, 0, 1) : 0;
            var width = Math.Round(track.ActualWidth * fraction);
            if (_progress.Width != width) _progress.Width = width;
        }

        /// 0.5초마다: 자리 다시 재기 + 작업 표시줄 위로 다시 올리기, 2초마다 작업 표시줄 설정 다시 읽기. 곡이 있는 동안만 돈다.
        /// 전체화면·자동 숨기기로 숨어 있을 때도 돌아야 다시 나타날 때를 안다 (진행 선은 그때 그리지 않는다).
        private void OnTick(DispatcherQueueTimer sender, object args)
        {
            if (_closed) return;
            try
            {
                if (_player.Current == null)
                {
                    sender.Stop();
                    HideNow();
                    return;
                }
                if (++_ticks % 4 == 0) RefreshShellState();
                Place();
                if (_player.IsPlaying) UpdateProgress();
            }
            catch (Exception error)
            {
                // 탐색기가 다시 시작되는 순간 등. 다음 틱에 다시 잰다.
                System.Diagnostics.Debug.WriteLine($"작업 표시줄 플레이어 자리를 잡지 못했어요: {error.Message}");
            }
        }

        // MARK: 자리

        /// 지금 바로 자리를 다시 잡는다 (설정을 바꿨거나 위젯을 끈 뒤)
        public void PlaceNow()
        {
            if (_closed || _player.Current == null) return;
            try
            {
                Place();
            }
            catch (Exception error)
            {
                System.Diagnostics.Debug.WriteLine($"작업 표시줄 플레이어 자리를 잡지 못했어요: {error.Message}");
            }
        }

        private void Place()
        {
            if (_closed) return;
            if (ComputeTarget() is not { } target)
            {
                HideNow();
                return;
            }
            var rect = target.Rect;
            if (!_hasPlaced || rect.X != _placed.X || rect.Y != _placed.Y || rect.Width != _placed.Width || rect.Height != _placed.Height)
            {
                _appWindow.MoveAndResize(rect);
                _placed = rect;
                _hasPlaced = true;
                _ = DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, SampleTaskbarColor);
                // 작업 표시줄이 낮으면(작은 단추 설정) 아티스트 줄을 뺀다
                _artist.Visibility = rect.Height / target.Scale >= 30 ? Visibility.Visible : Visibility.Collapsed;
            }
            // WinUI가 창 스타일을 다시 쓰는 경우에 대비해 (한 번 읽기라 싸다)
            ShellInterop.AddExtendedStyle(_hwnd, ShellInterop.WS_EX_TOOLWINDOW | ShellInterop.WS_EX_NOACTIVATE, ShellInterop.WS_EX_APPWINDOW);
            ShellInterop.RemoveFrame(_hwnd);
            if (!_appWindow.IsVisible)
            {
                // 보이되 앞으로 가져오지 않는다 (지금 쓰고 있는 앱의 포커스를 뺏지 않게)
                _appWindow.Show(false);
                // 보일 때 창 속성을 다시 쓰는 경우가 있어 모서리·테두리를 한 번 더
                ShellInterop.ClearWindowShape(_hwnd);
                UpdateProgress();
            }
            KeepAboveTaskbar();
        }

        private void HideNow()
        {
            if (_appWindow.IsVisible) _appWindow.Hide();
        }

        /// 놓을 자리 (실제 화소). null이면 숨긴다.
        private (RectInt32 Rect, double Scale)? ComputeTarget()
        {
            RefreshHandles();
            ShellInterop.RECT bar = default;
            ShellInterop.RECT? screen = null;
            if (_taskbar != IntPtr.Zero && ShellInterop.GetWindowRect(_taskbar, out bar) && bar.Width > 0 && bar.Height > 0)
            {
                screen = ShellInterop.MonitorBounds(_taskbar);
                if (screen is { } monitor) ReadTaskbarState(bar, monitor);
            }
            else
            {
                _autoHide = false;
            }
            if (ForegroundIsFullScreen()) return null;
            if (screen is { } bounds)
            {
                var dpi = ShellInterop.GetDpiForWindow(_taskbar);
                var scale = dpi > 0 ? dpi / 96.0 : 1;
                // 자동 숨기기: 작업 표시줄이 화면 밖으로 물러나 있으면(가장자리 2px만 남는다) 같이 숨는다
                if (_autoHide && VisibleArea(bar, bounds) * 2 < (long)bar.Width * bar.Height) return null;
                if (_edge == ShellInterop.ABE_BOTTOM) return (OnBottomTaskbar(bar, scale), scale);
            }
            return Fallback();
        }

        private RectInt32 OnBottomTaskbar(ShellInterop.RECT bar, double scale)
        {
            // 높이: 작업 표시줄보다 8 작게 (48 → 40). 작은 단추 설정으로 낮아지면 그 높이에 맞춘다.
            var barHeight = bar.Height / scale;
            var heightDip = Math.Max(barHeight - 8, Math.Min(32, barHeight));
            var height = (int)Math.Round(heightDip * scale);
            var width = (int)Math.Round(PillWidth * scale);
            var gap = (int)Math.Round(EdgeGap * scale);
            var y = bar.Top + (bar.Height - height) / 2;
            int x;
            if (_centered && !_widgetsShown)
            {
                // 가운데 정렬: 단추들이 가운데에 모여 있어 왼쪽 끝이 빈다
                x = bar.Left + gap;
            }
            else
            {
                // 왼쪽 정렬(또는 위젯이 왼쪽 끝을 쓰고 있음): 오른쪽 끝, 알림 영역 바로 왼쪽
                if (_centered) HideWidgetsOnce();
                x = RightEnd(bar) - gap - width;
            }
            x = Math.Clamp(x, bar.Left, Math.Max(bar.Left, bar.Right - width));
            return new RectInt32(x, y, width, height);
        }

        /// 알림 영역(TrayNotifyWnd: 숨은 아이콘 단추·아이콘·시계)의 왼쪽 끝
        private int RightEnd(ShellInterop.RECT bar)
        {
            if (_tray != IntPtr.Zero && ShellInterop.GetWindowRect(_tray, out var tray)
                && tray.Width > 0 && tray.Left > bar.Left && tray.Left <= bar.Right)
            {
                return tray.Left;
            }
            return bar.Right;
        }

        /// 작업 표시줄이 위·왼쪽·오른쪽이거나 못 찾았을 때: 작업 영역 오른쪽 아래 구석 바로 위
        private (RectInt32 Rect, double Scale)? Fallback()
        {
            try
            {
                var work = DisplayArea.Primary.WorkArea;
                var dpi = _taskbar != IntPtr.Zero ? ShellInterop.GetDpiForWindow(_taskbar) : 0;
                if (dpi == 0) dpi = ShellInterop.GetDpiForWindow(_hwnd);
                var scale = dpi > 0 ? dpi / 96.0 : 1;
                var width = (int)Math.Round(PillWidth * scale);
                var height = (int)Math.Round(40 * scale);
                var margin = (int)Math.Round(12 * scale);
                return (new RectInt32(work.X + work.Width - width - margin, work.Y + work.Height - height - margin, width, height), scale);
            }
            catch (Exception error) when (error is COMException or InvalidOperationException)
            {
                return null;
            }
        }

        private void RefreshHandles()
        {
            if (_taskbar == IntPtr.Zero || !ShellInterop.IsWindow(_taskbar))
            {
                _taskbar = ShellInterop.FindWindowW("Shell_TrayWnd", null);
                _tray = IntPtr.Zero;
                _lastBar = default;
            }
            if (_taskbar != IntPtr.Zero && (_tray == IntPtr.Zero || !ShellInterop.IsWindow(_tray)))
            {
                _tray = ShellInterop.FindWindowExW(_taskbar, IntPtr.Zero, "TrayNotifyWnd", null);
            }
        }

        /// 자동 숨기기와 붙은 가장자리는 작업 표시줄 자리가 바뀔 때만 다시 묻는다 (SHAppBarMessage는 탐색기에 보내는 메시지다).
        private void ReadTaskbarState(ShellInterop.RECT bar, ShellInterop.RECT screen)
        {
            if (bar.Equals(_lastBar)) return;
            _lastBar = bar;
            var state = new ShellInterop.APPBARDATA { cbSize = (uint)Marshal.SizeOf<ShellInterop.APPBARDATA>(), hWnd = _taskbar };
            _autoHide = ((ulong)ShellInterop.SHAppBarMessage(ShellInterop.ABM_GETSTATE, ref state) & ShellInterop.ABS_AUTOHIDE) != 0;
            var position = new ShellInterop.APPBARDATA { cbSize = (uint)Marshal.SizeOf<ShellInterop.APPBARDATA>(), hWnd = _taskbar };
            if (ShellInterop.SHAppBarMessage(ShellInterop.ABM_GETTASKBARPOS, ref position) != UIntPtr.Zero && position.uEdge <= ShellInterop.ABE_BOTTOM)
            {
                _edge = position.uEdge;
                return;
            }
            // 물어볼 수 없으면 모양으로 짐작한다
            var horizontal = bar.Width >= bar.Height;
            _edge = horizontal
                ? (bar.Top + bar.Bottom > screen.Top + screen.Bottom ? ShellInterop.ABE_BOTTOM : ShellInterop.ABE_TOP)
                : (bar.Left + bar.Right > screen.Left + screen.Right ? ShellInterop.ABE_RIGHT : ShellInterop.ABE_LEFT);
        }

        private static long VisibleArea(ShellInterop.RECT bar, ShellInterop.RECT screen)
        {
            var width = Math.Min(bar.Right, screen.Right) - Math.Max(bar.Left, screen.Left);
            var height = Math.Min(bar.Bottom, screen.Bottom) - Math.Max(bar.Top, screen.Top);
            return width > 0 && height > 0 ? (long)width * height : 0;
        }

        /// 작업 표시줄이 있는 화면을 덮는 앞 창(게임, 동영상 전체화면, 발표)이 있으면 true. 그때는 작업 표시줄도 숨어 있다.
        /// 자동 숨기기일 때만 최대화한 창을 빼고 센다 (그때는 최대화 창도 화면 전체를 덮는다). 자동 숨기기가 아니면
        /// 최대화 창은 작업 표시줄 위에서 끝나서 아래 크기 비교에서 이미 빠진다.
        private bool ForegroundIsFullScreen()
        {
            var foreground = ShellInterop.GetForegroundWindow();
            if (foreground == IntPtr.Zero || foreground == _hwnd || foreground == _taskbar
                || foreground == ShellInterop.GetDesktopWindow() || foreground == ShellInterop.GetShellWindow())
            {
                return false;
            }
            if (ShellInterop.ClassName(foreground) is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return false;
            if ((_autoHide && ShellInterop.IsZoomed(foreground)) || !ShellInterop.GetWindowRect(foreground, out var rect)) return false;
            var monitor = ShellInterop.MonitorFromWindow(foreground, ShellInterop.MONITOR_DEFAULTTONULL);
            if (monitor == IntPtr.Zero) return false;
            var taskbarMonitor = _taskbar != IntPtr.Zero
                ? ShellInterop.MonitorFromWindow(_taskbar, ShellInterop.MONITOR_DEFAULTTONEAREST)
                : ShellInterop.MonitorFromWindow(_hwnd, ShellInterop.MONITOR_DEFAULTTOPRIMARY);
            if (monitor != taskbarMonitor) return false; // 다른 화면의 전체화면은 상관없다
            var info = new ShellInterop.MONITORINFO { cbSize = (uint)Marshal.SizeOf<ShellInterop.MONITORINFO>() };
            if (!ShellInterop.GetMonitorInfoW(monitor, ref info)) return false;
            var screen = info.rcMonitor;
            return rect.Left <= screen.Left && rect.Top <= screen.Top && rect.Right >= screen.Right && rect.Bottom >= screen.Bottom;
        }

        /// 작업 표시줄을 누르면 작업 표시줄이 맨 위 무리(topmost)의 꼭대기로 올라가 우리 창을 덮는다.
        /// z 순서에서 우리 창 위에 작업 표시줄이 있을 때만 다시 올린다 (늘 올리면 다른 "항상 위" 창과 다투게 된다).
        private void KeepAboveTaskbar()
        {
            if (_taskbar == IntPtr.Zero) return;
            var above = ShellInterop.GetWindow(_hwnd, ShellInterop.GW_HWNDPREV);
            for (var steps = 0; above != IntPtr.Zero && steps < 4096; steps++)
            {
                if (above == _taskbar)
                {
                    ShellInterop.SetWindowPos(_hwnd, ShellInterop.HWND_TOPMOST, 0, 0, 0, 0,
                        ShellInterop.SWP_NOMOVE | ShellInterop.SWP_NOSIZE | ShellInterop.SWP_NOACTIVATE | ShellInterop.SWP_NOOWNERZORDER);
                    return;
                }
                above = ShellInterop.GetWindow(above, ShellInterop.GW_HWNDPREV);
            }
        }
    }
}

/// <summary>
/// 작업 표시줄 플레이어와 트레이 아이콘이 같이 쓰는 Win32 호출과 작은 도우미.
/// 앱은 win-x64·win-arm64로만 빌드하므로 64비트 함수(Get/SetWindowLongPtrW)를 바로 부른다.
/// </summary>
internal static class ShellInterop
{
    [StructLayout(LayoutKind.Sequential)]
    public struct RECT : IEquatable<RECT>
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public readonly int Width => Right - Left;
        public readonly int Height => Bottom - Top;
        public readonly bool Equals(RECT other) => Left == other.Left && Top == other.Top && Right == other.Right && Bottom == other.Bottom;
        public override readonly bool Equals(object? obj) => obj is RECT other && Equals(other);
        public override readonly int GetHashCode() => HashCode.Combine(Left, Top, Right, Bottom);
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }

    /// 64비트에서 48바이트
    [StructLayout(LayoutKind.Sequential)]
    public struct APPBARDATA
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public RECT rc;
        public IntPtr lParam;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MONITORINFO
    {
        public uint cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    public const int GWL_STYLE = -16;
    public const int GWL_EXSTYLE = -20;
    /// 창틀 스타일: 제목 막대(WS_CAPTION = WS_BORDER | WS_DLGFRAME), 크기 조절 틀, 시스템 메뉴, 최소화·최대화
    public const long FrameStyles = 0x00C00000 | 0x00040000 | 0x00080000 | 0x00020000 | 0x00010000;
    /// 바깥 테두리 확장 스타일: WS_EX_DLGMODALFRAME, WS_EX_WINDOWEDGE, WS_EX_CLIENTEDGE, WS_EX_STATICEDGE
    public const long FrameExtendedStyles = 0x00000001 | 0x00000100 | 0x00000200 | 0x00020000;
    public const long WS_EX_TOOLWINDOW = 0x00000080;
    public const long WS_EX_APPWINDOW = 0x00040000;
    public const long WS_EX_NOACTIVATE = 0x08000000;
    public static readonly IntPtr HWND_TOPMOST = new(-1);
    public const uint SWP_NOSIZE = 0x0001;
    public const uint SWP_NOMOVE = 0x0002;
    public const uint SWP_NOZORDER = 0x0004;
    public const uint SWP_NOACTIVATE = 0x0010;
    public const uint SWP_FRAMECHANGED = 0x0020;
    public const uint SWP_NOOWNERZORDER = 0x0200;
    public const uint GW_HWNDPREV = 3;
    public const uint ABM_GETSTATE = 0x4;
    public const uint ABM_GETTASKBARPOS = 0x5;
    public const ulong ABS_AUTOHIDE = 0x1;
    public const uint ABE_LEFT = 0;
    public const uint ABE_TOP = 1;
    public const uint ABE_RIGHT = 2;
    public const uint ABE_BOTTOM = 3;
    public const uint MONITOR_DEFAULTTONULL = 0;
    public const uint MONITOR_DEFAULTTOPRIMARY = 1;
    public const uint MONITOR_DEFAULTTONEAREST = 2;
    private const uint DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const uint DWMWA_BORDER_COLOR = 34;
    private const int DWMWCP_ROUND = 2;
    private const int DWMWCP_DONOTROUND = 1;
    private const uint DWMWA_COLOR_NONE = 0xFFFFFFFE;
    private const uint WM_SETTINGCHANGE = 0x001A;
    private const uint SMTO_ABORTIFHUNG = 0x0002;
    private static readonly IntPtr HWND_BROADCAST = new(0xffff);


    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr FindWindowW(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr FindWindowExW(IntPtr hWndParent, IntPtr hWndChildAfter, string? lpszClass, string? lpszWindow);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsZoomed(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    public static extern uint GetDpiForSystem();

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr GetWindowLongPtrW(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SetWindowLongPtrW(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    public static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern IntPtr GetShellWindow();

    [DllImport("user32.dll")]
    public static extern IntPtr GetDesktopWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("shell32.dll")]
    public static extern UIntPtr SHAppBarMessage(uint dwMessage, ref APPBARDATA pData);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, uint dwAttribute, ref int pvAttribute, uint cbAttribute);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SendMessageTimeoutW(IntPtr hWnd, uint msg, UIntPtr wParam, string lParam, uint flags, uint timeout, out UIntPtr result);

    /// 설정이 바뀌었다고 모든 창에 알린다 (탐색기는 "TraySettings"를 받으면 작업 표시줄 설정을 다시 읽는다).
    /// 창마다 답을 기다리므로 UI 스레드가 아닌 곳에서 부른다.
    public static void BroadcastSettingChange(string area) =>
        SendMessageTimeoutW(HWND_BROADCAST, WM_SETTINGCHANGE, UIntPtr.Zero, area, SMTO_ABORTIFHUNG, 1000, out _);

    /// Windows가 그리는 둥근 모서리와 테두리를 끈다 (모양은 창 안에서 직접 그린다)
    public static void ClearWindowShape(IntPtr hwnd)
    {
        try
        {
            var corner = DWMWCP_DONOTROUND;
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
            var none = unchecked((int)DWMWA_COLOR_NONE);
            DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref none, sizeof(int));
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern uint GetPixel(IntPtr hdc, int x, int y);

    /// 화면의 한 점 색 (실제 화소 좌표). 못 읽으면 null.
    public static Color? SampleScreen(int x, int y)
    {
        var dc = GetDC(IntPtr.Zero);
        if (dc == IntPtr.Zero) return null;
        try
        {
            var value = GetPixel(dc, x, y);
            if (value == 0xFFFFFFFF) return null; // CLR_INVALID: 화면 밖
            return ColorHelper.FromArgb(255, (byte)(value & 0xFF), (byte)((value >> 8) & 0xFF), (byte)((value >> 16) & 0xFF));
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, dc);
        }
    }

    private static readonly StringBuilder ClassNameBuffer = new(256);

    /// 창 클래스 이름 (UI 스레드에서만 부른다: 버퍼를 같이 쓴다)
    public static string ClassName(IntPtr hwnd)
    {
        ClassNameBuffer.Clear();
        return GetClassNameW(hwnd, ClassNameBuffer, ClassNameBuffer.Capacity) > 0 ? ClassNameBuffer.ToString() : "";
    }

    /// 창이 있는 화면 전체 (실제 화소)
    public static RECT? MonitorBounds(IntPtr hwnd)
    {
        var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        if (monitor == IntPtr.Zero) return null;
        var info = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
        return GetMonitorInfoW(monitor, ref info) ? info.rcMonitor : null;
    }

    public static IntPtr Handle(Window window) => Win32Interop.GetWindowFromWindowId(window.AppWindow.Id);

    /// 확장 스타일을 더하고 뺀다. 바뀐 게 있을 때만 쓰고, 테두리 계산을 다시 하게 알린다.
    public static void AddExtendedStyle(IntPtr hwnd, long add, long remove = 0) => ChangeStyle(hwnd, GWL_EXSTYLE, add, remove);

    /// <summary>
    /// 창틀을 걷어 낸다. 제목 막대·테두리를 끈 WinUI 창에도 3px짜리 옛날식 밝은 틀이 남아서(어두운 작업 표시줄에서 흰 테두리로 보였다)
    /// 틀 스타일을 직접 뺀다. 남는 건 Windows 11이 둥근 창에 그리는 1px 테두리뿐이다(작업 표시줄 플레이어는 그것도 끈다: <see cref="ClearWindowShape"/>).
    /// </summary>
    public static void RemoveFrame(IntPtr hwnd)
    {
        ChangeStyle(hwnd, GWL_STYLE, 0, FrameStyles);
        ChangeStyle(hwnd, GWL_EXSTYLE, 0, FrameExtendedStyles);
    }

    private static void ChangeStyle(IntPtr hwnd, int index, long add, long remove)
    {
        var style = GetWindowLongPtrW(hwnd, index).ToInt64();
        var next = (style | add) & ~remove;
        if (next == style) return;
        SetWindowLongPtrW(hwnd, index, new IntPtr(next));
        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
    }

    /// <summary>
    /// 테두리·제목 막대 없이 늘 위에 뜨는 작은 창으로 만든다 (작업 표시줄 플레이어·트레이 미니 플레이어).
    /// 작업 표시줄 단추와 Alt+Tab에 나오지 않고(WS_EX_TOOLWINDOW), <paramref name="activates"/>가 false면
    /// 눌러도 앞으로 오지 않는다(WS_EX_NOACTIVATE). Windows 11이면 모서리를 둥글게 한다 (Windows 10은 조용히 무시).
    /// </summary>
    public static IntPtr MakeFloatingPanel(Window window, bool activates)
    {
        var appWindow = window.AppWindow;
        if (appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsResizable = false;
            presenter.IsMinimizable = false;
            presenter.IsMaximizable = false;
            presenter.IsAlwaysOnTop = true;
        }
        try
        {
            appWindow.IsShownInSwitchers = false;
        }
        catch (COMException)
        {
            // 탐색기가 없을 때 등. 아래 WS_EX_TOOLWINDOW만으로도 작업 표시줄 단추와 Alt+Tab에서 빠진다.
        }
        var hwnd = Handle(window);
        AddExtendedStyle(hwnd, WS_EX_TOOLWINDOW | (activates ? 0 : WS_EX_NOACTIVATE), WS_EX_APPWINDOW);
        RemoveFrame(hwnd);
        try
        {
            var preference = DWMWCP_ROUND;
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref preference, sizeof(int));
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
        }
        return hwnd;
    }

    /// <summary>창 바탕 아크릴 (트레이 미니 플레이어). 투명 효과를 쓸 수 없는 PC면 null (그때는 단색 바탕을 쓴다).</summary>
    public static SystemBackdrop? TryCreateAcrylic()
    {
        try
        {
            return DesktopAcrylicController.IsSupported() ? new DesktopAcrylicBackdrop() : null;
        }
        catch (Exception error) when (error is COMException or TypeLoadException)
        {
            return null;
        }
    }
}

/// <summary>
/// Windows 11 작업 표시줄 설정 (탐색기가 쓰는 현재 사용자 레지스트리 값).
/// 읽기는 싸서 작업 표시줄 플레이어가 2초마다 다시 읽는다.
/// </summary>
internal static class TaskbarShell
{
    private const string Advanced = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    private const string Personalize = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    /// <summary>작업 표시줄 단추가 가운데 정렬인가 (TaskbarAl: 0 왼쪽, 1이거나 없으면 가운데 = Windows 11 기본)</summary>
    public static bool IsCentered() => ReadDword(Advanced, "TaskbarAl") != 0;

    /// <summary>위젯(날씨) 단추가 작업 표시줄에 보이는가 (TaskbarDa: 0 끔, 1이거나 없으면 켬). 그룹 정책으로 막혀 있으면 안 보인다.</summary>
    public static bool WidgetsShown()
    {
        if (ReadDword(Advanced, "TaskbarDa") == 0) return false;
        try
        {
            using var policy = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Dsh");
            if (policy?.GetValue("AllowNewsAndInterests") is int allowed && allowed == 0) return false;
        }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
        }
        return true;
    }

    /// <summary>작업 표시줄이 밝은 테마인가 (SystemUsesLightTheme: 작업 표시줄·시작 메뉴 테마. 앱 테마와 따로다. 없으면 Windows 11 기본인 밝음)</summary>
    public static bool IsLight() => ReadDword(Personalize, "SystemUsesLightTheme") != 0;

    /// <summary>
    /// 위젯 단추를 켜거나 끈다. 성공하면 true. 일부 Windows 11 버전은 앱이 이 값을 못 바꾸게 막는다(그때 false, 오류 기록에 남긴다).
    /// 탐색기에 알리느라 창마다 답을 기다리므로 UI 스레드가 아닌 곳에서 부른다.
    /// </summary>
    public static bool TrySetWidgets(bool shown)
    {
        var value = shown ? 1 : 0;
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(Advanced, writable: true);
            key.SetValue("TaskbarDa", value, RegistryValueKind.DWord);
        }
        catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            CrashLog.Write(shown ? "위젯 다시 켜기" : "위젯 끄기", error);
            return false;
        }
        ShellInterop.BroadcastSettingChange("TraySettings");
        return ReadDword(Advanced, "TaskbarDa") == value;
    }

    private static int? ReadDword(string path, string name)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(path);
            return key?.GetValue(name) is int value ? value : null;
        }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }
}
