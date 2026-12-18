using System.Text.Json;
using static YTMusic.Core.JsonPath;

namespace YTMusic.Core;

/// <summary>
/// `browse` 응답(홈·둘러보기·보관함·기록·검색 등)을 화면 모델로 바꾼다 (Swift BrowseParser.swift를 그대로 옮김).
/// 경로는 ytmusicapi의 navigation.py / parsers/browsing.py / continuations.py와 실제 응답(2026-12)을 보고 맞췄다.
/// </summary>
public static class BrowseParser
{
    public static BrowsePage Parse(ReadOnlyMemory<byte> utf8Json)
    {
        using var document = JsonPath.Parse(utf8Json);
        return Parse(document.RootElement);
    }

    public static BrowsePage Parse(string json)
    {
        using var document = JsonPath.Parse(json);
        return Parse(document.RootElement);
    }

    internal static BrowsePage Parse(JsonElement root)
    {
        // 첫 페이지: contents.singleColumnBrowseResultsRenderer.tabs[0].tabRenderer.content.sectionListRenderer
        // 앨범·재생목록(2024~): contents.twoColumnBrowseResultsRenderer — 머리는 tabs[0], 곡 표는 secondaryContents
        // 이어받기(구형): continuationContents.sectionListContinuation
        var twoColumn = Dig(root, "contents", "twoColumnBrowseResultsRenderer");
        var headerSection = Dig(twoColumn, "tabs", 0, "tabRenderer", "content", "sectionListRenderer");
        var section = Dig(root, "contents", "singleColumnBrowseResultsRenderer", "tabs", 0,
                          "tabRenderer", "content", "sectionListRenderer")
            ?? Dig(root, "contents", "tabbedSearchResultsRenderer", "tabs", 0,
                   "tabRenderer", "content", "sectionListRenderer")
            ?? Dig(twoColumn, "secondaryContents", "sectionListRenderer")
            ?? Dig(root, "continuationContents", "sectionListContinuation");

        var headerContents = Arr(Dig(headerSection, "contents"));
        var rows = Items(headerContents).Concat(Items(Dig(section, "contents"))).ToList();

        var page = new BrowsePage
        {
            Title = PageTitle(root),
            Header = PageHeaderFrom(root, headerContents is { } contents ? [.. contents.EnumerateArray()] : rows),
        };
        if (page.Title == null && page.Header != null)
        {
            page.Title = page.Header switch
            {
                PageHeader.Artist artist => artist.Value.Name,
                PageHeader.Collection collection => collection.Value.Title,
                _ => null,
            };
        }
        page.Chips = Chips(Dig(section, "header", "chipCloudRenderer", "chips"));
        page.BackgroundUrl = BestThumbnail(Dig(root, "background", "musicThumbnailRenderer", "thumbnail", "thumbnails"));
        if (Str(Dig(section, "continuations", 0, "nextContinuationData", "continuation")) is { } legacyToken)
        {
            page.Continuation = BrowseContinuation.Legacy(legacyToken);
        }

        // 이어받기(신형): onResponseReceivedActions[0].appendContinuationItemsAction.continuationItems
        // 이어받기(구형 곡 표): continuationContents.musicPlaylistShelfContinuation / musicShelfContinuation
        var shelfContinuation = Dig(root, "continuationContents", "musicPlaylistShelfContinuation")
            ?? Dig(root, "continuationContents", "musicShelfContinuation");
        if (section == null)
        {
            var items = Arr(Dig(root, "onResponseReceivedActions", 0, "appendContinuationItemsAction", "continuationItems"))
                ?? Arr(Dig(shelfContinuation, "contents"));
            if (items is { } list)
            {
                // 곡만 이어 온 응답이면 마지막 목록에 덧붙인다 (선반이 섞여 오면 아래 일반 경로로)
                var elements = list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object).ToList();
                if (elements.All(e => IsItemRenderer(e) || Has(e, "continuationItemRenderer")))
                {
                    page.AppendedItems = elements.Where(IsItemRenderer).Select(e => Item(e)).OfType<MediaItem>().ToList();
                    page.Continuation = elements.Select(e => ContinuationToken(e)).FirstOrDefault(t => t != null)
                        ?? LegacyToken(Dig(shelfContinuation, "continuations", 0, "nextContinuationData", "continuation"));
                    return page;
                }
                rows = [.. list.EnumerateArray()];
            }
        }

        // 검색 결과(2026~)처럼 곡 하나씩 감싼 묶음이 이어지면 한 목록으로 모은다.
        var looseItems = new List<MediaItem>();
        void FlushLooseItems()
        {
            if (looseItems.Count == 0) return;
            page.Shelves.Add(new HomeShelf("검색 결과", looseItems, layout: ShelfLayout.List));
            looseItems = [];
        }

        foreach (var row in rows)
        {
            if (row.ValueKind != JsonValueKind.Object) continue;
            if (Str(Dig(row, "continuationItemRenderer", "continuationEndpoint", "continuationCommand", "token")) is { } token)
            {
                page.Continuation ??= BrowseContinuation.Command(token);
                continue;
            }
            // itemSectionRenderer는 안내 문구나 격자/목록 하나, 또는 항목 하나를 감싼 껍데기다.
            IEnumerable<JsonElement> inner = Arr(Dig(row, "itemSectionRenderer", "contents")) is { } wrapped
                ? wrapped.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object)
                : [row];
            foreach (var element in inner)
            {
                var text = JoinRuns(Dig(element, "messageRenderer", "text", "runs"));
                if (text.Length != 0)
                {
                    page.Message = text;
                }
                else if (IsItemRenderer(element))
                {
                    if (Item(element) is { } item) looseItems.Add(item);
                }
                else if (Shelf(element) is { } shelf)
                {
                    FlushLooseItems();
                    page.Shelves.Add(shelf);
                    // 긴 곡 표는 끝에 다음 100곡 토큰을 달고 온다
                    if (FirstValue(element) is { } renderer)
                    {
                        var next = (Arr(Dig(renderer, "contents")) is { } shelfContents
                                ? shelfContents.EnumerateArray().Select(c => ContinuationToken(c)).FirstOrDefault(t => t != null)
                                : null)
                            ?? LegacyToken(Dig(renderer, "continuations", 0, "nextContinuationData", "continuation"));
                        if (next != null) page.Continuation = next;
                    }
                }
            }
        }
        FlushLooseItems();
        if (page.Header is PageHeader.Collection { Value: var header })
        {
            MarkTracks(page, header.PlaylistId);
            // 곡에 썸네일이 하나도 없으면 앨범 (번호만 보여 준다)
            if (page.Shelves.FirstOrDefault(s => s.Layout == ShelfLayout.Tracks) is { } tracks
                && tracks.Items.All(i => i.ThumbnailUrl == null))
            {
                page.Header = new PageHeader.Collection(header with { IsAlbum = true });
            }
        }
        return PairTopResult(page);
    }

    /// <summary>앨범·재생목록 페이지: 첫 곡 목록을 곡 표로 바꾸고, 곡마다 이 목록 안에서 이어 재생하도록 목록 id를 붙인다.</summary>
    private static void MarkTracks(BrowsePage page, string? playlistId)
    {
        var index = page.Shelves.FindIndex(s => s.Layout == ShelfLayout.List || s.Layout == ShelfLayout.Tracks);
        if (index < 0) return;
        page.Shelves[index].Layout = ShelfLayout.Tracks;
        page.Shelves[index].Items = page.Shelves[index].Items.Select(i => WithPlaylist(i, playlistId)).ToList();
    }

    /// <summary>곡 하나의 재생 대상에 목록 id를 채운다 (이미 있으면 그대로). 바꿀 때는 같은 Id의 복사본을 돌려준다.</summary>
    public static MediaItem WithPlaylist(MediaItem item, string? playlistId)
    {
        if (playlistId == null || item.VideoId is not { } videoId || item.Play?.PlaylistId != null) return item;
        var copy = item.Clone();
        copy.Play = new PlayTarget(videoId, playlistId);
        return copy;
    }

    private static BrowseContinuation? ContinuationToken(JsonElement raw) =>
        Str(Dig(raw, "continuationItemRenderer", "continuationEndpoint", "continuationCommand", "token")) is { } token
            ? BrowseContinuation.Command(token)
            : null;

    private static BrowseContinuation? LegacyToken(JsonElement? raw) =>
        Str(raw) is { } token ? BrowseContinuation.Legacy(token) : null;

    private static bool IsItemRenderer(JsonElement element) =>
        Has(element, "musicResponsiveListItemRenderer") || Has(element, "musicTwoRowItemRenderer")
        || Has(element, "musicMultiRowListItemRenderer");

    /// <summary>`dict.first` / `dict.values.first` (응답의 이 자리 객체는 키가 하나뿐이다)</summary>
    private static JsonProperty? FirstProperty(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        using var properties = element.EnumerateObject();
        return properties.MoveNext() ? properties.Current : null;
    }

    private static JsonElement? FirstValue(JsonElement element) => FirstProperty(element)?.Value;

    /// <summary>상위 검색결과 카드에 곡이 안 딸려 오면, 바로 아래 목록의 첫 곡 4개를 카드 옆으로 옮긴다 (Spotify 배치).</summary>
    private static BrowsePage PairTopResult(BrowsePage page)
    {
        var topIndex = page.Shelves.FindIndex(s => s.Layout == ShelfLayout.TopResult);
        if (topIndex < 0 || page.Shelves[topIndex].Items.Count != 1
            || topIndex + 1 >= page.Shelves.Count || page.Shelves[topIndex + 1].Layout != ShelfLayout.List)
        {
            return page;
        }
        var topId = page.Shelves[topIndex].Items[0].VideoId;
        var songs = page.Shelves[topIndex + 1].Items
            .Where(i => i.Kind is MediaKind.Song or MediaKind.Video && i.VideoId != topId)
            .Take(4)
            .ToList();
        if (songs.Count == 0) return page;
        var moved = songs.Select(s => s.Id).ToHashSet();
        page.Shelves[topIndex].Items.AddRange(songs);
        page.Shelves[topIndex + 1].Items.RemoveAll(i => moved.Contains(i.Id));
        if (page.Shelves[topIndex + 1].Items.Count == 0) page.Shelves.RemoveAt(topIndex + 1);
        return page;
    }

    // MARK: - Page

    /// <summary>
    /// 아티스트(musicImmersiveHeaderRenderer / musicVisualHeaderRenderer),
    /// 앨범·재생목록(musicResponsiveHeaderRenderer, 내 재생목록은 musicEditablePlaylistDetailHeaderRenderer 안,
    /// 예전 형식은 musicDetailHeaderRenderer). 모르는 형식이면 null — 페이지는 선반만으로 그린다.
    /// </summary>
    private static PageHeader? PageHeaderFrom(JsonElement root, List<JsonElement> headerRows)
    {
        if (Dig(root, "header", "musicImmersiveHeaderRenderer") is { } immersive)
        {
            return new PageHeader.Artist(ArtistHeaderFrom(
                immersive,
                banner: BestThumbnail(Dig(immersive, "thumbnail", "musicThumbnailRenderer", "thumbnail", "thumbnails")),
                avatar: null));
        }
        if (Dig(root, "header", "musicVisualHeaderRenderer") is { } visual)
        {
            return new PageHeader.Artist(ArtistHeaderFrom(
                visual,
                banner: BestThumbnail(Dig(visual, "thumbnail", "musicThumbnailRenderer", "thumbnail", "thumbnails")),
                avatar: Resized(BestThumbnail(Dig(visual, "foregroundThumbnail", "musicThumbnailRenderer", "thumbnail", "thumbnails")), 320)));
        }
        if (Dig(root, "header", "musicDetailHeaderRenderer") is { } detail)
        {
            return new PageHeader.Collection(CollectionHeaderFrom(detail));
        }
        foreach (var row in headerRows)
        {
            if ((Dig(row, "musicResponsiveHeaderRenderer")
                 ?? Dig(row, "musicEditablePlaylistDetailHeaderRenderer", "header", "musicResponsiveHeaderRenderer")
                 ?? Dig(row, "musicEditablePlaylistDetailHeaderRenderer", "header", "musicDetailHeaderRenderer")) is { } r)
            {
                return new PageHeader.Collection(CollectionHeaderFrom(r));
            }
        }
        return null;
    }

    private static ArtistHeader ArtistHeaderFrom(JsonElement r, Uri? banner, Uri? avatar)
    {
        var subscribe = Dig(r, "subscriptionButton", "subscribeButtonRenderer");
        var longCount = JoinRuns(Dig(subscribe, "longSubscriberCountText", "runs"));
        var shortCount = JoinRuns(Dig(subscribe, "subscriberCountText", "runs"));
        return new ArtistHeader
        {
            Name = JoinRuns(Dig(r, "title", "runs")),
            BannerUrl = banner,
            AvatarUrl = avatar,
            Subscribers = SwiftText.NonEmpty(longCount) ?? (shortCount.Length != 0 ? $"구독자 {shortCount}명" : null),
            MonthlyListeners = SwiftText.NonEmpty(JoinRuns(Dig(r, "monthlyListenerCount", "runs"))),
            Description = SwiftText.NonEmpty(JoinRuns(Dig(r, "description", "runs"))),
            Shuffle = PlayTargetFrom(Dig(r, "playButton", "buttonRenderer", "navigationEndpoint")),
            Radio = PlayTargetFrom(Dig(r, "startRadioButton", "buttonRenderer", "navigationEndpoint")),
        };
    }

    private static readonly string[] AlbumPrefixes = ["앨범", "싱글", "EP", "Album", "Single"];

    private static CollectionHeader CollectionHeaderFrom(JsonElement r)
    {
        PlayTarget? play = null;
        PlayTarget? shuffle = null;
        foreach (var button in Items(Dig(r, "buttons")))
        {
            if (PlayTargetFrom(Dig(button, "musicPlayButtonRenderer", "playNavigationEndpoint")) is { } target)
            {
                play ??= target;
            }
            foreach (var item in Items(Dig(button, "menuRenderer", "items")))
            {
                var renderer = Dig(item, "menuNavigationItemRenderer");
                if (Str(Dig(renderer, "icon", "iconType")) == "MUSIC_SHUFFLE")
                {
                    shuffle ??= PlayTargetFrom(Dig(renderer, "navigationEndpoint"));
                }
            }
        }
        // 예전 형식은 메뉴 안에 재생/셔플이 있다
        foreach (var item in Items(Dig(r, "menu", "menuRenderer", "items")))
        {
            var renderer = Dig(item, "menuNavigationItemRenderer");
            var target = PlayTargetFrom(Dig(renderer, "navigationEndpoint"));
            switch (Str(Dig(renderer, "icon", "iconType")))
            {
                case "MUSIC_SHUFFLE": shuffle ??= target; break;
                case "PLAY_ARROW": play ??= target; break;
            }
        }
        var subtitle = JoinRuns(Dig(r, "subtitle", "runs"));
        var ownerRun = Dig(r, "straplineTextOne", "runs", 0);
        var thumbnail = BestThumbnail(Dig(r, "thumbnail", "musicThumbnailRenderer", "thumbnail", "thumbnails"))
            ?? BestThumbnail(Dig(r, "thumbnail", "croppedSquareThumbnailRenderer", "thumbnail", "thumbnails"));
        var description = SwiftText.NonEmpty(JoinRuns(Dig(r, "description", "musicDescriptionShelfRenderer", "description", "runs")))
            ?? SwiftText.NonEmpty(JoinRuns(Dig(r, "description", "runs")));
        return new CollectionHeader
        {
            Title = JoinRuns(Dig(r, "title", "runs")),
            Subtitle = subtitle,
            Stats = SwiftText.NonEmpty(JoinRuns(Dig(r, "secondSubtitle", "runs"))),
            Owner = SwiftText.NonEmpty(JoinRuns(Dig(r, "straplineTextOne", "runs"))),
            OwnerEndpoint = InApp(BrowseEndpointFrom(Dig(ownerRun, "navigationEndpoint", "browseEndpoint"))),
            OwnerThumbnailUrl = Resized(BestThumbnail(Dig(r, "straplineThumbnail", "musicThumbnailRenderer", "thumbnail", "thumbnails")), 96),
            Description = description,
            ThumbnailUrl = Resized(thumbnail, 600),
            Play = play,
            Shuffle = shuffle,
            IsAlbum = AlbumPrefixes.Any(prefix => subtitle.StartsWith(prefix, StringComparison.Ordinal)),
        };
    }

    private static string? PageTitle(JsonElement root)
    {
        if (Obj(Dig(root, "header")) is not { } header || FirstValue(header) is not { } renderer) return null;
        return SwiftText.NonEmpty(JoinRuns(Dig(renderer, "title", "runs")));
    }

    private static List<MoodChip> Chips(JsonElement? raw)
    {
        var chips = new List<MoodChip>();
        foreach (var chip in Items(raw))
        {
            if (Dig(chip, "chipCloudChipRenderer") is not { } r || Str(Dig(r, "text", "runs", 0, "text")) is not { } title) continue;
            BrowseEndpoint endpoint;
            if (BrowseEndpointFrom(Dig(r, "navigationEndpoint", "browseEndpoint")) is { } browse)
            {
                endpoint = browse;
            }
            else if (Str(Dig(r, "navigationEndpoint", "searchEndpoint", "query")) is { } query)
            {
                endpoint = BrowseEndpoint.Search(query, Str(Dig(r, "navigationEndpoint", "searchEndpoint", "params")));
            }
            else
            {
                continue;
            }
            chips.Add(new MoodChip(title, endpoint, Bool(Dig(r, "isSelected")) ?? false));
        }
        return chips;
    }

    // MARK: - Shelves

    private static HomeShelf? Shelf(JsonElement row)
    {
        if (FirstProperty(row) is not { } first || first.Value.ValueKind != JsonValueKind.Object) return null;
        var renderer = first.Value;

        switch (first.Name)
        {
            case "musicDescriptionShelfRenderer" or "musicTastebuilderShelfRenderer" or "musicResponsiveHeaderRenderer"
                or "musicEditablePlaylistDetailHeaderRenderer" or "musicDetailHeaderRenderer":
                return null;

            case "musicPlaylistShelfRenderer":
            {
                var playlistId = Str(Dig(renderer, "playlistId"));
                var items = ItemsFrom(Dig(renderer, "contents")).Select(i => WithPlaylist(i, playlistId)).ToList();
                return items.Count == 0 ? null : new HomeShelf("", items, layout: ShelfLayout.Tracks);
            }

            case "musicCardShelfRenderer":
                return TopResult(renderer);

            case "gridRenderer":
            {
                var items = ItemsFrom(Dig(renderer, "items"));
                if (items.Count == 0) return null;
                var title = JoinRuns(Dig(renderer, "header", "gridHeaderRenderer", "title", "runs"));
                return new HomeShelf(title, items, layout: ShelfLayout.Grid);
            }

            case "musicShelfRenderer":
            {
                var items = ItemsFrom(Dig(renderer, "contents"));
                if (items.Count == 0) return null;
                return new HomeShelf(
                    JoinRuns(Dig(renderer, "title", "runs")),
                    items,
                    layout: ShelfLayout.List,
                    more: BrowseEndpointFrom(Dig(renderer, "bottomEndpoint", "browseEndpoint")));
            }

            default:
            {
                // musicCarouselShelfRenderer, musicImmersiveCarouselShelfRenderer …
                var items = ItemsFrom(Dig(renderer, "contents"));
                if (items.Count == 0) return null;
                var header = Obj(Dig(renderer, "header")) is { } headerObject ? FirstValue(headerObject) : null;
                var title = JoinRuns(Dig(header, "title", "runs"));
                var strapline = JoinRuns(Dig(header, "strapline", "runs"));
                var layout = IntValue(Dig(renderer, "numItemsPerColumn")) is { } rows && rows > 1
                    ? ShelfLayout.RowCarousel((int)rows)
                    : ShelfLayout.Carousel;
                return new HomeShelf(
                    title.Length == 0 ? strapline : title,
                    items,
                    strapline: title.Length == 0 || strapline.Length == 0 ? null : strapline,
                    headerThumbnailUrl: Resized(BestThumbnail(Dig(header, "thumbnail", "musicThumbnailRenderer", "thumbnail", "thumbnails")), 160),
                    layout: layout,
                    more: BrowseEndpointFrom(Dig(header, "moreContentButton", "buttonRenderer", "navigationEndpoint", "browseEndpoint")));
            }
        }
    }

    /// <summary>검색 "상위 검색결과" 카드 (ytmusicapi parse_top_result)</summary>
    private static HomeShelf? TopResult(JsonElement r)
    {
        if (Str(Dig(r, "title", "runs", 0, "text")) is not { } title) return null;
        var onTap = Dig(r, "onTap", "watchEndpoint");
        var titleBrowse = Dig(r, "title", "runs", 0, "navigationEndpoint", "browseEndpoint");
        var videoId = Str(Dig(onTap, "videoId"));

        MediaKind kind;
        if (Str(Dig(titleBrowse, "browseEndpointContextSupportedConfigs", "browseEndpointContextMusicConfig", "pageType")) is { } pageType)
        {
            kind = KindFromPageType(pageType);
        }
        else if (videoId != null)
        {
            kind = KindFromVideoType(Str(Dig(onTap, "watchEndpointMusicSupportedConfigs", "watchEndpointMusicConfig", "musicVideoType")));
        }
        else
        {
            kind = MediaKind.Other;
        }

        PlayTarget? play;
        if (videoId != null)
        {
            play = new PlayTarget(videoId, Str(Dig(onTap, "playlistId")));
        }
        else
        {
            play = PlayTargetFrom(Dig(r, "buttons", 0, "buttonRenderer", "command"))
                ?? PlayTargetFrom(Dig(r, "thumbnailOverlay", "musicItemThumbnailOverlayRenderer", "content",
                                      "musicPlayButtonRenderer", "playNavigationEndpoint"));
        }

        var top = new MediaItem(
            title,
            JoinRuns(Dig(r, "subtitle", "runs")),
            Resized(BestThumbnail(Dig(r, "thumbnail", "musicThumbnailRenderer", "thumbnail", "thumbnails")), 320),
            kind,
            shape: kind == MediaKind.Artist ? ThumbnailShape.Circle : ThumbnailShape.Square,
            videoId: videoId,
            browseId: Str(Dig(titleBrowse, "browseId")),
            endpoint: videoId == null ? InApp(BrowseEndpointFrom(titleBrowse)) : null,
            play: kind == MediaKind.Artist ? null : play);
        var rest = ItemsFrom(Dig(r, "contents"));
        var header = JoinRuns(Dig(r, "header", "musicCardShelfHeaderBasicRenderer", "title", "runs"));
        return new HomeShelf(header.Length == 0 ? "상위 검색결과" : header, [top, .. rest], layout: ShelfLayout.TopResult);
    }

    // MARK: - Items

    /// <summary>`(raw as? [Any] ?? []).compactMap(item(from:))`</summary>
    private static List<MediaItem> ItemsFrom(JsonElement? raw) => Items(raw).Select(e => Item(e)).OfType<MediaItem>().ToList();

    /// <summary>열 수 있는 항목만 (페이지나 웹 주소가 있는 것)</summary>
    internal static MediaItem? Item(JsonElement raw)
    {
        var item = AnyItem(raw);
        return item != null && (item.Endpoint != null || item.HasWebUrl) ? item : null;
    }

    private static MediaItem? AnyItem(JsonElement raw)
    {
        if (Obj(Dig(raw, "musicTwoRowItemRenderer")) is { } twoRow) return TwoRowItem(twoRow);
        if (Obj(Dig(raw, "musicResponsiveListItemRenderer")) is { } list) return ListItem(list);
        if (Obj(Dig(raw, "musicMultiRowListItemRenderer")) is { } multiRow) return MultiRowItem(multiRow);
        if (Obj(Dig(raw, "musicNavigationButtonRenderer")) is { } button) return NavigationButton(button);
        return null;
    }

    /// <summary>앨범·재생목록·아티스트·믹스 카드 (썸네일 + 두 줄 텍스트)</summary>
    private static MediaItem? TwoRowItem(JsonElement r)
    {
        if (Str(Dig(r, "title", "runs", 0, "text")) is not { } title) return null;
        var nav = Dig(r, "navigationEndpoint") ?? Dig(r, "title", "runs", 0, "navigationEndpoint");
        var videoId = Str(Dig(nav, "watchEndpoint", "videoId"));
        var playlistId = Str(Dig(nav, "watchEndpoint", "playlistId"))
            ?? Str(Dig(nav, "watchPlaylistEndpoint", "playlistId"));
        var browse = BrowseEndpointFrom(Dig(nav, "browseEndpoint"));

        MediaKind kind;
        if (Str(Dig(nav, "browseEndpoint", "browseEndpointContextSupportedConfigs", "browseEndpointContextMusicConfig", "pageType")) is { } pageType)
        {
            kind = KindFromPageType(pageType);
        }
        else if (videoId != null)
        {
            kind = KindFromVideoType(Str(Dig(nav, "watchEndpoint", "watchEndpointMusicSupportedConfigs", "watchEndpointMusicConfig", "musicVideoType")));
        }
        else if (playlistId != null)
        {
            kind = MediaKind.Playlist;
        }
        else
        {
            kind = MediaKind.Other;
        }

        ThumbnailShape shape;
        if (kind == MediaKind.Artist) shape = ThumbnailShape.Circle;
        else if (Str(Dig(r, "aspectRatio"))?.Contains("16_9", StringComparison.Ordinal) == true) shape = ThumbnailShape.Wide;
        else shape = ThumbnailShape.Square;

        // 재생 대상: 곡·믹스는 nav 그대로, 앨범·재생목록은 썸네일 위 재생 버튼이 들고 있는 것을 쓴다.
        var overlayPlay = PlayTargetFrom(Dig(r, "thumbnailOverlay", "musicItemThumbnailOverlayRenderer", "content",
                                             "musicPlayButtonRenderer", "playNavigationEndpoint"));
        PlayTarget? play = null;
        if (videoId != null || playlistId != null)
        {
            play = new PlayTarget(videoId, playlistId, Str(Dig(nav, "watchPlaylistEndpoint", "params")));
        }
        else if (overlayPlay != null)
        {
            play = overlayPlay;
        }
        else if (browse?.BrowseId is { } id && id.StartsWith("VL", StringComparison.Ordinal))
        {
            play = new PlayTarget(PlaylistId: id[2..]);
        }

        return new MediaItem(
            title,
            JoinRuns(Dig(r, "subtitle", "runs")),
            BestThumbnail(Dig(r, "thumbnailRenderer", "musicThumbnailRenderer", "thumbnail", "thumbnails")),
            kind, shape, videoId, browse?.BrowseId, playlistId,
            endpoint: InApp(browse),
            play: kind == MediaKind.Artist ? null : play);
    }

    /// <summary>곡 한 줄 (flexColumns 여러 칸)</summary>
    private static MediaItem? ListItem(JsonElement r)
    {
        var columns = Arr(Dig(r, "flexColumns"));
        var columnCount = columns?.GetArrayLength() ?? 0;
        string ColumnText(int i) => JoinRuns(Dig(columns, i, "musicResponsiveListItemFlexColumnRenderer", "text", "runs"));

        var title = ColumnText(0);
        if (title.Length == 0) return null;
        var subtitle = string.Join(" • ", Enumerable.Range(1, Math.Max(columnCount, 1) - 1).Select(ColumnText).Where(t => t.Length != 0));

        var playEndpoint = Dig(r, "overlay", "musicItemThumbnailOverlayRenderer", "content",
                               "musicPlayButtonRenderer", "playNavigationEndpoint");
        var videoId = Str(Dig(columns, 0, "musicResponsiveListItemFlexColumnRenderer", "text", "runs", 0,
                              "navigationEndpoint", "watchEndpoint", "videoId"))
            ?? Str(Dig(playEndpoint, "watchEndpoint", "videoId"))
            ?? Str(Dig(r, "playlistItemData", "videoId"));
        var browse = BrowseEndpointFrom(Dig(r, "navigationEndpoint", "browseEndpoint"));
        var duration = JoinRuns(Dig(r, "fixedColumns", 0, "musicResponsiveListItemFixedColumnRenderer", "text", "runs"));

        MediaKind kind;
        if (videoId != null)
        {
            kind = KindFromVideoType(Str(Dig(playEndpoint, "watchEndpoint", "watchEndpointMusicSupportedConfigs",
                                             "watchEndpointMusicConfig", "musicVideoType")));
        }
        else if (Str(Dig(r, "navigationEndpoint", "browseEndpoint", "browseEndpointContextSupportedConfigs",
                         "browseEndpointContextMusicConfig", "pageType")) is { } pageType)
        {
            kind = KindFromPageType(pageType);
        }
        else
        {
            kind = MediaKind.Other;
        }

        var play = videoId != null
            ? new PlayTarget(videoId, Str(Dig(playEndpoint, "watchEndpoint", "playlistId")))
            : PlayTargetFrom(playEndpoint);

        return new MediaItem(
            title, subtitle,
            BestThumbnail(Dig(r, "thumbnail", "musicThumbnailRenderer", "thumbnail", "thumbnails")),
            kind,
            shape: kind == MediaKind.Artist ? ThumbnailShape.Circle : ThumbnailShape.Square,
            videoId: videoId,
            browseId: browse?.BrowseId,
            endpoint: videoId == null ? InApp(browse) : null,
            play: kind == MediaKind.Artist ? null : play,
            byline: SwiftText.NonEmpty(ColumnText(1)),
            album: columnCount > 2 ? SwiftText.NonEmpty(ColumnText(2)) : null,
            duration: SwiftText.NonEmpty(duration));
    }

    /// <summary>팟캐스트 에피소드</summary>
    private static MediaItem? MultiRowItem(JsonElement r)
    {
        if (Str(Dig(r, "title", "runs", 0, "text")) is not { } title) return null;
        var videoId = Str(Dig(r, "onTap", "watchEndpoint", "videoId"));
        return new MediaItem(
            title,
            JoinRuns(Dig(r, "subtitle", "runs")),
            BestThumbnail(Dig(r, "thumbnail", "musicThumbnailRenderer", "thumbnail", "thumbnails")),
            MediaKind.Episode,
            videoId: videoId,
            browseId: Str(Dig(r, "title", "runs", 0, "navigationEndpoint", "browseEndpoint", "browseId")),
            play: videoId != null ? new PlayTarget(videoId) : null);
    }

    /// <summary>둘러보기의 "새 앨범", "차트", "분위기 및 장르" 버튼과 장르 버튼 (왼쪽 색 띠)</summary>
    private static MediaItem? NavigationButton(JsonElement r)
    {
        var title = JoinRuns(Dig(r, "buttonText", "runs"));
        if (title.Length == 0 || BrowseEndpointFrom(Dig(r, "clickCommand", "browseEndpoint")) is not { } endpoint) return null;
        return new MediaItem(
            title, "", null, MediaKind.Navigation,
            browseId: endpoint.BrowseId,
            endpoint: endpoint,
            stripeColor: IntValue(Dig(r, "solid", "leftStripeColor")) is { } color ? unchecked((uint)color) : null,
            iconType: Str(Dig(r, "iconStyle", "icon", "iconType")));
    }

    // MARK: - Helpers

    /// <summary>watchEndpoint{videoId, playlistId, params} 또는 watchPlaylistEndpoint{playlistId, params}</summary>
    private static PlayTarget? PlayTargetFrom(JsonElement? raw)
    {
        if (Dig(raw, "watchEndpoint") is { } watch)
        {
            var videoId = Str(Dig(watch, "videoId"));
            var playlistId = Str(Dig(watch, "playlistId"));
            if (videoId == null && playlistId == null) return null;
            return new PlayTarget(videoId, playlistId, Str(Dig(watch, "params")));
        }
        if (Str(Dig(raw, "watchPlaylistEndpoint", "playlistId")) is { } list)
        {
            return new PlayTarget(null, list, Str(Dig(raw, "watchPlaylistEndpoint", "params")));
        }
        return null;
    }

    private static BrowseEndpoint? BrowseEndpointFrom(JsonElement? raw) =>
        Str(Dig(raw, "browseId")) is { } browseId ? new BrowseEndpoint(browseId, Str(Dig(raw, "params"))) : null;

    private static BrowseEndpoint? InApp(BrowseEndpoint? endpoint) => endpoint is { IsInAppPage: true } ? endpoint : null;

    private static MediaKind KindFromPageType(string pageType) => pageType switch
    {
        "MUSIC_PAGE_TYPE_ALBUM" or "MUSIC_PAGE_TYPE_AUDIOBOOK" => MediaKind.Album,
        "MUSIC_PAGE_TYPE_ARTIST" or "MUSIC_PAGE_TYPE_USER_CHANNEL" => MediaKind.Artist,
        "MUSIC_PAGE_TYPE_PLAYLIST" => MediaKind.Playlist,
        "MUSIC_PAGE_TYPE_PODCAST_SHOW_DETAIL_PAGE" => MediaKind.Podcast,
        "MUSIC_PAGE_TYPE_NON_MUSIC_AUDIO_TRACK_PAGE" => MediaKind.Episode,
        _ => MediaKind.Other,
    };

    private static MediaKind KindFromVideoType(string? videoType) => videoType switch
    {
        "MUSIC_VIDEO_TYPE_OMV" or "MUSIC_VIDEO_TYPE_UGC" or "MUSIC_VIDEO_TYPE_OFFICIAL_SOURCE_MUSIC" => MediaKind.Video,
        "MUSIC_VIDEO_TYPE_PODCAST_EPISODE" => MediaKind.Episode,
        _ => MediaKind.Song,
    };
}
