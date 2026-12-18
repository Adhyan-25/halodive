using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Halodive
{
sealed class ListeningHalo : FrameworkElement
{
    const double Turn = 2 * Math.PI;
    readonly DispatcherTimer timer;
    readonly Stopwatch clock = new Stopwatch();
    readonly Grain[] grains = new Grain[72];
    readonly Brush[,] colors = new Brush[3, 8];
    readonly Pen[] strands = new Pen[8];
    bool listening;

    struct Grain
    {
        internal double Angle, Lane, Lift, Phase, Speed, Radius;
        internal int Hue;
    }

    internal ListeningHalo()
    {
        IsHitTestVisible = false;
        Visibility = Visibility.Collapsed;
        var palette = new[] { Color.FromRgb(171, 104, 24), Color.FromRgb(241, 189, 87), Color.FromRgb(255, 232, 174) };
        for (int i = 0; i < strands.Length; i++)
        {
            for (int hue = 0; hue < palette.Length; hue++)
            {
                Color color = palette[hue];
                color.A = (byte)(24 + i * 28);
                var brush = new SolidColorBrush(color);
                brush.Freeze();
                colors[hue, i] = brush;
            }
            var pen = new Pen(colors[0, i], .65);
            pen.StartLineCap = pen.EndLineCap = PenLineCap.Round;
            pen.Freeze();
            strands[i] = pen;
        }
        uint seed = 13579;
        for (int i = 0; i < grains.Length; i++)
        {
            grains[i] = new Grain {
                Angle = i * 2.399963,
                Lane = (Next(ref seed) - Next(ref seed)) * 1.5,
                Lift = (Next(ref seed) - Next(ref seed)) * 1.5,
                Phase = Next(ref seed) * Turn,
                Speed = 1.06 + Next(ref seed) * .8,
                Radius = .42 + Math.Pow(Next(ref seed), 2.6) * .53,
                Hue = i % 9 < 5 ? 0 : i % 9 < 8 ? 1 : 2
            };
        }
        timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(33) };
        timer.Tick += delegate { InvalidateVisual(); };
        Loaded += delegate {
            SystemParameters.StaticPropertyChanged += OnSystemPreference;
            UpdatePlayback();
        };
        Unloaded += delegate {
            SystemParameters.StaticPropertyChanged -= OnSystemPreference;
            StopPlayback();
        };
        IsVisibleChanged += delegate { UpdatePlayback(); };
    }

    internal void SetListening(bool value, UIElement idle = null)
    {
        if (listening == value) return;
        bool animate = idle != null && IsLoaded && idle.IsVisible &&
            SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;
        double ringFrom = Visibility == Visibility.Visible ? Opacity : 0;
        listening = value;
        if (!animate)
        {
            BeginAnimation(OpacityProperty, null);
            Opacity = 1;
            if (idle != null)
            {
                idle.BeginAnimation(OpacityProperty, null);
                idle.Opacity = value ? 0 : 1;
            }
            Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        }
        else
        {
            Visibility = Visibility.Visible;
            Fade(idle, idle.Opacity, value ? 0 : 1);
            Fade(this, ringFrom, value ? 1 : 0, () =>
            {
                if (!listening) Visibility = Visibility.Collapsed;
            });
        }
        UpdatePlayback();
    }

    static void Fade(UIElement element, double from, double to, Action finish = null)
    {
        var fade = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
            FillBehavior = FillBehavior.Stop
        };
        if (finish != null) fade.Completed += delegate { finish(); };
        element.SetValue(OpacityProperty, to);
        element.BeginAnimation(OpacityProperty, fade, HandoffBehavior.SnapshotAndReplace);
    }

    void OnSystemPreference(object sender, PropertyChangedEventArgs args)
    {
        if (String.IsNullOrEmpty(args.PropertyName) || args.PropertyName == "ClientAreaAnimation" || args.PropertyName == "HighContrast")
            UpdatePlayback();
    }

    void UpdatePlayback()
    {
        if (listening && IsLoaded && IsVisible && SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast)
        {
            if (!timer.IsEnabled)
            {
                clock.Start();
                timer.Start();
            }
        }
        else StopPlayback();
        InvalidateVisual();
    }

    void StopPlayback()
    {
        timer.Stop();
        clock.Stop();
    }

    static double Next(ref uint seed)
    {
        seed = unchecked(seed * 1664525u + 1013904223u);
        return seed / 4294967296.0;
    }

    // Same depth, tilt and traveling waves as the original Home painter.
    static Point Project(double angle, double time, double lane, double lift, double roll, double inclination)
    {
        double depth = Math.Sin(angle);
        double perspective = 1 / (1 - depth * .13);
        double x = Math.Cos(angle) * 36 * (.397 + lane * .019) * perspective;
        double wave = Math.Sin(angle * 2 - time * 2.35) * .055 + Math.Sin(angle * 3 + time * 1.2) * .024;
        double y = 21 * (inclination * depth + wave + lift * (.042 + .026 * Math.Max(0, depth))) * perspective;
        return new Point(x * Math.Cos(roll) - y * Math.Sin(roll),
            x * Math.Sin(roll) + y * Math.Cos(roll));
    }

    static double Surge(double angle, double stream)
    {
        return Math.Pow(Math.Max(0, Math.Max(Math.Cos(angle - stream),
            Math.Max(Math.Cos(angle - stream - 2.3), Math.Cos(angle - stream + 1.82)))), 10);
    }

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        double size = Math.Min(ActualWidth, ActualHeight);
        if (Visibility != Visibility.Visible || size <= 0) return;
        double scale = size / 36;
        drawing.PushTransform(new MatrixTransform(scale, 0, 0, scale, ActualWidth / 2, ActualHeight / 2));
        double time = clock.Elapsed.TotalSeconds;
        double stream = time * 1.68;
        double roll = -.16 + .065 * Math.Sin(time * .85);
        double inclination = .24 + .042 * Math.Sin(time * .7);
        if (SystemParameters.HighContrast)
        {
            // Keep an unmistakable active mark in the system-selected text color.
            drawing.PushTransform(new RotateTransform(roll * 180 / Math.PI));
            drawing.DrawEllipse(null, new Pen(SystemColors.WindowTextBrush, 1.5), new Point(), 14, 5);
            drawing.Pop();
        }
        else
        {
            for (int side = 0; side < 2; side++)
            {
                bool near = side == 1;
                for (int strand = -1; strand <= 1; strand++)
                {
                    const int segments = 16;
                    for (int i = 0; i < segments; i++)
                    {
                        double a = (near ? 0 : Math.PI) + i * Math.PI / segments;
                        double b = a + Math.PI / segments;
                        double lift = Math.Sin(a * 2.4 - time * 2 + strand) * .31 + strand * .32;
                        drawing.DrawLine(strands[(near ? 2 : 0) + (int)(Surge(a, stream) * 4)],
                            Project(a, time, strand * .33, lift, roll, inclination),
                            Project(b, time, strand * .33, lift, roll, inclination));
                    }
                }
                foreach (Grain grain in grains)
                {
                    double a = grain.Angle + time * grain.Speed;
                    double depth = Math.Sin(a);
                    if ((depth >= 0) != near) continue;
                    double ripple = Math.Sin(grain.Phase + a * 2 + time * 2.7);
                    double surge = Surge(a, stream);
                    Point point = Project(a, time, grain.Lane * (.8 + surge * .48),
                        grain.Lift + ripple * .34, roll, inclination);
                    double radius = grain.Radius * (.96 + .18 * depth + .2 * surge);
                    int level = Math.Min(7, (near ? 4 : 2) + (int)(surge * 3));
                    drawing.DrawEllipse(colors[grain.Hue, level], null, point, radius, radius);
                }
            }
        }
        drawing.Pop();
    }
}
}
