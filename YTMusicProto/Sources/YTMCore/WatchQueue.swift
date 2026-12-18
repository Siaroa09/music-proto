import Foundation

/// "재생" 버튼이 여는 대상. `next` 엔드포인트에 그대로 보낸다.
public struct PlayTarget: Hashable, Sendable {
    public var videoId: String?
    public var playlistId: String?
    public var params: String?

    public init(videoId: String? = nil, playlistId: String? = nil, params: String? = nil) {
        self.videoId = videoId
        self.playlistId = playlistId
        self.params = params
    }
}

/// 같은 곡의 다른 버전 (노래 ↔ 뮤직비디오). YouTube Music의 "노래 / 동영상" 전환에 쓰인다.
public struct AlternateVersion: Hashable, Sendable {
    public var videoId: String
    public var isVideo: Bool
    public var thumbnailURL: URL?
    public var thumbnailAspect: Double
    /// 이 버전의 재생 위치 = 원래 버전 위치 + offset (초)
    public var offset: Double

    public init(videoId: String, isVideo: Bool, thumbnailURL: URL?, thumbnailAspect: Double, offset: Double) {
        self.videoId = videoId
        self.isVideo = isVideo
        self.thumbnailURL = thumbnailURL
        self.thumbnailAspect = thumbnailAspect
        self.offset = offset
    }
}

/// 재생목록(다음 트랙) 한 줄
public struct QueueTrack: Identifiable, Hashable, Sendable {
    /// 같은 곡이 큐에 두 번 들어올 수 있어서 videoId와 별개로 둔다.
    public let id = UUID()
    public var videoId: String
    public var title: String
    public var artist: String
    public var album: String?
    public var thumbnailURL: URL?
    /// "3:41"
    public var length: String?
    public var playlistId: String?
    public var index: Int?
    /// 썸네일 가로/세로 비율. 노래(ATV)는 1, 뮤직비디오는 16:9(≈1.78)
    public var thumbnailAspect: Double
    /// 뮤직비디오·사용자 영상이면 true (영상 보기 가능)
    public var isVideo: Bool
    /// 같은 곡의 다른 버전 (노래면 뮤직비디오, 뮤직비디오면 노래)
    public var alternate: AlternateVersion?

    /// 영상 보기에 쓸 버전의 videoId (이 곡이 영상이면 자신, 아니면 짝꿍 뮤직비디오)
    public var videoVersionId: String? {
        if isVideo { return videoId }
        if let alternate, alternate.isVideo { return alternate.videoId }
        return nil
    }

    public init(
        videoId: String, title: String, artist: String, album: String? = nil, thumbnailURL: URL? = nil,
        length: String? = nil, playlistId: String? = nil, index: Int? = nil,
        thumbnailAspect: Double = 1, isVideo: Bool = false
    ) {
        self.videoId = videoId
        self.title = title
        self.artist = artist
        self.album = album
        self.thumbnailURL = thumbnailURL
        self.length = length
        self.playlistId = playlistId
        self.index = index
        self.thumbnailAspect = thumbnailAspect
        self.isVideo = isVideo
    }
}

/// `next` 응답: 재생할 곡 목록과 지금 곡 위치
public struct WatchQueue: Sendable {
    public var title: String?
    public var playlistId: String?
    public var tracks: [QueueTrack]
    /// 응답에서 `selected: true`인 곡 (처음 재생할 곡)
    public var selectedIndex: Int?
    /// 라디오처럼 끝없이 이어지는 큐의 다음 묶음
    public var continuation: String?

    public init(title: String? = nil, playlistId: String? = nil, tracks: [QueueTrack] = [],
                selectedIndex: Int? = nil, continuation: String? = nil) {
        self.title = title
        self.playlistId = playlistId
        self.tracks = tracks
        self.selectedIndex = selectedIndex
        self.continuation = continuation
    }
}

/// `next` 응답 파서. 경로는 ytmusicapi mixins/watch.py, parsers/watch.py를 따른다.
public enum WatchParser {
    /// `next` 응답의 탭 중 가사 탭(MUSIC_PAGE_TYPE_TRACK_LYRICS)의 browseId ("MPLY…")
    public static func lyricsBrowseId(_ data: Data) throws -> String? {
        let root = try JSONSerialization.jsonObject(with: data)
        let tabs = dig(root, "contents", "singleColumnMusicWatchNextResultsRenderer", "tabbedRenderer",
                       "watchNextTabbedResultsRenderer", "tabs") as? [Any] ?? []
        for tab in tabs {
            guard dig(tab, "tabRenderer", "unselectable") == nil,
                  let endpoint = dig(tab, "tabRenderer", "endpoint", "browseEndpoint"),
                  dig(endpoint, "browseEndpointContextSupportedConfigs", "browseEndpointContextMusicConfig",
                      "pageType") as? String == "MUSIC_PAGE_TYPE_TRACK_LYRICS"
            else { continue }
            return dig(endpoint, "browseId") as? String
        }
        return nil
    }

    public static func parse(_ data: Data) throws -> WatchQueue {
        let root = try JSONSerialization.jsonObject(with: data)

        let panel = dig(root, "contents", "singleColumnMusicWatchNextResultsRenderer", "tabbedRenderer",
                        "watchNextTabbedResultsRenderer", "tabs", 0, "tabRenderer", "content",
                        "musicQueueRenderer", "content", "playlistPanelRenderer")
            ?? dig(root, "continuationContents", "playlistPanelContinuation")

        var queue = WatchQueue()
        queue.title = dig(panel, "title") as? String
        queue.playlistId = dig(panel, "playlistId") as? String
        queue.continuation = dig(panel, "continuations", 0, "nextRadioContinuationData", "continuation") as? String
            ?? dig(panel, "continuations", 0, "nextContinuationData", "continuation") as? String

        for raw in dig(panel, "contents") as? [Any] ?? [] {
            let renderer = dig(raw, "playlistPanelVideoRenderer")
                ?? dig(raw, "playlistPanelVideoWrapperRenderer", "primaryRenderer", "playlistPanelVideoRenderer")
            guard let r = renderer as? [String: Any], var track = track(from: r) else { continue }
            // 노래 ↔ 뮤직비디오 짝꿍 (playlistPanelVideoWrapperRenderer.counterpart)
            if let counterpart = dig(raw, "playlistPanelVideoWrapperRenderer", "counterpart", 0),
               let alt = dig(counterpart, "counterpartRenderer", "playlistPanelVideoRenderer") as? [String: Any],
               let altTrack = self.track(from: alt) {
                let primaryStart = milliseconds(dig(counterpart, "segmentMap", "segment", 0, "primaryVideoStartTimeMilliseconds"))
                let altStart = milliseconds(dig(counterpart, "segmentMap", "segment", 0, "counterpartVideoStartTimeMilliseconds"))
                track.alternate = AlternateVersion(
                    videoId: altTrack.videoId, isVideo: altTrack.isVideo, thumbnailURL: altTrack.thumbnailURL,
                    thumbnailAspect: altTrack.thumbnailAspect, offset: altStart - primaryStart
                )
            }
            if (r["selected"] as? Bool) == true { queue.selectedIndex = queue.tracks.count }
            queue.tracks.append(track)
        }
        return queue
    }

    private static func milliseconds(_ raw: Any?) -> Double {
        if let number = raw as? NSNumber { return number.doubleValue / 1000 }
        if let string = raw as? String, let value = Double(string) { return value / 1000 }
        return 0
    }

    private static func track(from r: [String: Any]) -> QueueTrack? {
        guard let videoId = r["videoId"] as? String ?? dig(r, "navigationEndpoint", "watchEndpoint", "videoId") as? String,
              let title = dig(r, "title", "runs", 0, "text") as? String
        else { return nil }

        // longBylineText: "아티스트 • 앨범 • 2024" — 구분자(" • ")로 나눈다.
        let byline = joinRuns(dig(r, "longBylineText", "runs"))
        let parts = byline.components(separatedBy: " • ").filter { !$0.isEmpty }
        let artist = parts.first ?? joinRuns(dig(r, "shortBylineText", "runs"))
        let album = parts.count >= 2 && Int(parts[1]) == nil ? parts[1] : nil

        let endpoint = dig(r, "navigationEndpoint", "watchEndpoint")
        let videoType = dig(endpoint, "watchEndpointMusicSupportedConfigs", "watchEndpointMusicConfig", "musicVideoType") as? String
        let isVideo = videoType != nil && videoType != "MUSIC_VIDEO_TYPE_ATV" && videoType != "MUSIC_VIDEO_TYPE_PODCAST_EPISODE"
        // 가장 큰 썸네일의 실제 비율 (영상은 16:9, 노래는 1:1)
        var aspect = 1.0
        if let largest = (dig(r, "thumbnail", "thumbnails") as? [[String: Any]])?.last,
           let width = (largest["width"] as? NSNumber)?.doubleValue, let height = (largest["height"] as? NSNumber)?.doubleValue,
           width > 0, height > 0 {
            aspect = min(max(width / height, 1), 16.0 / 9.0)
        }
        return QueueTrack(
            videoId: videoId,
            title: title,
            artist: artist,
            album: album,
            thumbnailURL: bestThumbnail(dig(r, "thumbnail", "thumbnails")),
            length: dig(r, "lengthText", "runs", 0, "text") as? String,
            playlistId: dig(endpoint, "playlistId") as? String,
            index: (dig(endpoint, "index") as? NSNumber)?.intValue,
            thumbnailAspect: aspect,
            isVideo: isVideo
        )
    }
}
