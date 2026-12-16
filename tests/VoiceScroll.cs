using System;
using System.Linq;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Controls;
using System.Speech.Synthesis;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Threading;
using System.Windows.Media;
using System.Text;
class VoiceScroll
{
    [DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr handle, int msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")]
    static extern bool SetProcessDpiAwarenessContext(IntPtr c);
    static Assembly assembly = Assembly.LoadFrom(Path.GetFullPath("Halodive.exe"));
    static Window w;
    static object d;
    static Type dt = assembly.GetType("Halodive.Desktop");
    static BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    static object Call(string n, params object[] a)
    {
        return dt.GetMethod(n, flags).Invoke(d, a);
    }
    static object Field(string n)
    {
        return dt.GetField(n, flags).GetValue(d);
    }
    static void Note(string s)
    {
        Console.WriteLine(s);
    }
    static string Log()
    {
        return String.Join(
            " / ",
            ((StackPanel)w.FindName("Log"))
                .Children.OfType<TextBlock>()
                .Select(t => String.Concat(t.Inlines.OfType<System.Windows.Documents.Run>().Select(r => r.Text))));
    }
    static async Task Voice(string words)
    {
        using (var stream = new MemoryStream()) using (var s = new SpeechSynthesizer())
        {
            s.SetOutputToAudioStream(stream, new System.Speech.AudioFormat.SpeechAudioFormatInfo(
                                                 16000, System.Speech.AudioFormat.AudioBitsPerSample.Sixteen,
                                                 System.Speech.AudioFormat.AudioChannel.Mono));
            s.Speak(words);
            s.SetOutputToNull();
            stream.Position = 0;
            // Simulate holding the microphone button. Don't release until after
            // verifying the first visible line changed.
            Call("StartVoice", false, stream);
            if (words == "Stop listening")
            {
                dt.GetField("listenUntil", flags).SetValue(d, long.MaxValue);
                dt.GetField("handsFree", flags).SetValue(d, true);
            }
            for (int i = 0; i < 120 && ((bool)Field("talking") || (bool)Field("finishingVoice")); i++)
                await Task.Delay(100);
            var txt = ((TextBox)w.FindName("Prompt")).Text;
            if (words == "Stop listening")
            {
                if ((bool)Field("handsFree") || Field("process") != null)
                    throw new Exception("Hands-free stop was not recognized");
                Note("Hands-free stopped");
                return;
            }
            Note("Dictated " + txt);
            if (!txt.TrimEnd((char)46).Equals(words, StringComparison.OrdinalIgnoreCase))
                throw new Exception("Speech recognition failed " + Log());
        }
    }
    static async Task Run(string expect)
    {

        for (int i = 0; i < 100 && Field("process") != null; i++)
            await Task.Delay(100);
        string result = Log();
        Note(result);
        if (Field("process") != null || !result.Contains(expect))
            throw new Exception("Missing " + expect);
    }
    [STAThread]
    static void Main(string[] args)
    {

        SetProcessDpiAwarenessContext(new IntPtr(-4));
        var app = new Application();
        using (var stream = assembly.GetManifestResourceStream("shell")) w = (Window)XamlReader.Load(stream);
        var root = assembly.GetType("Halodive.Native")
                       .GetMethod("Unpack", BindingFlags.Static | BindingFlags.NonPublic)
                       .Invoke(null, null);
        d = Activator.CreateInstance(dt, flags, null, new object[] { w, root }, null);
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Left = -28000;
        w.Top = -28000;
        w.ShowInTaskbar = false;
        w.ShowActivated = false;
        w.Loaded += async (s, e) =>
        {
            try
            {
                await Task.Delay(300);
                var p = Process.GetCurrentProcess();
                var pref = Field("prefs");

                pref.GetType().GetField("Vendor").SetValue(pref, "Offline");
                pref.GetType().GetField("Speech").SetValue(pref, false);
                dt.GetField("apiKey", flags).SetValue(d, "");
                if (args.Contains("--chrome"))
                {
                    await Voice("Open Chrome");
                    await Run("Launched");
                    for (int i = 0; i < 100; i++)
                    {
                        if (Process.GetProcessesByName("chrome").Any(z => z.MainWindowHandle != IntPtr.Zero &&
                                                                          z.Responding))
                        {
                            Note("PASS Chrome has a responsive window");
                            return;
                        }
                        await Task.Delay(120);
                    }
                    throw new Exception("No visible Chrome window");
                }
                IntPtr edit = IntPtr.Zero, form = IntPtr.Zero;
                var thread = new System.Threading.Thread(
                    () =>
                    {
                        var window = new System.Windows.Forms.Form {
                            Text = "Sample",      StartPosition = System.Windows.Forms.FormStartPosition.Manual,
                            Left = -20000,        Top = -20000,
                            Width = 540,          Height = 280,
                            ShowInTaskbar = false
                        };
                        var label = new System.Windows.Forms.Label {
                            Text = "Color name", Left = 30,   Top = 25,
                            Width = 380,         Height = 45, Font = new System.Drawing.Font("Arial", 20)
                        };
                        var input = new System.Windows.Forms.TextBox {
                            Left = 2,
                            Top = 2,
                            Width = 500,
                            Height = 220,
                            Multiline = true,
                            ScrollBars = System.Windows.Forms.ScrollBars.Vertical,
                            Lines = Enumerable.Range(1, 100).Select(n => "Sample line " + n).ToArray()
                        };
                        window.Controls.Add(label);
                        window.Controls.Add(input);
                        window.Shown += delegate
                        {
                            form = window.Handle;
                            edit = input.Handle;
                            input.Focus();
                        };
                        System.Windows.Forms.Application.Run(window);
                    });
                thread.SetApartmentState(System.Threading.ApartmentState.STA);
                thread.IsBackground = true;
                thread.Start();
                await Task.Delay(500);
                if (edit == IntPtr.Zero)
                    throw new Exception("No fixture");

                var targetType = assembly.GetType("Halodive.Target");
                var t = Activator.CreateInstance(targetType, true);
                targetType.GetField("Handle").SetValue(t, form.ToInt64());
                targetType.GetField("Started").SetValue(t, p.StartTime.ToFileTimeUtc());
                targetType.GetField("Pid").SetValue(t, p.Id);
                targetType.GetField("App").SetValue(t, "Verify");
                targetType.GetField("Title").SetValue(t, "Halodive blank test control");
                var cb = (ComboBox)w.FindName("Target");
                cb.ItemsSource = new object[] { t };
                cb.SelectedIndex = 0;

                var before = SendMessage(edit, 0xce, IntPtr.Zero, IntPtr.Zero).ToInt32();
                Note("Before " + before);
                await Voice("scroll down");
                await Run("Scroll down 360");
                await Task.Delay(500);
                var after = SendMessage(edit, 0xce, IntPtr.Zero, IntPtr.Zero).ToInt32();
                Note("While held " + after);
                if (after <= before)
                    throw new Exception("Scroll did not move");
                Call("EndVoice");
                await Task.Delay(700);
                var released = SendMessage(edit, 0xce, IntPtr.Zero, IntPtr.Zero).ToInt32();
                Note("After release " + released);
                if (released != after || Field("process") != null || (bool)Field("finishingVoice"))
                    throw new Exception("Second dispatch on release");
                await Voice("Stop listening");
                Note("PASS");
            }
            catch (Exception ex)
            {
                Note(ex.ToString());
                Environment.ExitCode = 1;
            }
            finally
            {
                w.Close();
            }
        };
        app.Run(w);
    }
}
