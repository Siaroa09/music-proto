using System.Diagnostics;
using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace YTMusic.App;

/// <summary>
/// 움직임 곡선. Mac(SwiftUI)과 같은 식으로 계산한다.
/// - <see cref="Spring"/>: SwiftUI <c>.spring(response:dampingFraction:)</c>. 고유 주기 response초, 감쇠비 damping, 처음 속도 0인 용수철.
///   (질량 1, 강성 (2π/response)², 감쇠 4π·damping/response)
/// - <see cref="EaseOut"/>·<see cref="EaseInOut"/>·<see cref="EaseIn"/>·<see cref="Linear"/>: SwiftUI의 같은 이름 곡선 (CSS cubic-bezier와 같은 제어점).
/// Windows 기본 효과(EntranceThemeTransition, BackEase 등)는 이 곡선과 모양이 달라서 쓰지 않는다.
/// </summary>
public readonly struct Curve
{
    private enum Kind { Linear, Bezier, Spring }

    private readonly Kind _kind;
    private readonly double _a, _b, _c, _d;

    /// <summary>끝나는 시각(초). 스프링은 남은 흔들림이 0.1%보다 작아지는 시각.</summary>
    public double Duration { get; }

    private Curve(Kind kind, double duration, double a = 0, double b = 0, double c = 0, double d = 0)
    {
        _kind = kind;
        Duration = duration;
        (_a, _b, _c, _d) = (a, b, c, d);
    }

    public static Curve Spring(double response, double damping)
    {
        var omega = 2 * Math.PI / response;
        double settle;
        if (damping < 1)
        {
            var damped = omega * Math.Sqrt(1 - damping * damping);
            settle = Math.Log(1000 * (1 + damping * omega / damped)) / (damping * omega);
        }
        else
        {
            // 임계·과감쇠: 남은 값이 0.001보다 작아질 때까지
            settle = 0;
            var probe = new Curve(Kind.Spring, double.MaxValue, omega, damping);
            while (settle < 10 && Math.Abs(1 - probe.At(settle)) > 0.001) settle += 0.01;
        }
        return new Curve(Kind.Spring, settle, omega, damping);
    }

    public static Curve EaseOut(double seconds) => new(Kind.Bezier, seconds, 0, 0, 0.58, 1);
    public static Curve EaseInOut(double seconds) => new(Kind.Bezier, seconds, 0.42, 0, 0.58, 1);
    public static Curve EaseIn(double seconds) => new(Kind.Bezier, seconds, 0.42, 0, 1, 1);
    public static Curve Linear(double seconds) => new(Kind.Linear, seconds);

    /// <summary>시작한 지 <paramref name="seconds"/>초 뒤의 진행도 (0→1, 스프링은 1을 살짝 넘었다 돌아온다)</summary>
    public double At(double seconds)
    {
        if (seconds <= 0) return 0;
        switch (_kind)
        {
            case Kind.Linear:
                return Math.Min(1, seconds / Duration);
            case Kind.Bezier:
                return seconds >= Duration ? 1 : BezierY(seconds / Duration);
            default:
                var (omega, zeta) = (_a, _b);
                if (zeta < 1)
                {
                    var damped = omega * Math.Sqrt(1 - zeta * zeta);
                    return 1 - Math.Exp(-zeta * omega * seconds) * (Math.Cos(damped * seconds) + zeta * omega / damped * Math.Sin(damped * seconds));
                }
                if (zeta == 1) return 1 - Math.Exp(-omega * seconds) * (1 + omega * seconds);
                var root = Math.Sqrt(zeta * zeta - 1);
                var (r1, r2) = (-omega * (zeta - root), -omega * (zeta + root));
                return 1 - (r2 * Math.Exp(r1 * seconds) - r1 * Math.Exp(r2 * seconds)) / (r2 - r1);
        }
    }

    /// cubic-bezier(x1, y1, x2, y2): x(t)=progress가 되는 t를 찾아 y(t)
    private double BezierY(double x)
    {
        var (x1, y1, x2, y2) = (_a, _b, _c, _d);
        static double Bez(double t, double p1, double p2) => ((1 - 3 * p2 + 3 * p1) * t + (3 * p2 - 6 * p1)) * t * t + 3 * p1 * t;
        static double Slope(double t, double p1, double p2) => 3 * (1 - 3 * p2 + 3 * p1) * t * t + 2 * (3 * p2 - 6 * p1) * t + 3 * p1;
        var guess = x;
        for (var i = 0; i < 8; i++)
        {
            var slope = Slope(guess, x1, x2);
            if (Math.Abs(slope) < 1e-6) break;
            var error = Bez(guess, x1, x2) - x;
            if (Math.Abs(error) < 1e-7) return Bez(guess, y1, y2);
            guess -= error / slope;
        }
        // 뉴턴법이 못 맞히면 이분법
        double low = 0, high = 1;
        guess = x;
        for (var i = 0; i < 40; i++)
        {
            var value = Bez(guess, x1, x2);
            if (Math.Abs(value - x) < 1e-7) break;
            if (value < x) low = guess; else high = guess;
            guess = (low + high) / 2;
        }
        return Bez(guess, y1, y2);
    }
}

/// <summary>
/// 화면이 그려질 때마다 값을 곡선대로 바꿔 칠하는 움직임 엔진 (UI 스레드).
/// - 같은 대상·같은 채널에 새 움직임을 걸면 앞의 것을 멈추고 지금 값에서 이어 간다 (중간에 반대로 눌러도 튀지 않는다).
///   멈춘 움직임의 완료 콜백은 부르지 않는다 (닫다가 다시 연 패널을 지우지 않게).
/// - Windows "애니메이션 효과"를 끄면 바로 끝값으로 (Mac Reduce Motion과 같은 자리).
/// - 시험용: 환경 변수 MUSICPROTO_TEST_SLOWMO=4면 모든 움직임이 4배 느리다 (GitHub Actions에서 중간 장면을 찍으려고).
/// </summary>
public static class Motion
{
    public static readonly double TimeScale =
        double.TryParse(Environment.GetEnvironmentVariable("MUSICPROTO_TEST_SLOWMO"), System.Globalization.CultureInfo.InvariantCulture, out var slow) && slow > 0 ? slow : 1;

    private sealed class Run
    {
        public required object Key;
        public required string Channel;
        public double From, To, Start;
        public Curve Curve;
        public required Action<double> Apply;
        public Action? Done;
        public bool Canceled;
    }

    private static readonly List<Run> Runs = [];
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static bool _hooked;

    private static double Now => Clock.Elapsed.TotalSeconds;

    /// <summary>
    /// <paramref name="from"/>에서 <paramref name="to"/>까지 <paramref name="curve"/>로. 매 화면마다 <paramref name="apply"/>에 값을 넘긴다.
    /// <paramref name="delay"/>초 동안은 시작 값에 머문다.
    /// </summary>
    public static void Animate(object key, string channel, double from, double to, Curve curve, Action<double> apply, double delay = 0, Action? done = null)
    {
        Cancel(key, channel);
        try
        {
            if (!Ui.AnimationsEnabled || curve.Duration <= 0)
            {
                apply(to);
                done?.Invoke();
                return;
            }
            apply(from);
        }
        catch (Exception error)
        {
            // Windows가 막는 속성 등: 이 움직임만 버리고 화면은 계속 (오류 기록에 남긴다)
            CrashLog.Write($"움직임 {channel}", error);
            return;
        }
        Runs.Add(new Run { Key = key, Channel = channel, From = from, To = to, Curve = curve, Apply = apply, Done = done, Start = Now + delay * TimeScale });
        if (!_hooked)
        {
            _hooked = true;
            CompositionTarget.Rendering += OnFrame;
        }
    }

    /// <summary>그 채널의 움직임을 멈춘다 (값은 지금 자리에 둔다). 멈춘 게 있었으면 true.</summary>
    public static bool Cancel(object key, string channel)
    {
        var found = false;
        for (var i = Runs.Count - 1; i >= 0; i--)
        {
            var run = Runs[i];
            if (!ReferenceEquals(run.Key, key) || run.Channel != channel) continue;
            run.Canceled = true;
            Runs.RemoveAt(i);
            found = true;
        }
        return found;
    }

    /// <summary>그 대상의 모든 채널을 멈춘다</summary>
    public static void CancelAll(object key)
    {
        for (var i = Runs.Count - 1; i >= 0; i--)
        {
            if (!ReferenceEquals(Runs[i].Key, key)) continue;
            Runs[i].Canceled = true;
            Runs.RemoveAt(i);
        }
    }

    public static bool IsRunning(object key, string channel) => Runs.Exists(r => ReferenceEquals(r.Key, key) && r.Channel == channel);

    private static void OnFrame(object? sender, object e)
    {
        var now = Now;
        foreach (var run in Runs.ToArray())
        {
            if (run.Canceled) continue;
            var t = (now - run.Start) / TimeScale;
            if (t < 0) continue;
            try
            {
                if (t >= run.Curve.Duration)
                {
                    Runs.Remove(run);
                    run.Apply(run.To);
                    run.Done?.Invoke();
                }
                else
                {
                    run.Apply(run.From + (run.To - run.From) * run.Curve.At(t));
                }
            }
            catch (Exception error)
            {
                // 움직임 하나가 실패해도 나머지는 계속 (그 움직임은 버린다)
                Runs.Remove(run);
                CrashLog.Write($"움직임 {run.Channel}", error);
            }
        }
        if (Runs.Count == 0 && _hooked)
        {
            _hooked = false;
            CompositionTarget.Rendering -= OnFrame;
        }
    }

    // MARK: 자주 쓰는 속성 (UIElement의 Opacity·Translation·Scale: 레이아웃을 다시 하지 않는 값)

    public static void Opacity(UIElement element, double to, Curve curve, double delay = 0, Action? done = null, double? from = null) =>
        Animate(element, "opacity", from ?? element.Opacity, to, curve, v => element.Opacity = Math.Clamp(v, 0, 1), delay, done);

    public static void X(UIElement element, double to, Curve curve, double delay = 0, Action? done = null, double? from = null) =>
        Animate(element, "x", from ?? element.Translation.X, to, curve, v => SetX(element, v), delay, done);

    public static void Y(UIElement element, double to, Curve curve, double delay = 0, Action? done = null, double? from = null) =>
        Animate(element, "y", from ?? element.Translation.Y, to, curve, v => SetY(element, v), delay, done);

    /// <summary>크기 배율. <paramref name="anchorX"/>·<paramref name="anchorY"/>는 기준점 (0~1, SwiftUI anchor와 같다)</summary>
    public static void Scale(FrameworkElement element, double to, Curve curve, double anchorX = 0.5, double anchorY = 0.5, double delay = 0, Action? done = null, double? from = null) =>
        Animate(element, "scale", from ?? element.Scale.X, to, curve, v => SetScale(element, v, anchorX, anchorY), delay, done);

    public static void SetX(UIElement element, double x)
    {
        var t = element.Translation;
        element.Translation = new Vector3((float)x, t.Y, t.Z);
    }

    public static void SetY(UIElement element, double y)
    {
        var t = element.Translation;
        element.Translation = new Vector3(t.X, (float)y, t.Z);
    }

    public static void SetScale(FrameworkElement element, double scale, double anchorX = 0.5, double anchorY = 0.5)
    {
        element.CenterPoint = new Vector3((float)(element.ActualWidth * anchorX), (float)(element.ActualHeight * anchorY), 0);
        element.Scale = new Vector3((float)scale, (float)scale, 1);
    }

    /// <summary>
    /// 움직임 없이 제자리로 (투명도 1, 이동·배율 없음).
    /// Composition 비주얼을 직접 쓰는 요소(둥근 자르기 등)는 배율을 건드리면 Windows가 막으므로 바뀐 값만 되돌린다.
    /// </summary>
    public static void Reset(FrameworkElement element)
    {
        CancelAll(element);
        element.Opacity = 1;
        if (element.Translation != Vector3.Zero) element.Translation = Vector3.Zero;
        if (element.Scale != Vector3.One) element.Scale = Vector3.One;
    }

    /// <summary>
    /// 처음 레이아웃이 끝나 크기가 정해지면 한 번 부른다 (이미 정해졌으면 다음 레이아웃 뒤에).
    /// 새로 붙인 요소의 최종 자리를 재고 나서 움직임을 시작할 때 쓴다.
    /// </summary>
    public static void AfterLayout(FrameworkElement element, Action action)
    {
        EventHandler<object>? handler = null;
        handler = (_, _) =>
        {
            if (element.ActualWidth <= 0 && element.ActualHeight <= 0) return;
            element.LayoutUpdated -= handler;
            action();
        };
        element.LayoutUpdated += handler;
    }
}

/// <summary>SwiftUI 전환(transition)을 흉내 낸 바꿔 끼우기: 새 내용이 들어오고 옛 내용이 나간 뒤 빠진다.</summary>
public static class Swap
{
    /// <summary>
    /// SwiftUI <c>.push(from: .bottom)</c>: 새 내용은 아래에서 올라오며 나타나고, 옛 내용은 위로 밀려 올라가며 사라진다 (이동 거리 = 제 높이).
    /// </summary>
    public static void Push(Panel host, FrameworkElement incoming, Curve curve, bool animated = true)
    {
        var outgoing = host.Children.OfType<FrameworkElement>().Where(c => c != incoming).ToList();
        if (!host.Children.Contains(incoming)) host.Children.Add(incoming);
        if (!animated || !Ui.AnimationsEnabled || host.ActualWidth <= 0)
        {
            foreach (var old in outgoing) { Motion.CancelAll(old); host.Children.Remove(old); }
            Motion.Reset(incoming);
            return;
        }
        foreach (var old in outgoing)
        {
            var height = Math.Max(old.ActualHeight, 1);
            Motion.Y(old, -height, curve);
            Motion.Opacity(old, 0, curve, done: () => host.Children.Remove(old));
        }
        incoming.Measure(new Windows.Foundation.Size(host.ActualWidth, double.PositiveInfinity));
        var rise = Math.Max(incoming.DesiredSize.Height, 1);
        Motion.Y(incoming, 0, curve, from: rise);
        Motion.Opacity(incoming, 1, curve, from: 0);
    }

    /// <summary>SwiftUI <c>.transition(.opacity)</c>: 겹쳐 놓고 새것은 나타나고 옛것은 사라진다</summary>
    public static void CrossFade(Panel host, FrameworkElement incoming, Curve curve, bool animated = true)
    {
        var outgoing = host.Children.OfType<FrameworkElement>().Where(c => c != incoming).ToList();
        if (!host.Children.Contains(incoming)) host.Children.Add(incoming);
        if (!animated || !Ui.AnimationsEnabled)
        {
            foreach (var old in outgoing) { Motion.CancelAll(old); host.Children.Remove(old); }
            Motion.Reset(incoming);
            return;
        }
        foreach (var old in outgoing) Motion.Opacity(old, 0, curve, done: () => host.Children.Remove(old));
        Motion.Opacity(incoming, 1, curve, from: 0);
    }
}

/// <summary>
/// Mac matchedGeometryEffect("nowArt") 흉내: 같은 아트가 한 자리에서 다른 자리로 날아간다.
/// 맨 위 투명 층(Canvas)에 아트를 하나 띄워 위치·크기·모서리를 곡선대로 옮기고, 도착하면 지운다.
/// 날아가는 동안 출발·도착 자리의 진짜 아트는 부르는 쪽이 숨겨 둔다.
/// </summary>
public static class ArtFlight
{
    public static Windows.Foundation.Rect Bounds(FrameworkElement element, UIElement relativeTo) =>
        element.TransformToVisual(relativeTo).TransformBounds(new Windows.Foundation.Rect(0, 0, element.ActualWidth, element.ActualHeight));

    public static void Fly(Canvas layer, Windows.Foundation.Rect from, Windows.Foundation.Rect to, double fromRadius, double toRadius, Brush? brush, Curve curve, Action? done = null)
    {
        // 앞의 비행은 그 자리에서 끝낸다 (도착 처리는 새 비행의 done이 지금 상태를 보고 한다)
        foreach (var old in layer.Children.OfType<Border>().ToList())
        {
            Motion.CancelAll(old);
            layer.Children.Remove(old);
        }
        if (from.Width <= 0 || to.Width <= 0 || brush == null)
        {
            done?.Invoke();
            return;
        }
        var flyer = new Border { Background = brush, IsHitTestVisible = false };
        layer.Children.Add(flyer);
        static double Lerp(double a, double b, double p) => a + (b - a) * p;
        Motion.Animate(flyer, "fly", 0, 1, curve, p =>
        {
            Canvas.SetLeft(flyer, Lerp(from.X, to.X, p));
            Canvas.SetTop(flyer, Lerp(from.Y, to.Y, p));
            flyer.Width = Math.Max(1, Lerp(from.Width, to.Width, p));
            flyer.Height = Math.Max(1, Lerp(from.Height, to.Height, p));
            flyer.CornerRadius = new CornerRadius(Math.Max(0, Lerp(fromRadius, toRadius, p)));
        }, done: () =>
        {
            layer.Children.Remove(flyer);
            done?.Invoke();
        });
    }
}

/// <summary>
/// 아트 색으로 번지는 그림자 (Mac <c>.shadow(color: tint.color.opacity(a), radius:, y:)</c>).
/// 요소 뒤에 깔 자리(host)에 Composition 그림자를 단다. 그림자를 드리우는 판은 모서리가 보이지 않게 조금 안쪽으로 줄인다.
/// </summary>
public sealed class TintShadow
{
    private readonly Microsoft.UI.Composition.SpriteVisual _sprite;
    private readonly Microsoft.UI.Composition.DropShadow _shadow;
    private readonly FrameworkElement _host;
    private readonly double _inset;
    private readonly double _alpha;
    private Windows.UI.Color _color = Microsoft.UI.Colors.Transparent;
    private readonly ColorTween _tween;
    private Windows.UI.Color _from, _to;

    public TintShadow(FrameworkElement host, double radius, double offsetY, double alpha, double inset = 3, double offsetX = 0, Windows.UI.Color? plate = null)
    {
        _host = host;
        _inset = inset;
        _alpha = alpha;
        // 요소의 비주얼(GetElementVisual)을 잡으면 그 요소는 Scale·Translation 같은 속성을 못 쓰게 되므로 Compositor만 얻는다
        var compositor = CompositionTarget.GetCompositorForCurrentThread();
        _sprite = compositor.CreateSpriteVisual();
        _sprite.Brush = compositor.CreateColorBrush(plate ?? Theme.PanelColor);
        _shadow = compositor.CreateDropShadow();
        // Composition 흐림 반경은 SwiftUI radius의 약 2배가 비슷해 보인다 (SwiftUI radius ≈ 가우스 표준편차)
        _shadow.BlurRadius = (float)(radius * 2);
        _shadow.Offset = new Vector3((float)offsetX, (float)offsetY, 0);
        _shadow.Color = Microsoft.UI.Colors.Transparent;
        _sprite.Shadow = _shadow;
        Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetElementChildVisual(host, _sprite);
        host.SizeChanged += (_, _) => Resize();
        _tween = new ColorTween(t => Apply(ColorTween.Mix(_from, _to, t)));
        Resize();
    }

    private void Resize()
    {
        var w = Math.Max(0, _host.ActualWidth - _inset * 2);
        var h = Math.Max(0, _host.ActualHeight - _inset * 2);
        _sprite.Size = new Vector2((float)w, (float)h);
        _sprite.Offset = new Vector3((float)_inset, (float)_inset, 0);
    }

    private void Apply(Windows.UI.Color color)
    {
        _color = color;
        _shadow.Color = ArtColors.WithAlpha(color, _alpha);
    }

    /// <summary>색 바꾸기 (Mac ArtTint: 0.8초 easeInOut)</summary>
    public void SetColor(Windows.UI.Color color, bool animate = true)
    {
        _from = _color.A == 0 ? color : _color;
        _to = color;
        _tween.Run(animate ? TimeSpan.FromSeconds(0.8) : TimeSpan.Zero);
    }

    public double Opacity
    {
        get => _sprite.Opacity;
        set => _sprite.Opacity = (float)value;
    }
}
