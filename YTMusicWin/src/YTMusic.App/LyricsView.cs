using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using YTMusic.Core;

namespace YTMusic.App;

/// <summary>
/// 노래에 맞춰 넘어가는 가사 (Mac LyricsView.swift).
/// - 지금 줄은 흰색, 지난 줄은 흐리게, 다음 줄은 반쯤.
/// - 지금 줄이 위쪽 1/3 지점에 오도록 따라 스크롤한다. 사용자가 직접 스크롤하면 4초 동안 따라가기를 멈춘다.
/// - 줄을 누르면 그 줄의 시각으로 간다 (줄 사이 여백도 그 줄의 눌리는 범위).
/// - 전주·간주·빈 줄 자리에는 점 세 개가 다음 줄까지 차례로 차오른다.
/// 시각은 컨트롤러의 추정치(가사 타이밍 설정 반영)를 0.05초마다 보고, 행이 바뀔 때만 글자색을 바꾼다.
/// </summary>
public sealed class LyricsView : Grid
{
    private readonly PlayerController _player;
    private readonly ScrollViewer _scroll = new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
        HorizontalScrollMode = ScrollMode.Disabled,
    };
    private readonly StackPanel _rows = new() { Padding = new Thickness(14, 24, 14, 260) };
    private readonly DispatcherQueueTimer _timer;
    private readonly List<FrameworkElement> _rowViews = [];
    private LyricTimeline? _timeline;
    private Lyrics? _shownLyrics;
    private LyricsState? _shownState;
    private bool _shownInterludes;
    private int? _active;
    private DateTimeOffset _userScrolledAt = DateTimeOffset.MinValue;
    private DateTimeOffset _programmaticUntil = DateTimeOffset.MinValue;

    public double FontSize { get; init; } = 24;

    public LyricsView(PlayerController player)
    {
        _player = player;
        _scroll.Content = _rows;
        // 앱이 움직인 게 아닌 스크롤은 사용자가 굴린 것: 4초 동안 따라가기를 멈춘다
        _scroll.ViewChanged += (_, e) =>
        {
            if (DateTimeOffset.Now > _programmaticUntil) _userScrolledAt = DateTimeOffset.Now;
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
        _shownState = state;
        _shownInterludes = interludes;
        _shownLyrics = (state as LyricsState.Loaded)?.Value;
        _active = null;
        _rowViews.Clear();
        _rows.Children.Clear();
        Children.Clear();
        _timeline = null;

        switch (state)
        {
            case LyricsState.Idle or LyricsState.Loading:
                Children.Add(new ProgressRing { IsActive = true, Width = 28, Height = 28, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 48, 0, 0) });
                return;
            case LyricsState.Unavailable:
                Children.Add(Message("이 곡은 가사가 없어요."));
                return;
            case LyricsState.Failed failed:
                var panel = new StackPanel { Spacing = 12, Margin = new Thickness(24) };
                panel.Children.Add(Message($"가사를 불러오지 못했어요.\n{failed.Message}"));
                panel.Children.Add(Ui.Pill("다시 시도", _player.RetryLyrics));
                Children.Add(panel);
                return;
            case LyricsState.Loaded { Value: var lyrics }:
                Build(lyrics, interludes);
                Children.Add(_scroll);
                _programmaticUntil = DateTimeOffset.Now.AddMilliseconds(500);
                _userScrolledAt = DateTimeOffset.MinValue;
                _scroll.ChangeView(null, 0, null, true);
                Follow();
                return;
        }
    }

    private static TextBlock Message(string text) => new()
    {
        Text = text,
        FontSize = 14,
        Foreground = Theme.TextSecondary,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(24, 32, 24, 0),
    };

    private void Build(Lyrics lyrics, bool interludes)
    {
        var timeline = new LyricTimeline(lyrics, interludes);
        _timeline = timeline;
        if (!lyrics.IsSynced)
        {
            _rows.Children.Add(Ui.Text("이 곡은 시간 정보가 없는 가사예요", 11, FontWeights.SemiBold, Theme.TextTertiary));
        }
        foreach (var row in timeline.Rows)
        {
            FrameworkElement view = row switch
            {
                LyricTimeline.Row.Interlude interlude => InterludeRow(interlude),
                LyricTimeline.Row.Line line => LineRow(line.Value, lyrics.IsSynced),
                _ => new Border(),
            };
            if (lyrics.IsSynced && row.Start is double start)
            {
                view.Tapped += (_, e) =>
                {
                    e.Handled = true;
                    _player.SeekToLyric(start);
                    if (!_player.IsPlaying) _player.TogglePlayPause();
                    _userScrolledAt = DateTimeOffset.MinValue;
                };
            }
            _rowViews.Add(view);
            _rows.Children.Add(view);
        }
        if (lyrics.Source is { Length: > 0 } source)
        {
            var label = Ui.Text(source, 11, FontWeights.Medium, Theme.TextTertiary, maxLines: 2);
            label.Margin = new Thickness(10, 20, 10, 0);
            _rows.Children.Add(label);
        }
    }

    private FrameworkElement LineRow(LyricLine line, bool synced)
    {
        var text = new TextBlock
        {
            Text = line.Text,
            FontSize = FontSize,
            FontWeight = FontWeights.Bold,
            TextWrapping = TextWrapping.Wrap,
            Foreground = synced ? Theme.White(0.45) : Theme.White(0.85),
        };
        // 위아래 여백까지 눌리는 범위 (투명 바탕이 있어야 빈 곳도 눌린다)
        return new Border
        {
            Child = text,
            Padding = new Thickness(10, 7, 10, 7),
            Background = Theme.Transparent,
            CornerRadius = new CornerRadius(8),
        };
    }

    private FrameworkElement InterludeRow(LyricTimeline.Row.Interlude interlude)
    {
        var dots = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Height = FontSize * 1.2, VerticalAlignment = VerticalAlignment.Center };
        for (var i = 0; i < 3; i++)
        {
            dots.Children.Add(new Ellipse { Width = 10, Height = 10, Fill = Theme.TextPrimary, Opacity = 0.3, VerticalAlignment = VerticalAlignment.Center });
        }
        return new Border { Child = dots, Padding = new Thickness(10, 7, 10, 7), Background = Theme.Transparent, Tag = interlude };
    }

    /// <summary>재생 위치를 보며 지금 행을 고르고, 바뀌면 글자색을 바꾸고 따라 스크롤한다. 간주 점은 매번 채운다.</summary>
    private void Follow()
    {
        if (_timeline is not { IsSynced: true } timeline || _rowViews.Count == 0) return;
        var time = _player.LyricsTime();
        var active = timeline.ActiveRow(time);
        if (active != _active)
        {
            _active = active;
            for (var i = 0; i < _rowViews.Count; i++)
            {
                if (_rowViews[i] is Border { Child: TextBlock text })
                {
                    text.Foreground = i == active ? Theme.TextPrimary : i < (active ?? -1) ? Theme.White(0.3) : Theme.White(0.45);
                }
            }
            if (active is int index && DateTimeOffset.Now - _userScrolledAt > TimeSpan.FromSeconds(4)) ScrollTo(index);
        }
        // 간주: 점 세 개가 구간을 셋으로 나눠 하나씩 차오른다
        if (active is int current && _rowViews[current] is Border { Tag: LyricTimeline.Row.Interlude interlude, Child: StackPanel dots })
        {
            var span = Math.Max(0.1, interlude.End - interlude.From);
            var progress = Math.Clamp((time - interlude.From) / span, 0, 1);
            for (var i = 0; i < dots.Children.Count; i++)
            {
                dots.Children[i].Opacity = 0.3 + 0.7 * Math.Clamp(progress * 3 - i, 0, 1);
            }
        }
        foreach (var view in _rowViews)
        {
            if (view is Border { Tag: LyricTimeline.Row.Interlude, Child: StackPanel other } && (active is not int a || _rowViews[a] != view))
            {
                foreach (var dot in other.Children) dot.Opacity = 0.3;
            }
        }
    }

    /// <summary>그 행의 위쪽이 보이는 높이의 1/3 지점에 오게</summary>
    private void ScrollTo(int index)
    {
        var view = _rowViews[index];
        if (view.ActualHeight <= 0) return;
        var top = view.TransformToVisual(_rows).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
        var target = Math.Max(0, top - _scroll.ViewportHeight * 0.32);
        _programmaticUntil = DateTimeOffset.Now.AddMilliseconds(900);
        _scroll.ChangeView(null, target, null, false);
    }
}
