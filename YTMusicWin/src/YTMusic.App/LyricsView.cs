using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using YTMusic.Core;

namespace YTMusic.App;

/// <summary>
/// 노래에 맞춰 넘어가는 가사 (Mac LyricsView.swift).
/// - 지금 줄은 흰색으로 은은하게 빛나고, 지난 줄은 흐리게(0.32), 다음 줄은 반쯤(0.5). 지금 줄이 아니면 0.985배.
///   줄 상태는 0.35초 easeOut으로 바뀐다.
/// - 지금 줄이 위쪽 32% 지점에 오도록 스프링(0.6초, 감쇠 0.86)으로 따라 스크롤한다. 사용자가 직접 스크롤하면 4초 동안 멈춘다.
/// - 줄을 누르면 그 줄의 시각으로 간다 (줄 사이 여백도 그 줄의 눌리는 범위). 포인터를 올리면 옅은 바탕.
/// - 전주·간주·빈 줄 자리에는 점 세 개가 다음 줄까지 1/8씩 차오른다.
/// - 가사를 받는 동안은 길이가 다른 막대들 위로 빛 띠가 지나간다.
/// 시각은 컨트롤러의 추정치(가사 타이밍 설정 반영)를 0.05초마다 보고 (0.12초 앞당겨: 귀에 더 맞게), 행이 바뀔 때만 상태를 바꾼다.
/// </summary>
public sealed class LyricsView : Grid
{
    private static readonly Curve StateCurve = Curve.EaseOut(0.35);
    private static readonly Curve FollowCurve = Curve.Spring(0.6, 0.86);
    private static readonly Curve HoverCurve = Curve.EaseOut(0.12);
    private static readonly Curve InterludeCurve = Curve.EaseInOut(0.45);
    private static readonly Curve DotCurve = Curve.EaseInOut(0.3);

    private readonly PlayerController _player;
    private readonly ScrollViewer _scroll = new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
        HorizontalScrollMode = ScrollMode.Disabled,
    };
    private readonly StackPanel _rows = new() { Padding = new Thickness(14, 24, 14, 260) };
    private readonly DispatcherQueueTimer _timer;
    private readonly List<LineView> _lines = [];
    private LyricTimeline? _timeline;
    private Lyrics? _shownLyrics;
    private LyricsState? _shownState;
    private bool _shownInterludes;
    private int? _active;
    private DateTimeOffset _userScrolledAt = DateTimeOffset.MinValue;
    private DateTimeOffset _programmaticUntil = DateTimeOffset.MinValue;
    private Skeleton? _skeleton;

    public double FontSize { get; init; } = 24;

    private enum LineState { Past, Current, Upcoming, Plain }

    /// <summary>한 행 (가사 줄 또는 간주 점)</summary>
    private sealed class LineView
    {
        public required Border Root;
        public required FrameworkElement Body;
        public TextBlock? Text;
        public Glow? Glow;
        public Ellipse[]? Dots;
        public LyricTimeline.Row.Interlude? Interlude;
        public LineState State = LineState.Upcoming;
        public bool Hovering;
        public double Fill = -1;
    }

    public LyricsView(PlayerController player)
    {
        _player = player;
        _scroll.Content = _rows;
        // 앱이 움직인 게 아닌 스크롤은 사용자가 굴린 것: 4초 동안 따라가기를 멈춘다
        _scroll.ViewChanged += (_, _) =>
        {
            if (DateTimeOffset.Now > _programmaticUntil && !Motion.IsRunning(_scroll, "follow")) _userScrolledAt = DateTimeOffset.Now;
        };
        _scroll.PointerWheelChanged += (_, _) =>
        {
            Motion.Cancel(_scroll, "follow");
            _userScrolledAt = DateTimeOffset.Now;
        };
        _timer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(50);
        _timer.Tick += (_, _) => Follow();
        Loaded += (_, _) =>
        {
            _player.Changed += Render;
            AppSettings.Changed += OnSettingChanged;
            _player.LoadLyricsIfNeeded();
            Render();
            _timer.Start();
        };
        Unloaded += (_, _) =>
        {
            _player.Changed -= Render;
            AppSettings.Changed -= OnSettingChanged;
            _timer.Stop();
            _skeleton?.Stop();
        };
    }

    private void OnSettingChanged(string key)
    {
        if (key == "lyricsShowInterludes") DispatcherQueue.TryEnqueue(Render);
    }

    private void Render()
    {
        var state = _player.Lyrics;
        var interludes = AppSettings.LyricsShowInterludes;
        if (state is LyricsState.Loaded loaded && _shownState is LyricsState.Loaded && ReferenceEquals(loaded.Value, _shownLyrics)
            && interludes == _shownInterludes)
        {
            return;
        }
        if (state == _shownState && state is not LyricsState.Loaded) return;
        var wasShown = _shownState != null;
        _shownState = state;
        _shownInterludes = interludes;
        _shownLyrics = (state as LyricsState.Loaded)?.Value;
        _active = null;
        _lines.Clear();
        _rows.Children.Clear();
        Motion.Cancel(_scroll, "follow");
        _skeleton?.Stop();
        _skeleton = null;
        Children.Clear();
        _timeline = null;

        FrameworkElement content;
        switch (state)
        {
            case LyricsState.Idle or LyricsState.Loading:
                _skeleton = new Skeleton();
                content = _skeleton;
                break;
            case LyricsState.Unavailable:
                content = Message(Symbols.TextQuote, "이 곡은 가사가 없어요.");
                break;
            case LyricsState.Failed failed:
                var panel = new StackPanel { Spacing = 12 };
                panel.Children.Add(Message(Symbols.ExclamationmarkTriangle, $"가사를 불러오지 못했어요.\n{failed.Message}"));
                var retry = Ui.Pill("다시 시도", _player.RetryLyrics);
                retry.Margin = new Thickness(24, 0, 24, 0);
                retry.HorizontalAlignment = HorizontalAlignment.Left;
                panel.Children.Add(retry);
                content = panel;
                break;
            case LyricsState.Loaded { Value: var lyrics }:
                Build(lyrics, interludes);
                content = _scroll;
                _programmaticUntil = DateTimeOffset.Now.AddMilliseconds(500);
                _userScrolledAt = DateTimeOffset.MinValue;
                _scroll.ChangeView(null, 0, null, true);
                break;
            default:
                return;
        }
        Children.Add(content);
        // 상태가 바뀌면 0.3초 easeOut으로 겹쳐 바뀐다 (Mac PlayerModel: withAnimation(.easeOut(duration: 0.3)))
        if (wasShown) Motion.Opacity(content, 1, Curve.EaseOut(0.3), from: 0);
        else Motion.Reset(content);
        if (state is LyricsState.Loaded) Follow(initial: true);
    }

    /// <summary>안내 한 줄 (Mac: 왼쪽에 아이콘, 14 medium)</summary>
    private static FrameworkElement Message(string symbol, string text)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Margin = new Thickness(24, 28, 24, 0) };
        var icon = Ui.Icon(symbol, 16, Theme.TextTertiary);
        icon.VerticalAlignment = VerticalAlignment.Top;
        row.Children.Add(icon);
        row.Children.Add(new TextBlock { Text = text, FontSize = 14, FontWeight = FontWeights.Medium, Foreground = Theme.TextSecondary, TextWrapping = TextWrapping.Wrap, MaxWidth = 280 });
        return row;
    }

    private void Build(Lyrics lyrics, bool interludes)
    {
        var timeline = new LyricTimeline(lyrics, interludes);
        _timeline = timeline;
        if (!lyrics.IsSynced)
        {
            var note = Ui.Text("이 곡은 시간 정보가 없는 가사예요", 11, FontWeights.SemiBold, Theme.TextTertiary);
            note.Margin = new Thickness(10, 0, 10, 8);
            _rows.Children.Add(note);
        }
        foreach (var row in timeline.Rows)
        {
            var line = row switch
            {
                LyricTimeline.Row.Interlude interlude => InterludeRow(interlude),
                LyricTimeline.Row.Line text => LineRow(text.Value, lyrics.IsSynced),
                _ => null,
            };
            if (line == null) continue;
            if (lyrics.IsSynced && row.Start is double start)
            {
                var index = _lines.Count;
                line.Root.Tapped += (_, e) =>
                {
                    e.Handled = true;
                    _player.SeekToLyric(start);
                    if (!_player.IsPlaying) _player.TogglePlayPause();
                    _userScrolledAt = DateTimeOffset.MinValue;
                    SetActive(index, Curve.Spring(0.4, 0.85));
                };
                var hoverable = line;
                line.Root.PointerEntered += (_, _) => SetHover(hoverable, true);
                line.Root.PointerExited += (_, _) => SetHover(hoverable, false);
            }
            ApplyState(line, lyrics.IsSynced ? LineState.Upcoming : LineState.Plain, null);
            _lines.Add(line);
            _rows.Children.Add(line.Root);
        }
        if (lyrics.Source is { Length: > 0 } source)
        {
            var label = Ui.Text(source, 11, FontWeights.Medium, Theme.TextTertiary, maxLines: 2);
            label.Margin = new Thickness(10, 20, 10, 0);
            _rows.Children.Add(label);
        }
    }

    /// <summary>가사 한 줄: 24 bold, 자간 -0.3, 줄 사이 공백은 이 줄의 위아래 여백(눌리는 범위)</summary>
    private LineView LineRow(LyricLine line, bool synced)
    {
        var size = synced ? FontSize : FontSize * 0.75;
        var text = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(line.Text) ? "♪" : line.Text,
            FontSize = size,
            FontWeight = FontWeights.Bold,
            CharacterSpacing = (int)Math.Round(-0.3 / size * 1000),
            LineHeight = size * 1.2 + 3,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Theme.TextPrimary,
        };
        var body = new Grid();
        body.Children.Add(text);
        var root = new Border
        {
            Child = body,
            Padding = new Thickness(10, synced ? 8 : 5, 10, synced ? 8 : 5),
            Background = Theme.Transparent,
            CornerRadius = new CornerRadius(10),
        };
        var view = new LineView { Root = root, Body = body, Text = text };
        if (synced) view.Glow = new Glow(body, text);
        return view;
    }

    /// <summary>간주 자리: 점 세 개 (66×18 안, 지름은 높이의 62%), 줄 높이 40</summary>
    private static LineView InterludeRow(LyricTimeline.Row.Interlude interlude)
    {
        const double side = 18 * 0.62;
        var dots = new Ellipse[3];
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = side * 0.75, Height = 18, Width = 66, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        for (var i = 0; i < 3; i++)
        {
            dots[i] = new Ellipse { Width = side, Height = side, Fill = Theme.TextPrimary, Opacity = 0.28, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(dots[i]);
        }
        var root = new Border { Child = row, Height = 40, Padding = new Thickness(12, 0, 12, 0), Background = Theme.Transparent, CornerRadius = new CornerRadius(10) };
        return new LineView { Root = root, Body = row, Dots = dots, Interlude = interlude };
    }

    private void SetHover(LineView line, bool hovering)
    {
        line.Hovering = hovering;
        line.Root.Background = hovering ? Theme.Hover : Theme.Transparent;
        if (line.Text != null) Motion.Opacity(line.Body, TextOpacity(line), HoverCurve);
    }

    private static double TextOpacity(LineView line) => line.State switch
    {
        LineState.Current => 1,
        LineState.Past => line.Hovering ? 0.75 : 0.32,
        LineState.Upcoming => line.Hovering ? 0.85 : 0.5,
        _ => 0.85,
    };

    /// <summary>줄 상태를 곡선대로 바꾼다 (curve가 null이면 바로)</summary>
    private static void ApplyState(LineView line, LineState state, Curve? curve)
    {
        line.State = state;
        var c = curve ?? Curve.Linear(0);
        if (line.Text != null)
        {
            Motion.Opacity(line.Body, TextOpacity(line), c);
            Motion.Scale(line.Body, state is LineState.Current or LineState.Plain ? 1 : 0.985, c, 0, 0.5);
            line.Glow?.Set(state == LineState.Current, c);
        }
        else if (line.Dots != null)
        {
            var ic = curve == null ? c : InterludeCurve;
            Motion.Scale(line.Body, state == LineState.Current ? 1.15 : 0.9, ic, 0, 0.5);
            Motion.Opacity(line.Body, state switch { LineState.Past => 0.2, LineState.Current => 1, _ => 0.45 }, ic);
            if (state != LineState.Current) SetDots(line, state == LineState.Past ? 3 : 0, curve != null);
        }
    }

    /// <summary>점이 찬 정도 (0~3, 1/8 단위). 점마다 0.28 + 0.72×찬 정도, 0.3초에 걸쳐</summary>
    private static void SetDots(LineView line, double fill, bool animated)
    {
        if (line.Dots == null || Math.Abs(fill - line.Fill) < 1e-6) return;
        line.Fill = fill;
        for (var i = 0; i < line.Dots.Length; i++)
        {
            var level = Math.Clamp(fill - i, 0, 1);
            Motion.Opacity(line.Dots[i], 0.28 + 0.72 * level, animated ? DotCurve : Curve.Linear(0));
        }
    }

    private void SetActive(int? active, Curve curve)
    {
        if (active == _active) return;
        _active = active;
        for (var i = 0; i < _lines.Count; i++)
        {
            var state = active is not int a ? LineState.Upcoming : i == a ? LineState.Current : i < a ? LineState.Past : LineState.Upcoming;
            if (_lines[i].State != state) ApplyState(_lines[i], state, curve);
        }
        if (active is int index && DateTimeOffset.Now - _userScrolledAt > TimeSpan.FromSeconds(4)) ScrollTo(index, animated: true);
    }

    /// <summary>재생 위치를 보며 지금 행을 고른다. 행이 바뀔 때만 상태를 바꾼다. 간주 점은 120ms 단위로 채운다.</summary>
    private void Follow(bool initial = false)
    {
        if (_timeline is not { IsSynced: true } timeline || _lines.Count == 0) return;
        var time = _player.LyricsTime() + 0.12;
        var active = timeline.ActiveRow(time);
        if (initial)
        {
            _active = active;
            for (var i = 0; i < _lines.Count; i++)
                ApplyState(_lines[i], active is not int a ? LineState.Upcoming : i == a ? LineState.Current : i < a ? LineState.Past : LineState.Upcoming, null);
            if (active is int index) Motion.AfterLayout(_rows, () => ScrollTo(index, animated: false));
        }
        else
        {
            SetActive(active, StateCurve);
        }
        // 간주: 구간을 24칸으로 나눠 1/8씩 (점 세 개 = 3)
        if (active is int current && _lines[current] is { Dots: not null, Interlude: { } interlude } line)
        {
            var span = Math.Max(0.1, interlude.End - interlude.From);
            var progress = Math.Clamp((_player.LyricsTime() - interlude.From) / span, 0, 1);
            SetDots(line, Math.Floor(progress * 24) / 8, animated: true);
        }
    }

    /// <summary>그 행의 위쪽이 보이는 높이의 32% 지점에 오게 (스프링 0.6초)</summary>
    private void ScrollTo(int index, bool animated)
    {
        var view = _lines[index].Root;
        if (view.ActualHeight <= 0 || _scroll.ViewportHeight <= 0) return;
        var top = view.TransformToVisual(_rows).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
        var target = Math.Clamp(top - _scroll.ViewportHeight * 0.32, 0, Math.Max(0, _scroll.ExtentHeight - _scroll.ViewportHeight));
        if (!animated)
        {
            Motion.Cancel(_scroll, "follow");
            _programmaticUntil = DateTimeOffset.Now.AddMilliseconds(300);
            _scroll.ChangeView(null, target, null, true);
            return;
        }
        _programmaticUntil = DateTimeOffset.Now.AddSeconds(FollowCurve.Duration * Motion.TimeScale + 0.3);
        Motion.Animate(_scroll, "follow", _scroll.VerticalOffset, target, FollowCurve, v => _scroll.ChangeView(null, Math.Max(0, v), null, true));
    }

    /// <summary>
    /// 지금 줄의 은은한 빛 (Mac: 흰색 0.35, 반경 10). 글자 모양 그대로 번지게 글자의 알파 마스크로 그림자를 만든다.
    /// 처음 지금 줄이 될 때 만든다.
    /// </summary>
    private sealed class Glow
    {
        private readonly Grid _host;
        private readonly TextBlock _text;
        private SpriteVisual? _sprite;

        public Glow(Grid host, TextBlock text)
        {
            _host = host;
            _text = text;
        }

        public void Set(bool on, Curve curve)
        {
            if (!on && _sprite == null) return;
            if (_sprite == null)
            {
                // 줄은 배율이 움직이므로 비주얼을 잡지 않고 Compositor만 얻는다 (잡으면 Scale을 못 쓴다)
                var compositor = CompositionTarget.GetCompositorForCurrentThread();
                var shadow = compositor.CreateDropShadow();
                shadow.BlurRadius = 20;
                shadow.Color = ArtColors.WithAlpha(Microsoft.UI.Colors.White, 0.35);
                shadow.Offset = Vector3.Zero;
                shadow.Mask = _text.GetAlphaMask();
                _sprite = compositor.CreateSpriteVisual();
                _sprite.Shadow = shadow;
                _sprite.Opacity = 0;
                void Resize() => _sprite!.Size = new Vector2((float)_text.ActualWidth, (float)_text.ActualHeight);
                _text.SizeChanged += (_, _) => Resize();
                Resize();
                // 글자 뒤에 깐다
                var glowHost = new Border { IsHitTestVisible = false };
                _host.Children.Insert(0, glowHost);
                ElementCompositionPreview.SetElementChildVisual(glowHost, _sprite);
            }
            var sprite = _sprite;
            Motion.Animate(sprite, "glow", sprite.Opacity, on ? 1 : 0, curve, v => sprite.Opacity = (float)Math.Clamp(v, 0, 1));
        }
    }

    /// <summary>가사를 받는 동안: 길이가 다른 막대 일곱 개 위로 빛 띠가 1.3초마다 지나간다 (Mac LyricsSkeleton)</summary>
    private sealed class Skeleton : Grid
    {
        private static readonly double[] Widths = [0.82, 0.64, 0.9, 0.5, 0.74, 0.86, 0.58];
        private readonly List<Rectangle> _sweeps = [];
        private bool _running;

        public Skeleton()
        {
            var bars = new StackPanel { Spacing = 18, Margin = new Thickness(24, 28, 24, 0) };
            foreach (var width in Widths)
            {
                var bar = new Grid { Height = 22, HorizontalAlignment = HorizontalAlignment.Left, Background = Theme.Raised, CornerRadius = new CornerRadius(6) };
                var sweep = new Rectangle
                {
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Fill = new LinearGradientBrush
                    {
                        StartPoint = new Windows.Foundation.Point(0, 0.5),
                        EndPoint = new Windows.Foundation.Point(1, 0.5),
                        GradientStops =
                        {
                            new GradientStop { Offset = 0, Color = ArtColors.WithAlpha(Microsoft.UI.Colors.White, 0) },
                            new GradientStop { Offset = 0.5, Color = ArtColors.WithAlpha(Microsoft.UI.Colors.White, 0.08) },
                            new GradientStop { Offset = 1, Color = ArtColors.WithAlpha(Microsoft.UI.Colors.White, 0) },
                        },
                    },
                };
                bar.Children.Add(sweep);
                RoundedClip.Apply(bar, 6);
                _sweeps.Add(sweep);
                bars.Children.Add(bar);
            }
            Children.Add(bars);
            SizeChanged += (_, _) =>
            {
                var full = Math.Max(0, ActualWidth - 48);
                for (var i = 0; i < bars.Children.Count; i++) ((FrameworkElement)bars.Children[i]).Width = full * Widths[i];
                foreach (var sweep in _sweeps) sweep.Width = full * 0.5;
            };
            Loaded += (_, _) => Start();
            Unloaded += (_, _) => Stop();
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(this, "가사 불러오는 중");
        }

        private void Start()
        {
            if (_running || !Ui.AnimationsEnabled) return;
            _running = true;
            Loop();
        }

        private void Loop()
        {
            if (!_running) return;
            var full = Math.Max(1, ActualWidth - 48);
            Motion.Animate(this, "sweep", -full * 0.5, full, Curve.Linear(1.3), x =>
            {
                foreach (var sweep in _sweeps) Motion.SetX(sweep, x);
            }, done: Loop);
        }

        public void Stop()
        {
            _running = false;
            Motion.Cancel(this, "sweep");
        }
    }
}
