import Foundation

/// 지니(genie.co.kr)의 시간 가사. LRCLIB에 없는 한국 곡(예: 려진 "Favorite Boy")을 채운다 (사용자 승인, 2026-12-18).
/// 공개 API가 아니다: 웹 곡 검색 페이지(HTML)에서 곡 번호를 읽고, 지니 플레이어가 쓰는 가사 주소에서 줄마다
/// 밀리초 시각이 붙은 가사를 받는다. 지니가 페이지를 바꾸면 찾지 못하고, 그때는 조용히 없음으로 끝난다.
/// 보내는 것: 아티스트와 곡명뿐. 계정·쿠키는 보내지 않는다.
public struct GenieLyricsClient: Sendable {
    static let searchURL = URL(string: "https://www.genie.co.kr/search/searchSong")!
    static let lyricsURL = URL(string: "https://dn.genie.co.kr/app/purchase/get_msl.asp")!

    public init() {}

    /// 검색 결과 위쪽 몇 곡 중 곡명이 맞는 것의 시간 가사를 받아, 맞는지 확인하고 돌려준다.
    /// - 아티스트도 맞으면: 가사가 `reference`(YouTube 일반 가사)와 크게 어긋나지 않으면 쓴다 (LRCLIB와 같은 30% 기준).
    /// - 아티스트가 다르면(같은 제목의 남의 곡, 커버): 가사 내용이 기준 가사와 맞을 때만 (60%). 기준 가사가 없으면 안 쓴다.
    /// - 검색 결과에 곡 길이가 없어서, 마지막 줄이 곡 길이보다 10초 넘게 늦으면 다른 판(긴 판·리믹스)으로 보고 건너뛴다.
    public func syncedLyrics(title: String, artist: String, duration: Double?,
                             reference: (@Sendable () async -> String?)? = nil) async throws -> Lyrics? {
        let cleanTitle = LRCLibClient.clean(title)
        let cleanArtist = LRCLibClient.cleanArtist(artist)
        guard !cleanTitle.isEmpty else { return nil }
        let songs = try await search("\(cleanArtist) \(cleanTitle)")
        let candidates = songs.filter { LRCLibClient.sameName(cleanTitle, LRCLibClient.clean($0.title)) }.prefix(3)
        guard !candidates.isEmpty else { return nil }

        var referenceFetched = false
        var referenceCache: String?
        func referenceText() async -> String? {
            if !referenceFetched {
                referenceFetched = true
                referenceCache = await reference?()
            }
            return referenceCache
        }

        for song in candidates {
            try Task.checkCancellation()
            guard let lines = try await lyrics(songId: song.id) else { continue }
            if let duration, duration > 0, let lastStart = lines.last?.start, lastStart > duration + 10 { continue }
            let texts = lines.map(\.text)
            let sameArtist = LRCLibClient.sameName(cleanArtist, song.artist)
            let ratio = await referenceText().flatMap { LRCLibClient.agreement(texts, with: $0) }
            if sameArtist {
                if let ratio, ratio < 0.3 { continue }
            } else {
                guard let ratio, ratio >= 0.6 else { continue }
            }
            return Lyrics(lines: lines, isSynced: true, source: "싱크 가사: 지니")
        }
        return nil
    }

    // MARK: Search

    public struct Song: Equatable, Sendable {
        public let id: String
        public let title: String
        public let artist: String
        public let album: String
    }

    func search(_ query: String) async throws -> [Song] {
        var components = URLComponents(url: Self.searchURL, resolvingAgainstBaseURL: false)!
        components.queryItems = [URLQueryItem(name: "query", value: query)]
        let (data, status) = try await get(components.url!, accept: "text/html")
        guard status == 200 else { return [] }
        return Self.parseSearch(String(decoding: data, as: UTF8.self))
    }

    /// 곡 검색 페이지의 표에서 곡 번호·곡명·아티스트·앨범을 읽는다 (`<tr … songid="…">` 한 줄이 한 곡).
    public static func parseSearch(_ html: String) -> [Song] {
        let row = try! NSRegularExpression(pattern: #"<tr[^>]*\bsongid="(\d+)"[^>]*>(.*?)</tr>"#, options: [.dotMatchesLineSeparators])
        let range = NSRange(html.startIndex..., in: html)
        return row.matches(in: html, range: range).compactMap { match in
            guard let idRange = Range(match.range(at: 1), in: html),
                  let bodyRange = Range(match.range(at: 2), in: html) else { return nil }
            let body = String(html[bodyRange])
            let title = anchorText(body, className: "title")
            guard !title.isEmpty else { return nil }
            return Song(id: String(html[idRange]), title: title,
                        artist: anchorText(body, className: "artist"),
                        album: anchorText(body, className: "albumtitle"))
        }
    }

    /// `<a class="NAME …">…</a>` 안의 글자. 아이콘(TITLE·HOT·19금 같은 `<span class="icon…">`)과 주석은 뺀다.
    static func anchorText(_ html: String, className: String) -> String {
        let pattern = #"<a[^>]*class="\#(className)\b[^"]*"[^>]*>(.*?)</a>"#
        guard let regex = try? NSRegularExpression(pattern: pattern, options: [.dotMatchesLineSeparators]),
              let match = regex.firstMatch(in: html, range: NSRange(html.startIndex..., in: html)),
              let range = Range(match.range(at: 1), in: html) else { return "" }
        var text = String(html[range])
        for strip in [#"(?s)<!--.*?-->"#, #"(?s)<span[^>]*class="icon[^"]*"[^>]*>.*?</span>"#, #"<[^>]+>"#] {
            text = text.replacingOccurrences(of: strip, with: " ", options: .regularExpression)
        }
        return decodeEntities(text)
            .components(separatedBy: .whitespacesAndNewlines).filter { !$0.isEmpty }.joined(separator: " ")
    }

    static func decodeEntities(_ text: String) -> String {
        guard text.contains("&") else { return text }
        var result = text
        for (entity, value) in [("&lt;", "<"), ("&gt;", ">"), ("&quot;", "\""), ("&#39;", "'"), ("&apos;", "'"), ("&nbsp;", " ")] {
            result = result.replacingOccurrences(of: entity, with: value)
        }
        let numeric = try! NSRegularExpression(pattern: #"&#(x?)([0-9a-fA-F]+);"#)
        for match in numeric.matches(in: result, range: NSRange(result.startIndex..., in: result)).reversed() {
            guard let whole = Range(match.range, in: result),
                  let hexRange = Range(match.range(at: 1), in: result),
                  let digits = Range(match.range(at: 2), in: result),
                  let code = UInt32(result[digits], radix: result[hexRange].isEmpty ? 10 : 16),
                  let scalar = Unicode.Scalar(code) else { continue }
            result.replaceSubrange(whole, with: String(Character(scalar)))
        }
        return result.replacingOccurrences(of: "&amp;", with: "&")
    }

    // MARK: Lyrics

    func lyrics(songId: String) async throws -> [LyricLine]? {
        var components = URLComponents(url: Self.lyricsURL, resolvingAgainstBaseURL: false)!
        components.queryItems = [URLQueryItem(name: "path", value: "a"), URLQueryItem(name: "songid", value: songId)]
        let (data, status) = try await get(components.url!, accept: "*/*")
        guard status == 200 else { return nil }
        return Self.parseLyrics(String(decoding: data, as: UTF8.self))
    }

    /// `null({"900":"첫 줄","4500":"둘째 줄",…})` → 시각(밀리초) 순 가사 줄. 끝 = 다음 줄 시작.
    /// 가사가 없으면 괄호 안이 비었거나 HTML 오류 페이지가 온다: nil.
    public static func parseLyrics(_ text: String) -> [LyricLine]? {
        guard let open = text.firstIndex(of: "("), let close = text.lastIndex(of: ")"), open < close,
              let data = String(text[text.index(after: open)..<close]).data(using: .utf8),
              let object = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else { return nil }
        let timed = object.compactMap { key, value -> (Double, String)? in
            guard let ms = Double(key), let line = value as? String else { return nil }
            return (ms / 1000, line.trimmingCharacters(in: .whitespacesAndNewlines))
        }
        .sorted { $0.0 < $1.0 }
        guard timed.count >= 3 else { return nil }
        return timed.enumerated().map { index, entry in
            LyricLine(id: index, text: entry.1, start: entry.0, end: index + 1 < timed.count ? timed[index + 1].0 : nil)
        }
    }

    // MARK: Requests

    private func get(_ url: URL, accept: String) async throws -> (Data, Int) {
        var request = URLRequest(url: url)
        request.setValue(LRCLibClient.userAgent, forHTTPHeaderField: "User-Agent")
        request.setValue(accept, forHTTPHeaderField: "Accept")
        request.setValue("ko-KR,ko;q=0.9", forHTTPHeaderField: "Accept-Language")
        request.httpShouldHandleCookies = false
        request.timeoutInterval = 10
        let (data, response) = try await URLSession.shared.data(for: request)
        return (data, (response as? HTTPURLResponse)?.statusCode ?? 0)
    }
}
