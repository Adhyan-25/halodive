// Run against the packaged desktop. Replay never opens a microphone.
using System;
using System.IO;
using System.Reflection;
using System.Speech.AudioFormat;
using System.Speech.Synthesis;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

class HaloPromptCheck
{
    [STAThread]
    static int Main(string[] args)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var prompt = Assembly.LoadFile(Path.GetFullPath(args[0])).GetType("Halodive.Desktop")
            .GetMethod("HaloPrompt", BindingFlags.Static | BindingFlags.NonPublic);
        var audio = new MemoryStream();
        using (var voice = new SpeechSynthesizer())
        {
            voice.SetOutputToAudioStream(audio, new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
            voice.Speak("Tell me about the solar system.");
        }
        var tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        int step = 0;
        tick.Tick += delegate {
            var dialog = app.Windows[0];
            dialog.Left = -25000;
            var button = (Button)dialog.FindName(step == 0 ? "Controls" : "Dictate");
            if (!button.IsEnabled) throw new Exception("Test needs local speech recognition.");
            if (step == 2 || step == 0) tick.Stop();
            step++;
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            tick.Interval = TimeSpan.FromMilliseconds(audio.Length / 32 + 350);
        };
        tick.Start();
        if ((int)prompt.Invoke(null, new object[] { audio }) != 2) return 1;
        audio.Position = 0;
        tick.Start();
        return (int)prompt.Invoke(null, new object[] { audio });
    }
}
