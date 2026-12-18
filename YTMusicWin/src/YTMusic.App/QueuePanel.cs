using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using YTMusic.Core;

namespace YTMusic.App;

/// <summary>
/// 오른쪽 패널 (Mac QueuePanel.swift): 위에 "다음 트랙 · 가사" 탭과 닫기.
/// - 다음 트랙: 지금 곡의 큰 아트(노래 1:1, 영상 16:9)와 제목, 아래로 큐. 지금 곡은 빨간 제목에 칠한 바탕. 누르면 그 곡으로.
/// - 가사: 작은 아트·제목 머리 + 노래에 맞춰 넘어가는 가사(<see cref="LyricsView"/>).
/// 큐 목록은 곡 수·순서·지금 위치가 바뀔 때만 다시 그린다.
/// </summary>
public sealed class QueuePanel : Grid
{
    private readonly PlayerController _player;
    private readonly Button _queueTab;
    private readonly Button _lyricsTab;
    private readonly Grid _body = new();
    private readonly ScrollViewer _queueScroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly StackPanel _queueContent = new() { Padding = new Thickness(12, 4, 12, 24), Spacing = 2 };
    private readonly Grid _lyricsPage = new();
    private readonly LyricsView _lyrics;
    private readonly Border _lyricsArt = Ui.Art(null, 56, 56, 6);
    private readonly TextBlock _lyricsTitle = Ui.Text("", 15, FontWeights.Bold);
    private readonly TextBlock _lyricsArtist = Ui.Text("", 13, FontWeights.Normal, Theme.TextSecondary);
    private string _queueKey = "";
    private string? _lyricsHeaderVideoId;
    private PanelTab? _shownTab;

    public QueuePanel(PlayerController player)
    {
        _player = player;
        Background = Theme.Panel;
        CornerRadius = new CornerRadius(Theme.PanelRadius);
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // 탭 + 닫기
        var header = new Grid { Padding = new Thickness(16, 12, 12, 8), ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }, new ColumnDefinition { Width = GridLength.Auto } } };
        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        _queueTab = Tab("다음 트랙", () => _player.SelectPanelTab(PanelTab.Queue));
        _lyricsTab = Tab("가사", () => _player.SelectPanelTab(PanelTab.Lyrics));
        tabs.Children.Add(_queueTab);
        tabs.Children.Add(_lyricsTab);
        header.Children.Add(tabs);
        var close = Ui.CircleButton("\uE711", "패널 닫기", 30, _player.ClosePanel);
        close.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(close, 1);
        header.Children.Add(close);
        Children.Add(header);

        Grid.SetRow(_body, 1);
        Children.Add(_body);
        _queueScroll.Content = _queueContent;

        // 가사 탭: 작은 아트 머리 + 가사
        _lyrics = new LyricsView(player);
        _lyricsPage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _lyricsPage.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var now = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Padding = new Thickness(24, 4, 16, 4) };
        now.Children.Add(_lyricsArt);
        var texts = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 240 };
        texts.Children.Add(_lyricsTitle);
        texts.Children.Add(_lyricsArtist);
        now.Children.Add(texts);
        _lyricsPage.Children.Add(now);
        Grid.SetRow(_lyrics, 1);
        _lyricsPage.Children.Add(_lyrics);

        Loaded += (_, _) =>
        {
            _player.Changed += Render;
            Render();
        };
        Unloaded += (_, _) => _player.Changed -= Render;
    }

    private static Button Tab(string title, Action onClick)
    {
        var button = new Button
        {
            Content = Ui.Text(title, 15, FontWeights.SemiBold),
            Padding = new Thickness(8, 6, 8, 6),
            Background = Theme.Transparent,
            BorderBrush = Theme.Transparent,
            BorderThickness = new Thickness(0, 0, 0, 2),
            CornerRadius = new CornerRadius(0),
        };
        button.Click += (_, _) => onClick();
        return button;
    }

    private void Render()
    {
        var tab = _player.PanelTab;
        foreach (var (button, selected) in new[] { (_queueTab, tab == PanelTab.Queue), (_lyricsTab, tab == PanelTab.Lyrics) })
        {
            button.BorderBrush = selected ? Theme.TextPrimary : Theme.Transparent;
            ((TextBlock)button.Content).Foreground = selected ? Theme.TextPrimary : Theme.TextSecondary;
        }
        if (_shownTab != tab)
        {
            _shownTab = tab;
            _body.Children.Clear();
            var page = tab == PanelTab.Queue ? (UIElement)_queueScroll : _lyricsPage;
            page.Transitions = [new EntranceThemeTransition { FromHorizontalOffset = tab == PanelTab.Queue ? -24 : 24 }];
            _body.Children.Add(page);
        }
        if (tab == PanelTab.Queue) RenderQueue();
        else RenderLyricsHeader();
    }

    private void RenderLyricsHeader()
    {
        var track = _player.Current;
        if (track?.VideoId == _lyricsHeaderVideoId) return;
        _lyricsHeaderVideoId = track?.VideoId;
        var wide = (track?.ThumbnailAspect ?? 1) > 1.2;
        var art = Ui.Art(track?.ThumbnailUrl, wide ? 100 : 56, 56, 6);
        _lyricsArt.Width = art.Width;
        _lyricsArt.Background = art.Background;
        _lyricsTitle.Text = track?.Title ?? "";
        _lyricsArtist.Text = track?.Artist ?? "";
    }

    /// <summary>큐: 곡 목록·지금 위치가 바뀐 때만 다시 그린다</summary>
    private void RenderQueue()
    {
        var queue = _player.Queue;
        var key = $"{queue.Count}|{(queue.Count > 0 ? queue[0].Id : Guid.Empty)}|{(queue.Count > 0 ? queue[^1].Id : Guid.Empty)}|{_player.CurrentIndex}";
        if (key == _queueKey) return;
        var scrollToCurrent = _queueKey.Length == 0 || !_queueKey.EndsWith($"|{_player.CurrentIndex}", StringComparison.Ordinal);
        _queueKey = key;
        _queueContent.Children.Clear();

        if (_player.Current is { } current)
        {
            // 지금 곡: 패널 폭에 맞춘 큰 아트 (노래 1:1, 영상 16:9)
            var width = Math.Max(200, (ActualWidth > 0 ? ActualWidth : 340) - 24);
            var aspect = current.ThumbnailAspect > 1.2 ? 16.0 / 9 : 1;
            var hero = new StackPanel { Spacing = 6, Padding = new Thickness(0, 4, 0, 18) };
            hero.Children.Add(Ui.Art(JsonPath.Resized(current.ThumbnailUrl, 600) ?? current.ThumbnailUrl, width, Math.Min(width / aspect, 320), 10));
            var title = Ui.Text(current.Title, 20, FontWeights.Bold, maxLines: 2);
            title.Margin = new Thickness(0, 10, 0, 0);
            hero.Children.Add(title);
            hero.Children.Add(Ui.Text(current.Artist, 13, FontWeights.Normal, Theme.TextSecondary));
            _queueContent.Children.Add(hero);
        }

        FrameworkElement? currentRow = null;
        for (var i = 0; i < queue.Count; i++)
        {
            var index = i;
            var track = queue[i];
            var isCurrent = i == _player.CurrentIndex;
            var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(8, 6, 10, 6), ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }, new ColumnDefinition { Width = GridLength.Auto } } };
            var wide = track.ThumbnailAspect > 1.2;
            row.Children.Add(Ui.Art(track.ThumbnailUrl, wide ? 64 : 44, 44, 4));
            var texts = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            texts.Children.Add(Ui.Text(track.Title, 14, FontWeights.SemiBold, isCurrent ? Theme.Accent : Theme.TextPrimary));
            texts.Children.Add(Ui.Text(track.Artist, 12, FontWeights.Normal, Theme.TextSecondary));
            Grid.SetColumn(texts, 1);
            row.Children.Add(texts);
            if (track.Length is { } length)
            {
                var time = Ui.Text(length, 12, FontWeights.Normal, Theme.TextTertiary);
                time.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(time, 2);
                row.Children.Add(time);
            }
            var pressable = Ui.Pressable(row, () => _player.Start(index), radius: 8);
            if (isCurrent)
            {
                pressable.Background = Theme.Fill;
                pressable.PointerExited += (_, _) => pressable.Background = Theme.Fill;
                currentRow = pressable;
            }
            ToolTipService.SetToolTip(pressable, $"{track.Title}\n{track.Artist}");
            _queueContent.Children.Add(pressable);
        }
        if (queue.Count == 0)
        {
            _queueContent.Children.Add(Ui.Text("재생 중인 곡이 없어요.", 13, FontWeights.Normal, Theme.TextTertiary));
        }
        if (scrollToCurrent && currentRow != null)
        {
            // 지금 곡이 보이게 (큰 아트 아래로 너무 내려가 있으면)
            currentRow.Loaded += (_, _) => currentRow.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.3, AnimationDesired = true });
        }
    }
}
