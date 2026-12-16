using System;
using System.IO;
using System.Linq;
using System.Speech.Recognition;
using System.Speech.Synthesis;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Halodive
{
sealed partial class Desktop
{
    Grid voiceLab;
    SpeechRecognitionEngine labSpeech;
    DispatcherTimer labTimeout;
    UIElement[] labSiblings;
    bool[] labEnabled;
    static readonly string[] LabPhrases = { "scroll down", "scroll up", "open details", "close details", "stop listening" };

    static SpeechRecognitionEngine LabRecognizer()
    {
        var english = SpeechRecognitionEngine.InstalledRecognizers()
            .FirstOrDefault(r => r.Culture.TwoLetterISOLanguageName == "en");
        if (english == null) throw new InvalidOperationException("Windows English speech recognition is not installed.");
        var engine = new SpeechRecognitionEngine(english);
        try
        {
            var grammar = new GrammarBuilder { Culture = english.Culture };
            grammar.Append(new Choices(LabPhrases));
            engine.LoadGrammar(new Grammar(grammar));
            return engine;
        }
        catch { engine.Dispose(); throw; }
    }

    internal static void VerifyVoiceLab()
    {
        using (var wave = new MemoryStream())
        using (var synth = new SpeechSynthesizer())
        using (var engine = LabRecognizer())
        {
            synth.SetOutputToWaveStream(wave);
            synth.Speak("open details");
            wave.Position = 0;
            engine.SetInputToWaveStream(wave);
            var result = engine.Recognize(TimeSpan.FromSeconds(6));
            if (result == null || result.Text != "open details" || result.Confidence < 0.60 ||
                LabPhrases.Contains("open browser"))
                throw new InvalidOperationException("Voice Lab synthetic speech check failed.");
        }
    }

    void StartVoiceLab()
    {
        if (closing || voiceLab != null || talking || finishingVoice || process != null || handsFree) return;
        var root = (Grid)w.Content;
        var pane = new Grid { Background = w.Background, Focusable = true };
        var view = new StackPanel { Margin = new Thickness(24) };
        var exit = new Button { Content = "Stop listening", HorizontalAlignment = HorizontalAlignment.Left };
        view.Children.Add(new TextBlock { Text = "Voice Lab", FontSize = 26, FontWeight = FontWeights.SemiBold });
        view.Children.Add(new TextBlock { Text = "Listening locally. Only this test area changes. Say stop listening or press Esc to exit.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 18) });
        var page = new TextBlock { Text = "Demo page 1 of 10", FontSize = 18, Margin = new Thickness(0,0,0,18) };
        view.Children.Add(page);
        var row = new Grid { Height = 48 };
        var button = new Button { Content = "Open details", HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center };
        var cursor = new TextBlock { Text = "\u25B6", FontSize = 23, IsHitTestVisible = false,
            Visibility = Visibility.Hidden, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.DarkBlue };
        var offset = new TranslateTransform();
        cursor.RenderTransform = offset;
        row.Children.Add(button);
        row.Children.Add(cursor);
        view.Children.Add(row);
        var details = new TextBlock { Text = "Details opened inside the test area.", Visibility = Visibility.Collapsed,
            Margin = new Thickness(0, 12, 0, 18), TextWrapping = TextWrapping.Wrap };
        view.Children.Add(details);
        view.Children.Add(new TextBlock { Text = "Try: scroll down, scroll up, open details, close details.",
            Margin = new Thickness(0, 12, 0, 18), TextWrapping = TextWrapping.Wrap });
        view.Children.Add(exit);
        pane.Children.Add(view);
        var currentPage = 1;
        bool moving = false;
        int animationRevision = 0;
        Action openDetails = () =>
        {
            if (moving || voiceLab != pane) return;
            moving = true;
            int revision = ++animationRevision;
            cursor.Visibility = Visibility.Visible;
            double edge = -button.ActualWidth / 2 - 12;
            var move = new DoubleAnimation(edge - 100, edge, new Duration(TimeSpan.FromMilliseconds(160)));
            move.Completed += (s, e) =>
            {
                if (voiceLab != pane || revision != animationRevision) return;
                details.Visibility = Visibility.Visible;
                moving = false;
            };
            offset.BeginAnimation(TranslateTransform.XProperty, move);
        };
        button.Click += (s, e) => openDetails();
        exit.Click += (s, e) => EndVoiceLab();
        pane.PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) { e.Handled = true; EndVoiceLab(); } };
        try
        {
            labSpeech = LabRecognizer();
            var engine = labSpeech;
            engine.SetInputToDefaultAudioDevice();
            engine.SpeechRecognized += (s, e) =>
            {
                if (e.Result.Confidence < 0.60) return;
                var words = e.Result.Text;
                w.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (labSpeech != engine || voiceLab != pane) return;
                    switch (words)
                    {
                        case "open details": openDetails(); break;
                        case "close details":
                            animationRevision++;
                            offset.BeginAnimation(TranslateTransform.XProperty, null);
                            moving = false;
                            cursor.Visibility = Visibility.Hidden;
                            details.Visibility = Visibility.Collapsed;
                            break;
                        case "scroll down": currentPage = Math.Min(10, currentPage + 1); break;
                        case "scroll up": currentPage = Math.Max(1, currentPage - 1); break;
                        case "stop listening": EndVoiceLab(); return;
                    }
                    page.Text = "Demo page " + currentPage + " of 10";
                }));
            };
            Stop();
            poll.Stop();
            voiceLab = pane;
            labSiblings = root.Children.OfType<UIElement>().ToArray();
            labEnabled = labSiblings.Select(el => el.IsEnabled).ToArray();
            foreach (var el in labSiblings) el.IsEnabled = false;
            Grid.SetRowSpan(pane, root.RowDefinitions.Count);
            Panel.SetZIndex(pane, 50);
            root.Children.Add(pane);
            pane.Focus();
            labTimeout = new DispatcherTimer { Interval = TimeSpan.FromMinutes(2) };
            labTimeout.Tick += (s, e) => EndVoiceLab();
            labTimeout.Start();
            engine.RecognizeAsync(RecognizeMode.Multiple);
        }
        catch (Exception ex)
        {
            EndVoiceLab();
            Status("Voice Lab could not start: " + ex.Message);
        }
    }

    void EndVoiceLab()
    {
        if (labTimeout != null) labTimeout.Stop();
        labTimeout = null;
        var engine = labSpeech;
        labSpeech = null;
        var pane = voiceLab;
        voiceLab = null;
        if (engine != null)
        {
            try { engine.RecognizeAsyncCancel(); } catch (InvalidOperationException) { }
            engine.Dispose();
        }
        if (pane == null) return;
        ((Grid)w.Content).Children.Remove(pane);
        for (int i = 0; i < labSiblings.Length; i++) labSiblings[i].IsEnabled = labEnabled[i];
        if (!closing)
        {
            poll.Start();
            Btn("StartVoiceLab").Focus();
        }
    }
}
}
