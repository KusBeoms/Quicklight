using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace Quicklight;

/// <summary>
/// The Qutra permission switch: a pill track with four steps (수동 · 읽기 · 자동 · 자율) under a liquid-glass knob of
/// the same refraction as the launcher's selection glass, bending the track and the label beneath it. The knob follows
/// the pointer while dragged and springs to the nearest step when let go; a click on a step, ←/→ and Home/End move it too.
/// </summary>
public sealed class PermissionSlider : ContentControl
{
    static readonly string[] Names = ["수동", "읽기", "자동", "자율"];
    static readonly string[] Tips =
    [
        "모든 작업을 매번 허락받아 실행",
        "파일 검색, 읽기처럼 읽는 작업 허용",
        "읽기 + 프로그램 실행, 파일 만들기·고치기 허용",
        "자동 + 창 움직이기, 프로세스 종료, 터미널, 파일 삭제처럼 되돌릴 수 없는 작업도 허용",
    ];
    const int Last = 3;
    const double TrackHeight = 30, Inset = 3; // the knob is 24 high: its rounded ends match the shader's 12px radius

    public static readonly DependencyProperty LevelProperty = DependencyProperty.Register(nameof(Level), typeof(int), typeof(PermissionSlider),
        new FrameworkPropertyMetadata(1, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
            (d, _) => ((PermissionSlider)d).OnLevelChanged(), (_, v) => Math.Clamp((int)v, 0, Last)));

    /// <summary>Where the knob's left edge is (animated by the spring; every change moves the knob and its lens).</summary>
    static readonly DependencyProperty KnobXProperty = DependencyProperty.Register("KnobX", typeof(double), typeof(PermissionSlider),
        new PropertyMetadata(Inset, (d, _) => ((PermissionSlider)d).Place()));

    /// <summary>0 수동, 1 읽기, 2 자동, 3 자율 (<see cref="Core.Ai.PermissionLevel"/>).</summary>
    public int Level { get => (int)GetValue(LevelProperty); set => SetValue(LevelProperty, value); }

    public event EventHandler? LevelChanged;

    double KnobX { get => (double)GetValue(KnobXProperty); set => SetValue(KnobXProperty, value); }

    readonly Grid _under = new(); // the track and its labels: what the glass shows, bent
    readonly TextBlock[] _labels = new TextBlock[Names.Length];
    readonly Border _lens = new();
    readonly Grid _knob;
    readonly TranslateTransform _move = new();
    bool _dragging;
    double _grab; // pointer x minus knob x at the press
    int _pressed; // the step under the press (a click off the glass goes there, wherever it is let go)

    public PermissionSlider()
    {
        Focusable = true;
        Height = TrackHeight;
        Cursor = Cursors.Hand;

        var track = new Border { CornerRadius = new CornerRadius(TrackHeight / 2) };
        track.SetResourceReference(Border.BackgroundProperty, "GlyphBackBrush");
        _under.Children.Add(track);
        var cells = new UniformGrid { Columns = Names.Length };
        for (int i = 0; i < Names.Length; i++)
        {
            _labels[i] = new TextBlock { Text = Names[i], HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var cell = new Border { Background = Brushes.Transparent, Child = _labels[i], ToolTip = Tips[i] };
            ToolTipService.SetInitialShowDelay(cell, 150);
            ToolTipService.SetShowDuration(cell, 30000);
            cells.Children.Add(cell);
        }
        _under.Children.Add(cells);

        // The knob takes no clicks: the step tooltips show through it, and presses land on this control.
        double radius = TrackHeight / 2 - Inset;
        var rim = new Border
        {
            CornerRadius = new CornerRadius(radius), BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0xA0, 0xFF, 0xFF, 0xFF)),
            Effect = new DropShadowEffect { BlurRadius = 6, ShadowDepth = 1, Opacity = 0.2 }, // the edge also shows on a light track
        };
        _knob = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, Inset, 0, 0),
            Height = TrackHeight - 2 * Inset, IsHitTestVisible = false, RenderTransform = _move,
        };
        _knob.Children.Add(_lens);
        _knob.Children.Add(rim);
        if (GlassRefraction.TryCreate() is { } refraction)
        {
            refraction.Height = TrackHeight - 2 * Inset;
            _lens.Effect = refraction;
            _lens.Background = new VisualBrush(_under) { ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill };
        }
        else rim.Background = new SolidColorBrush(Color.FromArgb(0x48, 0xFF, 0xFF, 0xFF)); // no shader: a frosted pane

        var root = new Grid();
        root.Children.Add(_under);
        root.Children.Add(_knob);
        Content = root;

        SizeChanged += (_, _) =>
        {
            if (!_dragging) Settle(animate: false);
            Place(); // the knob's width follows the step's, even when its x stays
        };
        ShowLevel();
    }

    double Step => ActualWidth / Names.Length;

    /// <summary>The step whose slot is nearest a knob at <paramref name="offset"/> from the first slot.</summary>
    static int Nearest(double offset, double step) => step <= 0 ? 0 : Math.Clamp((int)Math.Round(offset / step), 0, Last);

    void OnLevelChanged()
    {
        ShowLevel();
        if (!_dragging) Settle(animate: true);
        LevelChanged?.Invoke(this, EventArgs.Empty);
    }

    void ShowLevel()
    {
        for (int i = 0; i < _labels.Length; i++)
            _labels[i].SetResourceReference(TextBlock.ForegroundProperty, i == Level ? "TextBrush" : "SubtleTextBrush");
        string old = AutomationProperties.GetName(this), name = "Qutra 권한: " + Names[Level];
        AutomationProperties.SetName(this, name);
        // A screen reader on the switch hears the new step.
        UIElementAutomationPeer.FromElement(this)?.RaisePropertyChangedEvent(AutomationElementIdentifiers.NameProperty, old, name);
    }

    // Control and ContentControl make no peer of their own: without one the switch is not in the UI Automation tree.
    protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);

    /// <summary>Puts the knob on the current step: with a spring that goes a little past and comes back, or at once.</summary>
    void Settle(bool animate)
    {
        double from = KnobX, to = Level * Step + Inset;
        BeginAnimation(KnobXProperty, null);
        KnobX = to;
        if (animate && IsLoaded && UiMotion.Enabled && from != to) BeginAnimation(KnobXProperty, UiMotion.Spring(from, to));
    }

    void Place()
    {
        double w = Math.Max(0, Step - 2 * Inset), h = TrackHeight - 2 * Inset;
        double x = Math.Clamp(KnobX, Inset - 3, Last * Step + Inset + 3); // the spring's overshoot stays at the pill's ends
        _move.X = x;
        _knob.Width = w;
        if (_lens.Effect is GlassRefraction refraction && _lens.Background is VisualBrush brush)
        {
            // The shader gets what lies behind the knob plus a margin to bend in (as the launcher's lens does).
            refraction.Width = w;
            brush.Viewbox = new Rect(x - GlassRefraction.Margin, Inset - GlassRefraction.Margin, w + 2 * GlassRefraction.Margin, h + 2 * GlassRefraction.Margin);
        }
    }

    // ---------- pointer and keys ----------

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        double x = e.GetPosition(this).X;
        _dragging = x >= KnobX && x <= KnobX + Step - 2 * Inset; // pressed on the glass: it follows the pointer
        _grab = x - KnobX;
        _pressed = Math.Clamp((int)(x / Math.Max(1, Step)), 0, Last);
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging || !IsMouseCaptured) return;
        BeginAnimation(KnobXProperty, null);
        KnobX = Math.Clamp(e.GetPosition(this).X - _grab, Inset, Last * Step + Inset);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!IsMouseCaptured) return;
        bool dragged = _dragging;
        _dragging = false;
        ReleaseMouseCapture();
        // Let go of the glass: the nearest step. A click elsewhere: the step pressed.
        int to = dragged ? Nearest(KnobX - Inset, Step) : _pressed;
        if (to == Level) Settle(animate: true);
        else Level = to;
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (!_dragging) return;
        _dragging = false; // capture taken away mid-drag (another window): back onto the step
        Settle(animate: true);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        int? to = e.Key switch { Key.Left => Level - 1, Key.Right => Level + 1, Key.Home => 0, Key.End => Last, _ => null };
        if (to is null) { base.OnKeyDown(e); return; }
        Level = to.Value; // clamped by the property
        e.Handled = true;
    }
}
