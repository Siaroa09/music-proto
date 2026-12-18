using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using YTMusic.Core;

namespace YTMusic.App;

/// <summary>
/// 위 막대의 검색창 (Mac SearchViews.swift의 SearchField, Ctrl+F).
/// 입력하면 추천어와 곡·앨범 바로가기가 아래로 펼쳐지고, ↑↓로 고르고 Enter로 검색한다. Esc는 지우고, 비었으면 빠져나온다.
/// 추천은 입력이 0.15초 멈췄을 때 한 번 묻는다 (늦게 온 이전 답은 버린다).
/// </summary>
public sealed class SearchBox : Grid
{
    /// <summary>추천 목록 한 줄: 검색어 또는 바로가기 항목</summary>
    private sealed class Suggestion
    {
        public string? Query { get; init; }
        public MediaItem? Item { get; init; }
        public override string ToString() => Query ?? (Item is { } item
            ? string.IsNullOrEmpty(item.Subtitle) ? item.Title : $"{item.Title} — {item.Subtitle}"
            : "");
    }

    private readonly AutoSuggestBox _box = new();
    private readonly FrameworkElement _icon;
    private bool _hovering;
    private bool _focused;
    private readonly Microsoft.UI.Xaml.Media.SolidColorBrush _rest = Theme.Black(0.35);
    private readonly Microsoft.UI.Xaml.Media.SolidColorBrush _hover = new(Microsoft.UI.ColorHelper.FromArgb(255, 33, 33, 33));
    private readonly Microsoft.UI.Xaml.Media.SolidColorBrush _focus = new(Microsoft.UI.ColorHelper.FromArgb(255, 41, 41, 41));
    private readonly Microsoft.UI.Xaml.Media.SolidColorBrush _restBorder = Theme.White(0.06);
    private readonly Microsoft.UI.Xaml.Media.SolidColorBrush _focusBorder = Theme.White(0.35);

    private void UpdateField(Border field)
    {
        field.Background = _focused ? _focus : _hovering ? _hover : _rest;
        field.BorderBrush = _focused ? _focusBorder : _restBorder;
        Ui.SetIconBrush(_icon, _focused ? Theme.TextPrimary : Theme.TextSecondary);
    }
    private readonly Func<InnerTubeClient> _client;
    private readonly Action<string> _search;
    private readonly Action<MediaItem> _open;
    private readonly DispatcherQueueTimer _debounce;
    private int _generation;

    public SearchBox(Func<InnerTubeClient> client, Action<string> search, Action<MediaItem> open, string? initialText)
    {
        _client = client;
        _search = search;
        _open = open;
        // Mac SearchField 모양: 높이 38, 모서리 10, 왼쪽 돋보기. 쉴 때 검정 35%, 포인터를 올리면 조금 밝게, 포커스면 더 밝게 + 흰 테두리.
        var field = new Border
        {
            Height = 38,
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Background = _rest,
            BorderBrush = _restBorder,
            BackgroundTransition = new Microsoft.UI.Xaml.BrushTransition { Duration = TimeSpan.FromMilliseconds(150) },
        };
        var row = new Grid
        {
            Padding = new Thickness(14, 0, 4, 0),
            ColumnSpacing = 6,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
            },
        };
        _icon = Ui.Icon(Glyph.Search, 14, Theme.TextSecondary);
        _icon.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(_icon);
        Grid.SetColumn(_box, 1);
        row.Children.Add(_box);
        field.Child = row;
        Children.Add(field);
        _box.VerticalAlignment = VerticalAlignment.Center;
        // 안쪽 입력 칸은 투명하게 (바탕·테두리·포커스 밑줄은 바깥 칸이 그린다)
        foreach (var key in new[]
        {
            "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused",
            "TextControlBorderBrush", "TextControlBorderBrushPointerOver", "TextControlBorderBrushFocused",
        })
        {
            _box.Resources[key] = Theme.Transparent;
        }
        _box.Resources["TextControlPlaceholderForeground"] = Theme.TextSecondary;
        _box.Resources["TextControlPlaceholderForegroundPointerOver"] = Theme.TextSecondary;
        _box.Resources["TextControlPlaceholderForegroundFocused"] = Theme.TextTertiary;
        PointerEntered += (_, _) => { _hovering = true; UpdateField(field); };
        PointerExited += (_, _) => { _hovering = false; UpdateField(field); };
        _box.GotFocus += (_, _) => { _focused = true; UpdateField(field); };
        _box.LostFocus += (_, _) => { _focused = false; UpdateField(field); };
        _box.PlaceholderText = "노래, 앨범, 아티스트 검색";
        _box.Text = initialText ?? "";
        _box.UpdateTextOnSelect = false;
        MinWidth = 170;
        MaxWidth = 400;
        VerticalAlignment = VerticalAlignment.Center;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_box, "검색");
        ToolTipService.SetToolTip(_box, "검색 (Ctrl+F)");

        _debounce = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _debounce.Interval = TimeSpan.FromMilliseconds(150);
        _debounce.IsRepeating = false;
        _debounce.Tick += (_, _) => _ = LoadSuggestionsAsync(_box.Text);

        _box.TextChanged += (_, e) =>
        {
            if (e.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
            _generation++;
            if (string.IsNullOrWhiteSpace(_box.Text))
            {
                _box.ItemsSource = null;
                _debounce.Stop();
                return;
            }
            _debounce.Stop();
            _debounce.Start();
        };
        _box.SuggestionChosen += (_, e) =>
        {
            // ↑↓로 고르는 동안: 검색어면 칸에 그 글자를 보여 준다
            if (e.SelectedItem is Suggestion { Query: { } query }) _box.Text = query;
        };
        _box.QuerySubmitted += (_, e) =>
        {
            _generation++;
            _box.ItemsSource = null;
            switch (e.ChosenSuggestion)
            {
                case Suggestion { Item: { } item }:
                    _open(item);
                    return;
                case Suggestion { Query: { } chosen }:
                    Submit(chosen);
                    return;
                default:
                    Submit(e.QueryText);
                    return;
            }
        };
        _box.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Escape) return;
            e.Handled = true;
            if (_box.Text.Length > 0)
            {
                _box.Text = "";
                _box.ItemsSource = null;
            }
            else
            {
                // 검색창에서 빠져나온다 (Space가 다시 재생/일시정지가 되게)
                _box.IsSuggestionListOpen = false;
                (XamlRoot?.Content as Control)?.Focus(FocusState.Programmatic);
            }
        };
    }

    /// <summary>Ctrl+F</summary>
    public void FocusInput() => _box.Focus(FocusState.Keyboard);

    private void Submit(string text)
    {
        var query = text.Trim();
        if (query.Length > 0) _search(query);
    }

    private async Task LoadSuggestionsAsync(string text)
    {
        var generation = _generation;
        try
        {
            var suggestions = await _client().SearchSuggestionsAsync(text);
            if (generation != _generation) return;
            var list = suggestions.Queries.Select(q => new Suggestion { Query = q })
                .Concat(suggestions.Items.Take(4).Select(i => new Suggestion { Item = i }))
                .ToList();
            _box.ItemsSource = list;
            _box.IsSuggestionListOpen = list.Count > 0;
        }
        catch
        {
            // 추천을 못 받아도 검색은 된다
        }
    }
}
