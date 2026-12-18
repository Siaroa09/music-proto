using static YTMusic.Core.JsonPath;

namespace YTMusic.Core;

/// <summary>로그인한 Google 계정의 표시 정보 (YouTube Music 오른쪽 위 프로필 메뉴와 같은 내용, Swift Account.swift)</summary>
/// <param name="Handle">"@handle" (채널이 없으면 null)</param>
public sealed record AccountInfo(string Name, string? Handle = null, Uri? PhotoUrl = null);

/// <summary>`account/account_menu` 응답 파서 (ytmusicapi get_account_info와 같은 경로)</summary>
public static class AccountParser
{
    public static AccountInfo? Parse(byte[] data)
    {
        using var document = JsonPath.Parse(data);
        var header = Dig(document.RootElement, "actions", 0, "openPopupAction", "popup", "multiPageMenuRenderer",
                         "header", "activeAccountHeaderRenderer");
        var name = JoinRuns(Dig(header, "accountName", "runs"));
        if (name.Length == 0) return null;
        var handle = SwiftText.NonEmpty(JoinRuns(Dig(header, "channelHandle", "runs")));
        // 가장 큰 사진 (너비가 같으면 앞의 것)
        JsonElementBox? best = null;
        foreach (var photo in Items(Dig(header, "accountPhoto", "thumbnails")))
        {
            var width = IntValue(Dig(photo, "width")) ?? 0;
            if (best == null || width > best.Width) best = new JsonElementBox(Str(Dig(photo, "url")), width);
        }
        var url = best?.Url is { } raw ? UrlText.FromString(raw.StartsWith("//", StringComparison.Ordinal) ? "https:" + raw : raw) : null;
        return new AccountInfo(name, handle, url);
    }

    private sealed record JsonElementBox(string? Url, long Width);
}
