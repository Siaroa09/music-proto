import Foundation
import YTMCore

// 사용법
//   swift run ytm-probe                 # 비로그인 홈을 받아서 선반 목록 출력
//   swift run ytm-probe --file x.json   # 저장해 둔 응답(YTM_DUMP_DIR)을 파싱만
//   swift run ytm-probe --hash SAPISID  # Authorization 헤더 값 예시 출력
//   swift run ytm-probe --hash SAPISID 1797424184   # 같은 값을 정해 둔 Unix 초로 (C# 포트와 비교용)
//   swift run ytm-probe --canonical x.json          # 파싱 결과 전체를 정렬된 JSON으로 (C# 포트와 바이트 비교용)
//   swift run ytm-probe --lyrics "곡명" "아티스트" "앨범" 263 [기준가사.txt]   # LRCLIB 싱크 가사 찾기 (앨범 모르면 -)
//   swift run ytm-probe --genie "곡명" "아티스트" [길이|-] [기준가사.txt]   # 지니 시간 가사 찾기
//   swift run ytm-probe --lyrics-pick r.json "곡명" "아티스트" "앨범" 263 [기준가사.txt]  # 저장한 q 검색 결과에서 고르기

let arguments = Array(CommandLine.arguments.dropFirst())

func value(after flag: String) -> String? {
    guard let index = arguments.firstIndex(of: flag), arguments.indices.contains(index + 1) else { return nil }
    return arguments[index + 1]
}

func printPage(_ page: BrowsePage) {
    if let title = page.title { print("페이지 제목: \(title)") }
    switch page.header {
    case let .artist(a)?:
        print("아티스트 머리: \(a.name) | 배너=\(a.bannerURL != nil) 사진=\(a.avatarURL != nil) | \(a.subscribers ?? "-") | \(a.monthlyListeners ?? "-") | 셔플=\(a.shuffle?.playlistId ?? "-") 믹스=\(a.radio?.playlistId ?? "-")")
    case let .collection(c)?:
        print("목록 머리: \(c.title) | \(c.subtitle) | \(c.stats ?? "-") | 만든이=\(c.owner ?? "-")→\(c.ownerEndpoint?.browseId ?? "-") | 앨범=\(c.isAlbum) | 재생=\(c.play?.playlistId ?? "-") 셔플=\(c.shuffle?.playlistId ?? "-") | 설명=\(c.description?.prefix(30) ?? "-")")
    case nil: break
    }
    if !page.appendedItems.isEmpty { print("덧붙일 곡 \(page.appendedItems.count)개") }
    if let message = page.message { print("안내 문구: \(message)") }
    if !page.chips.isEmpty { print("칩: " + page.chips.map(\.title).joined(separator: ", ")) }
    if page.backgroundURL != nil { print("배경 이미지: 있음") }
    print("선반 \(page.shelves.count)개, 이어받기: \(page.continuation.map { "\($0)".prefix(40) + "…" } ?? "없음")")
    for shelf in page.shelves {
        let strap = shelf.strapline.map { "[\($0)] " } ?? ""
        print("\n■ \(strap)\(shelf.title) (\(shelf.items.count)) layout=\(shelf.layout) avatar=\(shelf.headerThumbnailURL != nil) more=\(shelf.more?.browseId ?? "-")")
        for item in shelf.items.prefix(3) {
            let play = item.play.map { "  ▶ v=\($0.videoId ?? "-") list=\($0.playlistId ?? "-")" } ?? "  ▶ 없음"
            print("  - [\(item.kind.rawValue)/\(item.shape)] \(item.title) — \(item.subtitle) | by=\(item.byline ?? "-") album=\(item.album ?? "-") ⏱\(item.duration ?? "-") thumb=\(item.thumbnailURL != nil)\(item.endpoint.map { "  → \($0.browseId)" } ?? "")\(play)")
        }
    }
}


// MARK: - --canonical: 파싱 결과 전체를 결정적인 JSON으로 (C# 포트와 바이트 단위로 비교)
// 키는 ASCII 정렬, 들여쓰기 2칸, 없는 값은 null. Double은 IEEE 비트(16진 16자리)로 적어 서식 차이를 없앤다.
// UUID(id)는 실행마다 달라서 뺀다. 같은 형식의 C# 쪽: YTMusicWin/src/YTMusic.Probe/Canonical.cs

indirect enum CJ {
    case null
    case bool(Bool)
    case int(Int)
    case double(Double)
    case string(String)
    case array([CJ])
    case object([String: CJ])
}

func cj(_ value: String?) -> CJ { value.map(CJ.string) ?? .null }
func cj(_ value: Int?) -> CJ { value.map(CJ.int) ?? .null }
func cj(_ value: Double?) -> CJ { value.map(CJ.double) ?? .null }
func cj(_ value: URL?) -> CJ { value.map { .string($0.absoluteString) } ?? .null }

func cjKind(_ kind: MediaKind) -> CJ {
    switch kind {
    case .song: .string("song")
    case .video: .string("video")
    case .album: .string("album")
    case .playlist: .string("playlist")
    case .artist: .string("artist")
    case .episode: .string("episode")
    case .podcast: .string("podcast")
    case .navigation: .string("navigation")
    case .other: .string("other")
    }
}

func cjShape(_ shape: ThumbnailShape) -> CJ {
    switch shape {
    case .square: .string("square")
    case .wide: .string("wide")
    case .circle: .string("circle")
    }
}

func cjLayout(_ layout: ShelfLayout) -> CJ {
    switch layout {
    case .carousel: .object(["kind": .string("carousel"), "rows": .null])
    case let .rowCarousel(rows): .object(["kind": .string("rowCarousel"), "rows": .int(rows)])
    case .list: .object(["kind": .string("list"), "rows": .null])
    case .grid: .object(["kind": .string("grid"), "rows": .null])
    case .topResult: .object(["kind": .string("topResult"), "rows": .null])
    case .tracks: .object(["kind": .string("tracks"), "rows": .null])
    }
}

func cjEndpoint(_ endpoint: BrowseEndpoint?) -> CJ {
    guard let endpoint else { return .null }
    return .object([
        "browseId": .string(endpoint.browseId),
        "params": cj(endpoint.params),
        "query": cj(endpoint.query),
        "isSearch": .bool(endpoint.isSearch),
        "isInAppPage": .bool(endpoint.isInAppPage),
        "playlistId": cj(endpoint.playlistId),
    ])
}

func cjPlay(_ play: PlayTarget?) -> CJ {
    guard let play else { return .null }
    return .object(["videoId": cj(play.videoId), "playlistId": cj(play.playlistId), "params": cj(play.params)])
}

func cjItem(_ item: MediaItem) -> CJ {
    .object([
        "title": .string(item.title),
        "subtitle": .string(item.subtitle),
        "thumbnailURL": cj(item.thumbnailURL),
        "kind": cjKind(item.kind),
        "shape": cjShape(item.shape),
        "videoId": cj(item.videoId),
        "browseId": cj(item.browseId),
        "playlistId": cj(item.playlistId),
        "endpoint": cjEndpoint(item.endpoint),
        "stripeColor": cj(item.stripeColor.map { Int($0) }),
        "iconType": cj(item.iconType),
        "play": cjPlay(item.play),
        "byline": cj(item.byline),
        "album": cj(item.album),
        "duration": cj(item.duration),
        "playsOnClick": .bool(item.playsOnClick),
        "webURL": cj(item.webURL),
    ])
}

func cjShelf(_ shelf: HomeShelf) -> CJ {
    .object([
        "title": .string(shelf.title),
        "strapline": cj(shelf.strapline),
        "headerThumbnailURL": cj(shelf.headerThumbnailURL),
        "layout": cjLayout(shelf.layout),
        "items": .array(shelf.items.map(cjItem)),
        "more": cjEndpoint(shelf.more),
    ])
}

func cjHeader(_ header: PageHeader?) -> CJ {
    switch header {
    case nil:
        return .null
    case let .artist(a)?:
        return .object(["kind": .string("artist"), "artist": .object([
            "name": .string(a.name),
            "bannerURL": cj(a.bannerURL),
            "avatarURL": cj(a.avatarURL),
            "subscribers": cj(a.subscribers),
            "monthlyListeners": cj(a.monthlyListeners),
            "description": cj(a.description),
            "shuffle": cjPlay(a.shuffle),
            "radio": cjPlay(a.radio),
        ])])
    case let .collection(c)?:
        return .object(["kind": .string("collection"), "collection": .object([
            "title": .string(c.title),
            "subtitle": .string(c.subtitle),
            "stats": cj(c.stats),
            "owner": cj(c.owner),
            "ownerEndpoint": cjEndpoint(c.ownerEndpoint),
            "ownerThumbnailURL": cj(c.ownerThumbnailURL),
            "description": cj(c.description),
            "thumbnailURL": cj(c.thumbnailURL),
            "play": cjPlay(c.play),
            "shuffle": cjPlay(c.shuffle),
            "isAlbum": .bool(c.isAlbum),
            "playlistId": cj(c.playlistId),
        ])])
    }
}

func cjContinuation(_ continuation: BrowseContinuation?) -> CJ {
    switch continuation {
    case nil: .null
    case let .legacy(token)?: .object(["kind": .string("legacy"), "token": .string(token)])
    case let .command(token)?: .object(["kind": .string("command"), "token": .string(token)])
    }
}

func cjPage(_ page: BrowsePage) -> CJ {
    .object([
        "title": cj(page.title),
        "header": cjHeader(page.header),
        "appendedItems": .array(page.appendedItems.map(cjItem)),
        "shelves": .array(page.shelves.map(cjShelf)),
        "chips": .array(page.chips.map { .object(["title": .string($0.title), "endpoint": cjEndpoint($0.endpoint), "isSelected": .bool($0.isSelected)]) }),
        "backgroundURL": cj(page.backgroundURL),
        "continuation": cjContinuation(page.continuation),
        "message": cj(page.message),
    ])
}

func cjQueue(_ queue: WatchQueue) -> CJ {
    .object([
        "title": cj(queue.title),
        "playlistId": cj(queue.playlistId),
        "selectedIndex": cj(queue.selectedIndex),
        "continuation": cj(queue.continuation),
        "tracks": .array(queue.tracks.map { t in
            .object([
                "videoId": .string(t.videoId),
                "title": .string(t.title),
                "artist": .string(t.artist),
                "album": cj(t.album),
                "thumbnailURL": cj(t.thumbnailURL),
                "length": cj(t.length),
                "playlistId": cj(t.playlistId),
                "index": cj(t.index),
                "thumbnailAspect": .double(t.thumbnailAspect),
                "isVideo": .bool(t.isVideo),
                "videoVersionId": cj(t.videoVersionId),
                "alternate": t.alternate.map { a in
                    .object([
                        "videoId": .string(a.videoId),
                        "isVideo": .bool(a.isVideo),
                        "thumbnailURL": cj(a.thumbnailURL),
                        "thumbnailAspect": .double(a.thumbnailAspect),
                        "offset": .double(a.offset),
                    ])
                } ?? .null,
            ])
        }),
    ])
}

func cjLine(_ line: LyricLine) -> CJ {
    .object(["id": .int(line.id), "text": .string(line.text), "start": cj(line.start), "end": cj(line.end)])
}

/// 가사 + 간주 타임라인 + 이분 탐색(lineIndex/activeRow)을 정해 둔 시각들에서 찍은 값
func cjLyrics(_ lyrics: Lyrics?) -> CJ {
    guard let lyrics else { return .null }
    let timeline = LyricTimeline(lyrics)
    let lastStart = lyrics.lines.last?.start ?? 0
    let count = Int((lastStart + 2) * 2) + 3
    let grid = (0..<count).map { -1.0 + 0.5 * Double($0) }
    return .object([
        "isSynced": .bool(lyrics.isSynced),
        "plainRows": .int(LyricTimeline(lyrics, interludes: false).rows.count),
        "source": cj(lyrics.source),
        "lines": .array(lyrics.lines.map(cjLine)),
        "lineIndexGrid": .array(grid.map { cj(lyrics.lineIndex(at: $0)) }),
        "timeline": .object([
            "isSynced": .bool(timeline.isSynced),
            "rows": .array(timeline.rows.map { row in
                switch row {
                case let .line(line): .object(["kind": .string("line"), "line": cjLine(line)])
                case let .interlude(id, start, end):
                    .object(["kind": .string("interlude"), "id": .int(id), "start": .double(start), "end": .double(end)])
                }
            }),
            "activeRowGrid": .array(grid.map { cj(timeline.activeRow(at: $0)) }),
            "activeRowAtStarts": .array(timeline.rows.map { row in
                let s = row.start ?? 0
                return .array([cj(timeline.activeRow(at: s - 0.001)), cj(timeline.activeRow(at: s)), cj(timeline.activeRow(at: s + 0.001))])
            }),
        ]),
    ])
}

func cjSuggestions(_ suggestions: SearchSuggestions) -> CJ {
    .object([
        "queries": .array(suggestions.queries.map(CJ.string)),
        "items": .array(suggestions.items.map(cjItem)),
        "isEmpty": .bool(suggestions.isEmpty),
    ])
}

func cjEscape(_ s: String, into out: inout String) {
    out += "\""
    for scalar in s.unicodeScalars {
        switch scalar {
        case "\"": out += "\\\""
        case "\\": out += "\\\\"
        case "\n": out += "\\n"
        case "\r": out += "\\r"
        case "\t": out += "\\t"
        default:
            if scalar.value < 0x20 {
                out += String(format: "\\u%04x", scalar.value)
            } else {
                out.unicodeScalars.append(scalar)
            }
        }
    }
    out += "\""
}

func cjRender(_ value: CJ, _ depth: Int, into out: inout String) {
    let pad = String(repeating: "  ", count: depth + 1)
    let close = String(repeating: "  ", count: depth)
    switch value {
    case .null: out += "null"
    case let .bool(b): out += b ? "true" : "false"
    case let .int(i): out += String(i)
    case let .double(d): out += "\"f:" + String(format: "%016llx", d.bitPattern) + "\""
    case let .string(s): cjEscape(s, into: &out)
    case let .array(list):
        if list.isEmpty { out += "[]"; return }
        out += "[\n"
        for (i, element) in list.enumerated() {
            out += pad
            cjRender(element, depth + 1, into: &out)
            out += i + 1 < list.count ? ",\n" : "\n"
        }
        out += close + "]"
    case let .object(dict):
        if dict.isEmpty { out += "{}"; return }
        out += "{\n"
        let keys = dict.keys.sorted { Array($0.utf8).lexicographicallyPrecedes(Array($1.utf8)) }
        for (i, key) in keys.enumerated() {
            out += pad
            cjEscape(key, into: &out)
            out += ": "
            cjRender(dict[key]!, depth + 1, into: &out)
            out += i + 1 < keys.count ? ",\n" : "\n"
        }
        out += close + "}"
    }
}

/// 파일 이름 앞부분으로 파서를 고른다: next-* → WatchParser, lyrics* → LyricsParser, suggest* → SearchSuggestions,
/// genie-search* → 지니 검색 표, genie-lyrics* → 지니 시간 가사, account* → AccountParser,
/// *.lrc → LRCLibClient.parseLRC, 나머지(browse-*, search-*) → BrowseParser
func canonical(path: String) throws -> String {
    let name = URL(fileURLWithPath: path).lastPathComponent
    let value: CJ
    if name.hasSuffix(".lrc") {
        let lines = LRCLibClient.parseLRC(try String(contentsOfFile: path, encoding: .utf8))
        value = .object(["lyrics": cjLyrics(Lyrics(lines: lines, isSynced: true, source: nil))])
    } else if name.hasPrefix("genie-search") {
        let songs = GenieLyricsClient.parseSearch(try String(contentsOfFile: path, encoding: .utf8))
        value = .object(["songs": .array(songs.map { .object(["id": .string($0.id), "title": .string($0.title),
                                                                "artist": .string($0.artist), "album": .string($0.album)]) })])
    } else if name.hasPrefix("genie-lyrics") {
        let lines = GenieLyricsClient.parseLyrics(try String(contentsOfFile: path, encoding: .utf8))
        value = .object(["lyrics": cjLyrics(lines.map { Lyrics(lines: $0, isSynced: true, source: "싱크 가사: 지니") })])
    } else if name.hasPrefix("account") {
        let info = try AccountParser.parse(Data(contentsOf: URL(fileURLWithPath: path)))
        value = info.map { .object(["name": .string($0.name), "handle": cj($0.handle), "photo": cj($0.photoURL)]) } ?? .null
    } else {
        let data = try Data(contentsOf: URL(fileURLWithPath: path))
        if name.hasPrefix("next-") {
            value = .object(["lyricsBrowseId": cj(try WatchParser.lyricsBrowseId(data)), "queue": cjQueue(try WatchParser.parse(data))])
        } else if name.hasPrefix("lyrics") {
            value = .object(["lyrics": cjLyrics(try LyricsParser.parse(data))])
        } else if name.hasPrefix("suggest") {
            value = cjSuggestions(try SearchSuggestions.parse(data))
        } else {
            value = cjPage(try BrowseParser.parse(data))
        }
    }
    var out = ""
    cjRender(value, 0, into: &out)
    return out
}

do {
    if let path = value(after: "--canonical") {
        print(try canonical(path: path))
    } else if let sapisid = value(after: "--hash") {
        // 선택: --hash 다음다음 인자가 Unix 초면 그 시각으로 계산
        let next = arguments.firstIndex(of: "--hash")! + 2
        if arguments.indices.contains(next), let seconds = Double(arguments[next]) {
            print(InnerTubeClient.sapisidHash(sapisid: sapisid, date: Date(timeIntervalSince1970: seconds)))
        } else {
            print(InnerTubeClient.sapisidHash(sapisid: sapisid))
        }
    } else if let path = value(after: "--next-file") {
        let queue = try WatchParser.parse(Data(contentsOf: URL(fileURLWithPath: path)))
        print("큐: \(queue.title ?? "-") list=\(queue.playlistId ?? "-") 곡 \(queue.tracks.count)개, 선택=\(queue.selectedIndex.map(String.init) ?? "-"), 이어받기=\(queue.continuation != nil)")
        for (i, t) in queue.tracks.prefix(6).enumerated() {
            print("  \(i). \(t.title) — \(t.artist) [\(t.album ?? "-")] \(t.length ?? "") thumb=\(t.thumbnailURL != nil)")
        }
    } else if let id = value(after: "--browse") {
        // 비로그인으로 browse 응답을 받아 YTM_DUMP_DIR에 저장하고 파싱 결과를 출력
        printPage(try await InnerTubeClient(credentials: nil).browse(BrowseEndpoint(browseId: id)))
    } else if let path = value(after: "--lyrics-pick") {
        // 저장해 둔 LRCLIB 검색 결과에서 다른 이름으로 올라간 같은 곡 고르기 (네트워크 없음)
        // --lyrics-pick results.json "곡명" "아티스트" ["앨범"|-] 길이(초) [기준가사.txt]
        let rest = Array(arguments.drop { $0 != "--lyrics-pick" }.dropFirst(2))
        let results = try JSONSerialization.jsonObject(with: Data(contentsOf: URL(fileURLWithPath: path))) as? [[String: Any]] ?? []
        let reference = rest.count > 4 ? try String(contentsOfFile: rest[4], encoding: .utf8) : nil
        let pick = LRCLibClient.renamedMatch(results, title: rest[0], artist: rest[1], album: rest[2] == "-" ? nil : rest[2],
                                             duration: Double(rest[3]) ?? 0, reference: reference)
        print(pick.map { "고름: \($0["trackName"] as? String ?? "-") / \($0["artistName"] as? String ?? "-") / \($0["albumName"] as? String ?? "-")" } ?? "고른 것 없음")
    } else if let title = value(after: "--genie") {
        // 지니 시간 가사 찾기: --genie "곡명" "아티스트" [길이(초)|-] [기준가사.txt]
        let rest = Array(arguments.drop { $0 != "--genie" }.dropFirst(2))
        let artist = rest.first ?? ""
        let duration = rest.count > 1 ? Double(rest[1]) : nil
        let referenceText = rest.count > 2 ? try? String(contentsOfFile: rest[2], encoding: .utf8) : nil
        let reference: (@Sendable () async -> String?)? = referenceText.map { text in { @Sendable in text } }
        if let lyrics = try await GenieLyricsClient().syncedLyrics(title: title, artist: artist, duration: duration,
                                                                   reference: reference) {
            print("싱크 가사 \(lyrics.lines.count)줄 (\(lyrics.source ?? "-")), 마지막 \(String(format: "%.1f", lyrics.lines.last?.start ?? 0))초")
            for line in lyrics.lines.prefix(3) { print(String(format: "%7.2f  ", line.start ?? 0) + line.text) }
        } else {
            print("싱크 가사 없음")
        }
    } else if let title = value(after: "--lyrics") {
        // LRCLIB 싱크 가사 찾기: --lyrics "곡명" "아티스트" ["앨범"|-] [길이(초)] [기준가사.txt]
        let rest = Array(arguments.drop { $0 != "--lyrics" }.dropFirst(2))
        let artist = rest.first ?? ""
        let album = rest.count > 1 && rest[1] != "-" ? rest[1] : nil
        let duration = rest.count > 2 ? Double(rest[2]) : nil
        let referencePath = rest.count > 3 ? rest[3] : nil
        let referenceText = referencePath.flatMap { try? String(contentsOfFile: $0, encoding: .utf8) }
        let reference: (@Sendable () async -> String?)? = referenceText.map { text in { @Sendable in text } }
        if let lyrics = try await LRCLibClient().syncedLyrics(title: title, artist: artist, album: album, duration: duration,
                                                              reference: reference) {
            print("싱크 가사 \(lyrics.lines.count)줄 (\(lyrics.source ?? "-"))")
            for line in lyrics.lines.prefix(3) { print(String(format: "%7.2f  ", line.start ?? 0) + line.text) }
        } else {
            print("싱크 가사 없음")
        }
    } else if let path = value(after: "--lrc") {
        // LRC 파일의 간주 자리 확인
        let text = try String(contentsOfFile: path, encoding: .utf8)
        let lines = LRCLibClient.parseLRC(text)
        let timeline = LyricTimeline(Lyrics(lines: lines, isSynced: true, source: nil))
        for row in timeline.rows {
            switch row {
            case let .line(line): print(String(format: "%7.2f  ", line.start ?? 0) + line.text)
            case let .interlude(_, start, end): print(String(format: "%7.2f  ··· 간주 %.1f초", start, end - start))
            }
        }
    } else if let path = value(after: "--file") {
        printPage(try BrowseParser.parse(Data(contentsOf: URL(fileURLWithPath: path))))
    } else {
        printPage(try await InnerTubeClient(credentials: nil).home())
    }
} catch {
    print("오류: \(error.localizedDescription)")
    exit(1)
}
