using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;

namespace YTMusic.App;

/// <summary>
/// 앱이 직접 그리는 아이콘 (24×24 격자의 벡터 경로 → PathIcon).
/// Segoe 아이콘 글꼴은 Windows 버전에 따라 없는 글자가 있어 빈 네모로 보일 수 있다. 가사·이퀄라이저·볼륨·소리 필터처럼
/// 이 앱에만 있는 아이콘은 글꼴에 기대지 않고 여기서 그린다. 경로 문법은 SVG path와 같아서 브라우저로 미리 볼 수 있다.
/// </summary>
public static class Icons
{
    public static class Names
    {
        public const string None = "none", Hall = "hall", Arena = "arena", Note = "note", Wave = "wave", Bell = "bell";
        public const string Radio = "radio", Phone = "phone", Disc = "disc", Door = "door", Drop = "drop";
        public const string Headphones = "headphones", Mic = "mic";
        public const string Lyrics = "lyrics", Equalizer = "equalizer", Filter = "filter";
        public const string Volume0 = "volume0", Volume1 = "volume1", Volume2 = "volume2", Volume3 = "volume3";
    }

    // MARK: 도형 도우미 (원은 반원 둘로: 시작점과 끝점이 같은 호는 모양이 정해지지 않는다)

    private static string N(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
    private static string Circle(double cx, double cy, double r) =>
        $"M{N(cx - r)},{N(cy)} A{N(r)},{N(r)} 0 1 0 {N(cx + r)},{N(cy)} A{N(r)},{N(r)} 0 1 0 {N(cx - r)},{N(cy)} Z ";
    private static string Rect(double x, double y, double w, double h) =>
        $"M{N(x)},{N(y)} H{N(x + w)} V{N(y + h)} H{N(x)} Z ";
    private static string Round(double x, double y, double w, double h, double r) =>
        $"M{N(x + r)},{N(y)} H{N(x + w - r)} A{N(r)},{N(r)} 0 0 1 {N(x + w)},{N(y + r)} V{N(y + h - r)} " +
        $"A{N(r)},{N(r)} 0 0 1 {N(x + w - r)},{N(y + h)} H{N(x + r)} A{N(r)},{N(r)} 0 0 1 {N(x)},{N(y + h - r)} " +
        $"V{N(y + r)} A{N(r)},{N(r)} 0 0 1 {N(x + r)},{N(y)} Z ";
    private static string Poly(params double[] xy)
    {
        var parts = new List<string>();
        for (var i = 0; i < xy.Length; i += 2) parts.Add($"{(i == 0 ? "M" : "L")}{N(xy[i])},{N(xy[i + 1])}");
        return string.Join(" ", parts) + " Z ";
    }

    private const string Speaker = "M3,9 L7,9 L12,4.5 L12,19.5 L7,15 L3,15 Z ";
    private const string Wave1 = "M14.5,9.2 C15.6,10 16.2,11 16.2,12 C16.2,13 15.6,14 14.5,14.8 L13.6,13.6 C14.3,13.1 14.7,12.6 14.7,12 C14.7,11.4 14.3,10.9 13.6,10.4 Z ";
    private const string Wave2 = "M16.6,6.6 C18.4,8 19.4,9.9 19.4,12 C19.4,14.1 18.4,16 16.6,17.4 L15.7,16.2 C17.1,15.1 17.9,13.6 17.9,12 C17.9,10.4 17.1,8.9 15.7,7.8 Z ";
    private const string Wave3 = "M18.7,4.2 C21,6.1 22.4,8.9 22.4,12 C22.4,15.1 21,17.9 18.7,19.8 L17.8,18.6 C19.8,17 20.9,14.6 20.9,12 C20.9,9.4 19.8,7 17.8,5.4 Z ";

    /// <summary>이름 → (경로, 짝홀 채우기). 짝홀이면 겹친 도형이 구멍이 된다 (원판 가운데 구멍 등).</summary>
    public static readonly IReadOnlyDictionary<string, (string Data, bool EvenOdd)> Paths = new Dictionary<string, (string, bool)>
    {
        [Names.None] = (Circle(12, 12, 9.5) + Circle(12, 12, 7.5) + Poly(7.6, 9.0, 9.0, 7.6, 16.4, 15.0, 15.0, 16.4), true),
        [Names.Hall] = (Poly(12, 2, 22, 7.5, 2, 7.5) + Rect(3.5, 9.5, 3, 8.5) + Rect(10.5, 9.5, 3, 8.5) + Rect(17.5, 9.5, 3, 8.5) + Rect(2, 19.5, 20, 2.5), false),
        [Names.Arena] = (Round(4, 2, 16, 20, 2.5) + Circle(12, 15, 4) + Circle(12, 7, 1.8), true),
        [Names.Note] = (Circle(8.5, 18, 3) + Rect(10.5, 4, 2, 14.5) + Poly(10.5, 4, 19, 2, 19, 5.5, 12.5, 7.2), false),
        [Names.Wave] = (Round(3, 9, 2.4, 6, 1.2) + Round(7, 5, 2.4, 14, 1.2) + Round(11, 2, 2.4, 20, 1.2) + Round(15, 6, 2.4, 12, 1.2) + Round(19, 9.5, 2.4, 5, 1.2), false),
        [Names.Bell] = ("M12,3.5 C8.5,3.5 6.5,6.1 6.5,9.5 V14 L4.5,17 H19.5 L17.5,14 V9.5 C17.5,6.1 15.5,3.5 12,3.5 Z " + Circle(12, 19.4, 2) + Circle(12, 2.8, 1.2), false),
        [Names.Radio] = (Round(2.5, 8, 19, 13, 2) + Circle(8, 14.5, 3.2) + Rect(13.5, 11.5, 5.5, 1.6) + Rect(13.5, 15, 5.5, 1.6) + Poly(5, 7.2, 17.5, 2.2, 18.2, 3.6, 7.5, 7.2), true),
        [Names.Phone] = ("M4,10 C6,5 18,5 20,10 L17.5,12 C16.5,10 7.5,10 6.5,12 Z " + Poly(7, 13, 17, 13, 19.5, 21, 4.5, 21) + Circle(12, 17, 2), true),
        [Names.Disc] = (Circle(12, 12, 10) + Circle(12, 12, 6.5) + Circle(12, 12, 5.7) + Circle(12, 12, 2.4), true),
        [Names.Door] = (Rect(6, 2, 12, 20) + Circle(15, 12, 1.3), true),
        [Names.Drop] = ("M12,2.5 C12,2.5 5,10.5 5,15 C5,18.9 8.1,22 12,22 C15.9,22 19,18.9 19,15 C19,10.5 12,2.5 12,2.5 Z ", false),
        [Names.Headphones] = ("M3,15 V12 C3,7 7,3 12,3 C17,3 21,7 21,12 V15 H18.6 V12 C18.6,8.3 15.7,5.4 12,5.4 C8.3,5.4 5.4,8.3 5.4,12 V15 Z "
                              + Round(2.5, 13.5, 5, 8, 1.5) + Round(16.5, 13.5, 5, 8, 1.5), false),
        [Names.Mic] = (Round(8.5, 2, 7, 12, 3.5)
                       + "M5.5,10.5 H7.5 C7.5,13.3 9.5,15.2 12,15.2 C14.5,15.2 16.5,13.3 16.5,10.5 H18.5 C18.5,14 16,16.7 13,17.1 V20 H16 V22 H8 V20 H11 V17.1 C8,16.7 5.5,14 5.5,10.5 Z ", false),
        [Names.Lyrics] = (Round(2.5, 3, 19, 14, 3) + Poly(7, 17, 7, 21.5, 12, 17) + Rect(6.5, 6.8, 11, 1.7) + Rect(6.5, 9.9, 11, 1.7) + Rect(6.5, 13, 7, 1.7), true),
        [Names.Equalizer] = (Rect(5, 3, 2, 18) + Rect(11, 3, 2, 18) + Rect(17, 3, 2, 18) + Round(3.5, 13, 5, 3.5, 1.2) + Round(9.5, 6, 5, 3.5, 1.2) + Round(15.5, 11, 5, 3.5, 1.2), false),
        [Names.Filter] = (Poly(3, 4, 21, 4, 14, 12, 14, 20, 10, 18, 10, 12), false),
        [Names.Volume0] = (Speaker + Poly(14.5, 9.5, 15.5, 8.5, 21.5, 14.5, 20.5, 15.5) + Poly(20.5, 8.5, 21.5, 9.5, 15.5, 15.5, 14.5, 14.5), false),
        [Names.Volume1] = (Speaker + Wave1, false),
        [Names.Volume2] = (Speaker + Wave1 + Wave2, false),
        [Names.Volume3] = (Speaker + Wave1 + Wave2 + Wave3, false),
    };

    /// <summary>size 크기의 아이콘 (경로는 24 격자라 size/24배로 줄인다)</summary>
    public static PathIcon Get(string name, double size = 16, Brush? brush = null)
    {
        var (data, evenOdd) = Paths.TryGetValue(name, out var found) ? found : Paths[Names.None];
        // 경로 문자열은 Geometry 형식 속성(PathIcon.Data)에서만 읽힌다. PathGeometry.Figures에 넣으면 WinUI가 못 읽고 죽는다.
        // 맨 앞 F0 = EvenOdd(구멍 뚫기), F1 = Nonzero
        var icon = (PathIcon)XamlReader.Load(
            $"<PathIcon xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Data='{(evenOdd ? "F0" : "F1")} {data.Trim()}'/>");
        icon.Data.Transform = new ScaleTransform { ScaleX = size / 24, ScaleY = size / 24 };
        icon.Width = size;
        icon.Height = size;
        icon.Foreground = brush ?? Theme.TextPrimary;
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        icon.VerticalAlignment = VerticalAlignment.Center;
        return icon;
    }

    /// <summary>이 파일의 그림 이름 → 같은 역할의 Mac 모양 아이콘 (<see cref="Symbols"/>). 메뉴가 아닌 화면은 이쪽을 쓴다.</summary>
    public static string Symbol(string name) => name switch
    {
        Names.None => Symbols.CircleSlash,
        Names.Hall => Symbols.BuildingColumns,
        Names.Arena => Symbols.MusicMic,
        Names.Note => Symbols.MusicNoteHouse,
        Names.Wave => Symbols.Waveform,
        Names.Bell => Symbols.Bell,
        Names.Radio => Symbols.Radio,
        Names.Phone => Symbols.Phone,
        Names.Disc => Symbols.Opticaldisc,
        Names.Door => Symbols.DoorLeftHandClosed,
        Names.Drop => Symbols.Drop,
        Names.Headphones => Symbols.Headphones,
        Names.Mic => Symbols.MusicMicrophone,
        Names.Lyrics => Symbols.QuoteBubble,
        Names.Equalizer => Symbols.SliderVertical3,
        Names.Filter => Symbols.Sparkles,
        _ => Symbols.CircleSlash,
    };

    /// <summary>볼륨에 맞는 스피커 아이콘 (0이면 음소거 모양)</summary>
    public static string VolumeName(double volume) => volume <= 0.001 ? Names.Volume0 : volume < 0.34 ? Names.Volume1 : volume < 0.67 ? Names.Volume2 : Names.Volume3;
}
