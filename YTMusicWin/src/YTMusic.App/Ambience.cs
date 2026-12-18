using System.Collections.Concurrent;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.Graphics.Imaging;
using Windows.UI;
using YTMusic.Core;

namespace YTMusic.App;

/// <summary>
/// 아트의 대표 색 (Mac ImageStore.artColor와 같은 계산). 16×16으로 줄여 색 있는 픽셀을 더 크게 세고,
/// 채도를 조금 올린 뒤 밝기를 0.38–0.55로 맞춘다 (너무 어두우면 워시가 안 보이고, 너무 밝으면 글자가 묻힌다).
/// </summary>
public static class ArtColors
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private static readonly ConcurrentDictionary<Uri, Task<Color?>> Cache = new();

    public static Task<Color?> ForAsync(Uri url) => Cache.GetOrAdd(url, Compute);

    private static async Task<Color?> Compute(Uri url)
    {
        try
        {
            var bytes = await Http.GetByteArrayAsync(JsonPath.Resized(url, 120)).ConfigureAwait(false);
            using var stream = new MemoryStream(bytes).AsRandomAccessStream();
            var decoder = await BitmapDecoder.CreateAsync(stream);
            var transform = new BitmapTransform { ScaledWidth = 16, ScaledHeight = 16, InterpolationMode = BitmapInterpolationMode.Fant };
            var data = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Rgba8, BitmapAlphaMode.Premultiplied, transform,
                ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
            return Dominant(data.DetachPixelData());
        }
        catch (Exception error)
        {
            Cache.TryRemove(url, out _); // 다음에 다시 받아 본다
            CrashLog.Write($"아트 색 ({url.Host})", error);
            return null;
        }
    }

    private static Color? Dominant(byte[] pixels)
    {
        double r = 0, g = 0, b = 0, total = 0;
        for (var i = 0; i + 3 < pixels.Length; i += 4)
        {
            double pr = pixels[i] / 255.0, pg = pixels[i + 1] / 255.0, pb = pixels[i + 2] / 255.0;
            var max = Math.Max(pr, Math.Max(pg, pb));
            var min = Math.Min(pr, Math.Min(pg, pb));
            var saturation = max == 0 ? 0 : (max - min) / max;
            // 회색·검정·흰색보다 색이 있는 픽셀을 더 크게 센다
            var weight = 0.05 + saturation * max;
            r += pr * weight; g += pg * weight; b += pb * weight; total += weight;
        }
        if (total <= 0) return null;
        r /= total; g /= total; b /= total;
        // 탁한 중간색을 피하려고 평균에서 벌어진 만큼 더 벌린다
        var mean = (r + g + b) / 3;
        r = Math.Max(mean + (r - mean) * 1.5, 0);
        g = Math.Max(mean + (g - mean) * 1.5, 0);
        b = Math.Max(mean + (b - mean) * 1.5, 0);
        var top = Math.Max(Math.Max(r, g), Math.Max(b, 0.001));
        var scale = Math.Min(Math.Max(top, 0.38), 0.55) / top;
        return Rgb(r * scale, g * scale, b * scale);
    }

    public static Color Rgb(double r, double g, double b, byte alpha = 255) =>
        ColorHelper.FromArgb(alpha, ToByte(r), ToByte(g), ToByte(b));

    private static byte ToByte(double value) => (byte)Math.Round(Math.Clamp(value, 0, 1) * 255);

    public static Color WithAlpha(Color color, double opacity) =>
        ColorHelper.FromArgb((byte)Math.Round(Math.Clamp(opacity, 0, 1) * 255), color.R, color.G, color.B);

    // MARK: HSB (Aurora 팔레트)

    public static (double H, double S, double B) ToHsb(Color color)
    {
        double r = color.R / 255.0, g = color.G / 255.0, b = color.B / 255.0;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var delta = max - min;
        double hue = 0;
        if (delta > 0)
        {
            if (max == r) hue = (g - b) / delta % 6;
            else if (max == g) hue = (b - r) / delta + 2;
            else hue = (r - g) / delta + 4;
            hue /= 6;
            if (hue < 0) hue += 1;
        }
        return (hue, max == 0 ? 0 : delta / max, max);
    }

    public static Color FromHsb(double hue, double saturation, double brightness)
    {
        hue = (hue % 1 + 1) % 1 * 6;
        var c = brightness * saturation;
        var x = c * (1 - Math.Abs(hue % 2 - 1));
        var m = brightness - c;
        var (r, g, b) = (int)hue switch
        {
            0 => (c, x, 0.0),
            1 => (x, c, 0.0),
            2 => (0.0, c, x),
            3 => (0.0, x, c),
            4 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        return Rgb(r + m, g + m, b + m);
    }
}

/// <summary>
/// 색을 시간에 걸쳐 바꾼다: 화면이 그려질 때마다 시작 색과 목표 색을 섞어 직접 칠한다.
/// (GradientStop.Color를 스토리보드로 움직이면 Windows에서 화면이 바뀌지 않았다.)
/// </summary>
public sealed class ColorTween
{
    private readonly Action<double> _apply;
    private DateTime _start;
    private double _duration;
    private bool _running;

    /// <param name="apply">0(시작)–1(끝) 사이 진행도로 색을 칠하는 함수</param>
    public ColorTween(Action<double> apply) => _apply = apply;

    public void Run(TimeSpan duration)
    {
        if (!Ui.AnimationsEnabled || duration <= TimeSpan.Zero)
        {
            Stop();
            _apply(1);
            return;
        }
        _start = DateTime.UtcNow;
        _duration = duration.TotalMilliseconds;
        if (_running) return;
        _running = true;
        CompositionTarget.Rendering += OnFrame;
    }

    private void OnFrame(object? sender, object e)
    {
        var t = Math.Clamp((DateTime.UtcNow - _start).TotalMilliseconds / _duration, 0, 1);
        // 부드럽게 시작하고 부드럽게 멈춘다 (easeInOut)
        _apply(t < 0.5 ? 2 * t * t : 1 - Math.Pow(-2 * t + 2, 2) / 2);
        if (t >= 1) Stop();
    }

    private void Stop()
    {
        if (!_running) return;
        _running = false;
        CompositionTarget.Rendering -= OnFrame;
    }

    public static Color Mix(Color from, Color to, double t) => ColorHelper.FromArgb(
        (byte)Math.Round(from.A + (to.A - from.A) * t),
        (byte)Math.Round(from.R + (to.R - from.R) * t),
        (byte)Math.Round(from.G + (to.G - from.G) * t),
        (byte)Math.Round(from.B + (to.B - from.B) * t));
}

/// <summary>
/// 본문 위쪽 워시의 색 (Mac Ambient). 페이지 배경 이미지에서 기본 색을 잡고,
/// 카드·곡 줄에 포인터가 머물면(0.12초) 그 아트 색으로, 떠나면(0.2초 뒤) 기본 색으로 돌아간다 (Spotify 홈 동작).
/// UI 스레드에서만 부른다.
/// </summary>
public sealed class Ambient
{
    public Color? Current { get; private set; }
    public event Action? Changed;

    private Color? _base;
    private int _baseGeneration;
    private int _hoverGeneration;
    private bool _hovering;

    public async void SetBase(Uri? url)
    {
        var generation = ++_baseGeneration;
        _hoverGeneration++;
        _hovering = false;
        if (url == null)
        {
            _base = null;
            Set(null);
            return;
        }
        var color = await ArtColors.ForAsync(url);
        if (generation != _baseGeneration || color == null) return;
        _base = color;
        if (!_hovering) Set(color);
    }

    public async void Hover(Uri? url, bool active)
    {
        var generation = ++_hoverGeneration;
        if (!active || url == null)
        {
            await Task.Delay(200);
            if (generation != _hoverGeneration) return;
            _hovering = false;
            Set(_base);
            return;
        }
        _hovering = true;
        await Task.Delay(120);
        if (generation != _hoverGeneration) return;
        var color = await ArtColors.ForAsync(url);
        if (generation != _hoverGeneration || color == null) return;
        Set(color);
    }

    private void Set(Color? color)
    {
        if (Current == color) return;
        Current = color;
        Changed?.Invoke();
    }
}

/// <summary>
/// 페이지 맨 위 워시 (Mac BrowseScreen.wash): 흐린 배경 이미지(반투명) 위에 지금 색 그라데이션을 얹고, 아래로 패널색에 녹인다.
/// 색이 바뀌면 0.6초에 걸쳐 바뀐다. 내용과 함께 스크롤된다.
/// </summary>
public sealed class PageWash : Grid
{
    public const double WashHeight = 340;
    private static readonly Color Neutral = ColorHelper.FromArgb((byte)(0.12 * 255), 255, 255, 255);

    private readonly Image _image = new() { Stretch = Stretch.UniformToFill, Opacity = 0, VerticalAlignment = VerticalAlignment.Top };
    private readonly GradientStop _top = new() { Offset = 0, Color = ArtColors.WithAlpha(Neutral, 0.85 * 0.12) };
    private readonly GradientStop _bottom = new() { Offset = 1, Color = ArtColors.WithAlpha(Colors.White, 0) };
    private Uri? _imageUrl;

    public PageWash()
    {
        Height = WashHeight;
        VerticalAlignment = VerticalAlignment.Top;
        IsHitTestVisible = false;
        Children.Add(_image);
        Children.Add(new Rectangle
        {
            Fill = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0.5, 0),
                EndPoint = new Windows.Foundation.Point(0.5, 1),
                GradientStops = { _top, _bottom },
            },
        });
        // 가운데부터 아래로 패널색에 녹는다
        Children.Add(new Rectangle
        {
            Fill = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0.5, 0.5),
                EndPoint = new Windows.Foundation.Point(0.5, 1),
                GradientStops =
                {
                    new GradientStop { Offset = 0, Color = ArtColors.WithAlpha(Theme.PanelColor, 0) },
                    new GradientStop { Offset = 1, Color = Theme.PanelColor },
                },
            },
        });
        SizeChanged += (_, e) => Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };
    }

    /// 배경 이미지: 아주 작게 디코딩해 늘려 그리면 흐려진다 (Mac은 미리 흐리게 만든 작은 이미지를 쓴다)
    public void SetImage(Uri? url)
    {
        if (url == _imageUrl) return;
        _imageUrl = url;
        if (url == null)
        {
            _image.Source = null;
            _image.Opacity = 0;
            return;
        }
        var bitmap = new BitmapImage { DecodePixelWidth = 20, DecodePixelType = DecodePixelType.Physical };
        bitmap.ImageOpened += (_, _) => Ui.Fade(_image, 0.5, 400);
        bitmap.UriSource = JsonPath.Resized(url, 120);
        _image.Source = bitmap;
    }

    /// 지금 색 (없으면 옅은 흰빛). 0.6초에 걸쳐 바뀐다.
    public void SetColor(Color? color)
    {
        _from = _top.Color;
        _to = color is { } c ? ArtColors.WithAlpha(c, 0.85) : ArtColors.WithAlpha(Colors.White, 0.12 * 0.85);
        _tween ??= new ColorTween(t =>
        {
            var now = ColorTween.Mix(_from, _to, t);
            _top.Color = now;
            _bottom.Color = ArtColors.WithAlpha(now, 0);
        });
        _tween.Run(TimeSpan.FromMilliseconds(600));
    }

    private Color _from;
    private Color _to;
    private ColorTween? _tween;
}

/// <summary>
/// 재생목록 패널 뒤의 살아 있는 빛 (Mac Aurora): 지금 곡 아트 색으로 만든 부드러운 빛 덩어리 셋이 느리게 떠돈다.
/// 방사형 그라데이션 원 + 렌더 변환 애니메이션이라 합성 스레드에서 돈다. 재생 중일 때만 움직이고(멈추면 그 자리에서 얼어붙음),
/// 애니메이션을 끈 PC면 멈춘 채 색만 바뀐다.
/// </summary>
public sealed class Aurora : Canvas
{
    /// (중심 x, 중심 y, 지름) — 너비 비율. y는 위에서부터.
    private static readonly (double X, double Y, double D)[] Layout = [(0.35, 0.18, 1.25), (0.78, 0.42, 1.05), (0.25, 0.62, 0.95)];
    /// (x 이동, y 이동, 초) — 너비 비율
    private static readonly (double X, double Y, double Seconds)[] Drift = [(0.28, 0.12, 7.5), (-0.3, 0.16, 9.5), (0.26, -0.14, 11.5)];

    private readonly Ellipse[] _blobs = new Ellipse[3];
    private readonly GradientStop[][] _stops = new GradientStop[3][];
    private Storyboard? _drift;
    private bool _animating;
    private double _laidOutWidth;
    private Color? _base;

    public Aurora()
    {
        IsHitTestVisible = false;
        for (var i = 0; i < 3; i++)
        {
            _stops[i] = [new GradientStop { Offset = 0 }, new GradientStop { Offset = 0.45 }, new GradientStop { Offset = 1 }];
            var brush = new RadialGradientBrush();
            foreach (var stop in _stops[i]) brush.GradientStops.Add(stop);
            _blobs[i] = new Ellipse
            {
                Fill = brush,
                RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
                RenderTransform = new CompositeTransform(),
            };
            Children.Add(_blobs[i]);
        }
        SetColor(Theme.AccentColor, animate: false);
        SizeChanged += (_, e) => LayOut(e.NewSize.Width, e.NewSize.Height);
        Unloaded += (_, _) => _drift?.Stop();
        // 패널을 닫았다 다시 열면(같은 패널이 다시 붙으면) 떠도는 움직임을 다시 만든다
        Loaded += (_, _) =>
        {
            if (ActualWidth <= 0) return;
            _laidOutWidth = 0;
            LayOut(ActualWidth, ActualHeight);
        };
    }

    /// 아트 색 하나에서 비슷한 색 셋 (같은 색, 색상환 이웃 둘). 거의 무채색이면 보랏빛으로 피운다.
    private static Color[] Palette(Color color)
    {
        var (hue, saturation, brightness) = ArtColors.ToHsb(color);
        if (saturation < 0.15)
        {
            hue = 0.72;
            saturation = 0.35;
        }
        Color Shifted(double dh, double ds, double db) => ArtColors.FromHsb(
            hue + dh,
            Math.Clamp(saturation + ds, 0.45, 1),
            Math.Clamp(brightness + db, 0.55, 0.95));
        return [Shifted(0, 0.1, 0.1), Shifted(0.08, 0.05, 0), Shifted(-0.09, 0.15, 0.12)];
    }

    /// 곡이 바뀌면 색이 1초에 걸쳐 바뀐다
    public void SetColor(Color color, bool animate = true)
    {
        if (_base == color) return;
        _base = color;
        var palette = Palette(color);
        for (var i = 0; i < 3; i++)
        {
            var c = palette[i];
            _targets[i] = [ArtColors.WithAlpha(c, 0.95), ArtColors.WithAlpha(c, 0.45), ArtColors.WithAlpha(c, 0)];
            _origins[i] = [_stops[i][0].Color, _stops[i][1].Color, _stops[i][2].Color];
        }
        _tween ??= new ColorTween(t =>
        {
            for (var i = 0; i < 3; i++)
            {
                for (var s = 0; s < 3; s++) _stops[i][s].Color = ColorTween.Mix(_origins[i][s], _targets[i][s], t);
            }
        });
        _tween.Run(animate ? TimeSpan.FromSeconds(1) : TimeSpan.Zero);
    }

    private readonly Color[][] _origins = new Color[3][];
    private readonly Color[][] _targets = new Color[3][];
    private ColorTween? _tween;

    /// 재생 중일 때만 떠돈다
    public void SetAnimating(bool animating)
    {
        animating &= Ui.AnimationsEnabled;
        if (_animating == animating) return;
        _animating = animating;
        if (_drift == null) return;
        if (animating) _drift.Resume();
        else _drift.Pause();
    }

    private void LayOut(double width, double height)
    {
        if (width <= 0 || height <= 0) return;
        for (var i = 0; i < 3; i++)
        {
            var (cx, cy, d) = Layout[i];
            var size = width * d;
            _blobs[i].Width = size;
            _blobs[i].Height = size;
            SetLeft(_blobs[i], width * cx - size / 2);
            SetTop(_blobs[i], height * cy - size / 2);
        }
        // 떠도는 거리는 너비에 비례하니, 너비가 크게 바뀔 때만 다시 만든다
        if (Math.Abs(width - _laidOutWidth) < 2) return;
        _laidOutWidth = width;
        _drift?.Stop();
        _drift = new Storyboard();
        for (var i = 0; i < 3; i++)
        {
            var (dx, dy, seconds) = Drift[i];
            var transform = (CompositeTransform)_blobs[i].RenderTransform;
            Add(transform, "TranslateX", 0, width * dx, seconds);
            Add(transform, "TranslateY", 0, width * dy, seconds);
            Add(transform, "ScaleX", 0.9, 1.12, seconds * 0.7);
            Add(transform, "ScaleY", 0.9, 1.12, seconds * 0.7);
        }
        _drift.Begin();
        if (!_animating) _drift.Pause();

        void Add(DependencyObject target, string property, double from, double to, double seconds)
        {
            var animation = new DoubleAnimation
            {
                From = from,
                To = to,
                Duration = TimeSpan.FromSeconds(seconds),
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
            };
            Storyboard.SetTarget(animation, target);
            Storyboard.SetTargetProperty(animation, property);
            _drift!.Children.Add(animation);
        }
    }
}

/// <summary>둥근 모서리로 잘라 그리기 (WinUI는 둥근 모서리 패널이 자식을 자르지 않는다)</summary>
public static class RoundedClip
{
    public static void Apply(FrameworkElement element, double radius)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        var compositor = visual.Compositor;
        var geometry = compositor.CreateRoundedRectangleGeometry();
        geometry.CornerRadius = new System.Numerics.Vector2((float)radius);
        visual.Clip = compositor.CreateGeometricClip(geometry);
        void Resize() => geometry.Size = new System.Numerics.Vector2((float)element.ActualWidth, (float)element.ActualHeight);
        element.SizeChanged += (_, _) => Resize();
        Resize();
    }
}

/// <summary>
/// 위 막대 아래로 내려오는 상자(칩 상자·재생목록 작은 막대)의 등장·퇴장 (Mac: 위에서 내려오며 커지고 나타남, 스프링 0.42초).
/// 같은 상태로 여러 번 불러도 한 번만 움직인다.
/// </summary>
public static class StickyMotion
{
    private sealed class State
    {
        public bool Shown;
        public Storyboard? Running;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement, State> States = new();

    public static void Set(FrameworkElement element, bool show)
    {
        var state = States.GetOrCreateValue(element);
        if (state.Shown == show && (show ? element.Visibility == Visibility.Visible : element.Visibility == Visibility.Collapsed || state.Running != null)) return;
        state.Shown = show;
        state.Running?.Stop();
        state.Running = null;
        if (element.RenderTransform is not CompositeTransform transform)
        {
            transform = new CompositeTransform();
            element.RenderTransform = transform;
            element.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0);
        }
        if (!Ui.AnimationsEnabled)
        {
            element.Opacity = show ? 1 : 0;
            transform.TranslateY = 0;
            transform.ScaleX = transform.ScaleY = 1;
            element.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            return;
        }
        var story = new Storyboard();
        if (show)
        {
            element.Visibility = Visibility.Visible;
            var spring = new BackEase { Amplitude = 0.25, EasingMode = EasingMode.EaseOut };
            Add(story, element, "Opacity", 0, 1, 220, new CubicEase { EasingMode = EasingMode.EaseOut });
            Add(story, transform, "TranslateY", -14, 0, 420, spring);
            Add(story, transform, "ScaleX", 0.94, 1, 420, spring);
            Add(story, transform, "ScaleY", 0.94, 1, 420, spring);
        }
        else
        {
            Add(story, element, "Opacity", null, 0, 180, new CubicEase { EasingMode = EasingMode.EaseIn });
            Add(story, transform, "TranslateY", null, -14, 180, new CubicEase { EasingMode = EasingMode.EaseIn });
            story.Completed += (_, _) =>
            {
                if (state.Running != story) return;
                state.Running = null;
                if (!state.Shown) element.Visibility = Visibility.Collapsed;
            };
        }
        state.Running = show ? null : story;
        story.Begin();
    }

    private static void Add(Storyboard story, DependencyObject target, string property, double? from, double to, int milliseconds, EasingFunctionBase easing)
    {
        var animation = new DoubleAnimation { From = from, To = to, Duration = TimeSpan.FromMilliseconds(milliseconds), EasingFunction = easing };
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        story.Children.Add(animation);
    }
}
