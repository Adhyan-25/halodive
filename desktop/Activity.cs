using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Halodive
{
sealed partial class Desktop
{
    static readonly string[] shortcuts = { "Ctrl + Space", "Ctrl + F8", "Ctrl + F9" };
    static readonly int[] talkKeys = { 32, 119, 120 };
    int ShortcutIndex { get { return Math.Max(0, Array.IndexOf(shortcuts, prefs.Shortcut)); } }
    int TalkKey { get { return talkKeys[ShortcutIndex]; } }
    long startedTask;

    void RegisterTalk()
    {
        Native.UnregisterHotKey(handle, 21);
        Get<TextBlock>("Keys").Text = Native.RegisterHotKey(handle, 21, 0x4002, TalkKey)
            ? "Hold " + shortcuts[ShortcutIndex] + " to talk" : "Shortcut busy · Click the microphone";
    }

    readonly List<string[]> activity = new List<string[]>();
    string ActivityFile { get { return Path.Combine(Native.Data, "recent.bin"); } }

    void ReadActivity()
    {
        if (!prefs.RememberTasks || !File.Exists(ActivityFile)) return;
        try
        {
            var bytes = ProtectedData.Unprotect(File.ReadAllBytes(ActivityFile), null, DataProtectionScope.CurrentUser);
            activity.AddRange(json.Deserialize<string[][]>(Encoding.UTF8.GetString(bytes))
                .Where(a => a != null && a.Length == 3).Take(60));
        }
        catch (Exception) { Status("Saved history unavailable"); }
    }

    void SaveActivity()
    {
        try
        {
            if (prefs.RememberTasks && activity.Count > 0)
            {
                var bytes = Encoding.UTF8.GetBytes(json.Serialize(activity));
                File.WriteAllBytes(ActivityFile, ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser));
            }
            else if (File.Exists(ActivityFile)) File.Delete(ActivityFile);
        }
        catch (Exception) { Status("Could not update saved history"); }
    }

    void OpenHistory()
    {
        var ink = (Brush)w.Resources["Ink"];
        var secondary = (Brush)w.Resources["Muted"];
        var sunken = (Brush)w.Resources["Stripe"];
        var page = new Window { Owner = w, Title = "Halodive", Width = 660, Height = Math.Min(540, SystemParameters.WorkArea.Height - 24),
            MinWidth = 510, MinHeight = 380, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = (Brush)w.Resources["Page"], Foreground = ink, FontFamily = w.FontFamily, FontSize = 13, Resources = w.Resources };
        var panel = new DockPanel { Margin = new Thickness(24) };
        var title = new TextBlock { Text = "History", FontSize = 24, FontWeight = FontWeights.SemiBold,
            Foreground = ink, Margin = new Thickness(0, 0, 0, 3) };
        DockPanel.SetDock(title, Dock.Top); panel.Children.Add(title);
        var subtitle = new TextBlock { Text = "Search recent requests and answers.",
            FontSize = 13, Foreground = secondary, Margin = new Thickness(0, 0, 0, 13) };
        DockPanel.SetDock(subtitle, Dock.Top); panel.Children.Add(subtitle);
        if (activity.Count == 0)
        {
            subtitle.Text = "Your recent tasks will appear here.";
            var closeEmpty = new Button { Content = "Close", IsCancel = true, MinWidth = 78,
                HorizontalAlignment = HorizontalAlignment.Right };
            panel.Children.Add(closeEmpty);
            page.MinWidth = page.Width = 400;
            page.MinHeight = page.Height = 202;
            page.ResizeMode = ResizeMode.NoResize;
            page.Content = panel;
            page.ShowDialog();
            return;
        }
        var search = new TextBox { Padding = new Thickness(10, 6, 10, 6), ToolTip = "Search requests and answers",
            MinHeight = 38 };
        System.Windows.Automation.AutomationProperties.SetName(search, "Search requests and answers");
        DockPanel.SetDock(search, Dock.Top); panel.Children.Add(search);
        var list = new ListBox { Width = 206, Margin = new Thickness(0, 12, 12, 0), BorderThickness = new Thickness(0),
            Background = Brushes.Transparent, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        var detail = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(13),
            Background = sunken, Foreground = ink, BorderThickness = new Thickness(0), FontSize = 13 };
        var detailFrame = new Border { Background = sunken, CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 12, 0, 0), Child = detail };
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(218) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(list, 0); Grid.SetColumn(detailFrame, 1); body.Children.Add(list); body.Children.Add(detailFrame);
        panel.Children.Add(body);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 13, 0, 0) };
        var copy = new Button { Content = "Copy", Margin = new Thickness(8, 0, 0, 0), MinWidth = 74 };
        var close = new Button { Content = "Close", IsCancel = true, Margin = new Thickness(8, 0, 0, 0), MinWidth = 74 };
        actions.Children.Add(close); actions.Children.Add(copy);
        DockPanel.SetDock(actions, Dock.Bottom);
        panel.Children.Insert(3, actions);
        list.SelectionChanged += delegate
        {
            var row = list.SelectedItem as ListBoxItem;
            var value = row == null ? null : (string[])row.Tag;
            copy.IsEnabled = value != null;
            copy.Content = "Copy";
            detail.Text = value == null ? "Select a request to read its details." : value[1] + "\n\n" + value[2];
        };
        Action filter = delegate
        {
            list.Items.Clear();
            foreach (var item in activity)
                if ((item[1] + " " + item[2]).IndexOf(search.Text, StringComparison.OrdinalIgnoreCase) >= 0)
                    list.Items.Add(new ListBoxItem { Tag = item, Padding = new Thickness(9, 8, 7, 8), Margin = new Thickness(0, 0, 0, 3),
                        Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                        Content = new StackPanel { Children = {
                            new TextBlock { Text = item[1], TextWrapping = TextWrapping.Wrap, MaxHeight = 38, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = ink },
                            new TextBlock { Text = item[0], FontSize = 10, Foreground = secondary, Margin = new Thickness(0, 4, 0, 0) }
                        }} });
            list.SelectedIndex = list.Items.Count > 0 ? 0 : -1;
            copy.IsEnabled = list.SelectedIndex >= 0;
            if (list.SelectedIndex < 0) detail.Text = "No matching tasks.";
        };
        search.TextChanged += delegate { filter(); };
        copy.Click += delegate
        {
            try { Clipboard.SetText(detail.Text); copy.Content = "Copied"; }
            catch (Exception) { copy.Content = "Try again"; }
        };
        filter();
        page.Content = panel;
        page.Loaded += delegate { search.Focus(); };
        page.ShowDialog();
    }
}
}
