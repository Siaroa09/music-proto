import Foundation
import Observation
import YTMCore

/// browse 페이지 하나(홈·둘러보기·보관함·기록·"더보기")의 상태.
@MainActor
@Observable
final class BrowseModel {
    /// 처음에 연 페이지. 칩을 고르면 `endpoint`만 바뀌고 이건 그대로다.
    let root: BrowseEndpoint
    private(set) var endpoint: BrowseEndpoint

    private(set) var title: String?
    /// 아티스트·앨범·재생목록 머리
    private(set) var header: PageHeader?
    private(set) var shelves: [HomeShelf] = []
    private(set) var chips: [MoodChip] = []
    private(set) var backgroundURL: URL?
    private(set) var message: String?
    private(set) var errorText: String?
    private(set) var isLoading = false
    private(set) var hasLoaded = false
    /// 페이지(또는 칩) 첫 응답에 들어 있던 선반 수. 이만큼만 차례로 떠오르는 등장 애니메이션을 탄다.
    private(set) var firstBatchCount = 0

    private var continuation: BrowseContinuation?
    private var client: InnerTubeClient
    /// reload마다 올라간다. 이전 요청의 응답이 늦게 와도 화면을 덮어쓰지 않게 한다.
    private var generation = 0

    var canLoadMore: Bool { continuation != nil }
    /// 받은 항목 수 (긴 재생목록은 선반 수는 그대로고 곡만 늘어난다: 이어받기 신호로 쓴다)
    var loadedItemCount: Int { shelves.reduce(0) { $0 + $1.items.count } }
    var selectedChip: MoodChip? { chips.first(where: \.isSelected) }

    /// 재생목록·앨범 페이지에서 곡 표를 걸러 보는 검색어 (페이지마다 따로 기억한다)
    var trackQuery = ""
    /// 곡 표(재생목록·앨범의 곡들)가 있는 페이지인지
    var hasTrackTable: Bool { shelves.contains { $0.layout == .tracks } }
    /// 곡 표의 곡들 (받은 데까지)
    var trackItems: [MediaItem] { shelves.filter { $0.layout == .tracks }.flatMap(\.items) }

    init(root: BrowseEndpoint, client: InnerTubeClient) {
        self.root = root
        self.endpoint = root
        self.client = client
    }

    func loadIfNeeded() async {
        guard !hasLoaded, !isLoading else { return }
        await reload()
    }

    /// 처음부터 다시 (새로고침, 칩 선택)
    func reload() async {
        generation += 1
        shelves = []
        message = nil
        errorText = nil
        continuation = nil
        await load(nil, generation: generation, replacing: true)
    }

    /// 칩을 누르면 그 무드로, 이미 고른 칩을 다시 누르면 원래 홈으로. (선택은 바로 보이고, 내용은 reload로)
    func select(_ chip: MoodChip) {
        endpoint = chip.isSelected ? root : chip.endpoint
        chips = chips.map { MoodChip(title: $0.title, endpoint: $0.endpoint, isSelected: !chip.isSelected && $0 == chip) }
    }

    /// 바닥에 닿으면 다음 선반을 이어 받는다.
    func loadMore() async {
        guard let continuation, !isLoading else { return }
        await load(continuation, generation: generation, replacing: false)
    }

    private func load(_ token: BrowseContinuation?, generation current: Int, replacing: Bool) async {
        isLoading = true
        defer { if current == generation { isLoading = false } }
        do {
            var page: BrowsePage
            do {
                page = try await client.browse(endpoint, continuation: token)
            } catch where replacing && endpoint.playlistId != nil && !Self.isCancellation(error) {
                // 믹스·라디오는 browse가 실패하기도 한다: 재생 큐로 대신 만든다 (그것도 안 되면 원래 오류)
                guard let fallback = try? await Self.pageFromQueue(playlistId: endpoint.playlistId!, client: client),
                      !fallback.shelves.isEmpty
                else { throw error }
                page = fallback
            }
            // 믹스(RDTMAK…)처럼 browse가 곡 표를 안 주는 목록도 재생 큐(next)로 페이지를 만든다
            if replacing, page.shelves.isEmpty, page.header == nil, let playlistId = endpoint.playlistId {
                page = (try? await Self.pageFromQueue(playlistId: playlistId, client: client)) ?? page
            }
            guard current == generation else { return }
            if replacing {
                firstBatchCount = page.shelves.count
                title = page.title
                header = page.header
                if !page.chips.isEmpty { chips = page.chips }
                backgroundURL = page.backgroundURL ?? backgroundURL
            }
            appendTracks(page.appendedItems)
            shelves += page.shelves
            continuation = page.continuation
            if let text = page.message { message = text }
            hasLoaded = true
        } catch {
            // 창이 처음 뜰 때 SwiftUI가 .task를 다시 시작하면서 앞 요청이 취소된다. 오류가 아니다.
            guard current == generation, !Self.isCancellation(error) else { return }
            errorText = error.localizedDescription
            continuation = nil
            hasLoaded = true
        }
    }

    /// 긴 재생목록의 다음 곡들: 마지막 곡 목록에 이어 붙인다 (곡마다 이 목록 id를 채워서).
    private func appendTracks(_ items: [MediaItem]) {
        guard !items.isEmpty, let index = shelves.lastIndex(where: { $0.layout == .tracks || $0.layout == .list }) else { return }
        var playlistId: String?
        if case let .collection(collection)? = header { playlistId = collection.playlistId }
        shelves[index].items += items.map { BrowseParser.withPlaylist($0, playlistId ?? endpoint.playlistId) }
    }

    /// `next`로 받은 재생 큐를 재생목록 페이지 모양으로 바꾼다.
    private static func pageFromQueue(playlistId: String, client: InnerTubeClient) async throws -> BrowsePage {
        let queue = try await client.next(PlayTarget(playlistId: playlistId))
        guard !queue.tracks.isEmpty else { return BrowsePage() }
        let items = queue.tracks.map { track in
            MediaItem(
                title: track.title, subtitle: track.artist, thumbnailURL: track.thumbnailURL,
                kind: track.isVideo ? .video : .song, videoId: track.videoId,
                play: PlayTarget(videoId: track.videoId, playlistId: playlistId),
                byline: track.artist, album: track.album, duration: track.length
            )
        }
        let header = CollectionHeader(
            title: queue.title ?? "믹스",
            subtitle: "믹스",
            stats: "\(items.count)곡",
            thumbnailURL: resized(queue.tracks.first?.thumbnailURL, to: 600),
            play: PlayTarget(playlistId: playlistId),
            shuffle: nil
        )
        return BrowsePage(title: header.title, header: .collection(header),
                          shelves: [HomeShelf(title: "", layout: .tracks, items: items)])
    }

    private static func isCancellation(_ error: Error) -> Bool {
        error is CancellationError || (error as? URLError)?.code == .cancelled
    }
}

/// 사이드바 섹션
enum SidebarSection: String, CaseIterable, Identifiable {
    case home, explore, library, history

    var id: String { rawValue }

    var title: String {
        switch self {
        case .home: "홈"
        case .explore: "둘러보기"
        case .library: "보관함"
        case .history: "기록"
        }
    }

    /// 고르면 채운 아이콘 (기록은 채운 모양이 없어 시계로 바꾼다)
    func symbol(selected: Bool) -> String {
        switch self {
        case .home: selected ? "house.fill" : "house"
        case .explore: selected ? "safari.fill" : "safari"
        case .library: selected ? "books.vertical.fill" : "books.vertical"
        case .history: selected ? "clock.fill" : "clock"
        }
    }

    var endpoint: BrowseEndpoint {
        switch self {
        case .home: .home
        case .explore: .explore
        case .library: .library
        case .history: .history
        }
    }

    var shortcut: Character {
        switch self {
        case .home: "1"
        case .explore: "2"
        case .library: "3"
        case .history: "4"
        }
    }
}

/// 페이지가 바뀐 방향 (전환 애니메이션이 고른다)
enum NavigationMotion {
    case forward, back, section
}

/// 섹션 선택, 섹션마다의 뒤로 가기 경로, 페이지 모델 캐시, 사이드바 재생목록.
@MainActor
@Observable
final class Navigator {
    var section: SidebarSection = .home
    private(set) var motion: NavigationMotion = .section
    private(set) var paths: [SidebarSection: [BrowseEndpoint]] = [:]
    private(set) var playlists: [MediaItem] = []
    /// use(credentials:)마다 올라간다. 0이면 아직 자격 증명을 받지 않은 상태.
    private(set) var epoch = 0

    /// 밀어 넣은 페이지의 임시 제목 (응답이 오기 전까지 누른 선반·버튼 이름을 보여 준다)
    private(set) var titleHints: [BrowseEndpoint: String] = [:]

    /// 본문을 그리는 중에 채워지므로 관찰 대상에서 뺀다 (갱신 신호는 epoch가 맡는다).
    @ObservationIgnored private var models: [BrowseEndpoint: BrowseModel] = [:]
    private var client = InnerTubeClient(credentials: nil)

    var path: [BrowseEndpoint] { paths[section] ?? [] }
    var current: BrowseEndpoint { path.last ?? section.endpoint }
    var canGoBack: Bool { !path.isEmpty }

    /// 로그인/로그아웃하면 캐시를 비우고 새 자격 증명으로 다시 받는다.
    func use(credentials: Credentials?) {
        client = InnerTubeClient(credentials: credentials, language: Self.preferredLanguage)
        models = [:]
        paths = [:]
        playlists = []
        epoch += 1
        guard credentials != nil else { return }
        Task { await loadPlaylists() }
    }

    func model(for endpoint: BrowseEndpoint) -> BrowseModel {
        if let model = models[endpoint] { return model }
        let model = BrowseModel(root: endpoint, client: client)
        models[endpoint] = model
        return model
    }

    func select(_ section: SidebarSection) {
        if self.section == section {
            // 이미 보고 있는 섹션을 다시 누르면 맨 처음 페이지로
            paths[section] = []
        }
        motion = .section
        self.section = section
    }

    func push(_ endpoint: BrowseEndpoint, title: String? = nil) {
        guard endpoint != current else { return }
        if let title, !title.isEmpty { titleHints[endpoint] = title }
        motion = .forward
        paths[section, default: []].append(endpoint)
    }

    /// 검색: 이미 검색 결과를 보고 있으면 그 자리를 바꾸고, 아니면 새 페이지로 밀어 넣는다.
    func search(_ query: String) {
        let endpoint = BrowseEndpoint.search(query)
        titleHints[endpoint] = "‘\(query)’ 검색 결과"
        if current.isSearch, !(paths[section]?.isEmpty ?? true) {
            paths[section]?.removeLast()
        }
        guard endpoint != current else { return }
        motion = .forward
        paths[section, default: []].append(endpoint)
    }

    /// 새로고침: 지금 페이지를 새로 받고, 나머지 페이지 캐시는 비워 다음에 열 때 새 추천으로 받게 한다.
    /// (홈 추천은 요청할 때마다 서버가 새로 고른다 — 같은 세션에서 받은 홈 응답들이 서로 달랐다.)
    /// 사이드바 재생목록도 다시 받는다.
    func refresh(_ model: BrowseModel) async {
        models = models.filter { $0.value === model }
        if client.credentials != nil { Task { await loadPlaylists() } }
        await model.reload()
    }

    func suggestions(for input: String) async -> SearchSuggestions {
        (try? await client.searchSuggestions(input)) ?? SearchSuggestions()
    }

    func back() {
        guard canGoBack else { return }
        motion = .back
        paths[section]?.removeLast()
    }

    private func loadPlaylists() async {
        guard let page = try? await client.browse(.library) else { return }
        playlists = page.shelves.flatMap(\.items).filter { $0.kind == .playlist || $0.browseId?.hasPrefix("VL") == true }
    }

    private static var preferredLanguage: String {
        let code = Locale.preferredLanguages.first ?? "ko"
        return String(code.prefix { $0 != "-" })
    }
}
