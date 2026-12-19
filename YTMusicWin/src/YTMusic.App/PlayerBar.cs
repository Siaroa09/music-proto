using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using YTMusic.Core;

namespace YTMusic.App;

/// 아래 재생 막대: 아트 · 곡 정보 | 이전 · 재생 · 다음 · 반복 + 진행 막대 | 볼륨. (Mac 버전 PlayerBar.swift)
/// 곡이 없으면 접혀 있다가, 처음 재생하면 아래에서 올라온다 (스프링 0.5초: 본문이 그만큼 줄어든다).
/// 곡이 바뀌면 제목은 아래에서 밀려 올라오고 아트는 겹쳐 바뀐다 (스프링 0.42초). 영상(16:9)이면 아트 틀이 옆으로 늘어난다.
/// 오른쪽 패널이 열려 있으면 아트는 패널로 날아가 있고(<see cref="MainWindow"/>), 그 자리엔 살아 있는 막대만 남는다.
public sealed class PlayerBar : Grid
{
    private static readonly Curve TrackCurve = Curve.Spring(0.42, 0.86);
    private static readonly Curve AspectCurve = Curve.Spring(0.55, 0.8);
    private static readonly Curve AppearCurve = Curve.Spring(0.5, 0.86);
    private static readonly Curve SymbolCurve = Curve.Spring(0.35, 0.7);

    private readonly PlayerController _player;
    /// 아트 자리: 아트(겹쳐 바뀜) + 패널이 열렸을 때의 막대 칸
    private readonly Grid _artSlot = new() { Width = 56, Height = 56 };
    private readonly Grid _art = new();
    private readonly Border _tile = new() { Background = Theme.Raised, CornerRadius = new CornerRadius(6), Opacity = 0, IsHitTestVisible = false };
    private readonly EqualizerBars _tileBars = new(Theme.Accent, 3, 18) { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Grid _texts = new() { MaxWidth = 260 };
    private bool _tileShown;
    private bool _appeared;
    private readonly Button _playPause;
    private readonly Button _repeat;
    /// 진행 막대: 포인터를 올리면 빨갛게 (Mac ScrubBar)
    private readonly ScrubBar _seek = new(Theme.Accent, "재생 위치") { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _elapsed = Ui.Text("0:00", 11, FontWeights.Normal, Theme.TextTertiary);
    private readonly TextBlock _total = Ui.Text("0:00", 11, FontWeights.Normal, Theme.TextTertiary);
    private readonly TextBlock _error = Ui.Text("", 12, FontWeights.Medium, Theme.Accent);
    private readonly Button _videoButton;
    private readonly Button _lyricsButton;
    private readonly Button _queueButton;
    /// 볼륨 막대: 포인터를 올리면 흰색 그대로 두꺼워진다 (Mac: activeColor .white)
    private readonly ScrubBar _volume = new(Theme.TextPrimary, "볼륨") { Width = 96, VerticalAlignment = VerticalAlignment.Center };
    /// <summary>볼륨 크기에 맞는 스피커 (앱이 그린 아이콘, 0이면 음소거 모양)</summary>
    private readonly Border _volumeIcon = new() { Width = 18, VerticalAlignment = VerticalAlignment.Center };
    private string? _volumeIconName;
    private string? _shownVideoId;

    /// <summary>집중 모드 버튼 (창이 연다)</summary>
    public event Action? FocusRequested;
    private bool _dragging;

    public PlayerBar(PlayerController player)
    {
        _player = player;
        Height = 88;
        Padding = new Thickness(Theme.Gutter, 0, 16, 0);
        Visibility = Visibility.Collapsed;
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star), MaxWidth = 720 });
        // 오른쪽 버튼 넷 + 볼륨은 약 320: 비율 칸이면 최소 창(1040)에서 잘려서, 필요한 만큼 먼저 준다
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // 왼쪽: 아트 + 제목/아티스트
        var now = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, VerticalAlignment = VerticalAlignment.Center };
        _artSlot.Children.Add(_art);
        _tile.Child = _tileBars;
        _artSlot.Children.Add(_tile);
        RoundedClip.Apply(_art, 6);
        now.Children.Add(_artSlot);
        var texts = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(_texts);
        texts.Children.Add(_error);
        now.Children.Add(texts);
        Children.Add(now);

        // 가운데: 버튼 + 진행 막대
        _playPause = Ui.CircleButton(Glyph.Play, "재생 (Space)", 40, player.TogglePlayPause);
        _playPause.Background = Theme.TextPrimary;
        Ui.SetIconBrush((FrameworkElement)_playPause.Content, Theme.Black(1));
        _repeat = Ui.CircleButton(Glyph.RepeatAll, "반복", 34, player.CycleRepeat);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, HorizontalAlignment = HorizontalAlignment.Center };
        buttons.Children.Add(Ui.CircleButton(Glyph.Previous, "이전 (Ctrl+←)", 34, player.Previous));
        buttons.Children.Add(_playPause);
        buttons.Children.Add(Ui.CircleButton(Glyph.Next, "다음 (Ctrl+→)", 34, player.Next));
        buttons.Children.Add(_repeat);

        var progress = new Grid
        {
            ColumnSpacing = 10,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(40) },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = new GridLength(40) },
            },
        };
        _elapsed.HorizontalAlignment = HorizontalAlignment.Right;
        _elapsed.VerticalAlignment = VerticalAlignment.Center;
        _total.VerticalAlignment = VerticalAlignment.Center;
        progress.Children.Add(_elapsed);
        Grid.SetColumn(_seek, 1);
        progress.Children.Add(_seek);
        Grid.SetColumn(_total, 2);
        progress.Children.Add(_total);

        var center = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        center.Children.Add(buttons);
        center.Children.Add(progress);
        Grid.SetColumn(center, 1);
        Children.Add(center);

        // 오른쪽: 영상 · 가사 · 재생목록 · 집중 모드 | 볼륨
        _volume.Value = player.Volume;
        // 끄는 동안에도 바로 들리게 볼륨을 바꾼다
        _volume.Preview += value => { if (value is { } v) _player.SetVolume(v); };
        _volume.Commit += value => _player.SetVolume(value);
        _videoButton = Ui.CircleButton(Glyph.Video, "영상 보기 (Ctrl+Shift+V)", 34, () => _player.SetVideoOpen(!_player.IsVideoOpen));
        _lyricsButton = Ui.CircleButton(Glyph.Lyrics, "가사 (Ctrl+Shift+L)", 34, () => _player.TogglePanel(PanelTab.Lyrics));
        _queueButton = Ui.CircleButton(Glyph.Queue, "재생목록 (Ctrl+Shift+U)", 34, () => _player.TogglePanel(PanelTab.Queue));
        var focus = Ui.CircleButton(Glyph.FullScreen, "집중 모드 (Ctrl+Shift+F)", 34, () => FocusRequested?.Invoke());
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(_videoButton);
        right.Children.Add(_lyricsButton);
        right.Children.Add(_queueButton);
        right.Children.Add(focus);
        right.Children.Add(new Border { Width = 8 });
        right.Children.Add(_volumeIcon);
        right.Children.Add(_volume);
        Grid.SetColumn(right, 2);
        Children.Add(right);

        // 진행 막대: 끄는 동안은 시간만 바꾸고, 놓을 때 그 자리로 옮긴다
        _seek.Preview += fraction =>
        {
            _dragging = fraction != null;
            if (fraction is { } f) _elapsed.Text = Ui.Clock(f * _player.Duration);
        };
        _seek.Commit += fraction => _player.Seek(fraction * _player.Duration);

        // 단축키: Space 재생/일시정지, Ctrl+←/→ 이전/다음
        AddAccelerator(Windows.System.VirtualKey.Space, Windows.System.VirtualKeyModifiers.None, player.TogglePlayPause);
        AddAccelerator(Windows.System.VirtualKey.Left, Windows.System.VirtualKeyModifiers.Control, player.Previous);
        AddAccelerator(Windows.System.VirtualKey.Right, Windows.System.VirtualKeyModifiers.Control, player.Next);

        // 켜고 끌 때 흰 동그라미가 0.18초에 걸쳐 (Mac: .animation(.easeOut(duration: 0.18), value: isActive))
        foreach (var button in new[] { _videoButton, _lyricsButton, _queueButton })
        {
            button.Background = new SolidColorBrush(Microsoft.UI.Colors.White) { Opacity = 0 };
            _toggled[button] = false;
        }
        _playPause.AddHandler(PointerPressedEvent, new PointerEventHandler((_, _) => Motion.Scale(_playPause, 0.9, Curve.Spring(0.25, 0.7))), true);

        UpdateVolumeIcon();
        player.Changed += Update;
    }

    /// <summary>지금 아트 자리 (오른쪽 패널로 날아갈 출발점)</summary>
    public FrameworkElement ArtElement => _artSlot;

    /// <summary>지금 아트 그림</summary>
    public Brush? ArtBrush => _art.Children.OfType<Border>().LastOrDefault()?.Background;

    /// <summary>날아가는 동안·패널이 열려 있는 동안 아트를 숨긴다</summary>
    public void SetArtHidden(bool hidden) => _art.Opacity = hidden ? 0 : 1;

    /// <summary>패널이 열리면 아트 자리에 막대 칸이 나타나고, 닫히면 사라진다 (겹쳐 바뀜)</summary>
    public void SetPanelOpen(bool open, Curve curve)
    {
        if (open == _tileShown) return;
        _tileShown = open;
        _tileBars.SetAnimating(open && _player.IsPlaying);
        Motion.Opacity(_tile, open ? 1 : 0, curve);
    }

    private readonly Dictionary<Button, bool> _toggled = [];

    private void SetToggled(Button button, bool on)
    {
        if (_toggled.TryGetValue(button, out var was) && was == on) return;
        _toggled[button] = on;
        if (button.Background is SolidColorBrush brush)
            Motion.Animate(brush, "opacity", brush.Opacity, on ? 1 : 0, Curve.EaseOut(0.18), v => brush.Opacity = Math.Clamp(v, 0, 1));
        Ui.SetIconBrush((FrameworkElement)button.Content, on ? Theme.Black(1) : Theme.TextPrimary);
    }

    /// <summary>아이콘이 바뀔 때 새 아이콘이 작게 시작해 튀어 오른다 (Mac symbolEffect .replace 비슷하게)</summary>
    private static void SwapIcon(FrameworkElement icon, string glyph, ref string? shown)
    {
        if (glyph == shown) return;
        var first = shown == null;
        shown = glyph;
        Ui.SetIcon(icon, glyph);
        if (first) return;
        Motion.Scale(icon, 1, SymbolCurve, from: 0.4);
        Motion.Opacity(icon, 1, SymbolCurve, from: 0);
    }

    private string? _playGlyph;
    private string? _repeatGlyph;

    /// <summary>
    /// 처음 곡이 생기면 아래에서 올라온다 (Mac: .move(edge: .bottom) + 투명도, 스프링 0.5초).
    /// 막대 높이만큼 아래 여백을 음수로 시작해 줄을 0에서 키운다: 본문이 함께 줄어들고 막대는 그 밑에서 따라 올라온다.
    /// </summary>
    private void Appear()
    {
        var full = Height + Theme.Gutter * 2;
        var margin = Margin;
        Motion.Animate(this, "rise", 0, 1, AppearCurve, p => Margin = new Thickness(margin.Left, margin.Top, margin.Right, margin.Bottom - full * (1 - p)));
        Motion.Opacity(this, 1, AppearCurve, from: 0);
    }

    private void UpdateVolumeIcon()
    {
        var name = Glyph.VolumeFor(_player.Volume);
        if (name == _volumeIconName) return;
        _volumeIconName = name;
        _volumeIcon.Child = Ui.Icon(name, 13, Theme.TextSecondary);
    }

    private void AddAccelerator(Windows.System.VirtualKey key, Windows.System.VirtualKeyModifiers modifiers, Action action)
    {
        var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers, ScopeOwner = null };
        accelerator.Invoked += (_, e) =>
        {
            // 글자를 입력하는 중이면 Space를 가로채지 않는다
            if (key == Windows.System.VirtualKey.Space && FocusManager.GetFocusedElement(XamlRoot) is TextBox) return;
            e.Handled = true;
            action();
        };
        KeyboardAccelerators.Add(accelerator);
    }

    private void Update()
    {
        var current = _player.Current;
        var shown = current != null || _player.IsBuffering;
        Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        if (shown && !_appeared)
        {
            _appeared = true;
            Appear();
        }
        _tileBars.SetAnimating(_tileShown && _player.IsPlaying);
        _error.Text = _player.ErrorText ?? "";
        _error.Visibility = _player.ErrorText == null ? Visibility.Collapsed : Visibility.Visible;
        if (current == null) return;

        if (current.VideoId != _shownVideoId)
        {
            var animated = _shownVideoId != null;
            _shownVideoId = current.VideoId;
            var texts = new StackPanel { Spacing = 3 };
            texts.Children.Add(Ui.Text(current.Title, 14, FontWeights.SemiBold));
            texts.Children.Add(Ui.Text(current.Artist, 12, FontWeights.Normal, Theme.TextSecondary));
            Swap.Push(_texts, texts, TrackCurve, animated);
            ToolTipService.SetToolTip(_texts, $"{current.Title}\n{current.Artist}");
            // 노래는 1:1, 뮤직비디오는 16:9 아트 (틀이 스프링으로 늘었다 줄어든다)
            var width = 56 * Math.Clamp(current.ThumbnailAspect > 1.2 ? 16.0 / 9 : 1, 1, 16.0 / 9);
            if (animated && Math.Abs(width - _artSlot.Width) > 0.5)
                Motion.Animate(_artSlot, "width", _artSlot.Width, width, AspectCurve, v => _artSlot.Width = Math.Max(1, v));
            else
                _artSlot.Width = width;
            var fresh = Ui.Art(current.ThumbnailUrl, 112, 112, 0);
            fresh.Width = double.NaN;
            fresh.Height = double.NaN;
            Swap.CrossFade(_art, fresh, TrackCurve, animated);
        }

        // 켜진 패널·영상 버튼은 흰 동그라미로 (Mac 재생 막대와 같은 표시)
        SetToggled(_videoButton, _player.IsVideoOpen);
        SetToggled(_lyricsButton, _player.IsPanelOpen && _player.PanelTab == PanelTab.Lyrics);
        SetToggled(_queueButton, _player.IsPanelOpen && _player.PanelTab == PanelTab.Queue);
        UpdateVolumeIcon();
        if (!_volume.IsDragging && Math.Abs(_volume.Value - _player.Volume) > 0.005) _volume.Value = _player.Volume;

        SwapIcon((FrameworkElement)_playPause.Content, _player.IsPlaying ? Glyph.Pause : Glyph.Play, ref _playGlyph);
        ToolTipService.SetToolTip(_playPause, _player.IsPlaying ? "일시정지 (Space)" : "재생 (Space)");
        var repeatIcon = (FrameworkElement)_repeat.Content;
        SwapIcon(repeatIcon, _player.Repeat == RepeatMode.One ? Glyph.RepeatOne : Glyph.RepeatAll, ref _repeatGlyph);
        Ui.SetIconBrush(repeatIcon, _player.Repeat == RepeatMode.Off ? Theme.TextSecondary : Theme.Accent);
        ToolTipService.SetToolTip(_repeat, _player.Repeat switch
        {
            RepeatMode.Off => "반복 끔",
            RepeatMode.All => "재생목록 반복",
            _ => "한 곡 반복",
        });

        _seek.IsActiveEnabled = _player.Duration > 0;
        if (_dragging) return;
        _seek.Value = _player.Duration > 0 ? _player.CurrentTime / _player.Duration : 0;
        _elapsed.Text = Ui.Clock(_player.CurrentTime);
        _total.Text = Ui.Clock(_player.Duration);
    }
}
