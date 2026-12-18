import Foundation

public enum MediaKind: String, Sendable {
    case song, video, album, playlist, artist, episode, podcast, navigation, other
}

/// `browse` 요청 하나를 가리키는 주소. 칩·"더보기"·둘러보기 버튼이 이걸 들고 있다.
public struct BrowseEndpoint: Hashable, Sendable {
    public var browseId: String
    public var params: String?
    /// 검색 페이지일 때의 검색어 (browseId는 `FEsearch`로 둔다)
    public var query: String?

    public init(browseId: String, params: String? = nil, query: String? = nil) {
        self.browseId = browseId
        self.params = params
        self.query = query
    }

    public static let searchID = "FEsearch"

    /// 검색 결과 페이지 (params는 노래·동영상 같은 필터)
    public static func search(_ query: String, params: String? = nil) -> BrowseEndpoint {
        BrowseEndpoint(browseId: searchID, params: params, query: query)
    }

    public var isSearch: Bool { browseId == Self.searchID }

    public static let home = BrowseEndpoint(browseId: "FEmusic_home")
    public static let explore = BrowseEndpoint(browseId: "FEmusic_explore")
    public static let library = BrowseEndpoint(browseId: "FEmusic_liked_playlists")
    public static let history = BrowseEndpoint(browseId: "FEmusic_history")

    /// 앱 안에서 그릴 수 있는 페이지인지: 둘러보기류(FE), 재생목록·믹스(VL), 앨범(MPRE),
    /// 아티스트·채널(UC), 아티스트의 전체 앨범 목록(MPAD). 팟캐스트 등은 웹으로 넘긴다.
    public var isInAppPage: Bool {
        ["FE", "VL", "MPRE", "UC", "MPAD"].contains { browseId.hasPrefix($0) }
    }

    /// 재생목록·믹스 페이지면 그 목록 id ("VL" 뗀 것)
    public var playlistId: String? {
        browseId.hasPrefix("VL") ? String(browseId.dropFirst(2)) : nil
    }
}

public enum ThumbnailShape: Sendable {
    case square, wide, circle
}

public struct MediaItem: Identifiable, Hashable, Sendable {
    public let id = UUID()
    public var title: String
    public var subtitle: String
    public var thumbnailURL: URL?
    public var kind: MediaKind
    public var shape: ThumbnailShape
    public var videoId: String?
    public var browseId: String?
    public var playlistId: String?
    /// 둘러보기의 "분위기 및 장르" 같은 버튼이 여는 페이지
    public var endpoint: BrowseEndpoint?
    /// 그 버튼의 왼쪽 색 띠 (0xAARRGGBB)
    public var stripeColor: UInt32?
    /// 색 대신 아이콘을 다는 버튼의 아이콘 종류 (예: "TRENDING_UP")
    public var iconType: String?
    /// 재생 버튼이 여는 대상 (곡·영상·믹스·앨범·재생목록). 아티스트처럼 없으면 nil.
    public var play: PlayTarget?
    /// 곡 목록 행의 칸들: 부른 사람 / 앨범 / 길이 (재생목록·앨범 페이지의 곡 표에 쓴다)
    public var byline: String?
    public var album: String?
    public var duration: String?

    public init(
        title: String, subtitle: String, thumbnailURL: URL?, kind: MediaKind, shape: ThumbnailShape = .square,
        videoId: String? = nil, browseId: String? = nil, playlistId: String? = nil,
        endpoint: BrowseEndpoint? = nil, stripeColor: UInt32? = nil, iconType: String? = nil, play: PlayTarget? = nil,
        byline: String? = nil, album: String? = nil, duration: String? = nil
    ) {
        self.title = title
        self.subtitle = subtitle
        self.thumbnailURL = thumbnailURL
        self.kind = kind
        self.shape = shape
        self.videoId = videoId
        self.browseId = browseId
        self.playlistId = playlistId
        self.endpoint = endpoint
        self.stripeColor = stripeColor
        self.iconType = iconType
        self.play = play
        self.byline = byline
        self.album = album
        self.duration = duration
    }

    /// 누르면 바로 재생하는 항목 (곡·영상·에피소드). 앨범·재생목록·아티스트는 페이지를 연다.
    public var playsOnClick: Bool {
        play != nil && (kind == .song || kind == .video || kind == .episode)
    }

    /// 재생은 아직 없으니, 누르면 music.youtube.com의 해당 페이지를 연다.
    public var webURL: URL? {
        var components = URLComponents(string: "https://music.youtube.com")!
        if let videoId {
            components.path = "/watch"
            components.queryItems = [URLQueryItem(name: "v", value: videoId)]
            if let playlistId { components.queryItems?.append(URLQueryItem(name: "list", value: playlistId)) }
        } else if let browseId {
            components.path = "/browse/\(browseId)"
        } else if let playlistId {
            components.path = "/watch"
            components.queryItems = [URLQueryItem(name: "list", value: playlistId)]
        } else {
            return nil
        }
        return components.url
    }
}

public enum ShelfLayout: Sendable, Equatable {
    /// 가로로 넘기는 카드 (앨범·믹스·아티스트)
    case carousel
    /// 가로로 넘기되 한 열에 N줄씩 쌓는 곡 목록 ("노래 믹스", "빠른 선곡")
    case rowCarousel(rows: Int)
    /// 세로 곡 목록 (기록)
    case list
    /// 줄바꿈 카드 격자 (보관함, "더보기" 페이지)
    case grid
    /// 검색 "상위 검색결과": 큰 카드 하나 + 옆에 곡 목록 (첫 항목이 큰 카드)
    case topResult
    /// 재생목록·앨범의 곡 표 (번호 · 제목/아티스트 · 앨범 · 길이). 앨범은 썸네일 없이 번호만.
    case tracks
}

public struct HomeShelf: Identifiable, Sendable {
    public let id = UUID()
    public var title: String
    /// 제목 위 작은 글씨 (예: 내 이름, "시즈널 플레이리스트")
    public var strapline: String?
    /// 제목 옆 동그란 사진 (예: 내 프로필)
    public var headerThumbnailURL: URL?
    public var layout: ShelfLayout
    public var items: [MediaItem]
    /// "더보기"가 여는 페이지
    public var more: BrowseEndpoint?

    public init(
        title: String, strapline: String? = nil, headerThumbnailURL: URL? = nil,
        layout: ShelfLayout = .carousel, items: [MediaItem], more: BrowseEndpoint? = nil
    ) {
        self.title = title
        self.strapline = strapline
        self.headerThumbnailURL = headerThumbnailURL
        self.layout = layout
        self.items = items
        self.more = more
    }
}

/// 홈 위쪽 무드 칩 ("에너지 충전", "운동" …)
public struct MoodChip: Identifiable, Hashable, Sendable {
    public var id: String { title }
    public var title: String
    public var endpoint: BrowseEndpoint
    public var isSelected: Bool

    public init(title: String, endpoint: BrowseEndpoint, isSelected: Bool) {
        self.title = title
        self.endpoint = endpoint
        self.isSelected = isSelected
    }
}

/// 다음 페이지를 받는 방법. YouTube가 두 가지 형식을 섞어 쓴다.
public enum BrowseContinuation: Sendable, Equatable {
    /// `continuations[0].nextContinuationData.continuation` → URL에 `ctoken`/`continuation`으로 보냄
    case legacy(String)
    /// `continuationItemRenderer...continuationCommand.token` → body의 `continuation`으로 보냄
    case command(String)
}

/// 아티스트 페이지 머리 (넓은 배너 + 이름 + 구독자·월간 청취자 + 셔플·믹스)
public struct ArtistHeader: Sendable, Equatable {
    public var name: String
    /// 2400×1000 같은 넓은 배너 (없는 채널도 있다)
    public var bannerURL: URL?
    /// 배너 대신 동그란 프로필 사진만 있는 채널
    public var avatarURL: URL?
    public var subscribers: String?
    public var monthlyListeners: String?
    public var description: String?
    public var shuffle: PlayTarget?
    public var radio: PlayTarget?

    public init(name: String, bannerURL: URL? = nil, avatarURL: URL? = nil, subscribers: String? = nil,
                monthlyListeners: String? = nil, description: String? = nil, shuffle: PlayTarget? = nil, radio: PlayTarget? = nil) {
        self.name = name
        self.bannerURL = bannerURL
        self.avatarURL = avatarURL
        self.subscribers = subscribers
        self.monthlyListeners = monthlyListeners
        self.description = description
        self.shuffle = shuffle
        self.radio = radio
    }
}

/// 앨범·재생목록·믹스 페이지 머리 (큰 아트 + 제목 + 만든 사람 + 곡 수 + 재생·셔플)
public struct CollectionHeader: Sendable, Equatable {
    public var title: String
    /// "앨범 • 2026년", "재생목록 • 비공개"
    public var subtitle: String
    /// "20곡 • 1시간 12분"
    public var stats: String?
    public var owner: String?
    public var ownerEndpoint: BrowseEndpoint?
    public var ownerThumbnailURL: URL?
    public var description: String?
    public var thumbnailURL: URL?
    public var play: PlayTarget?
    public var shuffle: PlayTarget?
    public var isAlbum: Bool

    public init(title: String, subtitle: String = "", stats: String? = nil, owner: String? = nil,
                ownerEndpoint: BrowseEndpoint? = nil, ownerThumbnailURL: URL? = nil, description: String? = nil,
                thumbnailURL: URL? = nil, play: PlayTarget? = nil, shuffle: PlayTarget? = nil, isAlbum: Bool = false) {
        self.title = title
        self.subtitle = subtitle
        self.stats = stats
        self.owner = owner
        self.ownerEndpoint = ownerEndpoint
        self.ownerThumbnailURL = ownerThumbnailURL
        self.description = description
        self.thumbnailURL = thumbnailURL
        self.play = play
        self.shuffle = shuffle
        self.isAlbum = isAlbum
    }

    /// 곡을 누르면 이 목록 안에서 이어 재생하게 할 목록 id
    public var playlistId: String? { play?.playlistId ?? shuffle?.playlistId }
}

public enum PageHeader: Sendable, Equatable {
    case artist(ArtistHeader)
    case collection(CollectionHeader)
}

public struct BrowsePage: Sendable {
    public var title: String?
    /// 아티스트·앨범·재생목록 페이지의 머리 (홈·둘러보기 등은 nil)
    public var header: PageHeader?
    /// 이어받기 응답이 선반 없이 곡만 줄 때 (긴 재생목록의 다음 100곡 등): 마지막 목록에 덧붙인다.
    public var appendedItems: [MediaItem] = []
    public var shelves: [HomeShelf]
    public var chips: [MoodChip]
    /// 홈 위쪽에 깔리는 큰 배경 이미지
    public var backgroundURL: URL?
    public var continuation: BrowseContinuation?
    /// "Premium 전용 지역" 같은 안내 문구가 섹션 대신 올 때
    public var message: String?

    public init(
        title: String? = nil, header: PageHeader? = nil, shelves: [HomeShelf] = [], chips: [MoodChip] = [], backgroundURL: URL? = nil,
        continuation: BrowseContinuation? = nil, message: String? = nil
    ) {
        self.title = title
        self.header = header
        self.shelves = shelves
        self.chips = chips
        self.backgroundURL = backgroundURL
        self.continuation = continuation
        self.message = message
    }
}
