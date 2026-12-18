using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using System.Windows.Automation;

namespace Halodive
{
sealed partial class Desktop
{
    Window orb;
    FrameworkElement micGlyph;
    readonly ListeningHalo headerListeningHalo = new ListeningHalo();
    readonly ListeningHalo compactListeningHalo = new ListeningHalo { Width = 46, Height = 46 };

    void UpdateListeningLogos()
    {
        // The capture object is also used by the realtime voice route; an armed session alone is not listening.
        bool listening = mic != null;
        bool headerActive = listening && w.IsVisible && w.WindowState != WindowState.Minimized;
        headerListeningHalo.SetListening(headerActive, Get<Image>("Logo"));
        if (micGlyph != null) compactListeningHalo.SetListening(listening, micGlyph);
    }
    Border rim, signal;
    Popup bubble;
    TextBlock caption;
    readonly DispatcherTimer fade = new DispatcherTimer();
    readonly DispatcherTimer orbClick = new DispatcherTimer();
    bool quitting;
    Target menuTarget;
    Window Owner { get { return w.IsVisible || orb == null ? w : orb; } }

    internal void EnableCompact()
    {
        w.ShowActivated = false;
        w.ShowInTaskbar = false;
        w.Opacity = 0;
        w.Loaded += delegate
        {
            if (orb != null) return;
            w.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (closing || orb != null) return;
                Compact();
                Notify(System.IO.File.Exists(prefsFile)
                    ? "Click to talk. Double-click to open Halodive."
                    : "Right-click the ring → Set up local AI to scan your PC and choose a model.", 7);
            }));
        };
        w.StateChanged += delegate { if (w.WindowState == WindowState.Minimized) Compact(); };
        w.Closing += (s, e) =>
        {
            if (quitting || closing) return;
            e.Cancel = true;
            Stop();
            w.Dispatcher.BeginInvoke(new Action(Compact));
        };
    }

    void Quit()
    {
        quitting = true;
        w.Close();
    }

    void Compact()
    {
        if (closing) return;
        if (orb == null) CreateOrb();
        if (Get<ScrollViewer>("Options").Visibility == Visibility.Visible) Settings(false);
        w.Hide();
        orb.Show();
        UpdateOrb();
    }

    void CreateOrb()
    {
        var work = SystemParameters.WorkArea;
        orb = new Window {
            Width = 56, Height = 56, WindowStyle = WindowStyle.None, AllowsTransparency = true,
            Background = Brushes.Transparent, ShowActivated = false, ShowInTaskbar = false, Topmost = true,
            ResizeMode = ResizeMode.NoResize, Left = work.Right - 84, Top = work.Bottom - 92,
            Title = "Halodive mini", Cursor = Cursors.Hand
        };
        var glyph = new Image { Source = w.Icon, Width = 52, Height = 52, Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false, RenderTransformOrigin = new Point(.5, .5),
            RenderTransform = new RotateTransform(-9) };
        // Keep the foreground app in place when the microphone is clicked.
        orb.SourceInitialized += delegate {
            var source = System.Windows.Interop.HwndSource.FromHwnd(new System.Windows.Interop.WindowInteropHelper(orb).Handle);
            source.AddHook(OrbHook);
        };
        micGlyph = glyph;
        var layer = new Grid();
        layer.Children.Add(glyph);
        layer.Children.Add(compactListeningHalo);
        signal = new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(5),
            BorderBrush = Brushes.White, BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0,0,5,7) };
        layer.Children.Add(signal);
        // A nonzero alpha preserves native click hit-testing in the hollow idle ring.
        rim = new Border { Background = new SolidColorBrush(Color.FromArgb(1,0,0,0)), Child = layer };
        orb.Content = rim;
        AutomationProperties.SetName(rim, "Click to talk. Double-click to open Halodive. Right-click for options.");
        var menu = new ContextMenu();
        var open = new MenuItem { Header = "Open Halodive", FontWeight = FontWeights.SemiBold };
        open.Click += delegate { Show(); };
        menu.Items.Add(open);
        menu.Items.Add(new Separator());
        var live = new MenuItem();
        live.Click += delegate { ToggleLive(menuTarget); };
        menu.Items.Add(live);
        var voice = new MenuItem { Header = "Voice only" };
        voice.Click += delegate { ToggleSession(); };
        menu.Items.Add(voice);
        var permissions = new MenuItem { Header = "Full access", IsCheckable = true,
            ToolTip = "Nearby voices can act. New remote Live view asks before sharing. Esc twice resets access." };
        permissions.Click += delegate {
            Get<RadioButton>(permissions.IsChecked ? "FullAccess" : "Restricted").IsChecked = true;
            Notify(FullAccess ? "Full access · Supported steps can run directly. Esc twice resets access." : "Restricted access", 5);
        };
        menu.Items.Add(permissions);
        var stop = new MenuItem { Header = "Stop   ·   Esc twice" };
        stop.Click += delegate { Stop(); };
        menu.Items.Add(stop);
        menu.Items.Add(new Separator());
        var settings = new MenuItem { Header = "Settings" };
        settings.Click += delegate { Show(); Settings(true); };
        menu.Items.Add(settings);
        var setup = new MenuItem { Header = "Set up local AI" };
        setup.Click += delegate {
            Show();
            Settings(true);
            if (Get<ScrollViewer>("Options").Visibility == Visibility.Visible) OpenModelManager();
        };
        menu.Items.Add(setup);
        var quit = new MenuItem { Header = "Quit" };
        quit.Click += delegate { Quit(); };
        menu.Items.Add(quit);
        rim.ContextMenu = menu;
        menu.Closed += delegate { UpdateOrb(); };
        rim.ContextMenuOpening += delegate
        {
            orbClick.Stop();
            bubble.IsOpen = false;
            permissions.IsChecked = FullAccess;
            permissions.IsEnabled = FullAccess || (!handsFree && !talking && !finishingVoice && process == null);
            var selected = targets.SelectedItem as Target;
            menuTarget = selected != null && selected.Handle != 0 ? selected : Native.Foreground() ?? recentWindow;
            live.Header = !ActionMode ? "Start " + ModeLabel + " session" : liveTarget != null ? "End Live view" : "Start Live view" +
                (menuTarget == null ? "…" : "   ·   " + menuTarget.App);
            live.IsEnabled = liveTarget != null || (!handsFree && !talking && !finishingVoice && process == null);
            voice.Header = handsFree ? "End listening" : "Voice only";
            voice.IsEnabled = handsFree || (!talking && !finishingVoice && process == null);
            stop.IsEnabled = handsFree || talking || finishingVoice || process != null;
            setup.IsEnabled = settings.IsEnabled = !stop.IsEnabled;
        };
        Point start = new Point();
        bool dragged = false;
        orbClick.Interval = TimeSpan.FromMilliseconds(System.Windows.Forms.SystemInformation.DoubleClickTime);
        orbClick.Tick += delegate {
            orbClick.Stop();
            if (!closing && orb.IsVisible && !menu.IsOpen) ToggleMic();
        };
        rim.MouseLeftButtonDown += (s, e) =>
        {
            orbClick.Stop();
            if (e.ClickCount == 2)
            {
                e.Handled = true;
                Show();
                return;
            }
            start = e.GetPosition(orb);
            dragged = false;
            bubble.IsOpen = false;
            rim.CaptureMouse();
        };
        rim.MouseMove += (s, e) =>
        {
            if (!rim.IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed) return;
            var delta = e.GetPosition(orb) - start;
            if (!dragged && delta.Length < 4) return;
            dragged = true;
            orb.Left = Math.Max(SystemParameters.VirtualScreenLeft, Math.Min(
                SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - orb.Width, orb.Left + delta.X));
            orb.Top = Math.Max(SystemParameters.VirtualScreenTop, Math.Min(
                SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - orb.Height, orb.Top + delta.Y));
        };
        rim.MouseLeftButtonUp += delegate
        {
            if (!rim.IsMouseCaptured) return;
            rim.ReleaseMouseCapture();
            if (!dragged) orbClick.Start();
            UpdateOrb();
        };
        orb.Closing += (s,e) => { if (!closing && !quitting) e.Cancel = true; };
        caption = new TextBlock { FontFamily = new FontFamily("Segoe UI"), FontSize = 13, Foreground = Brushes.White,
            TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 300, MaxHeight = 100 };
        bubble = new Popup { PlacementTarget = rim, Placement = PlacementMode.Top, VerticalOffset = -6,
            AllowsTransparency = true, IsHitTestVisible = false, StaysOpen = true,
            Child = new Border { Background = new SolidColorBrush(Color.FromRgb(31,32,36)), Padding = new Thickness(13,9,13,9),
                CornerRadius = new CornerRadius(14), Child = caption } };
        fade.Tick += delegate { fade.Stop(); UpdateOrb(); };
    }

    IntPtr OrbHook(IntPtr hwnd, int msg, IntPtr wp, IntPtr lp, ref bool handled)
    {
        if (msg != 0x0021) return IntPtr.Zero; // WM_MOUSEACTIVATE
        handled = true;
        return new IntPtr(3); // MA_NOACTIVATE
    }

    void Notify(string text, int seconds = 6)
    {
        if (orb == null || !orb.IsVisible || closing) return;
        caption.Text = text;
        bubble.IsOpen = true;
        fade.Stop();
        fade.Interval = TimeSpan.FromSeconds(seconds);
        fade.Start();
    }

    void UpdateOrb()
    {
        if (orb == null || !orb.IsVisible) return;
        if (!fade.IsEnabled && rim.ContextMenu.IsOpen == false && !rim.IsMouseCaptured)
        {
            bool active = handsFree || liveTarget != null;
            if (active)
                caption.Text = (!ActionMode ? ModeLabel + " · " : FullAccess ? "Full access · " : "") + (liveTarget == null ? "Voice on. Click to stop." :
                    "Sharing " + liveTarget.App + " with " + liveVendor + ". Click to stop.");
            bubble.IsOpen = active;
        }
        AutomationProperties.SetName(rim, handsFree || liveTarget != null ? "Stop listening" :
            "Start listening. Right-click to open Halodive.");
        var activeVisibility = liveTarget != null || process != null || finishingVoice || talking || handsFree
            ? Visibility.Visible : Visibility.Collapsed;
        signal.Visibility = activeVisibility;
        signal.Background = liveTarget != null ? Brushes.MediumSpringGreen :
            (process != null || finishingVoice) ? Brushes.DeepSkyBlue :
            (talking || handsFree) ? Brushes.Turquoise : Brushes.WhiteSmoke;
        rim.ToolTip = (FullAccess ? "Full access\n" : "Restricted\n") + (liveTarget != null ? "Live view · " + liveTarget.App + " · " + prefs.Vendor :
            handsFree ? "Hands-free" : "Halodive") + "\n" + Get<TextBlock>("Status").Text +
            (RealtimeEnabled && (!handsFree || stream != null) ? (prefs.Vendor == "ChatGPT" ? "\nChatGPT · speech clips and shared window updates" : "\nPaid realtime · microphone audio and shared window updates") :
                "\n" + Get<TextBlock>("RouteHint").Text) +
            (handsFree ? "\nClick to stop" : prefs.Vendor == "Offline" ? "\nClick for voice only" :
                "\nClick to share the active or selected window with " + prefs.Vendor + " until stopped") +
            " · Double-click to open · Right-click for options";
    }
}
}
