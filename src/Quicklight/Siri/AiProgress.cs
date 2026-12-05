using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Quicklight.Core.Ai;

namespace Quicklight.Siri;

/// <summary>
/// The ring and what the AI is doing. A new state's letters leave upwards one after another, then the new ones rise in
/// from below; on dark surfaces a slanted band of glow keeps passing over the words.
/// </summary>
internal sealed class AiProgress : StackPanel
{
    static readonly string[] Texts = ["생각하는 중", "찾아보는 중", "확인 대기 중", "처리 대기 중"];

    // The band: half as wide as 0.9 of the text (with its padding), slanted like CSS 112deg, once across in 2.2 s.
    const double BandHalf = 0.9, SlantX = 0.927, SlantY = 0.375, SweepSeconds = 2.2;

    readonly DotRing _ring;
    readonly string _foreground;
    readonly double _scale; // letter offsets and glow radii were chosen at 20 DIP text
    // Each state's words, one TextBlock a letter: the ordinary ones and a white, glowing copy over them.
    readonly StackPanel[] _words, _glows;
    readonly Border _shine;
    readonly LinearGradientBrush _band = new() { MappingMode = BrushMappingMode.Absolute };
    readonly TranslateTransform _sweep = new();
    // Runs while a newly shown label must stay; later requests wait in _next, latest wins.
    readonly DispatcherTimer _dwell = new() { Interval = TimeSpan.FromMilliseconds(1600) };
    int _active, _next;

    public AiProgress(double diameter, double fontSize, string foreground)
    {
        Orientation = Orientation.Horizontal;
        IsHitTestVisible = false;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal); // letters move by fractions of a pixel
        _foreground = foreground;
        _scale = fontSize / 20;
        _ring = new DotRing { Width = diameter, Height = diameter, VerticalAlignment = VerticalAlignment.Center };
        _ring.SetResourceReference(DotRing.DotBrushProperty, foreground);
        Children.Add(_ring);

        var labels = new Grid { Margin = new Thickness(diameter < 24 ? 8 : diameter > 40 ? 16 : 10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        _words = Texts.Select((text, i) => Row(text, i, fontSize, t => t.SetResourceReference(TextBlock.ForegroundProperty, foreground))).ToArray();
        _glows = Texts.Select((text, i) => Row(text, i, fontSize, t => t.Foreground = Brushes.White)).ToArray();
        foreach (var row in _words) labels.Children.Add(row);

        // The mask sits outside the three shadows, so the halo is cut by the band too; the padding gives the halo room.
        var glow = new Grid();
        foreach (var row in _glows) glow.Children.Add(row);
        FrameworkElement lit = glow;
        foreach (var (radius, color) in new[] { (4.0, Colors.White), (11.0, Colors.White), (22.0, Color.FromRgb(0x8F, 0xBA, 0xFF)) })
        {
            lit.Effect = new DropShadowEffect { ShadowDepth = 0, BlurRadius = radius * _scale, Color = color, Opacity = 1 };
            lit = new Grid { Children = { lit } };
        }
        double pad = 24 * _scale;
        _shine = new Border { Child = lit, Padding = new Thickness(pad), Margin = new Thickness(-pad), OpacityMask = _band, Visibility = Visibility.Collapsed };
        labels.Children.Add(_shine);
        Children.Add(labels);

        // Brightness 0 → 1 → 0 on a quintic smootherstep: slope and curvature are zero at both edges and the middle.
        const int half = 12;
        for (int i = -half; i <= half; i++)
        {
            double t = 1 - Math.Abs(i) / (double)half;
            double a = t * t * t * (t * (6 * t - 15) + 10);
            _band.GradientStops.Add(new GradientStop(Color.FromArgb((byte)Math.Round(255 * a), 0, 0, 0), 0.5 + i / (2.0 * half)));
        }
        _band.Transform = _sweep;

        _shine.SizeChanged += (_, _) => Sweep();
        IsVisibleChanged += (_, _) => Sweep();
        _dwell.Tick += (_, _) =>
        {
            _dwell.Stop();
            if (_next != _active) Show(IsVisible && UiMotion.Enabled);
        };
    }

    StackPanel Row(string text, int index, double fontSize, Action<TextBlock> paint)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Visibility = index == 0 ? Visibility.Visible : Visibility.Hidden };
        foreach (char c in text)
        {
            // A plain space alone in a TextBlock may measure as nothing.
            var letter = new TextBlock { Text = c == ' ' ? " " : c.ToString(), FontSize = fontSize };
            paint(letter);
            row.Children.Add(letter);
        }
        return row;
    }

    /// <summary>Runs the band while it can be seen. A white glow only makes sense where the words are light (dark surfaces).</summary>
    void Sweep()
    {
        bool light = TryFindResource(_foreground) is SolidColorBrush { Color: var c } && c.R + c.G + c.B > 384;
        bool on = IsVisible && UiMotion.Enabled && light;
        _shine.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        _sweep.BeginAnimation(TranslateTransform.XProperty, null);
        double full = _shine.ActualWidth; // the text and its padding; 0 until laid out, then SizeChanged comes back here
        if (!on || full == 0) return;
        var center = new Point(0, _shine.ActualHeight / 2);
        var along = new Vector(SlantX, SlantY) * (BandHalf * full * SlantX);
        _band.StartPoint = center - along;
        _band.EndPoint = center + along;
        _sweep.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(-BandHalf * full, (1 + BandHalf) * full, TimeSpan.FromSeconds(SweepSeconds)) { RepeatBehavior = RepeatBehavior.Forever });
    }

    public void SetState(AiState state, bool awaitingConfirmation = false, bool animate = true)
    {
        _next = awaitingConfirmation ? 2 : state == AiState.Loading ? 3 : state == AiState.Searching ? 1 : 0;
        _ring.Spinning = !awaitingConfirmation;
        if (!animate || !IsVisible || !UiMotion.Enabled) Show(false);
        else if (!_dwell.IsEnabled && _next != _active) Show(true);
    }

    void Show(bool animate)
    {
        int old = _active;
        _active = _next;
        AutomationProperties.SetName(this, Texts[_active]);
        _dwell.Stop();
        _dwell.Start();

        // Hidden rows still reserve their width.
        foreach (var rows in new[] { _words, _glows })
        {
            for (int i = 0; i < rows.Length; i++)
            {
                rows[i].Visibility = i == _active || (animate && i == old) ? Visibility.Visible : Visibility.Hidden;
                foreach (UIElement letter in rows[i].Children)
                {
                    letter.BeginAnimation(OpacityProperty, null);
                    letter.Opacity = 1;
                    letter.RenderTransform = Transform.Identity;
                }
            }
            if (!animate) continue;

            int k = 0;
            foreach (UIElement letter in rows[old].Children) Move(letter, 1, 0, 0, -9 * _scale, k++ * 35, 240);
            int start = 200 + k * 35; // the new words wait until the old ones are gone
            k = 0;
            foreach (UIElement letter in rows[_active].Children) Move(letter, 0, 1, 10 * _scale, 0, start + k++ * 40, 320);
        }
    }

    static void Move(UIElement letter, double fromOpacity, double toOpacity, double fromY, double toY, int delay, int ms)
    {
        DoubleAnimation To(double to) => new(to, TimeSpan.FromMilliseconds(ms))
        {
            BeginTime = TimeSpan.FromMilliseconds(delay),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        var shift = new TranslateTransform(0, fromY);
        letter.RenderTransform = shift;
        letter.Opacity = fromOpacity; // holds until the animation begins
        letter.BeginAnimation(OpacityProperty, To(toOpacity));
        shift.BeginAnimation(TranslateTransform.YProperty, To(toY));
    }
}
