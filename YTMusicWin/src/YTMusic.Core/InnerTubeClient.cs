using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace YTMusic.Core;

/// <summary>로그인한 브라우저 세션에서 꺼낸 값.</summary>
/// <param name="CookieHeader">music.youtube.com에 보낼 `Cookie` 헤더 값 전체</param>
/// <param name="Sapisid">`__Secure-3PAPISID`(또는 `SAPISID`) 쿠키 값. Authorization 해시의 재료.</param>
public sealed record Credentials(string CookieHeader, string Sapisid);

/// <summary>InnerTube 요청이 2xx가 아닌 상태로 끝났을 때</summary>
public sealed class InnerTubeException : Exception
{
    public int Status { get; }
    public string Body { get; }

    public InnerTubeException(int status, string body) : base(Describe(status, body))
    {
        Status = status;
        Body = body;
    }

    private static string Describe(int status, string body)
    {
        if (status is 401 or 403) return "인증이 거부됐어요(HTTP 401/403). 로그아웃 후 다시 로그인해 보세요.";
        var info = new StringInfo(body);
        var prefix = info.LengthInTextElements > 200 ? info.SubstringByTextElements(0, 200) : body;
        return $"InnerTube 요청 실패 (HTTP {status}): {prefix}";
    }
}

/// <summary>앱 전체가 함께 쓰는 HttpClient. 쿠키는 요청마다 직접 넣으므로 공용 쿠키 저장소를 끈다.</summary>
internal static class SharedHttp
{
    internal static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    })
    {
        Timeout = TimeSpan.FromSeconds(60),
    };
}

/// <summary>
/// music.youtube.com 웹앱이 쓰는 비공식 InnerTube API(`/youtubei/v1/…`) 클라이언트 (Swift InnerTubeClient.swift).
/// 헤더·컨텍스트 값은 ytmusicapi(helpers.py, constants.py)와 같다.
/// </summary>
public sealed class InnerTubeClient
{
    public const string Origin = "https://music.youtube.com";
    public static readonly Uri BaseUrl = new("https://music.youtube.com/youtubei/v1/");

    /// <summary>
    /// 요청에 붙일 User-Agent. 로그인 웹뷰와 같아야 봇으로 덜 보인다 (Windows에서는 WebView2의 UA로 바꿔 넣는다).
    /// 기본값은 Mac 버전과 같은 Safari UA.
    /// </summary>
    public static string UserAgent { get; set; } =
        "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.0 Safari/605.1.15";

    public Credentials? Credentials { get; set; }
    /// <summary>응답 언어 (예: "ko")</summary>
    public string Language { get; set; }

    public InnerTubeClient(Credentials? credentials, string language = "ko")
    {
        Credentials = credentials;
        Language = language;
    }

    // MARK: - Endpoints

    /// <summary>개인화 홈 피드. 로그인 쿠키가 있으면 내 계정 추천이, 없으면 비로그인 홈이 온다.</summary>
    public Task<BrowsePage> HomeAsync(BrowseContinuation? continuation = null, CancellationToken cancellationToken = default) =>
        BrowseAsync(BrowseEndpoint.Home, continuation, cancellationToken);

    /// <summary>검색 결과 (params는 노래·동영상 같은 필터, 없으면 전체)</summary>
    public async Task<BrowsePage> SearchAsync(string query, string? @params = null, CancellationToken cancellationToken = default)
    {
        var body = new Dictionary<string, object> { ["query"] = query };
        if (@params != null) body["params"] = @params;
        var data = await PostAsync("search", body, cancellationToken: cancellationToken).ConfigureAwait(false);
        DumpIfRequested(data, "search");
        return BrowseParser.Parse(data);
    }

    /// <summary>검색창 아래 추천어·바로가기</summary>
    public async Task<SearchSuggestions> SearchSuggestionsAsync(string input, CancellationToken cancellationToken = default)
    {
        var data = await PostAsync("music/get_search_suggestions", new() { ["input"] = input }, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        return SearchSuggestions.Parse(data);
    }

    /// <summary>로그인한 계정의 이름·핸들·사진 (프로필 줄). 로그인하지 않았으면 null.</summary>
    public async Task<AccountInfo?> AccountInfoAsync(CancellationToken cancellationToken = default)
    {
        if (Credentials == null) return null;
        var data = await PostAsync("account/account_menu", [], cancellationToken: cancellationToken).ConfigureAwait(false);
        DumpIfRequested(data, "account");
        return AccountParser.Parse(data);
    }

    /// <summary>곡의 가사 browseId ("MPLY…"). 가사가 없는 곡이면 null.</summary>
    public async Task<string?> LyricsBrowseIdAsync(string videoId, CancellationToken cancellationToken = default)
    {
        var data = await PostAsync("next", new() { ["videoId"] = videoId, ["isAudioOnly"] = true }, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        return WatchParser.LyricsBrowseId(data);
    }

    /// <summary>YouTube 가사 (로그인한 웹 요청). 한국 계정에서는 시간 정보 없는 일반 가사가 온다.</summary>
    public async Task<Lyrics?> LyricsAsync(string browseId, CancellationToken cancellationToken = default)
    {
        var data = await PostAsync("browse", new() { ["browseId"] = browseId }, cancellationToken: cancellationToken).ConfigureAwait(false);
        DumpIfRequested(data, "lyrics");
        return LyricsParser.Parse(data);
    }

    internal enum AuthMode { Full, CookieOnly, NoAuthUser, None }

    /// <summary>`browse` 엔드포인트. 홈(칩 선택 시 params 포함)·둘러보기·보관함·기록·"더보기" 페이지 모두 이걸로 받는다.</summary>
    public async Task<BrowsePage> BrowseAsync(BrowseEndpoint endpoint, BrowseContinuation? continuation = null,
                                              CancellationToken cancellationToken = default)
    {
        if (endpoint.IsSearch && endpoint.Query is { } searchQuery)
        {
            return await SearchAsync(searchQuery, endpoint.Params, cancellationToken).ConfigureAwait(false);
        }
        var body = new Dictionary<string, object> { ["browseId"] = endpoint.BrowseId };
        if (endpoint.Params != null) body["params"] = endpoint.Params;
        var query = new List<KeyValuePair<string, string>>();
        switch (continuation?.Kind)
        {
            case BrowseContinuationKind.Legacy:
                // ytmusicapi get_continuation_string: "&ctoken=<t>&continuation=<t>"
                query.Add(new("ctoken", continuation.Token));
                query.Add(new("continuation", continuation.Token));
                break;
            case BrowseContinuationKind.Command:
                body = new() { ["continuation"] = continuation.Token };
                break;
        }
        var data = await PostAsync("browse", body, query, cancellationToken: cancellationToken).ConfigureAwait(false);
        DumpIfRequested(data, "browse-" + endpoint.BrowseId);
        return BrowseParser.Parse(data);
    }

    /// <summary>`next` 엔드포인트: 재생할 곡과 이어질 곡 목록(재생목록·앨범이면 그 곡들, 한 곡이면 라디오).</summary>
    public async Task<WatchQueue> NextAsync(PlayTarget target, CancellationToken cancellationToken = default)
    {
        var data = await PostAsync("next", NextBody(target), cancellationToken: cancellationToken).ConfigureAwait(false);
        DumpIfRequested(data, "next-" + (target.VideoId ?? target.PlaylistId ?? "unknown"));
        return WatchParser.Parse(data);
    }

    /// <summary>라디오 큐 이어받기 (ytmusicapi: nextRadioContinuationData → "&amp;ctoken=…&amp;continuation=…")</summary>
    public async Task<WatchQueue> NextContinuationAsync(string token, PlayTarget target, CancellationToken cancellationToken = default)
    {
        var query = new List<KeyValuePair<string, string>> { new("ctoken", token), new("continuation", token) };
        var data = await PostAsync("next", NextBody(target), query, cancellationToken: cancellationToken).ConfigureAwait(false);
        return WatchParser.Parse(data);
    }

    /// <summary>ytmusicapi get_watch_playlist와 같은 본문. 곡만 주면 "RDAMVM"+videoId 라디오가 된다.</summary>
    public static Dictionary<string, object> NextBody(PlayTarget target)
    {
        var body = new Dictionary<string, object>
        {
            ["enablePersistentPlaylistPanel"] = true,
            ["isAudioOnly"] = true,
            ["tunerSettingValue"] = "AUTOMIX_SETTING_NORMAL",
        };
        if (target.VideoId is { } videoId) body["videoId"] = videoId;
        if (target.PlaylistId is { } playlistId)
        {
            body["playlistId"] = playlistId;
        }
        else if (target.VideoId is { } radioSeed)
        {
            body["playlistId"] = "RDAMVM" + radioSeed;
            body["params"] = "wAEB";
        }
        if (target.Params is { } @params) body["params"] = @params;
        return body;
    }

    // MARK: - Transport

    internal async Task<byte[]> PostAsync(string endpoint, Dictionary<string, object> body,
                                          IReadOnlyList<KeyValuePair<string, string>>? query = null,
                                          (string Name, string Version)? client = null, AuthMode auth = AuthMode.Full,
                                          CancellationToken cancellationToken = default)
    {
        var url = new StringBuilder(BaseUrl.OriginalString).Append(endpoint).Append("?alt=json");
        foreach (var (name, value) in query ?? [])
        {
            url.Append('&').Append(UrlText.EncodeQuery(name)).Append('=').Append(UrlText.EncodeQuery(value));
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, url.ToString());
        request.Headers.TryAddWithoutValidation("Accept", "*/*");
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        request.Headers.TryAddWithoutValidation("Origin", Origin);
        request.Headers.TryAddWithoutValidation("X-Origin", Origin);
        request.Headers.TryAddWithoutValidation("Referer", Origin + "/");

        if (Credentials is { } credentials && auth != AuthMode.None)
        {
            request.Headers.TryAddWithoutValidation("Cookie", credentials.CookieHeader);
            if (auth != AuthMode.CookieOnly)
            {
                request.Headers.TryAddWithoutValidation("Authorization", SapisidHash(credentials.Sapisid));
            }
            if (auth == AuthMode.Full)
            {
                request.Headers.TryAddWithoutValidation("X-Goog-AuthUser", "0");
            }
        }

        var payload = new Dictionary<string, object>(body);
        var context = Context(Language, DateTimeOffset.UtcNow);
        if (client is { } custom && context["client"] is Dictionary<string, object> clientInfo)
        {
            clientInfo["clientName"] = custom.Name;
            clientInfo["clientVersion"] = custom.Version;
        }
        payload["context"] = context;
        // StringContent는 "; charset=utf-8"를 덧붙여서 ByteArrayContent로 Content-Type을 그대로 보낸다.
        request.Content = new ByteArrayContent(JsonBody.Serialize(payload));
        request.Content.Headers.TryAddWithoutValidation("Content-Type", "application/json");

        using var response = await SharedHttp.Client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var data = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        var status = (int)response.StatusCode;
        if (status is < 200 or >= 300)
        {
            DumpIfRequested(data, $"error-{status}-{endpoint.Replace("/", "_", StringComparison.Ordinal)}-{client?.Name ?? "WEB_REMIX"}");
            throw new InnerTubeException(status, Encoding.UTF8.GetString(data));
        }
        return data;
    }

    /// <summary>`{"client": {"clientName": "WEB_REMIX", "clientVersion": "1.YYYYMMDD.01.00", "hl": …}, "user": {}}`</summary>
    internal static Dictionary<string, object> Context(string language, DateTimeOffset date) => new()
    {
        ["client"] = new Dictionary<string, object>
        {
            ["clientName"] = "WEB_REMIX",
            ["clientVersion"] = "1." + date.UtcDateTime.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".01.00",
            ["hl"] = language,
        },
        ["user"] = new Dictionary<string, object>(),
    };

    /// <summary>지금 시각, music.youtube.com origin으로 만든 Authorization 값</summary>
    public static string SapisidHash(string sapisid) => SapisidHash(sapisid, Origin, DateTimeOffset.UtcNow);

    /// <summary>`SAPISIDHASH &lt;ts&gt;_&lt;sha1("&lt;ts&gt; &lt;SAPISID&gt; &lt;origin&gt;")&gt;` — origin이 X-Origin과 다르면 401이 난다.</summary>
    public static string SapisidHash(string sapisid, string origin, DateTimeOffset date)
    {
        // Swift Int(date.timeIntervalSince1970): 0 쪽으로 자른 초
        var timestamp = ((date.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks) / TimeSpan.TicksPerSecond).ToString(CultureInfo.InvariantCulture);
        var digest = SHA1.HashData(Encoding.UTF8.GetBytes($"{timestamp} {sapisid} {origin}"));
        return $"SAPISIDHASH {timestamp}_{Convert.ToHexStringLower(digest)}";
    }

    /// <summary>환경변수 YTM_DUMP_DIR가 있으면 원본 응답을 그 폴더에 저장한다 (파서 디버깅용). 이름: "&lt;name&gt;-&lt;밀리초&gt;.json"</summary>
    private static void DumpIfRequested(byte[] data, string name)
    {
        var directory = Environment.GetEnvironmentVariable("YTM_DUMP_DIR");
        if (string.IsNullOrEmpty(directory)) return;
        var stamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllBytes(Path.Combine(directory, $"{name}-{stamp}.json"), data);
        }
        catch (Exception)
        {
            // 디버깅용 저장이라 실패해도 요청은 계속한다 (Swift `try?`)
        }
    }
}

/// <summary>요청 본문 JSON (리플렉션 없이 직접 쓴다: AOT)</summary>
internal static class JsonBody
{
    private static readonly JsonWriterOptions Options = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    internal static byte[] Serialize(Dictionary<string, object> value)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, Options))
        {
            Write(writer, value);
        }
        return stream.ToArray();
    }

    private static void Write(Utf8JsonWriter writer, object value)
    {
        switch (value)
        {
            case string text: writer.WriteStringValue(text); break;
            case bool flag: writer.WriteBooleanValue(flag); break;
            case int number: writer.WriteNumberValue(number); break;
            case long number: writer.WriteNumberValue(number); break;
            case double number: writer.WriteNumberValue(number); break;
            case Dictionary<string, object> dictionary:
                writer.WriteStartObject();
                foreach (var (key, item) in dictionary)
                {
                    writer.WritePropertyName(key);
                    Write(writer, item);
                }
                writer.WriteEndObject();
                break;
            case IEnumerable<object> list:
                writer.WriteStartArray();
                foreach (var item in list) Write(writer, item);
                writer.WriteEndArray();
                break;
            default:
                throw new NotSupportedException($"JSON 본문에 쓸 수 없는 값: {value.GetType().Name}");
        }
    }
}
