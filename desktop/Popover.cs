using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Input;

namespace Halodive
{
sealed partial class Desktop
{
    static readonly Brush HaloAccent = new SolidColorBrush(Color.FromRgb(213, 153, 45));
    static readonly Brush HaloWarning = new SolidColorBrush(Color.FromRgb(242, 166, 0));
    static readonly Brush HaloSuccess = new SolidColorBrush(Color.FromRgb(31, 169, 113));
    static readonly Brush HaloError = new SolidColorBrush(Color.FromRgb(227, 54, 90));

    void InitPopover()
    {
        w.Width = Math.Min(1000, SystemParameters.WorkArea.Width - 28);
        w.Height = Math.Min(670, SystemParameters.WorkArea.Height - 28);
        // Keep appearance independent of the provider and its saved credentials.
        WorkspaceTheme.Apply(w, false);
        var viewport = Get<Border>("Viewport");
        var layout = Get<Grid>("WorkspaceLayout");
        var scale = new ScaleTransform();
        layout.LayoutTransform = scale;
        viewport.SizeChanged += delegate
        {
            FitWorkArea(viewport);
            // Scale type, icons and hit areas together, leaving room for the rail on short screens.
            double fit = Math.Min(viewport.ActualWidth / 1000, viewport.ActualHeight / 670);
            double zoom = Math.Max(1, Math.Min(1.25, 1 + (fit - 1) * .55));
            scale.ScaleX = scale.ScaleY = Math.Round(zoom, 2);
        };
        w.StateChanged += delegate { FitWorkArea(viewport); };
        w.LocationChanged += delegate { FitWorkArea(viewport); };
        w.Loaded += delegate { FitWorkArea(viewport); };
        var rail = Get<Grid>("Rail");
        rail.SizeChanged += delegate
        {
            Get<TextBlock>("RouteHint").Visibility = rail.ActualHeight < 525 ? Visibility.Collapsed : Visibility.Visible;
        };
        var titleBar = Get<Border>("TitleBar");
        if (titleBar != null)
            titleBar.PreviewMouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e)
            {
                if (e.Source is Button || (e.OriginalSource is FrameworkElement && ((FrameworkElement)e.OriginalSource).TemplatedParent is Button)) return;
                if (e.ClickCount == 2)
                    w.WindowState = w.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
                else if (!(e.OriginalSource is Button) && e.LeftButton == MouseButtonState.Pressed)
                    w.DragMove();
            };
        var close = Get<Button>("CaptionClose");
        if (close != null) close.Click += delegate { w.Close(); };
        var minimize = Get<Button>("CaptionMin");
        if (minimize != null) minimize.Click += delegate { w.WindowState = WindowState.Minimized; };
        var maximize = Get<Button>("CaptionMax");
        if (maximize != null) maximize.Click += delegate
        {
            w.WindowState = w.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        };
        Btn("StopTask").Click += delegate { Stop(); };
        PopoverStatus("Ready");
    }

    void FitWorkArea(Border viewport)
    {
        // Windows can place a maximized borderless resize frame outside the working area.
        if (w.WindowState != WindowState.Maximized)
        {
            viewport.Padding = new Thickness(0);
            return;
        }
        if (!viewport.IsLoaded || handle == IntPtr.Zero || PresentationSource.FromVisual(viewport) == null) return;
        var work = System.Windows.Forms.Screen.FromHandle(handle).WorkingArea;
        var start = viewport.PointFromScreen(new Point(work.Left, work.Top));
        var end = viewport.PointFromScreen(new Point(work.Right, work.Bottom));
        viewport.Padding = new Thickness(Math.Max(0, start.X), Math.Max(0, start.Y),
            Math.Max(0, viewport.ActualWidth - end.X), Math.Max(0, viewport.ActualHeight - end.Y));
    }

    void ShowConversation(bool open)
    {
        var area = Get<StackPanel>("CommandArea");
        Grid.SetRow(area, open ? 1 : 0);
        Grid.SetRowSpan(area, open ? 1 : 2);
        Get<DockPanel>("Conversation").Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        Get<StackPanel>("Greeting").Visibility =
            open ? Visibility.Collapsed : Visibility.Visible;
    }

    void PopoverStatus(string value)
    {
        var label = Get<TextBlock>("Status");
        if (label != null)
        {
            string session = liveTarget != null ? "Sharing " + liveTarget.App : handsFree ? "Voice on" : "";
            var summary = session.Length == 0 ? value : session + " · " + value;
            if (label.Text != summary)
            {
                label.Text = summary;
                if (label.IsVisible && System.Windows.Automation.Peers.AutomationPeer.ListenerExists(
                    System.Windows.Automation.Peers.AutomationEvents.LiveRegionChanged))
                {
                    var peer = System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(label);
                    if (peer != null)
                        peer.RaiseAutomationEvent(System.Windows.Automation.Peers.AutomationEvents.LiveRegionChanged);
                }
            }
        }
        bool active = process != null || talking || finishingVoice || stream != null;
        Get<TextBlock>("Section").Text = active ? "Working" : "Conversation";
        var stop = Get<Button>("StopTask");
        if (stop != null) stop.Visibility = active || handsFree ? Visibility.Visible : Visibility.Collapsed;
        var dot = Get<Ellipse>("Dot");
        if (dot != null)
            dot.Fill = value.IndexOf("error", StringComparison.OrdinalIgnoreCase) >= 0 ||
                       value.IndexOf("unavailable", StringComparison.OrdinalIgnoreCase) >= 0
                ? HaloError
                : value.IndexOf("waiting", StringComparison.OrdinalIgnoreCase) >= 0 ||
                  value.IndexOf("connecting", StringComparison.OrdinalIgnoreCase) >= 0
                    ? HaloWarning
                    : value.IndexOf("ready", StringComparison.OrdinalIgnoreCase) >= 0 ||
                      value.IndexOf("finished", StringComparison.OrdinalIgnoreCase) >= 0
                        ? HaloSuccess : HaloAccent;
    }

    void PopoverFinished(bool success)
    {
        PopoverStatus(success ? "Finished" : "Ready");
    }
}
}
