import Foundation

/// `browse` 응답(홈·둘러보기·보관함·기록 등)을 화면 모델로 바꾼다.
/// 경로는 ytmusicapi의 navigation.py / parsers/browsing.py / continuations.py와
/// 실제 응답(2026-12)을 보고 맞췄다.
public enum BrowseParser {
    public static func parse(_ data: Data) throws -> BrowsePage {
        let root = try JSONSerialization.jsonObject(with: data)

        // 첫 페이지: contents.singleColumnBrowseResultsRenderer.tabs[0].tabRenderer.content.sectionListRenderer
        // 앨범·재생목록(2024~): contents.twoColumnBrowseResultsRenderer — 머리는 tabs[0], 곡 표는 secondaryContents
        // 이어받기(구형): continuationContents.sectionListContinuation
        let twoColumn = dig(root, "contents", "twoColumnBrowseResultsRenderer")
        let headerSection = dig(twoColumn, "tabs", 0, "tabRenderer", "content", "sectionListRenderer")
        let section = dig(root, "contents", "singleColumnBrowseResultsRenderer", "tabs", 0,
                          "tabRenderer", "content", "sectionListRenderer")
            ?? dig(root, "contents", "tabbedSearchResultsRenderer", "tabs", 0,
                   "tabRenderer", "content", "sectionListRenderer")
            ?? dig(twoColumn, "secondaryContents", "sectionListRenderer")
            ?? dig(root, "continuationContents", "sectionListContinuation")

        var rows = (dig(headerSection, "contents") as? [Any] ?? []) + (dig(section, "contents") as? [Any] ?? [])

        var page = BrowsePage()
        page.title = pageTitle(root)
        page.header = pageHeader(root, headerRows: dig(headerSection, "contents") as? [Any] ?? rows)
        if page.title == nil, let header = page.header {
            switch header {
            case let .artist(artist): page.title = artist.name
            case let .collection(collection): page.title = collection.title
            }
        }
        page.chips = chips(dig(section, "header", "chipCloudRenderer", "chips"))
        page.backgroundURL = bestThumbnail(dig(root, "background", "musicThumbnailRenderer", "thumbnail", "thumbnails"))
        if let token = dig(section, "continuations", 0, "nextContinuationData", "continuation") as? String {
            page.continuation = .legacy(token)
        }

        // 이어받기(신형): onResponseReceivedActions[0].appendContinuationItemsAction.continuationItems
        // 이어받기(구형 곡 표): continuationContents.musicPlaylistShelfContinuation / musicShelfContinuation
        let shelfContinuation = dig(root, "continuationContents", "musicPlaylistShelfContinuation")
            ?? dig(root, "continuationContents", "musicShelfContinuation")
        if section == nil {
            let items = dig(root, "onResponseReceivedActions", 0, "appendContinuationItemsAction", "continuationItems") as? [Any]
                ?? dig(shelfContinuation, "contents") as? [Any]
            if let items {
                // 곡만 이어 온 응답이면 마지막 목록에 덧붙인다 (선반이 섞여 오면 아래 일반 경로로)
                let elements = items.compactMap { $0 as? [String: Any] }
                if elements.allSatisfy({ isItemRenderer($0) || $0["continuationItemRenderer"] != nil }) {
                    page.appendedItems = elements.filter(isItemRenderer).compactMap(item(from:))
                    page.continuation = elements.lazy.compactMap(continuationToken).first
                        ?? (dig(shelfContinuation, "continuations", 0, "nextContinuationData", "continuation") as? String).map { .legacy($0) }
                    return page
                }
                rows = items
            }
        }

        // 검색 결과(2026~)처럼 곡 하나씩 감싼 묶음이 이어지면 한 목록으로 모은다.
        var looseItems: [MediaItem] = []
        func flushLooseItems() {
            guard !looseItems.isEmpty else { return }
            page.shelves.append(HomeShelf(title: "검색 결과", layout: .list, items: looseItems))
            looseItems = []
        }

        for case let row as [String: Any] in rows {
            if let token = dig(row, "continuationItemRenderer", "continuationEndpoint",
                               "continuationCommand", "token") as? String {
                page.continuation = page.continuation ?? .command(token)
                continue
            }
            // itemSectionRenderer는 안내 문구나 격자/목록 하나, 또는 항목 하나를 감싼 껍데기다.
            let inner = (dig(row, "itemSectionRenderer", "contents") as? [Any])?.compactMap { $0 as? [String: Any] } ?? [row]
            for element in inner {
                let text = joinRuns(dig(element, "messageRenderer", "text", "runs"))
                if !text.isEmpty {
                    page.message = text
                } else if isItemRenderer(element) {
                    if let item = item(from: element) { looseItems.append(item) }
                } else if let shelf = shelf(from: element) {
                    flushLooseItems()
                    page.shelves.append(shelf)
                    // 긴 곡 표는 끝에 다음 100곡 토큰을 달고 온다
                    if let renderer = element.values.first,
                       let token = (dig(renderer, "contents") as? [Any])?.lazy.compactMap({ continuationToken($0) }).first
                        ?? (dig(renderer, "continuations", 0, "nextContinuationData", "continuation") as? String).map({ .legacy($0) }) {
                        page.continuation = token
                    }
                }
            }
        }
        flushLooseItems()
        if case var .collection(header)? = page.header {
            page = Self.markTracks(page, playlistId: header.playlistId)
            // 곡에 썸네일이 하나도 없으면 앨범 (번호만 보여 준다)
            if let tracks = page.shelves.first(where: { $0.layout == .tracks }), tracks.items.allSatisfy({ $0.thumbnailURL == nil }) {
                header.isAlbum = true
                page.header = .collection(header)
            }
        }
        return Self.pairTopResult(page)
    }

    /// 앨범·재생목록 페이지: 첫 곡 목록을 곡 표로 바꾸고, 곡마다 이 목록 안에서 이어 재생하도록 목록 id를 붙인다.
    private static func markTracks(_ page: BrowsePage, playlistId: String?) -> BrowsePage {
        var page = page
        guard let index = page.shelves.firstIndex(where: { $0.layout == .list || $0.layout == .tracks }) else { return page }
        page.shelves[index].layout = .tracks
        page.shelves[index].items = page.shelves[index].items.map { withPlaylist($0, playlistId) }
        return page
    }

    /// 곡 하나의 재생 대상에 목록 id를 채운다 (이미 있으면 그대로).
    public static func withPlaylist(_ item: MediaItem, _ playlistId: String?) -> MediaItem {
        guard let playlistId, let videoId = item.videoId, item.play?.playlistId == nil else { return item }
        var item = item
        item.play = PlayTarget(videoId: videoId, playlistId: playlistId)
        return item
    }

    private static func continuationToken(_ raw: Any) -> BrowseContinuation? {
        (dig(raw, "continuationItemRenderer", "continuationEndpoint", "continuationCommand", "token") as? String)
            .map { .command($0) }
    }

    private static func isItemRenderer(_ element: [String: Any]) -> Bool {
        element["musicResponsiveListItemRenderer"] != nil || element["musicTwoRowItemRenderer"] != nil
            || element["musicMultiRowListItemRenderer"] != nil
    }

    /// 상위 검색결과 카드에 곡이 안 딸려 오면, 바로 아래 목록의 첫 곡 4개를 카드 옆으로 옮긴다 (Spotify 배치).
    private static func pairTopResult(_ page: BrowsePage) -> BrowsePage {
        var page = page
        guard let topIndex = page.shelves.firstIndex(where: { $0.layout == .topResult }),
              page.shelves[topIndex].items.count == 1,
              topIndex + 1 < page.shelves.count, page.shelves[topIndex + 1].layout == .list
        else { return page }
        let topId = page.shelves[topIndex].items.first?.videoId
        let songs = page.shelves[topIndex + 1].items
            .filter { ($0.kind == .song || $0.kind == .video) && $0.videoId != topId }
            .prefix(4)
        guard !songs.isEmpty else { return page }
        let moved = Set(songs.map(\.id))
        page.shelves[topIndex].items += songs
        page.shelves[topIndex + 1].items.removeAll { moved.contains($0.id) }
        if page.shelves[topIndex + 1].items.isEmpty { page.shelves.remove(at: topIndex + 1) }
        return page
    }

    // MARK: - Page

    /// 아티스트(musicImmersiveHeaderRenderer / musicVisualHeaderRenderer),
    /// 앨범·재생목록(musicResponsiveHeaderRenderer, 내 재생목록은 musicEditablePlaylistDetailHeaderRenderer 안,
    /// 예전 형식은 musicDetailHeaderRenderer). 모르는 형식이면 nil — 페이지는 선반만으로 그린다.
    private static func pageHeader(_ root: Any, headerRows: [Any]) -> PageHeader? {
        if let r = dig(root, "header", "musicImmersiveHeaderRenderer") {
            return .artist(artistHeader(r, banner: bestThumbnail(dig(r, "thumbnail", "musicThumbnailRenderer", "thumbnail", "thumbnails")),
                                        avatar: nil))
        }
        if let r = dig(root, "header", "musicVisualHeaderRenderer") {
            return .artist(artistHeader(
                r,
                banner: bestThumbnail(dig(r, "thumbnail", "musicThumbnailRenderer", "thumbnail", "thumbnails")),
                avatar: resized(bestThumbnail(dig(r, "foregroundThumbnail", "musicThumbnailRenderer", "thumbnail", "thumbnails")), to: 320)
            ))
        }
        if let r = dig(root, "header", "musicDetailHeaderRenderer") {
            return .collection(collectionHeader(r, browseId: nil))
        }
        for row in headerRows {
            if let r = dig(row, "musicResponsiveHeaderRenderer")
                ?? dig(row, "musicEditablePlaylistDetailHeaderRenderer", "header", "musicResponsiveHeaderRenderer")
                ?? dig(row, "musicEditablePlaylistDetailHeaderRenderer", "header", "musicDetailHeaderRenderer") {
                return .collection(collectionHeader(r, browseId: nil))
            }
        }
        return nil
    }

    private static func artistHeader(_ r: Any, banner: URL?, avatar: URL?) -> ArtistHeader {
        let subscribe = dig(r, "subscriptionButton", "subscribeButtonRenderer")
        let longCount = joinRuns(dig(subscribe, "longSubscriberCountText", "runs"))
        let shortCount = joinRuns(dig(subscribe, "subscriberCountText", "runs"))
        return ArtistHeader(
            name: joinRuns(dig(r, "title", "runs")),
            bannerURL: banner,
            avatarURL: avatar,
            subscribers: longCount.nonEmpty ?? shortCount.nonEmpty.map { "구독자 \($0)명" },
            monthlyListeners: joinRuns(dig(r, "monthlyListenerCount", "runs")).nonEmpty,
            description: joinRuns(dig(r, "description", "runs")).nonEmpty,
            shuffle: playTarget(dig(r, "playButton", "buttonRenderer", "navigationEndpoint")),
            radio: playTarget(dig(r, "startRadioButton", "buttonRenderer", "navigationEndpoint"))
        )
    }

    private static func collectionHeader(_ r: Any, browseId: String?) -> CollectionHeader {
        let buttons = dig(r, "buttons") as? [Any] ?? []
        var play: PlayTarget?
        var shuffle: PlayTarget?
        for button in buttons {
            if let target = playTarget(dig(button, "musicPlayButtonRenderer", "playNavigationEndpoint")) {
                play = play ?? target
            }
            for item in dig(button, "menuRenderer", "items") as? [Any] ?? [] {
                let renderer = dig(item, "menuNavigationItemRenderer")
                if dig(renderer, "icon", "iconType") as? String == "MUSIC_SHUFFLE" {
                    shuffle = shuffle ?? playTarget(dig(renderer, "navigationEndpoint"))
                }
            }
        }
        // 예전 형식은 메뉴 안에 재생/셔플이 있다
        for item in dig(r, "menu", "menuRenderer", "items") as? [Any] ?? [] {
            let renderer = dig(item, "menuNavigationItemRenderer")
            let target = playTarget(dig(renderer, "navigationEndpoint"))
            switch dig(renderer, "icon", "iconType") as? String {
            case "MUSIC_SHUFFLE": shuffle = shuffle ?? target
            case "PLAY_ARROW": play = play ?? target
            default: break
            }
        }
        let subtitle = joinRuns(dig(r, "subtitle", "runs"))
        let ownerRun = dig(r, "straplineTextOne", "runs", 0)
        let thumbnail = bestThumbnail(dig(r, "thumbnail", "musicThumbnailRenderer", "thumbnail", "thumbnails"))
            ?? bestThumbnail(dig(r, "thumbnail", "croppedSquareThumbnailRenderer", "thumbnail", "thumbnails"))
        let description = joinRuns(dig(r, "description", "musicDescriptionShelfRenderer", "description", "runs")).nonEmpty
            ?? joinRuns(dig(r, "description", "runs")).nonEmpty
        let isAlbum = ["앨범", "싱글", "EP", "Album", "Single"].contains { subtitle.hasPrefix($0) }
        return CollectionHeader(
            title: joinRuns(dig(r, "title", "runs")),
            subtitle: subtitle,
            stats: joinRuns(dig(r, "secondSubtitle", "runs")).nonEmpty,
            owner: joinRuns(dig(r, "straplineTextOne", "runs")).nonEmpty,
            ownerEndpoint: browseEndpoint(dig(ownerRun, "navigationEndpoint", "browseEndpoint")).flatMap { $0.isInAppPage ? $0 : nil },
            ownerThumbnailURL: resized(bestThumbnail(dig(r, "straplineThumbnail", "musicThumbnailRenderer", "thumbnail", "thumbnails")), to: 96),
            description: description,
            thumbnailURL: resized(thumbnail, to: 600),
            play: play,
            shuffle: shuffle,
            isAlbum: isAlbum
        )
    }

    private static func pageTitle(_ root: Any) -> String? {
        guard let header = dig(root, "header") as? [String: Any], let renderer = header.values.first else { return nil }
        let text = joinRuns(dig(renderer, "title", "runs"))
        return text.isEmpty ? nil : text
    }

    private static func chips(_ raw: Any?) -> [MoodChip] {
        guard let list = raw as? [Any] else { return [] }
        return list.compactMap { chip in
            guard let r = dig(chip, "chipCloudChipRenderer"),
                  let title = dig(r, "text", "runs", 0, "text") as? String
            else { return nil }
            let endpoint: BrowseEndpoint
            if let browse = browseEndpoint(dig(r, "navigationEndpoint", "browseEndpoint")) {
                endpoint = browse
            } else if let query = dig(r, "navigationEndpoint", "searchEndpoint", "query") as? String {
                endpoint = .search(query, params: dig(r, "navigationEndpoint", "searchEndpoint", "params") as? String)
            } else {
                return nil
            }
            return MoodChip(title: title, endpoint: endpoint, isSelected: dig(r, "isSelected") as? Bool ?? false)
        }
    }

    // MARK: - Shelves

    private static func shelf(from row: [String: Any]) -> HomeShelf? {
        guard let (kind, value) = row.first, let renderer = value as? [String: Any] else { return nil }

        switch kind {
        case "musicDescriptionShelfRenderer", "musicTastebuilderShelfRenderer", "musicResponsiveHeaderRenderer",
             "musicEditablePlaylistDetailHeaderRenderer", "musicDetailHeaderRenderer":
            return nil

        case "musicPlaylistShelfRenderer":
            let playlistId = renderer["playlistId"] as? String
            let items = (renderer["contents"] as? [Any] ?? []).compactMap(item(from:)).map { withPlaylist($0, playlistId) }
            guard !items.isEmpty else { return nil }
            return HomeShelf(title: "", layout: .tracks, items: items)

        case "musicCardShelfRenderer":
            return topResult(renderer)

        case "gridRenderer":
            let items = (renderer["items"] as? [Any] ?? []).compactMap(item(from:))
            guard !items.isEmpty else { return nil }
            let title = joinRuns(dig(renderer, "header", "gridHeaderRenderer", "title", "runs"))
            return HomeShelf(title: title, layout: .grid, items: items)

        case "musicShelfRenderer":
            let items = (renderer["contents"] as? [Any] ?? []).compactMap(item(from:))
            guard !items.isEmpty else { return nil }
            return HomeShelf(
                title: joinRuns(dig(renderer, "title", "runs")),
                layout: .list,
                items: items,
                more: browseEndpoint(dig(renderer, "bottomEndpoint", "browseEndpoint"))
            )

        default:
            // musicCarouselShelfRenderer, musicImmersiveCarouselShelfRenderer …
            let items = (renderer["contents"] as? [Any] ?? []).compactMap(item(from:))
            guard !items.isEmpty else { return nil }
            let header = (renderer["header"] as? [String: Any])?.values.first
            let title = joinRuns(dig(header, "title", "runs"))
            let strapline = joinRuns(dig(header, "strapline", "runs"))

            let layout: ShelfLayout
            if let rows = intValue(renderer["numItemsPerColumn"]), rows > 1 {
                layout = .rowCarousel(rows: rows)
            } else {
                layout = .carousel
            }
            return HomeShelf(
                title: title.isEmpty ? strapline : title,
                strapline: title.isEmpty || strapline.isEmpty ? nil : strapline,
                headerThumbnailURL: resized(bestThumbnail(dig(header, "thumbnail", "musicThumbnailRenderer",
                                                              "thumbnail", "thumbnails")), to: 160),
                layout: layout,
                items: items,
                more: browseEndpoint(dig(header, "moreContentButton", "buttonRenderer",
                                         "navigationEndpoint", "browseEndpoint"))
            )
        }
    }

    /// 검색 "상위 검색결과" 카드 (ytmusicapi parse_top_result)
    private static func topResult(_ r: [String: Any]) -> HomeShelf? {
        guard let title = dig(r, "title", "runs", 0, "text") as? String else { return nil }
        let onTap = dig(r, "onTap", "watchEndpoint")
        let titleBrowse = dig(r, "title", "runs", 0, "navigationEndpoint", "browseEndpoint")
        let videoId = dig(onTap, "videoId") as? String

        let kind: MediaKind
        if let pageType = dig(titleBrowse, "browseEndpointContextSupportedConfigs",
                              "browseEndpointContextMusicConfig", "pageType") as? String {
            kind = mediaKind(pageType: pageType)
        } else if videoId != nil {
            kind = mediaKind(videoType: dig(onTap, "watchEndpointMusicSupportedConfigs", "watchEndpointMusicConfig",
                                            "musicVideoType") as? String)
        } else {
            kind = .other
        }

        var play: PlayTarget?
        if let videoId {
            play = PlayTarget(videoId: videoId, playlistId: dig(onTap, "playlistId") as? String)
        } else {
            play = playTarget(dig(r, "buttons", 0, "buttonRenderer", "command"))
                ?? playTarget(dig(r, "thumbnailOverlay", "musicItemThumbnailOverlayRenderer", "content",
                                  "musicPlayButtonRenderer", "playNavigationEndpoint"))
        }

        let top = MediaItem(
            title: title,
            subtitle: joinRuns(dig(r, "subtitle", "runs")),
            thumbnailURL: resized(bestThumbnail(dig(r, "thumbnail", "musicThumbnailRenderer", "thumbnail", "thumbnails")), to: 320),
            kind: kind,
            shape: kind == .artist ? .circle : .square,
            videoId: videoId,
            browseId: dig(titleBrowse, "browseId") as? String,
            endpoint: videoId == nil ? browseEndpoint(titleBrowse).flatMap { $0.isInAppPage ? $0 : nil } : nil,
            play: kind == .artist ? nil : play
        )
        let rest = (r["contents"] as? [Any] ?? []).compactMap(item(from:))
        let header = joinRuns(dig(r, "header", "musicCardShelfHeaderBasicRenderer", "title", "runs"))
        return HomeShelf(title: header.isEmpty ? "상위 검색결과" : header, layout: .topResult, items: [top] + rest)
    }

    // MARK: - Items

    static func item(from raw: Any) -> MediaItem? {
        guard let item = anyItem(from: raw), item.endpoint != nil || item.webURL != nil else { return nil }
        return item
    }

    private static func anyItem(from raw: Any) -> MediaItem? {
        if let r = dig(raw, "musicTwoRowItemRenderer") as? [String: Any] { return twoRowItem(r) }
        if let r = dig(raw, "musicResponsiveListItemRenderer") as? [String: Any] { return listItem(r) }
        if let r = dig(raw, "musicMultiRowListItemRenderer") as? [String: Any] { return multiRowItem(r) }
        if let r = dig(raw, "musicNavigationButtonRenderer") as? [String: Any] { return navigationButton(r) }
        return nil
    }

    /// 앨범·재생목록·아티스트·믹스 카드 (썸네일 + 두 줄 텍스트)
    private static func twoRowItem(_ r: [String: Any]) -> MediaItem? {
        guard let title = dig(r, "title", "runs", 0, "text") as? String else { return nil }
        let nav = r["navigationEndpoint"] ?? dig(r, "title", "runs", 0, "navigationEndpoint")
        let videoId = dig(nav, "watchEndpoint", "videoId") as? String
        let playlistId = dig(nav, "watchEndpoint", "playlistId") as? String
            ?? dig(nav, "watchPlaylistEndpoint", "playlistId") as? String
        let browse = browseEndpoint(dig(nav, "browseEndpoint"))

        let kind: MediaKind
        if let pageType = dig(nav, "browseEndpoint", "browseEndpointContextSupportedConfigs",
                              "browseEndpointContextMusicConfig", "pageType") as? String {
            kind = mediaKind(pageType: pageType)
        } else if videoId != nil {
            kind = mediaKind(videoType: dig(nav, "watchEndpoint", "watchEndpointMusicSupportedConfigs",
                                            "watchEndpointMusicConfig", "musicVideoType") as? String)
        } else if playlistId != nil {
            kind = .playlist
        } else {
            kind = .other
        }

        let shape: ThumbnailShape
        if kind == .artist {
            shape = .circle
        } else if (r["aspectRatio"] as? String)?.contains("16_9") == true {
            shape = .wide
        } else {
            shape = .square
        }

        // 재생 대상: 곡·믹스는 nav 그대로, 앨범·재생목록은 썸네일 위 재생 버튼이 들고 있는 것을 쓴다.
        let overlayPlay = playTarget(dig(r, "thumbnailOverlay", "musicItemThumbnailOverlayRenderer", "content",
                                         "musicPlayButtonRenderer", "playNavigationEndpoint"))
        var play: PlayTarget?
        if videoId != nil || playlistId != nil {
            play = PlayTarget(videoId: videoId, playlistId: playlistId,
                              params: dig(nav, "watchPlaylistEndpoint", "params") as? String)
        } else if let overlayPlay {
            play = overlayPlay
        } else if let id = browse?.browseId, id.hasPrefix("VL") {
            play = PlayTarget(playlistId: String(id.dropFirst(2)))
        }

        return MediaItem(
            title: title,
            subtitle: joinRuns(dig(r, "subtitle", "runs")),
            thumbnailURL: bestThumbnail(dig(r, "thumbnailRenderer", "musicThumbnailRenderer", "thumbnail", "thumbnails")),
            kind: kind, shape: shape, videoId: videoId, browseId: browse?.browseId, playlistId: playlistId,
            endpoint: browse.flatMap { $0.isInAppPage ? $0 : nil },
            play: kind == .artist ? nil : play
        )
    }

    /// 곡 한 줄 (flexColumns 여러 칸)
    private static func listItem(_ r: [String: Any]) -> MediaItem? {
        let columns = r["flexColumns"] as? [Any] ?? []
        func columnText(_ i: Int) -> String {
            joinRuns(dig(columns, i, "musicResponsiveListItemFlexColumnRenderer", "text", "runs"))
        }
        let title = columnText(0)
        guard !title.isEmpty else { return nil }
        let subtitle = (1..<max(columns.count, 1)).map(columnText).filter { !$0.isEmpty }.joined(separator: " • ")

        let playEndpoint = dig(r, "overlay", "musicItemThumbnailOverlayRenderer", "content",
                               "musicPlayButtonRenderer", "playNavigationEndpoint")
        let videoId = dig(columns, 0, "musicResponsiveListItemFlexColumnRenderer", "text", "runs", 0,
                          "navigationEndpoint", "watchEndpoint", "videoId") as? String
            ?? dig(playEndpoint, "watchEndpoint", "videoId") as? String
            ?? dig(r, "playlistItemData", "videoId") as? String
        let browse = browseEndpoint(dig(r, "navigationEndpoint", "browseEndpoint"))
        let browseId = browse?.browseId
        let duration = joinRuns(dig(r, "fixedColumns", 0, "musicResponsiveListItemFixedColumnRenderer", "text", "runs"))

        let kind: MediaKind
        if videoId != nil {
            kind = mediaKind(videoType: dig(playEndpoint, "watchEndpoint", "watchEndpointMusicSupportedConfigs",
                                            "watchEndpointMusicConfig", "musicVideoType") as? String)
        } else if let pageType = dig(r, "navigationEndpoint", "browseEndpoint", "browseEndpointContextSupportedConfigs",
                                     "browseEndpointContextMusicConfig", "pageType") as? String {
            kind = mediaKind(pageType: pageType)
        } else {
            kind = .other
        }

        let play = videoId.map {
            PlayTarget(videoId: $0, playlistId: dig(playEndpoint, "watchEndpoint", "playlistId") as? String)
        } ?? playTarget(playEndpoint)

        return MediaItem(
            title: title, subtitle: subtitle,
            thumbnailURL: bestThumbnail(dig(r, "thumbnail", "musicThumbnailRenderer", "thumbnail", "thumbnails")),
            kind: kind, shape: kind == .artist ? .circle : .square, videoId: videoId, browseId: browseId,
            endpoint: videoId == nil ? browse.flatMap { $0.isInAppPage ? $0 : nil } : nil,
            play: kind == .artist ? nil : play,
            byline: columnText(1).nonEmpty,
            album: columns.count > 2 ? columnText(2).nonEmpty : nil,
            duration: duration.nonEmpty
        )
    }

    /// 팟캐스트 에피소드
    private static func multiRowItem(_ r: [String: Any]) -> MediaItem? {
        guard let title = dig(r, "title", "runs", 0, "text") as? String else { return nil }
        return MediaItem(
            title: title,
            subtitle: joinRuns(dig(r, "subtitle", "runs")),
            thumbnailURL: bestThumbnail(dig(r, "thumbnail", "musicThumbnailRenderer", "thumbnail", "thumbnails")),
            kind: .episode,
            videoId: dig(r, "onTap", "watchEndpoint", "videoId") as? String,
            browseId: dig(r, "title", "runs", 0, "navigationEndpoint", "browseEndpoint", "browseId") as? String,
            play: (dig(r, "onTap", "watchEndpoint", "videoId") as? String).map { PlayTarget(videoId: $0) }
        )
    }

    /// 둘러보기의 "새 앨범", "차트", "분위기 및 장르" 버튼과 장르 버튼 (왼쪽 색 띠)
    private static func navigationButton(_ r: [String: Any]) -> MediaItem? {
        let title = joinRuns(dig(r, "buttonText", "runs"))
        guard !title.isEmpty, let endpoint = browseEndpoint(dig(r, "clickCommand", "browseEndpoint")) else { return nil }
        return MediaItem(
            title: title, subtitle: "", thumbnailURL: nil, kind: .navigation,
            browseId: endpoint.browseId, endpoint: endpoint,
            stripeColor: intValue(dig(r, "solid", "leftStripeColor")).map { UInt32(truncatingIfNeeded: $0) },
            iconType: dig(r, "iconStyle", "icon", "iconType") as? String
        )
    }

    // MARK: - Helpers

    /// watchEndpoint{videoId, playlistId, params} 또는 watchPlaylistEndpoint{playlistId, params}
    private static func playTarget(_ raw: Any?) -> PlayTarget? {
        if let watch = dig(raw, "watchEndpoint") {
            let videoId = dig(watch, "videoId") as? String
            let playlistId = dig(watch, "playlistId") as? String
            guard videoId != nil || playlistId != nil else { return nil }
            return PlayTarget(videoId: videoId, playlistId: playlistId, params: dig(watch, "params") as? String)
        }
        if let playlistId = dig(raw, "watchPlaylistEndpoint", "playlistId") as? String {
            return PlayTarget(playlistId: playlistId, params: dig(raw, "watchPlaylistEndpoint", "params") as? String)
        }
        return nil
    }

    private static func browseEndpoint(_ raw: Any?) -> BrowseEndpoint? {
        guard let browseId = dig(raw, "browseId") as? String else { return nil }
        return BrowseEndpoint(browseId: browseId, params: dig(raw, "params") as? String)
    }

    private static func intValue(_ raw: Any?) -> Int? {
        if let number = raw as? NSNumber { return number.intValue }
        if let string = raw as? String { return Int(string) }
        return nil
    }

    private static func mediaKind(pageType: String) -> MediaKind {
        switch pageType {
        case "MUSIC_PAGE_TYPE_ALBUM", "MUSIC_PAGE_TYPE_AUDIOBOOK": .album
        case "MUSIC_PAGE_TYPE_ARTIST", "MUSIC_PAGE_TYPE_USER_CHANNEL": .artist
        case "MUSIC_PAGE_TYPE_PLAYLIST": .playlist
        case "MUSIC_PAGE_TYPE_PODCAST_SHOW_DETAIL_PAGE": .podcast
        case "MUSIC_PAGE_TYPE_NON_MUSIC_AUDIO_TRACK_PAGE": .episode
        default: .other
        }
    }

    private static func mediaKind(videoType: String?) -> MediaKind {
        switch videoType {
        case "MUSIC_VIDEO_TYPE_OMV", "MUSIC_VIDEO_TYPE_UGC", "MUSIC_VIDEO_TYPE_OFFICIAL_SOURCE_MUSIC": .video
        case "MUSIC_VIDEO_TYPE_PODCAST_EPISODE": .episode
        default: .song
        }
    }
}
