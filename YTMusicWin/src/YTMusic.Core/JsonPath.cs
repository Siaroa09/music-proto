using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace YTMusic.Core;

/// <summary>
/// InnerTube 응답을 키(string)와 인덱스(int, 음수면 뒤에서부터)로 따라 내려가는 도구 (Swift JSONPath.swift).
/// 렌더러가 깊게 중첩돼 있어서 모델 역직렬화보다 이 방식이 훨씬 덜 깨진다.
/// Swift `JSONSerialization` 결과와 똑같이 동작하게 맞췄다: JSON null도 "있는 값"(NSNull)이고,
/// `as? String`/`as? NSNumber`/`as? [[String: Any]]` 같은 캐스트 규칙도 같다.
/// </summary>
public static partial class JsonPath
{
    /// <summary>InnerTube 응답은 기본 한도(64단계)보다 깊다.</summary>
    internal static readonly JsonDocumentOptions DocumentOptions = new() { MaxDepth = 1024 };

    internal static JsonDocument Parse(ReadOnlyMemory<byte> utf8Json) => JsonDocument.Parse(utf8Json, DocumentOptions);

    internal static JsonDocument Parse(string json) => JsonDocument.Parse(json, DocumentOptions);

    /// <summary>Swift `dig`. 값이 JSON null이어도 null이 아닌 JsonElement(ValueKind.Null)를 돌려준다 (NSNull과 같다).</summary>
    internal static JsonElement? Dig(JsonElement? value, params ReadOnlySpan<object> path)
    {
        if (value is not JsonElement current) return null;
        foreach (var key in path)
        {
            switch (key)
            {
                case string name:
                    if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(name, out var child)) return null;
                    current = child;
                    break;
                case int index:
                    if (current.ValueKind != JsonValueKind.Array) return null;
                    var count = current.GetArrayLength();
                    var resolved = index < 0 ? count + index : index;
                    if (resolved < 0 || resolved >= count) return null;
                    current = current[resolved];
                    break;
                default:
                    return null;
            }
        }
        return current;
    }

    /// <summary>`as? String`</summary>
    internal static string? Str(JsonElement? value) =>
        value is { ValueKind: JsonValueKind.String } element ? element.GetString() : null;

    /// <summary>`as? [Any]`</summary>
    internal static JsonElement? Arr(JsonElement? value) =>
        value is { ValueKind: JsonValueKind.Array } ? value : null;

    /// <summary>`as? [String: Any]`</summary>
    internal static JsonElement? Obj(JsonElement? value) =>
        value is { ValueKind: JsonValueKind.Object } ? value : null;

    /// <summary>`as? [Any] ?? []`</summary>
    internal static IEnumerable<JsonElement> Items(JsonElement? value) =>
        value is { ValueKind: JsonValueKind.Array } array ? array.EnumerateArray() : [];

    /// <summary>`as? [[String: Any]]`: 배열이고 모든 원소가 객체일 때만 성공 (하나라도 아니면 통째로 실패)</summary>
    internal static List<JsonElement>? ObjectArray(JsonElement? value)
    {
        if (value is not { ValueKind: JsonValueKind.Array } array) return null;
        var list = new List<JsonElement>(array.GetArrayLength());
        foreach (var element in array.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object) return null;
            list.Add(element);
        }
        return list;
    }

    /// <summary>`[String: Any]`의 키가 있는지 (`dict[key] != nil`, JSON null도 있음)</summary>
    internal static bool Has(JsonElement element, string key) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(key, out _);

    /// <summary>`as? NSNumber`의 doubleValue. JSON true/false도 NSNumber라 1/0.</summary>
    internal static double? Number(JsonElement? value) => value?.ValueKind switch
    {
        JsonValueKind.Number => value.Value.GetDouble(),
        JsonValueKind.True => 1,
        JsonValueKind.False => 0,
        _ => null,
    };

    /// <summary>`as? NSNumber`의 intValue: 정수는 그대로, 실수는 0 쪽으로 자른다.</summary>
    internal static long? NumberInt(JsonElement? value) => value?.ValueKind switch
    {
        JsonValueKind.Number => value.Value.TryGetInt64(out var integer) ? integer : (long)value.Value.GetDouble(),
        JsonValueKind.True => 1,
        JsonValueKind.False => 0,
        _ => null,
    };

    /// <summary>`as? Bool` (NSNumber 0/1도 Bool로 바뀐다)</summary>
    internal static bool? Bool(JsonElement? value)
    {
        switch (value?.ValueKind)
        {
            case JsonValueKind.True: return true;
            case JsonValueKind.False: return false;
            case JsonValueKind.Number:
                var number = value.Value.GetDouble();
                return number == 1 ? true : number == 0 ? false : null;
            default: return null;
        }
    }

    /// <summary>BrowseParser.intValue: NSNumber면 intValue, 문자열이면 Int(문자열)</summary>
    internal static long? IntValue(JsonElement? value) =>
        value?.ValueKind == JsonValueKind.String ? SwiftText.ParseInt(value.Value.GetString()) : NumberInt(value);

    /// <summary>`{"runs": [{"text": "a"}, {"text": " • "}, ...]}` 의 runs 배열을 한 줄로 합친다.</summary>
    internal static string JoinRuns(JsonElement? runs)
    {
        if (ObjectArray(runs) is not { } list) return "";
        var builder = new StringBuilder();
        foreach (var run in list)
        {
            if (run.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String) builder.Append(text.GetString());
        }
        return builder.ToString();
    }

    /// <summary>썸네일 배열에서 가장 큰(마지막) 것을 고른다.</summary>
    internal static Uri? BestThumbnail(JsonElement? thumbnails)
    {
        if (ObjectArray(thumbnails) is not { Count: > 0 } list || Str(Dig(list[^1], "url")) is not { } raw) return null;
        if (raw.StartsWith("//", StringComparison.Ordinal)) raw = "https:" + raw;
        return UrlText.FromString(raw);
    }

    /// <summary>
    /// googleusercontent / ggpht 썸네일 주소의 크기 지시자(`=w120-h120…`, `=s88…`)를 바꿔 더 선명한 이미지를 받는다.
    /// 다른 호스트(i.ytimg.com 등)는 그대로 둔다.
    /// </summary>
    public static Uri? Resized(Uri? url, int pixels)
    {
        if (url is null || !url.IsAbsoluteUri) return url;
        var host = url.Host;
        if (!host.Contains("googleusercontent", StringComparison.Ordinal) && !host.Contains("ggpht", StringComparison.Ordinal)) return url;
        var text = url.OriginalString;
        var size = pixels.ToString(CultureInfo.InvariantCulture);
        var match = WidthHeight().Match(text);
        if (match.Success)
        {
            text = string.Concat(text.AsSpan(0, match.Index), "=w" + size + "-h" + size, text.AsSpan(match.Index + match.Length));
        }
        else if ((match = Side().Match(text)).Success)
        {
            text = string.Concat(text.AsSpan(0, match.Index), "=s" + size, text.AsSpan(match.Index + match.Length));
        }
        return UrlText.FromString(text) ?? url;
    }

    [GeneratedRegex(@"=w\d+-h\d+")]
    private static partial Regex WidthHeight();

    [GeneratedRegex(@"=s\d+")]
    private static partial Regex Side();
}

/// <summary>Swift 문자열·숫자 변환 규칙을 그대로 옮긴 것</summary>
internal static class SwiftText
{
    /// <summary>`nonEmpty`</summary>
    internal static string? NonEmpty(string text) => text.Length == 0 ? null : text;

    /// <summary>Swift `Int(String)`: 앞뒤 공백 없이 부호와 ASCII 숫자만, 64비트 넘으면 실패</summary>
    internal static long? ParseInt(string? text)
    {
        if (string.IsNullOrEmpty(text) || text[^1] == '\0') return null;
        return long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) ? value : null;
    }

    /// <summary>Swift `Double(String)` (strtod 형식): 공백 불가, inf/nan 허용</summary>
    internal static double? ParseDouble(string? text)
    {
        if (string.IsNullOrEmpty(text) || text[^1] == '\0') return null;
        switch (text.ToLowerInvariant())
        {
            case "inf" or "+inf" or "infinity" or "+infinity": return double.PositiveInfinity;
            case "-inf" or "-infinity": return double.NegativeInfinity;
            case "nan" or "+nan" or "-nan": return double.NaN;
        }
        foreach (var c in text)
        {
            if (!(c is >= '0' and <= '9' or '+' or '-' or '.' or 'e' or 'E')) return null;
        }
        const NumberStyles style = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent;
        return double.TryParse(text, style, CultureInfo.InvariantCulture, out var value) ? value : null;
    }

    /// <summary>`CharacterSet.whitespaces`: 유니코드 Zs + 탭</summary>
    internal static bool IsSwiftWhitespace(char c) =>
        c == '\t' || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.SpaceSeparator;

    /// <summary>`trimmingCharacters(in: .whitespaces)` (줄바꿈은 지우지 않는다)</summary>
    internal static string TrimWhitespaces(string text)
    {
        int start = 0, end = text.Length;
        while (start < end && IsSwiftWhitespace(text[start])) start++;
        while (end > start && IsSwiftWhitespace(text[end - 1])) end--;
        return text[start..end];
    }

    /// <summary>`CharacterSet.whitespacesAndNewlines`: 위 + 줄바꿈(U+000A–000D, U+0085, U+2028, U+2029)</summary>
    internal static bool IsSwiftWhitespaceOrNewline(char c) =>
        IsSwiftWhitespace(c) || c is >= '\u000A' and <= '\u000D' or '\u0085' or '\u2028' or '\u2029';

    /// <summary>`trimmingCharacters(in: .whitespacesAndNewlines)`</summary>
    internal static string TrimWhitespacesAndNewlines(string text)
    {
        int start = 0, end = text.Length;
        while (start < end && IsSwiftWhitespaceOrNewline(text[start])) start++;
        while (end > start && IsSwiftWhitespaceOrNewline(text[end - 1])) end--;
        return text[start..end];
    }

    /// <summary>`components(separatedBy: .whitespacesAndNewlines)`에서 빈 조각을 뺀 것</summary>
    internal static string[] Words(string text) =>
        text.Split(text.Where(IsSwiftWhitespaceOrNewline).Distinct().ToArray(), StringSplitOptions.RemoveEmptyEntries);
}

/// <summary>Swift `URL(string:)`·`URLComponents`와 같은 주소 문자열 만들기</summary>
internal static class UrlText
{
    private const string Unreserved = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-._~";

    /// <summary>
    /// Swift `URL(string:)` (macOS 14+): 빈 문자열은 nil, URL에 쓸 수 없는 글자는 퍼센트 인코딩해서 받아 준다.
    /// 만든 Uri의 OriginalString이 Swift `absoluteString`과 같다.
    /// </summary>
    internal static Uri? FromString(string raw)
    {
        if (raw.Length == 0) return null;
        var text = EncodeInvalid(raw);
        return Uri.TryCreate(text, UriKind.RelativeOrAbsolute, out var uri) ? uri : null;
    }

    /// <summary>`URLQueryItem` 값 인코딩: urlQueryAllowed에서 &amp;와 =를 뺀 것만 그대로 둔다 (+ / ? 는 그대로).</summary>
    internal static string EncodeQuery(string value) => Encode(value, Unreserved + "!$'()*+,;:@/?");

    /// <summary>`URLComponents.path` 인코딩 (urlPathAllowed)</summary>
    internal static string EncodePath(string value) => Encode(value, Unreserved + "!$&'()*+,;=:@/");

    private static string Encode(string value, string allowed)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var rune in value.EnumerateRunes())
        {
            if (rune.IsAscii && allowed.Contains((char)rune.Value)) builder.Append((char)rune.Value);
            else AppendEscaped(builder, rune);
        }
        return builder.ToString();
    }

    private static void AppendEscaped(StringBuilder builder, Rune rune)
    {
        Span<byte> bytes = stackalloc byte[4];
        var count = rune.EncodeToUtf8(bytes);
        for (var i = 0; i < count; i++) builder.Append('%').Append(bytes[i].ToString("X2", CultureInfo.InvariantCulture));
    }

    private static string EncodeInvalid(string raw)
    {
        // 대부분의 주소는 고칠 게 없다
        var schemeEnd = raw.IndexOf("://", StringComparison.Ordinal);
        var authorityStart = schemeEnd >= 0 ? schemeEnd + 3 : -1;
        var authorityEnd = authorityStart >= 0 ? raw.IndexOfAny(['/', '?', '#'], authorityStart) : -1;
        if (authorityStart >= 0 && authorityEnd < 0) authorityEnd = raw.Length;

        StringBuilder? builder = null;
        var inFragment = false;
        var i = 0;
        foreach (var rune in raw.EnumerateRunes())
        {
            var c = rune.IsBmp ? (char)rune.Value : '\0';
            bool keep;
            if (!rune.IsAscii) keep = false;
            else if (Unreserved.Contains(c) || "!$&'()*+,;=:@/?".Contains(c)) keep = true;
            else if (c == '%') keep = i + 2 < raw.Length && Uri.IsHexDigit(raw[i + 1]) && Uri.IsHexDigit(raw[i + 2]);
            else if (c == '#') { keep = !inFragment; inFragment = true; }
            else if (c is '[' or ']') keep = i >= authorityStart && i < authorityEnd;
            else keep = false;

            if (!keep && builder == null) builder = new StringBuilder(raw, 0, i, raw.Length + 16);
            if (builder != null)
            {
                if (keep) builder.Append(rune.ToString());
                else AppendEscaped(builder, rune);
            }
            i += rune.Utf16SequenceLength;
        }
        return builder?.ToString() ?? raw;
    }
}
