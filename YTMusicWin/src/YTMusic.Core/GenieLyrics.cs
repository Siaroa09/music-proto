using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace YTMusic.Core;

/// <summary>지니 곡 검색 결과 한 줄</summary>
public sealed record GenieSong(string Id, string Title, string Artist, string Album);

/// <summary>
/// 지니(genie.co.kr)의 시간 가사 (Swift GenieLyrics.swift). LRCLIB에 없는 한국 곡(예: 려진 "Favorite Boy")을 채운다.
/// 공개 API가 아니다: 웹 곡 검색 페이지(HTML)에서 곡 번호를 읽고, 지니 플레이어가 쓰는 가사 주소에서 줄마다
/// 밀리초 시각이 붙은 가사를 받는다. 지니가 페이지를 바꾸면 찾지 못하고, 그때는 조용히 없음으로 끝난다.
/// 보내는 것: 아티스트와 곡명뿐. 쿠키는 보내지 않고(공용 HttpClient는 쿠키를 끔), 앱 이름(User-Agent)을 그대로 밝힌다.
/// </summary>
public sealed partial class GenieLyricsClient
{
    private const string SearchUrl = "https://www.genie.co.kr/search/searchSong";
    private const string LyricsUrl = "https://dn.genie.co.kr/app/purchase/get_msl.asp";

    /// <summary>
    /// 검색 결과 위쪽 몇 곡 중 곡명이 맞는 것의 시간 가사를 받아, 맞는지 확인하고 돌려준다.
    /// - 아티스트도 맞으면: 가사가 reference(YouTube 일반 가사)와 크게 어긋나지 않으면 쓴다 (LRCLIB와 같은 30% 기준).
    /// - 아티스트가 다르면(같은 제목의 남의 곡, 커버): 가사 내용이 기준 가사와 맞을 때만 (60%). 기준 가사가 없으면 안 쓴다.
    /// - 검색 결과에 곡 길이가 없어서, 마지막 줄이 곡 길이보다 10초 넘게 늦으면 다른 판(긴 판·리믹스)으로 보고 건너뛴다.
    /// </summary>
    public async Task<Lyrics?> SyncedLyricsAsync(string title, string artist, double? duration,
                                                 Func<Task<string?>>? reference = null,
                                                 CancellationToken cancellationToken = default)
    {
        var cleanTitle = LRCLibClient.Clean(title);
        var cleanArtist = LRCLibClient.CleanArtist(artist);
        if (cleanTitle.Length == 0) return null;
        var songs = await SearchAsync($"{cleanArtist} {cleanTitle}", cancellationToken).ConfigureAwait(false);
        var candidates = songs.Where(s => LRCLibClient.SameName(cleanTitle, LRCLibClient.Clean(s.Title))).Take(3).ToList();
        if (candidates.Count == 0) return null;

        var referenceFetched = false;
        string? referenceCache = null;
        async Task<string?> ReferenceText()
        {
            if (!referenceFetched)
            {
                referenceFetched = true;
                referenceCache = reference == null ? null : await reference().ConfigureAwait(false);
            }
            return referenceCache;
        }

        foreach (var song in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await LyricsAsync(song.Id, cancellationToken).ConfigureAwait(false) is not { } lines) continue;
            if (duration is > 0 && lines[^1].Start is { } lastStart && lastStart > duration.Value + 10) continue;
            var texts = lines.Select(l => l.Text).ToList();
            var sameArtist = LRCLibClient.SameName(cleanArtist, song.Artist);
            var referenceText = await ReferenceText().ConfigureAwait(false);
            var ratio = referenceText == null ? null : LRCLibClient.Agreement(texts, referenceText);
            if (sameArtist)
            {
                if (ratio is { } r && r < 0.3) continue;
            }
            else if (ratio is not { } r || r < 0.6)
            {
                continue;
            }
            return new Lyrics(lines, true, "싱크 가사: 지니");
        }
        return null;
    }

    // MARK: Search

    public async Task<List<GenieSong>> SearchAsync(string query, CancellationToken cancellationToken = default)
    {
        var (data, status) = await GetAsync(SearchUrl + "?query=" + UrlText.EncodeQuery(query), "text/html", cancellationToken).ConfigureAwait(false);
        return status == 200 ? ParseSearch(Encoding.UTF8.GetString(data)) : [];
    }

    /// <summary>곡 검색 페이지의 표에서 곡 번호·곡명·아티스트·앨범을 읽는다 (`&lt;tr … songid="…"&gt;` 한 줄이 한 곡).</summary>
    public static List<GenieSong> ParseSearch(string html)
    {
        var songs = new List<GenieSong>();
        foreach (Match match in SongRow().Matches(html))
        {
            var body = match.Groups[2].Value;
            var title = AnchorText(body, "title");
            if (title.Length == 0) continue;
            songs.Add(new GenieSong(match.Groups[1].Value, title, AnchorText(body, "artist"), AnchorText(body, "albumtitle")));
        }
        return songs;
    }

    /// <summary>`&lt;a class="NAME …"&gt;…&lt;/a&gt;` 안의 글자. 아이콘(TITLE·HOT·19금 같은 `&lt;span class="icon…"&gt;`)과 주석은 뺀다.</summary>
    internal static string AnchorText(string html, string className)
    {
        var match = Regex.Match(html, "<a[^>]*class=\"" + Regex.Escape(className) + "\\b[^\"]*\"[^>]*>(.*?)</a>", RegexOptions.Singleline);
        if (!match.Success) return "";
        var text = match.Groups[1].Value;
        text = Comment().Replace(text, " ");
        text = IconSpan().Replace(text, " ");
        text = Tag().Replace(text, " ");
        return string.Join(' ', SwiftText.Words(DecodeEntities(text)));
    }

    internal static string DecodeEntities(string text)
    {
        if (!text.Contains('&')) return text;
        var result = text;
        foreach (var (entity, value) in new[] { ("&lt;", "<"), ("&gt;", ">"), ("&quot;", "\""), ("&#39;", "'"), ("&apos;", "'"), ("&nbsp;", " ") })
        {
            result = result.Replace(entity, value, StringComparison.Ordinal);
        }
        result = NumericEntity().Replace(result, match =>
        {
            var hex = match.Groups[1].Value.Length > 0;
            if (!uint.TryParse(match.Groups[2].Value, hex ? NumberStyles.HexNumber : NumberStyles.None, CultureInfo.InvariantCulture, out var code)
                || code > 0x10FFFF || (code >= 0xD800 && code <= 0xDFFF))
            {
                return match.Value;
            }
            return char.ConvertFromUtf32((int)code);
        });
        return result.Replace("&amp;", "&", StringComparison.Ordinal);
    }

    // MARK: Lyrics

    public async Task<List<LyricLine>?> LyricsAsync(string songId, CancellationToken cancellationToken = default)
    {
        var url = LyricsUrl + "?path=a&songid=" + UrlText.EncodeQuery(songId);
        var (data, status) = await GetAsync(url, "*/*", cancellationToken).ConfigureAwait(false);
        return status == 200 ? ParseLyrics(Encoding.UTF8.GetString(data)) : null;
    }

    /// <summary>
    /// `null({"900":"첫 줄","4500":"둘째 줄",…})` → 시각(밀리초) 순 가사 줄. 끝 = 다음 줄 시작.
    /// 가사가 없으면 괄호 안이 비었거나 HTML 오류 페이지가 온다: null.
    /// </summary>
    public static List<LyricLine>? ParseLyrics(string text)
    {
        var open = text.IndexOf('(');
        var close = text.LastIndexOf(')');
        if (open < 0 || close <= open) return null;
        List<(double Start, string Text)> timed = [];
        try
        {
            using var document = JsonDocument.Parse(text.AsMemory(open + 1, close - open - 1));
            if (document.RootElement.ValueKind != JsonValueKind.Object) return null;
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (SwiftText.ParseDouble(property.Name) is not { } ms || property.Value.ValueKind != JsonValueKind.String) continue;
                timed.Add((ms / 1000, SwiftText.TrimWhitespacesAndNewlines(property.Value.GetString() ?? "")));
            }
        }
        catch (JsonException)
        {
            return null;
        }
        if (timed.Count < 3) return null;
        timed.Sort((a, b) => a.Start.CompareTo(b.Start));
        return timed.Select((entry, index) =>
            new LyricLine(index, entry.Text, entry.Start, index + 1 < timed.Count ? timed[index + 1].Start : null)).ToList();
    }

    // MARK: Requests

    private static async Task<(byte[] Data, int Status)> GetAsync(string url, string accept, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("User-Agent", LRCLibClient.UserAgent);
        request.Headers.TryAddWithoutValidation("Accept", accept);
        request.Headers.TryAddWithoutValidation("Accept-Language", "ko-KR,ko;q=0.9");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var response = await SharedHttp.Client.SendAsync(request, timeout.Token).ConfigureAwait(false);
        var data = await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false);
        return (data, (int)response.StatusCode);
    }

    [GeneratedRegex("<tr[^>]*\\bsongid=\"([0-9]+)\"[^>]*>(.*?)</tr>", RegexOptions.Singleline)]
    private static partial Regex SongRow();

    [GeneratedRegex("<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex Comment();

    [GeneratedRegex("<span[^>]*class=\"icon[^\"]*\"[^>]*>.*?</span>", RegexOptions.Singleline)]
    private static partial Regex IconSpan();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex Tag();

    [GeneratedRegex("&#(x?)([0-9a-fA-F]+);")]
    private static partial Regex NumericEntity();
}
