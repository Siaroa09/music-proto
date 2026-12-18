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

/// Segoe 아이콘 글리프
public static class Glyph
{
    public const string Play = "";
    public const string Pause = "";
    public const string Next = "";
    public const string Previous = "";
    public const string RepeatAll = "";
    public const string RepeatOne = "";
    public const string Shuffle = "";
    public const string Back = "";
    public const string Refresh = "";
    public const string Volume = "";
    public const string Mute = "";
    public const string Home = "";
    public const string Explore = "";
    public const string Library = "";
    public const string History = "";
    public const string Radio = "";
    public const string Clock = "";
    public const string Chevron = "";
    public const string Account = "";
    public const string ChevronLeft = "\uE76B";
    public const string Video = "\uE714";
    public const string Lyrics = "\uE8BD";
    public const string Queue = "\uE8FD";
    public const string FullScreen = "\uE740";
    public const string BackToWindow = "\uE73F";
    public const string Close = "\uE711";
    public const string Search = "\uE721";
    public const string Settings = "\uE713";
    public const string Moon = "\uE708";
    public const string Filter = "\uE71C";
    public const string Sort = "\uE8CB";
    public const string Globe = "\uE774";
    public const string SignOut = "\uE7E8";
    public const string Keyboard = "\uE765";
    public const string Speed = "\uEC4A";
    public const string ChevronRight = "\uE76C";
}

/// 코드로 화면을 짤 때 쓰는 작은 도우미들
public static class Ui
{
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

    public static FontIcon Icon(string glyph, double size, Brush? brush = null) => new()
    {
        Glyph = glyph,
        FontFamily = Theme.IconFont,
        FontSize = size,
        Foreground = brush ?? Theme.TextPrimary,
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
            RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(),
        };
        var hoverBrush = hover ?? Theme.Hover;
        border.PointerEntered += (_, _) => border.Background = hoverBrush;
        border.PointerExited += (_, _) => { border.Background = Theme.Transparent; SetScale(border, 1); };
        border.PointerPressed += (_, _) => SetScale(border, 0.98);
        border.PointerReleased += (_, _) => SetScale(border, 1);
        border.Tapped += (_, e) => { e.Handled = true; onTap(); };
        return border;
    }

    private static void SetScale(UIElement element, double scale)
    {
        if (element.RenderTransform is ScaleTransform transform)
        {
            transform.ScaleX = scale;
            transform.ScaleY = scale;
        }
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
        button.Click += (_, _) => onClick();
        return button;
    }

    /// 가로로 넘기는 줄 (스크롤 막대 없이)
    public static ScrollViewer HorizontalScroller(UIElement content) => new()
    {
        Content = content,
        HorizontalScrollMode = ScrollMode.Enabled,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
        VerticalScrollMode = ScrollMode.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
    };

    public static string Clock(double seconds)
    {
        if (double.IsNaN(seconds) || seconds < 0) seconds = 0;
        var total = (int)seconds;
        return total >= 3600 ? $"{total / 3600}:{total / 60 % 60:00}:{total % 60:00}" : $"{total / 60}:{total % 60:00}";
    }
}
