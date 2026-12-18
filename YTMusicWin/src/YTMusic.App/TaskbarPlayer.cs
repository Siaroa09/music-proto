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
using Windows.Graphics;
using YTMusic.Core;

namespace YTMusic.App;

/// <summary>
/// 작업 표시줄 플레이어 (Mac 노치 플레이어 대신). 작업 표시줄 위, 알림 영역 바로 왼쪽(설정에서 "left"면 왼쪽 끝)에
/// 작은 알약 창을 얹는다: 아트 · 제목/아티스트 · 이전 · 재생 · 다음 · 집중 모드, 아래 가장자리에 2px 진행 선.
/// - 곡이 있을 때만 보인다. 전체화면 앱이 앞에 있거나 자동 숨기기로 작업 표시줄이 내려가 있으면 같이 숨는다.
/// - 눌러도 앞으로 오지 않는 창(WS_EX_NOACTIVATE)이라, 다른 앱에서 일하다 눌러도 그 앱에 머문다 (Mac 노치의 비활성 패널과 같다).
/// - 작업 표시줄은 누를 때마다 자기를 맨 위로 올리므로, 0.5초마다 우리 창이 작업 표시줄 아래로 내려갔는지 보고 다시 올린다.
///   같은 타이머가 작업 표시줄·알림 영역 크기와 자리(아이콘 수, 배율, 탐색기 다시 시작)도 따라간다.
/// - 아래쪽 작업 표시줄만 제대로 다룬다. 위·왼쪽·오른쪽이거나 작업 표시줄을 못 찾으면 작업 영역 오른쪽 아래 구석에 띄운다.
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

    /// <summary>메인 창이 만들어질 때 UI 스레드에서 부른다. 설정(작업 표시줄 플레이어 켜기·자리)이 바뀌면 알아서 따라간다.</summary>
    public static void Install(PlayerController player, Action showMainWindow, Action toggleFocus)
    {
        Uninstall();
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
        if (key is not ("taskbarPlayer" or "taskbarPlayerSide")) return;
        if (_dispatcher is { HasThreadAccess: false } dispatcher)
        {
            dispatcher.TryEnqueue(() => OnSettingChanged(key));
            return;
        }
        if (_player == null) return;
        _enabled = AppSettings.TaskbarPlayer;
        _failed = false;
        if (!_enabled) CloseWindow();
        else if (_window == null) OnPlayerChanged();
        else _window.PlaceNow();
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
        /// 알림 영역(또는 왼쪽 끝)과 띄우는 틈
        private const double EdgeGap = 8;
        private const double ArtHeight = 28;

        private readonly PlayerController _player;
        private readonly AppWindow _appWindow;
        private readonly IntPtr _hwnd;
        private readonly DispatcherQueueTimer _timer;
        private readonly SolidColorBrush _restBrush;
        /// 곡이 바뀌면 3초 동안 살짝 밝아진다 (Mac 노치가 잠깐 펼쳐 제목을 보여 주는 것 대신)
        private readonly SolidColorBrush _peekBrush = Theme.White(0.12);
        private readonly Grid _root;
        private readonly Border _art = new()
        {
            Width = ArtHeight,
            Height = ArtHeight,
            CornerRadius = new CornerRadius(4),
            Background = Theme.Raised,
            VerticalAlignment = VerticalAlignment.Center,
        };
        private readonly TextBlock _title = Ui.Text("", 13, FontWeights.SemiBold);
        private readonly TextBlock _artist = Ui.Text("", 11, FontWeights.Normal, Theme.TextSecondary);
        private readonly Button _playButton;
        private readonly FontIcon _playIcon = SmallIcon(Glyph.Play);
        private readonly Button _nextButton;
        private readonly FontIcon _nextIcon = SmallIcon(Glyph.Next);
        private readonly Border _progress = new()
        {
            Height = 2,
            Width = 0,
            Background = Theme.Accent,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            IsHitTestVisible = false,
        };

        // 작업 표시줄 (탐색기가 다시 시작되면 핸들이 바뀌어서 그때마다 다시 찾는다)
        private IntPtr _taskbar;
        private IntPtr _tray;
        private ShellInterop.RECT _lastBar;
        private uint _edge = ShellInterop.ABE_BOTTOM;
        private bool _autoHide;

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
            var backdrop = ShellInterop.TryCreateAcrylic(alwaysActive: true);
            if (backdrop != null) SystemBackdrop = backdrop;
            // 아크릴이 없으면(투명 효과 미지원) Windows 다크 작업 표시줄과 비슷한 단색
            _restBrush = backdrop != null ? Theme.Black(0.18) : new SolidColorBrush(ColorHelper.FromArgb(255, 32, 32, 32));

            // 아트 + 제목/아티스트: 누르면 앱을 연다
            _title.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
            _title.LineHeight = 16;
            _artist.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
            _artist.LineHeight = 14;
            var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _title, _artist } };
            var nowPlaying = new Grid
            {
                ColumnSpacing = 8,
                Margin = new Thickness(3, 0, 6, 0),
                ColumnDefinitions =
                {
                    new ColumnDefinition { Width = GridLength.Auto },
                    new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                },
            };
            nowPlaying.Children.Add(_art);
            Grid.SetColumn(titles, 1);
            nowPlaying.Children.Add(titles);
            var open = Ui.Pressable(nowPlaying, showMainWindow, radius: 6);
            open.Margin = new Thickness(3);
            ToolTipService.SetToolTip(open, "Music Proto 열기");
            AutomationProperties.SetName(open, "Music Proto 열기");

            var previous = SmallButton(Glyph.Previous, "이전 곡", player.Previous);
            // 아이콘을 바꿔 끼워야 하는 단추는 아이콘을 직접 만들어 넣는다 (Ui.CircleButton 속 내용에 기대지 않게)
            _playButton = SmallButton(Glyph.Play, "재생", player.TogglePlayPause);
            _playButton.Content = _playIcon;
            _nextButton = SmallButton(Glyph.Next, "다음 곡", player.Next);
            _nextButton.Content = _nextIcon;
            var focus = SmallButton(Glyph.FullScreen, "집중 모드", toggleFocus);
            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 4, 0),
                Children = { previous, _playButton, _nextButton, focus },
            };

            _root = new Grid
            {
                RequestedTheme = ElementTheme.Dark,
                Background = _restBrush,
                ColumnDefinitions =
                {
                    new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                    new ColumnDefinition { Width = GridLength.Auto },
                },
            };
            if (new Windows.UI.ViewManagement.UISettings().AnimationsEnabled)
            {
                _root.BackgroundTransition = new BrushTransition { Duration = TimeSpan.FromMilliseconds(300) };
            }
            _root.Children.Add(open);
            Grid.SetColumn(buttons, 1);
            _root.Children.Add(buttons);
            Grid.SetColumnSpan(_progress, 2);
            _root.Children.Add(_progress);
            _root.SizeChanged += (_, _) => UpdateProgress();
            Content = _root;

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

        private static FontIcon SmallIcon(string glyph) => Ui.Icon(glyph, 28 * 0.4);

        private static Button SmallButton(string glyph, string label, Action action)
        {
            var button = Ui.CircleButton(glyph, label, 28, action);
            button.VerticalAlignment = VerticalAlignment.Center;
            // 포커스를 받을 일이 없는 창이라 포커스 테두리도 필요 없다
            button.AllowFocusOnInteraction = false;
            button.IsTabStop = false;
            // 못 누를 때(다음 곡 없음) 회색 원이 생기지 않게
            button.Resources["ButtonBackgroundDisabled"] = Theme.Transparent;
            return button;
        }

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
                _playIcon.Glyph = playing ? Glyph.Pause : Glyph.Play;
                // 재생 삼각형은 살짝 오른쪽에 둬야 가운데로 보인다
                _playIcon.Margin = new Thickness(playing ? 0 : 2, 0, 0, 0);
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
            // 노래는 1:1, 뮤직비디오는 16:9 (높이는 같고 폭만 넓어진다)
            var width = track.ThumbnailAspect > 1.2 ? 40 : ArtHeight;
            _art.Width = width;
            _art.Background = track.ThumbnailUrl is Uri url
                ? Ui.Art(JsonPath.Resized(url, 120), width, ArtHeight, 4).Background
                : Theme.Raised;
            _title.Text = track.Title;
            _artist.Text = track.Artist;
            if (peek) _ = PeekAsync();
        }

        private async Task PeekAsync()
        {
            var generation = ++_peekGeneration;
            _root.Background = _peekBrush;
            await Task.Delay(3000);
            if (_closed || generation != _peekGeneration) return;
            _root.Background = _restBrush;
        }

        /// 아래 가장자리 진행 선. 보이는 동안만 그린다 (숨어 있으면 아무것도 하지 않는다).
        private void UpdateProgress()
        {
            if (_closed || !_appWindow.IsVisible) return;
            var duration = _player.Duration;
            var fraction = duration > 0 ? Math.Clamp(_player.EstimatedTime() / duration, 0, 1) : 0;
            var width = Math.Round(_root.ActualWidth * fraction);
            if (_progress.Width != width) _progress.Width = width;
        }

        /// 0.5초마다: 자리 다시 재기 + 작업 표시줄 위로 다시 올리기. 곡이 있는 동안만 돈다.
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

        /// 설정에서 자리(왼쪽/오른쪽)를 바꿨을 때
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
                // 작은 작업 표시줄(Windows 10 "작은 단추")에서는 아티스트 줄을 뺀다
                _artist.Visibility = rect.Height / target.Scale >= 30 ? Visibility.Visible : Visibility.Collapsed;
            }
            // WinUI가 창 스타일을 다시 쓰는 경우에 대비해 (한 번 읽기라 싸다)
            ShellInterop.AddExtendedStyle(_hwnd, ShellInterop.WS_EX_TOOLWINDOW | ShellInterop.WS_EX_NOACTIVATE, ShellInterop.WS_EX_APPWINDOW);
            if (!_appWindow.IsVisible)
            {
                // 보이되 앞으로 가져오지 않는다 (지금 쓰고 있는 앱의 포커스를 뺏지 않게)
                _appWindow.Show(false);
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
            // 높이: 작업 표시줄보다 8 작게 (Windows 11 48 → 40, Windows 10 40 → 32). 작은 작업 표시줄이면 그 높이에 맞춘다.
            var barHeight = bar.Height / scale;
            var heightDip = Math.Max(barHeight - 8, Math.Min(32, barHeight));
            var height = (int)Math.Round(heightDip * scale);
            var width = (int)Math.Round(PillWidth * scale);
            var gap = (int)Math.Round(EdgeGap * scale);
            var y = bar.Top + (bar.Height - height) / 2;
            var x = AppSettings.TaskbarPlayerSide == "left"
                ? LeftStart(bar) + gap
                : RightEnd(bar) - gap - width;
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

        /// 왼쪽 끝. Windows 10은 시작 단추·검색 상자·작업 보기 단추가 창으로 있어서 그 오른쪽부터 쓴다.
        /// (Windows 11은 이것들이 창이 아니라 찾을 수 없다. 왼쪽 정렬이면 시작 단추, 가운데 정렬이면 위젯 단추와 겹칠 수 있다.)
        private int LeftStart(ShellInterop.RECT bar)
        {
            var left = bar.Left;
            var limit = bar.Left + bar.Width * 2 / 5;
            for (var child = ShellInterop.FindWindowExW(_taskbar, IntPtr.Zero, null, null);
                 child != IntPtr.Zero;
                 child = ShellInterop.FindWindowExW(_taskbar, child, null, null))
            {
                if (!ShellInterop.IsWindowVisible(child)) continue;
                if (ShellInterop.ClassName(child) is not ("Start" or "TrayDummySearchControl" or "TrayButton")) continue;
                if (!ShellInterop.GetWindowRect(child, out var rect) || rect.Width <= 0 || rect.Right > limit) continue;
                left = Math.Max(left, rect.Right);
            }
            return left;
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

    public const int GWL_EXSTYLE = -20;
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
    private const int DWMWCP_ROUND = 2;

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
    public static void AddExtendedStyle(IntPtr hwnd, long add, long remove = 0)
    {
        var style = GetWindowLongPtrW(hwnd, GWL_EXSTYLE).ToInt64();
        var next = (style | add) & ~remove;
        if (next == style) return;
        SetWindowLongPtrW(hwnd, GWL_EXSTYLE, new IntPtr(next));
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

    /// <summary>
    /// 창 바탕 아크릴. 투명 효과를 쓸 수 없는 PC면 null (그때는 단색 바탕을 쓴다).
    /// <paramref name="alwaysActive"/>: 기본 <see cref="DesktopAcrylicBackdrop"/>은 창이 비활성이면 단색(대체 색)으로 바뀌는데,
    /// 작업 표시줄 플레이어는 한 번도 활성이 되지 않는 창이라 늘 단색으로만 보이게 된다. 그래서 "늘 활성" 설정으로 직접 붙인다.
    /// </summary>
    public static SystemBackdrop? TryCreateAcrylic(bool alwaysActive)
    {
        try
        {
            if (!DesktopAcrylicController.IsSupported()) return null;
        }
        catch (Exception error) when (error is COMException or TypeLoadException)
        {
            return null;
        }
        return alwaysActive ? new ActiveAcrylicBackdrop() : new DesktopAcrylicBackdrop();
    }

    /// 늘 활성 상태로 그리는 어두운 아크릴 (SystemBackdrop을 상속해 컨트롤러를 직접 붙이는 공식 방법)
    private sealed class ActiveAcrylicBackdrop : SystemBackdrop
    {
        private DesktopAcrylicController? _controller;
        /// 설정 개체는 컨트롤러를 쓰는 동안 앱이 들고 있어야 한다 (공식 예제도 필드로 둔다)
        private SystemBackdropConfiguration? _configuration;

        protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop connectedTarget, XamlRoot xamlRoot)
        {
            base.OnTargetConnected(connectedTarget, xamlRoot);
            if (_controller != null) return;
            _configuration = new SystemBackdropConfiguration { IsInputActive = true, Theme = SystemBackdropTheme.Dark };
            _controller = new DesktopAcrylicController
            {
                TintColor = ColorHelper.FromArgb(255, 28, 28, 28),
                TintOpacity = 0.6f,
                LuminosityOpacity = 0.85f,
                FallbackColor = ColorHelper.FromArgb(255, 32, 32, 32),
            };
            _controller.AddSystemBackdropTarget(connectedTarget);
            _controller.SetSystemBackdropConfiguration(_configuration);
        }

        protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop disconnectedTarget)
        {
            base.OnTargetDisconnected(disconnectedTarget);
            if (_controller == null) return;
            _controller.RemoveSystemBackdropTarget(disconnectedTarget);
            _controller.Dispose();
            _controller = null;
            _configuration = null;
        }
    }
}
