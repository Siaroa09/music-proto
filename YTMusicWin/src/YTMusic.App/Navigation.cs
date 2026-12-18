using YTMusic.Core;

namespace YTMusic.App;

/// browse 페이지 하나(홈·둘러보기·보관함·기록·"더보기"·앨범·재생목록·아티스트)의 상태 (Mac 버전 BrowseModel.swift).
public sealed class BrowseModel
{
    public BrowseEndpoint Root { get; }
    public BrowseEndpoint Endpoint { get; private set; }
    public string? Title { get; private set; }
    public PageHeader? Header { get; private set; }
    public List<HomeShelf> Shelves { get; } = [];
    public List<MoodChip> Chips { get; private set; } = [];
    public Uri? BackgroundUrl { get; private set; }
    public string? Message { get; private set; }
    public string? ErrorText { get; private set; }
    public bool IsLoading { get; private set; }
    public bool HasLoaded { get; private set; }
    public bool CanLoadMore => _continuation != null;
    public MoodChip? SelectedChip => Chips.FirstOrDefault(c => c.IsSelected);

    /// 처음부터 다시 그려야 할 때 (새로고침, 칩 선택, 첫 응답)
    public event Action? Reset;
    /// 선반·곡이 뒤에 붙었을 때 (화면은 늘어난 만큼만 그린다)
    public event Action? Appended;

    private BrowseContinuation? _continuation;
    private readonly InnerTubeClient _client;
    /// reload마다 올라간다. 이전 요청의 응답이 늦게 와도 화면을 덮어쓰지 않게 한다.
    private int _generation;

    public BrowseModel(BrowseEndpoint root, InnerTubeClient client)
    {
        Root = root;
        Endpoint = root;
        _client = client;
    }

    public async Task LoadIfNeededAsync()
    {
        if (HasLoaded || IsLoading) return;
        await ReloadAsync();
    }

    public async Task ReloadAsync()
    {
        _generation++;
        Shelves.Clear();
        Message = null;
        ErrorText = null;
        _continuation = null;
        HasLoaded = false;
        Reset?.Invoke();
        await LoadAsync(null, _generation, replacing: true);
    }

    /// 칩을 누르면 그 무드로, 이미 고른 칩을 다시 누르면 원래 페이지로.
    public void Select(MoodChip chip)
    {
        Endpoint = chip.IsSelected ? Root : chip.Endpoint;
        Chips = Chips.Select(c => c with { IsSelected = !chip.IsSelected && c.Title == chip.Title }).ToList();
    }

    public async Task LoadMoreAsync()
    {
        if (_continuation == null || IsLoading) return;
        await LoadAsync(_continuation, _generation, replacing: false);
    }

    private async Task LoadAsync(BrowseContinuation? token, int generation, bool replacing)
    {
        IsLoading = true;
        try
        {
            BrowsePage page;
            try
            {
                page = await _client.BrowseAsync(Endpoint, token);
            }
            catch (Exception) when (replacing && Endpoint.PlaylistId != null)
            {
                // 믹스·라디오는 browse가 실패하기도 한다: 재생 큐로 대신 만든다 (그것도 안 되면 원래 오류)
                var fallback = await PageFromQueueAsync(Endpoint.PlaylistId!);
                if (fallback.Shelves.Count == 0) throw;
                page = fallback;
            }
            // browse가 곡 표를 안 주는 목록도 재생 큐(next)로 페이지를 만든다
            if (replacing && page.Shelves.Count == 0 && page.Header == null && Endpoint.PlaylistId is string playlistId)
            {
                try { page = await PageFromQueueAsync(playlistId); } catch { }
            }
            if (generation != _generation) return;
            if (replacing)
            {
                Title = page.Title;
                Header = page.Header;
                if (page.Chips.Count > 0) Chips = [.. page.Chips];
                BackgroundUrl = page.BackgroundUrl ?? BackgroundUrl;
            }
            AppendTracks(page.AppendedItems);
            Shelves.AddRange(page.Shelves);
            _continuation = page.Continuation;
            if (page.Message != null) Message = page.Message;
            HasLoaded = true;
            IsLoading = false;
            if (replacing) Reset?.Invoke(); else Appended?.Invoke();
        }
        catch (Exception error)
        {
            if (generation != _generation) return;
            ErrorText = error.Message;
            _continuation = null;
            HasLoaded = true;
            IsLoading = false;
            Reset?.Invoke();
        }
        finally
        {
            if (generation == _generation) IsLoading = false;
        }
    }

    /// 긴 재생목록의 다음 곡들: 마지막 곡 목록에 이어 붙인다 (곡마다 이 목록 id를 채워서).
    private void AppendTracks(IReadOnlyList<MediaItem> items)
    {
        if (items.Count == 0) return;
        var index = Shelves.FindLastIndex(s => s.Layout.Kind is ShelfLayoutKind.Tracks or ShelfLayoutKind.List);
        if (index < 0) return;
        var playlistId = (Header as PageHeader.Collection)?.Value.PlaylistId ?? Endpoint.PlaylistId;
        Shelves[index].Items.AddRange(items.Select(item => BrowseParser.WithPlaylist(item, playlistId)));
    }

    /// `next`로 받은 재생 큐를 재생목록 페이지 모양으로 바꾼다.
    private async Task<BrowsePage> PageFromQueueAsync(string playlistId)
    {
        var queue = await _client.NextAsync(new PlayTarget(null, playlistId, null));
        if (queue.Tracks.Count == 0) return new BrowsePage();
        var items = queue.Tracks.Select(track => new MediaItem
        {
            Title = track.Title,
            Subtitle = track.Artist,
            ThumbnailUrl = track.ThumbnailUrl,
            Kind = track.IsVideo ? MediaKind.Video : MediaKind.Song,
            VideoId = track.VideoId,
            Play = new PlayTarget(track.VideoId, playlistId, null),
            Byline = track.Artist,
            Album = track.Album,
            Duration = track.Length,
        }).ToList();
        var header = new CollectionHeader
        {
            Title = queue.Title ?? "믹스",
            Subtitle = "믹스",
            Stats = $"{items.Count}곡",
            ThumbnailUrl = JsonPath.Resized(queue.Tracks[0].ThumbnailUrl, 600),
            Play = new PlayTarget(null, playlistId, null),
        };
        return new BrowsePage
        {
            Title = header.Title,
            Header = new PageHeader.Collection(header),
            Shelves = [new HomeShelf { Title = "", Layout = ShelfLayout.Tracks, Items = items }],
        };
    }
}

/// 사이드바 섹션
public enum SidebarSection { Home, Explore, Library, History }

public static class SidebarSectionInfo
{
    public static string Title(this SidebarSection section) => section switch
    {
        SidebarSection.Home => "홈",
        SidebarSection.Explore => "둘러보기",
        SidebarSection.Library => "보관함",
        _ => "기록",
    };

    /// <summary>사이드바 아이콘 (Mac Sidebar: 고른 칸은 채운 모양)</summary>
    public static string IconGlyph(this SidebarSection section, bool selected = false) => section switch
    {
        SidebarSection.Home => selected ? Symbols.HouseFill : Symbols.House,
        SidebarSection.Explore => selected ? Symbols.SafariFill : Symbols.Safari,
        SidebarSection.Library => selected ? Symbols.BooksVerticalFill : Symbols.BooksVertical,
        _ => selected ? Symbols.ClockFill : Symbols.Clock,
    };

    public static BrowseEndpoint Endpoint(this SidebarSection section) => section switch
    {
        SidebarSection.Home => BrowseEndpoint.Home,
        SidebarSection.Explore => BrowseEndpoint.Explore,
        SidebarSection.Library => BrowseEndpoint.Library,
        _ => BrowseEndpoint.History,
    };
}

/// 섹션 선택, 섹션마다의 뒤로 가기 경로, 페이지 모델 캐시, 사이드바 재생목록 (Mac 버전 Navigator).
public sealed class Navigator
{
    public SidebarSection Section { get; private set; } = SidebarSection.Home;
    public List<MediaItem> Playlists { get; private set; } = [];
    public InnerTubeClient Client { get; private set; } = new(null);
    public bool IsSignedIn { get; private set; }

    /// 페이지가 바뀌었을 때 (전환 방향: 1 앞으로, -1 뒤로, 0 섹션)
    public event Action<int>? PageChanged;
    public event Action? PlaylistsChanged;

    private readonly Dictionary<SidebarSection, List<BrowseEndpoint>> _paths = [];
    private readonly Dictionary<BrowseEndpoint, BrowseModel> _models = [];
    private readonly Dictionary<BrowseEndpoint, string> _titleHints = [];

    public List<BrowseEndpoint> Path => _paths.TryGetValue(Section, out var path) ? path : (_paths[Section] = []);
    public BrowseEndpoint Current => Path.Count > 0 ? Path[^1] : Section.Endpoint();
    public bool CanGoBack => Path.Count > 0;
    public string TitleHint(BrowseEndpoint endpoint) => _titleHints.TryGetValue(endpoint, out var title) ? title : Section.Title();

    /// 로그인/로그아웃하면 캐시를 비우고 새 자격 증명으로 다시 받는다.
    public void Use(Credentials? credentials)
    {
        Client = new InnerTubeClient(credentials, App.Language);
        IsSignedIn = credentials != null;
        _models.Clear();
        _paths.Clear();
        Playlists = [];
        PlaylistsChanged?.Invoke();
        PageChanged?.Invoke(0);
        if (credentials != null) _ = LoadPlaylistsAsync();
    }

    public BrowseModel Model(BrowseEndpoint endpoint)
    {
        if (!_models.TryGetValue(endpoint, out var model))
        {
            model = new BrowseModel(endpoint, Client);
            _models[endpoint] = model;
        }
        return model;
    }

    public void Select(SidebarSection section)
    {
        // 이미 보고 있는 섹션을 다시 누르면 맨 처음 페이지로
        if (Section == section) Path.Clear();
        Section = section;
        PageChanged?.Invoke(0);
    }

    public void Push(BrowseEndpoint endpoint, string? title = null)
    {
        if (endpoint == Current) return;
        if (!string.IsNullOrEmpty(title)) _titleHints[endpoint] = title;
        Path.Add(endpoint);
        PageChanged?.Invoke(1);
    }

    public void Back()
    {
        if (!CanGoBack) return;
        Path.RemoveAt(Path.Count - 1);
        PageChanged?.Invoke(-1);
    }

    /// 새로고침: 지금 페이지를 새로 받고, 나머지 페이지 캐시는 비워 다음에 열 때 새 추천으로 받게 한다. 사이드바 재생목록도.
    public async Task RefreshAsync(BrowseModel model)
    {
        foreach (var key in _models.Where(pair => pair.Value != model).Select(pair => pair.Key).ToList()) _models.Remove(key);
        if (IsSignedIn) _ = LoadPlaylistsAsync();
        await model.ReloadAsync();
    }

    private async Task LoadPlaylistsAsync()
    {
        try
        {
            var page = await Client.BrowseAsync(BrowseEndpoint.Library, null);
            Playlists = page.Shelves.SelectMany(s => s.Items)
                .Where(i => i.Kind == MediaKind.Playlist || (i.BrowseId?.StartsWith("VL", StringComparison.Ordinal) ?? false))
                .ToList();
            PlaylistsChanged?.Invoke();
        }
        catch
        {
        }
    }
}
