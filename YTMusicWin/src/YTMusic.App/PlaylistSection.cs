using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using YTMusic.Core;

namespace YTMusic.App;

/// <summary>
/// 사이드바의 보관함 재생목록 (Mac Sidebar.swift의 PlaylistSection).
/// - 머리: "재생목록 N", 돋보기(이름으로 걸러 찾기 칸 열기), 정렬(최근 활동 순 / 이름순, 기억함).
/// - 줄: 36 표지 + 제목 + 부제(내 이름은 뺀다). 지금 열어 둔 재생목록은 칠한다. 누르면 앱 안에서 페이지를 연다.
/// - 찾기 칸: Enter는 첫 결과를 열고, Esc는 닫는다.
/// </summary>
public sealed class PlaylistSection : Grid
{
    private readonly Navigator _navigator;
    private readonly Action<MediaItem> _open;
    private readonly Func<string?> _accountName;
    private readonly TextBlock _count = Ui.Text("재생목록", 12, FontWeights.SemiBold, Theme.TextSecondary);
    private readonly TextBox _filter = new()
    {
        PlaceholderText = "재생목록 찾기",
        Visibility = Visibility.Collapsed,
        Margin = new Thickness(8, 0, 8, 8),
        FontSize = 13,
    };
    private readonly StackPanel _list = new() { Spacing = 1, Padding = new Thickness(0, 0, 0, 12) };
    private List<MediaItem> _shown = [];

    public PlaylistSection(Navigator navigator, Action<MediaItem> open, Func<string?> accountName)
    {
        _navigator = navigator;
        _open = open;
        _accountName = accountName;
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var header = new Grid { Padding = new Thickness(10, 0, 2, 6), ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }, new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = GridLength.Auto } } };
        _count.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(_count);
        var find = Small(Glyph.Search, "재생목록 찾기", ToggleFilter);
        Grid.SetColumn(find, 1);
        header.Children.Add(find);
        var sort = Small(Glyph.Sort, "재생목록 정렬", () => { });
        sort.Click += (_, _) => ShowSortMenu(sort);
        Grid.SetColumn(sort, 2);
        header.Children.Add(sort);
        Children.Add(header);

        _filter.TextChanged += (_, _) => Render();
        _filter.KeyDown += (_, e) =>
        {
            switch (e.Key)
            {
                case Windows.System.VirtualKey.Enter when _shown.Count > 0:
                    e.Handled = true;
                    _open(_shown[0]);
                    break;
                case Windows.System.VirtualKey.Escape:
                    e.Handled = true;
                    CloseFilter();
                    break;
            }
        };
        Grid.SetRow(_filter, 1);
        Children.Add(_filter);

        var scroll = new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetRow(scroll, 2);
        Children.Add(scroll);
    }

    private static Button Small(string glyph, string label, Action onClick)
    {
        var button = Ui.CircleButton(glyph, label, 26, onClick);
        ((FontIcon)button.Content).FontSize = 12;
        ((FontIcon)button.Content).Foreground = Theme.TextSecondary;
        return button;
    }

    private void ToggleFilter()
    {
        if (_filter.Visibility == Visibility.Visible)
        {
            CloseFilter();
            return;
        }
        _filter.Visibility = Visibility.Visible;
        _filter.Focus(FocusState.Programmatic);
    }

    private void CloseFilter()
    {
        _filter.Text = "";
        _filter.Visibility = Visibility.Collapsed;
        Render();
    }

    private void ShowSortMenu(FrameworkElement anchor)
    {
        var menu = new MenuFlyout();
        foreach (var (title, byName) in new[] { ("최근 활동 순", false), ("이름순", true) })
        {
            var item = new RadioMenuFlyoutItem { Text = title, GroupName = "sort", IsChecked = AppSettings.SidebarPlaylistsByName == byName };
            item.Click += (_, _) =>
            {
                AppSettings.SidebarPlaylistsByName = byName;
                Render();
            };
            menu.Items.Add(item);
        }
        menu.ShowAt(anchor);
    }

    /// <summary>목록을 다시 그린다 (재생목록이 바뀌었을 때, 페이지를 옮겼을 때, 찾기·정렬을 바꿨을 때)</summary>
    public void Render()
    {
        var all = _navigator.Playlists;
        _count.Text = all.Count > 0 ? $"재생목록  {all.Count}" : "재생목록";
        IEnumerable<MediaItem> items = all;
        var words = _filter.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length > 0)
        {
            items = items.Where(item => words.All(word => item.Title.Contains(word, StringComparison.CurrentCultureIgnoreCase)));
        }
        if (AppSettings.SidebarPlaylistsByName)
        {
            items = items.OrderBy(item => item.Title, StringComparer.CurrentCultureIgnoreCase);
        }
        _shown = items.ToList();
        _list.Children.Clear();
        foreach (var item in _shown) _list.Children.Add(Row(item));
        if (_shown.Count == 0 && words.Length > 0)
        {
            _list.Children.Add(new TextBlock { Text = "맞는 재생목록이 없어요.", FontSize = 12, Foreground = Theme.TextTertiary, Margin = new Thickness(10, 6, 10, 0) });
        }
    }

    private UIElement Row(MediaItem item)
    {
        var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(6, 4, 8, 4), ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) } } };
        row.Children.Add(Ui.Art(item.ThumbnailUrl, 36, 36, 4));
        var texts = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(Ui.Text(item.Title, 13, FontWeights.SemiBold));
        var detail = Detail(item);
        if (detail.Length > 0) texts.Children.Add(Ui.Text(detail, 12, FontWeights.Normal, Theme.TextTertiary));
        Grid.SetColumn(texts, 1);
        row.Children.Add(texts);
        var pressable = Ui.Pressable(row, () => _open(item), radius: 6);
        if (IsCurrent(item))
        {
            pressable.Background = Theme.Fill;
            pressable.PointerExited += (_, _) => pressable.Background = Theme.Fill;
        }
        ToolTipService.SetToolTip(pressable, item.Title);
        return pressable;
    }

    /// <summary>부제에서 내 이름은 뺀다 ("내이름 • 트랙 222개" → "트랙 222개")</summary>
    private string Detail(MediaItem item)
    {
        if (_accountName() is not { Length: > 0 } me) return item.Subtitle;
        return string.Join(" • ", item.Subtitle.Split(" • ").Where(part => part != me));
    }

    private bool IsCurrent(MediaItem item)
    {
        var id = item.Endpoint?.BrowseId ?? item.BrowseId
                 ?? ((item.PlaylistId ?? item.Play?.PlaylistId) is { } list ? "VL" + list : null);
        return id != null && _navigator.Current.BrowseId == id;
    }
}
