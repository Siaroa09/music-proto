namespace YTMusic.Core;

public enum MediaKind { Song, Video, Album, Playlist, Artist, Episode, Podcast, Navigation, Other }

public enum ThumbnailShape { Square, Wide, Circle }

/// <summary>`browse` 요청 하나를 가리키는 주소. 칩·"더보기"·둘러보기 버튼이 이걸 들고 있다.</summary>
/// <param name="Query">검색 페이지일 때의 검색어 (BrowseId는 <see cref="SearchID"/>로 둔다)</param>
public sealed record BrowseEndpoint(string BrowseId, string? Params = null, string? Query = null)
{
    public const string SearchID = "FEsearch";

    /// <summary>검색 결과 페이지 (params는 노래·동영상 같은 필터)</summary>
    public static BrowseEndpoint Search(string query, string? @params = null) => new(SearchID, @params, query);

    public bool IsSearch => BrowseId == SearchID;

    public static BrowseEndpoint Home { get; } = new("FEmusic_home");
    public static BrowseEndpoint Explore { get; } = new("FEmusic_explore");
    public static BrowseEndpoint Library { get; } = new("FEmusic_liked_playlists");
    public static BrowseEndpoint History { get; } = new("FEmusic_history");

    private static readonly string[] InAppPrefixes = ["FE", "VL", "MPRE", "UC", "MPAD"];

    /// <summary>
    /// 앱 안에서 그릴 수 있는 페이지인지: 둘러보기류(FE), 재생목록·믹스(VL), 앨범(MPRE),
    /// 아티스트·채널(UC), 아티스트의 전체 앨범 목록(MPAD). 팟캐스트 등은 웹으로 넘긴다.
    /// </summary>
    public bool IsInAppPage => InAppPrefixes.Any(prefix => BrowseId.StartsWith(prefix, StringComparison.Ordinal));

    /// <summary>재생목록·믹스 페이지면 그 목록 id ("VL" 뗀 것)</summary>
    public string? PlaylistId => BrowseId.StartsWith("VL", StringComparison.Ordinal) ? BrowseId[2..] : null;
}

public sealed class MediaItem
{
    /// <summary>화면 목록용 식별자. 복사본(<see cref="Clone"/>)은 같은 Id를 가진다 (Swift 값 타입과 같게).</summary>
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Title { get; set; } = "";
    public string Subtitle { get; set; } = "";
    public Uri? ThumbnailUrl { get; set; }
    public MediaKind Kind { get; set; }
    public ThumbnailShape Shape { get; set; } = ThumbnailShape.Square;
    public string? VideoId { get; set; }
    public string? BrowseId { get; set; }
    public string? PlaylistId { get; set; }
    /// <summary>둘러보기의 "분위기 및 장르" 같은 버튼이 여는 페이지</summary>
    public BrowseEndpoint? Endpoint { get; set; }
    /// <summary>그 버튼의 왼쪽 색 띠 (0xAARRGGBB)</summary>
    public uint? StripeColor { get; set; }
    /// <summary>색 대신 아이콘을 다는 버튼의 아이콘 종류 (예: "TRENDING_UP")</summary>
    public string? IconType { get; set; }
    /// <summary>재생 버튼이 여는 대상 (곡·영상·믹스·앨범·재생목록). 아티스트처럼 없으면 null.</summary>
    public PlayTarget? Play { get; set; }
    /// <summary>곡 목록 행의 칸들: 부른 사람 / 앨범 / 길이 (재생목록·앨범 페이지의 곡 표에 쓴다)</summary>
    public string? Byline { get; set; }
    public string? Album { get; set; }
    public string? Duration { get; set; }

    public MediaItem() { }

    public MediaItem(
        string title, string subtitle, Uri? thumbnailUrl, MediaKind kind, ThumbnailShape shape = ThumbnailShape.Square,
        string? videoId = null, string? browseId = null, string? playlistId = null,
        BrowseEndpoint? endpoint = null, uint? stripeColor = null, string? iconType = null, PlayTarget? play = null,
        string? byline = null, string? album = null, string? duration = null)
    {
        Title = title;
        Subtitle = subtitle;
        ThumbnailUrl = thumbnailUrl;
        Kind = kind;
        Shape = shape;
        VideoId = videoId;
        BrowseId = browseId;
        PlaylistId = playlistId;
        Endpoint = endpoint;
        StripeColor = stripeColor;
        IconType = iconType;
        Play = play;
        Byline = byline;
        Album = album;
        Duration = duration;
    }

    /// <summary>같은 Id를 가진 얕은 복사본</summary>
    public MediaItem Clone() => (MediaItem)MemberwiseClone();

    /// <summary>누르면 바로 재생하는 항목 (곡·영상·에피소드). 앨범·재생목록·아티스트는 페이지를 연다.</summary>
    public bool PlaysOnClick => Play != null && Kind is MediaKind.Song or MediaKind.Video or MediaKind.Episode;

    /// <summary>music.youtube.com의 해당 페이지 (Swift URLComponents와 같은 인코딩)</summary>
    public Uri? WebUrl
    {
        get
        {
            string text;
            if (VideoId is { } videoId)
            {
                text = "https://music.youtube.com/watch?v=" + UrlText.EncodeQuery(videoId);
                if (PlaylistId is { } list) text += "&list=" + UrlText.EncodeQuery(list);
            }
            else if (BrowseId is { } browseId)
            {
                text = "https://music.youtube.com" + UrlText.EncodePath("/browse/" + browseId);
            }
            else if (PlaylistId is { } list)
            {
                text = "https://music.youtube.com/watch?list=" + UrlText.EncodeQuery(list);
            }
            else
            {
                return null;
            }
            return UrlText.FromString(text);
        }
    }

    internal bool HasWebUrl => VideoId != null || BrowseId != null || PlaylistId != null;
}

public enum ShelfLayoutKind
{
    /// <summary>가로로 넘기는 카드 (앨범·믹스·아티스트)</summary>
    Carousel,
    /// <summary>가로로 넘기되 한 열에 <see cref="ShelfLayout.Rows"/>줄씩 쌓는 곡 목록 ("노래 믹스", "빠른 선곡")</summary>
    RowCarousel,
    /// <summary>세로 곡 목록 (기록)</summary>
    List,
    /// <summary>줄바꿈 카드 격자 (보관함, "더보기" 페이지)</summary>
    Grid,
    /// <summary>검색 "상위 검색결과": 큰 카드 하나 + 옆에 곡 목록 (첫 항목이 큰 카드)</summary>
    TopResult,
    /// <summary>재생목록·앨범의 곡 표 (번호 · 제목/아티스트 · 앨범 · 길이). 앨범은 썸네일 없이 번호만.</summary>
    Tracks,
}

/// <summary>Swift `ShelfLayout` (rowCarousel만 줄 수를 가진다). Rows는 RowCarousel일 때만 의미가 있고 나머지는 0.</summary>
public readonly record struct ShelfLayout(ShelfLayoutKind Kind, int Rows = 0)
{
    public static ShelfLayout Carousel => new(ShelfLayoutKind.Carousel);
    public static ShelfLayout RowCarousel(int rows) => new(ShelfLayoutKind.RowCarousel, rows);
    public static ShelfLayout List => new(ShelfLayoutKind.List);
    public static ShelfLayout Grid => new(ShelfLayoutKind.Grid);
    public static ShelfLayout TopResult => new(ShelfLayoutKind.TopResult);
    public static ShelfLayout Tracks => new(ShelfLayoutKind.Tracks);
}

public sealed class HomeShelf
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Title { get; set; } = "";
    /// <summary>제목 위 작은 글씨 (예: 내 이름, "시즈널 플레이리스트")</summary>
    public string? Strapline { get; set; }
    /// <summary>제목 옆 동그란 사진 (예: 내 프로필)</summary>
    public Uri? HeaderThumbnailUrl { get; set; }
    public ShelfLayout Layout { get; set; } = ShelfLayout.Carousel;
    public List<MediaItem> Items { get; set; } = [];
    /// <summary>"더보기"가 여는 페이지</summary>
    public BrowseEndpoint? More { get; set; }

    public HomeShelf() { }

    public HomeShelf(string title, List<MediaItem> items, string? strapline = null, Uri? headerThumbnailUrl = null,
                     ShelfLayout? layout = null, BrowseEndpoint? more = null)
    {
        Title = title;
        Strapline = strapline;
        HeaderThumbnailUrl = headerThumbnailUrl;
        Layout = layout ?? ShelfLayout.Carousel;
        Items = items;
        More = more;
    }
}

/// <summary>홈 위쪽 무드 칩 ("에너지 충전", "운동" …)</summary>
public sealed record MoodChip(string Title, BrowseEndpoint Endpoint, bool IsSelected)
{
    public string Id => Title;
}

public enum BrowseContinuationKind
{
    /// <summary>`continuations[0].nextContinuationData.continuation` → URL에 `ctoken`/`continuation`으로 보냄</summary>
    Legacy,
    /// <summary>`continuationItemRenderer...continuationCommand.token` → body의 `continuation`으로 보냄</summary>
    Command,
}

/// <summary>다음 페이지를 받는 방법. YouTube가 두 가지 형식을 섞어 쓴다.</summary>
public sealed record BrowseContinuation(BrowseContinuationKind Kind, string Token)
{
    public static BrowseContinuation Legacy(string token) => new(BrowseContinuationKind.Legacy, token);
    public static BrowseContinuation Command(string token) => new(BrowseContinuationKind.Command, token);
}

/// <summary>아티스트 페이지 머리 (넓은 배너 + 이름 + 구독자·월간 청취자 + 셔플·믹스)</summary>
public sealed record ArtistHeader
{
    public string Name { get; init; } = "";
    /// <summary>2400×1000 같은 넓은 배너 (없는 채널도 있다)</summary>
    public Uri? BannerUrl { get; init; }
    /// <summary>배너 대신 동그란 프로필 사진만 있는 채널</summary>
    public Uri? AvatarUrl { get; init; }
    public string? Subscribers { get; init; }
    public string? MonthlyListeners { get; init; }
    public string? Description { get; init; }
    public PlayTarget? Shuffle { get; init; }
    public PlayTarget? Radio { get; init; }
}

/// <summary>앨범·재생목록·믹스 페이지 머리 (큰 아트 + 제목 + 만든 사람 + 곡 수 + 재생·셔플)</summary>
public sealed record CollectionHeader
{
    public string Title { get; init; } = "";
    /// <summary>"앨범 • 2026년", "재생목록 • 비공개"</summary>
    public string Subtitle { get; init; } = "";
    /// <summary>"20곡 • 1시간 12분"</summary>
    public string? Stats { get; init; }
    public string? Owner { get; init; }
    public BrowseEndpoint? OwnerEndpoint { get; init; }
    public Uri? OwnerThumbnailUrl { get; init; }
    public string? Description { get; init; }
    public Uri? ThumbnailUrl { get; init; }
    public PlayTarget? Play { get; init; }
    public PlayTarget? Shuffle { get; init; }
    public bool IsAlbum { get; init; }

    /// <summary>곡을 누르면 이 목록 안에서 이어 재생하게 할 목록 id</summary>
    public string? PlaylistId => Play?.PlaylistId ?? Shuffle?.PlaylistId;
}

/// <summary>페이지 머리: <see cref="Artist"/> 또는 <see cref="Collection"/>. 값은 <c>Value</c>에 있다.</summary>
public abstract record PageHeader
{
    private PageHeader() { }

    public sealed record Artist(ArtistHeader Value) : PageHeader;

    public sealed record Collection(CollectionHeader Value) : PageHeader;
}

public sealed class BrowsePage
{
    public string? Title { get; set; }
    /// <summary>아티스트·앨범·재생목록 페이지의 머리 (홈·둘러보기 등은 null)</summary>
    public PageHeader? Header { get; set; }
    /// <summary>이어받기 응답이 선반 없이 곡만 줄 때 (긴 재생목록의 다음 100곡 등): 마지막 목록에 덧붙인다.</summary>
    public List<MediaItem> AppendedItems { get; set; } = [];
    public List<HomeShelf> Shelves { get; set; } = [];
    public List<MoodChip> Chips { get; set; } = [];
    /// <summary>홈 위쪽에 깔리는 큰 배경 이미지</summary>
    public Uri? BackgroundUrl { get; set; }
    public BrowseContinuation? Continuation { get; set; }
    /// <summary>"Premium 전용 지역" 같은 안내 문구가 섹션 대신 올 때</summary>
    public string? Message { get; set; }
}
