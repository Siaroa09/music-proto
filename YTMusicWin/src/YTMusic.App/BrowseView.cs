using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using YTMusic.Core;

namespace YTMusic.App;

/// 페이지가 창에 부탁하는 일들
public sealed class BrowseContext
{
    public required string FallbackTitle { get; init; }
    public required bool IsHome { get; init; }
    public required bool IsSignedIn { get; init; }
    public required bool CanGoBack { get; init; }
    public required Action Back { get; init; }
    public required Action Refresh { get; init; }
    public required Action<MediaItem> Open { get; init; }
    public required Action<MediaItem> Play { get; init; }
    public required Action<BrowseEndpoint, string> OpenEndpoint { get; init; }
    public required Action SignIn { get; init; }
    public required PlayerController Player { get; init; }
    /// <summary>검색창: 검색 결과 페이지 열기, 추천어를 물을 클라이언트</summary>
    public required Action<string> Search { get; init; }
    public required Func<InnerTubeClient> Client { get; init; }
}

/// 본문 패널 한 장: 머리(인사말·제목 / 앨범·재생목록 머리 / 아티스트 배너) + 칩 + 선반들.
/// 스크롤하면 위 막대가 패널색으로 차오르며 제목이 나타난다. (Mac 버전 BrowseScreen.swift)
public sealed class BrowseView : Grid
{
    private readonly BrowseModel _model;
    private readonly BrowseContext _context;
    private readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly StackPanel _content = new() { Padding = new Thickness(0, 0, 0, 48) };
    private readonly StackPanel _shelves = new() { Spacing = Theme.ShelfSpacing };
    private readonly Grid _topBar = new() { Height = 56, VerticalAlignment = VerticalAlignment.Top };
    /// 위 막대 바탕: 지금 워시 색(반투명) 위에 패널색 (Mac TopBar: ambient 0.5 + panel 0.75, 스크롤에 비례)
    private readonly SolidColorBrush _topAmbientBrush = new(Theme.PanelColor);
    private readonly Border _topAmbient = new() { Opacity = 0 };
    private readonly Border _topFill = new() { Background = Theme.Panel, Opacity = 0 };
    /// 워시 색: 페이지 배경 이미지의 색, 카드에 포인터가 머물면 그 아트 색
    private readonly Ambient _ambient = new();
    private readonly PageWash _wash = new();
    /// 칩 줄이 위로 지나가면 위 막대 아래로 내려오는 칩 상자 (Mac StickyChipBox)
    private readonly Border _stickyChips = new()
    {
        VerticalAlignment = VerticalAlignment.Top,
        HorizontalAlignment = HorizontalAlignment.Left,
        Margin = new Thickness(14, 60, 26, 0),
        CornerRadius = new CornerRadius(14),
        Background = new SolidColorBrush(ColorHelper.FromArgb(255, 26, 26, 26)),
        BorderBrush = Theme.White(0.06),
        BorderThickness = new Thickness(1),
        Visibility = Visibility.Collapsed,
    };
    private bool _stickyChipsShown;
    /// 칩 줄 머리 (고른 칩만 바뀌면 다시 만들지 않고 흰 바탕을 미끄러뜨린다)
    private StackPanel? _chipHeader;
    private TextBlock? _chipTitle;
    private string? _chipKey;
    private readonly List<(Button Button, string Title)> _chipButtons = [];
    private readonly Border _chipHighlight = new() { Height = 34, CornerRadius = new CornerRadius(8), Background = Theme.TextPrimary, HorizontalAlignment = HorizontalAlignment.Left, Width = 0, Opacity = 0, IsHitTestVisible = false };
    private double _shownProgress = -1;
    private readonly TextBlock _topTitle = Ui.Text("", 17, FontWeights.Bold);
    private readonly Button _refresh;
    private readonly SearchBox _searchBox;
    /// 지금 곡 표시: 제목을 빨갛게 + 그 자리의 "재생 중" 막대(있으면) 켜고 끄기
    private readonly List<(MediaItem Item, TextBlock Title, Action<bool>? Mark)> _nowPlayingLabels = [];
    private readonly Dictionary<Guid, TrackList> _trackLists = [];
    private ArtistHero? _hero;
    private int _renderedShelves;
    /// <summary>재생목록에서 찾기 글자 (머리와 작은 막대의 찾기 칸이 함께 쓴다)</summary>
    private string _trackQuery = "";
    private bool _syncingQuery;
    private readonly List<TrackControls> _trackControls = [];
    private readonly Grid _stickyBar = new() { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(16, 58, 28, 0), Visibility = Visibility.Collapsed };
    private bool _loadingAllTracks;
    private string? _trackControlsKey;

    public BrowseView(BrowseModel model, BrowseContext context)
    {
        _model = model;
        _context = context;
        // 내용 뒤 맨 위에 워시를 깔아 함께 스크롤되게
        _scroll.Content = new Grid { Children = { _wash, _content } };
        Children.Add(_scroll);
        _topAmbient.Background = _topAmbientBrush;
        _ambient.Changed += () =>
        {
            _wash.SetColor(_ambient.Current);
            _topAmbientBrush.Color = _ambient.Current ?? Theme.PanelColor;
        };

        // 위 막대: 뒤로 · 제목 · 새로고침 (오른쪽 스크롤 막대와 겹치지 않게 비켜 선다)
        _topBar.Children.Add(_topAmbient);
        _topBar.Children.Add(_topFill);
        var bar = new Grid
        {
            Padding = new Thickness(16, 0, 28, 0),
            ColumnSpacing = 12,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = GridLength.Auto, MaxWidth = 220 },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
        };
        // 검색창: 가운데, 좁으면 먼저 줄어든다 (Mac TopBar의 SearchField, 170–360)
        _searchBox = new SearchBox(context.Client, context.Search, context.Open, model.Root.IsSearch ? model.Root.Query : null)
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Width = 360,
        };
        Grid.SetColumn(_searchBox, 2);
        bar.Children.Add(_searchBox);
        if (context.CanGoBack)
        {
            var back = Ui.CircleButton(Glyph.Back, "뒤로", 32, context.Back, filled: true);
            back.VerticalAlignment = VerticalAlignment.Center;
            bar.Children.Add(back);
        }
        _topTitle.VerticalAlignment = VerticalAlignment.Center;
        _topTitle.Opacity = 0;
        Grid.SetColumn(_topTitle, 1);
        bar.Children.Add(_topTitle);
        _refresh = Ui.CircleButton(Glyph.Refresh, "새로고침 (F5) — 추천도 새로 받아요", 32, context.Refresh, filled: true);
        _refresh.VerticalAlignment = VerticalAlignment.Center;
        _refresh.KeyboardAccelerators.Add(new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = Windows.System.VirtualKey.F5 });
        Grid.SetColumn(_refresh, 3);
        bar.Children.Add(_refresh);
        _topBar.Children.Add(bar);
        Children.Add(_topBar);
        Children.Add(_stickyBar);
        Children.Add(_stickyChips);

        _scroll.ViewChanged += (_, _) => OnScroll();
        // 좁은 본문: 검색창이 먼저 줄어들어 양옆 버튼을 밀어내지 않게 (170까지)
        SizeChanged += (_, e) => _searchBox.Width = Math.Clamp(e.NewSize.Width - 260, 170, 360);
        _model.Reset += Rebuild;
        _model.Appended += AppendNew;
        context.Player.Changed += UpdateNowPlaying;
        Unloaded += (_, _) =>
        {
            _model.Reset -= Rebuild;
            _model.Appended -= AppendNew;
            context.Player.Changed -= UpdateNowPlaying;
        };
        Rebuild();
    }

    /// <summary>시험용: 페이지를 그 높이까지 스크롤한다 (칩 상자·위 막대 확인)</summary>
    public void TestScroll(double offset) => _scroll.ChangeView(null, offset, null, false);

    /// <summary>Ctrl+F: 검색창으로</summary>
    public void FocusSearch() => _searchBox.FocusInput();

    private string DisplayTitle
    {
        get
        {
            if (_model.Root.IsSearch) return $"‘{_model.Root.Query}’ 검색 결과";
            if (_context.IsHome) return _model.SelectedChip?.Title ?? Greeting();
            if (!_context.CanGoBack) return _context.FallbackTitle;
            return _model.Title ?? _context.FallbackTitle;
        }
    }

    // MARK: Building

    private void Rebuild()
    {
        _content.Children.Clear();
        _shelves.Children.Clear();
        _nowPlayingLabels.Clear();
        _trackLists.Clear();
        _hero = null;
        _renderedShelves = 0;
        _trackControls.Clear();
        _trackControlsKey = null;
        _stickyBar.Children.Clear();
        _stickyBar.Visibility = Visibility.Collapsed;
        _stickyChips.Child = null;
        _stickyChips.Visibility = Visibility.Collapsed;
        _stickyChipsShown = false;
        _refresh.IsEnabled = !_model.IsLoading;
        _topTitle.Text = DisplayTitle;

        _content.Children.Add(BuildHeader());
        UpdateAmbientBase();
        if (!_context.IsSignedIn && _model.Message != null)
        {
            _content.Children.Add(SignInPrompt(_model.Message));
            return;
        }
        if (!_model.HasLoaded)
        {
            _content.Children.Add(new ProgressRing { IsActive = true, Width = 28, Height = 28, Margin = new Thickness(0, 40, 0, 0) });
            return;
        }
        if (_model.ErrorText != null) _content.Children.Add(Notice(_model.ErrorText, "다시 시도", () => _ = _model.ReloadAsync()));
        if (_model.Message != null && _context.IsSignedIn) _content.Children.Add(Notice(_model.Message));
        if (_model.Shelves.Count == 0 && _model.ErrorText == null && _model.Message == null)
            _content.Children.Add(Notice("아직 여기에 보여 줄 게 없어요."));
        _content.Children.Add(_shelves);
        AppendNew();
        // 칩 상자에서 칩을 눌러 다시 그렸으면 스크롤 위치에 맞게 상자·위 막대를 다시 맞춘다
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, OnScroll);
    }

    /// 새로 붙은 선반만 그리고, 이미 그린 곡 표에는 늘어난 곡만 덧붙인다.
    private void AppendNew()
    {
        _refresh.IsEnabled = !_model.IsLoading;
        foreach (var shelf in _model.Shelves.Take(_renderedShelves))
        {
            if (_trackLists.TryGetValue(shelf.Id, out var list)) list.Sync(shelf.Items);
        }
        for (var i = _renderedShelves; i < _model.Shelves.Count; i++)
        {
            var view = BuildShelf(_model.Shelves[i]);
            _shelves.Children.Add(view);
            // Mac ShelfEntrance: 처음 선반 묶음(6개까지)은 0.07초 간격으로 22 아래에서 떠오르고(스프링 0.6초),
            // 이어받기로 붙는 선반은 조용히 나타난다 (0.25초)
            if (i < 6)
            {
                Motion.Y(view, 0, Curve.Spring(0.6, 0.86), i * 0.07, from: 22);
                Motion.Opacity(view, 1, Curve.Spring(0.6, 0.86), i * 0.07, from: 0);
            }
            else
            {
                Motion.Opacity(view, 1, Curve.EaseOut(0.25), from: 0);
            }
        }
        _renderedShelves = _model.Shelves.Count;
        UpdateNowPlaying();
        UpdateTrackControls();
    }

    private UIElement BuildHeader()
    {
        switch (_model.Header)
        {
            case PageHeader.Artist artist:
                _hero = new ArtistHero(artist.Value, _context);
                return _hero;
            case PageHeader.Collection collection:
                if (HasTrackTable) BuildStickyBar(collection.Value);
                return new CollectionHeaderView(collection.Value, _context, HasTrackTable ? NewTrackControls(220, false) : null);
        }
        var chipKey = string.Join("|", _model.Chips.Select(c => c.Title));
        if (_chipHeader != null && _model.Chips.Count > 0 && chipKey == _chipKey)
        {
            // 같은 칩 줄에서 고른 칩만 바뀜: 머리를 그대로 두고 흰 바탕이 새 칩으로 미끄러진다 (Mac chipSelection, 스프링 0.38초)
            _chipTitle!.Text = DisplayTitle;
            Motion.Opacity(_chipTitle, 1, Curve.EaseOut(0.2), from: 0);
            PaintChips(animated: true);
            BuildStickyChips();
            return _chipHeader;
        }
        var header = new StackPanel { Spacing = 22, Padding = new Thickness(Theme.ContentInset, 64, Theme.ContentInset, 30) };
        var title = Ui.Text(DisplayTitle, _context.IsHome ? 40 : 34, FontWeights.Black);
        title.CharacterSpacing = -20;
        header.Children.Add(title);
        _chipHeader = null;
        _chipButtons.Clear();
        if (_model.Chips.Count > 0)
        {
            var chips = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            foreach (var chip in _model.Chips)
            {
                var button = ChipButton(chip);
                _chipButtons.Add((button, chip.Title));
                chips.Children.Add(button);
            }
            var row = new Grid();
            // 칩 줄이 바뀌어(새로 받은 칩 순서가 다르면) 머리를 새로 만들 때: 흰 판을 옛 줄에서 떼어 온다
            (_chipHighlight.Parent as Panel)?.Children.Remove(_chipHighlight);
            Motion.CancelAll(_chipHighlight);
            _chipHighlight.Opacity = 0;
            _chipHighlight.Width = 0;
            row.Children.Add(_chipHighlight);
            row.Children.Add(chips);
            header.Children.Add(Ui.HorizontalScroller(row));
            _chipHeader = header;
            _chipTitle = title;
            _chipKey = chipKey;
            PaintChips(animated: false);
            BuildStickyChips();
        }
        return header;
    }

    /// 칩 상자 (칩 줄이 위로 지나가면 내려오는 것)
    private void BuildStickyChips()
    {
        var sticky = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Padding = new Thickness(10, 8, 10, 8) };
        foreach (var chip in _model.Chips)
        {
            var button = ChipButton(chip);
            if (chip.IsSelected)
            {
                button.Background = Theme.TextPrimary;
                ((TextBlock)button.Content).Foreground = Theme.Black(1);
            }
            sticky.Children.Add(button);
        }
        _stickyChips.Child = Ui.HorizontalScroller(sticky);
    }

    /// 고른 칩: 흰 바탕(칩 사이를 미끄러짐) + 검은 글자
    private void PaintChips(bool animated)
    {
        var selected = _model.Chips.FirstOrDefault(c => c.IsSelected)?.Title;
        Button? target = null;
        foreach (var (button, title) in _chipButtons)
        {
            ((TextBlock)button.Content).Foreground = title == selected ? Theme.Black(1) : Theme.TextPrimary;
            if (title == selected) target = button;
        }
        var curve = Curve.Spring(0.38, 0.78);
        if (target == null)
        {
            Motion.Opacity(_chipHighlight, 0, animated ? curve : Curve.Linear(0));
            return;
        }
        void Place()
        {
            var x = target.ActualOffset.X;
            if (animated && _chipHighlight.Opacity > 0)
            {
                Motion.X(_chipHighlight, x, curve);
                Motion.Animate(_chipHighlight, "width", _chipHighlight.Width, target.ActualWidth, curve, v => _chipHighlight.Width = Math.Max(0, v));
            }
            else
            {
                Motion.SetX(_chipHighlight, x);
                _chipHighlight.Width = target.ActualWidth;
                Motion.Opacity(_chipHighlight, 1, animated ? curve : Curve.Linear(0));
            }
        }
        if (target.ActualWidth > 0) Place();
        else Motion.AfterLayout(target, Place);
    }

    /// <summary>워시 기본 색: 페이지 배경 이미지, 없으면 재생목록·앨범 커버, 아티스트면 배너(없으면 얼굴). 아티스트 페이지는 배너가 워시를 대신한다.</summary>
    private void UpdateAmbientBase()
    {
        Uri? baseUrl = _model.BackgroundUrl;
        switch (_model.Header)
        {
            case PageHeader.Artist artist:
                baseUrl = artist.Value.BannerUrl ?? artist.Value.AvatarUrl;
                break;
            case PageHeader.Collection collection:
                baseUrl ??= collection.Value.ThumbnailUrl;
                break;
        }
        _wash.Visibility = _model.Header is PageHeader.Artist ? Visibility.Collapsed : Visibility.Visible;
        _wash.SetImage(_model.Header is PageHeader.Artist ? null : _model.BackgroundUrl);
        _ambient.SetBase(baseUrl);
    }

    private Button ChipButton(MoodChip chip)
    {
        var button = new Button
        {
            Content = Ui.Text(chip.Title, 14, FontWeights.Medium, chip.IsSelected ? Theme.Black(1) : Theme.TextPrimary),
            Padding = new Thickness(14, 7, 14, 7),
            CornerRadius = new CornerRadius(8),
            Height = 34,
            // 고른 칩의 흰 바탕은 칩 뒤의 미끄러지는 판이 그린다 (옅은 칩 바탕이 그 위에 겹쳐도 흰색)
            Background = Theme.Fill,
            BorderThickness = new Thickness(0),
        };
        button.Resources["ButtonBackgroundPointerOver"] = Theme.FillHover;
        button.Resources["ButtonBackgroundPressed"] = Theme.FillHover;
        Ui.AddPress(button, 0.95);
        button.Click += (_, _) =>
        {
            _model.Select(chip);
            _ = _model.ReloadAsync();
        };
        return button;
    }

    // MARK: Shelves

    private UIElement BuildShelf(HomeShelf shelf)
    {
        var panel = new StackPanel { Spacing = 14 };
        ShelfPager? pager = null;
        var hasHeader = !string.IsNullOrEmpty(shelf.Title) || shelf.More != null
                        || shelf.Layout.Kind is ShelfLayoutKind.Carousel or ShelfLayoutKind.RowCarousel;

        switch (shelf.Layout.Kind)
        {
            case ShelfLayoutKind.Carousel:
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Padding = new Thickness(Theme.ContentInset - 10, 0, Theme.ContentInset, 0) };
                foreach (var item in shelf.Items) row.Children.Add(MediaCard(item));
                var scroller = Ui.HorizontalScroller(row);
                pager = new ShelfPager(scroller, row, Theme.ContentInset - 10);
                panel.Children.Add(scroller);
                break;
            }
            case ShelfLayoutKind.RowCarousel:
            {
                var rows = Math.Max(1, shelf.Layout.Rows);
                var navigation = shelf.Items.FirstOrDefault()?.Kind == MediaKind.Navigation;
                var columns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Padding = new Thickness(Theme.ContentInset - 8, 0, Theme.ContentInset, 0) };
                for (var i = 0; i < shelf.Items.Count; i += rows)
                {
                    var column = new StackPanel { Spacing = 4 };
                    foreach (var item in shelf.Items.Skip(i).Take(rows))
                        column.Children.Add(navigation ? NavigationTile(item, 200) : SongRow(item, 360));
                    columns.Children.Add(column);
                }
                var scroller = Ui.HorizontalScroller(columns);
                pager = new ShelfPager(scroller, columns, Theme.ContentInset - 8);
                panel.Children.Add(scroller);
                break;
            }
            case ShelfLayoutKind.Grid:
            {
                var navigation = shelf.Items.All(i => i.Kind == MediaKind.Navigation);
                var grid = new VariableSizedWrapGrid
                {
                    Orientation = Orientation.Horizontal,
                    ItemWidth = navigation ? 212 : Theme.CardWidth + 24,
                    ItemHeight = navigation ? 72 : Theme.CardWidth + 90,
                    Margin = new Thickness(Theme.ContentInset - 10, 0, Theme.ContentInset, 0),
                };
                foreach (var item in shelf.Items) grid.Children.Add(navigation ? NavigationTile(item, 200) : MediaCard(item));
                panel.Children.Add(grid);
                break;
            }
            case ShelfLayoutKind.Tracks:
            {
                var list = new TrackList(shelf.Items, this);
                list.Filter(_trackQuery);
                _trackLists[shelf.Id] = list;
                panel.Children.Add(list);
                break;
            }
            default: // List, TopResult
            {
                var list = new StackPanel { Spacing = 2, Padding = new Thickness(Theme.ContentInset - 8, 0, Theme.ContentInset, 0) };
                foreach (var item in shelf.Items) list.Children.Add(SongRow(item, double.NaN));
                panel.Children.Add(list);
                break;
            }
        }
        if (hasHeader && (!string.IsNullOrEmpty(shelf.Title) || shelf.More != null || pager != null))
        {
            var header = ShelfHeader(shelf, pager);
            // 제목도 "더보기"도 없는 선반(둘러보기 맨 위 버튼 묶음 등)은 넘길 게 있을 때만 머리 줄을 둔다 (Mac hasHeader)
            if (pager != null && string.IsNullOrEmpty(shelf.Title) && shelf.More == null) pager.CollapseWhenStill = (FrameworkElement)header;
            panel.Children.Insert(0, header);
        }
        return panel;
    }

    private UIElement ShelfHeader(HomeShelf shelf, ShelfPager? pager)
    {
        var header = new Grid
        {
            Padding = new Thickness(Theme.ContentInset, 0, Theme.ContentInset, 0),
            ColumnSpacing = 14,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = GridLength.Auto },
            },
        };
        if (pager != null)
        {
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
            buttons.Children.Add(pager.Previous);
            buttons.Children.Add(pager.Next);
            Grid.SetColumn(buttons, 3);
            header.Children.Add(buttons);
        }
        if (shelf.HeaderThumbnailUrl != null) header.Children.Add(Ui.Art(shelf.HeaderThumbnailUrl, 56, 56, 0, circle: true));
        var titles = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        if (shelf.Strapline != null) titles.Children.Add(Ui.Text(shelf.Strapline, 14, FontWeights.Medium, Theme.TextSecondary));
        titles.Children.Add(Ui.Text(shelf.Title, 28, FontWeights.Bold));
        Grid.SetColumn(titles, 1);
        header.Children.Add(titles);
        if (shelf.More is BrowseEndpoint more)
        {
            var button = Ui.Pill("더보기", () => _context.OpenEndpoint(more, shelf.Title));
            button.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(button, 2);
            header.Children.Add(button);
        }
        return header;
    }

    // MARK: Items

    /// 앨범·재생목록·믹스·아티스트·영상 카드. 포인터를 올리면 바탕이 올라오고 빨간 재생 버튼이 뜬다.
    private UIElement MediaCard(MediaItem item)
    {
        var wide = item.Shape == ThumbnailShape.Wide;
        var circle = item.Shape == ThumbnailShape.Circle;
        var artWidth = wide ? Theme.WideCardWidth : Theme.CardWidth;
        var artHeight = wide ? Theme.WideCardWidth * 9 / 16 : Theme.CardWidth;

        var art = new Grid { Width = artWidth, Height = artHeight };
        art.Children.Add(Ui.Art(item.ThumbnailUrl, artWidth, artHeight, Theme.ArtRadius, circle));
        // 포인터를 올리면 아트가 살짝 어두워진다 (Mac: 검정 22%)
        var dim = new Border
        {
            Background = Theme.Black(0.22),
            CornerRadius = new CornerRadius(circle ? Math.Min(artWidth, artHeight) / 2 : Theme.ArtRadius),
            Opacity = 0,
            IsHitTestVisible = false,
            OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(180) },
        };
        art.Children.Add(dim);
        Button? play = null;
        if (item.Play != null && item.Kind != MediaKind.Navigation)
        {
            play = Ui.PlayButton(42, () => _context.Play(item));
            play.HorizontalAlignment = circle ? HorizontalAlignment.Center : HorizontalAlignment.Right;
            play.VerticalAlignment = VerticalAlignment.Bottom;
            play.Margin = new Thickness(0, 0, circle ? 0 : 10, circle ? 4 : 10);
            play.Opacity = 0;
            play.IsHitTestVisible = false;
            art.Children.Add(play);
        }

        // 지금 재생 중인 카드: 아트 모서리에 살아 있는 막대 (Mac: 빨간 알약 안의 흰 막대). 지금 곡이 될 때 만든다.
        Border? badge = null;

        var texts = new StackPanel { Spacing = 3, Width = artWidth };
        var title = Ui.Text(item.Title, 15, FontWeights.SemiBold, maxLines: 2);
        texts.Children.Add(title);
        if (!string.IsNullOrEmpty(item.Subtitle)) texts.Children.Add(Ui.Text(item.Subtitle, 13, FontWeights.Normal, Theme.TextSecondary, maxLines: 2));
        if (circle)
        {
            foreach (var text in texts.Children.OfType<TextBlock>()) text.TextAlignment = TextAlignment.Center;
        }
        _nowPlayingLabels.Add((item, title, current =>
        {
            if (current && badge == null)
            {
                badge = new Border
                {
                    Background = Theme.Accent,
                    CornerRadius = new CornerRadius(12),
                    Padding = new Thickness(8, 6, 8, 6),
                    Margin = new Thickness(8),
                    Child = new EqualizerBars(Theme.TextPrimary, 3, 12),
                    HorizontalAlignment = circle ? HorizontalAlignment.Center : HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top,
                    IsHitTestVisible = false,
                };
                art.Children.Add(badge);
            }
            if (badge == null) return;
            badge.Visibility = current ? Visibility.Visible : Visibility.Collapsed;
            ((EqualizerBars)badge.Child).SetAnimating(current && _context.Player.IsPlaying);
        }));

        var card = new StackPanel { Spacing = 10, Padding = new Thickness(10) };
        card.Children.Add(art);
        card.Children.Add(texts);
        var pressable = Ui.Pressable(card, () => _context.Open(item), radius: 10);
        pressable.PointerEntered += (_, _) =>
        {
            dim.Opacity = 1;
            _ambient.Hover(item.ThumbnailUrl, true);
        };
        pressable.PointerExited += (_, _) =>
        {
            dim.Opacity = 0;
            _ambient.Hover(item.ThumbnailUrl, false);
        };
        if (play != null)
        {
            pressable.PointerEntered += (_, _) => { play.Opacity = 1; play.IsHitTestVisible = true; };
            pressable.PointerExited += (_, _) => { play.Opacity = 0; play.IsHitTestVisible = false; };
            play.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(180) };
        }
        ToolTipService.SetToolTip(pressable, string.IsNullOrEmpty(item.Subtitle) ? item.Title : $"{item.Title}\n{item.Subtitle}");
        return pressable;
    }

    /// 곡 한 줄 ("노래 믹스", 기록, 검색 결과, 아티스트 인기곡)
    private UIElement SongRow(MediaItem item, double width)
    {
        var row = new Grid
        {
            Height = 60,
            Padding = new Thickness(8, 0, 8, 0),
            ColumnSpacing = 14,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(48) },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
            },
        };
        if (!double.IsNaN(width)) row.Width = width;
        var circleArt = item.Shape == ThumbnailShape.Circle;
        var art = new Grid { Width = 48, Height = 48, VerticalAlignment = VerticalAlignment.Center };
        art.Children.Add(Ui.Art(item.ThumbnailUrl, 48, 48, 4, circleArt));
        // 지금 곡이면 아트가 어두워지고 막대가 선다 (Mac SongRow). 지금 곡이 될 때 만든다.
        Border? playing = null;
        row.Children.Add(art);
        var texts = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        var title = Ui.Text(item.Title, 14, FontWeights.SemiBold);
        texts.Children.Add(title);
        texts.Children.Add(Ui.Text(item.Subtitle, 13, FontWeights.Normal, Theme.TextSecondary));
        Grid.SetColumn(texts, 1);
        row.Children.Add(texts);
        _nowPlayingLabels.Add((item, title, current =>
        {
            if (current && playing == null)
            {
                playing = new Border
                {
                    Background = Theme.Black(0.5),
                    CornerRadius = new CornerRadius(circleArt ? 24 : 4),
                    Child = new EqualizerBars(Theme.Accent, 3, 16) { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                    IsHitTestVisible = false,
                };
                art.Children.Add(playing);
            }
            if (playing == null) return;
            playing.Visibility = current ? Visibility.Visible : Visibility.Collapsed;
            ((EqualizerBars)playing.Child).SetAnimating(current && _context.Player.IsPlaying);
        }));
        var pressable = Ui.Pressable(row, () => _context.Open(item), radius: 8);
        pressable.PointerEntered += (_, _) => _ambient.Hover(item.ThumbnailUrl, true);
        pressable.PointerExited += (_, _) => _ambient.Hover(item.ThumbnailUrl, false);
        ToolTipService.SetToolTip(pressable, $"{item.Title}\n{item.Subtitle}");
        return pressable;
    }

    /// 둘러보기의 장르·무드 버튼 (YouTube의 색 띠를 면 전체 색으로)
    private UIElement NavigationTile(MediaItem item, double width)
    {
        Brush background = Theme.Fill;
        if (item.StripeColor is uint argb)
        {
            var color = ColorHelper.FromArgb(255, (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
            background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(1, 1),
                GradientStops =
                {
                    new GradientStop { Color = ColorHelper.FromArgb(153, color.R, color.G, color.B), Offset = 0 },
                    new GradientStop { Color = ColorHelper.FromArgb(82, color.R, color.G, color.B), Offset = 1 },
                },
            };
        }
        var tile = new Border
        {
            Width = width,
            Height = 60,
            CornerRadius = new CornerRadius(10),
            Background = background,
            Padding = new Thickness(16, 0, 16, 0),
            Child = new TextBlock
            {
                Text = item.Title,
                FontSize = 15,
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.WrapWholeWords,
                MaxLines = 2,
                TextTrimming = TextTrimming.CharacterEllipsis,
            },
        };
        return Ui.Pressable(tile, () => _context.Open(item), radius: 10, hover: Theme.Transparent);
    }

    internal void Register(MediaItem item, TextBlock title, Action<bool>? mark = null) => _nowPlayingLabels.Add((item, title, mark));
    internal BrowseContext Context => _context;

    /// 지금 재생 중인 곡·목록은 제목이 빨갛게
    private void UpdateNowPlaying()
    {
        foreach (var (item, title, mark) in _nowPlayingLabels)
        {
            var current = _context.Player.IsCurrent(item);
            var brush = current ? Theme.Accent : Theme.TextPrimary;
            if (title.Foreground != brush) title.Foreground = brush;
            mark?.Invoke(current);
        }
        UpdateTrackControls();
    }

    // MARK: 재생목록에서 찾기 · 재생 중인 곡 · 작은 막대 (Mac CollectionViews.swift)

    private bool HasTrackTable => _model.Shelves.Any(shelf => shelf.Layout.Kind == ShelfLayoutKind.Tracks);

    /// <summary>찾기 칸 + 결과 수 + "재생 중인 곡" 버튼 한 묶음 (머리용, 작은 막대용)</summary>
    private sealed class TrackControls
    {
        public required StackPanel Panel { get; init; }
        public required TextBox Field { get; init; }
        public required TextBlock Summary { get; init; }
        public required Button Reveal { get; init; }
    }

    private UIElement NewTrackControls(double fieldWidth, bool compact)
    {
        var field = new TextBox
        {
            PlaceholderText = "재생목록에서 찾기",
            Text = _trackQuery,
            Width = fieldWidth,
            MinWidth = 150,
            VerticalAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(16),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(field, "재생목록에서 찾기");
        field.TextChanged += (_, _) =>
        {
            if (!_syncingQuery) SetTrackQuery(field.Text);
        };
        field.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Escape) return;
            e.Handled = true;
            field.Text = "";
            Focus(FocusState.Programmatic);
        };
        var summary = Ui.Text("", 13, FontWeights.Normal, Theme.TextSecondary);
        summary.VerticalAlignment = VerticalAlignment.Center;
        var reveal = Ui.Pill("재생 중인 곡", RevealCurrent, glyph: Glyph.Lyrics);
        Ui.SetIcon((FrameworkElement)((StackPanel)reveal.Content).Children[0], Glyph.Play);
        reveal.VerticalAlignment = VerticalAlignment.Center;
        reveal.Visibility = Visibility.Collapsed;
        var spacing = compact ? 10 : 14;
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = spacing, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        panel.Children.Add(reveal);
        panel.Children.Add(summary);
        panel.Children.Add(field);
        var controls = new TrackControls { Panel = panel, Field = field, Summary = summary, Reveal = reveal };
        _trackControls.Add(controls);
        _trackControlsKey = null;
        UpdateTrackControls();
        // 받은 폭에 맞춘다: 찾기 칸이 먼저 150까지 줄고, 그래도 모자라면 결과 수를 숨긴다 (좁은 본문 560에서도 넘치지 않게)
        var host = new Border { Child = panel, HorizontalAlignment = HorizontalAlignment.Stretch };
        host.SizeChanged += (_, e) => Fit(controls, e.NewSize.Width, fieldWidth, spacing);
        return host;
    }

    private static void Fit(TrackControls controls, double available, double maxField, double spacing)
    {
        double Width(FrameworkElement element)
        {
            if (element.Visibility != Visibility.Visible) return 0;
            element.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            return element.DesiredSize.Width + spacing;
        }
        controls.Summary.Visibility = Visibility.Visible;
        var field = available - Width(controls.Reveal) - Width(controls.Summary);
        if (field < 150)
        {
            controls.Summary.Visibility = Visibility.Collapsed;
            field = available - Width(controls.Reveal);
        }
        controls.Field.Width = Math.Clamp(field, 150, maxField);
    }

    /// <summary>재생·셔플 줄이 위로 지나가면 위 막대 밑에 내려오는 작은 막대: 재생 · 셔플 · 재생 중인 곡 · 결과 수 · 찾기</summary>
    private void BuildStickyBar(CollectionHeader header)
    {
        var box = new Grid
        {
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(245, 28, 28, 28)),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 8, 12, 8),
            BorderBrush = Theme.Divider,
            BorderThickness = new Thickness(1),
            ColumnSpacing = 12,
            ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) } },
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        if (header.Play is PlayTarget play) buttons.Children.Add(Ui.PlayButton(34, () => _context.Play(new MediaItem { Title = header.Title, Kind = MediaKind.Playlist, Play = play })));
        if (header.Shuffle is PlayTarget shuffle) buttons.Children.Add(Ui.CircleButton(Glyph.Shuffle, "셔플 재생", 30, () => _context.Play(new MediaItem { Title = header.Title, Kind = MediaKind.Playlist, Play = shuffle }), filled: true));
        var title = Ui.Text(header.Title, 14, FontWeights.Bold);
        title.VerticalAlignment = VerticalAlignment.Center;
        title.MaxWidth = 220;
        buttons.Children.Add(title);
        box.Children.Add(buttons);
        // 좁으면 제목이 먼저 줄어든다 (찾기 칸 몫을 남기고)
        box.SizeChanged += (_, e) => title.MaxWidth = Math.Clamp(e.NewSize.Width - 520, 60, 220);
        var controls = NewTrackControls(220, true);
        Grid.SetColumn((FrameworkElement)controls, 1);
        box.Children.Add(controls);
        _stickyBar.Children.Add(box);
    }

    private void SetTrackQuery(string text)
    {
        if (text == _trackQuery) return;
        _trackQuery = text;
        _syncingQuery = true;
        foreach (var controls in _trackControls)
        {
            if (controls.Field.Text != text) controls.Field.Text = text;
        }
        _syncingQuery = false;
        foreach (var list in _trackLists.Values) list.Filter(text);
        UpdateTrackControls();
        if (text.Trim().Length > 0) _ = LoadAllTracksAsync();
    }

    /// <summary>찾는 동안에는 아직 안 받은 곡도 끝까지 받아서 찾는다 ("나머지 받는 중…")</summary>
    private async Task LoadAllTracksAsync()
    {
        if (_loadingAllTracks) return;
        _loadingAllTracks = true;
        try
        {
            while (_trackQuery.Trim().Length > 0 && _model.CanLoadMore)
            {
                if (_model.IsLoading)
                {
                    await Task.Delay(150);
                    continue;
                }
                await _model.LoadMoreAsync();
            }
        }
        finally
        {
            _loadingAllTracks = false;
            UpdateTrackControls();
        }
    }

    private void UpdateTrackControls()
    {
        if (_trackControls.Count == 0) return;
        // 재생 상태는 0.25초마다 바뀐다: 찾기 글자·곡 수·지금 곡·받는 중 여부가 그대로면 다시 세지 않는다
        var key = $"{_trackQuery}|{_trackLists.Values.Sum(list => list.Count)}|{_context.Player.Current?.VideoId}|{_context.Player.Source}|{_model.CanLoadMore}";
        if (key == _trackControlsKey) return;
        _trackControlsKey = key;
        var total = _trackLists.Values.Sum(list => list.Count);
        var searching = _trackQuery.Trim().Length > 0;
        var shown = searching ? _trackLists.Values.Sum(list => list.MatchCount) : total;
        var text = total == 0 ? "" : searching && _model.CanLoadMore ? $"{shown}곡 · 나머지 받는 중…" : $"{shown}곡";
        var current = _trackLists.Values.Any(list => list.RowFor(_context.Player.IsCurrent) != null);
        foreach (var controls in _trackControls)
        {
            controls.Summary.Text = text;
            controls.Reveal.Visibility = current ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>"재생 중인 곡": 그 곡이 가운데 오게 스크롤하고 잠깐 칠한다</summary>
    private void RevealCurrent()
    {
        foreach (var list in _trackLists.Values)
        {
            if (list.RowFor(_context.Player.IsCurrent) is not Border row) continue;
            row.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.5, AnimationDesired = true });
            row.Background = Theme.FillHover;
            var timer = DispatcherQueue.CreateTimer();
            timer.Interval = TimeSpan.FromSeconds(1.2);
            timer.IsRepeating = false;
            timer.Tick += (_, _) => row.Background = Theme.Transparent;
            timer.Start();
            return;
        }
    }

    // MARK: Scrolling

    private void OnScroll()
    {
        var offset = _scroll.VerticalOffset;
        var fillStart = _model.Header switch
        {
            PageHeader.Artist => 260.0,
            PageHeader.Collection => 140.0,
            _ => 40.0,
        };
        // Mac처럼 0.1 단위로 끊어서 바꾼다 (1px마다 다시 그리지 않게)
        var progress = Math.Round(Math.Clamp((offset - fillStart) / 60, 0, 1) * 10) / 10;
        if (progress != _shownProgress)
        {
            _shownProgress = progress;
            _topAmbient.Opacity = 0.5 * progress;
            _topFill.Opacity = 0.75 * progress;
            _topTitle.Opacity = progress;
        }
        _hero?.Scroll(offset);
        // 재생·셔플 줄(머리 아래쪽)이 위로 지나가면 작은 막대를 내린다
        if (_stickyBar.Children.Count > 0) StickyMotion.Set(_stickyBar, offset > 340);
        // 칩 줄이 위로 지나가면 칩 상자를 내린다
        if (_stickyChips.Child != null)
        {
            var show = offset > 150;
            if (show != _stickyChipsShown)
            {
                _stickyChipsShown = show;
                StickyMotion.Set(_stickyChips, show);
            }
        }
        // 바닥이 가까우면 다음 선반·곡을 받는다
        if (_model.CanLoadMore && !_model.IsLoading && offset > _scroll.ScrollableHeight - 800) _ = _model.LoadMoreAsync();
    }

    // MARK: Pieces

    private static UIElement Notice(string text, string? actionTitle = null, Action? action = null)
    {
        var row = new Grid
        {
            Padding = new Thickness(16),
            Margin = new Thickness(Theme.ContentInset, 0, Theme.ContentInset, 0),
            CornerRadius = new CornerRadius(10),
            Background = Theme.Raised,
            ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }, new ColumnDefinition { Width = GridLength.Auto } },
        };
        row.Children.Add(Ui.Text(text, 14, FontWeights.Normal, Theme.TextSecondary, maxLines: 4));
        if (actionTitle != null && action != null)
        {
            var button = Ui.Pill(actionTitle, action);
            Grid.SetColumn(button, 1);
            row.Children.Add(button);
        }
        return row;
    }

    private UIElement SignInPrompt(string message)
    {
        var panel = new StackPanel { Spacing = 14, Padding = new Thickness(Theme.ContentInset, 12, Theme.ContentInset, 0) };
        panel.Children.Add(Ui.Text("로그인하면 내 추천이 여기에 나와요", 22, FontWeights.Bold));
        panel.Children.Add(Ui.Text(message, 14, FontWeights.Normal, Theme.TextSecondary, maxLines: 4));
        var button = Ui.Pill("Google 계정으로 로그인", _context.SignIn, prominent: true);
        button.HorizontalAlignment = HorizontalAlignment.Left;
        panel.Children.Add(button);
        return panel;
    }

    private static string Greeting()
    {
        var hour = DateTime.Now.Hour;
        return hour is >= 5 and < 12 ? "좋은 아침이에요" : hour is >= 12 and < 18 ? "좋은 오후예요" : "좋은 저녁이에요";
    }
}

/// 앨범·재생목록·믹스 머리: 큰 아트 + 종류 · 제목 · 만든 사람 · 곡 수 + 재생 · 셔플
public sealed class CollectionHeaderView : StackPanel
{
    /// <param name="trackControls">곡 표가 있는 페이지면 재생·셔플 줄 오른쪽에 둘 찾기 묶음</param>
    public CollectionHeaderView(CollectionHeader header, BrowseContext context, UIElement? trackControls = null)
    {
        Spacing = 26;
        Padding = new Thickness(Theme.ContentInset, 76, Theme.ContentInset, 28);
        var parts = header.Subtitle.Split(" • ");

        var top = new Grid
        {
            ColumnSpacing = 28,
            ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) } },
        };
        var art = Ui.Art(header.ThumbnailUrl, 228, 228, 8);
        art.BorderBrush = Theme.White(0.08);
        art.BorderThickness = new Thickness(1);
        // 돌아서는 3D는 바깥 칸에, 크기·투명도는 아트에 (한 요소에 둘을 함께 걸 수 없다)
        var artTurn = new Border { Child = art, Width = 228, Height = 228, VerticalAlignment = VerticalAlignment.Top };
        top.Children.Add(artTurn);

        var info = new StackPanel { Spacing = 10, VerticalAlignment = VerticalAlignment.Bottom };
        if (parts.Length > 0 && parts[0].Length > 0) info.Children.Add(Ui.Text(parts[0], 13, FontWeights.Bold, Theme.TextSecondary));
        info.Children.Add(Ui.Text(header.Title, header.Title.Length > 18 ? 40 : 56, FontWeights.Black, maxLines: 2));

        var meta = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (header.Owner != null)
        {
            if (header.OwnerThumbnailUrl != null) meta.Children.Add(Ui.Art(header.OwnerThumbnailUrl, 24, 24, 0, circle: true));
            var owner = Ui.Text(header.Owner, 14, FontWeights.Bold);
            if (header.OwnerEndpoint is BrowseEndpoint endpoint)
                meta.Children.Add(Ui.Pressable(owner, () => context.OpenEndpoint(endpoint, header.Owner), radius: 4));
            else
                meta.Children.Add(owner);
        }
        var rest = string.Join(" • ", new[] { string.Join(" • ", parts.Skip(1)), header.Stats ?? "" }.Where(s => s.Length > 0));
        if (rest.Length > 0)
        {
            if (header.Owner != null) meta.Children.Add(Ui.Text("•", 14, FontWeights.Normal, Theme.TextTertiary));
            meta.Children.Add(Ui.Text(rest, 14, FontWeights.Normal, Theme.TextSecondary));
        }
        info.Children.Add(meta);
        if (header.Description != null)
        {
            var description = Ui.Text(header.Description, 13, FontWeights.Normal, Theme.TextTertiary, maxLines: 2);
            description.MaxWidth = 560;
            description.HorizontalAlignment = HorizontalAlignment.Left;
            info.Children.Add(description);
        }
        Grid.SetColumn(info, 1);
        top.Children.Add(info);
        Children.Add(top);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18 };
        if (header.Play is PlayTarget play)
            buttons.Children.Add(Ui.PlayButton(56, () => context.Play(new MediaItem { Title = header.Title, Kind = MediaKind.Playlist, Play = play })));
        if (header.Shuffle is PlayTarget shuffle)
        {
            var button = Ui.CircleButton(Glyph.Shuffle, "셔플 재생", 40, () => context.Play(new MediaItem { Title = header.Title, Kind = MediaKind.Playlist, Play = shuffle }), filled: true);
            button.VerticalAlignment = VerticalAlignment.Center;
            buttons.Children.Add(button);
        }
        var row = new Grid { ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) } } };
        row.Children.Add(buttons);
        if (trackControls is FrameworkElement controls)
        {
            controls.Margin = new Thickness(18, 0, 0, 0);
            Grid.SetColumn(controls, 1);
            row.Children.Add(controls);
        }
        Children.Add(row);
        Appear(top, artTurn, art, info, buttons, trackControls as FrameworkElement);
    }

    /// <summary>
    /// Mac CollectionHeaderView 등장: 커버는 0.86배에서 살짝 돌아선 채(14°) 커지며(스프링 0.7초),
    /// 글자는 18 아래에서 0.08초 뒤, 재생 단추는 0.7배에서 0.18초 뒤, 곡 찾기는 0.25초 뒤 0.4초에 걸쳐 나타난다.
    /// </summary>
    private static void Appear(Grid top, FrameworkElement artTurn, FrameworkElement art, FrameworkElement info, FrameworkElement buttons, FrameworkElement? controls)
    {
        var artCurve = Curve.Spring(0.7, 0.8);
        Motion.Scale(art, 1, artCurve, from: 0.86);
        Motion.Opacity(art, 1, artCurve, from: 0);
        if (Ui.AnimationsEnabled)
        {
            var turn = new Microsoft.UI.Xaml.Media.Media3D.CompositeTransform3D { CenterX = 114, CenterY = 114 };
            artTurn.Transform3D = turn;
            void Perspective() => top.Transform3D = new Microsoft.UI.Xaml.Media.Media3D.PerspectiveTransform3D { Depth = 228 / 0.6, OffsetX = 114 - top.ActualWidth / 2, OffsetY = 114 - top.ActualHeight / 2 };
            top.SizeChanged += (_, _) => { if (top.Transform3D != null) Perspective(); };
            Perspective();
            // 축 (0.2, 1, 0): 거의 세로축으로 돌고 가로축으로 조금
            Motion.Animate(art, "turn", 14, 0, artCurve, v => { turn.RotationY = v * 0.98; turn.RotationX = v * 0.196; }, done: () =>
            {
                artTurn.Transform3D = null;
                top.Transform3D = null;
            });
        }
        Motion.Y(info, 0, Curve.Spring(0.7, 0.82), 0.08, from: 18);
        Motion.Opacity(info, 1, Curve.Spring(0.7, 0.82), 0.08, from: 0);
        Motion.Scale(buttons, 1, Curve.Spring(0.55, 0.7), 0, 0.5, 0.18, from: 0.7);
        Motion.Opacity(buttons, 1, Curve.Spring(0.55, 0.7), 0.18, from: 0);
        if (controls != null) Motion.Opacity(controls, 1, Curve.EaseOut(0.4), 0.25, from: 0);
    }
}

/// <summary>
/// 재생목록·앨범의 곡 표: # · 제목/아티스트 · 앨범 · 길이. 행 어디를 눌러도 그 곡부터 이 목록 안에서 이어 재생한다. (Mac TrackList)
/// - 찾기: 낱말이 모두 제목·부른 사람·앨범에 있는 곡만 남긴다. 번호는 원래 자리 그대로.
/// - 칸: 제목 6 : 앨범 4. 표가 760보다 좁거나 앨범이 있는 곡이 넷 중 하나가 안 되면 앨범 칸을 빼고 제목에 자리를 준다.
/// - 줄 높이 52(표지 있음) / 44, 번호 칸은 곡 수에 따라 28·32·40, 잘린 제목은 포인터를 올리면 전부 보인다.
/// </summary>
public sealed class TrackList : StackPanel
{
    private readonly BrowseView _page;
    private readonly bool _showsArt;
    private readonly bool _hasAlbum;
    private readonly StackPanel _rows = new();
    private readonly Grid _header;
    private readonly TextBlock _empty = Ui.Text("", 14, FontWeights.Normal, Theme.TextSecondary);
    private readonly List<(MediaItem Item, Grid Row, FrameworkElement View)> _entries = [];
    private bool _albumVisible;
    private double _numberWidth;
    private string _query = "";

    public TrackList(IReadOnlyList<MediaItem> items, BrowseView page)
    {
        _page = page;
        _showsArt = items.Any(i => i.ThumbnailUrl != null);
        // 앨범이 있는 곡이 넷 중 하나도 안 되면(커버 영상 위주 목록) 앨범 칸을 두지 않는다
        _hasAlbum = items.Count > 0 && items.Count(i => !string.IsNullOrEmpty(i.Album)) * 4 >= items.Count;
        _numberWidth = NumberWidth(items.Count);
        Spacing = 6;
        Padding = new Thickness(Theme.ContentInset - 12, 0, Theme.ContentInset - 12, 0);

        _header = Columns();
        _header.Padding = new Thickness(12, 0, 12, 6);
        _header.BorderBrush = Theme.Divider;
        _header.BorderThickness = new Thickness(0, 0, 0, 1);
        Add(_header, Ui.Text("#", 12, FontWeights.SemiBold, Theme.TextTertiary), 0, HorizontalAlignment.Center);
        Add(_header, Ui.Text("제목", 12, FontWeights.SemiBold, Theme.TextTertiary), 1);
        Add(_header, Ui.Text("앨범", 12, FontWeights.SemiBold, Theme.TextTertiary), 2);
        Add(_header, Ui.Icon(Glyph.Clock, 12, Theme.TextTertiary), 3, HorizontalAlignment.Right);
        Children.Add(_header);
        Children.Add(_rows);
        _empty.Margin = new Thickness(12, 16, 12, 0);
        _empty.Visibility = Visibility.Collapsed;
        Children.Add(_empty);
        SizeChanged += (_, e) => SetAlbumVisible(_hasAlbum && e.NewSize.Width >= 760);
        Sync(items);
    }

    private static double NumberWidth(int count) => count < 100 ? 28 : count < 1000 ? 32 : 40;

    /// <summary>늘어난 곡만 덧붙인다 (긴 재생목록의 다음 100곡)</summary>
    public void Sync(IReadOnlyList<MediaItem> items)
    {
        for (var i = _entries.Count; i < items.Count; i++)
        {
            var (row, view) = Row(i + 1, items[i]);
            _entries.Add((items[i], row, view));
            _rows.Children.Add(view);
        }
        var width = NumberWidth(items.Count);
        if (width != _numberWidth)
        {
            _numberWidth = width;
            foreach (var grid in _entries.Select(e => e.Row).Append(_header)) grid.ColumnDefinitions[0].Width = new GridLength(width);
        }
        Apply();
    }

    /// <summary>찾기 글자를 걸고, 맞는 곡 수를 돌려준다</summary>
    public int Filter(string query)
    {
        _query = query;
        return Apply();
    }

    public int MatchCount => _entries.Count(e => Matches(e.Item, _query));

    private int Apply()
    {
        var count = 0;
        foreach (var (item, _, view) in _entries)
        {
            var match = Matches(item, _query);
            view.Visibility = match ? Visibility.Visible : Visibility.Collapsed;
            if (match) count++;
        }
        var searching = _query.Trim().Length > 0;
        _empty.Text = $"‘{_query.Trim()}’와 맞는 곡이 없어요.";
        _empty.Visibility = searching && count == 0 ? Visibility.Visible : Visibility.Collapsed;
        return count;
    }

    /// <summary>띄어 쓴 낱말이 모두 제목·부른 사람·앨범 중 어딘가에 있어야 한다 (대소문자·발음 기호 무시)</summary>
    public static bool Matches(MediaItem item, string query)
    {
        var words = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return true;
        var compare = System.Globalization.CultureInfo.CurrentCulture.CompareInfo;
        const System.Globalization.CompareOptions options = System.Globalization.CompareOptions.IgnoreCase
            | System.Globalization.CompareOptions.IgnoreNonSpace | System.Globalization.CompareOptions.IgnoreWidth;
        return words.All(word => new[] { item.Title, item.Byline ?? "", item.Album ?? "" }
            .Any(field => compare.IndexOf(field, word, options) >= 0));
    }

    /// <summary>지금 곡의 행 (찾기로 숨겨진 행은 빼고)</summary>
    public FrameworkElement? RowFor(Func<MediaItem, bool> isCurrent) =>
        _entries.Where(e => e.View.Visibility == Visibility.Visible && isCurrent(e.Item)).Select(e => e.View).FirstOrDefault();

    public IEnumerable<MediaItem> Items => _entries.Select(e => e.Item);
    public int Count => _entries.Count;

    private void SetAlbumVisible(bool visible)
    {
        if (visible == _albumVisible) return;
        _albumVisible = visible;
        foreach (var grid in _entries.Select(e => e.Row).Append(_header))
        {
            grid.ColumnDefinitions[1].Width = new GridLength(visible ? 6 : 1, GridUnitType.Star);
            grid.ColumnDefinitions[2].Width = visible ? new GridLength(4, GridUnitType.Star) : new GridLength(0);
            foreach (var child in grid.Children.OfType<FrameworkElement>().Where(c => Grid.GetColumn(c) == 2))
                child.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private Grid Columns() => new()
    {
        ColumnSpacing = 14,
        ColumnDefinitions =
        {
            new ColumnDefinition { Width = new GridLength(_numberWidth) },
            new ColumnDefinition { Width = new GridLength(_albumVisible ? 6 : 1, GridUnitType.Star) },
            new ColumnDefinition { Width = _albumVisible ? new GridLength(4, GridUnitType.Star) : new GridLength(0) },
            new ColumnDefinition { Width = new GridLength(52) },
        },
    };

    private void Add(Grid grid, FrameworkElement element, int column, HorizontalAlignment alignment = HorizontalAlignment.Left)
    {
        element.HorizontalAlignment = alignment;
        element.VerticalAlignment = VerticalAlignment.Center;
        if (column == 2 && !_albumVisible) element.Visibility = Visibility.Collapsed;
        Grid.SetColumn(element, column);
        grid.Children.Add(element);
    }

    private (Grid Row, FrameworkElement View) Row(int number, MediaItem item)
    {
        var row = Columns();
        row.Height = _showsArt ? 52 : 44;
        row.Padding = new Thickness(12, 0, 12, 0);
        // 번호 자리: 지금 곡이면 번호 대신 막대 (Mac TrackRow)
        var numberText = Ui.Text(number.ToString(), 14, FontWeights.Medium, Theme.TextSecondary);
        numberText.HorizontalAlignment = HorizontalAlignment.Center;
        var numberCell = new Grid { Children = { numberText } };
        EqualizerBars? numberBars = null; // 긴 재생목록에서 줄마다 만들지 않게, 지금 곡이 될 때 만든다
        Add(row, numberCell, 0, HorizontalAlignment.Center);

        var main = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        if (_showsArt) main.Children.Add(Ui.Art(item.ThumbnailUrl, 36, 36, 4));
        var texts = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        var title = Ui.Text(item.Title, 14, FontWeights.SemiBold);
        texts.Children.Add(title);
        if (item.Byline != null) texts.Children.Add(Ui.Text(item.Byline, 12.5, FontWeights.Normal, Theme.TextSecondary));
        main.Children.Add(texts);
        Add(row, main, 1);
        Add(row, Ui.Text(item.Album ?? "", 13, FontWeights.Normal, Theme.TextSecondary), 2);
        Add(row, Ui.Text(item.Duration ?? "", 13, FontWeights.Normal, Theme.TextSecondary), 3, HorizontalAlignment.Right);
        _page.Register(item, title, current =>
        {
            if (current && numberBars == null)
            {
                numberBars = new EqualizerBars(Theme.Accent, 3, 14) { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                numberCell.Children.Add(numberBars);
            }
            numberText.Visibility = current ? Visibility.Collapsed : Visibility.Visible;
            if (numberBars == null) return;
            numberBars.Visibility = current ? Visibility.Visible : Visibility.Collapsed;
            numberBars.SetAnimating(current && _page.Context.Player.IsPlaying);
        });
        var view = Ui.Pressable(row, () => _page.Context.Play(item), radius: 6);
        var tip = string.Join(" — ", new[] { item.Title, item.Byline, item.Album }.Where(t => !string.IsNullOrEmpty(t)));
        ToolTipService.SetToolTip(view, tip);
        return (row, view);
    }
}

/// 아티스트 배너: 넓은 사진 위에 큰 이름 · 월간 청취자 · 구독자 · 셔플 · 믹스.
/// 처음 열면 사진이 살짝 확대된 채로 내려앉고, 스크롤하면 본문보다 느리게 올라가며 어두워진다.
public sealed class ArtistHero : Grid
{
    private readonly Image _banner = new() { Stretch = Stretch.UniformToFill, VerticalAlignment = VerticalAlignment.Top };
    private readonly CompositeTransform _bannerTransform = new() { ScaleX = 1.14, ScaleY = 1.14 };
    private readonly Border _darken = new() { Background = Theme.Black(1), Opacity = 0, IsHitTestVisible = false };

    public ArtistHero(ArtistHeader header, BrowseContext context)
    {
        Height = 420;
        Background = Theme.Panel;
        SizeChanged += (_, e) => Height = Math.Clamp(e.NewSize.Width / 2.4, 380, 520);
        Clip = null;

        if (header.BannerUrl != null)
        {
            _banner.Source = new BitmapImage(header.BannerUrl);
            _banner.Opacity = 0;
            _banner.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0);
            _banner.RenderTransform = _bannerTransform;
            _banner.ImageOpened += (_, _) => Settle();
            Children.Add(_banner);
        }
        else if (header.AvatarUrl != null)
        {
            var avatar = Ui.Art(header.AvatarUrl, 200, 200, 0, circle: true);
            avatar.HorizontalAlignment = HorizontalAlignment.Left;
            avatar.VerticalAlignment = VerticalAlignment.Bottom;
            avatar.Margin = new Thickness(Theme.ContentInset, 0, 0, 108);
            Children.Add(avatar);
        }

        // 글씨가 읽히게: 아래로 패널색, 왼쪽으로 살짝 어둡게
        Children.Add(new Border
        {
            IsHitTestVisible = false,
            Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(0, 1),
                GradientStops =
                {
                    new GradientStop { Color = Colors.Transparent, Offset = 0.3 },
                    new GradientStop { Color = ColorHelper.FromArgb(191, 18, 18, 18), Offset = 0.78 },
                    new GradientStop { Color = Theme.PanelColor, Offset = 1 },
                },
            },
        });
        Children.Add(new Border
        {
            IsHitTestVisible = false,
            Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0.5),
                EndPoint = new Windows.Foundation.Point(0.6, 0.5),
                GradientStops =
                {
                    new GradientStop { Color = ColorHelper.FromArgb(102, 0, 0, 0), Offset = 0 },
                    new GradientStop { Color = Colors.Transparent, Offset = 1 },
                },
            },
        });
        Children.Add(_darken);

        var info = new StackPanel
        {
            Spacing = 14,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(Theme.ContentInset, 0, Theme.ContentInset, 26),
        };
        info.Children.Add(Ui.Text(header.Name, 84, FontWeights.Black));
        var stats = string.Join("  ·  ", new[] { header.MonthlyListeners, header.Subscribers }.Where(s => s != null));
        if (stats.Length > 0) info.Children.Add(Ui.Text(stats, 14, FontWeights.SemiBold, Theme.White(0.85)));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        if (header.Shuffle is PlayTarget shuffle)
            buttons.Children.Add(Ui.Pill("셔플", () => context.Play(new MediaItem { Title = header.Name, Kind = MediaKind.Playlist, Play = shuffle }), prominent: true, glyph: Glyph.Shuffle));
        if (header.Radio is PlayTarget radio)
            buttons.Children.Add(Ui.Pill("믹스", () => context.Play(new MediaItem { Title = $"{header.Name} 믹스", Kind = MediaKind.Playlist, Play = radio }), glyph: Glyph.Radio));
        info.Children.Add(buttons);
        Children.Add(info);
        // 이름·버튼: 배너가 있으면 사진이 내려앉기 시작하고 0.25초 뒤(스프링 0.7초), 없으면 바로(스프링 0.6초) 36 아래에서 떠오른다
        _info = info;
        info.Opacity = 0;
        if (header.BannerUrl == null) Loaded += (_, _) => NameIn(Curve.Spring(0.6, 0.85), 0);
    }

    private FrameworkElement? _info;

    private void NameIn(Curve curve, double delay)
    {
        if (_info is not { } info) return;
        Motion.Y(info, 0, curve, delay, from: 36);
        Motion.Opacity(info, 1, curve, delay, from: 0);
    }

    /// 사진이 1.14배에서 제자리로 내려앉으며 나타난다 (Mac: 1초 easeOut. 흐림 18은 WinUI에 없어 크기·투명도만)
    private void Settle()
    {
        Motion.Animate(_bannerTransform, "settle", 1.14, 1, Curve.EaseOut(1.0), v => _bannerTransform.ScaleX = _bannerTransform.ScaleY = v);
        Motion.Opacity(_banner, 1, Curve.EaseOut(1.0), from: 0);
        NameIn(Curve.Spring(0.7, 0.82), 0.25);
    }

    /// 스크롤 시차: 사진은 본문의 절반 속도로 올라가고, 내려갈수록 어두워진다.
    public void Scroll(double offset)
    {
        var clamped = Math.Clamp(offset, 0, ActualHeight);
        _bannerTransform.TranslateY = clamped * 0.5;
        _darken.Opacity = ActualHeight > 0 ? clamped / ActualHeight * 0.75 : 0;
    }
}

/// <summary>
/// 가로 선반의 ‹ › 버튼 (Mac ShelfView.page). 한 화면씩 넘기되, 칸 폭이 섞여도(정사각형 카드 + 16:9 영상 카드)
/// 실제로 놓인 자리로 계산해서 건너뛰는 카드가 없다: 앞으로는 지금 화면에 다 안 들어간 첫 칸이 맨 앞에 오고,
/// 뒤로는 지금 맨 앞 칸 바로 앞까지가 한 화면에 꽉 차도록 거슬러 간다. 맨 앞 칸은 늘 선반 여백 안쪽에 멈춘다.
/// 손으로 굴리기(Shift+휠, 터치패드)는 그대로 둔다.
/// </summary>
public sealed class ShelfPager
{
    private readonly ScrollViewer _scroller;
    private readonly Panel _row;
    private readonly double _inset;

    public Button Previous { get; }
    public Button Next { get; }

    /// <summary>넘길 게 없으면 감출 머리 줄 (제목 없는 선반)</summary>
    public FrameworkElement? CollapseWhenStill
    {
        get => _collapse;
        set
        {
            _collapse = value;
            Update();
        }
    }
    private FrameworkElement? _collapse;

    public ShelfPager(ScrollViewer scroller, Panel row, double inset)
    {
        _scroller = scroller;
        _row = row;
        _inset = inset;
        Previous = Outline(Ui.CircleButton(Glyph.ChevronLeft, "이전", 36, () => Page(-1)));
        Next = Outline(Ui.CircleButton(Glyph.ChevronRight, "다음", 36, () => Page(1)));
        scroller.ViewChanged += (_, _) => Update();
        scroller.SizeChanged += (_, _) => Update();
        row.SizeChanged += (_, _) => Update();
        Update();
    }

    private static Button Outline(Button button)
    {
        button.BorderBrush = Theme.Hairline;
        button.BorderThickness = new Thickness(1);
        return button;
    }

    private void Update()
    {
        var scrollable = _scroller.ScrollableWidth > 1;
        Previous.Visibility = Next.Visibility = scrollable ? Visibility.Visible : Visibility.Collapsed;
        if (_collapse != null) _collapse.Visibility = scrollable ? Visibility.Visible : Visibility.Collapsed;
        Previous.IsEnabled = _scroller.HorizontalOffset > 1;
        Next.IsEnabled = _scroller.HorizontalOffset < _scroller.ScrollableWidth - 1;
        Previous.Opacity = Previous.IsEnabled ? 1 : 0.3;
        Next.Opacity = Next.IsEnabled ? 1 : 0.3;
    }

    private void Page(int direction)
    {
        var offset = _scroller.HorizontalOffset;
        var viewport = _scroller.ViewportWidth;
        var items = _row.Children.OfType<FrameworkElement>()
            .Select(child => (X: (double)child.ActualOffset.X, Width: child.ActualWidth))
            .ToList();
        if (items.Count == 0) return;
        double? target = null;
        if (direction > 0)
        {
            var visibleRight = offset + viewport - _inset;
            foreach (var (x, width) in items)
            {
                if (x + width > visibleRight + 0.5 && x - _inset > offset + 1)
                {
                    target = x - _inset;
                    break;
                }
            }
            target ??= _scroller.ScrollableWidth;
        }
        else
        {
            var wantedLeft = offset + _inset - (viewport - 2 * _inset);
            foreach (var (x, _) in items)
            {
                if (x >= wantedLeft - 0.5)
                {
                    target = x - _inset;
                    break;
                }
            }
            if (target is not double found || found >= offset - 1)
            {
                // 한 칸이 화면보다 넓은 경우: 바로 앞 칸으로
                target = items.Where(i => i.X - _inset < offset - 1).Select(i => i.X - _inset).DefaultIfEmpty(0).Max();
            }
        }
        _scroller.ChangeView(Math.Clamp(target.Value, 0, _scroller.ScrollableWidth), null, null, false);
    }
}
