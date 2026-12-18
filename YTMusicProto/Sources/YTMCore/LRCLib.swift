import Foundation

/// LRCLIB (https://lrclib.net) — 무료 오픈 가사 DB. 시간 정보가 붙은 LRC 가사를 준다.
/// YouTube의 시간 가사는 모바일 앱 전용 로그인으로만 열려서, 싱크 가사는 여기서 받는다 (사용자 승인).
/// 보내는 것: 곡명·아티스트·앨범·길이뿐. 계정·쿠키는 보내지 않는다.
public struct LRCLibClient: Sendable {
    static let base = URL(string: "https://lrclib.net/api/")!
    static let userAgent = "MusicProto/0.1 (personal macOS YouTube Music client)"

    public init() {}

    /// 싱크 가사를 세 단계로 찾는다.
    /// 1. /get: 곡명·아티스트·앨범·길이가 정확히 맞는 기록
    /// 2. /search(곡명+아티스트): 길이가 가까운 싱크 가사 (5초 안)
    /// 3. /search(q=곡명): 같은 곡이 영어 제목·로마자 아티스트로 따로 올라간 경우
    ///    (예: "청혼하지 않을 이유를 못 찾았어 / 이무진"의 싱크 가사는 "52 - Propose / Lee Mu Jin"으로 있다)
    /// 어느 단계든 후보의 가사가 `reference`(YouTube 일반 가사)와 너무 다르면 건너뛴다.
    /// LRCLIB에는 한국 앨범 이름에 일본어 가사가 올라간 기록이 많다 (예: BIGBANG "LOSER" / 앨범 "MADE").
    /// - Parameter reference: 이 곡의 YouTube 일반 가사 글. 후보를 처음 확인할 때 한 번만 부른다. 없으면 이름·길이로만 고른다.
    public func syncedLyrics(title: String, artist: String, album: String?, duration: Double?,
                             reference: (@Sendable () async -> String?)? = nil) async throws -> Lyrics? {
        let cleanTitle = Self.clean(title)
        let cleanArtist = Self.cleanArtist(artist)
        var referenceFetched = false
        var referenceCache: String?
        func referenceText() async -> String? {
            if !referenceFetched {
                referenceFetched = true
                referenceCache = await reference?()
            }
            return referenceCache
        }

        var query = [URLQueryItem(name: "track_name", value: cleanTitle),
                     URLQueryItem(name: "artist_name", value: cleanArtist)]
        if let album, !album.isEmpty { query.append(URLQueryItem(name: "album_name", value: album)) }
        if let duration, duration > 0 { query.append(URLQueryItem(name: "duration", value: String(Int(duration.rounded())))) }
        if let record = try await fetchRecord("get", query), let lyrics = Self.lyrics(from: record),
           Self.fits(record, reference: await referenceText()) {
            return lyrics
        }

        let search = [URLQueryItem(name: "track_name", value: cleanTitle),
                      URLQueryItem(name: "artist_name", value: cleanArtist)]
        if let results = try await fetchList("search", search) {
            let candidates = Self.syncedByLength(results, duration: duration)
            if !candidates.isEmpty {
                let text = await referenceText()
                if let best = candidates.first(where: { Self.fits($0, reference: text) }), let lyrics = Self.lyrics(from: best) {
                    return lyrics
                }
            }
        }

        // 길이를 모르면 다른 이름으로 올라간 기록이 같은 곡인지 가릴 수 없어서 여기서 멈춘다.
        guard let duration, duration > 0,
              let results = try await fetchList("search", [URLQueryItem(name: "q", value: cleanTitle)]),
              Self.hasRenamedCandidates(results, title: cleanTitle, artist: cleanArtist, album: album, duration: duration)
        else { return nil }
        return Self.renamedMatch(results, title: cleanTitle, artist: cleanArtist, album: album, duration: duration,
                                 reference: await referenceText()).flatMap(Self.lyrics(from:))
    }

    // MARK: Matching

    /// 싱크 가사가 있는 기록을 길이가 가까운 순으로. 길이를 알면 5초 넘게 다른 것(다른 버전)은 뺀다.
    static func syncedByLength(_ results: [[String: Any]], duration: Double?) -> [[String: Any]] {
        results
            .filter { record in
                guard (record["syncedLyrics"] as? String)?.isEmpty == false else { return false }
                guard let duration else { return true }
                return abs(length(record) - duration) <= 5
            }
            .sorted { abs(length($0) - (duration ?? 0)) < abs(length($1) - (duration ?? 0)) }
    }

    /// 후보의 가사가 기준 가사(YouTube 일반 가사)와 맞는가. 기준 가사가 없거나 비교할 줄이 모자라면 판단하지 않고 받는다.
    /// 앞쪽 줄의 30%도 기준 가사에 없으면 다른 언어 판(일본어판 등)이나 다른 곡으로 본다.
    public static func fits(_ record: [String: Any], reference: String?) -> Bool {
        guard let reference, !reference.isEmpty, let lrc = record["syncedLyrics"] as? String,
              let ratio = agreement(lrc, with: reference) else { return true }
        return ratio >= 0.3
    }

    /// 다른 이름으로 올라간 같은 곡 고르기 (q 검색 결과에서).
    /// - 받아들이는 것: 싱크 가사가 있고 길이가 2초 안인 기록 중
    ///   1. 곡명과 아티스트가 모두 우리와 같고, 가사가 기준 가사와 어긋나지 않는 것(`fits`), 또는
    ///   2. 앨범이 기준 앨범과 같고, 가사 내용도 기준 가사와 맞는 것(`textAgrees`).
    /// - 기준 앨범: 지금 곡의 앨범 + 결과 중 곡명·아티스트가 우리와 같은 기록들의 앨범
    ///   (뮤직비디오처럼 YouTube 쪽 앨범을 모를 때도 LRCLIB의 한글 기록에서 앨범을 얻는다)
    /// - 앨범만 맞는 후보의 기준 가사: `reference`(YouTube 일반 가사). 없을 때만 곡명·아티스트가 같은 LRCLIB 기록의 가사.
    ///   곡명과 앨범명이 같은 싱글("Love" / 앨범 "Love")은 앨범만으로는 남의 곡과 못 가려서, 가사 내용이 맞아야 한다.
    ///   기준 가사가 하나도 없으면 앨범만 맞는 후보는 받지 않는다.
    public static func renamedMatch(_ results: [[String: Any]], title: String, artist: String, album: String?,
                                    duration: Double, reference: String? = nil) -> [String: Any]? {
        let pool = RenamedPool(results, title: title, artist: artist, album: album, duration: duration)
        let byLength: ([String: Any], [String: Any]) -> Bool = { abs(length($0) - duration) < abs(length($1) - duration) }
        if let best = pool.sameTrack.sorted(by: byLength).first(where: { fits($0, reference: reference) }) {
            return best
        }
        let references = reference.flatMap { $0.isEmpty ? nil : [$0] } ?? pool.referenceTexts
        guard !references.isEmpty else { return nil }
        return pool.albumOnly.sorted(by: byLength).first { candidate in
            guard let lrc = candidate["syncedLyrics"] as? String else { return false }
            return references.contains { textAgrees(lrc, with: $0) }
        }
    }

    static func hasRenamedCandidates(_ results: [[String: Any]], title: String, artist: String, album: String?,
                                     duration: Double) -> Bool {
        let pool = RenamedPool(results, title: title, artist: artist, album: album, duration: duration)
        return !pool.sameTrack.isEmpty || !pool.albumOnly.isEmpty
    }

    /// q 검색 결과를 후보별로 나눠 둔 것
    private struct RenamedPool {
        var sameTrack: [[String: Any]] = []
        var albumOnly: [[String: Any]] = []
        var referenceTexts: [String] = []

        init(_ results: [[String: Any]], title: String, artist: String, album: String?, duration: Double) {
            func isSameTrack(_ record: [String: Any]) -> Bool {
                LRCLibClient.sameName(title, LRCLibClient.clean(record["trackName"] as? String ?? ""))
                    && LRCLibClient.sameName(artist, LRCLibClient.cleanArtist(record["artistName"] as? String ?? ""))
            }
            let mine = results.filter(isSameTrack)
            var albums = mine.compactMap { $0["albumName"] as? String }
            if let album { albums.append(album) }
            referenceTexts = mine.compactMap { record in
                (record["plainLyrics"] as? String)?.nonEmpty
                    ?? (record["syncedLyrics"] as? String).map { LRCLibClient.parseLRC($0).map(\.text).joined(separator: "\n") }?.nonEmpty
            }
            for record in results {
                guard (record["syncedLyrics"] as? String)?.isEmpty == false,
                      abs(LRCLibClient.length(record) - duration) <= 2 else { continue }
                if isSameTrack(record) {
                    sameTrack.append(record)
                } else if let name = record["albumName"] as? String,
                          albums.contains(where: { LRCLibClient.sameName($0, name) }) {
                    albumOnly.append(record)
                }
            }
        }
    }

    /// LRC 가사의 앞쪽 줄(4글자 넘는 줄 10개까지) 중 기준 가사 안에 그대로 들어 있는 줄의 비율.
    /// 줄은 띄어쓰기·문장부호를 뺀 글자로 비교한다. 비교할 줄이 3개도 안 되면 판단하지 않는다(nil).
    public static func agreement(_ lrc: String, with reference: String) -> Double? {
        agreement(parseLRC(lrc).map(\.text), with: reference)
    }

    /// 같은 비교를 가사 줄 글자들로 (지니처럼 LRC가 아닌 가사)
    public static func agreement(_ lines: [String], with reference: String) -> Double? {
        let haystack = letters(reference)
        guard !haystack.isEmpty else { return nil }
        let sample = lines.map { letters($0) }.filter { $0.count >= 4 }.prefix(10)
        guard sample.count >= 3 else { return nil }
        return Double(sample.filter { haystack.contains($0) }.count) / Double(sample.count)
    }

    /// 같은 노래로 볼 만큼 가사가 맞는가: 앞쪽 줄의 60% 이상이 기준 가사에 있다.
    public static func textAgrees(_ lrc: String, with reference: String) -> Bool {
        (agreement(lrc, with: reference) ?? 0) >= 0.6
    }

    /// 이름 비교: 대소문자·띄어쓰기·문장부호를 뺀 글자로 같거나, 짧은 쪽이 긴 쪽의 절반 이상이면서 그 안에 들어 있으면 같다고 본다.
    /// ("NewJeans 'OMG'" ≈ "NewJeans OMG", "Propose" ≈ "Propose (Deluxe)", "청혼" ≠ "청혼하지 않을 이유를 못 찾았어")
    static func sameName(_ lhs: String, _ rhs: String) -> Bool {
        let a = letters(lhs), b = letters(rhs)
        guard !a.isEmpty, !b.isEmpty else { return false }
        if a == b { return true }
        let (short, long) = a.count <= b.count ? (a, b) : (b, a)
        return short.count >= 2 && short.count * 2 >= long.count && long.contains(short)
    }

    static func letters(_ text: String) -> String {
        String(text.precomposedStringWithCanonicalMapping.lowercased().filter { $0.isLetter || $0.isNumber })
    }

    fileprivate static func length(_ record: [String: Any]) -> Double {
        (record["duration"] as? NSNumber)?.doubleValue ?? 0
    }

    // MARK: Requests

    private func request(_ path: String, _ query: [URLQueryItem]) async throws -> (Data, Int) {
        var components = URLComponents(url: Self.base.appendingPathComponent(path), resolvingAgainstBaseURL: false)!
        components.queryItems = query
        var request = URLRequest(url: components.url!)
        request.setValue(Self.userAgent, forHTTPHeaderField: "User-Agent")
        request.httpShouldHandleCookies = false
        request.timeoutInterval = 10
        let (data, response) = try await URLSession.shared.data(for: request)
        return (data, (response as? HTTPURLResponse)?.statusCode ?? 0)
    }

    private func fetchRecord(_ path: String, _ query: [URLQueryItem]) async throws -> [String: Any]? {
        let (data, status) = try await request(path, query)
        guard status == 200 else { return nil }
        return try JSONSerialization.jsonObject(with: data) as? [String: Any]
    }

    private func fetchList(_ path: String, _ query: [URLQueryItem]) async throws -> [[String: Any]]? {
        let (data, status) = try await request(path, query)
        guard status == 200 else { return nil }
        return try JSONSerialization.jsonObject(with: data) as? [[String: Any]]
    }

    // MARK: Parsing

    static func lyrics(from record: [String: Any]) -> Lyrics? {
        guard let lrc = record["syncedLyrics"] as? String, !lrc.isEmpty else { return nil }
        let lines = parseLRC(lrc)
        guard !lines.isEmpty else { return nil }
        return Lyrics(lines: lines, isSynced: true, source: "싱크 가사: LRCLIB")
    }

    /// "[mm:ss.xx] 가사" (한 줄에 시각이 여러 개일 수도 있다) → 시작 순으로 정렬, 끝 = 다음 줄 시작
    public static func parseLRC(_ text: String) -> [LyricLine] {
        var timed: [(Double, String)] = []
        let pattern = try! NSRegularExpression(pattern: #"\[(\d{1,2}):(\d{2})(?:[.:](\d{1,3}))?\]"#)
        for rawLine in text.components(separatedBy: .newlines) {
            let range = NSRange(rawLine.startIndex..., in: rawLine)
            let matches = pattern.matches(in: rawLine, range: range)
            guard let last = matches.last else { continue }
            let lyric = String(rawLine[Range(last.range, in: rawLine)!.upperBound...]).trimmingCharacters(in: .whitespaces)
            for match in matches {
                func group(_ i: Int) -> String? {
                    Range(match.range(at: i), in: rawLine).map { String(rawLine[$0]) }
                }
                let minutes = Double(group(1) ?? "0") ?? 0
                let seconds = Double(group(2) ?? "0") ?? 0
                let fraction = group(3).map { Double("0." + $0) ?? 0 } ?? 0
                timed.append((minutes * 60 + seconds + fraction, lyric))
            }
        }
        timed.sort { $0.0 < $1.0 }
        return timed.enumerated().map { index, entry in
            let end = index + 1 < timed.count ? timed[index + 1].0 : nil
            return LyricLine(id: index, text: entry.1, start: entry.0, end: end)
        }
    }

    /// YouTube 제목의 꼬리표 정리: "(feat. X)", "[MV]", "(Official Audio)" 등
    static func clean(_ title: String) -> String {
        var result = title
        let patterns = [#"\s*[\(\[][^\)\]]*(official|audio|video|lyric|mv|m/v|visualizer|live|remaster)[^\)\]]*[\)\]]"#,
                        #"\s*[\(\[]\s*(feat|ft|with)\.?[^\)\]]*[\)\]]"#]
        for pattern in patterns {
            result = result.replacingOccurrences(of: pattern, with: "", options: [.regularExpression, .caseInsensitive])
        }
        return result.trimmingCharacters(in: .whitespaces)
    }

    /// "ILLIT, 다른 사람" / "아티스트 & 아티스트" → 첫 아티스트
    static func cleanArtist(_ artist: String) -> String {
        let separators = [", ", " & ", " x ", " X ", " 및 "]
        var result = artist
        for separator in separators {
            if let range = result.range(of: separator) { result = String(result[..<range.lowerBound]) }
        }
        return result.trimmingCharacters(in: .whitespaces)
    }
}
