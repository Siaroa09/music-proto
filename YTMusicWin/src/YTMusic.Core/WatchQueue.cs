using System.Text.Json;
using static YTMusic.Core.JsonPath;

namespace YTMusic.Core;

/// <summary>"재생" 버튼이 여는 대상. `next` 엔드포인트에 그대로 보낸다.</summary>
public sealed record PlayTarget(string? VideoId = null, string? PlaylistId = null, string? Params = null);

/// <summary>같은 곡의 다른 버전 (노래 ↔ 뮤직비디오). YouTube Music의 "노래 / 동영상" 전환에 쓰인다.</summary>
/// <param name="Offset">이 버전의 재생 위치 = 원래 버전 위치 + Offset (초)</param>
public sealed record AlternateVersion(string VideoId, bool IsVideo, Uri? ThumbnailUrl, double ThumbnailAspect, double Offset);

/// <summary>재생목록(다음 트랙) 한 줄</summary>
public sealed class QueueTrack
{
    /// <summary>같은 곡이 큐에 두 번 들어올 수 있어서 VideoId와 별개로 둔다.</summary>
    public Guid Id { get; init; } = Guid.NewGuid();
    public string VideoId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string? Album { get; set; }
    public Uri? ThumbnailUrl { get; set; }
    /// <summary>"3:41"</summary>
    public string? Length { get; set; }
    public string? PlaylistId { get; set; }
    public int? Index { get; set; }
    /// <summary>썸네일 가로/세로 비율. 노래(ATV)는 1, 뮤직비디오는 16:9(≈1.78)</summary>
    public double ThumbnailAspect { get; set; } = 1;
    /// <summary>뮤직비디오·사용자 영상이면 true (영상 보기 가능)</summary>
    public bool IsVideo { get; set; }
    /// <summary>같은 곡의 다른 버전 (노래면 뮤직비디오, 뮤직비디오면 노래)</summary>
    public AlternateVersion? Alternate { get; set; }

    /// <summary>영상 보기에 쓸 버전의 videoId (이 곡이 영상이면 자신, 아니면 짝꿍 뮤직비디오)</summary>
    public string? VideoVersionId => IsVideo ? VideoId : Alternate is { IsVideo: true } alternate ? alternate.VideoId : null;
}

/// <summary>`next` 응답: 재생할 곡 목록과 지금 곡 위치</summary>
public sealed class WatchQueue
{
    public string? Title { get; set; }
    public string? PlaylistId { get; set; }
    public List<QueueTrack> Tracks { get; set; } = [];
    /// <summary>응답에서 `selected: true`인 곡 (처음 재생할 곡)</summary>
    public int? SelectedIndex { get; set; }
    /// <summary>라디오처럼 끝없이 이어지는 큐의 다음 묶음</summary>
    public string? Continuation { get; set; }
}

/// <summary>`next` 응답 파서. 경로는 ytmusicapi mixins/watch.py, parsers/watch.py를 따른다.</summary>
public static class WatchParser
{
    /// <summary>`next` 응답의 탭 중 가사 탭(MUSIC_PAGE_TYPE_TRACK_LYRICS)의 browseId ("MPLY…")</summary>
    public static string? LyricsBrowseId(ReadOnlyMemory<byte> utf8Json)
    {
        using var document = JsonPath.Parse(utf8Json);
        return LyricsBrowseId(document.RootElement);
    }

    public static string? LyricsBrowseId(string json)
    {
        using var document = JsonPath.Parse(json);
        return LyricsBrowseId(document.RootElement);
    }

    internal static string? LyricsBrowseId(JsonElement root)
    {
        var tabs = Dig(root, "contents", "singleColumnMusicWatchNextResultsRenderer", "tabbedRenderer",
                       "watchNextTabbedResultsRenderer", "tabs");
        foreach (var tab in Items(tabs))
        {
            if (Dig(tab, "tabRenderer", "unselectable") != null
                || Dig(tab, "tabRenderer", "endpoint", "browseEndpoint") is not { } endpoint
                || Str(Dig(endpoint, "browseEndpointContextSupportedConfigs", "browseEndpointContextMusicConfig", "pageType"))
                    != "MUSIC_PAGE_TYPE_TRACK_LYRICS")
            {
                continue;
            }
            return Str(Dig(endpoint, "browseId"));
        }
        return null;
    }

    public static WatchQueue Parse(ReadOnlyMemory<byte> utf8Json)
    {
        using var document = JsonPath.Parse(utf8Json);
        return Parse(document.RootElement);
    }

    public static WatchQueue Parse(string json)
    {
        using var document = JsonPath.Parse(json);
        return Parse(document.RootElement);
    }

    internal static WatchQueue Parse(JsonElement root)
    {
        var panel = Dig(root, "contents", "singleColumnMusicWatchNextResultsRenderer", "tabbedRenderer",
                        "watchNextTabbedResultsRenderer", "tabs", 0, "tabRenderer", "content",
                        "musicQueueRenderer", "content", "playlistPanelRenderer")
            ?? Dig(root, "continuationContents", "playlistPanelContinuation");

        var queue = new WatchQueue
        {
            Title = Str(Dig(panel, "title")),
            PlaylistId = Str(Dig(panel, "playlistId")),
            Continuation = Str(Dig(panel, "continuations", 0, "nextRadioContinuationData", "continuation"))
                ?? Str(Dig(panel, "continuations", 0, "nextContinuationData", "continuation")),
        };

        foreach (var raw in Items(Dig(panel, "contents")))
        {
            var renderer = Dig(raw, "playlistPanelVideoRenderer")
                ?? Dig(raw, "playlistPanelVideoWrapperRenderer", "primaryRenderer", "playlistPanelVideoRenderer");
            if (Obj(renderer) is not { } r || Track(r) is not { } track) continue;
            // 노래 ↔ 뮤직비디오 짝꿍 (playlistPanelVideoWrapperRenderer.counterpart)
            if (Dig(raw, "playlistPanelVideoWrapperRenderer", "counterpart", 0) is { } counterpart
                && Obj(Dig(counterpart, "counterpartRenderer", "playlistPanelVideoRenderer")) is { } alt
                && Track(alt) is { } altTrack)
            {
                var primaryStart = Milliseconds(Dig(counterpart, "segmentMap", "segment", 0, "primaryVideoStartTimeMilliseconds"));
                var altStart = Milliseconds(Dig(counterpart, "segmentMap", "segment", 0, "counterpartVideoStartTimeMilliseconds"));
                track.Alternate = new AlternateVersion(
                    altTrack.VideoId, altTrack.IsVideo, altTrack.ThumbnailUrl, altTrack.ThumbnailAspect, altStart - primaryStart);
            }
            if (Bool(Dig(r, "selected")) == true) queue.SelectedIndex = queue.Tracks.Count;
            queue.Tracks.Add(track);
        }
        return queue;
    }

    private static double Milliseconds(JsonElement? raw)
    {
        if (Number(raw) is { } number) return number / 1000;
        if (SwiftText.ParseDouble(Str(raw)) is { } value) return value / 1000;
        return 0;
    }

    private static QueueTrack? Track(JsonElement r)
    {
        if ((Str(Dig(r, "videoId")) ?? Str(Dig(r, "navigationEndpoint", "watchEndpoint", "videoId"))) is not { } videoId
            || Str(Dig(r, "title", "runs", 0, "text")) is not { } title)
        {
            return null;
        }

        // longBylineText: "아티스트 • 앨범 • 2024" — 구분자(" • ")로 나눈다.
        var byline = JoinRuns(Dig(r, "longBylineText", "runs"));
        var parts = byline.Split(" • ").Where(p => p.Length != 0).ToList();
        var artist = parts.Count > 0 ? parts[0] : JoinRuns(Dig(r, "shortBylineText", "runs"));
        var album = parts.Count >= 2 && SwiftText.ParseInt(parts[1]) == null ? parts[1] : null;

        var endpoint = Dig(r, "navigationEndpoint", "watchEndpoint");
        var videoType = Str(Dig(endpoint, "watchEndpointMusicSupportedConfigs", "watchEndpointMusicConfig", "musicVideoType"));
        var isVideo = videoType != null && videoType != "MUSIC_VIDEO_TYPE_ATV" && videoType != "MUSIC_VIDEO_TYPE_PODCAST_EPISODE";
        // 가장 큰 썸네일의 실제 비율 (영상은 16:9, 노래는 1:1)
        var aspect = 1.0;
        if (ObjectArray(Dig(r, "thumbnail", "thumbnails")) is { Count: > 0 } thumbnails
            && Number(Dig(thumbnails[^1], "width")) is { } width && Number(Dig(thumbnails[^1], "height")) is { } height
            && width > 0 && height > 0)
        {
            aspect = Math.Min(Math.Max(width / height, 1), 16.0 / 9.0);
        }
        return new QueueTrack
        {
            VideoId = videoId,
            Title = title,
            Artist = artist,
            Album = album,
            ThumbnailUrl = BestThumbnail(Dig(r, "thumbnail", "thumbnails")),
            Length = Str(Dig(r, "lengthText", "runs", 0, "text")),
            PlaylistId = Str(Dig(endpoint, "playlistId")),
            Index = NumberInt(Dig(endpoint, "index")) is { } index ? (int)index : null,
            ThumbnailAspect = aspect,
            IsVideo = isVideo,
        };
    }
}
