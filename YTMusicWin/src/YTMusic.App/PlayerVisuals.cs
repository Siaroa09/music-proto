using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;

namespace YTMusic.App;

/// <summary>
/// 진행 막대·볼륨 막대 (Mac PlayerVisuals.ScrubBar). 평소엔 가는 흰 막대, 포인터를 올리거나 끄는 동안은
/// 두꺼워지며 강조색으로 바뀌고 흰 손잡이가 나온다. 끄는 동안은 <see cref="Preview"/>만 불리고 손을 떼면 <see cref="Commit"/>이 한 번 불린다.
/// 키보드: 포커스를 받으면 ←/→로 5%씩 (볼륨·위치를 손으로 옮길 때).
/// </summary>
public sealed class ScrubBar : Grid
{
    private const double TrackHeight = 6;
    private readonly Grid _track = new() { Height = TrackHeight, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _rail = new() { CornerRadius = new CornerRadius(TrackHeight / 2), Background = Theme.White(0.2) };
    private readonly Border _fill = new() { CornerRadius = new CornerRadius(TrackHeight / 2), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
    private readonly Ellipse _knob = new() { Width = 12, Height = 12, Fill = Theme.TextPrimary, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
    private readonly ScaleTransform _trackScale = new() { ScaleY = 4 / TrackHeight };
    private readonly ScaleTransform _knobScale = new() { ScaleX = 0.01, ScaleY = 0.01 };
    private readonly SolidColorBrush _activeBrush;
    private double _value;
    private double? _dragValue;
    private bool _hovering;
    private bool _active;

    /// <summary>끄는 중의 미리보기 값 (0–1), 놓으면 null</summary>
    public event Action<double?>? Preview;
    /// <summary>놓은 자리 (0–1)</summary>
    public event Action<double>? Commit;

    public bool IsDragging => _dragValue != null;

    /// <summary>못 쓰는 상태(곡 길이를 모름 등)면 포인터를 올려도 반응하지 않는다</summary>
    public bool IsActiveEnabled { get; set; } = true;

    public ScrubBar(SolidColorBrush activeBrush, string label)
    {
        _activeBrush = activeBrush;
        Height = 16;
        Background = Theme.Transparent; // 막대 둘레도 누를 수 있게
        IsTabStop = true;
        UseSystemFocusVisuals = true;
        AutomationProperties.SetName(this, label);
        _fill.Background = Theme.TextPrimary;
        _fill.BackgroundTransition = new BrushTransition { Duration = TimeSpan.FromMilliseconds(150) };
        _track.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
        _track.RenderTransform = _trackScale;
        _track.Children.Add(_rail);
        _track.Children.Add(_fill);
        Children.Add(_track);
        _knob.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
        _knob.RenderTransform = new TransformGroup { Children = { _knobScale, new TranslateTransform() } };
        _knob.Opacity = 0;
        Children.Add(_knob);

        SizeChanged += (_, _) => Layout();
        PointerEntered += (_, _) => { _hovering = true; UpdateActive(); };
        PointerExited += (_, _) => { _hovering = false; UpdateActive(); };
        PointerPressed += OnPressed;
        PointerMoved += OnMoved;
        PointerReleased += OnReleased;
        PointerCaptureLost += (_, _) => EndDrag(commit: false);
        KeyDown += OnKeyDown;
    }

    /// <summary>보여 줄 값 (0–1). 끄는 동안에는 끄는 자리를 그대로 둔다.</summary>
    public double Value
    {
        get => _value;
        set
        {
            _value = Math.Clamp(double.IsNaN(value) ? 0 : value, 0, 1);
            if (_dragValue == null) Layout();
        }
    }

    private double Shown => _dragValue ?? _value;

    private void Layout()
    {
        var width = ActualWidth;
        if (width <= 0) return;
        var fill = width * Shown;
        _fill.Width = Math.Max(fill, _active ? 4 : 0);
        ((TranslateTransform)((TransformGroup)_knob.RenderTransform).Children[1]).X = fill - _knob.Width / 2;
    }

    private void UpdateActive()
    {
        var active = (_hovering || _dragValue != null) && IsActiveEnabled;
        if (active == _active) return;
        _active = active;
        _fill.Background = active ? _activeBrush : Theme.TextPrimary;
        Layout();
        Animate(_trackScale, "ScaleY", active ? 1 : 4 / TrackHeight);
        Animate(_knobScale, "ScaleX", active ? 1 : 0.01);
        Animate(_knobScale, "ScaleY", active ? 1 : 0.01);
        Animate(_knob, "Opacity", active ? 1 : 0);
    }

    private static void Animate(DependencyObject target, string property, double to)
    {
        if (!Ui.AnimationsEnabled)
        {
            switch (target)
            {
                case ScaleTransform scale when property == "ScaleX": scale.ScaleX = to; break;
                case ScaleTransform scale: scale.ScaleY = to; break;
                case UIElement element: element.Opacity = to; break;
            }
            return;
        }
        var animation = new DoubleAnimation
        {
            To = to,
            Duration = TimeSpan.FromMilliseconds(150),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        new Storyboard { Children = { animation } }.Begin();
    }

    private double FractionAt(PointerRoutedEventArgs e) =>
        ActualWidth > 0 ? Math.Clamp(e.GetCurrentPoint(this).Position.X / ActualWidth, 0, 1) : 0;

    private void OnPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!IsActiveEnabled || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        CapturePointer(e.Pointer);
        _dragValue = FractionAt(e);
        UpdateActive();
        Layout();
        Preview?.Invoke(_dragValue);
        e.Handled = true;
    }

    private void OnMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_dragValue == null) return;
        _dragValue = FractionAt(e);
        Layout();
        Preview?.Invoke(_dragValue);
    }

    private void OnReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_dragValue == null) return;
        _dragValue = FractionAt(e);
        // 먼저 확정한다: 잡기를 놓으면 PointerCaptureLost가 바로 불려 끄던 값이 지워질 수 있다
        EndDrag(commit: true);
        ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }

    private void EndDrag(bool commit)
    {
        if (_dragValue is not { } value) return;
        _dragValue = null;
        if (commit)
        {
            _value = value;
            Commit?.Invoke(value);
        }
        Preview?.Invoke(null);
        UpdateActive();
        Layout();
    }

    protected override Microsoft.UI.Xaml.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new ScrubBarPeer(this);

    /// <summary>화면 읽기 프로그램에는 0–100% 값 막대(슬라이더)로 알린다</summary>
    private sealed class ScrubBarPeer(ScrubBar owner)
        : Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer(owner), Microsoft.UI.Xaml.Automation.Provider.IRangeValueProvider
    {
        protected override Microsoft.UI.Xaml.Automation.Peers.AutomationControlType GetAutomationControlTypeCore() =>
            Microsoft.UI.Xaml.Automation.Peers.AutomationControlType.Slider;

        protected override object? GetPatternCore(Microsoft.UI.Xaml.Automation.Peers.PatternInterface patternInterface) =>
            patternInterface == Microsoft.UI.Xaml.Automation.Peers.PatternInterface.RangeValue ? this : base.GetPatternCore(patternInterface);

        public double Value => Math.Round(owner.Value * 100);
        public double Minimum => 0;
        public double Maximum => 100;
        public double SmallChange => 5;
        public double LargeChange => 10;
        public bool IsReadOnly => !owner.IsActiveEnabled;

        public void SetValue(double value)
        {
            owner.Value = value / 100;
            owner.Commit?.Invoke(owner.Value);
        }
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (!IsActiveEnabled) return;
        var step = e.Key switch
        {
            Windows.System.VirtualKey.Left or Windows.System.VirtualKey.Down => -0.05,
            Windows.System.VirtualKey.Right or Windows.System.VirtualKey.Up => 0.05,
            _ => 0,
        };
        if (step == 0) return;
        Value = _value + step;
        Commit?.Invoke(_value);
        e.Handled = true;
    }
}

/// <summary>
/// "지금 재생 중" 막대 셋 (Mac PlayerVisuals.Equalizer). 아래에서 위로 자라는 막대가 서로 다른 박자로 오르내린다.
/// 렌더 변환 애니메이션이라 합성 스레드에서 돈다. 일시정지면 쉬는 높이로 서 있고, 애니메이션을 끈 PC도 서 있다.
/// </summary>
public sealed class EqualizerBars : Canvas
{
    private static readonly double[] Rest = [0.45, 0.8, 0.6];
    private static readonly double[][] Patterns =
    [
        [0.3, 1.0, 0.55, 0.9, 0.4, 0.75, 0.3],
        [0.85, 0.4, 1.0, 0.5, 0.95, 0.35, 0.85],
        [0.5, 0.9, 0.3, 0.7, 1.0, 0.45, 0.5],
    ];
    private static readonly double[] Seconds = [1.15, 0.95, 1.3];

    private readonly ScaleTransform[] _scales = new ScaleTransform[3];
    private Storyboard? _story;
    private bool _animating;

    public EqualizerBars(Brush color, double barWidth = 3, double height = 14)
    {
        Width = barWidth * 3 + barWidth * 0.7 * 2;
        Height = height;
        IsHitTestVisible = false;
        for (var i = 0; i < 3; i++)
        {
            _scales[i] = new ScaleTransform { ScaleY = Rest[i] };
            var bar = new Rectangle
            {
                Width = barWidth,
                Height = height,
                RadiusX = barWidth / 2,
                RadiusY = barWidth / 2,
                Fill = color,
                RenderTransformOrigin = new Windows.Foundation.Point(0.5, 1),
                RenderTransform = _scales[i],
            };
            SetLeft(bar, i * barWidth * 1.7);
            Children.Add(bar);
        }
        Unloaded += (_, _) => _story?.Stop();
        Loaded += (_, _) => { if (_animating) Start(); };
    }

    public void SetAnimating(bool animating)
    {
        animating &= Ui.AnimationsEnabled;
        if (animating == _animating) return;
        _animating = animating;
        if (animating) Start();
        else
        {
            _story?.Stop();
            for (var i = 0; i < 3; i++) _scales[i].ScaleY = Rest[i];
        }
    }

    private void Start()
    {
        _story?.Stop();
        _story = new Storyboard();
        for (var i = 0; i < 3; i++)
        {
            var frames = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever };
            var pattern = Patterns[i];
            for (var k = 0; k < pattern.Length; k++)
            {
                frames.KeyFrames.Add(new EasingDoubleKeyFrame
                {
                    KeyTime = TimeSpan.FromSeconds(Seconds[i] * k / (pattern.Length - 1)),
                    Value = pattern[k],
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
                });
            }
            Storyboard.SetTarget(frames, _scales[i]);
            Storyboard.SetTargetProperty(frames, "ScaleY");
            _story.Children.Add(frames);
        }
        _story.Begin();
    }
}
