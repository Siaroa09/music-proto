using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.UI;
using Windows.UI.Text;

namespace YTMusic.App;

/// Mac 버전 Theme.swift와 같은 팔레트·글자 크기 (YouTube Music 바탕 + Spotify식 다듬기)
public static class Theme
{
    public static readonly Color GroundColor = ColorHelper.FromArgb(255, 3, 3, 3);
    public static readonly Color PanelColor = ColorHelper.FromArgb(255, 18, 18, 18);
    public static readonly Color AccentColor = ColorHelper.FromArgb(255, 255, 0, 51);

    public static readonly SolidColorBrush Ground = new(GroundColor);
    public static readonly SolidColorBrush Panel = new(PanelColor);
    public static readonly SolidColorBrush Raised = White(0.07);
    public static readonly SolidColorBrush Hover = White(0.06);
    public static readonly SolidColorBrush Fill = White(0.1);
    public static readonly SolidColorBrush FillHover = White(0.16);
    public static readonly SolidColorBrush Hairline = White(0.2);
    public static readonly SolidColorBrush Divider = White(0.08);
    public static readonly SolidColorBrush TextPrimary = new(Colors.White);
    public static readonly SolidColorBrush TextSecondary = White(0.7);
    public static readonly SolidColorBrush TextTertiary = White(0.5);
    public static readonly SolidColorBrush Accent = new(AccentColor);
    public static readonly SolidColorBrush Transparent = new(Colors.Transparent);

    public const double Gutter = 8;
    public const double PanelRadius = 12;
    public const double SidebarWidth = 240;
    public const double ContentInset = 32;
    public const double CardWidth = 176;
    public const double WideCardWidth = 300;
    public const double ArtRadius = 6;
    public const double ShelfSpacing = 44;

    public static SolidColorBrush White(double opacity) => new(ColorHelper.FromArgb((byte)(opacity * 255), 255, 255, 255));
    public static SolidColorBrush Black(double opacity) => new(ColorHelper.FromArgb((byte)(opacity * 255), 0, 0, 0));

    /// Windows 11은 Segoe Fluent Icons, 10은 Segoe MDL2 Assets
    public static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
}

/// <summary>
/// 화면의 아이콘 역할 → 앱이 그린 Mac 모양 아이콘 이름 (<see cref="Symbols"/>). Mac 앱이 같은 자리에 쓰는 SF Symbol과 같은 모양이다.
/// 메뉴(MenuFlyout)처럼 Windows가 그리는 곳은 <see cref="Ui.MenuIcon"/>로 Segoe 글꼴 아이콘을 쓴다.
/// </summary>
public static class Glyph
{
    public const string Play = Symbols.PlayFill;
    public const string Pause = Symbols.PauseFill;
    public const string Next = Symbols.ForwardEndFill;
    public const string Previous = Symbols.BackwardEndFill;
    public const string RepeatAll = Symbols.Repeat;
    public const string RepeatOne = Symbols.Repeat1;
    public const string Shuffle = Symbols.Shuffle;
    public const string Back = Symbols.ChevronLeft;
    public const string Refresh = Symbols.ArrowClockwise;
    public const string Volume = Symbols.SpeakerWave2Fill;
    public const string Mute = Symbols.SpeakerSlashFill;
    public const string Home = Symbols.House;
    public const string Explore = Symbols.Safari;
    public const string Library = Symbols.BooksVertical;
    public const string History = Symbols.Clock;
    public const string Radio = Symbols.DotRadiowavesLeftAndRight;
    public const string Clock = Symbols.Clock;
    public const string Chevron = Symbols.ChevronRight;
    public const string Account = Symbols.PersonFill;
    public const string ChevronLeft = Symbols.ChevronLeft;
    public const string ChevronRight = Symbols.ChevronRight;
    public const string ChevronDown = Symbols.ChevronDown;
    public const string Video = Symbols.PlayRectangle;
    public const string Lyrics = Symbols.QuoteBubble;
    public const string Queue = Symbols.ListBullet;
    public const string FullScreen = Symbols.ArrowUpLeftAndArrowDownRight;
    public const string BackToWindow = Symbols.ArrowDownRightAndArrowUpLeft;
    public const string Close = Symbols.Xmark;
    public const string Search = Symbols.Magnifyingglass;
    public const string Settings = Symbols.Gearshape;
    public const string Moon = Symbols.MoonZzz;
    public const string Filter = Symbols.Sparkles;
    public const string Equalizer = Symbols.SliderVertical3;
    public const string Sort = Symbols.ArrowUpArrowDown;
    public const string Globe = Symbols.Safari;
    public const string SignOut = Symbols.RectanglePortraitAndArrowRight;
    public const string Keyboard = Symbols.Keyboard;
    public const string Speed = Symbols.GaugeWithDotsNeedle33Percent;
    public const string Logo = Symbols.Waveform;
    public const string AccountChevron = Symbols.ChevronUpChevronDown;
    public const string OpenApp = Symbols.Macwindow;

    /// 볼륨에 맞는 스피커 (0이면 음소거 모양)
    public static string VolumeFor(double volume) => volume <= 0.001 ? Symbols.SpeakerSlashFill
        : volume < 0.34 ? Symbols.SpeakerWave1Fill
        : volume < 0.67 ? Symbols.SpeakerWave2Fill
        : Symbols.SpeakerWave3Fill;
}

/// 코드로 화면을 짤 때 쓰는 작은 도우미들
public static class Ui
{
    private static readonly Windows.UI.ViewManagement.UISettings SystemSettings = new();

    /// <summary>
    /// Windows "애니메이션 효과" 설정. 끄면 움직임 없이 바로 바뀐다 (Mac의 Reduce Motion에 해당).
    /// 시험용: MUSICPROTO_TEST_ANIMATIONS=1이면 켜진 것으로, 0이면 꺼진 것으로 본다 (GitHub의 Windows Server는 기본이 꺼짐일 수 있다).
    /// </summary>
    public static bool AnimationsEnabled => TestAnimations ?? SystemSettings.AnimationsEnabled;

    private static readonly bool? TestAnimations = Environment.GetEnvironmentVariable("MUSICPROTO_TEST_ANIMATIONS") switch
    {
        "1" => true,
        "0" => false,
        _ => null,
    };

    /// <summary>투명도를 부드럽게 바꾼다 (애니메이션을 끈 PC면 바로)</summary>
    public static void Fade(UIElement element, double to, int milliseconds)
    {
        if (!AnimationsEnabled)
        {
            element.Opacity = to;
            return;
        }
        var animation = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            To = to,
            Duration = TimeSpan.FromMilliseconds(milliseconds),
            EasingFunction = new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut },
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(animation, element);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(animation, "Opacity");
        new Microsoft.UI.Xaml.Media.Animation.Storyboard { Children = { animation } }.Begin();
    }

    public static TextBlock Text(string text, double size, FontWeight weight, Brush? brush = null, int maxLines = 1)
    {
        var block = new TextBlock
        {
            Text = text,
            FontSize = size,
            FontWeight = weight,
            Foreground = brush ?? Theme.TextPrimary,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = maxLines > 1 ? TextWrapping.WrapWholeWords : TextWrapping.NoWrap,
            MaxLines = maxLines,
        };
        return block;
    }

    /// <summary>아이콘 색 바꾸기 (글꼴 아이콘이든 그린 아이콘이든)</summary>
    public static void SetIconBrush(FrameworkElement icon, Brush brush)
    {
        switch (icon)
        {
            case DrawnIcon drawn: drawn.Brush = brush; break;
            case IconElement element: element.Foreground = brush; break;
        }
    }

    /// <summary>
    /// 아이콘. <paramref name="glyph"/>가 <see cref="Symbols"/> 이름이면 앱이 그린 Mac 모양 아이콘, 아니면 Segoe 글꼴 글자.
    /// <paramref name="size"/>는 글꼴 크기 기준이다 (Mac의 .font(size:)와 같은 값). 그린 아이콘은 24칸 상자라 4/3배로 그린다.
    /// </summary>
    public static FrameworkElement Icon(string glyph, double size, Brush? brush = null)
    {
        if (Symbols.TryGet(glyph, out _)) return new DrawnIcon(glyph, size * 4 / 3, brush ?? Theme.TextPrimary);
        return new FontIcon { Glyph = glyph, FontFamily = Theme.IconFont, FontSize = size, Foreground = brush ?? Theme.TextPrimary };
    }

    /// <summary>아이콘 바꿔 끼우기 (재생↔일시정지, 반복↔한 곡 반복)</summary>
    public static void SetIcon(FrameworkElement icon, string glyph)
    {
        switch (icon)
        {
            case DrawnIcon drawn: drawn.Symbol = glyph; break;
            case FontIcon font: font.Glyph = glyph; break;
        }
    }

    /// <summary>메뉴 아이콘: 메뉴는 Windows가 그려서 그린 아이콘을 못 넣는다. 같은 역할의 Segoe 글자를 쓴다.</summary>
    public static FontIcon MenuIcon(string symbol) => new()
    {
        FontFamily = Theme.IconFont,
        Glyph = symbol switch
        {
            Symbols.Gearshape => "\uE713",
            Symbols.MoonZzz or Symbols.MoonZzzFill => "\uE708",
            Symbols.GaugeWithDotsNeedle33Percent => "\uEC4A",
            Symbols.Sparkles => "\uE71C",
            Symbols.Safari => "\uE774",
            Symbols.RectanglePortraitAndArrowRight => "\uE7E8",
            Symbols.Keyboard => "\uE765",
            Symbols.ArrowUpLeftAndArrowDownRight => "\uE740",
            Symbols.PersonFill or Symbols.PersonCropCircle => "\uE77B",
            _ => "\uE10C",
        },
    };

    /// 둥근 모서리 아트 (이미지가 없으면 옅은 바탕)
    public static Border Art(Uri? url, double width, double height, double radius, bool circle = false)
    {
        var border = new Border
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(circle ? Math.Min(width, height) / 2 : radius),
            Background = Theme.Raised,
        };
        if (url != null)
        {
            border.Background = new ImageBrush
            {
                ImageSource = new BitmapImage(url) { DecodePixelWidth = (int)Math.Max(width, height), DecodePixelType = DecodePixelType.Logical },
                Stretch = Stretch.UniformToFill,
            };
        }
        return border;
    }

    /// 누를 수 있는 영역: 포인터를 올리면 바탕이 올라오고, 누르면 살짝 눌린다.
    public static Border Pressable(UIElement content, Action onTap, double radius = 8, Brush? hover = null)
    {
        var border = new Border
        {
            Child = content,
            CornerRadius = new CornerRadius(radius),
            Background = Theme.Transparent,
        };
        var hoverBrush = hover ?? Theme.Hover;
        border.PointerEntered += (_, _) => border.Background = hoverBrush;
        border.PointerExited += (_, _) => border.Background = Theme.Transparent;
        AddPress(border, 0.98);
        border.Tapped += (_, e) => { e.Handled = true; onTap(); };
        return border;
    }

    /// <summary>누르는 동안 살짝 줄어든다 (Mac PressableStyle: 스프링 0.25초, 감쇠 0.7)</summary>
    public static void AddPress(FrameworkElement element, double scale)
    {
        var press = Curve.Spring(0.25, 0.7);
        void To(double value) => Motion.Scale(element, value, press);
        // 버튼은 누름을 스스로 처리해서(Handled) 이미 처리된 것까지 받는다
        element.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) => To(scale)), true);
        element.AddHandler(UIElement.PointerReleasedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) => To(1)), true);
        element.AddHandler(UIElement.PointerCanceledEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) => To(1)), true);
        element.AddHandler(UIElement.PointerCaptureLostEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) => To(1)), true);
        element.PointerExited += (_, _) => { if (element.Scale.X < 1) To(1); };
    }

    /// 동그란 아이콘 버튼 (뒤로, 새로고침, 재생 막대 버튼)
    public static Button CircleButton(string glyph, string label, double size, Action onClick, bool filled = false)
    {
        var button = new Button
        {
            Content = Icon(glyph, size * 0.4),
            Width = size,
            Height = size,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(size / 2),
            Background = filled ? Theme.Black(0.5) : Theme.Transparent,
            BorderThickness = new Thickness(0),
        };
        ToolTipService.SetToolTip(button, label);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, label);
        AddPress(button, 0.92);
        button.Click += (_, _) => onClick();
        // 카드 위 버튼을 눌러도 카드 자체(열기)가 눌리지 않게
        button.Tapped += (_, e) => e.Handled = true;
        return button;
    }

    /// 빨간 원 + 흰 재생 아이콘
    public static Button PlayButton(double size, Action onClick)
    {
        var button = new Button
        {
            Content = Icon(Glyph.Play, size * 0.38, Theme.TextPrimary),
            Width = size,
            Height = size,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(size / 2),
            Background = Theme.Accent,
            BorderThickness = new Thickness(0),
        };
        ToolTipService.SetToolTip(button, "재생");
        AddPress(button, 0.9);
        button.Click += (_, _) => onClick();
        // 카드 위 버튼을 눌러도 카드 자체(열기)가 눌리지 않게
        button.Tapped += (_, e) => e.Handled = true;
        return button;
    }

    /// 알약 버튼 ("더보기", "로그인", 셔플·믹스)
    public static Button Pill(string title, Action onClick, bool prominent = false, string? glyph = null)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (glyph != null) content.Children.Add(Icon(glyph, 14, prominent ? Theme.Black(1) : Theme.TextPrimary));
        content.Children.Add(Text(title, 13, FontWeights.SemiBold, prominent ? Theme.Black(1) : Theme.TextPrimary));
        var button = new Button
        {
            Content = content,
            Padding = new Thickness(16, 7, 16, 7),
            CornerRadius = new CornerRadius(18),
            Background = prominent ? Theme.TextPrimary : Theme.Transparent,
            BorderBrush = prominent ? Theme.Transparent : Theme.Hairline,
            BorderThickness = new Thickness(1),
        };
        AddPress(button, 0.95);
        button.Click += (_, _) => onClick();
        return button;
    }

    /// <summary>
    /// 가로로 넘기는 줄 (스크롤 막대 없이). 마우스 휠은 Mac과 같이:
    /// 그냥 굴리면 줄 위에 포인터가 있어도 페이지가 세로로 움직이고, Shift를 누르고 굴리거나 휠을 옆으로 기울이면 이 줄이 가로로 넘어간다.
    /// (WinUI 가로 스크롤 상자는 세로 휠을 가로로 바꿔 먹어서, 선반 위에서는 페이지가 내려가지 않았다.) 터치패드·터치는 그대로 둔다.
    /// </summary>
    public static ScrollViewer HorizontalScroller(UIElement content)
    {
        var scroller = new ScrollViewer
        {
            Content = content,
            HorizontalScrollMode = ScrollMode.Enabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        // 휠 이벤트는 안쪽(내용)에서 먼저 받는다: 여기서 처리했다고 표시하면 가로 상자는 휠을 먹지 않는다
        content.PointerWheelChanged += (_, e) => RouteWheel(scroller, e);
        return scroller;
    }

    /// 휠 한 칸(120)에 움직일 거리
    private const double WheelStep = 100;

    private static void RouteWheel(ScrollViewer row, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(row);
        if (point.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Mouse) return;
        var delta = point.Properties.MouseWheelDelta;
        if (delta == 0) return;
        var shift = (e.KeyModifiers & Windows.System.VirtualKeyModifiers.Shift) != 0;
        if (point.Properties.IsHorizontalMouseWheel || shift)
        {
            // 옆으로 기울이면 그 방향으로, Shift+아래로 굴리면 오른쪽으로
            var dx = point.Properties.IsHorizontalMouseWheel ? delta : -delta;
            ScrollBy(row, horizontal: true, dx / 120.0 * WheelStep);
        }
        else if (PageScroller(row) is { } page)
        {
            ScrollBy(page, horizontal: false, -delta / 120.0 * WheelStep);
        }
        e.Handled = true;
    }

    /// 가로 줄을 품은 바깥 세로 스크롤 상자 (페이지)
    private static ScrollViewer? PageScroller(DependencyObject from)
    {
        for (var node = VisualTreeHelper.GetParent(from); node != null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is ScrollViewer { VerticalScrollMode: not ScrollMode.Disabled } scroller) return scroller;
        }
        return null;
    }

    /// 빠르게 여러 칸 굴리면 움직이는 중인 목표에 이어서 더한다 (애니메이션 중간 위치에서 다시 재지 않게)
    private sealed class WheelTarget
    {
        public double Offset;
        public long At;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ScrollViewer, WheelTarget> WheelTargets = new();

    private static void ScrollBy(ScrollViewer scroller, bool horizontal, double amount)
    {
        var target = WheelTargets.GetOrCreateValue(scroller);
        var now = Environment.TickCount64;
        var current = horizontal ? scroller.HorizontalOffset : scroller.VerticalOffset;
        var from = now - target.At < 300 ? target.Offset : current;
        var max = horizontal ? scroller.ScrollableWidth : scroller.ScrollableHeight;
        var next = Math.Clamp(from + amount, 0, max);
        target.Offset = next;
        target.At = now;
        if (horizontal) scroller.ChangeView(next, null, null, false);
        else scroller.ChangeView(null, next, null, false);
    }

    public static string Clock(double seconds)
    {
        if (double.IsNaN(seconds) || seconds < 0) seconds = 0;
        var total = (int)seconds;
        return total >= 3600 ? $"{total / 3600}:{total / 60 % 60:00}:{total % 60:00}" : $"{total / 60}:{total % 60:00}";
    }
}
