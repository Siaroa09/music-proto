using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.Graphics;
using YTMusic.Core;
// Windows.System 전체를 들이면 DispatcherQueue 이름이 Microsoft.UI.Dispatching과 겹친다
using VirtualKey = Windows.System.VirtualKey;
using VirtualKeyModifiers = Windows.System.VirtualKeyModifiers;

namespace YTMusic.App;

/// <summary>
/// 집중 모드 창 (하나만 연다. Mac 버전 Focus/FocusWindow.swift + FocusLyrics.swift).
/// 소리는 그대로 메인 창의 숨은 웹 플레이어가 내고, 이 창은 같은 <see cref="PlayerController"/>를 보여 주기만 한다.
/// - 가운데 큰 아트(노래 1:1, 영상 16:9), 그 아래 제목과 컨트롤(가사·반복·이전·재생·다음·전체화면·재생목록), 위쪽 오른쪽에 볼륨.
/// - 가사를 켜면 컨트롤 아래에 세 줄(가운데가 지금 줄)이 붙는다. 높이가 늘 세 줄이라 아트와 컨트롤이 들썩이지 않는다.
/// - 재생목록을 켜면 오른쪽에서 목록이 밀려 들어온다. 창이 넓으면 무대를 옆으로 밀고, 좁으면 무대 위에 떠서 덮는다.
/// - 전체화면(F11 또는 버튼)에서는 포인터가 멈춰 있으면 위쪽 막대가 숨는다. Esc는 전체화면이면 빠져나오고, 아니면 창을 닫는다.
/// </summary>
public sealed class FocusWindow : Window
{
    // MARK: 열고 닫기

    private static FocusWindow? _instance;

    /// <summary>집중 모드 창이 열려 있는지</summary>
    public static bool IsOpen => _instance != null;

    /// <summary>창이 열리거나 닫히면 (재생 막대 버튼의 켜짐 표시를 바꿀 때)</summary>
    public static event Action? OpenChanged;

    /// <summary>재생 막대 버튼·단축키: 닫혀 있으면 열고, 열려 있으면 닫는다 (Mac FocusWindowController.toggle과 같다).</summary>
    public static void Toggle(PlayerController player)
    {
        if (_instance != null) _instance.Close();
        else Show(player);
    }

    /// <summary>시험용: 열려 있으면 재생목록을 켜고 끈다</summary>
    public static void TestToggleQueue() => _instance?.ToggleQueue();

    /// <summary>열려 있으면 앞으로 가져오고, 아니면 새로 연다.</summary>
    public static void Show(PlayerController player)
    {
        if (_instance != null)
        {
            _instance.Activate();
            return;
        }
        var window = new FocusWindow(player);
        _instance = window;
        window.Activate();
        OpenChanged?.Invoke();
    }

    /// <summary>메인 창이 닫힐 때 부른다. 소리 엔진(숨은 웹뷰)이 메인 창에 있어서, 이 창만 남으면 소리 없는 앱이 살아 있게 된다.</summary>
    public static void CloseIfOpen() => _instance?.Close();

    // MARK: 크기

    private const double TopBarHeight = 48;
    private const double QueueWidth = 340;
    private const double QueueGap = 12;
    /// 재생목록이 무대를 옆으로 밀려면 무대에 남아야 하는 폭 (컨트롤 줄이 들어갈 자리). 모자라면 무대 위에 덮는다.
    private const double StageMinWidth = 540;
    private const double StageTopMargin = 16;
    private const double ArtGap = 28;
    private const double TitleBlockHeight = 66;
    private const double ControlsHeight = 112;
    private const double LyricsGap = 12;
    private const double BottomMargin = 28;
    private const double LyricRowHeight = 46;
    private const double LyricsHeight = LyricRowHeight * 3;
    /// 줄이 미끄러지는 시간만큼 조금 일찍 바꾼다 (Mac FocusLyrics와 같은 0.12초)
    private const double LyricsLead = 0.12;
    /// 긴 가사 줄은 이 비율까지 글자를 줄이고, 그래도 길면 말줄임
    private const double MinimumLyricScale = 0.55;

    /// 이 창에서만 쓰는 Segoe 글리프 (Segoe Fluent Icons와 MDL2 Assets 둘 다 있는 것)
    private static class FocusGlyph
    {
        public const string Lyrics = Glyph.Lyrics;
        public const string FullScreen = Glyph.FullScreen;
        public const string BackToWindow = Glyph.BackToWindow;
        public const string Queue = Glyph.Queue;
        public const string Close = Glyph.Close;
        public const string ChevronDown = Glyph.ChevronDown;
    }

    // MARK: 화면

    private readonly PlayerController _player;
    private readonly AppWindow _appWindow;
    private readonly DispatcherQueueTimer _ticker;
    /// Windows 설정 › 접근성 › 시각 효과 › 애니메이션 효과를 끄면 움직임 없이 바로 바꾼다
    private readonly bool _animates = new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;
    private readonly double _scale;

    private readonly Grid _root = new()
    {
        Background = Theme.Ground,
        RequestedTheme = ElementTheme.Dark,
        RowDefinitions =
        {
            new RowDefinition { Height = new GridLength(TopBarHeight) },
            new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
        },
    };
    /// 바탕 아트. 창보다 크게 깔아 가장자리가 안 보이게.
    private readonly Border _backdrop = new() { Margin = new Thickness(-80), Opacity = 0.6, IsHitTestVisible = false };
    /// 아트 색 빛 (Mac 집중 모드 바탕의 Aurora, 0.28)
    private readonly Aurora _aurora = new() { Opacity = 0.28 };
    private int _tintGeneration;

    // 위쪽 막대: [전체화면일 때 닫기] [끌어서 창 옮기기] [볼륨] [창 단추 자리]
    private readonly Grid _topBar = new();
    private readonly Border _dragRegion = new() { Background = Theme.Transparent };
    private readonly ColumnDefinition _captionColumn = new() { Width = new GridLength(144) };
    private readonly Button _closeButton;
    /// 볼륨 스피커: 글꼴의 볼륨 글자(E992–E995)는 Windows 10에 없을 수 있어 앱이 그린 아이콘으로 (Icons)
    private readonly Border _volumeIcon = new() { Child = Ui.Icon(Glyph.VolumeFor(1), 13, Theme.TextSecondary) };
    private string _volumeIconName = Glyph.VolumeFor(1);
    private readonly Slider _volume = new()
    {
        Minimum = 0,
        Maximum = 100,
        StepFrequency = 1,
        Width = 110,
        VerticalAlignment = VerticalAlignment.Center,
        AllowFocusOnInteraction = false,
    };

    // 무대
    private readonly Grid _body = new()
    {
        ColumnDefinitions =
        {
            new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
            new ColumnDefinition { Width = GridLength.Auto },
        },
    };
    private readonly Grid _stage = new();
    private readonly StackPanel _center = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, StageTopMargin, 0, BottomMargin),
    };
    private readonly Border _art = new()
    {
        CornerRadius = new CornerRadius(14),
        Background = Theme.Raised,
        BorderBrush = Theme.White(0.08),
        BorderThickness = new Thickness(1),
        HorizontalAlignment = HorizontalAlignment.Center,
    };
    private readonly StackPanel _titleBlock = new() { Spacing = 6, Height = TitleBlockHeight, Margin = new Thickness(0, ArtGap, 0, 0) };
    private readonly Grid _titleHost = new();
    /// 아트 배율 = 처음 열 때 커지는 배율 × 일시정지면 0.94 (Mac은 두 scaleEffect를 곱한다)
    private double _appearScale = 1;
    private double _playScale = 1;
    private readonly TextBlock _title = Ui.Text("", 28, FontWeights.Bold);
    private readonly TextBlock _artist = Ui.Text("", 16, FontWeights.Medium, Theme.TextSecondary);
    private readonly Grid _progress = new()
    {
        ColumnSpacing = 12,
        ColumnDefinitions =
        {
            new ColumnDefinition { Width = new GridLength(48) },
            new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
            new ColumnDefinition { Width = new GridLength(48) },
        },
    };
    private readonly Slider _seek = new()
    {
        Minimum = 0,
        Maximum = 1,
        StepFrequency = 0.1,
        SmallChange = 5,
        LargeChange = 15,
        IsThumbToolTipEnabled = false,
        VerticalAlignment = VerticalAlignment.Center,
        AllowFocusOnInteraction = false,
    };
    private readonly TextBlock _elapsed = Ui.Text("0:00", 12, FontWeights.Medium, Theme.TextSecondary);
    private readonly TextBlock _total = Ui.Text("0:00", 12, FontWeights.Medium, Theme.TextSecondary);
    private readonly RoundButton _lyricsButton = new(FocusGlyph.Lyrics, "가사", 40, 17, drawn: Icons.Names.Lyrics);
    private readonly RoundButton _repeatButton = new(Glyph.RepeatAll, "반복", 40, 17);
    private readonly RoundButton _previousButton = new(Glyph.Previous, "이전 곡 (Ctrl+←)", 44, 20, Theme.TextPrimary);
    private readonly RoundButton _nextButton = new(Glyph.Next, "다음 곡 (Ctrl+→)", 44, 20, Theme.TextPrimary);
    private readonly RoundButton _fullScreenButton = new(FocusGlyph.FullScreen, "전체화면 (F11)", 40, 16);
    private readonly RoundButton _queueButton = new(FocusGlyph.Queue, "재생목록", 40, 17);
    private readonly Ellipse _repeatDot = new()
    {
        Width = 4,
        Height = 4,
        Fill = Theme.Accent,
        Opacity = 0,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Bottom,
        Margin = new Thickness(0, 0, 0, 5),
        IsHitTestVisible = false,
    };
    private readonly Button _playPause;
    private readonly FrameworkElement _playIcon = Ui.Icon(Glyph.Play, 24, Theme.Black(1));
    private readonly ProgressRing _buffering = new()
    {
        IsActive = false,
        Width = 26,
        Height = 26,
        Foreground = Theme.Black(1),
        Visibility = Visibility.Collapsed,
    };

    // 가사 세 줄
    private readonly Grid _lyricsHost = new() { Height = LyricsHeight, Margin = new Thickness(0, LyricsGap, 0, 0) };
    private readonly List<LyricRow> _lyricRows = [];
    private LyricTimeline? _timeline;
    private Canvas? _lyricCanvas;
    private StackPanel? _lyricRowsPanel;
    private LyricsState? _shownLyrics;
    private string? _shownLyricsVideoId;
    private int? _activeRow;
    private double _lyricsWidth = 640;

    // 재생목록
    private readonly Border _queuePanel = new()
    {
        Width = QueueWidth,
        CornerRadius = new CornerRadius(16),
        BorderBrush = Theme.White(0.08),
        BorderThickness = new Thickness(1),
        // 앱 안 아크릴: 뒤의 무대를 흐리게 비친다 (투명 효과를 끄면 FallbackColor)
        Background = new AcrylicBrush { TintColor = Colors.Black, TintOpacity = 0.5, FallbackColor = Theme.PanelColor },
        Margin = new Thickness(0, 0, QueueGap, QueueGap),
        HorizontalAlignment = HorizontalAlignment.Right,
        Visibility = Visibility.Collapsed,
    };
    private readonly StackPanel _queueRows = new() { Spacing = 2, Padding = new Thickness(8, 0, 8, 12) };
    private readonly TextBlock _queueSubtitle = Ui.Text("", 12, FontWeights.Medium, Theme.TextSecondary);
    private readonly TextBlock _queueEmpty = Ui.Text("재생목록이 비어 있어요", 13, FontWeights.Medium, Theme.TextTertiary);
    private readonly List<QueueRowView> _queueRowViews = [];
    private List<QueueTrack>? _shownQueue;
    private int _shownQueueCount = -1;
    private int _shownQueueIndex = int.MinValue;
    private int _queueGeneration;

    // 상태
    private bool _closed;
    private bool _isFullScreen;
    private bool _showsLyrics = AppSettings.FocusShowsLyrics;
    private bool _showsQueue;
    private bool _countsAsLyricsViewer;
    private string? _shownVideoId;
    private double _artAspect = 1;
    private float _artScale = 1;
    private bool? _shownPlaying;
    private RepeatMode? _shownRepeat;
    private int _titleGeneration;
    private bool _updatingSeek;
    private bool _draggingSeek;
    private bool _updatingVolume;
    private bool _chromeVisible = true;
    private Point _lastPointer = new(double.NaN, double.NaN);
    private DateTimeOffset _lastPointerMove = DateTimeOffset.Now;

    private FocusWindow(PlayerController player)
    {
        _player = player;
        _appWindow = AppWindow;
        Title = "Music Proto — 집중 모드";
        ExtendsContentIntoTitleBar = true;
        MainWindow.TrySetIcon(_appWindow);
        _scale = WindowScale();
        PlaceWindow();

        _closeButton = Ui.CircleButton(FocusGlyph.ChevronDown, "집중 모드 닫기 (Esc)", 32, Close, filled: true);
        _playPause = Ui.CircleButton(Glyph.Play, "재생 (Space)", 64, player.TogglePlayPause);

        var shade = new Border { Background = ShadeBrush(), IsHitTestVisible = false };
        Grid.SetRowSpan(_backdrop, 2);
        Grid.SetRowSpan(_aurora, 2);
        Grid.SetRowSpan(shade, 2);
        _root.Children.Add(_backdrop);
        _root.Children.Add(_aurora);
        _root.Children.Add(shade);
        _root.Children.Add(BuildTopBar());
        BuildStage();
        BuildQueuePanel();
        Grid.SetRow(_body, 1);
        _root.Children.Add(_body);
        Content = _root;

        // 끌어서 창을 옮기는 곳은 위쪽 막대의 빈 가운데만 (볼륨 막대가 들어가면 눌리지 않는다)
        SetTitleBar(_dragRegion);
        StyleCaptionButtons();

        // 단축키: Space는 아래 PreviewKeyDown에서, 나머지는 창 전체에 걸린 가속기로
        _root.PreviewKeyDown += OnPreviewKeyDown;
        AddShortcut(VirtualKey.Escape, VirtualKeyModifiers.None, () =>
        {
            if (_isFullScreen) ToggleFullScreen();
            else Close();
        });
        AddShortcut(VirtualKey.F11, VirtualKeyModifiers.None, ToggleFullScreen);
        AddShortcut(VirtualKey.Left, VirtualKeyModifiers.Control, player.Previous);
        AddShortcut(VirtualKey.Right, VirtualKeyModifiers.Control, player.Next);

        // 메인 창에서 집중 모드를 여는 단축키로 여기서는 닫는다
        AddShortcut(VirtualKey.F, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, Close);

        // 전체화면에서 포인터가 멈추면 위쪽 막대를 숨긴다 (안쪽 요소가 처리한 이동도 받는다)
        _root.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(OnPointerMoved), true);
        _root.Loaded += OnLoaded;

        _ticker = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _ticker.Interval = TimeSpan.FromMilliseconds(100);
        _ticker.IsRepeating = true;
        _ticker.Tick += OnTick;

        player.Changed += OnPlayerChanged;
        AppSettings.Changed += OnSettingChanged;
        _appWindow.Changed += OnAppWindowChanged;
        VisibilityChanged += OnVisibilityChanged;
        Closed += OnClosed;

        ShowTrack(player.Current);
        ApplyPresenter();
        ApplyLyricsVisibility();
        Update();
        _ticker.Start();
    }

    // MARK: 창 자리

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    /// 창이 있는 화면의 배율 (창 크기는 물리 픽셀이라, 150% 화면에서도 같은 크기로 보이게 곱한다)
    private double WindowScale()
    {
        var dpi = GetDpiForWindow(Win32Interop.GetWindowFromWindowId(_appWindow.Id));
        return dpi > 0 ? dpi / 96.0 : 1;
    }

    /// 1100×760 (작업 영역보다 크면 줄여서) 화면 가운데에
    private void PlaceWindow()
    {
        var work = DisplayArea.GetFromWindowId(_appWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var width = (int)Math.Min(1100 * _scale, work.Width - 48);
        var height = (int)Math.Min(760 * _scale, work.Height - 48);
        _appWindow.Resize(new SizeInt32(width, height));
        _appWindow.Move(new PointInt32(work.X + (work.Width - width) / 2, work.Y + (work.Height - height) / 2));
        if (_appWindow.Presenter is OverlappedPresenter overlapped) ApplyMinimumSize(overlapped);
    }

    private void ApplyMinimumSize(OverlappedPresenter presenter)
    {
        presenter.PreferredMinimumWidth = (int)(600 * _scale);
        presenter.PreferredMinimumHeight = (int)(640 * _scale);
    }

    private void StyleCaptionButtons()
    {
        var bar = _appWindow.TitleBar;
        // 창 단추를 위쪽 막대(48)와 같은 높이로
        bar.PreferredHeightOption = TitleBarHeightOption.Tall;
        bar.ButtonBackgroundColor = Colors.Transparent;
        bar.ButtonInactiveBackgroundColor = Colors.Transparent;
        bar.ButtonForegroundColor = Colors.White;
        bar.ButtonInactiveForegroundColor = ColorHelper.FromArgb(140, 255, 255, 255);
        bar.ButtonHoverBackgroundColor = ColorHelper.FromArgb(40, 255, 255, 255);
        bar.ButtonPressedBackgroundColor = ColorHelper.FromArgb(64, 255, 255, 255);
    }

    /// 창 단추(최소화·최대화·닫기)가 차지하는 오른쪽 폭만큼 볼륨을 비켜 둔다. 전체화면엔 창 단추가 없다.
    private void UpdateCaptionInset()
    {
        if (_closed) return;
        if (_isFullScreen)
        {
            _captionColumn.Width = new GridLength(0);
            return;
        }
        var scale = _root.XamlRoot?.RasterizationScale ?? _scale;
        var inset = _appWindow.TitleBar.RightInset / scale;
        _captionColumn.Width = new GridLength(inset > 0 ? inset : 144);
    }

    // MARK: 짜기

    private UIElement BuildTopBar()
    {
        _topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _topBar.ColumnDefinitions.Add(_captionColumn);

        // 전체화면엔 창 단추가 없어서 왼쪽 위에 닫기 단추를 둔다 (Mac과 같은 자리)
        _closeButton.Margin = new Thickness(12, 0, 0, 0);
        _closeButton.VerticalAlignment = VerticalAlignment.Center;
        _closeButton.AllowFocusOnInteraction = false;
        _closeButton.Visibility = Visibility.Collapsed;
        _topBar.Children.Add(_closeButton);

        var label = Ui.Text("집중 모드", 12, FontWeights.SemiBold, Theme.TextTertiary);
        label.VerticalAlignment = VerticalAlignment.Center;
        label.Margin = new Thickness(18, 0, 0, 0);
        _dragRegion.Child = label;
        Grid.SetColumn(_dragRegion, 1);
        _topBar.Children.Add(_dragRegion);

        Whiten(_volume);
        _volume.Value = _player.Volume * 100;
        AutomationProperties.SetName(_volume, "볼륨");
        _volume.ValueChanged += (_, e) =>
        {
            if (_updatingVolume) return;
            _player.SetVolume(e.NewValue / 100);
        };
        _volumeIcon.VerticalAlignment = VerticalAlignment.Center;
        _volumeIcon.Width = 20;
        var volume = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 16, 0),
            Children = { _volumeIcon, _volume },
        };
        Grid.SetColumn(volume, 2);
        _topBar.Children.Add(volume);

        if (_animates) _topBar.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(350) };
        return _topBar;
    }

    private void BuildStage()
    {
        // 아트: 누르면 재생/일시정지, 일시정지하면 살짝 물러난다
        AutomationProperties.SetName(_art, "앨범 아트");
        AutomationProperties.SetHelpText(_art, "눌러서 재생 또는 일시정지");
        _art.Tapped += (_, e) =>
        {
            e.Handled = true;
            _player.TogglePlayPause();
        };
        _center.Children.Add(_art);

        _title.TextAlignment = TextAlignment.Center;
        _title.CharacterSpacing = -18;
        _artist.TextAlignment = TextAlignment.Center;
        _titleBlock.Children.Add(_title);
        _titleBlock.Children.Add(_artist);
        // 곡이 바뀌면 옛 제목은 위로 밀려 올라가고 새 제목이 아래에서 올라온다 (둘이 겹쳐 지나가게 한 칸에 둔다)
        _titleHost.Children.Add(_titleBlock);
        _center.Children.Add(_titleHost);

        _center.Children.Add(BuildControls());

        _lyricsHost.Visibility = _showsLyrics ? Visibility.Visible : Visibility.Collapsed;
        _center.Children.Add(_lyricsHost);

        // 처음 열 때 (Mac: 스프링 0.7초, 감쇠 0.86): 아트는 0.9배에서 커지며, 제목은 14 아래에서 나타난다
        _center.Loaded += (_, _) =>
        {
            var appear = Curve.Spring(0.7, 0.86);
            Motion.Animate(_art, "appear", 0.9, 1, appear, v => { _appearScale = v; ApplyArtScale(); });
            Motion.Opacity(_art, 1, appear, from: 0);
            Motion.Y(_titleHost, 0, appear, from: 14);
            Motion.Opacity(_titleHost, 1, appear, from: 0);
        };
        _stage.Children.Add(_center);
        _stage.SizeChanged += (_, _) => LayoutStage();
        _body.Children.Add(_stage);
        _body.SizeChanged += (_, _) => PlaceQueuePanel();
    }

    private UIElement BuildControls()
    {
        // 진행 막대: 끄는 동안은 시간만 바꾸고, 놓을 때 그 자리로 옮긴다 (PlayerBar와 같은 방식)
        Whiten(_seek);
        AutomationProperties.SetName(_seek, "재생 위치");
        _elapsed.HorizontalAlignment = HorizontalAlignment.Right;
        _elapsed.VerticalAlignment = VerticalAlignment.Center;
        _total.VerticalAlignment = VerticalAlignment.Center;
        _progress.Children.Add(_elapsed);
        Grid.SetColumn(_seek, 1);
        _progress.Children.Add(_seek);
        Grid.SetColumn(_total, 2);
        _progress.Children.Add(_total);
        _seek.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => _draggingSeek = true), true);
        _seek.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) =>
        {
            _draggingSeek = false;
            _player.Seek(_seek.Value);
        }), true);
        _seek.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler((_, _) => _draggingSeek = false), true);
        _seek.ValueChanged += (_, e) =>
        {
            if (_updatingSeek) return;
            _elapsed.Text = Ui.Clock(e.NewValue);
            if (!_draggingSeek) _player.Seek(e.NewValue); // 키보드로 옮길 때
        };

        // 재생 단추: 흰 원 + 검은 아이콘. 처음 싣는 중엔 아이콘 대신 도는 고리.
        _playPause.Background = Theme.TextPrimary;
        _playPause.Resources["ButtonBackgroundPointerOver"] = Theme.White(0.88);
        _playPause.Resources["ButtonBackgroundPressed"] = Theme.White(0.72);
        _playPause.Resources["ButtonBackgroundDisabled"] = Theme.White(0.35);
        _playPause.AllowFocusOnInteraction = false;
        _playIcon.HorizontalAlignment = HorizontalAlignment.Center;
        _playIcon.VerticalAlignment = VerticalAlignment.Center;
        _playPause.Content = new Grid { Children = { _playIcon, _buffering } };

        _repeatButton.Face.Children.Add(_repeatDot);
        _lyricsButton.Clicked += ToggleLyrics;
        _repeatButton.Clicked += _player.CycleRepeat;
        _previousButton.Clicked += _player.Previous;
        _nextButton.Clicked += _player.Next;
        _fullScreenButton.Clicked += ToggleFullScreen;
        _queueButton.Clicked += ToggleQueue;

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 22,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 12, 0, 0),
            Children =
            {
                _lyricsButton.Button,
                _repeatButton.Button,
                _previousButton.Button,
                _playPause,
                _nextButton.Button,
                _fullScreenButton.Button,
                _queueButton.Button,
            },
        };
        foreach (var button in buttons.Children.OfType<Button>()) button.VerticalAlignment = VerticalAlignment.Center;

        return new StackPanel { Height = ControlsHeight, Children = { _progress, buttons } };
    }

    private void BuildQueuePanel()
    {
        var header = new Grid
        {
            Padding = new Thickness(18, 16, 12, 10),
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
        };
        header.Children.Add(new StackPanel { Spacing = 3, Children = { Ui.Text("다음 트랙", 18, FontWeights.Bold), _queueSubtitle } });
        var close = Ui.CircleButton(FocusGlyph.Close, "재생목록 닫기", 28, ToggleQueue, filled: true);
        close.AllowFocusOnInteraction = false;
        close.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(close, 1);
        header.Children.Add(close);

        var scroller = new ScrollViewer
        {
            Content = _queueRows,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        _queueEmpty.HorizontalAlignment = HorizontalAlignment.Center;
        _queueEmpty.VerticalAlignment = VerticalAlignment.Center;
        _queueEmpty.Visibility = Visibility.Collapsed;

        var grid = new Grid
        {
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
            },
        };
        grid.Children.Add(header);
        Grid.SetRow(scroller, 1);
        grid.Children.Add(scroller);
        Grid.SetRow(_queueEmpty, 1);
        grid.Children.Add(_queueEmpty);
        _queuePanel.Child = grid;
        Grid.SetColumn(_queuePanel, 1);
        _body.Children.Add(_queuePanel);
    }

    /// 아트 크기는 남는 높이와 폭으로 정한다 (Mac과 같은 계산). 가사·재생목록·전체화면을 바꾸면 다시 잰다.
    private void LayoutStage()
    {
        if (_closed) return;
        var width = _stage.ActualWidth;
        var height = _stage.ActualHeight;
        if (width <= 0 || height <= 0) return;

        var fixedHeight = StageTopMargin + ArtGap + TitleBlockHeight + ControlsHeight + BottomMargin
            + (_showsLyrics ? LyricsGap + LyricsHeight : 0);
        var maxArt = _isFullScreen ? 760 : 620;
        var byHeight = height - fixedHeight;
        var byWidth = (width - 96) / _artAspect;
        var artHeight = Math.Max(Math.Min(Math.Min(byHeight, byWidth), maxArt / Math.Max(_artAspect, 1)), 140);
        _art.Height = artHeight;
        _art.Width = artHeight * _artAspect;
        // 일시정지 때 줄어드는 기준점을 아트 가운데로
        _art.CenterPoint = new Vector3((float)(_art.Width / 2), (float)(artHeight / 2), 0);

        var controlWidth = Math.Min(Math.Max(width - 96, 320), 640);
        _titleBlock.Width = controlWidth;
        _progress.Width = controlWidth;

        var lyricsWidth = Math.Max(Math.Min(width - 64, 900), 240);
        if (Math.Abs(lyricsWidth - _lyricsWidth) > 0.5)
        {
            _lyricsWidth = lyricsWidth;
            ResizeLyricRows();
        }
        _lyricsHost.Width = _lyricsWidth;
    }

    // MARK: 재생 상태 따라가기

    private void OnPlayerChanged()
    {
        if (_closed) return;
        if (!DispatcherQueue.HasThreadAccess)
        {
            DispatcherQueue.TryEnqueue(OnPlayerChanged);
            return;
        }
        Update();
    }

    /// player.Changed는 1초에 네 번쯤 온다. 바뀐 것만 다시 그린다 (아트·제목은 곡이 바뀔 때만).
    private void Update()
    {
        var track = _player.Current;
        if (track?.VideoId != _shownVideoId) ShowTrack(track);

        var playing = _player.IsPlaying;
        _aurora.SetAnimating(playing);
        if (playing != _shownPlaying)
        {
            _shownPlaying = playing;
            Ui.SetIcon(_playIcon, playing ? Glyph.Pause : Glyph.Play);
            // 재생 삼각형은 살짝 오른쪽에 둬야 가운데로 보인다
            _playIcon.Margin = new Thickness(playing ? 0 : 3, 0, 0, 0);
            var label = playing ? "일시정지" : "재생";
            ToolTipService.SetToolTip(_playPause, $"{label} (Space)");
            AutomationProperties.SetName(_playPause, label);
        }
        var buffering = _player.IsBuffering && !playing;
        _buffering.IsActive = buffering;
        _buffering.Visibility = buffering ? Visibility.Visible : Visibility.Collapsed;
        _playIcon.Visibility = buffering ? Visibility.Collapsed : Visibility.Visible;
        _playPause.IsEnabled = track != null;

        var scale = playing || _player.IsBuffering ? 1f : 0.94f;
        if (scale != _artScale)
        {
            _artScale = scale;
            // 일시정지하면 살짝 물러난다 (Mac: 스프링 0.5초, 감쇠 0.72)
            Motion.Animate(_art, "play", _playScale, scale, Curve.Spring(0.5, 0.72), v => { _playScale = v; ApplyArtScale(); });
        }

        var repeat = _player.Repeat;
        if (repeat != _shownRepeat)
        {
            _shownRepeat = repeat;
            Ui.SetIcon(_repeatButton.Icon, repeat == RepeatMode.One ? Glyph.RepeatOne : Glyph.RepeatAll);
            Ui.SetIconBrush(_repeatButton.Icon, repeat == RepeatMode.Off ? Theme.TextSecondary : Theme.Accent);
            _repeatDot.Opacity = repeat == RepeatMode.Off ? 0 : 1;
            var state = repeat switch
            {
                RepeatMode.Off => "반복 끔",
                RepeatMode.All => "재생목록 반복",
                _ => "한 곡 반복",
            };
            ToolTipService.SetToolTip(_repeatButton.Button, $"{state} — 눌러서 바꾸기");
            AutomationProperties.SetName(_repeatButton.Button, "반복");
            AutomationProperties.SetItemStatus(_repeatButton.Button, state);
        }
        _nextButton.SetEnabled(_player.HasNext);

        SyncVolume();
        RenderLyricsIfNeeded();
        if (_showsQueue) RenderQueue();
    }

    private void ShowTrack(QueueTrack? track)
    {
        _shownVideoId = track?.VideoId;
        _artAspect = track is { ThumbnailAspect: > 1.2 } ? 16.0 / 9 : 1;
        if (track?.ThumbnailUrl is Uri url)
        {
            // 큰 아트는 썸네일 주소를 1200px로 바꿔 선명하게 (googleusercontent 주소만 바뀐다).
            // 가장 클 때(전체화면) 폭이 760이라 그만큼만 푼다 (16:9도 폭 760, 높이 428).
            _art.Background = Ui.Art(JsonPath.Resized(url, 1200), 760, 760 / _artAspect, 14).Background;
            // 바탕: 아주 작게(32px) 풀어서 창 크기로 늘리면 흐린 것처럼 번진다 (Win2D 없이 흐림 대신)
            _backdrop.Background = new ImageBrush
            {
                ImageSource = new BitmapImage(url) { DecodePixelWidth = 32, DecodePixelType = DecodePixelType.Physical },
                Stretch = Stretch.UniformToFill,
            };
            _ = TintAsync(url);
        }
        else
        {
            _art.Background = Theme.Raised;
            _backdrop.Background = null;
        }
        _ = ShowTitleAsync(track);
        LayoutStage();
    }

    private async Task TintAsync(Uri url)
    {
        var generation = ++_tintGeneration;
        var color = await ArtColors.ForAsync(url);
        if (generation == _tintGeneration && color is { } c) _aurora.SetColor(c);
    }

    private void ApplyArtScale() => Motion.SetScale(_art, _appearScale * _playScale);

    /// 곡이 바뀌면 옛 제목은 위로 밀려 올라가며 사라지고 새 제목은 아래에서 올라온다 (Mac .push(from: .bottom), 스프링 0.5초)
    private Task ShowTitleAsync(QueueTrack? track)
    {
        ++_titleGeneration;
        if (Ui.AnimationsEnabled && _title.Text.Length > 0 && _titleBlock.ActualHeight > 0)
        {
            var push = Curve.Spring(0.5, 0.86);
            var ghost = new StackPanel { Spacing = _titleBlock.Spacing, Height = _titleBlock.Height, Margin = _titleBlock.Margin, IsHitTestVisible = false };
            ghost.Children.Add(Copy(_title));
            ghost.Children.Add(Copy(_artist));
            _titleHost.Children.Add(ghost);
            var rise = _titleBlock.ActualHeight;
            Motion.Y(ghost, -rise, push, from: _titleBlock.Translation.Y);
            Motion.Opacity(ghost, 0, push, from: _titleBlock.Opacity, done: () => _titleHost.Children.Remove(ghost));
            Motion.Y(_titleBlock, 0, push, from: rise);
            Motion.Opacity(_titleBlock, 1, push, from: 0);
        }
        _title.Text = track?.Title ?? "재생 중인 곡이 없어요";
        _artist.Text = track == null
            ? ""
            : string.Join(" • ", new[] { track.Artist, track.Album }.Where(part => !string.IsNullOrEmpty(part)));
        ToolTipService.SetToolTip(_titleBlock, track == null ? null : $"{track.Title}\n{track.Artist}");
        return Task.CompletedTask;
    }

    private static TextBlock Copy(TextBlock text) => new()
    {
        Text = text.Text,
        FontSize = text.FontSize,
        FontWeight = text.FontWeight,
        Foreground = text.Foreground,
        CharacterSpacing = text.CharacterSpacing,
        TextAlignment = text.TextAlignment,
        TextTrimming = text.TextTrimming,
        TextWrapping = text.TextWrapping,
        MaxLines = text.MaxLines,
    };

    /// 볼륨 막대를 지금 볼륨에 맞춘다. 0–100 막대가 정수로 맞춰지며 다시 볼륨을 쓰지 않게 막는다.
    private void SyncVolume()
    {
        var volume = _player.Volume;
        var iconName = Glyph.VolumeFor(volume);
        if (iconName != _volumeIconName)
        {
            _volumeIconName = iconName;
            _volumeIcon.Child = Ui.Icon(iconName, 13, Theme.TextSecondary);
        }
        var target = volume * 100;
        if (Math.Abs(_volume.Value - target) < 0.51) return;
        _updatingVolume = true;
        _volume.Value = target;
        _updatingVolume = false;
    }

    /// 100ms마다 (일시정지 중엔 250ms): 진행 막대, 가사 줄, 간주 점, 위쪽 막대 숨기기
    private void OnTick(DispatcherQueueTimer sender, object args)
    {
        if (_closed) return;
        UpdateProgress();
        FollowLyrics();
        HideChromeIfIdle();
        var interval = TimeSpan.FromMilliseconds(_player.IsPlaying ? 100 : 250);
        if (sender.Interval != interval) sender.Interval = interval;
    }

    private void UpdateProgress()
    {
        if (_draggingSeek) return;
        var duration = _player.Duration;
        var time = Math.Max(0, _player.EstimatedTime());
        if (duration > 0) time = Math.Min(time, duration);
        _updatingSeek = true;
        _seek.Maximum = Math.Max(duration, 1);
        _seek.Value = Math.Min(time, _seek.Maximum);
        _seek.IsEnabled = duration > 0;
        _updatingSeek = false;
        _elapsed.Text = Ui.Clock(time);
        _total.Text = Ui.Clock(duration);
    }

    private void OnVisibilityChanged(object sender, WindowVisibilityChangedEventArgs args)
    {
        if (_closed) return;
        // 최소화하면 시계를 멈춘다
        if (args.Visible)
        {
            if (!_ticker.IsRunning) _ticker.Start();
        }
        else
        {
            _ticker.Stop();
        }
    }

    private void OnSettingChanged(string key)
    {
        if (_closed) return;
        if (!DispatcherQueue.HasThreadAccess)
        {
            DispatcherQueue.TryEnqueue(() => OnSettingChanged(key));
            return;
        }
        switch (key)
        {
            case "focusShowsLyrics":
                // 설정 창에서 바꿨을 때 (이 창의 가사 단추와 같은 값)
                if (AppSettings.FocusShowsLyrics != _showsLyrics)
                {
                    _showsLyrics = AppSettings.FocusShowsLyrics;
                    ApplyLyricsVisibility();
                }
                break;
            case "lyricsShowInterludes":
                RenderLyricsIfNeeded(force: true);
                break;
            case "focusAutoHideDelay":
                Wake();
                break;
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_closed) return;
        UpdateCaptionInset();
        if (_root.XamlRoot != null) _root.XamlRoot.Changed += (_, _) => UpdateCaptionInset();
        LayoutStage();
        // 단축키가 바로 듣게 포커스를 창 안에 둔다 (프로그램 포커스라 테두리는 안 그려진다)
        _playPause.Focus(FocusState.Programmatic);
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        if (_closed) return;
        _closed = true;
        _ticker.Stop();
        _ticker.Tick -= OnTick;
        _player.Changed -= OnPlayerChanged;
        AppSettings.Changed -= OnSettingChanged;
        _appWindow.Changed -= OnAppWindowChanged;
        SetLyricsViewer(false);
        if (_instance == this) _instance = null;
        OpenChanged?.Invoke();
    }

    // MARK: 단축키

    /// Space는 가속기가 아니라 여기서 먼저 가로챈다. 마우스로 누른 단추가 포커스를 들고 있으면
    /// 단추도 Space를 받아 한 번 더 눌리기 때문 (키보드 Tab으로 고른 단추·막대만 Space를 그대로 받는다).
    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Space) return;
        if (FocusManager.GetFocusedElement(_root.XamlRoot) is Control { FocusState: FocusState.Keyboard }) return;
        e.Handled = true;
        if (!e.KeyStatus.WasKeyDown) _player.TogglePlayPause();
    }

    private void AddShortcut(VirtualKey key, VirtualKeyModifiers modifiers, Action action)
    {
        var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        accelerator.Invoked += (_, e) =>
        {
            e.Handled = true;
            action();
        };
        _root.KeyboardAccelerators.Add(accelerator);
    }

    // MARK: 전체화면

    private void ToggleFullScreen()
    {
        if (_closed) return;
        if (_isFullScreen)
        {
            _appWindow.SetPresenter(AppWindowPresenterKind.Overlapped);
            if (_appWindow.Presenter is OverlappedPresenter overlapped) ApplyMinimumSize(overlapped);
        }
        else
        {
            _appWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
        }
        ApplyPresenter();
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (!_closed && args.DidPresenterChange) ApplyPresenter();
    }

    private void ApplyPresenter()
    {
        _isFullScreen = _appWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen;
        Ui.SetIcon(_fullScreenButton.Icon, _isFullScreen ? FocusGlyph.BackToWindow : FocusGlyph.FullScreen);
        _fullScreenButton.SetLabel(_isFullScreen ? "전체화면 끝내기 (F11)" : "전체화면 (F11)");
        _closeButton.Visibility = _isFullScreen ? Visibility.Visible : Visibility.Collapsed;
        UpdateCaptionInset();
        LayoutStage();
        Wake();
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        // 화면이 다시 배치될 때도 이동이 올 수 있어서, 자리가 실제로 바뀐 것만 센다
        var point = e.GetCurrentPoint(_root).Position;
        if (point == _lastPointer) return;
        _lastPointer = point;
        Wake();
    }

    /// 위쪽 막대를 다시 보이고 멈춤 시계를 처음부터
    private void Wake()
    {
        _lastPointerMove = DateTimeOffset.Now;
        if (!_chromeVisible) SetChromeVisible(true);
    }

    /// 전체화면에서 포인터가 설정한 시간(기본 2.5초, 0이면 숨기지 않음) 동안 멈춰 있으면 위쪽 막대를 숨긴다.
    /// 포인터 숨기기는 하지 않는다 (WinUI 3에는 빈 포인터를 정하는 공개 API가 없다). 그래서 Mac처럼 포인터가
    /// 창 밖에 있는지 따질 필요도 없다 (F11로 들어가고 포인터를 안 움직여도 숨는다).
    private void HideChromeIfIdle()
    {
        if (!_chromeVisible || !_isFullScreen) return;
        var delay = AppSettings.FocusAutoHideDelay;
        if (delay <= 0 || (DateTimeOffset.Now - _lastPointerMove).TotalSeconds < delay) return;
        SetChromeVisible(false);
    }

    private void SetChromeVisible(bool visible)
    {
        _chromeVisible = visible;
        _topBar.Opacity = visible ? 1 : 0;
        // 숨은 볼륨 막대가 눌리지 않게
        _topBar.IsHitTestVisible = visible;
    }

    // MARK: 가사

    private void ToggleLyrics()
    {
        _showsLyrics = !_showsLyrics;
        // 설정 창의 "가사 보이기"와 같은 값 (바뀌었다는 알림은 위 OnSettingChanged에서 같은 값이라 무시된다)
        AppSettings.FocusShowsLyrics = _showsLyrics;
        ApplyLyricsVisibility();
    }

    private void ApplyLyricsVisibility()
    {
        _lyricsButton.SetActive(_showsLyrics);
        _lyricsButton.SetLabel(_showsLyrics ? "가사 숨기기" : "가사");
        _lyricsHost.Visibility = _showsLyrics ? Visibility.Visible : Visibility.Collapsed;
        if (!_showsLyrics)
        {
            ClearLyrics();
            _shownLyrics = null;
            _shownLyricsVideoId = null;
        }
        SetLyricsViewer(_showsLyrics);
        RenderLyricsIfNeeded();
        LayoutStage();
    }

    /// 가사를 보일 때만 플레이어에 "가사를 보는 곳"으로 센다: 곡이 바뀌면 새 가사를 받게 된다.
    /// 가사를 숨겨 두면 LRCLIB·지니에 요청하지 않는다.
    private void SetLyricsViewer(bool wants)
    {
        if (wants == _countsAsLyricsViewer) return;
        _countsAsLyricsViewer = wants;
        _player.ExternalLyricsViewers = Math.Max(0, _player.ExternalLyricsViewers + (wants ? 1 : -1));
        if (wants) _player.LoadLyricsIfNeeded();
    }

    private void RenderLyricsIfNeeded(bool force = false)
    {
        if (!_showsLyrics) return;
        var state = _player.Lyrics;
        var videoId = _player.Current?.VideoId;
        if (!force && ReferenceEquals(state, _shownLyrics) && videoId == _shownLyricsVideoId) return;
        _shownLyrics = state;
        _shownLyricsVideoId = videoId;
        ClearLyrics();
        if (videoId == null) return;

        switch (state)
        {
            case LyricsState.Loaded { Value: var lyrics }:
                if (!lyrics.IsSynced)
                {
                    ShowStaticLyrics(lyrics);
                    break;
                }
                var timeline = new LyricTimeline(lyrics, AppSettings.LyricsShowInterludes);
                if (timeline.Rows.Count == 0) ShowLyricsNote("이 곡은 가사가 없어요");
                else ShowSyncedLyrics(timeline);
                break;
            case LyricsState.Unavailable:
                ShowLyricsNote("이 곡은 가사가 없어요");
                break;
            case LyricsState.Failed:
                ShowLyricsNote("가사를 불러오지 못했어요", retry: true);
                break;
            default:
                ShowLyricsNote("가사를 불러오는 중…");
                break;
        }
    }

    private void ClearLyrics()
    {
        _lyricsHost.Children.Clear();
        ToolTipService.SetToolTip(_lyricsHost, null);
        _timeline = null;
        _lyricCanvas = null;
        _lyricRowsPanel = null;
        _lyricRows.Clear();
        _activeRow = null;
    }

    private void ShowLyricsNote(string text, bool retry = false)
    {
        var note = Ui.Text(text, 15, FontWeights.Medium, Theme.TextTertiary);
        note.VerticalAlignment = VerticalAlignment.Center;
        if (!retry)
        {
            note.HorizontalAlignment = HorizontalAlignment.Center;
            _lyricsHost.Children.Add(note);
            return;
        }
        _lyricsHost.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { note, Ui.Pill("다시 시도", _player.RetryLyrics) },
        });
    }

    /// 시간 정보가 없는 가사: 따라갈 수 없으니 앞의 세 줄만 가만히 보여 준다
    private void ShowStaticLyrics(Lyrics lyrics)
    {
        var lines = lyrics.Lines.Where(line => !string.IsNullOrWhiteSpace(line.Text)).Take(3).ToList();
        if (lines.Count == 0)
        {
            ShowLyricsNote("이 곡은 가사가 없어요");
            return;
        }
        var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        foreach (var line in lines)
        {
            var text = Ui.Text(line.Text.Trim(), 22, FontWeights.SemiBold, Theme.TextSecondary);
            text.TextAlignment = TextAlignment.Center;
            text.VerticalAlignment = VerticalAlignment.Center;
            panel.Children.Add(new Border { Height = LyricRowHeight, Padding = new Thickness(24, 0, 24, 0), Child = text });
        }
        ToolTipService.SetToolTip(_lyricsHost, "시간 정보가 없는 가사라 노래를 따라가지 않아요");
        _lyricsHost.Children.Add(panel);
    }

    /// 시간 가사: 모든 행을 세로로 늘어놓고, 지금 행이 가운데 칸에 오도록 목록을 위아래로 민다.
    /// 세 칸 높이로 자른 Canvas 안에 두어야 밀려난 행도 잘리지 않고 그려진다 (Grid는 칸 밖을 미리 잘라 버린다).
    private void ShowSyncedLyrics(LyricTimeline timeline)
    {
        _timeline = timeline;
        var panel = new StackPanel { Width = _lyricsWidth };
        for (var index = 0; index < timeline.Rows.Count; index++)
        {
            var source = timeline.Rows[index];
            var row = source is LyricTimeline.Row.Interlude interlude
                ? InterludeRow(interlude.From, interlude.End, index)
                : LineRow(source is LyricTimeline.Row.Line line ? line.Value.Text : "", source.Start ?? 0, index);
            _lyricRows.Add(row);
            panel.Children.Add(row.Root);
        }
        var canvas = new Canvas
        {
            Width = _lyricsWidth,
            Height = LyricsHeight,
            HorizontalAlignment = HorizontalAlignment.Left,
            Clip = new RectangleGeometry { Rect = new Rect(0, 0, _lyricsWidth, LyricsHeight) },
        };
        canvas.Children.Add(panel);
        _lyricCanvas = canvas;
        _lyricRowsPanel = panel;
        _lyricsHost.Children.Add(canvas);

        _activeRow = timeline.ActiveRow(_player.LyricsTime() + LyricsLead);
        // 처음 자리는 움직임 없이 잡고, 그다음 바뀜부터 미끄러지게
        _lyricsSettled = false;
        ApplyActiveRow();
        _lyricsSettled = true;
    }

    private bool _lyricsSettled;

    private LyricRow LineRow(string raw, double start, int index)
    {
        var words = string.IsNullOrWhiteSpace(raw) ? "♪" : raw.Trim();
        // 한 줄로만 쓴다: 길면 Viewbox가 글자를 줄이고(최소 0.55배), 그래도 넘치면 말줄임
        var text = new TextBlock
        {
            Text = words,
            FontSize = 26,
            FontWeight = FontWeights.Bold,
            CharacterSpacing = -12,
            Foreground = Theme.TextPrimary,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var box = new Viewbox
        {
            Child = text,
            Stretch = Stretch.Uniform,
            StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var row = new LyricRow(RowRoot(box, index, start), start, 0, box, text, null);
        SizeLineText(row);
        AutomationProperties.SetName(row.Root, words);
        return row;
    }

    /// 간주 칸: 가운데에 점 세 개, 지금 간주면 또렷해지며 하나씩 차오른다
    private LyricRow InterludeRow(double start, double end, int index)
    {
        var dots = new Ellipse[3];
        var strip = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        for (var i = 0; i < dots.Length; i++)
        {
            dots[i] = new Ellipse { Width = 11, Height = 11, Fill = Theme.TextPrimary, Opacity = 0.3 };
            strip.Children.Add(dots[i]);
        }
        var row = new LyricRow(RowRoot(strip, index, start), start, end, null, null, dots);
        AutomationProperties.SetName(row.Root, "간주");
        return row;
    }

    private Border RowRoot(UIElement child, int index, double start)
    {
        var root = new Border
        {
            Width = _lyricsWidth,
            Height = LyricRowHeight,
            // 투명 바탕이 있어야 글자 사이 빈 곳도 눌린다
            Background = Theme.Transparent,
            Child = child,
            CenterPoint = new Vector3((float)(_lyricsWidth / 2), (float)(LyricRowHeight / 2), 0),
        };
        AutomationProperties.SetHelpText(root, "눌러서 이 부분으로 이동");
        root.Tapped += (_, e) =>
        {
            e.Handled = true;
            JumpToLyric(index, start);
        };
        return root;
    }

    private void SizeLineText(LyricRow row)
    {
        if (row.Box == null || row.Text == null) return;
        var room = Math.Max(_lyricsWidth - 48, 1);
        row.Box.MaxWidth = room;
        row.Text.MaxWidth = room / MinimumLyricScale;
    }

    /// 창 폭이 바뀌면 가사 행 폭과 자르는 칸을 맞춘다
    private void ResizeLyricRows()
    {
        if (_lyricCanvas == null || _lyricRowsPanel == null) return;
        _lyricCanvas.Width = _lyricsWidth;
        _lyricCanvas.Clip = new RectangleGeometry { Rect = new Rect(0, 0, _lyricsWidth, LyricsHeight) };
        _lyricRowsPanel.Width = _lyricsWidth;
        foreach (var row in _lyricRows)
        {
            row.Root.Width = _lyricsWidth;
            row.Root.CenterPoint = new Vector3((float)(_lyricsWidth / 2), (float)(LyricRowHeight / 2), 0);
            SizeLineText(row);
        }
    }

    /// 재생 위치를 보며 지금 행을 고른다. 행이 바뀔 때만 다시 그리고, 간주 중이면 점을 채운다.
    private void FollowLyrics()
    {
        if (_timeline == null) return;
        var time = _player.LyricsTime();
        var index = _timeline.ActiveRow(time + LyricsLead);
        if (index != _activeRow)
        {
            _activeRow = index;
            ApplyActiveRow();
        }
        if (_activeRow is int active && active < _lyricRows.Count && _lyricRows[active].Dots != null)
        {
            var row = _lyricRows[active];
            var progress = Math.Clamp((time - row.Start) / Math.Max(row.End - row.Start, 0.1), 0, 1);
            FillDots(row, progress * 3);
        }
    }

    /// 가운데 칸(1번)에 지금 행이 오도록 목록을 민다. 첫 줄 전(null)이면 첫 줄이 아래 칸에서 기다린다.
    private void ApplyActiveRow()
    {
        if (_lyricRowsPanel == null) return;
        var active = _activeRow ?? -1;
        // 목록은 스프링(0.55초, 감쇠 0.86)으로 미끄러지고, 줄 상태는 0.45초 easeInOut으로 바뀐다 (Mac FocusLyrics)
        var slide = _lyricsSettled ? Curve.Spring(0.55, 0.86) : Curve.Linear(0);
        var fade = _lyricsSettled ? Curve.EaseInOut(0.45) : Curve.Linear(0);
        Motion.Y(_lyricRowsPanel, (1 - active) * LyricRowHeight, slide);
        for (var index = 0; index < _lyricRows.Count; index++)
        {
            var row = _lyricRows[index];
            // 세 칸 밖으로 밀린 행은 잘려서 안 보이니 눌리지도, 읽히지도 않게
            var visible = Math.Abs(index - active) <= 1;
            if (visible != row.Visible)
            {
                row.Visible = visible;
                row.Root.IsHitTestVisible = visible;
                AutomationProperties.SetAccessibilityView(row.Root, visible ? AccessibilityView.Content : AccessibilityView.Raw);
            }

            var state = index == active ? LineState.Current : index < active ? LineState.Past : LineState.Upcoming;
            if (state == row.State) continue;
            row.State = state;
            float scale;
            if (row.Dots != null)
            {
                Motion.Opacity(row.Root, state switch { LineState.Current => 1, LineState.Past => 0.25, _ => 0.45 }, fade);
                scale = state == LineState.Current ? 1.3f : 0.9f;
                if (state != LineState.Current) FillDots(row, state == LineState.Past ? 3 : 0);
            }
            else
            {
                Motion.Opacity(row.Root, state switch { LineState.Current => 1, LineState.Past => 0.32, _ => 0.45 }, fade);
                scale = state == LineState.Current ? 1f : 0.8f;
            }
            var root = row.Root;
            Motion.Animate(root, "scale", root.Scale.X, scale, fade, v => root.Scale = new Vector3((float)v, (float)v, 1));
        }
    }

    /// 점 i는 fill이 i에서 i+1로 갈 때 흐림(0.3)에서 또렷함(1)으로 찬다
    private static void FillDots(LyricRow row, double fill)
    {
        if (row.Dots == null) return;
        for (var i = 0; i < row.Dots.Length; i++)
        {
            row.Dots[i].Opacity = 0.3 + 0.7 * Math.Clamp(fill - i, 0, 1);
        }
    }

    /// 줄을 누르면 그 시각으로 가고 (멈춰 있었으면 재생), 기다리지 않고 바로 그 줄을 가운데로
    private void JumpToLyric(int index, double start)
    {
        _player.SeekToLyric(start);
        if (!_player.IsPlaying) _player.TogglePlayPause();
        _activeRow = index;
        ApplyActiveRow();
    }

    private enum LineState { Unknown, Past, Current, Upcoming }

    private sealed class LyricRow(Border root, double start, double end, Viewbox? box, TextBlock? text, Ellipse[]? dots)
    {
        public Border Root { get; } = root;
        public double Start { get; } = start;
        /// 간주 끝 (가사 줄은 0)
        public double End { get; } = end;
        public Viewbox? Box { get; } = box;
        public TextBlock? Text { get; } = text;
        /// 간주 칸이면 점 세 개
        public Ellipse[]? Dots { get; } = dots;
        public LineState State { get; set; } = LineState.Unknown;
        public bool? Visible { get; set; }
    }

    // MARK: 재생목록

    private void ToggleQueue()
    {
        _showsQueue = !_showsQueue;
        _queueButton.SetActive(_showsQueue);
        _queueButton.SetLabel(_showsQueue ? "재생목록 닫기" : "재생목록");
        var generation = ++_queueGeneration;
        var hidden = new Vector3((float)(QueueWidth + QueueGap * 2), 0, 0);
        if (_showsQueue)
        {
            RenderQueue();
            var wasHidden = _queuePanel.Visibility == Visibility.Collapsed;
            _queuePanel.Visibility = Visibility.Visible;
            ScrollQueueToCurrent(animated: false);
            // 오른쪽 밖에서 밀려 들어오며 나타난다 (Mac: .move(edge: .trailing) + 투명도, 스프링 0.55초)
            Motion.X(_queuePanel, 0, QueueToggle, from: wasHidden ? hidden.X : null);
            Motion.Opacity(_queuePanel, 1, QueueToggle, from: wasHidden ? 0 : null);
        }
        else
        {
            Motion.X(_queuePanel, hidden.X, QueueToggle);
            Motion.Opacity(_queuePanel, 0, QueueToggle, done: () =>
            {
                if (_closed || generation != _queueGeneration || _showsQueue) return;
                _queuePanel.Visibility = Visibility.Collapsed;
            });
        }
    }

    private static readonly Curve QueueToggle = Curve.Spring(0.55, 0.86);

    /// 밀려 나가는 움직임이 끝난 뒤 자리를 비운다 (무대가 다시 넓어진다)
    /// 창이 넓으면 재생목록이 무대를 옆으로 밀고(두 번째 열), 좁으면 무대 위 오른쪽에 떠서 덮는다(첫 번째 열).
    private void PlaceQueuePanel()
    {
        var column = _body.ActualWidth >= QueueWidth + QueueGap + StageMinWidth ? 1 : 0;
        if (Grid.GetColumn(_queuePanel) != column) Grid.SetColumn(_queuePanel, column);
    }

    /// 목록이 바뀌었을 때(새 큐, 이어 받은 곡)만 행을 다시 만들고, 곡만 바뀌었으면 강조만 옮긴다.
    private void RenderQueue()
    {
        var queue = _player.Queue;
        if (!ReferenceEquals(queue, _shownQueue) || queue.Count != _shownQueueCount)
        {
            _shownQueue = queue;
            _shownQueueCount = queue.Count;
            _shownQueueIndex = int.MinValue;
            _queueRows.Children.Clear();
            _queueRowViews.Clear();
            for (var index = 0; index < queue.Count; index++)
            {
                var view = QueueRow(queue[index], index);
                _queueRowViews.Add(view);
                _queueRows.Children.Add(view.Outer);
            }
            _queueEmpty.Visibility = queue.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        var title = _player.QueueTitle;
        _queueSubtitle.Text = string.IsNullOrEmpty(title) ? "" : $"재생 중 · {title}";
        _queueSubtitle.Visibility = string.IsNullOrEmpty(title) ? Visibility.Collapsed : Visibility.Visible;

        var current = _player.CurrentIndex ?? -1;
        if (current == _shownQueueIndex) return;
        var first = _shownQueueIndex == int.MinValue;
        _shownQueueIndex = current;
        for (var index = 0; index < _queueRowViews.Count; index++)
        {
            var view = _queueRowViews[index];
            view.Outer.Background = index == current ? Theme.Fill : null;
            view.Title.Foreground = index == current ? Theme.Accent : Theme.TextPrimary;
            // 이미 지나간 곡은 흐리게
            view.Outer.Opacity = current >= 0 && index < current ? 0.6 : 1;
        }
        if (!first) ScrollQueueToCurrent(animated: true);
    }

    private QueueRowView QueueRow(QueueTrack track, int index)
    {
        var grid = new Grid
        {
            ColumnSpacing = 12,
            Padding = new Thickness(8, 6, 10, 6),
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(40) },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
        };
        grid.Children.Add(Ui.Art(track.ThumbnailUrl, 40, 40, 4));
        var title = Ui.Text(track.Title, 13, FontWeights.SemiBold);
        var texts = new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { title, Ui.Text(track.Artist, 12, FontWeights.Normal, Theme.TextSecondary) },
        };
        Grid.SetColumn(texts, 1);
        grid.Children.Add(texts);
        if (!string.IsNullOrEmpty(track.Length))
        {
            var length = Ui.Text(track.Length, 12, FontWeights.Normal, Theme.TextTertiary);
            length.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(length, 2);
            grid.Children.Add(length);
        }
        var pressable = Ui.Pressable(grid, () => _player.Start(index), radius: 8);
        AutomationProperties.SetName(pressable, $"{track.Title}, {track.Artist}");
        ToolTipService.SetToolTip(pressable, $"{track.Title}\n{track.Artist}");
        // 강조 바탕은 바깥 테두리에 (Pressable은 포인터가 나가면 자기 바탕을 투명으로 되돌린다)
        return new QueueRowView(new Border { CornerRadius = new CornerRadius(8), Child = pressable }, title);
    }

    private void ScrollQueueToCurrent(bool animated)
    {
        var current = _player.CurrentIndex ?? -1;
        if (current < 0 || current >= _queueRowViews.Count) return;
        var row = _queueRowViews[current].Outer;
        // 막 보이게 된 목록은 자리가 잡힌 다음에 옮겨야 한다
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (_closed || !_showsQueue) return;
            row.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0, AnimationDesired = animated && _animates });
        });
    }

    private sealed record QueueRowView(Border Outer, TextBlock Title);

    // MARK: 도우미

    /// 위에서 아래로 갈수록 어두워지는 막 (글자가 아트에 묻히지 않게, Mac과 같은 0.35 → 0.8)
    private static LinearGradientBrush ShadeBrush() => new()
    {
        StartPoint = new Point(0, 0),
        EndPoint = new Point(0, 1),
        GradientStops = new GradientStopCollection
        {
            new GradientStop { Color = ColorHelper.FromArgb(90, 0, 0, 0), Offset = 0 },
            new GradientStop { Color = ColorHelper.FromArgb(140, 0, 0, 0), Offset = 0.5 },
            new GradientStop { Color = ColorHelper.FromArgb(205, 0, 0, 0), Offset = 1 },
        },
    };

    /// 막대의 채운 부분과 손잡이를 강조색 대신 흰색으로 (Mac 집중 모드의 .tint(.white))
    private static void Whiten(Slider slider)
    {
        foreach (var key in new[]
        {
            "SliderTrackValueFill", "SliderTrackValueFillPointerOver", "SliderTrackValueFillPressed",
            "SliderThumbBackground", "SliderThumbBackgroundPointerOver", "SliderThumbBackgroundPressed",
        })
        {
            slider.Resources[key] = Theme.TextPrimary;
        }
        slider.Resources["SliderTrackFill"] = Theme.White(0.2);
        slider.Resources["SliderTrackFillPointerOver"] = Theme.White(0.28);
        slider.Resources["SliderTrackFillPressed"] = Theme.White(0.28);
    }

    /// 동그란 아이콘 단추. 켜진 상태(가사·재생목록)는 흰 원 + 검은 아이콘 (Mac PanelToggleButton).
    private sealed class RoundButton
    {
        private readonly Ellipse _disc;
        private readonly Brush _iconBrush;
        /// 화면에 보이는 아이콘 (글꼴 Icon이거나 앱이 그린 것)
        private readonly FrameworkElement _shown;

        /// <param name="drawn">글꼴 대신 앱이 그린 아이콘 이름 (Icons.Names)</param>
        public RoundButton(string glyph, string label, double size, double iconSize, Brush? iconBrush = null, string? drawn = null)
        {
            _iconBrush = iconBrush ?? Theme.TextSecondary;
            Icon = Ui.Icon(glyph, iconSize, _iconBrush);
            Icon.HorizontalAlignment = HorizontalAlignment.Center;
            Icon.VerticalAlignment = VerticalAlignment.Center;
            _shown = Icon; // 글꼴 대신 그린 아이콘 (Mac 모양)
            _disc = new Ellipse { Width = size, Height = size, Fill = Theme.Transparent, IsHitTestVisible = false };
            Face = new Grid { Width = size, Height = size, Children = { _disc, _shown } };
            Button = Ui.CircleButton(glyph, label, size, () => Clicked?.Invoke());
            Button.Content = Face;
            // 마우스로 누른 단추가 포커스를 가져가지 않게 (Space는 언제나 재생/일시정지)
            Button.AllowFocusOnInteraction = false;
            // 못 누를 때(다음 곡 없음) 회색 원이 생기지 않게
            Button.Resources["ButtonBackgroundDisabled"] = Theme.Transparent;
        }

        public Button Button { get; }
        public Grid Face { get; }
        public FrameworkElement Icon { get; }
        public event Action? Clicked;

        public void SetActive(bool active)
        {
            _disc.Fill = active ? Theme.TextPrimary : Theme.Transparent;
            Ui.SetIconBrush(_shown, active ? Theme.Black(1) : _iconBrush);
            AutomationProperties.SetItemStatus(Button, active ? "켜짐" : "꺼짐");
        }

        public void SetLabel(string label)
        {
            ToolTipService.SetToolTip(Button, label);
            AutomationProperties.SetName(Button, label);
        }

        public void SetEnabled(bool enabled)
        {
            if (Button.IsEnabled == enabled) return;
            Button.IsEnabled = enabled;
            _shown.Opacity = enabled ? 1 : 0.35;
        }
    }
}
