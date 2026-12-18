// 사용법 (Swift ytm-probe와 같은 명령)
//   dotnet ytm-probe.dll                              # 비로그인 홈을 받아서 선반 목록 출력
//   dotnet ytm-probe.dll --file x.json                # 저장해 둔 응답(YTM_DUMP_DIR)을 파싱만
//   dotnet ytm-probe.dll --next-file next-….json      # 저장해 둔 next 응답의 재생 큐
//   dotnet ytm-probe.dll --browse FEmusic_home        # 비로그인으로 browse 응답을 받아 파싱
//   dotnet ytm-probe.dll --lrc x.lrc                  # LRC 파일의 간주 자리 확인
//   dotnet ytm-probe.dll --lyrics "곡명" "아티스트" "앨범" 263 [기준가사.txt]   # LRCLIB 싱크 가사 찾기 (앨범 모르면 -)
//   dotnet ytm-probe.dll --genie "곡명" "아티스트" [길이|-] [기준가사.txt]   # 지니 시간 가사 찾기
//   dotnet ytm-probe.dll --lyrics-pick r.json "곡명" "아티스트" "앨범" 263 [기준가사.txt]  # 저장한 q 검색 결과에서 고르기
//   dotnet ytm-probe.dll --hash SAPISID [unix초]      # Authorization 헤더 값 (시각을 주면 그 시각으로)
//   dotnet ytm-probe.dll --canonical x.json           # 파싱 결과 전체를 정렬된 JSON으로 (Swift와 바이트 비교용)

using System.Globalization;
using System.Numerics;
using System.Text;
using YTMusic.Core;
using YTMusic.Probe;

var arguments = args;
var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { NewLine = "\n" };

string? ValueAfter(string flag)
{
    var index = Array.IndexOf(arguments, flag);
    return index >= 0 && index + 1 < arguments.Length ? arguments[index + 1] : null;
}

void Print(string line) => stdout.WriteLine(line);

static string Prefix(string text, int count)
{
    var info = new StringInfo(text);
    return info.LengthInTextElements > count ? info.SubstringByTextElements(0, count) : text;
}

static string Bool(bool value) => value ? "true" : "false";

static string LayoutName(ShelfLayout layout) => layout.Kind switch
{
    ShelfLayoutKind.Carousel => "carousel",
    ShelfLayoutKind.RowCarousel => $"rowCarousel(rows: {layout.Rows})",
    ShelfLayoutKind.List => "list",
    ShelfLayoutKind.Grid => "grid",
    ShelfLayoutKind.TopResult => "topResult",
    _ => "tracks",
};

static string KindName(MediaKind kind) => kind.ToString().ToLowerInvariant();

static string ShapeName(ThumbnailShape shape) => shape.ToString().ToLowerInvariant();

/// printf "%{width}.{precision}f": 정확한 이진값을 반올림한다 (동률이면 짝수 쪽, C printf와 같다).
static string FormatFixed(double value, int precision, int width = 0)
{
    string text;
    if (double.IsNaN(value)) text = "nan";
    else if (double.IsInfinity(value)) text = value > 0 ? "inf" : "-inf";
    else
    {
        var bits = BitConverter.DoubleToInt64Bits(Math.Abs(value));
        var exponent = (int)((bits >> 52) & 0x7FF);
        var mantissa = bits & 0xF_FFFF_FFFF_FFFFL;
        if (exponent == 0) exponent = 1; else mantissa |= 1L << 52;
        exponent -= 1075; // 값 = mantissa × 2^exponent
        var scaled = new BigInteger(mantissa) * BigInteger.Pow(10, precision);
        if (exponent >= 0)
        {
            scaled <<= exponent;
        }
        else
        {
            var denominator = BigInteger.One << -exponent;
            var quotient = BigInteger.DivRem(scaled, denominator, out var remainder);
            var compare = (remainder * 2).CompareTo(denominator);
            if (compare > 0 || (compare == 0 && !quotient.IsEven)) quotient += 1;
            scaled = quotient;
        }
        var digits = scaled.ToString(CultureInfo.InvariantCulture).PadLeft(precision + 1, '0');
        text = precision == 0 ? digits : digits[..^precision] + "." + digits[^precision..];
        if (double.IsNegative(value)) text = "-" + text;
    }
    return text.PadLeft(width);
}

void PrintPage(BrowsePage page)
{
    if (page.Title is { } title) Print($"페이지 제목: {title}");
    switch (page.Header)
    {
        case PageHeader.Artist { Value: var a }:
            Print($"아티스트 머리: {a.Name} | 배너={Bool(a.BannerUrl != null)} 사진={Bool(a.AvatarUrl != null)} | {a.Subscribers ?? "-"} | {a.MonthlyListeners ?? "-"} | 셔플={a.Shuffle?.PlaylistId ?? "-"} 믹스={a.Radio?.PlaylistId ?? "-"}");
            break;
        case PageHeader.Collection { Value: var c }:
            Print($"목록 머리: {c.Title} | {c.Subtitle} | {c.Stats ?? "-"} | 만든이={c.Owner ?? "-"}→{c.OwnerEndpoint?.BrowseId ?? "-"} | 앨범={Bool(c.IsAlbum)} | 재생={c.Play?.PlaylistId ?? "-"} 셔플={c.Shuffle?.PlaylistId ?? "-"} | 설명={(c.Description is { } d ? Prefix(d, 30) : "-")}");
            break;
    }
    if (page.AppendedItems.Count > 0) Print($"덧붙일 곡 {page.AppendedItems.Count}개");
    if (page.Message is { } message) Print($"안내 문구: {message}");
    if (page.Chips.Count > 0) Print("칩: " + string.Join(", ", page.Chips.Select(c => c.Title)));
    if (page.BackgroundUrl != null) Print("배경 이미지: 있음");
    var continuation = page.Continuation is { } token
        ? Prefix($"{(token.Kind == BrowseContinuationKind.Legacy ? "legacy" : "command")}(\"{token.Token}\")", 40) + "…"
        : "없음";
    Print($"선반 {page.Shelves.Count}개, 이어받기: {continuation}");
    foreach (var shelf in page.Shelves)
    {
        var strap = shelf.Strapline is { } s ? $"[{s}] " : "";
        Print($"\n■ {strap}{shelf.Title} ({shelf.Items.Count}) layout={LayoutName(shelf.Layout)} avatar={Bool(shelf.HeaderThumbnailUrl != null)} more={shelf.More?.BrowseId ?? "-"}");
        foreach (var item in shelf.Items.Take(3))
        {
            var play = item.Play is { } p ? $"  ▶ v={p.VideoId ?? "-"} list={p.PlaylistId ?? "-"}" : "  ▶ 없음";
            var endpoint = item.Endpoint is { } e ? $"  → {e.BrowseId}" : "";
            Print($"  - [{KindName(item.Kind)}/{ShapeName(item.Shape)}] {item.Title} — {item.Subtitle} | by={item.Byline ?? "-"} album={item.Album ?? "-"} ⏱{item.Duration ?? "-"} thumb={Bool(item.ThumbnailUrl != null)}{endpoint}{play}");
        }
    }
}

var exitCode = 0;
try
{
    if (ValueAfter("--canonical") is { } canonicalPath)
    {
        stdout.Write(Canonical.Render(canonicalPath));
        stdout.Write('\n');
    }
    else if (ValueAfter("--hash") is { } sapisid)
    {
        // 선택: --hash 다음다음 인자가 Unix 초면 그 시각으로 계산
        var next = Array.IndexOf(arguments, "--hash") + 2;
        if (next < arguments.Length && double.TryParse(arguments[next], NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
        {
            var date = DateTimeOffset.UnixEpoch.AddTicks((long)(seconds * TimeSpan.TicksPerSecond));
            Print(InnerTubeClient.SapisidHash(sapisid, InnerTubeClient.Origin, date));
        }
        else
        {
            Print(InnerTubeClient.SapisidHash(sapisid));
        }
    }
    else if (ValueAfter("--next-file") is { } nextPath)
    {
        var queue = WatchParser.Parse(File.ReadAllBytes(nextPath));
        Print($"큐: {queue.Title ?? "-"} list={queue.PlaylistId ?? "-"} 곡 {queue.Tracks.Count}개, 선택={queue.SelectedIndex?.ToString(CultureInfo.InvariantCulture) ?? "-"}, 이어받기={Bool(queue.Continuation != null)}");
        foreach (var (t, i) in queue.Tracks.Take(6).Select((t, i) => (t, i)))
        {
            Print($"  {i}. {t.Title} — {t.Artist} [{t.Album ?? "-"}] {t.Length ?? ""} thumb={Bool(t.ThumbnailUrl != null)}");
        }
    }
    else if (ValueAfter("--browse") is { } browseId)
    {
        // 비로그인으로 browse 응답을 받아 YTM_DUMP_DIR에 저장하고 파싱 결과를 출력
        PrintPage(await new InnerTubeClient(null).BrowseAsync(new BrowseEndpoint(browseId)));
    }
    else if (ValueAfter("--lyrics-pick") is { } pickPath)
    {
        // 저장해 둔 LRCLIB 검색 결과에서 다른 이름으로 올라간 같은 곡 고르기 (네트워크 없음)
        // --lyrics-pick results.json "곡명" "아티스트" ["앨범"|-] 길이(초) [기준가사.txt]
        var rest = arguments.SkipWhile(a => a != "--lyrics-pick").Skip(2).ToArray();
        using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(pickPath));
        var results = document.RootElement.EnumerateArray().Where(e => e.ValueKind == System.Text.Json.JsonValueKind.Object).ToList();
        var reference = rest.Length > 4 ? File.ReadAllText(rest[4], Encoding.UTF8) : null;
        var pick = LRCLibClient.RenamedMatch(results, rest[0], rest[1], rest[2] == "-" ? null : rest[2],
                                             double.Parse(rest[3], CultureInfo.InvariantCulture), reference);
        static string Field(System.Text.Json.JsonElement e, string key) =>
            e.TryGetProperty(key, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString()! : "-";
        Print(pick is { } p ? $"고름: {Field(p, "trackName")} / {Field(p, "artistName")} / {Field(p, "albumName")}" : "고른 것 없음");
    }
    else if (ValueAfter("--genie") is { } genieTitle)
    {
        // 지니 시간 가사 찾기: --genie "곡명" "아티스트" [길이(초)|-] [기준가사.txt]
        var rest = arguments.SkipWhile(a => a != "--genie").Skip(2).ToArray();
        var artist = rest.Length > 0 ? rest[0] : "";
        double? duration = rest.Length > 1 && double.TryParse(rest[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) ? seconds : null;
        var referenceText = rest.Length > 2 && File.Exists(rest[2]) ? File.ReadAllText(rest[2], Encoding.UTF8) : null;
        Func<Task<string?>>? reference = referenceText == null ? null : () => Task.FromResult<string?>(referenceText);
        if (await new GenieLyricsClient().SyncedLyricsAsync(genieTitle, artist, duration, reference) is { } lyrics)
        {
            Print($"싱크 가사 {lyrics.Lines.Count}줄 ({lyrics.Source ?? "-"}), 마지막 {FormatFixed(lyrics.Lines[^1].Start ?? 0, 1)}초");
            foreach (var line in lyrics.Lines.Take(3)) Print(FormatFixed(line.Start ?? 0, 2, 7) + "  " + line.Text);
        }
        else
        {
            Print("싱크 가사 없음");
        }
    }
    else if (ValueAfter("--lyrics") is { } lyricsTitle)
    {
        // LRCLIB 싱크 가사 찾기: --lyrics "곡명" "아티스트" ["앨범"|-] [길이(초)]
        var rest = arguments.SkipWhile(a => a != "--lyrics").Skip(2).ToArray();
        var artist = rest.Length > 0 ? rest[0] : "";
        var album = rest.Length > 1 && rest[1] != "-" ? rest[1] : null;
        double? duration = rest.Length > 2 && double.TryParse(rest[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) ? seconds : null;
        var referenceText = rest.Length > 3 && File.Exists(rest[3]) ? File.ReadAllText(rest[3], Encoding.UTF8) : null;
        Func<Task<string?>>? reference = referenceText == null ? null : () => Task.FromResult<string?>(referenceText);
        if (await new LRCLibClient().SyncedLyricsAsync(lyricsTitle, artist, album, duration, reference) is { } lyrics)
        {
            Print($"싱크 가사 {lyrics.Lines.Count}줄 ({lyrics.Source ?? "-"})");
            foreach (var line in lyrics.Lines.Take(3)) Print(FormatFixed(line.Start ?? 0, 2, 7) + "  " + line.Text);
        }
        else
        {
            Print("싱크 가사 없음");
        }
    }
    else if (ValueAfter("--lrc") is { } lrcPath)
    {
        // LRC 파일의 간주 자리 확인
        var lines = LRCLibClient.ParseLRC(File.ReadAllText(lrcPath, Encoding.UTF8));
        var timeline = new LyricTimeline(new Lyrics(lines, true, null));
        foreach (var row in timeline.Rows)
        {
            switch (row)
            {
                case LyricTimeline.Row.Line line:
                    Print(FormatFixed(line.Value.Start ?? 0, 2, 7) + "  " + line.Value.Text);
                    break;
                case LyricTimeline.Row.Interlude(_, var start, var end):
                    Print(FormatFixed(start, 2, 7) + "  ··· 간주 " + FormatFixed(end - start, 1) + "초");
                    break;
            }
        }
    }
    else if (ValueAfter("--file") is { } filePath)
    {
        PrintPage(BrowseParser.Parse(File.ReadAllBytes(filePath)));
    }
    else
    {
        PrintPage(await new InnerTubeClient(null).HomeAsync());
    }
}
catch (Exception error)
{
    Print($"오류: {error.Message}");
    exitCode = 1;
}
stdout.Flush();
return exitCode;
