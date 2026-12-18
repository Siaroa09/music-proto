using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Animation;
using YTMusic.Core;

namespace YTMusic.App;

/// 아래 재생 막대: 아트 · 곡 정보 | 이전 · 재생 · 다음 · 반복 + 진행 막대 | 볼륨. (Mac 버전 PlayerBar.swift)
/// 곡이 없으면 접혀 있다가, 처음 재생하면 아래에서 올라온다.
public sealed class PlayerBar : Grid
{
    private readonly PlayerController _player;
    private readonly Border _art = Ui.Art(null, 56, 56, 6);
    private readonly TextBlock _title = Ui.Text("", 14, FontWeights.SemiBold);
    private readonly TextBlock _artist = Ui.Text("", 13, FontWeights.Normal, Theme.TextSecondary);
    private readonly Button _playPause;
    private readonly Button _repeat;
    private readonly Slider _seek = new() { Minimum = 0, Maximum = 1, StepFrequency = 0.1, IsThumbToolTipEnabled = false, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _elapsed = Ui.Text("0:00", 11, FontWeights.Normal, Theme.TextTertiary);
    private readonly TextBlock _total = Ui.Text("0:00", 11, FontWeights.Normal, Theme.TextTertiary);
    private readonly TextBlock _error = Ui.Text("", 12, FontWeights.Medium, Theme.Accent);
    private readonly Button _videoButton;
    private readonly Button _lyricsButton;
    private readonly Button _queueButton;
    private readonly Slider _volume;
    /// <summary>볼륨 크기에 맞는 스피커 (앱이 그린 아이콘, 0이면 음소거 모양)</summary>
    private readonly Border _volumeIcon = new() { Width = 18, VerticalAlignment = VerticalAlignment.Center };
    private string? _volumeIconName;
    private string? _shownVideoId;
    private bool _updating;
    private bool _updatingVolume;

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
        now.Children.Add(_art);
        var texts = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 260 };
        texts.Children.Add(_title);
        texts.Children.Add(_artist);
        texts.Children.Add(_error);
        now.Children.Add(texts);
        Children.Add(now);

        // 가운데: 버튼 + 진행 막대
        _playPause = Ui.CircleButton(Glyph.Play, "재생 (Space)", 40, player.TogglePlayPause);
        _playPause.Background = Theme.TextPrimary;
        ((FontIcon)_playPause.Content).Foreground = Theme.Black(1);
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
        _volume = new Slider { Minimum = 0, Maximum = 100, Value = player.Volume * 100, Width = 110, VerticalAlignment = VerticalAlignment.Center };
        _volume.ValueChanged += (_, e) =>
        {
            if (!_updatingVolume) _player.SetVolume(e.NewValue / 100);
        };
        _videoButton = Ui.CircleButton(Glyph.Video, "영상 보기 (Ctrl+Shift+V)", 34, () => _player.SetVideoOpen(!_player.IsVideoOpen));
        _lyricsButton = Ui.CircleButton(Glyph.Lyrics, "가사 (Ctrl+Shift+L)", 34, () => _player.TogglePanel(PanelTab.Lyrics));
        _lyricsButton.Content = Icons.Get(Icons.Names.Lyrics, 15);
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
        _seek.AddHandler(PointerPressedEvent, new PointerEventHandler((_, _) => _dragging = true), true);
        _seek.AddHandler(PointerReleasedEvent, new PointerEventHandler((_, _) =>
        {
            _dragging = false;
            _player.Seek(_seek.Value);
        }), true);
        _seek.AddHandler(PointerCaptureLostEvent, new PointerEventHandler((_, _) => _dragging = false), true);
        _seek.ValueChanged += (_, e) =>
        {
            if (_updating) return;
            _elapsed.Text = Ui.Clock(e.NewValue);
            if (!_dragging) _player.Seek(e.NewValue); // 키보드로 옮길 때
        };

        // 단축키: Space 재생/일시정지, Ctrl+←/→ 이전/다음
        AddAccelerator(Windows.System.VirtualKey.Space, Windows.System.VirtualKeyModifiers.None, player.TogglePlayPause);
        AddAccelerator(Windows.System.VirtualKey.Left, Windows.System.VirtualKeyModifiers.Control, player.Previous);
        AddAccelerator(Windows.System.VirtualKey.Right, Windows.System.VirtualKeyModifiers.Control, player.Next);

        UpdateVolumeIcon();
        player.Changed += Update;
        Transitions = [new EntranceThemeTransition { FromVerticalOffset = 60 }];
    }

    private static void SetToggled(Button button, bool on)
    {
        button.Background = on ? Theme.TextPrimary : Theme.Transparent;
        ((IconElement)button.Content).Foreground = on ? Theme.Black(1) : Theme.TextPrimary;
    }

    private void UpdateVolumeIcon()
    {
        var name = Icons.VolumeName(_player.Volume);
        if (name == _volumeIconName) return;
        _volumeIconName = name;
        _volumeIcon.Child = Icons.Get(name, 16, Theme.TextSecondary);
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
        Visibility = current != null || _player.IsBuffering ? Visibility.Visible : Visibility.Collapsed;
        _error.Text = _player.ErrorText ?? "";
        _error.Visibility = _player.ErrorText == null ? Visibility.Collapsed : Visibility.Visible;
        if (current == null) return;

        if (current.VideoId != _shownVideoId)
        {
            _shownVideoId = current.VideoId;
            _title.Text = current.Title;
            _artist.Text = current.Artist;
            // 노래는 1:1, 뮤직비디오는 16:9 아트
            _art.Width = 56 * Math.Clamp(current.ThumbnailAspect, 1, 16.0 / 9);
            var fresh = Ui.Art(current.ThumbnailUrl, _art.Width, 56, 6);
            _art.Background = fresh.Background;
        }

        // 켜진 패널·영상 버튼은 흰 동그라미로 (Mac 재생 막대와 같은 표시)
        SetToggled(_videoButton, _player.IsVideoOpen);
        SetToggled(_lyricsButton, _player.IsPanelOpen && _player.PanelTab == PanelTab.Lyrics);
        SetToggled(_queueButton, _player.IsPanelOpen && _player.PanelTab == PanelTab.Queue);
        UpdateVolumeIcon();
        if (Math.Abs(_volume.Value - _player.Volume * 100) > 0.5)
        {
            _updatingVolume = true;
            _volume.Value = _player.Volume * 100;
            _updatingVolume = false;
        }

        ((FontIcon)_playPause.Content).Glyph = _player.IsPlaying ? Glyph.Pause : Glyph.Play;
        ToolTipService.SetToolTip(_playPause, _player.IsPlaying ? "일시정지 (Space)" : "재생 (Space)");
        var repeatIcon = (FontIcon)_repeat.Content;
        repeatIcon.Glyph = _player.Repeat == RepeatMode.One ? Glyph.RepeatOne : Glyph.RepeatAll;
        repeatIcon.Foreground = _player.Repeat == RepeatMode.Off ? Theme.TextSecondary : Theme.Accent;
        ToolTipService.SetToolTip(_repeat, _player.Repeat switch
        {
            RepeatMode.Off => "반복 끔",
            RepeatMode.All => "재생목록 반복",
            _ => "한 곡 반복",
        });

        if (_dragging) return;
        _updating = true;
        _seek.Maximum = Math.Max(_player.Duration, 1);
        _seek.Value = Math.Min(_player.CurrentTime, _seek.Maximum);
        _updating = false;
        _elapsed.Text = Ui.Clock(_player.CurrentTime);
        _total.Text = Ui.Clock(_player.Duration);
    }
}
