using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Halodive
{
sealed partial class Desktop
{
    const int SettingsTabCount = 5;

    void InitSettingsPanel()
    {
        InitUpdates();
        for (int i = 0; i < SettingsTabCount; i++)
        {
            int selected = i;
            Btn("Tab" + i).Click += delegate { ShowSettingsTab(selected); };
        }
        Get<TextBox>("Model").LostKeyboardFocus += delegate { ResolveModelSpec(); };
        Get<TextBox>("Model").TextChanged += delegate { ExplainPerformance(); };
        endpointGroup.Margin = new Thickness(0, 12, 0, 0);
        endpointGroup.Children.Add(new TextBlock { Text = "API base URL", FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0,0,0,7) });
        AutomationProperties.SetName(endpointInput, "API base URL");
        endpointInput.TextChanged += delegate { Get<PasswordBox>("Secret").Clear(); };
        endpointGroup.Children.Add(endpointInput);
        Get<ContentControl>("EndpointHost").Content = endpointGroup;
        speedNote.SetResourceReference(FrameworkElement.StyleProperty, "FormHelp");
        speedNote.Margin = new Thickness(0);
        Get<ContentControl>("SpeedHost").Content = speedNote;
        Btn("ManageLocal").Click += delegate { OpenModelManager(); };
        Btn("LocalSetup").Click += delegate { OpenModels(true); };
        Btn("ModelSettings").Click += delegate { OpenModels(false); };
        AddDeciderSettings(Get<StackPanel>("DeciderPanel"));

        languagePicker.ItemsSource = LanguageNames;
        voiceOutput.ItemsSource = new[] { "Windows · on this PC", "OpenAI · Coral" };
        AutomationProperties.SetName(languagePicker, "Spoken language");
        AutomationProperties.SetName(voiceOutput, "Reply voice");
        Get<ContentControl>("LanguageHost").Content = languagePicker;
        Get<ContentControl>("VoiceHost").Content = voiceOutput;
        liveNote.SetResourceReference(FrameworkElement.StyleProperty, "FormHelp");
        var liveBox = Get<StackPanel>("StreamingControls");
        liveBox.Children.Add(realtimeChoice);
        fastVoiceChoice.SetBinding(UIElement.IsEnabledProperty,
            new System.Windows.Data.Binding("IsChecked") { Source = realtimeChoice });
        liveBox.Children.Add(fastVoiceChoice);
        liveBox.Children.Add(liveNote);
        StylePrimary(Btn("Save"));
        UpdateNavigation(false);
        ShowSettingsTab(0);
    }

    void OpenModels(bool setup)
    {
        if (Get<ScrollViewer>("Options").Visibility != Visibility.Visible) Settings(true);
        if (Get<ScrollViewer>("Options").Visibility != Visibility.Visible) return;
        ShowSettingsTab(0);
        if (setup) OpenModelManager();
        else providers.Focus();
    }

    void UpdateNavigation(bool open)
    {
        foreach (var name in new[] { "Settings", "NavHome" })
        {
            bool active = (name == "Settings") == open;
            var button = Btn(name);
            if (active) button.SetResourceReference(Control.BackgroundProperty, "Selected");
            else button.Background = Brushes.Transparent;
            button.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }
        Btn("Session").IsEnabled = !open && (liveTarget == null || handsFree);
        Btn("History").IsEnabled = !open && process == null;
        Get<TextBlock>("Keys").Visibility = open ? Visibility.Collapsed : Visibility.Visible;
    }

    void SetSettingsPanel(bool open)
    {
        UpdateNavigation(open);
        if (open) ShowSettingsTab(0);
        else Btn("Talk").Focus();
    }

    void ShowSettingsTab(int index)
    {
        if (index < 0 || index >= SettingsTabCount) return;
        for (int i = 0; i < SettingsTabCount; i++)
        {
            bool active = i == index;
            Get<StackPanel>("Pane" + i).Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            var button = Btn("Tab" + i);
            if (active) button.SetResourceReference(Control.BackgroundProperty, "Input");
            else button.Background = Brushes.Transparent;
            button.SetResourceReference(Control.ForegroundProperty, active ? "Ink" : "Muted");
            button.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
            AutomationProperties.SetItemStatus(button, active ? "Selected" : "");
        }
        Get<ScrollViewer>("SettingsBody").ScrollToTop();
    }

    void AddNote(Panel panel, string text, string subject)
    {
        var note = new TextBlock { Text = text, Margin = new Thickness(0,6,0,0) };
        note.SetResourceReference(FrameworkElement.StyleProperty, "FormHelp");
        AutomationProperties.SetName(note, subject);
        panel.Children.Add(note);
    }

    void StylePrimary(Button button)
    {
        button.SetResourceReference(FrameworkElement.StyleProperty, "SettingsPrimary");
        button.SetResourceReference(Control.BackgroundProperty, "Ink");
        button.SetResourceReference(Control.ForegroundProperty, "Page");
        button.Padding = new Thickness(16, 7, 16, 7);
        button.FontWeight = FontWeights.SemiBold;
        button.Cursor = System.Windows.Input.Cursors.Hand;
        button.MinHeight = 36;
    }
}
}
