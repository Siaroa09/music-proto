using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace YTMusic.App;

/// <summary>
/// 설정 값 (Mac 버전 AppSettings.swift + UserDefaults). 설치 패키지 없이 도는 앱이라 ApplicationData는 쓸 수 없어서
/// <c>%LOCALAPPDATA%\MusicProto\settings.json</c>에 JSON으로 둔다. 바꾸면 0.3초 뒤 한 번에 저장한다(볼륨 끌기처럼 자주 바뀌는 값).
/// </summary>
public static class AppSettings
{
    public static readonly string Folder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MusicProto");
    private static readonly string FilePath = Path.Combine(Folder, "settings.json");
    private static readonly object Gate = new();
    private static readonly JsonObject Values = Load();
    private static Timer? _saveTimer;

    /// <summary>값이 바뀌면 그 키로 알린다 (UI 스레드에서 바꾼 경우 UI 스레드에서 불린다)</summary>
    public static event Action<string>? Changed;

    // MARK: 재생

    public static double Volume { get => Double("volume", 0.8); set => Set("volume", Math.Clamp(value, 0, 1)); }
    public static RepeatMode Repeat
    {
        get => Enum.TryParse<RepeatMode>(String("repeatMode", ""), out var mode) ? mode : RepeatMode.Off;
        set => Set("repeatMode", value.ToString());
    }
    /// <summary>재생 속도 0.5–2</summary>
    public static double PlaybackRate { get => Math.Clamp(Double("playbackRate", 1), 0.5, 2); set => Set("playbackRate", Math.Clamp(value, 0.5, 2)); }
    /// <summary>속도를 바꿔도 음높이 유지 (끄면 나이트코어·슬로우 느낌)</summary>
    public static bool PreservesPitch { get => Bool("preservesPitch", true); set => Set("preservesPitch", value); }

    // MARK: 소리 (이퀄라이저·필터, Mac AudioKeys와 같은 키)

    public static bool EqEnabled { get => Bool("eqEnabled", false); set => Set("eqEnabled", value); }
    /// <summary>10밴드 이득 "0,1.5,-2,…" (dB, 32Hz…16kHz)</summary>
    public static string EqGains { get => String("eqGains", ""); set => Set("eqGains", value); }
    public static double EqPreamp { get => Math.Clamp(Double("eqPreamp", 0), -12, 12); set => Set("eqPreamp", Math.Clamp(value, -12, 12)); }
    /// <summary>고른 프리셋 id ("flat", "rock", "user.…"). 슬라이더를 직접 움직이면 "custom"</summary>
    public static string EqPreset { get => String("eqPreset", "flat"); set => Set("eqPreset", value); }
    /// <summary>내 프리셋 JSON 배열 [{id, name, gains[10], preamp}]</summary>
    public static string EqUserPresets { get => String("eqUserPresets", "[]"); set => Set("eqUserPresets", value); }
    /// <summary>소리 필터 id ("none", "concertHall", …)</summary>
    public static string SoundEffect { get => String("soundEffect", "none"); set => Set("soundEffect", value); }
    /// <summary>필터 세기 0–1</summary>
    public static double SoundEffectAmount { get => Math.Clamp(Double("soundEffectAmount", 1), 0, 1); set => Set("soundEffectAmount", Math.Clamp(value, 0, 1)); }

    // MARK: 작업 표시줄·트레이 (Mac 노치 플레이어·메뉴 막대 플레이어 대신)

    /// <summary>작업 표시줄 한쪽에 붙는 미니 플레이어</summary>
    public static bool TaskbarPlayer { get => Bool("taskbarPlayer", true); set => Set("taskbarPlayer", value); }
    /// <summary>작업 표시줄 플레이어 자리: "right"(알림 영역 바로 왼쪽) / "left"(왼쪽 끝)</summary>
    public static string TaskbarPlayerSide { get => String("taskbarPlayerSide", "right"); set => Set("taskbarPlayerSide", value); }
    /// <summary>알림 영역(트레이) 아이콘: 누르면 작은 플레이어, 오른쪽 클릭하면 메뉴</summary>
    public static bool TrayIcon { get => Bool("trayIcon", true); set => Set("trayIcon", value); }

    // MARK: 가사

    /// <summary>LRCLIB에서 시간 가사 찾기. 끄면 lrclib.net에 아무것도 보내지 않는다.</summary>
    public static bool LyricsUseLRCLIB { get => Bool("lyricsUseLRCLIB", true); set => Set("lyricsUseLRCLIB", value); }
    /// <summary>LRCLIB에서 못 찾았을 때 지니에서 찾기. 끄면 genie.co.kr에 아무것도 보내지 않는다.</summary>
    public static bool LyricsUseGenie { get => Bool("lyricsUseGenie", true); set => Set("lyricsUseGenie", value); }
    /// <summary>전주·간주 자리에 점 세 개</summary>
    public static bool LyricsShowInterludes { get => Bool("lyricsShowInterludes", true); set => Set("lyricsShowInterludes", value); }
    public const double LyricsOffsetLimit = 2;
    /// <summary>가사 타이밍 (초). +면 늦게, −면 빠르게. 모든 곡에 같게.</summary>
    public static double LyricsOffset
    {
        get => Math.Clamp(Double("lyricsOffset", 0), -LyricsOffsetLimit, LyricsOffsetLimit);
        set => Set("lyricsOffset", Math.Round(Math.Clamp(value, -LyricsOffsetLimit, LyricsOffsetLimit) * 10) / 10);
    }

    // MARK: 집중 모드

    /// <summary>집중 모드에서 가사 세 줄 보이기 (Mac과 같이 처음엔 끔)</summary>
    public static bool FocusShowsLyrics { get => Bool("focusShowsLyrics", false); set => Set("focusShowsLyrics", value); }
    /// <summary>전체화면에서 포인터가 멈춘 뒤 위쪽 막대와 포인터를 숨기기까지 (초). 0이면 숨기지 않는다.</summary>
    public static double FocusAutoHideDelay { get => Double("focusAutoHideDelay", 2.5); set => Set("focusAutoHideDelay", value); }

    // MARK: 창·사이드바

    public static bool SidebarPlaylistsByName { get => Bool("sidebarPlaylistsByName", false); set => Set("sidebarPlaylistsByName", value); }
    public static string SettingsTab { get => String("settingsTab", "general"); set => Set("settingsTab", value); }

    // MARK: 읽고 쓰기

    private static JsonObject Load()
    {
        try
        {
            if (File.Exists(FilePath) && JsonNode.Parse(File.ReadAllText(FilePath)) is JsonObject values) return values;
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
        }
        return [];
    }

    private static double Double(string key, double fallback)
    {
        lock (Gate)
        {
            return Values[key] is JsonValue value && value.TryGetValue<double>(out var number) && double.IsFinite(number) ? number : fallback;
        }
    }

    private static bool Bool(string key, bool fallback)
    {
        lock (Gate)
        {
            return Values[key] is JsonValue value && value.TryGetValue<bool>(out var flag) ? flag : fallback;
        }
    }

    private static string String(string key, string fallback)
    {
        lock (Gate)
        {
            return Values[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text : fallback;
        }
    }

    private static void Set(string key, double value) => Set(key, JsonValue.Create(value));
    private static void Set(string key, bool value) => Set(key, JsonValue.Create(value));
    private static void Set(string key, string value) => Set(key, JsonValue.Create(value));

    private static void Set(string key, JsonNode? node)
    {
        lock (Gate)
        {
            if (Values[key]?.ToJsonString() == node?.ToJsonString()) return;
            Values[key] = node;
            _saveTimer?.Dispose();
            _saveTimer = new Timer(_ => Save(), null, 300, Timeout.Infinite);
        }
        Changed?.Invoke(key);
    }

    /// <summary>앱을 닫을 때 기다리던 저장을 바로 한다</summary>
    public static void Flush()
    {
        lock (Gate)
        {
            if (_saveTimer == null) return;
            _saveTimer.Dispose();
            _saveTimer = null;
        }
        Save();
    }

    private static void Save()
    {
        string json;
        lock (Gate)
        {
            json = Values.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        }
        try
        {
            Directory.CreateDirectory(Folder);
            var temporary = FilePath + ".tmp";
            File.WriteAllText(temporary, json);
            File.Move(temporary, FilePath, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine($"설정을 저장하지 못했어요: {error.Message}");
        }
    }

    /// <summary>시험·로그용 짧은 숫자 표기</summary>
    public static string Format(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
