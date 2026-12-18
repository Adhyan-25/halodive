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
using System.Windows.Automation;
partial class VoiceScroll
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
    static Stopwatch elapsed;
    static int speechEnd;
    static IntPtr watch;
    static bool cancelNext;
    static void IsolateChrome(bool slowLaunch)
    {
        var engine = Path.Combine(fixture,"dive.py");
        File.WriteAllText(engine,File.ReadAllText(engine).Replace(
            "            if address:\n                window.deliver",
            "            if address or chrome_enter:\n                assert req['pid'] == int(Path('test.pid').read_text())\n            if address:\n                window.deliver"));

        var path = Path.Combine(fixture, "launcher.py");
        string src = File.ReadAllText(path);
        const string args = "[str(path)] +";
        if (!src.Contains(args)) throw new Exception("Missing launch hook");
        // Ensure real overlap even on warm starts. Delay only the disposable
        // worker's launch notification; Chrome is already starting normally.
        string delay = slowLaunch ? "import time; time.sleep(2.3)\n            " : "";
        File.WriteAllText(path, src.Replace(args,
            "[str(path), '--user-data-dir=' + str(Path.cwd() / 'test-profile'), '--force-renderer-accessibility', '--no-first-run', '--no-default-browser-check', 'about:blank'] +")
            .Replace("code = process.wait(timeout=0.06)", "Path('test.pid').write_text(str(process.pid))\n            " + delay + "code = process.wait(timeout=0.06)"));
    }
    [DllImport("user32.dll", CharSet=CharSet.Unicode)]
    static extern IntPtr FindWindowEx(IntPtr root, IntPtr prev, string cls, string name);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)]
    static extern int GetWindowText(IntPtr h, StringBuilder text, int n);
    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr h, out int id);
    [DllImport("user32.dll")]
    static extern IntPtr GetDlgItem(IntPtr dialog, int id);
    [DllImport("user32.dll")]
    static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr wp, IntPtr lp);
    static DispatcherTimer RejectPrompts()
    {
        int own = Process.GetCurrentProcess().Id;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(75) };
        timer.Tick += delegate {
            IntPtr dlg = IntPtr.Zero;
            while ((dlg = FindWindowEx(IntPtr.Zero, dlg, "#32770", null)) != IntPtr.Zero)
            {
                int pid;
                GetWindowThreadProcessId(dlg, out pid);
                if (pid != own) continue;
                Note("Unexpected confirmation");
                PostMessage(GetDlgItem(dlg, 7), 0xF5, IntPtr.Zero, IntPtr.Zero);
            }
        };
        return timer;
    }
    static async Task CalculatorSequence()
    {
        if (new[] { "CalculatorApp", "Calculator", "ApplicationFrameHost" }.SelectMany(Process.GetProcessesByName)
                .Any(p => p.MainWindowHandle != IntPtr.Zero && p.MainWindowTitle == "Calculator"))
            throw new Exception("Calculator already open. Skipping isolated test.");
        var timer = RejectPrompts();
        timer.Start();
        try
        {
            Call("ToggleMic");
            dt.GetField("resumeAt", flags).SetValue(d, long.MaxValue);
            var old = Field("liveTarget");
            await Voice("open calculator");
            await Run("Switched");
            dt.GetField("resumeAt", flags).SetValue(d, long.MaxValue);
            var target = Field("liveTarget");
            if (target == null || old == target || !(bool)Field("handsFree"))
                throw new Exception("Calculator handoff failed");
            string app = (string)target.GetType().GetField("App").GetValue(target);
            if (app != "CalculatorApp" && app != "Calculator" && app != "ApplicationFrameHost" && app != "calc")
                throw new Exception("Unexpected app");
            Note("PASS Live view followed Calculator via " + app);
            var window = new IntPtr((long)target.GetType().GetField("Handle").GetValue(target));
            try
            {
                Call("Transcribe", null, "describe this window then press home");
                await Run("Press Home");
                if (Field("liveTarget") != target || !Log().Contains("final answer") || Log().Contains("Error   "))
                    throw new Exception("Planner handoff failed");
                Note("PASS mock vision and navigation in Calculator");
            }
            finally
            {
                Call("Stop");
                PostMessage(window, 0x10, IntPtr.Zero, IntPtr.Zero);
            }
        }
        finally { timer.Stop(); Call("Stop"); }
    }
    static async Task ChromeSequence(bool combined, bool halo)
    {
        bool streamed = Environment.GetEnvironmentVariable("HALODIVE_TEST_CHAIN") == "1" && halo;
        int needed = halo ? 1 : 2;
        string address = halo ? "halo.vercel" : "google.com";
        var timer = RejectPrompts();
        int count = 0;
        int chrome = 0;
        timer.Start();
        try
        {
            Call("Show");
            if (halo) ((RadioButton)w.FindName("FullAccess")).IsChecked = true;
            ((Button)w.FindName("Talk")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            dt.GetField("resumeAt", flags).SetValue(d, long.MaxValue);
            if (w.IsVisible || !(bool)Field("handsFree")) throw new Exception("Mic failed");
            var origin = Field("liveTarget");
            if (origin == null) throw new Exception("Missing Live view");
            using (var pcm = new MemoryStream())
            {
                int secondAt = 0;
                foreach (var phrase in streamed ? new[] { "open chrome and then type halo dot vercel" } : halo ? new[] { "open chrome", "type halo dot vercel" } : combined ? new[] { "open chrome type google dot com", "press enter" }
                        : new[] { "open chrome", "type google dot com", "press enter" })
                {
                    using (var part = new MemoryStream())
                    using (var synth = new SpeechSynthesizer())
                    {
                        synth.SetOutputToAudioStream(part, new System.Speech.AudioFormat.SpeechAudioFormatInfo(
                            16000, System.Speech.AudioFormat.AudioBitsPerSample.Sixteen, System.Speech.AudioFormat.AudioChannel.Mono));
                        synth.Speak(phrase);
                        synth.SetOutputToNull();
                        byte[] data = part.ToArray();
                        if (streamed)
                        {
                            int last = data.Length - 2;
                            while (last > 0 && Math.Abs((int)BitConverter.ToInt16(data, last)) < 90) last -= 2;
                            speechEnd = last / 32;
                        }
                        if (phrase.StartsWith("type")) secondAt = (int)pcm.Length/32;
                        pcm.Write(data,0,data.Length);
                        pcm.Write(new byte[8000],0,8000);
                    }
                }
                pcm.Position=0;
                var watchTime = Stopwatch.StartNew();
                Call("StartVoice",false,pcm);
                bool overlap = false;
                long launchedAt = -1;
                for(int i=0;i<1400 && count<needed;i++)
                {
                    await Task.Delay(15);
                    var active = Field("liveTarget");
                    if (streamed && launchedAt < 0 && File.Exists(Path.Combine(fixture,"test.pid")))
                        launchedAt = watchTime.ElapsedMilliseconds;
                    if (active != null && active != origin)
                    {
                        chrome = (int)active.GetType().GetField("Pid").GetValue(active);
                        if (Int32.Parse(File.ReadAllText(Path.Combine(fixture,"test.pid"))) != chrome)
                            throw new Exception("Profile mismatch");
                    }
                    if (Log().Contains("without pressing Enter")) count = Log().Contains("Sent   Press Enter") ? 2 : 1;
                    if (!combined && watchTime.ElapsedMilliseconds >= secondAt && Field("process") != null &&
                        Field("liveTarget") == origin && Field("mic") != null) overlap=true;
                    if (!(bool)Field("handsFree") || Log().Contains("Error   ")) break;
                }
                Note("Continuous input: " + Log());
                if (streamed) Note("Chrome launched at " + launchedAt + " ms vs last sound " + speechEnd + " ms");
                if (Log().Contains("Error   ") || count != needed || chrome == 0 || !(bool)Field("handsFree"))
                    throw new Exception("Missing follow-up or Live view lost");
                if (!combined && !halo && !overlap) throw new Exception("Did not exercise overlap during launch");
                Note(combined ? "PASS combined launch and typing" : overlap ? "PASS second command began during launch" : "PASS automatic handoff on warm start");
            }
            var browser = Process.GetProcessById(chrome);
            if (halo)
            {
                for (int i=0; i<50; i++)
                {
                    await Task.Delay(120);
                    if (Field("process") != null) continue;
                    var focused = AutomationElement.FocusedElement;
                    object pattern;
                    if (focused != null && focused.Current.ProcessId == chrome &&
                        focused.TryGetCurrentPattern(ValuePattern.Pattern, out pattern) &&
                        ((ValuePattern)pattern).Current.Value == address)
                    {
                        Note("PASS verified halo.vercel in isolated Chrome address bar without Enter");
                        browser.CloseMainWindow();
                        return;
                    }
                }
                throw new Exception("Address not verified");
            }
            for (int i=0; i<100; i++)
            {
                await Task.Delay(150);
                browser.Refresh();
                if (!browser.MainWindowTitle.StartsWith("Google - Google Chrome")) continue;
                Note("PASS Chrome loaded Google without prompts");
                browser.CloseMainWindow();
                return;
            }
            throw new Exception("Google title did not appear");
        }
        finally { timer.Stop(); Call("Stop"); }
    }
    static async Task CheckChromeRecognition()
    {
        // Only exercise the recognizer. The launcher is mocked in test_engine.py.
        using (var clip = new MemoryStream())
        using (var synth = new SpeechSynthesizer())
        {
            synth.SetOutputToWaveStream(clip);
            synth.Speak("Open Chrome");
            synth.SetOutputToNull();
            clip.Position = 0;
            // The previous test cancelled a phrase. StartVoice resets these
            // fields before a new recording, but this test calls recognition directly.
            dt.GetField("cancelSpeech", flags).SetValue(d, false);
            dt.GetField("earlyTranscript", flags).SetValue(d, null);
            var timer = Stopwatch.StartNew();
            string result = await (Task<string>)Call("RecognizeCommand", clip, true);
            if (!result.TrimEnd('.').Equals("open chrome", StringComparison.OrdinalIgnoreCase))
                throw new Exception("Chrome recognition failed for synthetic clip: " + result);
            Note("Chrome recognized in " + timer.ElapsedMilliseconds + " ms without launching");
        }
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
            var raw = stream.ToArray();
            int last = raw.Length - 2;
            while (last > 0 && Math.Abs((int)BitConverter.ToInt16(raw, last)) < 90)
                last -= 2;
            speechEnd = last / 32;
            stream.Position = 0;
            elapsed = Stopwatch.StartNew();
            // Simulate holding the microphone button. Don't release until after
            // verifying the first visible line changed.
            int origin = watch == IntPtr.Zero ? 0 : SendMessage(watch, 0xce, IntPtr.Zero, IntPtr.Zero).ToInt32();
            Call("StartVoice", false, stream);
            double peakBar = 0;
            if (cancelNext)
            {
                cancelNext = false;
                await Task.Delay(550);
                Call("Stop");
                await Task.Delay(700);
                if (Field("standby") != null || Field("process") != null || (bool)Field("talking"))
                    throw new Exception("Cancelled voice left a worker behind");
                return;
            }
            if (words == "Stop listening")
            {
                dt.GetField("handsFree", flags).SetValue(d, true);
            }
            for (int i = 0; i < 1200 && ((bool)Field("talking") || (bool)Field("finishingVoice")); i++)
            {
                if (fixture != null)
                    peakBar = Math.Max(peakBar, ((ProgressBar)w.FindName("Level")).Value);
                if (fixture != null && !sawPartial && File.Exists(Path.Combine(fixture, "look.txt")))
                {
                    firstLook = elapsed.ElapsedMilliseconds;
                    sawPartial = true;
                }
                if (watch != IntPtr.Zero && SendMessage(watch, 0xce, IntPtr.Zero, IntPtr.Zero).ToInt32() > origin)
                {
                    Note("First action vs last sound " + (elapsed.ElapsedMilliseconds - speechEnd) + " ms");
                    watch = IntPtr.Zero;
                }
                await Task.Delay(10);
            }
            Note("Speech end " + speechEnd + " ms, dispatch delay " + (elapsed.ElapsedMilliseconds - speechEnd) + " ms");
            var txt = (string)Field("voiceTranscript");
            if (words == "Stop listening")
            {
                if ((bool)Field("handsFree") || Field("process") != null)
                    throw new Exception("Hands-free stop was not recognized");
                Note("Hands-free stopped");
                return;
            }
            Note("Dictated " + txt);
            if (fixture != null)
            {
                if (peakBar < 7) throw new Exception("Microphone waveform did not respond");
                Note("PASS speech waveform peak " + Math.Round(peakBar, 1));
                return;
            }
            if (!txt.TrimEnd((char)46).Equals(words, StringComparison.OrdinalIgnoreCase))
                throw new Exception("Speech recognition failed " + Log());
        }
    }
    static async Task Run(string expect)
    {

        for (int i = 0; i < 1000 && Field("process") != null; i++)
            await Task.Delay(10);
        string result = Log();
        Note(result);
        if (Field("process") != null || !result.Contains(expect))
            throw new Exception("Missing " + expect);
    }
    [STAThread]
    static void Main(string[] args)
    {

        SetProcessDpiAwarenessContext(new IntPtr(-4));
        if (args.Contains("--sample-window"))
        {
            using (var form = new System.Windows.Forms.Form {
                Text = "Halodive sample", StartPosition = System.Windows.Forms.FormStartPosition.Manual,
                Left = -20000, Top = -20000, Width = 540, Height = 280, ShowInTaskbar = false })
            {
                form.Controls.Add(new System.Windows.Forms.Label {
                    Left = 26, Top = 20, Width = 400, Height = 44,
                    Font = new System.Drawing.Font("Arial", 20), Text = "Color name" });
                form.Controls.Add(new System.Windows.Forms.TextBox {
                    Left = 26, Top = 80, Width = 360, Text = "Blue", TabStop = false });
                form.Shown += delegate { Console.WriteLine(form.Handle.ToInt64()); Console.Out.Flush(); };
                var timer = new System.Windows.Forms.Timer { Interval = 120000 };
                timer.Tick += delegate { form.Close(); };
                timer.Start();
                System.Windows.Forms.Application.Run(form);
            }
            return;
        }
        var app = new Application();
        using (var stream = assembly.GetManifestResourceStream("shell")) w = (Window)XamlReader.Load(stream);
        var root = assembly.GetType("Halodive.Native")
                       .GetMethod("Unpack", BindingFlags.Static | BindingFlags.NonPublic)
                       .Invoke(null, null);
        // No saved desktop preferences or cloud credentials in this fixture.
        System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(assembly.GetType("Halodive.Microphone").TypeHandle);
        assembly.GetType("Halodive.Native").GetField("Data", BindingFlags.NonPublic | BindingFlags.Static)
            .SetValue(null, Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        if (args.Contains("--live-fixture") || args.Contains("--chrome"))
            root = FixtureRuntime((string)root);
        if (args.Contains("--chrome")) IsolateChrome(!args.Contains("--combined") && !args.Contains("--halo"));
        d = Activator.CreateInstance(dt, flags, null, new object[] { w, root, false }, null);
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Left = -28000;
        w.Top = -28000;
        w.ShowInTaskbar = false;
        w.ShowActivated = false;
        bool tested = false;
        if (fixture != null) Call("EnableCompact");
        w.Loaded += async (s, e) =>
        {
            if (tested) return;
            tested = true;
            try
            {
                await Task.Delay(300);
                var p = Process.GetCurrentProcess();
                var pref = Field("prefs");

                pref.GetType().GetField("Vendor").SetValue(pref, "Offline");
                pref.GetType().GetField("Speech").SetValue(pref, false);
                dt.GetField("apiKey", flags).SetValue(d, "");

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

                if (fixture != null)
                {
                    using (var sample = Process.Start(new ProcessStartInfo(p.MainModule.FileName, "--sample-window") {
                        UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true }))
                    {
                        var sampleHwnd = new IntPtr(long.Parse(await sample.StandardOutput.ReadLineAsync()));
                        try
                        {
                            targetType.GetField("Pid").SetValue(t, sample.Id);
                            targetType.GetField("Started").SetValue(t, sample.StartTime.ToFileTimeUtc());
                            targetType.GetField("Handle").SetValue(t, sampleHwnd.ToInt64());
                            if (args.Contains("--chrome") || args.Contains("--calculator"))
                            {
                                pref.GetType().GetField("Vendor").SetValue(pref, "Ollama");
                                pref.GetType().GetField("Model").SetValue(pref, "mock");
                                if (args.Contains("--calculator")) await CalculatorSequence();
                                else await ChromeSequence(args.Contains("--combined"),args.Contains("--halo"));
                            }
                            else await VerifyLive(t, pref);
                        }
                        finally { PostMessage(sampleHwnd, 0x10, IntPtr.Zero, IntPtr.Zero); }
                    }
                    return;
                }
                for (int pass = 0; pass < (args.Contains("--bench") ? 5 : 1); pass++)
                {
                    var before = SendMessage(edit, 0xce, IntPtr.Zero, IntPtr.Zero).ToInt32();
                    Note("Before " + before);
                    await Voice("scroll down");
                    for (int i = 0; i < 400 && SendMessage(edit, 0xce, IntPtr.Zero, IntPtr.Zero).ToInt32() == before; i++)
                        await Task.Delay(10);
                    Note("Action delay " + (elapsed.ElapsedMilliseconds - speechEnd) + " ms");
                    await Run("Scroll down 360");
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
                }
                await Voice("scroll down two pages");
                await Run("Scroll down");
                if (Log().Split(new[] { "Sent   " }, StringSplitOptions.None).Length != (args.Contains("--bench") ? 7 : 3))
                    throw new Exception("Unexpected dispatch count");
                int initial = SendMessage(edit, 0xce, IntPtr.Zero, IntPtr.Zero).ToInt32();
                watch = edit;
                await Voice("scroll down and then scroll up");
                await Run("Scroll up 360");
                if (SendMessage(edit, 0xce, IntPtr.Zero, IntPtr.Zero).ToInt32() != initial)
                    throw new Exception("Chain changed position or ran twice");
                cancelNext = true;
                await Voice("scroll down");
                if (SendMessage(edit, 0xce, IntPtr.Zero, IntPtr.Zero).ToInt32() != initial)
                    throw new Exception("Cancelled phrase executed");
                Note("Cancellation passed");
                await CheckChromeRecognition();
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
                Call("Quit");
            }
        };
        app.Run(w);
    }
}
