using System.Globalization;
using System.Text;
using System.Text.Json;
using static YTMusic.Core.JsonPath;

namespace YTMusic.Core;

/// <summary>가사 한 줄. 시간 정보가 있으면 Start/End(초)가 채워진다.</summary>
public sealed record LyricLine(int Id, string Text, double? Start = null, double? End = null);

public sealed class Lyrics
{
    public IReadOnlyList<LyricLine> Lines { get; }
    /// <summary>모든 줄에 시간이 있으면 true (노래에 맞춰 넘어갈 수 있다)</summary>
    public bool IsSynced { get; }
    /// <summary>예: "출처: LyricFind"</summary>
    public string? Source { get; }

    public Lyrics(IReadOnlyList<LyricLine> lines, bool isSynced, string? source)
    {
        Lines = lines;
        IsSynced = isSynced;
        Source = source;
    }

    /// <summary>time(초)에 불러야 하는 줄의 위치. 첫 줄 전이면 null. (이분 탐색)</summary>
    public int? LineIndex(double time)
    {
        if (!IsSynced || Lines.Count == 0 || Lines[0].Start is not { } first || !(time >= first)) return null;
        int low = 0, high = Lines.Count - 1;
        while (low < high)
        {
            var mid = (low + high + 1) / 2;
            if ((Lines[mid].Start ?? 0) <= time) low = mid; else high = mid - 1;
        }
        return low;
    }
}

/// <summary>
/// 화면에 늘어놓을 가사 행: 가사 줄 + 간주(전주·중간 간주·빈 줄) 자리.
/// LRC는 줄의 시작 시각만 있어서, 줄을 다 부르는 시간을 글자 수로 어림해 그 뒤로 길게 비면 간주로 본다.
/// </summary>
public sealed class LyricTimeline
{
    /// <summary>행: <see cref="Row.Line"/> 또는 <see cref="Row.Interlude"/></summary>
    public abstract record Row
    {
        private Row() { }

        public abstract int Id { get; }
        public abstract double? Start { get; }

        /// <summary>가사 줄</summary>
        public sealed record Line(LyricLine Value) : Row
        {
            public override int Id => Value.Id;
            public override double? Start => Value.Start;
        }

        /// <summary>간주 구간 [start, end). Id는 가사 줄 id와 겹치지 않게 음수.</summary>
        public sealed record Interlude : Row
        {
            private readonly double _start;

            public Interlude(int id, double start, double end)
            {
                Id = id;
                _start = start;
                End = end;
            }

            public override int Id { get; }
            public override double? Start => _start;
            /// <summary>간주 시작 (null이 아닌 값)</summary>
            public double From => _start;
            public double End { get; }

            public void Deconstruct(out int id, out double start, out double end) => (id, start, end) = (Id, _start, End);
        }
    }

    public IReadOnlyList<Row> Rows { get; }
    public bool IsSynced { get; }

    /// <summary>첫 가사가 이보다 늦게 시작하면 전주 표시를 단다 (초)</summary>
    internal const double IntroThreshold = 5.0;
    /// <summary>줄을 다 부른 뒤 다음 줄까지 이만큼 비면 간주 (초)</summary>
    internal const double GapThreshold = 6.0;

    /// <param name="interludes">false면 간주 행을 만들지 않는다 (설정의 "간주 표시").</param>
    public LyricTimeline(Lyrics lyrics, bool interludes = true)
    {
        IsSynced = lyrics.IsSynced;
        if (!lyrics.IsSynced)
        {
            Rows = lyrics.Lines.Select(line => (Row)new Row.Line(line)).ToList();
            return;
        }
        var lines = lyrics.Lines;
        var rows = new List<Row>();
        var nextId = -1;
        void AddInterlude(double start, double end)
        {
            if (!interludes) return;
            rows.Add(new Row.Interlude(nextId, start, end));
            nextId -= 1;
        }

        if (lines.Count > 0 && !IsBlank(lines[0]) && lines[0].Start is { } firstStart && firstStart >= IntroThreshold)
        {
            AddInterlude(0, firstStart);
        }
        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index];
            var start = line.Start ?? 0;
            var next = index + 1 < lines.Count ? lines[index + 1] : null;
            if (IsBlank(line))
            {
                // 빈 줄(♪)은 다음 줄까지가 간주. 너무 짧으면 그냥 뺀다.
                if (next?.Start is { } blankNextStart && blankNextStart - start >= 3) AddInterlude(start, blankNextStart);
                continue;
            }
            rows.Add(new Row.Line(line));
            if (next == null || IsBlank(next) || next.Start is not { } nextStart) continue;
            var end = start + SingingTime(line.Text);
            if (nextStart - end >= GapThreshold) AddInterlude(end, nextStart);
        }
        Rows = rows;
    }

    /// <summary>time에 켜져야 할 행의 위치: 시작 시각이 time 이하인 마지막 행. 첫 행 전이면 null.</summary>
    public int? ActiveRow(double time)
    {
        if (!IsSynced) return null;
        int low = 0, high = Rows.Count - 1;
        int? found = null;
        while (low <= high)
        {
            var mid = (low + high) / 2;
            if ((Rows[mid].Start ?? 0) <= time)
            {
                found = mid;
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }
        return found;
    }

    internal static bool IsBlank(LyricLine line)
    {
        var text = SwiftText.TrimWhitespaces(line.Text);
        return text.Length == 0 || text == "♪" || text == "♫" || text == "…";
    }

    /// <summary>한 줄을 부르는 데 걸리는 시간 어림 (글자당 0.3초, 2.5…7초). 글자는 공백이 아닌 문자소(grapheme) 수.</summary>
    internal static double SingingTime(string text)
    {
        var letters = 0;
        var elements = StringInfo.GetTextElementEnumerator(text);
        while (elements.MoveNext())
        {
            var element = elements.GetTextElement();
            if (!Rune.IsWhiteSpace(Rune.GetRuneAt(element, 0))) letters++;
        }
        return Math.Min(Math.Max(letters * 0.3, 2.5), 7);
    }
}

/// <summary>가사 응답 파서 (ytmusicapi get_lyrics와 같은 경로)</summary>
public static class LyricsParser
{
    /// <summary>모바일 클라이언트(ANDROID_MUSIC) 응답의 시간 가사, 없으면 일반 가사. 가사가 없으면 null.</summary>
    public static Lyrics? Parse(ReadOnlyMemory<byte> utf8Json)
    {
        using var document = JsonPath.Parse(utf8Json);
        return Parse(document.RootElement);
    }

    public static Lyrics? Parse(string json)
    {
        using var document = JsonPath.Parse(json);
        return Parse(document.RootElement);
    }

    internal static Lyrics? Parse(JsonElement root)
    {
        if (Dig(root, "contents", "elementRenderer", "newElement", "type", "componentType",
                "model", "timedLyricsModel", "lyricsData") is { } lyricsData
            && Arr(Dig(lyricsData, "timedLyricsData")) is { } raw && raw.GetArrayLength() > 0)
        {
            var lines = new List<LyricLine>();
            var allTimed = true;
            var index = 0;
            foreach (var item in raw.EnumerateArray())
            {
                var text = Str(Dig(item, "lyricLine")) ?? "";
                var start = Milliseconds(Dig(item, "cueRange", "startTimeMilliseconds"));
                var end = Milliseconds(Dig(item, "cueRange", "endTimeMilliseconds"));
                if (start == null) allTimed = false;
                var rawId = Dig(item, "cueRange", "metadata", "id");
                var id = NumberInt(rawId) ?? SwiftText.ParseInt(Str(rawId) ?? "") ?? index;
                lines.Add(new LyricLine((int)id, text, start, end));
                index++;
            }
            return new Lyrics(lines, allTimed, Str(Dig(lyricsData, "sourceMessage")));
        }

        // 일반 가사: contents.sectionListRenderer.contents[0].musicDescriptionShelfRenderer.description
        var shelf = Dig(root, "contents", "sectionListRenderer", "contents", 0, "musicDescriptionShelfRenderer");
        var plain = JoinRuns(Dig(shelf, "description", "runs"));
        if (plain.Length == 0) return null;
        var source = SwiftText.NonEmpty(JoinRuns(Dig(shelf, "footer", "runs"))) ?? SwiftText.NonEmpty(JoinRuns(Dig(shelf, "runs")));
        var plainLines = plain.Split('\n').Select((text, i) => new LyricLine(i, text)).ToList();
        return new Lyrics(plainLines, false, source);
    }

    private static double? Milliseconds(JsonElement? raw)
    {
        if (Number(raw) is { } number) return number / 1000;
        if (SwiftText.ParseDouble(Str(raw)) is { } value) return value / 1000;
        return null;
    }
}

/// <summary>검색창 아래 추천: 검색어 몇 개 + 곡·아티스트 같은 바로가기</summary>
public sealed class SearchSuggestions
{
    public List<string> Queries { get; set; } = [];
    public List<MediaItem> Items { get; set; } = [];

    public bool IsEmpty => Queries.Count == 0 && Items.Count == 0;

    /// <summary>`music/get_search_suggestions` 응답: contents[0]은 검색어, contents[1]은 항목(있으면)</summary>
    public static SearchSuggestions Parse(ReadOnlyMemory<byte> utf8Json)
    {
        using var document = JsonPath.Parse(utf8Json);
        return Parse(document.RootElement);
    }

    public static SearchSuggestions Parse(string json)
    {
        using var document = JsonPath.Parse(json);
        return Parse(document.RootElement);
    }

    internal static SearchSuggestions Parse(JsonElement root)
    {
        var result = new SearchSuggestions();
        foreach (var section in JsonPath.Items(Dig(root, "contents")))
        {
            foreach (var entry in JsonPath.Items(Dig(section, "searchSuggestionsSectionRenderer", "contents")))
            {
                if ((Dig(entry, "searchSuggestionRenderer") ?? Dig(entry, "historySuggestionRenderer")) is { } renderer)
                {
                    var query = Str(Dig(renderer, "navigationEndpoint", "searchEndpoint", "query"))
                        ?? JoinRuns(Dig(renderer, "suggestion", "runs"));
                    if (query.Length != 0) result.Queries.Add(query);
                }
                else if (BrowseParser.Item(entry) is { } item)
                {
                    result.Items.Add(item);
                }
            }
        }
        return result;
    }
}
