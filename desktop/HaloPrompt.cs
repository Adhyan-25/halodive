using System;
using System.IO;
using System.Linq;
using System.Speech.Recognition;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Threading;

namespace Halodive
{
sealed partial class Desktop
{
    // This process never starts Live view, a planner or the desktop command loop.
    internal static int HaloPrompt(Stream replay = null)
    {
        Window dialog;
        using (var xaml = Native.Resource("haloPrompt")) dialog = (Window)XamlReader.Load(xaml);
        var status = (TextBlock)dialog.FindName("Status");
        var level = (ProgressBar)dialog.FindName("Level");
        var dictate = (Button)dialog.FindName("Dictate");
        var controls = (Button)dialog.FindName("Controls");
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        var prefs = new Preferences();
        var file = Path.Combine(Native.Data, "settings.json");
        if (File.Exists(file))
        {
            try { prefs = new JavaScriptSerializer().Deserialize<Preferences>(File.ReadAllText(file)) ?? prefs; }
            catch (Exception) { status.Text = "Using the Windows default microphone. Check your Halodive settings."; }
        }
        Microphone.Language = LanguageCodes.Contains(prefs.Language) && Microphone.Multilingual ? prefs.Language : "en";
        var recognizer = Microphone.Installed ? null : SpeechRecognitionEngine.InstalledRecognizers()
            .FirstOrDefault(r => r.Culture.TwoLetterISOLanguageName == "en");
        if (!Microphone.Installed && recognizer == null)
        {
            status.Text = "Set up local Whisper in Halodive to dictate into HALO. Windows controls are still available.";
            dictate.IsEnabled = false;
        }

        int result = 0;
        Microphone input = null;
        Action release = () => {
            timer.Stop();
            if (input != null) input.Dispose();
            input = null;
            level.Visibility = Visibility.Collapsed;
        };
        dialog.Closed += delegate { release(); };
        controls.Click += delegate { result = 2; dialog.Close(); };
        timer.Tick += delegate {
            level.Value = input.Level();
            if (input.NeedsRotation) dictate.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };
        dictate.Click += async delegate {
            try
            {
                if (input == null)
                {
                    input = replay == null ? new Microphone(prefs.Input) : new Microphone(replay);
                    controls.IsEnabled = false;
                    status.Text = "Listening on this PC. Choose Done when you finish, or press Esc to discard.";
                    dictate.Content = "Done";
                    level.Visibility = Visibility.Visible;
                    timer.Start();
                    return;
                }
                dictate.IsEnabled = false;
                status.Text = "Transcribing on this PC…";
                using (var clip = input.Finish())
                {
                    release();
                    string text = await Task.Run(() => {
                        if (recognizer == null) return Microphone.Decode(clip);
                        using (var speech = new SpeechRecognitionEngine(recognizer))
                        {
                            speech.LoadGrammar(new DictationGrammar());
                            speech.SetInputToWaveStream(clip);
                            var match = speech.Recognize();
                            return match == null ? "" : match.Text;
                        }
                    });
                    if (!dialog.IsVisible) return;
                    if (String.IsNullOrWhiteSpace(text)) throw new InvalidOperationException();
                    var bytes = Encoding.UTF8.GetBytes(text);
                    using (var output = Console.OpenStandardOutput()) output.Write(bytes, 0, bytes.Length);
                    dialog.Close();
                }
            }
            catch (Exception)
            {
                release();
                status.Text = "Could not transcribe. Check your microphone and local Whisper in Halodive, then try again.";
                dictate.Content = "Dictate a prompt";
                controls.IsEnabled = dictate.IsEnabled = true;
            }
        };
        dialog.ShowDialog();
        return result;
    }
}
}
