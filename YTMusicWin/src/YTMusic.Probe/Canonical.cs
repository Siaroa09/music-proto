using System.Globalization;
using System.Text;
using YTMusic.Core;

namespace YTMusic.Probe;

/// <summary>
/// --canonical: 파싱 결과 전체를 결정적인 JSON으로 (Swift ytm-probe의 --canonical과 바이트 단위로 같다).
/// 키는 ASCII 정렬, 들여쓰기 2칸, 없는 값은 null. Double은 IEEE 비트(16진 16자리)로 적어 서식 차이를 없앤다.
/// Guid(Id)는 실행마다 달라서 뺀다.
/// </summary>
internal static class Canonical
{
    /// <summary>JSON 값: null, bool, long, double, string, List&lt;object?&gt;, Dictionary&lt;string, object?&gt;</summary>
    private sealed class Obj : Dictionary<string, object?>
    {
        public Obj() : base(StringComparer.Ordinal) { }
    }

    private static object? Url(Uri? url) => url?.OriginalString;

    private static object? Int(int? value) => value is { } v ? (long)v : null;

    private static string Kind(MediaKind kind) => kind switch
    {
        MediaKind.Song => "song",
        MediaKind.Video => "video",
        MediaKind.Album => "album",
        MediaKind.Playlist => "playlist",
        MediaKind.Artist => "artist",
        MediaKind.Episode => "episode",
        MediaKind.Podcast => "podcast",
        MediaKind.Navigation => "navigation",
        MediaKind.Other => "other",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private static string Shape(ThumbnailShape shape) => shape switch
    {
        ThumbnailShape.Square => "square",
        ThumbnailShape.Wide => "wide",
        ThumbnailShape.Circle => "circle",
        _ => throw new ArgumentOutOfRangeException(nameof(shape)),
    };

    private static Obj Layout(ShelfLayout layout) => new()
    {
        ["kind"] = layout.Kind switch
        {
            ShelfLayoutKind.Carousel => "carousel",
            ShelfLayoutKind.RowCarousel => "rowCarousel",
            ShelfLayoutKind.List => "list",
            ShelfLayoutKind.Grid => "grid",
            ShelfLayoutKind.TopResult => "topResult",
            ShelfLayoutKind.Tracks => "tracks",
            _ => throw new ArgumentOutOfRangeException(nameof(layout)),
        },
        ["rows"] = layout.Kind == ShelfLayoutKind.RowCarousel ? (long)layout.Rows : null,
    };

    private static Obj? Endpoint(BrowseEndpoint? endpoint) => endpoint is null ? null : new()
    {
        ["browseId"] = endpoint.BrowseId,
        ["params"] = endpoint.Params,
        ["query"] = endpoint.Query,
        ["isSearch"] = endpoint.IsSearch,
        ["isInAppPage"] = endpoint.IsInAppPage,
        ["playlistId"] = endpoint.PlaylistId,
    };

    private static Obj? Play(PlayTarget? play) => play is null ? null : new()
    {
        ["videoId"] = play.VideoId,
        ["playlistId"] = play.PlaylistId,
        ["params"] = play.Params,
    };

    private static Obj Item(MediaItem item) => new()
    {
        ["title"] = item.Title,
        ["subtitle"] = item.Subtitle,
        ["thumbnailURL"] = Url(item.ThumbnailUrl),
        ["kind"] = Kind(item.Kind),
        ["shape"] = Shape(item.Shape),
        ["videoId"] = item.VideoId,
        ["browseId"] = item.BrowseId,
        ["playlistId"] = item.PlaylistId,
        ["endpoint"] = Endpoint(item.Endpoint),
        ["stripeColor"] = item.StripeColor is { } color ? (long)color : null,
        ["iconType"] = item.IconType,
        ["play"] = Play(item.Play),
        ["byline"] = item.Byline,
        ["album"] = item.Album,
        ["duration"] = item.Duration,
        ["playsOnClick"] = item.PlaysOnClick,
        ["webURL"] = Url(item.WebUrl),
    };

    private static List<object?> Items(IEnumerable<MediaItem> items) => items.Select(i => (object?)Item(i)).ToList();

    private static Obj Shelf(HomeShelf shelf) => new()
    {
        ["title"] = shelf.Title,
        ["strapline"] = shelf.Strapline,
        ["headerThumbnailURL"] = Url(shelf.HeaderThumbnailUrl),
        ["layout"] = Layout(shelf.Layout),
        ["items"] = Items(shelf.Items),
        ["more"] = Endpoint(shelf.More),
    };

    private static Obj? Header(PageHeader? header) => header switch
    {
        null => null,
        PageHeader.Artist { Value: var a } => new()
        {
            ["kind"] = "artist",
            ["artist"] = new Obj
            {
                ["name"] = a.Name,
                ["bannerURL"] = Url(a.BannerUrl),
                ["avatarURL"] = Url(a.AvatarUrl),
                ["subscribers"] = a.Subscribers,
                ["monthlyListeners"] = a.MonthlyListeners,
                ["description"] = a.Description,
                ["shuffle"] = Play(a.Shuffle),
                ["radio"] = Play(a.Radio),
            },
        },
        PageHeader.Collection { Value: var c } => new()
        {
            ["kind"] = "collection",
            ["collection"] = new Obj
            {
                ["title"] = c.Title,
                ["subtitle"] = c.Subtitle,
                ["stats"] = c.Stats,
                ["owner"] = c.Owner,
                ["ownerEndpoint"] = Endpoint(c.OwnerEndpoint),
                ["ownerThumbnailURL"] = Url(c.OwnerThumbnailUrl),
                ["description"] = c.Description,
                ["thumbnailURL"] = Url(c.ThumbnailUrl),
                ["play"] = Play(c.Play),
                ["shuffle"] = Play(c.Shuffle),
                ["isAlbum"] = c.IsAlbum,
                ["playlistId"] = c.PlaylistId,
            },
        },
        _ => throw new ArgumentOutOfRangeException(nameof(header)),
    };

    private static Obj? Continuation(BrowseContinuation? continuation) => continuation is null ? null : new()
    {
        ["kind"] = continuation.Kind == BrowseContinuationKind.Legacy ? "legacy" : "command",
        ["token"] = continuation.Token,
    };

    private static Obj Page(BrowsePage page) => new()
    {
        ["title"] = page.Title,
        ["header"] = Header(page.Header),
        ["appendedItems"] = Items(page.AppendedItems),
        ["shelves"] = page.Shelves.Select(s => (object?)Shelf(s)).ToList(),
        ["chips"] = page.Chips.Select(c => (object?)new Obj
        {
            ["title"] = c.Title,
            ["endpoint"] = Endpoint(c.Endpoint),
            ["isSelected"] = c.IsSelected,
        }).ToList(),
        ["backgroundURL"] = Url(page.BackgroundUrl),
        ["continuation"] = Continuation(page.Continuation),
        ["message"] = page.Message,
    };

    private static Obj Queue(WatchQueue queue) => new()
    {
        ["title"] = queue.Title,
        ["playlistId"] = queue.PlaylistId,
        ["selectedIndex"] = Int(queue.SelectedIndex),
        ["continuation"] = queue.Continuation,
        ["tracks"] = queue.Tracks.Select(t => (object?)new Obj
        {
            ["videoId"] = t.VideoId,
            ["title"] = t.Title,
            ["artist"] = t.Artist,
            ["album"] = t.Album,
            ["thumbnailURL"] = Url(t.ThumbnailUrl),
            ["length"] = t.Length,
            ["playlistId"] = t.PlaylistId,
            ["index"] = Int(t.Index),
            ["thumbnailAspect"] = t.ThumbnailAspect,
            ["isVideo"] = t.IsVideo,
            ["videoVersionId"] = t.VideoVersionId,
            ["alternate"] = t.Alternate is not { } a ? null : new Obj
            {
                ["videoId"] = a.VideoId,
                ["isVideo"] = a.IsVideo,
                ["thumbnailURL"] = Url(a.ThumbnailUrl),
                ["thumbnailAspect"] = a.ThumbnailAspect,
                ["offset"] = a.Offset,
            },
        }).ToList(),
    };

    private static Obj Line(LyricLine line) => new()
    {
        ["id"] = (long)line.Id,
        ["text"] = line.Text,
        ["start"] = line.Start,
        ["end"] = line.End,
    };

    /// <summary>가사 + 간주 타임라인 + 이분 탐색(LineIndex/ActiveRow)을 정해 둔 시각들에서 찍은 값</summary>
    private static Obj? LyricsValue(Lyrics? lyrics)
    {
        if (lyrics is null) return null;
        var timeline = new LyricTimeline(lyrics);
        var lastStart = (lyrics.Lines.Count > 0 ? lyrics.Lines[^1].Start : null) ?? 0;
        var count = (int)((lastStart + 2) * 2) + 3;
        var grid = Enumerable.Range(0, count).Select(i => -1.0 + 0.5 * i).ToList();
        return new Obj
        {
            ["isSynced"] = lyrics.IsSynced,
            ["plainRows"] = (long)new LyricTimeline(lyrics, interludes: false).Rows.Count,
            ["source"] = lyrics.Source,
            ["lines"] = lyrics.Lines.Select(l => (object?)Line(l)).ToList(),
            ["lineIndexGrid"] = grid.Select(t => Int(lyrics.LineIndex(t))).ToList(),
            ["timeline"] = new Obj
            {
                ["isSynced"] = timeline.IsSynced,
                ["rows"] = timeline.Rows.Select(row => (object?)(row switch
                {
                    LyricTimeline.Row.Line line => new Obj { ["kind"] = "line", ["line"] = Line(line.Value) },
                    LyricTimeline.Row.Interlude(var id, var start, var end) => new Obj
                    {
                        ["kind"] = "interlude",
                        ["id"] = (long)id,
                        ["start"] = start,
                        ["end"] = end,
                    },
                    _ => throw new ArgumentOutOfRangeException(nameof(row)),
                })).ToList(),
                ["activeRowGrid"] = grid.Select(t => Int(timeline.ActiveRow(t))).ToList(),
                ["activeRowAtStarts"] = timeline.Rows.Select(row =>
                {
                    var s = row.Start ?? 0;
                    return (object?)new List<object?>
                    {
                        Int(timeline.ActiveRow(s - 0.001)), Int(timeline.ActiveRow(s)), Int(timeline.ActiveRow(s + 0.001)),
                    };
                }).ToList(),
            },
        };
    }

    private static Obj Suggestions(SearchSuggestions suggestions) => new()
    {
        ["queries"] = suggestions.Queries.Select(q => (object?)q).ToList(),
        ["items"] = Items(suggestions.Items),
        ["isEmpty"] = suggestions.IsEmpty,
    };

    /// <summary>파일 이름 앞부분으로 파서를 고른다 (Swift와 같은 규칙)</summary>
    public static string Render(string path)
    {
        var name = Path.GetFileName(path);
        object? value;
        if (name.EndsWith(".lrc", StringComparison.Ordinal))
        {
            var lines = LRCLibClient.ParseLRC(File.ReadAllText(path, Encoding.UTF8));
            value = new Obj { ["lyrics"] = LyricsValue(new Lyrics(lines, true, null)) };
        }
        else if (name.StartsWith("genie-search", StringComparison.Ordinal))
        {
            var songs = GenieLyricsClient.ParseSearch(File.ReadAllText(path, Encoding.UTF8));
            value = new Obj
            {
                ["songs"] = songs.Select(song => (object?)new Obj
                {
                    ["id"] = song.Id,
                    ["title"] = song.Title,
                    ["artist"] = song.Artist,
                    ["album"] = song.Album,
                }).ToList(),
            };
        }
        else if (name.StartsWith("genie-lyrics", StringComparison.Ordinal))
        {
            var lines = GenieLyricsClient.ParseLyrics(File.ReadAllText(path, Encoding.UTF8));
            value = new Obj { ["lyrics"] = LyricsValue(lines == null ? null : new Lyrics(lines, true, "싱크 가사: 지니")) };
        }
        else if (name.StartsWith("account", StringComparison.Ordinal))
        {
            var info = AccountParser.Parse(File.ReadAllBytes(path));
            value = info == null ? null : new Obj { ["name"] = info.Name, ["handle"] = info.Handle, ["photo"] = Url(info.PhotoUrl) };
        }
        else
        {
            var data = File.ReadAllBytes(path);
            if (name.StartsWith("next-", StringComparison.Ordinal))
            {
                value = new Obj { ["lyricsBrowseId"] = WatchParser.LyricsBrowseId(data), ["queue"] = Queue(WatchParser.Parse(data)) };
            }
            else if (name.StartsWith("lyrics", StringComparison.Ordinal))
            {
                value = new Obj { ["lyrics"] = LyricsValue(LyricsParser.Parse(data)) };
            }
            else if (name.StartsWith("suggest", StringComparison.Ordinal))
            {
                value = Suggestions(SearchSuggestions.Parse(data));
            }
            else
            {
                value = Page(BrowseParser.Parse(data));
            }
        }
        var output = new StringBuilder();
        Write(value, 0, output);
        return output.ToString();
    }

    private static void Escape(string text, StringBuilder output)
    {
        output.Append('"');
        foreach (var c in text)
        {
            switch (c)
            {
                case '"': output.Append("\\\""); break;
                case '\\': output.Append("\\\\"); break;
                case '\n': output.Append("\\n"); break;
                case '\r': output.Append("\\r"); break;
                case '\t': output.Append("\\t"); break;
                default:
                    if (c < 0x20) output.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    else output.Append(c);
                    break;
            }
        }
        output.Append('"');
    }

    private static void Write(object? value, int depth, StringBuilder output)
    {
        var pad = new string(' ', (depth + 1) * 2);
        var close = new string(' ', depth * 2);
        switch (value)
        {
            case null: output.Append("null"); break;
            case bool flag: output.Append(flag ? "true" : "false"); break;
            case long number: output.Append(number.ToString(CultureInfo.InvariantCulture)); break;
            case double number:
                output.Append("\"f:").Append(BitConverter.DoubleToUInt64Bits(number).ToString("x16", CultureInfo.InvariantCulture)).Append('"');
                break;
            case string text: Escape(text, output); break;
            case List<object?> list:
                if (list.Count == 0) { output.Append("[]"); break; }
                output.Append("[\n");
                for (var i = 0; i < list.Count; i++)
                {
                    output.Append(pad);
                    Write(list[i], depth + 1, output);
                    output.Append(i + 1 < list.Count ? ",\n" : "\n");
                }
                output.Append(close).Append(']');
                break;
            case Obj dictionary:
                if (dictionary.Count == 0) { output.Append("{}"); break; }
                output.Append("{\n");
                var keys = dictionary.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
                for (var i = 0; i < keys.Count; i++)
                {
                    output.Append(pad);
                    Escape(keys[i], output);
                    output.Append(": ");
                    Write(dictionary[keys[i]], depth + 1, output);
                    output.Append(i + 1 < keys.Count ? ",\n" : "\n");
                }
                output.Append(close).Append('}');
                break;
            default:
                throw new ArgumentException($"알 수 없는 값: {value.GetType().Name}");
        }
    }
}
