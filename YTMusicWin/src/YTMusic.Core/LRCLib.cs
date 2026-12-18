using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using static YTMusic.Core.JsonPath;

namespace YTMusic.Core;

/// <summary>
/// LRCLIB (https://lrclib.net) — 무료 오픈 가사 DB. 시간 정보가 붙은 LRC 가사를 준다.
/// YouTube의 시간 가사는 모바일 앱 전용 로그인으로만 열려서, 싱크 가사는 여기서 받는다.
/// 보내는 것: 곡명·아티스트·앨범·길이뿐. 계정·쿠키는 보내지 않는다.
/// </summary>
public sealed partial class LRCLibClient
{
    private const string BaseUrl = "https://lrclib.net/api/";

    /// <summary>LRCLIB는 앱을 알아볼 수 있는 User-Agent를 부탁한다.</summary>
    public static string UserAgent { get; set; } = "MusicProto/0.1 (personal Windows YouTube Music client)";

    /// <summary>
    /// 싱크 가사를 세 단계로 찾는다.
    /// 1. /get: 곡명·아티스트·앨범·길이가 정확히 맞는 기록
    /// 2. /search(곡명+아티스트): 길이가 가까운 싱크 가사 (5초 안)
    /// 3. /search(q=곡명): 같은 곡이 영어 제목·로마자 아티스트로 따로 올라간 경우
    ///    (예: "청혼하지 않을 이유를 못 찾았어 / 이무진"의 싱크 가사는 "52 - Propose / Lee Mu Jin"으로 있다)
    /// 어느 단계든 후보의 가사가 <paramref name="reference"/>(YouTube 일반 가사)와 너무 다르면 건너뛴다.
    /// LRCLIB에는 한국 앨범 이름에 일본어 가사가 올라간 기록이 많다 (예: BIGBANG "LOSER" / 앨범 "MADE").
    /// </summary>
    /// <param name="reference">이 곡의 YouTube 일반 가사 글. 후보를 처음 확인할 때 한 번만 부른다. 없으면 이름·길이로만 고른다.</param>
    public async Task<Lyrics?> SyncedLyricsAsync(string title, string artist, string? album, double? duration,
                                                 Func<Task<string?>>? reference = null,
                                                 CancellationToken cancellationToken = default)
    {
        var cleanTitle = Clean(title);
        var cleanArtist = CleanArtist(artist);
        var referenceFetched = false;
        string? referenceCache = null;
        async Task<string?> ReferenceTextAsync()
        {
            if (!referenceFetched)
            {
                referenceFetched = true;
                referenceCache = reference == null ? null : await reference().ConfigureAwait(false);
            }
            return referenceCache;
        }

        var query = new List<KeyValuePair<string, string>> { new("track_name", cleanTitle), new("artist_name", cleanArtist) };
        if (!string.IsNullOrEmpty(album)) query.Add(new("album_name", album));
        if (duration is > 0 and var seconds)
        {
            query.Add(new("duration", ((long)Math.Round(seconds, MidpointRounding.AwayFromZero)).ToString(CultureInfo.InvariantCulture)));
        }
        var (record, recordStatus) = await RequestAsync("get", query, cancellationToken).ConfigureAwait(false);
        if (recordStatus == 200)
        {
            using var document = JsonPath.Parse(record);
            if (Obj(document.RootElement) is { } found && LyricsFrom(found) is { } lyrics
                && Fits(found, await ReferenceTextAsync().ConfigureAwait(false)))
            {
                return lyrics;
            }
        }

        var search = new List<KeyValuePair<string, string>> { new("track_name", cleanTitle), new("artist_name", cleanArtist) };
        var (list, listStatus) = await RequestAsync("search", search, cancellationToken).ConfigureAwait(false);
        if (listStatus == 200)
        {
            using var listDocument = JsonPath.Parse(list);
            if (ObjectArray(listDocument.RootElement) is { } results && SyncedByLength(results, duration) is { Count: > 0 } candidates)
            {
                var text = await ReferenceTextAsync().ConfigureAwait(false);
                foreach (var candidate in candidates)
                {
                    if (Fits(candidate, text) && LyricsFrom(candidate) is { } lyrics) return lyrics;
                }
            }
        }

        // 길이를 모르면 다른 이름으로 올라간 기록이 같은 곡인지 가릴 수 없어서 여기서 멈춘다.
        if (duration is not (> 0 and var wanted)) return null;
        var loose = new List<KeyValuePair<string, string>> { new("q", cleanTitle) };
        var (looseList, looseStatus) = await RequestAsync("search", loose, cancellationToken).ConfigureAwait(false);
        if (looseStatus != 200) return null;
        using var looseDocument = JsonPath.Parse(looseList);
        if (ObjectArray(looseDocument.RootElement) is not { } looseResults) return null;
        var pool = new RenamedPool(looseResults, cleanTitle, cleanArtist, album, wanted);
        if (pool.SameTrack.Count == 0 && pool.AlbumOnly.Count == 0) return null;
        var reference3 = await ReferenceTextAsync().ConfigureAwait(false);
        return RenamedMatch(looseResults, cleanTitle, cleanArtist, album, wanted, reference3) is { } match ? LyricsFrom(match) : null;
    }

    // MARK: Matching

    private static double Length(JsonElement record) => Number(Dig(record, "duration")) ?? 0;

    private static bool HasSynced(JsonElement record) => Str(Dig(record, "syncedLyrics")) is { Length: > 0 };

    /// <summary>싱크 가사가 있는 기록을 길이가 가까운 순으로. 길이를 알면 5초 넘게 다른 것(다른 버전)은 뺀다.</summary>
    internal static List<JsonElement> SyncedByLength(List<JsonElement> results, double? duration) =>
        results
            .Where(r => HasSynced(r) && (duration is not { } wanted || Math.Abs(Length(r) - wanted) <= 5))
            // Swift sorted와 같게 안정 정렬 (길이 차가 같으면 원래 순서)
            .OrderBy(r => Math.Abs(Length(r) - (duration ?? 0)))
            .ToList();

    /// <summary>
    /// 후보의 가사가 기준 가사(YouTube 일반 가사)와 맞는가. 기준 가사가 없거나 비교할 줄이 모자라면 판단하지 않고 받는다.
    /// 앞쪽 줄의 30%도 기준 가사에 없으면 다른 언어 판(일본어판 등)이나 다른 곡으로 본다.
    /// </summary>
    public static bool Fits(JsonElement record, string? reference)
    {
        if (reference is not { Length: > 0 } || Str(Dig(record, "syncedLyrics")) is not { } lrc
            || Agreement(lrc, reference) is not { } ratio)
        {
            return true;
        }
        return ratio >= 0.3;
    }

    /// <summary>
    /// 다른 이름으로 올라간 같은 곡 고르기 (q 검색 결과에서).
    /// 받아들이는 것: 싱크 가사가 있고 길이가 2초 안인 기록 중
    /// 1. 곡명과 아티스트가 모두 우리와 같고, 가사가 기준 가사와 어긋나지 않는 것(<see cref="Fits"/>), 또는
    /// 2. 앨범이 기준 앨범과 같고, 가사 내용도 기준 가사와 맞는 것(<see cref="TextAgrees"/>).
    /// 기준 앨범: 지금 곡의 앨범 + 결과 중 곡명·아티스트가 우리와 같은 기록들의 앨범
    /// (뮤직비디오처럼 YouTube 쪽 앨범을 모를 때도 LRCLIB의 한글 기록에서 앨범을 얻는다).
    /// 앨범만 맞는 후보의 기준 가사: <paramref name="reference"/>(YouTube 일반 가사). 없을 때만 곡명·아티스트가 같은 LRCLIB 기록의 가사.
    /// 곡명과 앨범명이 같은 싱글("Love" / 앨범 "Love")은 앨범만으로는 남의 곡과 못 가려서, 가사 내용이 맞아야 한다.
    /// 기준 가사가 하나도 없으면 앨범만 맞는 후보는 받지 않는다.
    /// </summary>
    public static JsonElement? RenamedMatch(List<JsonElement> results, string title, string artist, string? album, double duration,
                                            string? reference = null)
    {
        var pool = new RenamedPool(results, title, artist, album, duration);
        // Swift sorted와 같게 안정 정렬 (길이 차가 같으면 원래 순서)
        foreach (var record in pool.SameTrack.OrderBy(r => Math.Abs(Length(r) - duration)))
        {
            if (Fits(record, reference)) return record;
        }
        var references = reference is { Length: > 0 } ? [reference] : pool.ReferenceTexts;
        if (references.Count == 0) return null;
        foreach (var candidate in pool.AlbumOnly.OrderBy(r => Math.Abs(Length(r) - duration)))
        {
            if (Str(Dig(candidate, "syncedLyrics")) is { } lrc && references.Any(text => TextAgrees(lrc, text))) return candidate;
        }
        return null;
    }

    /// <summary>q 검색 결과를 후보별로 나눠 둔 것</summary>
    private sealed class RenamedPool
    {
        public List<JsonElement> SameTrack { get; } = [];
        public List<JsonElement> AlbumOnly { get; } = [];
        public List<string> ReferenceTexts { get; }

        public RenamedPool(List<JsonElement> results, string title, string artist, string? album, double duration)
        {
            bool IsSameTrack(JsonElement record) =>
                SameName(title, Clean(Str(Dig(record, "trackName")) ?? ""))
                && SameName(artist, CleanArtist(Str(Dig(record, "artistName")) ?? ""));

            var mine = results.Where(IsSameTrack).ToList();
            var albums = mine.Select(r => Str(Dig(r, "albumName"))).OfType<string>().ToList();
            if (album != null) albums.Add(album);
            ReferenceTexts = mine.Select(record =>
                    Str(Dig(record, "plainLyrics")) is { Length: > 0 } plain ? plain
                    : Str(Dig(record, "syncedLyrics")) is { } synced
                        ? SwiftText.NonEmpty(string.Join("\n", ParseLRC(synced).Select(l => l.Text)))
                        : null)
                .OfType<string>().ToList();
            foreach (var record in results)
            {
                if (!HasSynced(record) || Math.Abs(Length(record) - duration) > 2) continue;
                if (IsSameTrack(record)) SameTrack.Add(record);
                else if (Str(Dig(record, "albumName")) is { } name && albums.Any(known => SameName(known, name))) AlbumOnly.Add(record);
            }
        }
    }

    /// <summary>
    /// LRC 가사의 앞쪽 줄(4글자 넘는 줄 10개까지) 중 기준 가사 안에 그대로 들어 있는 줄의 비율.
    /// 줄은 띄어쓰기·문장부호를 뺀 글자로 비교한다. 비교할 줄이 3개도 안 되면 판단하지 않는다(null).
    /// </summary>
    public static double? Agreement(string lrc, string reference) => Agreement(ParseLRC(lrc).Select(l => l.Text), reference);

    /// <summary>같은 비교를 가사 줄 글자들로 (지니처럼 LRC가 아닌 가사)</summary>
    public static double? Agreement(IEnumerable<string> lines, string reference)
    {
        var haystack = Letters(reference);
        if (haystack.Length == 0) return null;
        var sample = lines.Select(Letters).Where(t => Count(t) >= 4).Take(10).ToList();
        if (sample.Count < 3) return null;
        return (double)sample.Count(line => haystack.Contains(line, StringComparison.Ordinal)) / sample.Count;
    }

    /// <summary>같은 노래로 볼 만큼 가사가 맞는가: 앞쪽 줄의 60% 이상이 기준 가사에 있다.</summary>
    public static bool TextAgrees(string lrc, string reference) => (Agreement(lrc, reference) ?? 0) >= 0.6;

    /// <summary>
    /// 이름 비교: 대소문자·띄어쓰기·문장부호를 뺀 글자로 같거나, 짧은 쪽이 긴 쪽의 절반 이상이면서 그 안에 들어 있으면 같다고 본다.
    /// ("NewJeans 'OMG'" ≈ "NewJeans OMG", "Propose" ≈ "Propose (Deluxe)", "청혼" ≠ "청혼하지 않을 이유를 못 찾았어")
    /// </summary>
    internal static bool SameName(string lhs, string rhs)
    {
        var (a, b) = (Letters(lhs), Letters(rhs));
        if (a.Length == 0 || b.Length == 0) return false;
        if (a == b) return true;
        var (shortName, longName) = Count(a) <= Count(b) ? (a, b) : (b, a);
        return Count(shortName) >= 2 && Count(shortName) * 2 >= Count(longName)
            && longName.Contains(shortName, StringComparison.Ordinal);
    }

    private static int Count(string text) => new StringInfo(text).LengthInTextElements;

    internal static string Letters(string text)
    {
        var builder = new StringBuilder();
        foreach (var c in text.Normalize(NormalizationForm.FormC).ToLowerInvariant())
        {
            if (char.IsLetter(c) || char.IsNumber(c)) builder.Append(c);
        }
        return builder.ToString();
    }

    // MARK: Requests

    private static async Task<(byte[] Data, int Status)> RequestAsync(string path, List<KeyValuePair<string, string>> query,
                                                                     CancellationToken cancellationToken)
    {
        var url = BaseUrl + path + "?" + string.Join("&", query.Select(q => UrlText.EncodeQuery(q.Key) + "=" + UrlText.EncodeQuery(q.Value)));
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var response = await SharedHttp.Client.SendAsync(request, timeout.Token).ConfigureAwait(false);
        var data = await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false);
        return (data, (int)response.StatusCode);
    }

    // MARK: Parsing

    internal static Lyrics? LyricsFrom(JsonElement record)
    {
        if (Str(Dig(record, "syncedLyrics")) is not { Length: > 0 } lrc) return null;
        var lines = ParseLRC(lrc);
        return lines.Count == 0 ? null : new Lyrics(lines, true, "싱크 가사: LRCLIB");
    }

    /// <summary>"[mm:ss.xx] 가사" (한 줄에 시각이 여러 개일 수도 있다) → 시작 순으로 정렬, 끝 = 다음 줄 시작</summary>
    public static List<LyricLine> ParseLRC(string text)
    {
        var timed = new List<(double Time, string Text)>();
        // CharacterSet.newlines: U+000A–000D, U+0085, U+2028, U+2029 (각각 따로 자른다)
        foreach (var rawLine in text.Split(['\n', '\u000B', '\u000C', '\r', '\u0085', '\u2028', '\u2029']))
        {
            var matches = TimeTag().Matches(rawLine);
            if (matches.Count == 0) continue;
            var last = matches[^1];
            var lyric = SwiftText.TrimWhitespaces(rawLine[(last.Index + last.Length)..]);
            foreach (Match match in matches)
            {
                var minutes = SwiftText.ParseDouble(match.Groups[1].Value) ?? 0;
                var seconds = SwiftText.ParseDouble(match.Groups[2].Value) ?? 0;
                var fraction = match.Groups[3].Success ? SwiftText.ParseDouble("0." + match.Groups[3].Value) ?? 0 : 0;
                timed.Add((minutes * 60 + seconds + fraction, lyric));
            }
        }
        // Swift sort와 같게 안정 정렬 (같은 시각이면 원래 순서)
        var sorted = timed.OrderBy(entry => entry.Time).ToList();
        return sorted.Select((entry, index) =>
            new LyricLine(index, entry.Text, entry.Time, index + 1 < sorted.Count ? sorted[index + 1].Time : null)).ToList();
    }

    /// <summary>YouTube 제목의 꼬리표 정리: "(feat. X)", "[MV]", "(Official Audio)" 등</summary>
    public static string Clean(string title)
    {
        var result = Decoration().Replace(title, "");
        result = Featuring().Replace(result, "");
        return SwiftText.TrimWhitespaces(result);
    }

    private static readonly string[] ArtistSeparators = [", ", " & ", " x ", " X ", " 및 "];

    /// <summary>"ILLIT, 다른 사람" / "아티스트 &amp; 아티스트" → 첫 아티스트</summary>
    public static string CleanArtist(string artist)
    {
        var result = artist;
        foreach (var separator in ArtistSeparators)
        {
            var index = result.IndexOf(separator, StringComparison.Ordinal);
            if (index >= 0) result = result[..index];
        }
        return SwiftText.TrimWhitespaces(result);
    }

    [GeneratedRegex(@"\[(\d{1,2}):(\d{2})(?:[.:](\d{1,3}))?\]")]
    private static partial Regex TimeTag();

    [GeneratedRegex(@"\s*[\(\[][^\)\]]*(official|audio|video|lyric|mv|m/v|visualizer|live|remaster)[^\)\]]*[\)\]]",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Decoration();

    [GeneratedRegex(@"\s*[\(\[]\s*(feat|ft|with)\.?[^\)\]]*[\)\]]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Featuring();
}
