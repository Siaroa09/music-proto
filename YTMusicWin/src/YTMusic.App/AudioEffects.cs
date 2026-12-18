using System.Globalization;
using System.Text.Json.Nodes;

namespace YTMusic.App;

/// <summary>10밴드 이퀄라이저 프리셋 (dB, 32Hz…16kHz). id가 "user."로 시작하면 내 프리셋.</summary>
public sealed record EqPreset(string Id, string Name, double[] Gains, double Preamp = 0)
{
    public bool IsUserPreset => Id.StartsWith("user.", StringComparison.Ordinal);
}

/// <summary>이퀄라이저 밴드와 기본 프리셋 (Mac AudioSettings.swift와 같은 값)</summary>
public static class Equalizer
{
    public static readonly double[] Frequencies = [32, 64, 125, 250, 500, 1000, 2000, 4000, 8000, 16000];
    public static readonly string[] BandLabels = ["32", "64", "125", "250", "500", "1K", "2K", "4K", "8K", "16K"];
    public const double Range = 12;
    public static double[] Flat => new double[10];

    public static readonly EqPreset[] BuiltIns =
    [
        new("flat", "평탄 (그대로)", new double[10]),
        new("acoustic", "어쿠스틱", [5, 4.9, 4, 1, 1.8, 1.8, 3.5, 4.1, 3.6, 2.2]),
        new("bassBoost", "베이스 부스트", [5.5, 4.3, 3.4, 2.4, 1.3, 0, 0, 0, 0, 0]),
        new("bassReduce", "베이스 줄이기", [-5.5, -4.3, -3.4, -2.4, -1.3, 0, 0, 0, 0, 0]),
        new("classical", "클래식", [4.8, 3.8, 3, 2.5, -1.5, -1.5, 0, 2.3, 3.3, 3.8]),
        new("dance", "댄스", [3.6, 6.6, 5, 0, 1.9, 3.7, 5.2, 4.5, 3.6, 0]),
        new("deep", "딥", [5, 3.6, 1.8, 1, 2.9, 2.5, 1.5, -2.2, -3.6, -4.6]),
        new("electronic", "일렉트로닉", [4.3, 3.8, 1.2, 0, -2.2, 2.2, 0.9, 1.3, 4, 4.8]),
        new("hiphop", "힙합", [5, 4.3, 1.5, 3, -1, -1, 1.5, -0.5, 2, 3]),
        new("jazz", "재즈", [4, 3, 1.5, 2.3, -1.5, -1.5, 0, 1.5, 3, 3.8]),
        new("latin", "라틴", [4.5, 3, 0, 0, -1.5, -1.5, -1.5, 0, 3, 4.5]),
        new("loudness", "라우드니스", [6, 4, 0, 0, -2, 0, -1, -5, 5, 1]),
        new("lounge", "라운지", [-3, -1.5, -0.5, 1.5, 4, 2.5, 0, -1.5, 2, 1]),
        new("piano", "피아노", [3, 2, 0, 2.5, 3, 1.5, 3.5, 4.5, 3, 3.5]),
        new("pop", "팝", [-1.5, -1, 0, 2, 4, 4, 2, 0, -1, -1.5]),
        new("rnb", "R&B", [2.6, 6.9, 5.7, 1.3, -2.3, -1.5, 2.3, 2.6, 3, 3.8]),
        new("rock", "록", [5, 4, 3, 1.5, -0.5, -1, 0.5, 2.5, 3.5, 4.5]),
        new("lateNight", "늦은 밤 (작게 들을 때)", [4.5, 4, 2.3, -1, -2.4, -2.4, -1, 2.3, 4.5, 4]),
        new("smallSpeakers", "작은 스피커", [5.5, 4.3, 3.5, 2.5, 1.3, 0, -1.3, -2.3, -3.5, -4.3]),
        new("vocal", "보컬 강조", [-1.5, -3, -3, 1.5, 3.5, 3.5, 3, 1.5, 0, -1.5]),
        new("trebleBoost", "고음 부스트", [0, 0, 0, 0, 0, 1.3, 2.5, 3.4, 4.3, 5.5]),
        new("trebleReduce", "고음 줄이기", [0, 0, 0, 0, 0, -1.3, -2.5, -3.4, -4.3, -5.5]),
    ];

    /// <summary>"0,1.5,-2,…" → 10개 (10개가 아니면 평탄). 범위 밖은 ±12로.</summary>
    public static double[] ParseGains(string text)
    {
        var values = text.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => double.TryParse(part.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : double.NaN)
            .Where(double.IsFinite)
            .ToArray();
        return values.Length == 10 ? values.Select(v => Math.Clamp(v, -Range, Range)).ToArray() : Flat;
    }

    /// <summary>0.5dB 단위로 반올림해서 "0,1.5,-2,…"</summary>
    public static string FormatGains(IEnumerable<double> gains) =>
        string.Join(",", gains.Select(g => (Math.Round(g * 2) / 2).ToString("0.#", CultureInfo.InvariantCulture)));

    public static double[] CurrentGains => ParseGains(AppSettings.EqGains);

    public static List<EqPreset> UserPresets()
    {
        var presets = new List<EqPreset>();
        try
        {
            if (JsonNode.Parse(AppSettings.EqUserPresets) is not JsonArray array) return presets;
            foreach (var node in array.OfType<JsonObject>())
            {
                var id = node["id"]?.GetValue<string>();
                var name = node["name"]?.GetValue<string>();
                var gains = (node["gains"] as JsonArray)?.Select(g => g?.GetValue<double>() ?? 0).ToArray();
                if (id == null || name == null || gains is not { Length: 10 }) continue;
                presets.Add(new EqPreset(id, name, gains, node["preamp"]?.GetValue<double>() ?? 0));
            }
        }
        catch (Exception error) when (error is System.Text.Json.JsonException or InvalidOperationException or FormatException)
        {
        }
        return presets;
    }

    public static void SaveUserPresets(IEnumerable<EqPreset> presets)
    {
        var array = new JsonArray();
        foreach (var preset in presets)
        {
            var gains = new JsonArray();
            foreach (var gain in preset.Gains) gains.Add(gain);
            array.Add(new JsonObject { ["id"] = preset.Id, ["name"] = preset.Name, ["gains"] = gains, ["preamp"] = preset.Preamp });
        }
        AppSettings.EqUserPresets = array.ToJsonString();
    }

    public static IEnumerable<EqPreset> AllPresets() => BuiltIns.Concat(UserPresets());

    /// <summary>프리셋 고르기: 이득·프리앰프를 바꾸고 EQ를 켠다</summary>
    public static void Apply(EqPreset preset)
    {
        AppSettings.EqGains = FormatGains(preset.Gains);
        AppSettings.EqPreamp = preset.Preamp;
        AppSettings.EqPreset = preset.Id;
        AppSettings.EqEnabled = true;
    }
}

/// <summary>소리 필터 하나 (값은 페이지 스크립트 <see cref="AudioFxScript"/>의 SPECS에 있다)</summary>
public sealed record SoundEffect(string Id, string Title, string Detail, string Icon);

/// <summary>소리 필터 (Mac SoundEffect와 같은 목록·설명). 무리: 공간 · 질감 · 분위기</summary>
public static class SoundEffects
{
    public static readonly SoundEffect None = new("none", "없음", "원래 소리 그대로예요.", Icons.Names.None);

    public static readonly (string Title, SoundEffect[] Effects)[] Groups =
    [
        ("공간",
        [
            new("concertHall", "콘서트홀", "넓은 홀의 잔향을 더해요. 소리가 무대에서 퍼져 나오는 느낌이에요.", Icons.Names.Hall),
            new("arena", "공연장 (아레나)", "큰 공연장처럼 길고 먼 잔향을 더해요.", Icons.Names.Arena),
            new("jazzClub", "재즈 클럽", "작은 클럽의 짧고 따뜻한 잔향이에요.", Icons.Names.Note),
            new("studio", "스튜디오", "아주 짧은 방 울림만 살짝 더해요.", Icons.Names.Wave),
            new("cathedral", "성당", "높은 천장의 아주 긴 잔향이에요.", Icons.Names.Bell),
        ]),
        ("질감",
        [
            new("radio", "라디오", "AM 라디오처럼 가운데 대역만 남기고 살짝 거칠게 만들어요. 모노예요.", Icons.Names.Radio),
            new("telephone", "전화", "전화기 너머로 듣는 소리예요. 모노예요.", Icons.Names.Phone),
            new("vinyl", "LP 레코드", "고음을 살짝 깎고 LP 잡음을 아주 작게 섞어요.", Icons.Names.Disc),
        ]),
        ("분위기",
        [
            new("nextRoom", "옆방에서", "벽 너머 옆방에서 틀어 둔 것처럼 먹먹하게 들려요.", Icons.Names.Door),
            new("underwater", "물속", "물속에서 듣는 것처럼 아주 먹먹해요.", Icons.Names.Drop),
            new("eightD", "8D 오디오", "소리가 머리 둘레를 천천히 돌아요. 헤드폰으로 들으세요.", Icons.Names.Headphones),
            new("karaoke", "노래방 (목소리 줄이기)", "가운데 있는 목소리를 줄여요. 곡에 따라 잘 안 빠지기도 해요.", Icons.Names.Mic),
        ]),
    ];

    public static IEnumerable<SoundEffect> All => Groups.SelectMany(g => g.Effects).Prepend(None);

    public static SoundEffect Find(string id) => All.FirstOrDefault(e => e.Id == id) ?? None;

    public static SoundEffect Current => Find(AppSettings.SoundEffect);
}

/// <summary>페이지에 넘기는 소리 설정 한 벌 (JSON)</summary>
public static class AudioConfig
{
    public static string Json(bool blocked)
    {
        var gains = new JsonArray();
        foreach (var gain in Equalizer.CurrentGains) gains.Add(gain);
        return new JsonObject
        {
            ["eqEnabled"] = AppSettings.EqEnabled,
            ["preamp"] = AppSettings.EqPreamp,
            ["gains"] = gains,
            ["effect"] = SoundEffects.Current.Id,
            ["amount"] = AppSettings.SoundEffectAmount,
            ["blocked"] = blocked,
        }.ToJsonString();
    }

    /// <summary>EQ나 필터가 소리를 바꾸는 설정인지 (아니면 페이지에 그래프를 만들지 않는다)</summary>
    public static bool Changes =>
        (AppSettings.EqEnabled && (Math.Abs(AppSettings.EqPreamp) > 0.01 || Equalizer.CurrentGains.Any(g => Math.Abs(g) > 0.01)))
        || SoundEffects.Current.Id != "none";

    /// <summary>설정 키 중 소리 처리에 닿는 것</summary>
    public static bool IsAudioKey(string key) =>
        key is "eqEnabled" or "eqGains" or "eqPreamp" or "soundEffect" or "soundEffectAmount";
}
