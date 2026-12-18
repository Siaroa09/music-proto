import CryptoKit
import Foundation

/// 로그인한 브라우저 세션에서 꺼낸 값. 둘 다 문자열이라 actor 사이로 안전하게 넘길 수 있다.
public struct Credentials: Sendable, Equatable {
    /// music.youtube.com에 보낼 `Cookie` 헤더 값 전체
    public var cookieHeader: String
    /// `__Secure-3PAPISID`(또는 `SAPISID`) 쿠키 값. Authorization 해시의 재료.
    public var sapisid: String

    public init(cookieHeader: String, sapisid: String) {
        self.cookieHeader = cookieHeader
        self.sapisid = sapisid
    }
}

public enum InnerTubeError: LocalizedError {
    case http(status: Int, body: String)
    case notHTTP

    public var errorDescription: String? {
        switch self {
        case .http(401, _), .http(403, _):
            "인증이 거부됐어요(HTTP 401/403). 로그아웃 후 다시 로그인해 보세요."
        case let .http(status, body):
            "InnerTube 요청 실패 (HTTP \(status)): \(body.prefix(200))"
        case .notHTTP:
            "HTTP 응답이 아니에요."
        }
    }
}

/// music.youtube.com 웹앱이 쓰는 비공식 InnerTube API(`/youtubei/v1/…`) 클라이언트.
/// 헤더·컨텍스트 값은 ytmusicapi(helpers.py, constants.py)와 같다.
public struct InnerTubeClient: Sendable {
    public static let origin = "https://music.youtube.com"
    public static let baseURL = URL(string: "https://music.youtube.com/youtubei/v1/")!
    /// URLSession 기본 UA("…CFNetwork…")는 봇으로 보이기 쉬워서 Safari UA를 쓴다. 로그인 웹뷰와 맞춘다.
    public static let userAgent =
        "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.0 Safari/605.1.15"

    public var credentials: Credentials?
    /// 응답 언어 (예: "ko")
    public var language: String

    public init(credentials: Credentials?, language: String = "ko") {
        self.credentials = credentials
        self.language = language
    }

    // MARK: - Endpoints

    /// 개인화 홈 피드. 로그인 쿠키가 있으면 내 계정 추천이, 없으면 비로그인 홈이 온다.
    public func home(continuation: BrowseContinuation? = nil) async throws -> BrowsePage {
        try await browse(.home, continuation: continuation)
    }

    /// 검색 결과 (params는 노래·동영상 같은 필터, 없으면 전체)
    public func search(_ query: String, params: String? = nil) async throws -> BrowsePage {
        var body: [String: Any] = ["query": query]
        if let params { body["params"] = params }
        let data = try await post("search", body: body)
        dumpIfRequested(data, name: "search")
        return try BrowseParser.parse(data)
    }

    /// 검색창 아래 추천어·바로가기
    public func searchSuggestions(_ input: String) async throws -> SearchSuggestions {
        let data = try await post("music/get_search_suggestions", body: ["input": input])
        return try SearchSuggestions.parse(data)
    }

    /// 로그인한 계정의 이름·핸들·사진 (로그인하지 않았으면 nil)
    public func accountInfo() async throws -> AccountInfo? {
        guard credentials != nil else { return nil }
        let data = try await post("account/account_menu", body: [:])
        dumpIfRequested(data, name: "account")
        return try AccountParser.parse(data)
    }

    /// 곡의 가사 browseId ("MPLY…"). 가사가 없는 곡이면 nil.
    public func lyricsBrowseId(videoId: String) async throws -> String? {
        let data = try await post("next", body: ["videoId": videoId, "isAudioOnly": true])
        return try WatchParser.lyricsBrowseId(data)
    }

    /// YouTube 가사 (로그인한 웹 요청). 한국 계정에서는 시간 정보 없는 일반 가사가 온다.
    /// (모바일 클라이언트의 시간 가사는 웹 로그인 쿠키로는 400/"제공 안 됨" — 2026-12 확인)
    public func lyrics(browseId: String) async throws -> Lyrics? {
        let data = try await post("browse", body: ["browseId": browseId])
        dumpIfRequested(data, name: "lyrics")
        return try LyricsParser.parse(data)
    }

    enum AuthMode { case full, cookieOnly, noAuthUser, none }

    /// `browse` 엔드포인트. 홈(칩 선택 시 params 포함)·둘러보기·보관함·기록·"더보기" 페이지 모두 이걸로 받는다.
    public func browse(_ endpoint: BrowseEndpoint, continuation: BrowseContinuation? = nil) async throws -> BrowsePage {
        if endpoint.isSearch, let query = endpoint.query {
            return try await search(query, params: endpoint.params)
        }
        var body: [String: Any] = ["browseId": endpoint.browseId]
        if let params = endpoint.params { body["params"] = params }
        var query: [URLQueryItem] = []
        switch continuation {
        case let .legacy(token):
            // ytmusicapi get_continuation_string: "&ctoken=<t>&continuation=<t>"
            query = [URLQueryItem(name: "ctoken", value: token), URLQueryItem(name: "continuation", value: token)]
        case let .command(token):
            body = ["continuation": token]
        case nil:
            break
        }
        let data = try await post("browse", body: body, query: query)
        dumpIfRequested(data, name: "browse-\(endpoint.browseId)")
        return try BrowseParser.parse(data)
    }

    /// `next` 엔드포인트: 재생할 곡과 이어질 곡 목록(재생목록·앨범이면 그 곡들, 한 곡이면 라디오).
    public func next(_ target: PlayTarget) async throws -> WatchQueue {
        let data = try await post("next", body: Self.nextBody(target))
        dumpIfRequested(data, name: "next-\(target.videoId ?? target.playlistId ?? "unknown")")
        return try WatchParser.parse(data)
    }

    /// 라디오 큐 이어받기 (ytmusicapi: nextRadioContinuationData → "&ctoken=…&continuation=…")
    public func nextContinuation(_ token: String, for target: PlayTarget) async throws -> WatchQueue {
        let query = [URLQueryItem(name: "ctoken", value: token), URLQueryItem(name: "continuation", value: token)]
        let data = try await post("next", body: Self.nextBody(target), query: query)
        return try WatchParser.parse(data)
    }

    /// ytmusicapi get_watch_playlist와 같은 본문. 곡만 주면 "RDAMVM"+videoId 라디오가 된다.
    static func nextBody(_ target: PlayTarget) -> [String: Any] {
        var body: [String: Any] = [
            "enablePersistentPlaylistPanel": true,
            "isAudioOnly": true,
            "tunerSettingValue": "AUTOMIX_SETTING_NORMAL",
        ]
        if let videoId = target.videoId { body["videoId"] = videoId }
        if let playlistId = target.playlistId {
            body["playlistId"] = playlistId
        } else if let videoId = target.videoId {
            body["playlistId"] = "RDAMVM" + videoId
            body["params"] = "wAEB"
        }
        if let params = target.params { body["params"] = params }
        return body
    }

    // MARK: - Transport

    func post(_ endpoint: String, body: [String: Any], query: [URLQueryItem] = [],
              client: (name: String, version: String)? = nil, auth: AuthMode = .full) async throws -> Data {
        var components = URLComponents(url: Self.baseURL.appendingPathComponent(endpoint), resolvingAgainstBaseURL: false)!
        components.queryItems = [URLQueryItem(name: "alt", value: "json")] + query

        var request = URLRequest(url: components.url!)
        request.httpMethod = "POST"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.setValue("*/*", forHTTPHeaderField: "Accept")
        request.setValue(Self.userAgent, forHTTPHeaderField: "User-Agent")
        request.setValue(Self.origin, forHTTPHeaderField: "Origin")
        request.setValue(Self.origin, forHTTPHeaderField: "X-Origin")
        request.setValue(Self.origin + "/", forHTTPHeaderField: "Referer")

        if let credentials, auth != .none {
            request.setValue(credentials.cookieHeader, forHTTPHeaderField: "Cookie")
            if auth != .cookieOnly {
                request.setValue(Self.sapisidHash(sapisid: credentials.sapisid), forHTTPHeaderField: "Authorization")
            }
            if auth == .full {
                request.setValue("0", forHTTPHeaderField: "X-Goog-AuthUser")
            }
        }
        // 쿠키는 위에서 직접 넣으므로 URLSession의 공용 쿠키 저장소와 섞이지 않게 끈다.
        request.httpShouldHandleCookies = false

        var payload = body
        var context = Self.context(language: language)
        if let client, var clientInfo = context["client"] as? [String: Any] {
            clientInfo["clientName"] = client.name
            clientInfo["clientVersion"] = client.version
            context["client"] = clientInfo
        }
        payload["context"] = context
        request.httpBody = try JSONSerialization.data(withJSONObject: payload)

        let (data, response) = try await URLSession.shared.data(for: request)
        guard let http = response as? HTTPURLResponse else { throw InnerTubeError.notHTTP }
        guard (200..<300).contains(http.statusCode) else {
            dumpIfRequested(data, name: "error-\(http.statusCode)-\(endpoint.replacingOccurrences(of: "/", with: "_"))-\(client?.name ?? "WEB_REMIX")")
            throw InnerTubeError.http(status: http.statusCode, body: String(decoding: data, as: UTF8.self))
        }
        return data
    }

    /// `{"client": {"clientName": "WEB_REMIX", "clientVersion": "1.YYYYMMDD.01.00", "hl": …}}`
    static func context(language: String, date: Date = .now) -> [String: Any] {
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.timeZone = TimeZone(identifier: "UTC")
        formatter.dateFormat = "yyyyMMdd"
        return [
            "client": [
                "clientName": "WEB_REMIX",
                "clientVersion": "1.\(formatter.string(from: date)).01.00",
                "hl": language,
            ],
            "user": [String: Any](),
        ]
    }

    /// `SAPISIDHASH <ts>_<sha1("<ts> <SAPISID> <origin>")>` — origin이 X-Origin과 다르면 401이 난다.
    public static func sapisidHash(sapisid: String, origin: String = origin, date: Date = .now) -> String {
        let timestamp = String(Int(date.timeIntervalSince1970))
        let digest = Insecure.SHA1.hash(data: Data("\(timestamp) \(sapisid) \(origin)".utf8))
        let hex = digest.map { String(format: "%02x", $0) }.joined()
        return "SAPISIDHASH \(timestamp)_\(hex)"
    }

    /// 환경변수 YTM_DUMP_DIR가 있으면 원본 응답을 그 폴더에 저장한다 (파서 디버깅용).
    private func dumpIfRequested(_ data: Data, name: String) {
        guard let dir = ProcessInfo.processInfo.environment["YTM_DUMP_DIR"], !dir.isEmpty else { return }
        let stamp = Int(Date().timeIntervalSince1970 * 1000)
        let url = URL(fileURLWithPath: dir).appendingPathComponent("\(name)-\(stamp).json")
        try? FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        try? data.write(to: url)
    }
}
