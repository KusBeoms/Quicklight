using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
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
    const int CachedRows = 8;

    // The band: half as wide as 0.9 of the text (with its padding), slanted like CSS 112deg, once across in 2.2 s.
    const double BandHalf = 0.9, SlantX = 0.927, SlantY = 0.375, SweepSeconds = 2.2;

    readonly DotRing _ring;
    readonly string _foreground;
    readonly double _scale; // letter offsets and glow radii were chosen at 20 DIP text
    // Each state's words, one TextBlock a letter: the ordinary ones and a white, glowing copy over them.
    readonly Dictionary<string, (StackPanel Words, StackPanel Glow)> _rows = [];
    readonly Grid _labels, _glow;
    readonly double _fontSize;
    readonly Border _shine;
    readonly LinearGradientBrush _band = new() { MappingMode = BrushMappingMode.Absolute };
    readonly TranslateTransform _sweep = new();
    // Runs while a newly shown label must stay; later requests wait in _next, latest wins.
    readonly DispatcherTimer _dwell = new() { Interval = TimeSpan.FromMilliseconds(1600) };
    string _active = "", _next = "";
    int _mode = -1, _seed = Environment.TickCount;
    string _modeText = "";

    public AiProgress(double diameter, double fontSize, string foreground)
    {
        Orientation = Orientation.Horizontal;
        IsHitTestVisible = false;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal); // letters move by fractions of a pixel
        _foreground = foreground;
        _fontSize = fontSize;
        _scale = fontSize / 20;
        _ring = new DotRing { Width = diameter, Height = diameter, VerticalAlignment = VerticalAlignment.Center };
        _ring.SetResourceReference(DotRing.DotBrushProperty, foreground);
        Children.Add(_ring);

        var labels = new Grid { Margin = new Thickness(diameter < 24 ? 8 : diameter > 40 ? 16 : 10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        _labels = labels;
        // The mask sits outside the three shadows, so the halo is cut by the band too; the padding gives the halo room.
        var glow = _glow = new Grid();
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

    (StackPanel Words, StackPanel Glow) Rows(string text)
    {
        if (_rows.TryGetValue(text, out var made)) return made;
        if (_rows.Count >= CachedRows)
            foreach (var (key, old) in _rows.Where(r => r.Key != _active).Take(1).ToList())
            {
                _labels.Children.Remove(old.Words);
                _glow.Children.Remove(old.Glow);
                _rows.Remove(key);
            }
        var rows = (Row(text, t => t.SetResourceReference(TextBlock.ForegroundProperty, _foreground)), Row(text, t => t.Foreground = Brushes.White));
        _labels.Children.Insert(_labels.Children.Count - 1, rows.Item1); // under the glow
        _glow.Children.Add(rows.Item2);
        return _rows[text] = rows;
    }

    StackPanel Row(string text, Action<TextBlock> paint)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Visibility = Visibility.Collapsed };
        foreach (char c in text)
        {
            // A plain space alone in a TextBlock may measure as nothing.
            var letter = new TextBlock { Text = c == ' ' ? "\u00A0" : c.ToString(), FontSize = _fontSize };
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

    public void SetState(AiState state, bool awaitingConfirmation = false, bool animate = true, string? activity = null)
    {
        // Confirming and loading keep one phrase for as long as they last; otherwise the session's own words.
        int mode = awaitingConfirmation ? 1 : state == AiState.Loading ? 2 : 0;
        if (mode != _mode)
        {
            _mode = mode;
            _modeText = mode == 1 ? ActivityText.Confirming(_seed++) : mode == 2 ? ActivityText.Loading(_seed++) : ActivityText.Thinking(_seed++);
        }
        SetActivity(mode == 0 ? activity ?? _modeText : _modeText, awaitingConfirmation, animate);
    }

    public void SetActivity(string text, bool awaitingConfirmation, bool animate = true)
    {
        _next = text;
        _ring.Spinning = !awaitingConfirmation;
        if (!animate || !IsVisible || !UiMotion.Enabled) Show(false);
        else if (!_dwell.IsEnabled && _next != _active) Show(true);
    }

    void Show(bool animate)
    {
        var old = _active;
        var shown = Rows(_next);
        _active = _next;
        AutomationProperties.SetName(this, _active);
        _dwell.Stop();
        _dwell.Start();

        animate &= old.Length > 0 && old != _active && _rows.ContainsKey(old);
        double from = _labels.ActualWidth;
        _labels.BeginAnimation(WidthProperty, null);
        _labels.Width = double.NaN; // as wide as the words shown, so the pill around this fits them
        foreach (var (text, rows) in _rows)
            foreach (var row in new[] { rows.Words, rows.Glow })
            {
                row.Visibility = text == _active || (animate && text == old) ? Visibility.Visible : Visibility.Collapsed;
                foreach (UIElement letter in row.Children)
                {
                    letter.BeginAnimation(OpacityProperty, null);
                    letter.Opacity = 1;
                    letter.RenderTransform = Transform.Identity;
                }
            }
        if (!animate) return;
        Resize(from, shown.Words, 200 + _rows[old].Words.Children.Count * 35, old);
        foreach (var (leaving, entering) in new[] { (_rows[old].Words, shown.Words), (_rows[old].Glow, shown.Glow) })
        {
            int n = 0;
            foreach (UIElement letter in leaving.Children) Move(letter, 1, 0, 0, -9 * _scale, n++ * 35, 240);
            int start = 200 + n * 35; // the new words wait until the old ones are gone
            n = 0;
            foreach (UIElement letter in entering.Children) Move(letter, 0, 1, 10 * _scale, 0, start + n++ * 40, 320);
        }
    }

    /// <summary>The width goes from the old words' to the new ones' as the new ones start to come in, when the old are gone.</summary>
    void Resize(double from, StackPanel words, int delay, string old)
    {
        words.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double to = words.DesiredSize.Width;
        if (from <= 0 || to <= 0) return;
        var text = _active;
        var width = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(UiMotion.Standard))
        {
            BeginTime = TimeSpan.FromMilliseconds(delay),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
        };
        width.Completed += (_, _) =>
        {
            if (_active != text || !_rows.TryGetValue(old, out var gone)) return;
            gone.Words.Visibility = gone.Glow.Visibility = Visibility.Collapsed; // invisible, but would still hold the width
            _labels.BeginAnimation(WidthProperty, null);
            _labels.Width = double.NaN;
        };
        _labels.Width = from;
        _labels.BeginAnimation(WidthProperty, width);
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
