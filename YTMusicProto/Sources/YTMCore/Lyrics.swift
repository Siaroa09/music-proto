import Foundation

/// 가사 한 줄. 시간 정보가 있으면 `start`/`end`(초)가 채워진다.
public struct LyricLine: Identifiable, Hashable, Sendable {
    public let id: Int
    public var text: String
    public var start: Double?
    public var end: Double?

    public init(id: Int, text: String, start: Double? = nil, end: Double? = nil) {
        self.id = id
        self.text = text
        self.start = start
        self.end = end
    }
}

public struct Lyrics: Sendable, Equatable {
    public var lines: [LyricLine]
    /// 모든 줄에 시간이 있으면 true (노래에 맞춰 넘어갈 수 있다)
    public var isSynced: Bool
    /// 예: "출처: LyricFind"
    public var source: String?

    public init(lines: [LyricLine], isSynced: Bool, source: String?) {
        self.lines = lines
        self.isSynced = isSynced
        self.source = source
    }

    /// `time`(초)에 불러야 하는 줄의 위치. 첫 줄 전이면 nil. (이분 탐색)
    public func lineIndex(at time: Double) -> Int? {
        guard isSynced, let first = lines.first?.start, time >= first else { return nil }
        var low = 0, high = lines.count - 1
        while low < high {
            let mid = (low + high + 1) / 2
            if (lines[mid].start ?? 0) <= time { low = mid } else { high = mid - 1 }
        }
        return low
    }
}

/// 화면에 늘어놓을 가사 행: 가사 줄 + 간주(전주·중간 간주·빈 줄) 자리.
/// LRC는 줄의 시작 시각만 있어서, 줄을 다 부르는 시간을 글자 수로 어림해 그 뒤로 길게 비면 간주로 본다.
public struct LyricTimeline: Sendable, Equatable {
    public enum Row: Sendable, Equatable, Identifiable {
        case line(LyricLine)
        /// 간주 구간 [start, end). id는 가사 줄 id와 겹치지 않게 음수.
        case interlude(id: Int, start: Double, end: Double)

        public var id: Int {
            switch self {
            case let .line(line): line.id
            case let .interlude(id, _, _): id
            }
        }

        public var start: Double? {
            switch self {
            case let .line(line): line.start
            case let .interlude(_, start, _): start
            }
        }
    }

    public let rows: [Row]
    public let isSynced: Bool

    /// 첫 가사가 이보다 늦게 시작하면 전주 표시를 단다 (초)
    static let introThreshold = 5.0
    /// 줄을 다 부른 뒤 다음 줄까지 이만큼 비면 간주 (초)
    static let gapThreshold = 6.0

    /// - Parameter interludes: false면 간주 행을 만들지 않는다 (설정의 "간주 표시").
    public init(_ lyrics: Lyrics, interludes: Bool = true) {
        isSynced = lyrics.isSynced
        guard lyrics.isSynced else {
            rows = lyrics.lines.map(Row.line)
            return
        }
        let lines = lyrics.lines
        var rows: [Row] = []
        var nextId = -1
        func interlude(_ start: Double, _ end: Double) {
            guard interludes else { return }
            rows.append(.interlude(id: nextId, start: start, end: end))
            nextId -= 1
        }

        if let first = lines.first, !Self.isBlank(first), let start = first.start, start >= Self.introThreshold {
            interlude(0, start)
        }
        for (index, line) in lines.enumerated() {
            let start = line.start ?? 0
            let next = index + 1 < lines.count ? lines[index + 1] : nil
            if Self.isBlank(line) {
                // 빈 줄(♪)은 다음 줄까지가 간주. 너무 짧으면 그냥 뺀다.
                if let nextStart = next?.start, nextStart - start >= 3 { interlude(start, nextStart) }
                continue
            }
            rows.append(.line(line))
            guard let next, !Self.isBlank(next), let nextStart = next.start else { continue }
            let end = start + Self.singingTime(line.text)
            if nextStart - end >= Self.gapThreshold { interlude(end, nextStart) }
        }
        self.rows = rows
    }

    /// `time`에 켜져야 할 행의 위치: 시작 시각이 time 이하인 마지막 행. 첫 행 전이면 nil.
    public func activeRow(at time: Double) -> Int? {
        guard isSynced else { return nil }
        var low = 0, high = rows.count - 1, found: Int?
        while low <= high {
            let mid = (low + high) / 2
            if (rows[mid].start ?? 0) <= time {
                found = mid
                low = mid + 1
            } else {
                high = mid - 1
            }
        }
        return found
    }

    static func isBlank(_ line: LyricLine) -> Bool {
        let text = line.text.trimmingCharacters(in: .whitespaces)
        return text.isEmpty || text == "♪" || text == "♫" || text == "…"
    }

    /// 한 줄을 부르는 데 걸리는 시간 어림 (글자당 0.3초, 2.5…7초)
    static func singingTime(_ text: String) -> Double {
        let letters = text.filter { !$0.isWhitespace }.count
        return min(max(Double(letters) * 0.3, 2.5), 7)
    }
}

/// 가사 응답 파서 (ytmusicapi get_lyrics와 같은 경로)
public enum LyricsParser {
    /// 모바일 클라이언트(ANDROID_MUSIC) 응답의 시간 가사, 없으면 일반 가사
    public static func parse(_ data: Data) throws -> Lyrics? {
        let root = try JSONSerialization.jsonObject(with: data)

        if let lyricsData = dig(root, "contents", "elementRenderer", "newElement", "type", "componentType",
                                "model", "timedLyricsModel", "lyricsData"),
           let raw = dig(lyricsData, "timedLyricsData") as? [Any], !raw.isEmpty {
            var lines: [LyricLine] = []
            var allTimed = true
            for (index, item) in raw.enumerated() {
                let text = dig(item, "lyricLine") as? String ?? ""
                let start = milliseconds(dig(item, "cueRange", "startTimeMilliseconds"))
                let end = milliseconds(dig(item, "cueRange", "endTimeMilliseconds"))
                if start == nil { allTimed = false }
                let id = (dig(item, "cueRange", "metadata", "id") as? NSNumber)?.intValue
                    ?? Int(dig(item, "cueRange", "metadata", "id") as? String ?? "") ?? index
                lines.append(LyricLine(id: id, text: text, start: start, end: end))
            }
            return Lyrics(lines: lines, isSynced: allTimed, source: dig(lyricsData, "sourceMessage") as? String)
        }

        // 일반 가사: contents.sectionListRenderer.contents[0].musicDescriptionShelfRenderer.description
        let shelf = dig(root, "contents", "sectionListRenderer", "contents", 0, "musicDescriptionShelfRenderer")
        let text = joinRuns(dig(shelf, "description", "runs"))
        guard !text.isEmpty else { return nil }
        let source = joinRuns(dig(shelf, "footer", "runs")).nonEmpty ?? joinRuns(dig(shelf, "runs")).nonEmpty
        let lines = text.components(separatedBy: "\n").enumerated().map { LyricLine(id: $0.offset, text: $0.element) }
        return Lyrics(lines: lines, isSynced: false, source: source)
    }

    private static func milliseconds(_ raw: Any?) -> Double? {
        if let number = raw as? NSNumber { return number.doubleValue / 1000 }
        if let string = raw as? String, let value = Double(string) { return value / 1000 }
        return nil
    }
}

/// 검색창 아래 추천: 검색어 몇 개 + 곡·아티스트 같은 바로가기
public struct SearchSuggestions: Sendable {
    public var queries: [String]
    public var items: [MediaItem]

    public init(queries: [String] = [], items: [MediaItem] = []) {
        self.queries = queries
        self.items = items
    }

    public var isEmpty: Bool { queries.isEmpty && items.isEmpty }

    /// `music/get_search_suggestions` 응답: contents[0]은 검색어, contents[1]은 항목(있으면)
    public static func parse(_ data: Data) throws -> SearchSuggestions {
        let root = try JSONSerialization.jsonObject(with: data)
        var result = SearchSuggestions()
        for section in dig(root, "contents") as? [Any] ?? [] {
            for entry in dig(section, "searchSuggestionsSectionRenderer", "contents") as? [Any] ?? [] {
                if let renderer = dig(entry, "searchSuggestionRenderer") ?? dig(entry, "historySuggestionRenderer") {
                    let query = dig(renderer, "navigationEndpoint", "searchEndpoint", "query") as? String
                        ?? joinRuns(dig(renderer, "suggestion", "runs"))
                    if !query.isEmpty { result.queries.append(query) }
                } else if let item = BrowseParser.item(from: entry) {
                    result.items.append(item)
                }
            }
        }
        return result
    }
}

extension String {
    var nonEmpty: String? { isEmpty ? nil : self }
}
