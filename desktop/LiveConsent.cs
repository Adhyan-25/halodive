using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace Halodive
{
sealed partial class Desktop
{
    bool liveConsentPending;

    static Brush ConsentBrush(string color)
    {
        return (Brush)new BrushConverter().ConvertFromString(color);
    }

    static TextBlock ConsentText(string text, double size, Brush color, Thickness margin)
    {
        return new TextBlock { Text = text, FontSize = size, Foreground = color,
            TextWrapping = TextWrapping.Wrap, LineHeight = size + 5, Margin = margin };
    }

    static UIElement ConsentRow(string glyph, string text, Brush color)
    {
        var formatted = new FormattedText(glyph, System.Globalization.CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight, new Typeface("Segoe MDL2 Assets"), 14, color, 1.0);
        var art = new GeometryDrawing(color, null, formatted.BuildGeometry(new Point()));
        var icon = new Image { Source = new DrawingImage(art), Width = 15, Height = 15,
            Stretch = Stretch.Uniform, Margin = new Thickness(0, 1, 9, 0),
            IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Top };
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 7) };
        DockPanel.SetDock(icon, Dock.Left);
        row.Children.Add(icon);
        row.Children.Add(ConsentText(text, 13, color, new Thickness(0)));
        return row;
    }

    static Button ConsentButton(string text, Brush background, Brush foreground)
    {
        var frame = new FrameworkElementFactory(typeof(Border));
        frame.Name = "ButtonFrame";
        frame.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        frame.SetValue(Border.CornerRadiusProperty, new CornerRadius(9));
        frame.SetValue(Border.BorderThicknessProperty, new Thickness(2));
        frame.SetValue(Border.BorderBrushProperty, Brushes.Transparent);
        frame.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
        var label = new FrameworkElementFactory(typeof(ContentPresenter));
        label.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        label.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        frame.AppendChild(label);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = frame };
        var focus = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
        focus.Setters.Add(new Setter(Border.BorderBrushProperty, ConsentBrush("#1B6AA5"), "ButtonFrame"));
        template.Triggers.Add(focus);
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(UIElement.OpacityProperty, .84, "ButtonFrame"));
        template.Triggers.Add(hover);
        return new Button { Content = text, FontSize = 13, FontWeight = FontWeights.SemiBold,
            Background = background, Foreground = foreground, Template = template,
            MinHeight = 42, MinWidth = 82, Padding = new Thickness(13, 6, 13, 6) };
    }

    // Construction is separate from showing so layout and consent copy can be tested off-screen.
    internal static Window CreateLiveConsent(string recipient, bool realtime, bool remote, bool localFallback, bool fullAccess, string windowDetails)
    {
        var ink = ConsentBrush("#222429");
        var secondary = ConsentBrush("#444952");
        var pale = ConsentBrush("#F7F7F8");
        var area = SystemParameters.WorkArea;
        var dialog = new Window { Title = "Share this window?", Width = Math.Min(410, Math.Max(300, area.Width - 32)),
            MaxHeight = Math.Max(280, area.Height - 32), SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, WindowStyle = WindowStyle.None, AllowsTransparency = true,
            Background = Brushes.Transparent, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterScreen,
            FontFamily = new FontFamily("Segoe UI"), UseLayoutRounding = true };

        var dock = new DockPanel();
        var controls = new StackPanel { Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var cancel = ConsentButton("Cancel", ConsentBrush("#E7E8EB"), ink);
        cancel.IsCancel = true;
        cancel.IsDefault = true;
        var allow = ConsentButton("Start sharing", ConsentBrush("#A44216"), Brushes.White);
        allow.Margin = new Thickness(8, 0, 0, 0);

        allow.Click += delegate { dialog.DialogResult = true; };
        controls.Children.Add(cancel);
        controls.Children.Add(allow);
        DockPanel.SetDock(controls, Dock.Bottom);
        dock.Children.Add(controls);

        var copy = new StackPanel();

        var title = ConsentText("Share this window?", 22, ink, new Thickness(0, 0, 0, 12));
        title.FontWeight = FontWeights.SemiBold;
        copy.Children.Add(title);
        var facts = new StackPanel();
        facts.Children.Add(ConsentText("Selected window", 13, ink, new Thickness(0, 0, 0, 3)));
        var route = ConsentText("Recipient: " + recipient, 13, ink, new Thickness(0));
        route.FontWeight = FontWeights.SemiBold;
        facts.Children.Add(route);
        if (!String.IsNullOrWhiteSpace(windowDetails))
            facts.Children.Add(new Expander { Header = "Window details", IsExpanded = false,
                Foreground = secondary, FontSize = 12, Margin = new Thickness(0, 7, 0, 0),
                Content = ConsentText(windowDetails, 12, secondary, new Thickness(14, 3, 0, 0)) });
        copy.Children.Add(new Border { Background = ConsentBrush("#EDEEF0"), CornerRadius = new CornerRadius(9),
            Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 10), Child = facts });
        copy.Children.Add(ConsentRow(realtime ? "\uE720" : "\uE7F4", realtime
            ? "Live microphone audio, including nearby voices, and updated screenshots."
            : "Screenshots, partial and final transcripts, and recent exchanges.", ink));
        copy.Children.Add(ConsentRow("\uE72E", "Visible private information may be shared.", secondary));
        if (realtime || remote)
            copy.Children.Add(ConsentRow("\uE8C7", realtime
                ? (recipient == "ChatGPT" ? "GPT-6.3 Astra receives speech clips and window images using your ChatGPT plan." : "Paid realtime. Charges apply until you stop.")
                : "Cloud usage may cost money.", secondary));
        copy.Children.Add(ConsentRow("\uE7FC", fullAccess
            ? "Follows spoken app launches. Full Access allows supported actions without prompts."
            : "Follows spoken app launches. Routine actions can run automatically; other typing and clicks still ask.", secondary));
        copy.Children.Add(ConsentRow("\uE71A", "Sharing lasts until stopped. Press Esc twice to stop.", ink));
        string extra = realtime ? "" : "Halodive checks the shared window continuously. Idle images stay on this PC. " +
            "Halodive may request two preliminary plans while you speak. ";
        if (!realtime && localFallback)
            extra += "Local Qwen may plan if the cloud is slow or unavailable. ";
        if (!fullAccess)
            extra += "Routine actions include navigation, typing in Notepad, and opening spoken browser addresses. ";
        extra += "The green dot means sharing is on.";
        copy.Children.Add(new Expander { Header = "How this works", IsExpanded = false,
            Foreground = secondary, FontSize = 12, Margin = new Thickness(0, 3, 0, 0),
            Content = ConsentText(extra, 12, secondary, new Thickness(14, 4, 0, 0)) });
        dock.Children.Add(new ScrollViewer { Content = copy, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false });
        dialog.Content = new Border { Background = pale, BorderBrush = ConsentBrush("#D8DADE"),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(15), Padding = new Thickness(18), Child = dock };
        dialog.Loaded += delegate { cancel.Focus(); Keyboard.Focus(cancel); };
        return dialog;
    }

    internal static string ConsentWindowLabel(string app, string title)
    {
        string value = (title ?? "").Trim();
        if (value.Length == 0)
            return (app ?? "").Trim();
        int divider = value.IndexOf('\u00B7');
        if (divider < 0)
            return value;
        string process = value.Substring(0, divider).Trim();
        string window = value.Substring(divider + 1).Trim();
        return String.Equals(process, app, StringComparison.OrdinalIgnoreCase) &&
            String.Equals(process, window, StringComparison.OrdinalIgnoreCase) ? window : value;
    }

    bool ConfirmLiveConsent(string recipient, bool realtime, bool remote, bool localFallback, bool fullAccess, string windowDetails)
    {
        var dialog = CreateLiveConsent(recipient, realtime, remote, localFallback, fullAccess, windowDetails);
        var owner = Owner;
        if (owner != null && owner.IsVisible)
            dialog.Owner = owner;
        ThreadMessageEventHandler blockTalk = delegate(ref MSG message, ref bool handled)
        {
            // Modal consent must not start the global push-to-talk action behind it.
            if (message.message == 0x0312 && message.wParam.ToInt64() == 21)
                handled = true;
        };
        liveConsentPending = true;
        ComponentDispatcher.ThreadFilterMessage += blockTalk;
        try { return dialog.ShowDialog() == true; }
        finally
        {
            ComponentDispatcher.ThreadFilterMessage -= blockTalk;
            liveConsentPending = false;
        }
    }
}
}
