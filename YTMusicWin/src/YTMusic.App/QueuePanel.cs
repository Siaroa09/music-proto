using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using YTMusic.Core;

namespace YTMusic.App;

/// <summary>
/// 오른쪽 패널 (Mac QueuePanel.swift). 이 앱의 대표 장면:
/// 1. 패널이 오른쪽에서 스프링으로 밀려 들어오고 본문이 자리를 내준다 (<see cref="MainWindow"/>).
/// 2. 재생 막대의 아트가 패널 위쪽의 큰 아트 자리로 날아온다 (<see cref="ArtFlight"/>).
/// 3. 그 뒤에서 아트 색으로 만든 오로라가 피어나 천천히 돈다.
/// 4. 곡 목록이 한 줄씩 미끄러져 들어오고, "지금 재생 중" 바탕은 곡이 바뀔 때 목록을 따라 미끄러진다.
/// - 다음 트랙: 지금 곡의 큰 아트(노래 1:1, 영상 16:9)와 제목은 위에 고정, 아래 큐만 스크롤된다.
/// - 가사: 작은 아트·제목 머리 + 노래에 맞춰 넘어가는 가사(<see cref="LyricsView"/>).
/// - 탭을 바꾸면 고른 탭 밑줄이 미끄러지고, 내용은 좌우로 밀리며 바뀌고, 아트는 큰 자리 ↔ 작은 자리로 날아간다.
/// Windows "애니메이션 효과"를 끄면 움직임 없이 바로 바뀐다. (Mac의 줄 흐림 6pt는 WinUI에 요소 흐림이 없어 이동·투명도만)
/// </summary>
public sealed class QueuePanel : Grid
{
    private static readonly Curve TabCurve = Curve.Spring(0.42, 0.86);
    private static readonly Curve HeroCurve = Curve.Spring(0.5, 0.84);
    private static readonly Curve AspectCurve = Curve.Spring(0.55, 0.8);
    private static readonly Curve RowCurve = Curve.Spring(0.55, 0.82);
    private static readonly Curve HighlightCurve = Curve.Spring(0.45, 0.86);
    private static readonly Curve ScrollCurve = Curve.Spring(0.5, 0.9);
    private static readonly Curve HeadCurve = Curve.Spring(0.45, 0.85);
    private static readonly Curve Hover = Curve.EaseOut(0.12);
    private const double RowHeight = 56;
    private const double RowGap = 2;

    private readonly PlayerController _player;

    // 머리: 탭 + 닫기
    private readonly Grid _tabs = new();
    private readonly (Button Button, TextBlock Text, PanelTab Tab)[] _tabButtons;
    private readonly Border _underline = new() { Height = 2, CornerRadius = new CornerRadius(1), Background = Theme.TextPrimary, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Width = 0 };
    private readonly Grid _body = new();

    // 다음 트랙 탭
    private readonly Grid _queuePage = new();
    private readonly Grid _heroArtFrame = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Border _heroShadowHost = new();
    private readonly TintShadow _heroShadow;
    private readonly Grid _heroTexts = new();
    private readonly TextBlock _queueLabel = Ui.Text("", 12, FontWeights.SemiBold, Theme.TextSecondary);
    private readonly ScrollViewer _listScroll = new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
        HorizontalScrollMode = ScrollMode.Disabled,
    };
    private readonly Border _highlight = new() { Height = RowHeight, CornerRadius = new CornerRadius(8), Background = Theme.Fill, VerticalAlignment = VerticalAlignment.Top, Opacity = 0 };
    private readonly StackPanel _rows = new() { Spacing = RowGap };
    private readonly List<Row> _rowParts = [];

    // 가사 탭
    private readonly Grid _lyricsPage = new();
    private readonly Grid _smallArtFrame = new() { Height = 52, Width = 52 };
    private readonly Border _smallShadowHost = new();
    private readonly TintShadow _smallShadow;
    private readonly Grid _smallTexts = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly LyricsView _lyrics;

    /// <summary>탭을 바꿀 때 아트가 날아가는 층</summary>
    private readonly Canvas _flyLayer = new() { IsHitTestVisible = false };

    /// 패널 전체에 깔리는 빛 (Mac QueuePanel 배경의 Aurora): 지금 곡 아트 색, 재생 중에만 떠돈다
    private readonly Aurora _aurora = new();
    private readonly Grid _auroraHost = new() { IsHitTestVisible = false, Opacity = 0 };

    private string _queueKey = "";
    private int? _shownIndex;
    private string? _heroVideoId;
    private double _heroAspect = 1;
    private string? _headVideoId;
    private PanelTab? _shownTab;
    private string? _tintVideoId;
    private int _tintGeneration;
    private EqualizerBars? _currentBars;

    private sealed class Row
    {
        public required Border Root;
        public required Grid Content;
        public required Grid Art;
        public required TextBlock Title;
        public Border? Overlay;
        public bool Hovering;
    }

    public QueuePanel(PlayerController player)
    {
        _player = player;
        Background = Theme.Panel;
        CornerRadius = new CornerRadius(Theme.PanelRadius);
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // 빛: 위는 진하고 아래 목록 쪽은 은은하게. Mac은 알파 마스크로 아래를 걷어 내는데, WinUI엔 마스크가 없어
        // 같은 결과가 되게 패널색을 위에서 아래로 점점 진하게 덮는다 (마스크 1 → 0.55 → 0.2, 그 위에 패널색 0.55).
        _auroraHost.Children.Add(_aurora);
        _auroraHost.Children.Add(new Microsoft.UI.Xaml.Shapes.Rectangle
        {
            Fill = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0.5, 0),
                EndPoint = new Windows.Foundation.Point(0.5, 1),
                GradientStops =
                {
                    new GradientStop { Offset = 0, Color = ArtColors.WithAlpha(Theme.PanelColor, 0) },
                    new GradientStop { Offset = 0.5, Color = ArtColors.WithAlpha(Theme.PanelColor, 0.41) },
                    new GradientStop { Offset = 0.55, Color = ArtColors.WithAlpha(Theme.PanelColor, 0.45) },
                    new GradientStop { Offset = 1, Color = ArtColors.WithAlpha(Theme.PanelColor, 0.91) },
                },
            },
        });
        Grid.SetRowSpan(_auroraHost, 2);
        Children.Add(_auroraHost);
        RoundedClip.Apply(this, Theme.PanelRadius);

        // 머리: 탭(고른 탭 밑 흰 막대가 탭 사이를 미끄러진다) + 닫기 (Mac: 왼 12, 오른 14, 위 12, 아래 10)
        var header = new Grid
        {
            Padding = new Thickness(12, 12, 14, 10),
            ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }, new ColumnDefinition { Width = GridLength.Auto } },
        };
        var tabRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        _tabButtons = [Tab("다음 트랙", PanelTab.Queue), Tab("가사", PanelTab.Lyrics)];
        foreach (var tab in _tabButtons) tabRow.Children.Add(tab.Button);
        _tabs.Children.Add(tabRow);
        _tabs.Children.Add(_underline);
        _tabs.HorizontalAlignment = HorizontalAlignment.Left;
        header.Children.Add(_tabs);
        var close = Ui.CircleButton(Glyph.Close, "패널 닫기", 28, _player.ClosePanel, filled: true);
        close.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(close, 1);
        header.Children.Add(close);
        Children.Add(header);

        Grid.SetRow(_body, 1);
        Children.Add(_body);

        // 다음 트랙: 큰 아트 + 제목 (고정) / "재생 중 · 목록 이름" / 큐 (스크롤)
        _queuePage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _queuePage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _queuePage.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var hero = new StackPanel { Spacing = 14, Padding = new Thickness(20, 0, 20, 0) };
        var artHost = new Grid { Margin = new Thickness(8, 0, 8, 0) };
        artHost.Children.Add(_heroShadowHost);
        artHost.Children.Add(_heroArtFrame);
        RoundedClip.Apply(_heroArtFrame, 10);
        _heroShadow = new TintShadow(_heroShadowHost, 34, 16, 0.55);
        _heroArtFrame.SizeChanged += (_, _) => { _heroShadowHost.Width = _heroArtFrame.ActualWidth; _heroShadowHost.Height = _heroArtFrame.ActualHeight; };
        hero.Children.Add(artHost);
        hero.Children.Add(_heroTexts);
        _queuePage.Children.Add(hero);
        _queueLabel.Margin = new Thickness(20, 16, 20, 6);
        Grid.SetRow(_queueLabel, 1);
        _queuePage.Children.Add(_queueLabel);
        var list = new Grid { Padding = new Thickness(10, 0, 10, 16) };
        list.Children.Add(_highlight);
        list.Children.Add(_rows);
        _listScroll.Content = list;
        Grid.SetRow(_listScroll, 2);
        _queuePage.Children.Add(_listScroll);

        // 가사: 작은 아트·제목 머리 + 가사
        _lyrics = new LyricsView(player);
        _lyricsPage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _lyricsPage.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var head = new Grid
        {
            ColumnSpacing = 12,
            Padding = new Thickness(20, 0, 20, 6),
            ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) } },
        };
        var smallHost = new Grid();
        smallHost.Children.Add(_smallShadowHost);
        smallHost.Children.Add(_smallArtFrame);
        RoundedClip.Apply(_smallArtFrame, 6);
        _smallShadow = new TintShadow(_smallShadowHost, 12, 6, 0.5, inset: 2);
        _smallArtFrame.SizeChanged += (_, _) => { _smallShadowHost.Width = _smallArtFrame.ActualWidth; _smallShadowHost.Height = _smallArtFrame.ActualHeight; };
        head.Children.Add(smallHost);
        Grid.SetColumn(_smallTexts, 1);
        head.Children.Add(_smallTexts);
        _lyricsPage.Children.Add(head);
        Grid.SetRow(_lyrics, 1);
        _lyricsPage.Children.Add(_lyrics);

        Grid.SetRowSpan(_flyLayer, 2);
        Canvas.SetZIndex(_flyLayer, 10);
        Children.Add(_flyLayer);

        SizeChanged += (_, e) =>
        {
            if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 0.5) SizeHero();
        };
        Loaded += (_, _) =>
        {
            _player.Changed += Render;
            Render();
            PaintTabs(_player.PanelTab, animated: false);
            Appear();
        };
        Unloaded += (_, _) => _player.Changed -= Render;
    }

    // MARK: 바깥(MainWindow)에서 쓰는 것

    /// <summary>지금 탭의 아트 자리 (재생 막대 아트가 날아올 곳): 다음 트랙이면 큰 아트, 가사면 작은 아트</summary>
    public FrameworkElement ArtTarget => _player.PanelTab == PanelTab.Lyrics ? _smallArtFrame : _heroArtFrame;

    /// <summary>그 자리 아트의 모서리 반경</summary>
    public double ArtRadius => _player.PanelTab == PanelTab.Lyrics ? 6 : 10;

    /// <summary>그 자리 아트 그림 (날아가는 아트에 같은 그림을 쓴다)</summary>
    public Brush? ArtBrush => (ArtTarget as Panel)?.Children.OfType<Border>().LastOrDefault()?.Background;

    /// <summary>날아가는 동안 진짜 아트를 숨긴다</summary>
    public void SetArtHidden(bool hidden)
    {
        _heroArtFrame.Opacity = hidden && ArtTarget == _heroArtFrame ? 0 : 1;
        _smallArtFrame.Opacity = hidden && ArtTarget == _smallArtFrame ? 0 : 1;
    }

    /// <summary>붙이기 전에 내용을 채운다 (붙자마자 크기를 재서 아트를 날리려고)</summary>
    public void Refresh() => Render();

    // MARK: 등장

    /// <summary>패널이 열리면: 빛이 위에서 피어나고(0.9초 easeOut, 0.6배→1, 0→0.85), 큐가 한 줄씩 미끄러져 들어온다</summary>
    private void Appear()
    {
        Motion.Opacity(_auroraHost, 0.85, Curve.EaseOut(0.9), from: 0);
        Motion.Scale(_auroraHost, 1, Curve.EaseOut(0.9), 0.5, 0, from: 0.6);
        ScrollToCurrent(animated: false);
        if (_player.PanelTab != PanelTab.Queue) return;
        var current = _player.CurrentIndex ?? 0;
        for (var i = 0; i < _rowParts.Count; i++)
        {
            var rank = Math.Clamp(i - current, 0, 12);
            var delay = 0.12 + rank * 0.035;
            var root = _rowParts[i].Root;
            Motion.X(root, 0, RowCurve, delay, from: 36);
            Motion.Opacity(root, 1, RowCurve, delay, from: 0);
        }
    }

    // MARK: 머리

    private (Button, TextBlock, PanelTab) Tab(string title, PanelTab tab)
    {
        var text = Ui.Text(title, 14, FontWeights.SemiBold, Theme.TextSecondary);
        var button = new Button
        {
            Content = text,
            Padding = new Thickness(10, 6, 10, 8),
            Background = Theme.Transparent,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(6),
        };
        button.Resources["ButtonBackgroundPointerOver"] = Theme.Transparent;
        button.Resources["ButtonBackgroundPressed"] = Theme.Transparent;
        var hovering = false;
        button.PointerEntered += (_, _) => { hovering = true; Paint(); };
        button.PointerExited += (_, _) => { hovering = false; Paint(); };
        void Paint() => text.Foreground = hovering || _player.PanelTab == tab ? Theme.TextPrimary : Theme.TextSecondary;
        Ui.AddPress(button, 0.96);
        button.Click += (_, _) => _player.SelectPanelTab(tab);
        return (button, text, tab);
    }

    /// <summary>고른 탭: 굵게, 흰 글자, 밑줄이 그 글자 밑으로 미끄러진다</summary>
    private void PaintTabs(PanelTab tab, bool animated)
    {
        foreach (var (_, text, which) in _tabButtons)
        {
            text.FontWeight = which == tab ? FontWeights.Bold : FontWeights.SemiBold;
            text.Foreground = which == tab ? Theme.TextPrimary : Theme.TextSecondary;
        }
        if (_tabs.XamlRoot == null) return;
        _tabs.UpdateLayout();
        var selected = _tabButtons.First(t => t.Tab == tab).Text;
        if (selected.ActualWidth <= 0) return;
        var x = selected.TransformToVisual(_tabs).TransformPoint(new Windows.Foundation.Point(0, 0)).X;
        if (animated && _underline.Width > 0)
        {
            Motion.X(_underline, x, TabCurve);
            Motion.Animate(_underline, "width", _underline.Width, selected.ActualWidth, TabCurve, v => _underline.Width = Math.Max(0, v));
        }
        else
        {
            Motion.CancelAll(_underline);
            Motion.SetX(_underline, x);
            _underline.Width = selected.ActualWidth;
        }
    }

    // MARK: 그리기 (상태가 바뀐 것만)

    private void Render()
    {
        UpdateTint();
        _currentBars?.SetAnimating(_player.IsPlaying);
        var track = _player.Current;

        var tab = _player.PanelTab;
        if (_shownTab != tab)
        {
            var animated = _shownTab != null && IsLoaded;
            _shownTab = tab;
            SwitchTab(tab, animated);
        }
        if (track != null)
        {
            UpdateHero(track);
            UpdateHead(track);
        }
        _queueLabel.Text = _player.QueueTitle is { Length: > 0 } title ? $"재생 중 · {title}" : "";
        _queueLabel.Visibility = _queueLabel.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _queuePage.RowDefinitions[1].Height = _queueLabel.Text.Length > 0 ? GridLength.Auto : new GridLength(14);
        RenderQueue();
    }

    private void SwitchTab(PanelTab tab, bool animated)
    {
        PaintTabs(tab, animated);
        var incoming = tab == PanelTab.Queue ? (FrameworkElement)_queuePage : _lyricsPage;
        var outgoing = tab == PanelTab.Queue ? (FrameworkElement)_lyricsPage : _queuePage;
        var outgoingShown = _body.Children.Contains(outgoing);
        var incomingWasShown = _body.Children.Contains(incoming);
        if (!animated || !outgoingShown || !Ui.AnimationsEnabled)
        {
            Motion.CancelAll(outgoing);
            _body.Children.Remove(outgoing);
            if (!incomingWasShown) _body.Children.Add(incoming);
            Motion.Reset(incoming);
            return;
        }

        // 아트가 날아갈 출발점 (나가는 탭의 아트, 지금 자리)
        var fromArt = outgoing == _queuePage ? _heroArtFrame : _smallArtFrame;
        var toArt = incoming == _queuePage ? _heroArtFrame : _smallArtFrame;
        var from = fromArt.ActualWidth > 0 ? ArtFlight.Bounds(fromArt, this) : default;
        var brush = fromArt.Children.OfType<Border>().LastOrDefault()?.Background;

        // 다음 트랙은 왼쪽(-40)으로, 가사는 오른쪽(+40)으로 나가고 들어온다
        static double Side(FrameworkElement page, FrameworkElement queue) => page == queue ? -40 : 40;
        Motion.X(outgoing, Side(outgoing, _queuePage), TabCurve);
        Motion.Opacity(outgoing, 0, TabCurve, done: () => _body.Children.Remove(outgoing));

        if (!incomingWasShown)
        {
            Motion.CancelAll(incoming);
            incoming.Opacity = 0;
            incoming.Translation = default;
            _body.Children.Add(incoming);
        }
        // 들어오는 탭을 제자리(이동 0)에서 한 번 재서 아트의 도착점을 얻은 뒤 움직이기 시작한다
        Motion.CancelAll(incoming);
        var startX = incoming.Translation.X;
        incoming.Translation = default;
        _body.UpdateLayout();
        var to = toArt.ActualWidth > 0 ? ArtFlight.Bounds(toArt, this) : default;
        Motion.X(incoming, 0, TabCurve, from: incomingWasShown ? startX : Side(incoming, _queuePage));
        Motion.Opacity(incoming, 1, TabCurve);

        fromArt.Opacity = 0;
        toArt.Opacity = 0;
        ArtFlight.Fly(_flyLayer, from, to, fromArt == _heroArtFrame ? 10 : 6, toArt == _heroArtFrame ? 10 : 6, brush, TabCurve, () =>
        {
            _heroArtFrame.Opacity = 1;
            _smallArtFrame.Opacity = 1;
        });
    }

    // MARK: 큰 아트 + 제목

    private double HeroWidth => Math.Max(120, (ActualWidth > 0 ? ActualWidth : Width is > 0 ? Width : 360) - 56);

    private void SizeHero()
    {
        if (Motion.IsRunning(_heroArtFrame, "height")) return;
        _heroArtFrame.Height = HeroWidth / _heroAspect;
    }

    /// <summary>
    /// 곡이 바뀌면 (Mac: 스프링 0.5초): 새 아트는 1.06배에서 줄어들며 나타나고 옛 아트는 0.94배로 줄며 사라진다.
    /// 제목은 아래에서 밀려 올라온다. 노래 ↔ 영상으로 비율이 바뀌면 틀 높이가 스프링(0.55초)으로 바뀐다.
    /// </summary>
    private void UpdateHero(QueueTrack track)
    {
        if (track.VideoId == _heroVideoId) return;
        var animated = _heroVideoId != null && IsLoaded;
        _heroVideoId = track.VideoId;

        var layer = ArtLayer(JsonPath.Resized(track.ThumbnailUrl, 640) ?? track.ThumbnailUrl, 640);
        var old = _heroArtFrame.Children.OfType<Border>().ToList();
        _heroArtFrame.Children.Add(layer);
        if (animated && Ui.AnimationsEnabled)
        {
            foreach (var o in old)
            {
                Motion.Scale(o, 0.94, HeroCurve);
                Motion.Opacity(o, 0, HeroCurve, done: () => _heroArtFrame.Children.Remove(o));
            }
            Motion.Scale(layer, 1, HeroCurve, from: 1.06);
            Motion.Opacity(layer, 1, HeroCurve, from: 0);
        }
        else
        {
            foreach (var o in old) { Motion.CancelAll(o); _heroArtFrame.Children.Remove(o); }
        }

        var aspect = track.ThumbnailAspect > 1.2 ? 16.0 / 9 : 1;
        var targetHeight = HeroWidth / aspect;
        if (animated && Math.Abs(aspect - _heroAspect) > 0.01)
            Motion.Animate(_heroArtFrame, "height", double.IsNaN(_heroArtFrame.Height) ? targetHeight : _heroArtFrame.Height, targetHeight, AspectCurve, v => _heroArtFrame.Height = Math.Max(1, v));
        else if (!Motion.IsRunning(_heroArtFrame, "height"))
            _heroArtFrame.Height = targetHeight;
        _heroAspect = aspect;

        var texts = new StackPanel { Spacing = 4 };
        var title = Ui.Text(track.Title, 20, FontWeights.Bold, maxLines: 2);
        title.CharacterSpacing = -15;
        texts.Children.Add(title);
        texts.Children.Add(Ui.Text(string.Join(" • ", new[] { track.Artist, track.Album }.Where(s => !string.IsNullOrEmpty(s))), 13, FontWeights.Normal, Theme.TextSecondary));
        Swap.Push(_heroTexts, texts, HeroCurve, animated);
    }

    /// <summary>가사 탭 머리 (Mac: 스프링 0.45초, 아트는 겹쳐 바뀌고 제목은 아래에서 밀려 올라온다)</summary>
    private void UpdateHead(QueueTrack track)
    {
        if (track.VideoId == _headVideoId) return;
        var animated = _headVideoId != null && IsLoaded;
        _headVideoId = track.VideoId;
        var aspect = track.ThumbnailAspect > 1.2 ? 16.0 / 9 : 1;
        var width = 52 * aspect;
        if (animated && Math.Abs(_smallArtFrame.Width - width) > 0.5)
            Motion.Animate(_smallArtFrame, "width", _smallArtFrame.Width, width, AspectCurve, v => _smallArtFrame.Width = Math.Max(1, v));
        else
            _smallArtFrame.Width = width;
        Swap.CrossFade(_smallArtFrame, ArtLayer(track.ThumbnailUrl, 200), HeadCurve, animated);

        var texts = new StackPanel { Spacing = 2 };
        texts.Children.Add(Ui.Text(track.Title, 15, FontWeights.Bold));
        texts.Children.Add(Ui.Text(track.Artist, 12, FontWeights.Normal, Theme.TextSecondary));
        Swap.Push(_smallTexts, texts, HeadCurve, animated);
    }

    /// <summary>틀을 가득 채우는 아트 한 장 (틀이 둥글게 자른다)</summary>
    private static Border ArtLayer(Uri? url, int decode) => new()
    {
        Background = url == null ? Theme.Raised : new ImageBrush
        {
            ImageSource = new BitmapImage(url) { DecodePixelWidth = decode, DecodePixelType = DecodePixelType.Logical },
            Stretch = Stretch.UniformToFill,
        },
    };

    /// 지금 곡이 바뀌면 그 아트 색으로 (Mac ArtTint), 재생 중에만 빛이 떠돈다
    private async void UpdateTint()
    {
        _aurora.SetAnimating(_player.IsPlaying);
        var track = _player.Current;
        if (track?.VideoId == _tintVideoId) return;
        _tintVideoId = track?.VideoId;
        if (track?.ThumbnailUrl is not Uri url) return;
        var generation = ++_tintGeneration;
        var color = await ArtColors.ForAsync(url);
        if (generation != _tintGeneration || color is not { } c) return;
        _aurora.SetColor(c);
        _heroShadow.SetColor(c);
        _smallShadow.SetColor(c);
    }

    // MARK: 큐

    /// <summary>
    /// 큐: 곡 목록이 바뀌면 줄을 새로 만들고, 지금 위치만 바뀌면 줄은 그대로 두고
    /// 바탕을 미끄러뜨리고(스프링 0.45초) 지금 곡이 위에 오게 스크롤한다(스프링 0.5초).
    /// </summary>
    private void RenderQueue()
    {
        var queue = _player.Queue;
        var key = $"{queue.Count}|{(queue.Count > 0 ? queue[0].Id : Guid.Empty)}|{(queue.Count > 0 ? queue[^1].Id : Guid.Empty)}";
        if (key != _queueKey)
        {
            _queueKey = key;
            BuildRows(queue);
            _shownIndex = null;
        }
        var index = _player.CurrentIndex;
        if (index == _shownIndex) return;
        var animated = _shownIndex != null && IsLoaded;
        _shownIndex = index;
        MarkCurrent(index, animated);
        ScrollToCurrent(animated);
    }

    private void BuildRows(List<QueueTrack> queue)
    {
        _rows.Children.Clear();
        _rowParts.Clear();
        _currentBars = null;
        for (var i = 0; i < queue.Count; i++)
        {
            var row = MakeRow(queue[i], i);
            _rowParts.Add(row);
            _rows.Children.Add(row.Root);
        }
        if (queue.Count == 0)
        {
            var empty = Ui.Text("재생 중인 곡이 없어요.", 13, FontWeights.Normal, Theme.TextTertiary);
            empty.Margin = new Thickness(10, 8, 10, 0);
            _rows.Children.Add(empty);
        }
    }

    /// <summary>Mac QueueRow: 44 아트 · 제목/아티스트 · 길이, 높이 56. 포인터를 올리면 아트 위에 재생 표시.</summary>
    private Row MakeRow(QueueTrack track, int index)
    {
        var content = new Grid
        {
            ColumnSpacing = 12,
            Height = RowHeight,
            Padding = new Thickness(8, 0, 8, 0),
            ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(44) }, new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }, new ColumnDefinition { Width = GridLength.Auto } },
        };
        var art = new Grid { Width = 44, Height = 44, VerticalAlignment = VerticalAlignment.Center };
        art.Children.Add(Ui.Art(track.ThumbnailUrl, 44, 44, 4));
        content.Children.Add(art);
        var texts = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        var title = Ui.Text(track.Title, 13, FontWeights.SemiBold);
        texts.Children.Add(title);
        texts.Children.Add(Ui.Text(track.Artist, 12, FontWeights.Normal, Theme.TextSecondary));
        Grid.SetColumn(texts, 1);
        content.Children.Add(texts);
        if (track.Length is { } length)
        {
            var time = Ui.Text(length, 11, FontWeights.Medium, Theme.TextTertiary);
            time.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(time, 2);
            content.Children.Add(time);
        }
        var root = new Border { Child = content, CornerRadius = new CornerRadius(8), Background = Theme.Transparent };
        var row = new Row { Root = root, Content = content, Art = art, Title = title };
        root.PointerEntered += (_, _) => SetHover(row, index, true);
        root.PointerExited += (_, _) => SetHover(row, index, false);
        Ui.AddPress(root, 0.98);
        root.Tapped += (_, e) =>
        {
            e.Handled = true;
            _player.Start(index);
        };
        ToolTipService.SetToolTip(root, $"{track.Title}\n{track.Artist}");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(root, $"{track.Title}, {track.Artist}");
        return row;
    }

    /// <summary>포인터를 올리면: 바탕이 옅게, 지난 곡도 또렷하게, 아트 위에 재생 표시 (지금 곡은 막대 그대로)</summary>
    private void SetHover(Row row, int index, bool hovering)
    {
        row.Hovering = hovering;
        var isCurrent = index == _player.CurrentIndex;
        row.Root.Background = hovering && !isCurrent ? Theme.Hover : Theme.Transparent;
        Motion.Opacity(row.Content, RestOpacity(index, hovering), Hover);
        if (isCurrent) return;
        if (hovering && row.Overlay == null)
        {
            row.Overlay = new Border
            {
                Background = Theme.Black(0.45),
                CornerRadius = new CornerRadius(4),
                IsHitTestVisible = false,
                Child = Ui.Icon(Glyph.Play, 14, Theme.TextPrimary),
            };
            ((FrameworkElement)row.Overlay.Child).HorizontalAlignment = HorizontalAlignment.Center;
            ((FrameworkElement)row.Overlay.Child).VerticalAlignment = VerticalAlignment.Center;
            row.Art.Children.Add(row.Overlay);
        }
        else if (!hovering && row.Overlay != null)
        {
            row.Art.Children.Remove(row.Overlay);
            row.Overlay = null;
        }
    }

    /// 지난 곡은 반쯤 흐리게 (포인터를 올리면 또렷하게)
    private double RestOpacity(int index, bool hovering) => index < (_player.CurrentIndex ?? 0) && !hovering ? 0.5 : 1;

    /// <summary>지금 곡 표시: 바탕이 그 줄로 미끄러지고, 제목이 빨개지고, 아트 위에 막대가 선다</summary>
    private void MarkCurrent(int? index, bool animated)
    {
        var curve = animated ? HighlightCurve : Curve.Linear(0);
        for (var i = 0; i < _rowParts.Count; i++)
        {
            var row = _rowParts[i];
            var isCurrent = i == index;
            row.Title.Foreground = isCurrent ? Theme.Accent : Theme.TextPrimary;
            row.Root.Background = row.Hovering && !isCurrent ? Theme.Hover : Theme.Transparent;
            Motion.Opacity(row.Content, RestOpacity(i, row.Hovering), curve);
            if (row.Overlay != null && (isCurrent || row.Overlay.Tag is "bars"))
            {
                var overlay = row.Overlay;
                row.Overlay = null;
                if (animated) Motion.Opacity(overlay, 0, curve, done: () => row.Art.Children.Remove(overlay));
                else row.Art.Children.Remove(overlay);
            }
            if (isCurrent)
            {
                _currentBars = new EqualizerBars(Theme.Accent, 3, 16) { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                _currentBars.SetAnimating(_player.IsPlaying);
                row.Overlay = new Border { Background = Theme.Black(0.45), CornerRadius = new CornerRadius(4), Child = _currentBars, IsHitTestVisible = false, Tag = "bars" };
                row.Art.Children.Add(row.Overlay);
                if (animated) Motion.Opacity(row.Overlay, 1, curve, from: 0);
            }
        }
        if (index is int i2 && i2 >= 0 && i2 < _rowParts.Count)
        {
            var y = i2 * (RowHeight + RowGap);
            if (animated && _highlight.Opacity > 0) Motion.Y(_highlight, y, curve);
            else Motion.SetY(_highlight, y);
            _highlight.Opacity = 1;
        }
        else
        {
            _highlight.Opacity = 0;
        }
    }

    /// <summary>지금 곡 줄이 목록 맨 위에 오게 (Mac scrollTo anchor .top)</summary>
    private void ScrollToCurrent(bool animated)
    {
        if (_player.CurrentIndex is not int index || index < 0 || index >= _rowParts.Count) return;
        var target = Math.Min(index * (RowHeight + RowGap), Math.Max(0, _listScroll.ExtentHeight - _listScroll.ViewportHeight));
        if (_listScroll.ViewportHeight <= 0)
        {
            // 아직 레이아웃 전: 크기가 정해지면 바로 옮긴다
            Motion.AfterLayout(_listScroll, () => ScrollToCurrent(false));
            return;
        }
        if (animated)
            Motion.Animate(_listScroll, "scroll", _listScroll.VerticalOffset, target, ScrollCurve, v => _listScroll.ChangeView(null, Math.Max(0, v), null, true));
        else
            _listScroll.ChangeView(null, target, null, true);
    }
}
